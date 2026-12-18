using Tern.App.Documents;

namespace Tern.App.Shell;

public sealed partial class ShellViewModel
{
    private bool _confirmingClose;
    public event Func<WorkspaceSession, Task<bool>>? WorkspaceClosing;

    /// <summary>Closes a workspace and its document tabs after all save decisions have succeeded.</summary>
    public Task<bool> CloseWorkspaceAsync(WorkspaceSession? workspace = null) => SerializeWorkspacesAsync(async () =>
    {
        workspace ??= Workspace;
        if (workspace is null || !OpenWorkspaces.Contains(workspace)) return true;
        var activePath = WorkspaceActivePath(workspace);
        var tabs = Tabs.Where(t => t.FilePath is { } path && ReferenceEquals(WorkspaceForPath(path), workspace)).ToList();
        if (!await ConfirmCloseAsync(tabs).ConfigureAwait(true)) return false;
        if (Tabs.Any(t => !tabs.Contains(t) && t.FilePath is { } path && ReferenceEquals(WorkspaceForPath(path), workspace)))
        { StatusMessage = "Another document opened in this workspace while closing. Review it and try again."; return false; }
        var reviewed = tabs.Select(tab => (Tab: tab, tab.Session.Revision, tab.FilePath)).ToArray();
        if (!await PersistMetadataAsync(async () => (await SaveWorkspaceContextAsync(workspace, activePath).ConfigureAwait(true)) is { } failure ? [failure] : [], exiting: false).ConfigureAwait(true)) return false;
        if (reviewed.Any(state => state.Tab.Session.Revision != state.Revision || state.Tab.FilePath != state.FilePath)
            || Tabs.Any(t => !tabs.Contains(t) && t.FilePath is { } path && ReferenceEquals(WorkspaceForPath(path), workspace)))
        { StatusMessage = "A workspace document changed while saving its context. No documents were closed; review it and try again."; return false; }
        if (!await ConfirmWorkspaceParticipantsAsync([workspace]).ConfigureAwait(true)) return false;
        if (reviewed.Any(state => state.Tab.Session.Revision != state.Revision || state.Tab.FilePath != state.FilePath)
            || Tabs.Any(t => !tabs.Contains(t) && t.FilePath is { } path && ReferenceEquals(WorkspaceForPath(path), workspace)))
        { StatusMessage = "A workspace document changed while preparing to close. No documents were closed; review it and try again."; return false; }
        foreach (var tab in tabs) RemoveTab(tab, retireRecovery: true);
        DetachWorkspace(workspace);
        StatusMessage = "Workspace closed. Files remain on disk.";
        return true;
    });

    /// <summary>Completes all save decisions before detaching any workspace or document; standalone and unnamed tabs remain open.</summary>
    public Task<bool> CloseAllWorkspacesAsync() => SerializeWorkspacesAsync(async () =>
    {
        var workspaces = OpenWorkspaces.ToList();
        var activePaths = workspaces.ToDictionary(workspace => workspace, WorkspaceActivePath);
        var tabs = Tabs.Where(t => t.FilePath is { } path && workspaces.Any(w => w.IsInside(path))).ToList();
        if (!await ConfirmCloseAsync(tabs).ConfigureAwait(true)) return false;
        if (Tabs.Any(t => !tabs.Contains(t) && t.FilePath is { } path && workspaces.Any(w => w.IsInside(path))))
        { StatusMessage = "Another workspace document opened while closing. Review it and try again."; return false; }
        var reviewed = tabs.Select(tab => (Tab: tab, tab.Session.Revision, tab.FilePath)).ToArray();
        if (!await PersistMetadataAsync(() => SaveWorkspaceContextsAsync(workspaces, activePaths), exiting: false).ConfigureAwait(true)) return false;
        if (reviewed.Any(state => state.Tab.Session.Revision != state.Revision || state.Tab.FilePath != state.FilePath)
            || Tabs.Any(t => !tabs.Contains(t) && t.FilePath is { } path && workspaces.Any(workspace => workspace.IsInside(path))))
        { StatusMessage = "A workspace document changed while saving its context. No documents were closed; review it and try again."; return false; }
        if (!await ConfirmWorkspaceParticipantsAsync(workspaces).ConfigureAwait(true)) return false;
        if (reviewed.Any(state => state.Tab.Session.Revision != state.Revision || state.Tab.FilePath != state.FilePath)
            || Tabs.Any(t => !tabs.Contains(t) && t.FilePath is { } path && workspaces.Any(workspace => workspace.IsInside(path))))
        { StatusMessage = "A workspace document changed while preparing to close. No documents were closed; review it and try again."; return false; }
        foreach (var tab in tabs) RemoveTab(tab, retireRecovery: true);
        foreach (var workspace in workspaces) DetachWorkspace(workspace);
        StatusMessage = "All workspaces closed. Standalone documents and files on disk are unchanged.";
        return true;
    });

    private async Task<bool> ConfirmWorkspaceParticipantsAsync(IEnumerable<WorkspaceSession> workspaces)
    {
        if (WorkspaceClosing is not { } closing) return true;
        foreach (var workspace in workspaces)
            foreach (Func<WorkspaceSession, Task<bool>> participant in closing.GetInvocationList())
                if (!await participant(workspace).ConfigureAwait(true)) return false;
        return true;
    }

    /// <summary>Closes the open documents beneath a folder; the folder and files on disk are untouched.</summary>
    public async Task<bool> CloseFolderDocumentsAsync(string folder)
    {
        var tabs = Tabs.Where(t => t.FilePath is { } path && IsInFolder(path, folder)).ToList();
        if (!await ConfirmCloseAsync(tabs).ConfigureAwait(true)) return false;
        foreach (var tab in tabs) RemoveTab(tab, retireRecovery: true);
        StatusMessage = "Folder documents closed. Files remain on disk.";
        return true;
    }

    public async Task<bool> CloseDocumentsAsync()
    {
        var tabs = Tabs.ToList();
        if (!await ConfirmCloseAsync(tabs).ConfigureAwait(true)) return false;
        foreach (var tab in tabs) RemoveTab(tab, retireRecovery: true);
        return true;
    }

    /// <summary>Persists the reopenable session after save decisions, then retires explicitly closed recovery records.</summary>
    public async Task<bool> PrepareExitAsync(Tern.Workspaces.WindowLayoutHint layout, Func<Task<bool>>? beforeClose = null,
        Func<bool>? stillReadyToClose = null, Func<Task>? flushWindowPreferences = null)
    {
        var tabs = Tabs.ToList();
        if (!await ConfirmCloseAsync(tabs).ConfigureAwait(true)) return false;
        var reviewed = tabs.Select(tab => (Tab: tab, tab.Session.Revision, tab.FilePath)).ToArray();
        // Every document decision is final here; metadata failures can only warn and offer Exit anyway.
        if (!await PersistMetadataAsync(async () =>
        {
            var failures = await SaveWorkspaceContextsAsync(OpenWorkspaces.ToList(), null).ConfigureAwait(true);
            if (!SaveSession(layout)) failures.Add("The session could not be saved: " + SessionSaveFailure);
            if (!await SaveSettingsAsync(transactional: true).ConfigureAwait(true)) failures.Add("Settings could not be saved.");
            return failures;
        }, exiting: true).ConfigureAwait(true)) return false;
        if (beforeClose is not null && !await beforeClose().ConfigureAwait(true)) return false;
        if (beforeClose is not null || flushWindowPreferences is not null)
        {
            if (!await FlushSettingsBeforeExitAsync(flushWindowPreferences).ConfigureAwait(true)) return false;
        }
        if (reviewed.Any(state => state.Tab.Session.Revision != state.Revision || state.Tab.FilePath != state.FilePath)
            || Tabs.Any(tab => !tabs.Contains(tab)))
        { StatusMessage = "A document changed while saving workspace state. The application remains open; review it and try again."; return false; }
        if (stillReadyToClose?.Invoke() == false) return false;
        StopLiveSessionPersistence();
        foreach (var tab in tabs) RemoveTab(tab, retireRecovery: true);
        return true;
    }

    /// <summary>Finishes settings changes made while other exit checkpoints were being flushed.</summary>
    public Task<bool> FlushSettingsBeforeExitAsync(Func<Task>? flushWindowPreferences = null) =>
        PersistMetadataAsync(async () =>
        {
            var failures = new List<string>();
            if (!await FlushSettingsAsync().ConfigureAwait(true)) failures.Add("Settings could not be saved.");
            if (flushWindowPreferences is not null)
            {
                try { await flushWindowPreferences().ConfigureAwait(true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                    or InvalidOperationException or NotSupportedException or ArgumentException)
                { failures.Add("Window positions and sizes could not be saved. " + UserProblem.Plain(ex)); }
            }
            return failures;
        }, exiting: true);

    private async Task<List<string>> SaveWorkspaceContextsAsync(IReadOnlyList<WorkspaceSession> workspaces, Dictionary<WorkspaceSession, string?>? activePaths)
    {
        var failures = new List<string>();
        foreach (var workspace in workspaces)
            if (await SaveWorkspaceContextAsync(workspace, activePaths is null ? WorkspaceActivePath(workspace) : activePaths[workspace]).ConfigureAwait(true) is { } failure)
                failures.Add(failure);
        return failures;
    }

    /// <summary>Runs non-critical metadata writes; on failure asks Retry / Exit anyway / Cancel. Returns false only when the user cancels.</summary>
    private async Task<bool> PersistMetadataAsync(Func<Task<List<string>>> save, bool exiting)
    {
        while (true)
        {
            var failures = await save().ConfigureAwait(true);
            if (failures.Count == 0) return true;
            var details = string.Join(Environment.NewLine, failures);
            var choice = await _dialogs.AskMetadataSaveFailureAsync(details, exiting).ConfigureAwait(true);
            if (choice == MetadataFailureChoice.Retry) continue;
            if (choice == MetadataFailureChoice.Continue)
            {
                SetStatus("Tern could not remember your open tabs and layout, so they may not come back next time. " + string.Join(" ", failures), StatusSeverity.Warning);
                return true;
            }
            SetStatus(string.Join(" ", failures) + (exiting ? " The application remains open." : " No documents were closed."), StatusSeverity.Warning);
            return false;
        }
    }

    private async Task<bool> ConfirmCloseAsync(IReadOnlyList<DocumentTab> tabs)
    {
        if (_confirmingClose)
        {
            SetStatus("Finish the open save prompt first.", StatusSeverity.Info);
            return false;
        }
        _confirmingClose = true;
        var revisions = new Dictionary<DocumentTab, long>();
        var discarded = new List<DocumentTab>();
        try
        {
            // Complete every decision before removing any tab, so Cancel preserves the group.
            foreach (var tab in tabs)
            {
                if (tab.IsDirty)
                {
                    SelectTab(tab, TabActivationReason.Programmatic);
                    var choice = await _dialogs.AskSaveChangesAsync(tab.DisplayName).ConfigureAwait(true);
                    if (choice == SaveChoice.Cancel) return false;
                    if (choice == SaveChoice.Save && (!await SaveTabAsync(tab).ConfigureAwait(true) || tab.IsDirty)) return false;
                    if (choice == SaveChoice.Discard) discarded.Add(tab);
                }
                revisions[tab] = tab.Session.Revision;
            }

            if (revisions.Any(pair => pair.Key.Session.Revision != pair.Value))
            {
                StatusMessage = "A document changed while closing. Review it and try again.";
                return false;
            }
            foreach (var tab in discarded)
                if (!await KeepDiscardedAsync(tab).ConfigureAwait(true)) return false;
            if (revisions.Any(pair => pair.Key.Session.Revision != pair.Value))
            { StatusMessage = "A document changed while keeping its discarded-draft copy. No documents were closed."; return false; }
            return true;
        }
        finally
        {
            _confirmingClose = false;
        }
    }

    private static bool IsInFolder(string path, string folder)
    {
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }
}
