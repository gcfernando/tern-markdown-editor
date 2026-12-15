using System.Text;
using System.Text.Json;
using Tern.Markdown;

namespace Tern.App.Editing;

public sealed record CodeBlockTarget(string Language, SourceRange Body)
{
    public string Indent { get; init; } = "";

    public string Unindent(string source, string newline) => Indent.Length == 0 ? source : string.Join(newline,
        source.ReplaceLineEndings("\n").Split('\n').Select(line =>
            line.AsSpan(Math.Min(Indent.Length, line.Length - line.TrimStart(' ').Length)).ToString()));

    public string Reindent(string source, string newline) => Indent.Length == 0 ? source : string.Join(newline,
        source.ReplaceLineEndings("\n").Split('\n').Select(line => line.Length == 0 ? "" : Indent + line));
}

public static class CodeBlockFormatting
{
    public static CodeBlockTarget? At(string text, int caret, MarkdownAnalysis analysis)
    {
        var block = analysis.CodeBlocks.FirstOrDefault(b => b.IsFenced && b.Range.Start <= caret && caret <= b.Range.End);
        if (block is null) return null;
        var lines = analysis.Lines;
        var open = text[lines.LineStart(block.Line)..lines.LineEnd(text, block.Line)];
        var trimmed = open.TrimStart(' ');
        var indentation = open[..(open.Length - trimmed.Length)];
        open = trimmed;
        if (open.Length < 3 || open[0] is not ('`' or '~')) return null;
        var width = open.Length - open.TrimStart(open[0]).Length;
        if (width < 3) return null;
        var last = lines.LineOf(block.Range.End - 1);
        if (last <= block.Line + 1) return null;
        var closing = text.AsSpan(lines.LineStart(last), lines.LineEnd(text, last) - lines.LineStart(last)).Trim();
        if (closing.Length < width || closing.IndexOfAnyExcept(open[0]) >= 0) return null;
        var language = FenceLanguages.Match(open[width..]);
        var body = new SourceRange(lines.LineStart(block.Line + 1), lines.LineEnd(text, last - 1));
        return language is null || body.Length == 0 ? null : new(language, body) { Indent = indentation };
    }

    public static string? Local(string language, string source, string indent, string newline)
    {
        var profile = FenceLanguages.Find(language);
        if (profile?.Name == "php" || profile?.Name == "html") return FormatPage(source, indent, newline);
        if (profile?.Syntax is "c-like" or "c-like-i" or "=c" or "=cpp" or "=csharp" or "=java"
            or "=javascript" or "=typescript" or "=go" or "=rust" or "=kotlin" or "=swift" or "=css")
            return IndentBraceBlocks(source, indent, newline);
        if (profile?.Syntax != "=json" || language.Equals("ndjson", StringComparison.OrdinalIgnoreCase)
            || language.Equals("jsonl", StringComparison.OrdinalIgnoreCase)) return null;
        using var document = JsonDocument.Parse(source);
        // Keep original number spellings, string escapes, duplicate keys and key order.
        var result = new StringBuilder(source.Length);
        var depth = 0;
        char previous = '\0';
        for (var i = 0; i < source.Length; i++)
        {
            var ch = source[i];
            if (char.IsWhiteSpace(ch)) continue;
            if (ch is '}' or ']') depth--;
            if ((previous is '{' or '[' or ',' || ch is '}' or ']') &&
                !(previous == '{' && ch == '}' || previous == '[' && ch == ']'))
            {
                result.Append(newline);
                for (var d = 0; d < depth; d++) result.Append(indent);
            }
            result.Append(ch);
            if (ch == '"')
            {
                var start = ++i;
                while (source[i] != '"') { if (source[i] == '\\') i++; i++; }
                result.Append(source, start, i - start + 1);
            }
            else if (ch == ':') result.Append(' ');
            else if (ch is '{' or '[') depth++;
            previous = ch;
        }
        return result.ToString();
    }

    // Reindent complete brace-delimited statements. Defer continuations, embedded languages,
    // raw literals and compact multi-statement lines to the reviewed formatter.
    private static string? IndentBraceBlocks(string source, string indent, string newline)
    {
        var lines = source.ReplaceLineEndings("\n").Split('\n');
        var depth = 0;
        var sawBlock = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimStart(' ', '\t');
            var content = line.TrimEnd();
            if (content.Length == 0) continue;
            if (content.StartsWith('#') || content.Contains('`') || content.Contains("\"\"\"", StringComparison.Ordinal)
                || content.Contains("/*", StringComparison.Ordinal) || content.EndsWith('\\')) return null;
            var isComment = content.StartsWith("//", StringComparison.Ordinal);
            var closing = !isComment && content.StartsWith('}');
            var opening = !isComment && content.EndsWith('{');
            var from = closing ? 1 : 0;
            var end = content.Length - (opening ? 1 : 0);
            if (!isComment)
            {
                if (!opening && !closing && !content.EndsWith(';')) return null;
                var quote = '\0';
                for (var j = from; j < end; j++)
                {
                    var c = content[j];
                    if (quote != '\0')
                    {
                        if (c == '\\') j++;
                        else if (c == quote) quote = '\0';
                    }
                    else if (c is '\'' or '"') quote = c;
                    else if (c is '{' or '}' or '/' or '\\' || c == ';' && j != end - 1) return null;
                }
                if (quote != '\0') return null;
            }
            if (closing && --depth < 0) return null;
            lines[i] = string.Concat(Enumerable.Repeat(indent, depth)) + line;
            if (opening)
            {
                if (++depth > 64) return null;
                sawBlock = true;
            }
        }
        return sawBlock && depth == 0 ? string.Join(newline, lines) : null;
    }

    // Whitelist structural page lines. Inline HTML, preformatted elements, multiline PHP strings
    // and other constructs need a language-aware formatter rather than changing visible whitespace.
    private static string? FormatPage(string source, string indent, string newline)
    {
        var tags = new Stack<string>();
        var lines = source.ReplaceLineEndings("\n").Split('\n');
        var php = false;
        var sawPage = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var value = lines[i].Trim();
            if (value.Length == 0) continue;
            var lower = value.ToLowerInvariant();
            if (lower is "</html>" or "</head>" or "</body>")
            {
                if (php || !tags.TryPop(out var tag) || tag != lower[2..^1]) return null;
            }
            else if (value == "?>")
            {
                if (!php) return null;
                php = false;
            }
            else if (php)
            {
                if (!SimpleEcho(value)) return null;
            }
            else if (lower is not ("<html>" or "<head>" or "<body>" or "<!doctype html>" or "<?php")) return null;

            var prefix = string.Concat(Enumerable.Repeat(indent, tags.Count + (php ? 1 : 0)));
            lines[i] = prefix + value;
            if (lower is "<html>" or "<head>" or "<body>")
            {
                if (tags.Count != (lower == "<html>" ? 0 : 1)) return null;
                tags.Push(lower[1..^1]);
                sawPage = true;
            }
            if (lower == "<?php") php = true;
        }
        return sawPage && tags.Count == 0 && !php ? string.Join(newline, lines) : null;
    }

    private static bool SimpleEcho(string line)
    {
        if (!line.StartsWith("echo ", StringComparison.OrdinalIgnoreCase)) return false;
        var literal = line.AsSpan(5).Trim();
        if (literal.Length < 3 || literal[0] is not ('\'' or '"')) return false;
        for (var i = 1; i < literal.Length; i++)
        {
            if (literal[i] == '\\') { i++; continue; }
            if (literal[i] == literal[0]) return literal[(i + 1)..].Trim().SequenceEqual(";");
        }
        return false;
    }
}
