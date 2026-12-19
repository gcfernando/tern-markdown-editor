# Beginner guide

Tern works with ordinary text files containing Markdown. Local notes need no account or internet connection; remote pictures, URL imports and optional connections have separate [network behavior](privacy.md).

Press `F1` to open the Help Center. Search for a task or the name of a button. Choose **Learning courses** to open Tern University. Read the full instructions or choose **One step at a time**. Reading a lesson leaves your notes unchanged. Choose **Try in a new note** to put an example in a separate draft.

![The Write your first note lesson with numbered steps, Copy example and Try in a new note](images/help-center-lessons.png)

## 1. Write your first note

With no tabs open, **Your writing space** offers **New Document** for a blank note or **Try a sample document** for a practice note. If a tab is already open, press **Ctrl+N** for a new note or **Ctrl+Shift+P** and choose **Tern Quick Start…** for the introduction.

![Your writing space with options for a new document, files, folders and templates](images/welcome.png)

In the blank note, type the following Markdown. If you opened the sample, press `Ctrl+N` first.

```markdown
# My first note

Today I learned something new.
```

The `#` makes a heading. `Ctrl+2` shows source beside reading preview. Other tabs remain open.

## 2. Open an existing file

Press `Ctrl+O` and choose Markdown. Tern does not convert it into a private file format. Keep a backup when experimenting with important notes. Existing files can still have unsaved edits in their tabs. To revisit a file, choose **File → Open Recent → More…**, filter by name or path, and select one or more available files. Clicking a row selects it. Choose **Open** to open the selection. If a file is unavailable, hover over its status icon or focus it with the keyboard to see why. If you closed a draft with **Don't save**, check **Recently Discarded Drafts…** in the same menu for a seven-day safety copy.

## 3. Open a Markdown link

Choose Open from URL from File or **+ Add**. Use a public Markdown-file URL; a GitHub file link can be converted to raw content, while a repository folder or ordinary HTML page is not a note. **Open working copy** uses a complete local cache when available; **Fetch latest** requests a new copy; **Save portable copy…** asks for a destination. The result is editable and does not update its website. Check missing-asset notices before relying on offline access.

![Open Markdown URL with options for a working copy, a fresh download or a portable copy](images/open-markdown-url.png)

## 4. Read without writing marks

Use `Ctrl+1` for Source, `Ctrl+2` for Split or `Ctrl+3` for Reading. Native preview supports bounded Markdown, math and diagrams without executing a web page's scripts.

## 5. Format text

Select words and use `Ctrl+B` for bold or `Ctrl+I` for italic. Format also inserts headings, links, lists, task lists and code. `Ctrl+Shift+K` inserts a link.

To make a checklist, choose **Source** or **Split**. If the status bar shows Basic, click it, choose **GitHub** or **Extended**, and choose **Apply style**. Write one task per line, select the lines and choose **Format → Checklist**. Click `[ ]` in the writing pane to finish a task or `[x]` to reopen it. The default keyboard shortcut is `Ctrl+Enter` on a task line. Save the document to keep the change.

```markdown
## Things to remember

- One small step
- [ ] A task I can finish
```

Place the cursor on a paragraph and choose **Format → Paragraph style → Heading 2** to make it a section heading. Choose **Normal text** to turn it back into a paragraph. Select several lines to change them together. The Format menu shows a check beside the style that applies across the selection.

Use **Inline code** for a name inside a sentence. For a whole example select the lines and choose **Code block** on the toolbar. Choose a language in the picker and select Insert code block. The caret moves inside the fence. For the HTML page containing a PHP script, type `php`. The HTML tags, PHP keywords and quoted text have different colours. **F1 → Learn Tern** has the accepted labels in the Code block guide.

To tidy an existing example, click inside its code and choose **Format → Format Code Block**. Try the HTML page containing the PHP greeting first. Tern indents that example in place. If **Write with AI** opens for another language, choose a connection and review the proposed whitespace changes before applying them. **Edit → Undo** restores the previous layout.

The paragraph-style menu and toolbar offer **Heading 1** through **Heading 6**. Select **Normal text** to remove a heading from the selected paragraphs.

## 6. Find words

`Ctrl+F` searches the active note; `Ctrl+H` replaces. Review options before replacing many matches. `Ctrl+Shift+F` searches the indexed workspace, a different scope. Find matches are highlighted in Source, Split and Reading.

## 7. Save your work

Press `Ctrl+S` and choose a `.md` filename. Empty drafts can be saved. An explicit filename takes priority over a heading-derived suggestion. Recognize the tab's unsaved indication. On close, Save writes changes, Discard abandons them and Cancel keeps the note open. Undo is useful editing history, not a backup.

## 8. Add a picture

Save a new note first; insertion can open Save and continue afterwards. Use Insert Local Image, paste a copied image file or drop an image into Source. The image form shows a thumbnail, alt text and destination. Copy into note assets suggests a portable copy; uncheck it to link a known original. Cancel keeps your note. Clipboard pixels without a source file need a copy destination. Read the [attachment rules](user-guide.md#pictures-and-local-resources) before moving notes.

## 9. Export a PDF or other format

Choose a File export command, select format and destination and review readiness messages. Format changes require a compatible destination. Inspect the result: content can be truncated, glyphs may need another font and layouts differ. Save editable Markdown separately.

## 10. Print

`Ctrl+P` opens the formatted print preview. Choose **All**, **Current page** or **Pages**, then **Print…** to select a Windows printer and copies. Choose **Open selected PDF…** if you prefer to print from a PDF reader.

## 11. Recover interrupted work

Inspect recovery provenance and compare it with the current file; differing lines are highlighted. Restore into an independent unsaved copy before deciding what to retain (Enter does this). Discarding a checkpoint needs a second confirmation. Unreadable recovery files are offered for inspection or deletion once, then set aside in `recovery\damaged`. Recovery and saved-text history are useful but do not replace backups. Do not discard your only good copy.

## 12. Try a practice note

Copy the [practice note](practice/practice-note.md) into a new note and save your own copy. Change a sentence, check a task, try Undo, switch to Reading and save again. Its example link opens `example.com` only if deliberately followed; the sample contains no remote images.

## 13. Organize a folder or workspace

Open Folder browses an existing directory without metadata. Create Workspace makes a named folder containing `.tern-workspace.json`; Open Workspace restores that context. Use disposable folders while learning real rename, move and delete actions. Closing a folder/workspace does not delete files and asks about unsaved changes. See [workspace details](user-guide.md#folders-workspaces-and-search).

## 14. Decide whether to use AI

AI is optional. Local writing, preview and export do not require an AI account. Providers have their own account, cost and retention terms. Decide whether you may transmit the note; use synthetic text first.

## 15. Connect and review a request

Open **Edit → Settings → AI connections → Manage AI connections**. Choose **Add a new connection**, select **Next**, and choose a service. For an API connection, follow **Connect**, **Choose models**, **Large input** and **Review and save**. Enter the required credential, discover the available models, and review the Fast and Smart choices. **Validate connection** sends synthetic test messages and may incur provider usage. Choose **Save connection** after the check passes. Windows Credential Manager stores the credential.

Select a paragraph in Source and press **F9**. In **Write with AI**, choose **Improve selected text** or enter your own instruction. Check the connection and **Selected text** scope, then choose **Generate for review**. Use **Apply changes** to accept the reviewed edits. Undo restores the previous draft.

The service list also includes GitHub Copilot and MCP server. Copilot needs the native CLI, Copilot access and a fine-grained token with Copilot Requests permission. Use **Edit → Connect with MCP** to review and run an MCP tool call. See [AI connection setup](ai-configuration.md) and [privacy and connections](privacy.md#optional-ai-connections).

Press **F1** and open the **Ask & learn** tab for questions about Tern itself. Select **Use offline guides only**, then choose **Find guide steps** to use the installed guides. A service receives your current question and candidate guide descriptions when you choose **Send question**. Tern leaves your open notes, selections and file paths out of the request.

## 16. Add a table column

If you need a table to practise on, choose **GitHub** or **Extended** in the status bar. Choose **Format → Table → Insert Table…**. Enter **3** rows and **3** columns, then choose **Insert table**. The first row contains the headings, leaving two rows for data.

![Insert table preview showing three columns, a header and two rows of data](images/insert-table.png)

In Source or Split, place the caret in the table cell next to the new column. Choose **Format → Table → Insert Column Right** or **Insert Column Left**. Fill in the new heading and cells, then check the table in Reading. Use Undo to reverse the insertion.

## 17. Start from a template

Choose **File → New from Template…**, select a template, and choose **Use template**. Replace the sample fields in the new draft, then save it with a name and destination. The template and your other tabs stay available. See [templates and daily notes](user-guide.md#templates-and-daily-notes).

![Meeting Notes selected with the topic, date, attendees and agenda ready to customize](images/starter-templates.png)

## 18. Search across your notes

Open a named workspace and choose **Edit → Find in Workspace…**. Type one or two distinctive words. Use quotes for an exact phrase, or try a filter such as `title:launch` or `tag:project`. Select a matching result to open the note at that location. If results are incomplete, check the indexing status, workspace scope and exclusion rules.


## 19. Choose a Markdown style

Click the style at the bottom of your note and choose **Compare all**. Select **Differences** to see how styles handle the same text. Choose **Show example** to practise without changing your writing. **Use recommendation** selects a style for review. Choose **Apply GitHub** for tables and tasks or **Apply Extended** if you also need maths. **Cancel** keeps your current style.

## 20. Write three quarters as a fraction

1. Open a new note and apply **Extended** using the style at the bottom of the window.
2. Type `$$` to open Math Studio. Choose **Build visually** and **Fraction**.
3. Type `3`, press **Tab** and type `4`. Check that 3 appears above 4 in the preview.
4. Choose **On its own line**, select **Left**, **Center** or **Right**, then choose **Insert equation**.
5. To change it, put the cursor inside the equation in Source and choose **Format → Math Equation…**. Edit the number and choose **Update equation**.

For a formula of your own, choose **Type or paste** and try `sqrt(9)`. The preview shows the square root sign. Tern formats the maths without solving it. See [Math Studio examples and troubleshooting](user-guide.md#write-an-equation-with-math-studio) for more.

### Version 1.0.4 workflows

- **Find:** use Edit → Find to highlight matches in Source, Split or Reading. Move with Next/Previous or select a result to reveal it. Review replacements before applying them.
- **Export:** choose File → Export As… (Ctrl+Shift+E), select HTML, PDF or plain text, choose a destination and export. Open file and Show in folder appear beside the completion status only for the current complete successful export; editing settings or changing format hides them. HTML embeds permitted images; PDF preserves document structure on printable pages. Plain text keeps readable text, lists, code indentation and table layout; it cannot contain fonts, colours or images.
- **Print:** choose File → Print Preview… (Ctrl+P). Navigate the actual PDF pages, choose All, Current page or Pages, then Open selected PDF. Ctrl+P in the PDF reader chooses the printer and copies.
- **Ask & learn:** ask naturally, for example “I need to add a new AI connection, how can I do that?”. Tern ranks relevant installed guide topics instead of requiring every question word to match. Without a connection, or when a provider fails, an explicitly labelled offline answer appears automatically. No notes or selections are attached. Account access, expired tokens and provider permissions still require the account owner; Tern never changes them automatically.
- **Consistent controls:** dialogs share Paper/Midnight colours, inherited text scaling, wrapping fields, keyboard focus and visible primary actions. Compact screens scroll the form while preserving its action area.

### Help, export and guidance improvements

- **Ask & learn:** AI connection and question actions sit above the larger question box. Answers render Markdown headings, emphasis, lists, code and tables in one reading area, showing only the current answer. Copy answer and New question become available when an answer is visible. What is shared? explains the submitted data. Without a writing connection, Tern answers from installed guides; provider failures also recover to an explicitly labelled offline answer.
- **Export state:** Export opens the file picker automatically when no output is selected. Changing Choose a format retains the folder and filename stem, changes the extension, resets format options and clears completion status and notes. Open file and Show in folder appear only for the current complete successful result. Editing the destination or options, starting another export, or an export failure hides them. Actions share an aligned footer; Export notes start collapsed and only appear when needed.
- **Readable TXT:** paragraphs wrap to a preferred 80-character width. Compact tables stay aligned; wide tables become labelled records. Numbered link references keep long URLs out of prose and retain relative and section destinations. Code indentation, nested lists and Unicode remain intact. Text files cannot display fonts, colours or actual images.
- **PDF badges:** supported inert SVG images use the same bounded native renderer as preview and are embedded as PNG images. Unsupported SVG features still produce an export note instead of silently dropping content. HTML retains permitted SVG images.
- **Next step guidance:** the main window and shared dialog shell show a contextual tip and installed Learn more help. Export tips change for destination selection, progress, success and failure. Ask & learn has its own question and answer guidance.

### Latest screen usability improvements

Ask & learn gives the answer more space once it is ready; the question editor stays available in a compact form for follow-ups. Click a picker result once to choose it, or use Up/Down and Enter. The welcome panel is larger and centered.

In Write with AI, highlight text before opening the panel to use the selection actions. Review the sharing scope and connection, write your instruction, then choose Generate for review. The raw request/JSON section has been removed.

In Review AI suggestion, compare the complete BEFORE and AFTER text. Use Back to improve the instruction, Copy result to copy the full suggestion, Apply changes to accept the proposal, or Close to keep your note unchanged. Insert result preserves the original text and adds the generated content. Applied edits remain unsaved and can be undone. Narrow screens stack the comparison vertically. Disclosure sections use the same themed appearance and keyboard focus cues throughout the app.

See [Windows setup, repair and data removal](user-guide.md#install-repair-or-uninstall-on-windows) for current installer choices. The [illustrated 1.0.5 workflows](workflows-1.0.5.md) show earlier screens.
