using System.Threading.Channels;

namespace Tern.Workspaces;

/// <summary>Enumerates the documents of a workspace folder, honouring exclusion rules, and builds the explorer tree.</summary>
public sealed class WorkspaceScanner
{
    private static readonly EnumerationOptions ListingOptions = new()
    {
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    private readonly WorkspaceScanOptions _options;

    public WorkspaceScanner(WorkspaceScanOptions? options = null)
    {
        _options = options ?? new WorkspaceScanOptions();
    }

    /// <summary>Scans the whole workspace. Unreadable directories are reported as warnings, never as failures.</summary>
    /// <exception cref="DirectoryNotFoundException">The root does not exist.</exception>
    /// <exception cref="OperationCanceledException">The scan was cancelled.</exception>
    public Task<WorkspaceSnapshot> ScanAsync(string root, IProgress<int>? progress = null, CancellationToken cancellationToken = default,
        bool requireReadableIgnoreFile = false) =>
        Task.Run(() => Scan(root, null, progress, requireReadableIgnoreFile, cancellationToken), cancellationToken);

    /// <summary>Scans with one captured admission policy shared with other workspace consumers.</summary>
    public Task<WorkspaceSnapshot> ScanAsync(WorkspaceFilter policy, IProgress<int>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Scan(policy, null, progress, cancellationToken), cancellationToken);

    /// <summary>Refreshes files in existing directories; null means a full scan is required to establish current topology or admission.</summary>
    public Task<WorkspaceSnapshot?> TryRefreshFilesAsync(WorkspaceSnapshot snapshot, WorkspaceChangeSet changes,
        CancellationToken cancellationToken = default, WorkspaceFilter? policy = null) => Task.Run(() =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (changes.RescanRequired || changes.Changes.Any(change => change.IsDirectory
            || change.Kind is not (WorkspaceChangeKind.Changed or WorkspaceChangeKind.Created))) return null;
        policy ??= new WorkspaceFilter(snapshot.Root, _options, requireReadableIgnoreFile: true);
        if (!WorkspacePaths.PathsEqual(snapshot.Root, policy.Root))
            throw new ArgumentException("Policy belongs to another workspace.", nameof(policy));
        if (snapshot.Policy is { } previous && previous.Revision != policy.Revision) return null;
        var run = new ScanRun(policy, policy.Options, null, null, cancellationToken);
        return run.TryRefreshFiles(snapshot, changes);
    }, cancellationToken);

    /// <summary>Streams documents as they are discovered, so large workspaces can start indexing immediately.</summary>
    public async IAsyncEnumerable<WorkspaceFile> EnumerateFilesAsync(
        string root,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var channel = Channel.CreateBounded<WorkspaceFile>(new BoundedChannelOptions(512) { SingleReader = true, SingleWriter = true });
        var producer = Task.Run(
            () =>
            {
                try
                {
                    Scan(root, file => channel.Writer.WriteAsync(file, cancellationToken).AsTask().GetAwaiter().GetResult(),
                        null, requireReadableIgnoreFile: false, cancellationToken);
                    channel.Writer.TryComplete();
                }
                catch (Exception ex)
                {
                    channel.Writer.TryComplete(ex);
                }
            },
            CancellationToken.None);

        await foreach (var file in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return file;
        }

        await producer.ConfigureAwait(false);
    }

    private WorkspaceSnapshot Scan(string root, Action<WorkspaceFile>? onFile, IProgress<int>? progress, bool requireReadableIgnoreFile,
        CancellationToken ct)
    {
        var fullRoot = WorkspacePaths.Normalize(root);
        if (!Directory.Exists(fullRoot))
        {
            throw new DirectoryNotFoundException($"Workspace folder not found: {fullRoot}");
        }

        return Scan(new WorkspaceFilter(fullRoot, _options, requireReadableIgnoreFile), onFile, progress, ct);
    }

    private static WorkspaceSnapshot Scan(WorkspaceFilter policy, Action<WorkspaceFile>? onFile, IProgress<int>? progress, CancellationToken ct)
    {
        if (!Directory.Exists(policy.Root))
            throw new DirectoryNotFoundException($"Workspace folder not found: {policy.Root}");
        var run = new ScanRun(policy, policy.Options, onFile, progress, ct);
        return run.Execute();
    }

    private sealed class ScanRun
    {
        private readonly WorkspaceFilter _filter;
        private readonly WorkspaceScanOptions _options;
        private readonly Action<WorkspaceFile>? _onFile;
        private readonly IProgress<int>? _progress;
        private readonly CancellationToken _ct;
        private readonly List<WorkspaceFile> _files = [];
        private readonly List<ScanWarning> _warnings = [];
        private readonly List<(DirectoryInfo Link, FileTreeNode Node, int Depth)> _deferredLinks = [];
        private readonly HashSet<string> _visited = new(WorkspacePaths.Comparer);
        private int _entriesScanned;
        private bool _entryLimitReached;
        private bool _depthLimitReported;
        private bool _walkingFromRoot;

        private int _routineWarnings;
        private int _suppressedWarnings;

        // Huge unreadable or oversized trees must not grow the warning list without bound.
        private void AddWarning(ScanWarningKind kind, string path, string message)
        {
            if (_routineWarnings < _options.MaxDetailedWarnings)
            {
                _routineWarnings++;
                _warnings.Add(new ScanWarning(kind, path, message));
            }
            else _suppressedWarnings++;
        }

        public ScanRun(WorkspaceFilter filter, WorkspaceScanOptions options, Action<WorkspaceFile>? onFile, IProgress<int>? progress, CancellationToken ct)
        {
            _filter = filter;
            _options = options;
            _onFile = onFile;
            _progress = progress;
            _ct = ct;
        }

        public WorkspaceSnapshot Execute()
        {
            if (_filter.IgnoreFileIsOnlineOnly)
                _warnings.Add(new ScanWarning(ScanWarningKind.OnlineOnly, Path.Combine(_filter.Root, WorkspaceScanOptions.IgnoreFileName),
                    "The online-only .ternignore was not downloaded. Make it available locally and rescan to apply its rules."));
            if (_filter.IgnoreFileWarning is { } ignoreWarning)
                _warnings.Add(new ScanWarning(ScanWarningKind.IgnorePolicyUnavailable,
                    Path.Combine(_filter.Root, WorkspaceScanOptions.IgnoreFileName),
                    "Workspace exclusions could not be read; content coverage may be incomplete. " + ignoreWarning));
            var root = new DirectoryInfo(_filter.Root);
            var rootNode = new FileTreeNode(root.Name, _filter.Root, string.Empty, true, 0, root.LastWriteTimeUtc, false);
            _visited.Add(_filter.Root);
            _walkingFromRoot = true;
            var pending = new Stack<DirectoryWork>();
            pending.Push(new DirectoryWork(root, rootNode, 0, false));
            DrainDirectories(pending);

            // Links are resolved last so that a target which is already part of the walk is never listed twice.
            for (var i = 0; i < _deferredLinks.Count; i++)
            {
                var (link, node, depth) = _deferredLinks[i];
                FollowLink(link, node, depth, pending);
                DrainDirectories(pending);
            }

            if (_suppressedWarnings > 0)
                _warnings.Add(new ScanWarning(ScanWarningKind.WarningsSuppressed, _filter.Root,
                    $"{_suppressedWarnings:N0} more skipped or unreadable items were not listed individually."));
            Finalize(rootNode);
            return new WorkspaceSnapshot(_filter.Root, rootNode, _files, _warnings, _filter);
        }

        public WorkspaceSnapshot? TryRefreshFiles(WorkspaceSnapshot snapshot, WorkspaceChangeSet changes)
        {
            var files = snapshot.Files.ToDictionary(file => file.FullPath, WorkspacePaths.Comparer);
            var tree = snapshot.Tree;
            foreach (var change in changes.Changes)
            {
                _ct.ThrowIfCancellationRequested();
                var path = WorkspacePaths.Normalize(change.Path);
                if (!_filter.IsRelevantChange(path) || snapshot.Warnings.Any(warning =>
                    WorkspacePaths.PathsEqual(warning.Path, path))) return null;
                var directory = Path.GetDirectoryName(path);
                var parent = directory is null ? null : FindDirectory(tree, directory);
                if (parent is null) return null;
                var info = new FileInfo(path);
                if (!info.Exists || (info.Attributes & FileAttributes.Directory) != 0) return null;
                var previous = files.GetValueOrDefault(path);
                var temporary = new FileTreeNode(parent.Name, parent.FullPath, parent.RelativePath,
                    true, parent.Length, parent.LastWriteUtc, parent.IsLink);
                var count = _files.Count;
                HandleFile(info, temporary, WorkspacePaths.GetRelative(_filter.Root, path),
                    previous?.ViaLink == true || HasLinkedAncestor(tree, directory!));
                if (_files.Count != count + 1) return null;
                var added = _files[^1];
                if (previous is not null && (previous.IsOnlineOnly != added.IsOnlineOnly || previous.ViaLink != added.ViaLink)) return null;
                files[added.FullPath] = added;
                if (previous is null) tree = WithFile(tree, parent.FullPath, temporary.Children[0]);
            }
            return new WorkspaceSnapshot(snapshot.Root, tree, files.Values.ToArray(), snapshot.Warnings, _filter);
        }

        private static FileTreeNode? FindDirectory(FileTreeNode node, string path)
        {
            if (WorkspacePaths.PathsEqual(node.FullPath, path)) return node;
            foreach (var child in node.Children.Where(child => child.IsDirectory && WorkspacePaths.IsSameOrUnder(child.FullPath, path)))
                if (FindDirectory(child, path) is { } found) return found;
            return null;
        }

        private static bool HasLinkedAncestor(FileTreeNode node, string directory)
        {
            if (node.IsLink) return true;
            return node.Children.Any(child => child.IsDirectory && WorkspacePaths.IsSameOrUnder(child.FullPath, directory)
                && HasLinkedAncestor(child, directory));
        }

        private static FileTreeNode WithFile(FileTreeNode node, string directory, FileTreeNode file)
        {
            var atParent = WorkspacePaths.PathsEqual(node.FullPath, directory);
            var copy = new FileTreeNode(node.Name, node.FullPath, node.RelativePath, node.IsDirectory,
                node.Length, node.LastWriteUtc, node.IsLink)
            { IsOnlineOnly = node.IsOnlineOnly, IsWorkspaceRoot = node.IsWorkspaceRoot };
            foreach (var child in node.Children)
            {
                if (atParent && WorkspacePaths.PathsEqual(child.FullPath, file.FullPath)) continue;
                copy.Add(!atParent && child.IsDirectory && WorkspacePaths.IsSameOrUnder(child.FullPath, directory)
                    ? WithFile(child, directory, file) : child);
            }
            if (atParent) copy.Add(file);
            copy.FileCount = copy.Children.Sum(child => child.IsDirectory ? child.FileCount : 1);
            copy.Sort();
            return copy;
        }

        private void DrainDirectories(Stack<DirectoryWork> pending)
        {
            while (pending.Count > 0 && !_entryLimitReached)
            {
                _ct.ThrowIfCancellationRequested();
                var work = pending.Pop();
                ScanDirectory(work.Directory, work.Node, work.Depth, work.ViaLink, pending);
            }
        }

        private void ScanDirectory(DirectoryInfo directory, FileTreeNode node, int depth, bool viaLink,
            Stack<DirectoryWork> pending)
        {
            _ct.ThrowIfCancellationRequested();
            try
            {
                var descriptor = Path.Combine(directory.FullName, WorkspaceDefinition.FileName);
                if (File.Exists(descriptor) && Tern.Filesystem.CloudFiles.IsOnlineOnly(descriptor))
                {
                    node.IsWorkspaceRoot = true;
                    _warnings.Add(new ScanWarning(ScanWarningKind.OnlineOnly, descriptor,
                        "The online-only workspace definition was not downloaded. Make it available locally to read its saved name."));
                }
                else node.IsWorkspaceRoot = WorkspaceDefinition.Load(directory.FullName) is not null;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                _warnings.Add(new ScanWarning(ScanWarningKind.InvalidWorkspaceDefinition, directory.FullName, "Workspace identity could not be read: " + ex.Message));
            }

            try
            {
                foreach (var entry in directory.EnumerateFileSystemInfos("*", ListingOptions))
                {
                    _ct.ThrowIfCancellationRequested();
                    if (_options.MaxEntries is { } limit && _entriesScanned >= limit)
                    {
                        _entryLimitReached = true;
                        _warnings.Add(new ScanWarning(ScanWarningKind.EntryLimit, directory.FullName,
                            $"Workspace scan stopped after examining {limit:N0} filesystem entries. Increase the scan limit or narrow the workspace."));
                        return;
                    }
                    _entriesScanned++;
                    // The walk already owns the root-relative parent, including followed links.
                    var relative = node.RelativePath.Length == 0 ? entry.Name : node.RelativePath + "/" + entry.Name;

                    if (entry is DirectoryInfo child)
                    {
                        HandleDirectory(child, node, relative, depth, pending);
                    }
                    else if (entry is FileInfo file)
                    {
                        HandleFile(file, node, relative, viaLink);
                    }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                AddWarning(ScanWarningKind.UnreadableDirectory, directory.FullName, ex.Message);
            }
        }

        private void HandleDirectory(DirectoryInfo child, FileTreeNode parent, string relative, int depth,
            Stack<DirectoryWork> pending)
        {
            if (_filter.IsDirectoryExcluded(child.Name, relative, child.Attributes))
            {
                return;
            }

            if (_options.MaxDepth is { } max && depth + 1 > max)
            {
                if (!_depthLimitReported)
                {
                    _depthLimitReported = true;
                    _warnings.Add(new ScanWarning(ScanWarningKind.DepthLimit, child.FullName,
                        $"Workspace scan reached the configured maximum depth of {max}. Some folders were not scanned."));
                }
                return;
            }

            var isLink = (child.Attributes & FileAttributes.ReparsePoint) != 0 && child.LinkTarget is not null;
            var node = new FileTreeNode(child.Name, Path.Combine(parent.FullPath, child.Name), relative, true, 0, SafeWriteTime(child), isLink);
            if (isLink)
            {
                if (_options.FollowDirectoryLinks)
                {
                    parent.Add(node);
                    _deferredLinks.Add((child, node, depth + 1));
                }
                else
                {
                    AddWarning(ScanWarningKind.SkippedLink, node.FullPath, "Directory link not followed.");
                }

                return;
            }

            parent.Add(node);
            _visited.Add(node.FullPath);
            pending.Push(new DirectoryWork(child, node, depth + 1, false));
        }

        private void HandleFile(FileInfo file, FileTreeNode parent, string relative, bool viaLink)
        {
            if (!_filter.IsDocument(file.Name) || _filter.IsFileExcluded(relative))
            {
                return;
            }

            long length;
            DateTime written;
            try
            {
                // A dangling file link throws here; such an entry is not a readable document.
                length = file.Length;
                written = file.LastWriteTimeUtc;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return;
            }

            var fullPath = Path.Combine(parent.FullPath, file.Name);
            // A walk from the root never enters a link unmarked, so only linked entries need the per-component check.
            var ordinary = _walkingFromRoot && !viaLink && (file.Attributes & FileAttributes.ReparsePoint) == 0;
            if (!ordinary && !WorkspacePaths.IsPhysicallyContained(_filter.Root, fullPath))
            {
                AddWarning(ScanWarningKind.SkippedLink, fullPath, "File link leaves the workspace or cannot be safely resolved.");
                return;
            }
            var onlineOnly = Tern.Filesystem.CloudFiles.IsOnlineOnly(file.Attributes);
            if (!onlineOnly && _options.MaxFileSizeBytes is { } cap && length > cap)
            {
                AddWarning(ScanWarningKind.FileTooLarge, fullPath, $"File is {length:N0} bytes; the limit is {cap:N0}.");
                return;
            }

            var record = new WorkspaceFile(fullPath, relative, length, written,
                viaLink || (file.Attributes & FileAttributes.ReparsePoint) != 0 && file.LinkTarget is not null,
                onlineOnly);
            parent.Add(new FileTreeNode(file.Name, fullPath, relative, false, length, written, record.ViaLink) { IsOnlineOnly = record.IsOnlineOnly });
            _files.Add(record);
            _onFile?.Invoke(record);
            if (_files.Count % 250 == 0)
            {
                _progress?.Report(_files.Count);
            }
        }

        private void FollowLink(DirectoryInfo link, FileTreeNode node, int depth, Stack<DirectoryWork> pending)
        {
            FileSystemInfo? target;
            try
            {
                target = link.ResolveLinkTarget(returnFinalTarget: true);
            }
            catch (IOException)
            {
                target = null;
            }

            if (target is null || !target.Exists)
            {
                AddWarning(ScanWarningKind.SkippedLink, node.FullPath, "Link target does not exist.");
                return;
            }

            var resolved = WorkspacePaths.Normalize(target.FullName);
            var linkPath = WorkspacePaths.Normalize(node.FullPath);
            if (!WorkspacePaths.IsUnder(_filter.Root, resolved))
            {
                AddWarning(ScanWarningKind.SkippedLink, node.FullPath, "Link points outside the workspace.");
                return;
            }

            if (WorkspacePaths.IsSameOrUnder(resolved, linkPath) || !_visited.Add(resolved))
            {
                AddWarning(ScanWarningKind.SkippedLink, node.FullPath, "Link loops back or duplicates a folder that is already listed.");
                return;
            }

            pending.Push(new DirectoryWork(new DirectoryInfo(resolved), node, depth, true));
        }

        private void Finalize(FileTreeNode node)
        {
            var ordered = new List<FileTreeNode>();
            var pending = new Stack<FileTreeNode>();
            pending.Push(node);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                ordered.Add(current);
                foreach (var child in current.Children)
                    if (child.IsDirectory) pending.Push(child);
            }

            for (var i = ordered.Count - 1; i >= 0; i--)
            {
                var current = ordered[i];
                current.FileCount = current.Children.Sum(child => child.IsDirectory ? child.FileCount : 1);
                if (_options.PruneEmptyDirectories) current.RemoveEmptyDirectories();

                current.Sort();
            }
        }

        private readonly record struct DirectoryWork(DirectoryInfo Directory, FileTreeNode Node, int Depth, bool ViaLink);

        private static DateTime SafeWriteTime(FileSystemInfo info)
        {
            try
            {
                return info.LastWriteTimeUtc;
            }
            catch (IOException)
            {
                return DateTime.MinValue;
            }
        }
    }
}
