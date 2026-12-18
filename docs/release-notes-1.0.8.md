# Tern 1.0.8

**Unreleased**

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
