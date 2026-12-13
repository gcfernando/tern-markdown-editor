using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Threading.Channels;
using Microsoft.Data.Sqlite;
using Tern.Filesystem;
using Tern.Markdown;
using Tern.Workspaces;

namespace Tern.Search;

public sealed record IndexProgress(int Processed, int Total, string? CurrentPath);

/// <param name="Scanned">Files found by the scan.</param>
/// <param name="Indexed">Files (re)written to the index because their content changed.</param>
/// <param name="Unchanged">Files skipped because a verified content version, or failing that the content hash, matched.</param>
/// <param name="Failed">Files that could not be read (locked, vanished); their previous index entry is kept.</param>
public sealed record IndexingSummary(int Scanned, int Indexed, int Unchanged, int Removed, int Failed, TimeSpan Elapsed, bool IndexWasRecreated,
    bool IsComplete = true)
{
    /// <summary>False when an incomplete rebuild left the previous index in place.</summary>
    public bool WasPublished { get; init; } = true;
}

/// <summary>
/// Keeps a <see cref="SearchIndex"/> in step with a workspace: background initial indexing with progress and
/// cancellation, incremental updates from <see cref="WorkspaceWatcher"/> change sets (verified against mtime, size and
/// content hash, never trusted blindly), removal of deleted files, and an in-memory overlay for unsaved buffers.
/// All index-changing operations are serialised.
/// </summary>
public sealed class WorkspaceIndexer : IDisposable
{
    private const int BatchSize = 200;

    private readonly string _root;
    private readonly SearchIndex _index;
    private volatile WorkspaceFilter _filter;
    private readonly MarkdownProfile _profile;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WorkspaceWatcher? _watcher;
    private bool _disposed;

    public WorkspaceIndexer(string root, SearchIndex index, WorkspaceScanOptions? options = null, MarkdownProfile profile = MarkdownProfile.Extended, OverlayStore? overlay = null)
    {
        _root = WorkspacePaths.Normalize(root);
        _index = index;
        _filter = new WorkspaceFilter(_root, options);
        _profile = profile;
        Overlay = overlay ?? new OverlayStore(_root, profile);
    }

    public OverlayStore Overlay { get; }

    /// <summary>Set while a workspace is prepared so link reading and indexing can share verified disk reads.</summary>
    public SharedFileReads? SharedReads { get; set; }

    internal Func<string, FileContentStamp?> ContentStamp { get; set; } = FileIdentity.TryGetContentStamp;
    internal Action<string>? BeforeContentRead { get; set; }
    internal Action<string>? AfterContentRead { get; set; }

    /// <summary>Raised when a background update triggered by an attached watcher fails unexpectedly.</summary>
    public event EventHandler<Exception>? BackgroundError;

    public SearchService CreateSearchService(Func<string, bool>? includeOverlay = null) => new(_index, Overlay, includeOverlay);

    /// <summary>Makes search results reflect <paramref name="text"/> for <paramref name="path"/> without writing anything to disk or to the index.</summary>
    public void SetOverlay(string path, string text) => Overlay.Set(path, text);

    internal void SetOverlay(string path, string text, Func<MarkdownAnalysis?>? tryGetAnalysis) =>
        Overlay.Set(path, text, tryGetAnalysis);

    public void ClearOverlay(string path) => Overlay.Clear(path);

    public void RefreshPolicy()
        => SetPolicy(new WorkspaceFilter(_root, _filter.Options, requireReadableIgnoreFile: true));

    /// <summary>Uses the same captured admission policy as the current workspace scan.</summary>
    public void SetPolicy(WorkspaceFilter policy)
    {
        if (!WorkspacePaths.PathsEqual(_root, policy.Root))
            throw new ArgumentException("Policy belongs to another workspace.", nameof(policy));
        _filter = policy;
    }

    /// <summary>Feeds the watcher's change sets into <see cref="ApplyChangesAsync"/>.</summary>
    public void Attach(WorkspaceWatcher watcher)
    {
        Detach();
        _watcher = watcher;
        watcher.Changed += OnWatcherChanged;
    }

    public void Detach()
    {
        if (_watcher is { } watcher)
        {
            watcher.Changed -= OnWatcherChanged;
            _watcher = null;
        }
    }

    /// <summary>Scans the workspace and brings the index in line with it, reusing verified unchanged versions where available.</summary>
    public async Task<IndexingSummary> IndexWorkspaceAsync(IProgress<IndexProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReconcileAsync(progress, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Indexes a fresh caller-owned scan without walking the directory tree again.</summary>
    public async Task<IndexingSummary> IndexSnapshotAsync(WorkspaceSnapshot snapshot, IProgress<IndexProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!WorkspacePaths.PathsEqual(snapshot.Root, _root)) throw new ArgumentException("Snapshot belongs to another workspace.", nameof(snapshot));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (snapshot.Policy is { } policy) SetPolicy(policy);
            return await ReconcileAsync(progress, cancellationToken, snapshot).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Recreates only this workspace's disposable search cache, preserving unsaved overlays.</summary>
    public async Task<IndexingSummary> RebuildAsync(WorkspaceSnapshot snapshot, IProgress<IndexProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!WorkspacePaths.PathsEqual(snapshot.Root, _root)) throw new ArgumentException("Snapshot belongs to another workspace.", nameof(snapshot));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            var policy = snapshot.Policy
                ?? throw new InvalidOperationException("The workspace scan has no exclusion policy. Rescan before rebuilding the index.");
            EnsureSnapshotPolicyReadable(snapshot, policy);
            if (!snapshot.IsComplete)
                throw new InvalidOperationException("The workspace scan is incomplete. Rescan before rebuilding; the existing search index was kept.");
            void EnsurePolicyUnchanged()
            {
                var current = new WorkspaceFilter(_root, policy.Options, requireReadableIgnoreFile: true);
                if (current.Revision != policy.Revision)
                    throw new WorkspacePolicyChangedException("Workspace exclusions changed during the rebuild. Rescan before rebuilding the search index.");
            }
            EnsurePolicyUnchanged();
            cancellationToken.ThrowIfCancellationRequested();
            var candidate = _index.CreateRebuildCandidate();
            try
            {
                using var rebuilding = new WorkspaceIndexer(_root, candidate, policy.Options, _profile)
                {
                    SharedReads = SharedReads,
                    ContentStamp = ContentStamp,
                    BeforeContentRead = BeforeContentRead,
                    AfterContentRead = AfterContentRead,
                };
                var summary = await rebuilding.IndexSnapshotAsync(snapshot, progress, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                EnsurePolicyUnchanged();
                if (summary.Failed > 0 || !summary.IsComplete)
                    return summary with { WasPublished = false };
                cancellationToken.ThrowIfCancellationRequested();
                _index.ReplaceWith(candidate, "Rebuilt at the user's request", EnsurePolicyUnchanged, cancellationToken);
                EnsurePolicyUnchanged();
                SetPolicy(policy);
                return summary with { IndexWasRecreated = true };
            }
            finally { candidate.DisposeRebuildCandidate(); }
        }
        finally { _gate.Release(); }
    }

    /// <summary>Applies a batch of watcher changes. File events are re-verified against the disk; folder events and overflow trigger a reconcile.</summary>
    public async Task<IndexingSummary> ApplyChangesAsync(WorkspaceChangeSet changes, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ApplyCoreAsync(changes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Removes newly excluded cached documents without resuming paused content indexing.</summary>
    internal async Task RemoveExcludedAsync(WorkspaceFilter policy, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            SetPolicy(policy);
            var stamps = ReadStamps(out _);
            var removals = stamps.Keys.Where(path => IsExplicitlyExcluded(path, policy)).ToList();
            cancellationToken.ThrowIfCancellationRequested();
            WriteBatch([], removals, null);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Re-reads one file if it changed on disk; removes it from the index if it is gone.</summary>
    public async Task<bool> RefreshFileAsync(string path, CancellationToken cancellationToken = default)
    {
        var set = new WorkspaceChangeSet([new WorkspaceChange(WorkspaceChangeKind.Changed, path)], false);
        var summary = await ApplyChangesAsync(set, cancellationToken).ConfigureAwait(false);
        return summary.Indexed > 0 || summary.Removed > 0;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Detach();
        // Queued/in-flight work can still release the semaphore after the view closes.
    }

    private void OnWatcherChanged(object? sender, WorkspaceChangeSet changes)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await ApplyChangesAsync(changes).ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // Shut down while an update was queued.
            }
            catch (Exception ex) when (ex is IOException or SqliteException or UnauthorizedAccessException)
            {
                BackgroundError?.Invoke(this, ex);
            }
        });
    }

    private async Task<IndexingSummary> ReconcileAsync(IProgress<IndexProgress>? progress, CancellationToken ct, WorkspaceSnapshot? snapshot = null)
    {
        var started = DateTime.UtcNow;
        var recreated = _index.WasRecreated;
        if (snapshot is null)
        {
            var policy = new WorkspaceFilter(_root, _filter.Options, requireReadableIgnoreFile: true);
            snapshot = await new WorkspaceScanner(policy.Options).ScanAsync(policy, cancellationToken: ct).ConfigureAwait(false);
            SetPolicy(policy);
        }
        var filter = _filter;
        EnsureSnapshotPolicyReadable(snapshot, filter);
        var files = snapshot.Files;
        var stamps = ReadStamps(out var reset);
        recreated |= reset;

        var present = new HashSet<string>(files.Select(f => f.RelativePath), WorkspacePaths.Comparer);
        var removals = stamps.Keys.Where(path => !present.Contains(path) && (snapshot.IsComplete
            || IsExplicitlyExcluded(path, filter))).ToList();

        var containment = new PhysicalContainment(_root);
        int indexed = 0, unchanged = 0, failed = 0, processed = 0;
        using var bulk = files.Count > BatchSize ? _index.BeginBulkWrite() : null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Parsing continues while the previous batch is written, so neither waits for the other.
        var batches = Channel.CreateBounded<(FileOutcome[] Results, int Count, string Last, IDisposable Reservation)>(
            new BoundedChannelOptions(2) { SingleReader = true, SingleWriter = true });
        var pendingRemovals = removals;
        // Full-text segments are far cheaper to build in large transactions than in many small ones.
        var pendingDocuments = new List<IndexedDocument>(BatchSize);
        var pendingTouches = new List<(string RelativePath, IndexStamp Stamp)>();
        var batchBudget = WorkspaceAnalysisBudget.CapacityBytes / 2;
        void FlushDocuments(bool canceled = false, bool includeRemovals = true)
        {
            if (pendingDocuments.Count == 0 && pendingTouches.Count == 0 && (canceled || !includeRemovals || pendingRemovals.Count == 0)) return;
            if (!canceled) stop.Token.ThrowIfCancellationRequested();
            try { WriteBatch(pendingDocuments, canceled || !includeRemovals ? [] : pendingRemovals, null, pendingTouches); }
            finally
            {
                pendingDocuments.Clear();
                pendingTouches.Clear();
                if (includeRemovals) pendingRemovals = [];
            }
        }
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? producerFailure = null;
        var writer = Task.Run(async () =>
        {
            try
            {
                await foreach (var (results, count, last, reservation) in batches.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    try
                    {
                        foreach (var result in results)
                        {
                            if (ct.IsCancellationRequested) break;
                            if (result.Document is not null)
                            {
                                pendingDocuments.Add(result.Document);
                                indexed++;
                            }
                            else
                            {
                                if (!result.Failed && result.Touch is not null)
                                    pendingTouches.Add((result.RelativePath, result.Touch));
                                unchanged += result.Failed ? 0 : 1;
                                failed += result.Failed ? 1 : 0;
                            }
                        }

                        if (!ct.IsCancellationRequested)
                        {
                            if (pendingDocuments.Count > 0 || pendingTouches.Count > 0) FlushDocuments(includeRemovals: false);
                            processed += count;
                            progress?.Report(new IndexProgress(processed, files.Count, last));
                        }
                        else if (pendingDocuments.Count > 0 || pendingTouches.Count > 0) FlushDocuments(canceled: true, includeRemovals: false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        if (pendingDocuments.Count > 0 || pendingTouches.Count > 0) FlushDocuments(canceled: true, includeRemovals: false);
                        throw;
                    }
                    finally
                    {
                        pendingDocuments.Clear();
                        pendingTouches.Clear();
                        reservation.Dispose();
                    }
                }
            }
            catch { stop.Cancel(); throw; }
            finally
            {
                while (await batches.Reader.WaitToReadAsync().ConfigureAwait(false))
                    while (batches.Reader.TryRead(out var unread))
                        unread.Reservation.Dispose();
                if (ct.IsCancellationRequested) FlushDocuments(canceled: true);
                else if (!stop.IsCancellationRequested) FlushDocuments();
                else
                {
                    pendingDocuments.Clear();
                    pendingTouches.Clear();
                }
            }
        }, CancellationToken.None);
        try
        {
            for (var offset = 0; offset < files.Count;)
            {
                stop.Token.ThrowIfCancellationRequested();
                var chunk = new List<WorkspaceFile>(BatchSize);
                long chunkBytes = 0;
                while (offset < files.Count && chunk.Count < BatchSize)
                {
                    var file = files[offset];
                    var estimate = WorkspaceAnalysisBudget.EstimatedBytes(file.Length);
                    if (chunk.Count > 0 && chunkBytes + estimate > batchBudget) break;
                    chunk.Add(file);
                    chunkBytes += estimate;
                    offset++;
                }
                var results = new ConcurrentBag<FileOutcome>();
                // Reserve the complete chunk before starting workers. Retained results must not
                // block an aged request while the rest of the same chunk waits behind it.
                IDisposable? reservation = await WorkspaceAnalysisBudget.AcquireBytesAsync(chunkBytes, stop.Token).ConfigureAwait(false);
                try
                {
                    await Parallel.ForEachAsync(
                        chunk,
                        new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 1, 16), CancellationToken = stop.Token },
                        async (file, token) =>
                        {
                            using var worker = await WorkspaceAnalysisBudget.AcquireWorkerAsync(token).ConfigureAwait(false);
                            results.Add(Evaluate(file.RelativePath, file.FullPath, file.Length, file.LastWriteUtc,
                                stamps.GetValueOrDefault(file.RelativePath), token, containment: containment));
                        }).ConfigureAwait(false);

                    var outcomes = results.ToArray();
                    await batches.Writer.WriteAsync((outcomes, chunk.Count, chunk[^1].RelativePath, reservation), stop.Token).ConfigureAwait(false);
                    reservation = null;
                }
                finally { reservation?.Dispose(); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { producerFailure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); stop.Cancel(); }
        finally { batches.Writer.TryComplete(); }
        // Drain the writer before releasing the index; cancellation keeps completed documents but not pending removals.
        await writer.ConfigureAwait(false);
        producerFailure?.Throw();
        ct.ThrowIfCancellationRequested();

        if (files.Count == 0 && removals.Count > 0)
        {
            WriteBatch([], removals, null);
        }

        progress?.Report(new IndexProgress(files.Count, files.Count, null));
        return new IndexingSummary(files.Count, indexed, unchanged, removals.Count, failed, DateTime.UtcNow - started, recreated,
            snapshot.IsComplete);
    }

    private static void EnsureSnapshotPolicyReadable(WorkspaceSnapshot snapshot, WorkspaceFilter policy)
    {
        var ignorePath = Path.Combine(policy.Root, WorkspaceScanOptions.IgnoreFileName);
        if (policy.IgnoreFileIsOnlineOnly || policy.IgnoreFileWarning is not null
            || snapshot.Warnings.Any(warning => warning.Kind == ScanWarningKind.IgnorePolicyUnavailable
                || warning.Kind == ScanWarningKind.OnlineOnly && WorkspacePaths.PathsEqual(warning.Path, ignorePath)))
            throw new IOException("Workspace exclusions are unavailable. Make .ternignore available locally and rescan.");
    }

    private bool IsExplicitlyExcluded(string relativePath, WorkspaceFilter filter)
    {
        var path = Path.Combine(_root, relativePath);
        return !filter.IsDocument(path) || !filter.IsRelevantChange(path);
    }

    private async Task<IndexingSummary> ApplyCoreAsync(WorkspaceChangeSet changes, CancellationToken ct)
    {
        var folderStructureChanged = changes.RescanRequired
            || changes.Changes.Any(c => c.IsDirectory && c.Kind is WorkspaceChangeKind.Created or WorkspaceChangeKind.Renamed);
        var started = DateTime.UtcNow;

        var removalFiles = new List<string>();
        var removalFolders = new List<string>();
        var toCheck = new List<string>();
        foreach (var change in changes.Changes)
        {
            switch (change.Kind)
            {
                case WorkspaceChangeKind.Deleted:
                    AddRemoval(change.Path, removalFiles, removalFolders);
                    break;
                case WorkspaceChangeKind.Renamed:
                    if (change.OldPath is not null)
                    {
                        AddRemoval(change.OldPath, removalFiles, removalFolders);
                    }

                    toCheck.Add(change.Path);
                    break;
                default:
                    toCheck.Add(change.Path);
                    break;
            }
        }

        if (folderStructureChanged)
        {
            ct.ThrowIfCancellationRequested();
            var full = await ReconcileAsync(null, ct).ConfigureAwait(false);
            return full;
        }

        var stamps = ReadStamps(out var reset);
        int indexed = 0, unchanged = 0, failed = 0;
        var upserts = new List<IndexedDocument>();
        var touches = new List<(string, IndexStamp)>();
        foreach (var path in toCheck.Distinct(WorkspacePaths.Comparer))
        {
            ct.ThrowIfCancellationRequested();
            var full = WorkspacePaths.Normalize(path);
            if (!_filter.IsRelevantChange(full) || !_filter.IsDocument(full))
            {
                if (WorkspacePaths.IsUnder(_root, full))
                {
                    var excluded = WorkspacePaths.GetRelative(_root, full);
                    if (stamps.ContainsKey(excluded)) removalFiles.Add(excluded);
                }
                continue;
            }

            var relative = WorkspacePaths.GetRelative(_root, full);
            if (!WorkspacePaths.IsPhysicallyContained(_root, full))
            {
                removalFiles.Add(relative);
                continue;
            }
            FileInfo info;
            try
            {
                info = new FileInfo(full);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }

            if (!info.Exists)
            {
                if (stamps.ContainsKey(relative))
                {
                    removalFiles.Add(relative);
                }

                continue;
            }

            if (_filter.Options.MaxFileSizeBytes is { } cap && info.Length > cap && !CloudFiles.IsOnlineOnly(info.Attributes))
            { removalFiles.Add(relative); continue; }

            // A watcher event is an explicit hint that something changed, so coarse timestamps must not hide an edit.
            var outcome = Evaluate(relative, full, info.Length, info.LastWriteTimeUtc, stamps.GetValueOrDefault(relative), ct, trustStat: false);
            if (outcome.Document is not null)
            {
                upserts.Add(outcome.Document);
                indexed++;
            }
            else if (outcome.Failed)
            {
                failed++;
            }
            else
            {
                unchanged++;
                if (outcome.Touch is not null)
                {
                    touches.Add((relative, outcome.Touch));
                }
            }
        }

        ct.ThrowIfCancellationRequested();
        WriteBatch(upserts, removalFiles, removalFolders, touches);

        return new IndexingSummary(toCheck.Count, indexed, unchanged, removalFiles.Count + removalFolders.Count, failed, DateTime.UtcNow - started, reset);
    }

    private void AddRemoval(string path, List<string> files, List<string> folders)
    {
        var full = WorkspacePaths.Normalize(path);
        if (!WorkspacePaths.IsUnder(_root, full))
        {
            return;
        }

        var relative = WorkspacePaths.GetRelative(_root, full);
        files.Add(relative);
        folders.Add(relative + "/");
    }

    private IReadOnlyDictionary<string, IndexStamp> ReadStamps(out bool recreated)
    {
        recreated = false;
        try
        {
            return _index.GetAllStamps();
        }
        catch (SqliteException ex) when (SearchIndex.IsCorruption(ex))
        {
            _index.Reset("The index became corrupt while in use: " + ex.Message);
            recreated = true;
            return new Dictionary<string, IndexStamp>(WorkspacePaths.Comparer);
        }
    }

    private void WriteBatch(List<IndexedDocument> upserts, List<string> removals, List<string>? folders,
        List<(string RelativePath, IndexStamp Stamp)>? touches = null)
    {
        if (upserts.Count == 0 && removals.Count == 0 && (folders is null || folders.Count == 0) && (touches is null || touches.Count == 0))
        {
            return;
        }

        try
        {
            _index.Apply(upserts, removals, folders, touches);
        }
        catch (SqliteException ex) when (SearchIndex.IsCorruption(ex))
        {
            _index.Reset("The index became corrupt while writing: " + ex.Message);
            _index.Apply(upserts, [], null);
        }
    }

    // Reads and extracts one file. Only a verified content version can skip the read.
    private FileOutcome Evaluate(string relative, string fullPath, long length, DateTime lastWriteUtc, IndexStamp? stored,
        CancellationToken cancellationToken, bool trustStat = true, PhysicalContainment? containment = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!(containment?.Contains(fullPath) ?? WorkspacePaths.IsPhysicallyContained(_root, fullPath)))
        {
            return new FileOutcome(relative, null, null, true);
        }
        // A shared scan can precede graph preparation. Refresh this file's stamp
        // before deciding that the cached content is still current.
        var info = new FileInfo(fullPath);
        try
        {
            length = info.Length;
            lastWriteUtc = info.LastWriteTimeUtc;
            if (CloudFiles.IsOnlineOnly(info.Attributes))
            {
                var nameOnly = new ExtractedDocument(Path.GetFileNameWithoutExtension(relative) + " (online-only)", [], [], string.Empty, 0);
                return new FileOutcome(relative, new IndexedDocument(relative, nameOnly,
                    new IndexStamp(lastWriteUtc.Ticks, length, "online-only")), null, false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new FileOutcome(relative, null, null, true); }
        var ticks = lastWriteUtc.Ticks;
        var versionBeforeRead = ContentStamp(fullPath);
        if (trustStat && versionBeforeRead is not null && stored?.ContentVersion == versionBeforeRead
            && stored.Hash != "online-only" && stored.MtimeTicks == ticks && stored.Size == length)
        {
            return new FileOutcome(relative, null, null, false);
        }

        byte[] bytes;
        try
        {
            var limit = _filter.Options.MaxFileSizeBytes ?? DocumentFileService.MaximumEagerLoadBytes;
            var sharing = versionBeforeRead is null ? FileShare.Read : FileShare.ReadWrite | FileShare.Delete;
            using var fallbackGuard = versionBeforeRead is null
                ? File.OpenHandle(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read)
                : null;
            BeforeContentRead?.Invoke(fullPath);
            var loaded = SharedReads is { } shared
                ? shared.Read(fullPath, () => ReadFile(fullPath, limit, sharing, cancellationToken), cancellationToken)
                : ReadFile(fullPath, limit, sharing, cancellationToken);
            if (loaded is null || loaded.Length > limit) return new FileOutcome(relative, null, null, true);
            // A shared read from before an edit must not be recorded against the newer file.
            if (loaded.Length != length) loaded = ReadFile(fullPath, limit, sharing, cancellationToken);
            if (loaded is null) return new FileOutcome(relative, null, null, true);
            bytes = loaded;
            AfterContentRead?.Invoke(fullPath);
            if (ContentStamp(fullPath) != versionBeforeRead)
                return new FileOutcome(relative, null, null, true);
            var afterRead = new FileInfo(fullPath);
            if (!afterRead.Exists || afterRead.Length != length || afterRead.LastWriteTimeUtc.Ticks != ticks)
                return new FileOutcome(relative, null, null, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FileOutcome(relative, null, null, true);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var stamp = new IndexStamp(ticks, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)), versionBeforeRead);
        cancellationToken.ThrowIfCancellationRequested();
        if (stored is not null && string.Equals(stored.Hash, stamp.Hash, StringComparison.Ordinal))
        {
            return new FileOutcome(relative, null, stamp, false);
        }

        var text = TextFileCodec.Decode(bytes).Text;
        cancellationToken.ThrowIfCancellationRequested();
        var content = MarkdownTextExtractor.Extract(relative, text, _profile, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return new FileOutcome(relative, new IndexedDocument(relative, content, stamp), null, false);
    }

    private static byte[]? ReadFile(string path, long limit, FileShare sharing, CancellationToken cancellationToken)
    {
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, sharing);
        var size = RandomAccess.GetLength(handle);
        if (size > limit) return null;
        var bytes = new byte[size];
        for (var total = 0; total < bytes.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = RandomAccess.Read(handle, bytes.AsSpan(total, Math.Min(bytes.Length - total, 256 * 1024)), total);
            if (read == 0) throw new EndOfStreamException();
            total += read;
        }
        return bytes;
    }

    private sealed record FileOutcome(string RelativePath, IndexedDocument? Document, IndexStamp? Touch, bool Failed);
}
