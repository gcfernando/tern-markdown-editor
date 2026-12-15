namespace Tern.App.Help;

/// <summary>Offline task vocabulary for Tern help; no model or network request.</summary>
public static class GuideQuery
{
    private static readonly string[] AiChoiceTerms = ["benefit", "advantage", "disadvantage", "without", "assistance", "modify", "modifying", "creating"];

    private static readonly HashSet<string> Fillers = new(StringComparer.Ordinal)
    { "how", "do", "does", "i", "we", "can", "could", "would", "should", "to", "use", "using", "the", "a", "an", "for", "in", "on", "with", "my", "me", "please", "tern", "what", "is", "are", "of", "it", "want", "make", "where", "why", "when", "explain", "show", "tell", "about", "help", "beginner", "beginners", "simply" };

    private static readonly Dictionary<string, string> HelpTerms = new(StringComparer.Ordinal)
    {
        ["picture"] = "image", ["pictures"] = "image", ["photo"] = "image", ["photos"] = "image",
        ["screenshot"] = "image", ["image"] = "image", ["checklist"] = "checklist", ["table"] = "table",
        ["column"] = "column", ["workspace"] = "workspace", ["shortcut"] = "shortcut", ["keyboard"] = "keyboard",
        ["search"] = "search", ["preview"] = "preview", ["history"] = "history", ["recovery"] = "recovery",
        ["settings"] = "settings", ["export"] = "export", ["markdown"] = "markdown", ["connection"] = "connection",
        ["heading"] = "heading", ["document"] = "document", ["library"] = "library", ["inspector"] = "inspector",
        ["theme"] = "theme", ["folder"] = "folder", ["template"] = "template", ["privacy"] = "privacy",
        ["note"] = "note", ["notes"] = "note", ["files"] = "file", ["documents"] = "document",
        ["workspaces"] = "workspace", ["columns"] = "column", ["versions"] = "version", ["tasks"] = "task"
    };

    public static string[] Words(string? text) => Words(text, default);

    public static string[] Words(string? text, CancellationToken cancellationToken)
    {
        var words = Tokens(text, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (words.Contains("ai", StringComparer.Ordinal) && words.Any(w => w is "benefit" or "benefits" or "advantage" or "advantages" or "disadvantage" or "disadvantages"))
            return ["ai"];
        // Document context should not prevent a specific task such as “AI for MD files”.
        return words.Any(w => w is not ("markdown" or "file" or "files" or "document" or "documents"))
            ? words.Where(w => w is not ("markdown" or "file" or "files" or "document" or "documents")).ToArray() : words;
    }

    private static string[] Tokens(string? text, CancellationToken cancellationToken = default)
    {
        var source = text ?? "";
        var characters = new char[source.Length];
        for (var i = 0; i < source.Length; i++)
        {
            if ((i & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            characters[i] = char.IsLetterOrDigit(source[i]) ? char.ToLowerInvariant(source[i]) : ' ';
        }
        var normalized = new string(characters).Replace("artificial intelligence", "ai", StringComparison.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        var count = 0;
        foreach (var word in normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if ((count++ & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            if (Fillers.Contains(word)) continue;
            var mapped = word switch
            {
                "md" => "markdown", "chatgpt" or "chatbot" => "ai", "saving" or "saved" or "saves" => "save",
                "printing" => "print", "searching" => "search", "formatting" => "format", "opening" => "open",
                "connections" or "connect" or "connecting" => "connection", "scrolling" => "scroll", "headings" => "heading",
                "exports" or "exporting" => "export", "shortcuts" => "shortcut", "themes" => "theme",
                "pictures" or "picture" or "images" => "image", "pasting" => "paste", "recovered" or "recovering" => "recovery",
                _ => word
            };
            if (seen.Add(mapped)) result.Add(mapped);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result.ToArray();
    }

    public static bool Matches(string text, IReadOnlyList<string> words) => Matches(text, words, default);

    public static bool IsRecentFilesRequest(IReadOnlyCollection<string> words) =>
        words.Contains("recent", StringComparer.Ordinal)
        && words.Any(word => word is "open" or "reopen" or "browse" or "more")
        && !words.Any(word => word is "clear" or "remove" or "discarded" or "closed" or "tab" or "tabs");

    public static bool Matches(string text, IReadOnlyList<string> words, CancellationToken cancellationToken)
    {
        if (words.Count == 0) return true;
        var tokens = Tokens(text, cancellationToken);
        for (var i = 0; i < words.Count; i++)
        {
            if ((i & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            var word = words[i];
            if (!tokens.Contains(word, StringComparer.Ordinal)
                && (word.Length <= 2 || !text.Contains(word, StringComparison.OrdinalIgnoreCase))) return false;
        }
        return true;
    }

    public static string CorrectHelpTerm(string word)
    {
        if (HelpTerms.TryGetValue(word, out var exact)) return exact;
        if (word.Length is < 5 or > 16) return word;
        var maximum = word.Length >= 7 ? 2 : 1;
        var best = maximum + 1;
        string? match = null;
        foreach (var (term, meaning) in HelpTerms)
        {
            if (Math.Abs(word.Length - term.Length) > maximum) continue;
            var distance = EditDistance(word, term);
            if (distance < best) { best = distance; match = meaning; }
            else if (distance == best && match != meaning) match = null;
        }
        return match ?? word;
    }

    private static int EditDistance(string left, string right)
    {
        Span<int> before = stackalloc int[17];
        Span<int> previous = stackalloc int[17];
        Span<int> current = stackalloc int[17];
        for (var j = 0; j <= right.Length; j++) previous[j] = j;
        for (var i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
            {
                var cost = left[i - 1] == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + cost);
                if (i > 1 && j > 1 && left[i - 1] == right[j - 2] && left[i - 2] == right[j - 1])
                    current[j] = Math.Min(current[j], before[j - 2] + 1);
            }
            var reusable = before; before = previous; previous = current; current = reusable;
        }
        return previous[right.Length];
    }

    public static string? Lesson(string? query)
    {
        var question = query ?? "";
        if (Words(query).Contains("ai", StringComparer.Ordinal) && AiChoiceTerms.Any(w => question.Contains(w, StringComparison.OrdinalIgnoreCase))) return "ai-choice";
        var words = Words(query);
        if (words.Contains("ai", StringComparer.Ordinal)) return "ai";
        if (words.Any(w => w is "image" or "paste" or "clipboard" or "attachment")) return "images";
        if (words.Any(w => w is "recovery" or "recover" or "undo" or "mistake" or "delete")) return "recover";
        if (words.Any(w => w is "practice" or "practise")) return "practice";
        if (words.Contains("print", StringComparer.Ordinal)) return "print";
        if (words.Contains("save", StringComparer.Ordinal)) return "save";
        if (words.Contains("pdf", StringComparer.Ordinal)) return "pdf";
        if (words.Contains("format", StringComparer.Ordinal)) return "format";
        return null;
    }
}
