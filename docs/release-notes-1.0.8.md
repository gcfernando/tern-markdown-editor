# Tern 1.0.8

**Unreleased**

## Windows setup and uninstall

- The redesigned MSI wizard shows your progress through setup. Choose the installation folder and shortcuts on one page, then review your choices before installing. Your default Markdown app stays the same.
- Reopen the same MSI to **Repair** or **Uninstall** Tern. Repair restores application files and keeps your settings and AI connections.
- Uninstall defaults to **No, keep my data** so you can reuse your settings and connections if you reinstall Tern.
- **Save your drafts and close Tern before deleting data.** Choose **Yes, delete all local Tern data**, then **Uninstall and delete data** to permanently remove settings, local metadata, history, indexes, caches, recovery copies, AI connections and Tern’s saved credentials from Windows Credential Manager for your Windows account.
- Saved documents, workspace files and online provider accounts stay intact. If setup cannot verify cleanup, it lists the affected items and offers **Retry cleanup**.

The unsigned test build was checked through the Review page. Installation, repair and removal were tested with a separate sample package. Cleanup tests used temporary files. Deletion of live AI credentials remains unverified.

## Help Center

- Choose **Help → Learn Tern…** to search offline by task or control name, browse common questions or start a learning course.
- Read all steps together or choose **One step at a time**. Course progress is stored locally. Where available, **Show me where** reveals the command in the main menu without running it.
- **Controls and tools** includes 93 guides. Search for a button or shortcut such as **Inspect image**, **Review anchor updates**, **Retry saving** or **Shift+Insert**. The guides also cover tab gestures, workspace searches, report review, connection setup and print options.
- All 412 installed topics explain what you need before you start, which steps to follow, what to expect and how to troubleshoot problems. Updated guides explain why checklists are unavailable in Basic Markdown and where to find Git revisions.
- Offline search and **Ask & learn** now distinguish **Retry save** for a document from **Retry saving** for a kept Explore task. Searching for **Clear discarded drafts** explains that clearing also removes drafts hidden by the current filter.
- In-dialog tips now explain how to count the header row when inserting a table, save a shortcut changed through Settings and choose between inserting or copying an MCP answer.
- Recovery and Explore guides explain which copy each action keeps, when an action permanently discards work and how to cancel. The merge guide explains when **Rebuild result** replaces manual edits.
- Guides and **Ask & learn** can explain why a command is unavailable in the current document. These checks stay on your computer. Choose **Use offline guides only** for local answers.
- Open **Activity help** from Session activity. In an article, expand **I still need help** to copy a feedback template for the version and topic. Copying sends nothing.

The [Help coverage report](BEGINNER_REVIEW_VALIDATION.md) records checks for 402 search phrases and control labels across both local Help paths, plus steps and tips for 27 dialog categories.

## Keyboard shortcuts

- **Help → Keyboard Shortcuts** opens a shorter list of popular commands. Search by name, phrase or shortcut, or browse **All commands**, **Customized** and **Unassigned**.
- Choose **Find by keys** and press a combination to identify its command without running it.
- Choose **Change** or **Add shortcut**, press the keys and select **Save**. Tern flags reserved keys and conflicts before you save. **Undo** reverses the most recent change. If you opened shortcuts from Settings, choose **Apply** in Settings to finish.

## Clickable tasks in Source

- With GitHub or Extended Markdown, choose **Format → Checklist** to create a task. In Source or the editor pane of Split view, click `[ ]` to complete it or `[x]` to reopen it.
- Task markers are clickable on the line you’re editing, with Hybrid Source display on or off. Clicking similar text in a task description or code block leaves it unchanged.
- **Ctrl+Enter** still toggles the task at the cursor. Use **Ctrl+Z** to undo a change or **Ctrl+S** to save it.

## Menu fixes

- **View → Library** (**Ctrl+Shift+B**) now exits Focus mode and keeps the sidebar open. Choosing a Library view such as **Recent** or **Tasks** also reveals the sidebar if it was hidden.
- Opening a folder or workspace, creating a workspace or choosing **Make Folder a Workspace…** now brings the file tree into view.
- In Reading view, **Select All**, **Cut**, **Copy** and the **Paste** commands now switch to Source so you can see the text they act on. **Fold or Unfold Section** also switches to Source to show the result.
- **Back to Previous Note** (**Alt+Left**) and **Forward to Next Note** (**Alt+Right**) now tell you when there is no note in that direction. If a file is missing, Tern keeps the message identifying it.

## Search and commands

- **Ctrl+K** searches files, headings and commands together. Choose a category to narrow the results or switch directly to **Open tabs** or **Recent**. The search box accepts `#` for headings, `>` for commands and `@` for open tabs.
- **Ctrl+Shift+P** opens up to eight suggested commands for the current document. Start typing a phrase such as “make PDF” or choose **All commands** to browse the full list. Star frequently used commands or revisit **Recent commands**.
- In narrow windows or at larger text sizes, a dropdown replaces the search category buttons to leave more room for results.

## Markdown styles and feature comparison

- Select the Markdown style in the status bar to compare **Basic (CommonMark)**, **GitHub (GFM)** and **Extended**. Tern recommends a style based on the current document, including unsaved edits.
- **Compare all** shows how many times each of 15 features appears and which styles support it. Selecting a feature keeps your chosen style and jumps to the first match in the preview. Switch styles to see how the same content renders. If analysis is paused for a large note, run full analysis first.
- **Apply style** changes only the current document’s rendering and available commands. Your source text and default style stay unchanged.
- Applying **Basic** disables the Table submenu, **Paste as Table**, **Checklist**, **Toggle Task at Cursor** and **Strikethrough**. The same restrictions apply to toolbar buttons, context menus, the command palette and keyboard shortcuts. Disabled commands explain how to switch to **GitHub** or **Extended**.
- You can still type and paste text in Basic. Table separators remain visible as text, and task markers such as `[ ]` appear in ordinary lists.

## File encoding

- The encoding chooser shows common formats first, along with the current and recently used encodings. Choose **More encodings** to filter by language or region, or search by name or code page.
- Before saving, check whether the selected encoding can represent your text. If characters are unsupported, review examples and choose **Use UTF-8**. When reopening a file, compare a sample of the current and selected encodings before confirming.

## Session activity

- Choose **All**, **Information**, **Warning** or **Errors** to filter activity cards. Each view shows the newest updates first. **Information** includes progress, successful operations and cancellations.
- Scroll through matching cards without changing pages. The scrollbar stays visible when at least 10 cards match. Shorter lists scroll when needed, with space beside the cards so the scrollbar no longer covers **Details** or **Dismiss**.
- Document warnings and recovery actions have moved from the strip below the tabs to **Session activity**. Choose **Load document** to retry a restored tab or **Details / save copy…** to review a document problem and save a copy.
- When a file changes on disk, the affected document’s card offers **Compare…**, **Reload** or **Keep mine** when available. Actions apply to the original document even if you have switched tabs.
- **Dismiss All** clears finished history. Actions for unresolved problems remain available until you resolve the issue or close the affected tab.

## Activity logging fixes

- If an open file is deleted, moved or renamed outside Tern, **Warning** records the missing filename, including for background tabs. The entry remains in session history after you close the tab or save the file again. Repeated checks of the same missing file do not add more warnings.
- Failed file opens now appear under **Errors**. Skipped or canceled opens no longer appear as successful.
- Session history records inaccessible files, restored tabs that could not load, document analysis failures, file copy errors and image access warnings.
- Export now records canceled destination selection, missing output paths and incorrect file extensions.

## Window layout

- Tern remembers the position and size of the main window, dialogs, image inspector and diagram inspector independently across restarts. Windows without saved settings open with their defaults. Tern adjusts saved layouts to keep windows visible when monitors or resolutions change.
- Window layout is preserved even when document session restoration is off. Choose **Reset Tern → Remembered window sizes** to clear saved positions and sizes while keeping documents and other preferences.

## Menu icons

- Menu commands, context menus and toolbar flyouts now show icons alongside their labels. The icons follow the current theme and UI scale.
