using System.Text.Json;
using Avalonia.Threading;
using Tern.App.Shell;
using Tern.Desktop.ViewModels;
using Tern.Filesystem;
using Tern.Workspaces;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private const int RecentHintLimit = 512;
    private const int RecentProbeConcurrency = 2;
    private static readonly TimeSpan RecentHintLifetime = TimeSpan.FromSeconds(30);
    private static readonly SemaphoreSlim RecentProbeBudget = new(RecentProbeConcurrency, RecentProbeConcurrency);

    private readonly CancellationTokenSource _recentProbeLifetime = new();
    private readonly Dictionary<RecentReferenceKey, RecentReferenceHint> _recentHints = new(new RecentReferenceKeyComparer());
    private readonly Queue<(RecentReferenceKey Key, RecentReferenceHint Hint)> _recentProbeQueue = new();
    private int _recentProbesRunning;

    internal Func<string, bool, CancellationToken, RecentReferenceProbeResult> RecentReferenceProbe { get; set; } = ProbeRecentReference;

    private RecentReferenceHint RecentHint(RecentKind kind, RecentEntry entry)
    {
        var key = new RecentReferenceKey(kind, entry.Path);
        if (!_recentHints.TryGetValue(key, out var hint))
        {
            hint = new RecentReferenceHint { LastOpenedUtc = entry.LastOpenedUtc };
            if (_recentHints.Count >= RecentHintLimit) return hint;
            _recentHints.Add(key, hint);
        }
        else if (hint.LastOpenedUtc != entry.LastOpenedUtc)
        {
            hint.LastOpenedUtc = entry.LastOpenedUtc;
            hint.Invalidated = true;
        }

        var age = hint.Result is { } result ? DateTimeOffset.UtcNow - result.CheckedUtc : TimeSpan.MaxValue;
        if (!hint.IsChecking && (hint.Invalidated || age < TimeSpan.Zero || age >= RecentHintLifetime))
            QueueRecentProbe(key, hint);
        return hint;
    }

    private void QueueRecentProbe(RecentReferenceKey key, RecentReferenceHint hint)
    {
        hint.Invalidated = false;
        hint.IsQueued = true;
        _recentProbeQueue.Enqueue((key, hint));
        NotifyRecentHintChanged(hint);
        StartRecentProbes();
    }

    private void StartRecentProbes()
    {
        while (!_windowClosed && _recentProbesRunning < RecentProbeConcurrency && _recentProbeQueue.TryDequeue(out var pending))
        {
            if (!_recentHints.TryGetValue(pending.Key, out var current) || !ReferenceEquals(current, pending.Hint)) continue;
            current.IsQueued = false;
            current.IsRunning = true;
            current.Invalidated = false;
            _recentProbesRunning++;
            _ = RunRecentProbeAsync(pending.Key, current, RecentReferenceProbe, _recentProbeLifetime.Token);
        }
    }

    private async Task RunRecentProbeAsync(RecentReferenceKey key, RecentReferenceHint hint,
        Func<string, bool, CancellationToken, RecentReferenceProbeResult> probe, CancellationToken cancellationToken)
    {
        RecentReferenceProbeResult? result = null;
        Exception? unexpected = null;
        try
        {
            result = await ProbeRecentWithBudgetAsync(probe, key.Path, key.Kind == RecentKind.Workspace, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            unexpected = ex;
            result = new RecentReferenceProbeResult(RecentReferenceAvailability.Unreachable, DateTimeOffset.UtcNow,
                Problem: "The availability check failed unexpectedly.");
        }
        finally
        {
            Dispatcher.UIThread.Post(() =>
            {
                _recentProbesRunning--;
                if (_windowClosed) return;
                if (unexpected is not null) _shell.ReportUnexpectedError("check a recent file or workspace", unexpected);
                if (_recentHints.TryGetValue(key, out var current) && ReferenceEquals(current, hint))
                {
                    hint.IsRunning = false;
                    if (hint.Invalidated) QueueRecentProbe(key, hint);
                    else if (result is not null) hint.Result = result;
                    NotifyRecentHintChanged(hint);
                }
                StartRecentProbes();
            }, DispatcherPriority.Background);
        }
    }

    internal static async Task<RecentReferenceProbeResult> ProbeRecentWithBudgetAsync(
        Func<string, bool, CancellationToken, RecentReferenceProbeResult> probe, string path, bool workspace, CancellationToken cancellationToken)
    {
        await RecentProbeBudget.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => probe(path, workspace, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally { RecentProbeBudget.Release(); }
    }

    private void InvalidateRecentHints()
    {
        foreach (var hint in _recentHints.Values) hint.Invalidated = true;
    }

    private void PruneRecentHints(IReadOnlyList<RecentEntry> files, IReadOnlyList<RecentEntry> workspaces)
    {
        var active = files.Select(entry => new RecentReferenceKey(RecentKind.File, entry.Path))
            .Concat(workspaces.Select(entry => new RecentReferenceKey(RecentKind.Workspace, entry.Path)))
            .ToHashSet(new RecentReferenceKeyComparer());
        foreach (var key in _recentHints.Keys.Where(key => !active.Contains(key)).ToArray()) _recentHints.Remove(key);
        var count = _recentProbeQueue.Count;
        while (count-- > 0)
        {
            var pending = _recentProbeQueue.Dequeue();
            if (_recentHints.TryGetValue(pending.Key, out var hint) && ReferenceEquals(hint, pending.Hint))
                _recentProbeQueue.Enqueue(pending);
        }
    }

    private void NotifyRecentHintChanged(RecentReferenceHint hint)
    {
        foreach (var row in _outsideLibraryRows.Concat(SideList.Items.OfType<SideRow>()).Distinct<SideRow>(ReferenceEqualityComparer.Instance))
            if (ReferenceEquals(row.ReferenceHint, hint)) row.NotifyReferenceHintChanged();
    }

    private void StopRecentProbes()
    {
        _recentProbeLifetime.Cancel();
        _recentProbeQueue.Clear();
        _recentHints.Clear();
        _recentProbeLifetime.Dispose();
    }

    private static RecentReferenceProbeResult ProbeRecentReference(string path, bool workspace, CancellationToken cancellationToken) =>
        ProbeRecentReference(path, workspace, verifyReadable: false, cancellationToken);

    private static RecentReferenceProbeResult ProbeRecentReference(string path, bool workspace, bool verifyReadable, CancellationToken cancellationToken)
    {
        RecentReferenceProbeResult Found(RecentReferenceAvailability availability, string? name = null, string? problem = null) =>
            new(availability, DateTimeOffset.UtcNow, name, problem);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(path);
            cancellationToken.ThrowIfCancellationRequested();
            if (CloudFiles.IsOnlineOnly(attributes)) return Found(RecentReferenceAvailability.OnlineOnly);
            if (((attributes & FileAttributes.Directory) != 0) != workspace)
                return Found(RecentReferenceAvailability.Unreachable, problem: workspace ? "The location is not a folder." : "The location is not a file.");
            if (!workspace && verifyReadable)
            {
                // Attributes alone can still be readable when another app has locked the document.
                using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return Found(RecentReferenceAvailability.Available);
            }
            if (!workspace) return Found(RecentReferenceAvailability.Available);

            var descriptor = Path.Combine(path, WorkspaceDefinition.FileName);
            try
            {
                var descriptorAttributes = File.GetAttributes(descriptor);
                cancellationToken.ThrowIfCancellationRequested();
                if (CloudFiles.IsOnlineOnly(descriptorAttributes))
                    return Found(RecentReferenceAvailability.OnlineOnly, problem: "Workspace information is online-only.");
                var definition = WorkspaceDefinition.Load(path);
                cancellationToken.ThrowIfCancellationRequested();
                return Found(RecentReferenceAvailability.Available, definition?.Name);
            }
            catch (FileNotFoundException) { return Found(RecentReferenceAvailability.Available); }
            catch (DirectoryNotFoundException) { return Found(RecentReferenceAvailability.Unreachable, problem: "The workspace folder changed while checking it."); }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            var networkFailure = (ex.HResult & 0xFFFF) is 53 or 64 or 67 or 121 or 1231
                || ex is DirectoryNotFoundException && path.StartsWith(@"\\", StringComparison.Ordinal);
            return Found(networkFailure ? RecentReferenceAvailability.Unreachable : RecentReferenceAvailability.Missing,
                problem: networkFailure ? UserProblem.Plain(ex) : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or JsonException or System.Security.SecurityException)
        {
            return Found(RecentReferenceAvailability.Unreachable, problem: UserProblem.Plain(ex));
        }
    }

    private readonly record struct RecentReferenceKey(RecentKind Kind, string Path);

    private sealed class RecentReferenceKeyComparer : IEqualityComparer<RecentReferenceKey>
    {
        public bool Equals(RecentReferenceKey x, RecentReferenceKey y) =>
            x.Kind == y.Kind && WorkspacePaths.Comparer.Equals(x.Path, y.Path);
        public int GetHashCode(RecentReferenceKey value) => HashCode.Combine(value.Kind, WorkspacePaths.Comparer.GetHashCode(value.Path));
    }
}
