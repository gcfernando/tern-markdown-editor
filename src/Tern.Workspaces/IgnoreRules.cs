using System.Text;
using System.Text.RegularExpressions;

namespace Tern.Workspaces;

/// <summary>
/// A small gitignore-compatible rule set: <c>#</c> comments, <c>*</c>, <c>**</c>, <c>?</c>, <c>[abc]</c> classes,
/// trailing <c>/</c> for directories only, a leading or inner <c>/</c> to anchor at the root, <c>!</c> negation
/// and backslash escapes. The last matching rule wins. Because ignored directories are never entered,
/// a file inside an ignored directory cannot be re-included (same as git).
/// </summary>
public sealed class IgnoreRules
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    public const string RegexPrefix = "regex:";
    private const string DirectoryRegexPrefix = "directory-regex:";
    private const int MaxExpressionLength = 512;
    private static readonly TimeSpan ExpressionTimeout = TimeSpan.FromMilliseconds(20);

    private readonly List<Rule> _rules = [];

    public static bool IsExpression(string value) => value.StartsWith(RegexPrefix, StringComparison.Ordinal);

    public static string FolderPattern(string name) => IsExpression(name)
        ? DirectoryRegexPrefix + name[RegexPrefix.Length..]
        : name.Replace("[", "\\[", StringComparison.Ordinal) + "/";

    public static string? ValidatePattern(string line, bool folders)
    {
        if (string.IsNullOrEmpty(line)) return null;
        try
        {
            if (folders)
            {
                if (IsExpression(line)) _ = CompileExpression(line[RegexPrefix.Length..], false);
                else if (line.Trim('/', '\\').IndexOfAny(['/', '\\', '*', '?']) >= 0)
                    return "Enter a folder name or start a regular expression with regex:.";
            }
            else
            {
                var candidate = line.StartsWith('!') ? line[1..] : line;
                if (IsExpression(candidate)) _ = CompileExpression(candidate[RegexPrefix.Length..], false);
            }
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return ex.Message;
        }
    }

    private static Regex CompileExpression(string expression, bool caseInsensitive)
    {
        if (expression.Length is 0 or > MaxExpressionLength)
            throw new ArgumentException($"Enter a regular expression of 1–{MaxExpressionLength} characters.");
        // The linear-time engine prevents catastrophic backtracking, even on long paths.
        var options = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
        if (caseInsensitive) options |= RegexOptions.IgnoreCase;
        return new Regex(expression, options, ExpressionTimeout);
    }

    public static IgnoreRules Empty { get; } = new();

    public int Count => _rules.Count;

    public static IgnoreRules Parse(string content, bool caseInsensitive)
    {
        var rules = new IgnoreRules();
        foreach (var raw in content.Split('\n'))
        {
            rules.Add(raw.TrimEnd('\r'), caseInsensitive);
        }

        return rules;
    }

    public static IgnoreRules FromPatterns(IEnumerable<string> patterns, bool caseInsensitive)
    {
        var rules = new IgnoreRules();
        foreach (var pattern in patterns)
        {
            if (string.IsNullOrEmpty(pattern)) continue;
            try { rules.Add(pattern, caseInsensitive, allowExpressions: true); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                // Older or manually edited settings may contain invalid patterns.
            }
        }

        return rules;
    }

    /// <summary>Adds all rules from another set after the existing ones, so they take precedence.</summary>
    public void AddRange(IgnoreRules other) => _rules.AddRange(other._rules);

    /// <summary>Whether a path relative to the workspace root (forward slashes) is ignored.</summary>
    public bool IsIgnored(string relativePath, bool isDirectory)
    {
        var ignored = false;
        foreach (var rule in _rules)
        {
            if (rule.DirectoryOnly && !isDirectory)
            {
                continue;
            }

            if (rule.Matches(relativePath))
            {
                ignored = !rule.Negated;
            }
        }

        return ignored;
    }

    private void Add(string line, bool caseInsensitive, bool allowExpressions = false)
    {
        if (allowExpressions)
        {
            var negatedExpression = line.StartsWith('!');
            var candidate = negatedExpression ? line[1..] : line;
            var folderExpression = candidate.StartsWith(DirectoryRegexPrefix, StringComparison.Ordinal);
            if (folderExpression || IsExpression(candidate))
            {
                var prefixLength = folderExpression ? DirectoryRegexPrefix.Length : RegexPrefix.Length;
                _rules.Add(new Rule(CompileExpression(candidate[prefixLength..], caseInsensitive),
                    negatedExpression, folderExpression, folderExpression, ExcludeOnTimeout: !negatedExpression));
                return;
            }
        }

        // Trailing spaces are insignificant unless escaped.
        var text = line;
        while (text.EndsWith(' ') && !text.EndsWith("\\ ", StringComparison.Ordinal))
        {
            text = text[..^1];
        }

        if (text.Length == 0 || text[0] == '#')
        {
            return;
        }

        var negated = false;
        if (text[0] == '!')
        {
            negated = true;
            text = text[1..];
        }

        var directoryOnly = false;
        if (text.EndsWith('/'))
        {
            directoryOnly = true;
            text = text.TrimEnd('/');
        }

        if (text.Length == 0)
        {
            return;
        }

        var anchored = text.Contains('/', StringComparison.Ordinal);
        text = text.TrimStart('/');
        if (text.Length == 0)
        {
            return;
        }

        var options = RegexOptions.CultureInvariant | RegexOptions.Compiled;
        if (caseInsensitive)
        {
            options |= RegexOptions.IgnoreCase;
        }

        var body = Translate(text);
        // An unanchored pattern may match at any depth; a directory match also covers everything beneath it.
        var prefix = anchored ? "^" : "^(?:.*/)?";
        _rules.Add(new Rule(new Regex(prefix + body + "(?:/.*)?$", options, RegexTimeout), negated, directoryOnly));
    }

    private static string Translate(string glob)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            switch (c)
            {
                case '*':
                    if (i + 1 < glob.Length && glob[i + 1] == '*')
                    {
                        i++;
                        var atSegmentStart = i - 1 == 0 || glob[i - 2] == '/';
                        var followedBySlash = i + 1 < glob.Length && glob[i + 1] == '/';
                        if (atSegmentStart && followedBySlash)
                        {
                            i++;
                            builder.Append("(?:.*/)?");
                        }
                        else
                        {
                            builder.Append(".*");
                        }
                    }
                    else
                    {
                        builder.Append("[^/]*");
                    }

                    break;
                case '?':
                    builder.Append("[^/]");
                    break;
                case '[':
                    var close = glob.IndexOf(']', i + 2);
                    if (close < 0)
                    {
                        builder.Append("\\[");
                    }
                    else
                    {
                        var set = glob[(i + 1)..close];
                        if (set.StartsWith('!'))
                        {
                            set = "^" + set[1..];
                        }

                        builder.Append('[').Append(set.Replace("\\", "\\\\", StringComparison.Ordinal)).Append(']');
                        i = close;
                    }

                    break;
                case '\\' when i + 1 < glob.Length:
                    i++;
                    builder.Append(Regex.Escape(glob[i].ToString()));
                    break;
                default:
                    builder.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }

        return builder.ToString();
    }

    private sealed record Rule(Regex Pattern, bool Negated, bool DirectoryOnly, bool MatchNameOnly = false, bool ExcludeOnTimeout = false)
    {
        public bool Matches(string relativePath)
        {
            try
            {
                return Pattern.IsMatch(MatchNameOnly ? relativePath.AsSpan((relativePath.LastIndexOf('/') + 1)..) : relativePath.AsSpan());
            }
            catch (RegexMatchTimeoutException)
            {
                return ExcludeOnTimeout;
            }
        }
    }
}
