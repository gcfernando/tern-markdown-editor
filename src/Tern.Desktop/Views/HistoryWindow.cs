using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Tern.Desktop.Services;
using Tern.Recovery;

namespace Tern.Desktop.Views;

/// <summary>What the user chose in the history window: open the version as a copy, or replace the contents of an open document (undoable).</summary>
public sealed record HistoryChoice(string Text, bool ReplaceOpenDocument);

/// <summary>Compare saved source against the current buffer; restore opens an unsaved copy or, on request, replaces the open document undoably.</summary>
public sealed class HistoryWindow : Window
{
    public HistoryWindow(string name, IReadOnlyList<DocumentVersion> versions, string currentText, IReadOnlyList<DamagedVersion>? damaged = null, string? replaceLabel = null,
        long byteBudget = DocumentHistoryStore.DefaultByteBudget)
    {
        damaged ??= [];
        var empty = versions.Count == 0 && damaged.Count == 0;
        DialogParts.Setup(this, "Version history — " + name, empty ? 560 : 1020, empty ? 350 : 620, DialogGuidance.History,
            sizeFamily: empty ? null : DialogSizeFamily.History);
        CanMaximize = !empty;
        MinWidth = empty ? 360 : 700;
        MinHeight = empty ? 280 : 450;
        var cancel = new Button { Content = "Close", IsCancel = true };
        cancel.Click += (_, _) => Close((HistoryChoice?)null);
        var title = GuideParts.Vertical(GuideParts.Title("Version history"), GuideParts.Caption(name));
        title.Children.Add(GuideParts.Caption(
            $"History budget: {byteBudget / (1024 * 1024)} MiB per document. Up to 30 versions from the last hour, then hourly, daily and weekly versions within this budget. Large documents keep fewer versions; history is unavailable when one stored version exceeds the budget. Increase Version history size in Settings. Recovery checkpoints are separate."));
        if (empty)
        {
            var guidance = GuideParts.Card(GuideParts.Vertical(
                GuideParts.Body("No earlier versions yet"),
                GuideParts.Body("Tern keeps the version already on disk the first time you save over it, and a version after every save. Save this file in Tern, then return here."),
                GuideParts.Caption("Edit the file → Save in Tern → Open History")));
            Content = GuideParts.Frame(title, new ScrollViewer { Content = guidance }, GuideParts.Actions(cancel));
            return;
        }

        var items = versions.Cast<object>().Concat(damaged).OrderByDescending(item => item is DocumentVersion v ? v.SavedAtUtc : ((DamagedVersion)item).SavedAtUtc ?? DateTime.MinValue).ToList();
        var list = new ListBox
        {
            ItemsSource = items,
            ItemTemplate = new FuncDataTemplate<object>((item, _) =>
            {
                if (item is DamagedVersion bad)
                {
                    var when = bad.SavedAtUtc?.ToLocalTime();
                    var line = GuideParts.Body((when?.ToString("d", System.Globalization.CultureInfo.CurrentCulture) ?? "Unknown date") + " (unreadable)");
                    line.Opacity = 0.6;
                    return GuideParts.Vertical(line, GuideParts.Caption(bad.Reason));
                }
                var version = (DocumentVersion)item!;
                var saved = version.SavedAtUtc.ToLocalTime();
                var date = GuideParts.Body(saved.ToString("d", System.Globalization.CultureInfo.CurrentCulture));
                date.FontWeight = FontWeight.SemiBold;
                return version.Label is { Length: > 0 } label
                    ? GuideParts.Vertical(date, GuideParts.Caption(saved.ToString("t", System.Globalization.CultureInfo.CurrentCulture)), GuideParts.Caption(label))
                    : GuideParts.Vertical(date, GuideParts.Caption(saved.ToString("t", System.Globalization.CultureInfo.CurrentCulture)));
            })
        };
        var diff = new DiffView("Saved version", "Current draft");
        var restore = new Button { Content = "Open as copy", IsEnabled = false, Classes = { "accent" } };
        var replace = new Button { Content = replaceLabel ?? "Replace current document", IsEnabled = false, IsVisible = replaceLabel is not null };
        AutomationProperties.SetName(list, "Saved document versions");
        AutomationProperties.SetName(restore, "Open selected version as unsaved copy");
        AutomationProperties.SetName(replace, "Replace the open document with the selected version; Undo brings the text back");
        list.SelectionChanged += (_, _) =>
        {
            diff.Show(list.SelectedItem is DocumentVersion v ? v.Text : null, currentText,
                list.SelectedItem is DamagedVersion ? "This saved version is damaged and cannot be shown or restored. Your current file is unaffected." : null);
            restore.IsEnabled = replace.IsEnabled = list.SelectedItem is DocumentVersion;
            diff.LeftLabel = list.SelectedItem is DocumentVersion selected
                ? $"Saved version · {selected.SavedAtUtc.ToLocalTime():g}" : "Saved version";
        };
        restore.Click += (_, _) =>
        {
            if (list.SelectedItem is DocumentVersion selected) Close(new HistoryChoice(selected.Text, false));
        };
        replace.Click += (_, _) =>
        {
            if (list.SelectedItem is DocumentVersion selected) Close(new HistoryChoice(selected.Text, true));
        };
        title.Children.Add(GuideParts.Body("Choose a saved version to compare it with your current draft. Open as copy keeps everything as it is in a separate unsaved tab."
            + (replaceLabel is null ? string.Empty : $" {replaceLabel} puts the version into the open document as one edit you can Undo.")));
        if (damaged.Count > 0)
            title.Children.Add(GuideParts.Caption($"{damaged.Count} damaged version{(damaged.Count == 1 ? " was" : "s were")} set aside and cannot be restored."));
        var panes = new Grid { ColumnDefinitions = new ColumnDefinitions("155,*"), [!Grid.ColumnSpacingProperty] = GuideParts.Space(12).ToBinding() };
        panes.Children.Add(LabeledSource(new TextBlock { Text = "Saved versions", FontWeight = FontWeight.SemiBold }, list));
        Grid.SetColumn(diff, 1);
        panes.Children.Add(diff);
        title.Children.Add(GuideParts.Caption(replaceLabel is null ? "Opening a copy leaves your current draft and saved file untouched."
            : "Opening a copy leaves your draft and file untouched. Replacing changes only the open document until you save, and Undo reverses it."));
        Content = GuideParts.Frame(title, panes, GuideParts.Actions(restore, cancel, replace));
        list.SelectedIndex = 0;
    }

    private static Grid LabeledSource(TextBlock label, Control source)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), [!Grid.RowSpacingProperty] = GuideParts.Space(8).ToBinding() };
        grid.Children.Add(label);
        Grid.SetRow(source, 1);
        grid.Children.Add(source);
        return grid;
    }
}
