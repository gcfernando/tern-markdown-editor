using System.Collections.Concurrent;
using System.Text.Json;
using Tern.App.AI;

namespace Tern.App;

/// <summary>Characters and words are different sizes; 500,000 of either must be accepted.</summary>
public readonly record struct AIInputSize(int Characters, int Words)
{
    public static int MaximumWords => AIConfig.Limit("total.words");
    public static int MaximumCharacters => AIConfig.Limit("total.characters");

    public static AIInputSize Measure(string? text)
    {
        if (string.IsNullOrEmpty(text)) return default;
        var words = 0;
        var inWord = false;
        foreach (var c in text)
        {
            var space = char.IsWhiteSpace(c);
            if (!space && !inWord) words++;
            inWord = !space;
        }
        return new(text.Length, words);
    }

    public bool IsWithinTotalLimit => Words <= MaximumWords && Characters <= MaximumCharacters;
    public string Describe() => $"{Characters:N0} characters, {Words:N0} words";
}

/// <summary>Splits text without losing or reordering anything: joining the parts reproduces the input exactly.</summary>
public static class AITextSplitter
{
    public static int JsonEscapedLength(string text) => JsonEncodedText.Encode(text).Value.Length;

    public static IReadOnlyList<string> Split(string text, int maxCharacters, Func<string, int>? measure = null,
        Func<string, bool>? fitsRequest = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCharacters);
        measure ??= s => s.Length;
        var parts = new List<string>();
        var position = 0;
        while (position < text.Length)
        {
            var window = Math.Min(maxCharacters, text.Length - position);
            string candidate;
            while (true)
            {
                candidate = Cut(text, position, window);
                var size = measure(candidate);
                if (size <= maxCharacters && (fitsRequest?.Invoke(candidate) ?? true)) break;
                if (candidate.Length == 1 || candidate.Length == 2 && char.IsSurrogatePair(candidate, 0))
                    throw new ArgumentException(AIConfig.Message("err.instructionTooLong"));
                if (size <= maxCharacters)
                {
                    candidate = FitPrefix(candidate);
                    break;
                }
                window = Math.Max(1, (int)((long)candidate.Length * maxCharacters / size));
            }
            parts.Add(candidate);
            position += candidate.Length;
        }
        return parts;

        string FitPrefix(string rejected)
        {
            int low = 1, high = rejected.Length - 1;
            string? best = null;
            while (low <= high)
            {
                int middle = low + (high - low) / 2;
                int length = middle;
                if (char.IsSurrogatePair(rejected[middle - 1], rejected[middle])) length--;
                if (length == 0) { low = middle + 1; continue; }
                var prefix = rejected[..length];
                if (measure(prefix) <= maxCharacters && fitsRequest!(prefix))
                {
                    best = prefix;
                    low = middle + 1;
                }
                else high = length - 1;
            }
            if (best is null) throw new ArgumentException(AIConfig.Message("err.instructionTooLong"));
            var natural = Cut(rejected, 0, best.Length);
            return natural.Length < best.Length && measure(natural) <= maxCharacters && fitsRequest!(natural) ? natural : best;
        }
    }

    private static string Cut(string text, int start, int window)
    {
        if (start + window >= text.Length) return text[start..];
        var span = text.AsSpan(start, window);
        var cut = 0;
        var blank = Math.Max(span.LastIndexOf("\n\n", StringComparison.Ordinal), span.LastIndexOf("\n\r\n", StringComparison.Ordinal));
        if (blank > 0) cut = blank + (span[blank..].StartsWith("\n\r\n") ? 3 : 2);
        if (cut == 0 && span.LastIndexOf('\n') is var line and > 0) cut = line + 1;
        if (cut == 0 && span.LastIndexOf(' ') is var space and > 0) cut = space + 1;
        if (cut == 0)
        {
            cut = window;
            if (char.IsHighSurrogate(span[cut - 1]) && char.IsLowSurrogate(text[start + cut]))
                cut = cut == 1 ? 2 : cut - 1;
        }
        return text.Substring(start, cut);
    }
}

public sealed record AIBatchSegment(string SourceId, int PartIndex, int PartCount, string Text);

public sealed record AIBatch(int Index, IReadOnlyList<AIBatchSegment> Segments)
{
    public int Characters => Segments.Sum(s => s.Text.Length);
}

public static class AIBatchPacker
{
    /// <summary>Packs as many sources as fit into each batch, in order. A source larger than the budget is split into ordered parts.</summary>
    public static IReadOnlyList<AIBatch> Pack(IEnumerable<(string Id, string Text)> sources, int budget, int perSegmentOverhead = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);
        ArgumentOutOfRangeException.ThrowIfNegative(perSegmentOverhead);
        var payloadBudget = budget - perSegmentOverhead;
        var batches = new List<AIBatch>();
        var current = new List<AIBatchSegment>();
        var used = 0;
        void Flush()
        {
            if (current.Count == 0) return;
            batches.Add(new(batches.Count, current.ToArray()));
            current = [];
            used = 0;
        }
        foreach (var (id, text) in sources)
        {
            if (string.IsNullOrEmpty(text)) continue;
            if (payloadBudget <= 0) throw new ArgumentException(AIConfig.Message("err.instructionTooLong"), nameof(budget));
            IReadOnlyList<string> parts = text.Length <= payloadBudget ? [text] : AITextSplitter.Split(text, payloadBudget);
            for (var i = 0; i < parts.Count; i++)
            {
                var cost = parts[i].Length + perSegmentOverhead;
                if (used > 0 && cost > budget - used) Flush();
                current.Add(new(id, i, parts.Count, parts[i]));
                used += cost;
            }
        }
        Flush();
        return batches;
    }
}

/// <summary>FIFO admission shared by all work on a connection, including requests already in flight.</summary>
public sealed class AIRequestGate
{
    private readonly object _sync = new();
    private readonly LinkedList<TaskCompletionSource> _waiting = [];
    private readonly SemaphoreSlim? _external;
    private int _limit;
    private int _active;
    private int _throttledLimit;
    private long _throttledUntil;
    private Timer? _throttleTimer;

    internal AIRequestGate(int limit) => _limit = limit;
    private AIRequestGate(SemaphoreSlim external) => _external = external;
    public static implicit operator AIRequestGate(SemaphoreSlim gate) => new(gate);

    internal void Configure(int limit)
    {
        lock (_sync)
        {
            _limit = limit;
            Admit();
        }
    }

    internal void Throttle(int limit, TimeSpan duration)
    {
        lock (_sync)
        {
            long until = Environment.TickCount64 + (long)Math.Ceiling(duration.TotalMilliseconds);
            if (limit == _throttledLimit && until <= _throttledUntil) return;
            _throttledLimit = limit;
            _throttledUntil = until;
            ScheduleThrottleExpiry();
        }
    }

    public Task WaitAsync(CancellationToken cancellationToken)
    {
        if (_external is not null) return _external.WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            if (_waiting.Count == 0 && _active < EffectiveLimit)
            {
                _active++;
                return Task.CompletedTask;
            }
            return WaitQueuedAsync(_waiting.AddLast(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)), cancellationToken);
        }
    }

    private async Task WaitQueuedAsync(LinkedListNode<TaskCompletionSource> node, CancellationToken token)
    {
        using var registration = token.Register(() =>
        {
            lock (_sync)
            {
                if (node.List is null) return;
                _waiting.Remove(node);
                node.Value.TrySetCanceled(token);
            }
        });
        await node.Value.Task.ConfigureAwait(false);
    }

    private int EffectiveLimit => Environment.TickCount64 < _throttledUntil ? Math.Min(_limit, _throttledLimit) : _limit;

    // Called with _sync held. An older callback can arrive after a new throttle starts.
    private void ScheduleThrottleExpiry()
    {
        var remaining = _throttledUntil - Environment.TickCount64;
        if (remaining > 0)
        {
            _throttleTimer ??= new Timer(_ => { lock (_sync) ScheduleThrottleExpiry(); });
            // Timer reserves UInt32.MaxValue for an infinite wait.
            _throttleTimer.Change(Math.Min(remaining, uint.MaxValue - 1L), Timeout.Infinite);
            return;
        }
        _throttleTimer?.Dispose();
        _throttleTimer = null;
        Admit();
    }

    private void Admit()
    {
        while (_active < EffectiveLimit && _waiting.First is { } node)
        {
            _waiting.RemoveFirst();
            _active++;
            node.Value.SetResult();
        }
    }

    public void Release()
    {
        if (_external is not null) { _external.Release(); return; }
        lock (_sync)
        {
            if (_active == 0) throw new SemaphoreFullException();
            _active--;
            Admit();
        }
    }
}

/// <summary>One concurrency limit per connection, shared by every operation that uses it.</summary>
public static class AIConcurrency
{
    public static int MinimumParts => AIConfig.Limit("concurrency.min");
    public static int ParallelPartsCeiling => AIConfig.Limit("concurrency.ceiling");
    public static int DefaultParts => Math.Clamp(AIConfig.Limit("concurrency.default"), MinimumParts, ParallelPartsCeiling);
    private static readonly ConcurrentDictionary<string, AIRequestGate> Gates = new(StringComparer.Ordinal);

    public static bool IsValid(int? parts) => parts is null || parts >= MinimumParts && parts <= ParallelPartsCeiling;
    public static int Normalize(int? parts) => parts is { } value && value >= MinimumParts && value <= ParallelPartsCeiling ? value : DefaultParts;

    public static TimeSpan SlowPeriod => TimeSpan.FromSeconds(AIConfig.Limit("concurrency.slowSeconds"));

    public static void Slow(string connectionId) => Slow(connectionId, null);

    public static void Slow(string connectionId, DateTimeOffset? retryAt)
    {
        var duration = retryAt.HasValue ? retryAt.Value - DateTimeOffset.UtcNow : SlowPeriod;
        if (duration > TimeSpan.Zero)
            Gates.GetOrAdd(connectionId, _ => new AIRequestGate(DefaultParts)).Throttle(MinimumParts, duration);
    }

    public static AIRequestGate For(string connectionId, int? parts)
    {
        var limit = Normalize(parts);
        var gate = Gates.GetOrAdd(connectionId, _ => new AIRequestGate(limit));
        gate.Configure(limit);
        return gate;
    }
}

public sealed record AIBatchProgress(int Total, int Completed, int Failed, int Running)
{
    public string Describe() => $"Processing batch {Math.Min(Total, Completed + Failed + Math.Max(Running, 1))} of {Total}"
        + (Failed > 0 ? $" ({Failed} failed)" : "");
}

public sealed record AIBatchOutcome<T>(int Index, bool Succeeded, bool Skipped, T? Value, Exception? Error);

public sealed record AIBatchRunResult<T>(IReadOnlyList<AIBatchOutcome<T>> Outcomes)
{
    public bool IsComplete => Outcomes.All(o => o.Succeeded);
    public IReadOnlyList<int> FailedOrUnread => Outcomes.Where(o => !o.Succeeded).Select(o => o.Index + 1).ToArray();
    public IEnumerable<T> OrderedValues => Outcomes.Where(o => o.Succeeded).Select(o => o.Value!);
}

public sealed class AIIncompleteInputException(string message, IReadOnlyList<int> batches, Exception? inner) : InvalidOperationException(message, inner)
{
    public IReadOnlyList<int> Batches { get; } = batches;
}

public static class AIBatchRunner
{
    /// <summary>
    /// Runs independent batches under a shared gate. Results keep batch order. Retries respect the configured attempt limit and happen only when
    /// <paramref name="canRetry"/> says the failure cannot have duplicated work. Cancellation stops queued batches.
    /// </summary>
    public static async Task<AIBatchRunResult<T>> RunAsync<T>(int count, AIRequestGate gate, Func<int, CancellationToken, Task<T>> run,
        IProgress<AIBatchProgress>? progress, Func<Exception, bool>? canRetry, CancellationToken cancellationToken)
    {
        var outcomes = new AIBatchOutcome<T>?[count];
        int completed = 0, failed = 0, running = 0;
        void Report() => progress?.Report(new(count, Volatile.Read(ref completed), Volatile.Read(ref failed), Volatile.Read(ref running)));
        Report();
        var tasks = Enumerable.Range(0, count).Select(async index =>
        {
            try { await gate.WaitAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { outcomes[index] = new(index, false, true, default, null); return; }
            try
            {
                Interlocked.Increment(ref running);
                Report();
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        outcomes[index] = new(index, true, false, await run(index, cancellationToken).ConfigureAwait(false), null);
                        Interlocked.Increment(ref completed);
                        return;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    { outcomes[index] = new(index, false, true, default, null); return; }
                    catch (Exception ex) when (attempt + 1 < AIConfig.Limit("batch.safeAttempts") && canRetry?.Invoke(ex) == true) { }
                    catch (Exception ex)
                    {
                        outcomes[index] = new(index, false, false, default, ex);
                        Interlocked.Increment(ref failed);
                        return;
                    }
                }
            }
            finally { Interlocked.Decrement(ref running); gate.Release(); Report(); }
        }).ToArray();
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return new(outcomes.Select((o, i) => o ?? new AIBatchOutcome<T>(i, false, true, default, null)).ToArray());
    }
}

/// <summary>Size limits learned from explicit provider rejections, keyed so stale knowledge ends when configuration changes.</summary>
public sealed class AILearnedLimits
{
    private readonly ConcurrentDictionary<string, int> _limits = new(StringComparer.Ordinal);
    public static AILearnedLimits Shared { get; } = new();

    public static string Key(string provider, string endpoint, string model, string configuration = "") =>
        string.Join('\n', provider, endpoint, model, configuration);

    public int? Get(string key) => _limits.TryGetValue(key, out var limit) ? limit : null;

    /// <summary>A rejection proves only that this size failed; keep the smallest rejected size halved.</summary>
    public void Rejected(string key, int rejectedCharacters)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rejectedCharacters);
        var reduced = rejectedCharacters / 2;
        _limits.AddOrUpdate(key, reduced, (_, old) => Math.Min(old, reduced));
    }

    public void Clear(string key) => _limits.TryRemove(key, out _);
}
