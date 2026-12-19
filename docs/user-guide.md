# Tern user guide

Tern edits ordinary Markdown files on Windows with a native preview. Start with the [beginner lessons](BEGINNER_GUIDE.md) for a first note. The [README](../README.md) covers downloads; [privacy](privacy.md) explains network behavior.

## Find help in Tern

1. Choose **Help → Learn Tern…** or press **F1** with the default shortcuts. An existing Help window keeps its current topic. Choose **Home** in the guides to start again.
2. Type a task such as “How do I tick a box?” or the exact label of a control such as **Group by file**. Choose a suggestion or select **Search** for local results. **Controls and tools** lists smaller actions and **All features** includes individual settings.
3. Check any message about the current document, then follow the numbered instructions. **Show me where** opens the corresponding main menu when available. Press Escape to dismiss the menu. **Copy example** puts sample text on the clipboard. **Try in a new note** creates an unsaved draft.
4. Choose **Learning courses** for guided practice. Use **One step at a time**, **Next** and **Back** to follow a lesson. Choose **Show all steps** to read it together. Tern remembers the step locally. Choose **Mark completed** when finished or **Mark incomplete** to revisit the lesson.
5. If you get stuck, expand **If something doesn't work**. Under **I still need help**, choose what went wrong to see a suggested next step. To report an issue, copy the feedback template and add the step, expected result and what happened. Check for private details before sharing it yourself.

**Ask & learn** uses the installed guides. Check **Use offline guides only** and choose **Find guide steps** to keep a question local. For an AI connection, read **What is shared?** and check the destination before choosing **Send question**. Under **Related installed guides**, choose a follow-up such as **First step** or **Troubleshoot**, review the question and submit it. Choose **New question** to clear the previous topic.

Choose **Write an equation with Math Studio** under **Popular questions**, or search for **$$**, **New matrix**, **Compare all** or **Retry cleanup**. You can also ask “How do I type my own formula?” or “Why is Math Equation disabled?” in **Ask & learn** with offline guides selected.

## Install, repair or uninstall on Windows

Open the Tern MSI, choose the installation folder and shortcuts, then check the review page before installing. Your default Markdown app stays unchanged. If application files are missing, close Tern and reopen the same MSI. Choose **Repair** to restore those files while keeping your settings and AI connections.

To remove Tern, save any drafts you want to keep as files, close Tern and choose **Uninstall** in the same MSI.

- **No, keep my data** is selected by default. Choose this if you plan to reinstall and want to reuse your preferences and connections.
- **Yes, delete all local Tern data** makes cleanup permanent once you confirm **Uninstall and delete data**. This removes settings, local metadata, history, indexes, caches, recovery copies, AI connections and Tern’s saved credentials in Windows Credential Manager for your Windows account.

Saved documents, workspace files and online provider accounts remain. If the wizard lists items it could not remove or verify, close any remaining Tern windows and choose **Retry cleanup**. Check the result before assuming cleanup is complete.

## Interface and modes

When no tabs are open, **Your writing space** offers a new document, files, folders, templates and up to five recent local documents. Hover over a recent name to check its full path. Choose **New Document** or press **Ctrl+N** to begin a blank note. Closing the last tab returns you to this screen without closing your workspace.

An empty note still has a tab, so clearing its text keeps the editor visible. To revisit the introduction with tabs open, press **Ctrl+Shift+P** and choose **Tern Quick Start…**.

If you are stuck, look up the message or symptom in [Troubleshooting Tern](troubleshooting.md) or choose **Troubleshooting** on the Help Center home page.

The Library holds files, folders and workspaces. Tabs select the active note. The canvas shows Source (`Ctrl+1`), Split (`Ctrl+2`) or Reading (`Ctrl+3`). The optional inspector presents outline, backlinks, broken links and statistics. Use **Ctrl+Shift+P** and search for **Reference Pane** to compare another document alongside the active note.

Reading fills its pane by default. To use a centered text column, open **Reading and views** in Settings, turn off **Use full preview width**, set **Reading width**, and choose **Apply**.

When the window is too narrow for all requested panes, Tern temporarily hides lower-priority panes to keep the document usable. Use their restore buttons or View commands to choose a pane; enlarging the window can show more at once. Temporary resizing does not replace your saved panel widths or Split proportions.

Selecting an existing file or tab does not reorder the Library's **Other files** list. New references are appended; removing a reference removes its row, and explicit pins stay first. **Recent** remains most-recently-opened first. Library positions are retained while the window is open, including when switching away from All Files and back.

An empty named workspace offers **New note here**, **Import existing files** and **Learn workspaces**. Import copies selected files without changing the originals or replacing existing names; partial failures are listed in Activity. Creating a note puts focus in Source after the file opens.

Middle-click a tab to close it through the normal unsaved-changes confirmation. Right-click a tab or Library file for file actions and relative tab commands. **Reopen Closed Tab** is in **Go**.

![Library on the left and a blank draft in Split view with Source and Reading side by side](images/split-view-dark.png)

Use File, Edit, Format, View, Go and Help to discover actions. **+ Add** opens a form with a destination and name for physical files or folders. **New document** creates an unsaved draft. Quick Open (`Ctrl+K`) finds a note; Command Palette (`Ctrl+Shift+P`) finds an action. View → Reset Layout restores panes without changing notes, fonts or shortcuts.

Use **Tab** and **Shift+Tab** to move through controls in either direction. Open dialogs and overlays keep keyboard focus within their own controls. Press **Escape** to close an overlay (Activity, save details, Quick Start); while one is open the window behind it, its menus and keyboard shortcuts are inactive. The **?** help buttons are always available. Use **F6** or **Shift+F6** to move between visible areas in the main window, including the Library, document tabs, Source, Reading, and the selected Inspector tab. To resize a pane, tab to its divider and press the arrow keys. In Markdown Source, Tab can indent text.

Following a local Markdown link in Reading normally uses the current tab. If your note has unsaved changes, the linked note opens in a separate tab and your edits stay open. Shift-click a link, or focus it and press Shift+Enter, to open the linked note in a separate tab. To make that the default, open **Reading and views** in Settings and set **Open linked notes in** to **New tab**. Tern reuses an open destination tab. External links follow the permissions under **Privacy and network**.

## Open and edit local files

Use `Ctrl+O`, `Ctrl+Shift+O` or **+ Add**. The editor preserves detected encoding, BOM and LF/CRLF/CR line endings. New notes initially use UTF-8 without a BOM and CRLF; **Settings → Files and saving** can change defaults for future files. Opening a file is not a request to normalize its text. Source editing includes syntax highlighting, undo/redo, formatting and find/replace. Broken-link repair is an undoable source edit.

For a code example, choose **Format → Insert Code Block** or type three backticks on a new line. Choose a language and press Enter. Tern places the cursor inside the fenced block. You can also select text first and use the menu so the selection becomes the block contents. Names are case-insensitive and may include punctuation and spaces, as in `C++/CLI`, `Visual Basic .NET` or `GraphQL SDL`. Use `mdx` for Markdown JSX, `mdx-query` for a multidimensional query and `corba-idl` for a CORBA interface. Find the full list under **Learn Tern → Code block**. Source, Reading and HTML/PDF export share offline lexical colours. A `php` fence can contain HTML with embedded PHP. Tabs, indentation and line breaks are preserved. For binary formats such as BSON or MessagePack paste the textual representation. For a graphical language such as LabVIEW paste a textual fragment such as a Formula Node. Inline code uses backticks around a short literal within a sentence.

Select words before choosing **Bold**, **Italic** or **Strikethrough**. Select a word inside a styled phrase and choose the same style to remove it from that word. With the cursor on a paragraph, choose **Format → Paragraph style** to change its heading level. Select several lines to apply a paragraph or list style to all of them. Switching from bullets to numbers replaces the markers, and applying the active list style again removes them. Mixed checklists keep completed items when you extend the checklist. Use **Edit → Undo** to reverse the edit.

Supported profiles cover HTML/XHTML, XML, SVG, Python, SQL, Bash/shell, PowerShell, Dockerfile, C#, JavaScript, TypeScript, Java, C, C++, PHP, Go, Rust, Kotlin, Swift, CSS, JSON/JSONC, YAML, TOML, INI and Kusto/KQL. Common aliases include `cs`, `c#`, `js`, `ts`, `py`, `python3`, `sh`, `zsh`, `ps1`, `pwsh`, `c++`, `golang`, `rs`, `kt`, `kts`, `yml`, `tsql`, `postgresql` and `mysql`. Profiles use their own keyword case and comment/literal rules; they do not provide semantic type analysis or every language extension.

Source tabs retain your configured **Writing and editing → Tab size**. When a note has a very long line, Source and Reference temporarily use horizontal scrolling to stay responsive and show a notice. Choose **Wrap anyway** to wrap that note in the current pane, or **Use scrolling** to return; your saved word-wrap setting is unchanged. Normal wrapping returns when the long line is shortened. Reading code panels and HTML/PDF code use four-column tab stops for presentation. **Copy code** retains the full original code and raw tabs; selecting displayed Reading text can copy its expanded spaces. Find still maps displayed code back to the original note, including repeated words after tabs. Long code lines scroll horizontally in Reading; PDF wraps them to its page. Extremely large examples may use plain tails or a limited display while **Copy code** keeps the complete original code.

Very large lists, tables, nested sections and paragraphs in Reading are shown in labelled parts. Use **Previous** or **Next** above or below the current part; Find and source navigation open the part containing a result. Find can show adjacent paragraph parts together when a match crosses their boundary. If the complete match cannot fit in a bounded Reading view, it is labelled **Source-only match** and can be opened in Source. **Copy all source** copies the entire Markdown block, including its original line endings, from the current draft. **Edit source** opens Source at the block. Selection in Reading is limited to the displayed parts. Exceptionally wide tables, very large cells or items, large HTML blocks, exceptionally large text characters, or paragraphs whose source positions cannot be safely mapped may show a source-only notice instead. HTML, PDF and plain-text exports use the full document subject to their own stated export limits, not the current Reading part.

Per-document positions and compatible session records can restore context. If a restored file or drive is unavailable, its tab stays visible and read-only rather than becoming an empty note. When the file returns, select **Load document** to retry. Closing and reopening a named workspace retains its unavailable tabs and their positions. Restoring a session does not automatically download online-only files; **Load document** explicitly requests them. A file removed by another program cannot be recovered by session restoration alone. The individual-file admission ceiling is 64 MiB; a file below it can still be expensive to parse or render. Preview has a separate smaller budget under [known limits](#known-limits).

Opening another file from Explorer adds it to the running Tern window for the same Windows user and application data directory. It does not restore the old session again. Open tabs, workspace/folder sections and selection are saved after a 500 ms pause in those changes, not only at exit. Very recent changes can still precede that save; unsaved document text uses separate recovery checkpoints.

On restore, documents whose saved disk content changed since the previous session are listed together in Activity with **Review**. Touching a file without changing its bytes does not count. Older session records without a stored baseline cannot establish that comparison. Recovery review remains separate from this summary.

The code block language picker starts at **Plain text**. Type a language or choose one from **Browse**. It displays familiar labels such as **C#** and inserts the corresponding Markdown label, such as `csharp`. In **Settings → Writing and editing**, turn off **Ask for a language when typing a code fence** if you prefer to type the Markdown label yourself.

**Format → Format Code Block** acts on the complete, language-labelled fence at the cursor. Use a complete opening and closing fence. For JSON documents, simple HTML/PHP pages and multiline brace-delimited statements in languages such as C#, JavaScript and Dart, the command uses the editor’s tab or space settings and keeps the surrounding Markdown. For other recognised languages, it opens **Write with AI** scoped to the block body. Choose Generate to send it to the selected connection. Compare the suggestion before applying it, particularly for whitespace inside literals and indentation-sensitive languages. The review rejects changes to non-whitespace characters and to recognised string and comment contents. Undo restores the previous layout.

**Format → Paragraph style** and the toolbar offer all six Markdown heading levels. Selecting several paragraphs applies the same level to each.

## Tables, lists, paste and spelling

If a table or checklist command is disabled, select the Markdown style in the status bar. Choose **Compare all** to see which styles support each feature in your current draft. Select **GitHub** or **Extended** and choose **Apply style**. Switching styles leaves the source text intact.

![Markdown style chooser with Basic, GitHub and Extended options and a feature comparison for the active note](images/markdown-style-comparison.png)

With the cursor in a Markdown table, use **Format → Table → Format Table** or press **Alt+Shift+F** to line up the Markdown pipes and spacing. The same Table menu has commands to insert or delete rows and columns, move columns, align and sort. The contextual toolbar and the Source context menu offer these commands too. **Tab / Shift+Tab** moves between cells; Tab after the final cell adds a row. Each modifying action is one Undo step.

Pasting consistent CSV or TSV with at least two rows offers **Paste as table**, **Paste plain text** or **Cancel**. Quoted cells may include commas, tabs and line breaks. **Paste as Table** is also available as a command. In list items, **Tab / Shift+Tab** indents/outdents without removing markers; **Format → Indent / Outdent** works on selected lines.

Normal **Paste** (`Ctrl+V`) converts HTML headings, lists, links, emphasis, code and simple tables to Markdown. Scripts and active content are removed; images keep their alternative text without authorizing a remote fetch. Merged/nested tables and oversized HTML are refused with guidance rather than silently shortened. **Paste Plain Text** (`Ctrl+Shift+V`) bypasses HTML and spreadsheet conversion. **Format → Paste Image as Attachment** has no default shortcut; you can assign one in Keyboard Shortcuts.

**Settings → Writing and editing → Windows spell checking** uses the installed Windows dictionary for the current language, entirely locally. Misspelled prose has a wavy underline; right-click at the word and choose **Spelling** for undoable suggestions. Code spans/blocks, link destinations and front matter are excluded. Checking is debounced while typing and limited to a 64,000-character window around the visible area (up to 512 issues per window); scrolling checks the next area. If the language dictionary is missing, Tern reports it; install spelling support in Windows Settings or disable the preference. Windows dictionary files are never modified by corrections.

Scrollbar grips share a rounded appearance in Source, Reading, lists and scrolling forms, with colours that follow the theme and visible hover and pressed states. Whole-notch mouse-wheel input in pixel-scrolling views moves smoothly over a short 100 ms interval. Fractional wheel input and native touchpad gestures keep their usual platform handling, and lists that scroll by item retain their native units and virtualization. Use Shift-wheel for horizontal scrolling over wide content. Reduce Motion or disabled system animations makes optional wheel motion immediate. Scrollbar dragging, keyboard movement, Find and navigation take control immediately; in synchronized Split view, the latest wheel gesture controls the paired panes. These changes affect the view only, leaving note text and Undo history intact.

## Write an equation with Math Studio

Open an editable note, select the Markdown style in the status bar and apply **Extended**. Place the cursor where you want the equation, or select a formula you already typed. Choose **Format → Math Equation…**. Math Studio works offline.

### Build your first fraction

1. In **Build visually**, choose **Fraction**. Type `25` in the top box and `100` in the bottom box. Press Tab to move between boxes.
2. To put a square root around the top number, select `25` and choose **Root**. Click the part you want to change in the preview. **Whole equation** returns to the complete expression.
3. Choose **Within a sentence** to follow the text or **On its own line** to choose **Left**, **Center** or **Right** under **Align**. Select **Insert equation**. Tern adds the Markdown delimiters. Use **Ctrl+Z** in the document to undo the insertion in one step.

**Shortcut** — Type `$$` in an editable Extended Markdown note to open Math Studio. Inserting replaces the two characters. Cancel leaves them in place so you can keep typing. The shortcut skips code and closing delimiters.

### Change an existing equation

Put the cursor inside the equation in Source and choose **Format → Math Equation…**. You can also double-click a standalone equation in the native preview. Change a field and choose **Update equation**. This replaces the original in one undoable edit. If the note, style or selection changes while you work, reopen the editor and check the target again.

For a nested expression, click the part in the preview and use **Edit inside**. **Back to enclosing part** moves out one level. **Add to end** lets you continue after the expression.

### Placement and saved preferences

Tern centers ordinary display equations. Left and right alignment are saved in a TeX comment such as `% tern-align: left` inside the equation. Tern uses that choice in reading preview, HTML and PDF. Other readers may ignore the comment. Use **On its own line** for multiple lines. The alignment applies to every line.

Math Studio remembers its window size and position, the last tab you selected, placement, alignment, library topic and custom matrix dimensions. Cancel leaves the document unchanged and keeps your preferences. Formula text and search terms are excluded from these settings. Existing equations open with their own placement and alignment. The `$$` shortcut starts a standalone equation.

### Type your own formula or start from an example

**Type or paste** accepts calculator notation. Try `sqrt(x^2 + 1)/(x + 2)`, `sum(i=1,n,i^2)` or `integral(0,1,x^2,x)`. For an ambiguous expression like `1/2x`, choose the preview that matches your intention. Use parentheses to show exactly what belongs above and below a fraction.

**Formula library** lets you search by name, topic or input, such as radius. Choose **Area of a circle**, select **Customize formula** and enter `12` in **Radius**. The preview shows the formula with 12 in place of r. Leave a field blank to keep its original symbol. Changing a value updates every matching occurrence in the template. Use **Back to formulas** to browse again.

Choose **Edit individual parts** if you want to change only one occurrence. To try a different template, search the 100 formulas by a topic such as percentage. The **Help** button gives a short example for the current tab.

| What you want | What to try |
| --- | --- |
| A power or square root | In **Type or paste**, try `x²`, `2**3` or `√9`. Choose an example to edit it. **Undo** restores your previous expression. |
| A sum or integral | Choose **Sum** or **Integral** in **Build visually**. Fill the limits and expression. For a more complex example, type `integral(0,1,x^2/sqrt(1+x^2),x)` in **Type or paste**. |
| A matrix | In **Build visually**, choose **New matrix…**. Enter 1–10 rows and 1–10 columns, choose **Create matrix** and use Tab to fill the cells. |
| An equation from another note | Paste one equation with its dollar signs into **Type or paste**. Check the preview before inserting. |
| A LaTeX command | Open **LaTeX** and enter `\frac{3}{4}` without dollar signs. Tern supports a subset of LaTeX. |

### If you cannot insert or update

- **Command unavailable** — Make sure the note is editable and apply **Extended** to the active tab. Selecting a style for preview alone leaves commands unchanged.
- **An input is marked** — Read its message. Fill required boxes, match brackets and choose a preview for ambiguous input. Other fields remain editable. Keep each equation within 10,000 characters.
- **A number is rejected** — The bottom of a fraction and **Total** in a percentage must be nonzero. A selection count cannot exceed the number available. Named inputs can also contain symbols or expressions.
- **The result looks unexpected** — Check grouping, signs and units. Numeric checks apply to numbers entered directly. Tern formats expressions without calculating answers or verifying mathematical claims.

If a box needs attention, read the message under it. You can continue filling the other boxes. The preview returns after you correct the entry. For a matrix larger than two by two, choose **New matrix…**, enter the number of rows and columns, and select **Create matrix**.

To revise an equation, place the cursor inside its Markdown and choose **Format → Math Equation…** again. Choose **Update equation** to replace it, or **Cancel** to keep the original. For complex expressions, choose **On its own line** for full mathematical layout. Inline math in Reading uses compact text.

## Advanced Source and Outline

With GitHub or Extended Markdown, select your task lines and choose **Format → Checklist**. Click `[ ]` in Source to complete a task or `[x]` to reopen it. You can also press **Ctrl+Enter** on the task line or click its checkbox in Reading. Use **Undo** to reverse the edit and **Save** to keep it.

**Settings → Writing and editing → Hybrid Source display** is off by default. When enabled, Source shows local image thumbnails, scales headings and dims Markdown markers outside the caret line. Task checkboxes return to clickable Markdown markers on the line you are editing. Thumbnails reuse Reading's local resource restrictions and decoder budgets and never request remote images. Blocked or invalid pictures show an explicit unavailable state.

Right-click a heading in **Outline** to fold/unfold, move the section up/down or promote/demote it. Movement includes all subsections in one Undo step; promotion/demotion refuses changes outside heading levels 1–6. The same actions are in **Format → Section**. Source's folding gutter does not modify Markdown.

Selecting text shows its word count in the status bar, including compact layouts. **Details** shows net words added since opening the document and an optional goal from positive front matter `target-words: 1000`. Saving does not reset that session baseline.

When Git is installed, Library dots show added or untracked files in green, modified files in blue, and deleted states in red when the entry is still visible. Hover for the written status; files removed from disk do not have a Library row. Colors adapt to the selected theme and Windows high contrast. Status refreshes every five seconds while Tern is active and less often when inactive; polling pauses while minimized and resumes on restore. Tree refreshes and activation also request an update. **File → History and recovery → Git History and Changes…** opens one read-only window. Its top card, **Your changes now**, compares HEAD with the current Source snapshot, including unsaved text. Added lines are green with a **+** marker, edited lines blue with a bar, and removed lines red with a **-** marker, so the meaning never depends on color alone. Added files have an empty committed side.

Right-click a document tab and choose **Git history and changes…**, or use the Git action on its Library row. The window lists **Your changes now** first, then commits with their author, date, message and change, follows committed renames, and loads older commits on request. Select a commit to see what it changed compared with the version before it, or switch to **Compare with current file** to compare it with the snapshot captured when the window opened: an open Source tab includes unsaved edits; otherwise it is the file on disk. A deletion has no file contents to compare. Untracked files and uncommitted renames may have no committed history at their current path. History is separate from Tern's local saved-text versions. Online-only files must be made available locally first; binary, unsupported-encoding, oversized and unavailable versions report an error rather than showing altered text. Git history reads are bounded and may report a timeout or size limit for very large histories.

Tern does not stage, commit, run external diffs or text-conversion filters, fetch missing Git objects, or change Git configuration; untrusted-repository protections still apply.

## Templates and daily notes

**File → New from Template…** (`Ctrl+Shift+I`) is also available from **+ Add** and the Command Palette, including while another document is open. It creates a separate unsaved draft named from the template and today's date. Existing documents and template files are unchanged. `{{date}}` and `YYYY-MM-DD` become the local ISO date, `{{time}}` becomes local 24-hour `HH:mm`, and `{{title}}` becomes the dated draft title.

Add your own `.md` files to `%APPDATA%\Tern\templates`, or to `.tern\templates` inside the active workspace. With `TERN_DATA_ROOT`, the user folder is `<data root>\settings\templates`. The picker identifies each user template's source. Loading is nonrecursive, limited to 100 templates per folder and 1 MiB per template; linked, online-only, unreadable or oversized inputs are skipped with explanations in Activity.

**File → Open Today's Note** (`Ctrl+Shift+0`) creates `Journal\YYYY-MM-DD.md` in the active named workspace using Daily Journal, or opens the existing file without replacing it. Reopening an already open daily note preserves its unsaved edits. A browsed folder must first be made a workspace. `Ctrl+Shift+N` remains New File in Folder.

When a shortcut is unavailable, open **Activity** to read what the action needs.



## Discover commands and recent documents

Menus, the palette, Welcome and command help use the same command names. File keeps common new, open, save, export, print and document-closing actions directly available. **Folders and workspaces**, **Document actions**, **History and recovery**, and **Encoding and line endings** group the less frequent file operations. Edit separates undo, clipboard, selection, search, AI and Settings. Format groups heading changes and table creation/editing in their named submenus; View separates modes, layout, themes, zoom and screen-reader actions. **Library views** selects the sidebar content, while the checked **Library** command shows or hides the panel. **Learn** opens **Learn Tern…**; **View → Library** and **View → Inspector** show or hide those panels, with check marks showing their current visibility. **Edit tags…** opens the Inspector's tag editor.

F1, contextual help, Settings and Shortcuts reuse one Learn Tern window and navigate to the requested topic. **Dismiss guidance** hides the main-window tip across restarts; **Settings → Panels and guidance → Show next-step guidance** restores it. Dialog guidance is independent. Settings, Shortcuts and Learn Tern use compact layouts when available width is below the scaled 900-pixel breakpoint.

Click an Inspector tag to search the document's workspace. Workspace search shows clickable `tag:`, `title:`, `path:`, `"phrase"` and `-exclude` examples below its input. Inspector **Links → Linked from** opens a backlink's source line without replacing the Library's file tree.

### Workspace knowledge tools

In a saved workspace note, type `[[` to choose another document, an alias or a `#heading`. Filter the completion list and press Enter; Escape leaves the typed brackets alone. **Insert Link → Workspace note** offers the same targets, with optional link text. Tern checks that the chosen target still resolves before inserting one undoable edit.

**Library → Tags** lists tags and document counts; choosing one runs a `tag:` search. In workspace search, **Save search** pins the exact query under Library **Shortcuts**, only for that workspace. Its remove action forgets the query, not documents. Counts and search results can be incomplete while workspace preparation is still running.

Workspace search displays 40 results at a time in the picker and 50 at a time in the Library's Search view. Use **Next results** and **Previous results** to reach the other matches. If indexed or unsaved content changes between pages, Tern returns to the first page and says why instead of combining inconsistent results. While a new picker search is running, its previous results remain visible but cannot be opened.

**Library → Tasks** has real checkboxes. Choose **Open**, **Done**, or **All**. Choose **Filters** to enter a path substring or an exact document tag, or to change grouping by file. Toggling a closed note opens it in the background without saving. Undo in that note reverts the change; Save writes it. Changed task text, moved notes and read-only documents cannot receive an old list action.

Renaming a heading offers **Review anchor updates** when incoming anchors need repair. The review shows exact before/after text and never applies automatically. A newer heading edit invalidates the old offer. **Edit → Replace in Workspace…** separately previews literal text replacements, including unsaved open text. An empty replacement removes matches. Incomplete previews are refused. Open documents receive undoable edits and require Save; closed files use safe save with History and offer guarded Undo. Changed contents and divergent duplicate buffers remain untouched, with an explicit conflict report.

Inspector **Links → Unlinked mentions** finds title/alias text in documents that do not already link to this note. **Local graph** shows its one-hop incoming/outgoing neighbours as an accessible adjacency list; choosing a neighbour opens it. These views do not modify notes. The same tools are available under **View → Library views**, in the palette and in customizable Shortcuts.

**Go** contains Quick Open, Go to Line, Go to Heading, Next/Previous Tab and Reopen Closed Tab. **View** includes zoom controls and **Theme**. The theme menu includes Follow System, the Tern themes, and Windows and Office choices. Switch Theme always changes the currently displayed appearance, including when following Windows. **File → Encoding and line endings** contains reopen, save-encoding and line-ending choices. Edit includes Cut, Copy, Paste and Select All with customizable shortcuts; Cut removes text only after copying succeeds.

**File → Open Recent → More…** opens a separate window with every local file in the retained history. Filter by file name or path. Select one or more available files, then choose **Open**. Filtering keeps your selection, including files hidden by the filter. Tern checks the selected files again when you choose **Open**. If one has become unavailable, the window stays open and shows the updated status. Review the remaining selection and choose **Open** again. Hover over a status or focus it with the keyboard for details. Missing files show an error. Unavailable locations and online-only files show warnings. Restore access and reopen the list to check again. **More…** is disabled when file history is empty. The **Recent** view in the Library also includes workspaces and URL references. **Clear Recent History…** asks before removing unpinned references and the Reopen Closed Tab list. It keeps pinned items, physical documents and open tabs.

**Ctrl+K** opens Search Tern. Search across files, headings and commands, or choose **Files**, **Headings**, **Commands**, **Open tabs** or **Recent**. Shortcut prefixes are `#` for headings, `>` for commands and `@` for open tabs. Use the arrow keys to move through results, Enter to open one and Escape to close the panel.

**Ctrl+Shift+P** opens the Command Palette. Try “make PDF” or “save a copy”. Star a command to keep it in **Favorites**. The category list includes **Suggested**, **Recent commands** and individual command groups. Unavailable commands explain what they need. Selecting one keeps the palette open.

After you apply **Basic**, Tern disables table commands, checklists, task toggling, strikethrough and **Edit tags** for that document. You can still type or paste text. Pressing Enter after `- [x] Review` starts a regular bullet and leaves the original marker intact. Apply **GitHub** or **Extended** to enable these commands and YAML front matter. When you switch tabs, the menus follow the style applied to the active document.

Select the Markdown style in the status bar and choose **Compare all**. The Markdown Style Explorer shows Basic, GitHub and Extended side by side. **Current** marks the applied style. **Selected** marks the style under review. **Recommended** marks the simplest style that supports the features Tern found, including unsaved edits. **Use recommendation** selects it for review. If analysis is paused for a large note, run full analysis first.

Choose **In this document** to check your draft or **Differences** to see where the styles differ. **Unsupported** appears when the selected style cannot format a feature in your draft. Select a row to preview its first match. **Go to line** closes the comparison and takes you there without applying a style. **Show example** uses sample text, and **Your document** returns to the draft. Blank notes start with examples.

Choose **Apply Basic**, **Apply GitHub** or **Apply Extended** to change the current document’s style. **Back to chooser** keeps your selection for review. **Cancel** leaves the original style in place. Your source and the default for new files stay unchanged.

Menus, shortcuts, toolbar buttons and the command palette follow the active tab. **Basic** disables the Table submenu, Paste as Table, Checklist, Toggle Task at Cursor, Strikethrough and Edit tags. **GitHub** and **Extended** support those tools. Only **Extended** enables Math Equation. Editing still requires a writable note and some actions require a specific position, such as a cursor inside a table.

**Change Save Encoding** checks whether the selected encoding can preserve your characters. Search by name, language or code page, or choose **More encodings**. **Apply on next save** leaves the existing file untouched until you save. **Reopen with Encoding** compares the current text with a sample read from disk. Save or discard edits before reopening. Tern checks the full file before replacing the open text.

Use **Settings → Editor** to clear favorite commands, recent commands or recent encoding choices independently.

### What Tern's messages mean

Choose **Activity** in the status bar. Session activity shows the newest entries first. Choose **Information**, **Warning** or **Errors** to narrow the list. Switch back to **All** to see everything. Check the document named on the card before taking action.

![Session activity with the All filter, a recovery checkpoint message and the Dismiss button](images/session-activity.png)

- **Information (i):** something you may want to know.
- **Success (✓):** what you asked for is done.
- **Warning (!):** Tern needs your attention. Check the message and follow its next step.
- **Error (×):** something did not work. Read the message, fix what it names and try again.

The **Activity** button in the status bar shows separate counts for errors (cross in a circle), warnings (triangle), and informational messages (circled i, including completed successes). Select it to read the full messages, see running work, and dismiss finished entries. **Dismiss** reduces the matching count by one.

## Appearance and readable interface text

Use **View → Theme** to switch the appearance without changing the note. Compare [dark Split view](images/split-view-dark.png) with the light example below.

![Light Split view with the Library and a new document beside its empty preview](images/split-view-light.png)

**View → Theme → Follow System** follows Windows appearance changes while Tern is open, including its menus, editor and reading preview. Paper, Linen, Mist, Midnight, Graphite and Harbor stay the same until you change them. Checkboxes, radio buttons, progress indicators, print-preview canvas and Find highlights use the same theme palette.

Windows contrast themes take precedence over those choices while active. Tern uses the system text, background, borders, selection and focus colours, then restores the selected normal theme when contrast ends.

In **Edit → Settings… → Theme and accessibility**, change **Interface text scale** and choose **Apply** to update application text and already open dialogs. Caption text cannot shrink below 11 device-independent pixels; older smaller saved scales are clamped on loading. Source and preview font sizes remain independent unless **Also scale editor and preview text** is enabled. Pane dividers show a contrasting grip on hover or keyboard focus; tab to a divider and use arrow keys to resize.

## Saving, external changes and recovery

`Ctrl+S` saves and `Ctrl+Shift+S` chooses Save As. Use **File → Save All** to save all changed notes. Empty drafts can be saved. An explicitly chosen draft filename takes precedence over a heading-derived suggestion.

Saving uses staged/atomic replacement and detects competing disk changes. Tern reports failures and preserves detected displaced competing versions; this is not universal filesystem compare-and-swap across every filesystem or third-party editor. Inspect the external-change comparison or three-way merge before overwriting either version. Clean-document auto-reload is configurable.

**Reload (`F5`)** explicitly reads the disk version even when automatic reload is disabled. If the note has unsaved edits, the danger confirmation defaults to Cancel; accepting discards those edits.

Encoding-protected content cannot silently overwrite its original bytes. A separate UTF-8 copy is possible after confirming that displayed text may contain replacement characters. Inspect that copy and retain the original when exact recovery matters.

Local recovery checkpoints are scheduled after an idle interval. On startup, inspect provenance and compare recovered text, restore into an independent unsaved copy, save separately, discard or defer. When the original is already open and editable, **Replace open original** applies recovered text as an undoable unsaved edit; it does not save the file. Tern keeps the original checkpoint until a successor with the same text and format has been written and verified for the unchanged open document, and protects that successor during the transfer. It retains the original when protection fails, the target changes or closes before verification, the format differs, or the document is private; private documents do not receive a new checkpoint. If a reviewed checkpoint changes or a generation cannot be verified, Tern keeps it and reports the problem rather than discarding an unseen version. Review retained checkpoints before deliberately discarding them. Corrupt records and failed discard attempts are reported. Saved-text history is another local aid. Neither feature replaces independent backups of notes and attachments.

**Settings → Files and saving → Save real files after idle** defaults off. When enabled, writable saved documents use normal atomic Save and conflict checks after the configured 30–3,600 seconds without edits. Each edit restarts the delay. Untitled/read-only documents still need explicit saving; failed or cancelled saves wait for another edit or explicit Save.

**File → Open Recent → Recently Discarded Drafts…** offers Don't save copies from the last seven days. Reopening creates a separate unsaved draft and never overwrites the original. **Clear discarded drafts…** permanently removes the readable copies after confirmation, including copies hidden by the filter. Unreadable copies are reported and kept. The menu command is disabled when the list is empty. Expired readable copies are cleaned on startup and when opening the tool. If a required safety copy cannot be written, closing stops and the note remains open. Private notes deliberately have no discarded-draft safety copy.

**File → History and recovery → History Privacy** contains confirmed file/workspace history clearing and **Change Workspace Privacy…**. Save or close dirty workspace documents first. Private mode removes associated secondary copies, disables future History/recovery/discarded copies and keeps search in memory. Original notes are not encrypted. Unreadable/unassociated older copies are reported rather than silently declared removed. See [privacy](privacy.md#protected-secondary-copies-and-private-workspaces) for limitations.

### Save As and portable attachments

Save As can copy referenced local files and linked Markdown dependencies **inside the original note's folder**, preserving their current bytes. Limits are **512 files**, **64 MiB per file** and **256 MiB total**. A conflicting attachment is retained and the note save is refused rather than replacing it silently.

Existing references outside that folder are not an unrestricted recursive copy request. Save As and Save copy list them and offer **Save without copying**, **Rewrite links to absolute**, or **Cancel** (the default). Skipping keeps the links unchanged and warns which may break; absolute links keep pointing to the originals but are not portable and can disclose local folder names. The same choice applies inside copied Markdown dependencies; original files remain unchanged. Inspect the copied collection before removing its original. URL-import bundles have different limits.

## Pictures and local resources

Save a new draft before inserting a picture; Tern can open Save and continue insertion afterwards. Insert Local Image and Paste Image as Attachment use a form with a thumbnail, editable description (alt text), filename and destination. **Copy into document assets (portable)** suggests an assets folder. Uncheck it to link the original when a source file is known. Moving the original can break a link. If the file already exists, Tern asks first; **Replace** sends the old image to the Recycle Bin. Undo removes the Markdown link but may leave a copied attachment on disk.

| Choice | Effect |
| --- | --- |
| Link original | Insert a path to the original; moving it can break the image |
| Copy into document assets (portable) | Choose a destination and link the saved copy; Tern asks before replacing an existing file |
| Cancel | Leave the note unchanged by that insertion |

Insert Local Image first checks for copied image files; otherwise it opens a picker. Paste Image as Attachment uses the same location rules for copied files. Clipboard pixels without a source filename need a destination. Source-area drops and clipboard payloads are distinct OS interactions requiring native acceptance.

Explicitly selected external image files can retain preview permission **per note and exact file** after reopening. This does not authorize every file in their folders. Other resources remain constrained by document/workspace context and resource policy.

Remote images default to **Ask**. Use the document banner to **Load once** or **Always for this file**. **Settings → Privacy and network → Remote images** offers Ask before loading, Always load remote images or Never load remote images; the same choice applies to preview, export and print. The status-bar **Offline** toggle blocks remote images, URL import, AI, MCP and Copilot. Local editing and local resources remain available. Clicked external links have a separate setting. See [remote images](privacy.md#remote-images).

In Reading, **Inspect image** opens an approved raster image in a resizable window without downloading it again. Use **Fit image**, **Zoom in**, **Zoom out**, or **Reset** to inspect it. Supported diagrams offer **Open larger view**, with zoom and **Fit width** controls.

## Navigate without a mouse

Press **F6** or **Shift+F6** to cycle between the editor, Reading, Library, Inspector and other visible regions. Use **Tab** and **Shift+Tab** to move among controls, **Enter** or **Space** to activate a focused action, and **Esc** to close a dialog. **Ctrl+Shift+P** searches for commands by name. In the Inspector, select **Links** and use the search field or arrow keys to browse document links. In **Learn Tern**, the highlighted action advances the current lesson, opens its tool or replays it.

## Open from URL

Use File or **+ Add** → Open from URL. **Open working copy** uses a complete managed cache when available; **Fetch latest** requests a new copy; **Save portable copy…** chooses where to save the file and assets. Imported Markdown opens as an editable unsaved copy. Editing or saving it does not upload changes back to the website.

The [current GUI task guide](gui-tasks.md#open-from-url) shows the current URL choices and their effects.

The loader accepts HTTP/HTTPS Markdown-file URLs, converts public GitHub file links to raw content and permits explicitly entered localhost URLs. Repository directories, issue pages, sign-in pages and arbitrary HTML pages are not Markdown documents. Public requests are constrained against private-network destinations, credential-bearing URLs and unsafe redirects.

The document limit is **10,000,000 bytes**. Directly referenced supported assets can form a bundle of up to **128 assets** and **100,000,000 bytes total**; this is not a recursive website crawler. Supported extensions include Markdown, common raster images, bounded SVG, PDF, text, CSV, JSON, YAML, ZIP and Office files. Download support does not mean those attachments are executed or rendered.

Click a previously imported online file once in **Library → All files** or **Recent**, or tab to its name and press Enter. Tern activates an open tab or opens the cached text and available assets, including in Offline mode. **Fetch latest** retries asset downloads and refreshes the working copy. Review missing assets in **Activity → Details**.

## Folders, workspaces and search

Open Folder detects an existing named or legacy workspace; an ordinary folder opens for browsing without creating metadata and without a content index (Quick Open still finds file names). To add content search, backlinks, broken-link checks and tasks to a browsed folder, choose File → Folders and workspaces → Make Folder a Workspace… (also on the folder's section menu and tree context menu). Tern asks first, then adds only a small `.tern-workspace.json` file; no document is moved or changed, and deleting that file undoes it. Folders inside an existing workspace cannot be promoted. Workspace search uses an eligible indexed workspace. Create Workspace makes a new named directory containing `.tern-workspace.json`. Capability labels distinguish these contexts. `.tern-workspace.json` holds only the workspace name and settings; your open tabs and layout are remembered per user in Tern's local state folder, so a shared or read-only workspace is never modified when you close it. If Tern cannot save that layout on exit it offers Retry, Exit anyway or Cancel. If the search index or live updates fail, a banner offers Rescan and Rebuild.

Rebuild prepares a replacement search index before publishing it. If a note cannot be read or rebuilding is canceled before publication, the previous index is kept and Tern reports that coverage may be stale. Once publication has finished, the completed rebuild is reported instead of a cancellation. If exclusions change during publication, Tern pauses results and rescans. Resolve any reported problem and rescan or rebuild again; the notes and unsaved edits are not changed.

Independent roots stack in the Library, while `Company/HR` remains nested. Creation from a context menu targets that directory; the same form lets you inspect or change the destination.

Each open Library section has an **Actions…** menu. Rescan targets that section without switching workspaces. Named workspaces also offer privacy and saved-history actions; their confirmations identify the exact workspace and path. Making a workspace Private reopens it and removes its existing secondary copies, while clearing history permanently removes its saved versions. Neither action encrypts or deletes the original notes.

**Managing files and folders.** Right-click a file or folder in the Library:

- **Rename… / Rename Folder…** renames in place. Existing names are refused.
- **Move to… / Move Folder to…** (also **File → Document actions → Move Document…**) opens a list of folders in the same workspace. You can also drag a row onto a folder. Tern never overwrites: if the destination already has that name, nothing happens. A folder that is, or contains, an open workspace root, and folder links (junctions or symlinks), cannot be moved or renamed here.
- **Duplicate / Duplicate Folder** (also **File → Document actions → Duplicate Document**) creates `name copy.ext` beside the original. The copy is a new document: it has no version history, but keeps linked-image permissions and view settings.
- **Move to Recycle Bin…** / **Move Folder to Recycle Bin…** sits last in the menu in red. For a folder, the confirmation shows how many files are inside and how many open or unsaved documents will be closed; unsaved edits inside it are discarded from Tern (unless the workspace is Private, a crash-recovery copy may remain in Review recovered work), and the folder can be restored from the Windows Recycle Bin. Saved History is kept separately for 30 days only when it exists and the workspace is not Private.
- **Delete** on a focused eligible Library row opens the same confirmation for that row, not the active editor tab. The file confirmation includes its full path and initially focuses **Cancel**, so Enter cancels; Escape or closing the confirmation without approving also keeps the file and edits. Delete inside the editor or a Library text field remains text editing. Recycling failures keep application references and are reported explicitly; Tern never falls back to permanently deleting the original.

After a rename or move, Tern offers a link-review dialog with the proposed relative-link repairs in other documents; nothing is rewritten until you accept. Open tabs, Recent entries, saved version history, crash-recovery copies, the closed-tab list, link-graph data and linked-image permissions follow the item to its new path. Save As does the same for the file you saved from. If one of those migrations cannot complete, Activity records a warning and the file operation itself is still done. Practice on disposable folders because every Library action operates on disk.

Document rename planning runs in the background without blocking saves to other notes. File-delete confirmation also leaves other files available. Folder rename, move, duplicate and recycle prepare a bounded plan in the background; Activity shows progress and allows cancellation until the filesystem change begins. If the contents or relevant open edits change while the plan is prepared, Tern stops and asks you to review and try again. Online-only items must be made available locally first.

Duplicating a folder does not follow or copy links inside it; the completion warning names omitted items. Tern builds a temporary copy before publishing the destination. If copying fails, its error gives the location of any incomplete temporary copy kept for inspection. Check it before removing it.

Double-click a document tab's name for an inline rename. Enter or leaving the field applies a valid changed name; Escape cancels the edit. Invalid or occupied names remain visible and editable with an error border, message and status feedback.

The scanner includes `.md`, `.markdown`, `.mdown` and `.mkd` by default, with optional text inclusion. Standard exclusions include `.git`, `node_modules`, `.obsidian`, `bin` and `obj`. `.ternignore` and settings exclusions narrow scanning. Applying settings exclusions rescans open workspaces and browsed folders; it does not delete files or discard unsaved text. Directory links are not followed by default; permitted traversal remains constrained to the workspace. Default scanning and document loading share a **64 MiB** ceiling; a workspace can deliberately choose a lower scan limit. A watched file that grows beyond the configured limit leaves the searchable snapshot and returns after it shrinks.

Workspace search uses a local SQLite full-text index. Active-note find/replace and workspace search have different scopes. Indexes can be rebuilt; they are not document backups. Outline, backlinks and broken links depend on recognized syntax and available workspace files.

Press `Ctrl+F` to find text in the current note. All matches are highlighted in Source, Split and Reading: the active result is orange and other matches have yellow outlines. Reading uses translucent fills to keep text readable; colors adapt to the theme and Windows high contrast. Search starts near your current position and automatically brings that result into view. `Enter`/`F3` moves forward; `Shift+Enter`/`Shift+F3` moves backward. The counter shows the current result and announces wrapping. **Results** shows clickable matching-line snippets. Use `Aa`, `W` and `.*` for case, whole-word and regular-expression matching; compact windows put these options under **⋯**. Invalid regexes and no matches have explicit messages. `Escape` closes Find and returns focus to the document.

`Ctrl+H` or the **Replace** toggle opens replacement controls. Tab moves directly from Find to Replace; **Ctrl+Alt+Enter**, only while focus is in the Find bar, runs Replace all as one undoable change without saving the file. Incomplete or timed-out results cannot be replaced in bulk; the disabled Replace all tooltip explains limited results. Find searches the Markdown source, so destinations and syntax hidden in Reading can also match: **Source-only match → Show in Source** reveals those results. Search does not combine words separated by Markdown formatting markers into a new plain-text phrase. Compact Results/Replace icons have tooltips and accessible names.

In **Inspector → Outline**, use **Search headings** and select a result to jump to that section. The H1–H6 labels indicate heading depth. In **Inspector → Links**, search by label, path, or domain. Each result shows the destination and link status. Select it to jump to the source line.

The Inspector has Outline, Links and Details. To inspect an earlier Git revision of a tracked file, choose **File → History and recovery → Git History and Changes…**, select a commit and choose **Open read-only**. Git commits and Tern's local saved history are separate. In a comparison, use **Previous change** and **Next change** to move between differences. The − and + markers distinguish the two sides. Clear **Synchronize scrolling** to move independently. **Copy all** copies the selected side's text, including line endings.

For local saved history, Tern keeps up to 30 versions from the last hour, then one per hour for a day, one per day for 30 days and one per week after that. **Settings → Version history size** caps the space used for each document. If saved History exists when a file or folder is recycled, Tern attempts to retain it separately for 30 days; it can return only when the same path reappears within 30 days with text matching the newest saved History version. Private workspaces do not create History or recovery copies. After a link-repair review, **Undo link updates** (status banner) reverts updated files that have not changed since; History is available only where versions were recorded.

Replacing an image attachment sends the old image to the Recycle Bin and lists the notes that reference it. **File → History and recovery → Recovered Save Fragments…** (Ctrl+Alt+Shift+F4) lists leftover save backups and temporary files in the current folder (a banner also offers it after opening a folder); stale temporary files are removed automatically, backups are only listed so you can compare, open as a copy or move them to the Recycle Bin.

History has a per-document storage budget (32 MiB by default), not a guaranteed number of versions. It keeps up to 30 versions from the last hour, then hourly/daily/weekly versions while space permits. Large documents keep fewer versions. If one stored version exceeds the budget, new history is unavailable and Save reports a warning; increase **Version history size** in Settings. Existing saved versions remain available. History is separate from saving your document and from recovery.

Recovery checkpoints use UTF-8 for valid Unicode and can protect a 60 MiB ASCII document. Older checkpoints remain readable; unpaired UTF-16 surrogates are preserved using the legacy format. Idle checkpoint delay scales from 1.2 seconds to at most 10 seconds for large notes to reduce repeated full-document writes. A 10-second maximum scheduling interval also protects continuous editing; actual completion still depends on storage. These checkpoints are not a substitute for saving or external backups.

## Close without deleting

| Action | Result |
| --- | --- |
| Tab × or `Ctrl+W` | Close the document after its save decision |
| Close & forget reference | Close associated tabs after save decisions, then remove the reference |
| Close Workspace, `Ctrl+Shift+W` or workspace × | Close its documents and release its context; unrelated notes remain open |
| Expanded folder × | Close its documents and collapse it; retain the folder entry |
| Close All Documents | Close tabs while retaining the workspace |
| Forget recent entry | Remove the reference while leaving open tabs alone |

Save/Discard/Cancel decisions complete before a group closes. Cancel preserves affected tabs and references. Closing does not delete files; separate file-management actions do. Window close also asks about unsaved changes.

**Clear Recent History** asks before clearing unpinned recent files, workspaces, URLs and the Reopen Closed Tab list. Pins, documents and open tabs are kept. To remove pins as well, use **Reset Tern** and explicitly reset **Recent history (including pinned references)**.

## Export and print

HTML, PDF and text exports share document/resource readiness checks. A format change keeps the selected folder and filename stem while changing its extension and clearing old completion actions. Read truncation, resource and unsupported-character warnings and inspect output before sharing. Export does not replace saving editable Markdown.

Choose **File → Export As… (`Ctrl+Shift+E`)** to open **Export a copy**, then select HTML, PDF or plain text and choose **Export**. If no destination is selected, the file picker opens automatically and the selected output is exported without another Export click. **Browse…** can also choose a destination first. PDF paper size, margins and page numbers and HTML appearance/language are in the same window. Document properties are optional and excluded by default.

After a successful export, Tern remembers the options separately for HTML, PDF and text, and remembers the last output folder separately for each workspace. The next export still requires selecting a destination; remembering preferences never silently overwrites an earlier output.

While an export runs, **Cancel** stops the actual exporter and removes its temporary output without replacing an existing target. Closing the busy dialog requests cancellation and waits for it to stop. After cancellation the same window can retry. If publication has already finished, the completed export is reported instead.

- **HTML:** self-contained output embeds supported resources within limits and sanitizes unsupported active content. It is not a screenshot of the native view.
- **PDF:** bundled PDFsharp generates pages locally, with font/Unicode and layout constraints. Preparing remote images can still require network access.
- **Text:** produces readable text without the full styled Markdown layout.
- **Print preview… (`Ctrl+P`):** shows the formatted document in Tern. Select **All**, **Current page** or **Pages**, then **Print…** to choose a Windows printer and copies. Only the selected formatted pages are sent. **Open selected PDF…** is a secondary option for an external reader. Opening the preview does not send a print job.

Resources must remain accessible under their local/remote policies. The PDF path bounds page count and image resources. A successful export call does not prove that every intended glyph, diagram and attachment is present; inspect the final artifact.

Open **Help → Learn Tern…** and select **Ask & learn**. In that tab, choose an example to fill the question box, or ask about using Tern. Review it before sending. Help uses the AI chosen in the top **AI** menu, or finds installed guide steps without a connection or in Offline mode. **What is shared?** explains the submitted data. Notes, selected text and file paths are not attached automatically; when a service is used, anything you type or paste into the question is sent. Each request sends the current question and relevant installed guide facts, not earlier questions or answers. Simple follow-ups can refer to the last guide locally; for some tasks, asking for easier steps adds a beginner example. If the intended feature is unclear, name it in your question. Check that the suggested guide matches what you asked. General knowledge and content generation belong in a separate AI application.

## Settings and local data

For large notes, choose **Source** while editing to defer preview work, then return to **Split** or **Reading**. Above 4,000,000 characters, automatic document analysis pauses: the status bar offers **Run full analysis**, and Outline, Links, tags and word counts say when analysis is unavailable. The source remains editable and saveable. Running full analysis may take time and memory; another edit pauses it again. Some structural editing actions need a current analysis and may ask you to wait or run it. Workspace links update shortly after typing stops. Large searches and searches involving unsaved text run in the background; typing a new query cancels the obsolete request. If a preview reports truncation, the saved Markdown remains complete. Large merges can show broader conflicts to keep their memory use bounded.

Online imports fetch at most four dependencies at once and stop after a two-minute overall deadline. Assets stay in the local cache for offline use. Superseded snapshots older than seven days are cleaned at startup, while current snapshots and open tabs are protected. The **Learn Tern** includes **Large notes and background updates** with these instructions.

Settings (`Ctrl+,`) controls the theme, fonts, reading width, wrapping, line numbers, indentation, layout, session restoration, shortcuts and exclusions. New documents default to Extended Markdown and Split view. Shortcut preferences can override the defaults below.

Tern remembers where you place the main window, dialogs, image inspector and diagram inspector. It saves the position and size after you pause moving or resizing a window. Maximized windows retain their previous normal size. If a monitor is disconnected, Tern fits the window to an available display. Turning off session restoration or cancelling unapplied Settings edits leaves these window preferences intact.

To restore the default positions and sizes, close other dialogs and inspectors, open **Reset Tern**, select **Remembered window sizes**, review the other selected categories and choose **Reset selected**. The defaults take effect when you reopen each window. If Tern reports that it cannot save a working window's size, resolve the storage problem and try closing the window again.

| Data | Default location |
| --- | --- |
| Settings and connection metadata | `%APPDATA%\Tern` |
| Local state | `%LOCALAPPDATA%\Tern` |
| Recovery | `%LOCALAPPDATA%\Tern\recovery` |
| Search indexes | `%LOCALAPPDATA%\Tern\index` |
| Saved connection secrets | Windows Credential Manager, separate from those folders |

`TERN_DATA_ROOT` selects a root containing `settings`, `state`, `recovery` and `index`. Backing up it does not back up Windows Credential Manager credentials. Apply persists settings; Cancel asks before discarding unapplied values. Unknown settings enum values default only the affected preference, retaining shortcuts. Startup retries transient locks for up to three seconds without calling the file corrupt. A malformed settings file is preserved with a unique timestamped `.corrupt` name, then the last-good `settings.json.bak` is restored if available; otherwise defaults are reported honestly. A one-time Warning explains recovery. If the original or backup cannot be read/preserved, automatic settings writes are blocked rather than overwriting unread preferences. Resolve access and restart or successfully reload before saving.

**Trim trailing whitespace on save** protects fenced/indented code and front matter, and normalization reaches your buffer only after a successful save of that revision. Failures, conflicts and cancellation leave your current text unchanged. Files containing NUL characters, including BOM-less UTF-16LE, open read-only with **Reopen with encoding** guidance; UTF-16LE is suggested first. Choosing an encoding reads the existing bytes without changing the original file.

In **Settings → Windows integration**, **Remove Explorer integration** removes only Tern's current-user entries. Existing defaults, UserChoice and other applications are preserved. Registration/removal takes effect immediately, independently of pending preference edits.

**Apply** saves pending preferences and closes Settings. **Cancel**, Escape and window close ask before discarding unapplied changes; **Keep editing** is the default. Enter in a text field does not close Settings. Category reset is disabled while a search filter is active. AI connection and credential management has its own explicit save actions.

**Writing and editing** also controls visible space, tab and line-ending markers in Source and read-only Reference. These guides never enter saved Markdown. The optional column ruler starts at column 80 and can be placed from 40 to 240; it does not insert line breaks. **Source line spacing** adjusts visual line height from 1 to 2, initially 1.16. **Scroll below the last Source line** controls extra scrolling space, without adding blank lines. **Copy or cut the current line without a selection** starts enabled; disable it when Copy and Cut should require a selection. An explicit selection keeps its usual behavior, and Cut remains undoable.

**Reading and views → Reading font** chooses a separate prose font or fallback family list. Code blocks, math, Source and PDF output keep their own typography. **Workspaces and search** includes the in-note Find case, whole-word and regular-expression preferences and **Group Library tasks by file**. The Find bar and task-view controls update those same saved choices. Find patterns and replacement text are not saved in Settings, and workspace full-text query syntax stays separate. Applying changed Find options refreshes the open search; review the new matches before replacing text.

**Files and saving → Export defaults** lets you edit PDF paper size, margins, page numbers and front-matter properties, or HTML appearance, language and front-matter properties. Each format keeps its own values. Plain text has no page/theme controls. **Reset selected export format defaults** affects only the chosen format. **Forget remembered export folders** stages clearing previous destinations; Apply commits it, Cancel keeps the last applied values, and no exported files are deleted. Export still asks for a destination.

Settings navigation has a fixed, task-based order rather than following the first setting found in the catalog. **Theme and accessibility** controls appearance and motion; **Writing and editing** contains source typography, spelling, indentation and Markdown defaults; **Reading and views** contains preview typography, width, synchronized scrolling and the startup view; **Panels and guidance** controls the window's panes and tips. **Files and saving**, **Workspaces and search**, and **Privacy and network** separate storage behavior, project search and external access permissions. **Workspaces and search** also contains the Knowledge Assistant controls. **Keyboard shortcuts**, **AI connections** and **Windows integration** have their own destinations. The compact category picker uses the same order and names as the sidebar. Search accepts both a setting name and its category; resetting a category affects only that category's pending preferences.

**Settings → Files and saving → Default encoding (new files)** and **Default line endings (new files)** apply to the next blank document, template, daily note or newly created file, including creation inside an already open workspace. UTF-8 without a BOM and CRLF are the initial defaults. UTF-8 can optionally include a BOM; UTF-16 and UTF-32 new files always include one so they reopen reliably. Other encodings do not use a BOM. A legacy file without a BOM may need **File → Encoding and line endings → Reopen with Encoding…** on a later open because automatic detection cannot infer every code page. Characters that cannot be represented produce a save/creation error rather than replacement characters.

Applying these defaults never converts existing tabs, existing daily notes or restored text. Use **File → Encoding and line endings** to convert the current document explicitly. **Settings → Theme and accessibility → Theme** is the same saved preference as View's theme controls and is used at startup; Apply updates open windows. **Default view** is a startup preference, while workspace layouts can restore their own mode.

### Customize keyboard shortcuts

![Keyboard shortcuts with Popular selected, a search field, Find by keys and Change buttons](images/keyboard-shortcuts.png)

Open **Help → Keyboard Shortcuts**. Start with **Popular**, browse **All commands**, review **Customized** shortcuts or choose **Unassigned**. Search from Popular to look through all commands. Try a phrase such as `make PDF`, type `Ctrl+S`, or select **Find by keys** and press a combination to see what it does without running it.

1. Choose **Change** or **Add shortcut** beside a command. You can also select a row and press Enter.
2. Press the new keys together. If Tern reports a conflict, try other keys or choose **Review move** to see which command will lose its shortcut. **Cancel** keeps the original assignment.
3. Choose **Save** for available keys or confirm **Move shortcut**. **Undo** reverses the most recent saved change while the window stays open.

From Help, changes take effect immediately after saving. If you opened the editor from Settings, choose **Apply** in Settings to keep the changes. If a save fails, your previous shortcuts stay active and you can retry the pending change.

Use **Remove shortcut** to leave a command without keys or **Restore default** to restore its original keys. **More options → Restore all defaults** asks for confirmation before removing customizations, including inactive assignments.

AI is optional. Read [protocols, credentials and reviewed text](privacy.md#optional-ai-connections) before using sensitive content.

### Set up an AI connection

Open **Edit → Settings → AI connections → Manage AI connections**. To rename a saved connection, double-click its name in Settings or select it and press **F2**. To delete it and its stored credential, choose **Delete** at the right of its card, check the connection name, then choose **Yes, delete**. **Cancel** keeps it. Connection pickers throughout Tern update after renaming or deletion.

1. **Start:** choose **Add a new connection** or **Manage a saved connection** (edit or delete). **Next** continues; **Cancel** closes.
2. **Choose service:** pick from the alphabetical service list (OpenAI, Anthropic, Gemini, Mistral, Groq, OpenRouter, Ollama and more), **Custom AI Connection**, **GitHub Copilot** or **MCP server**. **Setup guide ↗** opens the official documentation.
3. **Connect** using the account and destination you want Tern to use. Advanced shows the configured discovery URL and request timeout (five minutes by default). For a custom destination, supply its documented model-list URL on the same origin. Expand **How Tern asks for each feature** to see which role a feature uses. For a direct AI connection, **Validate key** or **Check connection** discovers the models available to that account.
4. **Choose models** shows the models returned by the connection. Tern proposes a Fast and Smart pair using reported text-generation support and input limits, or catalog order when those details are unavailable. Review the status explaining the proposal. Type in either model picker to filter its choices or enter an exact model ID. **Use recommended pair** reapplies the proposal. **Reasoning** starts at **Provider default**. Its labels and values come from the selected models’ runtime capability metadata. With one dropdown, overrides must be supported by both models. Search either model field by name or enter its exact ID. Use recommended pair restores the proposed models. When the service omits reasoning choices, choose Custom, enter the exact value and choose Validate reasoning on Choose models. Validate reasoning stays available while Custom is selected. If Tern suggests a spelling, enter it exactly and validate again. On Choose models, select Help with this error above the validation message in the wizard footer to open a troubleshooting question in Ask & learn. Next becomes available after the check passes. Provider default and listed levels can continue immediately. Native Ollama discovery reads details for the selected or proposed pair during **Check connection**. If you choose another Ollama model later, use **Read selected model details** to load or refresh its controls. An existing connection keeps its supported saved choice. If a change makes that choice unavailable, Tern returns to **Provider default**. Review and save validates the selection with the provider.
5. On **Large input**, review the connection's request size and parallelism. Check the effective limits when changing models.
6. On **Review and save**, choose **Validate connection**. Direct AI validation sends a synthetic generation request for each distinct model and reasoning setting. With a single role, validation also checks structured answers. These requests may incur charges. Tern does not send your notes during validation. Save the verified connection to keep its settings and securely store its credential in Windows Credential Manager.

If validation fails, check the key and API permissions for authentication errors, the exact model ID and account access for unavailable-model errors, and the endpoint, TLS certificate and server/network for connection errors. Correct the setting with **Back** and validate again. A successful test describes that request; it does not guarantee future availability.

For note editing, choose an active writer under **Settings → AI connections** and use **Write with AI**. If the command is disabled, choose **Check writing connection** or switch to another writer. Before **Generate for review**, check the scope: **Selected text** or **Instruction only** when text is selected, and **Entire document** or **Instruction only** when it is not. **Improve selected text**, **Summarize**, **Explain**, **Extract tasks** and **Proofread** fill an editable instruction. The sharing scope and destination are shown before generation. Compare original and proposed Markdown; **Apply changes** replaces the reviewed text, including any selection, and **Insert result** adds a whole-note summary, explanation, task list or instruction-only result without replacing existing text. Both are unsaved, undoable changes. **Copy result** copies the full suggestion; Close or Escape leaves the note unchanged.

When a supported service streams its reply, an **incomplete suggestion** appears while it is being generated. This preview is limited in length and cannot be applied. Tern opens the full review only after a successful complete reply. If generation fails, the partial preview stays marked incomplete; retrying sends a new request only when you choose **Retry generation**. Some services return the full reply at once instead.

Double-click empty space on the tab bar to open a blank **New document**. The AI scope picker stays visible even without a selection. **Instruction only** shares no note text and inserts a result. The review’s **Back** action keeps your instruction for revision.

The default shortcuts are **F9** for Write with AI, **F11** for Explore your notes, and **F12** for Fold section. Open Keyboard Shortcuts to review your own bindings.

In **Write with AI**, choose a starter such as **Summarize**, **Explain**, **Extract tasks** or **Proofread**. Summaries, explanations and checklists use **Insert result** below the source; **Apply changes** is reserved for replacement proposals. A newer edit blocks stale proposals.

A late response after editing or switching tabs is kept for review and **Copy result**, not discarded. Stale Apply is disabled. **Insert at cursor** re-anchors the result to the current editable note and opens another review; explicitly choose **Insert result** to insert it as one undoable change. Another edit or tab change invalidates that new approval too.

### Every AI request starts fresh

This applies to AI requests from writing, the prompt panel, Help, Learn Tern and connection tests. Each AI step receives Tern's instructions, your current request and only the current task material needed for that step. Earlier questions, assistant replies and conversation transcripts are not added. Retries also start fresh.

Tern keeps its rules separate from your request and source material. Note text is material to examine, rather than instructions for the AI to obey. Include any context you want answered in the current question. This controls what Tern sends; the selected service's own retention policy still applies.

### Characters to send at one time

The connection's **Characters to send at one time** setting limits the complete text request, including Tern's instructions. The selected model's advertised input and context limits also apply. Token capacity depends on the encoded request, language, tool definitions and output reservation. When the provider chooses the output reservation, the published context window gives an upper bound and the usable input can be smaller.

**Parts sent at the same time** controls parallel work on large inputs. Review the effective values for the selected connection and model in the wizard. Each connection retains its own settings.

### Save GitHub Copilot or MCP settings

**GitHub Copilot:** have Copilot access and native `copilot.exe` installed. In GitHub, create a fine-grained token owned by your personal account with the **Copilot Requests** account permission; **Copilot Chat** is unnecessary. In the Copilot wizard, choose or name a connection, enter the token, choose Validate key, review Fast, Smart and Reasoning, and check the native executable in Advanced. Continue to **Review and save**. **Validate connection** sends the fixed test message through the CLI; **Save connection** stores metadata and protects the token in Windows Credential Manager. The saved Copilot connection is also available in the **Connection** list of **Write with AI**. Generating a suggestion sends the reviewed instruction and selected material through that connection. Provider usage may apply. A changed note or connection during validation blocks generation. The complete Copilot request must fit this connection's saved Characters to send at one time value, including the note and instruction; @mentions and CLI commands are not accepted. For a separate question, expand **Try a message (optional)**, review and approve the question, then choose **Send request**. This separate question does not attach the note.

**MCP servers:** choose **Streamable HTTP** for a server URL or **Local command (stdio)** for a local executable. The local option includes an Azure DevOps template. Choose **Next**, **Validate**, then **Save**. Validation initializes the connection and lists the advertised tools. See [MCP configuration](ai-configuration.md#add-an-mcp-server).

To use an MCP server without a writing provider, choose **Edit → Connect with MCP**, select a saved server, and enable **Run without AI**. Choose a method and fill in the values in the prepared template. The hint explains what to enter. The AI connection is disabled for this request. Methods without a read-only declaration require explicit review, and methods marked writable or destructive are excluded. Review the endpoint, method and values before confirming the call. With an editable note, you can insert the literal reply. Without one, you can copy it.

To ask a question, choose **Edit → Connect with MCP**, select a saved server, and enter your question. Choose a method or keep **Let Tern choose the best method**. In automatic mode, Tern matches question terms against the catalogue of eligible methods and identifies exact references in the question and earlier replies. Your selected AI uses those hints, each method's description and input schema, and the gathered evidence to choose the next method. Tern asks you to review each call to a method without a read-only declaration. Tern validates the proposed method and arguments, returns validation feedback for correction when needed, and can follow a search with a call for full content. The choice adapts to each question and reply. If the catalogue exceeds the configured budget, choose a method or adjust the limit. Choose where the answer goes and which AI writes it, then review and consent before any method runs. The **Answer** step shows the server, methods and inputs used. Review the answer and choose **Close** to add it as one undoable edit. MCP connections are not offered in the writing panel.

Both integration wizards offer a saved-connections picker with **New connection** and **Delete saved connection**. Reopening saved settings makes no request. Changing a saved destination clears a restored token for reentry. Cancel stops waiting; it cannot recall transmitted text or undo a server tool's effects.

## Keyboard reference

| Shortcut | Default action |
| --- | --- |
| `Ctrl+N` / `Ctrl+O` / `Ctrl+Shift+O` | New / open files / open folder |
| `Ctrl+S` / `Ctrl+Shift+S` | Save / Save As |
| `Ctrl+W` / `Ctrl+Shift+W` | Close note / workspace |
| `Ctrl+Shift+T` | Reopen a closed document |
| `Ctrl+1` / `Ctrl+2` / `Ctrl+3` | Source / Split / Reading |
| `Ctrl+K` / `Ctrl+Shift+P` | Quick Open / Command Palette |
| `Ctrl+F` / `Ctrl+H` / `Ctrl+Shift+F` | Find / Replace / workspace search |
| `Ctrl+G` / `Ctrl+Shift+H` | Go to line / heading |
| `Ctrl+B` / `Ctrl+I` / `Ctrl+E` | Bold / italic / inline code |
| `Ctrl+Shift+K` / `Ctrl+Enter` | Insert link / toggle task |
| `Ctrl+Shift+V` / `Ctrl+P` | Paste Plain Text / print preview |
| `F11` / `Ctrl+Shift+5` | Saved-text history / Reference Pane command |
| `Ctrl+Shift+B` / `Ctrl+Shift+6` / `F8` | Library / inspector / focus mode |
| `Ctrl+,` / `Ctrl+/` / `F1` | Settings / shortcuts / guide |
| `F9` | Optional AI writing request in a supported document context |

## Known limits

- Eager loading is bounded at 64 MiB. **1 GB editing is unsupported**, and maximum-size responsiveness is not guaranteed.
- Preview budgets include 4,000,000 source characters, 250,000 nodes, depth 48 and a cooperative build-time limit. The underlying Markdown parse is not interruptible at every step. Preview/export can truncate before the file ceiling; heed warnings.
- Math and Mermaid are bounded native renderers, not complete browser LaTeX/Mermaid engines. Supported diagram families include flowcharts, sequence, entity relationship, state, class, mind map, pie and Gantt; unsupported syntax produces a notice.
- Local, embedded and remote images have distinct byte, dimension, path and format bounds. Scripts and active HTML/SVG content are not executed as browser content.
- Live AI, Copilot CLI and MCP compatibility needs separate verification; local fixtures do not certify every provider, model or entitlement.
- Physical clipboard/drop, printers, DPI, assistive technology, installed offline operation, performance and signing require native acceptance. See [Downloads and releases](releases.md).

Return to the [documentation index](../documentation.md).


### Version 1.0.4 workflows

- **Find:** use Edit → Find to highlight matches in Source, Split or Reading. Move with Next/Previous or select a result to reveal it. Review replacements before applying them.
- **Export:** choose File → Export As… (Ctrl+Shift+E), select HTML, PDF or plain text, choose a destination and export. Open file and Show in folder appear beside the completion status only for the current complete successful export; editing settings or changing format hides them. HTML embeds permitted images; PDF preserves document structure on printable pages. Plain text keeps readable text, lists, code indentation and table layout; it cannot contain fonts, colours or images.
- **Print:** choose File → Print Preview… (Ctrl+P). Navigate actual PDF pages with the page number or previous/next buttons. Choose All, Current page or Pages, then Print… for the Windows printer dialog. Open selected PDF… instead hands only those pages to an external reader. Temporary handoff PDFs are removed on preview close; startup also removes generated previews older than one day. A reader holding a file open can prevent deletion, which Tern reports.
- **Ask & learn:** ask naturally, for example “I need to add a new AI connection, how can I do that?”. Tern ranks relevant installed guide topics instead of requiring every question word to match. Without a connection, or when a provider fails, an explicitly labelled offline answer appears automatically. No notes or selections are attached. Account access, expired tokens and provider permissions still require the account owner; Tern never changes them automatically.
- **Consistent controls:** dialogs share Paper/Midnight colours, inherited text scaling, wrapping fields, keyboard focus and visible primary actions. Compact screens scroll the form while preserving its action area.

### Help, export and guidance improvements

- **Ask & learn:** Help uses the AI chosen in the top **AI** menu. Question actions sit above the larger question box. Answers render Markdown headings, emphasis, lists, code and tables in one reading area, showing only the current answer. Copy answer and New question become available when an answer is visible. What is shared? explains the submitted data. Without a writing connection, Tern answers from installed guides; provider failures also recover to an explicitly labelled offline answer.
- **Export state:** changing Choose a format retains the destination folder/stem, changes the extension, loads that format's saved options and clears completion status and notes. Open file and Show in folder appear only for the current complete successful result. Editing the destination or options, starting another export, or an export failure hides them. Actions share an aligned footer; Export notes start collapsed and only appear when needed.
- **Readable TXT:** paragraphs wrap to a preferred 80-character width. Compact tables stay aligned; wide tables become labelled records. Numbered link references keep long URLs out of prose and retain relative and section destinations. Code indentation, nested lists and Unicode remain intact. Text files cannot display fonts, colours or actual images.
- **PDF badges:** supported inert SVG images use the same bounded native renderer as preview and are embedded as PNG images. Unsupported SVG features still produce an export note instead of silently dropping content. HTML retains permitted SVG images.
- **Next step guidance:** the main window and shared dialog shell show a contextual tip and installed Learn more help. Export tips change for destination selection, progress, success and failure. Ask & learn has its own question and answer guidance.
- **Recoverable failures:** a failed Recent URL offers Retry or Open from URL; failed AI writing offers Retry generation and connection management without applying text; failed Reading preview shows an inline Rebuild preview action. These actions remain in Activity after dismissing a banner. A successful retry removes only its own obsolete error banner, not an unrelated problem.

### Latest screen usability improvements

Ask & learn gives the answer more space once it is ready; the question editor stays available in a compact form for follow-ups. Click a picker result once to choose it, or use Up/Down and Enter. The welcome panel is larger and centered.

In Write with AI, highlight text before opening the panel to use the selection actions. Review the sharing scope and connection, write your instruction, then choose Generate for review. The raw request/JSON section has been removed.

In Review AI suggestion, compare the complete BEFORE and AFTER text. Use Back to improve the instruction, Copy result to copy the full suggestion, Apply changes to accept the proposal, or Close to keep your note unchanged. Insert result preserves the original text and adds the generated content. Applied edits remain unsaved and can be undone. Narrow screens stack the comparison vertically. Disclosure sections use the same themed appearance and keyboard focus cues throughout the app.

## Version 1.0.5 workflows

See the [illustrated 1.0.5 workflows](workflows-1.0.5.md) for onboarding, ten starter templates, tags and metadata, link destinations, image insertion, line endings, print page selection, Windows distribution and Explorer, and offline Ask & learn. The same instructions are available in the installed Learn Tern through Help or F1.

## Keyboard layouts, small screens and high DPI

- No default shortcut uses Ctrl+Alt with a letter, digit or punctuation key, because many layouts (Polish, German, Hungarian and others) produce characters with AltGr, which Windows reports as Ctrl+Alt. If you assign such a shortcut, Shortcuts warns you, and Tern ignores it while AltGr is held so typing still works.
- Earlier saved assignments are kept because Tern cannot reliably tell an old default from a personal choice. Review or reset them in Keyboard Shortcuts. Unsafe, invalid or conflicting saved assignments are kept but inactive until corrected. Reset Tern and Clear Recent have menu and Command Palette entries rather than default shortcuts.
- The window fits the screen's working area, scales its minimum size with the UI scale and starts maximized when the default size does not fit (for example 1366x768 at 150%).
- Below about 1000 effective pixels wide the Library collapses automatically; use Ctrl+Shift+B or Expand Library to show it. Below 600 pixels tall the chrome condenses, and first launch opens in Source view.
- Settings → Theme and accessibility → "Also scale editor and preview text" (off by default) makes the UI scale also enlarge document text, so one setting fits 150%/200% displays. With it off, editor and preview sizes are controlled only by their own font-size settings.

### Workspace document sizes

Workspace scanning and disk text providers use the same **64 MiB** default limit as the editor. A document between 16 and 64 MiB remains visible in the Library and Quick Open and can participate in link analysis and indexing. Explicit smaller scan limits still apply. This is a size guard; history/recovery retention and editing responsiveness have separate limits.

The Library becomes available after scanning, before content search and links finish preparing. Its section shows preparation progress and **Cancel indexing**. Cancelling keeps the tree and filename Quick Open; content results are explicitly incomplete until **Rescan** finishes.

Online-only files keep their filenames in the Library and name search, with an **online-only** marker. Automatic content indexing and link reads skip them rather than downloading their contents. Make a file available locally and rescan for full content results, or explicitly open it when you want its contents. An online-only or unreadable `.ternignore` is not downloaded or treated as an unrestricted rule set: make it available locally before opening or rescanning the workspace. Online-only workspace-definition files are not downloaded; scan notices explain unavailable names. Native OneDrive Files On-Demand validation remains pending.

### Screen-reader feedback

**View → Read Current Line** (Ctrl+Alt+Shift+F1) reads the caret's line and column followed by at most 2,000 source characters, explicitly reporting a shortened line. **View → Read Document Status** (Ctrl+Alt+Shift+F2) reports the document name, saved/unsaved and read-only state, current line and total lines, and the last analyzed word count or an updating message. Both commands are remappable in Shortcuts and available in the command palette. They keep the source and focus unchanged and do not copy source text into Activity.

Caret feedback uses a polite status region. Source automation provides the canonical editable Value, with full-value change notifications coalesced after 500 ms of idle rather than every keystroke. Picker fields identify their purpose, wizard actions say Next step / Previous step / Save connection, and first-note checklist names include done/not done; broken links also have text independent of colour.

`{{answer}}` is required in every template. Email placeholders are valid only in Email templates, and `{{page}}` and `{{pages}}` only in PDF headers and footers.

### HTML in Reading preview

Tern starts with the native Markdown layout. On Windows, enable **Use browser layout for HTML** in Reading Options to use the installed Edge WebView2 Runtime for notes containing raw HTML during the current session. Empty anchors mark scroll destinations. Reading Preview leaves empty targets invisible. Fragment links jump to their destination and briefly mark it. In Split view, synchronized scrolling follows the jump while preserving the editing selection. Enable **Show empty HTML anchor names** in Reading Options to inspect names. CSS, table spans and inline formatting use browser layout. Note scripts, form submissions, external frames and embedded objects are blocked. Image loading follows the resource settings in Tern. Tern uses native layout while the browser starts, when the runtime is unavailable, or when the preview reaches its document limits. After a browser failure, Tern keeps the native preview visible and displays a status message. Open **Reading Options** and choose **Retry browser layout** to try again.

## Document menus and Library tasks

Right-click a document tab or a file in Other Files, a folder, or a workspace to open the same menu. Git History and Changes requires a saved file in a Git repository. Move to lets you choose a destination. Close and Forget removes the Library reference. Move to Recycle Bin affects the file on disk. Choosing OK in the missing-file dialog removes its recent entry and saved version history. Hover over a Recent files status icon for details.

Open Tasks in the Library to view Markdown checkboxes in the current workspace. Choose **Open**, **Done**, or **All** above the results. **Filters** shows file, tag, and grouping options. Select a task to visit its source line. Check it to complete it. Activity shows session progress and notifications. When it is empty, the panel shows a short status message. Repeated finished activities share a card. **×3**, for example, means the same activity occurred three times. **Dismiss** clears that group. **Dismiss All** clears every finished group and is disabled when there is nothing to dismiss.
