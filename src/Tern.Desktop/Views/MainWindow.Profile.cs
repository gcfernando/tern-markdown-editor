using Avalonia.Automation;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Tern.App.Documents;
using Tern.App.Presentation;
using Tern.Markdown;
using Tern.Rendering.Preview;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private static PickerItem[] ProfileRows(MarkdownProfile current)
    {
        PickerItem Row(MarkdownProfile profile, string title, string detail) =>
            new(title, detail, current == profile ? "✓ Current" : "", profile);
        return [
            Row(MarkdownProfile.CommonMark, "Basic · CommonMark", "Everyday notes with headings, lists, links, images and code."),
            Row(MarkdownProfile.Gfm, "GitHub Markdown · GFM", "Adds tables, checklists, automatic links and strikethrough."),
            Row(MarkdownProfile.Extended, "Extended Markdown", "Adds mathematics, footnotes, definitions and alerts.")
        ];
    }

    private async void ConfigureProfileComparison(DocumentTab tab, QuickPicker picker)
    {
        var list = picker.Results;
        list.SelectedIndex = (int)tab.Profile;
        var recommendation = GuideParts.Body("Checking features in this document…");
        var feature = new ComboBox { PlaceholderText = "Compare a feature", MinWidth = 160 };
        var compare = new Button { Content = "Compare all", IsEnabled = false };
        AutomationProperties.SetName(feature, "Compare features in this document");
        var support = GuideParts.Caption("");
        var preview = new Tern.PreviewView.PreviewView { UseFullWidth = true, Height = 140 };
        AutomationProperties.SetName(preview, "Selected Markdown style preview");
        var message = GuideParts.Caption("Only the preview changes. Apply to use this style for this document.");
        picker.Footer(recommendation);
        picker.Footer(new WrapPanel { ItemSpacing = 12, LineSpacing = 4, Children =
        {
            new TextBlock { Text = "Compare features", VerticalAlignment = VerticalAlignment.Center }, feature, compare
        }});
        picker.Footer(support);
        picker.Footer(preview);
        picker.Footer(message);
        picker.Confirm("Apply style", searchable: false);

        var revision = tab.Session.Revision;
        if (tab.IsAnalysisDeferred)
        {
            recommendation.Text = "Analysis is paused for this large note. Run full analysis to compare features.";
            preview.IsVisible = feature.IsVisible = compare.IsVisible = false;
            return;
        }
        var source = tab.CurrentText;
        var lifetime = new CancellationTokenSource();
        CancellationTokenSource? rendering = null;
        picker.DetachedFromVisualTree += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
        bool Current() => ReferenceEquals(_picker, picker) && ReferenceEquals(tab, _shown) && tab.Session.IsCurrent(revision);
        async void Render()
        {
            rendering?.Cancel();
            if (!Current() || list.SelectedItem is not PickerItem { Payload: MarkdownProfile profile }) return;
            var selected = feature.SelectedItem as ProfileFeature;
            if (selected is not null)
            {
                var supported = selected.Minimum switch
                {
                    MarkdownProfile.CommonMark => "Basic, GitHub and Extended",
                    MarkdownProfile.Gfm => "GitHub and Extended",
                    _ => "Extended only"
                };
                var location = selected.FirstLine is int line ? $"First match on line {line}." : "No matches in this document.";
                support.Text = $"{location} Supported by {supported}.";
                message.Text = profile < selected.Minimum
                    ? $"This style does not support {selected.Name.ToLowerInvariant()}. Choose {selected.Minimum.DisplayName()} to preview this feature."
                    : "Apply changes the style for this document. Your source text stays unchanged.";
            }
            preview.Document = null;
            using var work = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            rendering = work;
            try
            {
                var document = await Task.Run(() => PreviewBuilder.Build(source, new PreviewOptions
                {
                    Profile = profile, MaxBuildTime = TimeSpan.FromSeconds(2),
                    Resolver = new() { AllowDataImages = false, ImageExtensions = new HashSet<string>() }
                }, null, work.Token), work.Token);
                if (work.IsCancellationRequested || !Current()) return;
                preview.Document = document;
                preview.UpdateLayout();
                preview.ScrollToSourceLine(selected?.FirstLine ?? 1);
            }
            catch (OperationCanceledException) when (work.IsCancellationRequested) { }
            catch (Exception ex) { if (Current()) message.Text = "Preview unavailable. " + _shell.PlainProblem(ex); }
            finally { if (rendering == work) rendering = null; }
        }

        try
        {
            var token = lifetime.Token;
            var features = await Task.Run(() => ProfileComparison.Inspect(source, token), token);
            if (!Current()) return;
            var matches = features.Where(f => f.Count > 0).OrderByDescending(f => f.Minimum).ThenBy(f => f.FirstLine).ToArray();
            var best = matches.FirstOrDefault()?.Minimum ?? MarkdownProfile.CommonMark;
            recommendation.Text = matches.Length == 0 ? "Basic Markdown is enough for plain text."
                : $"Recommended for this document — {best.DisplayName()}. Found " +
                    string.Join(", ", matches.Take(4).Select(f => f.ToString())) + ".";
            feature.ItemsSource = features.OrderByDescending(f => f.Count > 0).ToArray();
            list.SelectionChanged += (_, _) => Render();
            feature.SelectionChanged += (_, _) => Render();
            compare.Flyout = ComparisonTable(features, selected =>
            {
                if (Equals(feature.SelectedItem, selected)) Render();
                else feature.SelectedItem = selected;
            });
            compare.IsEnabled = true;
            Render();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) { if (Current()) recommendation.Text = "Feature comparison unavailable. " + _shell.PlainProblem(ex); }
    }

    private static Flyout ComparisonTable(IReadOnlyList<ProfileFeature> features, Action<ProfileFeature> select)
    {
        var table = new Grid { ColumnDefinitions = new("*,Auto,Auto,Auto,Auto"), ColumnSpacing = 12 };
        var flyout = new Flyout { Content = new ScrollViewer
        {
            Content = table, MaxHeight = 380, MaxWidth = 560,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        }};
        void Cell(Control control, int column)
        {
            Grid.SetRow(control, table.RowDefinitions.Count - 1);
            Grid.SetColumn(control, column);
            control.VerticalAlignment = VerticalAlignment.Center;
            table.Children.Add(control);
        }
        table.RowDefinitions.Add(new(GridLength.Auto));
        var titles = new[] { "Select a feature", "Found", "Basic", "GitHub", "Extended" };
        for (var i = 0; i < titles.Length; i++) Cell(GuideParts.Caption(titles[i]), i);
        foreach (var feature in features)
        {
            table.RowDefinitions.Add(new(GridLength.Auto));
            var button = new Button { Content = feature.Name, Classes = { "flat" } };
            var supported = new List<string>();
            foreach (var profile in Enum.GetValues<MarkdownProfile>())
            {
                var available = profile >= feature.Minimum;
                if (available) supported.Add(titles[(int)profile + 2]);
                Cell(new TextBlock { Text = available ? "✓" : "—", HorizontalAlignment = HorizontalAlignment.Center }, (int)profile + 2);
            }
            AutomationProperties.SetName(button, $"{feature.Name}, {feature.Count} found. Supported by {string.Join(", ", supported)}.");
            button.Click += (_, _) => { flyout.Hide(); select(feature); };
            Cell(button, 0);
            Cell(GuideParts.Body(feature.Count.ToString(System.Globalization.CultureInfo.CurrentCulture)), 1);
        }
        return flyout;
    }
}
