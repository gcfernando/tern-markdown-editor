using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Tern.Domain.Text;

namespace Tern.Markdown;

public readonly record struct CharacterStyle(string Marker, int Start, int End, int Width)
{
    public bool Covers(int from, int to) =>
        (from >= Start + Width && to <= End - Width) || (from == Start && to == End);

    public static IReadOnlyList<CharacterStyle> ReadLine(string line)
    {
        if (line.Length > 8192 || line.IndexOfAny(['*', '_', '~', '`']) < 0) return [];
        var styles = new List<CharacterStyle>();
        foreach (var node in MarkdownPipelines.Parse(line, MarkdownProfile.Gfm).Descendants())
        {
            if (node is EmphasisInline emphasis)
            {
                var width = emphasis.DelimiterCount;
                var marker = emphasis.DelimiterChar == '~' ? "~~" : width == 2 ? "**" : "*";
                styles.Add(new(marker, node.Span.Start, node.Span.End + 1, width));
            }
            else if (node is CodeInline)
            {
                var width = 0;
                while (node.Span.Start + width <= node.Span.End && line[node.Span.Start + width] == '`') width++;
                styles.Add(new("`", node.Span.Start, node.Span.End + 1, width));
            }
        }
        return styles;
    }

    public static EditResult? RemoveStyle(string text, int start, int length, string marker)
    {
        if (text.AsSpan(start, length).ContainsAny('\n', '\r')) return null;
        var begin = start == 0 ? 0 : text.LastIndexOfAny(['\n', '\r'], start - 1) + 1;
        var end = text.IndexOfAny(['\n', '\r'], start + length);
        if (end < 0) end = text.Length;
        if (end - begin > 8192) return null;
        var line = text[begin..end];
        var from = start - begin;
        var to = from + length;
        foreach (var style in ReadLine(line))
        {
            if (style.Marker != marker || !style.Covers(from, to)) continue;
            var left = style.Start + style.Width;
            var right = style.End - style.Width;
            if (from == style.Start && to == style.End) { from = left; to = right; }
            if (from > left && line.AsSpan(left, from - left).IndexOfAny('*', '_', '`') >= 0 ||
                to < right && line.AsSpan(to, right - to).IndexOfAny('*', '_', '`') >= 0) continue;
            var delimiter = line[style.Start..left];
            string Wrap(string value)
            {
                var trimmed = value.Trim();
                if (trimmed.Length == 0) return value;
                var offset = value.IndexOf(trimmed, StringComparison.Ordinal);
                return value[..offset] + delimiter + trimmed + delimiter + value[(offset + trimmed.Length)..];
            }
            var before = Wrap(line[left..from]);
            var selected = line[from..to];
            var replacement = before + selected + Wrap(line[to..right]);
            return new([new TextEdit(begin + style.Start, style.End - style.Start, replacement)],
                begin + style.Start + before.Length, selected.Length);
        }
        return null;
    }
}
