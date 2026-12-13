using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Rendering;

namespace Tern.Desktop.Editing;

internal sealed record SourceDecoration(int Offset, int Length, int Line, Func<Control> Create)
{
    private WeakReference<Control>? _element;

    public Control Element
    {
        get
        {
            if (_element?.TryGetTarget(out var current) == true) return current;
            var element = Create();
            _element = new WeakReference<Control>(element);
            // TextEditor redirects every bubbled GotFocus to its text area, including focus
            // originating on an inline task/image action. Keep focus on the inline control.
            element.GotFocus += (_, e) => e.Handled = true;
            var attachmentVersion = 0;
            element.AttachedToVisualTree += (_, _) => attachmentVersion++;
            element.DetachedFromVisualTree += (_, _) =>
            {
                var version = ++attachmentVersion;
                Dispatcher.UIThread.Post(() =>
                {
                    if (version != attachmentVersion || element.IsAttachedToVisualTree()) return;
                    if (_element?.TryGetTarget(out var target) == true && ReferenceEquals(target, element)) _element = null;
                    // AvaloniaEdit removes inline visuals without clearing their logical parent;
                    // Avalonia's inheritance-child list otherwise retains every visited control.
                    if (element.Parent is TextView) ((ISetLogicalParent)element).SetParent(null);
                    if (element is IDisposable disposable) disposable.Dispose();
                }, DispatcherPriority.Background);
            };
            return element;
        }
    }
}

internal sealed class HybridSourceGenerator : VisualLineElementGenerator
{
    private SourceDecoration[] _items = [];
    private Func<bool> _isCurrent = () => false;
    public int CaretLine { get; set; }

    public void SetContent(IEnumerable<SourceDecoration> items, Func<bool> isCurrent)
    {
        _items = items.OrderBy(item => item.Offset).ToArray();
        _isCurrent = isCurrent;
    }

    public override int GetFirstInterestedOffset(int startOffset)
    {
        if (!_isCurrent()) return -1;
        var low = LowerBound(startOffset);
        for (var i = low; i < _items.Length; i++)
        {
            var item = _items[i];
            if (item.Offset > CurrentContext.VisualLine.LastDocumentLine.EndOffset) break;
            if (item.Line != CaretLine) return item.Offset;
        }
        return -1;
    }

    public override VisualLineElement? ConstructElement(int offset)
    {
        if (!_isCurrent()) return null;
        var index = LowerBound(offset);
        if (index >= _items.Length || _items[index].Offset != offset) return null;
        var item = _items[index];
        return new InlineObjectElement(item.Length, item.Element);
    }

    private int LowerBound(int offset)
    {
        var low = 0;
        var high = _items.Length;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (_items[middle].Offset < offset) low = middle + 1; else high = middle;
        }
        return low;
    }
}
