using System.Globalization;
using System.Collections.ObjectModel;
using System.Text;
using Tern.Rendering.Mathematics;

namespace Tern.Rendering.Preview;

internal static class ParagraphParts
{
    private const int TargetLength = 1_024;
    private const int PagingThreshold = 6 * TargetLength;
    private const int MaximumPartLength = 4 * TargetLength;
    private const int TargetLeaves = 128;
    private const int MaximumLeaves = 256;

    public static IReadOnlyList<ParagraphReadingPart>? Create(
        IReadOnlyList<InlineNode> inlines, SourceLocation source, string markdown, Func<int, int> lineOf, CancellationToken token)
    {
        var threshold = inlines.Count == 1 && inlines[0] is TextNode ? PagingThreshold : MaximumPartLength;
        if (source.EndOffset - source.StartOffset <= threshold && inlines.Count <= TargetLeaves) return null;

        var leaves = new List<Leaf>();
        var display = new StringBuilder();
        Collect(inlines, null);
        if (display.Length <= threshold && leaves.Count <= TargetLeaves) return null;

        var previousEnd = source.StartOffset;
        foreach (var leaf in leaves)
        {
            token.ThrowIfCancellationRequested();
            if (leaf.Node.Source.StartOffset < previousEnd || leaf.Node.Source.EndOffset > source.EndOffset)
                return Limited(source);
            previousEnd = leaf.Node.Source.EndOffset;
        }

        var rendered = display.ToString();
        var boundary = new bool[rendered.Length + 1];
        var elements = StringInfo.GetTextElementEnumerator(rendered);
        var count = 0;
        while (elements.MoveNext())
        {
            if ((count++ & 4_095) == 0) token.ThrowIfCancellationRequested();
            boundary[elements.ElementIndex] = true;
        }
        boundary[rendered.Length] = true;

        var parts = new List<ParagraphReadingPart>();
        var page = new Page();
        var pageStart = source.StartOffset;
        var pageLength = 0;
        var pageLeaves = 0;
        var pageLimited = false;
        foreach (var leaf in leaves)
        {
            token.ThrowIfCancellationRequested();
            var start = 0;
            while (start < leaf.Text.Length)
            {
                var absoluteDisplayStart = leaf.DisplayStart + start;
                var sourceStart = leaf.TextSourceStart >= 0
                    ? leaf.TextSourceStart + start : leaf.Node.Source.StartOffset;
                if (pageLeaves > 0 && boundary[absoluteDisplayStart]
                    && (pageLength >= TargetLength || pageLeaves >= TargetLeaves
                        || leaf.TextSourceStart < 0 && pageLength + leaf.Text.Length > TargetLength))
                    Flush(sourceStart);

                var end = leaf.Text.Length;
                if (leaf.TextSourceStart >= 0)
                {
                    end = Math.Min(leaf.Text.Length, start + Math.Max(1, TargetLength - pageLength));
                    while (end < leaf.Text.Length && !boundary[leaf.DisplayStart + end])
                    {
                        if ((end & 4_095) == 0) token.ThrowIfCancellationRequested();
                        end++;
                    }
                }

                var fragmentLength = end - start;
                pageLength += fragmentLength;
                pageLeaves++;
                if (pageLength > MaximumPartLength || pageLeaves > MaximumLeaves) pageLimited = true;
                if (!pageLimited)
                {
                    var fragment = start == 0 && end == leaf.Text.Length
                        ? leaf.Node : Slice(leaf, start, end);
                    page.Add(leaf.Path, fragment);
                }

                var displayEnd = leaf.DisplayStart + end;
                var sourceEnd = leaf.TextSourceStart >= 0
                    ? leaf.TextSourceStart + end : leaf.Node.Source.EndOffset;
                if (displayEnd < rendered.Length && boundary[displayEnd]
                    && (pageLength >= TargetLength || pageLeaves >= TargetLeaves))
                    Flush(sourceEnd);
                start = end;
            }
        }

        if (pageLeaves > 0) Flush(source.EndOffset);
        if (parts.Count == 0) return Limited(source);
        if (pageStart != source.EndOffset)
            parts[^1] = parts[^1] with { Source = Location(parts[^1].Source.StartOffset, source.EndOffset) };
        return parts.Count > 1 || parts[0].IsLimited ? Array.AsReadOnly(parts.ToArray()) : null;

        void Collect(IReadOnlyList<InlineNode> nodes, Ancestor? path)
        {
            foreach (var node in nodes)
            {
                token.ThrowIfCancellationRequested();
                var children = Children(node);
                if (children is not null)
                {
                    Collect(children, new Ancestor(node, path));
                    continue;
                }

                var text = Display(node);
                if (text.Length == 0) continue;
                var sourceTextStart = TextSourceStart(node, text, markdown);
                leaves.Add(new Leaf(node, path, text, display.Length, sourceTextStart));
                display.Append(text);
            }
        }

        InlineNode Slice(Leaf leaf, int start, int end)
        {
            var location = Location(leaf.TextSourceStart + start, leaf.TextSourceStart + end);
            return leaf.Node switch
            {
                TextNode text => text with { Source = location, Text = text.Text[start..end] },
                CodeSpanNode code => code with { Source = location, Code = code.Code[start..end] },
                _ => throw new InvalidOperationException("Only source-exact text and code can be split."),
            };
        }

        bool Flush(int end)
        {
            if (end <= pageStart || end > source.EndOffset) return false;
            parts.Add(new ParagraphReadingPart(Location(pageStart, end),
                pageLimited ? Array.Empty<InlineNode>() : page.Finish(), pageLength, pageLimited));
            page = new Page();
            pageStart = end;
            pageLength = 0;
            pageLeaves = 0;
            pageLimited = false;
            return true;
        }

        SourceLocation Location(int start, int end) =>
            new(lineOf(start), lineOf(end > start ? end - 1 : start), start, end);
    }

    private static ReadOnlyCollection<ParagraphReadingPart> Limited(SourceLocation source) =>
        Array.AsReadOnly(new[] { new ParagraphReadingPart(source, Array.Empty<InlineNode>(), 0, true) });

    private static IReadOnlyList<InlineNode>? Children(InlineNode node) => node switch
    {
        EmphasisNode emphasis => emphasis.Children,
        StrongNode strong => strong.Children,
        StrikethroughNode strike => strike.Children,
        LinkNode link => link.Children,
        StyledNode styled => styled.Children,
        _ => null,
    };

    private static string Display(InlineNode node) => node switch
    {
        TextNode text => text.Text,
        CodeSpanNode code => code.Code,
        ImageNode => "\uFFFC",
        LineBreakNode line => line.IsHard ? "\n" : " ",
        FootnoteRefNode footnote => footnote.Number.ToString(CultureInfo.InvariantCulture),
        MathSpanNode math => MathDisplay(math.Latex),
        _ => string.Empty,
    };

    private static string MathDisplay(string latex)
    {
        var result = MathText.Render(latex);
        return result.IsError ? latex : result.ToPlainUnicode();
    }

    private static int TextSourceStart(InlineNode node, string text, string markdown)
    {
        var source = node.Source;
        if (source.StartOffset < 0 || source.EndOffset < source.StartOffset || source.EndOffset > markdown.Length)
            return -1;
        var original = markdown.AsSpan(source.StartOffset, source.EndOffset - source.StartOffset);
        if (node is TextNode && original.SequenceEqual(text.AsSpan())) return source.StartOffset;
        if (node is CodeSpanNode)
        {
            var index = original.IndexOf(text.AsSpan(), StringComparison.Ordinal);
            if (index >= 0) return source.StartOffset + index;
        }
        return -1;
    }

    private sealed record Ancestor(InlineNode Node, Ancestor? Parent);
    private sealed record Leaf(InlineNode Node, Ancestor? Path, string Text, int DisplayStart, int TextSourceStart);

    private sealed class Page
    {
        private readonly List<InlineNode> _root = [];
        private readonly List<Frame> _frames = [];
        private Ancestor? _path;

        public void Add(Ancestor? path, InlineNode leaf)
        {
            if (!ReferenceEquals(path, _path))
            {
                var route = new List<InlineNode>();
                for (var current = path; current is not null; current = current.Parent) route.Add(current.Node);
                route.Reverse();
                var shared = 0;
                while (shared < route.Count && shared < _frames.Count && ReferenceEquals(route[shared], _frames[shared].Node)) shared++;
                while (_frames.Count > shared) Close();
                for (var i = shared; i < route.Count; i++) _frames.Add(new Frame(route[i]));
                _path = path;
            }
            Current.Add(leaf);
        }

        public ReadOnlyCollection<InlineNode> Finish()
        {
            while (_frames.Count > 0) Close();
            return Array.AsReadOnly(_root.ToArray());
        }

        private List<InlineNode> Current => _frames.Count == 0 ? _root : _frames[^1].Children;

        private void Close()
        {
            var frame = _frames[^1];
            _frames.RemoveAt(_frames.Count - 1);
            var children = Array.AsReadOnly(frame.Children.ToArray());
            Current.Add(frame.Node switch
            {
                EmphasisNode emphasis => emphasis with { Children = children },
                StrongNode strong => strong with { Children = children },
                StrikethroughNode strike => strike with { Children = children },
                LinkNode link => link with { Children = children },
                StyledNode styled => styled with { Children = children },
                _ => throw new InvalidOperationException("Unexpected inline formatting container."),
            });
        }

        private sealed record Frame(InlineNode Node)
        {
            public List<InlineNode> Children { get; } = [];
        }
    }
}
