using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;

namespace Tern.PreviewView;

internal static partial class SafeSvgImage
{
    internal sealed record PreparedGeometry(string Kind, string? Data, int OperationCost, IReadOnlyList<PathOperation>? Operations);

    internal enum PathOperationKind { Begin, End, Line, Quadratic, Cubic, Arc }

    internal readonly record struct PathOperation(
        PathOperationKind Kind,
        Point First = default,
        Point Second = default,
        Point Third = default,
        Size Radius = default,
        double Rotation = 0,
        bool Flag = false,
        bool IsStroked = true,
        SweepDirection Sweep = SweepDirection.CounterClockwise)
    {
        internal void Apply(IGeometryContext context)
        {
            switch (Kind)
            {
                case PathOperationKind.Begin: context.BeginFigure(First, Flag); break;
                case PathOperationKind.End: context.EndFigure(Flag); break;
                case PathOperationKind.Line: context.LineTo(First, IsStroked); break;
                case PathOperationKind.Quadratic: context.QuadraticBezierTo(First, Second, IsStroked); break;
                case PathOperationKind.Cubic: context.CubicBezierTo(First, Second, Third, IsStroked); break;
                case PathOperationKind.Arc: context.ArcTo(First, Radius, Rotation, Flag, Sweep, IsStroked); break;
                default: throw new InvalidOperationException("Unknown SVG path operation.");
            }
        }
    }

    private sealed class PathRecorder(CancellationToken cancellationToken) : IGeometryContext
    {
        private readonly List<PathOperation> _operations = [];

        internal IReadOnlyList<PathOperation> Operations => _operations;

        private void Add(PathOperation operation)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_operations.Count >= MaxNodes * 4) throw Invalid();
            _operations.Add(operation);
        }

        public void BeginFigure(Point startPoint, bool isFilled = true) =>
            Add(new(PathOperationKind.Begin, First: startPoint, Flag: isFilled));

        public void EndFigure(bool isClosed) => Add(new(PathOperationKind.End, Flag: isClosed));

        public void LineTo(Point point, bool isStroked = true) =>
            Add(new(PathOperationKind.Line, First: point, IsStroked: isStroked));

        public void QuadraticBezierTo(Point controlPoint, Point endPoint, bool isStroked = true) =>
            Add(new(PathOperationKind.Quadratic, First: controlPoint, Second: endPoint, IsStroked: isStroked));

        public void CubicBezierTo(Point controlPoint1, Point controlPoint2, Point endPoint, bool isStroked = true) =>
            Add(new(PathOperationKind.Cubic, First: controlPoint1, Second: controlPoint2, Third: endPoint, IsStroked: isStroked));

        public void ArcTo(Point point, Size size, double rotationAngle, bool isLargeArc, SweepDirection sweepDirection, bool isStroked = true) =>
            Add(new(PathOperationKind.Arc, First: point, Radius: size, Rotation: rotationAngle,
                Flag: isLargeArc, IsStroked: isStroked, Sweep: sweepDirection));

        // The SVG fill-rule attribute is applied after path parsing, as in the direct renderer.
        public void SetFillRule(FillRule fillRule) => cancellationToken.ThrowIfCancellationRequested();

        public void Dispose() { }
    }

    private static Dictionary<XElement, PreparedGeometry> PrepareGeometries(
        XElement root, Definitions definitions, Dictionary<XElement, EmbeddedDocument> embedded,
        CancellationToken cancellationToken)
    {
        var geometries = new Dictionary<XElement, PreparedGeometry>();
        var totalCost = 0;
        Visit(root, definitions);
        return geometries;

        void Visit(XElement element, Definitions scope)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = element.Name.LocalName;
            if (name is "title" or "desc" or "filter" or "defs" or "linearGradient" or "clipPath") return;

            var clipping = Attr(element, "clip-path");
            if (clipping is not null && clipping.StartsWith("url(#", StringComparison.Ordinal) && clipping.EndsWith(')')
                && scope.Clips.TryGetValue(clipping[5..^1], out var clip))
            {
                foreach (var child in clip.Elements())
                    if (child.Name.LocalName is "path" or "polygon" or "polyline") PrepareGeometry(child);
            }

            if (name is "path" or "polygon" or "polyline") PrepareGeometry(element);
            if (name is "svg" or "g")
            {
                foreach (var child in element.Elements()) Visit(child, scope);
            }
            else if (name == "image" && embedded.TryGetValue(element, out var document))
            {
                Visit(document.Root, document.Definitions);
            }
        }

        void PrepareGeometry(XElement element)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (geometries.ContainsKey(element)) return;
            var kind = element.Name.LocalName;
            var data = Attr(element, kind == "path" ? "d" : "points");
            if (data is null)
            {
                geometries.Add(element, new PreparedGeometry(kind, null, 0, null));
                return;
            }

            try
            {
                using var recorder = new PathRecorder(cancellationToken);
                int cost;
                if (kind == "path")
                {
                    var numbers = Number().Matches(data);
                    cost = Math.Max(PathCommand().Count(data), (numbers.Count + 1) / 2);
                    if ((long)totalCost + cost + 1 > MaxNodes) throw Invalid();
                    foreach (Match number in numbers)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        _ = Scalar(number.Value);
                    }
                    using var parser = new PathMarkupParser(recorder);
                    parser.Parse(data);
                }
                else
                {
                    var numbers = data.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                    if (numbers.Length < 4 || numbers.Length % 2 != 0) throw Invalid();
                    cost = numbers.Length / 2;
                    if ((long)totalCost + cost + 1 > MaxNodes) throw Invalid();
                    recorder.BeginFigure(new Point(Scalar(numbers[0]), Scalar(numbers[1])), kind == "polygon");
                    for (var index = 2; index < numbers.Length; index += 2)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        recorder.LineTo(new Point(Scalar(numbers[index]), Scalar(numbers[index + 1])));
                    }
                    recorder.EndFigure(kind == "polygon");
                }
                totalCost += cost + 1;
                geometries.Add(element, new PreparedGeometry(kind, data, cost, recorder.Operations));
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException
                or OverflowException or NotSupportedException or InvalidDataException or IndexOutOfRangeException or RegexMatchTimeoutException)
            {
                geometries.Add(element, new PreparedGeometry(kind, data, 0, null));
            }
        }
    }
}
