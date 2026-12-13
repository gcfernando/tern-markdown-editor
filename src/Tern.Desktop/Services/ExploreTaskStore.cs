using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tern.App.Knowledge;
using Tern.App.Shell;
using Tern.Filesystem;
using Tern.Workspaces;

namespace Tern.Desktop.Services;

internal sealed record ExploreNoteChoice(KnowledgeSource Source, bool Included);
internal sealed record ExploreReportCheckWitness(Guid TaskId, string ReportKey, string SourceKey, int PolicyVersion);
internal readonly record struct ExploreCheckpointWrite(Task<long?> Validated, Task Completion);
internal sealed record ExploreCheckpointStamp(FileContentStamp? Identity, string? Digest);
internal sealed record ExploreRecoveredCheckpoint(ExploreTaskCheckpoint? Checkpoint, ExploreCheckpointStamp? Stamp);
internal sealed record ExploreRetainedTask(string Root, Guid TaskId, long Generation, bool IsPrivate, bool CanRetry, string Question);

/// <summary>Only the unfinished current task. Credentials and provider conversation identifiers never belong here.</summary>
internal sealed record ExploreTaskCheckpoint
{
    public int Version { get; init; } = 1;
    public Guid TaskId { get; init; } = Guid.NewGuid();
    public string WorkspaceRoot { get; init; } = "";
    public string Question { get; init; } = "";
    public string Operation { get; init; } = "Answer question";
    public int Stage { get; init; }
    public ExploreNoteChoice[] Choices { get; init; } = [];
    public string[] AddedNotes { get; init; } = [];
    public KnowledgeTurn? Answer { get; init; }
    public KnowledgeSource[] AnswerSources { get; init; } = [];
    public KnowledgeReportDraft? Draft { get; init; }
    public KnowledgeReportDraft? RetainedDraft { get; init; }
    public string ReportMaterial { get; init; } = "";
    public string ReportCoverage { get; init; } = "";
    public string[] ReportIssues { get; init; } = [];
    public string? ReportIssuesKey { get; init; }
    public KnowledgeCachedNote[] CachedNotes { get; init; } = [];
    public KnowledgeCachedCoverage? CachedCoverage { get; init; }
    public Dictionary<string, KnowledgeSourceState> SourceStates { get; init; } = new(WorkspacePaths.Comparer);
    public string? CheckedContentKey { get; init; }
    public ExploreReportCheckWitness? CheckWitness { get; init; }
    public string Output { get; init; } = "email";
    public Guid? EmailTemplateId { get; init; }
    public Guid? PdfTemplateId { get; init; }
    public Guid? NoteTemplateId { get; init; }
    public string Status { get; init; } = "";
    public string NotFoundReason { get; init; } = "";
    public bool Interrupted { get; init; }
    public string? RetryStep { get; init; }
    public bool InsertionPending { get; init; }
    public bool NeedsRefresh { get; init; }
    public bool HasPending => !string.IsNullOrWhiteSpace(Question) || Choices is { Length: > 0 } || Answer is not null || Draft is not null || RetainedDraft is not null || Interrupted || RetryStep is not null || InsertionPending;

    public bool ValidFor(string root)
    {
        try
        {
            if (!WithinCheckpointBounds()
                || WorkspaceRoot is null || Question is null || Operation is null || Choices is null || AnswerSources is null || AddedNotes is null || ReportMaterial is null || ReportCoverage is null || ReportIssues is null || CachedNotes is null || SourceStates is null || Status is null || NotFoundReason is null
                || Version != 1 || TaskId == Guid.Empty || Stage is < 0 or > 4 || Question.Length > KnowledgeLimits.StoredQuestionLength || Operation.Length > KnowledgeLimits.StoredOperationLength
                || !WorkspacePaths.Comparer.Equals(WorkspacePaths.Normalize(WorkspaceRoot), WorkspacePaths.Normalize(root))
                || Output is not ("email" or "pdf" or "note" or "print") || RetryStep is not (null or "find" or "answer" or "share" or "finish" or "revise")
                || EmailTemplateId == Guid.Empty || PdfTemplateId == Guid.Empty || NoteTemplateId == Guid.Empty) return false;
            if (ReportIssues.Any(issue => string.IsNullOrWhiteSpace(issue)) || ReportIssues.Length > 0 && (Draft is null || ReportIssuesKey is not { Length: 64 } || ReportIssuesKey.Any(character => !Uri.IsHexDigit(character)))) return false;
            if (Answer is not null && (Answer.Question is null || Answer.Answer is null || Answer.Answer.Answer is null || Answer.Answer.Interpretation is null
                || Answer.Answer.Citations is null || Answer.Answer.Citations.Any(citation => citation is null || citation.Reason is null))) return false;
            if (!ValidDraft(Draft) || !ValidDraft(RetainedDraft)) return false;
            bool Inside(string path) => Path.IsPathFullyQualified(path) && WorkspacePaths.IsUnder(root, path);
            if (CachedNotes.Any(note => note is null || note.Text is null || note.Source is null || !AnswerSources.Any(source => source.Id == note.Source.Id
                && WorkspacePaths.PathsEqual(source.Path, note.Source.Path) && source.ContentDigest == note.Source.ContentDigest))
                || CachedNotes.Sum(note => (long)note.Text.Length) > KnowledgeLimits.MaximumQuestionCharacters
                || SourceStates.Any(item => !Inside(item.Key) || item.Value is null || item.Value.PhysicalPath is null
                    || item.Value.PolicyRevision is { } revision && (revision.Length != 64 || revision.Any(character => !Uri.IsHexDigit(character))))) return false;
            if (CheckedContentKey is not null && (CheckedContentKey.Length != 64 || CheckedContentKey.Any(character => !Uri.IsHexDigit(character)) || Draft is null || CachedNotes.Length == 0)) return false;
            var sources = Choices.Select(choice => choice.Source).Concat(AnswerSources).Concat(Answer?.Answer.Citations.Select(c => c.Source) ?? []);
            if (sources.Any(source => source is null || source.Path is null || source.RelativePath is null || source.WorkspaceRoot is null || source.Title is null || source.Excerpt is null || source.ContentDigest is null || source.Tags is null
                || source.Tags.Any(tag => tag is null) || source.Id < 1 || source.Line < 1 || !Inside(source.Path) || Path.IsPathRooted(source.RelativePath)
                || !WorkspacePaths.Comparer.Equals(WorkspacePaths.Normalize(source.WorkspaceRoot), WorkspacePaths.Normalize(root))
                || !WorkspacePaths.Comparer.Equals(Path.GetFullPath(Path.Combine(root, source.RelativePath)), Path.GetFullPath(source.Path)))) return false;
            if (Choices.Select(c => c.Source.Id).Distinct().Count() != Choices.Length || AddedNotes.Any(path => !Inside(path))) return false;
            if (AnswerSources.Select(source => source.Id).Distinct().Count() != AnswerSources.Length) return false;
            if (Answer is not null && Answer.Answer.Citations.Any(citation => !AnswerSources.Any(source => source.Id == citation.Source.Id
                && WorkspacePaths.PathsEqual(source.Path, citation.Source.Path) && source.ContentDigest == citation.Source.ContentDigest))) return false;
            if (Stage == 1 && Choices.Length == 0 || Stage is 2 or 4 && Answer is null || Stage == 4 && Draft is null) return false;
            if (Answer is not null && (!string.Equals(Answer.Question.Trim(), Question.Trim(), StringComparison.Ordinal) || Answer.Answer.InsufficientEvidence)) return false;
            return HasPending;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or NullReferenceException or JsonException) { return false; }
    }

    internal bool WithinCheckpointBounds() => TryEstimateRetainedBytes(out _);

    internal bool TryEstimateRetainedBytes(out long bytes)
    {
        const int maxSources = KnowledgeLimits.MaximumListedNotes;
        const long maxCharacters = 1_500_000;
        bytes = 0;
        if (Choices is null || AnswerSources is null || AddedNotes is null || CachedNotes is null || SourceStates is null
            || Choices.Length > maxSources || AnswerSources.Length > maxSources || AddedNotes.Length > maxSources
            || CachedNotes.Length > maxSources || SourceStates.Count > maxSources
            || CachedCoverage is not null && (CachedCoverage.NotRead is null || CachedCoverage.NotRead.Count > maxSources)
            || ReportIssues is null || ReportIssues.Length > 256) return false;
        long characters = 0;
        long strings = 0;
        long valueBytes = 0;
        bool Add(string? value)
        {
            if (value is null) return false;
            characters += value.Length;
            strings++;
            return characters <= maxCharacters;
        }
        bool AddOptional(string? value) => value is null || Add(value);
        bool AddSource(KnowledgeSource? source)
        {
            if (source is null || !Add(source.WorkspaceRoot) || !Add(source.Path) || !Add(source.RelativePath)
                || !Add(source.Title) || !AddOptional(source.Heading) || !Add(source.Excerpt) || !Add(source.ContentDigest)
                || !AddOptional(source.DocumentedDate) || !AddOptional(source.WhyChosen)
                || source.Tags is null || source.Tags.Count > 64) return false;
            return source.Tags.All(Add);
        }
        bool AddReport(KnowledgeReportDraft? draft)
        {
            if (draft is null) return true;
            var report = draft.Report;
            if (report is null || draft.NumbersToCheck is null || draft.NumbersToCheck.Count > 256
                || report.Metrics is null || report.Reasons is null || report.OnTrack is null || report.NeedsAttention is null
                || report.Timeline is null || report.Options is null || report.Risks is null || report.Costs is null
                || report.Actions is null || report.Missing is null || report.Evidence is null || report.SummaryConditions is null
                || report.SummaryRisks is null || report.Findings is null
                || report.Metrics.Count > 256 || report.Reasons.Count > 256 || report.OnTrack.Count > 256 || report.NeedsAttention.Count > 256
                || report.Timeline.Count > 256 || report.Options.Count > 256 || report.Risks.Count > 256 || report.Costs.Count > 256
                || report.Actions.Count > 256 || report.Missing.Count > 256 || report.Evidence.Count > 256 || report.Findings.Count > 256
                || report.SummaryConditions.Count > 256 || report.SummaryRisks.Count > 256) return false;
            foreach (var finding in report.Findings)
            {
                if (finding?.EvidenceIds is null || finding.EvidenceIds.Count > 256) return false;
                valueBytes += finding.EvidenceIds.Count * 8L;
            }
            return Add(report.Title) && Add(report.Question) && Add(report.PreparedBy) && Add(report.Date) && Add(report.DecisionBy)
                && Add(report.Status) && Add(report.Headline) && Add(report.Recommendation) && Add(report.RecommendationWhy)
                && Add(report.Background) && Add(report.SummaryNextAction) && Add(report.FinalAssessment) && Add(report.Coverage)
                && report.Metrics.All(item => item is not null && Add(item.Label) && Add(item.Value) && Add(item.Note))
                && report.Reasons.All(Add) && report.OnTrack.All(Add) && report.NeedsAttention.All(Add)
                && report.Timeline.All(item => item is not null && Add(item.When) && Add(item.What))
                && report.Options.All(item => item is not null && Add(item.Name) && Add(item.Benefit) && Add(item.Risk) && Add(item.Cost) && Add(item.Timing) && Add(item.Customers))
                && report.Risks.All(item => item is not null && Add(item.Risk) && Add(item.Likelihood) && Add(item.Impact) && Add(item.Action) && Add(item.Owner) && Add(item.Due))
                && report.Costs.All(item => item is not null && Add(item.Item) && Add(item.Amount) && Add(item.Note))
                && report.Actions.All(item => item is not null && Add(item.Action) && Add(item.Owner) && Add(item.Due) && Add(item.Status))
                && report.Missing.All(item => item is not null && Add(item.Item) && Add(item.WhyItMatters) && Add(item.WhoCanConfirm))
                && report.Evidence.All(item => item is not null && Add(item.Fact) && Add(item.Note) && Add(item.Section) && Add(item.Quote) && Add(item.DocumentedDate) && Add(item.RelativePath) && Add(item.SourceDigest))
                && report.Findings.All(item => item is not null && Add(item.Title) && Add(item.Kind) && Add(item.Detail) && Add(item.Derivation) && Add(item.Limitations)
                    && item.Keywords is not null && item.Keywords.Count <= 64 && item.Keywords.All(Add)
                    && item.EvidenceIds is not null && item.EvidenceIds.Count <= 256)
                && report.SummaryConditions.All(Add) && report.SummaryRisks.All(Add) && draft.NumbersToCheck.All(Add);
        }

        var valid = Add(WorkspaceRoot) && Add(Question) && Add(Operation) && Add(ReportMaterial) && Add(ReportCoverage) && Add(Status) && Add(NotFoundReason)
            && Add(Output) && AddOptional(RetryStep) && AddOptional(CheckedContentKey) && AddOptional(ReportIssuesKey)
            && (CheckWitness is null || Add(CheckWitness.ReportKey) && Add(CheckWitness.SourceKey))
            && (CachedCoverage is null || CachedCoverage.NotRead is not null && CachedCoverage.NotRead.All(Add))
            && SourceStates.All(item => Add(item.Key) && item.Value is not null && Add(item.Value.PhysicalPath) && AddOptional(item.Value.PolicyRevision))
            && AddedNotes.All(Add) && ReportIssues.All(Add) && Choices.All(choice => choice is not null && AddSource(choice.Source))
            && AnswerSources.All(AddSource) && CachedNotes.All(note => note is not null && Add(note.Text) && AddSource(note.Source))
            && (Answer is null || Add(Answer.Question) && Answer.Answer is not null && Add(Answer.Answer.Answer) && Add(Answer.Answer.Interpretation)
                && Answer.Answer.Citations is not null && Answer.Answer.Citations.Count <= maxSources
                && Answer.Answer.Citations.All(citation => citation is not null && Add(citation.Reason) && AddSource(citation.Source)))
            && AddReport(Draft) && AddReport(RetainedDraft);
        if (valid) bytes = 8192 + characters * 2 + strings * 128 + valueBytes;
        return valid;
    }

    internal static string ReportKey(Tern.Export.DecisionReport report) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(report)));

    private static bool ValidDraft(KnowledgeReportDraft? draft)
    {
        if (draft is null) return true;
        if (draft.Report is null || draft.NumbersToCheck is null || draft.NumbersToCheck.Any(value => value is null)) return false;
        // Report fields and list items are non-null by contract. Only an optional source line may be null.
        static bool Valid(JsonElement element, string? property = null) => element.ValueKind switch
        {
            JsonValueKind.Null => property == "Line",
            JsonValueKind.Object => element.EnumerateObject().All(item => Valid(item.Value, item.Name)),
            JsonValueKind.Array => element.EnumerateArray().All(item => Valid(item)),
            _ => true,
        };
        return Valid(JsonSerializer.SerializeToElement(draft.Report));
    }
}

/// <summary>Private work stays in this shell's memory. Other checkpoints are atomic CurrentUser-protected files.</summary>
internal sealed class ExploreTaskStore(string directory, long residentByteLimit = ExploreTaskStore.DefaultResidentByteLimit) : IDisposable
{
    internal const long DefaultResidentByteLimit = 32 * 1024 * 1024;
    private static readonly ConditionalWeakTable<ShellViewModel, ExploreTaskStore> Stores = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, ExploreTaskCheckpoint> _memory = new(WorkspacePaths.Comparer);
    private readonly HashSet<string> _cleared = new(WorkspacePaths.Comparer);
    private readonly HashSet<string> _privateRoots = new(WorkspacePaths.Comparer);
    private readonly Dictionary<string, long> _privacyEpochs = new(WorkspacePaths.Comparer);
    private readonly Dictionary<string, long> _generations = new(WorkspacePaths.Comparer);
    private readonly Dictionary<string, long> _loadOnlyGenerations = new(WorkspacePaths.Comparer);
    private readonly Dictionary<string, int> _activeLoads = new(WorkspacePaths.Comparer);
    private readonly Dictionary<string, PendingWrite> _pendingWrites = new(WorkspacePaths.Comparer);
    private readonly HashSet<ExploreTaskCheckpoint> _synchronousWrites = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, Task<ExploreTaskCheckpoint?>> _privateTransitions = new(WorkspacePaths.Comparer);
    private readonly HashSet<Task<ExploreTaskCheckpoint?>> _privacyTasks = [];
    private readonly SemaphoreSlim _privateLoad = new(1, 1);
    private readonly Dictionary<string, string> _writeProblems = new(WorkspacePaths.Comparer);
    private readonly Dictionary<string, string> _unreadableCheckpoints = new(WorkspacePaths.Comparer);
    private readonly Dictionary<string, ExploreCheckpointStamp> _verifiedDisk = new(WorkspacePaths.Comparer);
    private readonly HashSet<string> _unsavedUpdates = new(WorkspacePaths.Comparer);
    private readonly long _residentByteLimit = residentByteLimit > 0
        ? residentByteLimit : throw new ArgumentOutOfRangeException(nameof(residentByteLimit));
    private Task _writeTail = Task.CompletedTask;
    private bool _writerRunning;
    private bool _ownerDisposed;
    private string? _lastRoot;
    private long _snapshotCount;
    private long _serializedBytes;
    private long _fileWriteCount;
    private long _changeVersion;
    private long _generationSequence;
    private PendingWrite? _activeWrite;
    private const int MaximumPendingWriteRoots = 8;
    internal Action<string>? CheckpointPhase { get; set; }
    internal Func<string, FileContentStamp?> ContentStamp { get; set; } = FileIdentity.TryGetContentStamp;
    internal Action<string>? BeforeCheckpointDigest { get; set; }
    internal long SnapshotCount => Interlocked.Read(ref _snapshotCount);
    internal long SerializedBytes => Interlocked.Read(ref _serializedBytes);
    internal long FileWriteCount => Interlocked.Read(ref _fileWriteCount);
    internal int QueuedWriteRootCount { get { lock (_gate) return _pendingWrites.Count; } }
    internal int ResidentTaskCount { get { lock (_gate) return _memory.Count; } }
    internal (int Cleared, int Generations) RootMetadataCounts
    {
        get { lock (_gate) return (_cleared.Count, _generations.Count); }
    }
    internal int VerifiedCheckpointCount { get { lock (_gate) return _verifiedDisk.Count; } }
    internal long ResidentEstimatedBytes { get { lock (_gate) return EstimateResidentLocked(); } }
    internal long ResidentByteLimit => _residentByteLimit;
    internal (long Version, int PrivateTasks) ExitSnapshot()
    {
        lock (_gate)
            return (_changeVersion, _memory.Count(item => _privateRoots.Contains(item.Key) && item.Value.HasPending));
    }

    private sealed record PendingWrite(string Root, ExploreTaskCheckpoint? Checkpoint, bool PrivateWorkspace, long Generation,
        ExploreTaskCheckpoint? PreviousCheckpoint, TaskCompletionSource<long?> Validated, TaskCompletionSource Completion);
    public static ExploreTaskStore For(ShellViewModel shell) => Stores.GetValue(shell, value =>
    {
        var store = new ExploreTaskStore(value.Paths.SettingsDirectory);
        store.ObserveWorkspacePrivacy(value);
        return store;
    });
    public string? Problem { get; private set; }
    public WorkspaceSession? ResumeWorkspace(IEnumerable<WorkspaceSession> workspaces)
    {
        var available = workspaces.ToArray();
        string? lastRoot;
        lock (_gate) lastRoot = _lastRoot;
        var recent = available.FirstOrDefault(root => lastRoot is not null && WorkspacePaths.PathsEqual(root.Root, lastRoot));
        if (recent is not null && Load(recent.Root, recent.IsPrivate)?.HasPending == true) return recent;
        return available.Where(root => Load(root.Root, root.IsPrivate)?.HasPending == true)
            .OrderByDescending(root => File.Exists(FileFor(root.Root)) ? File.GetLastWriteTimeUtc(FileFor(root.Root)) : DateTime.MinValue).FirstOrDefault();
    }
    internal string FileFor(string root)
    {
        var normalized = WorkspacePaths.Normalize(root);
        if (WorkspacePaths.IsCaseInsensitive) normalized = normalized.ToUpperInvariant();
        return Path.Combine(directory, "explore-pending", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))) + ".bin");
    }

    public ExploreTaskCheckpoint? Load(string root, bool privateWorkspace)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            privateWorkspace |= _privateRoots.Contains(root);
        }
        if (privateWorkspace) return LoadAsync(root, true).GetAwaiter().GetResult();
        ExploreTaskCheckpoint? current;
        long generation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            if (_cleared.Contains(root)) return null;
            _memory.TryGetValue(root, out current);
            generation = BeginLoadLocked(root);
        }
        try
        {
            if (current is not null)
            {
                CheckpointPhase?.Invoke("memory-before-publish");
                var valid = current.ValidFor(root);
                lock (_gate)
                {
                    ObjectDisposedException.ThrowIf(_ownerDisposed, this);
                    if (_generations.GetValueOrDefault(root) != generation || _cleared.Contains(root) || _privateRoots.Contains(root)) return null;
                    return valid && _memory.TryGetValue(root, out var latest) && ReferenceEquals(latest, current) ? current : null;
                }
            }
            try
            {
                var task = LoadFromDisk(root, () => !_ownerDisposed && _generations.GetValueOrDefault(root) == generation
                    && !_cleared.Contains(root) && !_privateRoots.Contains(root));
                lock (_gate)
                {
                    ObjectDisposedException.ThrowIf(_ownerDisposed, this);
                    if (_generations.GetValueOrDefault(root) != generation || _cleared.Contains(root) || _privateRoots.Contains(root)) return null;
                    return _memory.TryGetValue(root, out current) ? current : task;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or CryptographicException)
            {
                lock (_gate)
                    if (!_ownerDisposed && _generations.GetValueOrDefault(root) == generation && !_cleared.Contains(root) && !_memory.ContainsKey(root))
                        RecordUnreadableLocked(root, ex);
                return null;
            }
        }
        finally { EndLoad(root); }
    }

    public async Task<ExploreTaskCheckpoint?> LoadAsync(string root, bool privateWorkspace, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        long generation;
        Task pending;
        ExploreTaskCheckpoint? current;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            privateWorkspace |= _privateRoots.Contains(root);
            generation = BeginLoadLocked(root);
            pending = _writeTail;
            _memory.TryGetValue(root, out current);
        }
        try
        {
            if (privateWorkspace)
                return await BeginPrivateTransition(root).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (current is not null)
                return await ValidateCurrentAsync(root, generation, cancellationToken).ConfigureAwait(false);

            try { await pending.WaitAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                Problem = "Tern could not finish an earlier Explore task update. " + ex.Message;
                return await ValidateCurrentAsync(root, generation, cancellationToken).ConfigureAwait(false);
            }

            ExploreTaskCheckpoint? loaded;
            try
            {
                loaded = await Task.Run(() =>
                {
                    var checkpoint = LoadFromDisk(root, () => !_ownerDisposed && _generations.GetValueOrDefault(root) == generation
                        && !_cleared.Contains(root) && !_privateRoots.Contains(root));
                    CheckpointPhase?.Invoke("loaded");
                    return checkpoint;
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or CryptographicException)
            {
                lock (_gate)
                    if (!_ownerDisposed && _generations.GetValueOrDefault(root) == generation && !_cleared.Contains(root) && !_memory.ContainsKey(root))
                        RecordUnreadableLocked(root, ex);
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var validateCurrent = false;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_ownerDisposed, this);
                if (_generations.GetValueOrDefault(root) != generation || _cleared.Contains(root)) return null;
                validateCurrent = _memory.ContainsKey(root);
            }
            return validateCurrent ? await ValidateCurrentAsync(root, generation, cancellationToken).ConfigureAwait(false) : loaded;
        }
        finally { EndLoad(root); }
    }

    private Task<ExploreTaskCheckpoint?> BeginPrivateTransition(string root)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            if (_privateRoots.Contains(root) && _privateTransitions.TryGetValue(root, out var existing)) return existing;
            if (_privateRoots.Add(root))
            {
                _privacyEpochs[root] = _privacyEpochs.GetValueOrDefault(root) + 1;
                NextGeneration(root);
            }
            var epoch = _privacyEpochs.GetValueOrDefault(root);
            var transition = PreserveAndPurgePrivateAsync(root, epoch);
            _privateTransitions[root] = transition;
            _privacyTasks.Add(transition);
            _ = transition.ContinueWith(completed =>
            {
                lock (_gate)
                {
                    if (completed.IsFaulted && IsCurrentPrivacy(root, epoch))
                    {
                        Problem = "Private Explore task cleanup failed. The earlier saved copy was kept. " + completed.Exception!.GetBaseException().Message;
                        _writeProblems[root] = Problem;
                    }
                    if (_privateTransitions.TryGetValue(root, out var running) && ReferenceEquals(running, completed))
                        _privateTransitions.Remove(root);
                    _privacyTasks.Remove(completed);
                    if (_ownerDisposed && _privacyTasks.Count == 0) _privateLoad.Dispose();
                }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return transition;
        }
    }

    private bool IsCurrentPrivacy(string root, long epoch) =>
        !_ownerDisposed && _privateRoots.Contains(root) && _privacyEpochs.GetValueOrDefault(root) == epoch;

    private async Task<ExploreTaskCheckpoint?> PreserveAndPurgePrivateAsync(string root, long epoch)
    {
        long generation;
        bool shouldLoad;
        ExploreTaskCheckpoint? diskFallback = null;
        lock (_gate)
        {
            if (!IsCurrentPrivacy(root, epoch)) return null;
            generation = NextGeneration(root);
            shouldLoad = !_memory.ContainsKey(root) && !_cleared.Contains(root);
        }
        if (shouldLoad)
        {
            await _privateLoad.WaitAsync().ConfigureAwait(false);
            try
            {
                lock (_gate) if (!IsCurrentPrivacy(root, epoch)) return null;
                diskFallback = await Task.Run(() =>
                {
                    var checkpoint = LoadFromDisk(root, () => IsCurrentPrivacy(root, epoch)
                        && _generations.GetValueOrDefault(root) == generation && !_cleared.Contains(root));
                    CheckpointPhase?.Invoke("private-loaded");
                    return checkpoint;
                }).ConfigureAwait(false);
                lock (_gate)
                    if (IsCurrentPrivacy(root, epoch) && _generations.GetValueOrDefault(root) == generation && !_cleared.Contains(root)
                        && diskFallback is not null && !_memory.ContainsKey(root))
                    {
                        if (EstimateResidentLocked(root, diskFallback, replacePending: false) > _residentByteLimit)
                        {
                            Problem = "The private Explore task cannot fit in memory. Its older protected copy was kept, so private cleanup is incomplete. Finish or discard another in-memory task and retry.";
                            _writeProblems[root] = Problem;
                            return null;
                        }
                        _memory[root] = diskFallback;
                        if (_unreadableCheckpoints.Remove(root) && !_unsavedUpdates.Contains(root))
                            _writeProblems.Remove(root);
                    }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or CryptographicException)
            {
                lock (_gate)
                {
                    if (!IsCurrentPrivacy(root, epoch)) return null;
                    RecordUnreadableLocked(root, ex);
                    if (!_memory.ContainsKey(root) && !_cleared.Contains(root))
                    {
                        Problem = "The older Explore task could not be reopened. Its saved copy was kept, so private cleanup is incomplete. " + ex.Message;
                        _writeProblems[root] = Problem;
                        return null;
                    }
                }
            }
            finally { _privateLoad.Release(); }
        }

        Task pending;
        lock (_gate)
        {
            if (!IsCurrentPrivacy(root, epoch)) return null;
            if (diskFallback is not null && (!_memory.TryGetValue(root, out var current) || !ReferenceEquals(current, diskFallback))
                && EstimateResidentLocked() + (diskFallback.TryEstimateRetainedBytes(out var fallbackBytes) ? fallbackBytes : _residentByteLimit + 1) > _residentByteLimit)
            {
                Problem = "The private Explore task cannot fit in memory. Its older protected copy was kept, so private cleanup is incomplete. Finish or discard another in-memory task and retry.";
                _writeProblems[root] = Problem;
                return null;
            }
            generation = NextGeneration(root);
            pending = QueueWriteLocked(new PendingWrite(root, null, true, generation, diskFallback,
                new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously),
                new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))).Completion;
        }
        try { await pending.ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            lock (_gate)
            {
                if (IsCurrentPrivacy(root, epoch) && _generations.GetValueOrDefault(root) == generation)
                {
                    Problem = _unsavedUpdates.Contains(root) && _writeProblems.TryGetValue(root, out var unsavedProblem)
                        ? unsavedProblem
                        : "Private mode is on, but an older saved Explore task could not be removed. Your unfinished task stays in memory. Check access to Tern's settings folder.";
                    _writeProblems[root] = Problem;
                }
            }
        }
        return await ValidateCurrentAsync(root, generation, CancellationToken.None).ConfigureAwait(false);
    }

    public async Task<WorkspaceSession?> ResumeWorkspaceAsync(IEnumerable<WorkspaceSession> workspaces, CancellationToken cancellationToken = default)
    {
        var available = workspaces.ToArray();
        string? lastRoot;
        lock (_gate) lastRoot = _lastRoot;
        var recent = available.FirstOrDefault(root => lastRoot is not null && WorkspacePaths.PathsEqual(root.Root, lastRoot));
        if (recent is not null && (await LoadAsync(recent.Root, recent.IsPrivate, cancellationToken).ConfigureAwait(false))?.HasPending == true)
            return recent;

        var candidates = await Task.Run(() => available
            .Where(root => !ReferenceEquals(root, recent))
            .OrderByDescending(root =>
            {
                try { return File.Exists(FileFor(root.Root)) ? File.GetLastWriteTimeUtc(FileFor(root.Root)) : DateTime.MinValue; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return DateTime.MinValue; }
            }).ToArray(), cancellationToken).ConfigureAwait(false);
        foreach (var root in candidates)
            if ((await LoadAsync(root.Root, root.IsPrivate, cancellationToken).ConfigureAwait(false))?.HasPending == true) return root;
        return null;
    }

    private async Task<ExploreTaskCheckpoint?> ValidateCurrentAsync(string root, long generation, CancellationToken cancellationToken)
    {
        ExploreTaskCheckpoint? current;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            if (_generations.GetValueOrDefault(root) != generation || _cleared.Contains(root)) return null;
            _memory.TryGetValue(root, out current);
        }
        if (current is null) return null;
        var valid = await Task.Run(() => current.ValidFor(root), cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            if (_generations.GetValueOrDefault(root) != generation || _cleared.Contains(root)) return null;
            return valid && _memory.TryGetValue(root, out var latest) && ReferenceEquals(latest, current) ? current : null;
        }
    }

    private ExploreTaskCheckpoint? LoadFromDisk(string root, Func<bool>? mayPublishStamp = null)
    {
        var file = FileFor(root);
        EnsureStoragePath(file);
        if (!File.Exists(file)) return null;
        var before = CaptureCheckpointStamp(file);
        if (new FileInfo(file).Length > 16 * 1024 * 1024) throw new InvalidDataException("The saved Explore task is too large to reopen safely.");
        var bytes = File.ReadAllBytes(file);
        if (!bytes.AsSpan().StartsWith("TERNDP01"u8)) throw new InvalidDataException("The saved Explore task is not protected.");
        var task = JsonSerializer.Deserialize<ExploreTaskCheckpoint>(UserDataProtection.Unprotect(bytes));
        if (task is null || !task.ValidFor(root)) throw new InvalidDataException("The saved Explore task could not be checked against this folder.");
        var after = CaptureCheckpointStamp(file, before?.Digest is not null);
        if (before is null || before != after) throw new InvalidDataException("The saved Explore task changed while Tern was opening it.");
        CheckpointPhase?.Invoke("read-before-publish");
        lock (_gate)
        {
            if (mayPublishStamp?.Invoke() == false) return task;
            if (after is not null) _verifiedDisk[root] = after;
            else _verifiedDisk.Remove(root);
        }
        return task;
    }

    public void Save(ExploreTaskCheckpoint task, bool privateWorkspace)
    {
        if (!task.HasPending) { Remove(task.WorkspaceRoot); return; }
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            if (privateWorkspace) MarkPrivateRootLocked(task.WorkspaceRoot);
            privateWorkspace |= _privateRoots.Contains(task.WorkspaceRoot);
        }
        if (!task.WithinCheckpointBounds() || !task.ValidFor(task.WorkspaceRoot))
        { Problem = "Tern could not save this Explore task safely. Your last saved task is kept; keep this window open to retain your current wording."; return; }
        long generation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            if (EstimateResidentLocked(task.WorkspaceRoot, task, replacePending: false) > _residentByteLimit)
            {
                RecordResidencyProblemLocked(task.WorkspaceRoot);
                return;
            }
            task = Freeze(task);
            Interlocked.Increment(ref _snapshotCount);
            _memory[task.WorkspaceRoot] = task;
            _synchronousWrites.Add(task);
            _lastRoot = task.WorkspaceRoot;
            _cleared.Remove(task.WorkspaceRoot);
            generation = NextGeneration(task.WorkspaceRoot);
        }
        try
        {
            var saved = Persist(task, privateWorkspace, () =>
            {
                lock (_gate) return _generations.GetValueOrDefault(task.WorkspaceRoot) == generation;
            });
            lock (_gate)
            {
                if (_generations.GetValueOrDefault(task.WorkspaceRoot) == generation)
                {
                    if (saved)
                    {
                        _writeProblems.Remove(task.WorkspaceRoot);
                        _unsavedUpdates.Remove(task.WorkspaceRoot);
                    }
                    else
                    {
                        _writeProblems[task.WorkspaceRoot] = Problem ?? "The Explore task is not safely saved.";
                        _unsavedUpdates.Add(task.WorkspaceRoot);
                    }
                }
                EvictPublished(task.WorkspaceRoot, task, generation, privateWorkspace, saved);
            }
        }
        finally { lock (_gate) _synchronousWrites.Remove(task); }
    }

    public Task SaveAsync(ExploreTaskCheckpoint task, bool privateWorkspace) => SaveTracked(task, privateWorkspace).Completion;

    internal ExploreCheckpointWrite SaveTracked(ExploreTaskCheckpoint task, bool privateWorkspace)
    {
        if (!task.HasPending) return new(Task.FromResult<long?>(null), RemoveAsync(task.WorkspaceRoot));
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            if (privateWorkspace) MarkPrivateRootLocked(task.WorkspaceRoot);
        }
        if (!task.WithinCheckpointBounds())
        {
            Problem = "This Explore task is larger than Tern can safely checkpoint. Your current wording remains in the open window.";
            lock (_gate)
            {
                _changeVersion++;
                _writeProblems[task.WorkspaceRoot] = Problem;
                _unsavedUpdates.Add(task.WorkspaceRoot);
            }
            return new(Task.FromResult<long?>(null), Task.FromException(new IOException(Problem)));
        }
        var root = task.WorkspaceRoot;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            if (!_pendingWrites.ContainsKey(root) && _pendingWrites.Count >= MaximumPendingWriteRoots)
                return RejectWriteLocked(root);
            if (EstimateResidentLocked(root, task, replacePending: true) > _residentByteLimit)
                return RejectResidencyLocked(root);
            privateWorkspace |= _privateRoots.Contains(root);
            task = Freeze(task);
            Interlocked.Increment(ref _snapshotCount);
            _memory.TryGetValue(root, out var previous);
            _memory[root] = task;
            _lastRoot = root;
            _cleared.Remove(root);
            var generation = NextGeneration(root);
            return QueueWriteLocked(new PendingWrite(root, task, privateWorkspace, generation, previous,
                new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously),
                new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)));
        }
    }

    internal ExploreCheckpointWrite? RetryRetained(string root, bool privateWorkspace)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            if (privateWorkspace || _privateRoots.Contains(root) || !_unsavedUpdates.Contains(root)
                || !_memory.TryGetValue(root, out var task) || _pendingWrites.ContainsKey(root)
                || _activeWrite is { } active && WorkspacePaths.Comparer.Equals(active.Root, root)) return null;
            if (_pendingWrites.Count >= MaximumPendingWriteRoots) return RejectWriteLocked(root);
            var generation = NextGeneration(root);
            return QueueWriteLocked(new PendingWrite(root, task, false, generation, task,
                new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously),
                new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)));
        }
    }

    internal IReadOnlyList<ExploreRetainedTask> OtherRetainedTasks(string currentRoot)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            return _memory.Where(item => !WorkspacePaths.Comparer.Equals(item.Key, currentRoot)
                    && item.Value.HasPending && !RetainedTaskBusyLocked(item.Key))
                .Select(item => new ExploreRetainedTask(item.Key, item.Value.TaskId, _generations.GetValueOrDefault(item.Key),
                    _privateRoots.Contains(item.Key), !_privateRoots.Contains(item.Key) && _unsavedUpdates.Contains(item.Key),
                    item.Value.Question))
                .OrderBy(item => item.Root, WorkspacePaths.Comparer).ToArray();
        }
    }

    internal ExploreCheckpointWrite RetryRetained(ExploreRetainedTask task)
    {
        lock (_gate)
        {
            EnsureRetainedTaskCurrentLocked(task);
            if (!task.CanRetry || _privateRoots.Contains(task.Root) || !_unsavedUpdates.Contains(task.Root))
                throw new InvalidOperationException("This task cannot be saved from memory. Review it again.");
            return RetryRetained(task.Root, false)
                ?? throw new InvalidOperationException("The task changed or is already being saved. Review it again.");
        }
    }

    internal Task DiscardRetainedAsync(ExploreRetainedTask task)
    {
        lock (_gate)
        {
            EnsureRetainedTaskCurrentLocked(task);
            if (_pendingWrites.Count >= MaximumPendingWriteRoots)
                throw new InvalidOperationException("Other Explore updates are still waiting for storage. Wait and try again.");
            _memory.Remove(task.Root);
            _cleared.Add(task.Root);
            _unsavedUpdates.Remove(task.Root);
            var generation = NextGeneration(task.Root);
            return QueueWriteLocked(new PendingWrite(task.Root, null, false, generation, null,
                new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously),
                new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))).Completion;
        }
    }

    private bool RetainedTaskBusyLocked(string root) =>
        _pendingWrites.ContainsKey(root) || _activeWrite is { } active && WorkspacePaths.Comparer.Equals(active.Root, root)
        || _privateTransitions.ContainsKey(root)
        || _synchronousWrites.Any(writing => WorkspacePaths.Comparer.Equals(writing.WorkspaceRoot, root));

    private void EnsureRetainedTaskCurrentLocked(ExploreRetainedTask task)
    {
        ObjectDisposedException.ThrowIf(_ownerDisposed, this);
        if (!_memory.TryGetValue(task.Root, out var current) || current.TaskId != task.TaskId
            || _generations.GetValueOrDefault(task.Root) != task.Generation
            || _privateRoots.Contains(task.Root) != task.IsPrivate || RetainedTaskBusyLocked(task.Root))
            throw new InvalidOperationException("This task changed or is being saved. No task was discarded; review the list again.");
    }

    internal bool IsCurrent(string root, long generation)
    {
        lock (_gate) return _generations.GetValueOrDefault(root) == generation && !_cleared.Contains(root);
    }

    internal bool IsPublishedAndReleased(string root, long generation)
    {
        lock (_gate)
            return !_ownerDisposed && _generations.GetValueOrDefault(root) == generation && !_cleared.Contains(root)
                && !_privateRoots.Contains(root) && !_memory.ContainsKey(root) && !_writeProblems.ContainsKey(root)
                && !_unsavedUpdates.Contains(root);
    }

    internal string? ProblemFor(string root)
    {
        lock (_gate) return _writeProblems.GetValueOrDefault(root) ?? _unreadableCheckpoints.GetValueOrDefault(root) ?? Problem;
    }

    internal bool HasUnreadableCheckpoint(string root)
    {
        lock (_gate) return _unreadableCheckpoints.ContainsKey(root);
    }

    internal bool IsPrivateRoot(string root, bool privateWorkspace)
    {
        lock (_gate) return privateWorkspace || _privateRoots.Contains(root);
    }

    internal Task<ExploreCheckpointStamp?> UnreadableStampAsync(string root) => Task.Run(() =>
    {
        var file = FileFor(root);
        EnsureStoragePath(file);
        return CaptureCheckpointStamp(file);
    });

    internal Task<ExploreRecoveredCheckpoint> InspectUnreadableAsync(string root) => Task.Run(() =>
    {
        var file = FileFor(root);
        EnsureStoragePath(file);
        var exists = File.Exists(file);
        var before = CaptureCheckpointStamp(file);
        if (exists && before is null) throw new IOException("Tern cannot safely identify the older saved copy. Restore access and try again.");
        var checkpoint = LoadFromDisk(root);
        var after = CaptureCheckpointStamp(file, before?.Digest is not null);
        if (exists != File.Exists(file) || before != after)
            throw new IOException("The older saved task changed while Tern was opening it. No copy was changed.");
        return new ExploreRecoveredCheckpoint(checkpoint, after);
    });

    internal Task AcceptRecoveredAsync(string root, bool privateWorkspace, ExploreCheckpointStamp? expected) => Task.Run(() =>
    {
        var file = FileFor(root);
        EnsureStoragePath(file);
        var observed = expected is null ? null : CaptureCheckpointStamp(file, expected.Digest is not null);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            if (!_unreadableCheckpoints.ContainsKey(root))
                throw new IOException("The saved task changed while deciding. Review it and try again.");
            if (privateWorkspace != _privateRoots.Contains(root))
                throw new IOException("Workspace privacy changed while deciding. No copy was changed; review it and try again.");
            if (expected is null ? File.Exists(file) : expected != observed)
                throw new IOException("The saved task changed while deciding. No copy was changed; review it and try again.");
            NextGeneration(root);
            _unreadableCheckpoints.Remove(root);
            if (expected is null) _verifiedDisk.Remove(root);
            else _verifiedDisk[root] = expected;
            if (!_unsavedUpdates.Contains(root)) _writeProblems.Remove(root);
            Problem = _writeProblems.Values.FirstOrDefault();
        }
    });

    internal Task<string?> ResolveUnreadableAsync(string root, bool privateWorkspace, ExploreCheckpointStamp? expected) => Task.Run(() =>
    {
        var file = FileFor(root);
        EnsureStoragePath(file);
        var observed = expected is null ? null : CaptureCheckpointStamp(file, expected.Digest is not null);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            if (!_unreadableCheckpoints.ContainsKey(root)) return null;
            if (privateWorkspace != _privateRoots.Contains(root))
                throw new IOException("Workspace privacy changed while deciding. No copy was changed; review it and try again.");
            var backup = default(string);
            if (File.Exists(file))
            {
                if (expected is null || expected != observed)
                    throw new IOException("The older saved task changed or could not be identified. No copy was changed; review it and try again.");
                if (privateWorkspace) File.Delete(file);
                else
                {
                    backup = file + ".unreadable-" + Guid.NewGuid().ToString("N") + ".bin";
                    EnsureStoragePath(backup);
                    File.Move(file, backup);
                }
            }
            NextGeneration(root);
            _unreadableCheckpoints.Remove(root);
            _verifiedDisk.Remove(root);
            if (!_unsavedUpdates.Contains(root)) _writeProblems.Remove(root);
            Problem = _writeProblems.Values.FirstOrDefault();
            return backup;
        }
    });

    private void RecordUnreadableLocked(string root, Exception error)
    {
        var message = "The older saved Explore task could not be opened safely or changed outside Tern. Its existing copy was kept. Resolve the saved task before replacing it. " + error.Message;
        _unreadableCheckpoints[root] = message;
        _verifiedDisk.Remove(root);
        Problem = message;
    }

    private bool CanChangeDisk(string root, Func<bool>? isCurrent)
    {
        bool Current() => isCurrent?.Invoke() != false;
        try
        {
            var file = FileFor(root);
            EnsureStoragePath(file);
            ExploreCheckpointStamp? expected;
            lock (_gate)
            {
                if (!Current()) return true;
                if (_unreadableCheckpoints.TryGetValue(root, out var warning))
                {
                    Problem = warning;
                    return false;
                }
                _verifiedDisk.TryGetValue(root, out expected);
            }
            if (!File.Exists(file))
            {
                lock (_gate) _verifiedDisk.Remove(root);
                return true;
            }
            var before = CaptureCheckpointStamp(file, expected?.Digest is not null);
            lock (_gate)
            {
                if (_verifiedDisk.TryGetValue(root, out var verified))
                {
                    if (before == verified) return true;
                    if (before is not null)
                    {
                        RecordUnreadableLocked(root, new IOException("The saved copy changed since it was last checked."));
                        return false;
                    }
                }
            }
            var existing = LoadFromDisk(root, Current);
            var after = CaptureCheckpointStamp(file, before?.Digest is not null);
            if (existing is null && File.Exists(file) || before != after)
                throw new InvalidDataException("The saved Explore task changed while Tern was checking it.");
            lock (_gate)
            {
                if (!Current()) return true;
                if (after is not null) _verifiedDisk[root] = after;
                else _verifiedDisk.Remove(root);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException or CryptographicException)
        {
            lock (_gate)
            {
                if (!Current()) return true;
                if (ex is InvalidDataException or JsonException or CryptographicException)
                    RecordUnreadableLocked(root, ex);
                else Problem = "Tern could not check the older saved Explore task. It was kept; restore access and retry. " + ex.Message;
            }
            return false;
        }
    }

    // This conservative estimate counts each unique retained snapshot, including
    // queued/active writes and validation fallbacks. Shared strings may be
    // counted more than once; the active UI and temporary codec buffers are separate.
    private long EstimateResidentLocked(string? replacingRoot = null, ExploreTaskCheckpoint? proposed = null, bool replacePending = false)
    {
        var seen = new HashSet<ExploreTaskCheckpoint>(ReferenceEqualityComparer.Instance);
        long total = 0;
        void Add(ExploreTaskCheckpoint? checkpoint)
        {
            if (checkpoint is null || !seen.Add(checkpoint)) return;
            total += checkpoint.TryEstimateRetainedBytes(out var size) ? size : _residentByteLimit + 1;
        }
        foreach (var item in _memory)
            if (replacingRoot is null || !WorkspacePaths.Comparer.Equals(item.Key, replacingRoot)) Add(item.Value);
        foreach (var item in _pendingWrites)
            if (!replacePending || replacingRoot is null || !WorkspacePaths.Comparer.Equals(item.Key, replacingRoot))
            {
                Add(item.Value.Checkpoint);
                Add(item.Value.PreviousCheckpoint);
            }
        if (_activeWrite is { } active) { Add(active.Checkpoint); Add(active.PreviousCheckpoint); }
        foreach (var writing in _synchronousWrites) Add(writing);
        if (proposed is not null && replacingRoot is not null)
        {
            _memory.TryGetValue(replacingRoot, out var previous);
            if (replacePending && _pendingWrites.TryGetValue(replacingRoot, out var queued))
                previous = queued.Checkpoint is not null || queued.PrivateWorkspace ? queued.PreviousCheckpoint : null;
            Add(previous);
            // Admission creates a new frozen snapshot even if the caller passed
            // an object already retained by the store.
            total += proposed.TryEstimateRetainedBytes(out var size) ? size : _residentByteLimit + 1;
        }
        return total;
    }

    public Task RemoveAsync(string root)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            _memory.Remove(root);
            _cleared.Add(root);
            _unsavedUpdates.Remove(root);
            var generation = NextGeneration(root);
            return QueueWriteLocked(new PendingWrite(root, null, false, generation, null,
                new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously),
                new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))).Completion;
        }
    }

    public async Task<bool> FlushPendingAsync()
    {
        while (true)
        {
            Task pending;
            Task[] privacy;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_ownerDisposed, this);
                pending = _writeTail; privacy = [.. _privacyTasks];
            }
            try { await Task.WhenAll(privacy.Append(pending)).ConfigureAwait(false); }
            catch (Exception ex)
            {
                Problem = "Tern could not finish saving the Explore task. It remains in memory while this Tern session is open. " + ex.Message;
                return false;
            }
            lock (_gate)
                if (ReferenceEquals(pending, _writeTail) && _privacyTasks.Count == 0)
                {
                    if (_writeProblems.Count > 0) Problem = _writeProblems.Values.First();
                    return _writeProblems.Count == 0;
                }
        }
    }

    private ExploreCheckpointWrite QueueWriteLocked(PendingWrite pending)
    {
        if (_pendingWrites.TryGetValue(pending.Root, out var previous))
        {
            if (pending.Checkpoint is null && pending.PrivateWorkspace && previous.Checkpoint is not null)
            {
                pending = previous with
                {
                    PrivateWorkspace = true,
                    Generation = pending.Generation,
                    PreviousCheckpoint = previous.PreviousCheckpoint ?? pending.PreviousCheckpoint,
                };
            }
            else
            {
                pending = pending with
                {
                    PreviousCheckpoint = pending.Checkpoint is not null
                        ? previous.Checkpoint is not null || previous.PrivateWorkspace ? previous.PreviousCheckpoint : null
                        : pending.PreviousCheckpoint,
                    Validated = previous.Validated,
                    Completion = previous.Completion,
                };
            }
        }
        else if (_pendingWrites.Count >= MaximumPendingWriteRoots)
            return RejectWriteLocked(pending.Root);

        _pendingWrites[pending.Root] = pending;
        if (!_writerRunning)
        {
            _writerRunning = true;
            _writeTail = ProcessPendingWritesAsync();
        }
        return new(pending.Validated.Task, pending.Completion.Task);
    }

    private ExploreCheckpointWrite RejectWriteLocked(string root)
    {
        const string message = "Tern has too many Explore task updates waiting for storage. Your current task remains in the open window; wait and try again.";
        _changeVersion++;
        Problem = message;
        _writeProblems[root] = message;
        _unsavedUpdates.Add(root);
        return new(Task.FromResult<long?>(null), Task.FromException(new IOException(message)));
    }

    private ExploreCheckpointWrite RejectResidencyLocked(string root)
    {
        var message = RecordResidencyProblemLocked(root);
        return new(Task.FromResult<long?>(null), Task.FromException(new IOException(message)));
    }

    private string RecordResidencyProblemLocked(string root)
    {
        const string message = "Explore's in-memory task limit is full. Your current wording remains in the open window. Finish or discard an earlier in-memory task, or retry after a save completes.";
        _changeVersion++;
        Problem = message;
        _writeProblems[root] = message;
        _unsavedUpdates.Add(root);
        return message;
    }

    private async Task ProcessPendingWritesAsync()
    {
        while (true)
        {
            PendingWrite pending;
            lock (_gate)
            {
                if (_pendingWrites.Count == 0)
                {
                    _writerRunning = false;
                    return;
                }
                var next = _pendingWrites.First();
                _pendingWrites.Remove(next.Key);
                pending = next.Value;
                _activeWrite = pending;
            }

            Exception? failure = null;
            try { await Task.Run(() => ProcessWrite(pending)).ConfigureAwait(false); }
            catch (Exception ex)
            {
                failure = ex;
                var message = "Tern could not finish saving the Explore task. It remains in memory while this Tern session is open. " + ex.Message;
                lock (_gate)
                {
                    if (_generations.GetValueOrDefault(pending.Root) == pending.Generation)
                    {
                        Problem = _writeProblems.GetValueOrDefault(pending.Root) ?? message;
                        _writeProblems[pending.Root] = Problem;
                        if (pending.Checkpoint is not null) _unsavedUpdates.Add(pending.Root);
                    }
                }
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_activeWrite, pending)) _activeWrite = null;
                    if (failure is null && pending.Checkpoint is null && !pending.PrivateWorkspace)
                        RetireClearedRootLocked(pending.Root, pending.Generation);
                }
            }
            pending.Validated.TrySetResult(null);
            if (failure is null) pending.Completion.TrySetResult();
            else pending.Completion.TrySetException(failure);
        }
    }

    private void ProcessWrite(PendingWrite pending)
    {
        bool Current()
        {
            lock (_gate) return !_ownerDisposed && _generations.GetValueOrDefault(pending.Root) == pending.Generation;
        }
        if (!Current()) return;
        if (pending.Checkpoint is not { } task)
        {
            ExploreTaskCheckpoint? current;
            lock (_gate) _memory.TryGetValue(pending.Root, out current);
            if (pending.PrivateWorkspace && current is not null && !current.ValidFor(pending.Root))
            {
                const string warning = "The current Explore task could not be checked safely. Its older protected copy was kept, so private cleanup is incomplete.";
                lock (_gate)
                {
                    if (Current() && _memory.TryGetValue(pending.Root, out var latest) && ReferenceEquals(latest, current))
                    {
                        if (pending.PreviousCheckpoint is not null) _memory[pending.Root] = pending.PreviousCheckpoint;
                        Problem = warning;
                        _writeProblems[pending.Root] = warning;
                    }
                }
                throw new IOException(warning);
            }
            string? previousProblem;
            lock (_gate)
            {
                if (!Current()) return;
                var restoreFallback = pending.PrivateWorkspace && pending.PreviousCheckpoint is not null
                    && !_cleared.Contains(pending.Root) && !_memory.ContainsKey(pending.Root);
                previousProblem = restoreFallback || pending.PrivateWorkspace && _unsavedUpdates.Contains(pending.Root)
                    ? _writeProblems.GetValueOrDefault(pending.Root) : null;
                if (restoreFallback) _memory[pending.Root] = pending.PreviousCheckpoint!;
            }
            if (!RemoveDisk(pending.Root, Current)) throw new IOException(Problem ?? "Tern could not remove the saved Explore task.");
            lock (_gate)
                if (Current())
                {
                    if (previousProblem is null) _writeProblems.Remove(pending.Root);
                    else Problem = previousProblem;
                }
            return;
        }
        if (!task.ValidFor(task.WorkspaceRoot))
        {
            const string message = "Tern could not save this Explore task safely. Your last saved task is kept; keep this window open to retain your current wording.";
            lock (_gate)
            {
                if (!Current()) return;
                if (pending.PreviousCheckpoint is null) _memory.Remove(pending.Root);
                else _memory[pending.Root] = pending.PreviousCheckpoint;
                Problem = message;
                _writeProblems[pending.Root] = message;
                _unsavedUpdates.Add(pending.Root);
            }
            throw new InvalidDataException(message);
        }
        lock (_gate)
        {
            if (!Current()) return;
            pending.Validated.TrySetResult(pending.Generation);
        }
        var saved = Persist(task, pending.PrivateWorkspace, Current);
        lock (_gate)
        {
            if (_generations.GetValueOrDefault(pending.Root) != pending.Generation) return;
            if (saved)
            {
                _writeProblems.Remove(pending.Root);
                _unsavedUpdates.Remove(pending.Root);
                EvictPublished(pending.Root, task, pending.Generation, pending.PrivateWorkspace, saved: true);
            }
            else
            {
                _writeProblems[pending.Root] = Problem ?? "The Explore task is not safely saved.";
                _unsavedUpdates.Add(pending.Root);
            }
        }
        if (!saved) throw new IOException(Problem ?? "The Explore task is not safely saved.");
    }

    // Caller holds _gate. Only the exact generation confirmed on disk can be evicted.
    private void EvictPublished(string root, ExploreTaskCheckpoint task, long generation, bool privateWorkspace, bool saved)
    {
        if (saved && !privateWorkspace && !_privateRoots.Contains(root)
            && _generations.GetValueOrDefault(root) == generation
            && _memory.TryGetValue(root, out var current) && ReferenceEquals(current, task))
            _memory.Remove(root);
    }

    private long NextGeneration(string root)
    {
        _changeVersion++;
        _loadOnlyGenerations.Remove(root);
        var generation = checked(++_generationSequence);
        _generations[root] = generation;
        return generation;
    }

    private long BeginLoadLocked(string root)
    {
        if (!_generations.TryGetValue(root, out var generation))
        {
            generation = checked(++_generationSequence);
            _generations[root] = generation;
            _loadOnlyGenerations[root] = generation;
        }
        _activeLoads[root] = _activeLoads.GetValueOrDefault(root) + 1;
        return generation;
    }

    private void EndLoad(string root)
    {
        lock (_gate)
        {
            if (!_activeLoads.TryGetValue(root, out var count)) return;
            if (count > 1)
            {
                _activeLoads[root] = count - 1;
                return;
            }
            _activeLoads.Remove(root);
            if (_loadOnlyGenerations.Remove(root, out var generation) && _generations.GetValueOrDefault(root) == generation)
                _generations.Remove(root);
        }
    }

    private void RetireClearedRootLocked(string root, long generation)
    {
        if (_ownerDisposed || _generations.GetValueOrDefault(root) != generation || !_cleared.Contains(root)
            || _privateRoots.Contains(root) || _memory.ContainsKey(root) || _pendingWrites.ContainsKey(root)
            || _activeWrite is { } active && WorkspacePaths.Comparer.Equals(active.Root, root)
            || _synchronousWrites.Any(writing => WorkspacePaths.Comparer.Equals(writing.WorkspaceRoot, root))
            || _privateTransitions.ContainsKey(root) || _writeProblems.ContainsKey(root)
            || _unreadableCheckpoints.ContainsKey(root) || _verifiedDisk.ContainsKey(root) || _unsavedUpdates.Contains(root))
            return;

        _cleared.Remove(root);
        _generations.Remove(root);
    }

    private void MarkPrivateRootLocked(string root)
    {
        if (!_privateRoots.Add(root)) return;
        _privacyEpochs[root] = _privacyEpochs.GetValueOrDefault(root) + 1;
        NextGeneration(root);
    }

    private bool Persist(ExploreTaskCheckpoint task, bool privateWorkspace, Func<bool> isCurrent)
    {
        if (!task.ValidFor(task.WorkspaceRoot))
        {
            Problem = "Tern could not save this Explore task safely. Your last saved task is kept; keep this window open to retain your current wording.";
            return false;
        }
        if (privateWorkspace)
        {
            return RemoveDisk(task.WorkspaceRoot, isCurrent);
        }
        string? temporary = null;
        try
        {
            if (!CanChangeDisk(task.WorkspaceRoot, isCurrent)) return false;
            var serialized = JsonSerializer.SerializeToUtf8Bytes(task);
            Interlocked.Add(ref _serializedBytes, serialized.Length);
            var bytes = UserDataProtection.Protect(serialized);
            if (bytes.Length > 16 * 1024 * 1024) throw new IOException("The unfinished task is too large for a saved checkpoint.");
            var file = FileFor(task.WorkspaceRoot);
            EnsureStoragePath(file);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            EnsureStoragePath(file);
            temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            Interlocked.Increment(ref _fileWriteCount);
            File.WriteAllBytes(temporary, bytes);
            var publishedDigest = Convert.ToHexString(SHA256.HashData(bytes));
            EnsureStoragePath(file);
            CheckpointPhase?.Invoke("before-publish");
            ExploreCheckpointStamp? expected;
            lock (_gate)
            {
                if (!isCurrent()) return true;
                _verifiedDisk.TryGetValue(task.WorkspaceRoot, out expected);
            }
            var observed = expected is null ? null : CaptureCheckpointStamp(file, expected.Digest is not null);
            lock (_gate)
            {
                if (!isCurrent()) return true;
                if (_verifiedDisk.TryGetValue(task.WorkspaceRoot, out var verified))
                {
                    if (observed != verified)
                    {
                        RecordUnreadableLocked(task.WorkspaceRoot, new IOException("The saved copy changed while Tern was preparing the update."));
                        return false;
                    }
                    File.Move(temporary, file, overwrite: true);
                }
                else
                {
                    try { File.Move(temporary, file, overwrite: false); }
                    catch (IOException) when (File.Exists(file))
                    {
                        RecordUnreadableLocked(task.WorkspaceRoot, new IOException("A saved copy appeared while Tern was preparing the update."));
                        return false;
                    }
                }
                _verifiedDisk[task.WorkspaceRoot] = ContentStamp(file) is { } stamp
                    ? new ExploreCheckpointStamp(stamp, null)
                    : new ExploreCheckpointStamp(FileIdentity.TryGetEntryStamp(file), publishedDigest);
            }
            CheckpointPhase?.Invoke("published-before-prune");
            Problem = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Problem = "Your current Explore task is kept for this open Tern session only. Tern could not protect and save it; an earlier protected copy may reopen after restart. Keep Tern open to retain the current task.";
            return false;
        }
        finally
        {
            try { if (temporary is not null) { EnsureStoragePath(temporary); if (File.Exists(temporary)) File.Delete(temporary); } }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Remove(string root)
    {
        long generation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_ownerDisposed, this);
            _memory.Remove(root);
            _cleared.Add(root);
            _unsavedUpdates.Remove(root);
            generation = NextGeneration(root);
        }
        if (RemoveDisk(root, () => _generations.GetValueOrDefault(root) == generation))
            lock (_gate) RetireClearedRootLocked(root, generation);
    }
    private bool RemoveDisk(string root, Func<bool>? isCurrent = null)
    {
        bool Current() => isCurrent?.Invoke() != false;
        try
        {
            if (!CanChangeDisk(root, isCurrent)) return false;
            var file = FileFor(root); EnsureStoragePath(file);
            ExploreCheckpointStamp? expected;
            lock (_gate)
            {
                if (!Current()) return true;
                _verifiedDisk.TryGetValue(root, out expected);
            }
            var observed = expected is null ? null : CaptureCheckpointStamp(file, expected.Digest is not null);
            lock (_gate)
            {
                if (!Current()) return true;
                if (File.Exists(file))
                {
                    if (!_verifiedDisk.TryGetValue(root, out var verified) || observed != verified)
                    {
                        RecordUnreadableLocked(root, new IOException("The saved copy changed while Tern was preparing to remove it."));
                        return false;
                    }
                    File.Delete(file);
                }
                _verifiedDisk.Remove(root);
            }
            var folder = Path.GetDirectoryName(file)!;
            if (Directory.Exists(folder))
            {
                var prefix = Path.GetFileName(file) + ".";
                foreach (var temporary in Directory.EnumerateFiles(folder, prefix + "*.tmp", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileName(temporary);
                    var suffix = name[prefix.Length..^4];
                    if (suffix.Length != 32 || !Guid.TryParseExact(suffix, "N", out _)) continue;
                    EnsureStoragePath(temporary);
                    lock (_gate)
                    {
                        if (!Current()) return true;
                        File.Delete(temporary);
                    }
                }
            }
            lock (_gate)
                if (Current()) Problem = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (_gate)
            {
                if (!Current()) return true;
                Problem = "Tern could not remove the older saved Explore task. It will stay closed in this Tern session, but the old copy may reappear after restarting Tern. Check access to Tern's settings folder.";
            }
            return false;
        }
    }

    private void ObserveWorkspacePrivacy(ShellViewModel shell)
    {
        void Purge(WorkspaceSession workspace)
        {
            lock (_gate)
            {
                if (!workspace.IsPrivate)
                {
                    if (_privateRoots.Remove(workspace.Root))
                    {
                        _privacyEpochs[workspace.Root] = _privacyEpochs.GetValueOrDefault(workspace.Root) + 1;
                        NextGeneration(workspace.Root);
                    }
                    return;
                }
            }
            _ = ReportPrivateTransitionAsync(workspace);
        }

        async Task CompletePrivateTransitionAsync(WorkspaceSession workspace)
        {
            await BeginPrivateTransition(workspace.Root).ConfigureAwait(true);
            string? warning;
            lock (_gate) _writeProblems.TryGetValue(workspace.Root, out warning);
            if (warning is not null) throw new IOException(warning);
        }

        async Task ReportPrivateTransitionAsync(WorkspaceSession workspace)
        {
            try { await CompletePrivateTransitionAsync(workspace).ConfigureAwait(true); }
            catch (Exception ex)
            {
                var warning = "Private Explore task cleanup is incomplete: " + ex.Message;
                shell.ShowBanner(warning, StatusSeverity.Warning);
                shell.SetStatus(warning, StatusSeverity.Warning);
            }
        }

        void OnWorkspacesChanged(object? sender, NotifyCollectionChangedEventArgs change)
        {
            if (change.NewItems is { } added)
                foreach (var workspace in added.OfType<WorkspaceSession>()) Purge(workspace);
        }

        void OnOwnerDisposed(object? sender, EventArgs args)
        {
            shell.Disposed -= OnOwnerDisposed;
            shell.PrivateWorkspaceCleanup -= CompletePrivateTransitionAsync;
            shell.OpenWorkspaces.CollectionChanged -= OnWorkspacesChanged;
            Dispose();
        }

        shell.PrivateWorkspaceCleanup += CompletePrivateTransitionAsync;
        shell.OpenWorkspaces.CollectionChanged += OnWorkspacesChanged;
        shell.Disposed += OnOwnerDisposed;
        foreach (var workspace in shell.OpenWorkspaces) Purge(workspace);
    }

    public void Dispose()
    {
        PendingWrite[] pending;
        lock (_gate)
        {
            if (_ownerDisposed) return;
            _ownerDisposed = true;
            _changeVersion++;
            pending = _activeWrite is { } active ? [.. _pendingWrites.Values, active] : [.. _pendingWrites.Values];
            _pendingWrites.Clear();
            _memory.Clear(); _cleared.Clear(); _privateRoots.Clear(); _privacyEpochs.Clear();
            _generations.Clear(); _loadOnlyGenerations.Clear(); _activeLoads.Clear();
            _synchronousWrites.Clear(); _privateTransitions.Clear();
            // Every waiter belongs to a tracked privacy transition; its continuation releases the final gate.
            if (_privacyTasks.Count == 0) _privateLoad.Dispose();
            _writeProblems.Clear(); _unreadableCheckpoints.Clear(); _verifiedDisk.Clear(); _unsavedUpdates.Clear(); _lastRoot = null; Problem = null;
        }
        foreach (var write in pending)
        {
            write.Validated.TrySetResult(null);
            write.Completion.TrySetException(new ObjectDisposedException(nameof(ExploreTaskStore)));
        }
    }

    private void EnsureStoragePath(string file)
    {
        var boundary = Path.GetFullPath(directory);
        var target = Path.GetFullPath(file);
        if (!WorkspacePaths.IsUnder(boundary, target)) throw new IOException("The saved Explore task is outside Tern's settings folder.");
        for (string? item = target; item is not null && WorkspacePaths.IsSameOrUnder(boundary, item); item = Path.GetDirectoryName(item))
        {
            try
            {
                if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("A linked saved-task location cannot be used safely.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (WorkspacePaths.PathsEqual(item, boundary)) break;
        }
    }

    private ExploreCheckpointStamp? CaptureCheckpointStamp(string file, bool forceDigest = false)
    {
        EnsureStoragePath(file);
        if (!forceDigest && ContentStamp(file) is { } strong) return new(strong, null);
        if (!File.Exists(file)) return null;
        if (CloudFiles.IsOnlineOnly(file))
            throw new IOException("The saved Explore task is online-only. Make it available locally before continuing.");
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
        var length = stream.Length;
        if (length > 16 * 1024 * 1024)
            throw new InvalidDataException("The saved Explore task is too large to identify safely. Copy or move it using File Explorer before retrying.");
        var before = FileIdentity.TryGetEntryStamp(file);
        BeforeCheckpointDigest?.Invoke(file);
        var digest = Convert.ToHexString(SHA256.HashData(stream));
        EnsureStoragePath(file);
        if (stream.Length != length || before != FileIdentity.TryGetEntryStamp(file))
            throw new IOException("The saved Explore task changed while Tern was checking it.");
        return new(before, digest);
    }

    private static ExploreTaskCheckpoint Freeze(ExploreTaskCheckpoint task)
    {
            static T[] Copy<T>(IReadOnlyList<T>? values) => values?.ToArray() ?? null!;
            static KnowledgeSource Source(KnowledgeSource? source) =>
                source is null ? null! : source with { Tags = Copy(source.Tags) };
            static KnowledgeTurn? Turn(KnowledgeTurn? turn) => turn is null || turn.Answer is null || turn.Answer.Citations is null ? turn : turn with
            {
                Answer = turn.Answer with
                {
                    Citations = turn.Answer.Citations.Select(citation => citation is null
                        ? null! : citation with { Source = Source(citation.Source) }).ToArray(),
                },
            };
            static KnowledgeReportDraft? Draft(KnowledgeReportDraft? draft)
            {
                if (draft is null || draft.Report is null || draft.NumbersToCheck is null) return draft;
                var report = draft.Report;
                report = report with
                {
                    Metrics = Copy(report.Metrics),
                    Reasons = Copy(report.Reasons),
                    OnTrack = Copy(report.OnTrack),
                    NeedsAttention = Copy(report.NeedsAttention),
                    Timeline = Copy(report.Timeline),
                    Options = Copy(report.Options),
                    Risks = Copy(report.Risks),
                    Costs = Copy(report.Costs),
                    Actions = Copy(report.Actions),
                    Missing = Copy(report.Missing),
                    Evidence = Copy(report.Evidence),
                    SummaryConditions = Copy(report.SummaryConditions),
                    SummaryRisks = Copy(report.SummaryRisks),
                    Findings = report.Findings?.Select(finding => finding is null ? null! : finding with
                    {
                        Keywords = Copy(finding.Keywords),
                        EvidenceIds = Copy(finding.EvidenceIds),
                    }).ToArray() ?? null!,
                };
                return draft with { Report = report, NumbersToCheck = Copy(draft.NumbersToCheck) };
            }

        return task with
        {
            Choices = task.Choices?.Select(choice => choice is null ? null! : choice with { Source = Source(choice.Source) }).ToArray() ?? null!,
            AddedNotes = Copy(task.AddedNotes),
            Answer = Turn(task.Answer),
            AnswerSources = task.AnswerSources?.Select(Source).ToArray() ?? null!,
            Draft = Draft(task.Draft),
            RetainedDraft = Draft(task.RetainedDraft),
            ReportIssues = Copy(task.ReportIssues),
            CachedNotes = task.CachedNotes?.Select(note => note is null ? null! : note with { Source = Source(note.Source) }).ToArray() ?? null!,
            SourceStates = task.SourceStates is null ? null! : new Dictionary<string, KnowledgeSourceState>(task.SourceStates, WorkspacePaths.Comparer),
            CachedCoverage = task.CachedCoverage is null ? null : task.CachedCoverage with { NotRead = Copy(task.CachedCoverage.NotRead) },
        };
    }
}
