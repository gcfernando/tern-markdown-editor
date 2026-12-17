using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

/// <summary>Chooses the destination folder for moving a document or folder inside its workspace.</summary>
public sealed class MoveToWindow : Window
{
    private sealed record Choice(string Path, string Label)
    {
        public override string ToString() => Label;
    }

    public MoveToWindow(string itemName, string workspaceRoot, IReadOnlyList<string> destinations)
    {
        DialogParts.Setup(this, "Move " + itemName, 520, 460, DialogGuidance.Move, sizeFamily: DialogSizeFamily.MoveTo);
        var list = new ListBox
        {
            ItemsSource = destinations.Select(d => new Choice(d, Label(workspaceRoot, d))).ToList(),

        };
        Avalonia.Automation.AutomationProperties.SetName(list, "Destination folder");
        var move = new Button { Content = "Move", IsDefault = true, IsEnabled = false };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        list.SelectionChanged += (_, _) => move.IsEnabled = list.SelectedItem is Choice;
        list.DoubleTapped += (_, e) => { if (IsOnItem(e.Source) && list.SelectedItem is Choice c) Close(c.Path); };
        move.Click += (_, _) => { if (list.SelectedItem is Choice c) Close(c.Path); };
        cancel.Click += (_, _) => Close((string?)null);
        var empty = new TextBlock
        {
            Text = "There is no other folder in this workspace to move it to.",
            IsVisible = destinations.Count == 0,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };
        var search = new TextBox { PlaceholderText = "Find a destination folder…" };
        Avalonia.Automation.AutomationProperties.SetName(search, "Find a destination folder");
        var choices = list.ItemsSource!.Cast<Choice>().ToArray();
        search.TextChanged += (_, _) =>
        {
            var matches = choices.Where(folder => folder.Label.Contains(search.Text?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)).ToArray();
            list.ItemsSource = matches;
            empty.Text = "No matching destination folders.";
            empty.IsVisible = matches.Length == 0;
        };
        var header = GuideParts.Vertical(GuideParts.Title("Choose destination"), GuideParts.Caption(itemName), search);
        Content = GuideParts.Frame(header, new Grid { Children = { list, empty } }, GuideParts.Actions(move, cancel));
        Opened += (_, _) => list.Focus();
    }

    /// <summary>A double-click on empty list space or the scrollbar must not move the file to the last selected folder.</summary>
    internal static bool IsOnItem(object? source) => source is Visual visual && visual.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null;

    private static string Label(string root, string folder)
    {
        var relative = Path.GetRelativePath(root, folder);
        return relative == "." ? "Workspace root" : relative;
    }
}
