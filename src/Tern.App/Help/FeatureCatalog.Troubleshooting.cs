namespace Tern.App.Help;

internal static class TroubleshootingCatalog
{
    public static FeatureHelp? FindProblem(IReadOnlyCollection<string> questionWords)
    {
        if (questionWords.Count == 0) return null;
        foreach (var (guide, phrases) in ProblemSearchTerms)
            if (phrases.Any(phrase => phrase.All(questionWords.Contains)))
                return guide;
        return null;
    }

    internal static readonly FeatureHelp[] ProblemGuides =
    [
        new("problem.diskConflict", "Changed on disk", "Troubleshooting",
            "Another program saved a different version while your note was open.", "Keep the affected tab open while you review both versions.", "",
            TutorialSteps: ["Open Session activity. If the document offers Compare…, choose it to see your unsaved text beside the disk version.",
                "To keep both, cancel the replacement and use Save As with a new filename.",
                "Reload replaces the editor text with the disk version. Keep mine replaces the disk version with your text."])
        { ExpectedResult = "Saving a separate copy lets you inspect both versions before choosing which to keep.", Troubleshooting = "If Compare is unavailable and you have edits you need, use Save As with a different filename first." },
        new("problem.lostDraft", "Lost unsaved edits", "Troubleshooting",
            "The recovery path depends on how the note closed.", "Identify whether Tern closed unexpectedly or you chose Don’t save.", "",
            TutorialSteps: ["After a crash, look for Review recovered work at startup. Compare the checkpoint with the disk file and restore the edits into an independent draft. Choose Ask later if you need more time.",
                "If you chose Don’t save, open File → Open Recent → Recently Discarded Drafts… and look for the seven-day copy.",
                "Private notes do not get these safety copies. For text you previously saved, check saved history."])
        { ExpectedResult = "Save a recovered draft under a distinct filename before replacing the original.", Troubleshooting = "If neither recovery list contains the text, check for a separately saved copy or backup." },
        new("problem.encoding", "Garbled text", "Troubleshooting",
            "If letters appear as strange characters or the file opens read-only with an encoding warning, check how Tern decoded the original bytes.", "Find the file whose characters look wrong. Keep its original bytes.", "",
            TutorialSteps: ["Use Reopen with Encoding and select the encoding used by the program that wrote the file. Try UTF-16LE if Tern suggests it.",
                "Inspect a line containing accents or other familiar characters.",
                "If the text still looks wrong, retain the original bytes and check the source encoding before saving a converted copy."])
        { ExpectedResult = "The reopened text should read correctly before you make edits.", Troubleshooting = "If no encoding produces readable text, check whether the file contains plain text in the program that created it." },
        new("problem.missingImage", "Image missing", "Troubleshooting",
            "Reading can report a missing file, blocked access, a failed download, or an unsupported image.", "Open the note in Reading or Split and read the message where the picture should appear.", "",
            TutorialSteps: ["For Image missing, choose Locate image… and select the intended file. Use Edit image source to inspect the Markdown path. For Image access blocked, choose Review image access… and check the location.",
                "For a failed download, check Offline mode and the remote-image setting before choosing Retry image.",
                "For an unsupported, corrupt or oversized image, link a smaller supported copy."])
        { ExpectedResult = "Check the picture in Reading and save any link edit you want to keep.", Troubleshooting = "If you moved the note, check the relative image path from its new folder. If you imported a URL, check Activity for missing assets." },
        new("problem.noResults", "Workspace search finds nothing", "Troubleshooting",
            "Quick Open searches names. Find in Workspace searches note contents in an indexed workspace.", "Choose the Library root containing the note you expect to find.", "",
            TutorialSteps: ["Check the selected Library root. A plain folder can be browsed by name. To enable content search for it, choose File → Folders and workspaces → Make Folder a Workspace… and confirm.",
                "Search for a word you can see in a note.",
                "Check case, whole-word and regex choices, then check skipped folders, workspace exclusions and ignore rules. If Tern reports stale coverage, use Rescan or Rebuild and retry."])
        { ExpectedResult = "Open a result to check the matching line in its source note.", Troubleshooting = "If the folder is already a workspace, confirm that you can open the missing note and that its parent folder is included in the scan." },
        new("problem.previewLimit", "Preview cut off", "Troubleshooting",
            "A long or deeply nested note can reach the preview budget even when the file opens successfully.", "Open the affected note in Source or Split.", "",
            TutorialSteps: ["Switch to Source and check whether the final paragraph is present. If Tern shows a truncation notice, keep the full original and copy the section you need into a smaller note.",
                "Preview the smaller note before exporting.",
                "Review the end of the exported file as export can also reach a rendering limit."])
        { ExpectedResult = "The last paragraph you intend to share should be present in the output.", Troubleshooting = "If Source also ends early, check a saved version or backup for the missing text before editing." },
        new("problem.unavailableTab", "Restored tab is read-only", "Troubleshooting",
            "A restored tab can keep its place when its file or drive is unavailable.", "Select the unavailable tab and check which file path it refers to.", "",
            TutorialSteps: ["Check the path, reconnect the drive or restore access to the file, then choose Load document in the tab.",
                "For an online-only file, Load document explicitly requests it.",
                "If the original was deleted, look in the Windows Recycle Bin or your backups."])
        { ExpectedResult = "The tab can display the document again once its file is readable.", Troubleshooting = "If Load document still fails, check whether Windows can read the original file at that path." }
    ];

    private static readonly (FeatureHelp Guide, string[][] Phrases)[] ProblemSearchTerms =
        ProblemGuides.Select(guide =>
        {
            string[] alternatives = guide.Id switch
            {
                "problem.diskConflict" => ["another program changed", "save conflict"],
                "problem.lostDraft" => ["recover unsaved draft", "crash lost work"],
                "problem.encoding" => ["strange characters", "wrong encoding"],
                "problem.missingImage" => ["picture disappeared", "image access blocked", "image download failed"],
                "problem.noResults" => ["workspace search empty", "workspace search no results"],
                "problem.previewLimit" => ["preview truncated", "preview incomplete"],
                "problem.unavailableTab" => ["restored tab unavailable"],
                _ => []
            };
            return (guide, alternatives.Prepend(guide.Name).Select(phrase => GuideQuery.Words(phrase)).ToArray());
        }).ToArray();
}
