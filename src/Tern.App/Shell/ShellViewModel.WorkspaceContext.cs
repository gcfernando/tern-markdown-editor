using Tern.App.Settings;
using Tern.Workspaces;

namespace Tern.App.Shell;

public sealed partial class ShellViewModel
{
    private string? WorkspaceActivePath(WorkspaceSession workspace) => ActiveTab?.FilePath is { } active
        && ReferenceEquals(WorkspaceForPath(active), workspace) ? active : workspace.LastActiveDocumentPath;

    /// <summary>Writes the per-user context under local app data. Returns a failure description, or null on success; never touches the workspace folder.</summary>
    private async Task<string?> SaveWorkspaceContextAsync(WorkspaceSession workspace, string? activePath)
    {
        if (!workspace.IsNamedWorkspace) return null;
        const string restoring = "The previous workspace context was kept because session restoration is still in progress. Wait for restoration to finish and retry.";
        long restoreGeneration;
        lock (_sessionPersistenceGate)
        {
            if (_sessionRestoreDepth > 0 || _workspaceContextRestoreDepth > 0) return restoring;
            restoreGeneration = _sessionRestoreGeneration;
        }
        var documents = Tabs.Where(tab => tab.FilePath is { } path && ReferenceEquals(WorkspaceForPath(path), workspace))
            .GroupBy(tab => tab.FilePath!, WorkspacePaths.Comparer).Select(group => group.First()).Take(SessionStore.MaxTabs).ToArray();
        var tabs = documents.Select(tab =>
        {
            var state = GetViewState(tab);
            return new TabState(Path.GetRelativePath(workspace.Root, tab.FilePath!), Math.Max(0, state?.CaretOffset ?? 0),
                state is { ScrollOffset: var scroll } && double.IsFinite(scroll) ? Math.Max(0, scroll) : 0)
                { DiskSha256 = tab.SessionDiskSha256 };
        }).ToArray();
        var active = activePath is not null && documents.Any(tab => SamePath(tab.FilePath!, activePath))
            ? Path.GetRelativePath(workspace.Root, activePath) : tabs.FirstOrDefault()?.Path;
        var context = new WorkspaceWorkingContext(tabs, active, workspace.PreferredViewMode.ToString());
        try
        {
            return await Task.Run(() =>
            {
                lock (_sessionPersistenceGate)
                {
                    if (_sessionRestoreDepth > 0 || _workspaceContextRestoreDepth > 0 || restoreGeneration != _sessionRestoreGeneration) return restoring;
                    _contextStore.Save(workspace.Root, context);
                    return null;
                }
            }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or NotSupportedException)
        {
            return "Could not save workspace context for " + workspace.Name + ": " + PlainProblem(ex);
        }
    }

    private async Task RestoreWorkspaceContextAsync(WorkspaceSession workspace, WorkspaceWorkingContext? context)
    {
        if (context is null) return;
        var states = (context.Tabs ?? []).Take(SessionStore.MaxTabs).ToArray();
        var activePath = WorkspaceDocumentPath(workspace, context.ActiveTab);
        var activeIndex = activePath is null ? -1 : Array.FindIndex(states,
            state => WorkspaceDocumentPath(workspace, state.Path) is { } path && SamePath(path, activePath));
        var created = new Dictionary<int, Documents.DocumentTab>();
        var seen = new HashSet<string>(WorkspacePaths.Comparer);
        var eagerCount = 0;
        long eagerBytes = 0;
        async Task<Documents.DocumentTab?> RestoreTabAsync(int index, bool select)
        {
            if (_disposed || _sessionExitCommitted || !OpenWorkspaces.Contains(workspace)) return null;
            var state = states[index];
            var path = WorkspaceDocumentPath(workspace, state.Path);
            if (path is null || !ReferenceEquals(WorkspaceForPath(path), workspace) || !seen.Add(path))
            {
                workspace.Notices.Add("A saved workspace document was unavailable or outside this workspace: " + state.Path);
                return null;
            }
            var tab = Tabs.FirstOrDefault(open => open.FilePath is { } source && SamePath(source, path));
            var isNew = tab is null;
            if (tab is null)
            {
                var view = new FileViewState(Math.Max(0, state.CaretOffset), double.IsFinite(state.ScrollOffset) ? Math.Max(0, state.ScrollOffset) : 0);
                _viewStates[path] = view;
                tab = Documents.DocumentTab.CreatePending(path, state.DiskSha256, _files, Settings.DefaultProfile);
                tab.RestoredWorkspaceRoot = workspace.Root;
                _tabViewStates[tab] = view;
                created[index] = tab;
                Attach(tab, activate: false);
            }
            else if (tab.IsContentPending)
            {
                tab.RestoredWorkspaceRoot = workspace.Root;
            }
            if (select) SelectTab(tab, TabActivationReason.Programmatic);
            var shouldLoad = select && tab.IsContentPending;
            if (!select && isNew && eagerCount < EagerRestoredTabLimit && eagerBytes < EagerRestoredFileBytes)
            {
                try
                {
                    if (!await Task.Run(() => WorkspacePaths.IsPhysicallyContained(workspace.Root, path)).ConfigureAwait(true))
                        tab.ContentLoadError = "This saved workspace path now points outside the workspace or cannot be verified. The tab was kept and no file was opened.";
                    else
                    {
                        var probe = await Task.Run(() => ProbeRestoredFile(path)).ConfigureAwait(true);
                        shouldLoad = !probe.OnlineOnly && probe.Length <= EagerRestoredFileBytes - eagerBytes;
                        if (probe.OnlineOnly)
                            tab.ContentLoadError = "This file is online-only. Choose Load document to download it; restoring the workspace did not download it.";
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                    or ArgumentException or System.ComponentModel.Win32Exception)
                {
                    tab.ContentLoadError = "The file could not be loaded. Its saved tab is kept; check the drive or permissions and retry. " + PlainProblem(ex);
                }
            }
            if (shouldLoad && await LoadRestoredTabAsync(tab).ConfigureAwait(true))
            {
                eagerCount++;
                var length = tab.Session.Baseline?.Length ?? 0;
                eagerBytes = eagerBytes > long.MaxValue - length ? long.MaxValue : eagerBytes + length;
            }
            return tab;
        }

        Documents.DocumentTab? selected = null;
        if (activeIndex >= 0) selected = await RestoreTabAsync(activeIndex, select: true).ConfigureAwait(true);
        for (var index = 0; index < states.Length; index++)
        {
            if (_disposed || _sessionExitCommitted || !OpenWorkspaces.Contains(workspace)) return;
            if (index == activeIndex) continue;
            var tab = await RestoreTabAsync(index, select: selected is null).ConfigureAwait(true);
            selected ??= tab;
            if ((index + 1) % 8 == 0 && UiDispatcher is { } dispatcher)
                await dispatcher.YieldAsync().ConfigureAwait(true);
        }
        if (activeIndex >= 0 && created.TryGetValue(activeIndex, out var first) && Tabs.Contains(first))
        {
            var earlier = created.Where(item => item.Key < activeIndex && Tabs.Contains(item.Value)).OrderBy(item => item.Key).LastOrDefault().Value;
            if (earlier is not null)
            {
                var from = Tabs.IndexOf(first);
                var after = Tabs.IndexOf(earlier);
                var destination = from < after ? after : after + 1;
                if (from != destination && destination < Tabs.Count) Tabs.Move(from, destination);
            }
        }
        if (Enum.TryParse<ViewMode>(context.ViewMode, out var mode) && Enum.IsDefined(mode))
        {
            workspace.PreferredViewMode = mode;
            if (ReferenceEquals(Workspace, workspace)) ViewMode = mode;
        }
    }

    private static string? WorkspaceDocumentPath(WorkspaceSession workspace, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Length > 4096 || Path.IsPathFullyQualified(relative)) return null;
        try
        {
            var path = Path.GetFullPath(Path.Combine(workspace.Root, relative));
            return workspace.IsInside(path) ? path : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    partial void OnViewModeChanged(ViewMode value)
    {
        if (Workspace is { } workspace) workspace.PreferredViewMode = value;
    }
}
