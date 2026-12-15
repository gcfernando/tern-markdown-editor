using Tern.App.Commands;
using Tern.App.Shell;
using Tern.Recovery;
using Tern.Workspaces;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private bool _workspacePrivacyPending;
    private bool _clearHistoryPending;
    private bool _clearDiscardedPending;

    private async Task ChangeWorkspacePrivacyAsync(WorkspaceSession? requested = null)
    {
        var workspace = requested ?? _shell.Workspace;
        if (workspace is not { IsNamedWorkspace: true } || !_shell.OpenWorkspaces.Contains(workspace))
        { _shell.SetStatus("Open this named workspace before changing its privacy.", StatusSeverity.Info); return; }
        if (_workspacePrivacyPending || _shell.IsBusy)
        { _shell.SetStatus("Wait for the current operation before changing workspace privacy.", StatusSeverity.Info); return; }
        _workspacePrivacyPending = true;
        try
        {
            var makePrivate = !workspace.IsPrivate;
            var message = "Workspace: " + workspace.Name + "\n" + workspace.Root + "\n\n" + (makePrivate
                ? "Private mode removes this workspace's existing saved-text History, search index and recovery copies. Search stays available in memory. New History, crash recovery and Don't save safety copies are disabled. Original notes are NOT encrypted. Save or close dirty notes first. The workspace reopens to apply this change."
                : "Enable protected History and recovery copies and a persistent search index for this workspace. The workspace reopens; original notes are unchanged.");
            if (await PromptWindow.AskAsync(this, "Change workspace privacy", message,
                ["Cancel", makePrivate ? "Make private" : "Enable secondary copies"], 0, 0, makePrivate ? 1 : -1) != 1) return;
            if (!_shell.OpenWorkspaces.Contains(workspace) || _shell.IsBusy)
            { _shell.SetStatus("The workspace or operation changed. Privacy was not changed; try again.", StatusSeverity.Warning); return; }
            RememberCurrentDocumentView();
            var previouslySelected = _shell.Workspace;
            var selectionChanges = 0;
            void WorkspaceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            { if (args.PropertyName == nameof(ShellViewModel.Workspace)) selectionChanges++; }
            _shell.PropertyChanged += WorkspaceChanged;
            try { await _shell.SetWorkspacePrivateAsync(workspace, makePrivate); }
            finally { _shell.PropertyChanged -= WorkspaceChanged; }
            if (requested is not null && previouslySelected is not null && !ReferenceEquals(previouslySelected, workspace)
                && selectionChanges == 1 && _shell.OpenWorkspaces.Contains(previouslySelected)
                && _shell.Workspace is { } reopened && WorkspacePaths.PathsEqual(reopened.Root, workspace.Root))
                _shell.SelectWorkspace(previouslySelected);
        }
        finally { _workspacePrivacyPending = false; }
    }

    private async Task ClearSavedHistoryAsync(bool workspace, WorkspaceSession? requested = null)
    {
        var tab = _shown;
        var owner = workspace ? requested ?? _shell.Workspace : null;
        var name = workspace ? owner?.Name : tab?.DisplayName;
        if (name is null || workspace && (owner is not { IsNamedWorkspace: true } || !_shell.OpenWorkspaces.Contains(owner)))
        { _shell.SetStatus("Open a saved document or named workspace before clearing its history.", StatusSeverity.Info); return; }
        if (_clearHistoryPending || _shell.IsBusy)
        { _shell.SetStatus("Wait for the current operation before clearing history.", StatusSeverity.Info); return; }
        _clearHistoryPending = true;
        try
        {
            var target = workspace ? name + "\n" + owner!.Root : name;
            if (await PromptWindow.AskAsync(this, "Clear saved-text history",
                "Permanently remove saved versions for " + target + "?\n\nSource files stay unchanged. This cannot be undone. Later saves create new versions unless the workspace is Private.",
                ["Cancel", "Clear history"], 0, 0, 1) != 1) return;
            if ((workspace && !_shell.OpenWorkspaces.Contains(owner!)) || _shell.IsBusy)
            { _shell.SetStatus("The workspace or operation changed. History was not cleared; try again.", StatusSeverity.Warning); return; }
            await _shell.ClearHistoryAsync(tab, owner);
        }
        finally { _clearHistoryPending = false; }
    }

    private void ShowDiscardedDrafts()
    {
        try
        {
            var scan = _shell.RecentlyDiscarded();
            if (scan.Corrupt.Count > 0) _shell.SetStatus("Some discarded drafts could not be unlocked or read. Their files were kept.", StatusSeverity.Warning);
            ShowPicker("Filter drafts by name…", "",
                query => scan.Entries.Where(entry => entry.Record.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase))
                    .Select(entry => new PickerItem(entry.Record.DisplayName,
                        entry.Record.SavedAtUtc.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture) + " · opens an unsaved copy", "", entry.Record)).ToArray(),
                item => { if (item.Payload is RecoveryRecord record) _shell.ReopenDiscarded(record); },
                scopeStatusProvider: () => scan.Corrupt.Count == 0 ? "Recently discarded drafts · kept for seven days"
                    : "Recently discarded drafts · Some copies could not be read and were kept.");
            if (scan.Entries.Count > 0) _picker!.AddAction("Clear discarded drafts…", () => _ = ClearDiscardedDraftsAsync(scan));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { _shell.SetStatus("Discarded drafts could not be read: " + _shell.PlainProblem(ex), StatusSeverity.Error); }
    }

    private async Task ClearDiscardedDraftsAsync(RecoveryScan scan)
    {
        if (_clearDiscardedPending) return;
        _clearDiscardedPending = true;
        try
        {
            if (await PromptWindow.AskAsync(this, "Clear discarded drafts",
                $"Permanently remove all {scan.Entries.Count} readable discarded draft copies shown in this tool? This includes drafts hidden by the search filter. This cannot be undone.",
                ["Cancel", "Clear drafts"], 0, 0, 1) != 1) return;
            HideOverlay();
            var cleared = await _shell.ClearDiscardedDraftsAsync(scan.Entries);
            if (_windowClosed) return;
            RefreshRecentMenu();
            if (cleared < scan.Entries.Count)
            {
                ShowDiscardedDrafts();
                _shell.SetStatus($"Cleared {cleared} of {scan.Entries.Count} discarded drafts. Some copies could not be safely removed. Review the list and retry.", StatusSeverity.Warning);
            }
            else
                _shell.SetStatus($"Cleared {cleared} discarded drafts.", StatusSeverity.Success);
        }
        finally { _clearDiscardedPending = false; }
    }
}
