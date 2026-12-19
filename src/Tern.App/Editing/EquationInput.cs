using System.Text;
using System.Text.RegularExpressions;
using Tern.Rendering.Mathematics;

namespace Tern.App.Editing;

/// <summary>Converts calculator notation to the subset read by Tern's local typesetter. Never evaluates input.</summary>
public sealed record EquationInput(string Latex, string? Problem = null, string[]? Choices = null)
{
    public const string Empty = "□";
    public static EquationInput Read(string text, bool latex = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return new("", "Enter an equation or choose a tool to begin.");
        if (text.Length > MathText.MaxLength) return new("", "This equation is too long. Split it into smaller equations.");
        text = text.Trim();
        if (text.StartsWith("$$", StringComparison.Ordinal) && text.EndsWith("$$", StringComparison.Ordinal) && text.Length > 4)
        { text = text[2..^2].Trim(); latex = true; }
        else if (text.StartsWith('$') && text.EndsWith('$') && text.Length > 2)
        { text = text[1..^1].Trim(); latex = true; }
        if (text.Length == 0) return new("", "Enter a formula between the dollar signs.");
        if (text.Contains('$')) return new("", "Paste only one formula at a time.");
        if (latex) return Check(text);
        try
        {
            text = text.Replace("²", "^2", StringComparison.Ordinal).Replace("³", "^3", StringComparison.Ordinal)
                .Replace("**", "^", StringComparison.Ordinal).Replace("!=", "≠", StringComparison.Ordinal);
            var parser = new Calculator(text);
            return Check(parser.Parse());
        }
        catch (Ambiguous ex) { return new("", "Which formula did you mean?", ex.Choices); }
        catch (FormatException ex) { return new("", ex.Message); }
    }

    private static EquationInput Check(string source)
    {
        if (source.Contains(Empty, StringComparison.Ordinal))
            return new(source, "Fill in each empty box before inserting the equation.");
        if (Regex.IsMatch(source, @"\{\s*\}", RegexOptions.NonBacktracking))
            return new(source, "Fill in the empty braces before inserting the equation.");
        if (Regex.IsMatch(source, @"[=+\-*/^_<>×÷±]\s*$", RegexOptions.NonBacktracking))
            return new(source, "Add a value after the last symbol.");
        var result = MathText.Render(source);
        if (result.IsError)
            return new(source, $"Check the formula near character {result.ErrorPosition + 1}. {result.ErrorMessage}");
        return new(source, result.Root == null ? "Enter a formula." : Validate(result.Root));
    }

    private static bool Zero(MathNode node) => node switch
    {
        MathRun { Kind: MathRunKind.Number } n => n.Text.Contains('0') && n.Text.All(c => c is '0' or '.'),
        MathGroup { Children: [var single] } => Zero(single),
        MathGroup { Children: [MathRun { Text: "+" or "-" or "−" }, var number] } => Zero(number),
        MathDelimited { Left: "(", Right: ")" } d => Zero(d.Body),
        _ => false
    };

    private static string? Validate(MathNode node)
    {
        switch (node)
        {
            case MathMatrix matrix:
                foreach (var row in matrix.Rows)
                {
                    if (matrix.Kind == MathMatrixKind.Matrix && (row.Count != matrix.Rows[0].Count
                        || row.Any(c => c is MathGroup { Children.Count: 0 })))
                        return "Fill all matrix cells and use the same number of columns in each row.";
                    foreach (var cell in row)
                        if (Validate(cell) is { } problem) return problem;
                }
                return matrix.Rows.Count == 0 ? "Enter at least one matrix cell." : null;
            case MathGroup group:
                if (group.Children.LastOrDefault(c => c is not MathSpace) is MathRun
                    { Text: "+" or "-" or "−" or "=" or "×" or "÷" or "/" or "±" or "⋅" })
                    return "Add a value after the last symbol in this part.";
                foreach (var child in group.Children)
                    if (Validate(child) is { } problem) return problem;
                break;
            case MathFraction fraction:
                if (fraction.HasRule && Zero(fraction.Denominator)) return "The bottom number of a fraction cannot be zero.";
                return Validate(fraction.Numerator) ?? Validate(fraction.Denominator);
            case MathRoot root:
                if (root.Index != null && Zero(root.Index)) return "The root index cannot be zero.";
                return Validate(root.Radicand) ?? (root.Index == null ? null : Validate(root.Index));
            case MathScripts scripts:
                return Validate(scripts.Base) ?? (scripts.Superscript == null ? null : Validate(scripts.Superscript))
                    ?? (scripts.Subscript == null ? null : Validate(scripts.Subscript));
            case MathDelimited d: return Validate(d.Body);
            case MathAccent a: return Validate(a.Base);
        }
        return null;
    }

    private sealed class Ambiguous(params string[] choices) : Exception
    {
        public string[] Choices { get; } = choices;
    }

    private sealed class Calculator(string text)
    {
        private int _at;
        private int _depth;
        private char Next
        {
            get
            {
                while (_at < text.Length && char.IsWhiteSpace(text[_at])) _at++;
                return _at < text.Length ? text[_at] : '\0';
            }
        }

        public string Parse()
        {
            var value = Expression();
            if (_at != text.Length) throw new FormatException($"Check the symbol at position {_at + 1} or add parentheses.");
            return value;
        }

        private string Expression()
        {
            if (++_depth > MathText.MaxDepth) throw new FormatException("There are too many nested parts. Simplify the expression.");
            var value = new StringBuilder(Product());
            while (Next is '+' or '-' or '−' or '=' or '±' or '<' or '>' or '≤' or '≥' or '≠' or '≈')
            {
                char op = text[_at++];
                if (op is '<' or '>' && Next == '=') { _at++; op = op == '<' ? '≤' : '≥'; }
                value.Append(op switch { '±' => @"\pm ", '−' => "-", '≤' => @"\leq ", '≥' => @"\geq ",
                    '≠' => @"\neq ", '≈' => @"\approx ", _ => op.ToString() });
                value.Append(Product());
            }
            _depth--;
            return value.ToString();
        }

        private string Product()
        {
            var value = new StringBuilder(Factor());
            int fractions = 0;
            while (Next is '*' or '×' or '·' or '/' or '÷' or '(' or '√' or '∞' || char.IsLetterOrDigit(Next))
            {
                var sign = Next;
                if (sign is '/' or '÷')
                {
                    if (++fractions > MathText.MaxDepth) throw new FormatException("Split this long chain of fractions.");
                    _at++;
                    var grouped = Next == '(';
                    var start = _at;
                    if (Next is '\0' or ')') throw new FormatException("Enter the bottom number after /, for example 3/4.");
                    var denominator = Factor();
                    var end = _at;
                    if (!grouped && (char.IsLetterOrDigit(Next) || Next == '('))
                    {
                        var tail = _at;
                        Factor();
                        while (char.IsLetterOrDigit(Next) || Next == '(') Factor();
                        throw new Ambiguous(text[..end].TrimEnd() + " * " + text[tail..],
                            text[..start] + "(" + text[start.._at].TrimEnd() + ")" + text[_at..]);
                    }
                    var numerator = value.ToString();
                    value.Clear().Append(@"\frac{").Append(Unwrap(numerator)).Append("}{").Append(Unwrap(denominator)).Append('}');
                }
                else
                {
                    if (sign is '*' or '×' or '·')
                    {
                        _at++;
                        value.Append(sign == '·' ? @"\cdot " : @"\times ");
                    }
                    value.Append(Factor());
                }
            }
            return value.ToString();
        }

        private static string Unwrap(string part)
        {
            if (!part.StartsWith('(') || !part.EndsWith(')')) return part;
            int depth = 0;
            for (int i = 0; i < part.Length - 1; i++)
            {
                if (part[i] == '(') depth++;
                if (part[i] == ')' && --depth == 0) return part;
            }
            return part[1..^1];
        }

        private string Factor()
        {
            var prefix = Next is '-' or '−' or '+' ? text[_at++].ToString() : "";
            var value = Atom();
            var power = false;
            var index = false;
            while (Next is '^' or '_')
            {
                var op = text[_at++];
                if (op == '^' ? power : index) throw new FormatException("Group repeated powers or subscripts with parentheses, like x^(2^3).");
                if (op == '^') power = true; else index = true;
                var sign = Next is '-' or '−' or '+' ? text[_at++].ToString() : "";
                value += op + "{" + sign + Unwrap(Atom()) + "}";
            }
            return prefix + value;
        }

        private string Atom()
        {
            var c = Next;
            if (c == '\0') throw new FormatException("Add a value after the last symbol.");
            if (c == ')') throw new FormatException("Enter a value before the closing parenthesis.");
            if (c == '√')
            {
                _at++;
                if (++_depth > MathText.MaxDepth) throw new FormatException("Use fewer nested roots.");
                var radicand = Atom();
                _depth--;
                return @"\sqrt{" + Unwrap(radicand) + "}";
            }
            var start = _at;
            if (c == '(')
            {
                _at++;
                var expression = Expression();
                if (Next != ')') throw new FormatException("Add a closing parenthesis after this expression.");
                _at++;
                return "(" + expression + ")";
            }
            if (char.IsAsciiDigit(c) || c == '.')
            {
                while (char.IsAsciiDigit(Peek)) _at++;
                if (Peek == '.') { _at++; while (char.IsAsciiDigit(Peek)) _at++; }
                if (Peek == '.' || text[start.._at] == ".") throw new FormatException("Check the decimal point in this number.");
                return text[start.._at];
            }
            if (c == '□') { _at++; return Empty; }
            if (c == '∞') { _at++; return @"\infty "; }
            if (!char.IsLetter(c))
                throw new FormatException(c == '\\' ? "Use the LaTeX tab for commands beginning with a backslash."
                    : $"Enter a number, letter or expression at position {start + 1}.");
            while (char.IsLetter(Peek)) _at++;
            var word = text[start.._at];
            var name = word.ToLowerInvariant();
            if (Next != '(' || name is not ("sqrt" or "√" or "root" or "frac" or "sum" or "product" or "integral"
                or "sin" or "cos" or "tan" or "ln" or "log" or "exp" or "abs" or "hat" or "bar" or "vec"))
            {
                if (name is "sqrt" or "root" or "integral" or "sum" or "frac" or "product")
                    throw new FormatException($"Put the expression in parentheses after {word}.");
                return word is "pi" or "theta" or "alpha" or "beta" or "gamma" or "sigma" or "infty" or "mu"
                    ? "\\" + word + " " : word;
            }
            _at++;
            var args = new List<string> { Expression() };
            while (Next == ',') { _at++; args.Add(Expression()); }
            if (Next != ')') throw new FormatException($"Close the parentheses for {word}.");
            _at++;
            var count = name switch { "root" or "frac" => 2, "sum" or "product" => 3, "integral" => 4, _ => 1 };
            if (args.Count != count) throw new FormatException($"Enter {count} parts for {word}, separated by commas.");
            return name switch
            {
                "sqrt" or "√" => @"\sqrt{" + args[0] + "}",
                "root" => @"\sqrt[" + args[0] + "]{" + args[1] + "}",
                "frac" => @"\frac{" + args[0] + "}{" + args[1] + "}",
                "sum" or "product" => (name == "sum" ? @"\sum" : @"\prod") + "_{" + args[0] + "}^{" + args[1] + "}{" + args[2] + "}",
                "integral" => @"\int_{" + args[0] + "}^{" + args[1] + "}{" + args[2] + @"}\,d{" + args[3] + "}",
                "abs" => @"\left|" + args[0] + @"\right|",
                "hat" or "bar" or "vec" => "\\" + name + "{" + args[0] + "}",
                _ => "\\" + name + "(" + args[0] + ")"
            };
        }

        private char Peek => _at < text.Length ? text[_at] : '\0';
    }
}
