using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Tern.App.Documents;
using Tern.App.Shell;
using Tern.Desktop.ViewModels;
using Tern.Workspaces;
using Tern.App.Commands;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private bool _syncingWorkspaces;
    private string? _documentWorkspaceRoot;

    private void RefreshDocumentWorkspaceContext()
    {
        var root = _shown is { } tab ? WorkspaceRootFor(tab) : null;
        if (string.Equals(root, _documentWorkspaceRoot, StringComparison.OrdinalIgnoreCase)) return;
        _documentWorkspaceRoot = root;
        ClearPreviewResources();
        RefreshPanels();
        RebuildPreview();
    }

    private string? WorkspaceRootFor(DocumentTab tab) => tab.FilePath is { } path
        ? _shell.WorkspaceForPath(path)?.Root
        : tab.IsRecovered && !tab.IsExternalDraft && tab.RecoveredFromPath is { } original ? _shell.WorkspaceForPath(original)?.Root
        : tab.IsExternalDraft || tab.IsStandaloneDraft || tab.IsRecovered ? null : _shell.Workspace?.Root;

    private void OnOpenWorkspacesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RefreshWorkspace();

    private void OnWorkspaceSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_syncingWorkspaces && WorkspaceSelector.SelectedItem is WorkspaceSession workspace) _shell.SelectWorkspace(workspace);
    }

    private async void OnTreeWorkspaceCloseClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        RememberCurrentDocumentView();
        if (sender is Control { DataContext: TreeRow row } && _shell.OpenWorkspaces.FirstOrDefault(w => w.Root == row.FullPath) is { } workspace)
            await _shell.CloseWorkspaceAsync(workspace);
    }

    private void RememberCurrentDocumentView()
    {
        if (_shown is not null) _shell.RememberViewState(_shown, Editor.CaretOffset, Editor.VerticalOffset);
    }

    internal async Task<bool> CreateWorkspaceAtAsync(string parent, string name, Action? physicalCreationCompleted = null)
    {
        var validation = FileNameValidator.Validate(name);
        if (!validation.IsValid) { _shell.StatusMessage = validation.Message ?? "Choose a valid workspace folder name."; return false; }
        var created = await _shell.CreateWorkspaceAsync(Path.Combine(parent, name), physicalCreationCompleted);
        if (created && !_windowClosed) await ShowLibraryViewAsync("Files");
        return created;
    }

    private async Task CreateWorkspaceFromPickerAsync()
    {
        await ShowCreationFormAsync(CreateItemKind.Workspace);
    }

    private async Task OpenExistingWorkspaceAsync()
    {
        if (_dialogs is null) return;
        if (await _dialogs.PickFolderAsync("Open Workspace — choose a named workspace folder") is not { } folder) return;
        // Legacy workspaces were directory roots recorded in application history, with no portable descriptor.
        if (!_shell.IsKnownWorkspace(folder))
        {
            _shell.StatusMessage = "This is a plain folder. Choose Open Folder to browse it, then Make Folder a Workspace… to add content search, or Create Workspace to create a named workspace in a new directory.";
            _dialogs.ShowMessage("Choose a workspace", _shell.StatusMessage);
            return;
        }
        await OpenThenShowFilesAsync(treeReady => _shell.OpenWorkspaceAsync(folder, treeReady: treeReady));
    }

    private void OnExpandAllRootsClick(object? sender, RoutedEventArgs e)
    {
        var expand = (sender as Control)?.Tag as string == "expand";
        if (!expand)
        {
            foreach (var row in _treeRoots.SelectMany(r => r.Flatten()).Where(r => r.IsDirectory)) row.IsExpanded = false;
            _shell.StatusMessage = "All Library folders collapsed.";
            return;
        }

        // Opening every folder of a huge Library would build one control per file and freeze the window, so open level by level up to a budget.
        const int visibleRowBudget = 2000;
        var budget = visibleRowBudget;
        var level = _treeRoots.ToList();
        var complete = true;
        while (level.Count > 0 && complete)
        {
            var next = new List<TreeRow>();
            foreach (var row in level.Where(r => r.IsDirectory))
            {
                if (!row.IsExpanded)
                {
                    if (budget - row.Children.Count < 0 && budget < visibleRowBudget) { complete = false; break; }
                    budget -= row.Children.Count;
                    row.IsExpanded = true;
                }
                next.AddRange(row.Children.Where(c => c.IsDirectory));
            }
            level = next;
        }
        _shell.StatusMessage = complete ? "All Library folders expanded."
            : "Opened the top levels of the Library. This Library is very large, so open deeper folders one at a time or use Search.";
    }

    private async void OnTreePromoteClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Control { DataContext: TreeRow { IsDirectory: true, CanPromote: true } row }) await PromoteFolderFromUiAsync(row.FullPath);
    }

    private WorkspaceSession? OpenWorkspaceSection(object? sender)
    {
        if (sender is Control { DataContext: TreeRow { IsSection: true } row })
            return _shell.OpenWorkspaces.FirstOrDefault(workspace => WorkspacePaths.PathsEqual(workspace.Root, row.FullPath));
        return null;
    }

    private void OnWorkspaceSectionRescanClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (OpenWorkspaceSection(sender) is not { } workspace)
        {
            _shell.SetStatus("Open this workspace or folder before rescanning it.", StatusSeverity.Info);
            return;
        }
        workspace.RequestRescan();
        _shell.SetStatus("Rescanning " + workspace.Name + ". Its documents are unchanged.", StatusSeverity.Info);
    }

    private async void OnWorkspaceSectionPrivacyClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        await RunWorkspaceSectionActionAsync(sender, ChangeWorkspacePrivacyAsync, "change workspace privacy");
    }

    private async void OnWorkspaceSectionClearHistoryClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        await RunWorkspaceSectionActionAsync(sender, workspace => ClearSavedHistoryAsync(true, workspace), "clear workspace history");
    }

    private async Task RunWorkspaceSectionActionAsync(object? sender, Func<WorkspaceSession, Task> action, string operation)
    {
        if (OpenWorkspaceSection(sender) is not { IsNamedWorkspace: true } workspace)
        {
            _shell.SetStatus("Open this named workspace before managing it.", StatusSeverity.Info);
            return;
        }
        try { await action(workspace); }
        catch (Exception ex) { _shell.ReportUnexpectedError(operation, ex); }
    }

    private async Task PromoteFolderFromUiAsync(string? path)
    {
        path ??= _shell.Workspace is { IsNamedWorkspace: false } browsed ? browsed.Root : null;
        if (path is null) return;
        if (_dialogs is null)
        {
            _shell.SetStatus("Cannot make this folder a workspace because the confirmation dialog is unavailable. The folder was not changed.", StatusSeverity.Error);
            return;
        }
        if (!await _dialogs.ConfirmPromoteFolderAsync(path))
        {
            _shell.SetStatus("Folder left as it was.", StatusSeverity.Info);
            return;
        }
        if (await _shell.PromoteFolderAsync(path) && !_windowClosed) await ShowLibraryViewAsync("Files");
    }

    private async void OnTreeCreateClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Control { DataContext: TreeRow { IsDirectory: true } row, Tag: string action }) return;
        var owner = _shell.OpenWorkspaces.FirstOrDefault(w => WorkspacePaths.PathsEqual(w.Root, row.FullPath)) ?? _shell.WorkspaceForPath(row.FullPath);
        if (owner is null) return;
        _shell.SelectWorkspace(owner);
        FileTree.SelectedItem = row;
        if (action == "workspace")
        {
            await ShowCreationFormAsync(CreateItemKind.Workspace, row.FullPath, owner);
        }
        else await CreateWorkspaceEntryAsync(action == "folder");
    }

    private bool _choosingCreationTarget;
    private string? _outsideCreationParent;

    private async void OnGlobalAddCommandClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Control { Tag: string id } || _choosingCreationTarget || _shell.IsBusy) return;
        _choosingCreationTarget = true;
        try { await CreateFromGlobalAddAsync(id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (!_windowClosed)
            {
                _shell.StatusMessage = "Creation could not finish: " + _shell.PlainProblem(ex);
                _dialogs?.ShowMessage("Check the creation location", _shell.StatusMessage + " Check that location before retrying.");
            }
        }
        finally { _choosingCreationTarget = false; }
    }

    private async Task CreateFromGlobalAddAsync(string id)
    {
        if (id is not (CommandIds.NewFile or CommandIds.NewWorkspaceFile or CommandIds.NewFolder or CommandIds.CreateWorkspace)) return;
        if (id == CommandIds.NewFile)
        {
            _shell.NewDocument(standalone: true);
            RefreshLibraryContents();
            await ShowNavAsync("Files");
            _shell.StatusMessage = "New unsaved document. Save As chooses its location.";
            FocusNewDocument();
            return;
        }
        var kind = id == CommandIds.CreateWorkspace ? CreateItemKind.Workspace : id == CommandIds.NewFolder ? CreateItemKind.Folder : CreateItemKind.File;
        await ShowCreationFormAsync(kind);
    }

    private string OutsideCreationParent()
    {
        if (_outsideCreationParent is { } previous && Directory.Exists(previous) && OutsideCreationError(previous) is null) return previous;
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Directory.Exists(documents) && OutsideCreationError(documents) is null ? documents : string.Empty;
    }

    private string? OutsideCreationError(string parent)
    {
        try
        {
            var physical = Tern.Filesystem.FileIdentity.ResolvePhysicalPath(parent);
            return _shell.OpenWorkspaces.Any(w => w.IsNamedWorkspace && (WorkspacePaths.PathsEqual(w.Root, parent) || w.IsInside(parent)
                || WorkspacePaths.IsSameOrUnder(Tern.Filesystem.FileIdentity.ResolvePhysicalPath(w.Root), physical)))
                ? "This parent is inside an open workspace. Choose a separate folder, or cancel and use the selected workspace." : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return "Cannot use this parent folder: " + _shell.PlainProblem(ex); }
    }
}
