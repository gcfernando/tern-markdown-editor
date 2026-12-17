using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Tern.App.Shell;
using Tern.Desktop.Services;
using Tern.Desktop.ViewModels;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private string? _treeDragPath;
    private Point _treeDragStart;
    private PointerPressedEventArgs? _treeDragTrigger;
    private bool _relocating;

    private static string? LibraryPathOf(object? context) => context switch
    {
        TreeRow { IsSection: false } row => row.FullPath,
        SideRow { IsOnline: false } row => row.Path,
        Tern.App.Documents.DocumentTab tab => tab.FilePath,
        _ => null,
    };

    private async Task RunRelocationAsync(Func<Task<bool>> operation, string failureTitle)
    {
        if (_relocating || _shell.IsBusy) return;
        _relocating = true;
        try
        {
            var succeeded = await operation();
            if (succeeded) await ReviewRenameLinksAsync();
            else if (_shell.StatusMessage is { Length: > 0 } message && _shell.StatusSeverity != Tern.App.Shell.StatusSeverity.Info)
                await PromptWindow.AskAsync(this, failureTitle, message, ["OK"], 0, 0);
            RefreshWorkspace();
        }
        finally { _relocating = false; }
    }

    private async void OnLibraryMoveClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _libraryRightPress = false;
        if (LibraryPathOf((sender as Control)?.DataContext) is { } path) await MoveWithPickerAsync(path);
    }

    internal async Task MoveWithPickerAsync(string path)
    {
        var workspace = _shell.WorkspaceForPath(path);
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar));
        var destination = workspace is null
            ? await _dialogs!.PickFolderAsync("Move " + name + " to folder")
            : await new MoveToWindow(name, workspace.Root, _shell.MoveDestinations(path)).ShowDialog<string?>(this);
        if (destination is null) return;
        await RunRelocationAsync(() => _shell.MovePathAsync(path, destination), "Cannot move");
    }

    private async void OnLibraryDuplicateClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _libraryRightPress = false;
        if (LibraryPathOf((sender as Control)?.DataContext) is { } path)
            await RunRelocationAsync(() => _shell.DuplicatePathAsync(path), "Cannot duplicate");
    }

    private void OnLibraryRevealClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _libraryRightPress = false;
        var context = (sender as Control)?.DataContext;
        var path = context is SideRow { CanRename: true, Path: { } local } ? local : LibraryPathOf(context);
        if (path is not null) _launcher.RevealInFileManager(path);
    }

    private async void OnFolderRenameClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _libraryRightPress = false;
        if (LibraryPathOf((sender as Control)?.DataContext) is not { } path) return;
        var parent = Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar)) ?? path;
        var name = await new FileNameWindow(true, "Rename the folder in " + parent, true, Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)), "Rename folder",
            candidate => string.Equals(candidate, Path.GetFileName(path), StringComparison.Ordinal) || !Directory.Exists(Path.Combine(parent, candidate)) && !File.Exists(Path.Combine(parent, candidate))
                ? null : "That name already exists in this folder. Choose another name.").ShowDialog<string?>(this);
        if (name is null) return;
        await RunRelocationAsync(() => _shell.RenameFolderAsync(path, name), "Cannot rename");
    }

    private async void OnFolderRecycleClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _libraryRightPress = false;
        await DeleteLibraryItemAsync((sender as Control)?.DataContext);
    }

    private void OnTreeRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control control && e.GetCurrentPoint(control).Properties.IsLeftButtonPressed) { _treeDragStart = e.GetPosition(this); _treeDragTrigger = e; }
        else _treeDragStart = default;
    }

    private async void OnTreeRowPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_treeDragPath is not null || _relocating || _treeDragStart == default || _treeDragTrigger is not { } trigger) return;
        if (sender is not Control { DataContext: TreeRow { IsSection: false, IsWorkspace: false } row } || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var delta = e.GetPosition(this) - _treeDragStart;
        if (Math.Abs(delta.X) < 8 && Math.Abs(delta.Y) < 8) return;
        _treeDragStart = default;
        _treeDragPath = row.FullPath;
        var status = (_shell.StatusMessage, _shell.StatusSeverity);
        try
        {
            var transfer = new DataTransfer();
            transfer.Add(DataTransferItem.CreateText(row.FullPath));
            await DragDrop.DoDragDropAsync(trigger, transfer, DragDropEffects.Move | DragDropEffects.Copy);
        }
        finally
        {
            _treeDragPath = null;
            ClearDropFeedback();
            if (_dropHint is not null && _shell.StatusMessage == _dropHint) _shell.SetStatus(status.StatusMessage ?? string.Empty, status.StatusSeverity);
            _dropHint = null;
        }
    }

    private Control? _dropRow;
    private string? _dropHint;

    private void ClearDropFeedback()
    {
        _dropRow?.Classes.Set("drop", false);
        _dropRow = null;
    }

    private (string? Folder, LibraryDropEffect Effect, Control? Row) ResolveDrop(object? sender, DragEventArgs e, string source)
    {
        string? folder = sender switch
        {
            Control { DataContext: TreeRow { IsSection: false } row } => row.IsDirectory ? row.FullPath : Path.GetDirectoryName(row.FullPath),
            _ => _shell.WorkspaceForPath(source)?.Root,
        };
        if (folder is null) return (null, LibraryDropEffect.None, null);
        var modifiers = e.KeyModifiers;
        var requested = LibraryDrop.EffectFor(modifiers.HasFlag(KeyModifiers.Control), modifiers.HasFlag(KeyModifiers.Shift),
            modifiers.HasFlag(KeyModifiers.Alt), LibraryDrop.SameDrive(source, folder));
        var owner = _shell.WorkspaceForPath(source);
        var inside = owner is not null && (Tern.Workspaces.WorkspacePaths.PathsEqual(owner.Root, folder) || owner.IsInside(folder + Path.DirectorySeparatorChar));
        var effect = inside ? LibraryDrop.Evaluate(source, folder, requested) : LibraryDropEffect.None;
        return (folder, effect, sender is Control { DataContext: TreeRow { IsSection: false, IsDirectory: true } } target ? target : null);
    }

    private void ShowDropFeedback(string source, string? folder, LibraryDropEffect effect, Control? row)
    {
        if (!ReferenceEquals(row, _dropRow) || effect == LibraryDropEffect.None) ClearDropFeedback();
        if (effect != LibraryDropEffect.None && row is not null) { row.Classes.Set("drop", true); _dropRow = row; }
        var name = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar));
        var target = folder is null ? "this folder" : Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } leaf ? leaf : folder;
        _dropHint = effect switch
        {
            LibraryDropEffect.Move => $"Move {name} to {target}",
            LibraryDropEffect.Copy => $"Copy {name} to {target}",
            _ => "Cannot drop here",
        };
        _shell.SetStatus(_dropHint, Tern.App.Shell.StatusSeverity.Info);
    }

    private void OnTreeRowDragOver(object? sender, DragEventArgs e)
    {
        if (_treeDragPath is not { } source) return;
        e.Handled = true;
        var (folder, effect, row) = ResolveDrop(sender, e, source);
        e.DragEffects = effect switch { LibraryDropEffect.Move => DragDropEffects.Move, LibraryDropEffect.Copy => DragDropEffects.Copy, _ => DragDropEffects.None };
        ShowDropFeedback(source, folder, effect, row);
    }

    private async void OnTreeRowDrop(object? sender, DragEventArgs e)
    {
        if (_treeDragPath is not { } source) return;
        e.Handled = true;
        var (folder, effect, _) = ResolveDrop(sender, e, source);
        ClearDropFeedback();
        if (folder is null || effect == LibraryDropEffect.None) return;
        await DropLibraryItemAsync(source, folder, effect);
    }

    private void OnTreeBackgroundDragOver(object? sender, DragEventArgs e)
    {
        if (_treeDragPath is not { } source || e.Handled) return;
        e.Handled = true;
        var (folder, effect, _) = ResolveDrop(sender, e, source);
        e.DragEffects = effect switch { LibraryDropEffect.Move => DragDropEffects.Move, LibraryDropEffect.Copy => DragDropEffects.Copy, _ => DragDropEffects.None };
        ShowDropFeedback(source, folder, effect, null);
    }

    private async void OnTreeBackgroundDrop(object? sender, DragEventArgs e)
    {
        if (_treeDragPath is not { } source || e.Handled) return;
        e.Handled = true;
        var (folder, effect, _) = ResolveDrop(sender, e, source);
        ClearDropFeedback();
        if (folder is null || effect == LibraryDropEffect.None) return;
        await DropLibraryItemAsync(source, folder, effect);
    }

    /// <summary>Applies a drop. A taken name asks whether to keep both; cancelling leaves every file and the index unchanged.</summary>
    internal async Task<bool> DropLibraryItemAsync(string source, string folder, LibraryDropEffect effect)
    {
        var name = Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar));
        var target = Path.Combine(folder, name);
        var keepBoth = false;
        if (File.Exists(target) || Directory.Exists(target))
        {
            if (LibraryDrop.Evaluate(source, folder, effect) == LibraryDropEffect.None) return false;
            var verb = effect == LibraryDropEffect.Copy ? "copy" : "move";
            if (!string.Equals(Path.GetDirectoryName(source.TrimEnd(Path.DirectorySeparatorChar)), folder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) || effect != LibraryDropEffect.Copy)
            {
                var choice = await PromptWindow.AskAsync(this, "Name already exists",
                    $"“{name}” already exists in this folder. Tern never overwrites; keep both items to {verb} it under a new name.", ["Keep both", "Cancel"], 0, 1);
                if (choice != 0) return false;
            }
            keepBoth = true;
        }
        var succeeded = false;
        await RunRelocationAsync(async () => succeeded = await _shell.DropPathAsync(source, folder, effect, keepBoth), effect == LibraryDropEffect.Copy ? "Cannot copy" : "Cannot move");
        return succeeded;
    }
}
