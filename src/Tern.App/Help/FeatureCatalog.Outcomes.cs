namespace Tern.App.Help;

public static partial class FeatureCatalog
{
    // Older tutorials and subtopics store their instructions separately from command guides.
    private static FeatureHelp WithOutcome(FeatureHelp feature)
    {
        if (feature.ExpectedResult is not null && feature.Troubleshooting is not null) return feature;
        var (result, fix) = feature.Id switch
        {
            "ai.accountAccess" => (
                "The connection validates with an API credential that the chosen service accepts.",
                "Check the API account, billing access and model permissions separately from a ChatGPT sign-in."),
            "ai.claude" => (
                "The saved connection uses the selected Anthropic model.",
                "Check the Messages endpoint, API key and exact model name. Keep the key out of your question."),
            "ai.copilot" => (
                "The saved Copilot connection is available in Write with AI. Review generated text before applying it.",
                "Check the CLI path, account entitlement and token permissions. A successful website sign-in alone does not validate the CLI."),
            "ai.guidedSetup" or "tutorial.1.0.6.1" => (
                "After validation and saving, the named service appears in the saved connection list.",
                "Return to the first step showing an error. Verify the protocol, endpoint and available model before retrying."),
            "ai.privacy" => (
                "The displayed scope and destination match the content you are willing to share.",
                "Cancel before submitting if the scope includes private material. Turn on Offline to restrict network access."),
            "ai.sendCharacters" => (
                "The connection review shows the intended model choices and reasoning setting.",
                "Try Provider default if the service rejects a custom value. Confirm the selected models support that choice."),
            "ai.markdownActions" or "tutorial.1.0.6.0" => (
                "A suggestion appears for review. The note changes when you apply the chosen edit.",
                "Select editable text in Source and check the active writing connection. Undo an unwanted insertion before saving."),
            "ai.mcp" => (
                "The server is saved and its eligible methods can be reviewed before a call.",
                "Check the server address or local command and its authentication. A connected server might expose no eligible methods."),
            "ai.ollama" => (
                "Model discovery or connection validation reports the local server’s response.",
                "Check that the server is running, the address is reachable and the requested model is installed."),
            "ai.openaiCompatible" => (
                "Validation checks the configured chat endpoint with the selected model.",
                "Check the full endpoint path and protocol. A model-list address cannot replace a generation endpoint."),
            "ai.review" => (
                "Validation reports a result before you save the connection.",
                "Check the destination, credential and model in the failed step. Validation requests can incur usage."),
            "ai.profiles" => (
                "The saved connection list reflects the confirmed change.",
                "If you removed an active connection, select another writer. Revoke a compromised credential with its provider."),
            "ai.relatedNotes" => (
                "Only the links you accept are inserted in the open note.",
                "Verify that your active note belongs to an indexed workspace. Check the proposed target before saving."),
            "ai.workflow" => (
                "You can review a generated suggestion or continue editing locally.",
                "Check the selected writer and Offline setting if generation is unavailable. You can keep editing without a connection."),
            "editor.encoding" or "tutorial.1.0.5.4" => (
                "The encoding and line ending indicators reflect the selected format. Inspect the saved copy for unexpected characters.",
                "If the preview is garbled, cancel and try a different decoding of the original bytes before writing."),
            "editor.lineEndings" => (
                "The selected line break convention is shown in the status bar and used on save.",
                "If the indicator cannot be changed, check write access. Verify you changed the current document instead of the default for new files."),
            "editor.drop" => (
                "A dropped note opens in Tern or a supported picture creates an image link in the writing pane.",
                "Check the drop target and file type. Save a new note before choosing a relative image destination."),
            "editor.scrollbars" or "editor.panes" => (
                "The panes show the requested amount of text and scroll independently when synchronization is off.",
                "Choose Split to see both panes. Widen the window if the divider has reached its limit."),
            "editor.practice" => (
                "The sample opens in its own draft and the formatted result appears in Split.",
                "For tables and tasks, select GitHub or Extended in the status bar and choose Apply style."),
            "export.text" => (
                "The selected destination contains a separate plain-text copy.",
                "Check export warnings for omitted formatting or unsupported content. Keep the Markdown original for future edits."),
            "file.renameLinks" => (
                "Reviewed links point to the renamed target. Check the affected notes after saving.",
                "If an affected file changed during review, inspect the latest contents and retry only the remaining links."),
            "conflict.choices" or "conflict.merge" => (
                "The merged text reflects your decisions for each difference. Review it before saving.",
                "Use Previous conflict and Next conflict to locate unresolved text. Preserve a separate copy before replacing anything."),
            "help.deleteNote" => (
                "The selected item leaves its original location after a confirmed removal.",
                "Check Activity and the Windows Recycle Bin. If you only wanted to remove a reference, use the Library removal action."),
            "performance.largeNotes" => (
                "The note stays editable while eligible background analysis runs.",
                "Stop typing briefly and use Run full document analysis when offered. Check Activity for failures."),
            "search.case" => (
                "Only matches with the requested capitalization are highlighted.",
                "Clear Match case for mixed capitalization. Check the Whole word and regular expression options too."),
            "search.navigation" or "tutorial.1.0.4.0" => (
                "The active match changes and the corresponding text is revealed.",
                "Check that the correct document is active. Clear filters and try a shorter literal phrase."),
            "search.regex" => (
                "The highlighted text matches your expression.",
                "Check the pattern error. Turn off regular expressions to search punctuation literally."),
            "search.replaceAll" => (
                "All matching text in the current document changes. Inspect the replacements before saving.",
                "Check the scope and match count. Use Edit → Undo immediately if the replacement was too broad."),
            "search.replaceOne" => (
                "The selected match changes in the editor. Save to keep the edit.",
                "Use Show in Source and verify the file is writable. Use Edit → Undo for a wrong replacement."),
            "search.word" => (
                "Matches occur at word boundaries.",
                "Turn off Whole word to match part of a longer word. Check capitalization if results are still missing."),
            "help.offline" or "tutorial.1.0.5.7" => (
                "Find guide steps returns installed information without sending a provider request.",
                "If the button says Send question, check Use offline guides only before submitting."),
            "help.windowSize" => (
                "The Help window resizes independently of the editor.",
                "Use Restore Down before dragging the edges. On a smaller display scroll the instructions to reach all steps."),
            "help.messages" => (
                "Session activity shows the selected message category with the latest activity first.",
                "Choose All if a filter hides the entry. Dismissed cards no longer appear."),
            "help.shortcuts" => (
                "The new combination appears beside the command. From Settings, finish with Apply.",
                "Review any conflict before moving a key. Choose Cancel to keep both current assignments or Undo after saving."),
            "help.displayScale" => (
                "Interface labels resize while document text follows the selected scaling preferences.",
                "Adjust editor and preview text sizes separately if only the writing appears too small."),
            "help.markdown" => (
                "In Split, writing marks remain editable on the left and their formatting appears on the right.",
                "Check spaces after heading and list markers. Tables and checklists need GitHub or Extended."),
            "inspector.brokenLinks" or "library.brokenLinks" => (
                "The link resolves after its target or source path is corrected.",
                "Verify the destination still exists and the note is writable. Save the repair and let the workspace refresh."),
            "inspector.info" => (
                "Details displays statistics for the active note.",
                "Check the active tab and wait for analysis after editing a long note."),
            "inspector.outline" => (
                "Selecting a heading reveals its section.",
                "Use a real Markdown heading such as # Plans with a space after the marker. Check that it is outside a code block."),
            "inspector.tags" or "tutorial.1.0.5.1" => (
                "Details shows the updated tags. Save to keep metadata edits.",
                "Review complex metadata directly in Source. Avoid deleting unrelated front matter."),
            "inspector.history" => (
                "The selected Git revision opens read-only without replacing the current text.",
                "This requires a tracked file with committed history. For unsaved edits check recovery options separately."),
            "inspector.links" => (
                "Filtering narrows the visible outgoing links for the active note.",
                "Clear the filter and check the Markdown target. For incoming references use Backlinks in the Library."),
            "library.files" => (
                "The Library lists the selected folder or workspace contents.",
                "Expand its section, check exclusions and rescan if files were added outside Tern."),
            "library.backlinks" => (
                "Matching results identify notes linking to the selected document.",
                "Save the target inside the workspace and wait for indexing. Verify the incoming link resolves to that file."),
            "library.shortcuts" => (
                "The Library shortcut rows expand or collapse without closing the project.",
                "Expand the Library first. Widen the panel if its labels are hard to read."),
            "library.missing" => (
                "An accessible file opens again, or the stale reference disappears from the list.",
                "Check drive availability, permissions and the file location before removing the reference."),
            "library.recent" => (
                "The chosen document opens in a tab.",
                "If the path has changed, open the current location. For an online entry check the cached copy and network access."),
            "library.search" => (
                "You can revisit results and open the matching source location.",
                "Run a workspace search first and check the selected root, exclusions and indexing."),
            "library.tasks" => (
                "The task state changes and the Open and Done filters reflect the update.",
                "Choose All to see completed items. Save changes and check the active workspace and index."),
            "help.tableColumns" => (
                "The new column appears on the chosen side of the current cell.",
                "Place the cursor inside a recognized table in Source. Check the header separator and Markdown style."),
            "editor.fencedCode" => (
                "Reading displays the block as code and preserves its line breaks.",
                "Use matching opening and closing fences on separate lines. Check the selected language if highlighting differs."),
            "recovery.restore" or "recovery.review" => (
                "Restored text is available for inspection in a separate draft.",
                "If there is no checkpoint, check Recently Discarded Drafts and backups. Private documents do not create recovery copies."),
            "reset.remoteCache" => (
                "A later online opening may require a new download.",
                "Confirm you have independent copies before clearing the cache. To fetch again check Offline mode."),
            "reset.preferences" => (
                "Preferences and shortcut assignments return to their defaults.",
                "Review changed shortcuts in Keyboard Shortcuts. Reapply any custom bindings you still need."),
            "reset.history" => (
                "Cleared recent references disappear while original files remain on disk.",
                "Open a file from its location to add it back. Check the selected reset category if entries remain."),
            "reset.index" => (
                "The affected index must be rebuilt from the workspace files.",
                "Allow indexing to finish before searching. Check the root and exclusions if results remain empty."),
            "reset.session" => (
                "The stored startup list is cleared. Existing files remain available.",
                "If a later session repopulates the list, review session restoration in Settings."),
            "tutorial.1.0.4.3" => (
                "Help shows installed steps or a clear explanation of the connection problem.",
                "Use offline guides for an immediate answer. Check the connection in Settings before trying a new provider request."),
            "tutorial.1.0.6.3" => (
                "The selected theme changes the colors of the interface.",
                "Choose Follow System to match Windows or select the previous theme to restore it."),
            "tutorial.1.0.4.1" => (
                "The exported copy opens separately from the Markdown document.",
                "Check the output folder, write access and export warnings before trying again."),
            "tutorial.1.0.5.2" => (
                "The link appears in Source and can be inspected in Reading.",
                "Verify the destination, the saved note’s location for relative paths and the exact heading."),
            "tutorial.1.0.5.6" => (
                "Windows offers the installed or registered copy of Tern for Markdown files.",
                "Check the registered executable path after moving a portable copy. Use Windows Default apps for double-click behavior."),
            "tutorial.1.0.5.5" or "tutorial.1.0.4.2" => (
                "The selected pages appear in the requested print output.",
                "Check the valid page range and printer settings. Reopen Print Preview if the document has changed."),
            "tutorial.1.0.5.3" => (
                "A Markdown image link appears and the local picture loads in Reading.",
                "Check the saved note folder, supported image format and access to the picture. Keep the assets with the note."),
            "tutorial.1.0.6.2" => (
                "The chosen starter produces a draft you can adapt to your project.",
                "Check the chosen template and replace sample values before saving or sharing any instructions."),
            "tutorial.1.0.5.0" => (
                "The selected template opens as a new document.",
                "Clear the template search to see the full list. Save the new document with its own filename."),
            "tutorial.1.0.6.4" => (
                "Reading reflects the selected width, scrolling and HTML options.",
                "Use Split for linked scrolling. If browser layout fails, retry it or return to built-in Reading."),
            "workspace.closeAllHelp" => (
                "The project roots close after any required save decisions.",
                "If a save fails, protect the unsaved work and resolve the error before trying again."),
            "workspace.newRoot" => (
                "The newly created folder appears as a workspace in the Library.",
                "Check that the parent folder is writable and the intended name is available."),
            "workspace.multiple" or "workspace.switch" => (
                "The active Library section determines the workspace used for search and links.",
                "Check which section is selected and wait for its index before relying on search results."),
            "workspace.standalone" => (
                "The note opens and saves without creating a workspace.",
                "Use a writable folder for Save As. Workspace search and relationships require opening a workspace separately."),
            "workspace.purpose" => (
                "A workspace adds search, task and link tools for a project folder.",
                "If those tools are disabled, check whether you opened a plain folder and use Make Folder a Workspace if appropriate."),
            "workspace.exclusions" => (
                "Excluded paths are omitted from eligible workspace indexing.",
                "Check the pattern and root in .ternignore or Settings. Rescan the section after changing exclusions."),
            _ => (feature.ExpectedResult, feature.Troubleshooting)
        };
        return feature with { ExpectedResult = feature.ExpectedResult ?? result, Troubleshooting = feature.Troubleshooting ?? fix };
    }
}
