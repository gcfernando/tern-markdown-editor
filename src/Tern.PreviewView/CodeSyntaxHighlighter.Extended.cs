using Tern.Markdown;

namespace Tern.PreviewView;

internal static partial class CodeSyntaxHighlighter
{
    private readonly record struct LexicalRules(string? Line = null, string? Open = null, string? Close = null,
        string Quotes = "\"'", bool Nested = false);

    private static LexicalRules Rules(string syntax) => syntax switch
    {
        "c-like" or "c-like-i" or "style" => new("//", "/*", "*/"),
        "hash-c" => new("#", "/*", "*/"),
        "hash" or "hash-i" => new("#"),
        "ada" or "ada-i" => new("--"),
        "abap-i" => new("\"", Quotes: "'`"),
        "k" => new("/", Quotes: "\""),
        "batch-i" => new(Quotes: "\""),
        "hs" => new("--", "{-", "-}", Nested: true),
        "ml" => new(null, "(*", "*)", "\"", Nested: true),
        "pascal-i" => new("//", "(*", "*)", "'"),
        "lua" => new("--", "--[[", "]]"),
        "lisp" or "lisp-i" => new(";", "#|", "|#", "\"", true),
        "wat" => new(";;", "(;", ";)", "\"", true),
        "percent" or "percent-i" => new("%", "/*", "*/"),
        "tex" => new("%", Quotes: ""),
        "basic-i" => new("'", Quotes: "\""),
        "asm-i" or "semi" or "semi-i" or "gcode-i" or "grammar" => new(";"),
        "bang" or "bang-i" => new("!"),
        "smalltalk" => new(null, "\"", "\"", "'"),
        "xquery" => new(null, "(:", ":)", Nested: true),
        "sql-i" => new("--", "/*", "*/"),
        "forth-i" => new("\\", "(", ")", "\""),
        "xbase-i" => new("&&", "/*", "*/"),
        "cobol-i" => new("*>"),
        "j" => new("NB.", Quotes: "'"),
        "m4" => new("dnl", Quotes: ""),
        "mermaid" => new("%%"),
        "uml-i" => new("'", "/'", "'/", "\""),
        "template" => new(null, "{#", "#}"),
        "algol-i" => new(null, "comment", ";"),
        "inform-i" => new(null, "[", "]", "\"", true),
        "csv" or "tsv" => new(Quotes: "\""),
        "regex" or "brainfuck" or "apl" => new(syntax == "apl" ? "⍝" : null, Quotes: ""),
        _ => new(Quotes: "\"'")
    };

    private static List<CodeToken> Extended(string text, FenceLanguages.Profile profile, CodeLexicalState state, out CodeLexicalState after)
    {
        var syntax = profile.Syntax;
        var rules = Rules(syntax);
        var tokens = new List<CodeToken>();
        int i = 0;
        while (i < text.Length && tokens.Count < MaxTokens)
        {
            var start = i;
            var ch = text[i];
            var rest = text.AsSpan(i);
            CodeTokenKind kind;
            if (syntax == "brainfuck")
            {
                kind = "<>+-[].,".Contains(ch) ? CodeTokenKind.Keyword : CodeTokenKind.Comment;
                i++;
            }
            else if (state.End is not null)
            {
                kind = state.Kind;
                ReadDelimited(text, ref i, ref state);
            }
            else if (syntax == "pascal-i" && ch == '{')
            {
                kind = CodeTokenKind.Comment;
                state = new(End: "}", Kind: kind, Multiline: true);
                i++;
                ReadDelimited(text, ref i, ref state);
            }
            else if (rules.Open is { } open && rest.StartsWith(open, StringComparison.Ordinal))
            {
                kind = CodeTokenKind.Comment;
                state = new(End: rules.Close, Kind: kind, Multiline: true, Depth: 1, NestedStart: rules.Nested ? open : null);
                i += open.Length;
                ReadDelimited(text, ref i, ref state);
            }
            else if (rules.Line is { } comment && rest.StartsWith(comment, StringComparison.Ordinal)
                || syntax == "hash-c" && rest.StartsWith("//")
                || syntax == "batch-i" && rest.StartsWith("::")
                || syntax == "abap-i" && ch == '*' && (i == 0 || text[i - 1] == '\n'))
            {
                kind = CodeTokenKind.Comment;
                while (i < text.Length && text[i] is not ('\r' or '\n')) i++;
            }
            else if (rules.Quotes.Contains(ch))
            {
                kind = CodeTokenKind.String;
                var doubled = syntax is "csv" or "tsv" or "basic-i" or "smalltalk" or "sql-i" or "pascal-i" or "abap-i";
                state = new(End: ch.ToString(), Kind: kind, Escape: !doubled, DoubledEnd: doubled, Multiline: doubled, Depth: 1);
                i++;
                ReadDelimited(text, ref i, ref state);
            }
            else if (char.IsDigit(ch))
            {
                kind = CodeTokenKind.Constant;
                i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '.' or '_')) i++;
            }
            else if (char.IsLetter(ch) || ch == '_')
            {
                i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_' ||
                    text[i] == '-' && syntax is "lisp" or "lisp-i" or "cobol-i" or "style")) i++;
                var word = text[start..i];
                if ((syntax == "batch-i" || syntax == "basic-i") && word.Equals("rem", StringComparison.OrdinalIgnoreCase))
                {
                    kind = CodeTokenKind.Comment;
                    while (i < text.Length && text[i] is not ('\r' or '\n')) i++;
                }
                else if (profile.Constants.Contains(word)) kind = CodeTokenKind.Constant;
                else if (profile.Types.Contains(word)) kind = CodeTokenKind.Type;
                else if (profile.Keywords.Contains(word)) kind = CodeTokenKind.Keyword;
                else if (syntax is "csv" or "tsv") kind = CodeTokenKind.String;
                else if (syntax == "template" && start > 0 && (text[start - 1] == '<' ||
                    start >= 2 && text.AsSpan(start - 2, 2).SequenceEqual("</"))) kind = CodeTokenKind.Type;
                else if (syntax == "gcode-i" && word.Length > 1 && char.IsDigit(word[1])) kind = CodeTokenKind.Function;
                else if (syntax == "tex" && start > 0 && text[start - 1] == '\\') kind = CodeTokenKind.Function;
                else if ((syntax == "style" && Peek(text, i) == ':') || (syntax == "data" && Peek(text, i) == '=')) kind = CodeTokenKind.Type;
                else if (Peek(text, i) == '(') kind = CodeTokenKind.Function;
                else kind = CodeTokenKind.Plain;
            }
            else
            {
                i++;
                kind = char.IsWhiteSpace(ch) ? CodeTokenKind.Plain : syntax switch
                {
                    "regex" => @"\.^$|?*+()[]{}".Contains(ch) ? CodeTokenKind.Keyword : CodeTokenKind.Plain,
                    "csv" or "tsv" => ch is ',' or '\t' ? CodeTokenKind.Keyword : CodeTokenKind.Plain,
                    "markup-text" => "#*=~_:>!-[]".Contains(ch) || ch == (char)96 ? CodeTokenKind.Keyword : CodeTokenKind.Plain,
                    "template" => "{}%@#$<>".Contains(ch) ? CodeTokenKind.Keyword : CodeTokenKind.Plain,
                    _ => char.IsSymbol(ch) || ":=@".Contains(ch) ? CodeTokenKind.Keyword : CodeTokenKind.Plain
                };
                if (syntax == "tsv" && ch == '\t') kind = CodeTokenKind.Keyword;
            }
            Append(tokens, start, i - start, kind);
        }
        if (i < text.Length) { Append(tokens, i, text.Length - i, CodeTokenKind.Plain); state = default; }
        after = state;
        return tokens;
    }
}
