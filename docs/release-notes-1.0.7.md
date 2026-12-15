# Tern 1.0.7 (unreleased)

## Changed

- MCP setup accepts a Streamable HTTP URL or a local stdio command, with a template for the local Azure DevOps server.
- Reading resizes with the available space in Reading, Split and Focus modes. The Inspector gives unused backlink space to document links.
- Reading starts with native layout. On Windows, **Use browser layout for HTML** enables WebView2 for the session. If the browser fails, Reading returns to the native preview and offers **Retry browser layout**.
- Open online Library files with one click or Enter. Asset and cache warnings appear in Activity, and a cache write failure can still open the Markdown text.
- The URL, Insert link, Activity, AI service selection and Learn dialogs have clearer action placement. Format and View menus remove the redundant heading, styled Source and Reference Pane items.
- **Insert Code Block** and typing three backticks on a new line open a language picker. Task toggling uses the active cursor, table formatting keeps cell content, and Source task markers keep a consistent line height while typing.

- AI model pickers and Reasoning choices use the selected connection's runtime catalog and capability metadata. The single Reasoning dropdown starts at Provider default. Shared overrides use the exact advertised values and available display labels. Search either model field by name or enter its exact ID. Use recommended pair restores the proposed models. When the service omits reasoning choices, use Custom value to enter a documented setting and validate it before saving.
- Fast and Smart proposals use reported text-generation support and input limits, with catalog order used when those details are unavailable. The wizard explains the basis of the proposal. Users can change either model and validate it.
- Native Ollama Check connection also reads details for the selected or proposed pair, once per distinct model. Read selected model details refreshes the current selections. Reopening saved settings reuses stored capabilities.
- Offline Guides and Ask & learn describe dynamic model discovery, the single Reasoning selector and confirmed connection deletion.

- Search the AI model catalog from the Models step. Compare a selected pair or, with both roles blank, explicitly compare all eligible models. The wizard shows the request count before comparison, reports unavailable models, and preserves selections until you apply a recommendation.
- Model comparison uses short source identifiers and continues evaluating other models when one exceeds its input budget or reaches its output limit. The wizard reports the affected model and respects provider retry deadlines. Switching connections clears the previous comparison.
- Knowledge answers cover the requested facts supported by the notes and identify missing information. When no relevant passage is extracted from a large MCP reply, the answer workflow stops before generation.
- Knowledge answers with many citations now match references to selected notes in one pass over the source list. Citation order and the first explanation for each source are preserved.

- AI settings are no longer built into the program. Each saved AI connection now carries its own protocol settings (endpoint rules, headers, reply cap), edited under Advanced in the connection form. Feature prompts are maintained in source. See [AI configuration](ai-configuration.md).
- MCP can reuse a prepared discovery session and respects the parallel request limit of the selected writer during large-result extraction.
- Queued AI requests resume when a connection's temporary concurrency restriction expires, even while an earlier request is still running.
- The MCP answer workflow excludes tools whose destructive annotation conflicts with their read-only declaration.
- Idle MCP discovery sessions close when their configured lifetime expires or the wizard closes.
- Large writing requests use the same account-specific streaming settings and accepted output-token reservation during sizing and sending.
- Knowledge coverage preserves the total number of selected characters for workspaces exceeding 2,147,483,647 characters.
- Explore gives matching section headings more weight and includes missing topic words when reporting match coverage.
- Manage report templates directly from the Workspace category in Settings. Template changes are saved independently of other Settings edits.
- F9 opens Write with AI from the source editor, reading preview and reference pane.
- The compact window keeps more space available for editing at large text scales.

- Removed impractical default keyboard chords while keeping commands available through the command palette and existing menus. Custom shortcuts and explicit unbindings are retained.
- Shortcut changes remain pending until applied; closing with unapplied edits offers Apply, Discard or Keep editing.
- Saved shortcuts that are unsafe, unrecognized or conflicting remain inactive and can be reviewed or removed without discarding unrelated assignments.
- Themes were rebuilt on one semantic colour palette per theme (surfaces, text, accent, borders, selection, focus, status, syntax) that also feeds Avalonia's Fluent base colours, so menus, tooltips, scrollbars, selection and controls follow every theme instead of only Midnight. Seven themes were added (Windows 11 Light/Dark, Office White/Colorful/Dark Gray, Sepia, Nord); Follow system now uses Windows 11 Light/Dark with the Windows accent colour. See [themes](user-guide.md#appearance-and-readable-interface-text).

## Added

- Git history and changes: one window with a card timeline, a pinned "Your changes now" card, search, author filter, line-count chips, a read-only version viewer and automatic refresh. The diff marks added (green), edited (blue) and removed (red) lines with gutter markers and a legend, and "View whole file (one pane)" shows the full file with the changes marked in place. Menus explain why Git is unavailable (unsaved, missing, online-only, not in a repository). "Compare with…" and "Copy commit ID" are removed. Nothing is restored or written.
- The Git history window has a draggable divider between the commit list and the details.
- Settings > Folders to skip (defaults: .git, node_modules, __pycache__, bin, obj, .obsidian).
- Large inputs are split automatically with progress and cancellation; per-connection limits are learned and requests run in bounded parallel.
- AI connection setup uses one guided flow for every service, including GitHub Copilot. Choose service, Connect, Choose models, Large input and Review and save follow Start. Models and input-size guidance use discovered capabilities. Save stays disabled until the model test passes. Fourteen named provider presets are listed plus Custom AI Connection, GitHub Copilot and MCP server. Connections save themselves independently of Settings Apply.
- Settings buttons: Default (reset all categories) and Reset category on the left, Apply (save and close) and Cancel on the right; resets stay pending until Apply and closing with pending changes asks first.
- Check box labels are vertically centred with their boxes, and the Show/Hide key button no longer changes the key field width.

## Changed (performance)

- Libraries with very many files show the tree before content indexing finishes; Expand all opens the top levels within a 2,000-row budget on very large Libraries. Timings depend on the machine and are not guaranteed here.
- Search tells you when indexing is still in progress.
- Closed windows are released from memory.
- The Quick picker is released when dismissed, so a tab closed afterwards is no longer kept in memory by its rows.
- Responsiveness: SVG export, file-move planning, recovery flush, AI edit review, AI prompt checks, tutor checks and image-insert thumbnails do their heavy work off the UI thread. Restored sessions load only a few tabs eagerly and the rest on demand; per-profile locks and Claude reply limits are bounded.
- AI connection Configure step: Fast and Smart models, a shared Reasoning selector, Characters to send at one time, Parts sent at the same time and model-specific size guidance, plus a How it works card. Controls, rows, padding and gaps are roomier everywhere, and the Git history list and the two file versions are resizable with visible drag bars.
- Version History screen removed; Cozy is the only density; Fast and Smart models (at least one is required) with provider-default reasoning and one validation request per distinct model and reasoning selection; hyperlinks open in a new tab with Back/Forward.

- AI connection wizard redesigned (release 1.0.7.5). Start offers New connection and Manage a saved connection. Choose service lists providers plus Custom. Connect includes GitHub Copilot and **Validate key** loads the available models. Fast/Smart pickers include **Use recommended pair**, immediate warnings and input-size guidance. **Back** sits on the left and **Next/Cancel** on the right. Review offers **Validate connection**, **Save** and **Cancel**. **Send request** sits inside **Try a message (optional)**. Open AI connections through Settings.

## Library

- Drag files and folders onto a Library folder using Windows Explorer rules: a drop on the same drive moves, a drop from another drive copies, Ctrl forces copy and Shift forces move. A taken name is refused unless keep-both is chosen. Moved or copied items are re-indexed in the background, so search and links follow without reopening the Library.
- The selected Library row has a clear selection highlight.
- The tab strip has a layout safeguard so a failed measure of a tab row can no longer take the window down. The underlying cause was not reproduced; this is a protective measure, not a proven root-cause fix.

## Learn and the AI tutor

- The tutor never sends your document or selection. Opening it, typing or changing topic sends nothing; only Send does. The model can only pick guides from the offered list, so every menu path and shortcut shown comes from Tern's own feature catalog. Requests are cancellable, and stale replies are discarded.
- Guide text was corrected so every menu route and shortcut names something that exists; automated tests check this against the real menus and shortcuts.

## Workspace indexing

- Search indexing batches are limited by size in bytes as well as file count, and graph, task and search work share one analysis budget.
- Closing a Library cancels active refresh, graph and index work. A failure in one preparation step stops the other.
- Shared file reads are single-flight and verified against the file's change stamp; a file that changes mid-read is not recorded.
- Search says when coverage is partial or stale after unreadable files instead of "Search ready".
- Unsaved text in a browsed (non-indexed) folder is released when its tab closes.
- Editing .ternignore updates the tree, watcher, search and links together.
- Folder scanning is iterative and cancellable, and its warning list is capped (further skipped items are counted in one summary).

## Known gaps

- Behaviour on 4K displays, with screen readers and on very large real-world Libraries was not verified on hardware in this development cycle.
- The 8-hour native soak, input-to-paint latency, native DPI, IME and screen-reader checks, and the 8 GiB reference class are UNVERIFIED. Only a short scripted headless soak ran (see `docs/benchmark-results-1.0.7.md`).
- The Explore checkpoint store was replaced by the Explore wizard, so the old checkpoint-store freeze and memory items no longer apply.
- A warning baseline (371 unique warnings, none bulk-fixed or suppressed) is recorded in `docs/warning-baseline.md`.


## Fixed

- Clicking Delete on a saved connection card opens a confirmation naming the connection. Yes, delete removes the connection and stored credential, while Cancel keeps them. Renaming or deleting refreshes connection pickers throughout Tern.
- The main-window version label no longer includes source-control build metadata.
- Equivalent Avalonia key names now resolve to the same shortcut.

### AI connection wizard refinements (1.0.7.6)

- The Start cards no longer show a keyboard focus box; on the Manage page only the saved-connections list scrolls.
- The connection name is checked as you type (required, unique, up to 80 characters); Next turns on only when the name and the key are both valid.
- The Connect step now explains its purpose. The Models step no longer has Search models, says which features use the Fast and Smart models, and starts Reasoning at Provider default.
- "Try a message" is a compact single box.
- After Save, Tern asks whether to create or manage another connection (Yes returns to Start, No closes). Cancel warns before discarding.
- Settings → AI connections no longer shows the "Write where you work" card.
- Rename a saved connection in place: double-click its name or press F2, then Enter to validate and save (Esc cancels). Works on the wizard's Manage page and in Settings → AI connections; there is no Rename button (1.0.7.8).
- Rename : Enter now saves in Settings, F2 renames the selected connection, and a rename shows at once in Settings, the wizard list, the toolbar and Help without reloading.
- Preview : headings no longer clip the bottom of descenders such as g and y.
