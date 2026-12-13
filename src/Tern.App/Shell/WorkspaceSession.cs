using Tern.Markdown;
using Tern.Filesystem;
using Tern.Search;
using Tern.Workspaces;
using Tern.App.Panels;
using Tern.App.Documents;

namespace Tern.App.Shell;

/// <summary>A workspace problem: the sentence people read and the system's wording for Activity.</summary>
public sealed record WorkspaceProblem(string Reason, string? Details);

public enum WorkspaceContentReadiness { Preparing, Complete, Partial, Canceled, Failed, Stale }

/// <summary>
/// An open folder: its file tree, link graph, full-text index and change watcher, kept consistent with each other.
/// Unsaved editor text is layered over disk content so search and link checks reflect what the user sees.
/// </summary>
public sealed partial class WorkspaceSession : IDisposable
{
    private static readonly SemaphoreSlim SearchWorkers = new(2, 2);
    private readonly WorkspaceScanner _scanner;
    private readonly OverlayTextProvider _overlayText;
    private readonly DiskDocumentTextProvider _diskText;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly SemaphoreSlim _searchGate = new(1, 1);
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private SearchIndex? _index;
    private WorkspaceIndexer? _indexer;
    private WorkspaceWatcher? _watcher;
    private SearchService? _search;
    private bool _disposed;
    // Cancellation can resume OpenAsync before Dispose finishes scheduling teardown.
    private readonly TaskCompletionSource _indexDisposal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _pendingGate = new();
    private readonly Lock _knownFilesGate = new();
    private WorkspaceScanOptions _requestedOptions;
    private readonly ChangeCoalescer _pendingChanges = new();
    private bool _refreshRunning;
    private bool _initializing = true;
    private readonly Dictionary<string, (string? Text, long Version, DocumentAnalysisSnapshot? Analysis)> _pendingText = new(WorkspacePaths.Comparer);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _textVersions = new(WorkspacePaths.Comparer);
    private bool _graphRunning;
    private Task _graphWork = Task.CompletedTask;
    private long _textVersion;
    private long _lastTextChange;
    private readonly CancellationTokenSource _preparationCancellation = new();
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly CancellationToken _lifetime;
    private bool _contentPaused;
    private string? _policyBlockReason;
    public string? PolicyBlockReason => Volatile.Read(ref _policyBlockReason)
        ?? (_watcher?.IsPolicyPending == true ? "Workspace exclusions are being checked. Wait for the rescan to finish." : null);
    public bool IsPreparingContent { get; private set; }
    public bool IsContentReady { get; private set; }
    public bool IsContentAvailable { get; private set; }
    public WorkspaceContentReadiness ContentReadiness { get; private set; } = WorkspaceContentReadiness.Preparing;
    public int IncompleteDocumentCount { get; private set; }
    public string ContentStatus { get; private set; } = "Preparing workspace";
    public IndexProgress? ContentProgress { get; private set; }
    public event EventHandler? ContentStatusChanged;

    public void CancelContentPreparation()
    {
        if (IsPreparingContent) _preparationCancellation.Cancel();
    }

    private void ReportContentStatus(string text, IndexProgress? progress = null)
    {
        ContentStatus = text;
        ContentProgress = progress;
        // Files finish far faster than the UI can repaint. Coalesce to the latest state; first, last and phase changes still report.
        if (progress is { Processed: > 0 } p && p.Processed < p.Total
            && Environment.TickCount64 - Volatile.Read(ref _lastStatusPost) < StatusPostIntervalMs) return;
        if (Interlocked.Exchange(ref _statusPostPending, 1) == 1) return;
        Post(() =>
        {
            Volatile.Write(ref _statusPostPending, 0);
            Volatile.Write(ref _lastStatusPost, Environment.TickCount64);
            if (!_disposed) ContentStatusChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private const int StatusPostIntervalMs = 100;
    private int _statusPostPending;
    private long _lastStatusPost;

    public event EventHandler? GraphChanged;
    internal Task GraphIdle => _graphWork;
    internal Task TeardownCompleted => _indexDisposal.Task;

    private WorkspaceSession(string root, WorkspaceScanOptions options, MarkdownProfile profile)
    {
        _lifetime = _lifetimeCancellation.Token;
        Root = root;
        _requestedOptions = options.WithExcludePatterns(options.ExcludePatterns);
        _diskText = new DiskDocumentTextProvider(options.MaxFileSizeBytes ?? DocumentFileServiceLimit);
        _overlayText = new OverlayTextProvider(_diskText);
        Profile = profile;
        _scanner = new WorkspaceScanner(Options);
        Graph = new LinkGraph(root, new LinkGraphOptions { Profile = profile });
        FileOperations = new WorkspaceFileOperations(root);
        Tasks = new WorkspaceTaskIndex(root, options.MaxFileSizeBytes ?? DocumentFileServiceLimit,
            IsAdmittedMissingTaskDraft, _lifetime, () => PolicyBlockReason);
        Tasks.ValidatePolicy = CheckPublishedPolicy;
    }

    public string Root { get; }
    public bool IsPrivate { get; private set; }

    /// <summary>False for a browsed physical folder; true for a named workspace or a restored legacy workspace.</summary>
    public bool IsNamedWorkspace { get; internal set; } = true;
    public string Name { get; internal set; } = string.Empty;
    public string? LastActiveDocumentPath { get; internal set; }
    public Tern.App.Settings.ViewMode PreferredViewMode { get; internal set; }

    public WorkspaceScanOptions Options => Volatile.Read(ref _requestedOptions);

    public MarkdownProfile Profile { get; }

    private WorkspaceSnapshot _snapshot = null!;
    public WorkspaceSnapshot Snapshot => Volatile.Read(ref _snapshot);

    public LinkGraph Graph { get; }

    public WorkspaceFileOperations FileOperations { get; }

    public WorkspaceTaskIndex Tasks { get; }

    /// <summary>Non-fatal problems such as a corrupt index that was rebuilt, for display in the status area.</summary>
    public NoticeLog Notices { get; } = new();

    /// <summary>Why live updates stopped after a background failure; null while updates run normally. Cleared by the next successful refresh.</summary>
    public string? UpdatesPausedReason { get { lock (_pendingGate) return _pausedReason; } }

    /// <summary>Raised on the creating thread when a background update or index operation fails, with a user-readable reason.</summary>
    public event EventHandler<string>? ProblemReported;
    public event EventHandler<WorkspaceProblem>? ProblemDetailsReported;

    private string? _pausedReason;

    /// <summary>Test seam: runs inside each change-processing cycle before the snapshot is refreshed.</summary>
    internal Func<WorkspaceChangeSet, Task>? ChangeProcessingHook { get; set; }
    internal Func<Task>? FailedRefreshHook { get; set; }
    internal Func<CancellationToken, Task>? GraphPreparationHook { get; set; }
    internal Func<CancellationToken, Task>? SearchExecutionHook { get; set; }
    internal Func<CancellationToken, Task>? PolicyValidationHook { get; set; }
    internal Action<string>? GraphDiskReadStarting { get; set; }
    internal Func<WorkspaceFilter, CancellationToken, Task>? PolicyScanCompletedHook { get; set; }
    internal Func<WorkspaceFilter, CancellationToken, Task>? PolicyReconcileCompletedHook { get; set; }
    internal WorkspaceWatcher? PolicyWatcherForTests => _watcher;
    internal Action<int>? RebuildBackupStepCompleted
    {
        get => _index?.RebuildBackupStepCompleted;
        set { if (_index is not null) _index.RebuildBackupStepCompleted = value; }
    }
    internal Action? RebuildBackupCommitted
    {
        get => _index?.RebuildBackupCommitted;
        set { if (_index is not null) _index.RebuildBackupCommitted = value; }
    }

    /// <summary>Queues a full rescan and restarts live updates after a pause.</summary>
    public void RequestRescan()
    {
        lock (_pendingGate)
        {
            if (_disposed) return;
            _contentPaused = false;
            BlockPolicy("Workspace exclusions are being checked. Wait for the rescan to finish.");
            Tasks.Invalidate(new WorkspaceChangeSet([], true));
            _pendingChanges.RequireRescan();
            if (_initializing || _refreshRunning) return;
            _refreshRunning = true;
            _ = Task.Run(DrainChangesAsync);
        }
    }

    internal void ApplyExclusionPatterns(IReadOnlyList<string> patterns)
    {
        lock (_pendingGate)
        {
            if (_disposed || _requestedOptions.ExcludePatterns.SequenceEqual(patterns, StringComparer.Ordinal)) return;
            Volatile.Write(ref _requestedOptions, _requestedOptions.WithExcludePatterns(patterns));
            _watcher?.BeginPolicyTransition();
            BlockPolicy("Workspace exclusions are being updated. Wait for the rescan to finish.");
            Tasks.Invalidate(new WorkspaceChangeSet([], true));
            _pendingChanges.RequireRescan();
            if (_initializing || _refreshRunning) return;
            _refreshRunning = true;
            _ = Task.Run(DrainChangesAsync);
        }
    }

    private void BlockPolicy(string reason)
    {
        var previous = Interlocked.Exchange(ref _policyBlockReason, reason);
        _indexer?.Overlay.InvalidateMembership();
        if (previous != reason) Post(() => { if (!_disposed) ContentStatusChanged?.Invoke(this, EventArgs.Empty); });
    }

    private void BeginPolicyTransition()
    {
        _watcher?.BeginPolicyTransition();
        BlockPolicy("Workspace exclusions are being updated. Wait for the rescan to finish.");
        Tasks.Invalidate(new WorkspaceChangeSet([], true));
    }

    private void PauseForUnavailablePolicy(WorkspacePolicyException error)
    {
        const string message = "Workspace exclusions are unavailable. Make .ternignore available locally and choose Rescan.";
        BlockPolicy(message);
        Tasks.Invalidate(new WorkspaceChangeSet([], true));
        Graph.Clear();
        IsContentAvailable = false;
        SetContentCoverage(WorkspaceContentReadiness.Stale, IncompleteDocumentCount, message);
        ReportProblem(message, paused: true, error.Message);
        Post(() => { if (!_disposed) GraphChanged?.Invoke(this, EventArgs.Empty); });
    }

    private void PauseForFailedPolicyTransition(Exception error)
    {
        const string message = "Workspace updates stopped. Resolve the problem and choose Rescan.";
        BlockPolicy(message);
        SetContentCoverage(WorkspaceContentReadiness.Stale, IncompleteDocumentCount, message);
        ReportProblem(message, paused: true, error.Message);
    }

    private void PauseForCanceledPolicyTransition()
    {
        const string message = "Workspace exclusion check was canceled. Choose Rescan to retry.";
        BlockPolicy(message);
        SetContentCoverage(WorkspaceContentReadiness.Stale, IncompleteDocumentCount, message);
    }

    private void CompletePolicyReconciliation()
    {
        var changed = false;
        lock (_pendingGate)
        {
            if (_pendingChanges.RescanRequired) return;
            changed = Interlocked.Exchange(ref _policyBlockReason, null) is not null;
            _indexer?.Overlay.InvalidateMembership();
        }
        if (changed) Post(() => { if (!_disposed) ContentStatusChanged?.Invoke(this, EventArgs.Empty); });
    }

    private void ReportProblem(string reason, bool paused, string? details = null)
    {
        lock (_pendingGate)
        {
            if (_disposed) return;
            if (paused) _pausedReason = reason;
        }
        Notices.Add(reason);
        Post(() =>
        {
            if (_disposed) return;
            // The shell records the problem first, so anyone told about it can already see it.
            ProblemDetailsReported?.Invoke(this, new WorkspaceProblem(reason, details));
            ProblemReported?.Invoke(this, reason);
        });
    }

    /// <summary>Plain words for people. The system's own wording goes to Activity through the problem details.</summary>
    internal static string ProblemText(Exception error) => error switch
    {
        Microsoft.Data.Sqlite.SqliteException sqlite when SearchIndex.IsCorruption(sqlite) =>
            "Tern's search list for this folder is damaged. Press Rebuild to make it again. Your notes are safe.",
        Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 13 } =>
            "Your drive is full, so Tern cannot update its search list. Free some space, then press Rescan. Your notes are safe.",
        Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 5 or 6 } =>
            "Tern's search list is busy right now. Wait a moment, then press Rescan. Your notes are safe.",
        Microsoft.Data.Sqlite.SqliteException =>
            "Tern could not update its search list for this folder. Press Rescan to try again. Your notes are safe.",
        _ => UserProblem.Plain(error),
    };

    /// <summary>Raised on the creating thread after the tree, graph or index changed because files changed on disk.</summary>
    public event EventHandler<WorkspaceChangeSet>? FilesChanged;

    public static async Task<WorkspaceSession> OpenAsync(
        string root,
        string indexDirectory,
        WorkspaceScanOptions? options = null,
        MarkdownProfile profile = MarkdownProfile.Extended,
        IProgress<IndexProgress>? progress = null,
        CancellationToken cancellationToken = default,
        bool indexContent = true,
        Action<WorkspaceSession>? treeReady = null, bool? privateWorkspace = null,
        Func<WorkspaceSession, Task>? treeReadyAsync = null)
    {
        var full = WorkspacePaths.Normalize(root);
        if (!Directory.Exists(full))
        {
            throw new DirectoryNotFoundException($"The folder '{full}' does not exist.");
        }

        var session = new WorkspaceSession(full, options ?? new WorkspaceScanOptions(), profile);
        session.IsPrivate = privateWorkspace ?? WorkspaceDefinition.Load(full)?.Private == true;
        try
        {
            await session.InitializeAsync(indexDirectory, progress, indexContent, treeReady, treeReadyAsync, cancellationToken).ConfigureAwait(true);
        }
        catch
        {
            session.Dispose();
            await session._indexDisposal.Task.ConfigureAwait(false);
            throw;
        }

        if (session._disposed) await session._indexDisposal.Task.ConfigureAwait(false);
        return session;
    }

    /// <summary>True when this session maintains a full-text index; browsed folders are only listed and link-checked.</summary>
    public bool HasContentIndex => _indexer is not null;

    private async Task InitializeAsync(string indexDirectory, IProgress<IndexProgress>? progress, bool indexContent,
        Action<WorkspaceSession>? treeReady, Func<WorkspaceSession, Task>? treeReadyAsync, CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime);
        ct = lifetime.Token;
        // Buffer changes during preparation so sharing the initial scan cannot
        // lose files created, edited or renamed before the workspace becomes ready.
        var initialPolicy = await Task.Run(() => new WorkspaceFilter(Root, Options, requireReadableIgnoreFile: true), ct).ConfigureAwait(true);
        var watcher = await Task.Run(() =>
        {
            var created = new WorkspaceWatcher(Root, initialPolicy,
                includeNonDocument: path => Volatile.Read(ref _initializing) || Graph.HasTargetDependencies(path));
            _watcher = created;
            created.Changed += OnWatcherChanged;
            created.Start();
            return created;
        }, CancellationToken.None).ConfigureAwait(true);
        WorkspaceSnapshot initialSnapshot;
        for (var attempt = 0; ; attempt++)
        {
            initialSnapshot = await _scanner.ScanAsync(initialPolicy, cancellationToken: ct).ConfigureAwait(true);
            var observedGeneration = watcher.PolicyGeneration;
            var current = await Task.Run(() => new WorkspaceFilter(Root, Options, requireReadableIgnoreFile: true), ct).ConfigureAwait(true);
            if (current.Revision == initialPolicy.Revision) break;
            if (attempt == 2) throw new IOException("Workspace exclusions kept changing while the folder was opened. Try again.");
            initialPolicy = current;
            watcher.SetPolicy(initialPolicy, observedGeneration);
        }
        PublishSnapshot(initialSnapshot, ct);
        foreach (var warning in Snapshot.Warnings)
        {
            Notices.Add(warning.Message);
        }

        if (indexContent)
        {
            // Opening can migrate or recreate the database, so it must not run on the UI thread.
            await Task.Run(() =>
            {
                if (!IsPrivate) Directory.CreateDirectory(indexDirectory);
                var databasePath = Path.Combine(indexDirectory, IndexFileName(Root));
                _index = IsPrivate ? SearchIndex.OpenInMemory(Root) : SearchIndex.Open(databasePath, Root);
                foreach (var warning in _index.RebuildCleanupWarnings) Notices.Add(warning);
                if (_index.WasRecreated)
                {
                    Notices.Add($"The search index was rebuilt ({_index.RecreationReason}).");
                }

                _indexer = new WorkspaceIndexer(Root, _index, Options, Profile);
                _indexer.SetPolicy(initialPolicy);
                _indexer.BackgroundError += (_, ex) => ReportProblem("Indexing problem: " + ProblemText(ex), paused: false, ex.Message);
                _search = _indexer.CreateSearchService(IsSearchOverlayAdmitted);
                IsContentAvailable = true;
            }, CancellationToken.None).ConfigureAwait(true);
        }

        IsPreparingContent = true;
        ReportContentStatus("Reading links", new IndexProgress(0, Snapshot.Files.Count, null));
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(ct, _preparationCancellation.Token);
        await _refreshGate.WaitAsync(ct).ConfigureAwait(true);
        var failedDocuments = 0;
        var contentCoverageComplete = Snapshot.IsComplete;
        var treePublished = false;
        try
        {
            treeReady?.Invoke(this);
            if (treeReadyAsync is not null) await treeReadyAsync(this).ConfigureAwait(true);
            treePublished = treeReady is not null || treeReadyAsync is not null;
            await Task.Run(async () =>
            {
                var graphProgress = new CallbackProgress<int>(n =>
                    ReportContentStatus($"Reading links {n}/{Snapshot.Files.Count}", new IndexProgress(n, Snapshot.Files.Count, null)));
                if (_indexer is not null) _diskText.SharedReads = _indexer.SharedReads = new SharedFileReads();
                var links = Task.Run(async () =>
                {
                    if (GraphPreparationHook is { } hook) await hook(preparation.Token).ConfigureAwait(false);
                    await Graph.LoadAsync(Snapshot.Files.Select(f => f.FullPath), _overlayText,
                        _indexer is null ? graphProgress : null, preparation.Token).ConfigureAwait(false);
                }, preparation.Token);
                if (_indexer is null) await links.ConfigureAwait(false);
                else
                {
                    ReportContentStatus($"Indexing 0/{Snapshot.Files.Count}", new IndexProgress(0, Snapshot.Files.Count, null));
                    var indexProgress = new CallbackProgress<IndexProgress>(p =>
                    {
                        ReportContentStatus($"Indexing {p.Processed}/{p.Total}", p);
                        progress?.Report(p);
                    });
                    // Links and search are independent, so they are prepared side by side.
                    var indexing = _indexer.IndexSnapshotAsync(Snapshot, indexProgress, preparation.Token);
                    IndexingSummary summary;
                    try
                    {
                        await AwaitPreparationBranchesAsync(links, indexing, preparation).ConfigureAwait(false);
                        summary = await indexing.ConfigureAwait(false);
                        failedDocuments = summary.Failed;
                        contentCoverageComplete &= summary.IsComplete;
                    }

                    finally { _diskText.SharedReads = null; _indexer.SharedReads = null; }
                }
            }, preparation.Token).ConfigureAwait(true);
            IsContentAvailable = true;
            if (failedDocuments > 0 || !contentCoverageComplete)
            {
                var incomplete = Math.Max(failedDocuments, Snapshot.IncompleteItemCount);
                var message = $"Content coverage is incomplete ({incomplete} unavailable item(s)). Rescan to retry.";
                Notices.Add(message);
                SetContentCoverage(WorkspaceContentReadiness.Partial, incomplete, message);
            }
            else SetContentCoverage(WorkspaceContentReadiness.Complete, 0, indexContent ? "Search ready" : "Links ready");
        }
        catch (OperationCanceledException) when (treePublished && preparation.IsCancellationRequested)
        {
            _contentPaused = true;
            IsContentAvailable = _indexer is not null;
            SetContentCoverage(WorkspaceContentReadiness.Canceled, 0,
                "Indexing stopped; the file tree is available. Search and links may be incomplete. Rescan to resume.");
        }
        catch (Exception ex) when (treePublished && ex is not OperationCanceledException)
        {
            _contentPaused = true;
            IsContentAvailable = _indexer is not null;
            SetContentCoverage(WorkspaceContentReadiness.Failed, 0,
                "Indexing failed; the file tree is available. Search and links may be incomplete.");
            ReportProblem("Updates paused: " + ProblemText(ex), paused: true, ex.Message);
        }
        finally
        {
            IsPreparingContent = false;
            Post(() => { if (!_disposed) ContentStatusChanged?.Invoke(this, EventArgs.Empty); });
            _refreshGate.Release();
            lock (_pendingGate)
            {
                _initializing = false;
                if (!_pendingChanges.IsEmpty && !_disposed)
                { _refreshRunning = true; _ = Task.Run(DrainChangesAsync, CancellationToken.None); }
            }
        }
    }

    private void SetContentCoverage(WorkspaceContentReadiness readiness, int incompleteDocuments, string status)
    {
        ContentReadiness = readiness;
        IncompleteDocumentCount = incompleteDocuments;
        IsContentReady = readiness == WorkspaceContentReadiness.Complete;
        ReportContentStatus(status);
    }

    private static async Task AwaitPreparationBranchesAsync(Task first, Task second, CancellationTokenSource cancellation)
    {
        await Task.WhenAny(first, second).ConfigureAwait(false);
        if (first.IsFaulted || second.IsFaulted) cancellation.Cancel();
        try { await Task.WhenAll(first, second).ConfigureAwait(false); }
        catch
        {
            cancellation.Cancel();
            throw;
        }
    }

    private sealed class CallbackProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    /// <summary>One index database per workspace, named by a hash of its path so different folders never share an index.</summary>
    public static string IndexFileName(string root)
    {
        var normalized = WorkspacePaths.Normalize(root);
        if (WorkspacePaths.IsCaseInsensitive) normalized = normalized.ToUpperInvariant();
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalized));
        return "index-" + Convert.ToHexString(bytes, 0, 8).ToLowerInvariant() + ".db";
    }

    public SearchPage Search(string? query, int limit = 30, int offset = 0, CancellationToken cancellationToken = default, int snippetLength = 160, string? pathPrefix = null)
    {
        if (CheckPublishedPolicy() is { } blocked) return SearchPage.Empty with { Error = blocked };
        var page = _search is null ? SearchPage.Empty : _search.Query(query, new SearchOptions(limit, offset, snippetLength, pathPrefix), cancellationToken);
        return CheckPublishedPolicy() is { } changed ? SearchPage.Empty with { Error = changed } : page;
    }

    public SearchPage SearchConsistentPage(string? query, int limit, int offset, SearchRevision? expectedRevision,
        CancellationToken cancellationToken = default)
    {
        if (CheckPublishedPolicy() is { } blocked) return SearchPage.Empty with { Error = blocked };
        var page = _search is null ? SearchPage.Empty : _search.QueryConsistentPage(query, new SearchOptions(limit, offset), expectedRevision, cancellationToken);
        return CheckPublishedPolicy() is { } changed ? SearchPage.Empty with { Error = changed } : page;
    }

    public async Task<SearchPage> SearchConsistentPageAsync(string? query, int limit, int offset, SearchRevision? expectedRevision,
        CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime);
        var token = linked.Token;
        await _searchGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await SearchWorkers.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return await Task.Run(async () =>
                {
                    if (SearchExecutionHook is { } hook) await hook(token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    return SearchConsistentPage(query, limit, offset, expectedRevision, token);
                }, token).ConfigureAwait(false);
            }
            finally { SearchWorkers.Release(); }
        }
        finally { _searchGate.Release(); }
    }

    public QuickOpenResults QuickOpen(string? query, int limit = 50) =>
        QuickOpen(query, limit, CancellationToken.None);

    public QuickOpenResults QuickOpen(string? query, int limit, CancellationToken cancellationToken)
    {
        QuickOpenResults Blocked(string reason) => Tern.Search.QuickOpen.Search(query, [], [], limit, cancellationToken) with { Error = reason };
        if (CheckPublishedPolicy() is { } blocked) return Blocked(blocked);
        var snapshot = Snapshot;
        var graphRevision = Graph.Revision;
        var headingMode = query?.TrimStart().StartsWith('#') == true;
        var result = Tern.Search.QuickOpen.Search(query, headingMode ? [] : snapshot.Files.Select(f => f.RelativePath),
            headingMode ? HeadingCandidate.FromGraph(Graph) : [], limit, cancellationToken);
        if (CheckPublishedPolicy() is { } changed) return Blocked(changed);
        if (!ReferenceEquals(snapshot, Snapshot) || graphRevision != Graph.Revision)
            return Blocked("The workspace changed. Search again to see current results.");
        return result;
    }

    private string? CheckPublishedPolicy()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (PolicyBlockReason is { } blocked) return blocked;
        WorkspaceFilter current;
        try { current = new WorkspaceFilter(Root, Options, requireReadableIgnoreFile: true); }
        catch (WorkspacePolicyException ex)
        {
            PauseForUnavailablePolicy(ex);
            return PolicyBlockReason ?? "Workspace exclusions are unavailable. Choose Rescan to retry.";
        }
        if (PolicyBlockReason is { } pending) return pending;
        if (current.Revision != Snapshot.Policy?.Revision)
        {
            RequestRescan();
            return "Workspace exclusions changed. Wait for the rescan to finish.";
        }
        return PolicyBlockReason;
    }

    /// <summary>Revalidates the published exclusion policy on a bounded worker before using a retained result.</summary>
    public async Task<string?> ValidateCurrentPolicyAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime);
        var token = linked.Token;
        await SearchWorkers.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var problem = await Task.Run(async () =>
            {
                if (PolicyValidationHook is { } hook) await hook(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return CheckPublishedPolicy();
            }, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return problem;
        }
        finally { SearchWorkers.Release(); }
    }

    public string ToFullPath(string relativePath) => Path.GetFullPath(Path.Combine(Root, relativePath));
    public bool HasUnsavedSearchBuffers => _indexer?.Overlay.Count > 0;

    private (WorkspaceSnapshot Snapshot, HashSet<string> Paths)? _knownFiles;

    /// <summary>Constant-time membership in the current snapshot; rebuilt only when the snapshot changes.</summary>
    internal bool IsKnownFile(string path)
    {
        lock (_knownFilesGate)
        {
            var snapshot = Snapshot;
            var known = _knownFiles;
            if (known is null || !ReferenceEquals(known.Value.Snapshot, snapshot))
            {
                known = (snapshot, snapshot.Files.Select(file => file.FullPath).ToHashSet(WorkspacePaths.Comparer));
                _knownFiles = known;
            }
            return known.Value.Paths.Contains(path);
        }
    }

    public async Task<IndexingSummary> RebuildSearchAsync(IProgress<IndexProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime);
        await _refreshGate.WaitAsync(linked.Token).ConfigureAwait(false);
        var rebuilding = false;
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            if (PolicyBlockReason is { } blocked) throw new InvalidOperationException(blocked);
            var indexer = _indexer ?? throw new InvalidOperationException("This folder has no search index.");
            rebuilding = true;
            SetContentCoverage(WorkspaceContentReadiness.Preparing, IncompleteDocumentCount,
                "Rebuilding search; results may be incomplete until it finishes.");
            var summary = await indexer.RebuildAsync(Snapshot, progress, linked.Token).ConfigureAwait(false);
            if (summary.Failed > 0 || !summary.IsComplete)
            {
                var incomplete = Math.Max(summary.Failed, Snapshot.IncompleteItemCount);
                SetContentCoverage(WorkspaceContentReadiness.Stale, incomplete,
                    summary.WasPublished
                        ? $"Search was rebuilt, but content coverage is incomplete ({incomplete} unavailable item(s)). Rescan to retry."
                        : $"Search was not rebuilt; the previous index was kept because {incomplete} item(s) were unavailable. Rescan to retry.");
            }
            else SetContentCoverage(WorkspaceContentReadiness.Complete, 0, "Search ready");
            return summary;
        }
        catch (WorkspacePolicyException ex)
        {
            PauseForUnavailablePolicy(ex);
            throw;
        }
        catch (WorkspacePolicyChangedException)
        {
            SetContentCoverage(WorkspaceContentReadiness.Stale, IncompleteDocumentCount,
                "Workspace exclusions changed. Rescan before rebuilding search.");
            RequestRescan();
            throw;
        }
        catch (OperationCanceledException) when (rebuilding && !_lifetime.IsCancellationRequested)
        {
            SetContentCoverage(WorkspaceContentReadiness.Canceled, IncompleteDocumentCount,
                "Search rebuild canceled; results may be incomplete. Rescan to retry.");
            throw;
        }
        catch (Exception ex) when (rebuilding && ex is not OperationCanceledException)
        {
            SetContentCoverage(WorkspaceContentReadiness.Stale, IncompleteDocumentCount,
                "Search rebuild could not finish; results may be incomplete. Rescan to retry.");
            throw;
        }
        finally { _refreshGate.Release(); }
    }

    /// <summary>Layers unsaved editor text over disk so search and the link graph see what the user sees.</summary>
    public void SetUnsavedText(string path, string text) => SetUnsavedText(path, text, null);

    internal void SetUnsavedText(string path, string text, DocumentAnalysisSnapshot? analysis)
    {
        if (!IsInside(path))
        {
            return;
        }

        path = WorkspacePaths.Normalize(path);
        lock (_pendingGate)
        {
            if (_disposed) return;
            _overlayText.Set(path, text);
            var profile = Profile;
            var length = text.Length;
            _indexer?.SetOverlay(path, text, analysis is null ? null : () => analysis.TryGetCompleted(profile, length));
            var version = Interlocked.Increment(ref _textVersion);
            _textVersions[path] = version;
            _pendingText[path] = (text, version, analysis);
            _lastTextChange = Environment.TickCount64;
            if (!_graphRunning)
            {
                _graphRunning = true;
                _graphWork = Task.Run(UpdatePendingGraphAsync);
            }
        }
    }

    public void ClearUnsavedText(string path, bool refreshGraph = true)
    {
        path = WorkspacePaths.Normalize(path);
        lock (_pendingGate)
        {
            if (_disposed) return;
            var hadOverlay = HasOverlayText(path);
            if (refreshGraph && !hadOverlay) return; // Preserve an already queued disk restore.
            _textVersions.TryRemove(path, out _);
            _pendingText.Remove(path);
            _overlayText.Clear(path);
            _indexer?.ClearOverlay(path);
            if (refreshGraph && hadOverlay)
            {
                var version = Interlocked.Increment(ref _textVersion);
                _textVersions[path] = version;
                _pendingText[path] = (null, version, null);
                _lastTextChange = Environment.TickCount64;
                if (!_graphRunning) { _graphRunning = true; _graphWork = Task.Run(UpdatePendingGraphAsync); }
            }
        }
    }

    /// <summary>Re-reads one saved file into the index and graph.</summary>
    public async Task NotifySavedAsync(string path, string text, CancellationToken cancellationToken = default,
        Action<string>? reportPhase = null)
    {
        if (!IsInside(path))
        {
            return;
        }

        reportPhase?.Invoke("Waiting for workspace updates");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime);
        await _refreshGate.WaitAsync(linked.Token).ConfigureAwait(true);
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            ClearUnsavedText(path, refreshGraph: false);
            // Existing files do not change tree topology. New Save As destinations do.
            reportPhase?.Invoke("Refreshing Library files");
            var policyChanged = await RefreshSnapshotAsync(
                new WorkspaceChangeSet([new WorkspaceChange(WorkspaceChangeKind.Changed, path)], false), null, linked.Token).ConfigureAwait(true);
            if (policyChanged)
            {
                BlockPolicy("Workspace exclusions are being updated. Wait for the rescan to finish.");
                reportPhase?.Invoke("Reconciling workspace exclusions");
                if (_contentPaused)
                    await ReconcilePausedPolicyAsync(Snapshot.Policy!, _watcher?.PolicyGeneration ?? 0, linked.Token).ConfigureAwait(true);
                else
                {
                    var summary = await ReconcilePolicyAsync(Snapshot.Policy!, linked.Token).ConfigureAwait(true);
                    UpdateCoverageAfterRescan(summary);
                    lock (_pendingGate) _pausedReason = null;
                    IsContentAvailable = true;
                }
                CompletePolicyReconciliation();
                Post(() => { if (!_disposed) FilesChanged?.Invoke(this, new WorkspaceChangeSet([], true)); });
                return;
            }
            reportPhase?.Invoke("Updating workspace links");
            var admitted = await Task.Run(() => IsAdmittedGraphDocument(path), linked.Token).ConfigureAwait(true);
            if (admitted)
            {
                using (await WorkspaceAnalysisBudget.AcquireAsync(
                    WorkspaceAnalysisBudget.EstimatedBytes((long)text.Length * sizeof(char)), linked.Token).ConfigureAwait(true))
                {
                    await Task.Run(() => Graph.Update(path, text, () => !HasOverlayText(path), linked.Token), linked.Token).ConfigureAwait(true);
                }
            }
            else await Task.Run(() => Graph.Remove(path), linked.Token).ConfigureAwait(true);
            if (_indexer is not null)
            {
                reportPhase?.Invoke("Updating the workspace search index");
                var summary = await _indexer.ApplyChangesAsync(
                    new WorkspaceChangeSet([new WorkspaceChange(WorkspaceChangeKind.Changed, path)], false),
                    linked.Token).ConfigureAwait(true);
                if (summary.Failed > 0)
                    SetContentCoverage(WorkspaceContentReadiness.Stale, summary.Failed,
                        $"Search may contain stale results for {summary.Failed} document(s). Rescan to retry.");
            }
        }
        catch (WorkspacePolicyException ex)
        {
            PauseForUnavailablePolicy(ex);
            throw;
        }
        catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested && PolicyBlockReason is not null)
        {
            PauseForCanceledPolicyTransition();
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && PolicyBlockReason is not null)
        {
            PauseForFailedPolicyTransition(ex);
            throw;
        }
        finally { _refreshGate.Release(); }
    }

    private async Task UpdatePendingGraphAsync()
    {
        try
        {
            while (true)
            {
                await Task.Delay(180, _lifetime).ConfigureAwait(false);
                KeyValuePair<string, (string? Text, long Version, DocumentAnalysisSnapshot? Analysis)>[] pending;
                lock (_pendingGate)
                {
                    if (_disposed || _pendingText.Count == 0) { _graphRunning = false; return; }
                    if (Environment.TickCount64 - _lastTextChange < 180) continue;
                    pending = _pendingText.ToArray();
                    _pendingText.Clear();
                }
                foreach (var item in pending)
                {
                    if (_disposed) break;
                    await _refreshGate.WaitAsync(_lifetime).ConfigureAwait(false);
                    try
                    {
                        if (_disposed) break;
                        if (_textVersions.GetValueOrDefault(item.Key) != item.Value.Version) continue;
                        if (!IsAdmittedGraphDocument(item.Key))
                        {
                            Graph.Remove(item.Key, () => !_disposed && _textVersions.GetValueOrDefault(item.Key) == item.Value.Version);
                            _indexer?.Overlay.InvalidateMembership();
                            continue;
                        }
                        var text = item.Value.Text;
                        if (text is null && WorkspacePaths.IsPhysicallyContained(Root, item.Key))
                            text = await new DiskDocumentTextProvider(Options.MaxFileSizeBytes ?? DocumentFileServiceLimit).ReadTextAsync(item.Key, _lifetime).ConfigureAwait(false);
                        if (text is not null)
                        {
                            var analysis = item.Value.Analysis is { } shared
                                ? await shared.GetAsync(Profile, text.Length, _lifetime).ConfigureAwait(false) : null;
                            if (_textVersions.GetValueOrDefault(item.Key) != item.Value.Version) continue;
                            using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(
                                WorkspaceAnalysisBudget.EstimatedBytes((long)text.Length * sizeof(char)), _lifetime).ConfigureAwait(false);
                            bool Current() => !_disposed && _textVersions.GetValueOrDefault(item.Key) == item.Value.Version;
                            if (analysis is null) Graph.Update(item.Key, text, Current, _lifetime);
                            else Graph.UpdateAnalyzed(item.Key, text, analysis, Current, _lifetime);
                        }
                        else if (item.Value.Text is null && IsDefinitelyMissing(item.Key))
                            Graph.Remove(item.Key, () => !_disposed && _textVersions.GetValueOrDefault(item.Key) == item.Value.Version && !File.Exists(item.Key));
                        _indexer?.Overlay.InvalidateMembership();
                    }
                    catch (Exception ex) when (ex is ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException)
                    { /* Keep the last valid graph for parser-rejected input. */ }
                    catch (WorkspacePolicyException ex)
                    {
                        PauseForUnavailablePolicy(ex);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        SetContentCoverage(WorkspaceContentReadiness.Stale, IncompleteDocumentCount,
                            "Workspace exclusions could not be verified; search or links may be out of date. Rescan to retry.");
                        ReportProblem("Workspace exclusions could not be verified: " + ProblemText(ex), paused: false, ex.Message);
                    }
                    finally
                    {
                        _refreshGate.Release();
                        if (item.Value.Text is null)
                            ((ICollection<KeyValuePair<string, long>>)_textVersions).Remove(new(item.Key, item.Value.Version));
                    }
                }
                Post(() => { if (!_disposed) GraphChanged?.Invoke(this, EventArgs.Empty); });
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            lock (_pendingGate) _graphRunning = false;
        }
    }

    private async Task<bool> RefreshSnapshotAsync(WorkspaceChangeSet changes, WorkspaceFilter? policy, CancellationToken ct)
    {
        var snapshot = Snapshot;
        if (!changes.RescanRequired && changes.Changes.Count == 0) return false;
        policy ??= await Task.Run(() => new WorkspaceFilter(Root, Options, requireReadableIgnoreFile: true), ct).ConfigureAwait(false);
        var policyChanged = snapshot.Policy?.Revision != policy.Revision;
        if (!policyChanged && await _scanner.TryRefreshFilesAsync(snapshot, changes, ct, policy).ConfigureAwait(false) is { } refreshed)
        {
            var current = await Task.Run(() => new WorkspaceFilter(Root, Options, requireReadableIgnoreFile: true), ct).ConfigureAwait(false);
            if (current.Revision == policy.Revision)
            {
                PublishSnapshot(refreshed, ct);
                return false;
            }
            policy = current;
        }
        await ScanTreeCoreAsync(ct, policy).ConfigureAwait(false);
        return snapshot.Policy?.Revision != Snapshot.Policy?.Revision;
    }

    public async Task RescanTreeAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime);
        await _refreshGate.WaitAsync(linked.Token).ConfigureAwait(true);
        try
        {
            var previous = Snapshot.Policy?.Revision;
            var wasBlocked = PolicyBlockReason is not null;
            await ScanTreeCoreAsync(linked.Token).ConfigureAwait(true);
            if (previous != Snapshot.Policy?.Revision || wasBlocked)
            {
                BlockPolicy("Workspace exclusions are being updated. Wait for the rescan to finish.");
                if (_contentPaused)
                    await ReconcilePausedPolicyAsync(Snapshot.Policy!, _watcher?.PolicyGeneration ?? 0, linked.Token).ConfigureAwait(true);
                else
                {
                    var summary = await ReconcilePolicyAsync(Snapshot.Policy!, linked.Token).ConfigureAwait(true);
                    UpdateCoverageAfterRescan(summary);
                    lock (_pendingGate) _pausedReason = null;
                    IsContentAvailable = true;
                }
                CompletePolicyReconciliation();
                Post(() => { if (!_disposed) FilesChanged?.Invoke(this, new WorkspaceChangeSet([], true)); });
            }
        }
        catch (WorkspacePolicyException ex)
        {
            PauseForUnavailablePolicy(ex);
            throw;
        }
        catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested && PolicyBlockReason is not null)
        {
            PauseForCanceledPolicyTransition();
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && PolicyBlockReason is not null)
        {
            PauseForFailedPolicyTransition(ex);
            throw;
        }
        finally { _refreshGate.Release(); }
    }

    private async Task ScanTreeCoreAsync(CancellationToken cancellationToken, WorkspaceFilter? policy = null)
    {
        policy ??= await Task.Run(() => new WorkspaceFilter(Root, Options, requireReadableIgnoreFile: true), cancellationToken).ConfigureAwait(true);
        var transitionStarted = false;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (Snapshot.Policy?.Revision != policy.Revision && !transitionStarted)
            {
                BeginPolicyTransition();
                transitionStarted = true;
            }
            var scanned = await _scanner.ScanAsync(policy, cancellationToken: cancellationToken).ConfigureAwait(true);
            if (PolicyScanCompletedHook is { } hook) await hook(policy, cancellationToken).ConfigureAwait(true);
            var current = await Task.Run(() => new WorkspaceFilter(Root, Options, requireReadableIgnoreFile: true),
                cancellationToken).ConfigureAwait(true);
            if (current.Revision == policy.Revision)
            {
                PublishSnapshot(scanned, cancellationToken);
                return;
            }
            policy = current;
        }
        throw new IOException("Workspace exclusions kept changing while the folder was scanned. Rescan to retry.");
    }

    private void PublishSnapshot(WorkspaceSnapshot snapshot, CancellationToken cancellationToken)
    {
        lock (_pendingGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_disposed)
            {
                Volatile.Write(ref _snapshot, snapshot);
                _indexer?.Overlay.InvalidateMembership();
            }
        }
    }

    public FindReplace CreateFindReplace() => new(_overlayText);
    public LinkRepairPlanner CreateLinkRepairPlanner() => new(Graph, _overlayText, Profile);

    public async Task<IReadOnlyList<(string Path, int Line, string Context)>> FindUnlinkedMentionsAsync(string path, CancellationToken token = default)
    {
        if (Graph.GetDocument(path) is not { } target) return [];
        var linked = Graph.GetBacklinks(path).Select(link => link.SourcePath).ToHashSet(WorkspacePaths.Comparer);
        var paths = Graph.Documents.Where(source => !WorkspacePaths.PathsEqual(source, path) && !linked.Contains(source)).ToArray();
        var mentions = new List<(string Path, int Line, string Context)>();
        foreach (var name in target.Aliases.Prepend(target.Title).Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var preview = await CreateFindReplace().PreviewAsync(paths, new FindOptions(name, WholeWord: true,
                MaxMatchesPerFile: 1, MaxTotalMatches: int.MaxValue), token).ConfigureAwait(false);
            if (preview.PatternError is { } error) throw new InvalidOperationException(error);
            if (preview.UnreadableFiles.Count > 0) throw new IOException("Some notes could not be read. Check workspace access and retry unlinked mentions.");
            mentions.AddRange(preview.Files.SelectMany(file => file.Matches.Select(match => (file.Path, match.Line, match.Before))));
        }
        return mentions.DistinctBy(mention => mention.Path, WorkspacePaths.Comparer).OrderBy(mention => mention.Path, WorkspacePaths.Comparer).ToArray();
    }

    public bool IsInside(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Root.EndsWith(Path.DirectorySeparatorChar) ? Root : Root + Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    public IEnumerable<string> FilePaths => Snapshot.Files.Select(f => f.FullPath);

    private void OnWatcherChanged(object? sender, WorkspaceChangeSet changes)
    {
        lock (_pendingGate)
        {
            if (_disposed) return;
            Tasks.Invalidate(changes);
            if (changes.RescanRequired)
            {
                BlockPolicy("Workspace exclusions are being checked. Wait for the rescan to finish.");
                _pendingChanges.RequireRescan();
            }
            Coalesce(changes.Changes);
            if (_initializing || _refreshRunning) return;
            _refreshRunning = true;
            _ = Task.Run(DrainChangesAsync);
        }
    }

    private void Coalesce(IEnumerable<WorkspaceChange> changes)
    {
        foreach (var c in changes)
            switch (c.Kind)
            {
                case WorkspaceChangeKind.Created: _pendingChanges.Created(c.Path, c.IsDirectory); break;
                case WorkspaceChangeKind.Changed: _pendingChanges.Changed(c.Path, c.IsDirectory); break;
                case WorkspaceChangeKind.Deleted: _pendingChanges.Deleted(c.Path); break;
                case WorkspaceChangeKind.Renamed: _pendingChanges.Renamed(c.OldPath!, c.Path, c.IsDirectory); break;
            }
    }

    /// <summary>How long queued requests wait so a burst of drops is indexed in a single pass.</summary>
    internal TimeSpan ReindexDelay { get; set; } = TimeSpan.FromMilliseconds(150);

    /// <summary>
    /// Queues the paths touched by a file operation for background indexing. Requests merge with everything already
    /// pending, never block the caller, and run through the same serialized refresh pass as file-watcher changes, which
    /// also removes entries for paths that no longer exist and updates the link graph.
    /// </summary>
    public void QueueReindex(IEnumerable<WorkspaceChange> requested)
    {
        var changes = CollapseNested(requested.Where(change => IsInside(change.Path)));
        if (changes.Count == 0) return;
        lock (_pendingGate)
        {
            if (_disposed) return;
            Tasks.Invalidate(new WorkspaceChangeSet(changes, false));
            Coalesce(changes);
            if (_initializing || _refreshRunning) return;
            _refreshRunning = true;
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(ReindexDelay, _lifetime).ConfigureAwait(false); }
                catch (OperationCanceledException) { lock (_pendingGate) _refreshRunning = false; return; }
                await DrainChangesAsync().ConfigureAwait(false);
            });
        }
    }

    /// <summary>Drops repeated paths and anything inside a folder that is itself part of the request.</summary>
    internal static IReadOnlyList<WorkspaceChange> CollapseNested(IEnumerable<WorkspaceChange> requested)
    {
        var distinct = requested.GroupBy(change => change.Path, WorkspacePaths.Comparer).Select(group => group.Last()).ToList();
        var folders = distinct.Where(change => change.IsDirectory && change.Kind != WorkspaceChangeKind.Deleted).Select(change => change.Path).ToList();
        return [.. distinct.Where(change => !folders.Any(folder => WorkspacePaths.IsUnder(folder, change.Path)))];
    }

    private async Task DrainChangesAsync()
    {
        while (true)
        {
            WorkspaceChangeSet changes;
            lock (_pendingGate)
            {
                if (_disposed || _pendingChanges.IsEmpty) { _refreshRunning = false; return; }
                changes = _pendingChanges.Drain();
            }
            // Replacing an existing file can look like delete/create. Recheck
            // those hints before treating an ordinary save as a tree change.
            changes = changes with
            {
                Changes = changes.Changes.Select(c =>
                c.Kind is WorkspaceChangeKind.Created or WorkspaceChangeKind.Deleted
                    && !c.IsDirectory && IsKnownFile(c.Path) && File.Exists(c.Path)
                    ? c with { Kind = WorkspaceChangeKind.Changed } : c).ToArray()
            };
            bool ok;
            try { ok = await HandleChangesAsync(changes).ConfigureAwait(false); }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { ReportProblem("Updates paused: " + ProblemText(ex), paused: true, ex.Message); ok = false; }
            if (ok) continue;
            if (FailedRefreshHook is { } failedHook) await failedHook().ConfigureAwait(false);
            // A retry requested while the failed batch was finishing must not be lost.
            lock (_pendingGate)
            {
                if (_disposed) { _refreshRunning = false; return; }
                var retryRequested = !_pendingChanges.IsEmpty;
                _pendingChanges.RequireRescan();
                if (retryRequested) continue;
                _refreshRunning = false;
            }
            return;
        }
    }

    private async Task<bool> HandleChangesAsync(WorkspaceChangeSet changes)
    {
        if (_disposed)
        {
            return true;
        }

        await _refreshGate.WaitAsync(_lifetime).ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return true;
            }

            if (ChangeProcessingHook is { } hook) await hook(changes).ConfigureAwait(false);
            _lifetime.ThrowIfCancellationRequested();
            var observedGeneration = _watcher?.PolicyGeneration ?? 0;
            var policy = new WorkspaceFilter(Root, Options, requireReadableIgnoreFile: true);
            if (Snapshot.Policy?.Revision != policy.Revision)
            {
                BlockPolicy("Workspace exclusions are being updated. Wait for the rescan to finish.");
                changes = changes with { RescanRequired = true };
                Tasks.Invalidate(changes);
            }
            var inferredDirectories = changes.Changes.Where(change =>
                change.Kind == WorkspaceChangeKind.Deleted && !change.IsDirectory && !IsDocument(change.Path)
                && (SnapshotContainsDirectory(Snapshot.Tree, change.Path) || Graph.HasKnownDescendants(change.Path)))
                .Select(change => change.Path).ToHashSet(WorkspacePaths.Comparer);
            changes = changes with
            {
                Changes = changes.Changes.Select(change =>
                    inferredDirectories.Contains(change.Path)
                        ? change with { IsDirectory = true } : change).ToArray()
            };
            if (inferredDirectories.Count > 0)
                Tasks.Invalidate(new WorkspaceChangeSet(changes.Changes.Where(change => inferredDirectories.Contains(change.Path)).ToArray(), false));
            var treeChanges = changes with
            {
                Changes = changes.Changes.Where(change => change.IsDirectory || IsDocument(change.Path)
                    || change.OldPath is { } old && IsDocument(old)).ToArray()
            };
            if (treeChanges.RescanRequired || treeChanges.Changes.Count > 0)
            {
                var changedDuringScan = await RefreshSnapshotAsync(treeChanges, policy, _lifetime).ConfigureAwait(false);
                policy = Snapshot.Policy ?? throw new InvalidOperationException("The workspace scan has no exclusion policy.");
                if (changedDuringScan && !changes.RescanRequired)
                {
                    BlockPolicy("Workspace exclusions are being updated. Wait for the rescan to finish.");
                    changes = changes with { RescanRequired = true };
                    treeChanges = treeChanges with { RescanRequired = true };
                    Tasks.Invalidate(changes);
                }
            }
            _lifetime.ThrowIfCancellationRequested();
            if (changes.RescanRequired)
            {
                _watcher?.SetPolicy(policy, observedGeneration);
                _indexer?.SetPolicy(policy);
            }
            if (_contentPaused)
            {
                if (changes.RescanRequired) await ReconcilePausedPolicyAsync(policy, observedGeneration, _lifetime).ConfigureAwait(false);
                if (changes.RescanRequired) CompletePolicyReconciliation();
                Post(() => { if (!_disposed) FilesChanged?.Invoke(this, changes); });
                return true;
            }
            foreach (var change in changes.Changes)
            {
                await ApplyToGraphAsync(change, _lifetime).ConfigureAwait(false);
            }

            IndexingSummary? indexingSummary = null;
            if (changes.RescanRequired)
                indexingSummary = await ReconcilePolicyAsync(policy, _lifetime, observedGeneration).ConfigureAwait(false);
            else if (_indexer is not null && treeChanges.Changes.Count > 0)
            {
                if (treeChanges.Changes.Any(c => c.Kind != WorkspaceChangeKind.Changed || c.IsDirectory))
                    indexingSummary = await _indexer.IndexSnapshotAsync(Snapshot, cancellationToken: _lifetime).ConfigureAwait(false);
                else
                    indexingSummary = await _indexer.ApplyChangesAsync(treeChanges, _lifetime).ConfigureAwait(false);
            }

            _lifetime.ThrowIfCancellationRequested();
            lock (_pendingGate) _pausedReason = null;
            if (changes.RescanRequired) UpdateCoverageAfterRescan(indexingSummary);
            else if (indexingSummary is { Failed: > 0 } || indexingSummary is { IsComplete: false } || !Snapshot.IsComplete)
                UpdateCoverageAfterRescan(indexingSummary);
            IsContentAvailable = true;
            if (changes.RescanRequired) CompletePolicyReconciliation();
            Post(() => { if (!_disposed) FilesChanged?.Invoke(this, changes); });
            return true;
        }
        catch (ObjectDisposedException) when (_disposed)
        {
            return true;
        }
        catch (WorkspacePolicyException ex)
        {
            PauseForUnavailablePolicy(ex);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (PolicyBlockReason is not null)
                BlockPolicy("Workspace updates stopped. Resolve the problem and choose Rescan.");
            SetContentCoverage(WorkspaceContentReadiness.Stale, IncompleteDocumentCount,
                "Workspace updates stopped; search or links may be out of date. Rescan to retry.");
            ReportProblem("Updates paused: workspace refresh failed (" + ProblemText(ex) + ")", paused: true, ex.Message);
            return false;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task ReconcilePausedPolicyAsync(WorkspaceFilter policy, long observedGeneration, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            _watcher?.SetPolicy(policy, observedGeneration);
            Tasks.Invalidate(new WorkspaceChangeSet([], true));
            foreach (var path in Graph.Documents)
                if (!policy.IsDocument(path) || !policy.IsRelevantChange(path)) Graph.Remove(path);
            if (_indexer is not null) await _indexer.RemoveExcludedAsync(policy, cancellationToken).ConfigureAwait(false);
            _indexer?.Overlay.InvalidateMembership();
            observedGeneration = _watcher?.PolicyGeneration ?? 0;
            var current = await Task.Run(() => new WorkspaceFilter(Root, Options, requireReadableIgnoreFile: true),
                cancellationToken).ConfigureAwait(false);
            if (current.Revision == policy.Revision)
            {
                _watcher?.SetPolicy(policy, observedGeneration);
                if (!IsContentAvailable)
                {
                    const string message = "Workspace content updates are paused. Choose Rescan to resume indexing.";
                    lock (_pendingGate) _pausedReason = message;
                    SetContentCoverage(WorkspaceContentReadiness.Stale, IncompleteDocumentCount, message);
                }
                return;
            }
            await ScanTreeCoreAsync(cancellationToken, current).ConfigureAwait(false);
            policy = Snapshot.Policy ?? throw new InvalidOperationException("The workspace scan has no exclusion policy.");
        }
        throw new IOException("Workspace exclusions kept changing while content was updated. Rescan to retry.");
    }

    private async Task<IndexingSummary?> ReconcilePolicyAsync(WorkspaceFilter policy, CancellationToken cancellationToken,
        long? observedPolicyGeneration = null)
    {
        var observedGeneration = observedPolicyGeneration ?? _watcher?.PolicyGeneration ?? 0;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            _watcher?.SetPolicy(policy, observedGeneration);
            _indexer?.SetPolicy(policy);
            Tasks.Invalidate(new WorkspaceChangeSet([], true));
            await ReconcileGraphAsync(policy, cancellationToken).ConfigureAwait(false);
            var summary = _indexer is null ? null
                : await _indexer.IndexSnapshotAsync(Snapshot, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (PolicyReconcileCompletedHook is { } hook) await hook(policy, cancellationToken).ConfigureAwait(false);
            observedGeneration = _watcher?.PolicyGeneration ?? 0;
            var current = await Task.Run(() => new WorkspaceFilter(Root, Options, requireReadableIgnoreFile: true),
                cancellationToken).ConfigureAwait(false);
            if (current.Revision == policy.Revision)
            {
                _watcher?.SetPolicy(policy, observedGeneration);
                return summary;
            }
            await ScanTreeCoreAsync(cancellationToken, current).ConfigureAwait(false);
            policy = Snapshot.Policy ?? throw new InvalidOperationException("The workspace scan has no exclusion policy.");
        }
        throw new IOException("Workspace exclusions kept changing while content was updated. Rescan to retry.");
    }

    private async Task ReconcileGraphAsync(WorkspaceFilter policy, CancellationToken cancellationToken)
    {
        var missingDrafts = _overlayText.BufferedPaths()
            .Where(IsDefinitelyMissing)
            .Where(path => WorkspacePaths.IsPhysicallyContained(Root, path) && IsAdmittedMissingDraft(path, policy))
            .ToArray();
        var rescanPaths = Snapshot.Files.Select(f => f.FullPath).Concat(missingDrafts)
            .Distinct(WorkspacePaths.Comparer);
        if (Snapshot.IsComplete)
            await Graph.LoadAsync(rescanPaths, _overlayText, cancellationToken: cancellationToken).ConfigureAwait(false);
        else
            await Graph.MergeAsync(rescanPaths, _overlayText, cancellationToken: cancellationToken,
                removeExisting: path => !policy.IsDocument(path) || !policy.IsRelevantChange(path)).ConfigureAwait(false);
        _indexer?.Overlay.InvalidateMembership();
    }

    private void UpdateCoverageAfterRescan(IndexingSummary? summary)
    {
        if (summary is { Failed: > 0 } || summary is { IsComplete: false } || !Snapshot.IsComplete)
        {
            var incomplete = Math.Max(summary?.Failed ?? 0, Snapshot.IncompleteItemCount);
            SetContentCoverage(WorkspaceContentReadiness.Stale, incomplete,
                $"Search may contain stale results; coverage is incomplete ({incomplete} unavailable item(s)). Rescan to retry.");
        }
        else SetContentCoverage(WorkspaceContentReadiness.Complete, 0, HasContentIndex ? "Search ready" : "Links ready");
    }

    private async Task ApplyToGraphAsync(WorkspaceChange change, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Atomic saves can emit deletion/recreation hints after an unsaved
        // duplicate has been restored. Disk hints must never remove that draft.
        if (!change.IsDirectory && HasOverlayText(change.Path)) return;
        if (!change.IsDirectory && change.Kind != WorkspaceChangeKind.Deleted && IsDocument(change.Path)
            && !IsAdmittedGraphDocument(change.Path))
        {
            if (change.OldPath is { } old && !HasOverlayText(old)) Graph.Remove(old);
            Graph.Remove(change.Path);
            if (change.OldPath is { } oldTarget) Graph.RefreshTarget(oldTarget, cancellationToken: cancellationToken);
            Graph.RefreshTarget(change.Path, cancellationToken: cancellationToken);
            return;
        }
        switch (change.Kind)
        {
            case WorkspaceChangeKind.Deleted:
                if (File.Exists(change.Path) && IsDocument(change.Path))
                { await ApplyToGraphAsync(change with { Kind = WorkspaceChangeKind.Changed }, cancellationToken).ConfigureAwait(false); break; }
                if (Directory.Exists(change.Path)) break;
                if (change.IsDirectory || IsDocument(change.Path)) Graph.Remove(change.Path);
                Graph.RefreshTarget(change.Path, change.IsDirectory, cancellationToken);
                break;
            case WorkspaceChangeKind.Renamed when change.OldPath is not null:
                if (change.IsDirectory || IsDocument(change.OldPath) && IsDocument(change.Path))
                    Graph.Rename(change.OldPath, change.Path);
                else if (IsDocument(change.OldPath))
                {
                    if (!HasOverlayText(change.OldPath)) Graph.Remove(change.OldPath);
                }
                else if (IsDocument(change.Path))
                    await ApplyToGraphAsync(change with { Kind = WorkspaceChangeKind.Created, OldPath = null }, cancellationToken).ConfigureAwait(false);
                Graph.RefreshTarget(change.OldPath, change.IsDirectory, cancellationToken);
                Graph.RefreshTarget(change.Path, change.IsDirectory, cancellationToken);
                break;
            case WorkspaceChangeKind.Created or WorkspaceChangeKind.Changed:
                if (!change.IsDirectory && IsDocument(change.Path) && File.Exists(change.Path))
                {
                    try
                    {
                        if (!WorkspacePaths.IsPhysicallyContained(Root, change.Path)) { Graph.Remove(change.Path); break; }
                        if (CloudFiles.IsOnlineOnly(change.Path)) { Graph.Remove(change.Path); break; }
                        var limit = Options.MaxFileSizeBytes ?? DocumentFileServiceLimit;
                        while (true)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var length = new FileInfo(change.Path).Length;
                            if (length > limit) { Graph.Remove(change.Path); break; }
                            var sourceBytes = length > WorkspaceAnalysisBudget.CapacityBytes / 2
                                ? WorkspaceAnalysisBudget.CapacityBytes : length * 2;
                            using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(
                                WorkspaceAnalysisBudget.EstimatedBytes(sourceBytes), cancellationToken).ConfigureAwait(false);
                            if (HasOverlayText(change.Path)) break;
                            GraphDiskReadStarting?.Invoke(change.Path);
                            var text = await new DiskDocumentTextProvider(length)
                                .ReadTextAsync(change.Path, cancellationToken).ConfigureAwait(false);
                            if (text is null)
                            {
                                // A growing file must be re-admitted before allocating its larger payload.
                                if (File.Exists(change.Path) && new FileInfo(change.Path).Length > length) continue;
                                break;
                            }
                            // An open dirty buffer wins over watcher events from an older save.
                            if (!HasOverlayText(change.Path))
                                Graph.Update(change.Path, text, () => !_disposed && !HasOverlayText(change.Path), cancellationToken);
                            break;
                        }
                    }
                    catch (IOException)
                    {
                        // The writer still has the file open; the next event will carry the final content.
                    }
                }
                else if (!change.IsDirectory && !IsDocument(change.Path))
                    Graph.RefreshTarget(change.Path, cancellationToken: cancellationToken);

                break;
        }
    }

    private static bool SnapshotContainsDirectory(FileTreeNode root, string path)
    {
        if (WorkspacePaths.PathsEqual(root.FullPath, path)) return true;
        foreach (var child in root.Children)
            if (child.IsDirectory && WorkspacePaths.IsSameOrUnder(child.FullPath, path))
                return SnapshotContainsDirectory(child, path);
        return false;
    }

    private const long DocumentFileServiceLimit = Tern.Filesystem.DocumentFileService.MaximumEagerLoadBytes;
    private bool HasOverlayText(string path) => _overlayText.Contains(path);

    private static bool IsDefinitelyMissing(string path)
    {
        try { File.GetAttributes(path); return false; }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private bool IsAdmittedMissingDraft(string path, WorkspaceFilter filter)
    {
        if (!filter.IsDocument(path) || !filter.IsRelevantChange(path)) return false;
        var depth = 0;
        for (var directory = Path.GetDirectoryName(path); directory is not null && WorkspacePaths.IsUnder(Root, directory); directory = Path.GetDirectoryName(directory))
        {
            if (Options.MaxDepth is { } max && ++depth > max) return false;
            FileAttributes attributes;
            try { attributes = File.GetAttributes(directory); }
            catch (FileNotFoundException) { continue; }
            catch (DirectoryNotFoundException) { continue; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            if (filter.IsDirectoryExcluded(Path.GetFileName(directory), WorkspacePaths.GetRelative(Root, directory), attributes)) return false;
            if (!Options.FollowDirectoryLinks && (attributes & FileAttributes.ReparsePoint) != 0) return false;
        }
        return true;
    }

    private bool IsAdmittedMissingTaskDraft(string path)
    {
        if (PolicyBlockReason is not null) return false;
        if (!IsInside(path) || !IsDefinitelyMissing(path) || !WorkspacePaths.IsPhysicallyContained(Root, path)) return false;
        var filter = new WorkspaceFilter(Root, Options, requireReadableIgnoreFile: true);
        return IsAdmittedMissingDraft(path, filter);
    }

    private bool IsAdmittedGraphDocument(string path)
    {
        if (PolicyBlockReason is not null) return false;
        if (IsKnownFile(path)) return true;
        if (HasOverlayText(path) && IsAdmittedMissingTaskDraft(path)) return true;
        if (Snapshot.IsComplete || !Graph.Contains(path) || !WorkspacePaths.IsPhysicallyContained(Root, path)) return false;
        var filter = new WorkspaceFilter(Root, Options, requireReadableIgnoreFile: true);
        return IsAdmittedMissingDraft(path, filter);
    }

    private bool IsSearchOverlayAdmitted(string path) =>
        IsKnownFile(path) || Graph.Contains(path) && IsAdmittedGraphDocument(path);

    private bool IsDocument(string path) =>
        Options.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
        || Options.IncludeTextFiles && Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase);

    private void Post(Action action)
    {
        if (_context is null)
        {
            action();
        }
        else
        {
            _context.Post(_ => action(), null);
        }
    }

    public void Dispose()
    {
        lock (_pendingGate)
        {
            if (_disposed) return;
            _disposed = true;
            _pendingText.Clear();
        }

        _lifetimeCancellation.Cancel();
        Tasks.Dispose();
        _preparationCancellation.Cancel();
        _watcher?.Dispose();
        _ = DisposeIndexAsync().ContinueWith(disposal =>
        {
            if (disposal.IsFaulted) _indexDisposal.TrySetException(disposal.Exception!.InnerExceptions);
            else if (disposal.IsCanceled) _indexDisposal.TrySetCanceled();
            else _indexDisposal.TrySetResult();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task DisposeIndexAsync()
    {
        await _refreshGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Task graphWork;
            lock (_pendingGate) graphWork = _graphWork;
            await graphWork.ConfigureAwait(false);
            _indexer?.Dispose();
            _index?.Dispose();
            _preparationCancellation.Dispose();
            _lifetimeCancellation.Dispose();
        }
        finally { _refreshGate.Release(); }
    }
}
