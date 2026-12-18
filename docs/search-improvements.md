# Find and replace

Choose the search tool that matches what you know.

| Looking for | Shortcut | What to do |
| --- | --- | --- |
| A file, heading or command | **Ctrl+K** | Start typing, then narrow the results by category. |
| Words in this note | **Ctrl+F** | Find matches in Source, Split or Reading. |
| Text across a workspace | **Ctrl+Shift+F** | Search the indexed workspace and open a match. |

## Search across Tern

Press **Ctrl+K**. Type part of a name or start with `#` for headings, `>` for commands or `@` for open tabs. Use the arrow keys to highlight a result and press Enter to open it. Press Escape to return without choosing anything.

![Search Tern showing categories for files, headings, commands, open tabs and recent items](images/unified-search.png)


## Workspace preferences

Set the page sizes for **Find in Workspace** and **Library Search** under **Settings → Workspaces and search**. Each search can show between 10 and 100 matches per page.

Use one exclusion per line. **Folders to skip** accepts literal folder names or a `regex:` expression, such as `regex:^build-[0-9]+$`. It matches a folder name at any depth. **Workspace exclusion patterns** accepts gitignore-style rules and expressions on workspace-relative paths with forward slashes, such as `regex:^drafts/old-[0-9]+[.]md$`. A later `!regex:` rule can re-include a matching path if its parent is still included. Applying changes rescans open workspaces and browsed folders.

Tern validates expressions before applying settings. Expressions use the .NET non-backtracking engine, which rejects features such as lookaround and backreferences. Keep workspace-local `.ternignore` files in their usual gitignore-style format.

## Using Find

Press **Ctrl+F**, type your search, and Tern selects a result near your current position. Reading starts from its visible position rather than the hidden source editor's selection. All source matches with visible text are highlighted in Source, Split and Reading; the active result has a stronger outline. Next navigation uses the result list, so moving the editor caret does not accidentally skip a result.

- **Enter / F3:** next match. **Shift+Enter / Shift+F3:** previous match.
- **Results:** expand matching-line snippets; select one to jump directly there. Enter in the result list returns focus to the search box. Escape closes Find and returns focus to the document.
- **Aa / W / .*:** match case, whole word and regular expression. Compact layouts put these under **⋯**. The Results and Replace icon buttons retain tooltips and accessible names.
- **Ctrl+H / Replace:** show replacement controls. Replace all is one undoable edit and does not save the file. Changed documents/options, closed Find, incomplete results and timed-out matching prevent inappropriate bulk replacements.
- The counter shows **3 of 28**, **Wrapped**, explicit no-results/regex errors, or **+ (limited)** when the match limit is reached.

![Tern v1.0.7 Midnight Split search with all matches and a result list](images/search-midnight-split.png)

![Tern v1.0.7 Paper Reading search with a distinct active match](images/search-paper-reading.png)

## Navigation and engine changes

Matching, painting and navigation share one current document/revision result set. Superseded searches are canceled; stale results cannot activate or replace text. An edit recomputes highlights instead of leaving them cleared. Preview rebuilding restores the current search and queues an exact reveal after layout, guarded against later queries and tab changes.

Reading realizes the matching block and brings the actual glyph rectangle into view, including long wrapped paragraphs, nested code scrollers and collapsed details. Source mappings are cached per leaf and current source; binary lookup skips earlier matches. CRLF, inline-code delimiters, formatted leaf text, decoded HTML entities and escaped punctuation preserve source positions. Unsupported projections never guess a location on unrelated text.

Pattern compilation/matching runs away from the UI thread. Scanning and result construction check cancellation. Ordinary in-note Find omits large before/after replacement previews, while workspace replacement keeps them. Whole-word boundaries include combining marks. Zero-width regex results remain navigable; regex work retains its bounded timeout. Existing 5,000-match per-file limits remain visible, and incomplete results cannot be replaced in bulk.

## Scope and limits

Find searches the note's **Markdown source**. It does not synthesize a plain-text phrase across formatting markers. A destination, delimiter or other source-only result has no corresponding rendered glyph; Reading labels it **Source-only match** and offers **Show in Source**. Zero-width regex results select a source position rather than a word-sized rectangle. Workspace full-text search remains a separately labelled scope and keeps its existing index/ranking behavior.
