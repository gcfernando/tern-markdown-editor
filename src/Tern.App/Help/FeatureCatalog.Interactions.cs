namespace Tern.App.Help;

public static partial class FeatureCatalog
{
    private static IEnumerable<FeatureHelp> InteractionGuides()
    {
        yield return Control("linktarget", "Link to a heading, workspace note, file or web address",
            "Choose a destination type before inserting the link.",
            "Open Format → Insert Link and enter the text to display. For Web address, enter the intended URL. For Local file, save the current note first and choose Browse.",
            "For Heading in this document use Search headings and select the target. For Workspace note use Search workspace notes and headings and select a result.",
            "Check the destination, choose Insert link and test it in Reading. Save your note.",
            "The link appears in the source with the chosen text and destination.",
            "If the local file is on another drive, copy it onto the same drive as the note and select that copy. For missing headings, check the Markdown heading syntax.");

        yield return Control("savedsearch", "Save, run and forget workspace searches",
            "Each workspace has its own search shortcuts.",
            "Open workspace search, type your query and choose Save search. Look for confirmation in Session activity.",
            "Return to Library Shortcuts in the same workspace and choose the saved query to run it. Use Previous results or Next results when a search has multiple pages.",
            "Use the close icon beside the query to forget that saved search. Check its name before selecting it.",
            "Removing the shortcut leaves the matching documents alone.",
            "If the workspace changed, return to the original workspace. Run the search again before trying to save it.");

        yield return Control("taskconflict", "Resolve an unreadable or conflicting Explore task",
            "The folder can contain an older question while you are working on a new one.",
            "Choose Resolve saved task if the older task cannot be read. Try Retry opening first. Keep older copy leaves it in place.",
            "Set aside older copy preserves the unreadable data and allows a new checkpoint. In a private workspace Delete older saved copy permanently removes that copy. Check before proceeding.",
            "Open Choose which task to keep if two questions conflict. Decide later keeps both for now. Keep current question replaces the saved task. Open saved task replaces your current question.",
            "The chosen task becomes current. These choices leave the source notes alone.",
            "If the task changed while you were deciding, compare both again before replacing either.");

        yield return Control("diskchoice", "Choose between your edits and a changed file on disk",
            "Another application may have saved a different version of your open file.",
            "At File changed on disk, cancel if unsure. Choose Save my copy and use a separate path to preserve your edits.",
            "Use disk version takes the external text. Replace disk with mine overwrites the external version. Verify which changes to keep first.",
            "Choose Merge when offered to compare both versions. If reloading instead, Discard my edits and reload drops unsaved edits.",
            "Check the resulting text and file path before continuing.",
            "Merge can be unavailable if Tern cannot read the disk version without loss. Preserve separate copies and check the file encoding.");

        yield return Control("duplicatechoice", "Open another tab or keep both files after a name conflict",
            "Opening another tab and creating another file have different consequences.",
            "If Already open appears, check the document name. Select Open in new tab to keep the current tab as well.",
            "Choose Replace existing tab only if you mean to replace that tab. Cancel to leave it alone.",
            "For a Name already exists warning during a file operation, choose Keep both to use another name, or Cancel to stop.",
            "Check the name and location. A second tab alone does not create a separate disk copy.",
            "Use Save As with a distinct path if you need a separate saved document.");

        yield return Control("savechoice", "Handle unsaved changes, missing folders and replacement prompts",
            "Review the destination and preserve a separate copy before replacing anything.",
            "At Unsaved changes choose Save to keep edits, Cancel to continue editing or Don't save only if you intend to abandon them.",
            "If the parent folder is missing, verify its location before choosing Recreate folder. Choose Save As for a different destination.",
            "When offered Save UTF-8 copy, verify the new file and its characters. At Replace file choose Cancel to keep the existing file or Replace to overwrite it.",
            "Check that the intended file was saved and opens correctly.",
            "If the location is unavailable, keep the tab open and save a separate copy in a writable folder.");

        yield return Control("tabgestures", "Open and close tabs with the mouse",
            "Use the empty space on the tab strip or the tab itself.",
            "Find the strip above the document. Double-click empty space beside the tabs to start a blank document.",
            "To close a specific document, press the middle mouse button on its tab. Check its name before clicking.",
            "If Tern asks about unsaved changes, save the work you need or cancel to keep editing.",
            "A blank tab opens or the targeted tab closes.",
            "Double-clicking a tab, button or scrollbar does not create a note. Use File → New if there is no empty space.");

        yield return Control("librarykeys", "Open or delete a Library item with the keyboard",
            "Keyboard actions depend on which row has focus.",
            "In Library, focus a file in the tree or a stored online entry in the side list. Press Enter or Space to open it.",
            "To remove an eligible local item from disk, focus its row and press Delete. Check the target in the prompt.",
            "Cancel if you only wanted to remove a recent reference. Use the recent entry’s removal action for that instead.",
            "The file opens, or Tern asks before moving an eligible item to the Recycle Bin.",
            "Leave text fields and buttons first. Online-only entries cannot be recycled like local files.");

        yield return Control("readinglinks", "Follow a Reading link with Tab, Enter or Space",
            "Navigate links in Tern’s native Reading preview.",
            "Switch to Reading or Split and move focus into the preview. Use Tab for the next link and Shift+Tab for the previous one.",
            "Press Enter or Space to follow the focused link. With a mouse, hover over a link for its title or destination before clicking.",
            "To request a new tab for a supported document target, use Ctrl+Enter or Shift+Enter on the link, or hold Ctrl or Shift while clicking.",
            "Tern follows the link according to its destination and access rules.",
            "Check the destination in Source if it cannot open. External addresses and headings may behave differently from local notes.");

        yield return Control("inspectimage", "Inspect an image and copy its location",
            "Magnify a loaded picture without changing the original.",
            "In the native Reading preview find a loaded picture and choose Inspect image.",
            "Use Zoom in or Zoom out. Choose Fit image to follow the window size or Reset for the original scale.",
            "For a local file, choose Copy image location when available to copy its path. Press Escape or choose Close.",
            "The inspector closes with the picture and Markdown unchanged.",
            "For a missing or blocked image, use Locate image, Retry image or Review image access as offered. Edit image source takes you to the markup.");

        yield return Control("diagramzoom", "Resize a diagram or open a larger view",
            "See a large diagram without editing its contents.",
            "Find the rendered diagram in native Reading. Where available, choose Fit width to see the whole width or Readable size to scroll sideways.",
            "Choose Open larger view. Use Zoom in and Zoom out to inspect details.",
            "Choose Fit width to follow the window, Reset for normal scale, then Close or Escape to return.",
            "Only the diagram view changes.",
            "If you see code or an error, check the diagram syntax and selected Markdown style in Source first.");

        yield return Control("blockactions", "Copy code, edit source and expand details in Reading",
            "Use the actions beside individual blocks in the native preview.",
            "Find a code block and choose Copy code to clipboard. Paste into a scratch note to check the text.",
            "If a shortened preview offers Copy all source, use it for the complete source of that block. Choose Edit source to work on the underlying Markdown.",
            "For a collapsible details block, activate Toggle details beside its summary. Activate it again to fold the contents.",
            "The code is copied, Source opens for editing or the details section changes visibility.",
            "If copying fails, open Source and select the text manually. Controls vary with the type of block.");

        yield return Control("findkeys", "Move between matches and replace from the keyboard",
            "Find and Replace use different Enter actions.",
            "Open Find in a note and type your search. Press Enter for the next match or Shift+Enter for the previous one.",
            "With Find open use F3 or Shift+F3. Press Enter on a result row to visit it. Press Enter in the replacement field to replace the current match.",
            "Review all matches before using Ctrl+Alt+Enter in Find or Replace to run Replace All. Press Escape to close Find.",
            "The active match changes or the requested replacement runs in this document.",
            "If Replace All is disabled, check that the note is editable and the search has current matches. Use Undo promptly for an unintended edit.");

        yield return Control("tablekeys", "Choose table dimensions and navigate cells",
            "The header counts as one row.",
            "Use GitHub or Extended in an editable note. Open Insert table from Format.",
            "Choose 1–100 rows including the header and 1–20 columns. For two data rows choose three rows. Choose Insert table or Cancel.",
            "In Source, put the caret in the recognized table. Use Tab to move forward or Shift+Tab to move back.",
            "Tern inserts Markdown for the chosen dimensions and lets you navigate cells.",
            "If Tab behaves like ordinary input, verify the separator row and Markdown style and wait for analysis to finish.");

        yield return Control("pastekeys", "Paste at the caret with Shift+Insert",
            "Use the Source editor’s alternate paste key.",
            "Copy the text you want, then open an editable note.",
            "Click in Source and check whether any selected text should be replaced.",
            "Press Shift+Insert. Review the pasted content before saving.",
            "Tern runs the editor’s paste action at the selection or caret.",
            "If the clipboard format is unsuitable, copy the text again and try Paste Plain Text. Use Undo to reverse an unwanted change.");

        yield return Control("checkpointchoices", "Choose which copy to keep during recovery",
            "A checkpoint can differ from both the open draft and the saved file.",
            "In recovery review, compare the checkpoint with your current work. Choose Ask later if you need more time.",
            "Choose Restore as unsaved copy to inspect it separately, or Save recovered copy to write a separate file. Pick a distinct name and verify it.",
            "Only when the original is open, Replace open original can replace its unsaved text. Preserve current edits first. Choose Discard checkpoint only when you no longer need it.",
            "Restoring to a tab leaves the disk version alone until you save. Saving a recovered copy writes the chosen file.",
            "If Replace open original is absent, restore a separate copy and compare the two before saving.");

        yield return Control("resetchoices", "Clear indexes, downloads or the session restore list",
            "Choose exactly which application data to forget.",
            "Finish active operations. Close workspaces and browsed folders before clearing Search indexes. Close cached online tabs before clearing Cached online documents and assets.",
            "In Reset Tern, uncheck Recent history if you want to keep pinned references and the Reopen Closed Tab list. Select only the categories you need.",
            "Session restore list forgets which tabs and roots to reopen. Preferences and keyboard shortcuts restores defaults. Close other dialogs before resetting Remembered window sizes. Review your selection and choose Reset selected.",
            "Tern keeps your documents, open drafts and recovery copies. Reopening a workspace rebuilds a cleared index.",
            "If blocked, read the status, close the indicated items and reopen Reset Tern. Check which categories succeeded before retrying.");

        yield return Control("exportfields", "Set PDF margins or HTML document language",
            "The export format determines which fields appear.",
            "Open Export As and choose PDF document for printed pages or HTML page for the web.",
            "For PDF choose Paper size and enter Margins in millimetres. For HTML choose Appearance and set Document language to the language of your text, for example en or sv.",
            "Use Browse to choose a separate file. Select Export and use Open file or Show in folder to inspect the result.",
            "The exported copy uses the selected options. Setting the language does not translate the text.",
            "If the controls are missing, check Export format. Plain text has no page or HTML appearance settings. Correct invalid values before retrying.");

        yield return Control("servicefields", "Search services and check advanced AI connection fields",
            "Verify the destination before testing a credential.",
            "In AI Connections use Search services to narrow the list. Select the intended service and review its protocol and full AI endpoint.",
            "When configuring a custom service, check the model discovery URL if supplied. Leave Request timeout blank for the configured limit or use the displayed range. Only change Connection settings (JSON) if you understand the fields.",
            "Verify the destination, enter the required key and choose Validate key. Review the models and complete the remaining checks before choosing Save connection.",
            "When Connection saved appears, choose Yes, continue to manage another connection or No, close to finish.",
            "If JSON is invalid, correct its syntax. Revalidate after edits. Keep keys out of Help questions and screenshots.");

        yield return Control("mcpfields", "Choose MCP credentials and check a changed destination",
            "Review the server before authorizing access.",
            "In MCP Connections select the saved connection or create one. For a remote server verify the MCP server endpoint.",
            "Use the optional bearer token or MCP username and password only as required by the trusted server. Check the address again if it has changed.",
            "Choose Validate and wait for success before saving. For the Azure DevOps template, check the organization first because validation can start a local program through Node.js and npm.",
            "The saved profile uses the validated configuration.",
            "If validation was canceled or settings changed, validate again. If a token cannot be loaded, verify the destination before entering a replacement.");

        yield return Control("promptkeys", "What Ctrl+Enter does in AI and Help fields",
            "The focused question or prompt determines the action. Check the destination first.",
            "In the writing prompt, review the request before using Ctrl+Enter for Generate for review. Escape cancels and closes the prompt.",
            "In the notes assistant’s question field, Ctrl+Enter starts finding notes when enabled. Escape cancels active work there.",
            "In the guide search field, Ctrl+Enter invokes the question action when available. Choose offline guides only for local help.",
            "The focused tool starts its own action. Review suggestions before applying edits.",
            "If unsure, use the labeled button. Canceling cannot recall information already sent to a service.");

        yield return Control("shortcutkeys", "Edit a keyboard shortcut using the keyboard",
            "Navigate the shortcut list and record a combination.",
            "Open Keyboard Shortcuts, search for a command and press Down to focus the selected result. Press Enter to open its editor.",
            "Use Tab and Shift+Tab to move through the editor. In the recorder press the whole combination together. Modifier keys alone do not record a shortcut.",
            "Review any conflict. Press Enter when Save is enabled. Choose Apply for pending changes where shown. If opened from Settings, choose Apply in Settings.",
            "The command shows its new assignment after changes are applied.",
            "If a saved assignment is inactive, check Customized for unavailable commands or conflicts. Restore the default if needed.");

        yield return Control("damaged", "Inspect unreadable recovery files at startup",
            "A failed integrity check means Tern could not use a recovery file.",
            "At Some recovery files could not be read, choose Show files to open the folder. Preserve a separate copy before deciding what to remove.",
            "Choose Keep to move affected entries to the damaged subfolder. Delete damaged files removes the unreadable entries.",
            "In the separate review for a readable checkpoint, Discard recovered text permanently deletes it. Choose Keep if you still need it.",
            "Handling damaged entries leaves readable checkpoints and original documents alone.",
            "Keeping a damaged file does not repair it. Look for an intact backup or saved version of your work.");

        yield return Control("anchorupdates", "Review links after renaming a heading or moving a note",
            "A link to a heading can break when the heading text changes.",
            "In a workspace, look for Review anchor updates after renaming a linked heading. A file rename or move may also offer link updates.",
            "Review the proposed changes in each affected note. Untick any change you do not want.",
            "Choose Apply reviewed link updates or Apply reviewed changes as shown. Keep links unchanged or Keep notes unchanged skips the proposed edits.",
            "Open the affected notes and test the updated links. Save any pending changes.",
            "If the list is stale, check the current files and use the Links inspector to repair remaining links individually.");

        yield return Control("palettegroups", "Filter commands and recover a workspace search",
            "The command list and workspace text search offer different actions.",
            "Open the Command Palette and choose Suggested, Favorites or Recent commands to narrow the list. Choose All commands to see the full list.",
            "Type a few words. Move through the results with the Up and Down arrows. Check the highlighted command before pressing Enter. Escape dismisses the picker.",
            "For a workspace search problem, verify the workspace first. Choose Rebuild this workspace's search index when offered, wait for indexing and search again.",
            "The command runs or the workspace search uses a refreshed index.",
            "A search index can be rebuilt from the files. If results are missing, check that the correct workspace is open and the files are in scope.");

        yield return Control("privatework", "Keep unfinished private Explore work before closing",
            "Unfinished private Explore tasks can exist only in memory.",
            "If Close private Explore tasks appears, choose Keep Tern open to return to your work.",
            "Preserve anything you need in an appropriate private location. Choose Close and discard only if you accept losing the unfinished tasks.",
            "Separately, when clearing discarded drafts, check the scope before confirming Clear drafts. Cancel keeps those drafts.",
            "Keeping Tern open gives you time to finish. Discarding unfinished tasks does not delete your original notes.",
            "Do not count on recovery after discarding a private task. Keep the application open until you verify your saved work.");
    }
}
