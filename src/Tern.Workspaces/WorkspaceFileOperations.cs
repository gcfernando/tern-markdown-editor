using System.Text;
using Tern.Domain.Text;
using Tern.Filesystem;
using System.Security.Cryptography;

namespace Tern.Workspaces;

public enum FileOperationError
{
    None,
    InvalidName,
    AlreadyExists,
    NotFound,
    OutsideWorkspace,
    InvalidTarget,
    Failed,
}

public enum CollisionPolicy
{
    /// <summary>Report <see cref="FileOperationError.AlreadyExists"/>.</summary>
    Fail,

    /// <summary>Pick a free name by appending " (2)", " (3)", ...</summary>
    AutoRename,
}

/// <summary>Outcome of a file operation. For renames and moves, <see cref="Plan"/> holds the link repairs to apply next.</summary>
public sealed record FileOperationResult(bool Succeeded, string? Path, RepairPlan? Plan, FileOperationError Error, string? Message, CreatedFileReceipt? CreatedFile = null)
{
    internal static FileOperationResult Ok(string path, RepairPlan? plan = null) => new(true, path, plan, FileOperationError.None, null);

    internal static FileOperationResult Fail(FileOperationError error, string message) => new(false, null, null, error, message);
}

/// <summary>
/// Creates, renames, moves and duplicates files and folders inside a workspace. Names are validated, nothing is ever
/// overwritten, and a rename or move returns the <see cref="RepairPlan"/> for the links it breaks (computed before the
/// move, applied by the caller). It does not touch any file content itself.
/// </summary>
public sealed class WorkspaceFileOperations
{
    private readonly string _root;
    private readonly LinkRepairPlanner? _planner;
    internal Action<string>? BeforeDuplicatePublish { get; set; }
    internal Action<string>? AfterCaseRenameHop { get; set; }

    public WorkspaceFileOperations(string root, LinkRepairPlanner? planner = null)
    {
        _root = WorkspacePaths.Normalize(root);
        _planner = planner;
    }

    public FileOperationResult CreateFile(string directory, string name, string content = "", CollisionPolicy collision = CollisionPolicy.Fail, TextFileFormat? format = null)
    {
        var prepared = PrepareChild(directory, name, collision);
        if (prepared.Error is not null)
        {
            return prepared.Error;
        }

        try
        {
            // Validate/encode before creating a destination: an unrepresentable character must leave no file.
            var bytes = format is null ? new UTF8Encoding(false, true).GetBytes(content) : TextFileCodec.Encode(content, format);
            // CreateNew makes the existence check atomic: a file created meanwhile is never overwritten.
            using var stream = new FileStream(prepared.Path!, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(bytes);
            return FileOperationResult.Ok(prepared.Path!) with
            { CreatedFile = format is null ? null : new CreatedFileReceipt(prepared.Path!, format, Convert.ToHexString(SHA256.HashData(bytes))) };
        }
        catch (IOException) when (File.Exists(prepared.Path))
        {
            return FileOperationResult.Fail(FileOperationError.AlreadyExists, "A file with that name already exists.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EncoderFallbackException)
        {
            return FileOperationResult.Fail(FileOperationError.Failed, ex.Message);
        }
    }

    public FileOperationResult CreateFolder(string directory, string name, CollisionPolicy collision = CollisionPolicy.Fail)
    {
        var prepared = PrepareChild(directory, name, collision);
        if (prepared.Error is not null)
        {
            return prepared.Error;
        }

        try
        {
            Directory.CreateDirectory(prepared.Path!);
            return FileOperationResult.Ok(prepared.Path!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return FileOperationResult.Fail(FileOperationError.Failed, ex.Message);
        }
    }

    public FileOperationResult ImportFile(string source, string directory)
    {
        var prepared = PrepareChild(directory, Path.GetFileName(source), CollisionPolicy.Fail);
        if (prepared.Error is not null) return prepared.Error;
        var temporary = Path.Combine(directory, ".tern-import-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, prepared.Path!, overwrite: false);
            return FileOperationResult.Ok(prepared.Path!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var message = ex.Message;
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            { message += " The incomplete temporary copy remains at " + temporary + ": " + cleanup.Message; }
            return FileOperationResult.Fail(FileOperationError.Failed, message);
        }
    }

    /// <summary>Renames a file or folder within its current folder.</summary>
    public async Task<FileOperationResult> RenameAsync(string path, string newName, CancellationToken cancellationToken = default)
    {
        var source = WorkspacePaths.Normalize(path);
        var check = CheckSource(source);
        if (check is not null)
        {
            return check;
        }

        var validation = FileNameValidator.Validate(newName);
        if (!validation.IsValid)
        {
            return FileOperationResult.Fail(FileOperationError.InvalidName, validation.Message!);
        }

        var target = Path.Combine(Path.GetDirectoryName(source)!, newName);
        var caseOnly = string.Equals(source, target, StringComparison.OrdinalIgnoreCase) && WorkspacePaths.IsCaseInsensitive;
        if (string.Equals(source, target, StringComparison.Ordinal))
        {
            return FileOperationResult.Ok(source);
        }

        if (!caseOnly && Exists(target))
        {
            return FileOperationResult.Fail(FileOperationError.AlreadyExists, "Something with that name already exists in this folder.");
        }

        return await MoveCoreAsync(source, target, caseOnly, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Moves a file or folder into <paramref name="destinationDirectory"/>, keeping its name.</summary>
    public async Task<FileOperationResult> MoveAsync(string path, string destinationDirectory, CollisionPolicy collision = CollisionPolicy.Fail, CancellationToken cancellationToken = default)
    {
        var source = WorkspacePaths.Normalize(path);
        var check = CheckSource(source);
        if (check is not null)
        {
            return check;
        }

        var directory = WorkspacePaths.Normalize(destinationDirectory);
        if (!WorkspacePaths.IsSameOrUnder(_root, directory))
        {
            return FileOperationResult.Fail(FileOperationError.OutsideWorkspace, "The destination is outside the workspace.");
        }

        if (!Directory.Exists(directory))
        {
            return FileOperationResult.Fail(FileOperationError.NotFound, "The destination folder does not exist.");
        }

        if (!IsContained(directory))
        {
            return FileOperationResult.Fail(FileOperationError.OutsideWorkspace, "The destination is a link that leaves the workspace.");
        }

        if (WorkspacePaths.IsSameOrUnder(source, directory) && Directory.Exists(source))
        {
            return FileOperationResult.Fail(FileOperationError.InvalidTarget, "A folder cannot be moved into itself.");
        }

        var name = Path.GetFileName(source);
        var target = Path.Combine(directory, name);
        if (WorkspacePaths.PathsEqual(source, target))
        {
            return FileOperationResult.Ok(source);
        }

        if (Exists(target))
        {
            if (collision == CollisionPolicy.Fail)
            {
                return FileOperationResult.Fail(FileOperationError.AlreadyExists, "Something with that name already exists in the destination.");
            }

            target = FreeName(directory, name);
        }

        return await MoveCoreAsync(source, target, false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Copies a file or folder next to the original as "name copy.ext", "name copy 2.ext", ... Links inside copied folders are not followed.</summary>
    public FileOperationResult Duplicate(string path)
    {
        var source = WorkspacePaths.Normalize(path);
        var check = CheckSource(source);
        if (check is not null)
        {
            return check;
        }

        var directory = Path.GetDirectoryName(source)!;
        var isDirectory = Directory.Exists(source);
        var stem = isDirectory ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
        var extension = isDirectory ? string.Empty : Path.GetExtension(source);

        string target;
        var attempt = 1;
        do
        {
            var suffix = attempt == 1 ? " copy" : $" copy {attempt}";
            target = Path.Combine(directory, stem + suffix + extension);
            attempt++;
        }
        while (Exists(target));

        return PublishCopy(source, directory, target, isDirectory);
    }

    /// <summary>Copies a file or folder into <paramref name="destinationDirectory"/>, keeping its name. Nothing is overwritten.</summary>
    public FileOperationResult CopyInto(string path, string destinationDirectory, CollisionPolicy collision = CollisionPolicy.Fail)
    {
        var source = WorkspacePaths.Normalize(path);
        var check = CheckSource(source);
        if (check is not null) return check;
        var directory = WorkspacePaths.Normalize(destinationDirectory);
        if (!WorkspacePaths.IsSameOrUnder(_root, directory))
            return FileOperationResult.Fail(FileOperationError.OutsideWorkspace, "The destination is outside the workspace.");
        if (!Directory.Exists(directory))
            return FileOperationResult.Fail(FileOperationError.NotFound, "The destination folder does not exist.");
        if (!IsContained(directory))
            return FileOperationResult.Fail(FileOperationError.OutsideWorkspace, "The destination is a link that leaves the workspace.");
        var isDirectory = Directory.Exists(source);
        if (isDirectory && WorkspacePaths.IsSameOrUnder(source, directory))
            return FileOperationResult.Fail(FileOperationError.InvalidTarget, "A folder cannot be copied into itself.");
        var name = Path.GetFileName(source);
        var target = Path.Combine(directory, name);
        if (Exists(target))
        {
            if (collision == CollisionPolicy.Fail)
                return FileOperationResult.Fail(FileOperationError.AlreadyExists, "Something with that name already exists in the destination.");
            target = FreeName(directory, name);
        }
        return PublishCopy(source, directory, target, isDirectory);
    }

    /// <summary>The name a move or copy of <paramref name="path"/> into <paramref name="directory"/> would get when the name is taken.</summary>
    public static string KeepBothName(string directory, string path) => FreeName(directory, Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)));

    private FileOperationResult PublishCopy(string source, string directory, string target, bool isDirectory)
    {
        var staging = Path.Combine(directory, ".tern-copy-" + Guid.NewGuid().ToString("N"));
        var stagingCreated = false;
        try
        {
            var sourceAttributes = File.GetAttributes(source);
            if (CloudFiles.IsOnlineOnly(sourceAttributes))
                return FileOperationResult.Fail(FileOperationError.InvalidTarget, "Make the source available locally before duplicating it.");
            if (isDirectory && CloudFiles.IsUnsafeReparsePoint(new DirectoryInfo(source)))
                return FileOperationResult.Fail(FileOperationError.InvalidTarget, "A link to a folder cannot be duplicated.");
            var skippedLinks = new List<string>();
            if (isDirectory)
            {
                if (Exists(staging)) return FileOperationResult.Fail(FileOperationError.AlreadyExists, "The temporary copy location already exists; try again.");
                Directory.CreateDirectory(staging);
                stagingCreated = true;
                CopyDirectory(new DirectoryInfo(source), staging, skippedLinks);
                BeforeDuplicatePublish?.Invoke(target);
                Directory.Move(staging, target);
            }
            else
            {
                File.Copy(source, staging, overwrite: false);
                stagingCreated = true;
                BeforeDuplicatePublish?.Invoke(target);
                File.Move(staging, target, overwrite: false);
            }

            if (skippedLinks.Count == 0) return FileOperationResult.Ok(target);
            var examples = string.Join(", ", skippedLinks.Take(3));
            var remaining = skippedLinks.Count > 3 ? $" and {skippedLinks.Count - 3} more" : string.Empty;
            return FileOperationResult.Ok(target) with
            { Message = $"The copy omits {skippedLinks.Count} linked item(s) and their targets: {examples}{remaining}." };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var message = ex.Message;
            if (stagingCreated || Exists(staging))
                message += " The incomplete copy was kept at " + staging + "; inspect it before removing it.";
            return FileOperationResult.Fail(FileOperationError.Failed, message);
        }
    }

    private async Task<FileOperationResult> MoveCoreAsync(string source, string target, bool caseOnly, CancellationToken ct)
    {
        RepairPlan? plan = null;
        if (_planner is not null)
        {
            try
            {
                plan = await _planner.PlanRenameAsync(source, target, ct).ConfigureAwait(false);
            }
            catch (ArgumentException ex)
            {
                return FileOperationResult.Fail(FileOperationError.InvalidTarget, ex.Message);
            }
        }

        try
        {
            if (Directory.Exists(source))
            {
                if (caseOnly)
                {
                    // Directory.Move refuses a destination that differs only by case, so hop through a unique name.
                    var hop = Path.Combine(Path.GetDirectoryName(source)!, $".{Guid.NewGuid():N}.tern-rename");
                    Directory.Move(source, hop);
                    try
                    {
                        AfterCaseRenameHop?.Invoke(hop);
                        Directory.Move(hop, target);
                    }
                    catch (Exception renameError) when (renameError is IOException or UnauthorizedAccessException)
                    {
                        try { Directory.Move(hop, source); }
                        catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException)
                        {
                            return FileOperationResult.Fail(FileOperationError.Failed,
                                renameError.Message + " The original location could not be restored. The folder remains at "
                                + hop + ": " + rollbackError.Message);
                        }
                        return FileOperationResult.Fail(FileOperationError.Failed, renameError.Message + " The original folder location was restored.");
                    }
                }
                else
                {
                    Directory.Move(source, target);
                }
            }
            else
            {
                File.Move(source, target, overwrite: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return FileOperationResult.Fail(FileOperationError.Failed, ex.Message);
        }

        return FileOperationResult.Ok(target, plan);
    }

    private (string? Path, FileOperationResult? Error) PrepareChild(string directory, string name, CollisionPolicy collision)
    {
        var parent = WorkspacePaths.Normalize(directory);
        if (!WorkspacePaths.IsSameOrUnder(_root, parent))
        {
            return (null, FileOperationResult.Fail(FileOperationError.OutsideWorkspace, "The folder is outside the workspace."));
        }

        if (!Directory.Exists(parent))
        {
            return (null, FileOperationResult.Fail(FileOperationError.NotFound, "The folder does not exist."));
        }

        if (!IsContained(parent))
        {
            return (null, FileOperationResult.Fail(FileOperationError.OutsideWorkspace, "The folder is a link that leaves the workspace."));
        }

        var validation = FileNameValidator.Validate(name);
        if (!validation.IsValid)
        {
            return (null, FileOperationResult.Fail(FileOperationError.InvalidName, validation.Message!));
        }

        var target = Path.Combine(parent, name);
        if (Exists(target))
        {
            if (collision == CollisionPolicy.Fail)
            {
                return (null, FileOperationResult.Fail(FileOperationError.AlreadyExists, "Something with that name already exists in this folder."));
            }

            target = FreeName(parent, name);
        }

        return (target, null);
    }

    private FileOperationResult? CheckSource(string source)
    {
        if (!WorkspacePaths.IsUnder(_root, source))
        {
            return FileOperationResult.Fail(FileOperationError.OutsideWorkspace, "Only items inside the workspace can be changed.");
        }

        if (!IsContained(Path.GetDirectoryName(source)!))
        {
            return FileOperationResult.Fail(FileOperationError.OutsideWorkspace, "The item is reached through a link that leaves the workspace.");
        }

        return Exists(source) ? null : FileOperationResult.Fail(FileOperationError.NotFound, "The item no longer exists.");
    }

    /// <summary>
    /// True when no folder on the way from the workspace root down to <paramref name="directory"/> is a junction or
    /// symlink whose target leaves the workspace. The check is by real location, so a lexically inside path cannot escape.
    /// </summary>
    private bool IsContained(string directory, int depth = 0)
    {
        if (depth > 16)
        {
            return false;
        }

        var current = WorkspacePaths.Normalize(directory);
        while (!string.IsNullOrEmpty(current) && !WorkspacePaths.PathsEqual(current, _root) && WorkspacePaths.IsUnder(_root, current))
        {
            var info = new DirectoryInfo(current);
            if (info.LinkTarget is not null)
            {
                FileSystemInfo? resolved;
                try
                {
                    resolved = info.ResolveLinkTarget(returnFinalTarget: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return false;
                }

                if (resolved is null)
                {
                    return false;
                }

                var real = WorkspacePaths.Normalize(resolved.FullName);
                if (!WorkspacePaths.IsSameOrUnder(_root, real) || !IsContained(real, depth + 1))
                {
                    return false;
                }
            }

            current = Path.GetDirectoryName(current);
        }

        return true;
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static string FreeName(string directory, string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        // ".gitignore"-style names have no stem; treat the whole name as the stem.
        if (stem.Length == 0)
        {
            stem = name;
            extension = string.Empty;
        }

        for (var n = 2; ; n++)
        {
            var candidate = Path.Combine(directory, $"{stem} ({n}){extension}");
            if (!Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static void CopyDirectory(DirectoryInfo source, string target, List<string> skippedLinks)
    {
        var pending = new Stack<(DirectoryInfo Source, string Target)>();
        pending.Push((source, target));
        while (pending.TryPop(out var folder))
        {
            foreach (var entry in folder.Source.EnumerateFileSystemInfos())
            {
                var attributes = entry.Attributes;
                if (CloudFiles.IsOnlineOnly(attributes))
                    throw new IOException("An item is online-only; make it available locally before duplicating this folder: " + entry.FullName);
                if ((attributes & FileAttributes.ReparsePoint) != 0 && CloudFiles.IsUnsafeReparsePoint(entry))
                {
                    skippedLinks.Add(Path.GetRelativePath(source.FullName, entry.FullName));
                    continue;
                }

                var destination = Path.Combine(folder.Target, entry.Name);
                if (entry is DirectoryInfo directory)
                {
                    Directory.CreateDirectory(destination);
                    pending.Push((directory, destination));
                }
                else if (entry is FileInfo file)
                {
                    file.CopyTo(destination, overwrite: false);
                }
            }
        }
    }
}
