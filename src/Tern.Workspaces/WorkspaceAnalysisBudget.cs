namespace Tern.Workspaces;

/// <summary>Process-wide weighted admission for transient document and workspace analysis payloads.</summary>
public static class WorkspaceAnalysisBudget
{
    public const long CapacityBytes = 128L * 1024 * 1024;
    private const int QuantumBytes = 1024 * 1024;
    private static readonly WeightedGate Capacity = new((int)(CapacityBytes / QuantumBytes));
    public static int WorkerCapacity { get; } = Math.Max(1, Environment.ProcessorCount - 1);
    // Share the available background CPU capacity across graph and index work while
    // leaving a processor for interaction. The weighted byte gate bounds payloads.
    private static readonly SemaphoreSlim Workers = new(WorkerCapacity);
    private static int _activeWorkers;
    private static int _peakWorkers;

    public static long ReservedBytes => Capacity.ReservedBytes;
    public static long PeakReservedBytes => Capacity.PeakReservedBytes;
    public static int ActiveWorkers => Volatile.Read(ref _activeWorkers);
    public static int PeakWorkers => Volatile.Read(ref _peakWorkers);

    public static long EstimatedBytes(long sourceBytes)
    {
        var estimate = sourceBytes <= 0 ? QuantumBytes : sourceBytes > CapacityBytes / 4 ? CapacityBytes : sourceBytes * 4;
        return Math.Min(CapacityBytes, Math.Max(QuantumBytes, estimate));
    }

    public static async ValueTask<AnalysisReservation> AcquireAsync(long estimatedBytes, CancellationToken cancellationToken)
    {
        var reservation = await AcquireBytesAsync(estimatedBytes, cancellationToken).ConfigureAwait(false);
        try
        {
            var worker = await AcquireWorkerAsync(cancellationToken).ConfigureAwait(false);
            return new AnalysisReservation(reservation, worker);
        }
        catch
        {
            reservation.Dispose();
            throw;
        }
    }

    internal static Task<IDisposable> AcquireBytesAsync(long estimatedBytes, CancellationToken cancellationToken)
    {
        var cappedBytes = Math.Clamp(estimatedBytes, 1, CapacityBytes);
        var units = (int)((cappedBytes + QuantumBytes - 1) / QuantumBytes);
        return Capacity.AcquireAsync(units, cancellationToken);
    }

    internal static async ValueTask<IDisposable> AcquireWorkerAsync(CancellationToken cancellationToken)
    {
        await Workers.WaitAsync(cancellationToken).ConfigureAwait(false);
        var active = Interlocked.Increment(ref _activeWorkers);
        UpdateMaximum(ref _peakWorkers, active);
        return new WorkerReservation();
    }

    private static void UpdateMaximum(ref int maximum, int value)
    {
        var observed = Volatile.Read(ref maximum);
        while (value > observed)
        {
            var prior = Interlocked.CompareExchange(ref maximum, value, observed);
            if (prior == observed) return;
            observed = prior;
        }
    }

    public sealed class AnalysisReservation : IDisposable
    {
        private readonly IDisposable _bytes;
        private int _released;
        private IDisposable? _worker;

        internal AnalysisReservation(IDisposable bytes, IDisposable worker)
        {
            _bytes = bytes;
            _worker = worker;
        }

        public void CompleteAnalysis() => Interlocked.Exchange(ref _worker, null)?.Dispose();

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            CompleteAnalysis();
            _bytes.Dispose();
        }
    }

    private sealed class WorkerReservation : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            Interlocked.Decrement(ref _activeWorkers);
            Workers.Release();
        }
    }

    internal sealed class WeightedGate(int capacity)
    {
        private const int MaximumBypasses = 4;
        private readonly object _gate = new();
        private readonly LinkedList<Waiter> _waiters = [];
        private int _available = capacity;
        private long _reservedBytes;
        private long _peakReservedBytes;

        public long ReservedBytes => Interlocked.Read(ref _reservedBytes);
        public long PeakReservedBytes => Interlocked.Read(ref _peakReservedBytes);

        public Task<IDisposable> AcquireAsync(int units, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Waiter waiter;
            List<Waiter> granted;
            lock (_gate)
            {
                if (_waiters.Count == 0 && _available >= units)
                {
                    _available -= units;
                    RecordReservation(units);
                    return Task.FromResult<IDisposable>(new Reservation(this, units, []));
                }

                waiter = new Waiter(units);
                waiter.Node = _waiters.AddLast(waiter);
                granted = GrantWaiters();
            }

            var registration = cancellationToken.UnsafeRegister(static state =>
            {
                var (owner, pending, token) = ((WeightedGate, Waiter, CancellationToken))state!;
                owner.Cancel(pending, token);
            }, (this, waiter, cancellationToken));
            waiter.SetRegistration(registration);
            Complete(granted);
            return waiter.Completion.Task;
        }

        private void Cancel(Waiter waiter, CancellationToken token)
        {
            List<Waiter> granted;
            lock (_gate)
            {
                if (waiter.Node?.List != _waiters) return;
                _waiters.Remove(waiter.Node);
                waiter.Node = null;
                waiter.Completion.TrySetCanceled(token);
                granted = GrantWaiters();
            }
            Complete(granted);
        }

        private void Release(int units, IReadOnlyList<Waiter> bypassed)
        {
            List<Waiter> granted;
            lock (_gate)
            {
                _available += units;
                Interlocked.Add(ref _reservedBytes, -(long)units * QuantumBytes);
                foreach (var waiter in bypassed) waiter.ActiveBypasses--;
                granted = GrantWaiters();
            }
            Complete(granted);
        }

        private List<Waiter> GrantWaiters()
        {
            var granted = new List<Waiter>();
            var blocked = new List<Waiter>();
            for (var node = _waiters.First; node is not null;)
            {
                var next = node.Next;
                var waiter = node.Value;
                if (_available < waiter.Units)
                {
                    // Drain overtaking work before admitting another small job so an
                    // aged large request can eventually acquire the whole budget.
                    if (waiter.Bypasses >= MaximumBypasses && waiter.ActiveBypasses > 0) break;
                    blocked.Add(waiter);
                    node = next;
                    continue;
                }
                var aged = false;
                foreach (var earlier in blocked)
                {
                    aged |= ++earlier.Bypasses >= MaximumBypasses;
                    earlier.ActiveBypasses++;
                }
                waiter.Bypassed = [.. blocked];
                _waiters.Remove(node);
                waiter.Node = null;
                _available -= waiter.Units;
                RecordReservation(waiter.Units);
                granted.Add(waiter);
                if (aged) break;
                node = next;
            }
            return granted;
        }

        private void RecordReservation(int units)
        {
            var reserved = Interlocked.Add(ref _reservedBytes, (long)units * QuantumBytes);
            var peak = Interlocked.Read(ref _peakReservedBytes);
            while (reserved > peak)
            {
                var prior = Interlocked.CompareExchange(ref _peakReservedBytes, reserved, peak);
                if (prior == peak) return;
                peak = prior;
            }
        }

        private void Complete(IEnumerable<Waiter> waiters)
        {
            foreach (var waiter in waiters)
                waiter.Completion.TrySetResult(new Reservation(this, waiter.Units, waiter.Bypassed));
        }

        private sealed class Waiter(int units)
        {
            public int Units { get; } = units;
            public int Bypasses { get; set; }
            public int ActiveBypasses { get; set; }
            public Waiter[] Bypassed { get; set; } = [];
            public LinkedListNode<Waiter>? Node { get; set; }
            public TaskCompletionSource<IDisposable> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public void SetRegistration(CancellationTokenRegistration registration)
            {
                _ = Completion.Task.ContinueWith(_ => registration.Dispose(),
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }

        private sealed class Reservation(WeightedGate owner, int units, IReadOnlyList<Waiter> bypassed) : IDisposable
        {
            private int _released;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _released, 1) == 0) owner.Release(units, bypassed);
            }
        }
    }
}
