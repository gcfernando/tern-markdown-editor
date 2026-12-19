using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Tern.Rendering.Mathematics;

namespace Tern.PreviewView;

/// <summary>Draws a parsed formula natively with <see cref="FormattedText"/> and geometry.</summary>
internal sealed class MathControl : Control
{
    public static readonly StyledProperty<double> MathFontSizeProperty =
        AvaloniaProperty.Register<MathControl, double>(nameof(MathFontSize), 18);

    private MathResult? _result;
    private MathBox? _box;
    private IResourceHost? _resourceHost;
    internal bool TrackGroups { get; init; }
    internal MathNode? SelectedGroup { get; set; }
    internal IBrush? SelectionBrush { get; set; }
    private readonly List<(MathNode Node, Rect Bounds)> _groups = [];
    internal MathNode? GroupAt(Point point) =>
        _groups.LastOrDefault(g => g.Bounds.Contains(point)).Node;

    private void RecordGroup(MathNode node, Rect bounds) => _groups.Add((node, bounds));

    static MathControl()
    {
        AffectsMeasure<MathControl>(MathFontSizeProperty);
        AffectsRender<MathControl>(MathFontSizeProperty);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != MathFontSizeProperty && change.Property != HorizontalAlignmentProperty) return;
        _box = null;
        _groups.Clear();
        InvalidateMeasure();
        InvalidateVisual();
    }

    public double MathFontSize
    {
        get => GetValue(MathFontSizeProperty);
        set => SetValue(MathFontSizeProperty, value);
    }

    /// <summary>The formula to draw. A result with <see cref="MathResult.IsError"/> draws nothing.</summary>
    public MathResult? Result
    {
        get => _result;
        set
        {
            _result = value;
            _groups.Clear();
            _box = null;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>Size of the laid out formula without padding.</summary>
    public Size ContentSize
    {
        get
        {
            var box = EnsureBox();
            return box is null ? default : new Size(box.Width, box.Height);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var box = EnsureBox();
        var padding = TrackGroups ? 5 : 2;
        return box is null ? default : new Size(Math.Ceiling(box.Width) + 2 * padding, Math.Ceiling(box.Height) + 2 * padding);
    }

    public override void Render(DrawingContext context)
    {
        var box = EnsureBox();
        if (box is null)
        {
            return;
        }

        var paint = new MathPaint(PreviewTheme.Resolve(this, PreviewKeys.Foreground));
        _groups.Clear();
        var padding = TrackGroups ? 5 : 2;
        box.Draw(context, new Point(padding, padding + box.Ascent), paint);
        if (SelectedGroup is not null)
            foreach (var group in _groups)
                if (ReferenceEquals(group.Node, SelectedGroup))
                {
                    var accent = SelectionBrush ?? paint.Brush;
                    using (context.PushOpacity(.13))
                        context.DrawRectangle(accent, null, group.Bounds.Inflate(3), 3, 3);
                    context.DrawRectangle(null, new Pen(accent, 1), group.Bounds.Inflate(3), 3, 3);
                }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _resourceHost = this;
        _resourceHost.ResourcesChanged += OnResourcesChanged;
        ActualThemeVariantChanged += OnThemeChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_resourceHost is not null)
        {
            _resourceHost.ResourcesChanged -= OnResourcesChanged;
            _resourceHost = null;
        }

        ActualThemeVariantChanged -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private MathBox? EnsureBox()
    {
        if (_box is null && _result is { IsError: false, Root: { } root })
        {
            _box = MathLayout.Build(root, MathFontSize, TrackGroups ? RecordGroup : null, HorizontalAlignment);
        }

        return _box;
    }

    private void OnResourcesChanged(object? sender, ResourcesChangedEventArgs e) => InvalidateVisual();

    private void OnThemeChanged(object? sender, EventArgs e) => InvalidateVisual();
}
