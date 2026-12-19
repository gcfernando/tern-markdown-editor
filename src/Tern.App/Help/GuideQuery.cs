namespace Tern.App.Help;

/// <summary>Offline task vocabulary for Tern help; no model or network request.</summary>
public static class GuideQuery
{
    // Both the reference and the question picker use these everyday task names.
    public static string? TaskGuide(IReadOnlyCollection<string> words)
    {
        if (ControlLabels.TryGetValue(string.Join(' ', words), out var guide)) return guide;
        if (words.Any(w => w is "find" or "button" or "option" or "called" or "click" or "locate" or "control")
            && ControlLabels.TryGetValue(string.Join(' ', words.Where(w => w is not ("find" or "button" or "option" or "called" or "click" or "locate" or "control"))), out guide))
            return guide;
        bool Has(params string[] values) => values.Any(words.Contains);
        if (Has("uninstall", "uninstalling") || Has("delete", "remove") && Has("local") && Has("data")) return "controls.uninstall";
        if (Has("msi", "installer", "installing") || Has("repair", "install") && words.Count == 1) return "controls.setup";
        if (Has("writing") && Has("space") || Has("start") && Has("screen")) return "controls.writing";
        if (Has("format", "formatting", "commands") && Has("disabled", "greyed", "unavailable") && !Has("table", "tables", "math")) return "controls.stylecommands";
        if (Has("double") && Has("dollar") || Has("dollars") && Has("two")) return "controls.mathedit";
        if (Has("math", "maths", "equation", "equations", "formula", "formulas", "fraction", "denominator", "matrix", "latex", "integral", "percentage"))
        {
            if (Has("settings", "preferences", "remember")) return "controls.mathsettings";
            if (Has("align", "alignment", "center", "centre", "left", "right", "inline", "multiline")) return "controls.mathlayout";
            if (Has("zero", "invalid", "error", "denominator", "validation", "wrong") || Has("insert") && Has("disabled")) return "controls.mathvalidate";
            if (Has("disabled", "unavailable", "greyed")) return "controls.stylecommands";
            if (Has("edit", "update", "reopen", "change")) return "controls.mathedit";
            if (Has("matrix", "sum", "integral")) return "controls.mathadvanced";
            if (Has("latex")) return "controls.mathlatex";
            if (Has("library", "percentage", "radius", "template")) return "controls.mathlibrary";
            if (Has("type", "paste", "calculator", "own")) return "controls.mathtype";
            if (Has("fraction", "root", "build", "nested")) return "controls.mathbuild";
            return Tern.App.Commands.CommandIds.MathEquation;
        }
        if (Has("tabs", "tab") && Has("close", "forget", "right") || Has("copy") && Has("path")) return "controls.tabmenu";
        if (Has("git") && Has("filter", "author", "older")) return "controls.gitfilter";
        if (Has("retry") && Has("explore") || Has("retained") && Has("task", "tasks")) return "controls.retained";
        if (Has("explore") && Has("filter", "filters", "ranked", "selected")) return "controls.explorefilters";
        if (Has("previous", "next", "resolved") && Has("conflict", "merge")) return "controls.merge";
        if (Has("validate") && Has("report") && Has("template")) return "controls.templates";
        if (Has("answer") && Has("copy", "cancel") || Has("follow") && Has("up")) return "controls.tutor";
        if (Has("feedback") && Has("steps", "guide", "lesson")) return "controls.helpactions";
        if (Has("activity", "notifications", "logs") && Has("dismiss", "clear", "cancel")) return "controls.dismiss";
        if (Has("activity", "notifications", "logs") || Has("log") && Has("errors", "warnings", "error")) return "controls.activity";
        if (Has("deleted", "disappeared", "missing") && Has("disk", "externally", "outside", "physically")) return "controls.missing";
        if (Has("group", "filter", "workspace") && Has("task", "tasks")) return "controls.tasks";
        if (Has("task", "tasks") && Has("list", "add", "create", "check", "complete", "completed", "done", "mark", "reopen", "tick", "untick")
            || Has("checkbox", "checkboxes", "todo", "checklist", "untick") || Has("tick", "check") && Has("box", "boxes")
            || Has("mark") && Has("done")) return "help.checklist";
        if (Has("compare") && Has("features", "styles") || Has("basic", "github", "extended") && Has("style", "profile", "switch")) return "controls.styles";
        if (Has("table", "tables") && Has("insert", "add", "create", "disabled", "greyed", "unavailable")
            && !Has("column", "row", "columns", "rows", "paste", "contents")) return Tern.App.Commands.CommandIds.InsertTable;
        if (Has("sync", "synchronize") && Has("scroll", "reading")) return "controls.reading";
        if (Has("anchor", "anchors") || Has("browser") && Has("layout")) return "controls.browser";
        if (Has("remote") && Has("image", "load")) return "controls.images";
        if (Has("keys") && Has("by", "assigned") || Has("shortcut") && Has("conflict", "move", "undo")) return "controls.shortcuts";
        if (Has("wrap", "wrapping") && Has("long", "lines")) return "controls.wrap";
        if (Has("scroll", "list") && Has("tabs")) return "controls.tabs";
        return null;
    }
    private static readonly string[] AiChoiceTerms = ["benefit", "advantage", "disadvantage", "without", "assistance", "modify", "modifying", "creating"];

    private static readonly HashSet<string> Fillers = new(StringComparer.Ordinal)
    { "how", "do", "does", "i", "we", "can", "could", "would", "should", "to", "use", "using", "the", "a", "an", "for", "in", "on", "with", "my", "me", "please", "tern", "what", "is", "are", "of", "it", "want", "make", "where", "why", "when", "explain", "show", "tell", "about", "help", "beginner", "beginners", "simply" };

    // Visible labels that are more specific than the parent command. Normalize both sides identically.
    internal static IReadOnlyDictionary<string, string> DisplayLabels { get; } = BuildControlLabels();
    internal static IReadOnlyDictionary<string, string> ControlLabels { get; } = DisplayLabels
        .GroupBy(pair => string.Join(' ', Words(pair.Key)), StringComparer.Ordinal)
        .Where(group => group.Key.Length > 0)
        .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.Ordinal);
    private static Dictionary<string, string> BuildControlLabels()
    {
        var index = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string id, params string[] labels)
        {
            foreach (var label in labels)
            {
                index.Add(label, "controls." + id);
            }
        }
        Add("activity", "Session activity", "Activity", "Filter session activity", "Warnings");
        Add("missing", "File deleted outside Tern", "Recreate missing original");
        Add("destination", "Outside all workspaces", "Choose parent folder", "Creation destination", "Destination folder");
        Add("encoding", "Line endings", "Encoding indicator", "Line ending indicator");
        Add("git", "Open read-only", "Git history and changes");
        Add("quick", "Hide Quick Start tips", "Hide Tern Quick Start tips");
        Add("recycle", "Move to Recycle Bin", "Move folder to Recycle Bin");
        Add("window", "Minimize", "Maximize", "Restore window", "Move window", "Resize window");
        Add("offline", "Offline mode", "Offline switch");
        Add("theme", "Follow System", "Theme choices");
        Add("manage", "Reveal in File Explorer", "Duplicate Folder", "Rename Folder");
        Add("lookup", "Search files and headings", "Search files headings or commands");
        Add("help", "Search Help Center", "Use offline guides only", "Send question");
        Add("panes", "Expand Library", "Expand Source", "Expand Inspector", "Expand Reading preview", "Toggle focus mode");
        Add("privacy", "Change workspace privacy", "Clear saved-text history");
        index.Add("Clear discarded drafts", Tern.App.Commands.CommandIds.RecentlyDiscarded);
        Add("wrap", "Close reference pane", "Wrap long lines", "Reference wrapping");
        Add("linktarget", "Search headings", "Search workspace notes and headings", "Heading in this document", "Workspace note destination", "Link destination", "Choose link target");
        Add("savedsearch", "Save search", "Run saved search", "Forget saved search", "Previous search results", "Next search results", "Previous results", "Next results");
        Add("tabgestures", "Middle click", "Middle click tab", "Double click tab bar", "Double click empty space", "Tab gestures");
        Add("librarykeys", "Library Delete key", "Library keyboard", "Open Library item with Space", "Delete key");
        Add("readinglinks", "Reading links keyboard", "Open link in new tab", "Ctrl click link", "Shift click link", "Tab through links");
        Add("inspectimage", "Inspect image", "Fit image", "Copy image location", "Edit image source", "Zoom image", "Locate image", "Retry image", "Review image access");
        Add("diagramzoom", "Open larger view", "Fit width", "Readable size", "Zoom diagram", "Zoom in", "Zoom out", "Fit diagram to page width");
        Add("blockactions", "Copy code", "Copy code to clipboard", "Edit source", "Copy all source", "Toggle details", "Copy complete source", "Edit complete source");
        Add("findkeys", "Ctrl Alt Enter", "F3", "Shift F3", "Find keyboard", "Replace all shortcut", "Shift Enter");
        Add("tablekeys", "Table dimensions", "Table rows and columns", "Tab between cells", "Shift Tab table", "Navigate table cells");
        Add("pastekeys", "Shift Insert", "Alternate paste shortcut");
        Add("checkpointchoices", "Replace open original", "Restore as unsaved copy", "Save recovered copy", "Discard checkpoint", "Ask later", "Recovery choices");
        Add("resetchoices", "Reset selected", "Search indexes", "Cached online documents and assets", "Session restore list", "Remembered window sizes", "Preferences and keyboard shortcuts", "Recent history including pinned references");
        Add("exportfields", "Document language", "Margins mm", "Margins on each side mm", "Paper size", "HTML appearance", "PDF margins", "Export format", "Show in folder");
        Add("servicefields", "Search AI services", "Search services", "Full AI endpoint", "Connection settings JSON", "Validate key", "Save connection", "Request timeout");
        Add("mcpfields", "MCP server endpoint", "MCP username", "MCP password", "MCP username optional", "MCP password optional", "MCP credentials");
        Add("promptkeys", "Ctrl Enter", "Generate for review", "AI keyboard", "Help keyboard");
        Add("shortcutkeys", "Shortcut recorder", "Record shortcut", "Inactive shortcuts", "Keyboard shortcuts editor");
        Add("dismiss", "Dismiss All", "Dismiss activity");
        Add("about", "Licenses and privacy", "Guides and licenses", "Third-party licences");
        Add("styles", "Compare all", "Compare a feature", "Apply style", "Current document Markdown profile",
            "Markdown Style Explorer", "Use recommendation", "In this document", "Show example", "Back to chooser",
            "Apply Basic", "Apply GitHub", "Apply Extended", "Differences", "Unsupported");
        Add("setup", "Windows installer", "Repair Tern", "Install Tern");
        Add("uninstall", "Uninstall", "No, keep my data", "Yes, delete all local Tern data", "Uninstall and delete data", "Retry cleanup");
        Add("writing", "Your writing space", "Tern Quick Start");
        Add("stylecommands", "Disabled formatting commands");
        Add("mathbuild", "Build visually", "Fraction", "Root", "Power", "Subscript", "Brackets", "More symbols",
            "Add to end", "Edit inside", "Back to enclosing part", "Whole equation");
        Add("mathtype", "Type or paste", "Calculator notation", "1/2x");
        Add("mathlibrary", "Formula library", "Area of a circle", "Customize formula", "Edit individual parts", "Back to formulas");
        Add("mathadvanced", "Sum", "Integral", "Matrix", "New matrix", "Create matrix");
        Add("mathlatex", "LaTeX");
        Add("mathlayout", "Within a sentence", "On its own line", "Align equation");
        Add("mathedit", "$$", "Insert equation", "Update equation");
        Add("mathvalidate", "Equation validation", "Zero denominator");
        Add("mathsettings", "Math Studio settings");
        Add("examples", "Show this tool", "Walk me through", "Skip tutorial", "Exit walkthrough", "Return to guides", "Try a sample document");
        Add("helpactions", "Copy feedback template", "One step at a time", "Mark completed", "Show me where", "Try in a new note");
        Add("smallhelp", "Show guidance", "How to use", "Learn how to use");
        Add("compare", "Synchronize scrolling", "Previous change", "Next change", "Copy all", "View whole file one pane", "Line changes");
        Add("retry", "Retry save", "Retry recovery checkpoint", "Fetch latest from URL", "Change Markdown profile");
        Add("picker", "Forget Recent Entry", "Filter recent files");
        Add("imagecopy", "Copy into document assets portable", "Choose copy folder");
        Add("exportdefaults", "Forget remembered export folders", "Show page numbers by default", "Include front matter properties by default");
        Add("prompts", "Retry generation", "Set up connection", "Send reviewed request", "Include link");
        Add("credentials", "Use custom endpoint", "Technical details", "Advanced service address and protocol", "Delete connection", "Remove stored credential", "Replace stored credential", "API endpoint full URL", "Connection protocol", "Model discovery URL", "Request timeout seconds", "Use suggested limit");
        Add("copilot", "Advanced installed CLI and safety limits", "Try a message");
        Add("mcpserver", "Use Azure DevOps template", "Advanced server compatibility and limits", "Bearer token optional", "Local command configuration JSON", "Azure DevOps organization", "How does the server connect", "Delete saved connection", "Advanced operational limits");
        Add("notes", "Find my notes", "Choose other notes", "Select none", "Add a note", "Finish reading my notes", "Search a different folder", "Search with my words", "Get my answer", "Refresh notes", "Turn off Private");
        Add("report", "Check printer again", "Copy for email", "Preview report", "What needs checking", "I reviewed this report", "Missing information", "Edit more report details", "Use this checked report", "Ask AI to correct these issues");
        Add("taskconflict", "Resolve saved task", "Choose which task to keep", "Retry opening", "Set aside older copy", "Delete older saved copy", "Keep older copy", "Keep current question", "Open saved task", "Decide later");
        index.Add("File changed on disk", "problem.diskConflict");
        Add("diskchoice", "Replace disk with mine", "Use disk version", "Save my copy", "Discard my edits and reload");
        Add("damaged", "Show files", "Delete damaged files", "Discard recovered text", "Some recovery files could not be read");
        Add("anchorupdates", "Review anchor updates", "Apply reviewed link updates", "Apply reviewed changes", "Keep links unchanged", "Keep notes unchanged");
        Add("palettegroups", "All commands", "Suggested commands", "Rebuild this workspace's search index", "Rebuild search index");
        Add("privatework", "Close and discard", "Keep Tern open", "Clear drafts", "Close private Explore tasks");
        Add("explorefilters", "All types", "Last 24 hours", "Last 7 days", "Last 30 days", "Scope and AI", "Everything in this workspace including nested folders and workspaces");
        Add("mcpcontrols", "Insert and AI", "Copy and close", "At the cursor");
        Add("retained", "Keep task");
        Add("templates", "Delete template", "Discard edits");
        Add("servicefields", "Yes continue", "No close");
        Add("imagecopy", "Replace old image goes to Recycle Bin", "Link original");
        Add("shortcuts", "Popular", "Restore defaults", "Unassigned", "Customized");
        Add("duplicatechoice", "Already open", "Replace existing tab", "Open in new tab", "Keep both", "Name already exists");
        Add("savechoice", "Recreate folder", "Save UTF-8 copy", "Replace file", "Don't save");
        Add("merge", "Rebuild result", "Take disk", "Keep mine", "Accept merged text", "Merged result editable");
        Add("mcpcontrols", "Run once", "Close without adding", "Method to run", "As a new section at the end", "Replace the selected text", "At the end of the note");
        Add("spelling", "No Suggestions");
        Add("tabmenu", "Close Tabs to the Right", "Close Other Tabs", "Close and Forget", "Copy Path");
        Add("gitfilter", "Filter by author", "Search Git commits", "Load older commits", "Compare with current file");
        Add("merge", "Next conflict", "Previous conflict", "Mark this conflict resolved");
        Add("fragments", "Leftover save files");
        Add("printpages", "Print preview zoom", "Pages to print");
        Add("exportoptions", "Print page numbers", "Include document properties");
        Add("settingsreset", "Reset category", "Reset all categories to defaults");
        Add("templates", "Manage templates", "Save template", "Validate report template");
        Add("explorefilters", "Filter by type", "Filter by modified time", "Filter by folder", "Change my question", "Change where to look", "Reset filters", "Open selected");
        Add("retained", "Manage kept tasks", "Retry saving", "Discard task");
        Add("models", "Use recommended pair", "Read selected model details", "Validate reasoning", "Custom reasoning value");
        Add("mcpcontrols", "Reload methods", "Run without AI", "Details for this method");
        Add("tutor", "Copy answer", "Cancel answer", "New question");
        Add("destinationhelp", "What is shared", "Open this tool", "Try in practice document", "Destination unavailable");
        Add("clear", "Forget saved image approvals", "Clear favorites", "Clear recent commands", "Clear recent encodings");
        Add("utf8", "Use UTF-8", "Apply on next save", "Reopen with selection");
        Add("urls", "Link details and limits", "Open working copy", "Fetch latest");
        Add("tabs", "List open documents", "Scroll tabs left", "Scroll tabs right");
        Add("toolbar", "Table tools");
        Add("reading", "Sync Source and Reading scrolling", "Use full reading width", "Page up", "Page down", "Go to top");
        Add("browser", "Retry browser layout", "Rebuild preview", "Show empty HTML anchor names");
        Add("images", "Load once", "Always for this file");
        Add("protection", "Run full document analysis", "Document save and recovery details");
        Add("tasks", "Group by file");
        Add("find", "Show in Source", "Previous match", "Next match");
        Add("library", "Remove recent entry");
        Add("roots", "Rescan This Section", "Expand all", "Collapse all", "Collapse Folder");
        Add("add", "Import existing files", "Cancel indexing", "New note here");
        Add("close", "Close This Section", "Close Folder Documents");
        Add("portable", "Save Portable Copy");
        Add("links", "Repair selected link", "Suggest related documents");
        Add("tags", "Edit tags", "Search this tag");
        Add("shortcuts", "View customized shortcuts", "Review move", "Find by keys", "Add shortcut", "Restore all defaults");
        return index;
    }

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
        cancellationToken.ThrowIfCancellationRequested();
        if (text?.Contains('[', StringComparison.Ordinal) == true)
            text = text.Replace("[ ]", " checklist ", StringComparison.Ordinal).Replace("[x]", " checklist ", StringComparison.OrdinalIgnoreCase);
        // Explore's "Retry saving" and a document's "Retry save" have different effects.
        if (string.Equals(text?.Trim(), "Retry saving", StringComparison.OrdinalIgnoreCase)) return ["retry", "saving"];
        // These button names consist entirely of words normally removed from questions.
        if (string.Equals(text?.Trim(), "Show me where", StringComparison.OrdinalIgnoreCase)) return ["show", "me", "where"];
        if (string.Equals(text?.Trim(), "How to use", StringComparison.OrdinalIgnoreCase)) return ["how", "to", "use"];
        var words = Tokens(text?.Replace("$$", " double dollar ", StringComparison.Ordinal), cancellationToken);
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
        var normalized = new string(characters).Replace("artificial intelligence", "ai", StringComparison.Ordinal)
            .Replace("to do list", "todo list", StringComparison.Ordinal);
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
