using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Collections.ObjectModel;
using Tern.App.Documents;
using Tern.App.Panels;
using Tern.App.Presentation;
using Tern.App.Shell;
using Tern.Desktop.Services;
using Tern.Desktop.ViewModels;
using Tern.Domain.Text;
using Tern.Markdown;
using Tern.Search;
using Tern.Workspaces;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private string _nav = "Files";
    private string _lastSearch = string.Empty;
    private WorkspaceSession? _sidebarSearchWorkspace;
    private string? _sidebarSearchPolicyBlock;
    private string? _sidebarSearchPolicyRevision;
    private string? _sidebarSearchQuery;
    private int _sidebarSearchOffset;
    private SearchRevision? _sidebarSearchRevision;
    private SearchPage? _sidebarSearchPage;
    private int _sidebarSearchPageSize;
    private IReadOnlyList<SideRow> _sidebarSearchRows = [];
    private CancellationTokenSource? _sidebarSearchCancellation;
    private long _sidebarSearchGeneration;
    private int _sidebarSearchRequestedOffset;
    private readonly ObservableCollection<TreeRow> _treeRoots = [];
    private readonly Dictionary<string, List<TreeRow>> _treeFileRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly ObservableCollection<SideRow> _outsideLibraryRows = [];
    private readonly HashSet<TreeRow> _observedTreeDirectories = [];
    private bool _treePresentationPending;
    private bool _inspectorRefreshPending;
    private IReadOnlyList<OutlineItem> _outline = [];
    private LinkRowView[] _documentLinks = [];
    private Tern.App.Documents.DocumentTab? _linksOwner;
    private string? _linksSourcePath;
    private LinkRowView? _selectedLink;
    private bool _updatingLinkList;
    private bool _linkSelectionInvalidated;
    private int _taskScanGeneration;
    private int _tasksOpen;
    private WorkspaceSession? _tasksWorkspace;
    private CancellationTokenSource? _activeTaskScan;
    private bool _tasksStale;
    private bool _tasksIncomplete;
    private int _tasksUnverified;
    private string? _taskError;
    private string? _observedTaskPolicyBlock;
    private MarkdownProfile? _taskProfile;
    private readonly HashSet<Tern.App.Shell.WorkspaceSession> _observedWorkspaces = [];
    private readonly Dictionary<WorkspaceSession, LinkHealthState> _linkHealth = [];

    private sealed class LinkHealthState(WorkspaceSession workspace)
    {
        public WorkspaceSession Workspace { get; } = workspace;
        public WorkspaceLinkHealth? Result { get; set; }
        public string? Error { get; set; }
        public DateTime CheckedUtc { get; set; }
        public long Generation { get; set; }
        public CancellationTokenSource? Cancellation { get; set; }
        public Task Work { get; set; } = Task.CompletedTask;
    }

    private void OnWorkspaceFilesChanged(object? sender, WorkspaceChangeSet e) => Dispatcher.UIThread.Post(async () =>
    {
        if (_windowClosed) return;
        try
        {
            if (sender is WorkspaceSession workspace) InvalidateLinkHealth(workspace);
            RefreshWorkspace();
            if ((_pickerTracksWorkspaceFiles || e.RescanRequired) && ReferenceEquals(sender, _pickerSearchWorkspace)
                && _pickerSearchWorkspace?.PolicyBlockReason is null && _picker is not null
                && IsOverlayOpen && OverlayLayer.Children.Contains(_picker))
                _picker.RefreshResults();
            if (ReferenceEquals(sender, _shell.Workspace)) ScheduleTaskRefresh();
            await _shell.OfferFollowForMovedFilesAsync(e);
            if (!_windowClosed) await CheckExternalChangesAsync();
        }
        catch (Exception ex)
        { if (!_windowClosed) _shell.ReportUnexpectedError("check moved workspace files", ex); }
    });
    private void OnWorkspaceGraphChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(() =>
    {
        if (_windowClosed) return;
        if (sender is WorkspaceSession workspace) InvalidateLinkHealth(workspace);
        RefreshPanels();
        UpdateBadges();
        if (_nav is "Backlinks" or "Broken" or "Tags" or "Graph") ShowNav(_nav);
    });

    internal string ActiveNav => _nav;
    internal Task SidebarSearchWork { get; private set; } = Task.CompletedTask;

    private async void OnRestoreLibraryClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_focusMode) ToggleFocusMode();
        _shell.Settings.SidebarVisible = true;
        _libraryForcedOpen = true;
        _preferredPane = ResponsivePane.Library;
        ApplySettings();
        // Focusing a TreeView restores its selected descendant and expands collapsed ancestors.
        // Enter the restored panel at its visible header so every section keeps the user's expansion state.
        if (Sidebar.IsVisible) WorkspaceAddButton.Focus();
        else _shell.StatusMessage = "Not enough room for Library. Enlarge the window or hide another pane.";
        await _shell.SaveSettingsAsync();
    }

    private async void OnRestoreInspectorClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_focusMode) ToggleFocusMode();
        var saving = SetInspectorVisibilityAsync(true);
        if (RightPanel.IsVisible) InspectorContent.Focus();
        await saving;
    }

    private void OnWorkspaceProblemReported(object? sender, string reason) { if (!_windowClosed) RefreshWorkspace(); }

    private void OnWorkspaceContentStatusChanged(object? sender, EventArgs e)
    {
        if (_windowClosed || sender is not WorkspaceSession workspace) return;
        if (ReferenceEquals(workspace, _sidebarSearchWorkspace) && _sidebarSearchPolicyBlock != workspace.PolicyBlockReason)
        {
            _sidebarSearchPolicyBlock = workspace.PolicyBlockReason;
            if (_nav == "Search")
            {
                if (_sidebarSearchPolicyBlock is { } blocked) SuspendSidebarSearch(blocked);
                else StartSidebarSearch();
            }
        }
        if (ReferenceEquals(workspace, _tasksWorkspace) && _observedTaskPolicyBlock != workspace.PolicyBlockReason)
        {
            _observedTaskPolicyBlock = workspace.PolicyBlockReason;
            InvalidateLinkHealth(workspace);
            ScheduleTaskRefresh();
        }
        // Runs repeatedly during indexing, so follow the path to the section instead of walking every file.
        foreach (var root in _treeRoots)
            if (FindDirectoryRow(root, workspace.Root) is { IsSection: true } row) UpdateContentStatus(row, workspace);
        if (_picker is not null && IsOverlayOpen && OverlayLayer.Children.Contains(_picker)
            && ReferenceEquals(workspace, _shell.Workspace))
        {
            _picker.RefreshScopeStatus();
            if (ReferenceEquals(workspace, _pickerSearchWorkspace))
            {
                var state = PickerContentState(workspace);
                if (state != _pickerSearchContentState)
                {
                    _pickerSearchContentState = state;
                    if (state.PolicyBlock is { } blocked) _picker.SuspendResults(blocked);
                    else if (!state.Preparing) _picker.RefreshResults();
                }
            }
        }
    }

    private static (bool Preparing, WorkspaceContentReadiness Readiness, bool Available, int Incomplete, string? PolicyBlock) PickerContentState(WorkspaceSession workspace) =>
        (workspace.IsPreparingContent, workspace.ContentReadiness, workspace.IsContentAvailable, workspace.IncompleteDocumentCount, workspace.PolicyBlockReason);

    private static TreeRow? FindDirectoryRow(TreeRow row, string path)
    {
        if (WorkspacePaths.PathsEqual(row.FullPath, path)) return row;
        if (!WorkspacePaths.IsSameOrUnder(row.FullPath, path)) return null;
        foreach (var child in row.Children)
            if (child.IsDirectory && FindDirectoryRow(child, path) is { } found) return found;
        return null;
    }

    /// <summary>Shows Files as soon as the tree is ready; indexing continues in the background and never pulls the user back.</summary>
    private async Task<bool> OpenThenShowFilesAsync(Func<Action, Task<bool>> open)
    {
        var shown = false;
        var opened = await open(() =>
        {
            shown = true;
            Dispatcher.UIThread.Post(async () => { if (!_windowClosed) await ShowNavAsync("Files"); });
        });
        if (opened && !shown && !_windowClosed) await ShowNavAsync("Files");
        return opened;
    }

    private static void UpdateContentStatus(TreeRow row, WorkspaceSession workspace)
    {
        row.IsPreparingContent = workspace.IsPreparingContent;
        row.IsContentProgressIndeterminate = workspace.ContentProgress is not { Total: > 0 };
        row.ContentProgressFraction = workspace.ContentProgress is { Total: > 0 } p ? Math.Clamp((double)p.Processed / p.Total, 0, 1) : 0;
        if (workspace.IsPreparingContent || !workspace.IsContentReady) row.SectionNotice = workspace.ContentStatus;
        else if (workspace.UpdatesPausedReason is null) row.SectionNotice = workspace.Snapshot.Warnings.Count > 0
            ? $"{workspace.Snapshot.Warnings.Count} unavailable item(s). " + string.Join(" ", workspace.Notices)
            : string.Empty;
    }

    private void OnCancelWorkspacePreparationClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Control { DataContext: TreeRow row })
            _shell.OpenWorkspaces.FirstOrDefault(w => WorkspacePaths.PathsEqual(w.Root, row.FullPath))?.CancelContentPreparation();
    }

    private void RefreshWorkspace()
    {
        var workspace = _shell.Workspace;
        if (!ReferenceEquals(_tasksWorkspace, workspace))
        {
            _activeTaskScan?.Cancel();
            _taskScanGeneration++;
            _tasksWorkspace = workspace;
            _tasks = [];
            _tasksOpen = 0;
            _tasksIncomplete = false;
            _tasksUnverified = 0;
            _taskError = null;
            _observedTaskPolicyBlock = workspace?.PolicyBlockReason;
            _taskProfile = null;
            _tasksStale = workspace is not null;
            if (workspace is not null) ScheduleTaskRefresh();
        }
        foreach (var old in _linkHealth.Keys.Where(item => !_shell.OpenWorkspaces.Contains(item)).ToArray())
        {
            _linkHealth[old].Cancellation?.Cancel();
            _linkHealth.Remove(old);
        }
        foreach (var old in _observedWorkspaces.Where(w => !_shell.OpenWorkspaces.Contains(w)).ToArray())
        {
            old.FilesChanged -= OnWorkspaceFilesChanged;
            old.GraphChanged -= OnWorkspaceGraphChanged;
            old.ProblemReported -= OnWorkspaceProblemReported;
            old.ContentStatusChanged -= OnWorkspaceContentStatusChanged;
            _observedWorkspaces.Remove(old);
        }
        foreach (var current in _shell.OpenWorkspaces)
            if (_observedWorkspaces.Add(current)) { current.FilesChanged += OnWorkspaceFilesChanged; current.GraphChanged += OnWorkspaceGraphChanged; current.ProblemReported += OnWorkspaceProblemReported; current.ContentStatusChanged += OnWorkspaceContentStatusChanged; }
        _syncingWorkspaces = true;
        WorkspaceSelector.ItemsSource = _shell.OpenWorkspaces.ToArray();
        WorkspaceSelector.SelectedItem = workspace;
        WorkspaceSelector.IsVisible = false;
        _syncingWorkspaces = false;

        BuildTree();
        SidebarTitle.Text = "LIBRARY";
        WorkspaceCard.IsVisible = false;
        WorkspaceTitle.Text = workspace is null ? string.Empty : (workspace.IsNamedWorkspace ? "Workspace · " : "Folder · ") + workspace.Name + (workspace.IsPrivate ? " · Private" : "");
        WorkspaceLocation.Text = workspace?.Root ?? string.Empty;
        WorkspaceCount.Text = workspace is null ? string.Empty : $"{workspace.Snapshot.Files.Count:N0} documents · {_shell.OpenWorkspaces.Count(w => w.IsNamedWorkspace)} workspace(s) open";
        if (workspace?.Snapshot.Warnings.Count > 0) WorkspaceCount.Text += $" · {workspace.Snapshot.Warnings.Count} unavailable item(s)";
        ToolTip.SetTip(WorkspaceCount, workspace is null ? null : string.Join(Environment.NewLine, workspace.Notices));
        ToolTip.SetTip(WorkspaceLocation, workspace?.Root);
        ToolTip.SetTip(WorkspaceTitle, workspace?.Root);
        Avalonia.Controls.ToolTip.SetTip(SidebarTitle, workspace?.Root);
        UpdateBadges();
        RefreshSavedSearches();
        ShowNav(_nav);
        UpdateChrome();
        RefreshDocumentWorkspaceContext();
    }

    private void BuildTree()
    {
        if (_shell.OpenWorkspaces.Count == 0)
        {
            _treeRoots.Clear();
            _treeFileRows.Clear();
            RefreshTreePresentation();
            FileTree.ItemsSource = null;
            return;
        }

        var expanded = _treeRoots.SelectMany(r => r.Flatten()).GroupBy(r => r.FullPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().IsExpanded, StringComparer.OrdinalIgnoreCase);
        var namedRoots = _shell.OpenWorkspaces.Where(w => w.IsNamedWorkspace).Select(w => w.Root).ToHashSet(WorkspacePaths.Comparer);
        static bool ContainsDirectory(FileTreeNode node, string path) => WorkspacePaths.PathsEqual(node.FullPath, path)
            || node.Children.Any(child => child.IsDirectory && ContainsDirectory(child, path));
        var top = _shell.OpenWorkspaces.Where(w => !_shell.OpenWorkspaces.Any(parent => parent != w && parent.IsInside(w.Root)
            && ContainsDirectory(parent.Snapshot.Tree, w.Root))).ToArray();
        var previous = _treeRoots.ToDictionary(row => row.FullPath, WorkspacePaths.Comparer);
        var roots = top.OrderByDescending(w => w.IsNamedWorkspace)
            .Select(w => TreeRow.Reconcile(previous.GetValueOrDefault(w.Root), w.Snapshot.Tree,
                workspaceRoot: w.IsNamedWorkspace, namedRoots, rootSection: true)).ToArray();
        TreeRow.Synchronize(_treeRoots, roots);
        _treeFileRows.Clear();
        foreach (var row in _treeRoots.SelectMany(root => root.Flatten()).Where(row => !row.IsDirectory))
        {
            if (!_treeFileRows.TryGetValue(row.FullPath, out var matching)) _treeFileRows.Add(row.FullPath, matching = []);
            matching.Add(row);
        }
        foreach (var row in _treeRoots.SelectMany(r => r.Flatten())) row.IsExpanded = expanded.TryGetValue(row.FullPath, out var value) ? value : row.IsWorkspace || top.Any(w => WorkspacePaths.PathsEqual(w.Root, row.FullPath));
        foreach (var row in _treeRoots.SelectMany(r => r.Flatten()).Where(r => r.IsSection))
        {
            var owner = _shell.OpenWorkspaces.FirstOrDefault(w => WorkspacePaths.PathsEqual(w.Root, row.FullPath));
            row.IsSectionOpen = owner is not null;
            row.IsSelected = ReferenceEquals(owner, _shell.Workspace);
            if (owner?.UpdatesPausedReason is { } paused) row.SectionNotice = paused + " · Use Rescan in the banner to resume.";
            else if (owner?.Snapshot.Warnings.Count > 0) row.SectionNotice = $"{owner.Snapshot.Warnings.Count} unavailable item(s). " + string.Join(" ", owner.Notices);
            else if (owner is null && row.IsWorkspace) row.SectionNotice = "Workspace not open. Select its name to open it.";
            if (owner is not null) UpdateContentStatus(row, owner);
            if (owner?.IsPrivate == true) row.SectionNotice = "Private · no History or recovery copies · search stays in memory" +
                (row.SectionNotice.Length > 0 ? " · " + row.SectionNotice : "");
        }
        static void MarkPromotable(TreeRow row, bool insideWorkspace)
        {
            insideWorkspace |= row.IsWorkspace;
            row.CanPromote = row.IsDirectory && !insideWorkspace;
            foreach (var child in row.Children) MarkPromotable(child, insideWorkspace);
        }
        foreach (var root in _treeRoots) MarkPromotable(root, false);
        RefreshTreePresentation();
        FileTree.ItemsSource = _treeRoots;
        RefreshTreeDirtyState();
        _gitTreeVersion++;
        RefreshGitMarkers();
    }

    private void RefreshTreePresentation()
    {
        var directories = _treeRoots.SelectMany(row => row.Flatten()).Where(row => row.IsDirectory).ToHashSet();
        foreach (var removed in _observedTreeDirectories.Except(directories).ToArray())
        {
            removed.PropertyChanged -= OnTreeDirectoryChanged;
            _observedTreeDirectories.Remove(removed);
        }
        foreach (var directory in directories)
            if (_observedTreeDirectories.Add(directory)) directory.PropertyChanged += OnTreeDirectoryChanged;
        QueueTreePresentation();
    }

    private void OnTreeDirectoryChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TreeRow.IsExpanded)) QueueTreePresentation();
    }

    private void QueueTreePresentation()
    {
        if (_windowClosed || _treePresentationPending || !_observedTreeDirectories.Any(row => row.IsLoadingChildren)) return;
        _treePresentationPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _treePresentationPending = false;
            if (_windowClosed) return;
            // One bounded realization batch per dispatcher turn lets input outrank large trees.
            _observedTreeDirectories.FirstOrDefault(row => row.IsLoadingChildren)?.PresentNextChildren();
            QueueTreePresentation();
        }, DispatcherPriority.Background);
    }

    internal void RefreshLibraryContents()
    {
        RefreshWorkspace();
    }

    private void RevealOpenedWorkspacePath()
    {
        if (_shell.WorkspaceRevealPath is not { } path) return;
        foreach (var row in _treeRoots.SelectMany(root => root.Flatten()).Where(row => row.IsDirectory && WorkspacePaths.IsSameOrUnder(row.FullPath, path)))
            row.IsExpanded = true;
    }

    private void OnWorkspaceSectionToggleClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Control { DataContext: TreeRow row }) row.IsExpanded = !row.IsExpanded;
    }

    private async void OnWorkspaceSectionSelectClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Control { DataContext: TreeRow row }) return;
        if (row.IsWorkspace) await _shell.OpenWorkspaceAsync(row.FullPath);
        else if (_shell.OpenWorkspaces.FirstOrDefault(w => WorkspacePaths.PathsEqual(w.Root, row.FullPath)) is { } owner)
            _shell.SelectWorkspace(owner);
    }

    private async void OnWorkspaceSectionCloseClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Control { DataContext: TreeRow row }) return;
        RememberCurrentDocumentView();
        if (_shell.OpenWorkspaces.FirstOrDefault(w => WorkspacePaths.PathsEqual(w.Root, row.FullPath)) is { } owner)
            await _shell.CloseWorkspaceAsync(owner);
    }

    private void RefreshTreeDirtyState()
    {
        var open = _shell.Tabs.Where(t => t.FilePath is not null).Select(t => t.FilePath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dirty = _shell.Tabs.Where(t => t.IsDirty && t.FilePath is not null).Select(t => t.FilePath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changed = _shell.Tabs.Where(t => t.IsChangedOnDisk && t.FilePath is not null).Select(t => t.FilePath!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var row in _treeRoots.SelectMany(r => r.Flatten()))
        {
            ObserveUiRefresh?.Invoke(UiRefreshMetric.TreeRow);
            row.IsDirty = !row.IsDirectory && dirty.Contains(row.FullPath);
            row.IsChangedOnDisk = !row.IsDirectory && changed.Contains(row.FullPath);
            row.IsOpen = !row.IsDirectory && open.Contains(row.FullPath);
            row.IsActive = !row.IsDirectory && string.Equals(_shown?.FilePath, row.FullPath, StringComparison.OrdinalIgnoreCase);
        }
        if (_nav == "Files") RefreshOutsideLibrary();
    }

    private void RefreshTreeDirtyState(Tern.App.Documents.DocumentTab tab)
    {
        if (tab.FilePath is { } path) RefreshTreeRowsForPath(path);
        if (_nav == "Files" && (tab.FilePath is null || _shell.WorkspaceForPath(tab.FilePath) is null))
            RefreshOutsideLibrary();
    }

    /// <summary>Updates only the rows for a tab whose file path changed, instead of walking the whole tree.</summary>
    private void RefreshTreeDirtyStateForPathChange(string? previousPath, string? currentPath)
    {
        if (previousPath is not null) RefreshTreeRowsForPath(previousPath);
        if (currentPath is not null && !string.Equals(previousPath, currentPath, StringComparison.OrdinalIgnoreCase)) RefreshTreeRowsForPath(currentPath);
        if (_nav == "Files") RefreshOutsideLibrary();
    }

    private void RefreshTreeRowsForPath(string path)
    {
        if (!_treeFileRows.TryGetValue(path, out var rows)) return;
        var matching = _shell.Tabs.Where(item => string.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var row in rows)
        {
            ObserveUiRefresh?.Invoke(UiRefreshMetric.TreeRow);
            row.IsDirty = matching.Any(item => item.IsDirty);
            row.IsChangedOnDisk = matching.Any(item => item.IsChangedOnDisk);
            row.IsOpen = matching.Length > 0;
            row.IsActive = string.Equals(_shown?.FilePath, path, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void UpdateBadges()
    {
        var state = _shell.Workspace is { } current ? EnsureLinkHealth(current) : null;
        var broken = state?.Result?.BrokenLinks.Count ?? 0;
        BrokenBadge.IsVisible = state is not null && (state.Result is null || broken > 0);
        BrokenBadgeText.Text = state?.Error is not null ? "?" : state is not null && state.Result is null ? "…" : broken.ToString(System.Globalization.CultureInfo.CurrentCulture);
        ToolTip.SetTip(BrokenBadge, state?.Error is not null ? "Link checks are unavailable: " + state.Error
            : state is not null && state.Result is null ? "Checking workspace links" : $"{broken} broken workspace links");
        TasksBadge.IsVisible = _tasksWorkspace is not null && (_tasksOpen > 0 || _tasksStale || _tasksIncomplete || _tasksUnverified > 0);
        TasksBadgeText.Text = _tasksStale ? "…" : _tasksOpen.ToString(System.Globalization.CultureInfo.CurrentCulture)
            + (_tasksIncomplete || _tasksUnverified > 0 ? "+" : "");
        ToolTip.SetTip(TasksBadge, _taskError is not null ? _taskError
            : _tasksStale ? "Updating workspace tasks"
            : _tasksIncomplete || _tasksUnverified > 0
                ? $"{_tasksOpen} open tasks found; some notes are unavailable or could not be verified."
                : $"{_tasksOpen} open workspace tasks");
    }

    private LinkHealthState EnsureLinkHealth(WorkspaceSession workspace)
    {
        if (!_linkHealth.TryGetValue(workspace, out var state))
        {
            state = new LinkHealthState(workspace);
            _linkHealth.Add(workspace, state);
        }
        if (state.Result is not null && DateTime.UtcNow - state.CheckedUtc > TimeSpan.FromSeconds(10))
            InvalidateLinkHealth(workspace);
        if (state.Result is null && state.Error is null && state.Work.IsCompleted && !_windowClosed)
            state.Work = RunLinkHealthAsync(state);
        return state;
    }

    private void InvalidateLinkHealth(WorkspaceSession? workspace = null)
    {
        foreach (var state in _linkHealth.Values.Where(state => workspace is null || ReferenceEquals(state.Workspace, workspace)))
        {
            state.Generation++;
            state.Result = null;
            state.Error = null;
            state.Cancellation?.Cancel();
            if (state.Work.IsCompleted && !_windowClosed) state.Work = RunLinkHealthAsync(state);
        }
    }

    private async Task RunLinkHealthAsync(LinkHealthState state)
    {
        await Task.Yield();
        while (!_windowClosed && _linkHealth.TryGetValue(state.Workspace, out var current) && ReferenceEquals(current, state))
        {
            if (state.Workspace.PolicyBlockReason is { } problem)
            {
                state.Error = problem;
                RefreshPanels();
                return;
            }
            var generation = state.Generation;
            using var cancellation = new CancellationTokenSource();
            state.Cancellation = cancellation;
            try
            {
                var result = await _shell.GetWorkspaceLinkHealthAsync(state.Workspace, cancellation.Token);
                if (!_windowClosed && state.Generation == generation && _linkHealth.TryGetValue(state.Workspace, out current)
                    && ReferenceEquals(current, state) && _shell.OpenWorkspaces.Contains(state.Workspace))
                {
                    state.Result = result;
                    state.CheckedUtc = DateTime.UtcNow;
                    RefreshPanels();
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (InvalidOperationException) when (state.Workspace.PolicyBlockReason is not null)
            {
                if (!_windowClosed && state.Generation == generation && _linkHealth.TryGetValue(state.Workspace, out current)
                    && ReferenceEquals(current, state))
                {
                    state.Error = state.Workspace.PolicyBlockReason;
                    RefreshPanels();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (!_windowClosed && state.Generation == generation && _linkHealth.TryGetValue(state.Workspace, out current)
                    && ReferenceEquals(current, state))
                {
                    state.Error = Tern.App.Shell.UserProblem.Plain(ex);
                    _shell.ReportUnexpectedError("check workspace links", ex);
                    RefreshPanels();
                }
            }
            finally { if (ReferenceEquals(state.Cancellation, cancellation)) state.Cancellation = null; }
            if (state.Generation == generation) return;
        }
    }

    internal Task LinkHealthWork(WorkspaceSession workspace) => EnsureLinkHealth(workspace).Work;

    private void StopLinkHealth()
    {
        foreach (var state in _linkHealth.Values) state.Cancellation?.Cancel();
        _linkHealth.Clear();
    }

    private async Task ScanTasksAsync(CancellationToken cancellationToken = default)
    {
        var generation = ++_taskScanGeneration;
        var workspace = _shell.Workspace;
        _activeTaskScan?.Cancel();
        if (workspace is null)
        {
            _tasksOpen = 0;
            _tasks = [];
            _tasksStale = false;
            _taskError = null;
            return;
        }

        using var scan = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _activeTaskScan = scan;
        _tasksStale = true;
        var snapshot = workspace.Snapshot;
        var profile = _shell.Settings.DefaultProfile;
        var selected = SelectTaskBuffers(workspace);
        var buffers = selected.ToDictionary(pair => pair.Key, pair =>
        {
            var tab = pair.Value.Tab;
            var analysis = tab.AnalysisRevision == tab.Session.Revision && tab.Analysis?.Profile == profile ? tab.Analysis : null;
            return new TaskBufferSnapshot(tab.Session.Id, pair.Value.TextRevision, tab.Session.Buffer.Length,
                pair.Value.IsDirty, tab.Session.Buffer.CaptureTextSnapshot(), analysis)
            { PendingAnalysis = tab.CaptureAnalysisSnapshot(profile) };
        }, WorkspacePaths.Comparer);
        try
        {
            var result = await Task.Run(() => workspace.Tasks.ScanAsync(snapshot.Files, profile, buffers, scan.Token), scan.Token);
            if (_windowClosed || scan.IsCancellationRequested || generation != _taskScanGeneration
                || !ReferenceEquals(workspace, _shell.Workspace) || !_shell.OpenWorkspaces.Contains(workspace)) return;
            if (result.Error is { } problem)
            {
                _tasks = [];
                _tasksOpen = 0;
                _tasksIncomplete = true;
                _tasksUnverified = 0;
                _taskError = problem;
                _tasksStale = false;
                UpdateBadges();
                return;
            }
            if (!result.IsCurrent || result.Generation != workspace.Tasks.Generation
                || !ReferenceEquals(snapshot, workspace.Snapshot) || profile != _shell.Settings.DefaultProfile
                || !SameTaskBuffers(selected, SelectTaskBuffers(workspace)))
            {
                ScheduleTaskRefresh();
                return;
            }

            _tasks = result.Entries;
            _tasksOpen = TaskIndex.OpenCount(result.Entries);
            _tasksIncomplete = !snapshot.IsComplete || result.UnavailableFiles > 0;
            _tasksUnverified = result.UnverifiedFiles;
            _taskError = null;
            _taskProfile = profile;
            _tasksStale = false;
            UpdateBadges();
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested || _windowClosed
            || !ReferenceEquals(workspace, _shell.Workspace) || !_shell.OpenWorkspaces.Contains(workspace)) { }
        finally
        {
            if (ReferenceEquals(_activeTaskScan, scan)) _activeTaskScan = null;
        }
    }

    private sealed record TaskBufferSelection(DocumentTab Tab, long TextRevision, bool IsDirty);

    private Dictionary<string, TaskBufferSelection> SelectTaskBuffers(WorkspaceSession workspace) =>
        _shell.Tabs.Where(tab => !tab.IsContentPending && tab.FilePath is { } path && workspace.IsInside(path))
            .GroupBy(tab => tab.FilePath!, WorkspacePaths.Comparer)
            .ToDictionary(group => group.Key, group =>
            {
                var tab = group.OrderByDescending(item => item.IsDirty)
                    .ThenByDescending(item => ReferenceEquals(item, _shell.ActiveTab)).First();
                return new TaskBufferSelection(tab, tab.Session.TextRevision, tab.IsDirty);
            }, WorkspacePaths.Comparer);

    private static bool SameTaskBuffers(Dictionary<string, TaskBufferSelection> before, Dictionary<string, TaskBufferSelection> after) =>
        before.Count == after.Count && before.All(pair => after.TryGetValue(pair.Key, out var current)
            && ReferenceEquals(pair.Value.Tab, current.Tab)
            && pair.Value.TextRevision == current.TextRevision && pair.Value.IsDirty == current.IsDirty);

    private IReadOnlyList<TaskEntry> _tasks = [];

    private void OnTaskFilterChanged(object? sender, RoutedEventArgs e)
    {
        TaskOpen.IsChecked = ReferenceEquals(sender, TaskOpen);
        TaskDone.IsChecked = ReferenceEquals(sender, TaskDone);
        TaskAll.IsChecked = ReferenceEquals(sender, TaskAll);
        if (_nav == "Tasks" && SideList is not null) SideList.ItemsSource = RowsFor("Tasks");
    }

    internal async Task ShowNavAsync(string nav)
    {
        if (nav is "Files" or "Recent") InvalidateRecentHints();
        if (nav == "Tasks")
        {
            _taskRefreshCancellation?.Cancel();
            ShowNav(nav);
            await ScanTasksAsync();
            if (!_windowClosed && _nav == "Tasks") RefreshTaskRows();
            return;
        }
        if (nav == "Mentions")
        {
            await ShowUnlinkedMentionsAsync();
            return;
        }

        ShowNav(nav);
    }

    private void ShowNav(string nav)
    {
        if (nav != _nav) _resultActivationCancellation?.Cancel();
        if (nav != "Mentions") _mentionCancellation?.Cancel();
        if (nav != "Search")
        {
            CancelSidebarSearch();
            SideList.IsEnabled = true;
        }
        if (nav != _nav && nav is "Files" or "Recent") InvalidateRecentHints();
        _nav = nav;
        TreeExpansionActions.IsVisible = nav == "Files";
        TaskFilterBar.IsVisible = nav == "Tasks";
        UpdateTaskScope();
        NavRecent.IsChecked = nav == "Recent";
        NavSearch.IsChecked = nav == "Search";
        NavTags.IsChecked = nav == "Tags";
        NavFiles.IsChecked = nav == "Files";
        NavBacklinks.IsChecked = nav == "Backlinks";
        NavBroken.IsChecked = nav == "Broken";
        NavTasks.IsChecked = nav == "Tasks";

        var showTree = nav == "Files" && _shell.OpenWorkspaces.Count > 0;
        FileTree.IsVisible = showTree;
        LibraryContent.RowDefinitions[0].Height = nav == "Files" && !showTree ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        LibraryContent.RowDefinitions[2].Height = nav == "Files" && !showTree ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        Grid.SetRow(SideList, nav == "Files" ? 2 : 0);
        Grid.SetRowSpan(SideList, nav is "Files" or "Search" ? 1 : 3);
        SideList.MaxHeight = showTree ? 220 : double.PositiveInfinity;
        OutsideLibraryHeader.IsVisible = false;
        NoWorkspaceText.IsVisible = false;
        SearchPageControls.IsVisible = nav == "Search";
        if (nav == "Files")
        {
            RefreshOutsideLibrary();
            return;
        }

        SideList.IsVisible = true;
        if (nav == "Search")
        {
            StartSidebarSearch();
            return;
        }
        SideList.ItemsSource = RowsFor(nav);
    }

    private IReadOnlyList<SideRow> RowsFor(string nav)
    {
        var workspace = _shell.Workspace;
        switch (nav)
        {
            case "Recent":
                return FileReferenceRows(includeWorkspaces: true).Select(row => row with { IsRecentEntry = true }).ToArray();
            case "Backlinks":
                if (workspace is null || _shown?.FilePath is not { } current)
                {
                    return [];
                }

                return [.. workspace.Graph.GetBacklinks(current).Select(b => new SideRow(Path.GetFileName(b.SourcePath), $"line {b.Line}: {b.Context}", b.SourcePath, b.Line))];
            case "Broken":
                return workspace is null
                    ? []
                    : BrokenLinkRows(EnsureLinkHealth(workspace));
            case "Tasks":
                return TaskRows();
            case "Tags":
                return workspace is null ? [] : KnowledgeNavigation.Tags(workspace.Graph)
                    .Select(tag => new SideRow("#" + tag.Name, $"{tag.Documents} document(s)", null, 0)
                    { SearchQuery = "tag:\"" + tag.Name.Replace('"', ' ') + "\"" }).ToArray();
            case "Graph":
                return GraphRows();
            case "Mentions":
                return _mentionRows;
            case "Files":
                return workspace is null ? FileReferenceRows() : [];
            default:
                return [];
        }

    }

    private static IReadOnlyList<SideRow> BrokenLinkRows(LinkHealthState state) => state.Result is { } result
        ? [.. result.BrokenLinks.Select(link => new SideRow(link.Link.Destination, $"{Path.GetFileName(link.SourcePath)}:{link.Line}", link.SourcePath, link.Line))]
        : [new SideRow(state.Error is null ? "Checking links…" : "Link checks unavailable",
            state.Error ?? "Checking selected-image availability without blocking the editor.", null, 0) { IsGroup = true }];

    private IReadOnlyList<SideRow> FileReferenceRows(bool includeWorkspaces = false)
    {
        var files = _shell.Recent.Files;
        var workspaces = _shell.Recent.Workspaces;
        PruneRecentHints(files, workspaces);
        return [.. files.Select(r => (Entry: r, Kind: RecentKind.File))
            .Concat(_shell.Recent.Urls.Select(r => (Entry: r, Kind: RecentKind.Url)))
            .Concat(includeWorkspaces ? workspaces.Select(r => (Entry: r, Kind: RecentKind.Workspace)) : [])
            .OrderByDescending(r => r.Entry.Pinned).ThenByDescending(r => r.Entry.LastOpenedUtc)
            .Select(r =>
            {
                if (r.Kind == RecentKind.Workspace) return RecentWorkspaceRow(r.Entry);
                if (r.Kind == RecentKind.Url)
                {
                    var uri = new Uri(r.Entry.Path);
                    var name = Uri.UnescapeDataString(uri.Segments.LastOrDefault() ?? "").Trim('/');
                    return new SideRow(string.IsNullOrWhiteSpace(name) ? uri.Host : name,
                        "Online · " + uri.AbsoluteUri, uri.AbsoluteUri, 0, CanRemoveReference: true, IsOnline: true);
                }
                return new SideRow(Path.GetFileName(r.Entry.Path), Path.GetDirectoryName(r.Entry.Path) ?? string.Empty,
                    r.Entry.Path, 0, CanRemoveReference: true) { ReferenceHint = RecentHint(RecentKind.File, r.Entry) };
            })];
    }

    private SideRow RecentWorkspaceRow(RecentEntry entry)
    {
        var path = entry.Path;
        var name = _shell.OpenWorkspaces.FirstOrDefault(w => WorkspacePaths.PathsEqual(w.Root, path))?.Name
            ?? Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return new SideRow(name, "Workspace · " + path, path, 0, CanRemoveReference: true)
        { IsWorkspace = true, ReferenceHint = RecentHint(RecentKind.Workspace, entry) };
    }

    private async Task OpenRecentWorkspaceAsync(string path)
    {
        if (!await OpenThenShowFilesAsync(treeReady => _shell.OpenWorkspaceAsync(path, treeReady: treeReady)))
        {
            _shell.StatusMessage = "Could not open workspace: " + path + ". Check that the folder is available, then retry. Its Recent entry was kept.";
        }
    }

    private List<SideRow> OutsideLibraryRows()
    {
        var references = FileReferenceRows().Where(r => r.IsOnline || r.Path is { } path && _shell.WorkspaceForPath(path) is null).ToList();
        var localPaths = references.Where(row => !row.IsOnline && row.Path is not null)
            .Select(row => WorkspacePaths.Normalize(row.Path!)).ToHashSet(WorkspacePaths.Comparer);
        foreach (var tab in _shell.Tabs.Where(t => t.FilePath is { } path && _shell.WorkspaceForPath(path) is null))
        {
            if (!localPaths.Add(WorkspacePaths.Normalize(tab.FilePath!))) continue;
            references.Add(new SideRow(tab.DisplayName, Path.GetDirectoryName(tab.FilePath!) ?? "Outside workspaces", tab.FilePath, 0, CanRemoveReference: true) { OpenTab = tab });
        }
        foreach (var tab in _shell.Tabs.Where(t => t.FilePath is null))
        {
            var online = tab.SourceUrl is null ? -1 : references.FindIndex(row => row.IsOnline && row.Path == tab.SourceUrl);
            if (online >= 0) references[online] = references[online] with { OpenTab = tab };
            else references.Add(new SideRow(tab.DisplayName, "Outside workspaces · unsaved draft", null, 0) { OpenTab = tab });
        }
        return references.Select(row => row with { HideLocalDetail = !row.IsOnline && row.Path is not null }).ToList();
    }

    private void RefreshOutsideLibrary()
    {
        var outside = OutsideLibraryRows();
        static object Key(SideRow row) => row.Path is { } path
            ? (row.IsOnline ? RecentKind.Url : RecentKind.File,
                row.IsOnline ? RecentItemsStore.NormalizeUrl(path) : WorkspacePaths.Normalize(path).ToUpperInvariant())
            : (object)row.OpenTab!;
        var pending = outside.ToDictionary(Key);
        var updated = new List<SideRow>(outside.Count);
        // Library positions belong to the displayed references, not their changing Recent timestamps.
        foreach (var previous in _outsideLibraryRows)
        {
            if (!pending.Remove(Key(previous), out var current)) continue;
            if (current != previous && !current.IsOnline && current.Path is not null && previous.Path is not null)
            {
                current = current with
                {
                    Path = previous.Path,
                    Title = string.Equals(current.BaseTitle, previous.BaseTitle, StringComparison.OrdinalIgnoreCase) ? previous.BaseTitle : current.BaseTitle,
                    Detail = string.Equals(current.BaseDetail, previous.BaseDetail, StringComparison.OrdinalIgnoreCase) ? previous.BaseDetail : current.BaseDetail
                };
            }
            updated.Add(current == previous ? previous : current);
        }
        updated.AddRange(outside.Where(row => pending.Remove(Key(row))));
        var pinned = _shell.Recent.Files.Where(entry => entry.Pinned)
            .Select(entry => Key(new SideRow("", "", entry.Path, 0)))
            .Concat(_shell.Recent.Urls.Where(entry => entry.Pinned)
                .Select(entry => Key(new SideRow("", "", entry.Path, 0, IsOnline: true)))).ToHashSet();
        TreeRow.Synchronize(_outsideLibraryRows, updated.OrderByDescending(row => pinned.Contains(Key(row))).ToArray());
        SideList.IsVisible = outside.Count > 0;
        if (!ReferenceEquals(SideList.ItemsSource, _outsideLibraryRows)) SideList.ItemsSource = _outsideLibraryRows;
        OutsideLibraryHeader.IsVisible = outside.Count > 0;
        NoWorkspaceText.IsVisible = _shell.OpenWorkspaces.Count == 0 && outside.Count == 0;
    }

    private void OnRecentRenamed(object? sender, RecentRename rename) => Dispatcher.UIThread.Post(() =>
    {
        if (_windowClosed || rename.Kind != RecentKind.File
            || !WorkspacePaths.PathsEqual(rename.OldPath, rename.NewPath)) return;
        for (var index = 0; index < _outsideLibraryRows.Count; index++)
        {
            var row = _outsideLibraryRows[index];
            if (row.IsOnline || row.Path is not { } path || !WorkspacePaths.PathsEqual(path, rename.OldPath)) continue;
            _outsideLibraryRows[index] = row with
            {
                Path = rename.NewPath,
                Title = Path.GetFileName(rename.NewPath),
                Detail = Path.GetDirectoryName(rename.NewPath) ?? string.Empty
            };
        }
        if (_nav == "Files") RefreshOutsideLibrary();
    });

    internal void ShowSearchResults(string query)
    {
        _lastSearch = query;
        ShowNav("Search");
    }

    private void CancelSidebarSearch()
    {
        _sidebarSearchGeneration++;
        var cancellation = _sidebarSearchCancellation;
        _sidebarSearchCancellation = null;
        cancellation?.Cancel();
    }

    private void SuspendSidebarSearch(string reason)
    {
        CancelSidebarSearch();
        _sidebarSearchOffset = 0;
        _sidebarSearchRevision = null;
        _sidebarSearchPolicyRevision = null;
        _sidebarSearchPage = null;
        _sidebarSearchRows = [];
        SideList.ItemsSource = _sidebarSearchRows;
        SideList.IsEnabled = true;
        SearchPageStatus.Text = reason;
        SearchPreviousPage.IsEnabled = SearchNextPage.IsEnabled = false;
        SidebarSearchWork = Task.CompletedTask;
    }

    private void InvalidateSidebarSearchIfScopeChanged()
    {
        if (_sidebarSearchWorkspace is null || ReferenceEquals(_sidebarSearchWorkspace, _shell.Workspace)) return;
        CancelSidebarSearch();
        _sidebarSearchWorkspace = null;
        _sidebarSearchPolicyBlock = null;
        _sidebarSearchPolicyRevision = null;
        _sidebarSearchQuery = null;
        _sidebarSearchOffset = 0;
        _sidebarSearchRevision = null;
        _sidebarSearchPage = null;
        _sidebarSearchRows = [];
        SidebarSearchWork = Task.CompletedTask;
        if (_nav != "Search") return;
        SideList.ItemsSource = _sidebarSearchRows;
        SideList.IsEnabled = true;
        SearchPageStatus.Text = "Workspace changed. Search again.";
        SearchPreviousPage.IsEnabled = SearchNextPage.IsEnabled = false;
    }

    private void StartSidebarSearch()
    {
        var workspace = _shell.Workspace;
        var scopeChanged = !ReferenceEquals(workspace, _sidebarSearchWorkspace);
        var queryChanged = _sidebarSearchQuery != _lastSearch;
        if (scopeChanged || queryChanged)
        {
            _sidebarSearchWorkspace = workspace;
            _sidebarSearchQuery = _lastSearch;
            _sidebarSearchOffset = 0;
            _sidebarSearchRevision = null;
            _sidebarSearchPolicyRevision = null;
            _sidebarSearchPage = null;
            if (scopeChanged) _sidebarSearchRows = [];
        }
        _sidebarSearchPolicyBlock = workspace?.PolicyBlockReason;
        if (_sidebarSearchPolicyBlock is { } blocked)
        {
            SuspendSidebarSearch(blocked);
            return;
        }
        if (!scopeChanged && !queryChanged && _sidebarSearchCancellation is not null && _sidebarSearchRequestedOffset == _sidebarSearchOffset)
        {
            SideList.IsEnabled = false;
            SideList.ItemsSource = _sidebarSearchRows;
            return;
        }

        CancelSidebarSearch();
        if (workspace is null || string.IsNullOrWhiteSpace(_lastSearch))
        {
            _sidebarSearchRows = [];
            SideList.ItemsSource = _sidebarSearchRows;
            SideList.IsEnabled = true;
            SearchPageStatus.Text = workspace is null ? "Open a workspace to search its documents." : "Type a search in Find in Workspace.";
            SearchPreviousPage.IsEnabled = SearchNextPage.IsEnabled = false;
            SidebarSearchWork = Task.CompletedTask;
            return;
        }

        var cancellation = new CancellationTokenSource();
        _sidebarSearchCancellation = cancellation;
        _sidebarSearchRequestedOffset = _sidebarSearchOffset;
        _sidebarSearchPageSize = _shell.Settings.LibrarySearchPageSize;
        SideList.IsEnabled = false;
        SideList.ItemsSource = _sidebarSearchRows;
        SearchPageStatus.Text = _sidebarSearchRows.Count > 0
            ? "Searching; previous results cannot be opened."
            : "Searching workspace documents...";
        SearchPreviousPage.IsEnabled = SearchNextPage.IsEnabled = false;
        SidebarSearchWork = SearchSidebarPageAsync(workspace, _lastSearch, _sidebarSearchOffset, _sidebarSearchRevision, workspace.Snapshot.Policy?.Revision,
            _sidebarSearchGeneration, cancellation);
    }

    private async Task SearchSidebarPageAsync(WorkspaceSession workspace, string query, int offset, SearchRevision? revision,
        string? policyRevision, long generation, CancellationTokenSource cancellation)
    {
        bool IsCurrent() => !_windowClosed && _nav == "Search" && generation == _sidebarSearchGeneration
            && ReferenceEquals(workspace, _shell.Workspace) && _shell.OpenWorkspaces.Contains(workspace)
            && _sidebarSearchQuery == query && _sidebarSearchOffset == offset;
        void PresentFailure(string message)
        {
            _sidebarSearchCancellation = null;
            _sidebarSearchPage = null;
            _sidebarSearchPolicyRevision = null;
            _sidebarSearchRows = [];
            SideList.ItemsSource = _sidebarSearchRows;
            SideList.IsEnabled = true;
            SearchPageStatus.Text = message;
            SearchPreviousPage.IsEnabled = SearchNextPage.IsEnabled = false;
        }

        try
        {
            var page = await workspace.SearchConsistentPageAsync(query, _sidebarSearchPageSize, offset, revision, cancellation.Token);
            if (!IsCurrent() || cancellation.IsCancellationRequested) return;
            if (workspace.PolicyBlockReason is { } blocked) { PresentFailure(blocked); return; }
            if (policyRevision != workspace.Snapshot.Policy?.Revision)
            {
                _sidebarSearchOffset = 0;
                _sidebarSearchRevision = null;
                CancelSidebarSearch();
                StartSidebarSearch();
                return;
            }
            _sidebarSearchCancellation = null;
            _sidebarSearchPage = page;
            _sidebarSearchPolicyRevision = policyRevision;
            _sidebarSearchOffset = page.Offset;
            _sidebarSearchRevision = page.Error is null ? page.Revision : null;
            _sidebarSearchRows = [.. page.Hits.Select(h => new SideRow(h.Title, h.RelativePath + " — " + h.Snippet, h.Path, h.Line))];
            SideList.ItemsSource = _sidebarSearchRows;
            SideList.IsEnabled = true;
            SearchPageStatus.Text = SearchPagePresentation.Describe(page) + (workspace.IsPreparingContent
                ? " Still indexing" + (workspace.ContentProgress is { Total: > 0 } progress ? $" ({progress.Processed:N0} of {progress.Total:N0} notes)" : "") + "; some notes may not appear yet. Search again when it finishes."
                : string.Empty);
            SearchPreviousPage.IsEnabled = page.Error is null && page.Offset > 0;
            SearchNextPage.IsEnabled = page.Error is null && page.HasMore && page.Hits.Count > 0;
            if (page.Error is { } searchError) _shell.StatusMessage = searchError;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested || !IsCurrent()) { }
        catch (OperationCanceledException)
        {
            if (IsCurrent()) PresentFailure("Search canceled. Run the search again.");
        }
        catch (Exception ex)
        {
            if (!_windowClosed) _shell.ReportUnexpectedError("search workspace", ex);
            if (IsCurrent()) PresentFailure("Search unavailable: " + Tern.App.Shell.UserProblem.Plain(ex));
        }
        finally
        {
            if (ReferenceEquals(_sidebarSearchCancellation, cancellation)) _sidebarSearchCancellation = null;
            cancellation.Dispose();
        }
    }

    private void OnSearchPreviousPageClick(object? sender, RoutedEventArgs e) => ChangeSidebarSearchPage(false);

    private void OnSearchNextPageClick(object? sender, RoutedEventArgs e) => ChangeSidebarSearchPage(true);

    private void ChangeSidebarSearchPage(bool next)
    {
        if (_nav != "Search" || _sidebarSearchCancellation is not null || _sidebarSearchWorkspace is not { } workspace
            || !ReferenceEquals(workspace, _shell.Workspace) || workspace.PolicyBlockReason is not null
            || _sidebarSearchPage is not { Error: null } page) return;
        if (_sidebarSearchPolicyRevision != workspace.Snapshot.Policy?.Revision || _sidebarSearchPageSize != _shell.Settings.LibrarySearchPageSize)
        {
            _sidebarSearchOffset = 0;
            _sidebarSearchRevision = null;
            StartSidebarSearch();
            return;
        }
        if (next && page.HasMore) _sidebarSearchOffset = checked(page.Offset + page.Hits.Count);
        else if (!next && page.Offset > 0) _sidebarSearchOffset = Math.Max(0, page.Offset - _sidebarSearchPageSize);
        else return;
        StartSidebarSearch();
    }

    private async void OnNavClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string tag })
        {
            await ShowNavAsync(tag);
        }
    }


    private async Task OpenFolderAsync()
    {
        if (_dialogs is null)
        {
            return;
        }

        if (await _dialogs.PickFolderAsync() is { } folder)
        {
            await OpenFolderSelectionAsync(folder);
        }
    }

    internal async Task OpenFolderSelectionAsync(string folder)
    {
        await OpenThenShowFilesAsync(treeReady => _shell.OpenDirectoryAsync(folder, treeReady));
    }


    private async void OnTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_libraryRightPress) { FileTree.SelectedItem = null; return; }
        if (FileTree.SelectedItem is TreeRow selected) await ActivateTreeRowAsync(selected);
    }

    private async Task ActivateTreeRowAsync(TreeRow selected)
    {
        var owner = _shell.OpenWorkspaces.FirstOrDefault(w => WorkspacePaths.PathsEqual(w.Root, selected.FullPath))
            ?? _shell.WorkspaceForPath(selected.FullPath);
        if (owner is not null && !ReferenceEquals(owner, _shell.Workspace)) _shell.SelectWorkspace(owner);
        if (!selected.IsDirectory) await OpenDocumentPathAsync(selected.FullPath);
    }

    private async void OnSideListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_nav == "Search" && _sidebarSearchCancellation is not null) { SideList.SelectedItem = null; return; }
        if (_nav == "Search" && _sidebarSearchWorkspace?.PolicyBlockReason is { } blocked)
        {
            SideList.SelectedItem = null;
            _shell.SetStatus(blocked, StatusSeverity.Warning);
            return;
        }
        if (_nav == "Search" && SideList.SelectedItem is SideRow
            && _sidebarSearchWorkspace is { } searchWorkspace
            && _sidebarSearchPolicyRevision != searchWorkspace.Snapshot.Policy?.Revision)
        {
            SideList.SelectedItem = null;
            _shell.SetStatus("Workspace exclusions changed. Search again to choose a current result.", StatusSeverity.Info);
            _sidebarSearchOffset = 0;
            _sidebarSearchRevision = null;
            StartSidebarSearch();
            return;
        }
        if (_libraryRightPress) { SideList.SelectedItem = null; return; }
        if (_nav == "Search" && SideList.SelectedItem is SideRow { Path: { } searchPath } searchRow
            && _sidebarSearchWorkspace is { } workspace)
        {
            var generation = _sidebarSearchGeneration;
            SideList.SelectedItem = null;
            var validation = await ValidateResultActivationAsync(workspace,
                () => !_windowClosed && _nav == "Search" && generation == _sidebarSearchGeneration
                    && ReferenceEquals(workspace, _shell.Workspace) && _shell.OpenWorkspaces.Contains(workspace)
                    && _sidebarSearchRows.Any(candidate => ReferenceEquals(candidate, searchRow)));
            if (!validation.Current) return;
            if (validation.Problem is { } problem)
            {
                _shell.SetStatus(problem, StatusSeverity.Warning);
                SuspendSidebarSearch(problem);
                return;
            }
            if (_sidebarSearchPolicyRevision != workspace.Snapshot.Policy?.Revision || _sidebarSearchPageSize != _shell.Settings.LibrarySearchPageSize)
            {
                _shell.SetStatus("Workspace exclusions changed. Search again to choose a current result.", StatusSeverity.Info);
                _sidebarSearchOffset = 0;
                _sidebarSearchRevision = null;
                StartSidebarSearch();
                return;
            }
            await OpenDocumentPathAsync(searchPath, Math.Max(1, searchRow.Line));
            return;
        }
        if (SideList.SelectedItem is SideRow { SearchQuery: { } query })
        { SideList.SelectedItem = null; _lastSearch = query; ShowWorkspaceSearch(); return; }
        if (SideList.SelectedItem is SideRow { OpenTab: { } tab })
        { _shell.SelectTab(tab, Tern.App.Shell.TabActivationReason.User); SideList.SelectedItem = null; return; }
        if (SideList.SelectedItem is not SideRow { Path: { } path } row)
        {
            return;
        }

        SideList.SelectedItem = null;
        if (row.IsWorkspace) await OpenRecentWorkspaceAsync(path);
        else if (row.IsOnline) await OpenStoredUrlAsync(path);
        else await OpenDocumentPathAsync(path, Math.Max(1, row.Line));
    }

    private void OnOutlineSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_shown is { } tab && CurrentDocumentAnalysis(tab) is not null && OutlineList.SelectedItem is OutlineRow row)
        {
            GoToLine(row.Line, 1, focusEditor: false);
            Preview.ScrollToAnchor(row.Anchor);
            if (BrowserReading.IsVisible) BrowserReading.GoToAnchor(row.Anchor);
        }
    }

    private void OnOutlineSearchChanged(object? sender, TextChangedEventArgs e) => RefreshOutline();

    private void RefreshOutline()
    {
        var query = OutlineSearchBox.Text?.Trim() ?? string.Empty;
        var rows = _outline.Where(item => item.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(item => new OutlineRow(item.Text, new Thickness(Math.Max(0, item.Level - 1) * 8, 2, 0, 2), item.Line, item.Anchor, item.Level))
            .ToList();
        OutlineList.ItemsSource = rows;
        var unavailable = AnalysisUnavailableMessage(_shown);
        this.FindControl<TextBlock>("OutlineCount")!.Text = unavailable is not null ? rows.Count > 0 ? "Updating — previous headings" : "Analysis unavailable"
            : query.Length == 0 ? $"{rows.Count} headings" : $"{rows.Count} of {_outline.Count} headings";
        OutlineEmpty.IsVisible = rows.Count == 0;
        OutlineEmpty.Text = unavailable ?? (_outline.Count == 0 ? "Add # headings in Source to create an outline." : "No headings match your search.");
    }

    private void OnLinkListSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingLinkList) return;
        _selectedLink = LinkList.SelectedItem as LinkRowView;
        _linkSelectionInvalidated = false;
        UpdateLinkDetails(navigate: _shown is { } tab && CurrentDocumentAnalysis(tab) is not null);
    }

    private void UpdateLinkDetails(bool navigate)
    {
        RepairLinkButton.IsEnabled = false;
        LinkDetails.IsVisible = LinkList.SelectedItem is LinkRowView || _selectedLink is not null || _linkSelectionInvalidated;
        if (LinkList.SelectedItem is LinkRowView row)
        {
            var stale = _shown is not { } shown || row.AnalysisRevision != shown.Session.Revision || CurrentDocumentAnalysis(shown) is null;
            LinkDetails.Text = (stale ? "Analysis is updating; these details are from the previous revision. Repair is unavailable.\n" : "")
                + $"{row.Status}\nSource: {_shown?.FilePath ?? "Unsaved note"}, line {row.Line}\nDestination: {row.Destination}\n"
                + (row.IsChecking || row.IsCheckUnavailable ? "Selected-image availability has not been confirmed."
                    : row.IsBroken ? "The workspace could not resolve this file or heading. Choose the correct target below."
                    : row.IsExternal ? "External target; opening is a separate action." : "Local target or heading; checked within the workspace when available.");
            if (navigate) GoToLine(row.Line, 1, focusEditor: false);
            RepairLinkButton.IsEnabled = !stale && row.IsBroken && _shown is { IsReadOnly: false, FilePath: { } path }
                && row.AnalysisRevision == _shown.Session.Revision && _shell.WorkspaceForPath(path) is not null;
        }
        else if (_selectedLink is not null)
            LinkDetails.Text = "The selected link is hidden by the search. Clear the search to review it again.";
        else if (_linkSelectionInvalidated)
            LinkDetails.Text = "The selected link changed or was removed. Select a current link to review it.";
    }

    private void OnLinksSearchChanged(object? sender, TextChangedEventArgs e) => RefreshLinks();

    private void OnTagSearchClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: string tag }) return;
        if (_shown?.FilePath is { } path && _shell.WorkspaceForPath(path) is { } owner) _shell.SelectWorkspace(owner);
        _lastSearch = "tag:\"" + tag.Replace('"', ' ') + "\"";
        ShowWorkspaceSearch();
    }

    private async void OnInspectorBacklinkSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (InspectorBacklinks.SelectedItem is SideRow { Path: { } path } row)
            await OpenDocumentPathAsync(path, Math.Max(1, row.Line));
    }

    private void RefreshLinks()
    {
        var query = this.FindControl<TextBox>("LinksSearchBox")!.Text?.Trim() ?? string.Empty;
        var rows = _documentLinks.Where(row => row.Text.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.Destination.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        var selected = _selectedLink is null ? null : rows.FirstOrDefault(row => ReferenceEquals(row, _selectedLink));
        var focused = LinkList.IsKeyboardFocusWithin;
        var changed = !LinkList.Items.OfType<LinkRowView>().SequenceEqual(rows);
        _updatingLinkList = true;
        try
        {
            if (changed) LinkList.ItemsSource = rows;
            LinkList.SelectedItem = selected;
        }
        finally { _updatingLinkList = false; }
        UpdateLinkDetails(navigate: false);
        if (changed && focused && selected is not null)
            Dispatcher.UIThread.Post(() =>
            {
                if (_windowClosed || !Equals(LinkList.SelectedItem, selected)) return;
                var current = FocusManager?.GetFocusedElement();
                if (current is null || LinkList.IsKeyboardFocusWithin)
                    (LinkList.ContainerFromItem(selected) as Control)?.Focus(NavigationMethod.Unspecified);
            }, DispatcherPriority.Loaded);
        var unavailable = AnalysisUnavailableMessage(_shown);
        this.FindControl<TextBlock>("LinksCount")!.Text = unavailable is not null ? rows.Length > 0 ? "Updating — previous links" : "Analysis unavailable"
            : query.Length == 0 ? $"{rows.Length} links" : $"{rows.Length} of {_documentLinks.Length} links";
        LinksEmpty.IsVisible = rows.Length == 0;
        LinksEmpty.Text = unavailable ?? (_documentLinks.Length == 0 ? "No links found. Insert a link from the source toolbar." : "No links match your search.");
    }

    private static bool SameLink(LinkRowView left, LinkRowView right) =>
        left.Source is { } a && right.Source is { } b && a.Kind == b.Kind
        && a.Destination == b.Destination && a.Label == b.Label;

    private void RefreshPanels()
    {
        RefreshHeadingFolds();
        RefreshHybridSource();
        if (!RightPanel.IsVisible)
        {
            _inspectorRefreshPending = true;
            UpdateBadges();
            if (_nav is "Backlinks" or "Broken") SideList.ItemsSource = RowsFor(_nav);
            return;
        }
        _inspectorRefreshPending = false;
        ObserveUiRefresh?.Invoke(UiRefreshMetric.Inspector);
        RepairLinkButton.IsEnabled = false;
        var owner = _shown?.FilePath is { } path ? _shell.WorkspaceForPath(path) : _shell.Workspace;
        RelatedNotesButton.IsVisible = owner is not null && _shown is { IsReadOnly: false, FilePath: not null };
        var linkHealth = owner is null ? null : EnsureLinkHealth(owner);
        var panel = DocumentPanel.Build(_shown, owner,
            (source, link, _) => linkHealth?.Result?.SelectedImageAvailable(source, link));
        var analysisUnavailable = AnalysisUnavailableMessage(_shown);
        _outline = panel.Outline;
        RefreshOutline();
        TagsEmpty.IsVisible = analysisUnavailable is not null || panel.Tags.Count == 0;
        TagsEmpty.Text = analysisUnavailable ?? "No tags found. Add supported tag metadata to organize your document.";
        EditTagsButton.IsEnabled = _shown is { IsReadOnly: false };
        RepairLinkButton.IsVisible = panel.Links.Any(link => link.IsBroken);
        var nextLinks = panel.Links.Select(l => new LinkRowView(l.Label, l.Destination, l.Line, l.IsBroken, l.IsExternal)
        { Source = l.Source, AnalysisRevision = _shown?.AnalysisRevision ?? -1,
            IsChecking = l.IsChecking && linkHealth?.Error is null, IsCheckUnavailable = l.IsChecking && linkHealth?.Error is not null }).ToArray();
        if (nextLinks.SequenceEqual(_documentLinks)) nextLinks = _documentLinks.ToArray();
        if (!ReferenceEquals(_linksOwner, _shown) || !WorkspacePaths.Comparer.Equals(_linksSourcePath, _shown?.FilePath))
        {
            _selectedLink = null;
            _linkSelectionInvalidated = false;
        }
        else if (_selectedLink is { } selected)
        {
            var before = _documentLinks.Where(row => SameLink(row, selected)).ToArray();
            var after = nextLinks.Where(row => SameLink(row, selected)).ToArray();
            var occurrence = Array.FindIndex(before, row => ReferenceEquals(row, selected));
            if (occurrence >= 0 && before.Length == after.Length)
                _selectedLink = after[occurrence];
            else
            {
                _selectedLink = null;
                _linkSelectionInvalidated = true;
            }
        }
        _linksOwner = _shown;
        _linksSourcePath = _shown?.FilePath;
        _documentLinks = nextLinks;
        RefreshLinks();
        var backlinks = owner is not null && _shown?.FilePath is { } current
            ? owner.Graph.GetBacklinks(current).Select(link => new SideRow(Path.GetFileName(link.SourcePath),
                $"line {link.Line}: {link.Context}", link.SourcePath, link.Line)).ToArray() : [];
        InspectorBacklinks.ItemsSource = backlinks;
        InspectorBacklinksTitle.Text = $"Linked from ({backlinks.Length})";
        InspectorBacklinksEmpty.IsVisible = backlinks.Length == 0;
        LinksSummary.Text = analysisUnavailable is not null ? string.Empty
            : panel.LinksChecking > 0 ? $"{panel.LinksChecked} checked"
                + (panel.LinksBroken > 0 ? $" · {panel.LinksBroken} broken" : string.Empty)
                + $" · {panel.LinksChecking} {(linkHealth?.Error is null ? "checking" : "unavailable")}"
            : panel.LinksChecked == 0 ? string.Empty : panel.LinksBroken == 0 ? $"{panel.LinksChecked} checked" : $"{panel.LinksChecked} checked · {panel.LinksBroken} broken";
        InfoWords.Text = analysisUnavailable is null ? panel.Info.Words.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) : "–";
        InfoSessionWords.Text = _shown is null || analysisUnavailable is not null ? "–" : _shown.WordsWrittenThisSession.ToString("+0;-0;0", System.Globalization.CultureInfo.CurrentCulture);
        var target = analysisUnavailable is null && _shown?.Analysis?.FrontMatter is { } frontMatter ? FrontMatterReader.Read(frontMatter.Yaml).TargetWords : null;
        InfoWordTarget.Text = analysisUnavailable is not null ? "–" : target is { } goal ? $"{panel.Info.Words:N0} / {goal:N0}" : "Not set";
        InfoRead.Text = analysisUnavailable is not null || panel.Info.ReadMinutes == 0 ? "–" : $"{panel.Info.ReadMinutes} min";
        InfoModified.Text = _shown is null || analysisUnavailable is not null ? "–"
            : panel.Info.ModifiedUtc is null && _shown.FilePath is not null ? "Unknown"
            : DocumentPanel.DescribeAge(panel.Info.ModifiedUtc, DateTime.UtcNow);
        TagList.ItemsSource = analysisUnavailable is null ? panel.Tags : [];
        UpdateBadges();
        if (_nav is "Backlinks" or "Broken")
        {
            SideList.ItemsSource = RowsFor(_nav);
        }
    }

    private void UpdateStatus()
    {
        ObserveUiRefresh?.Invoke(UiRefreshMetric.Status);
        var tab = _shown;
        ContextGuidance.Message = tab is null ? "Open a note or choose File → New document to start writing."
            : tab.IsContentPending ? tab.ContentLoadError ?? "Loading the restored document; its file has not been changed."
            : tab.AnalysisError is { } error ? error + " Choose Retry analysis to try again."
            : tab.IsAnalysisDeferred ? "Analysis is paused for this large note. Source remains editable and saveable; choose Run full analysis when needed."
            : tab.IsReadOnly ? "This note is read-only. Use Save As to create an editable copy, or Export as to share it."
            : _shell.ViewMode == Tern.App.Settings.ViewMode.Reading ? "Use Outline or Find to move through this note. Choose Source or Split to edit it."
            : tab.IsDirty ? "Review your changes in Reading or Split, then choose File → Save to keep them."
            : "Write in Source, check the result in Reading, or use Find to locate text. Export as creates a separate sharing copy.";
        UpdateProtection(tab);
        UpdateFirstNoteChecklist();
        StatusEncoding.IsVisible = StatusLineEnding.IsVisible = StatusProfile.IsVisible = tab is { IsContentPending: false };
        StatusAnalysisButton.IsVisible = tab is not null && (tab.IsAnalysisDeferred || tab.AnalysisError is not null);
        StatusAnalysisButton.Content = tab?.AnalysisError is not null ? "Retry analysis" : "Run full analysis";
        if (tab is null)
        {
            StatusPath.Text = string.Empty;
            StatusEncoding.Content = string.Empty;
            StatusLineEnding.Content = string.Empty;
            StatusProfile.Content = string.Empty;
            StatusSaved.Text = string.Empty;
            UpdateCaretStatus();
            return;
        }

        StatusPath.Text = tab.FilePath ?? (tab.RecoveredFromPath is { } original
            ? $"Recovered copy of {original} (not saved)" : tab.DisplayName + " (not saved)");
        StatusEncoding.Content = "Encoding: " + tab.EncodingText;
        StatusLineEnding.Content = "Line endings: " + tab.LineEndingText;
        StatusProfile.Content = tab.Profile.DisplayName();
        UpdateCaretStatus();
    }

    private void UpdateCaretStatus()
    {
        UpdateCurrentSection();
        RefreshAuthoringState();
        if (_shown is not { } tab)
        {
            StatusPosition.Text = string.Empty;
            Avalonia.Automation.AutomationProperties.SetName(StatusPosition, "Cursor position");
            StatusWords.Text = string.Empty;
            return;
        }
        var caret = Editor.TextArea.Caret;
        StatusPosition.Text = $"Ln {caret.Line}, Col {caret.Column}";
        Avalonia.Automation.AutomationProperties.SetName(StatusPosition, CurrentSourceLineAnnouncement());
        var count = AnalysisUnavailableMessage(tab) is null && tab.Analysis is { } analysis
            ? $"{analysis.WordCount:N0} words" : "Word count unavailable";
        StatusWords.Text = Editor.SelectionLength > 0
            ? $"{Tern.Markdown.MarkdownAnalyzer.CountWords(Editor.SelectedText):N0} selected · {count}" : count;
        UpdateResponsiveStatus();
    }

    private static string? AnalysisUnavailableMessage(Tern.App.Documents.DocumentTab? tab) =>
        tab is null ? null
        : tab.IsContentPending ? "The restored document has not loaded."
        : tab.AnalysisError is { } error ? error + " Choose Retry analysis."
        : tab.IsAnalysisDeferred ? "Analysis is paused for this large note. Choose Run full analysis."
        : tab.IsAnalysisPending || tab.Analysis is null || tab.AnalysisRevision != tab.Session.Revision || tab.Analysis.Profile != tab.Profile
            ? "Analysis is updating." : null;

    private static MarkdownAnalysis? CurrentDocumentAnalysis(Tern.App.Documents.DocumentTab tab) =>
        tab.AnalysisRevision == tab.Session.Revision && tab.Analysis is { } analysis && analysis.Profile == tab.Profile
            ? analysis : null;

    private void OnRunFullAnalysisClick(object? sender, RoutedEventArgs e)
    {
        if (_shown is not { } tab) return;
        tab.RequestFullAnalysis();
        UpdateStatus();
    }

    private void OnEncodingClick(object? sender, RoutedEventArgs e) => ShowEncodingPicker(_shown?.IsReadOnly == true);

    private void ShowEncodingPicker(bool reopen)
    {
        var command = reopen ? Tern.App.Commands.CommandIds.ReopenWithEncoding : Tern.App.Commands.CommandIds.ChangeEncoding;
        if (!CanRunCommand(command)) return;
        if (_shown is not { } tab)
        {
            return;
        }

        var suggested = reopen && tab.IsReadOnly && tab.CurrentText.Contains('\0')
            ? Tern.Domain.Text.TextEncodingKind.Utf16LittleEndian : tab.Session.Format.Encoding;
        var options = Tern.Filesystem.TextFileCodec.AvailableEncodings
            .OrderByDescending(o => o.Kind == suggested && o.HasBom == tab.Session.Format.HasBom)
            .ThenBy(o => o.CodePage == 65001 ? 0 : o.CodePage is 1200 or 1201 or 12000 or 12001 ? 1 : 2)
            .ThenBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var catalog = new EncodingChoices(options, tab.Session.Format, _shell.Settings.RecentEncodings, reopen);
        ShowPicker((reopen ? "Reopen with encoding" : "Change save encoding") + " · Current " + tab.Session.Format.EncodingDisplayName,
            string.Empty, catalog.Filter, async item =>
        {
            HideOverlay();
            if (item.Payload is Tern.Filesystem.EncodingOption option && ReferenceEquals(tab, _shown) && CanRunCommand(command))
            {
                try
                {
                    if (reopen)
                    {
                        if (!await tab.ReopenWithEncodingAsync(option.Kind))
                        {
                            _shell.StatusMessage = tab.LastSaveError ?? "The document changed while reopening. Your changes were kept; choose the encoding again.";
                            return;
                        }
                    }
                    else if (!tab.TryConvertEncoding(option.Kind, option.HasBom))
                    {
                        _shell.StatusMessage = "Some characters cannot be saved in " + option.Name + ". Your text was kept.";
                        return;
                    }
                    catalog.Remember(option);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { _shell.StatusMessage = "The file could not be reopened: " + _shell.PlainProblem(ex); }
            }

            UpdateStatus();
        });
        ConfigureEncodingPicker(_picker!, tab, catalog, reopen);
    }

    private void OnProfileClick(object? sender, RoutedEventArgs e)
    {
        if (_shown is not { } tab) return;
        ShowPicker("Choose Markdown style · " + tab.DisplayName, string.Empty,
            _ => ProfileRows(tab.Profile),
            item =>
            {
                HideOverlay();
                if (item.Payload is Tern.Markdown.MarkdownProfile profile && ReferenceEquals(tab, _shown))
                {
                    tab.SetProfile(profile);
                    RefreshCommandAvailability();
                    UpdateStatus();
                    RebuildPreview();
                }
            });
        ConfigureProfileComparison(tab, _picker!);
    }

    private void OnLineEndingClick(object? sender, RoutedEventArgs e)
    {
        if (!CanRunCommand(Tern.App.Commands.CommandIds.ChangeLineEnding)) return;
        if (_shown is not { } tab)
        {
            return;
        }

        var menu = new ContextMenu();
        foreach (var (ending, label) in new[] { (LineEnding.CrLf, "CRLF (Windows)"), (LineEnding.Lf, "LF (Unix / macOS)"), (LineEnding.Cr, "CR (classic Mac)") })
        {
            var item = new MenuItem { Header = label, Icon = MenuIconExtension.Create("text_paragraph") };
            item.Click += (_, _) =>
            {
                if (ReferenceEquals(tab, _shown) && CanRunCommand(Tern.App.Commands.CommandIds.ChangeLineEnding)) tab.ConvertLineEndings(ending);
                UpdateStatus();
            };
            menu.Items.Add(item);
        }
        StatusLineEnding.ContextMenu = menu;
        menu.Open(StatusLineEnding);
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (_treeDragPath is not null) return;
        var items = e.DataTransfer.TryGetFiles();
        if (items is null)
        {
            e.Handled = true;
            _shell.StatusMessage = "Drop local Markdown files or folders to open them, or PNG, JPEG, GIF, WebP or BMP images to insert them. " + PasteTextInstruction();
            return;
        }

        e.Handled = true;
        e.DragEffects = DragDropEffects.Copy;
        var paths = items.Select(i => i.TryGetLocalPath()).ToArray();
        var inSource = e.Source is Visual visual && (ReferenceEquals(visual, Editor) || visual.GetVisualAncestors().Contains(Editor));
        await OpenDroppedAsync([.. paths.OfType<string>()], inSource);
        if (paths.Any(p => p is null)) _shell.StatusMessage += " Non-local items were not opened. Save them locally first.";
    }

    internal async Task OpenDroppedAsync(IReadOnlyList<string> paths, bool allowImageInsertion = true)
    {
        var problems = new List<string>();
        foreach (var path in paths)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    if (!await _shell.OpenDirectoryAsync(path)) problems.Add(Path.GetFileName(path) + ": folder was not opened.");
                }
                else if (File.Exists(path) && IsMarkdownPath(path))
                {
                    if (await _shell.OpenFileAsync(path, duplicateBehavior: Tern.App.Shell.DuplicateOpenBehavior.Ask) is null)
                        problems.Add(Path.GetFileName(path) + ": document was not opened (cancelled or unavailable).");
                }
                else if (File.Exists(path) && IsRasterImagePath(path))
                {
                    if (!allowImageInsertion)
                    { problems.Add(Path.GetFileName(path) + ": drop images into the writable Source editor, or choose Format → Insert Local Image."); continue; }
                    if (!await ImportImageFileAsync(path)) problems.Add(Path.GetFileName(path) + ": " + _shell.StatusMessage);
                }
                else
                {
                    problems.Add(Path.GetFileName(path) + ": unsupported or missing item. Drop Markdown or text (.md, .markdown, .mdown, .txt) or folders to open; PNG, JPEG, GIF, WebP or BMP images insert attachments.");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                problems.Add(Path.GetFileName(path) + ": " + _shell.PlainProblem(ex));
            }
        }
        if (problems.Count > 0) _shell.StatusMessage = string.Join(" · ", problems);
        else if (paths.Count == 0) _shell.StatusMessage = "No local files were dropped. Save the item locally, then try again.";
    }

    private static bool IsMarkdownPath(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".md" or ".markdown" or ".mdown" or ".txt";

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (_treeDragPath is not null || !e.DataTransfer.Contains(DataFormat.File)) return;
        e.DragEffects = DragDropEffects.Copy;
        e.Handled = true;
    }
}
