using System.Globalization;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace Tern.PreviewView;

/// <summary>A bounded, non-interactive SVG image reader. It never resolves a URI or executes document code.</summary>
internal static partial class SafeSvgImage
{
    private const int MaxBytes = 1024 * 1024;
    private const int MaxNodes = 10_000;
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string EmbeddedSvgPrefix = "data:image/svg+xml;base64,";

    public static bool TryCreate(byte[] data, out Control? control)
        => TryCreate(data, CancellationToken.None, out control);

    internal static bool TryCreate(byte[] data, CancellationToken cancellationToken, out Control? control)
    {
        control = null;
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var drawing = Parse(data, new Budget { CancellationToken = cancellationToken }, 0);
            control = new SvgControl(drawing);
            return true;
        }
        catch (Exception ex) when (ex is XmlException or FormatException or ArgumentException or InvalidOperationException or OverflowException or NotSupportedException)
        {
            return false;
        }
    }

    internal sealed record Definitions(
        IReadOnlyDictionary<string, XElement> Gradients,
        IReadOnlyDictionary<string, XElement> Clips,
        IReadOnlyDictionary<string, XElement> Filters);
    internal sealed record EmbeddedDocument(string Href, XElement Root, Definitions Definitions);
    internal sealed record Prepared(XElement Root, Definitions Definitions, int Bytes, int Nodes,
        IReadOnlyDictionary<XElement, EmbeddedDocument> EmbeddedDocuments,
        IReadOnlyDictionary<XElement, PreparedGeometry> Geometries);

    internal static Prepared? Prepare(byte[] data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var budget = new Budget { CancellationToken = cancellationToken };
            var root = ReadRoot(data, budget, 0, cancellationToken);
            var definitions = CollectDefinitions(root, cancellationToken);
            var embedded = new Dictionary<XElement, EmbeddedDocument>();
            PrepareEmbeddedImages(root, budget, 0, embedded, cancellationToken);
            var geometries = PrepareGeometries(root, definitions, embedded, cancellationToken);
            return new Prepared(root, definitions, budget.Bytes, budget.Nodes, embedded, geometries);
        }
        catch (Exception ex) when (ex is XmlException or FormatException or ArgumentException or InvalidOperationException or OverflowException or NotSupportedException)
        {
            return null;
        }
    }

    internal static bool TryCreate(Prepared prepared, CancellationToken cancellationToken, out Control? control)
    {
        control = null;
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var budget = new Budget { Bytes = prepared.Bytes, Nodes = prepared.Nodes, CancellationToken = cancellationToken };
            control = new SvgControl(ParseRoot(prepared.Root, budget, 0, prepared.EmbeddedDocuments,
                definitions: prepared.Definitions, geometries: prepared.Geometries));
            return true;
        }
        catch (Exception ex) when (ex is XmlException or FormatException or ArgumentException or InvalidOperationException or OverflowException or NotSupportedException)
        {
            return false;
        }
    }

    internal static IncrementalCreation? BeginCreation(Prepared prepared, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { return new IncrementalCreation(prepared, cancellationToken); }
        catch (Exception ex) when (ex is XmlException or FormatException or ArgumentException or InvalidOperationException or OverflowException or NotSupportedException)
        {
            return null;
        }
    }

    internal sealed class IncrementalCreation
    {
        private readonly BuildQueue _queue = new();
        private readonly Drawing _drawing;
        private readonly CancellationToken _cancellationToken;

        internal IncrementalCreation(Prepared prepared, CancellationToken cancellationToken)
        {
            _cancellationToken = cancellationToken;
            var budget = new Budget { Bytes = prepared.Bytes, Nodes = prepared.Nodes, CancellationToken = cancellationToken };
            _drawing = ParseRoot(prepared.Root, budget, 0, prepared.EmbeddedDocuments, _queue, prepared.Definitions, prepared.Geometries);
        }

        internal bool IsComplete { get; private set; }
        internal Control? Control { get; private set; }

        internal void Advance()
        {
            if (_cancellationToken.IsCancellationRequested)
            {
                _queue.Clear();
                _cancellationToken.ThrowIfCancellationRequested();
            }
            if (IsComplete) return;
            try
            {
                var started = Stopwatch.GetTimestamp();
                for (var processed = 0; processed < 64 && _queue.Count > 0; processed++)
                {
                    if (processed > 0 && Stopwatch.GetElapsedTime(started) >= TimeSpan.FromMilliseconds(4)) break;
                    _cancellationToken.ThrowIfCancellationRequested();
                    _queue.ProcessNext();
                }
                if (_queue.Count != 0) return;
                Control = new SvgControl(_drawing);
                IsComplete = true;
            }
            catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
            {
                _queue.Clear();
                throw;
            }
            catch (Exception ex) when (ex is XmlException or FormatException or ArgumentException or InvalidOperationException or OverflowException or NotSupportedException)
            {
                _queue.Clear();
                IsComplete = true;
            }
        }
    }

    private sealed class BuildQueue
    {
        private readonly Stack<(Func<bool> Advance, Action Dispose)> _pending = new();

        public int Count => _pending.Count;

        public void AddChildren(ParseContext context, XElement parent, Paint inherited, List<SvgNode> children)
        {
            AddElements(parent.Elements(), element =>
            {
                if (context.Read(element, inherited) is { } node) children.Add(node);
            });
        }

        public void AddDefinition(ParseContext context, XElement definition) =>
            AddElements(definition.DescendantsAndSelf(), context.ValidateDefinitionItem);

        public void AddClipShapes(ParseContext context, XElement definition, GeometryGroup geometry) =>
            AddElements(definition.Elements(), child => context.AddClipShape(child, geometry));

        private void AddElements(IEnumerable<XElement> elements, Action<XElement> process)
        {
            var iterator = elements.GetEnumerator();
            _pending.Push((() =>
            {
                if (iterator.MoveNext())
                {
                    process(iterator.Current);
                    return true;
                }
                return false;
            }, iterator.Dispose));
        }

        public void AddTextRuns(IEnumerator<bool> runs, Action complete)
        {
            _pending.Push((() =>
            {
                if (runs.MoveNext()) return true;
                complete();
                return false;
            }, runs.Dispose));
        }

        public void AddGeometry(StreamGeometry geometry, IReadOnlyList<PathOperation> operations, FillRule fillRule)
        {
            var context = geometry.Open();
            context.SetFillRule(fillRule);
            var index = 0;
            _pending.Push((() =>
            {
                if (index < operations.Count)
                {
                    operations[index++].Apply(context);
                    return true;
                }
                return false;
            }, context.Dispose));
        }

        public void ProcessNext()
        {
            while (_pending.TryPeek(out var work))
            {
                if (work.Advance()) return;
                _pending.Pop();
                work.Dispose();
            }
        }

        public void Clear()
        {
            while (_pending.TryPop(out var work)) work.Dispose();
        }
    }

    private sealed class Budget
    {
        public int Bytes;
        public int Nodes;
        public int Operations;
        public int TextCharacters;
        public CancellationToken CancellationToken;
    }

    private sealed record Drawing(double Width, double Height, SvgNode Root, string Name);

    private static Drawing Parse(byte[] data, Budget budget, int imageDepth)
        => ParseRoot(ReadRoot(data, budget, imageDepth, budget.CancellationToken), budget, imageDepth);

    private static void PrepareEmbeddedImages(XElement element, Budget budget, int imageDepth,
        Dictionary<XElement, EmbeddedDocument> embedded, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (element.Name.LocalName is "svg" or "g")
        {
            foreach (var child in element.Elements())
                PrepareEmbeddedImages(child, budget, imageDepth, embedded, cancellationToken);
        }
        else if (element.Name.LocalName == "image")
        {
            var href = EmbeddedHref(element);
            var root = ReadRoot(Convert.FromBase64String(href[EmbeddedSvgPrefix.Length..]), budget, imageDepth + 1, cancellationToken);
            embedded.Add(element, new EmbeddedDocument(href, root, CollectDefinitions(root, cancellationToken)));
            PrepareEmbeddedImages(root, budget, imageDepth + 1, embedded, cancellationToken);
        }
    }

    private static XElement ReadRoot(byte[] data, Budget budget, int imageDepth, CancellationToken cancellationToken)
    {
        if (imageDepth > 8 || data.Length == 0 || data.Length > MaxBytes || (budget.Bytes += data.Length) > MaxBytes) throw Invalid();
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxBytes,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };
        using var stream = new MemoryStream(data, writable: false);
        using (var validation = XmlReader.Create(stream, settings))
        {
            while (validation.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (validation.Depth > 32) throw Invalid();
                if (validation.NodeType == XmlNodeType.Element && (++budget.Nodes > MaxNodes || validation.AttributeCount > 64)) throw Invalid();
            }
        }

        stream.Position = 0;
        using var reader = XmlReader.Create(stream, settings);
        var root = XDocument.Load(reader).Root ?? throw Invalid();
        cancellationToken.ThrowIfCancellationRequested();
        return root;
    }

    private static Drawing ParseRoot(XElement root, Budget budget, int imageDepth,
        IReadOnlyDictionary<XElement, EmbeddedDocument>? embedded = null, BuildQueue? queue = null, Definitions? definitions = null,
        IReadOnlyDictionary<XElement, PreparedGeometry>? geometries = null)
    {
        if (imageDepth > 8) throw Invalid();
        if (root.Name.LocalName != "svg" || root.Name.NamespaceName is not ("" or SvgNamespace)) throw Invalid();
        var context = new ParseContext(budget, imageDepth, embedded, queue,
            definitions ?? CollectDefinitions(root, budget.CancellationToken), geometries);
        var viewBox = Values(Attr(root, "viewBox"));
        if (viewBox.Length is not (0 or 4) || viewBox.Length == 4 && (viewBox[2] <= 0 || viewBox[3] <= 0)) throw Invalid();
        var width = Length(Attr(root, "width"), viewBox.Length == 4 ? viewBox[2] : 300);
        var height = Length(Attr(root, "height"), viewBox.Length == 4 ? viewBox[3] : 150);
        if (width < 0.001 || height < 0.001 || width > 4096 || height > 4096 || width * height > 16_000_000) throw Invalid();
        var viewport = Matrix.Identity;
        if (viewBox.Length == 4)
        {
            var aspect = Attr(root, "preserveAspectRatio") ?? "xMidYMid meet";
            if (aspect is not ("xMidYMid meet" or "xMidYMid" or "none")) throw Invalid();
            var sx = width / viewBox[2];
            var sy = height / viewBox[3];
            if (aspect != "none") sx = sy = Math.Min(sx, sy);
            viewport = Matrix.CreateScale(sx, sy) * Matrix.CreateTranslation(-viewBox[0] * sx + (width - viewBox[2] * sx) / 2, -viewBox[1] * sy + (height - viewBox[3] * sy) / 2);
            ValidateMatrix(viewport);
        }

        var node = context.Read(root, Paint.Default) ?? throw Invalid();
        var name = Attr(root, "aria-label") ?? root.Elements().FirstOrDefault(element => element.Name.LocalName == "title")?.Value ?? "SVG image";
        return new Drawing(width, height, new GroupNode(viewport, 1, null, [node]), name);
    }

    private static Definitions CollectDefinitions(XElement root, CancellationToken cancellationToken)
    {
        if (root.Name.LocalName != "svg" || root.Name.NamespaceName is not ("" or SvgNamespace)) throw Invalid();
        var gradients = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var clips = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var filters = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var element in root.DescendantsAndSelf())
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateElement(element);
            if (element.Name.LocalName == "tspan" && element.Parent?.Name.LocalName is not ("text" or "tspan")) throw Invalid();
            if (element.Name.LocalName is not ("svg" or "g" or "rect" or "circle" or "ellipse" or "path" or "line" or "polygon" or "polyline"
                or "text" or "tspan" or "image" or "defs" or "linearGradient" or "stop" or "clipPath" or "title" or "desc" or "filter" or "feGaussianBlur")) throw Invalid();
            if (element.Name.LocalName is not ("linearGradient" or "clipPath" or "filter")) continue;
            var id = Attr(element, "id") ?? throw Invalid();
            if (id.Length > 128 || id.Length == 0) throw Invalid();
            var destination = element.Name.LocalName == "linearGradient" ? gradients : element.Name.LocalName == "clipPath" ? clips : filters;
            if (!destination.TryAdd(id, element)) throw Invalid();
        }
        return new Definitions(gradients, clips, filters);
    }

    private sealed class ParseContext(Budget budget, int imageDepth, IReadOnlyDictionary<XElement, EmbeddedDocument>? embedded,
        BuildQueue? queue, Definitions definitions, IReadOnlyDictionary<XElement, PreparedGeometry>? geometries)
    {
        private readonly IReadOnlyDictionary<string, XElement> _gradients = definitions.Gradients;
        private readonly IReadOnlyDictionary<string, XElement> _clips = definitions.Clips;
        private readonly IReadOnlyDictionary<string, XElement> _filters = definitions.Filters;

        public SvgNode? Read(XElement element, Paint inherited)
        {
            budget.CancellationToken.ThrowIfCancellationRequested();
            ValidateElement(element);
            var name = element.Name.LocalName;
            if (name is "title" or "desc") return null;
            if (name == "filter") { _ = Blur(element); return null; }
            if (name is "defs" or "linearGradient" or "clipPath")
            {
                if (queue is null) ValidateDefinition(element);
                else queue.AddDefinition(this, element);
                return null;
            }

            var paint = inherited.Read(element);
            double? blur = null;
            if (Attr(element, "filter") is { } filter)
            {
                if (name != "text" || !_filters.TryGetValue(LocalReference(filter), out var definition)) throw Invalid();
                blur = Blur(definition);
            }
            var transform = Transform(Attr(element, "transform"));
            var opacity = Unit(Attr(element, "opacity"), 1);
            Geometry? clip = null;
            if (Attr(element, "clip-path") is { } clipping)
            {
                var id = LocalReference(clipping);
                if (!_clips.TryGetValue(id, out var definition)) throw Invalid();
                clip = Clip(definition);
            }

            if (name is "svg" or "g")
            {
                if (name == "svg" && element.Parent is not null) throw Invalid();
                if (queue is not null)
                {
                    var pendingChildren = new List<SvgNode>();
                    queue.AddChildren(this, element, paint, pendingChildren);
                    return new GroupNode(transform, opacity, clip, pendingChildren);
                }
                var children = element.Elements().Select(child => Read(child, paint)).OfType<SvgNode>().ToArray();
                return new GroupNode(transform, opacity, clip, children);
            }

            if (name == "text")
            {
                if ((budget.TextCharacters += element.Value.Length) > 65_536 || element.Value.Length > 8192) throw Invalid();
                if (element.HasElements)
                {
                    if (blur is not null || Attr(element, "textLength") is not null) throw Invalid();
                    var runs = new List<SvgNode>();
                    double penX = Length(Attr(element, "dx")), penY = Length(Attr(element, "dy"));
                    var count = 0;
                    var pending = AddRuns(element, paint, Shift(element, paint.FontSize), 1).GetEnumerator();
                    if (queue is not null)
                    {
                        var children = new List<SvgNode>(1);
                        queue.AddTextRuns(pending, () => children.Add(PlaceRuns()));
                        return new GroupNode(transform, opacity, clip, children);
                    }
                    using (pending) while (pending.MoveNext()) { }
                    return new GroupNode(transform, opacity, clip, [PlaceRuns()]);

                    GroupNode PlaceRuns()
                    {
                        var offset = paint.Anchor switch { "middle" => penX / 2, "end" => penX, _ => 0 };
                        var placement = Matrix.CreateTranslation(Length(Attr(element, "x")) - offset, Length(Attr(element, "y")));
                        ValidateMatrix(placement);
                        return new GroupNode(placement, 1, null, runs);
                    }

                    IEnumerable<bool> AddRuns(XElement container, Paint inheritedPaint, double baselineShift, double inheritedOpacity)
                    {
                        foreach (var node in container.Nodes())
                        {
                            budget.CancellationToken.ThrowIfCancellationRequested();
                            if (node is XText value)
                            {
                                if (++count > 1024) throw Invalid();
                                var fill = Brush(inheritedPaint.Fill, inheritedPaint.FillOpacity, inheritedPaint.Color);
                                var formatted = new FormattedText(value.Value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                                    new Typeface(new FontFamily(inheritedPaint.Family), inheritedPaint.FontStyle, inheritedPaint.Weight), inheritedPaint.FontSize, fill ?? Brushes.Transparent);
                                runs.Add(new GroupNode(Matrix.Identity, inheritedOpacity, null,
                                    [new TextNode(value.Value, penX, penY - baselineShift, 0, inheritedPaint with { Anchor = "start" }, fill, null)]));
                                penX += formatted.WidthIncludingTrailingWhitespace;
                                if (!double.IsFinite(penX) || Math.Abs(penX) > 1_000_000) throw Invalid();
                            }
                            else if (node is XElement span)
                            {
                                if (span.Name.LocalName != "tspan" || span.Attributes().Any(attribute => attribute.Name.LocalName is "rotate" or "textLength" or "lengthAdjust" or "text-anchor" or "transform" or "filter" or "clip-path" or "dominant-baseline")) throw Invalid();
                                var spanPaint = inheritedPaint.Read(span);
                                // Common badges position individual runs explicitly. Accept scalar
                                // coordinates only; anchored chunks and coordinate lists need a fuller layout engine.
                                if (Attr(span, "x") is { } x)
                                {
                                    if (paint.Anchor != "start") throw Invalid();
                                    penX = Length(x) - Length(Attr(element, "x"));
                                }
                                if (Attr(span, "y") is { } y) penY = Length(y) - Length(Attr(element, "y"));
                                penX += Length(Attr(span, "dx"));
                                penY += Length(Attr(span, "dy"));
                                if (Math.Abs(penX) > 1_000_000 || Math.Abs(penY) > 1_000_000) throw Invalid();
                                yield return true;
                                foreach (var _ in AddRuns(span, spanPaint, baselineShift + Shift(span, spanPaint.FontSize), inheritedOpacity * Unit(Attr(span, "opacity"), 1)))
                                    yield return true;
                                continue;
                            }
                            else if (node is not XComment) throw Invalid();
                            yield return true;
                        }
                    }
                }
                var text = new TextNode(element.Value, Length(Attr(element, "x")) + Length(Attr(element, "dx")), Length(Attr(element, "y")) + Length(Attr(element, "dy")) - Shift(element, paint.FontSize),
                    Length(Attr(element, "textLength")), paint, Brush(paint.Fill, paint.FillOpacity, paint.Color), blur);
                return new GroupNode(transform, opacity, clip, [text]);
            }

            if (name == "image")
            {
                var href = EmbeddedHref(element);
                var nested = embedded is null
                    ? Parse(Convert.FromBase64String(href[EmbeddedSvgPrefix.Length..]), budget, imageDepth + 1)
                    : embedded.TryGetValue(element, out var document) && document.Href == href
                        ? ParseRoot(document.Root, budget, imageDepth + 1, embedded, queue, document.Definitions, geometries)
                        : throw Invalid();
                var width = Length(Attr(element, "width"), nested.Width);
                var height = Length(Attr(element, "height"), nested.Height);
                if (width <= 0 || height <= 0 || width > 4096 || height > 4096) throw Invalid();
                var fit = Math.Min(width / nested.Width, height / nested.Height);
                var placement = Matrix.CreateScale(fit, fit) * Matrix.CreateTranslation(Length(Attr(element, "x")) + (width - nested.Width * fit) / 2,
                    Length(Attr(element, "y")) + (height - nested.Height * fit) / 2) * transform;
                ValidateMatrix(placement);
                return new GroupNode(placement, opacity, clip, [nested.Root]);
            }

            var geometry = Shape(element, budget, queue, geometries);
            if (geometry is null) throw Invalid();
            return new ShapeNode(transform, opacity, clip, geometry, Brush(paint.Fill, paint.FillOpacity, paint.Color),
                Brush(paint.Stroke, paint.StrokeOpacity, paint.Color) is { } stroke ? new Pen(stroke, paint.StrokeWidth) : null);
        }

        private static double Shift(XElement element, double fontSize)
        {
            var value = Attr(element, "baseline-shift");
            var shift = value switch
            {
                null or "baseline" => 0,
                "sub" => -fontSize * .2,
                "super" => fontSize * .4,
                _ when value.EndsWith('%') => Scalar(value[..^1]) * fontSize / 100,
                _ => Length(value),
            };
            if (!double.IsFinite(shift) || Math.Abs(shift) > 4096) throw Invalid();
            return shift;
        }

        private void ValidateDefinition(XElement element)
        {
            foreach (var item in element.DescendantsAndSelf())
                ValidateDefinitionItem(item);
        }

        public void ValidateDefinitionItem(XElement item)
        {
            budget.CancellationToken.ThrowIfCancellationRequested();
            ValidateElement(item);
            if (item.Name.LocalName is not ("defs" or "linearGradient" or "stop" or "clipPath" or "rect" or "path" or "circle" or "ellipse" or "polygon" or "polyline" or "line" or "g" or "filter" or "feGaussianBlur")) throw Invalid();
            if (item.Name.LocalName == "filter") _ = Blur(item);
        }

        private static double Blur(XElement definition)
        {
            using var children = definition.Elements().GetEnumerator();
            if (!children.MoveNext()) throw Invalid();
            var child = children.Current;
            if (children.MoveNext() || child.Name.LocalName != "feGaussianBlur" || child.HasElements
                || Attr(child, "in") is { } input && input != "SourceGraphic") throw Invalid();
            var values = Values(Attr(child, "stdDeviation"));
            if (values.Length is not (1 or 2) || values.Length == 2 && values[0] != values[1] || values[0] < 0 || values[0] > 32) throw Invalid();
            return values[0];
        }

        private GeometryGroup Clip(XElement definition)
        {
            if (Attr(definition, "clipPathUnits") is { } units && units != "userSpaceOnUse") throw Invalid();
            var geometry = new GeometryGroup
            {
                FillRule = FillRule.NonZero,
                Transform = new MatrixTransform(Transform(Attr(definition, "transform"))),
            };
            if (queue is null)
                foreach (var child in definition.Elements()) AddClipShape(child, geometry);
            else queue.AddClipShapes(this, definition, geometry);
            return geometry;
        }

        public void AddClipShape(XElement child, GeometryGroup geometry)
        {
            var shape = Shape(child, budget, queue, geometries) ?? throw Invalid();
            shape.Transform = new MatrixTransform(Transform(Attr(child, "transform")));
            geometry.Children.Add(shape);
        }

        private IBrush? Brush(string value, double opacity, string currentColor)
        {
            if (value == "none") return null;
            if (value == "currentColor") value = currentColor;
            if (!value.StartsWith("url(", StringComparison.Ordinal)) return new SolidColorBrush(PreviewTheme.ParseDocumentColor(value), opacity);
            var id = LocalReference(value);
            if (!_gradients.TryGetValue(id, out var definition)) throw Invalid();
            if (Attr(definition, "gradientUnits") is { } units && units != "objectBoundingBox" || Attr(definition, "gradientTransform") is not null) throw Invalid();
            var brush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(Fraction(Attr(definition, "x1"), 0), Fraction(Attr(definition, "y1"), 0), RelativeUnit.Relative),
                EndPoint = new RelativePoint(Fraction(Attr(definition, "x2"), 1), Fraction(Attr(definition, "y2"), 0), RelativeUnit.Relative),
                Opacity = opacity,
            };
            foreach (var stop in definition.Elements())
            {
                if (stop.Name.LocalName != "stop") throw Invalid();
                var color = PreviewTheme.ParseDocumentColor(Attr(stop, "stop-color") ?? "#000");
                var alpha = Unit(Attr(stop, "stop-opacity"), 1);
                color = Color.FromArgb((byte)Math.Round(color.A * alpha), color.R, color.G, color.B);
                brush.GradientStops.Add(new GradientStop(color, Fraction(Attr(stop, "offset"), 0)));
            }

            if (brush.GradientStops.Count is 0 or > 256) throw Invalid();
            return brush;
        }
    }

    private sealed record Paint(string Fill, string Stroke, double StrokeWidth, double FillOpacity, double StrokeOpacity,
        string Color, string Family, double FontSize, FontWeight Weight, FontStyle FontStyle, string Anchor)
    {
        public static Paint Default { get; } = new("#000", "none", 1, 1, 1, "#000", "Arial", 16, FontWeight.Normal, FontStyle.Normal, "start");

        public Paint Read(XElement element)
        {
            var family = Attr(element, "font-family") ?? Family;
            if (family.Length > 256 || family.Any(character => !char.IsLetterOrDigit(character) && character is not (' ' or ',' or '-' or '_' or '\'' or '"'))) throw Invalid();
            var weight = Attr(element, "font-weight");
            var anchor = Attr(element, "text-anchor") ?? Anchor;
            if (anchor is not ("start" or "middle" or "end")) throw Invalid();
            var size = Length(Attr(element, "font-size"), FontSize);
            if (size < 1 || size > 1024) throw Invalid();
            var strokeWidth = Length(Attr(element, "stroke-width"), StrokeWidth);
            if (strokeWidth < 0 || strokeWidth > 1024) throw Invalid();
            return this with
            {
                Fill = Attr(element, "fill") ?? Fill, Stroke = Attr(element, "stroke") ?? Stroke, StrokeWidth = strokeWidth,
                FillOpacity = Unit(Attr(element, "fill-opacity"), FillOpacity), StrokeOpacity = Unit(Attr(element, "stroke-opacity"), StrokeOpacity),
                Color = Attr(element, "color") ?? Color, Family = family, FontSize = size,
                Weight = weight is null ? Weight : weight == "bold" || int.TryParse(weight, out var number) && number >= 600 ? FontWeight.Bold : FontWeight.Normal,
                FontStyle = Attr(element, "font-style") is { } style ? style == "italic" ? FontStyle.Italic : FontStyle.Normal : FontStyle,
                Anchor = anchor,
            };
        }
    }

    private abstract class SvgNode(Matrix transform, double opacity, Geometry? clip)
    {
        public void Draw(DrawingContext context)
        {
            using (context.PushTransform(transform))
            using (context.PushOpacity(opacity))
            {
                if (clip is null) DrawContent(context);
                else using (context.PushGeometryClip(clip)) DrawContent(context);
            }
        }

        protected abstract void DrawContent(DrawingContext context);
    }

    private sealed class GroupNode(Matrix transform, double opacity, Geometry? clip, IReadOnlyList<SvgNode> children) : SvgNode(transform, opacity, clip)
    {
        protected override void DrawContent(DrawingContext context)
        {
            foreach (var child in children) child.Draw(context);
        }
    }

    private sealed class ShapeNode(Matrix transform, double opacity, Geometry? clip, Geometry geometry, IBrush? fill, Pen? stroke) : SvgNode(transform, opacity, clip)
    {
        protected override void DrawContent(DrawingContext context) => context.DrawGeometry(fill, stroke, geometry);
    }

    private sealed class TextNode : SvgNode
    {
        private readonly FormattedText? _text;
        private readonly Matrix _placement;
        private readonly BlurEffect? _blur;

        public TextNode(string text, double x, double y, double textLength, Paint paint, IBrush? fill, double? blur) : base(Matrix.Identity, 1, null)
        {
            _placement = Matrix.Identity;
            if (fill is null || text.Length == 0) return;
            var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily(paint.Family), paint.FontStyle, paint.Weight), paint.FontSize, fill);
            if (blur is not null && (formatted.WidthIncludingTrailingWhitespace > 4096 || formatted.Height > 4096
                || formatted.WidthIncludingTrailingWhitespace * formatted.Height > 16_000_000)) throw Invalid();
            var width = textLength > 0 ? textLength : formatted.WidthIncludingTrailingWhitespace;
            var offset = paint.Anchor switch { "middle" => width / 2, "end" => width, _ => 0 };
            var sx = textLength > 0 && formatted.WidthIncludingTrailingWhitespace > 0 ? textLength / formatted.WidthIncludingTrailingWhitespace : 1;
            _placement = Matrix.CreateScale(sx, 1) * Matrix.CreateTranslation(x - offset, y - formatted.Baseline);
            ValidateMatrix(_placement);
            _text = formatted;
            _blur = blur is { } deviation ? new BlurEffect { Radius = deviation * 3 } : null;
        }

        protected override void DrawContent(DrawingContext context)
        {
            if (_text is null) return;
            using (context.PushTransform(_placement))
            {
                if (_blur is null) context.DrawText(_text, default);
                else using (context.PushEffect(_blur, new Rect(0, 0, _text.WidthIncludingTrailingWhitespace, _text.Height))) context.DrawText(_text, default);
            }
        }
    }

    private sealed class SvgControl : Control
    {
        private readonly Drawing _drawing;

        public SvgControl(Drawing drawing)
        {
            _drawing = drawing;
            AutomationProperties.SetName(this, drawing.Name);
            IsHitTestVisible = false;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var fit = Math.Min(1, Math.Min(availableSize.Width / _drawing.Width, availableSize.Height / _drawing.Height));
            return new Size(_drawing.Width * fit, _drawing.Height * fit);
        }

        public override void Render(DrawingContext context)
        {
            var scale = Math.Min(Bounds.Width / _drawing.Width, Bounds.Height / _drawing.Height);
            using (context.PushClip(new Rect(Bounds.Size)))
            using (context.PushTransform(Matrix.CreateScale(scale, scale))) _drawing.Root.Draw(context);
        }
    }

    private static Geometry? Shape(XElement element, Budget? budget, BuildQueue? queue,
        IReadOnlyDictionary<XElement, PreparedGeometry>? geometries)
    {
        var name = element.Name.LocalName;
        if (budget is not null && ++budget.Operations > MaxNodes) throw Invalid();
        var x = Length(Attr(element, "x"));
        var y = Length(Attr(element, "y"));
        switch (name)
        {
            case "rect":
                var width = Length(Attr(element, "width"));
                var height = Length(Attr(element, "height"));
                if (width < 0 || height < 0) throw Invalid();
                var rx = Length(Attr(element, "rx"), Length(Attr(element, "ry")));
                var ry = Length(Attr(element, "ry"), rx);
                if (rx < 0 || ry < 0) throw Invalid();
                return new RectangleGeometry { Rect = new Rect(x, y, width, height), RadiusX = Math.Min(rx, width / 2), RadiusY = Math.Min(ry, height / 2) };
            case "circle" or "ellipse":
                var radiusX = Length(Attr(element, name == "circle" ? "r" : "rx"));
                var radiusY = name == "circle" ? radiusX : Length(Attr(element, "ry"));
                if (radiusX < 0 || radiusY < 0) throw Invalid();
                return new EllipseGeometry(new Rect(Length(Attr(element, "cx")) - radiusX, Length(Attr(element, "cy")) - radiusY, radiusX * 2, radiusY * 2));
            case "path":
                var data = Attr(element, "d") ?? throw Invalid();
                var fillRule = Attr(element, "fill-rule") switch { "evenodd" => FillRule.EvenOdd, null or "nonzero" => FillRule.NonZero, _ => throw Invalid() };
                if (geometries is not null && geometries.TryGetValue(element, out var preparedPath))
                    return CreatePreparedGeometry(preparedPath, name, data, budget, queue, fillRule);
                var numbers = Number().Matches(data);
                if (budget is not null && (budget.Operations += Math.Max(PathCommand().Count(data), (numbers.Count + 1) / 2)) > MaxNodes) throw Invalid();
                foreach (Match number in numbers) _ = Scalar(number.Value);
                PathGeometry parsed;
                try { parsed = PathGeometry.Parse(data); }
                catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException)
                {
                    // Avalonia's path parser can throw either for malformed path data.
                    throw new FormatException("The SVG path data is invalid.", ex);
                }
                parsed.FillRule = fillRule;
                return parsed;
            case "polygon" or "polyline":
                var pointData = Attr(element, "points");
                if (geometries is not null && geometries.TryGetValue(element, out var preparedPolygon))
                    return CreatePreparedGeometry(preparedPolygon, name, pointData, budget, queue, FillRule.EvenOdd);
                var points = Values(pointData);
                if (points.Length < 4 || points.Length % 2 != 0 || budget is not null && (budget.Operations += points.Length / 2) > MaxNodes) throw Invalid();
                var geometry = new StreamGeometry();
                using (var path = geometry.Open())
                {
                    path.BeginFigure(new Point(points[0], points[1]), name == "polygon");
                    for (var index = 2; index < points.Length; index += 2) path.LineTo(new Point(points[index], points[index + 1]));
                    path.EndFigure(name == "polygon");
                }

                return geometry;
            case "line":
                return new LineGeometry(new Point(Length(Attr(element, "x1")), Length(Attr(element, "y1"))), new Point(Length(Attr(element, "x2")), Length(Attr(element, "y2"))));
            default:
                return null;
        }
    }

    private static StreamGeometry CreatePreparedGeometry(PreparedGeometry prepared, string kind, string? data, Budget? budget,
        BuildQueue? queue, FillRule fillRule)
    {
        if (prepared.Kind != kind || prepared.Data != data || prepared.Operations is null) throw Invalid();
        if (budget is not null && (budget.Operations += prepared.OperationCost) > MaxNodes) throw Invalid();
        var geometry = new StreamGeometry();
        if (queue is not null) queue.AddGeometry(geometry, prepared.Operations, fillRule);
        else
        {
            using var context = geometry.Open();
            context.SetFillRule(fillRule);
            foreach (var operation in prepared.Operations)
            {
                budget?.CancellationToken.ThrowIfCancellationRequested();
                operation.Apply(context);
            }
        }
        return geometry;
    }

    private static void ValidateElement(XElement element)
    {
        if (element.Name.NamespaceName is not ("" or SvgNamespace)) throw Invalid();
        foreach (var attribute in element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration))
        {
            var name = attribute.Name.LocalName;
            if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase) || name is "style" or "class" or "mask" or "rotate"
                || name == "href" && element.Name.LocalName != "image") throw Invalid();
            if (attribute.Value.Length > MaxBytes * 2) throw Invalid();
        }
    }

    private static string? Attr(XElement element, string name) => element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == name)?.Value;

    private static string EmbeddedHref(XElement element)
    {
        var href = Attr(element, "href") ?? throw Invalid();
        if (!href.StartsWith(EmbeddedSvgPrefix, StringComparison.OrdinalIgnoreCase) || href.Length > MaxBytes * 2) throw Invalid();
        return href;
    }

    private static string LocalReference(string value)
    {
        if (!value.StartsWith("url(#", StringComparison.Ordinal) || !value.EndsWith(')')) throw Invalid();
        var id = value[5..^1];
        return id.Length is > 0 and <= 128 && !id.Any(char.IsWhiteSpace) ? id : throw Invalid();
    }

    private static double Length(string? value, double fallback = 0) => value is null ? fallback : Scalar(value.EndsWith("px", StringComparison.Ordinal) ? value[..^2] : value);

    private static double Scalar(string value)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number) || Math.Abs(number) > 1_000_000) throw Invalid();
        return number;
    }

    private static double Unit(string? value, double fallback) => value is null ? fallback : Math.Clamp(Scalar(value), 0, 1);

    private static double Fraction(string? value, double fallback) => value is null ? fallback : value.EndsWith('%') ? Scalar(value[..^1]) / 100 : Scalar(value);

    private static double[] Values(string? value) => value is null ? [] : value.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(Scalar).ToArray();

    private static Matrix Transform(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Matrix.Identity;
        var matrix = Matrix.Identity;
        var position = 0;
        foreach (Match match in TransformOperation().Matches(value))
        {
            if (value[position..match.Index].Any(character => !char.IsWhiteSpace(character) && character != ',')) throw Invalid();
            position = match.Index + match.Length;
            var values = Values(match.Groups["values"].Value);
            var operation = match.Groups["name"].Value switch
            {
                "translate" when values.Length is 1 or 2 => Matrix.CreateTranslation(values[0], values.Length == 2 ? values[1] : 0),
                "scale" when values.Length is 1 or 2 => Matrix.CreateScale(values[0], values.Length == 2 ? values[1] : values[0]),
                "matrix" when values.Length == 6 => new Matrix(values[0], values[1], values[2], values[3], values[4], values[5]),
                "rotate" when values.Length == 1 => Matrix.CreateRotation(values[0] * Math.PI / 180),
                _ => throw Invalid(),
            };
            matrix = operation * matrix;
            ValidateMatrix(matrix);
        }

        if (value[position..].Any(character => !char.IsWhiteSpace(character))) throw Invalid();
        return matrix;
    }

    private static void ValidateMatrix(Matrix matrix)
    {
        if (new[] { matrix.M11, matrix.M12, matrix.M21, matrix.M22, matrix.M31, matrix.M32 }.Any(number => !double.IsFinite(number) || Math.Abs(number) > 1_000_000)) throw Invalid();
    }

    private static FormatException Invalid() => new("The SVG uses unsupported or over-budget image content.");

    [GeneratedRegex(@"(?<name>[A-Za-z]+)\s*\((?<values>[^()]*)\)", RegexOptions.CultureInvariant, 200)]
    private static partial Regex TransformOperation();

    [GeneratedRegex(@"[-+]?(?:\d*\.\d+|\d+\.?\d*)(?:[eE][-+]?\d+)?", RegexOptions.CultureInvariant, 200)]
    private static partial Regex Number();

    [GeneratedRegex(@"[MmLlHhVvCcSsQqTtAaZz]", RegexOptions.CultureInvariant, 200)]
    private static partial Regex PathCommand();
}
