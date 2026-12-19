using Tern.App.Commands;
using Tern.App.Editing;

namespace Tern.App.Help;

public sealed record FeatureHelp(string Id, string Name, string Category, string Description, string Prerequisite, string Shortcut, string? LaunchCommandId = null, IReadOnlyList<string>? TutorialSteps = null, string PaletteShortcut = "", string? AdvancedDetails = null, string? MenuPath = null)
{
    public string? MarkdownExample { get; init; }
    public string? ExpectedResult { get; init; }
    public string? Troubleshooting { get; init; }

    public IReadOnlyList<string> Steps => TutorialSteps ??
    [
        $"Before you start: {Prerequisite} This guide never performs actions on your documents.",
        AccessStep(MenuPath, Shortcut, PaletteShortcut, Name),
        Description,
        "Check the result before saving or replacing anything. You can leave this guide, replay it, or select another feature at any time.",
    ];

    internal static string AccessStep(string? menuPath, string shortcut, string paletteShortcut, string name) =>
        (menuPath is not null ? $"Choose {menuPath}.{(shortcut.Length > 0 ? $" Current shortcut: {shortcut}." : " No shortcut is currently assigned.")} Alternatively, " : "Open ")
        + $"Help → Command Palette…{(paletteShortcut.Length > 0 ? $" ({paletteShortcut})" : "")} and search for {name}.";
}
public sealed record Tutorial(string Name, IReadOnlyList<string> Steps, string? LaunchCommandId = null);

/// <summary>Help uses the same command names and effective shortcuts as the application.</summary>
public static partial class FeatureCatalog
{
    private const string WritingShortcutHint = "You can also press F9.";

    public static IReadOnlyList<FeatureHelp> TutorialFeatures => Release104Tutorials.Select((tutorial, index) => new FeatureHelp("tutorial.1.0.4." + index, tutorial.Name,
        "Tutorials", tutorial.Steps[0], "Follow the steps with a practice note. Your notes are never changed by opening help.", "",
        tutorial.LaunchCommandId, tutorial.Steps)).Concat(Release105Tutorials.Select((tutorial, index) => new FeatureHelp("tutorial.1.0.5." + index, tutorial.Name, "Tutorials", tutorial.Steps[0], "Use a practice note. Opening help never edits your files.", "", tutorial.LaunchCommandId, tutorial.Steps)))
        .Concat(Release106Tutorials.Select((tutorial, index) => new FeatureHelp("tutorial.1.0.6." + index, tutorial.Name, "Tutorials", tutorial.Steps[0], "Use a practice note. Opening help never edits your files.", "", tutorial.LaunchCommandId, tutorial.Steps))).ToArray();
    public static IReadOnlyList<FeatureHelp> BeginnerFeatures(CommandRegistry registry) =>
        BeginnerLessons.For(registry).Select(lesson => new FeatureHelp("beginner." + lesson.Id, lesson.Name,
            "Beginner lessons", lesson.Why, lesson.Prerequisite, "", lesson.LaunchCommandId,
            [
                "Before you start: " + lesson.Prerequisite,
                .. lesson.Steps.Select(step => $"{step.Title}: {step.Action} {step.Expected}"),
                "Example:\n\n```text\n" + lesson.Example + "\n```",
                "Expected result: " + lesson.Result,
                "If you need help: " + lesson.Troubleshooting,
            ]) { ExpectedResult = lesson.Result, Troubleshooting = lesson.Troubleshooting }).ToArray();
    public static bool CanLaunchFromGuide(string? id) => id is CommandIds.Settings or CommandIds.Shortcuts or CommandIds.AIConnections or CommandIds.OpenFolder or CommandIds.OpenFile or CommandIds.OpenUrl or CommandIds.NewFile
        or CommandIds.LibraryFiles or CommandIds.LibraryRecent or CommandIds.LibrarySearch or CommandIds.LibraryBacklinks or CommandIds.LibraryBrokenLinks or CommandIds.LibraryTasks
        or CommandIds.ViewSource or CommandIds.ViewSplit or CommandIds.ViewReading or CommandIds.Find or CommandIds.GoToLine or CommandIds.GoToHeading
        or CommandIds.CreateWorkspace or CommandIds.OpenWorkspace or CommandIds.NewFromTemplate;
    public static IReadOnlyList<FeatureHelp> Search(CommandRegistry registry, string? query) => Search(registry, query, default);

    public static FeatureHelp? FindProblem(IReadOnlyCollection<string> words) => TroubleshootingCatalog.FindProblem(words);

    public static IReadOnlyList<FeatureHelp> Search(CommandRegistry registry, string? query, CancellationToken cancellationToken)
    {
        var words = GuideQuery.Words(query, cancellationToken);
        var features = registry.Commands.Select(c => CommandFeature(c, registry))
            .Concat(Subfeatures)
            .Concat(TutorialFeatures)
            .Concat(BeginnerFeatures(registry))
            .Select(WithOutcome)
            .Select(f => f with { PaletteShortcut = Gesture.Describe(registry.GetGesture(CommandIds.CommandPalette)),
                TutorialSteps = f.TutorialSteps?.Select(step => WithWritingShortcut(step, registry)).ToArray(),
                Description = WithWritingShortcut(f.Description, registry) })
            .ToArray();
        return SearchFeatures(features, words, cancellationToken);
    }

    internal static IReadOnlyList<FeatureHelp> SearchFeatures(IEnumerable<FeatureHelp> features, string[] words, CancellationToken cancellationToken)
    {
        var recentFilesRequest = GuideQuery.IsRecentFilesRequest(words);
        var problem = FindProblem(words);
        var task = GuideQuery.TaskGuide(words);
        FeatureHelp[] Find(IReadOnlyList<string> terms) => features
            .Where(f =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (terms.Count == 0 || f.Id == problem?.Id || f.Id == task) return true;
                if (task == "help.checklist" && f.Id is CommandIds.ToggleTask or CommandIds.ToggleTaskAtCaret) return true;
                if (task == "help.checklist" && !GuideQuery.Matches(f.Name, terms, cancellationToken)) return false;
                return GuideQuery.Matches(
                    $"{f.Name} {f.Category} {f.Description} {f.Prerequisite} {f.AdvancedDetails} {f.ExpectedResult} {f.Troubleshooting} {string.Join(' ', f.TutorialSteps ?? [])}", terms, cancellationToken);
            })
            .OrderByDescending(f => f.Id == problem?.Id)
            .ThenByDescending(f => f.Id == task)
            .ThenByDescending(f => recentFilesRequest && f.Id == CommandIds.LibraryRecent)
            .ThenBy(f => f.Category, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var matches = Find(words);
        if (matches.Length > 0) return matches;
        var corrected = words.Select(word =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return GuideQuery.CorrectHelpTerm(word);
        }).Distinct(StringComparer.Ordinal).ToArray();
        return words.SequenceEqual(corrected, StringComparer.Ordinal) ? matches : Find(corrected);
    }

    private static string WithWritingShortcut(string text, CommandRegistry registry)
    {
        var shortcut = Gesture.Describe(registry.GetGesture(CommandIds.AskAI));
        return text.Replace(WritingShortcutHint, shortcut.Length > 0 ? $"You can also press {shortcut}."
            : "No keyboard shortcut is assigned.", StringComparison.Ordinal);
    }

    private static string MenuLocation(CommandDefinition command)
    {
        var parent = command.Id switch
        {
            CommandIds.FoldSection or CommandIds.MoveSectionUp or CommandIds.MoveSectionDown or CommandIds.PromoteSection or CommandIds.DemoteSection => "Format → Section",
            CommandIds.ClearRecent or CommandIds.RecentlyDiscarded => "File → Open Recent",
            CommandIds.WorkspacePrivacy or CommandIds.ClearFileHistory or CommandIds.ClearWorkspaceHistory => "File → History and recovery → History Privacy",
            CommandIds.GitDiff or CommandIds.ReloadFromDisk or CommandIds.ReviewSaveFragments => "File → History and recovery",
            CommandIds.ReopenWithEncoding or CommandIds.ChangeEncoding or CommandIds.ChangeLineEnding => "File → Encoding and line endings",
            CommandIds.Rename or CommandIds.MoveDocument or CommandIds.DuplicateDocument or CommandIds.RevealInExplorer => "File → Document actions",
            CommandIds.OpenFolder or CommandIds.OpenWorkspace or CommandIds.CreateWorkspace or CommandIds.PromoteFolder or CommandIds.NewWorkspaceFile or CommandIds.NewFolder or CommandIds.CloseWorkspace or CommandIds.CloseAllWorkspaces => "File → Folders and workspaces",
            CommandIds.Paragraph or CommandIds.Heading1 or CommandIds.Heading2 or CommandIds.Heading3 or CommandIds.Heading4 or CommandIds.Heading5 or CommandIds.Heading6 => "Format → Paragraph style",
            CommandIds.InsertTable => "Format → Table",
            _ when TableEditingService.Handles(command.Id) => "Format → Table",
            CommandIds.ReopenClosedTab => "Go",
            CommandIds.CommandPalette => "Help",
            CommandIds.Settings or CommandIds.AIConnections => "Edit",
            CommandIds.Exit => "File",
            _ => command.Category switch
            {
                "Library" => "View → Library views",
                "Navigate" => "Go",
                "Workspace" or "File" => "File",
                "Settings" or "Search" => "Edit",
                "App" => "Help",
                "Insert" => "Format",
                _ => command.Category
            }
        };
        return parent + " → " + command.Title;
    }

    private static string Prerequisite(CommandDefinition c) => c.Id switch
    {
        CommandIds.MathEquation => "Open an editable note. Select Extended Markdown in the status bar and choose Apply style.",
        CommandIds.OpenUrl => "Use a public HTTP or HTTPS Markdown/plain-text address or public GitHub file link with an internet connection. A server on this computer is also supported: start it first and use localhost, 127.0.0.1 or ::1. Sign-in-only files and other private network addresses are not supported.",
        CommandIds.LibraryRecent => "Available without an open document or workspace. Previously opened workspaces, saved files and URL references appear here.",
        CommandIds.LibraryFiles => "Open a folder or workspace to browse its tree. A workspace is not required: Open Folder browses an ordinary folder.",
        CommandIds.LibrarySearch => "Open a workspace and run a workspace search before revisiting its results.",
        CommandIds.LibraryBacklinks or CommandIds.LibraryMentions or CommandIds.LibraryGraph => "Open a workspace and a saved document within it to inspect its links and mentions.",
        CommandIds.LibraryBrokenLinks or CommandIds.LibraryTasks or CommandIds.LibraryTags or CommandIds.ReplaceInWorkspace => "Open a workspace first. Results depend on its current documents and metadata.",
        CommandIds.ReviewSaveFragments => "Open a workspace or folder first. Tern scans it for save leftovers older than a day when it opens.",
        CommandIds.Help or CommandIds.Settings or CommandIds.Shortcuts or CommandIds.About or CommandIds.Reset or CommandIds.ClearRecent
            or CommandIds.Welcome or CommandIds.ResetLayout => "Available without an open document or workspace.",
        CommandIds.NewFromTemplate => "No document or workspace is required. Wait for any current operation to finish.",
        CommandIds.OpenTodaysNote => "Open a named workspace first. A browsed folder must be made a workspace. The workspace must allow creating a Journal folder and note.",
        CommandIds.AIConnections => "Optional. Start a compatible local server or obtain a cloud endpoint, model name and any required API key. Core editing needs no connection.",
        CommandIds.AskAI => "Open a writable note and save an AI connection under Edit → Settings → AI connections. Choose the connection in the Connection list of Write with AI.",
        CommandIds.ConnectWithMcp => "Save an MCP server under Edit → Settings → AI connections. To ask a question with AI, also save a writing connection. Choose Run without AI to call a method yourself. Offline mode blocks both workflows.",
        CommandIds.AskKnowledge => "Ask a question about selected workspace notes and review the cited answer.",
        CommandIds.ExploreNotes => "Open a workspace or folder and save an AI connection under Edit → Settings → AI connections. Offline mode turns this off. Without a Smart model, results appear in keyword order; Private workspaces use keyword search only.",
        CommandIds.Rename => "Open a local file or a new local draft. A saved file requires permission to rename its path; read-only text can still be renamed. Download an online copy to a local file first.",
        CommandIds.MoveDocument or CommandIds.DuplicateDocument => "Open a saved document that lives inside an open workspace and is not busy. Moves stay inside the workspace; copies are created next to the original.",
        CommandIds.ReloadFromDisk or CommandIds.RevealInExplorer => "Open a saved document first.",
        CommandIds.GitDiff => "Open a saved local document in a Git repository with an existing commit. Git must be installed and accessible.",
        CommandIds.ReopenWithEncoding => "Open a saved document with no unsaved changes. Save or discard edits first; this rereads existing bytes rather than changing save encoding.",
        CommandIds.Save => "Open a writable document containing unsaved changes, an unsaved new note (even an empty one), or a saved document whose missing file needs recreation. A clean saved document does not need Save.",
        CommandIds.SaveAs => "Open a document and wait for loading or another operation to finish. An empty new note can also be saved. Read-only documents can be saved as a separate UTF-8 copy after confirmation; the original is protected.",
        CommandIds.SaveAll => "At least one writable open document needs saving: an edited or new note, even an empty one, or a file needing recreation. Wait until current document operations finish.",
        CommandIds.Undo => "Open a writable document with at least one undoable edit.",
        CommandIds.Redo => "Open a writable document with at least one undone edit to reapply.",
        CommandIds.Cut => "Open a writable note in Source or Split. Select text, or enable copying and cutting the current line without a selection.",
        CommandIds.Copy => "Open a note in Source or Split. Select text, or enable copying and cutting the current line without a selection.",
        CommandIds.SelectAll => "Open a note in Source or Split.",
        CommandIds.NextTab or CommandIds.PreviousTab => "Open at least two documents so there is another tab to activate.",
        CommandIds.ViewSource or CommandIds.ViewSplit or CommandIds.ViewReading or CommandIds.GoToLine or CommandIds.GoToHeading or CommandIds.CloseTab or CommandIds.CloseDocuments or CommandIds.ToggleReference or CommandIds.ReadCurrentLine or CommandIds.ReadDocumentStatus => "Open or create a document first. Navigation and reading also work for read-only documents.",
        CommandIds.NewWorkspaceFile or CommandIds.NewFolder or CommandIds.CloseWorkspace => "Open a folder or workspace first. Creation targets the selected root.",
        CommandIds.FindInWorkspace => "Open a saved workspace first. A browsed folder offers filename Quick Open only; use File → Folders and workspaces → Make Folder a Workspace… to add content search.",
        CommandIds.PromoteFolder => "Open a folder with Open Folder and select it in the Library. The folder must be writable and not already inside a workspace.",
        CommandIds.OpenWorkspace => "Choose the root directory containing .tern-workspace.json, or an existing legacy workspace.",
        CommandIds.CreateWorkspace => "Choose a writable parent location and an unused workspace name. Use Open Workspace to restore saved workspace metadata, or Open Folder to browse an ordinary directory.",
        CommandIds.CloseAllWorkspaces => "At least one workspace must be open. Review unsaved-document decisions before detaching all project roots.",
        CommandIds.Replace or CommandIds.ChangeLineEnding or CommandIds.ChangeEncoding => "Open a writable document and wait for any loading or saving operation to finish.",
        CommandIds.Print or CommandIds.ExportAs or CommandIds.ExportHtml or CommandIds.ExportPdf => "Open an existing file, or write non-blank text in a new note. Wait for any document operation to finish. Opened files count without edits; read-only files can also be exported or printed.",
        CommandIds.Find => "Open or create a document first and wait for any document operation to finish.",
        CommandIds.InsertImage or CommandIds.PasteImage => "Choose a writable note; a new note asks where to save before adding pictures. Return to Source or Split and choose the insertion point.",
        CommandIds.PastePlain or CommandIds.PasteTable => "Choose a writable note and a Source insertion point. Copy plain text or a consistent CSV/TSV grid first.",
        _ when TableEditingService.Handles(c.Id) => "Place the Source cursor inside a Markdown table in a writable GFM or Extended document.",
        _ when c.Category is "Format" or "Insert" => "Open a writable document first and wait for any loading or saving operation to finish.",
        _ => "Availability follows the current document and workspace state.",
    };

    private static string Explain(CommandDefinition c) => c.Id switch
    {
        CommandIds.MathEquation => "Create or edit a formula in Math Studio. Build visually, type a calculator expression, choose a formula from the library or enter LaTeX. Everything stays on your computer.",
        CommandIds.LibraryFiles => "Show All Files in the Library to browse open folders and workspaces, expand folders and open documents.",
        CommandIds.LibraryRecent => "Choose File → Open Recent → More… for the full list of recent local files in a separate window. Filter by name or path and select available files, then choose Open. File warnings and errors describe availability problems. More… is disabled when file history is empty. Use the Recent view in the Library for saved files, workspaces and URL references.",
        CommandIds.LibrarySearch => "Show the latest workspace Search results in the Library. Run Search in Workspace to enter a new text query.",
        CommandIds.LibraryBacklinks => "Show workspace documents that link to the active saved document. Select a result to inspect the referring source.",
        CommandIds.LibraryBrokenLinks => "Show unresolved workspace links in the Library. Select a result to inspect its source and intended target before repair.",
        CommandIds.LibraryTasks => "Write - [ ] in a workspace note to create a task. Choose Open, Done or All. Choose Filters to narrow the list by file path or tag, or group tasks by file. Select a task to visit its source line, or check it to mark it complete.",
        CommandIds.Help => "Search feature names, meanings and prerequisites. Choose a beginner tutorial, move Back or Next, replay it, or exit at any time. Tutorials never edit documents automatically.",
        CommandIds.AIConnections => "Open Edit → Settings → AI connections → Manage AI connections. Follow the steps Start, Choose service, Connect, Choose models, Large input and Review and save. Validate key loads your models automatically; Validate connection then sends a fixed test message with the selected models, and errors explain what to correct. Save stores settings and protects keys in Windows Credential Manager. The AI service menu includes GitHub Copilot and MCP server alongside APIs. Create, modify, delete and validate saved connections here. API and Copilot connections appear in the Connection list of Write with AI; MCP connections open from Edit → Connect with MCP. Website subscriptions do not imply API access.",
        CommandIds.AskKnowledge => "Ask a question about selected workspace notes and review the cited answer.",
        CommandIds.ExploreNotes => "Ask a question and find the notes that answer it across a large workspace, ranked from most to least relevant. Tern searches its own index first, then your AI ranks the top 30.",
        CommandIds.ConnectWithMcp => "Ask a question with AI or choose a method and enter its inputs yourself with Run without AI. Tern asks you to approve each call whose method has no read-only declaration.",
        CommandIds.AskAI => "Open Write with AI for the active note. Describe the change, check the scope and connection, then choose Generate for review. Compare the suggestion and choose Apply changes or Insert result, as shown. Close or press Escape to discard. Applied edits are undoable.",
        CommandIds.LinkBack => "Return to the note you visited before following the last link, in the current tab. The reading position is restored and unsaved edits are never discarded.",
        CommandIds.LinkForward => "Go forward again to the note you left with Back. The reading position is restored and unsaved edits are never discarded.",
        CommandIds.ReadCurrentLine => "Request a polite announcement of the source caret's line, column and text, without moving focus or changing the note. Very long lines are explicitly shortened to 2,000 characters for this announcement. Screen-reader behavior requires native acceptance.",
        CommandIds.ReadDocumentStatus => "Request a polite announcement of the active note's name, saved/unsaved state, source line and last analyzed word count. A pending count is identified as updating. No document text is copied into Activity or diagnostics.",
        CommandIds.Reset => "Select recent history, preferences, remembered window sizes, session restore state, search indexes or cached online documents/assets. Close other working windows before resetting their sizes, all workspaces before clearing indexes, and cached online tabs before clearing their cache. Open drafts, physical files, attachments, recovery copies and separately managed AI credentials are preserved.",
        CommandIds.ClearRecent => "Confirm removal of unpinned file, workspace and URL history and the Reopen Closed Tab list. Pins, open tabs and physical documents are kept. Reset Tern offers an explicit option to include pins.",
        CommandIds.MoveDocument => "Move a saved document. Choose a destination from the workspace list or use the folder picker for a standalone file. Choose File → Document actions → Move Document…, or right-click it in the Library and choose Move to…, or drag it onto a folder. Tern never overwrites: an existing name in the destination is refused. Open tabs, version history, recent entries, recovery copies and linked-image permissions follow the file, and a link-review dialog proposes relative-link repairs.",
        CommandIds.DuplicateDocument => "Create a copy named \"name copy.ext\" beside the saved document and open nothing automatically. The copy is a new document: it starts with no version history, but inherits linked-image permissions and view settings. Also available from the Library context menu.",
        CommandIds.Rename => "Name a new local draft without creating a file, or rename a saved local file within its current folder. Right-click the tab and choose Rename Document…, or use File → Document actions → Rename Document…. Online copies must be downloaded first. Invalid names and collisions are refused. Review unsaved changes and save explicitly.",
        CommandIds.NewWorkspaceFile => "Create a Markdown file in the open workspace folder. Enter a valid unused filename; existing files are not overwritten.",
        CommandIds.NewFolder => "Create a folder within the open workspace. Enter a valid unused folder name.",
        CommandIds.CreateWorkspace => "Create a new directory and a .tern-workspace.json descriptor containing its name and format version. Existing directories are not overwritten. Use Open Workspace to restore a saved context or Open Folder to browse a plain directory.",
        CommandIds.CloseAllWorkspaces => "Close all workspace roots after the complete set of unsaved-change decisions. Standalone and unnamed documents remain open; source files and folders remain on disk.",
        CommandIds.PromoteFolder => "Turn the selected browsed folder into a workspace in one step. Tern writes a small .tern-workspace.json descriptor into the folder and indexes it, so content search, backlinks, broken-link checks and tasks become available. No files are moved, renamed or changed, and open documents, history and recovery copies are kept. Delete the descriptor file to undo.",
        CommandIds.ReopenClosedTab => "Reopen a recently closed saved document when its path is still available. Closing unsaved edits is not a way to back them up.",
        CommandIds.NextTab => "Activate the next open document tab without saving or closing the current document.",
        CommandIds.PreviousTab => "Activate the previous open document tab without saving or closing the current document.",
        CommandIds.GoToLine => "Enter a line number to move the source editor caret to that line.",
        CommandIds.GoToHeading => "Search headings in the selected workspace, or in open saved notes when no workspace is selected. Choose a result to open its note at that heading.",
        CommandIds.ToggleSidebar => "Show or hide the Library panel containing workspace files and recent document references.",
        CommandIds.ToggleRightPanel => "Show or hide the inspector containing document headings, links, statistics and tags.",
        CommandIds.ToggleTheme => "Switch between the light Paper and dark Midnight appearance. Settings also offers the Windows system theme.",
        CommandIds.InsertTable => "Choose 1–100 rows including the header and 1–20 columns. Insert creates Markdown at the caret or replaces the selection as one undoable edit. Cancel keeps the text. Edit headings and cells in Source or Split.",
        CommandIds.PastePlain => "Paste only the clipboard's plain text, without HTML conversion, spreadsheet prompts or automatic URL wrapping. Existing text changes only at the chosen insertion point or selection; Undo reverses the paste.",
        CommandIds.PasteTable => "Convert consistent CSV or TSV clipboard rows into an aligned Markdown table. Quoted commas, escaped quotes and embedded cell line breaks are supported. Invalid or inconsistent grids are refused without changing the note. Undo reverses the whole insertion.",
        CommandIds.Indent or CommandIds.Outdent => "Add or remove one configured indentation level on the current line or selected lines without removing list markers. Tab and Shift+Tab do the same on list items; Undo reverses the group.",
        _ when TableEditingService.Handles(c.Id) => ExplainTableCommand(c),
        CommandIds.InsertCodeBlock => "Choose Insert Code Block, or type three backticks on a new line with the typed-fence prompt enabled. The picker starts at Plain text. Type a language or choose Browse, then select Insert code block. Tern creates a fence and places the cursor inside. Select text first to put it in the new block. Undo reverses the insertion.",
        CommandIds.FormatCodeBlock => "Reformat the code inside the current language-labelled fence. Tern formats supported layouts locally and offers connection-assisted formatting with review for other layouts.",
        CommandIds.InsertRule => "Insert a horizontal dividing line on its own line. Blank lines keep it separate from nearby paragraphs and headings. Undo reverses the insertion.",
        CommandIds.About => "Show the Tern version, offline behavior and third-party component license notices.",
        CommandIds.Exit => "Exit Tern after reviewing unsaved documents. Save keeps edits, Discard abandons them, and Cancel keeps the application open.",
        CommandIds.NewFile => "Start a blank New document using File → New Document, the plus button, or a double-click on empty space in the tab bar. Choose Save to give it a filename.",
        CommandIds.NewFromTemplate => "Search or select a starter template and read its preview. Choose Use template to open a separate unsaved note, or Cancel to leave your notes unchanged. Date, time and title placeholders are filled in the new note. Choose File → Save to keep it.",
        CommandIds.OpenTodaysNote => "Create today's note in the active workspace's Journal folder, using the local date as its filename. If that note already exists, Tern opens it without replacing it. An already open note keeps its unsaved edits. A new journal file is created immediately.",
        CommandIds.OpenFile => "Choose Markdown files (.md, .markdown, .mdown) or text notes (.txt) from your computer and open each in a tab. Text notes remain editable and use the Markdown preview. The first successful open replaces the initial New document. If it contains edits, review Save, Don't save or Cancel first. A failed open keeps your note.",
        CommandIds.OpenWorkspace => "Open a saved named workspace root containing .tern-workspace.json, populate its tree and restore saved-document tabs, caret/scroll positions, active document and view mode recorded on a successful workspace close. Unsaved text stays in recovery, not workspace metadata. The file tree appears first; links and search are prepared in the background, so you can keep working or open another workspace. Open Folder only browses; legacy roots remain supported.",
        CommandIds.OpenUrl => "Open a Markdown link as an editable, unsaved local copy. Choose + Add → Open from URL… or File → Open from URL…, paste a public GitHub file link, direct raw/download address or address from a running server on this computer, and deliberately choose Open working copy for a cached copy, Fetch latest for a fresh request, or Save portable copy to choose a local file. GitHub file links are converted to their raw file automatically. Local servers use localhost, 127.0.0.1 or ::1 over HTTP or HTTPS and must already be running. Opening the tool alone makes no request. Save As creates a local file; the original is never changed. The Markdown and directly referenced supported pictures/files are downloaded together, and their links are rewritten for local use. Open working copy uses a complete managed cache; Fetch latest requests a fresh copy; Save portable copy chooses a destination for a portable copy. Asset failures are reported; Tern does not crawl whole websites.",
        CommandIds.OpenFolder => "Browse a physical directory and its nested files/folders without creating workspace metadata. The file tree appears first and link checks continue in the background. Use Open Workspace for a saved named context and its workspace tools.",
        CommandIds.Save => "Write changed text with the selected encoding and line endings (LF, CRLF or CR). New documents default to CRLF; opening an existing file preserves its current format. A new document asks for a filename.",
        CommandIds.SaveAs => "Choose a filename and make it this document's saved location. Ordinary saves preserve the selected encoding and LF, CRLF or CR line endings. A read-only document needs confirmation to save displayed text as a separate UTF-8 copy; its original bytes are protected. Check overwrite prompts carefully.",
        CommandIds.SaveAll => "Save open documents that need saving, including empty new notes, with each document's selected encoding and line endings. Choose filenames for new notes when asked.",
        CommandIds.CloseWorkspace => "Close the workspace and its documents after Save, Discard or Cancel decisions. Physical files remain on disk.",
        CommandIds.CloseTab or CommandIds.CloseDocuments => "Close document tabs. Save keeps changes, Discard drops unsaved edits, and Cancel keeps the document open.",
        CommandIds.ChangeLineEnding => "Inspect the current line-break convention and choose LF (Unix / macOS), CRLF (Windows) or CR (classic Mac). Save, Save As and Save All preserve the selected line endings. Opening an existing file alone does not convert its text; encoding remains separate.",
        CommandIds.ChangeEncoding => "Choose the character encoding used on the next save. Conversion is refused if characters would be lost.",
        CommandIds.ReopenWithEncoding => "Decode a saved file using another encoding. Save or discard unsaved edits first.",
        CommandIds.Undo => "Reverse the most recent edit in the current document. Saved files change only after saving again.",
        CommandIds.Redo => "Reapply an edit that was undone, when a redo is available.",
        CommandIds.Cut => "Select text in Source or Split and choose Edit → Cut. Tern copies the text before removing it. If the current-line option is enabled and nothing is selected, Cut uses the current line. A changed target is copied but not removed. Undo restores a successful cut; save separately.",
        CommandIds.Copy => "Select text in Source or Split and choose Edit → Copy. The note is not changed. If the current-line option is enabled and nothing is selected, Copy uses the current line instead.",
        CommandIds.SelectAll => "Choose Edit → Select All to select all text in the current note's writing pane. Selecting text does not change it.",
        CommandIds.Paste => "Paste copied image files or convert HTML headings, lists, links, emphasis, code and simple tables to Markdown. CSV/TSV text offers table or plain insertion. Active HTML is removed; images keep alternative text rather than authorizing remote downloads. Use Edit → Paste Plain Text to bypass conversion. All text pastes are undoable and refuse changed targets.",
        CommandIds.Find => "Search for text within the current document. Use the search controls to move between matches.",
        CommandIds.Replace => "Find matching text and replace a selected match or all matches. Review the search options before replacing.",
        CommandIds.FindInWorkspace => "Search indexed files in the workspace. Use clickable syntax chips, or Save search to pin the query in this workspace's Library Shortcuts. Tags lists document counts; choosing a tag searches its notes.",
        CommandIds.LibraryTags => "Browse workspace tags with document counts. Choose a tag to run its scoped tag search, including current unsaved metadata once analysis updates.",
        CommandIds.LibraryMentions => "Find documents containing the active note's title or aliases, excluding notes that already link to it. Results open their source line; no note is modified.",
        CommandIds.LibraryGraph => "Show a one-hop adjacency view of the active note's incoming and outgoing workspace neighbours. Each row names the direction and opens the neighbouring note.",
        CommandIds.GitDiff => "Compare the current Source snapshot, including unsaved edits, with HEAD in a read-only two-pane comparison. Removed lines are red with a - marker, added lines green with a + marker and edited lines blue with a bar, so color is never the only cue. Right-click the document tab and choose Git history and changes…, or use the Git action on its Library row. The top card, Your changes now, shows unsaved and uncommitted edits; select a commit to see what it changed, or compare it with the open Source snapshot or saved disk file. Library dots mark modified and untracked files. They refresh every five seconds while Tern is active, less often when inactive and pause while minimized; restoring or activating Tern refreshes them. Git must be installed. No commit, staging, external diff, text-conversion filter or repository-writing command is run.",
        CommandIds.WorkspacePrivacy => "Choose Actions… on a named workspace's Library card, or use File → History and recovery → History Privacy for the current workspace. The confirmation names the workspace and its path. Save or close its dirty notes first. Making it Private reopens it, removes its existing History/index/recovery copies and keeps future search in memory. Private disables History, crash recovery and discarded-draft copies; it does not encrypt source files. You can enable secondary copies again later. Windows CurrentUser DPAPI protects normal History and recovery copies.",
        CommandIds.ClearFileHistory => "After confirmation, permanently remove saved-text versions for the selected file, including recycled versions that can be associated with it. The note on disk is kept. Future saves create new versions unless the workspace is Private.",
        CommandIds.ClearWorkspaceHistory => "Choose Actions… on a named workspace's Library card, or use File → History and recovery → History Privacy for the current workspace. The confirmation names the workspace and its path. If confirmed, saved-text versions for that workspace are permanently removed, including associated recycled versions. Notes on disk are kept. Future saves create new versions unless the workspace is Private.",
        CommandIds.RecentlyDiscarded => "Choose File → Open Recent → Recently Discarded Drafts… to reopen a Don't save safety copy from the last seven days as an unsaved draft. Clear discarded drafts… permanently removes the readable copies after confirmation, including those hidden by the search filter. The command is disabled when no copies are available. Copies are protected for the current Windows user. Private workspace drafts are excluded.",
        CommandIds.FoldSection => "Hide or reveal the current heading's body in Source without changing Markdown. The Source gutter and Outline context menu offer the same folding control.",
        CommandIds.MoveSectionUp or CommandIds.MoveSectionDown => "Move the selected heading and all its subsections before or after a sibling section. Use the Outline context menu or place the Source caret in a section. One Undo restores the original order; Save is separate.",
        CommandIds.PromoteSection or CommandIds.DemoteSection => "Shift every heading in the selected subtree by one level in a single undoable edit. All levels must remain from 1 to 6. Setext headings become ATX headings while their inline Markdown is preserved.",
        CommandIds.ReplaceInWorkspace => "Preview literal text replacements across the current workspace, including unsaved open buffers. Review exact before/after changes before applying. Open documents receive one undoable edit and need Save; closed files use safe save with History and refuse changed contents. Cancel keeps all notes.",
        CommandIds.QuickOpen => "Search document filenames; type # to find headings in the selected workspace, or in open saved documents when no workspace is selected. Use the Inspector Outline for the current document.",
        CommandIds.CommandPalette => "Search command names and choose a command. Keyboard shortcuts can be customized separately.",
        CommandIds.ViewSource => "Show editable Markdown source only.",
        CommandIds.ViewSplit => "Show Markdown source beside its rendered preview. Enable synchronized scrolling in Settings to move both panes together.",
        CommandIds.ViewReading => "Show the rendered document with the source pane hidden. Return to Source or Split to edit.",
        CommandIds.ToggleReference => "Show another open document as a read-only reference while editing the active document.",
        CommandIds.ToggleFocus => "Hide surrounding panels for focused writing. Press Escape to restore the layout.",
        CommandIds.ResetLayout => "Restore the Library and Inspector, their default widths and an even Split view. This leaves Focus mode. Notes, fonts, shortcuts and connections stay unchanged. A narrow window may still hide a pane until there is enough room.",
        CommandIds.Welcome => "Open Quick Start for a short introduction to Source, Reading and saving. Choose a sample to create a separate unsaved practice note, or choose Close to return without changing your notes.",
        CommandIds.ExportHtml => "Create an HTML copy of the rendered document. The original Markdown remains unchanged.",
        CommandIds.ExportAs => "Export a separate copy as HTML, PDF or plain text. For PDF, choose PDF document, review Paper size, Margins and Print page numbers, then use Browse to choose a destination or choose Export to pick one. After a successful export, use Open file to check it. Your Markdown remains unchanged.",
        CommandIds.ExportPdf => "Create a PDF copy for sharing or printing. Review the output because font and layout coverage can vary.",
        CommandIds.Print => "Review actual PDF pages. Select All, Current page (the displayed page), or Pages such as 1-3, 5. Choose Print… to pick a Windows printer and copies. Open selected PDF… is another option if you prefer a PDF reader. Your Markdown is unchanged.",
        CommandIds.Settings => "Adjust theme, editor and preview fonts, reading width, reduced motion, word wrap, line numbers, current-line highlighting, tab size and spaces, synchronized scrolling, default view and Markdown profile. File preferences control session restore, external-change reload, final newline, trailing whitespace and external links. Apply saves pending changes and closes Settings. Cancel asks before discarding pending changes. AI connections save immediately.",
        CommandIds.Shortcuts => "Use Tab and Shift+Tab to move through controls and F6 or Shift+F6 to move between visible panes. Search for a command or use Find by keys. Choose Change or Add shortcut, press the combination and choose Save. Review any conflict before moving keys. Cancel keeps the current shortcut. Undo reverses the last saved change. From Settings, choose Apply in Settings to finish. If saving fails, retry or confirm Discard changes when closing.",
        CommandIds.InsertImage or CommandIds.PasteImage => "Save the note first. Insert Local Image first uses copied PNG, JPEG, GIF, WebP or BMP files from the clipboard. If no copied image file is available, it opens the file picker. For Paste Image as Attachment, copy an image file in File Explorer or copy image pixels, then choose Format → Paste Image as Attachment. Ordinary Edit → Paste in the writing pane can also paste clipboard text; the explicit attachment command needs image data. An image file beside the Markdown file is linked immediately through drag-and-drop, Insert Local Image, Paste or Paste Image as Attachment. Images from other folders offer Link original or Copy image. Link uses the source path, including subfolders or other locations. Copy asks for a destination and links the new file. Paste Image as Attachment follows the same file rules. Only clipboard pixels without a source file go directly to the copy picker; if the file already exists, Tern asks first. Replace sends the old image to the Recycle Bin; Cancel keeps it. Check the preview and save the Markdown. Undo removes the link while the copied picture stays on disk.",
        CommandIds.ReloadFromDisk => "Check the file on disk for external changes. Modified buffers require a conflict decision.",
        CommandIds.RevealInExplorer => "Show the saved document's location in Windows File Explorer.",
        CommandIds.ReviewSaveFragments => "List files left behind by an interrupted save in the open workspace: preserved competing versions (.tern-save-backup) and unfinished copies. Open one as an unsaved copy, compare it with the note, or move it to the Recycle Bin.",
        CommandIds.Bold => "Make selected text bold with **double asterisks**. Place the caret or select text, then choose Bold; Undo reverses the markup edit.",
        CommandIds.Italic => "Emphasize selected text with *single asterisks*. Place the caret or select text, then choose Italic.",
        CommandIds.InlineCode => "Put one backtick on each side of the fragment. Type `` `name` `` in Source to display `name` in Reading. Inline code preserves its literal text instead of applying ordinary emphasis.",
        CommandIds.Strikethrough => "Mark text as crossed out using ~~double tildes~~. Preview support depends on the selected Markdown profile.",
        CommandIds.InsertLink => "Choose Web address, Local file, Heading in this document, or Workspace note. Workspace notes include aliases and headings, emit resolving wiki links, and are also offered when typing [[ in a saved workspace note. Optional link text defaults to the destination. Insert link enables after validation.",
        CommandIds.Paragraph => "Return the current or selected headings to normal text.",
        CommandIds.Heading1 or CommandIds.Heading2 or CommandIds.Heading3 or CommandIds.Heading4 or CommandIds.Heading5 or CommandIds.Heading6 => "Set the current paragraph or selected paragraphs to a title, section or subsection heading. Type the heading words after the # marks and check the preview. Undo reverses the edit.",
        CommandIds.HeadingUp => "Make an existing heading larger by removing one #. On a # title, another use returns it to plain text. Place the caret on the heading line first; Undo reverses the edit.",
        CommandIds.HeadingDown => "Make a heading smaller by adding one #, or turn a plain line into a # heading. Place the caret on that line first. The smallest level is ######.",
        CommandIds.ToggleQuote => "Add or remove the > prefix on selected lines to show them as a block quotation.",
        CommandIds.ToggleBullet => "Add or remove an unordered-list marker, such as - item, on selected lines.",
        CommandIds.ToggleNumbered => "Add or remove numbered-list markup on selected lines. The preview displays an ordered list.",
        CommandIds.ToggleTask => "Add or remove task-list markup, such as - [ ] task, on selected lines. Use the task command at the caret to mark a task complete.",
        CommandIds.ToggleTaskAtCaret => "On a task-list line, switch between unchecked [ ] and checked [x]. This edits the Markdown; save explicitly to keep it on disk.",
        _ when c.Category == "Format" => $"Select text or place the caret, then choose {c.Title} to apply the corresponding Markdown markup. Undo reverses the edit.",
        CommandIds.ZoomIn or CommandIds.ZoomOut => "Change the Source and reference text size by one step, from 8 to 48. Reading has a separate font-size setting. The saved note is unchanged.",
        CommandIds.ZoomReset => "Restore the default Source and reference font size. Reading has a separate font-size setting. The saved note is unchanged.",
        _ => $"Choose {c.Category} → {c.Title} from the menu or command palette. Use the listed shortcut when assigned.",
    };

    private static string ExplainTableCommand(CommandDefinition command)
    {
        return TableCommandResult(command.Id) + " Click a cell in Source, then choose Format → Table → " + command.Title
            + ". If a change was made, Edit → Undo restores it. Save separately to keep the change.";
    }

    private static string TableCommandResult(string id) =>
        id switch
        {
            CommandIds.TableInsertRowAbove => "Add a blank row above the current row. Above the header, the old header becomes the first data row and the new header is blank.",
            CommandIds.TableInsertRowBelow => "Add a blank row below the current row. Below the header, it becomes the first data row.",
            CommandIds.TableInsertColumnLeft => "Add a blank column to the left of the current column.",
            CommandIds.TableInsertColumnRight => "Add a blank column to the right of the current column.",
            CommandIds.TableDeleteRow => "Remove the current row. Removing the header promotes the first data row to header; a table must keep its header.",
            CommandIds.TableDeleteColumn => "Remove the current column and its cells. A table must keep at least one column.",
            CommandIds.TableMoveColumnLeft => "Move the current column one place left, including its heading and cells. The first column cannot move farther left.",
            CommandIds.TableMoveColumnRight => "Move the current column one place right, including its heading and cells. The last column cannot move farther right.",
            CommandIds.TableAlignLeft => "Align the current column to the left in the preview.",
            CommandIds.TableAlignCenter => "Center the current column in the preview.",
            CommandIds.TableAlignRight => "Align the current column to the right in the preview.",
            CommandIds.TableAlignNone => "Remove the current column's explicit alignment.",
            CommandIds.TableSortAscending => "Sort data rows by the current column from low to high. The header stays in place. Numeric columns sort as numbers; other columns sort as text.",
            CommandIds.TableSortDescending => "Sort data rows by the current column from high to low. The header stays in place. Numeric columns sort as numbers; other columns sort as text.",
            CommandIds.TableFormat => "Format the table's Markdown spacing without adding or removing rows or columns.",
            _ => throw new ArgumentOutOfRangeException(nameof(id)),
        };

    public static IReadOnlyList<Tutorial> Tutorials { get; } =
    [
        new("Write your first document", ["You can exit at any time. These instructions never change your documents automatically.", "Close this guide and choose File → New Document. No workspace is required.", "Type # My first note, then a blank line and some text. Split shows the preview beside your source.", "Choose File → Save, select a folder and filename, then save. A changed document displays an unsaved-change indicator.", "Replay this guide from Help whenever you need it."]),
        new("Browse and search a workspace", ["A folder is a physical directory. A workspace is a named persistent context for a folder and its application state. Markdown files stay ordinary files. This guide never creates or removes files.", "Choose File → Folders and workspaces → Open Workspace and select a saved workspace containing Markdown files. Open Folder is the separate plain-directory browser.", "Choose a file in the Library. Quick Open searches filenames; Find in Workspace searches workspace text.", "Close Workspace releases the folder and its documents. Review Save, Discard and Cancel prompts; files remain on disk."]),
        new("Change line endings safely", ["Open a document. Keep a copy if another tool requires a particular format.", "Click LF, CRLF or CR in the status bar, or search Change Line Endings in the command palette.", "Choose LF, CRLF or CR to convert the open text. The conversion does not save yet.", "Choose Save to write the file. Save, Save As and Save All preserve your selected line endings. The separate encoding control determines character encoding."]),
        new("Find features and customize keys", ["Help → Command Palette opens the command palette. Type a feature name and select the desired command.", "Open Help to search feature descriptions and prerequisites, including LF, CRLF and synchronized scrolling.", "Choose Help → Keyboard Shortcuts. Search for a command or choose Find by keys. Choose Change or Add shortcut, press the desired keys and choose Save.", "If keys are already assigned, review the conflict before moving them. Cancel preserves the existing binding. Undo reverses your last change. From Settings, choose Apply in Settings to finish."]),
        new("Why use a workspace?", ["A workspace is a named saved context for related files. Open Folder browses a directory without creating workspace metadata. Workspaces are optional: standalone documents still support opening, writing and saving.", "Use a workspace when you want a folder explorer, project-wide text search, backlinks, broken-link checks and unfinished tasks together.", "Choose Open Folder to browse an existing directory, Open Workspace to restore a saved workspace, or Create Workspace for a named new context. Markdown remains ordinary files.", "You may open multiple roots. Switch the active workspace to focus its file tree and search/link graph; open tabs and unsaved text remain intact.", "Close Workspace detaches the selected root after unsaved-change decisions. Close All Workspaces reviews the open roots together; standalone and unnamed documents remain separate."], CommandIds.OpenFolder),
        new("Write without a workspace", ["You do not need a folder project for a single note. Existing open documents are preserved while you follow this lesson.", "Choose File → New Document or Open Files. Type Markdown and use Source, Split or Reading as needed.", "Choose Save and pick the filename and ordinary folder where you want the document. Opening a file does not require attaching that folder as a workspace.", "Add a workspace later if you need its explorer, search, links and tasks. Your document remains an ordinary file."], CommandIds.NewFile),
        new("Open and switch multiple workspaces", ["Use this workflow for separate projects that should keep independent folder trees and search/link graphs.", "Choose Open Workspace for a saved context, or Open Folder to browse an existing directory. Add another root for an independent project; already-open roots are reused.", "Select a workspace or folder in Library. Roots appear as stacked expandable trees, with nested workspaces shown beneath their parents. Expand all and Collapse all apply to Library roots. Switching preserves open tabs and unsaved edits.", "For a new project, choose Create Workspace and enter an unused folder name. Existing folders are opened rather than overwritten.", "Use Close Workspace for the active root or Close All Workspaces for all roots. Review Save, Discard and Cancel for affected documents before detaching anything."], CommandIds.OpenFolder),
        new("Move through Tern with the keyboard", ["Press Tab to move to the next control or Shift+Tab to go back.", "In the main window, use F6 and Shift+F6 to move between visible areas, including the Library, document tabs, Source, Reading, and the selected Inspector tab. In Source, Tab can indent text.", "Use Tab to focus a pane divider and the arrow keys to resize it. In a dialog or Write with AI, Tab and Shift+Tab cycle through that screen.", "In Review AI suggestion, Tab through the Original and Result textboxes, then through Back, Copy result, Apply, and Close. Escape closes the review without applying the suggestion."], CommandIds.Shortcuts),
        new("Navigate and review a note with the Inspector", ["Open a Markdown note containing headings and links.", "In Outline, search for a heading and select it to jump to the section.", "In Links, search by label or destination and select a result to jump to its source line.", "After following a link, choose View → Back to Previous Note (Alt+Left) to return to the earlier note."], CommandIds.ToggleRightPanel),
        new("Review and apply an AI edit", ["Double-click empty space on the tab bar to create a blank practice note. Open Write with AI and describe the draft you want, or select a paragraph in Source before opening it to try a starter.", "Check what text will be shared and which connection will receive it. Choose Generate for review.", "Compare BEFORE and AFTER. Use Back, Copy result, Apply changes or Insert result, as shown, or Close. Escape also discards the suggestion.", "For a whole-note summary, explanation or task list, Insert result keeps the original text. Use Undo to restore the original practice text."], CommandIds.AskAI),
        new("Connect a local Ollama model", ["Prerequisites: a running Ollama server and an installed model. Tern does not download or start models. Opening AI Connections sends nothing.", "Open Settings → AI connections → Manage AI connections. Choose New connection and Next, select Ollama (local) and choose Next. Name the connection and choose Check connection; Tern lists the installed models automatically. Advanced shows the local /api/chat endpoint.", "Choose Next through Models and Large input. Review the proposed Fast and Smart models and the input-size guidance. The proposal uses reported text support and input limits, or catalog order when details are unavailable. Check connection reads native model details for the selected or proposed pair. Reasoning starts at Provider default and offers shared controls reported by those models. Read selected model details refreshes the current selections. On Review and save, read the destination, then Validate connection. This sends a fixed test message to the selected model and displays success or an error; it never sends a note.", "If the server cannot be reached, check that Ollama is running and the endpoint is correct. If the model is unavailable, check its exact installed ID. Save connection stores the settings; saving alone does not test them.", "Choose Edit → Write with AI and select the saved API connection in its Connection list.", "Review the response before copying it. Cancel request stops waiting but cannot recall text already received. The scope in Write with AI controls which note text is sent."], CommandIds.AIConnections),
        new("Connect a compatible cloud model", ["Prerequisites: API access, a supported protocol, a permitted model ID and required credentials. A website subscription does not necessarily include API access.", "Open Settings → AI connections → Manage AI connections. Choose Add a new connection and Next, then a matching service. Enter a connection name and key, then choose Validate key; Tern loads the models returned by your account. Review the proposed Fast and Smart pair. A catalog containing only IDs gives Tern no quality or speed measurements. Use Advanced for a documented custom HTTPS endpoint; keep secrets out of URLs.", "Choose Next to review the models. Reasoning starts at Provider default. The single dropdown uses shared reasoning choices and labels reported by the selected models. Search either model field by name or enter its exact ID. Use recommended pair restores the proposed models. When the service omits reasoning choices, choose Custom, enter the exact value and choose Validate reasoning on Choose models. Validate reasoning stays available while Custom is selected. If Tern suggests a spelling, enter it exactly and validate again. On Choose models, select Help with this error above the validation message in the wizard footer to open a troubleshooting question in Ask & learn. Next becomes available after the check passes. Provider default and listed levels can continue immediately. Choose a supported override if you want one, then review the large-input settings. Validate connection sends the fixed message Reply with exactly: OK. Provider usage or charges may apply; no document is attached.", "Read the result. Authentication errors require checking the key and API permissions; unavailable-model errors require checking the model ID and account access. For connection failures, check the full endpoint, TLS and network. Correct inputs using Back and validate again.", "Choose Save connection to store metadata and protect the key in Windows Credential Manager. Saving is available after successful validation.", "On Start choose Manage a saved connection to edit or delete it; Save changes updates it."], CommandIds.AIConnections),
        new("Save a GitHub Copilot connection", ["Have Copilot access and native copilot.exe installed. Create a personal-account-owned fine-grained GitHub token with Copilot Requests permission; Copilot Chat permission is unnecessary.", "Open Settings → AI connections, choose Add a new connection and select GitHub Copilot. Setup guide opens GitHub's official CLI authentication instructions. Name the connection, enter the token, choose Validate key to discover models, review the Fast and Smart selections, and confirm the CLI location in Advanced.", "Choose Next to reach Review and save. Validate connection sends a fixed test question using the selected CLI, token and model. Read the success or error; provider usage may apply and no note is attached.", "Save connection stores settings and protects the token in Windows Credential Manager. Next time choose Manage a saved connection on Start.", "The saved Copilot connection appears in the Connection list of Write with AI. Choose Edit → Write with AI, enter an instruction, check the scope and destination before Generate for review. Apply the changes you want; Undo restores the draft. The Copilot request excludes @mentions and CLI commands. For a separate question, expand Try a message (optional) and choose Send request. Cancel cannot recall text already received."], CommandIds.AIConnections),
        new("Save an MCP tool server", ["Use a Streamable HTTP endpoint or a trusted local stdio command. The local option includes an Azure DevOps template. Hosted OAuth and legacy standalone SSE are unavailable.", "Open Settings → AI connections, choose Add a new connection and select MCP server. Setup guide opens the official MCP 2025-11-25 Streamable HTTP specification. Choose Streamable HTTP for a URL and any required credential. Choose Local command for an executable configuration.", "Choose Next to reach Validate and save. Validate contacts the server and shows its name, version, protocol and tools without calling one. Read any authentication, endpoint or protocol error. Save is available only after validation succeeds; Cancel leaves without saving.", "Choose Edit → Connect with MCP and select the saved server. Selecting the server loads its eligible methods. Check the destination and inputs before authorizing a call.", "Ask a question with a writing connection, or choose Run without AI to select a method and review its arguments yourself."], CommandIds.AIConnections),
        new("Manage saved AI and tool connections", ["Open Edit → Settings → AI connections → Manage AI connections. All saved API, GitHub Copilot and MCP profiles share one saved-connections list.", "On Start choose New connection and Next, then select a type. Enter only the fields required by that type, then validate and save. Opening or saving sends nothing.", "On Start choose Manage a saved connection, select it and choose Edit (or Next) to modify its settings, then validate again and save. Setup guide opens only official service documentation, including GitHub Copilot authentication and the MCP 2025-11-25 Streamable HTTP specification. To remove it from Settings, choose Delete on its card and confirm with Yes, delete. Cancel keeps the connection.", "Choose Edit → Write with AI and select the saved profile in the Connection list. API and Copilot connections offer Write with AI. The writing panel shows the scope and destination before generation. Applying the suggestion creates an undoable edit.", "MCP connections open from Edit → Connect with MCP instead. Selecting a server loads its methods without attaching the note. Review the request before running a method."], CommandIds.AIConnections),
    ];

    public static IReadOnlyList<Tutorial> TutorialsFor(CommandRegistry registry)
    {
        string Shortcut(string id) => Gesture.Describe(registry.GetGesture(id)) is { Length: > 0 } gesture ? $" Current shortcut: {gesture}." : " This command currently has no keyboard shortcut; use its menu or Help → Command Palette.";
        return Tutorials.Concat(Release104Tutorials).Concat(Release105Tutorials).Concat(Release106Tutorials).Select((tutorial, index) => new Tutorial(tutorial.Name, tutorial.Steps.Select((step, number) => WithWritingShortcut((index, number) switch
        {
            (0, 1) => step + Shortcut(CommandIds.NewFile),
            (0, 3) => step + Shortcut(CommandIds.Save),
            (1, 1) => step + Shortcut(CommandIds.OpenFolder),
            (1, 2) => step + " Quick Open:" + Shortcut(CommandIds.QuickOpen) + " Find in Workspace:" + Shortcut(CommandIds.FindInWorkspace),
            (3, 0) => step + Shortcut(CommandIds.CommandPalette),
            (3, 2) => step + Shortcut(CommandIds.Shortcuts),
            _ => step,
        }, registry)).ToArray(), tutorial.LaunchCommandId)).ToArray();
    }

    private static readonly Tutorial[] Release104Tutorials =
    [
        new("Find and reveal matches in every mode", ["Open a practice note containing repeated words. Choose Edit → Find and enter a word.", "Use Source, Split or Reading: matches stay highlighted and the active result is revealed automatically.", "Choose Next or Previous, or select a result. Adjust case, whole-word or regular-expression options when needed.", "For replacements, review the matches before replacing. Undo reverses an applied replacement."], CommandIds.Find),
        new("Export a formatted copy", ["Choose File → Export As… and select HTML, PDF or plain text.", "Set HTML appearance or PDF paper, margins and page numbers, then select Export. Without a destination, Export opens the file picker and continues with the selected separate output. Browse can choose the destination first.", "Open file and Show in folder appear only after a complete successful export. Changing format retains the folder and filename stem, changes the extension, loads that format's saved options and removes the earlier result; changing any export setting also removes completion actions. Export notes start collapsed: expand them before sharing if notes are reported.", "HTML and PDF preserve headings, emphasis, lists, tables, code and permitted images. PDF paginates for paper and rasterizes supported inert SVG badges. Plain text wraps prose, keeps compact tables aligned, turns wide tables into labelled records and collects link destinations in numbered references. Code indentation and Unicode are retained; plain text cannot contain colours, fonts or images."], CommandIds.ExportAs),
        new("Review and print a captured document", ["Choose File → Print Preview… to review the current document snapshot in a larger resizable window.", "Use the page number or previous/next buttons to view actual PDF pages; choose Fit page or a larger zoom to read them.", "Choose All, Current page, or Pages (for example 1-3, 5). Invalid or out-of-range pages block output. Choose Print… to select a printer and copies. Open selected PDF… opens only those pages in a PDF reader instead.", "Changes in the editor do not change an already-open snapshot. Close and reopen the preview to capture newer edits."], CommandIds.Print),
        new("Ask about Tern and recover from connection errors", ["Open Help → Learn Tern… → Ask & learn. Ask naturally, for example: I need to add a new AI connection, how can I do that?", "Help shares the AI choice in the main window. Select a text-generation connection there or in Ask & learn, or choose Use offline guides only to keep the question on this computer. Type your question and choose Send question for the service, or Find guide steps for an offline answer without sending. Some questions use offline guides even when a connection is selected. A service request contains the current question and installed guide facts, not earlier questions, answers, notes or selections. Tern checks the guide selection and shows installed steps.", "Without a connection, or if the provider fails, Tern automatically displays an installed-guide answer labelled offline. Your question remains available for retry. Answers show formatted headings, lists, code and tables; each new question replaces the previous answer. The question editor becomes compact to give the answer more reading space. Use Copy answer or New question above the question. The Next step strip explains the current action and Learn more opens installed help.", "Recognized Copilot transport failures retry once. Authentication, entitlement and model access require correcting the saved connection or provider account; Tern never changes credentials or account permissions automatically."], CommandIds.Help),
    ];
}
