using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Tern.App.Documents;
using Tern.App.Shell;
using Tern.Desktop.Services;
using Tern.Desktop.ViewModels;
using Tern.Filesystem;
using Tern.Workspaces;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private readonly CancellationTokenSource _gitCancellation = new();
    private readonly GitAwareness.StatusSession _gitStatusSession = new();
    private readonly Dictionary<string, string> _gitErrors = new(WorkspacePaths.Comparer);
    private readonly DispatcherTimer _gitTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer _gitSaveDebounce = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly Dictionary<string, GitScopeState> _gitApplied = new(WorkspacePaths.Comparer);
    private Dictionary<string, string>? _gitAppliedPlan;
    private int _gitTreeVersion;
    private int _gitAppliedTreeVersion = -1;
    private int _gitUnchangedPolls;
    private TimeSpan _gitBaseInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxGitPollInterval = TimeSpan.FromSeconds(60);
    private bool _readingGit;
    private bool _gitRefreshPending;
    private bool _gitStopped;
    private sealed record GitScopeState(GitSnapshot? Snapshot, string? Error);
    internal int GitTreeWalks { get; private set; }
    internal TimeSpan GitPollInterval => _gitTimer.Interval;
    internal bool GitPollingEnabled => _gitTimer.IsEnabled;
    internal Task GitRefreshWork { get; private set; } = Task.CompletedTask;
    private Func<string, CancellationToken, Task<GitSnapshot>>? _gitStatusReader;
    internal Func<string, CancellationToken, Task<GitSnapshot>> GitStatusReader
    {
        get => _gitStatusReader ?? _gitStatusSession.ReadAsync;
        set => _gitStatusReader = value;
    }
    internal void RequestGitRefresh() => RefreshGitMarkers();

    /// <summary>Coalesces refreshes after saves: a burst of saves triggers one Git read and resets the poll back-off.</summary>
    private void RequestGitRefreshAfterSave()
    {
        if (_windowClosed || _gitStopped) return;
        _gitSaveDebounce.Stop();
        _gitSaveDebounce.Start();
    }

    private void OnDocumentSavedForGit(object? sender, DocumentTab tab) => RequestGitRefreshAfterSave();

    internal void FlushGitSaveRefresh()
    {
        if (!_gitSaveDebounce.IsEnabled) return;
        _gitSaveDebounce.Stop();
        ResetGitBackoff();
        RefreshGitMarkers();
    }

    private void ResetGitBackoff()
    {
        _gitUnchangedPolls = 0;
        _gitTimer.Interval = _gitBaseInterval;
    }

    private void ConfigureGitAwareness()
    {
        _gitTimer.Tick += (_, _) => RefreshGitMarkers(replayIfBusy: false);
        _gitSaveDebounce.Tick += (_, _) => FlushGitSaveRefresh();
        _gitTimer.Start();
        PropertyChanged += (_, e) =>
        {
            if (e.Property != WindowStateProperty || _windowClosed) return;
            if (WindowState == WindowState.Minimized) _gitTimer.Stop();
            else { _gitTimer.Start(); RefreshGitMarkers(); }
        };
        Activated += (_, _) =>
        {
            _gitBaseInterval = TimeSpan.FromSeconds(5);
            ResetGitBackoff();
            if (WindowState != WindowState.Minimized) RefreshGitMarkers();
        };
        Deactivated += (_, _) =>
        {
            _gitBaseInterval = TimeSpan.FromSeconds(30);
            ResetGitBackoff();
        };
        _shell.DocumentSaved += OnDocumentSavedForGit;
        Closed += (_, _) => StopGitAwareness();
    }

    private void StopGitAwareness()
    {
        if (_gitStopped) return;
        _gitStopped = true;
        _shell.DocumentSaved -= OnDocumentSavedForGit;
        _gitTimer.Stop();
        _gitSaveDebounce.Stop();
        _gitCancellation.Cancel();
    }

    private void RefreshGitMarkers(bool replayIfBusy = true)
    {
        if (_windowClosed || WindowState == WindowState.Minimized) return;
        if (_shell.OpenWorkspaces.Count == 0) { _gitStatusSession.RetainScopes([]); return; }
        if (_readingGit)
        {
            _gitRefreshPending |= replayIfBusy;
            return;
        }
        _gitRefreshPending = false;
        _readingGit = true;
        GitRefreshWork = RefreshGitMarkersCoreAsync();
    }

    private bool GitStateUnchanged(IReadOnlyDictionary<string, string> plan, Dictionary<string, GitScopeState> current)
    {
        if (_gitAppliedPlan is null || _gitAppliedTreeVersion != _gitTreeVersion
            || _gitAppliedPlan.Count != plan.Count || _gitApplied.Count != current.Count) return false;
        foreach (var (root, scope) in plan)
            if (!_gitAppliedPlan.TryGetValue(root, out var applied) || !WorkspacePaths.PathsEqual(applied, scope)) return false;
        foreach (var (scope, state) in current)
        {
            if (!_gitApplied.TryGetValue(scope, out var previous) || previous.Error != state.Error) return false;
            if (state.Snapshot is null != previous.Snapshot is null) return false;
            if (state.Snapshot is not null && !SameSnapshot(previous.Snapshot!, state.Snapshot)) return false;
        }
        return true;
    }

    private static bool SameSnapshot(GitSnapshot left, GitSnapshot right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left.RepositoryRoot != right.RepositoryRoot || left.Files.Count != right.Files.Count) return false;
        foreach (var (path, state) in left.Files)
            if (!right.Files.TryGetValue(path, out var other) || other != state) return false;
        return true;
    }

    private async Task RefreshGitMarkersCoreAsync()
    {
        try
        {
            var workspaces = _shell.OpenWorkspaces.ToArray();
            var roots = workspaces.Select(workspace => workspace.Root).ToArray();
            var token = _gitCancellation.Token;
            var plan = await Task.Run(() => GitPollPlan.Create(roots, token), token);
            var scopes = plan.Values.Distinct(WorkspacePaths.Comparer).ToArray();
            _gitStatusSession.RetainScopes(scopes);
            foreach (var old in _gitErrors.Keys.Except(scopes, WorkspacePaths.Comparer).ToArray()) _gitErrors.Remove(old);
            var snapshots = new Dictionary<string, GitSnapshot>(WorkspacePaths.Comparer);
            var current = new Dictionary<string, GitScopeState>(WorkspacePaths.Comparer);
            foreach (var scope in scopes)
            {
                if (_windowClosed || WindowState == WindowState.Minimized) return;
                try
                {
                    snapshots[scope] = await GitStatusReader(scope, token);
                    _gitErrors.Remove(scope);
                    current[scope] = new GitScopeState(snapshots[scope], null);
                }
                catch (IOException ex)
                {
                    if (!_gitErrors.TryGetValue(scope, out var previous) || previous != ex.Message)
                        _shell.SetStatus("Git markers unavailable: " + _shell.PlainProblem(ex), StatusSeverity.Warning);
                    _gitErrors[scope] = ex.Message;
                    current[scope] = new GitScopeState(null, ex.Message);
                }
            }
            if (_windowClosed || WindowState == WindowState.Minimized) return;
            if (GitStateUnchanged(plan, current))
            {
                if (++_gitUnchangedPolls >= 3 && _gitTimer.Interval < MaxGitPollInterval)
                    _gitTimer.Interval = TimeSpan.FromTicks(Math.Min(MaxGitPollInterval.Ticks, _gitTimer.Interval.Ticks * 2));
                return;
            }
            ResetGitBackoff();
            GitTreeWalks++;
            var live = workspaces.Where(_shell.OpenWorkspaces.Contains).OrderByDescending(workspace => workspace.Root.Length).ToArray();
            foreach (var row in _treeRoots.SelectMany(root => root.Flatten()).Where(row => !row.IsDirectory))
            {
                var owner = live.FirstOrDefault(workspace => workspace.IsInside(row.FullPath));
                if (owner is null) continue;
                var inRepository = plan.TryGetValue(WorkspacePaths.Normalize(owner.Root), out var scope);
                if (row.IsInGitRepository != inRepository) row.IsInGitRepository = inRepository;
                if (!inRepository) continue;
                var value = snapshots.TryGetValue(scope!, out var snapshot)
                    ? snapshot.Files.TryGetValue(row.FullPath, out var state)
                        ? state switch
                        {
                            GitFileState.Untracked => TreeRow.GitUntracked,
                            GitFileState.Added => TreeRow.GitAdded,
                            GitFileState.Deleted => TreeRow.GitDeleted,
                            _ => TreeRow.GitModified,
                        } : ""
                    : _gitErrors.ContainsKey(scope!) ? Tern.Desktop.ViewModels.TreeRow.GitUnavailable : row.GitState;
                if (row.GitState != value) row.GitState = value;
            }
            _gitApplied.Clear();
            foreach (var (scope, state) in current) _gitApplied[scope] = state;
            _gitAppliedPlan = new Dictionary<string, string>(plan, WorkspacePaths.Comparer);
            _gitAppliedTreeVersion = _gitTreeVersion;
        }
        catch (OperationCanceledException) when (_gitCancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_windowClosed) _shell.ReportUnexpectedError("refresh Git markers", ex);
        }
        finally
        {
            _readingGit = false;
            if (_gitRefreshPending && !_windowClosed && WindowState != WindowState.Minimized)
            {
                _gitRefreshPending = false;
                Dispatcher.UIThread.Post(() => RefreshGitMarkers(replayIfBusy: false), DispatcherPriority.Background);
            }
        }
    }

    private async Task ShowGitDiffAsync()
    {
        if (_shown is { FilePath: not null } tab) await ShowGitReviewAsync(tab);
    }

    private async void OnLibraryGitHistoryClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _libraryRightPress = false;
        await ShowGitReviewAsync((sender as Control)?.DataContext);
    }

    private async Task ShowGitReviewAsync(object? context)
    {
        var path = context switch
        {
            DocumentTab { FilePath: { } file } tab when _shell.Tabs.Contains(tab) => file,
            TreeRow { IsDirectory: false, IsOnlineOnly: false } row => row.FullPath,
            SideRow { CanReviewGit: true, Path: { } file } => file,
            _ => null
        };
        if (path is null) return;
        try
        {
            var tab = context as DocumentTab;
            if (tab is null && _shown?.FilePath is { } shownPath && WorkspacePaths.PathsEqual(shownPath, path)) tab = _shown;
            tab ??= await _shell.FindOpenTabAsync(path);
            if (_windowClosed) return;
            string current;
            string label;
            if (tab is not null && _shell.Tabs.Contains(tab))
            {
                current = tab.CurrentText;
                label = "Open Source snapshot, including unsaved edits";
            }
            else
            {
                var loaded = await Task.Run(async () =>
                {
                    if (CloudFiles.IsOnlineOnly(path))
                        throw new IOException("This file is online-only. Make it available locally before comparing it.");
                    return await new DocumentFileService().LoadAsync(path, cancellationToken: _gitCancellation.Token).ConfigureAwait(false);
                }, _gitCancellation.Token);
                if (loaded.ShouldOpenReadOnly)
                    throw new IOException("The current file is binary or its text encoding cannot be determined safely.");
                current = loaded.Text;
                label = "File on disk when comparison opened";
            }
            if (_windowClosed) return;
            await new GitHistoryWindow(path, current, label).ShowDialog(this);
        }
        catch (OperationCanceledException) when (_gitCancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            if (!_windowClosed)
                _shell.SetStatus("Git review unavailable: " + _shell.PlainProblem(ex), StatusSeverity.Warning);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_windowClosed) _shell.ReportUnexpectedError("review Git history or changes", ex);
        }
    }
}
