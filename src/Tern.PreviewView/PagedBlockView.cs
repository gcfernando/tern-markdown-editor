using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.Rendering.Preview;

namespace Tern.PreviewView;

/// <summary>A bounded, explicitly navigable portion of a large semantic block.</summary>
internal sealed class PagedBlockView : Border
{
    internal const int Threshold = 64;
    internal const int MaximumPageSize = 32;
    private const int MaximumSearchParts = 4;

    private readonly string _kind;
    private readonly int _count;
    private readonly Func<int> _pageSizeProvider;
    private int _pageSize;
    private readonly int _baseLine;
    private readonly int _relativeStartLine;
    private readonly int _relativeEndLine;
    private readonly int _relativeStartOffset;
    private readonly int _sourceLength;
    private readonly int _baseOffset;
    private readonly bool _navigateByOffset;
    private readonly Func<int, int, bool>? _canCombine;
    private readonly Func<int, SourceLocation> _sourceAt;
    private readonly Func<int, int, Control> _buildPage;
    private readonly TextBlock _label;
    private readonly TextBlock _message;
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Button _previousBottom;
    private readonly Button _nextBottom;
    private readonly ContentControl _content;
    private PreviewView? _preview;
    private bool _resizeQueued;
    private int? _requestedIndex;
    private int _page = -1;
    private int _visibleCount;

    public PagedBlockView(string kind, SourceLocation source, int baseLine, int baseOffset,
        int count, Func<int> pageSize, Func<int, SourceLocation> sourceAt, Func<int, int, Control> buildPage,
        bool navigateByOffset = false, Func<int, int, bool>? canCombine = null)
    {
        _kind = kind;
        _count = count;
        _pageSizeProvider = pageSize;
        _pageSize = Math.Clamp(pageSize(), 1, MaximumPageSize);
        _baseLine = baseLine;
        _relativeStartLine = source.StartLine - baseLine;
        _relativeEndLine = source.EndLine - baseLine;
        _relativeStartOffset = source.StartOffset - baseOffset;
        _sourceLength = source.EndOffset - source.StartOffset;
        _baseOffset = baseOffset;
        _navigateByOffset = navigateByOffset;
        _canCombine = canCombine;
        _sourceAt = sourceAt;
        _buildPage = buildPage;

        _label = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
        PreviewTheme.Bind(_label, TextBlock.ForegroundProperty, PreviewKeys.Foreground);
        AutomationProperties.SetLiveSetting(_label, AutomationLiveSetting.Polite);
        _message = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
        PreviewTheme.Bind(_message, TextBlock.ForegroundProperty, PreviewKeys.Muted);
        AutomationProperties.SetLiveSetting(_message, AutomationLiveSetting.Polite);
        _previous = Button("Previous", $"Previous {kind} part");
        _next = Button("Next", $"Next {kind} part");
        _previousBottom = Button("Previous", $"Previous {kind} part from bottom");
        _nextBottom = Button("Next", $"Next {kind} part from bottom");
        var sourceButton = Button("Edit source", $"Edit complete {kind} source");
        var copyButton = Button("Copy all source", $"Copy complete {kind} source");
        _previous.Click += (_, _) => MovePage(_page - 1, forward: false);
        _next.Click += (_, _) => MovePage(NextPage(), forward: true);
        _previousBottom.Click += (_, _) => MovePage(_page - 1, forward: false);
        _nextBottom.Click += (_, _) => MovePage(NextPage(), forward: true);
        sourceButton.Click += (_, _) => sourceButton.FindAncestorOfType<PreviewView>()?.RequestSourceEdit(sourceButton);
        copyButton.Click += (_, _) =>
        {
            var preview = copyButton.FindAncestorOfType<PreviewView>();
            _message.Text = preview?.RequestSourceCopy(copyButton, _relativeStartOffset, _sourceLength) == true
                ? "Copy requested; see the status message."
                : "Copy is unavailable here. Open Source to copy the complete block.";
        };

        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(_previous);
        actions.Children.Add(_next);
        actions.Children.Add(sourceButton);
        actions.Children.Add(copyButton);
        _content = new ContentControl();
        var bottom = new WrapPanel { Orientation = Orientation.Horizontal, Children = { _previousBottom, _nextBottom } };
        Child = new StackPanel { Spacing = 6, Children = { _label, actions, _message, _content, bottom } };
        AutomationProperties.SetName(this, $"Large {kind}, shown in parts");
        SetPage(0);
    }

    internal int FirstIndex => _page * _pageSize;
    internal int VisibleCount => _visibleCount;
    internal int PageSize => _pageSize;

    internal bool ShowSourceLine(int relativeLine)
    {
        if (relativeLine < _relativeStartLine || relativeLine > _relativeEndLine) return false;
        var index = _navigateByOffset ? FirstIndexForLine(relativeLine) : IndexForLine(relativeLine);
        _requestedIndex = index;
        return SetPage(index / _pageSize);
    }

    internal bool ShowSourceOffset(int relativeOffset) => ShowSourceRange(relativeOffset, 1, out _);

    internal bool ShowSourceRange(int relativeOffset, int length, out bool fullyAvailable)
    {
        fullyAvailable = true;
        if (!_navigateByOffset || relativeOffset < _relativeStartOffset
            || relativeOffset >= (long)_relativeStartOffset + _sourceLength || length <= 0) return false;

        var index = IndexForOffset(_baseOffset + relativeOffset);
        var sourceEnd = (long)_relativeStartOffset + _sourceLength;
        var requestedEnd = (long)relativeOffset + length;
        var lastOffset = (int)Math.Min(requestedEnd - 1, sourceEnd - 1);
        var lastIndex = IndexForOffset(_baseOffset + lastOffset);
        var page = index / _pageSize;
        var first = page * _pageSize;
        var count = Math.Min(_count - first, Math.Max(_pageSize, lastIndex - first + 1));
        _requestedIndex = index;
        if (requestedEnd > sourceEnd || count > MaximumSearchParts
            || (_canCombine is not null && !_canCombine(first, count)))
        {
            fullyAvailable = false;
            return SetPage(page);
        }
        return SetPage(page, count);
    }

    private int IndexForOffset(int absoluteOffset)
    {
        var low = 0;
        var high = _count - 1;
        while (low < high)
        {
            var middle = low + ((high - low + 1) / 2);
            if (_sourceAt(middle).StartOffset <= absoluteOffset) low = middle;
            else high = middle - 1;
        }
        return low;
    }

    private int IndexForLine(int relativeLine)
    {
        var low = 0;
        var high = _count - 1;
        while (low < high)
        {
            var middle = low + ((high - low + 1) / 2);
            if (_sourceAt(middle).StartLine - _baseLine <= relativeLine) low = middle;
            else high = middle - 1;
        }

        return low;
    }

    private int FirstIndexForLine(int relativeLine)
    {
        var low = 0;
        var high = _count - 1;
        while (low < high)
        {
            var middle = low + ((high - low) / 2);
            if (_sourceAt(middle).EndLine - _baseLine < relativeLine) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    internal int SourceLineAt(double localY)
    {
        var firstLine = _sourceAt(FirstIndex).StartLine - _baseLine;
        var lastLine = _sourceAt(FirstIndex + VisibleCount - 1).EndLine - _baseLine;
        var line = firstLine;
        var bestY = double.NegativeInfinity;
        foreach (var control in _content.GetVisualDescendants().OfType<Control>())
        {
            var candidate = control.GetValue(BlockFactory.RelativeLineProperty);
            if (candidate < firstLine || candidate > lastLine
                || control.TranslatePoint(default, this) is not { } point
                || point.Y > localY + 1 || point.Y < bestY) continue;
            bestY = point.Y;
            line = candidate;
        }
        return line;
    }

    private static Button Button(string text, string name)
    {
        var button = new Button { Content = text, Margin = new Thickness(0, 0, 6, 4), MinHeight = 32 };
        AutomationProperties.SetName(button, name);
        return button;
    }

    private int NextPage() => _page + Math.Max(1, (VisibleCount + _pageSize - 1) / _pageSize);

    private void MovePage(int page, bool forward)
    {
        _requestedIndex = null;
        if (!SetPage(page)) return;
        Dispatcher.UIThread.Post(() =>
        {
            var focus = forward ? (_next.IsEnabled ? _next : _previous) : (_previous.IsEnabled ? _previous : _next);
            focus.Focus();
            focus.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _preview = this.FindAncestorOfType<PreviewView>();
        if (_preview is not null) _preview.Scroller.SizeChanged += OnViewportSizeChanged;
        QueueResize();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_preview is not null) _preview.Scroller.SizeChanged -= OnViewportSizeChanged;
        _preview = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnViewportSizeChanged(object? sender, SizeChangedEventArgs e) => QueueResize();

    private void QueueResize()
    {
        if (_resizeQueued) return;
        _resizeQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _resizeQueued = false;
            if (_preview is null) return;
            var nextSize = Math.Clamp(_pageSizeProvider(), 1, MaximumPageSize);
            if (nextSize == _pageSize) return;
            var index = _requestedIndex ?? FirstIndex;
            if (this.FindAncestorOfType<BlockHost>() is { } host)
            {
                var line = _preview.TopSourceLine - host.Slot.Node.Source.StartLine;
                var first = _sourceAt(FirstIndex).StartLine - _baseLine;
                var last = _sourceAt(FirstIndex + VisibleCount - 1).EndLine - _baseLine;
                if (line >= first && line <= last) index = IndexForLine(line);
            }
            _pageSize = nextSize;
            _page = -1;
            SetPage(index / _pageSize);
        }, DispatcherPriority.Background);
    }

    private bool SetPage(int page, int? visibleCount = null)
    {
        page = Math.Clamp(page, 0, (_count - 1) / _pageSize);
        var first = page * _pageSize;
        var count = Math.Min(visibleCount ?? _pageSize, _count - first);
        if (_page == page && _visibleCount == count) return false;
        _page = page;
        _visibleCount = count;
        _label.Text = $"Large {_kind}: showing {first + 1:N0}-{first + count:N0} of {_count:N0}.";
        _message.Text = "Only this part is rendered. Find and source navigation can open other parts.";
        _previous.IsEnabled = first > 0;
        _next.IsEnabled = first + count < _count;
        _previousBottom.IsEnabled = _previous.IsEnabled;
        _nextBottom.IsEnabled = _next.IsEnabled;
        _content.Content = _buildPage(first, count);
        return true;
    }
}
