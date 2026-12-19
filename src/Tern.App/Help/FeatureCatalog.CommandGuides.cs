using Tern.App.Commands;
using Tern.App.Editing;

namespace Tern.App.Help;

public static partial class FeatureCatalog
{
    private sealed record CommandGuide(IReadOnlyList<string> Steps, string Result, string Troubleshooting, string? MarkdownExample = null);

    private static FeatureHelp CommandFeature(CommandDefinition command, CommandRegistry registry)
    {
        var shortcut = Gesture.Describe(registry.GetGesture(command.Id));
        var paletteShortcut = Gesture.Describe(registry.GetGesture(CommandIds.CommandPalette));
        var menuPath = command.Id is CommandIds.AIConnections or CommandIds.Welcome or CommandIds.AskKnowledge
            or CommandIds.HeadingUp or CommandIds.HeadingDown or CommandIds.ToggleReference ? null : MenuLocation(command);
        var guide = CommandGuideFor(command.Id, FeatureHelp.AccessStep(menuPath, shortcut, paletteShortcut, command.Title));
        var prerequisite = Prerequisite(command);
        if (DocumentCommandPolicy.RequiresGfm(command.Id))
            prerequisite += " In Basic Markdown, click the style in the bottom status bar, choose GitHub or Extended and select Apply style.";
        return new FeatureHelp(command.Id, command.Title, command.Category, Explain(command), prerequisite,
            shortcut, command.Id, guide?.Steps, MenuPath: menuPath)
        {
            ExpectedResult = guide?.Result,
            MarkdownExample = guide?.MarkdownExample,
            Troubleshooting = guide?.Troubleshooting,
        };
    }

    private static CommandGuide? CommandGuideFor(string id, string open) => id switch
    {
        CommandIds.MathEquation => new(
            ["In editable Extended Markdown, place the cursor at the insertion point or inside an existing equation.", open,
             "In Build visually, choose Fraction and fill both boxes. Or use Type or paste for sqrt(x^2 + 1) / 2, Formula library for named inputs or LaTeX for commands.",
             "Choose Within a sentence or On its own line. For a separate line, choose Left, Center or Right. Check the preview and select Insert equation or Update equation."],
            "Tern makes one undoable edit. You can also type $$ outside code to start a standalone equation. Cancel keeps the typed characters.",
            "Switch to Extended Markdown first. Fill any empty boxes and use parentheses to clarify grouping.", "$x^2$"),
        CommandIds.FoldSection => new(
            ["Open a note in Source or Split.",
             "Place the cursor on a heading or inside its section.",
             open,
             "Run the same action again to reveal the section."],
            "The heading's body is hidden or shown in Source. The note's text is not changed.",
            "If nothing folds, check that the heading has a body. The Outline context menu also offers this action."),
        CommandIds.MoveSectionUp or CommandIds.MoveSectionDown or CommandIds.PromoteSection or CommandIds.DemoteSection => SectionCommandGuide(id, open),
        CommandIds.WorkspacePrivacy => new(
            ["Open and select the named workspace. Save or close its unsaved notes first.",
             "Making a workspace Private removes its existing History, search index and recovery copies. It does not encrypt the original notes.",
             open,
             "Check the workspace name and path in the confirmation.",
             "Choose Make private or Enable secondary copies, as offered. Choose Cancel to leave the setting unchanged."],
            "The workspace reopens with the chosen privacy. Private search stays in memory; new History and recovery copies are disabled.",
            "If the change is refused, save or close dirty notes and check the message before trying again."),
        CommandIds.ClearFileHistory or CommandIds.ClearWorkspaceHistory => new(
            [id == CommandIds.ClearFileHistory ? "Open the saved file whose History you want to remove." : "Open and select the named workspace whose History you want to remove.",
             "Clearing saved-text versions is permanent and cannot be undone. The source notes remain on disk.",
             open,
             "Check the named target in the confirmation.",
             "Choose Clear history only if you want to remove those versions, or Cancel to keep them."],
            "The selected saved-text History is removed. Later saves create new versions unless the workspace is Private.",
            "If the action is unavailable, check the selected file or workspace and wait for any current operation."),
        CommandIds.RecentlyDiscarded => new(
            ["Find the name of a draft you previously closed with Don't save.",
             open,
             "Search for the name and select an available draft.",
             "Review the opened copy, then choose File → Save As… if you want to keep it separately.",
             "To remove the retained copies, choose Clear discarded drafts… and confirm. Clearing includes entries hidden by the filter."],
            "The safety copy opens as an unsaved draft. The original file is not changed.",
            "Draft copies are kept for seven days. The menu is disabled when there are no copies. Private workspace drafts are excluded, and unreadable copies are reported and kept."),
        CommandIds.GitDiff => new(
            ["Open a saved local note in a Git repository with an existing commit.",
             open,
             "Compare the last committed version with the current Source snapshot, including unsaved edits.",
             "Read the - marks on the left and + marks on the right, as well as the colors.",
             "Close the comparison when finished."],
            "The comparison is read-only. It does not stage, commit or modify the note.",
            "If Git review is unavailable, check that Git is installed and the file has a committed version."),
        CommandIds.ClearRecent => new(
            ["Decide whether you want to forget unpinned recent references and the Reopen Closed Tab list.",
             open,
             "Read the confirmation and choose Clear recent history, or Cancel to keep the list."],
            "Unpinned recent references are forgotten. Pinned references, open tabs and files on disk remain.",
            "To include pinned references, use Reset Tern and review its separate Recent history choice."),
        CommandIds.Reset => new(
            ["Decide which application data you want to reset. Recent history, including pinned references, is selected initially.",
             open,
             "Untick any category you want to keep. Read the explanation for each selected category.",
             "Close other working windows, cached online tabs or open roots if a selected reset requires it.",
             "Choose Reset selected, or Cancel to leave the selected data unchanged."],
            "Only the selected application data is reset. Documents, open drafts, recovery copies and saved AI connections are kept.",
            "If Reset selected is unavailable, read the status and finish or close the named work first."),
        CommandIds.ReloadFromDisk => new(
            ["Open the saved note whose disk version you want to inspect.",
             "Reloading can replace the open text. Review any unsaved edits before continuing.",
             open,
             "Read any conflict or unsaved-change choices. Cancel if you want to keep the current buffer."],
            "When reload succeeds, the open note reflects the file on disk. A canceled or refused reload keeps the current text.",
            "If the file changed or is unavailable, read the status and compare or save your work before trying again."),
        CommandIds.ReviewSaveFragments => new(
            ["Open the folder or workspace containing an interrupted save.",
             open,
             "Select a leftover and compare it with the note before deciding what to keep.",
             "Open it as a copy to inspect it without replacing the note. Save the copy separately if needed.",
             "Move a leftover to the Recycle Bin only after you no longer need it."],
            "Opening a fragment creates an unsaved copy. The original note and leftover remain unchanged until you choose otherwise.",
            "If no leftovers are found, check the status. Tern scans for eligible older save leftovers when the folder opens."),
        CommandIds.ReopenWithEncoding => new(
            ["Open a saved note. Save or discard unsaved changes before rereading its bytes.",
             open,
             "Search by name, language or code page. Compare the current text with the selected preview, then choose Reopen with selection.",
             "Check the displayed text before editing or saving."],
            "Tern rereads the existing file with the chosen encoding. Opening alone does not rewrite it.",
            "If the result looks wrong, reopen with another encoding. A note with unsaved edits cannot be reread until those edits are resolved."),
        CommandIds.ChangeEncoding => new(
            ["Open a writable note and review its text.",
             open,
             "Pick a common encoding or use More encodings. Check compatibility and choose Apply on next save.",
             "Choose File → Save when ready."],
            "The next successful save uses the chosen encoding. Tern refuses a conversion that would lose characters.",
            "If characters cannot be represented, keep the current encoding or choose one that supports them."),
        CommandIds.ChangeLineEnding => new(
            ["Open a writable note.",
             open,
             "Choose CRLF (Windows), LF (Unix / macOS), or CR (classic Mac).",
             "Choose File → Save when ready."],
            "The selected line endings are used on save. Character encoding is a separate choice.",
            "If the action is unavailable, check that the note is writable and no file operation is running."),
        CommandIds.Bold or CommandIds.Italic or CommandIds.InlineCode or CommandIds.Strikethrough => InlineCommandGuide(id, open),
        CommandIds.Paragraph or CommandIds.Heading1 or CommandIds.Heading2 or CommandIds.Heading3 or CommandIds.Heading4 or CommandIds.Heading5 or CommandIds.Heading6 or CommandIds.HeadingUp or CommandIds.HeadingDown => HeadingCommandGuide(id, open),
        CommandIds.ToggleQuote or CommandIds.ToggleBullet or CommandIds.ToggleNumbered or CommandIds.ToggleTask => LineCommandGuide(id, open),
        CommandIds.Indent or CommandIds.Outdent => new(
            ["Open a writable note in Source or Split.",
             "Place the cursor on a line, or select the lines to change.",
             open,
             "Check the indentation. Use Edit → Undo if needed, then save."],
            id == CommandIds.Indent ? "One configured indentation level is added to the chosen lines." : "Up to one configured indentation level is removed from the chosen lines.",
            "Check the tab size and spaces settings if the result is not what you expected. List markers are kept."),
        CommandIds.FormatCodeBlock => new(
            ["Place the cursor inside a complete language-labelled code fence.", open,
             "JSON, simple HTML/PHP pages and complete multiline brace blocks in languages such as JavaScript and C# format in place. Other examples open Write with AI. Review the selected block and connection, then choose Generate.",
             "Compare the proposed layout, especially whitespace in strings and indentation-sensitive code. Choose Apply changes to accept. Undo reverses the edit."],
            "The active code block gets a new layout. Its language label and the surrounding note are preserved.",
            "For a connection-assisted format, enable network access and select a saved writing connection. For invalid JSON, correct the reported line and retry."),
        CommandIds.InsertCodeBlock => new(
            ["Open a writable note in Source or Split.",
             "Select text to include, or place the cursor where the block should begin.",
             open,
             "The picker starts at Plain text. Type a language such as PHP or JSON, or choose Browse. Choose Insert code block to put the cursor inside the fence.",
             "To open the picker by typing three backticks on a new line, enable Ask for a language when typing a code fence under Writing and editing in Settings.",
             "Use Edit → Undo if needed, then save."],
            "Source and Reading apply syntax colours to the fenced code block while preserving indentation and line breaks. A php fence also colours surrounding HTML tags. For a short identifier in a sentence use Inline code.",
            "Use mdx for Markdown JSX and mdx-query for Multidimensional Expressions. For binary formats enter their textual representation, and for visual languages enter a textual example. Accepted language labels include " + string.Join(", ", Tern.Markdown.FenceLanguages.Labels) + "."),
        CommandIds.InsertRule => new(
            ["Open a writable note in Source or Split and place the cursor.",
             open,
             "Check the dividing line in Reading.",
             "Use Edit → Undo if needed, then save."],
            "A horizontal rule is inserted on a separate line with spacing around it.",
            "If the preview looks different, check the surrounding blank lines and the selected Markdown profile."),
        CommandIds.ToggleTaskAtCaret => new(
            ["Open a writable note in Source or Split.",
             "Place the cursor on a Markdown task line such as - [ ] Call Sam.",
             open,
             "You can also click [ ] or [x] in Source. Click again to reverse the change. Save the note when ready."],
            "The task changes between unchecked [ ] and checked [x] in the open note.",
            "If nothing changes, check that the cursor is on a task line and wait for task analysis to finish."),
        CommandIds.Help => new(
            ["You can use the local guides without a note, account or internet connection.",
             open,
             "Search the Help Center for a task or control, or choose All features or Learning courses.",
             "In Guides · offline, select a result to see every step. Choose One step at a time to use Back and Next. Home returns to the search page.",
             "Choose Ask & learn for a question, or Exit guide when finished."],
            "The guide explains the task without changing your notes.",
            "If search has no results, try fewer words or choose Tern University in Guides · offline. An online question requires the displayed connection and permission."),
        CommandIds.OpenUrl => new(
            ["Use a public HTTP or HTTPS Markdown link, or an explicit address from a server running on this computer.",
             open,
             "Paste the address into Markdown URL. No request starts while you type.",
             "Choose Open working copy for a cached copy when available, Fetch latest for a new request, or Save portable copy… to choose a local destination.",
             "Use Cancel request to stop an active request, or Close to leave.",
             "Review the opened copy and save it locally if you want to keep edits."],
            "Tern opens or saves a local copy with available directly linked assets. Editing it does not change the source website.",
            "Check the address and reported asset failures. Offline mode blocks requests; HTTP is unencrypted, so prefer HTTPS."),
        CommandIds.Rename => new(
            ["Open a local draft or saved local note.",
             open,
             "Enter an unused name and choose Rename, or Cancel to keep the current name.",
             "If link updates are offered, review the proposed changes.",
             "Choose Apply reviewed link updates or Keep links unchanged. Keeping links unchanged does not undo the completed rename."],
            "A saved file is renamed in its folder. A new draft is named in memory until it is saved.",
            "If the name is refused, check the message and choose another. Download an online note before renaming it."),
        CommandIds.MoveDocument => new(
            ["Open a saved note inside an open workspace.",
             open,
             "Select a destination folder in the workspace and choose Move, or choose Cancel.",
             "If link updates are offered after the move, review them before choosing Apply reviewed link updates or Keep links unchanged.",
             "Keeping links unchanged does not undo the completed move."],
            "The file moves without overwriting an existing destination. Open references follow the moved file where possible.",
            "If the move is refused, check the destination and permissions, then open Activity for the reason. Save any edits you want to keep."),
        CommandIds.DuplicateDocument => new(
            ["Open a saved note inside an open workspace.",
             "Save any edits you want included; the copy uses the file on disk.",
             open,
             "Find the new copy beside the original in the Library and open it if needed."],
            "A separate file named with copy is created on disk. The original stays in place and the copy starts without its History.",
            "If copying fails, check the workspace, disk space and status. An existing file is not overwritten."),
        CommandIds.NewWorkspaceFile or CommandIds.NewFolder => new(
            ["Select a parent folder in the Library if one is open, or choose another folder in the creation form.",
             open,
             "Check Destination and Parent folder. Choose Other folder… to browse another location if needed.",
             id == CommandIds.NewFolder ? "Enter an unused Folder name." : "Enter an unused File name. Tern adds .md if there is no extension.",
             "Check the full creation path, then choose Create. Choose Cancel to create nothing."],
            id == CommandIds.NewFolder ? "A new folder is created at the selected location." : "A new file is created at the selected location and opened.",
            "If Create is unavailable, check the name, parent folder and permissions. Existing items are not overwritten."),
        CommandIds.Undo or CommandIds.Redo => new(
            ["Open a writable note in Source or Split.",
             id == CommandIds.Undo ? "Find the edit you want to reverse." : "First undo the edit you want to restore.",
             open,
             "Check the note and save it when ready."],
            id == CommandIds.Undo ? "The latest undoable edit is reversed in the open note." : "The latest available undone edit is applied again in the open note.",
            "If the action is unavailable, there may be no matching edit to undo or redo. Saving is a separate action."),
        CommandIds.Cut or CommandIds.Copy => new(
            ["Open a note in Source or Split.",
             "Select the text. If the current-line option is enabled, you can leave the cursor on a line instead.",
             open,
             id == CommandIds.Cut ? "Paste the copied text where you want it. Use Edit → Undo to restore a successful cut if needed." : "Paste the copied text where you want it."],
            id == CommandIds.Cut ? "The selected text is copied, then removed from the open note. Save separately to keep the removal." : "The selected text is copied to the clipboard. The note is unchanged.",
            "If nothing is copied, select text and check clipboard access. A changed target is copied but not cut."),
        CommandIds.Paste => new(
            ["Copy text, a supported image or spreadsheet cells.",
             "Open a writable note in Source or Split and place the cursor, or select text to replace.",
             open,
             "If spreadsheet choices appear, choose Paste as table, Paste plain text or Cancel.",
             "Check the result. Use Edit → Undo if needed, then save."],
            "The clipboard is inserted at the selected position. Supported HTML is converted to Markdown and image files follow the image insertion rules.",
            "Use Paste Plain Text to avoid conversion. If the note or selection changes while pasting, select the target and try again."),
        CommandIds.PastePlain => new(
            ["Copy text to the clipboard.",
             "Open a writable note in Source or Split and place the cursor, or select text to replace.",
             open,
             "Check the text. Use Edit → Undo if needed, then save."],
            "Plain clipboard text is inserted without HTML conversion, table prompts or automatic link wrapping.",
            "If no text is inserted, copy plain text first and check the status."),
        CommandIds.PasteTable => new(
            ["Copy at least two consistent rows of CSV or tab-separated cells.",
             "Open a writable note in Source or Split and place the cursor, or select text to replace.",
             open,
             "Check the table in Reading. Use Edit → Undo if needed, then save."],
            "The copied cells become a Markdown table in the open note.",
            "If the rows have inconsistent columns or are not a supported grid, nothing is pasted. Correct the copied data and try again."),
        CommandIds.SelectAll => new(
            ["Open a note in Source or Split.",
             open,
             "Choose another action, such as Copy, only if you want to use the selection."],
            "All text in the writing pane is selected. Selecting it does not change the note.",
            "Return focus to Source or Split if the writing pane is hidden."),
        CommandIds.ReopenClosedTab => new(
            ["Close a saved note whose file still exists.",
             open,
             "Review the reopened note."],
            "The most recently closed available saved file opens again.",
            "Reopen Closed Tab is not a backup for unsaved edits. Check Recently Discarded Drafts for an available safety copy."),
        CommandIds.NextTab or CommandIds.PreviousTab => new(
            ["Open at least two notes.",
             open,
             "Repeat the action to move through the open tabs."],
            id == CommandIds.NextTab ? "The next open tab becomes active, wrapping at the end." : "The previous open tab becomes active, wrapping at the beginning.",
            "If there is no other tab, open another note first. Switching tabs does not save or close either note."),
        CommandIds.ToggleSidebar or CommandIds.ToggleRightPanel => new(
            [id == CommandIds.ToggleSidebar ? "Decide whether you need the Library panel." : "Decide whether you need the Inspector panel.",
             open,
             "Run the same action again to restore the previous visibility."],
            id == CommandIds.ToggleSidebar ? "The Library is shown or hidden without changing files." : "The Inspector is shown or hidden without changing files.",
            "If the panel cannot fit, enlarge the window or hide another pane. Reset Layout restores the usual panel arrangement."),
        CommandIds.ToggleReference => new(
            ["Open the note you are editing and the note you want to read.",
             open,
             "Choose an open note in the Reference pane.",
             "Use the same action again to hide the pane."],
            "The selected reference is shown read-only beside your work. Its text is not changed by viewing it.",
            "If the pane cannot fit, enlarge the window or hide another pane."),
        CommandIds.ToggleFocus => new(
            ["Open a note you want to read or edit.",
             open,
             "Press Escape or run Focus Mode again to return to the surrounding layout."],
            "Focus Mode hides surrounding panels without changing the note.",
            "If a panel remains hidden after leaving Focus Mode, use View → Reset Layout."),
        CommandIds.ResetLayout => new(
            ["Use this when the Library, Inspector or Split layout is hard to find.",
             open,
             "Widen the window if a panel still does not fit."],
            "The usual Library and Inspector widths and an even Split layout are restored. Focus Mode is left.",
            "Documents, fonts, shortcuts and AI connections are kept. A narrow window can still hide a pane."),
        CommandIds.ToggleTheme => new(
            ["You can switch appearance without opening a note.",
             open,
             "Run the action again to switch between light Paper and dark Midnight.",
             "To choose another appearance, use View → Theme or Edit → Settings…."],
            "The application changes appearance without changing document text.",
            "If you want Windows to choose light or dark, select Follow System under View → Theme."),
        CommandIds.ZoomIn or CommandIds.ZoomOut or CommandIds.ZoomReset => new(
            ["Open a note in Source or Split.",
             open,
             id == CommandIds.ZoomReset ? "Check the restored text size." : "Repeat the action until the Source text is comfortable."],
            id == CommandIds.ZoomIn ? "Source and Reference text become larger." : id == CommandIds.ZoomOut ? "Source and Reference text become smaller." : "Source and Reference text return to their default size.",
            "Source sizes range from 8 to 48. Reading has a separate font-size setting; the saved note is unchanged."),
        CommandIds.LinkBack or CommandIds.LinkForward => new(
            ["Follow a link to another note, or go back once to have somewhere to return to.",
             open,
             "Tern opens the previous (Back) or next (Forward) visited note in the current tab and restores where you were reading.",
             "Repeat to keep moving through the notes you visited."],
            "The earlier or later note replaces the one in this tab. A note with unsaved edits is never replaced; the other note opens in a new tab instead.",
            "If nothing happens, no earlier or later note is recorded, or the note was moved or deleted."),
        CommandIds.ReadCurrentLine or CommandIds.ReadDocumentStatus => new(
            ["Open a note and place the cursor in Source or Split.",
             open,
             "Listen for the screen-reader announcement."],
            id == CommandIds.ReadCurrentLine ? "Tern requests an announcement of the current line, column and text." : "Tern requests an announcement of the note name, save state, line and available word count.",
            "Screen-reader behavior depends on the native accessibility setup. Very long line announcements are shortened."),
        CommandIds.Welcome => new(
            ["You can open Quick Start without changing an existing note.",
             open,
             "Read the introduction to Source, Reading and saving.",
             "Choose a sample for a separate unsaved practice note, or Close to return."],
            "Quick Start is shown. A practice sample is a new unsaved note.",
            "Use Help → Learn Tern… for detailed local guides after closing Quick Start."),
        CommandIds.RevealInExplorer => new(
            ["Open a saved local note.",
             open,
             "Inspect its location in Windows File Explorer."],
            "File Explorer shows the saved file's location. The note is not changed.",
            "If the action is unavailable, save the note locally first and check that its location still exists."),
        CommandIds.About => new(
            ["You can inspect the application information without opening a note.",
             open,
             "Read the version and other information. Expand the component details if needed.",
             "Choose Close when finished."],
            "About Tern shows the current version and component information.",
            "The displayed version identifies this installed build; it does not establish that a newer release is available."),
        CommandIds.Exit => new(
            ["Review your open notes before closing Tern.",
             open,
             "For each unsaved note, choose Save to keep edits, Don't save to discard them, or Cancel to keep Tern open.",
             "If a save or session warning appears, read its choices before continuing."],
            "Tern closes after the required decisions and session checks. Saved files remain on disk.",
            "If you cancel, Tern stays open. Saves already completed are not undone."),
        CommandIds.LibraryFiles => new(
            ["Open a folder or workspace if you want to browse its files.",
             open,
             "Expand a folder or workspace using its arrow.",
             "Select a file to open it. Select it again to return to its open tab."],
            "The Library shows the supported files in each open folder or workspace.",
            "If the Library is empty, choose File → Folders and workspaces → Open Folder… and select a folder."),
        CommandIds.LibraryRecent => new(
            ["Choose File → Open Recent → More… to browse every retained local file reference.",
             "Filter by file name or path and select one or more available files. Filtering keeps your selection. Choose Open to open the selected files.",
             open + " Recent workspaces and online links are also available there."],
            "Each selected file opens in a document tab.",
            "More… is disabled when file history is empty. An error marks a missing file. Warnings cover unavailable locations and online-only files. Focus or hover over the status for details. If a file becomes unavailable when you choose Open, review the remaining selection and choose Open again."),
        CommandIds.LibrarySearch => new(
            ["Open a named workspace.",
             "Choose Edit → Find in Workspace… and search for a word or phrase.",
             open,
             "Select a result to open its source note.",
             "Use Next results or Previous results to see more matches."],
            "The Library shows the latest search results for the selected workspace.",
            "If there are no results, check the search words and the indexing status. A plain folder needs to be made a workspace first."),
        CommandIds.LibraryBacklinks => new(
            ["Open a named workspace and a saved note in it.",
             open,
             "Select a backlink to open the note that contains the link."],
            "The Library lists notes that link to the current note. Viewing them does not edit either source.",
            "If the list is empty, check the selected note and wait for workspace links to finish updating."),
        CommandIds.LibraryBrokenLinks => new(
            ["Open a named workspace.",
             open,
             "Wait for the link check to finish.",
             "Select a broken link to open its source note.",
             "Check the destination before editing the link."],
            "The Library lists links that Tern could not resolve. Opening a result does not repair it automatically.",
            "If checking is unavailable or incomplete, read its status and check the workspace's access."),
        CommandIds.LibraryTasks => new(
            ["Open a named workspace with Markdown checklist items.",
             open,
             "Choose Open, Done or All above the task list.",
             "Choose Filters to filter by path or document tag, or change grouping by file.",
             "Select a task to open its source line, or choose its checkbox to change its state.",
             "Use Undo in that note to reverse a checkbox change. Save the note to keep it on disk."],
            "The Library lists workspace tasks. A checkbox change to a closed note opens it in the background without saving.",
            "Check the task status for unavailable or unverified notes. Refresh the list if a task changed or moved."),
        CommandIds.LibraryTags => new(
            ["Open a named workspace with tagged notes.",
             open,
             "Select a tag to search the notes that use it."],
            "The Library shows each tag and its document count. Selecting a tag starts a workspace search.",
            "If a tag is missing, check its spelling in the note and wait for workspace analysis to update."),
        CommandIds.LibraryMentions => new(
            ["Open a named workspace and a saved note in it.",
             open,
             "Select a mention to open its source note and line."],
            "The Library lists notes that mention the current note's title or aliases without already linking to it.",
            "If no mentions appear, check the selected note and wait for workspace analysis to finish."),
        CommandIds.LibraryGraph => new(
            ["Open a named workspace and a saved note in it.",
             open,
             "Read the incoming and outgoing link labels.",
             "Select a neighbouring note to open it."],
            "The Library shows notes directly linked to or from the current note. It does not change them.",
            "If no neighbours appear, check the selected note and its links, then wait for workspace analysis."),
        CommandIds.NewFile => new(
            ["You can start a note without opening a folder.",
             open,
             "Choose Source or Split.",
             "Type your note in the writing pane.",
             "Choose File → Save when you want to keep it.",
             "Choose a folder and filename in the save dialog."],
            "A new note opens in its own tab. It stays unsaved until you save it.",
            "If you cancel the save dialog, the unsaved note stays open. Choose Save again when ready."),
        CommandIds.NewFromTemplate => new(
            ["You can start from a template without opening a workspace.",
             open,
             "Search for a template or select one from the list.",
             "Read the preview.",
             "Choose Use template, or Cancel to leave without creating a note.",
             "Edit the new note and choose File → Save when ready."],
            "The template opens as a separate unsaved note. The template itself is not changed.",
            "If there are no matches, try a shorter search. Check Activity for template loading problems."),
        CommandIds.OpenTodaysNote => new(
            ["Open and select a named workspace.",
             "A new daily note is created on disk immediately if today's file does not exist.",
             open,
             "Edit the note and save any changes when ready."],
            "Today's note opens from the workspace's Journal folder. An existing note is not replaced.",
            "If the action is unavailable, select a named workspace and check that its Journal folder is writable."),
        CommandIds.OpenFile => new(
            ["Have a Markdown or text file available on your computer.",
             open,
             "Choose one or more files in the file picker.",
             "If asked about unsaved text, read the choices before continuing. Save keeps edits; Don't save discards them; Cancel keeps the draft open."],
            "The chosen files open in tabs. Opening alone does not change their saved text.",
            "If a file does not open, check its path and access permissions. Your existing draft is kept."),
        CommandIds.Save => new(
            ["Open a writable note with changes, or a new note.",
             open,
             "For a new note, choose a folder and filename in the save dialog.",
             "If the file changed elsewhere, read the conflict choices before continuing."],
            "A successful save writes the current text and selected encoding and line endings.",
            "If you cancel a dialog or saving fails, the note remains open with its unsaved text. Check the message and try again."),
        CommandIds.SaveAs => new(
            ["Open the note you want to save at another location.",
             open,
             "Choose a folder and filename in the save dialog.",
             "If asked to replace a file, choose Cancel to keep the original file, or confirm only after checking its name.",
             "For a read-only note, confirm the separate UTF-8 copy only after reviewing the warning."],
            "After a successful save, the chosen file is the note's saved location. A read-only original stays protected.",
            "If the destination is already open or unavailable, choose another filename. Cancel keeps your open note."),
        CommandIds.SaveAll => new(
            ["Review the open notes that need saving.",
             open,
             "Choose a folder and filename for each new note when asked.",
             "Read any conflict or replacement prompt before confirming."],
            "Each successful save writes that note using its selected encoding and line endings.",
            "A canceled or failed save leaves that note unsaved. Check its tab and save it again when ready."),
        CommandIds.OpenFolder => new(
            ["Choose an existing folder on your computer.",
             open,
             "Select the folder in the picker.",
             "Expand its tree in All Files and select a note."],
            "The folder appears in the Library without creating a workspace descriptor.",
            "If the folder is unavailable, check its path and permissions. Use Open Workspace for a saved workspace."),
        CommandIds.OpenWorkspace => new(
            ["Find a saved workspace folder, or an existing legacy workspace.",
             open,
             "Select its root folder in the picker.",
             "Expand its Library tree and select a note."],
            "The workspace opens with its saved context. Its content search and links prepare in the background.",
            "For a plain folder, use Open Folder first. Make Folder a Workspace… can add workspace features."),
        CommandIds.CreateWorkspace => new(
            ["Choose a writable parent folder and a new workspace name.",
             open,
             "Choose the destination. Select Other folder… to browse for a different parent.",
             "Enter an unused name in Workspace name.",
             "Check the full creation path and choose Create. Choose Cancel to leave it unchanged."],
            "Tern creates and opens a new workspace folder with a workspace descriptor.",
            "If the name or location is refused, check the message and choose another. Existing folders are not overwritten."),
        CommandIds.PromoteFolder => new(
            ["Open a plain folder and select it in the Library.",
             open,
             "Read the folder path and the explanation of the workspace descriptor.",
             "Choose Make workspace to continue, or Cancel to leave the folder unchanged."],
            "The folder becomes a workspace. Its existing documents are not moved or renamed.",
            "If the action is unavailable, select a writable plain folder outside another workspace."),
        CommandIds.CloseTab => new(
            ["Review the active note before closing it.",
             open,
             "If asked, choose Save to keep edits, Don't save to discard them, or Cancel to keep the tab open."],
            "The tab closes after the necessary decision. A saved file remains on disk.",
            "If the tab stays open, check for a canceled save or a message explaining what needs attention."),
        CommandIds.CloseDocuments => new(
            ["Review the open notes before closing them.",
             open,
             "For each unsaved note, choose Save, Don't save or Cancel after reading the prompt."],
            "The requested document tabs close after their save decisions. Saved files remain on disk.",
            "Cancel keeps the affected work open. Any saves already completed remain saved."),
        CommandIds.CloseWorkspace => new(
            ["Select the folder or workspace you want to close.",
             open,
             "For each affected unsaved note, choose Save, Don't save or Cancel after reading the prompt."],
            "The selected root closes after its save decisions. Its files remain on disk.",
            "If you cancel a decision, check the remaining open tabs and roots. Completed saves are not undone."),
        CommandIds.CloseAllWorkspaces => new(
            ["Review the open workspace roots and their unsaved notes.",
             open,
             "For each affected unsaved note, choose Save, Don't save or Cancel after reading the prompt."],
            "The workspace roots close after their save decisions. Standalone notes and files on disk remain.",
            "If a decision is canceled, review the open roots and tabs. Completed saves remain saved."),
        CommandIds.ViewSource => new(
            ["Open or create a note.",
             open,
             "Click the Source writing pane to edit the Markdown."],
            "Source shows the editable writing marks without the Reading pane.",
            "If you cannot edit, check whether the note is read-only or still loading."),
        CommandIds.ViewSplit => new(
            ["Open or create a note.",
             open,
             "Write in Source and inspect the Reading preview beside it."],
            "Source and preview are shown together without changing the saved note.",
            "If a pane is hidden, widen the window or hide another panel. Synchronise scrolling is a separate setting."),
        CommandIds.ViewReading => new(
            ["Open or create a note.",
             open,
             "Scroll through the rendered note.",
             "Choose Source or Split when you want to edit again."],
            "The rendered note is shown while the Source pane is hidden. The Markdown is unchanged.",
            "If you need to change text, return to Source or Split."),
        CommandIds.Find => new(
            ["Open a note containing the text you want to find.",
             open,
             "Enter the text in Find in current document.",
             "Choose Next match or Previous match to move between results.",
             "Close find when you are finished."],
            "Matching text is highlighted. Finding does not change the note.",
            "If there are no matches, check the spelling and the Match case, Whole word and regular-expression options."),
        CommandIds.Replace => new(
            ["Open a writable note and decide what text should change.",
             open,
             "Enter the current text in Find in current document.",
             "Enter the new text in Replace with.",
             "Review the match and search options.",
             "Choose Replace for one match, or Replace all for every match.",
             "Choose Edit → Undo if the result is not right. Save when ready."],
            "The chosen matches change in the open note. They are not written to disk until saved.",
            "If no match appears, check the search options. Cancel or close find to leave the remaining text unchanged."),
        CommandIds.FindInWorkspace => new(
            ["Open and select a named workspace.",
             open,
             "Type a word or phrase to search its documents.",
             "Choose a result to open the note at the matching line.",
             "Use Next results or Previous results when more matches are available."],
            "The results show matching workspace notes. Searching does not edit them.",
            "If the folder is not a workspace, use Make Folder a Workspace… first. Check the search status if indexing is incomplete."),
        CommandIds.ReplaceInWorkspace => new(
            ["Open and select a named workspace.",
             open,
             "Enter the exact text to find and the replacement. An empty replacement removes the matches.",
             "Choose Match case if the letter case must match.",
             "Choose Preview replacements. No note is changed yet.",
             "Review the Before and After text for each note.",
             "Matching closed notes are saved to disk when you apply. Open notes change in memory and need Save.",
             "Choose Apply reviewed changes only if you agree, or Keep notes unchanged to cancel."],
            "Reviewed changes are applied only where the source still matches. Open-note edits can be undone in their notes.",
            "If the preview is incomplete or a note changed, read the warning and try again. Cancel leaves the proposed changes unapplied."),
        CommandIds.QuickOpen => new(
            ["Open a workspace to search its filenames, or use Recent files without one.",
             open,
             "Type part of a filename, heading or command. Choose Files, Headings, Commands, Open tabs or Recent to narrow the results.",
             "Select a result to open it.",
             "You can also start a search with # for headings, > for commands or @ for open tabs."],
            "The chosen note or heading opens without changing its text.",
            "If a file is missing, check the selected workspace or its Recent entry. Workspace headings appear as analysis becomes available."),
        CommandIds.GoToHeading => new(
            ["Open a note, and select a workspace if you want to search its headings.",
             open,
             "Type part of the heading in the Headings view. You can also start a Quick Open search with #.",
             "Select a result to open its note at that heading."],
            "In a workspace, matching headings can come from any indexed note. Without one, Tern searches open saved notes.",
            "If a heading is missing, check the workspace and wait for analysis. Use the Inspector Outline for headings in the current note."),
        CommandIds.GoToLine => new(
            ["Open a note.",
             open,
             "Enter a positive line number.",
             "Select the Go to line result."],
            "The Source caret moves to that line. Numbers beyond the end go to the last line.",
            "If no result appears, enter a whole number greater than zero."),
        CommandIds.CommandPalette => new(
            ["You can open the command palette without a note.",
             open,
             "Type part of an action's name or a phrase such as make PDF. Use the category list for Suggested, Favorites or Recent commands. Select the star to keep a command in Favorites.",
             "Select an available action to run it.",
             "Press Escape to close the palette without choosing an action."],
            "The selected action runs. Unavailable actions explain what they need.",
            "If an action is unavailable, read its reason and open or select the required note or workspace."),
        CommandIds.ExportAs => new(
            ["Open an existing file or write text in a new note.",
             open,
             "Choose HTML page (.html), PDF document (.pdf) or Plain text (.txt).",
             "Review the format options. PDF offers Paper size, Margins and Print page numbers.",
             "Choose Browse… to select an output folder and filename, or choose Export to pick one.",
             "Choose Export to create the separate copy.",
             "After export succeeds, choose Open file to inspect the result."],
            "A separate output file is created. The Markdown note remains unchanged.",
            "If export is unavailable, check that the note is not blank and that the destination is writable. Close cancels an unfinished export."),
        CommandIds.Print => new(
            ["Open an existing file or write text in a new note.",
             open,
             "Review the pages in Print Preview.",
             "Choose All, Current page or Pages. For Pages, enter a range such as 1-3, 5.",
             "Choose Print… to select a printer and copies.",
             "Alternatively, choose Open selected PDF… to open the selected pages in a PDF reader."],
            "Only the selected pages are sent to the printer or opened as a PDF. The Markdown note is unchanged.",
            "If Print… is unavailable, check the selected range and Windows printer setup. Close the preview to leave without printing."),
        CommandIds.InsertLink => new(
            ["Open a writable note in Source or Split and place the cursor.",
             open,
             "Choose Web address, Local file, Heading in this document or Workspace note.",
             "Enter or select the destination. For a local file, save the note first and use Browse… if needed.",
             "Enter Link text (optional), or leave it blank to use the destination.",
             "Choose Insert link. Choose Cancel to leave the note unchanged.",
             "Review the link and save the note when ready."],
            "A Markdown or workspace link is inserted at the cursor. Undo reverses the insertion.",
            "If Insert link is disabled, check the destination and the validation message. Workspace notes require a saved note in a ready workspace."),
        CommandIds.InsertTable => new(
            ["Open a writable note in Source or Split and place the cursor.",
             open,
             "Enter Rows (including header), from 1 to 100.",
             "Enter Columns, from 1 to 20.",
             "Check the preview and choose Insert table, or Cancel to keep the note unchanged.",
             "Fill in the headings and cells, then save when ready."],
            "A Markdown table is inserted at the cursor, or replaces the selection. Undo reverses the insertion.",
            "If Insert table is unavailable, check the row and column limits and the validation message."),
        CommandIds.InsertImage => new(
            ["Open a writable note in Source or Split and place the cursor.",
             open,
             "If asked, save the new note before continuing.",
             "Choose an image if a file picker opens.",
             "If asked, choose Link original or Copy image. For a copy, choose its destination.",
             "Review the picture in the preview and save the note."],
            "The note links to the chosen picture. Undo removes the link, not a copied picture file.",
            "If a destination already exists, read the replacement warning. Choose Cancel to keep the existing picture."),
        CommandIds.PasteImage => new(
            ["Copy a supported image file or image pixels, then place the cursor in a writable note.",
             open,
             "If asked, save the new note before continuing.",
             "If asked, choose Link original or Copy image. For a copy, choose its destination.",
             "Review the picture in the preview and save the note."],
            "The note links to the picture. Undo removes the link, not a copied picture file.",
            "If no image data is on the clipboard, copy an image first. Choose Cancel at a replacement prompt to keep the existing picture."),
        CommandIds.AskKnowledge => new(
            ["Open a workspace containing your source notes.", open,
             "Enter a question, review the source notes and connection, then request the answer."],
            "An answer with citations appears for review.",
            "If evidence is missing, review the selected folder and choose additional relevant notes."),
        CommandIds.ExploreNotes => new(
            ["Open a workspace or folder and save an AI connection first.",
             open,
             "Step 1: type your question in your own words, then choose Next.",
             "Step 2: choose where to look (the whole workspace, your folder, or a folder you pick with …), check the AI caption, then choose Next.",
             "Step 3: read what would be sent. Untick the box to run a local keyword search only, then choose Next.",
             "Step 4: read the ranked results. Click a row, or Ctrl-click several, then choose Open selected. Each file opens in its own tab.",
             "Choose Back to change a step, or Close when finished."],
            "A list of files ranked by relevance, each with a score, a short excerpt and its folder, plus a short cited answer when the AI is used. Nothing in your notes changes.",
            "If Explore your notes is unavailable, add an AI connection and open a workspace. With no Smart model, or in a Private workspace, results appear in keyword order without AI ranking."),
        CommandIds.ConnectWithMcp => new(
            ["Save an MCP server under Edit → Settings → AI connections. For an AI-written answer, also save a writing connection.",
             open,
             "For a literal server reply, select Run without AI, choose a method and fill in its JSON arguments. Review the destination and values before choosing Run once. For an AI-written answer, choose the MCP server and type your question. Choose a method, or keep Let Tern choose the best method. Tern compares your question with method names, descriptions and parameter names, then checks the required inputs. Your AI chooses the next method and adapts after each reply. Then choose Next.",
             "Step 2: choose where the answer goes and which AI connection writes it, then choose Next.",
             "Step 3: read what will be sent and tick the box to agree, then choose Next.",
             "Step 4: wait for the answer, read it and its source, then choose Close to add it to the note.",
             "Choose Back to change a step, Start over to begin again, or Cancel to leave the note unchanged."],
            "The Answer step shows the server, methods and inputs used. With an editable note, Close adds the answer as one change. Undo removes it. When copying is offered, choose Copy and close. The note is unsaved until you save.",
            "If Connect with MCP is unavailable, save an MCP server. To use it without AI, choose Run without AI, enter the JSON arguments, and review the endpoint, method and values before running it."),
        CommandIds.AskAI => new(
            ["Open a writable note and select an AI connection. Select text first if you want to work on that selection.",
             open,
             "Enter an instruction and review the selected connection and text scope.",
             "Choose Generate for review only when you agree to send that information.",
             "Compare BEFORE and AFTER in the review.",
             "Choose Apply changes or Insert result, as shown. Choose Close or press Escape to discard the suggestion.",
             "Use Edit → Undo if needed, then save the note when ready."],
            "The reviewed suggestion changes the chosen target or inserts new text. It remains unsaved until you save.",
            "If the note changes during generation, applying is disabled. Start again with the current note, or review Insert at cursor when offered."),
        CommandIds.AIConnections => new(
            ["Have the service details and any required credential ready. Opening this screen sends nothing.",
             open,
             "Choose a service from the alphabetical list. Type part of its name to filter the list.",
             "Choose Next. Tern suggests an available connection name and fills the selected service’s configured settings. Enter the credential if required. For MCP, enter your server address. Validation can fill the name from the server if you keep the suggested name.",
             "Advanced shows the service’s configured model discovery URL and request timeout. The standard timeout is 300 seconds (five minutes). For a custom endpoint, enter its documented same-origin model-list URL if available.",
             "Expand How Tern asks for each feature to see which role each feature uses. Choose Validate key or Check connection, then Next. Review the Fast and Smart models. Tern can reuse a previously verified role for the same destination when the current account lists that model. Otherwise the proposal uses reported text support and input limits, or catalog order. Reasoning starts at Provider default. The single dropdown uses the shared choices and labels reported by the selected models. With standard OpenAI endpoints, discovery also checks the public model guide for recommendations and reasoning levels that match your account models. For Grok, the options come from the model capabilities returned by xAI. Search either model field by name or enter its exact ID. Use recommended pair restores the proposed models. When the service omits reasoning choices, choose Custom, enter the exact value and choose Validate reasoning on Choose models. Validate reasoning stays available while Custom is selected. If Tern suggests a spelling, enter it exactly and validate again. On Choose models, select Help with this error above the validation message in the wizard footer to open a troubleshooting question in Ask & learn. Next becomes available after the check passes. Provider default and listed levels can continue immediately. For native Ollama, Check connection reads details for the selected or proposed pair. Read selected model details refreshes the current selections.",
             "Review the destination and choose Validate connection to send the fixed test message.",
             "Choose Save connection, or Save changes for an existing connection. In Settings, double-click a connection name or press F2 to rename it. Use Delete at the right of its card, check the name and choose Yes, delete to remove it and its stored credential. Cancel keeps the connection. Connection pickers throughout Tern update after renaming or deletion."],
            "The saved connection appears in Tern's AI menu. Saving alone does not prove that the service works.",
            "Check the endpoint, model, credentials and error message if validation fails. Copilot and MCP have their own connection guides."),
        CommandIds.Settings => new(
            ["You can change preferences without opening a note.",
             open,
             "Choose a category or search Find a setting.",
             "AI connections save immediately, even if you cancel Settings.",
             "Change the preference you want to adjust.",
             "Choose Apply to save and close Settings.",
             "Choose Cancel to close without applying pending preferences.",
             "If asked, choose Discard changes or Keep editing."],
            "Applied preferences are saved. They do not rewrite your documents.",
            "If a setting is unavailable, check its explanation and any related preference. Previously applied changes are not undone by Cancel."),
        CommandIds.Shortcuts => new(
            ["Open the keyboard shortcut editor.",
             open,
             "Search for a command and select it.",
             "Choose Change or Add shortcut and press the desired combination.",
             "Choose Save for available keys. Review any conflict before moving a shortcut.",
             "Choose Cancel to leave the command unchanged or Undo to reverse the last saved change.",
             "If you opened shortcuts from Settings, choose Apply in Settings to finish.",
             "If saving fails, closing offers Apply changes, Discard changes or Keep editing."],
            "The command uses the saved assignment. Guides show its current shortcut.",
            "If the keys are reserved or already assigned, read the conflict and choose another combination."),
        _ when TableEditingService.Handles(id) => TableCommandGuide(id, open),
        _ => null,
    };

    private static CommandGuide SectionCommandGuide(string id, string open)
    {
        var (warning, result, limit) = id switch
        {
            CommandIds.MoveSectionUp => ("The heading and its subsections move together.", "The section moves before its previous sibling.", "The first sibling cannot move up."),
            CommandIds.MoveSectionDown => ("The heading and its subsections move together.", "The section moves after its next sibling.", "The last sibling cannot move down."),
            CommandIds.PromoteSection => ("Every heading in the section moves up one level.", "The section and its subsections use larger heading levels.", "A heading cannot move above level 1."),
            CommandIds.DemoteSection => ("Every heading in the section moves down one level.", "The section and its subsections use smaller heading levels.", "A heading cannot move below level 6."),
            _ => throw new ArgumentOutOfRangeException(nameof(id)),
        };
        return new CommandGuide(
            ["Open a writable note in Source or Split.",
             "Place the cursor on a heading or inside its section.",
             warning,
             open,
             "Check the changed section. Use Edit → Undo if needed, then save."],
            result + " The edit is not saved until you save the note.",
            limit + " Open Activity to read the outcome. The Outline context menu also offers this action.");
    }

    private static CommandGuide InlineCommandGuide(string id, string open)
    {
        var (example, result, limit) = id switch
        {
            CommandIds.Bold => ("**important**", "The selected words appear bold in Reading.", "Use the same action on the marked words to remove bold."),
            CommandIds.Italic => ("*important*", "The selected words appear italic in Reading.", "Use the same action on the marked words to remove italics."),
            CommandIds.InlineCode => ("`name`", "The selected words appear as inline code in Reading.", "Backticks in the selection may need a longer surrounding fence."),
            CommandIds.Strikethrough => ("~~old~~", "The selected words are marked for strikethrough.", "Reading support depends on the selected Markdown profile."),
            _ => throw new ArgumentOutOfRangeException(nameof(id)),
        };
        return new CommandGuide(
            ["Open a writable note in Source or Split.",
             "Select the words to change, or place the cursor where you want to type.",
             open,
             "Check the result in Reading. Use Edit → Undo if needed, then save."],
            result + " For example: " + example + ". The edit is not saved until you save.",
            limit, example);
    }

    private static CommandGuide HeadingCommandGuide(string id, string open)
    {
        var (instruction, result) = id switch
        {
            CommandIds.Paragraph => ("Select the heading paragraphs to change.", "The heading markers are removed and the words remain."),
            CommandIds.Heading1 => ("Place the cursor on the line for the title.", "The line becomes a level 1 heading."),
            CommandIds.Heading2 => ("Place the cursor on the line for the section.", "The line becomes a level 2 heading."),
            CommandIds.Heading3 => ("Place the cursor on the line for the subsection.", "The line becomes a level 3 heading."),
            CommandIds.Heading4 => ("Place the cursor on a paragraph or select several lines.", "The selected paragraphs become level 4 headings."),
            CommandIds.Heading5 => ("Place the cursor on a paragraph or select several lines.", "The selected paragraphs become level 5 headings."),
            CommandIds.Heading6 => ("Place the cursor on a paragraph or select several lines.", "The selected paragraphs become level 6 headings."),
            CommandIds.HeadingUp => ("Place the cursor on an existing heading line.", "The heading becomes one level larger; a level 1 heading becomes plain text."),
            CommandIds.HeadingDown => ("Place the cursor on a heading or plain line.", "The heading becomes one level smaller; a plain line becomes a level 1 heading."),
            _ => throw new ArgumentOutOfRangeException(nameof(id)),
        };
        return new CommandGuide(
            ["Open a writable note in Source or Split.", instruction, open,
             "Check the heading in Reading. Use Edit → Undo if needed, then save."],
            result + " The edit is not saved until you save.",
            "Heading levels range from 1 to 6. Check the cursor is on the intended line.");
    }

    private static CommandGuide LineCommandGuide(string id, string open)
    {
        var (example, result) = id switch
        {
            CommandIds.ToggleQuote => ("> quoted words", "The chosen lines become a quotation."),
            CommandIds.ToggleBullet => ("- first item", "The chosen lines become bullet-list items."),
            CommandIds.ToggleNumbered => ("1. first item", "The chosen lines become numbered-list items."),
            CommandIds.ToggleTask => ("- [ ] first task", "The chosen lines become unchecked tasks."),
            _ => throw new ArgumentOutOfRangeException(nameof(id)),
        };
        return new CommandGuide(
            ["Open a writable note in Source or Split.",
             "Place the cursor on a line, or select the lines to change.",
             open,
             "Check the result in Reading. Use the same action to remove its matching marks, or use Edit → Undo.",
             "Save the note when ready."],
            result + " For example: " + example + ".",
            "Check the selection and Markdown profile if the preview differs. Toggling a task's check is a separate action.");
    }

    private static CommandGuide TableCommandGuide(string id, string open)
    {
        var warning = id switch
        {
            CommandIds.TableDeleteRow => "The current row and its cells will be removed.",
            CommandIds.TableDeleteColumn => "The current column and its cells will be removed.",
            CommandIds.TableSortAscending or CommandIds.TableSortDescending => "The data rows will be reordered.",
            _ => "The change applies to the table containing the cursor.",
        };
        return new CommandGuide(
            ["Open a writable GFM or Extended note in Source or Split.",
             "Click inside the table cell you want to change.",
             warning,
             open,
             "Check the table. Use Edit → Undo if the change is not right.",
             "Save the note when ready."],
            TableCommandResult(id) + " The edit remains unsaved until you save.",
            "If the command is unavailable, check the cursor position and table limits. A table must keep its header and at least one column.");
    }
}
