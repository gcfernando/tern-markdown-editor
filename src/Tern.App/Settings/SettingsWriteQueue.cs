namespace Tern.App.Settings;

internal sealed record SettingsWriteResult(long Sequence, AppSettings Snapshot);

/// <summary>Orders durable writes and coalesces only adjacent, nontransactional snapshots.</summary>
internal sealed class SettingsWriteQueue(Func<AppSettings, CancellationToken, Task> write)
{
    private sealed class Request(long sequence, AppSettings snapshot, bool coalescible)
    {
        internal long Sequence { get; } = sequence;
        internal AppSettings Snapshot { get; set; } = snapshot;
        internal bool Coalescible { get; } = coalescible;
        internal TaskCompletionSource<SettingsWriteResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Lock _gate = new();
    private readonly Queue<Request> _requests = new();
    private Request? _lastQueued;
    private bool _running;
    private long _sequence;

    internal Task<SettingsWriteResult> Enqueue(AppSettings snapshot, bool coalesce)
    {
        lock (_gate)
        {
            if (coalesce && _lastQueued is { Coalescible: true } pending)
            {
                pending.Snapshot = snapshot;
                return pending.Completion.Task;
            }
            var request = new Request(++_sequence, snapshot, coalesce);
            _requests.Enqueue(request);
            _lastQueued = request;
            if (!_running)
            {
                _running = true;
                _ = Task.Run(ProcessAsync);
            }
            return request.Completion.Task;
        }
    }

    private async Task ProcessAsync()
    {
        while (true)
        {
            Request request;
            lock (_gate)
            {
                if (!_requests.TryDequeue(out request!))
                {
                    _running = false;
                    return;
                }
                if (ReferenceEquals(_lastQueued, request)) _lastQueued = null;
            }
            try
            {
                await write(request.Snapshot, CancellationToken.None).ConfigureAwait(false);
                request.Completion.TrySetResult(new SettingsWriteResult(request.Sequence, request.Snapshot));
            }
            catch (Exception ex) { request.Completion.TrySetException(ex); }
        }
    }
}
