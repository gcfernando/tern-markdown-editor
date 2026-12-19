using Markdig.Extensions.Mathematics;
using Markdig.Syntax;
using Tern.Domain.Text;

namespace Tern.Markdown;

public enum EquationAlignment { Left, Center, Right }

/// <summary>A single reviewed replacement. Ranges come from the Extended parser, including inline math.</summary>
public sealed record EquationEdit(int Start, int Length, string Input, bool Display, bool Existing)
{
    public EquationAlignment Alignment { get; init; } = EquationAlignment.Center;

    // Keep ordinary display math unchanged. TeX readers ignore a leading comment.
    public static (string Body, EquationAlignment Alignment) ReadDisplay(string source)
    {
        int line = source.AsSpan().IndexOfAny('\r', '\n');
        if (line < 0) return (source, EquationAlignment.Center);
        var alignment = source[..line].Trim() switch
        {
            "% tern-align: left" => EquationAlignment.Left,
            "% tern-align: right" => EquationAlignment.Right,
            _ => EquationAlignment.Center
        };
        return alignment == EquationAlignment.Center ? (source, alignment) : (source[line..].TrimStart('\r', '\n'), alignment);
    }

    public static EquationEdit? TypedMarker(string source, int caret, CancellationToken token = default)
    {
        var start = caret - 2;
        if (start < 0 || caret > source.Length || !source.AsSpan(start, 2).SequenceEqual("$$")
            || start > 0 && source[start - 1] is '$' or '\\' || caret < source.Length && source[caret] == '$') return null;
        var target = new EquationEdit(start, 2, "", true, false);
        // Only accept an opening delimiter. In particular a closing delimiter, code
        // fence or inline code must never open the dialog or consume surrounding text.
        foreach (var node in MarkdownPipelines.Parse(source, MarkdownProfile.Extended, token).Descendants())
        {
            token.ThrowIfCancellationRequested();
            if (node.Span.Start > start || node.Span.End < start) continue;
            if (node is MathBlock math)
            {
                if (math.Span.Start != start) return null;
                // An unfinished opening fence at EOF can include Markdig's synthetic newline.
                var span = source.AsSpan(start, Math.Min(source.Length, math.Span.End + 1) - start).TrimEnd();
                if (span.Length >= 4 && span.EndsWith("$$", StringComparison.Ordinal))
                    return span[2..^2].IsWhiteSpace() ? target with { Length = span.Length } : null;
                return target;
            }
            if (node is CodeBlock or HtmlBlock or MathInline or Markdig.Syntax.Inlines.CodeInline) return null;
        }
        return target.Replace(source, "x", true, "\n", token) == null ? null : target;
    }

    public static EquationEdit Locate(string source, int start, int length, CancellationToken token = default)
    {
        foreach (var node in MarkdownPipelines.Parse(source, MarkdownProfile.Extended, token).Descendants())
        {
            token.ThrowIfCancellationRequested();
            if (node is not (MathInline or MathBlock)) continue;
            var from = node.Span.Start;
            var end = node.Span.End + 1;
            if (from < 0 || end > source.Length || from > start || end < start + length) continue;
            var block = node is MathBlock;
            var marker = block ? "$$" : "$";
            var span = source[from..end].TrimEnd('\r', '\n');
            if (span.Length <= 2 * marker.Length || !span.StartsWith(marker, StringComparison.Ordinal)
                || !span.EndsWith(marker, StringComparison.Ordinal)) continue;
            var body = span[marker.Length..^marker.Length].Trim();
            if (body.Contains('$')) continue;
            var (input, alignment) = block ? ReadDisplay(body) : (body, EquationAlignment.Center);
            return new(from, span.Length, input, block, true) { Alignment = alignment };
        }
        return new(start, length, source.Substring(start, length), true, false);
    }

    public EditResult? Replace(string source, string latex, bool display, string newline, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(latex) || latex.Contains('$')) return null;
        var body = latex.Trim().ReplaceLineEndings(newline);
        if (!display && body.AsSpan().IndexOfAny('\n', '\r') >= 0) return null;
        var prefix = Alignment switch
        {
            EquationAlignment.Left => "% tern-align: left" + newline,
            EquationAlignment.Right => "% tern-align: right" + newline,
            _ => ""
        };
        var markup = display ? "$$" + newline + prefix + body + newline + "$$" : "$" + body + "$";
        var before = display && Start > 0 && source[Start - 1] is not ('\n' or '\r') ? newline + newline : "";
        var end = Start + Length;
        var after = display && end < source.Length && source[end] is not ('\r' or '\n') ? newline + newline : "";
        var insertion = before + markup + after;
        var edit = new EditResult([new TextEdit(Start, Length, insertion)], Start + insertion.Length, 0);
        // Verify the exact span. Adjacent currency, code, escaping and Markdown containers can consume delimiters.
        var check = Locate(edit.ApplyTo(source), Start + before.Length, markup.Length, token);
        return check.Existing && check.Input == body && check.Display == display && check.Length == markup.Length
            && (!display || check.Alignment == Alignment) ? edit : null;
    }
}
