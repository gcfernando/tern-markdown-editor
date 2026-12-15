namespace Tern.Markdown;

/// <summary>Names accepted on Markdown fences and lexical conventions used by the desktop and export renderers.</summary>
public static class FenceLanguages
{
    public sealed record Profile(string Name, string Syntax, IReadOnlySet<string> Keywords, IReadOnlySet<string> Types, IReadOnlySet<string> Constants);

    private static readonly Dictionary<string, Profile> Profiles = Load();
    public static IReadOnlyList<string> Labels { get; } = Array.AsReadOnly(Profiles.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray());

    public static string? SourceLanguage(string? label) =>
        string.Equals(label?.Trim(), "Plain text", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(label?.Trim(), "text", StringComparison.OrdinalIgnoreCase) ? "text"
        : PickerLabels.TryGetValue(label?.Trim() ?? "", out var name) ? name
        : Profiles.TryGetValue(label?.Trim() ?? "", out var profile) ? profile.Name : null;

    public static string DisplayLanguage(string source) => DisplayCanonicalLanguage(SourceLanguage(source) ?? source);

    private static string DisplayCanonicalLanguage(string source) => source switch
    {
        "text" => "Plain text", "csharp" => "C#", "cpp" => "C++", "f#" => "F#", "q#" => "Q#",
        "javascript" => "JavaScript", "typescript" => "TypeScript", "powershell" => "PowerShell",
        "objective-c" => "Objective-C", "webassembly" => "WebAssembly", "autohotkey" => "AutoHotkey",
        "html" => "HTML", "xml" => "XML", "css" => "CSS", "sql" => "SQL", "kql" => "KQL",
        "json" => "JSON", "jsonc" => "JSONC", "json5" => "JSON5", "yaml" => "YAML",
        "toml" => "TOML", "ini" => "INI", "php" => "PHP", "csv" => "CSV", "tsv" => "TSV",
        var name => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name)
    };

    private static readonly IReadOnlyDictionary<string, string> PickerLabels =
        Profiles.Values.Select(profile => profile.Name).Distinct(StringComparer.Ordinal)
            .ToDictionary(DisplayCanonicalLanguage, StringComparer.OrdinalIgnoreCase);

    private static readonly ILookup<string, string> Aliases = Profiles.ToLookup(
        pair => pair.Value.Name, pair => pair.Key, StringComparer.Ordinal);

    public static bool PickerMatches(string source, string query) =>
        DisplayCanonicalLanguage(source).Contains(query, StringComparison.OrdinalIgnoreCase) ||
        Aliases[source].Any(alias => alias.Contains(query, StringComparison.OrdinalIgnoreCase));

    public static Profile? Find(string? info) => Match(info) is { } label ? Profiles[label] : null;

    public static string? Match(string? info)
    {
        if (string.IsNullOrWhiteSpace(info)) return null;
        var label = info.AsSpan().Trim();
        var attribute = label.IndexOf('{');
        if (attribute >= 0) label = label[..attribute].TrimEnd();
        // Multiword names can be followed by Markdown fence metadata.
        var end = Math.Min(64, label.Length);
        while (end > 0)
        {
            if (end == label.Length || char.IsWhiteSpace(label[end]))
            {
                var candidate = label[..end].ToString();
                if (Profiles.ContainsKey(candidate)) return candidate;
            }
            end--;
            while (end > 0 && !char.IsWhiteSpace(label[end])) end--;
            while (end > 0 && char.IsWhiteSpace(label[end - 1])) end--;
        }
        return null;
    }

    private static Dictionary<string, Profile> Load()
    {
        var profiles = new Dictionary<string, Profile>(StringComparer.OrdinalIgnoreCase);
        using var vocabulary = new StreamReader(typeof(FenceLanguages).Assembly.GetManifestResourceStream("Tern.Markdown.fence-vocabulary.txt")!);
        var terms = new Dictionary<string, string[]>();
        while (vocabulary.ReadLine() is { } entry)
        {
            var groups = entry.Split('|');
            terms.Add(groups[0], groups);
        }
        using var stream = typeof(FenceLanguages).Assembly.GetManifestResourceStream("Tern.Markdown.fence-languages.txt")!;
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal)) continue;
            var fields = line.Split('|');
            var names = fields[0].Split(';');
            var syntax = fields[1];
            var comparer = syntax.EndsWith("-i", StringComparison.Ordinal) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var words = fields.Length > 2 ? fields[2].Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
            terms.TryGetValue(names[0], out var additional);
            HashSet<string> Vocabulary(int index) => new((additional?[index] ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries), comparer);
            var keywords = Vocabulary(1);
            keywords.UnionWith(words);
            var profile = new Profile(names[0], syntax, keywords, Vocabulary(2), Vocabulary(3));
            foreach (var name in names) profiles.Add(name, profile);
        }
        return profiles;
    }
}
