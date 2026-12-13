using Tern.Workspaces;

namespace Tern.App.Shell;

public sealed partial class ShellViewModel
{
    /// <summary>
    /// Moves or copies a dropped Library item into a folder of its workspace, then queues just the affected paths for
    /// background indexing. A rejected drop or a failed operation changes neither the files nor the index.
    /// </summary>
    public async Task<bool> DropPathAsync(string source, string destinationDirectory, LibraryDropEffect effect, bool keepBoth = false)
    {
        if (LibraryDrop.Evaluate(source, destinationDirectory, effect) == LibraryDropEffect.None) return false;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDirectory));
        var isFolder = Directory.Exists(full);
        var target = Path.Combine(destination, Path.GetFileName(full));
        var taken = File.Exists(target) || Directory.Exists(target);
        var sameFolderCopy = effect == LibraryDropEffect.Copy && SamePath(Path.GetDirectoryName(full) ?? string.Empty, destination);
        if (taken && (keepBoth || sameFolderCopy)) { keepBoth = true; target = WorkspaceFileOperations.KeepBothName(destination, full); }
        var succeeded = effect == LibraryDropEffect.Move
            ? await MovePathAsync(full, destination, keepBoth).ConfigureAwait(true)
            : await CopyPathAsync(full, destination, keepBoth).ConfigureAwait(true);
        if (!succeeded || WorkspaceForPath(destination) is not { } workspace) return succeeded;
        workspace.QueueReindex(effect == LibraryDropEffect.Move
            ? [new WorkspaceChange(WorkspaceChangeKind.Renamed, target, full, isFolder)]
            : [new WorkspaceChange(WorkspaceChangeKind.Created, target, null, isFolder)]);
        return true;
    }
}
