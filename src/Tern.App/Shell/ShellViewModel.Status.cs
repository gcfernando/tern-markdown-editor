namespace Tern.App.Shell;

public enum StatusSeverity { Info, Success, Warning, Error }

public interface IUiDispatcher
{
    bool CheckAccess();
    void Post(Action action);
    Task YieldAsync()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() => completion.SetResult());
        return completion.Task;
    }
}

public sealed partial class ShellViewModel
{
    private static readonly string[] FailureTerms = ["could not", "cannot", "failed", "error", "denied", "unavailable"];
    private static readonly string[] ActionableTerms = ["could not", "cannot", "failed", "unavailable", "error", "denied", "not found",
        "changed while", "changed during", "try again", "review", "missing", "exceeds",];

    public ActivityFeed Activities { get; } = new();
    /// <summary>
    /// UI-thread dispatcher supplied by the host. When set, <see cref="SetStatus"/> called from any other thread is
    /// marshalled through it. Without a host dispatcher (tests, headless use) the message is applied on the calling thread.
    /// </summary>
    public IUiDispatcher? UiDispatcher { get; set; }
    private (StatusSeverity Severity, BannerAction[] Actions)? _explicitStatus;
    private int _statusGeneration;
    private readonly object _statusResetGate = new();
    private CancellationTokenSource? _statusResetCancellation;
    public StatusSeverity StatusSeverity { get; private set; }
    /// <summary>Set by the view while the pointer or keyboard focus is on the status area so the message is not cleared.</summary>
    private int _activeStatusOperations;
    public bool HasActiveStatusOperations => Volatile.Read(ref _activeStatusOperations) > 0;

    /// <summary>Keeps the status active across asynchronous work, including nested remote operations.</summary>
    public StatusOperation BeginStatusOperation(string kind = "Working", string? identity = null, Action? cancel = null)
    {
        if (Interlocked.Increment(ref _activeStatusOperations) == 1)
            OnPropertyChanged(nameof(HasActiveStatusOperations));
        return new StatusOperation(this, Activities.Begin(kind, identity, cancel));
    }

    public sealed class StatusOperation(ShellViewModel owner, ActivityScope activity) : IDisposable
    {
        public Guid Id => activity.Id;
        public void Report(string phase, long? completed = null, long? total = null, string? unitLabel = null) => activity.Report(phase, completed, total, unitLabel);
        public void WaitForUser(string phase) => activity.WaitForUser(phase);
        public void Fail(string details) => activity.Fail(details);
        public void Cancel() => activity.Cancel();
        public void Complete(string? details = null, bool warning = false, string? outcome = null) => activity.Complete(details, warning, outcome);
        private ShellViewModel? _owner = owner;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _owner, null) is { } shell)
            {
                activity.Dispose();
                if (Interlocked.Decrement(ref shell._activeStatusOperations) == 0)
                    shell.OnPropertyChanged(nameof(HasActiveStatusOperations));
            }
        }
    }

    private async Task<bool> TrackActivityAsync(string kind, string? identity, Func<ActivityScope, Task<bool>> work, Action? cancel = null)
    {
        using var activity = Activities.Begin(kind, identity, cancel);
        try
        {
            var result = await work(activity).ConfigureAwait(true);
            if (result) activity.Complete();
            else activity.Cancel();
            return result;
        }
        catch (OperationCanceledException) { activity.Cancel("Operation stopped; review any completed changes before retrying."); throw; }
        catch (Exception ex)
        {
            var phase = Activities.Items.FirstOrDefault(item => item.Id == activity.Id)?.Phase;
            activity.Fail((phase is null ? "" : phase + ". ") + ex.Message);
            throw;
        }
    }

    private async Task<bool> TrackPreparationAsync(string kind, string? identity, Func<ActivityScope, PreparationCancellation, Task<bool>> work)
    {
        using var cancellation = new PreparationCancellation();
        return await TrackActivityAsync(kind, identity, async activity =>
        {
            try { return await work(activity, cancellation).ConfigureAwait(true); }
            catch (OperationCanceledException) when (cancellation.Token.IsCancellationRequested)
            {
                const string message = "Canceled before changing files; the original items and open work were kept.";
                activity.Cancel(message);
                SetStatus(message, StatusSeverity.Info);
                return false;
            }
        }, cancellation.Request).ConfigureAwait(true);
    }

    private sealed class PreparationCancellation : IDisposable
    {
        private readonly Lock _gate = new();
        private readonly CancellationTokenSource _source = new();
        private bool _committedOrDisposed;

        public CancellationToken Token => _source.Token;

        public void Request()
        {
            lock (_gate)
            {
                if (!_committedOrDisposed) _source.Cancel();
            }
        }

        public void Commit(ActivityScope activity)
        {
            lock (_gate)
            {
                _source.Token.ThrowIfCancellationRequested();
                _committedOrDisposed = true;
            }
            activity.DisableCancellation();
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _committedOrDisposed = true;
                _source.Dispose();
            }
        }
    }

    /// <summary>A plain reason for the visible message. The system's own wording is kept in Activity for troubleshooting.</summary>
    public string PlainProblem(Exception exception)
    {
        var plain = UserProblem.Plain(exception);
        var raw = (exception is AggregateException aggregate ? aggregate.GetBaseException() : exception).Message.Trim();
        if (raw.Length > 0 && !plain.Contains(raw.TrimEnd('.'), StringComparison.Ordinal))
            Activities.Post("Technical details for the last problem", ActivitySeverity.Neutral, details: raw);
        return plain;
    }

    partial void OnStatusMessageChanged(string value)
    {
        var severity = _explicitStatus?.Severity ?? ClassifyLegacyStatus(value);
        PublishStatus(value, severity);
    }

    /// <summary>
    /// Shows a status message with an explicit severity (SB-01). Info and Success messages stay for at least
    /// 6 s plus 60 ms per character; Warning and Error stay until replaced. Every message is mirrored into Activity.
    /// Safe to call from any thread.
    /// </summary>
    public void SetStatus(string text, StatusSeverity severity) => SetStatus(text, severity, []);

    public void SetStatus(string text, StatusSeverity severity, params BannerAction[] actions)
    {
        if (UiDispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.Post(() => { if (!_disposed) ApplyStatus(text, severity, actions); });
            return;
        }
        ApplyStatus(text, severity, actions);
    }

    private void ApplyStatus(string text, StatusSeverity severity, BannerAction[] actions)
    {
        var previous = _explicitStatus;
        _explicitStatus = (severity, actions);
        try
        {
            if (StatusMessage == text) PublishStatus(text, severity);
            else StatusMessage = text;
        }
        finally { _explicitStatus = previous; }
    }

    private void PublishStatus(string value, StatusSeverity severity)
    {
        var generation = ++_statusGeneration;
        var expires = !string.IsNullOrWhiteSpace(value) && value != "Ready"
            && severity is StatusSeverity.Info or StatusSeverity.Success;
        var cancellation = ReplaceStatusReset(expires);
        if (StatusSeverity != severity)
        {
            StatusSeverity = severity;
            OnPropertyChanged(nameof(StatusSeverity));
        }
        if (string.IsNullOrWhiteSpace(value) || value == "Ready") return;
        WriteDiagnostic(null, severity);
        if (_explicitStatus?.Actions is { Length: > 0 } actions) ApplyBanner(value, severity, actions);
        else Activities.Post(value, severity switch
        {
            StatusSeverity.Error => ActivitySeverity.Error,
            StatusSeverity.Warning => ActivitySeverity.Warning,
            StatusSeverity.Success => ActivitySeverity.Success,
            _ => ActivitySeverity.Neutral,
        });
        if (cancellation is { } token)
            _ = ReturnToReadyAsync(generation, MinimumDisplayTime(value), token);
    }

    private CancellationToken? ReplaceStatusReset(bool schedule)
    {
        lock (_statusResetGate)
        {
            _statusResetCancellation?.Cancel();
            _statusResetCancellation?.Dispose();
            _statusResetCancellation = !_disposed && schedule ? new CancellationTokenSource() : null;
            return _statusResetCancellation?.Token;
        }
    }

    internal static TimeSpan MinimumDisplayTime(string text) => TimeSpan.FromMilliseconds(6000 + 60 * (text?.Length ?? 0));

    // Compatibility path for code that still assigns StatusMessage directly: classify once, centrally.
    // New code must call SetStatus with an explicit severity.
    private static StatusSeverity ClassifyLegacyStatus(string value)
    {
        if (!IsActionableStatus(value)) return StatusSeverity.Info;
        return FailureTerms
            .Any(word => value.Contains(word, StringComparison.OrdinalIgnoreCase)) ? StatusSeverity.Error : StatusSeverity.Warning;
    }

    private static bool IsActionableStatus(string value) => ActionableTerms.Any(word => value.Contains(word, StringComparison.OrdinalIgnoreCase));

    private async Task ReturnToReadyAsync(int generation, TimeSpan minimum, CancellationToken cancellation)
    {
        try
        {
            await Task.Delay(minimum, cancellation).ConfigureAwait(true);
            while (!_disposed && generation == _statusGeneration)
            {
                if (IsBusy || IsIndexing || Volatile.Read(ref _activeStatusOperations) > 0 || StatusMessage.EndsWith('…'))
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(500), cancellation).ConfigureAwait(true);
                    continue;
                }
                StatusMessage = "Ready";
                return;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }
}
