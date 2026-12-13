using CommunityToolkit.Mvvm.ComponentModel;
using Tern.Domain.Documents;
using Tern.Domain.Merging;
using Tern.Domain.Text;
using Tern.Filesystem;
using Tern.Markdown;
using Tern.Workspaces;

namespace Tern.App.Documents;

/// <summary>A disagreement between the open buffer and the file on disk that the user has to resolve.</summary>
/// <param name="DiskNotLossless">The changed file could not be decoded exactly, so merging it would write replacement characters over the external text.</param>
public sealed record ConflictState(ConflictKind Kind, DiskBaseline? Disk, bool DiskNotLossless = false);

/// <summary>A merge, or the reason it was refused. Exactly one of the two is set.</summary>
public sealed record MergeBuild(MergeResult? Merge, string? Refusal)
{
    public const string DifferentEncoding = "The changed file uses another encoding, so it cannot be merged without damaging its characters. Choose Save my copy as…, or save your edits elsewhere and reopen the file with its encoding.";
}

public enum DiskCheckResult
{
    Unchanged,
    BaselineRefreshed,
    ReloadedSilently,
    Conflict,

    /// <summary>The file's drive or share does not answer; nothing was concluded about the file.</summary>
    Unreachable,
}

public sealed record TabSaveOptions(bool EnsureFinalNewline = false, bool TrimTrailingWhitespace = false,
    OutsideAttachmentChoice OutsideAttachments = OutsideAttachmentChoice.Cancel,
    IReadOnlySet<string>? ApprovedOutsideAttachments = null);

/// <summary>
/// One open document: its <see cref="DocumentSession"/>, the structure derived from it, and the save / conflict /
/// reload workflows. UI-framework free so the whole workflow is testable with real files.
/// </summary>
public sealed partial class DocumentTab : ObservableObject, IDisposable
{
    public const int AutomaticAnalysisCharacterLimit = 4_000_000;

    private readonly DocumentFileService _files;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private readonly Lock _analysisGate = new();
    private CancellationTokenSource? _analysisCts;
    private TaskCompletionSource<MarkdownAnalysis?>? _sharedAnalysisCompletion;
    private DocumentAnalysisSnapshot? _sharedAnalysis;
    private string _mergeBase;
    private string? _lastSavedText;
    private (DiskBaseline Baseline, string Text, long Revision)? _pendingMerge;
    private long _analysisGeneration;
    private long _scheduledTextRevision = -1;
    private long _publishedTextRevision = -1;
    private MarkdownProfile _scheduledProfile;
    private bool _disposed;
    private string? _startingText;
    private int? _startingWords;
    private string? _knownFilePath;
    private bool _knownIsUntitled;
    private bool _knownIsReadOnly;
    private bool _knownCanRename;
    private string? _restoredDiskSha256;
    public int WordsWrittenThisSession => (Analysis?.WordCount ?? _startingWords ?? 0) - (_startingWords ?? 0);

    internal bool IsRestoredTab { get; set; }
    internal string? RestoredWorkspaceRoot { get; set; }
    /// <summary>Keeps a restored document resident while another view displays its buffer.</summary>
    public bool PreventAutomaticUnload { get; set; }
    internal string? SessionDiskSha256 => Session.Baseline?.Sha256 ?? _restoredDiskSha256;
    public bool IsContentPending => Session.IsContentPending;

    [ObservableProperty]
    private bool _isLoadingContent;

    [ObservableProperty]
    private string? _contentLoadError;

    public string? RecoveredFromPath { get; set; }
    public bool IsRecovered { get; set; }
    /// <summary>Unsaved web imports must not inherit a local workspace's resource directory.</summary>
    private bool _isExternalDraft;
    public bool IsExternalDraft
    {
        get => _isExternalDraft;
        set
        {
            if (SetProperty(ref _isExternalDraft, value)) NotifyCanRenameChanged();
        }
    }
    public string? SourceUrl { get; set; }
    public bool IsCachedSource { get; set; }
    public IReadOnlyList<string> SourceWarnings { get; set; } = [];
    /// <summary>A local draft explicitly created outside all workspace roots.</summary>
    public bool IsStandaloneDraft { get; set; }
    public string? DraftWorkspaceRoot { get; set; }
    public string? RecoveryName { get; set; }

    [ObservableProperty]
    private IReadOnlyList<string> _linkedImageFiles = [];

    [ObservableProperty]
    private long? _checkpointRevision;

    [ObservableProperty]
    private string? _recoveryError;

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    private bool _isDirty;

    [ObservableProperty]
    private ConflictState? _conflict;

    [ObservableProperty]
    private MarkdownAnalysis? _analysis;

    [ObservableProperty]
    private bool _isAnalysisDeferred;

    [ObservableProperty]
    private bool _isAnalysisPending;

    [ObservableProperty]
    private string? _analysisError;

    [ObservableProperty]
    private MarkdownProfile _profile;

    [ObservableProperty]
    private string? _readOnlyReason;

    [ObservableProperty]
    private string? _lastSaveError;

    [ObservableProperty]
    private bool _isInaccessible;

    internal void SetAccessFailure(bool inaccessible) => IsInaccessible = inaccessible;

    /// <summary>The file changed outside Tern and the open buffer has not been reconciled with it yet.</summary>
    public bool IsChangedOnDisk => Conflict is { Kind: ConflictKind.ModifiedOnDisk };

    partial void OnConflictChanged(ConflictState? value) => OnPropertyChanged(nameof(IsChangedOnDisk));

    [ObservableProperty]
    private string _encodingText = "UTF-8";

    [ObservableProperty]
    private string _lineEndingText = "LF";

    public DocumentTab(DocumentSession session, DocumentFileService files, MarkdownProfile profile, string? readOnlyReason = null)
    {
        Session = session;
        _startingText = session.IsContentPending ? null : session.GetSnapshot().Text;
        _files = files;
        _profile = profile;
        _readOnlyReason = readOnlyReason;
        _mergeBase = _startingText ?? string.Empty;
        _lastSavedText = session.Baseline is not null ? _mergeBase : null;
        _displayName = session.DisplayName;
        _knownFilePath = FilePath;
        _knownIsUntitled = IsUntitled;
        _knownIsReadOnly = IsReadOnly;
        _knownCanRename = CanRename;
        session.StateChanged += OnSessionChanged;
        if (_context is not null) session.ContentVerificationRequested += OnContentVerificationRequested;
        SyncFromSession();
        if (!IsContentPending) ScheduleAnalysis(TimeSpan.Zero);
    }

    public DocumentSession Session { get; }
    public bool CanRename => !IsExternalDraft || FilePath is not null;

    public string? FilePath => Session.FilePath;

    public bool IsUntitled => !Session.HasFile;

    public bool IsReadOnly => Session.IsReadOnly;

    /// <summary>Raised on the thread that created the tab each time a newer analysis is available.</summary>
    public event EventHandler? AnalysisChanged;

    public long AnalysisRevision { get; private set; } = -1;

    /// <summary>Captures analysis for the current text and profile on the document's owning context.</summary>
    public DocumentAnalysisSnapshot? CaptureAnalysisSnapshot(MarkdownProfile profile)
    {
        var snapshot = _sharedAnalysis;
        return !_disposed && snapshot is not null
            && snapshot.Matches(Session.Id, Session.TextRevision, Session.Buffer.Length, profile)
                ? snapshot : null;
    }

    public static async Task<DocumentTab> OpenAsync(string path, DocumentFileService files, MarkdownProfile profile, TextEncodingKind? forcedEncoding = null, CancellationToken cancellationToken = default, CreatedFileReceipt? createdFile = null)
    {
        var loaded = await files.LoadAsync(path, forcedEncoding, cancellationToken, createdFile).ConfigureAwait(true);
        var readOnly = loaded.ShouldOpenReadOnly
            ? ReadOnlyExplanation(loaded.DecodeFailure)
            : null;
        var session = new DocumentSession(loaded.Path, loaded.Text, loaded.Format, loaded.Baseline, readOnly is not null);
        return new DocumentTab(session, files, profile, readOnly);
    }

    internal static DocumentTab CreatePending(string path, string? diskSha256, DocumentFileService files, MarkdownProfile profile)
    {
        var session = new DocumentSession(Path.GetFullPath(path), string.Empty, TextFileFormat.NewFileDefault, null,
            isContentPending: true);
        return new DocumentTab(session, files, profile)
        {
            IsRestoredTab = true,
            _restoredDiskSha256 = diskSha256,
        };
    }

    internal void MaterializePending(LoadedFile loaded)
    {
        if (!IsContentPending) throw new InvalidOperationException("The restored document is already loaded.");
        _startingText = loaded.Text;
        _startingWords = null;
        RecordDiskText(loaded.Text);
        ReadOnlyReason = loaded.ShouldOpenReadOnly ? ReadOnlyExplanation(loaded.DecodeFailure) : null;
        ContentLoadError = null;
        Session.MaterializePendingContent(loaded.Text, loaded.Format, loaded.Baseline, loaded.ShouldOpenReadOnly);
        OnPropertyChanged(nameof(IsContentPending));
    }

    internal void DeferUneditedContent()
    {
        if (!IsRestoredTab || PreventAutomaticUnload || IsContentPending || IsDirty || Session.Revision != 0
            || Session.Baseline is null || Conflict is not null)
            throw new InvalidOperationException("This restored document cannot be released safely.");
        _restoredDiskSha256 = Session.Baseline.Sha256;
        _analysisGeneration++;
        CancelAnalysis();
        _sharedAnalysis = null;
        _scheduledTextRevision = -1;
        _publishedTextRevision = -1;
        AnalysisRevision = -1;
        Analysis = null;
        IsAnalysisPending = false;
        IsAnalysisDeferred = false;
        AnalysisError = null;
        _startingText = null;
        _startingWords = null;
        _mergeBase = string.Empty;
        _lastSavedText = null;
        ReadOnlyReason = null;
        Session.DeferUneditedContent();
        OnPropertyChanged(nameof(IsContentPending));
    }

    private static string ReadOnlyExplanation(DecodeFailure failure) => failure switch
    {
        DecodeFailure.AmbiguousEncoding => "This file contains NUL characters and may use UTF-16LE without a BOM. Reopen with encoding and try UTF-16LE. It is read-only so the original bytes are protected.",
        DecodeFailure.InvalidSequence => "This file is not valid in its detected encoding. Choose an encoding to reopen it; it is read-only so nothing is overwritten.",
        _ => "This file cannot be saved byte-for-byte in the detected encoding, so it is read-only to protect it.",
    };

    public static DocumentTab CreateUntitled(DocumentFileService files, MarkdownProfile profile, string text = "", TextFileFormat? initialFormat = null)
    {
        var defaults = initialFormat ?? TextFileFormat.NewFileDefault;
        var format = LineEndingAnalyzer.Describe(defaults.Encoding, defaults.HasBom, text);
        if (text.AsSpan().IndexOfAny('\r', '\n') < 0)
            format = format with { DominantLineEnding = defaults.DominantLineEnding };
        var tab = new DocumentTab(new DocumentSession(null, string.Empty, format, null), files, profile);
        if (text.Length > 0) tab.ApplyEdits([TextEdit.Insert(0, text)]);
        return tab;
    }

    public string CurrentText => Session.Buffer.GetText();

    public void ApplyEdits(IReadOnlyList<TextEdit> edits)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Session.ApplyEdits(edits);
    }

    /// <summary>The text of the file as last loaded or saved; the common ancestor for three-way merges.</summary>
    public string MergeBase => _mergeBase;

    /// <summary>
    /// The text Tern last wrote to, or loaded from, disk for this document; null for a document never stored.
    /// Unlike <see cref="MergeBase"/> this is not merge bookkeeping and is what history and the search index record.
    /// </summary>
    public string? LastSavedText => _lastSavedText;

    private void RecordDiskText(string text)
    {
        _mergeBase = text;
        _lastSavedText = text;
    }

    public void SetProfile(MarkdownProfile profile)
    {
        Profile = profile;
        if (!IsContentPending) ScheduleAnalysis(TimeSpan.Zero);
    }

    /// <summary>Runs a complete analysis of the current revision, including a large note that was deferred.</summary>
    public void RequestFullAnalysis()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsContentPending) throw new InvalidOperationException("Load the document before analyzing it.");
        ScheduleAnalysis(TimeSpan.Zero, force: true);
    }

    public async Task<SaveOutcome> SaveAsync(TabSaveOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (IsContentPending) return new SaveFailed("The restored document has not loaded. Nothing was saved.");
        if (Session.FilePath is null)
        {
            throw new InvalidOperationException("An untitled document must be saved with a path.");
        }

        return await SaveToAsync(Session.FilePath, Session.Baseline, overwriteExisting: false, options, cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Writes the document to a new path and makes that path the document's file.</summary>
    public async Task<SaveOutcome> SaveAsAsync(string path, bool overwriteExisting, TabSaveOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (IsContentPending) return new SaveFailed("The restored document has not loaded. Nothing was saved.");
        var sameFile = Session.FilePath is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(Session.FilePath), StringComparison.OrdinalIgnoreCase);
        var expected = sameFile ? Session.Baseline : overwriteExisting ? await _files.ReadBaselineAsync(path, cancellationToken).ConfigureAwait(true) : null;
        return await SaveAsCheckedAsync(path, expected, options, cancellationToken).ConfigureAwait(true);
    }

    internal Task<SaveOutcome> SaveAsCheckedAsync(string path, DiskBaseline? expected, TabSaveOptions? options = null, CancellationToken cancellationToken = default) =>
        SaveToAsync(path, expected, overwriteExisting: false, options, cancellationToken, allowReadOnlyCopy: true);

    /// <summary>Writes a copy without changing this document's identity, baseline or dirty state.</summary>
    public async Task<SaveOutcome> SaveCopyAsync(string path, bool overwriteExisting, CancellationToken cancellationToken = default)
    {
        if (IsContentPending) return new SaveFailed("The restored document has not loaded. Nothing was copied.");
        var expected = overwriteExisting ? await _files.ReadBaselineAsync(path, cancellationToken).ConfigureAwait(true) : null;
        return await SaveCopyCheckedAsync(path, expected, cancellationToken: cancellationToken).ConfigureAwait(true);
    }

    internal async Task<SaveOutcome> SaveCopyCheckedAsync(string path, DiskBaseline? expected,
        OutsideAttachmentChoice outsideAttachments = OutsideAttachmentChoice.Cancel, IReadOnlySet<string>? approvedOutsideAttachments = null, CancellationToken cancellationToken = default)
    {
        if (_disposed) return new SaveFailed("The document is closed.");
        if (IsContentPending) return new SaveFailed("The restored document has not loaded. Nothing was copied.");
        if (Session.FilePath is { } source
            && await FileIdentity.FindSameFileAsync([source], path, cancellationToken).ConfigureAwait(true) is not null)
            return new SaveFailed("Choose a separate copy filename. A copy cannot overwrite its source.");
        if (_disposed) return new SaveFailed("The document is closed.");
        var text = CurrentText;
        var format = Session.Format;
        var resourcesContext = CaptureResourceCopyContext(Profile);
        LastResourceSaveWarning = null;
        ResourceCopyResult resources;
        try { resources = await CopyResourcesAsync(path, text, resourcesContext, cancellationToken, outsideAttachments, approvedOutsideAttachments).ConfigureAwait(true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new SaveFailed("Attachments could not be copied: " + ex.Message, ex); }
        try
        {
            var savedFormat = await Task.Run(() => SavedFormat(resources.Text, format), cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            var outcome = await _files.SaveAsync(path, resources.Text, savedFormat, expected, overwriteExisting: false, cancellationToken).ConfigureAwait(true);
            if (outcome is not SaveSucceeded) RemoveCreatedResources(resources.Created);
            else LastResourceSaveWarning = ResourceSaveWarning(resources, outsideAttachments);
            return outcome;
        }
        catch { RemoveCreatedResources(resources.Created); throw; }
    }

    private async Task<SaveOutcome> SaveToAsync(string path, DiskBaseline? expected, bool overwriteExisting, TabSaveOptions? options, CancellationToken ct, bool allowReadOnlyCopy = false)
    {
        if (_disposed) return new SaveFailed("The document is closed.");
        if (IsContentPending) return new SaveFailed("The restored document has not loaded. Nothing was saved.");
        var readOnlyCopy = Session.IsReadOnly && allowReadOnlyCopy;
        if (Session.IsReadOnly && !readOnlyCopy)
        {
            return new SaveFailed(ReadOnlyReason ?? "The document is read-only.");
        }

        if (readOnlyCopy && FilePath is { } original
            && await FileIdentity.FindSameFileAsync([original], path, ct).ConfigureAwait(true) is not null)
            return new SaveFailed("Choose a separate copy filename. The original bytes are protected.");

        ct.ThrowIfCancellationRequested();
        if (_disposed) return new SaveFailed("The document is closed.");
        var snapshot = Session.GetSnapshot();
        var profile = Profile;
        var format = Session.Format;
        var resourcesContext = CaptureResourceCopyContext(profile);
        var newline = format.NewLineText;
        var savedText = !readOnlyCopy && options is not null
            ? await Task.Run(() => PrepareForSave(snapshot.Text, options, profile, newline, ct), ct).ConfigureAwait(true)
            : snapshot.Text;
        LastResourceSaveWarning = null;
        ResourceCopyResult resources;
        var outsideChoice = options?.OutsideAttachments ?? OutsideAttachmentChoice.Cancel;
        try { resources = await CopyResourcesAsync(path, savedText, resourcesContext, ct, outsideChoice, options?.ApprovedOutsideAttachments).ConfigureAwait(true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { LastSaveError = ex.Message; return new SaveFailed("Attachments could not be saved: " + ex.Message, ex); }
        savedText = resources.Text;
        var savedSnapshot = new DocumentSnapshot(snapshot.Revision, savedText);
        TextFileFormat savedFormat;
        SaveOutcome outcome;
        try
        {
            savedFormat = await Task.Run(() => SavedFormat(savedText, format), ct).ConfigureAwait(true);
            ct.ThrowIfCancellationRequested();
            if (readOnlyCopy) savedFormat = savedFormat with { Encoding = TextEncodingKind.Utf8, HasBom = false };
            outcome = await _files.SaveAsync(path, savedText, savedFormat, expected, overwriteExisting, ct).ConfigureAwait(true);
        }
        catch { RemoveCreatedResources(resources.Created); throw; }
        if (outcome is not SaveSucceeded) RemoveCreatedResources(resources.Created);
        switch (outcome)
        {
            case SaveSucceeded ok:
                // The tab's own bookkeeping is made consistent before MarkSaved notifies external observers (D-01).
                ResourceDocumentPath = null;
                ResourceFiles = new Dictionary<string, byte[]>();
                IsInaccessible = false;
                RecordDiskText(savedText);
                Conflict = null;
                LastSaveError = null;
                LastResourceSaveWarning = ResourceSaveWarning(resources, outsideChoice);
                var adoptRewrittenText = Session.IsCurrent(snapshot.Revision) && savedText != snapshot.Text;
                Session.MarkSaved(savedSnapshot, savedFormat, ok.Baseline, path);
                if (readOnlyCopy) { Session.SetReadOnly(false); ReadOnlyReason = null; }
                if (adoptRewrittenText && Session.IsCurrent(snapshot.Revision))
                {
                    Session.ApplyEdits([new TextEdit(0, Session.Buffer.Length, savedText)]);
                    Session.MarkSaved(Session.GetSnapshot(), savedFormat, ok.Baseline);
                }
                break;
            case SaveConflict conflict:
                // A conflict at a different Save As destination does not describe this backing file.
                if (Session.FilePath is { } currentPath && string.Equals(Path.GetFullPath(path), Path.GetFullPath(currentPath), StringComparison.OrdinalIgnoreCase))
                    Conflict = new ConflictState(conflict.Kind, conflict.Disk);
                break;
            case SaveFailed failed:
                LastSaveError = failed.Reason;
                break;
        }

        return outcome;
    }

    private static TextFileFormat SavedFormat(string text, TextFileFormat format) =>
        LineEndingAnalyzer.Describe(format.Encoding, format.HasBom, text)
            with { DominantLineEnding = format.DominantLineEnding };

    private static string PrepareForSave(string text, TabSaveOptions options, MarkdownProfile profile, string newline, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var edits = new List<TextEdit>();
        if (options.TrimTrailingWhitespace)
        {
            // Protect front matter even if the preview profile does not render it.
            var analysis = MarkdownAnalyzer.Analyze(text, profile == MarkdownProfile.CommonMark ? MarkdownProfile.Gfm : profile, cancellationToken);
            var protectedRanges = analysis.CodeBlocks.Select(block => block.Range).ToList();
            if (analysis.FrontMatter is { } frontMatter) protectedRanges.Add(frontMatter.Range);
            protectedRanges.Sort((left, right) => left.Start.CompareTo(right.Start));
            edits.AddRange(WhitespaceEdits.TrimTrailing(text, protectedRanges));
        }

        if (options.EnsureFinalNewline && text.Length > 0 && text[^1] is not ('\n' or '\r'))
        {
            edits.Add(TextEdit.Insert(text.Length, newline));
        }

        cancellationToken.ThrowIfCancellationRequested();
        // Trailing-space removal at the very end and the newline insertion can touch the same offset.
        return TextEdit.ApplyAll(text, WhitespaceEdits.Normalize(edits, text.Length));
    }

    /// <summary>Compares the file on disk with the baseline and decides whether anything needs the user's attention.</summary>
    public async Task<DiskCheckResult> CheckDiskAsync(bool autoReloadClean, CancellationToken cancellationToken = default)
    {
        if (Session.FilePath is not { } path || Session.Baseline is null)
        {
            return DiskCheckResult.Unchanged;
        }

        var revision = Session.Revision;
        var disk = await _files.ReadBaselineAsync(path, cancellationToken).ConfigureAwait(true);
        if (_disposed || Session.FilePath != path || !Session.IsCurrent(revision)) return DiskCheckResult.Unchanged;
        if (disk is null)
        {
            // A drive or share that does not answer says nothing about the file: keep the baseline and retry at the next check (S-01).
            if (_files.GetAvailability(path) == FileAvailability.Unreachable)
            {
                IsInaccessible = true;
                return DiskCheckResult.Unreachable;
            }

            if (Conflict?.Kind == ConflictKind.DeletedOnDisk)
            {
                return DiskCheckResult.Conflict;
            }

            Conflict = new ConflictState(ConflictKind.DeletedOnDisk, null);
            return DiskCheckResult.Conflict;
        }

        if (disk.SameContentAs(Session.Baseline))
        {
            Conflict = null;

            return DiskCheckResult.Unchanged;
        }

        // Our own saves and tools that rewrite identical text both raise watcher events; compare real content first.
        var loaded = await _files.LoadAsync(path, null, cancellationToken).ConfigureAwait(true);
        if (_disposed || Session.FilePath != path || !Session.IsCurrent(revision)) return DiskCheckResult.Unchanged;
        if (!loaded.ShouldOpenReadOnly && loaded.Text == CurrentText)
        {
            // Matching characters do not satisfy an unsaved encoding/BOM or input-line-ending
            // preference. Accept the matching disk text as the new base, but retain that intent.
            if (Session.IsDirty && Session.Format != loaded.Format)
                Session.UpdateBaseline(loaded.Baseline);
            else
                Session.MarkSaved(Session.GetSnapshot(), loaded.Format, loaded.Baseline);
            Session.SetReadOnly(false);
            ReadOnlyReason = null;
            RecordDiskText(loaded.Text);
            Conflict = null;
            return DiskCheckResult.BaselineRefreshed;
        }

        if (!Session.IsDirty && autoReloadClean)
        {
            Session.ReplaceWithDiskContent(loaded.Text, loaded.Format, loaded.Baseline);
            Session.SetReadOnly(loaded.ShouldOpenReadOnly);
            ReadOnlyReason = loaded.ShouldOpenReadOnly ? ReadOnlyExplanation(loaded.DecodeFailure) : null;
            RecordDiskText(loaded.Text);
            Conflict = null;
            return DiskCheckResult.ReloadedSilently;
        }

        Conflict = new ConflictState(ConflictKind.ModifiedOnDisk, loaded.Baseline, loaded.ShouldOpenReadOnly);
        return DiskCheckResult.Conflict;
    }

    /// <summary>Discards the open buffer in favour of whatever is on disk now.</summary>
    public async Task<bool> TakeDiskVersionAsync(CancellationToken cancellationToken = default)
    {
        var path = Session.FilePath ?? throw new InvalidOperationException("The document has no file.");
        var revision = Session.Revision;
        var loaded = await _files.LoadAsync(path, null, cancellationToken).ConfigureAwait(true);
        if (_disposed || Session.FilePath != path || !Session.IsCurrent(revision)) return false;
        Session.ReplaceWithDiskContent(loaded.Text, loaded.Format, loaded.Baseline);
        Session.SetReadOnly(loaded.ShouldOpenReadOnly);
        ReadOnlyReason = loaded.ShouldOpenReadOnly ? ReadOnlyExplanation(loaded.DecodeFailure) : null;
        RecordDiskText(loaded.Text);
        Conflict = null;
        return true;
    }

    /// <summary>Overwrites the file on disk with the open buffer, accepting that newer disk content is lost.</summary>
    public async Task<SaveOutcome> KeepMineAndOverwriteAsync(TabSaveOptions? options = null, CancellationToken cancellationToken = default)
    {
        var path = Session.FilePath ?? throw new InvalidOperationException("The document has no file.");
        var disk = await _files.ReadBaselineAsync(path, cancellationToken).ConfigureAwait(true);
        return await SaveToAsync(path, disk, overwriteExisting: true, options, cancellationToken).ConfigureAwait(true);
    }

    /// <summary>The user chose to continue editing a document whose file vanished; the next save recreates it.</summary>
    public void AcceptMissingFile()
    {
        Session.UpdateBaseline(null);
        Conflict = null;
    }

    /// <summary>Computes the three-way merge of the saved base, the open buffer and the current disk content; refused when the disk text is not lossless.</summary>
    public async Task<MergeBuild> TryBuildMergeAsync(CancellationToken cancellationToken = default)
    {
        var path = Session.FilePath ?? throw new InvalidOperationException("The document has no file.");
        var disk = await _files.LoadAsync(path, null, cancellationToken).ConfigureAwait(true);
        _pendingMerge = null;
        if (disk.ShouldOpenReadOnly)
        {
            Conflict = new ConflictState(ConflictKind.ModifiedOnDisk, disk.Baseline, DiskNotLossless: true);
            return new MergeBuild(null, MergeBuild.DifferentEncoding);
        }
        _pendingMerge = (disk.Baseline, disk.Text, Session.Revision);
        var mergeBase = _mergeBase;
        var currentText = CurrentText;
        return new MergeBuild(await Task.Run(() => ThreeWayMerger.Merge(mergeBase, currentText, disk.Text), cancellationToken).ConfigureAwait(true), null);
    }

    /// <summary>Like <see cref="TryBuildMergeAsync"/> but throws when the merge is refused.</summary>
    public async Task<MergeResult> BuildMergeAsync(CancellationToken cancellationToken = default)
    {
        var build = await TryBuildMergeAsync(cancellationToken).ConfigureAwait(true);
        return build.Merge ?? throw new InvalidOperationException(build.Refusal);
    }

    /// <summary>Puts the user-approved merged text into the buffer, anchored to the current disk version so a save succeeds.</summary>
    public async Task<bool> ApplyMergedTextAsync(string mergedText, CancellationToken cancellationToken = default)
    {
        var path = Session.FilePath ?? throw new InvalidOperationException("The document has no file.");
        var disk = await _files.LoadAsync(path, null, cancellationToken).ConfigureAwait(true);
        var pending = _pendingMerge;
        _pendingMerge = null;
        if (disk.ShouldOpenReadOnly)
        {
            Conflict = new ConflictState(ConflictKind.ModifiedOnDisk, disk.Baseline, DiskNotLossless: true);
            return false;
        }
        if (pending is null || !Session.IsCurrent(pending.Value.Revision) || !disk.Baseline.SameContentAs(pending.Value.Baseline))
        {
            Conflict = new ConflictState(ConflictKind.ModifiedOnDisk, disk.Baseline);
            return false;
        }
        var current = CurrentText;
        if (current != mergedText)
        {
            Session.ApplyEdits([new TextEdit(0, current.Length, mergedText)]);
        }

        Session.UpdateBaseline(pending.Value.Baseline);
        RecordDiskText(pending.Value.Text);
        Conflict = null;
        return true;
    }

    /// <summary>Re-reads the file using an explicitly chosen encoding; refused when there are unsaved edits.</summary>
    public async Task<bool> ReopenWithEncodingAsync(TextEncodingKind encoding, CancellationToken cancellationToken = default)
    {
        var path = Session.FilePath ?? throw new InvalidOperationException("The document has no file.");
        if (Session.IsDirty)
        {
            throw new InvalidOperationException("Save or discard changes before reopening with another encoding.");
        }

        var revision = Session.Revision;
        var loaded = await _files.LoadAsync(path, encoding, cancellationToken).ConfigureAwait(true);
        if (_disposed || Session.FilePath != path || !Session.IsCurrent(revision)) return false;
        if (loaded.ShouldOpenReadOnly)
        {
            LastSaveError = "The file cannot be decoded exactly with the selected encoding. The current document was kept unchanged.";
            return false;
        }
        Session.ReplaceWithDiskContent(loaded.Text, loaded.Format, loaded.Baseline);
        Session.SetReadOnly(loaded.ShouldOpenReadOnly);
        ReadOnlyReason = loaded.ShouldOpenReadOnly ? "The file is not valid in the chosen encoding." : null;
        RecordDiskText(loaded.Text);
        LastSaveError = null;
        return true;
    }

    /// <summary>Changes the encoding the file will be saved in; false when some characters cannot be represented.</summary>
    public bool TryConvertEncoding(TextEncodingKind encoding, bool withBom)
    {
        if (!TextFileCodec.CanRepresent(CurrentText, encoding))
        {
            return false;
        }

        var bomAllowed = TextEncodingIds.SupportsBom(encoding);
        Session.ChangeFormat(Session.Format with { Encoding = encoding, HasBom = withBom && bomAllowed });
        return true;
    }

    /// <summary>Rewrites every line break to the chosen convention and records it as the document's format.</summary>
    public void ConvertLineEndings(LineEnding target)
    {
        var text = CurrentText;
        var edits = new List<TextEdit>();
        var replacement = target switch { LineEnding.CrLf => "\r\n", LineEnding.Cr => "\r", _ => "\n" };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                var length = i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
                if (!string.Equals(text.Substring(i, length), replacement, StringComparison.Ordinal))
                {
                    edits.Add(new TextEdit(i, length, replacement));
                }

                i += length - 1;
            }
            else if (text[i] == '\n' && !string.Equals(replacement, "\n", StringComparison.Ordinal))
            {
                edits.Add(new TextEdit(i, 1, replacement));
            }
        }

        if (edits.Count > 0)
        {
            Session.ApplyEdits(edits);
        }

        Session.ChangeFormat(Session.Format with { DominantLineEnding = target, HasMixedLineEndings = false });
        SyncFromSession();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _analysisGeneration++;
        Session.StateChanged -= OnSessionChanged;
        Session.ContentVerificationRequested -= OnContentVerificationRequested;
        _startingText = null;
        CancelAnalysis();
        _sharedAnalysis = null;
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        SyncFromSession();
        if (IsContentPending) return;
        if (Session.TextRevision != _scheduledTextRevision || Profile != _scheduledProfile)
        {
            ScheduleAnalysis(TimeSpan.FromMilliseconds(180));
        }
        else if (Analysis is not null && _publishedTextRevision == Session.TextRevision
            && Analysis.Profile == Profile && AnalysisRevision != Session.Revision)
        {
            AnalysisRevision = Session.Revision;
            AnalysisChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnContentVerificationRequested(object? sender, EventArgs e)
    {
        if (!_disposed && (Session.TextRevision != _scheduledTextRevision || Profile != _scheduledProfile))
            ScheduleAnalysis(TimeSpan.FromMilliseconds(180));
    }

    private void SyncFromSession()
    {
        IsDirty = Session.IsDirty;
        DisplayName = IsRecovered && !Session.HasFile ? "Recovered — " + (RecoveryName ?? "Untitled") : Session.DisplayName;
        EncodingText = Session.Format.EncodingDisplayName;
        LineEndingText = Session.Format.LineEndingDisplayName;
        if (!string.Equals(_knownFilePath, FilePath, StringComparison.Ordinal))
        {
            _knownFilePath = FilePath;
            OnPropertyChanged(nameof(FilePath));
        }
        if (_knownIsUntitled != IsUntitled)
        {
            _knownIsUntitled = IsUntitled;
            OnPropertyChanged(nameof(IsUntitled));
        }
        if (_knownIsReadOnly != IsReadOnly)
        {
            _knownIsReadOnly = IsReadOnly;
            OnPropertyChanged(nameof(IsReadOnly));
        }
        NotifyCanRenameChanged();
    }

    private void NotifyCanRenameChanged()
    {
        if (_knownCanRename == CanRename) return;
        _knownCanRename = CanRename;
        OnPropertyChanged(nameof(CanRename));
    }

    private void ScheduleAnalysis(TimeSpan delay, bool force = false)
    {
        if (_disposed || IsContentPending) return;
        var generation = ++_analysisGeneration;
        _scheduledTextRevision = Session.TextRevision;
        _scheduledProfile = Profile;
        CancelAnalysis();
        _sharedAnalysis = null;
        var profile = Profile;
        var deferred = !force && Session.Buffer.Length > AutomaticAnalysisCharacterLimit;
        AnalysisError = null;
        if (deferred)
        {
            _publishedTextRevision = -1;
            AnalysisRevision = -1;
            Analysis = null;
            IsAnalysisPending = false;
            IsAnalysisDeferred = true;
            if (!Session.NeedsContentVerification) return;
        }
        else
        {
            IsAnalysisDeferred = false;
            IsAnalysisPending = true;
        }
        TaskCompletionSource<MarkdownAnalysis?>? completion = null;
        if (!deferred)
        {
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _sharedAnalysis = new DocumentAnalysisSnapshot(Session.Id, Session.TextRevision,
                Session.Buffer.Length, profile, completion.Task);
        }
        if (Session.Buffer.Length == 0 && (_startingWords is not null || _startingText is { Length: 0 }))
        {
            var empty = new MarkdownAnalysis { Profile = profile, Lines = new LineIndex(string.Empty) };
            completion?.TrySetResult(empty);
            Publish(empty, Session.TextRevision, generation, _startingWords ?? 0);
            return;
        }

        // Without an owner context, capture on the caller rather than reading a live buffer on a worker.
        var immediate = _context is null ? CaptureAnalysisInput() : null;
        var cts = new CancellationTokenSource();
        lock (_analysisGate)
        {
            _analysisCts = cts;
            _sharedAnalysisCompletion = completion;
        }
        var sharedRevision = Session.TextRevision;
        var token = cts.Token;
        var previous = _analysisWork;
        _analysisWork = Task.Run(async () =>
        {
            try
            {
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }

                // One failed analysis must not stop every later analysis of this document.
                await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                token.ThrowIfCancellationRequested();
                var input = immediate ?? await CaptureAnalysisInputAsync(generation, token).ConfigureAwait(false);
                if (input is null || input.TextRevision != sharedRevision || input.Profile != profile) return;
                var sourceBytes = ((long)input.Length + (input.StartingWords is null ? input.StartingText?.Length ?? 0 : 0)) * sizeof(char);
                using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(
                    WorkspaceAnalysisBudget.EstimatedBytes(sourceBytes), token).ConfigureAwait(false);
                var text = input.Text();
                token.ThrowIfCancellationRequested();
                if (input.VerifyContent)
                {
                    var hash = ContentHasher.Hash(text);
                    PublishContentVerification(input.TextRevision, hash);
                    token.ThrowIfCancellationRequested();
                }
                if (deferred) return;
                var result = MarkdownAnalyzer.Analyze(text, input.Profile, token);
                var startingWords = input.StartingWords ?? (text == input.StartingText
                    ? result.WordCount : MarkdownAnalyzer.Analyze(input.StartingText!, input.Profile, token).WordCount);
                token.ThrowIfCancellationRequested();
                completion?.TrySetResult(result);
                Publish(result, input.TextRevision, generation, startingWords);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("Markdown analysis failed: " + ex.GetType().Name);
                PublishAnalysisError(generation, ex);
            }
            finally
            {
                completion?.TrySetResult(null);
                lock (_analysisGate)
                {
                    if (ReferenceEquals(_analysisCts, cts)) _analysisCts = null;
                    if (ReferenceEquals(_sharedAnalysisCompletion, completion)) _sharedAnalysisCompletion = null;
                    cts.Dispose();
                }
            }
        });
    }

    private Task _analysisWork = Task.CompletedTask;

    private sealed record AnalysisInput(long TextRevision, MarkdownProfile Profile, int Length, int? StartingWords, string? StartingText,
        bool VerifyContent, Func<string> Text);

    private AnalysisInput CaptureAnalysisInput() =>
        new(Session.TextRevision, Profile, Session.Buffer.Length, _startingWords, _startingText, Session.NeedsContentVerification, Session.Buffer.CaptureTextSnapshot());

    private void PublishContentVerification(long textRevision, string contentHash)
    {
        void Apply()
        {
            if (!_disposed) Session.CompleteContentVerification(textRevision, contentHash);
        }

        if (_context is null) Apply();
        else _context.Post(_ => Apply(), null);
    }

    private async Task<AnalysisInput?> CaptureAnalysisInputAsync(long generation, CancellationToken token)
    {
        var completion = new TaskCompletionSource<AnalysisInput?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => completion.TrySetCanceled(token));
        _context!.Post(_ =>
        {
            if (_disposed || generation != _analysisGeneration || token.IsCancellationRequested)
            {
                completion.TrySetResult(null);
                return;
            }

            try { completion.TrySetResult(CaptureAnalysisInput()); }
            catch (Exception ex) { completion.TrySetException(ex); }
        }, null);
        return await completion.Task.ConfigureAwait(false);
    }

    private void CancelAnalysis()
    {
        lock (_analysisGate)
        {
            _analysisCts?.Cancel();
            _analysisCts = null;
            _sharedAnalysisCompletion?.TrySetResult(null);
            _sharedAnalysisCompletion = null;
        }
    }

    private void Publish(MarkdownAnalysis result, long textRevision, long generation, int startingWords)
    {
        void Apply()
        {
            if (_disposed || generation != _analysisGeneration || Session.TextRevision != textRevision
                || Profile != result.Profile)
            {
                return;
            }

            _publishedTextRevision = textRevision;
            AnalysisRevision = Session.Revision;
            if (_startingWords is null)
            {
                _startingWords = startingWords;
                _startingText = null;
            }
            Analysis = result;
            AnalysisError = null;
            IsAnalysisPending = false;
            OnPropertyChanged(nameof(WordsWrittenThisSession));
            AnalysisChanged?.Invoke(this, EventArgs.Empty);
        }

        if (_context is null)
        {
            Apply();
        }
        else
        {
            _context.Post(_ => Apply(), null);
        }
    }

    private void PublishAnalysisError(long generation, Exception error)
    {
        void Apply()
        {
            if (_disposed || generation != _analysisGeneration) return;
            _publishedTextRevision = -1;
            AnalysisRevision = -1;
            Analysis = null;
            IsAnalysisPending = false;
            AnalysisError = $"Analysis could not finish ({error.GetType().Name}). Your source is unchanged.";
        }

        if (_context is null) Apply();
        else _context.Post(_ => Apply(), null);
    }
}

internal static class WhitespaceEdits
{
    public static IEnumerable<TextEdit> TrimTrailing(string text, IReadOnlyList<SourceRange> protectedRanges)
    {
        var lineStart = 0;
        var protectedIndex = 0;
        while (lineStart <= text.Length)
        {
            var end = lineStart;
            while (end < text.Length && text[end] is not ('\r' or '\n'))
            {
                end++;
            }

            var trimmed = end;
            while (trimmed > lineStart && text[trimmed - 1] is ' ' or '\t')
            {
                trimmed--;
            }

            // Two or more trailing spaces before more text are a Markdown hard line break. Keep exactly two so the break survives.
            var removable = end - trimmed;
            var trailingSpaces = 0;
            while (trailingSpaces < removable && text[end - trailingSpaces - 1] == ' ') trailingSpaces++;
            var keep = trailingSpaces >= 2 && end < text.Length
                && (removable == 2 || (trimmed > lineStart && NextLineHasText(text, end))) ? 2 : 0;
            while (protectedIndex < protectedRanges.Count && protectedRanges[protectedIndex].End <= lineStart)
                protectedIndex++;
            var isProtected = protectedIndex < protectedRanges.Count
                && protectedRanges[protectedIndex].Intersects(new SourceRange(lineStart, end));
            if (!isProtected && removable > keep)
            {
                yield return TextEdit.Delete(trimmed, removable - keep);
            }

            if (end >= text.Length)
            {
                yield break;
            }

            lineStart = end + (text[end] == '\r' && end + 1 < text.Length && text[end + 1] == '\n' ? 2 : 1);
        }
    }

    private static bool NextLineHasText(string text, int lineEnd)
    {
        var index = lineEnd + (text[lineEnd] == '\r' && lineEnd + 1 < text.Length && text[lineEnd + 1] == '\n' ? 2 : 1);
        for (; index < text.Length && text[index] is not ('\r' or '\n'); index++)
            if (text[index] is not (' ' or '\t')) return true;
        return false;
    }

    public static IReadOnlyList<TextEdit> Normalize(List<TextEdit> edits, int length)
    {
        var ordered = edits.OrderBy(e => e.Start).ThenBy(e => e.Length).ToList();
        var result = new List<TextEdit>();
        var cursor = 0;
        foreach (var edit in ordered)
        {
            if (edit.Start < cursor || edit.End > length)
            {
                continue;
            }

            result.Add(edit);
            cursor = edit.End;
        }

        return result;
    }
}
