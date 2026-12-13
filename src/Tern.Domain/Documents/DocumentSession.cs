using Tern.Domain.Text;

namespace Tern.Domain.Documents;

/// <summary>
/// Tracks revisions, dirty state and the disk baseline for one open document.
/// Viewing or switching modes never touches the session; only real edits advance <see cref="Revision"/>.
/// Not thread-safe: use from the UI thread and pass <see cref="DocumentSnapshot"/> values to background work.
/// </summary>
public sealed class DocumentSession
{
    private const int ImmediateComparisonLimit = 32 * 1024;
    private IDocumentBuffer _buffer;
    private DocumentSnapshot? _cachedSnapshot;
    private string _savedHash;
    private int _savedLength;
    private string? _smallSavedText;
    private bool? _textMatchesSaved = true;
    private TextFileFormat _savedFormat;

    public DocumentSession(string? filePath, string text, TextFileFormat format, DiskBaseline? baseline, bool isReadOnly = false,
        bool isContentPending = false)
    {
        if (isContentPending && (filePath is null || text.Length != 0 || baseline is not null))
            throw new ArgumentException("A pending document must have a path and no loaded content or baseline.");
        FilePath = filePath;
        Format = format;
        Baseline = baseline;
        IsContentPending = isContentPending;
        IsReadOnly = isReadOnly || isContentPending;
        _savedHash = ContentHasher.Hash(text);
        _savedLength = text.Length;
        _smallSavedText = SmallText(text);
        _savedFormat = format;
        _buffer = new StringDocumentBuffer(text);
        _buffer.Changed += OnBufferChanged;
    }

    public Guid Id { get; } = Guid.NewGuid();

    public string? FilePath { get; private set; }

    public TextFileFormat Format { get; private set; }

    public DiskBaseline? Baseline { get; private set; }

    public bool IsReadOnly { get; private set; }

    /// <summary>The saved tab has a path, but its file content has not been loaded yet.</summary>
    public bool IsContentPending { get; private set; }

    public long Revision { get; private set; }

    /// <summary>Changes only when the buffer's text changes, not for format or other metadata.</summary>
    public long TextRevision { get; private set; }

    public long SavedRevision { get; private set; }

    public bool IsDirty => Format != _savedFormat || _buffer.Length != _savedLength || _textMatchesSaved != true;

    /// <summary>Whether equal-length text still needs an exact background comparison with the saved version.</summary>
    public bool NeedsContentVerification => _textMatchesSaved is null && _buffer.Length == _savedLength;

    /// <summary>True when the file has a path on disk; untitled documents must go through Save As.</summary>
    public bool HasFile => FilePath is not null;

    public string DisplayName => FilePath is null ? _draftName : Path.GetFileName(FilePath);
    public bool HasExplicitDraftName { get; private set; }
    private string _draftName = "New document";
    public void SetDraftName(string name)
    {
        if (HasFile) throw new InvalidOperationException("A saved document must be renamed on disk.");
        _draftName = name;
        HasExplicitDraftName = true;
        RaiseStateChanged();
    }
    public void UpdateFilePath(string path)
    {
        if (!HasFile) throw new InvalidOperationException("Use Save As for a new document.");
        FilePath = Path.GetFullPath(path);
        RaiseStateChanged();
    }

    public event EventHandler? StateChanged;

    /// <summary>
    /// A subscriber accepts responsibility for verifying equal-length text asynchronously and calling
    /// <see cref="CompleteContentVerification"/>. Without a subscriber, verification is synchronous.
    /// </summary>
    public event EventHandler? ContentVerificationRequested;

    /// <summary>Raised when a <see cref="StateChanged"/> subscriber threw. The exception is reported, not rethrown.</summary>
    public event EventHandler<Exception>? ListenerFailed;

    public IDocumentBuffer Buffer
    {
        get
        {
            EnsureContentAvailable();
            return _buffer;
        }
    }

    /// <summary>Swaps the in-memory buffer for the editor's buffer, carrying the current text across.</summary>
    public void AttachBuffer(IDocumentBuffer buffer)
    {
        EnsureContentAvailable();
        ArgumentNullException.ThrowIfNull(buffer);
        var originalText = _buffer.GetText();
        var replacementText = buffer.GetText();
        var textChanged = !string.Equals(originalText, replacementText, StringComparison.Ordinal);
        _buffer.Changed -= OnBufferChanged;
        _buffer = buffer;
        _buffer.Changed += OnBufferChanged;
        _cachedSnapshot = null;
        if (textChanged)
        {
            Revision++;
            TextRevision++;
            UpdateTextMatch();
            RaiseStateChanged();
            RequestContentVerification();
        }
    }

    public bool IsCurrent(long revision) => revision == Revision;

    public DocumentSnapshot GetSnapshot()
    {
        EnsureContentAvailable();
        if (_cachedSnapshot is { } cached && cached.Revision == Revision)
        {
            return cached;
        }

        _cachedSnapshot = new DocumentSnapshot(Revision, _buffer.GetText());
        return _cachedSnapshot;
    }

    public void ApplyEdits(IReadOnlyList<TextEdit> edits)
    {
        EnsureContentAvailable();
        if (IsReadOnly)
        {
            throw new InvalidOperationException("The document is read-only.");
        }

        _buffer.Apply(edits);
    }

    /// <summary>
    /// Records a successful save of <paramref name="saved"/>. Edits made after that snapshot keep the
    /// document dirty, so the newer recovery data must be retained.
    /// </summary>
    public void MarkSaved(DocumentSnapshot saved, TextFileFormat format, DiskBaseline baseline, string? newPath = null)
    {
        EnsureContentAvailable();
        SavedRevision = saved.Revision;
        _savedHash = saved.ContentHash;
        _savedLength = saved.Text.Length;
        _smallSavedText = SmallText(saved.Text);
        _savedFormat = format;
        _textMatchesSaved = string.Equals(GetSnapshot().Text, saved.Text, StringComparison.Ordinal);
        // A later format conversion belongs to the newer revision, just like later text edits.
        if (Revision == saved.Revision)
        {
            Format = format;
        }
        Baseline = baseline;
        if (newPath is not null)
        {
            FilePath = newPath;
        }

        RaiseStateChanged();
    }

    /// <summary>Records that disk content changed without altering the buffer (for example a user keeps their copy).</summary>
    public void UpdateBaseline(DiskBaseline? baseline)
    {
        EnsureContentAvailable();
        Baseline = baseline;
        RaiseStateChanged();
    }

    /// <summary>
    /// Changes how the document will be written (encoding, BOM, line-ending convention). The text on disk
    /// would differ after the next save, so this counts as a modification.
    /// </summary>
    public void ChangeFormat(TextFileFormat format)
    {
        EnsureContentAvailable();
        if (format == Format)
        {
            return;
        }

        Format = format;
        Revision++;
        _cachedSnapshot = null;
        RaiseStateChanged();
    }

    public void SetReadOnly(bool readOnly)
    {
        EnsureContentAvailable();
        IsReadOnly = readOnly;
        RaiseStateChanged();
    }

    /// <summary>Replaces the whole buffer with freshly loaded disk content and marks it clean.</summary>
    public void ReplaceWithDiskContent(string text, TextFileFormat format, DiskBaseline baseline)
    {
        EnsureContentAvailable();
        Format = format;
        Baseline = baseline;
        _buffer.Apply([new TextEdit(0, _buffer.GetText().Length, text)]);
        SavedRevision = Revision;
        _savedHash = ContentHasher.Hash(text);
        _savedLength = text.Length;
        _smallSavedText = SmallText(text);
        _savedFormat = format;
        _textMatchesSaved = true;
        RaiseStateChanged();
    }

    /// <summary>Installs the first verified disk read without exposing an empty placeholder as document text.</summary>
    public void MaterializePendingContent(string text, TextFileFormat format, DiskBaseline baseline, bool isReadOnly)
    {
        if (!IsContentPending) throw new InvalidOperationException("The document already has content.");
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(baseline);
        _buffer.Changed -= OnBufferChanged;
        _buffer = new StringDocumentBuffer(text);
        _buffer.Changed += OnBufferChanged;
        _cachedSnapshot = null;
        Format = format;
        Baseline = baseline;
        _savedHash = ContentHasher.Hash(text);
        _savedLength = text.Length;
        _smallSavedText = SmallText(text);
        _savedFormat = format;
        _textMatchesSaved = true;
        IsReadOnly = isReadOnly;
        IsContentPending = false;
        RaiseStateChanged();
    }

    /// <summary>Releases only an unmodified, never-edited restored document; callers retain its disk identity separately.</summary>
    public void DeferUneditedContent()
    {
        EnsureContentAvailable();
        if (FilePath is null || Baseline is null || IsDirty || Revision != 0)
            throw new InvalidOperationException("Only a clean, never-edited file can be deferred.");
        _buffer.Changed -= OnBufferChanged;
        _buffer = new StringDocumentBuffer(string.Empty);
        _buffer.Changed += OnBufferChanged;
        _cachedSnapshot = null;
        Baseline = null;
        _savedHash = ContentHasher.Hash(string.Empty);
        _savedLength = 0;
        _smallSavedText = string.Empty;
        _savedFormat = Format;
        _textMatchesSaved = true;
        IsReadOnly = true;
        IsContentPending = true;
        RaiseStateChanged();
    }

    private void EnsureContentAvailable()
    {
        if (IsContentPending)
            throw new InvalidOperationException("The restored document has not been loaded.");
    }

    private void OnBufferChanged(object? sender, BufferChangedEventArgs e)
    {
        Revision++;
        TextRevision++;
        _cachedSnapshot = null;
        UpdateTextMatch();
        if (e.IsUndoRedo && !IsDirty)
            SavedRevision = Revision;

        RaiseStateChanged();
        RequestContentVerification();
    }

    private void UpdateTextMatch()
    {
        if (_buffer.Length != _savedLength)
            _textMatchesSaved = false;
        else if (_smallSavedText is { } saved)
            _textMatchesSaved = string.Equals(_buffer.GetText(), saved, StringComparison.Ordinal);
        else if (ContentVerificationRequested is null)
            _textMatchesSaved = GetSnapshot().ContentHash == _savedHash;
        else
            _textMatchesSaved = null;
    }

    private void RequestContentVerification()
    {
        if (!NeedsContentVerification) return;
        if (ContentVerificationRequested is not { } handlers)
        {
            var wasDirty = IsDirty;
            _textMatchesSaved = GetSnapshot().ContentHash == _savedHash;
            if (wasDirty != IsDirty) RaiseStateChanged();
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler>())
        {
            try { handler(this, EventArgs.Empty); }
            catch (Exception ex) { ReportListenerFailure(ex); }
        }
    }

    /// <summary>
    /// Accepts the hash of an immutable text snapshot only while that text revision remains current.
    /// Call on the session's owning context; unknown or stale text must remain dirty.
    /// </summary>
    public void CompleteContentVerification(long textRevision, string contentHash)
    {
        if (textRevision != TextRevision || !NeedsContentVerification) return;
        var wasDirty = IsDirty;
        _textMatchesSaved = string.Equals(contentHash, _savedHash, StringComparison.Ordinal);
        if (wasDirty != IsDirty)
        {
            if (!IsDirty) SavedRevision = Revision;
            RaiseStateChanged();
        }
    }

    private static string? SmallText(string text) => text.Length <= ImmediateComparisonLimit ? text : null;

    /// <summary>
    /// Raises <see cref="StateChanged"/> to each subscriber separately. A failing listener is reported through
    /// <see cref="ListenerFailed"/> and never prevents the others, or the operation that changed state, from completing.
    /// </summary>
    private void RaiseStateChanged()
    {
        if (StateChanged is not { } handlers) return;
        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler>())
        {
            try { handler(this, EventArgs.Empty); }
            catch (Exception ex)
            {
                ReportListenerFailure(ex);
            }
        }
    }

    private void ReportListenerFailure(Exception ex)
    {
        if (ListenerFailed is { } report) report.Invoke(this, ex);
        else System.Diagnostics.Trace.TraceError("DocumentSession listener failed: " + ex.GetType().Name);
    }
}
