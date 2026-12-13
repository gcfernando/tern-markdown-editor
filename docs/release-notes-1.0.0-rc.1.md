# Tern 1.0.0-rc.1

Unreleased pre-release.

## Added

- Complete editor shell: tabs, source/split/reading modes, workspace explorer, outline, backlinks / broken links, statistics, command palette, quick open, find/replace, workspace search.
- Native GFM preview with sanitized HTML, math, Mermaid (flowchart + sequence).
- Safe save pipeline, encoding/line-ending preservation, external-change detection with three-way merge, crash recovery.
- HTML, PDF, plain-text export.
- `tests\Tern.Security.Tests` (172 tests): path traversal / junction, link policy, XSS corpus, hostile inputs, state-file corruption, offline (no-network) assembly audit.
- Desktop dialog/flow tests (settings, About, encoding, export end-to-end, merge window, palette pixel test).
- `tests\Tern.Benchmarks` Stopwatch benchmark console; `scripts\publish.ps1`.
- Documentation set under `docs\`.

## Fixed

- Command palette input rendered black on hover/focus (Fluent `PART_BorderElement` template); now panel-coloured.
- **Security:** workspace file operations (create/rename/move/duplicate) checked containment lexically only, so a directory junction inside the workspace pointing outside allowed operations outside the root. Containment now resolves link targets; duplicating a directory link is rejected.
- **Robustness:** `AppSettings.Normalize` let NaN/infinity through `Math.Clamp`; non-finite values now fall back to defaults.
- Settings dialog numeric fields now clamp to valid ranges and settings are normalized after the dialog.

## Changed

- Version set to `1.0.0-rc.1` in `Directory.Build.props`.

## 2026-10-26 quality pass (still 1.0.0-rc.1)

- Integrated title bar, vector navigation/tree icons, reference-aligned Midnight colors and compact header handling.
- Added focus mode, keyboard pane cycling and a resizable read-only document reference pane.
- Added bounded local saved-text history with comparison and restoration into an unsaved copy.
- Wired single broken-link repair to the inspector as an undoable source edit.
- Moved preview model construction off the UI thread and rejected stale results; fixed workspace event subscription accumulation.
- Fixed file-drop routing and added a routed-event regression test. Explorer drag and drop remains unverified.
- Published ReadyToRun Windows binaries and built an unsigned MSIX with file-association declarations. Signing and installation remain open gates.
- Full automated regression: 1,628 passed, 0 failed, 0 skipped. Startup proxy measurements and qualifications are in docs/PERFORMANCE.md.

## 2026-10-26 writing desk redesign (still prerelease)

- Replaced the sidebar action strip with a Library Add menu and workspace card.
- Added workspace, folder-document and all-document close workflows, visible close buttons and context menus. Save/Discard/Cancel decisions protect unsaved work; closing never deletes files.
- Connected window close to the save decision workflow and persisted session paths before tabs are removed.
- Reworked toolbar hierarchy, canvas framing, Midnight/Paper themes, welcome/compact states, preview spacing and table-heading widths.
- Published the preceding File menu, file/folder creation, Windows STA startup and text-printing work as well.
- Fixed the Quick Open / Insert Link shortcut clash.
- Validation: 1,643 automated tests passed; native OS interaction acceptance remains open.
