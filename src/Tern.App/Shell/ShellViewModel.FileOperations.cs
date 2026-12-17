using System.Security.Cryptography;
using Tern.App.Documents;
using Tern.Domain.Documents;
using Tern.Filesystem;
using Tern.Workspaces;

namespace Tern.App.Shell;

public sealed partial class ShellViewModel
{
    /// <summary>Folders of the workspace that owns <paramref name="path"/> that it could be moved into, excluding itself and its own subfolders.</summary>
    public IReadOnlyList<string> MoveDestinations(string path)
    {
        var full = Path.GetFullPath(path);
        var workspace = WorkspaceForPath(full);
        if (workspace is null) return [];
        var isFolder = Directory.Exists(full);
        var folders = new List<string> { workspace.Root };
        folders.AddRange(workspace.Snapshot.Files.Select(f => Path.GetDirectoryName(f.FullPath)!).Distinct(WorkspacePaths.Comparer));
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System, IgnoreInaccessible = true };
            folders.AddRange(Directory.EnumerateDirectories(workspace.Root, "*", options).Where(d => !Path.GetFileName(d).StartsWith('.')).Take(5000));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var current = Path.GetDirectoryName(full);
        return [.. folders.Select(Path.GetFullPath).Distinct(WorkspacePaths.Comparer)
            .Where(d => workspace.IsInside(d + Path.DirectorySeparatorChar) || SamePath(d, workspace.Root))
            .Where(d => !SamePath(d, current ?? string.Empty))
            .Where(d => !isFolder || !(SamePath(d, full) || d.StartsWith(full.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            .Order(WorkspacePaths.Comparer)];
    }

    /// <summary>Moves a file or folder into another folder of its workspace, repairing links and migrating everything keyed by its path.</summary>
    public Task<bool> MovePathAsync(string path, string destinationDirectory, bool keepBoth = false) => RelocateAsync(path, IdentityChangeKind.Move,
        full =>
        {
            var target = Path.Combine(Path.GetFullPath(destinationDirectory), Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar)));
            return keepBoth && (File.Exists(target) || Directory.Exists(target)) && !SamePath(full, target)
                ? WorkspaceFileOperations.KeepBothName(Path.GetFullPath(destinationDirectory), full) : target;
        },
        (workspace, full) => workspace is null ? MoveStandaloneAsync(full, destinationDirectory) : workspace.FileOperations.MoveAsync(full, destinationDirectory, keepBoth ? CollisionPolicy.AutoRename : CollisionPolicy.Fail));

    private static Task<FileOperationResult> MoveStandaloneAsync(string source, string destination)
    {
        if (Directory.Exists(source)) throw new IOException("Choose a local file.");
        var target = Path.Combine(destination, Path.GetFileName(source));
        File.Move(source, target, overwrite: false);
        return Task.FromResult(FileOperationResult.Ok(target));
    }

    /// <summary>Renames a folder, repairing links and migrating everything keyed by the paths inside it.</summary>
    public Task<bool> RenameFolderAsync(string folderPath, string newName) => RelocateAsync(folderPath, IdentityChangeKind.Rename,
        full => Path.Combine(Path.GetDirectoryName(full.TrimEnd(Path.DirectorySeparatorChar)) ?? full, newName),
        (workspace, full) => workspace!.FileOperations.RenameAsync(full, newName), requireFolder: true);

    private Task<bool> RelocateAsync(string path, IdentityChangeKind kind, Func<string, string> predictTarget,
        Func<WorkspaceSession?, string, Task<FileOperationResult>> operate, bool requireFolder = false) =>
        TrackPreparationAsync(kind == IdentityChangeKind.Move ? "Moving Library item" : "Renaming Library folder", path,
        (activity, cancellation) => SerializeIdentityAsync(async () =>
    {
        LastRenameRepairPlan = null;
        if (_disposed) return false;
        var verb = kind == IdentityChangeKind.Move ? "move" : "rename";
        var changed = false;
        try
        {
            activity.Report("Validating the item and destination");
            cancellation.Token.ThrowIfCancellationRequested();
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var workspace = WorkspaceForPath(full);
            if (workspace is null && (requireFolder || !File.Exists(full)))
            { SetStatus("Only items inside an open workspace can be " + verb + "d.", StatusSeverity.Warning); return false; }
            var target = Path.GetFullPath(predictTarget(full));
            var source = await ProbePathAsync(full, target, cancellation.Token).ConfigureAwait(true);
            var isFolder = source.IsFolder;
            if (!isFolder && (requireFolder || !source.IsFile))
            { SetStatus("Choose an existing " + (requireFolder ? "folder" : "file or folder") + " to " + verb + ".", StatusSeverity.Warning); return false; }
            if (FolderBlockedReason(full, isFolder, verb, source.Attributes) is { } blocked) { SetStatus(blocked, StatusSeverity.Warning); return false; }
            var caseOnly = SamePath(full, target) && !string.Equals(full, target, StringComparison.Ordinal);
            if (!caseOnly && SamePath(full, target)) return true;
            if (!caseOnly && source.TargetExists)
            { SetStatus("That name already exists in the destination. Choose another name or folder.", StatusSeverity.Warning); return false; }
            activity.Report("Preparing a complete path-migration plan");
            var snapshot = await CaptureFileTreeAsync(full, activity, cancellation.Token).ConfigureAwait(true);
            if (snapshot is null)
            {
                var planFailure = $"Tern can review up to {FolderPlanEntryLimit:N0} items, including the selected folder; nothing was changed because the plan was incomplete.";
                activity.Fail(planFailure); SetStatus(planFailure, StatusSeverity.Warning); return false;
            }
            var plannedFiles = snapshot.Entries.Where(entry => !entry.IsDirectory).Select(entry =>
                (entry.Path, isFolder ? Path.Combine(target, Path.GetRelativePath(full, entry.Path)) : target)).ToArray();
            var planningWorkspaces = OpenWorkspaces.Where(item => item.IsInside(full))
                .Select(item => (Workspace: item, Revision: item.Graph.Revision, item.Profile)).ToArray();
            var planningTabs = CapturePlanningTabs(full, isFolder, planningWorkspaces.Select(item => item.Workspace).ToArray());
            var tabStates = CaptureTabSnapshots(planningTabs);
            activity.Report("Planning affected links; no files changed");
            var repairs = await PlanRepairsAsync(full, target, cancellation.Token).ConfigureAwait(true);
            activity.Report("Revalidating the item and open edits");
            var current = await CaptureFileTreeAsync(full, activity, cancellation.Token).ConfigureAwait(true);
            var currentWorkspaces = OpenWorkspaces.Where(item => item.IsInside(full)).ToArray();
            if (_disposed || current is null || !snapshot.Entries.SequenceEqual(current.Entries)
                || !ReferenceEquals(WorkspaceForPath(full), workspace)
                || FolderBlockedReason(full, isFolder, verb, source.Attributes) is not null
                || currentWorkspaces.Length != planningWorkspaces.Length
                || planningWorkspaces.Any(item => !currentWorkspaces.Contains(item.Workspace)
                    || item.Workspace.Graph.Revision != item.Revision || item.Workspace.Profile != item.Profile)
                || !TabSnapshotsMatch(CapturePlanningTabs(full, isFolder, currentWorkspaces), tabStates))
            {
                var changedDuringPlan = "The item, workspace, links or open edits changed while Tern was preparing the operation. Nothing was moved; review and try again.";
                activity.Fail(changedDuringPlan); SetStatus(changedDuringPlan, StatusSeverity.Warning); return false;
            }
            cancellation.Commit(activity);
            activity.Report("Updating the file-system location");
            var result = await Task.Run(() => operate(workspace, full)).ConfigureAwait(true);
            if (!result.Succeeded || result.Path is null)
            { activity.Fail(result.Message ?? "The file-system operation did not succeed."); SetStatus("Could not " + verb + ": " + result.Message, StatusSeverity.Error); return false; }
            changed = true;
            activity.Report("Location changed; updating path references and history");
            var warnings = await ApplyIdentityChangeAsync(new IdentityChange(full, result.Path, kind, isFolder, plannedFiles)).ConfigureAwait(true);
            foreach (var tab in Tabs) OnTabStateChanged(tab.Session, EventArgs.Empty);
            LastRenameRepairPlan = repairs;
            activity.Report("Location changed; refreshing workspace files and index");
            warnings = [.. warnings, .. await RescanAffectedAsync(full, result.Path).ConfigureAwait(true)];
            if (!SaveSession()) warnings = [.. warnings, "The updated session could not be saved: " + SessionSaveFailure];
            var name = Path.GetFileName(result.Path);
            var message = (kind == IdentityChangeKind.Move ? "Moved " : "Renamed ") + name
                + (repairs is { TotalEdits: > 0 } ? ". Review the proposed link updates before applying them." : ".")
                + (warnings.Count > 0 ? " " + string.Join(" ", warnings) : string.Empty);
            SetStatus(message, warnings.Count > 0 ? StatusSeverity.Warning : StatusSeverity.Success);
            activity.Complete(message, warnings.Count > 0,
                (kind == IdentityChangeKind.Move ? "Moved" : "Renamed") +
                (warnings.Count > 0 ? " with warning" : repairs is { TotalEdits: > 0 } ? "; link changes await review" : ""));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { activity.Fail((changed ? "The location changed, but follow-up work failed: " : "") + ex.Message); SetStatus("Could not " + verb + ": " + Tern.App.Shell.UserProblem.Plain(ex), StatusSeverity.Error); return false; }
    }, parentActivity: activity, cancellationToken: cancellation.Token));

    /// <summary>Copies a file or folder next to itself ("name copy.ext"). The copy is a new document: it gets no history, but keeps linked-image permissions.</summary>
    public Task<bool> DuplicatePathAsync(string path) => CopyCoreAsync(path, "Duplicating Library item",
        (workspace, full) => workspace.Duplicate(full));

    /// <summary>Copies a file or folder into another folder of its workspace. With <paramref name="keepBoth"/> a taken name gets a free "(2)" name instead of failing.</summary>
    public Task<bool> CopyPathAsync(string path, string destinationDirectory, bool keepBoth = false) => CopyCoreAsync(path, "Copying Library item",
        (workspace, full) => workspace.CopyInto(full, destinationDirectory, keepBoth ? CollisionPolicy.AutoRename : CollisionPolicy.Fail));

    private Task<bool> CopyCoreAsync(string path, string title, Func<WorkspaceFileOperations, string, FileOperationResult> copy) => TrackPreparationAsync(title, path,
        (activity, cancellation) => SerializeIdentityAsync(async () =>
    {
        LastRenameRepairPlan = null;
        if (_disposed) return false;
        var copied = false;
        try
        {
            activity.Report("Validating the source to duplicate");
            cancellation.Token.ThrowIfCancellationRequested();
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var workspace = WorkspaceForPath(full);
            if (workspace is null && !File.Exists(full))
            { SetStatus("Only items inside an open workspace can be duplicated.", StatusSeverity.Warning); return false; }
            var source = await ProbePathAsync(full, null, cancellation.Token).ConfigureAwait(true);
            var isFolder = source.IsFolder;
            if (!isFolder && !source.IsFile) { SetStatus("Choose an existing file or folder to duplicate.", StatusSeverity.Warning); return false; }
            activity.Report("Preparing a complete path-migration plan");
            var snapshot = await CaptureFileTreeAsync(full, activity, cancellation.Token).ConfigureAwait(true);
            if (snapshot is null)
            {
                var message = $"Tern can review up to {FolderPlanEntryLimit:N0} items, including the selected folder; nothing was duplicated because the plan was incomplete.";
                activity.Fail(message); SetStatus(message, StatusSeverity.Warning); return false;
            }
            var tabStates = CaptureTabSnapshots(isFolder ? FolderTabs(full) : DeletionTabs(full));
            activity.Report("Revalidating the source and open edits");
            var current = await CaptureFileTreeAsync(full, activity, cancellation.Token).ConfigureAwait(true);
            if (_disposed || current is null || !snapshot.Entries.SequenceEqual(current.Entries)
                || !ReferenceEquals(WorkspaceForPath(full), workspace)
                || !TabSnapshotsMatch(isFolder ? FolderTabs(full) : DeletionTabs(full), tabStates))
            {
                var message = "The item or its open edits changed while Tern was preparing the copy. Nothing was duplicated; review and try again.";
                activity.Fail(message); SetStatus(message, StatusSeverity.Warning); return false;
            }
            cancellation.Commit(activity);
            activity.Report("Copying the selected item");
            var result = await Task.Run(() => copy(workspace?.FileOperations ?? new WorkspaceFileOperations(Path.GetDirectoryName(full)!), full)).ConfigureAwait(true);
            if (!result.Succeeded || result.Path is null)
            { activity.Fail(result.Message ?? "The copy did not succeed."); SetStatus("Could not duplicate: " + result.Message, StatusSeverity.Error); return false; }
            copied = true;
            if (workspace is null) Recent.AddFile(result.Path);
            activity.Report("Copy created; updating references and linked-image permissions");
            var plannedFiles = snapshot.Entries.Where(entry => !entry.IsDirectory && (!isFolder || entry.LinkTarget is null))
                .Select(entry => (entry.Path, isFolder ? Path.Combine(result.Path, Path.GetRelativePath(full, entry.Path)) : result.Path)).ToArray();
            var warnings = (await ApplyIdentityChangeAsync(new IdentityChange(full, result.Path, IdentityChangeKind.Duplicate, isFolder, plannedFiles)).ConfigureAwait(true)).ToList();
            if (result.Message is { Length: > 0 } note) warnings.Add(note);
            activity.Report("Copy created; refreshing workspace files and index");
            warnings.AddRange(await RescanAffectedAsync(result.Path).ConfigureAwait(true));
            SetStatus("Created " + Path.GetFileName(result.Path) + "." + (warnings.Count > 0 ? " " + string.Join(" ", warnings) : string.Empty),
                warnings.Count > 0 ? StatusSeverity.Warning : StatusSeverity.Success);
            activity.Complete(warnings.Count > 0 ? string.Join(" ", warnings) : null, warnings.Count > 0,
                warnings.Count > 0 ? "Duplicated with warning" : "Duplicated");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { activity.Fail((copied ? "The copy was created, but follow-up work failed: " : "") + ex.Message); SetStatus("Could not duplicate: " + Tern.App.Shell.UserProblem.Plain(ex), StatusSeverity.Error); return false; }
    }, parentActivity: activity, cancellationToken: cancellation.Token));

    private string? FolderBlockedReason(string full, bool isFolder, string verb, FileAttributes attributes)
    {
        if (!isFolder) return null;
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            return "A link to a folder cannot be " + verb + "d from Tern. Use File Explorer.";
        if (OpenWorkspaces.Any(w => WorkspacePaths.PathsEqual(w.Root, full) || WorkspacePaths.IsUnder(full, w.Root)))
            return "This folder is, or contains, an open workspace. Close that workspace first.";
        return null;
    }

    private sealed record PathProbe(bool IsFolder, bool IsFile, FileAttributes Attributes, bool TargetExists);

    private static Task<PathProbe> ProbePathAsync(string path, string? target, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var folder = Directory.Exists(path);
        var file = !folder && File.Exists(path);
        var attributes = folder || file ? File.GetAttributes(path) : FileAttributes.Normal;
        var targetExists = target is not null && (File.Exists(target) || Directory.Exists(target));
        token.ThrowIfCancellationRequested();
        return new PathProbe(folder, file, attributes, targetExists);
    }, token);

    private List<DocumentTab> CapturePlanningTabs(string path, bool isFolder, IReadOnlyList<WorkspaceSession> workspaces) =>
        Tabs.Where(tab => tab.FilePath is { } file && (MapPath(file, path, path, isFolder) is not null || workspaces.Any(workspace => workspace.IsInside(file)))
            || tab.FilePath is null && tab.RecoveredFromPath is { } recovered && MapPath(recovered, path, path, isFolder) is not null).ToList();

    private static List<DeletionSnapshot> CaptureTabSnapshots(IEnumerable<DocumentTab> tabs) =>
        tabs.Select(tab => new DeletionSnapshot(tab, tab.Session.Revision, tab.Session.Baseline, tab.FilePath, tab.RecoveredFromPath)).ToList();

    private static bool TabSnapshotsMatch(List<DocumentTab> current, IReadOnlyList<DeletionSnapshot> snapshots) =>
        current.Count == snapshots.Count && snapshots.All(snapshot => current.Contains(snapshot.Tab)
            && snapshot.Tab.Session.IsCurrent(snapshot.Revision) && snapshot.Tab.Session.Baseline == snapshot.Baseline
            && snapshot.Tab.FilePath == snapshot.FilePath && snapshot.Tab.RecoveredFromPath == snapshot.RecoveredFromPath);

    private async Task<List<string>> RescanAffectedAsync(params string[] paths)
    {
        var warnings = new List<string>();
        foreach (var workspace in OpenWorkspaces.Where(w => paths.Any(w.IsInside)).ToList())
        {
            try { await workspace.RescanTreeAsync().ConfigureAwait(true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { warnings.Add("Workspace refresh failed: " + PlainProblem(ex)); }
        }
        return warnings;
    }

    /// <summary>Recycles a confirmed folder with everything in it, then retires every Tern reference to the files it held.</summary>
    public Task<bool> DeleteFolderAsync(string folderPath, ILocalFileDeletion service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return TrackPreparationAsync("Recycling Library folder", folderPath, (activity, cancellation) => SerializeIdentityAsync(async () =>
        {
            if (_disposed) return false;
            LastRenameRepairPlan = null;
            string full;
            List<string> files;
            FileTreeSnapshot snapshot;
            WorkspaceSession ownerWorkspace;
            FileAttributes folderAttributes;
            try
            {
                activity.Report("Validating the folder and affected documents");
                cancellation.Token.ThrowIfCancellationRequested();
                full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
                if (WorkspaceForPath(full) is not { } owner) { SetStatus("Only folders inside an open workspace can be moved to the Recycle Bin.", StatusSeverity.Warning); return false; }
                ownerWorkspace = owner;
                var source = await ProbePathAsync(full, null, cancellation.Token).ConfigureAwait(true);
                if (!source.IsFolder) { SetStatus("Choose an existing local folder.", StatusSeverity.Warning); return false; }
                folderAttributes = source.Attributes;
                if (FolderBlockedReason(full, true, "recycle", folderAttributes) is { } blocked) { SetStatus(blocked, StatusSeverity.Warning); return false; }
                activity.Report("Checking folder contents; no files changed");
                var captured = await CaptureFileTreeAsync(full, activity, cancellation.Token).ConfigureAwait(true);
                if (captured is null)
                {
                    var message = $"Tern can review up to {FolderPlanEntryLimit:N0} items, including the selected folder; it was not moved to the Recycle Bin because its contents could not be fully reviewed.";
                    activity.Fail(message); SetStatus(message, StatusSeverity.Warning); return false;
                }
                snapshot = captured;
                files = snapshot.Entries.Where(entry => !entry.IsDirectory).Select(entry => entry.Path).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { activity.Fail(ex.Message); SetStatus("Tern could not check this folder, so it was not moved to the Recycle Bin. Check that it is available and try again: " + Tern.App.Shell.UserProblem.Plain(ex), StatusSeverity.Error); return false; }

            var targets = FolderTabs(full).Select(tab => new DeletionSnapshot(tab, tab.Session.Revision, tab.Session.Baseline, tab.FilePath, tab.RecoveredFromPath)).ToList();
            try
            {
                if (!await FolderTargetsMatchDiskAsync(targets, cancellation.Token).ConfigureAwait(true))
                { SetStatus("A document in this folder changed on disk. Review or reload it before recycling the folder.", StatusSeverity.Warning); return false; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { activity.Fail(ex.Message); SetStatus("Tern could not verify an open document, so the folder was not recycled: " + PlainProblem(ex), StatusSeverity.Error); return false; }
            cancellation.Token.ThrowIfCancellationRequested();
            activity.WaitForUser("Confirm folder recycling; no changes made");
            if (!await _dialogs.ConfirmDeleteFolderAsync(full, files.Count, targets.Count, targets.Count(t => t.Tab.IsDirty)).ConfigureAwait(true))
            { activity.Cancel("Canceled; the folder, documents and application references were kept."); return false; }
            cancellation.Token.ThrowIfCancellationRequested();
            activity.Report("Revalidating the confirmed folder and open edits");

            try
            {
                var current = await CaptureFileTreeAsync(full, activity, cancellation.Token).ConfigureAwait(true);
                if (_disposed || current is null || !snapshot.Entries.SequenceEqual(current.Entries)
                    || !ReferenceEquals(WorkspaceForPath(full), ownerWorkspace)
                    || FolderBlockedReason(full, true, "recycle", folderAttributes) is not null || !FolderSnapshotsMatch(full, targets)
                    || !await FolderTargetsMatchDiskAsync(targets, cancellation.Token).ConfigureAwait(true)
                    || !FolderSnapshotsMatch(full, targets))
                { SetStatus("The folder or its open edits changed during confirmation. Nothing was deleted; review and try again.", StatusSeverity.Warning); return false; }
                cancellation.Commit(activity);
                activity.Report("Handing the folder to the Windows Recycle Bin");
                await service.MoveToRecycleBinAsync(full).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or System.ComponentModel.Win32Exception
                || ex is OperationCanceledException && !cancellation.Token.IsCancellationRequested)
            {
                if (ex is OperationCanceledException) activity.Cancel("Windows recycling stopped; application references were kept. Verify the folder in Explorer.");
                else activity.Fail(ex.Message); SetStatus("The folder was not moved to the Recycle Bin. Close any program using it and try again: " + Tern.App.Shell.UserProblem.Plain(ex), StatusSeverity.Error); return false;
            }
            if (await Task.Run(() => Directory.Exists(full)).ConfigureAwait(true))
            { activity.Fail("The folder still exists; application references were kept."); SetStatus("The folder is still there. Close any program using it and try again.", StatusSeverity.Error); return false; }
            if (_disposed) { activity.Complete("The folder was recycled; application shutdown interrupted reference cleanup.", true, "Recycled; cleanup interrupted"); return true; }
            if (!FolderSnapshotsMatch(full, targets))
            { activity.Complete("Save the newer open edits to another location.", true, "Folder recycled; newer edits kept"); SetStatus("The folder was recycled, but newer open edits were kept. Save those documents to another location.", StatusSeverity.Warning); return true; }

            activity.Report("Folder recycled; preserving recovery and updating application references");
            var warnings = new List<string>();
            if (targets.Any(t => t.Tab.IsDirty)) await _recovery.FlushAllAsync().ConfigureAwait(true);
            var keptRecovery = new HashSet<Guid>(targets.Where(t => t.Tab.IsDirty).Select(t => t.Tab.Session.Id));
            foreach (var target in targets) RemoveTab(target.Tab, retireRecovery: false);
            foreach (var key in _viewStates.Keys.Where(k => MapPath(k, full, full, true) is not null).ToList()) _viewStates.Remove(key);
            var retainedClosed = _closedTabs.Where(closed => MapPath(closed, full, full, true) is null).Reverse().ToList();
            _closedTabs.Clear();
            foreach (var closed in retainedClosed) _closedTabs.Push(closed);
            foreach (var kind in new[] { RecentKind.File, RecentKind.Workspace })
                foreach (var entry in Recent.Get(kind).Where(e => MapPath(e.Path, full, full, true) is not null).ToList()) Recent.Remove(kind, entry.Path);
            if (Recent.LastSaveError is { } recentError) warnings.Add("Recent could not be persisted: " + recentError.Message);
            try
            {
                // Unsaved edits the user confirmed discarding stay recoverable alongside the trashed history (R-01).
                var clean = targets.Where(t => !keptRecovery.Contains(t.Tab.Session.Id)).Select(t => t.Tab.Session.Id).ToHashSet();
                foreach (var entry in RecoveryStore.Scan().Entries.Where(e => clean.Contains(e.Record.SessionId))) RecoveryStore.Retire(entry.Record.SessionId);
                foreach (var id in clean) RecoveryStore.Retire(id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { warnings.Add("Recovery history could not be cleared: " + PlainProblem(ex)); }
            try { foreach (var file in files) await HistoryStore.TrashAsync(file).ConfigureAwait(true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { warnings.Add("Saved-text history could not be kept for restoring: " + PlainProblem(ex)); }
            if (!_linkedImages.Forget(full, isFolder: true)) warnings.Add("Linked-image permissions could not be cleared: " + _linkedImages.LastSaveError);
            foreach (var workspace in OpenWorkspaces.Where(w => w.IsInside(full)))
            {
                foreach (var file in files) workspace.ClearUnsavedText(file);
                workspace.Graph.Remove(full);
            }
            activity.Report("Folder recycled; refreshing workspace files and index");
            warnings.AddRange(await RescanAffectedAsync(full).ConfigureAwait(true));
            if (!SaveSession()) warnings.Add("The updated session could not be saved: " + SessionSaveFailure);
            SetStatus(warnings.Count == 0
                ? "Moved the folder to the Windows Recycle Bin. " + RecycleMessages.HistoryNotice
                : "The folder was moved to the Recycle Bin. " + string.Join(" ", warnings), warnings.Count == 0 ? StatusSeverity.Success : StatusSeverity.Warning);
            activity.Complete(warnings.Count > 0 ? string.Join(" ", warnings) : null, warnings.Count > 0,
                warnings.Count > 0 ? "Folder recycled with warning" : "Folder recycled");
            return true;
        }, parentActivity: activity, cancellationToken: cancellation.Token));
    }

    private List<DocumentTab> FolderTabs(string folder) => Tabs.Where(tab =>
        tab.FilePath is { } file && MapPath(file, folder, folder, true) is not null
        || tab.FilePath is null && tab.RecoveredFromPath is { } recovered && MapPath(recovered, folder, folder, true) is not null).ToList();

    private bool FolderSnapshotsMatch(string folder, IReadOnlyList<DeletionSnapshot> snapshots)
    {
        return TabSnapshotsMatch(FolderTabs(folder), snapshots);
    }

    internal Func<string, CancellationToken, Task>? BeforeFileTreePlanEntry { get; set; }
    internal int FolderPlanEntryLimit { get; set; } = MaxIdentityFiles;

    private sealed record FileTreeEntrySnapshot(string Path, bool IsDirectory, FileAttributes Attributes, long Length,
        long CreationTicks, long LastWriteTicks, string? LinkTarget, string? ContentHash, FileContentStamp? Identity);

    private sealed record FileTreeSnapshot(IReadOnlyList<FileTreeEntrySnapshot> Entries);

    private Task<FileTreeSnapshot?> CaptureFileTreeAsync(string folder, ActivityScope activity, CancellationToken token)
    {
        var beforeEntry = BeforeFileTreePlanEntry;
        var entryLimit = FolderPlanEntryLimit;
        return Task.Run<FileTreeSnapshot?>(async () =>
        {
            var pending = new Stack<string>();
            var entries = new List<FileTreeEntrySnapshot>();
            pending.Push(folder);
            while (pending.TryPop(out var path))
            {
                token.ThrowIfCancellationRequested();
                if (beforeEntry is not null) await beforeEntry(path, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(path);
                if (CloudFiles.IsOnlineOnly(attributes))
                    throw new IOException("An item is online-only; make it available locally before continuing: " + path);
                var directory = (attributes & FileAttributes.Directory) != 0;
                FileSystemInfo info = directory ? new DirectoryInfo(path) : new FileInfo(path);
                info.Refresh();
                if (!info.Exists || info.Attributes != attributes) throw new IOException("An item changed while checking the folder: " + path);
                var link = (attributes & FileAttributes.ReparsePoint) != 0 && CloudFiles.IsUnsafeReparsePoint(info);
                var linkTarget = link ? info.LinkTarget ?? throw new IOException("A folder link could not be verified: " + path) : null;
                var length = !directory && !link ? ((FileInfo)info).Length : 0;
                var created = info.CreationTimeUtc.Ticks;
                var written = info.LastWriteTimeUtc.Ticks;
                var identity = FileIdentity.TryGetEntryStamp(path);
                if (OperatingSystem.IsWindows() && identity is null)
                    throw new IOException("An item's identity could not be checked without changing it: " + path);
                string? hash = null;
                if (!directory && !link)
                {
                    await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                        81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    if (stream.Length != length) throw new IOException("A file changed while checking the folder: " + path);
                    hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
                    info.Refresh();
                    if (!info.Exists || info.Attributes != attributes || ((FileInfo)info).Length != length
                        || info.CreationTimeUtc.Ticks != created || info.LastWriteTimeUtc.Ticks != written
                        || identity is not null && identity != FileIdentity.TryGetEntryStamp(path))
                        throw new IOException("A file changed while checking the folder: " + path);
                }
                entries.Add(new(path, directory, attributes, length, created, written, linkTarget, hash, identity));
                if ((entries.Count & 31) == 1)
                    activity.Report("Checking folder contents; no files changed", entries.Count - 1, unitLabel: "items");
                if (!directory || link) continue;
                foreach (var child in Directory.EnumerateFileSystemEntries(path, "*", new EnumerationOptions
                    { AttributesToSkip = 0, IgnoreInaccessible = false }))
                {
                    if (entries.Count + pending.Count >= entryLimit) return null;
                    pending.Push(child);
                }
            }
            foreach (var entry in entries)
            {
                token.ThrowIfCancellationRequested();
                FileSystemInfo info = entry.IsDirectory ? new DirectoryInfo(entry.Path) : new FileInfo(entry.Path);
                info.Refresh();
                if (!info.Exists || info.Attributes != entry.Attributes
                    || info.CreationTimeUtc.Ticks != entry.CreationTicks || info.LastWriteTimeUtc.Ticks != entry.LastWriteTicks
                    || entry.LinkTarget is not null && info.LinkTarget != entry.LinkTarget
                    || !entry.IsDirectory && entry.LinkTarget is null && ((FileInfo)info).Length != entry.Length
                    || entry.Identity is not null && entry.Identity != FileIdentity.TryGetEntryStamp(entry.Path))
                    throw new IOException("An item changed while checking the folder: " + entry.Path);
            }
            var expectedPaths = entries.Select(entry => entry.Path).ToHashSet(WorkspacePaths.Comparer);
            var expectedChildren = new Dictionary<string, int>(WorkspacePaths.Comparer);
            foreach (var entry in entries.Skip(1))
            {
                var parent = Path.GetDirectoryName(entry.Path)!;
                expectedChildren[parent] = expectedChildren.GetValueOrDefault(parent) + 1;
            }
            foreach (var entry in entries.Where(item => item.IsDirectory && item.LinkTarget is null))
            {
                var count = 0;
                foreach (var child in Directory.EnumerateFileSystemEntries(entry.Path, "*", new EnumerationOptions
                    { AttributesToSkip = 0, IgnoreInaccessible = false }))
                {
                    token.ThrowIfCancellationRequested();
                    if (!expectedPaths.Contains(child))
                        throw new IOException("The folder changed while checking its contents: " + entry.Path);
                    count++;
                }
                if (count != expectedChildren.GetValueOrDefault(entry.Path))
                    throw new IOException("The folder changed while checking its contents: " + entry.Path);
            }
            token.ThrowIfCancellationRequested();
            entries.Sort((left, right) => WorkspacePaths.Comparer.Compare(left.Path, right.Path));
            return new FileTreeSnapshot(entries);
        }, token);
    }

    private async Task<bool> FolderTargetsMatchDiskAsync(IReadOnlyList<DeletionSnapshot> targets, CancellationToken token)
    {
        foreach (var target in targets.Where(item => item.FilePath is not null && item.Baseline is not null))
        {
            var path = target.FilePath!;
            var available = await Task.Run(() => !CloudFiles.IsOnlineOnly(FileIdentity.ResolvePhysicalPath(path)), token).ConfigureAwait(true);
            if (!available) throw new IOException("An open document is online-only. Make it available locally before recycling its folder.");
            var disk = await _files.ReadBaselineAsync(path, token).ConfigureAwait(true);
            if (disk is null || !target.Baseline!.SameContentAs(disk)) return false;
        }
        return true;
    }
}
