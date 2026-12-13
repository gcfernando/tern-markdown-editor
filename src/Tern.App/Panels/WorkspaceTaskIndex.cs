using Tern.Filesystem;
using Tern.App.Documents;
using Tern.Markdown;
using Tern.Workspaces;

namespace Tern.App.Panels;

/// <summary>An immutable editor snapshot captured on the editor's owning thread.</summary>
public sealed record TaskBufferSnapshot(
    Guid SessionId,
    long TextRevision,
    int Length,
    bool IsDirty,
    Func<string> ReadText,
    MarkdownAnalysis? Analysis)
{
    public DocumentAnalysisSnapshot? PendingAnalysis { get; init; }
}

public sealed record WorkspaceTaskResult(
    IReadOnlyList<TaskEntry> Entries,
    int UnavailableFiles,
    int UnverifiedFiles,
    long Generation,
    bool IsCurrent)
{
    public string? Error { get; init; }
}

/// <summary>
/// Keeps task facts for a workspace without retaining document text. File notifications are hints:
/// changed files are reread, and a replacement tree is reconciled with strong disk stamps.
/// </summary>
public sealed class WorkspaceTaskIndex : IDisposable
{
    private static readonly SemaphoreSlim DiskWorkers = new(2, 2);
    private readonly string _root;
    private readonly IDocumentTextProvider _disk;
    private readonly Func<string, FileContentStamp?> _stamp;
    private readonly Func<string, bool> _admittedMissingDraft;
    private readonly Func<string?>? _policyProblem;
    private readonly CancellationToken _lifetime;
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly Lock _stateGate = new();
    private int _activeScans;
    private bool _disposed;
    private Dictionary<string, CachedFile> _files = new(WorkspacePaths.Comparer);
    private readonly HashSet<string> _changedPaths = new(WorkspacePaths.Comparer);
    private readonly HashSet<string> _changedDirectories = new(WorkspacePaths.Comparer);
    private bool _rescan;
    private long _generation;

    public void Dispose()
    {
        lock (_stateGate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_activeScans == 0) _scanGate.Dispose();
        }
    }

    internal Func<string, CancellationToken, Task>? BeforeDiskRead { get; set; }
    internal Func<string?>? ValidatePolicy { get; set; }

    public WorkspaceTaskIndex(string root, long maximumBytes, Func<string, bool> admittedMissingDraft,
        CancellationToken lifetime = default, Func<string?>? policyProblem = null)
        : this(root, new DiskDocumentTextProvider(maximumBytes), FileIdentity.TryGetContentStamp, admittedMissingDraft, policyProblem, lifetime)
    {
    }

    internal WorkspaceTaskIndex(string root, IDocumentTextProvider disk, Func<string, FileContentStamp?> stamp,
        Func<string, bool> admittedMissingDraft, Func<string?>? policyProblem = null, CancellationToken lifetime = default)
    {
        _root = WorkspacePaths.Normalize(root);
        _disk = disk;
        _stamp = stamp;
        _admittedMissingDraft = admittedMissingDraft;
        _lifetime = lifetime;
        _policyProblem = policyProblem;
    }

    public long Generation { get { lock (_stateGate) return _generation; } }

    /// <summary>Invalidates the affected paths; overflow or an explicit rescan reconciles all disk files.</summary>
    public void Invalidate(WorkspaceChangeSet changes)
    {
        lock (_stateGate)
        {
            _generation++;
            if (changes.RescanRequired)
            {
                _rescan = true;
                _changedPaths.Clear();
                _changedDirectories.Clear();
                return;
            }

            foreach (var change in changes.Changes)
            {
                AddChangedPath(change.Path, change.IsDirectory);
                if (change.OldPath is { } old) AddChangedPath(old, change.IsDirectory);
            }
        }
    }

    private void AddChangedPath(string path, bool directory)
    {
        var full = WorkspacePaths.Normalize(path);
        _changedPaths.Add(full);
        if (directory) _changedDirectories.Add(full);
    }

    public async Task<WorkspaceTaskResult> ScanAsync(
        IReadOnlyList<WorkspaceFile> files,
        MarkdownProfile profile,
        IReadOnlyDictionary<string, TaskBufferSnapshot> buffers,
        CancellationToken cancellationToken = default)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime);
        var ct = lifetime.Token;
        ct.ThrowIfCancellationRequested();
        lock (_stateGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activeScans++;
        }
        bool entered = false;
        try
        {
            await _scanGate.WaitAsync(ct).ConfigureAwait(false);
            entered = true;
            if (ValidatePolicy?.Invoke() is { } invalidPolicy)
                return new WorkspaceTaskResult([], 0, 0, Generation, false) { Error = invalidPolicy };
            if (_policyProblem?.Invoke() is { } initialProblem)
                return new WorkspaceTaskResult([], 0, 0, Generation, false) { Error = initialProblem };
            long generation;
            bool rescan;
            HashSet<string> changed;
            string[] directories;
            lock (_stateGate)
            {
                generation = _generation;
                rescan = _rescan;
                changed = new HashSet<string>(_changedPaths, WorkspacePaths.Comparer);
                directories = [.. _changedDirectories];
            }

            var candidates = new List<WorkspaceFile>(files);
            var known = files.Select(file => file.FullPath).ToHashSet(WorkspacePaths.Comparer);
            foreach (var (path, buffer) in buffers)
            {
                ct.ThrowIfCancellationRequested();
                if (!buffer.IsDirty || known.Contains(path) || !await IsAdmittedMissingDraftAsync(path, ct).ConfigureAwait(false))
                    continue;
                candidates.Add(new WorkspaceFile(path, WorkspacePaths.GetRelative(_root, path),
                    (long)buffer.Length * sizeof(char), DateTime.MinValue));
            }

            var next = new Dictionary<string, CachedFile>(WorkspacePaths.Comparer);
            var entries = new List<TaskEntry>();
            var unavailable = 0;
            var unverified = 0;
            foreach (var file in candidates)
            {
                ct.ThrowIfCancellationRequested();
                buffers.TryGetValue(file.FullPath, out var buffer);
                _files.TryGetValue(file.FullPath, out var previous);
                var invalidated = rescan || changed.Contains(file.FullPath)
                    || directories.Any(directory => WorkspacePaths.IsSameOrUnder(directory, file.FullPath));
                CachedFile? current;
                if (buffer is not null)
                {
                    current = previous is { IsBuffer: true } && previous.Profile == profile
                        && previous.SessionId == buffer.SessionId && previous.TextRevision == buffer.TextRevision
                        ? previous with { File = file }
                        : await AnalyzeBufferAsync(file, buffer, profile, ct).ConfigureAwait(false);
                }
                else if (file.IsOnlineOnly)
                {
                    unavailable++;
                    continue;
                }
                else
                {
                    var reusable = previous is { IsBuffer: false, Stamp: not null } && previous.Profile == profile;
                    if (reusable && !invalidated && ReferenceEquals(previous!.File, file))
                        current = previous;
                    else
                    {
                        var read = await ReadDiskAsync(file, profile,
                            reusable && !invalidated ? previous : null, ct).ConfigureAwait(false);
                        current = read.File;
                        if (read.Unavailable) unavailable++;
                        if (read.Unverified) unverified++;
                    }
                }

                if (current is null) continue;
                if (current.IsBuffer || current.Stamp is not null) next[file.FullPath] = current;
                foreach (var task in current.Tasks)
                {
                    ct.ThrowIfCancellationRequested();
                    entries.Add(new TaskEntry(file.FullPath, file.RelativePath, task.Line, task.Checked, task.Text)
                    {
                        Tags = current.Tags,
                    });
                }
            }

            ct.ThrowIfCancellationRequested();
            WorkspaceTaskResult result;
            lock (_stateGate)
            {
                if (_policyProblem?.Invoke() is { } problem)
                    return new WorkspaceTaskResult([], 0, 0, generation, false) { Error = problem };
                if (generation != _generation)
                    return new WorkspaceTaskResult(entries, unavailable, unverified, generation, false);
                _files = next;
                _changedPaths.Clear();
                _changedDirectories.Clear();
                _rescan = false;
                result = new WorkspaceTaskResult(entries, unavailable, unverified, generation, true);
            }
            if (ValidatePolicy?.Invoke() is { } changedPolicy)
                return new WorkspaceTaskResult([], 0, 0, Generation, false) { Error = changedPolicy };
            ct.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            if (entered) _scanGate.Release();
            lock (_stateGate)
            {
                if (--_activeScans == 0 && _disposed) _scanGate.Dispose();
            }
        }
    }

    /// <summary>Rechecks a retained unsaved deletion against the current workspace admission policy.</summary>
    public async Task<bool> IsAdmittedMissingDraftAsync(string path, CancellationToken cancellationToken = default)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime);
        await DiskWorkers.WaitAsync(lifetime.Token).ConfigureAwait(false);
        try
        {
            lifetime.Token.ThrowIfCancellationRequested();
            return _admittedMissingDraft(path);
        }
        finally { DiskWorkers.Release(); }
    }

    private static async Task<CachedFile> AnalyzeBufferAsync(
        WorkspaceFile file, TaskBufferSnapshot buffer, MarkdownProfile profile, CancellationToken ct)
    {
        var analysis = buffer.Analysis;
        if (analysis is not null && (analysis.Profile != profile || analysis.CharacterCount != buffer.Length))
            analysis = null;
        if (analysis is null && buffer.PendingAnalysis is { } pending
            && pending.Matches(buffer.SessionId, buffer.TextRevision, buffer.Length, profile))
            analysis = await pending.GetAsync(profile, buffer.Length, ct).ConfigureAwait(false);
        if (analysis is null)
        {
            using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(
                WorkspaceAnalysisBudget.EstimatedBytes((long)buffer.Length * sizeof(char)), ct).ConfigureAwait(false);
            analysis = MarkdownAnalyzer.Analyze(buffer.ReadText(), profile, ct);
        }
        return Build(file, profile, analysis, null, buffer.SessionId, buffer.TextRevision);
    }

    private async Task<DiskRead> ReadDiskAsync(WorkspaceFile file, MarkdownProfile profile, CachedFile? reusable, CancellationToken ct)
    {
        using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(
            WorkspaceAnalysisBudget.EstimatedBytes(file.Length), ct).ConfigureAwait(false);
        string? text = null;
        FileContentStamp? stamp = null;
        var unverified = false;
        await DiskWorkers.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!WorkspacePaths.IsPhysicallyContained(_root, file.FullPath)) return new(null, true, false);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var before = _stamp(file.FullPath);
                if (before is not null && reusable?.Stamp == before)
                    return new(reusable with { File = file }, false, false);
                if (BeforeDiskRead is { } hook) await hook(file.FullPath, ct).ConfigureAwait(false);
                text = await _disk.ReadTextAsync(file.FullPath, ct).ConfigureAwait(false);
                if (text is null) return new(null, true, false);
                var after = _stamp(file.FullPath);
                if (before is not null && after is not null && before != after) continue;
                stamp = before is not null && before == after ? after : null;
                unverified = stamp is null;
                break;
            }
            if (text is null || (stamp is null && !unverified)) return new(null, true, false);
        }
        finally { DiskWorkers.Release(); }

        var analysis = MarkdownAnalyzer.Analyze(text, profile, ct);
        return new(Build(file, profile, analysis, stamp, null, 0), false, unverified);
    }

    private static CachedFile Build(WorkspaceFile file, MarkdownProfile profile, MarkdownAnalysis analysis,
        FileContentStamp? stamp, Guid? sessionId, long textRevision) =>
        new(file, profile, stamp, sessionId, textRevision,
            analysis.Tasks.ToArray(), FrontMatterReader.Read(analysis.FrontMatter?.Yaml).Tags.ToArray());

    private sealed record CachedFile(WorkspaceFile File, MarkdownProfile Profile, FileContentStamp? Stamp,
        Guid? SessionId, long TextRevision, IReadOnlyList<TaskItemInfo> Tasks, IReadOnlyList<string> Tags)
    {
        public bool IsBuffer => SessionId is not null;
    }

    private sealed record DiskRead(CachedFile? File, bool Unavailable, bool Unverified);
}
