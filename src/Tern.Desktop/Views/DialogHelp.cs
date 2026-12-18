using Avalonia.Controls;
using Avalonia.Media;

namespace Tern.Desktop.Views;

/// <summary>One "How it works" and "Tips" text set per screen, shared by the cards and the footer Tips button.</summary>
internal static class DialogHelp
{
    internal sealed record Entry(string[] Steps, string[] Tips);

    private static Entry E(string[] steps, string[] tips) => new(steps, tips);

    public static Entry For(DialogGuidance key) => key switch
    {
        DialogGuidance.About => E(["See the version, licences and notices.", "Close returns to your document."],
            ["Include the version number when you report a problem."]),
        DialogGuidance.Connections => E(
            ["Choose a service and fill in its details.", "Validate checks the connection without sending your notes.", "Save keeps it for Write with AI, Explore and Connect with MCP."],
            ["Secrets are stored in your system vault, never in a plain file.", "Offline mode blocks every connection until you turn it off."]),
        DialogGuidance.Export => E(["Pick a format and what to include.", "Review the options.", "Export writes a separate copy; your note stays unchanged."],
            ["Use Print preview to check page breaks before exporting a PDF."]),
        DialogGuidance.Help => E(["Search for a task or control name, or ask a question in Ask & learn."], ["Select Use offline guides only to keep questions on this device."]),
        DialogGuidance.History => E(["Choose a version if a list is shown.", "Check which versions are being compared and review the differences."], ["Use Open as copy when available to inspect older text separately."]),
        DialogGuidance.Image => E(["Choose an image file or address.", "Write a short description.", "Check the destination, then insert."],
            ["A description helps screen readers and shows if the image is missing."]),
        DialogGuidance.Link => E(["Type the text people will see.", "Enter the address.", "Check the exact destination, then insert."],
            ["Link to another note with a relative path so it keeps working if you move the folder."]),
        DialogGuidance.Table => E(["Count the header as one row.", "Choose columns and check the preview.", "Insert table replaces selected text or inserts at the cursor."], ["Choose three rows for a header and two rows of data."]),
        DialogGuidance.Create => E(["Choose a name.", "Choose where it goes.", "Create makes only the item shown."], ["Use short, clear names. You can rename later."]),
        DialogGuidance.AIReview => E(["Review the exact text and destination that will be sent.", "Send, then review the answer.", "Apply only what you accept."],
            ["Nothing changes in your note until you apply the result.", "One Undo reverts an applied result."]),
        DialogGuidance.ItemName => E(["Enter a valid name.", "Confirm to apply; Cancel leaves the item unchanged."], ["Avoid characters Windows does not allow, such as / \\ : * ? \" < > |."]),
        DialogGuidance.Metadata => E(["Edit the tags.", "Apply adds them to the document.", "Save the document separately."], ["Separate tags with a comma."]),
        DialogGuidance.Merge => E(["Review each conflict.", "Choose a version or edit the result and mark the conflict resolved.", "Check the whole result before choosing Accept merged text."],
            ["Cancel keeps your current edits untouched."]),
        DialogGuidance.Move => E(["Choose the destination folder.", "Move relocates the item; Cancel leaves it in place."], ["Tern offers to update links that point to the moved note."]),
        DialogGuidance.Print => E(["Choose pages and options.", "Check the preview.", "Print, or open the PDF in another reader."], ["Check the preview before printing to save paper."]),
        DialogGuidance.OpenUrl => E(["Paste the address.", "Open working copy uses the cache; Fetch latest asks the server.", "Save portable copy keeps the note and its images."],
            ["Only addresses you type are fetched. Offline mode blocks fetching."]),
        DialogGuidance.Confirmation => E(["Read the scope shown.", "Confirm to continue; Cancel changes nothing."], ["Tern never continues until you answer."]),
        DialogGuidance.Recovery => E(["Compare the recovered text with the file on disk.", "Restore as unsaved copy keeps the original."], ["Restoring never overwrites the file on disk."]),
        DialogGuidance.Reset => E(["Tick only the data you want reset.", "Your documents and open drafts are kept."], ["Settings and window layouts are separate choices."]),
        DialogGuidance.SaveFragments => E(["Inspect each interrupted save.", "Open or delete the fragments you no longer need."], ["Compare with the saved file before deleting."]),
        DialogGuidance.RenameLinks => E(["Review each proposed link change.", "Apply the ones you want.", "Keep links unchanged keeps the rename only."], ["You can untick any link you want to leave alone."]),
        DialogGuidance.Settings => E(["Pick a category on the left.", "Change the options.", "Apply saves; Cancel asks before discarding."],
            ["Default restores one option; Reset category restores the whole page.", "Tern remembers each screen's size and position."]),
        DialogGuidance.Shortcuts => E(["Choose Change or Add shortcut for a command.", "Press the new combination and review any conflict.", "Choose Save, then Apply if changes are pending."], ["If opened from Settings, choose Apply there to keep changes."]),
        DialogGuidance.Templates => E(["Choose a template.", "Tern creates a separate dated draft.", "Template files stay unchanged."], ["Edit a template in its own file, not in the draft."]),
        DialogGuidance.Explore => E(["Ask a question.", "Choose where to look.", "Review what is sent.", "Open the ranked files."], ["Name the topic, person or date you need."]),
        DialogGuidance.ConnectMcp => E(["Choose a trusted server and enter your question.", "Check the method, insertion and AI options.", "Review the destination and request before running it.", "Check the answer before choosing Close to insert or Copy and close to copy."],
            ["Name the thing you need: a customer, a ticket, a date.", "Pick a method yourself when you know which one fits."]),
        DialogGuidance.WriteWithAI => E(["Describe what to write or change.", "Choose the text to share and the connection.", "Generate for review, then apply only what you accept."],
            ["Select text in Source first to share only that part.", "Nothing changes in your note until you apply the result.", "One Undo reverts an applied result."]),
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    /// <summary>The Explore-style pair of collapsible cards: how the screen works, then tips.</summary>
    public static Control Cards(DialogGuidance key, string title)
    {
        var entry = For(key);
        return GuideParts.Vertical(
            Card("How " + title + " works", [.. entry.Steps.Select((step, i) => GuideParts.Body($"{i + 1}  {step}"))]),
            Card("Tips", [.. entry.Tips.Select(tip => GuideParts.Body("• " + tip))]));
    }

    private static Border Card(string header, Control[] lines)
    {
        var details = GuideParts.Details(header, GuideParts.Vertical(lines));
        details.HeaderTemplate = null;
        details.Header = new TextBlock { Text = header, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        return GuideParts.Card(details);
    }

    /// <summary>Compact content for the footer Tips flyout.</summary>
    public static Control Flyout(DialogGuidance key)
    {
        var entry = For(key);
        var lines = new List<Control> { GuideParts.Body("How it works") };
        ((TextBlock)lines[0]).FontWeight = FontWeight.SemiBold;
        lines.AddRange(entry.Steps.Select((step, i) => (Control)GuideParts.Body($"{i + 1}  {step}")));
        var tips = GuideParts.Body("Tips"); tips.FontWeight = FontWeight.SemiBold; lines.Add(tips);
        lines.AddRange(entry.Tips.Select(tip => (Control)GuideParts.Body("• " + tip)));
        var panel = GuideParts.Vertical([.. lines]);
        panel.MaxWidth = GuideParts.Scaled(420);
        return panel;
    }
}
