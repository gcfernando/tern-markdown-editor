using AvaloniaEdit.Document;
using Tern.Domain.Documents;
using Tern.Domain.Text;

namespace Tern.Desktop.Editing;

/// <summary>
/// Exposes an AvaloniaEdit <see cref="TextDocument"/> as the session's <see cref="IDocumentBuffer"/>.
/// The editor document is created only when it is displayed or edited; undo and redo are routed through
/// this buffer so the session can distinguish them from typing.
/// </summary>
public sealed class AvaloniaDocumentBuffer : IDocumentBuffer
{
    internal const int MaximumWrappedLineLength = 4_096;
    private bool _undoRedoInProgress;
    private string? _initialText;
    private TextDocument? _document;
    private readonly HashSet<DocumentLine> _longLines = [];
    private bool _hasLongLines;

    public AvaloniaDocumentBuffer(string text) => _initialText = text;

    public event EventHandler<BufferChangedEventArgs>? Changed;

    internal event EventHandler? LongLineStateChanged;

    internal bool HasLongLines
    {
        get { _ = Document; return _hasLongLines; }
    }

    public TextDocument Document
    {
        get
        {
            if (_document is not null) return _document;
            var document = new TextDocument(_initialText ?? throw new InvalidOperationException("The editor buffer has no initial text."));
            document.UndoStack.ClearAll();
            if (document.TextLength > MaximumWrappedLineLength)
                foreach (var line in document.Lines)
                    if (line.Length > MaximumWrappedLineLength) _longLines.Add(line);
            _hasLongLines = _longLines.Count > 0;
            document.Changing += OnDocumentChanging;
            document.Changed += OnDocumentChanged;
            document.TextChanged += OnTextChanged;
            _document = document;
            _initialText = null;
            return document;
        }
    }

    internal bool IsMaterialized => _document is not null;

    public string GetText() => _document?.Text ?? _initialText ?? throw new InvalidOperationException("The editor buffer has no text.");

    public int Length => _document?.TextLength ?? _initialText?.Length ?? throw new InvalidOperationException("The editor buffer has no text.");

    public Func<string> CaptureTextSnapshot()
    {
        if (_document is null)
        {
            var text = _initialText ?? throw new InvalidOperationException("The editor buffer has no text.");
            return () => text;
        }
        var snapshot = _document.CreateSnapshot();
        return () => snapshot.Text;
    }

    public void Apply(IReadOnlyList<TextEdit> edits)
    {
        if (edits.Count == 0)
        {
            return;
        }

        // Edits are expressed against the original text, so applying from the end keeps earlier offsets valid.
        var ordered = edits.OrderByDescending(e => e.Start).ToList();
        Document.UndoStack.StartUndoGroup();
        Document.BeginUpdate();
        try
        {
            foreach (var edit in ordered)
            {
                Document.Replace(edit.Start, edit.Length, edit.NewText);
            }
        }
        finally
        {
            Document.EndUpdate();
            Document.UndoStack.EndUndoGroup();
        }
    }

    public bool Undo() => _document is { } document && RunHistory(document.UndoStack.CanUndo, document.UndoStack.Undo);

    public bool Redo() => _document is { } document && RunHistory(document.UndoStack.CanRedo, document.UndoStack.Redo);

    private bool RunHistory(bool possible, Action step)
    {
        if (!possible)
        {
            return false;
        }

        _undoRedoInProgress = true;
        try
        {
            step();
        }
        finally
        {
            _undoRedoInProgress = false;
        }

        return true;
    }

    private void OnTextChanged(object? sender, EventArgs e) =>
        Changed?.Invoke(this, new BufferChangedEventArgs(_undoRedoInProgress));

    private void OnDocumentChanging(object? sender, DocumentChangeEventArgs e)
    {
        if (sender is not TextDocument document || _longLines.Count == 0) return;
        var first = document.GetLineByOffset(e.Offset);
        var last = document.GetLineByOffset(e.Offset + e.RemovalLength);
        for (var line = first; line is not null; line = line.NextLine)
        {
            _longLines.Remove(line);
            if (ReferenceEquals(line, last)) break;
        }
    }

    private void OnDocumentChanged(object? sender, DocumentChangeEventArgs e)
    {
        if (sender is not TextDocument document) return;
        var first = document.GetLineByOffset(e.Offset);
        var last = document.GetLineByOffset(e.Offset + e.InsertionLength);
        for (var line = first; line is not null; line = line.NextLine)
        {
            if (line.Length > MaximumWrappedLineLength) _longLines.Add(line);
            if (ReferenceEquals(line, last)) break;
        }
        var hasLongLines = _longLines.Count > 0;
        if (hasLongLines == _hasLongLines) return;
        _hasLongLines = hasLongLines;
        LongLineStateChanged?.Invoke(this, EventArgs.Empty);
    }
}
