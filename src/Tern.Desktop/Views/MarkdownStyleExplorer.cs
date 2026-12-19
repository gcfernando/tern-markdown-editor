using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tern.Desktop.Themes;
using Tern.Markdown;
using Tern.Rendering.Preview;
using PreviewPane = Tern.PreviewView.PreviewView;

namespace Tern.Desktop.Views;

internal enum ExplorerAction { Cancel, Back, Apply, GoToLine }

internal sealed class MarkdownStyleExplorer : Window
{
    private enum Filter { All, Used, Differences, Unsupported }
    private static readonly string[] Names = ["Basic", "GitHub", "Extended"];
    private static readonly string[] Groups = ["Everyday writing", "GitHub features", "Extended features"];
    private static readonly string[] Uses = ["CommonMark · Everyday notes", "GFM · Technical writing", "Advanced documents"];
    private readonly string _source;
    private readonly IReadOnlyList<ProfileFeature> _features;
    private readonly ProfileFeature[] _used;
    private readonly MarkdownProfile _current;
    private readonly MarkdownProfile? _best;
    private readonly Button[] _cards = new Button[3];
    private readonly Button[] _headers = new Button[3];
    private readonly PreviewPane[] _panes = new PreviewPane[3];
    private readonly Dictionary<Filter, Button> _filters = new();
    private readonly Dictionary<ProfileFeature, Button> _rows = new();
    private readonly StackPanel _matrix = new();
    private readonly TextBlock _detail = GuideParts.Body("");
    private readonly TextBlock _warning = GuideParts.Body("");
    private readonly Button _apply = new() { Classes = { "accent" } };
    private readonly Button _mode;
    private readonly Button _jump;
    private readonly Button _recommend;
    private Filter _filter;
    private bool _example;
    private CancellationTokenSource? _work;
    private PreviewDocument[]? _documents;
    internal MarkdownProfile Selected { get; private set; }
    internal ProfileFeature Feature { get; private set; }

    internal MarkdownStyleExplorer(string name, string source, IReadOnlyList<ProfileFeature> features,
        MarkdownProfile current, MarkdownProfile selected, ProfileFeature? feature)
    {
        DialogParts.Setup(this, "Markdown Style Explorer · " + name, 1100, 890, default, guidance: false);
        _source = source;
        _features = features;
        _used = features.Where(f => f.Count > 0).OrderByDescending(f => f.Minimum).ThenBy(f => f.FirstLine).ToArray();
        _best = _used.FirstOrDefault()?.Minimum;
        _current = current;
        Selected = selected;
        Feature = feature ?? _used.FirstOrDefault() ?? features.First(f => f.Name == "Tables");
        _filter = feature?.Minimum == MarkdownProfile.CommonMark && feature.Count == 0 ? Filter.All
            : Feature.Count > 0 ? Filter.Used : Filter.Differences;
        var intro = _best is { } best
            ? $"Recommended for this note • {Names[(int)best]} supports all detected features, including " +
                string.Join(", ", _used.Where(f => f.Minimum == best).Take(3).Select(f => f.Name.ToLowerInvariant())) + "."
            : "All three styles support plain text. Select a feature to compare examples without editing your note.";
        _recommend = ActionButton("Use recommendation", () => Choose(_best!.Value));
        var heading = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_recommend, Dock.Right);
        heading.Children.Add(_recommend);
        heading.Children.Add(GuideParts.Vertical(GuideParts.Title("Compare Markdown styles"), GuideParts.Body(intro)));

        var cards = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 10 };
        var panes = new Grid { ColumnDefinitions = new("*,*,*"), ColumnSpacing = 10 };
        var header = MatrixLine();
        Place(header, Strong("Feature"), 0);
        if (_used.Length > 0) Place(header, Center("Found"), 1);
        foreach (var style in Enum.GetValues<MarkdownProfile>())
        {
            int i = (int)style;
            var card = _cards[i] = ActionButton("", () => Choose(style));
            card.HorizontalAlignment = card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            card.Padding = new Thickness(14, 9);
            card.CornerRadius = new CornerRadius(10);
            Place(cards, card, i);
            var title = _headers[i] = ActionButton(Names[i], () => Choose(style));
            title.Padding = new Thickness(2);
            title.Content = Strong(Names[i]);
            AutomationProperties.SetName(title, "Select " + Names[i]);
            title.Classes.Add("flat");
            title.HorizontalAlignment = HorizontalAlignment.Stretch;
            title.HorizontalContentAlignment = HorizontalAlignment.Center;
            Place(header, title, i + 2);
            var pane = _panes[i] = new PreviewPane { UseFullWidth = true, Height = GuideParts.Scaled(125) };
            AutomationProperties.SetName(pane, Names[i] + " preview");
            var frame = GuideParts.Card(GuideParts.Vertical(Strong(Names[i]), pane));
            frame.Padding = new Thickness(10, 6);
            Place(panes, frame, i);
        }

        var filters = GuideParts.ButtonRow();
        filters.HorizontalAlignment = HorizontalAlignment.Left;
        foreach (var filter in Enum.GetValues<Filter>())
        {
            var button = _filters[filter] = ActionButton("", () => { _filter = filter; Refresh(); });
            filters.Children.Add(button);
        }
        _warning[!TextBlock.ForegroundProperty] = this.GetResourceObservable(ThemeManager.Warning).ToBinding();
        var rows = new ScrollViewer { Content = _matrix, MinHeight = GuideParts.Scaled(145) };
        _matrix.SizeChanged += (_, e) => header.Width = Math.Max(0, e.NewSize.Width - 12);
        header.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(rows, "Markdown feature support");
        var table = GuideParts.Card(Vertical(header, rows));
        table.Padding = new Thickness(6, 2);
        _mode = ActionButton("", () => { _example = !_example; Render(); });
        _jump = ActionButton("", () => Close(ExplorerAction.GoToLine));
        var navigation = GuideParts.ButtonRow();
        navigation.Children.Add(ActionButton("Previous", () => MoveFeature(-1)));
        navigation.Children.Add(ActionButton("Next", () => MoveFeature(1)));
        navigation.Children.Add(_mode);
        navigation.Children.Add(_jump);
        var details = new DockPanel();
        DockPanel.SetDock(navigation, Dock.Right);
        details.Children.Add(navigation);
        _detail.VerticalAlignment = VerticalAlignment.Center;
        details.Children.Add(_detail);
        var top = GuideParts.Vertical(heading, cards, _warning, filters);
        var bottom = GuideParts.Vertical(details, panes);
        var body = Vertical(top, table, bottom);
        body.RowSpacing = 10;
        var scroll = new ScrollViewer { Content = body };
        void FitBody() => body.Height = Math.Max(scroll.Bounds.Height, top.Bounds.Height + bottom.Bounds.Height
            + header.Bounds.Height + GuideParts.Scaled(182) + 2 * body.RowSpacing);
        top.SizeChanged += (_, _) => FitBody();
        bottom.SizeChanged += (_, _) => FitBody();
        header.SizeChanged += (_, _) => FitBody();
        scroll.SizeChanged += (_, _) =>
        {
            bool narrow = scroll.Bounds.Width < GuideParts.Scaled(740);
            foreach (var grid in new[] { cards, panes })
            {
                grid.ColumnDefinitions = new(narrow ? "*" : "*,*,*");
                grid.RowDefinitions = new(narrow ? "Auto,Auto,Auto" : "Auto");
                grid.RowSpacing = 6;
                for (int i = 0; i < 3; i++)
                {
                    Grid.SetColumn(grid.Children[i], narrow ? 0 : i);
                    Grid.SetRow(grid.Children[i], narrow ? i : 0);
                }
            }
            DockPanel.SetDock(navigation, narrow ? Dock.Bottom : Dock.Right);
            DockPanel.SetDock(_recommend, narrow ? Dock.Bottom : Dock.Right);
            FitBody();
        };
        _apply.Click += (_, _) => Close(ExplorerAction.Apply);
        var cancel = ActionButton("Cancel", () => Close(ExplorerAction.Cancel));
        cancel.IsCancel = true;
        var actions = new DialogActions(_apply, cancel, ActionButton("Back to chooser", () => Close(ExplorerAction.Back)));
        var root = new Grid { RowDefinitions = new("*,Auto"), RowSpacing = 12, Margin = new Thickness(18, 12) };
        root.Children.Add(scroll);
        Grid.SetRow(actions, 1);
        root.Children.Add(actions);
        Content = root;
        Opened += (_, _) => Refresh();
        Closed += (_, _) => _work?.Cancel();
    }

    private static Grid Vertical(params Control[] controls)
    {
        var grid = new Grid { RowDefinitions = new(controls.Length == 2 ? "Auto,*" : "Auto,*,Auto") };
        foreach (var control in controls)
        {
            Grid.SetRow(control, grid.Children.Count);
            grid.Children.Add(control);
        }
        return grid;
    }

    private static void Place(Grid grid, Control child, int column)
    {
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }

    private Grid MatrixLine() => new()
    {
        ColumnDefinitions = new(_used.Length == 0 ? "2*,0,*,*,*" : "2*,0.65*,*,*,*"),
        Margin = new Thickness(6, 0)
    };

    private static Button ActionButton(string text, Action action)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => action();
        return button;
    }

    private static TextBlock Strong(string value) => new() { Text = value, FontWeight = FontWeight.SemiBold,
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    private static TextBlock Center(string text) => new() { Text = text, TextAlignment = TextAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center };

    private void Highlight(Button button, bool active)
    {
        button[!Button.BackgroundProperty] = this.GetResourceObservable(active ? ThemeManager.AccentSoft : ThemeManager.Surface).ToBinding();
        button[!Button.BorderBrushProperty] = this.GetResourceObservable(active ? ThemeManager.Accent : ThemeManager.Border).ToBinding();
    }

    private void Choose(MarkdownProfile profile)
    {
        Selected = profile;
        Refresh();
    }

    private void Refresh()
    {
        var missing = _used.Where(f => f.Minimum > Selected).ToArray();
        _warning.IsVisible = missing.Length > 0;
        _warning.Text = $"{Names[(int)Selected]} won’t render " + string.Join(", ", missing.Select(f => f.ToString())) +
            " as formatted content. Your text stays intact.";
        _recommend.IsVisible = _best != null && _best != Selected;
        _apply.Content = "Apply " + Names[(int)Selected];
        foreach (var style in Enum.GetValues<MarkdownProfile>())
        {
            int i = (int)style;
            var labels = new List<string>();
            if (_current == style) labels.Add("Current");
            if (_best == style) labels.Add("Recommended");
            if (Selected == style) labels.Add("Selected");
            var status = string.Join("  ·  ", labels);
            var count = _used.Count(f => f.Minimum <= style);
            var coverage = _best == null ? "" : $"{count} of {_used.Length} features supported";
            var card = _cards[i];
            var title = Strong(Names[i]);
            title.FontSize = GuideParts.Scaled(17);
            var icon = new VectorIcon { Kind = "Style" + Names[i], VerticalAlignment = VerticalAlignment.Center };
            var info = new StackPanel { Spacing = 4, Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { icon, title } },
                GuideParts.Caption(Uses[i])
            }};
            if (_best != null)
            {
                info.Children.Add(GuideParts.Caption(coverage));
                info.Children.Add(new ProgressBar { Maximum = _used.Length, Value = count, Height = 4 });
            }
            var tag = GuideParts.Caption(status);
            tag.FontWeight = FontWeight.SemiBold;
            info.Children.Add(tag);
            card.Content = info;
            AutomationProperties.SetName(card, $"{Names[i]}, {Uses[i]}, {coverage} {status}");
            Highlight(card, style == Selected);
            Highlight(_headers[i], style == Selected);
        }
        if (_filter == Filter.Unsupported && missing.Length == 0) _filter = Filter.Used;
        _matrix.Children.Clear();
        _rows.Clear();
        foreach (var (filter, button) in _filters)
        {
            var (label, items) = filter switch
            {
                Filter.All => ("All features", _features),
                Filter.Used => ("In this document", _used),
                Filter.Differences => ("Differences", _features.Where(f => f.Minimum > MarkdownProfile.CommonMark).ToArray()),
                _ => ("Unsupported", missing)
            };
            button.IsVisible = items.Count > 0;
            button.Content = $"{label} ({items.Count})";
            Highlight(button, filter == _filter);
            if (filter != _filter) continue;
            foreach (var group in _features.Where(items.Contains).GroupBy(f => f.Minimum))
            {
                var heading = GuideParts.Caption(Groups[(int)group.Key]);
                heading.Margin = new Thickness(6, 5, 0, 3);
                heading.FontWeight = FontWeight.Bold;
                _matrix.Children.Add(heading);
                foreach (var feature in group) AddRow(feature);
            }
        }
        SelectFeature(_rows.ContainsKey(Feature) ? Feature : _rows.Keys.First());
    }

    private void AddRow(ProfileFeature feature)
    {
        var line = MatrixLine();
        Place(line, GuideParts.Body(feature.Name), 0);
        if (feature.Count > 0) Place(line, Center(feature.Count.ToString(System.Globalization.CultureInfo.CurrentCulture)), 1);
        var supported = new List<string>();
        foreach (var style in Enum.GetValues<MarkdownProfile>())
        {
            var available = style >= feature.Minimum;
            if (available) supported.Add(Names[(int)style]);
            var warning = !available && feature.Count > 0;
            var mark = new Border();
            if (available)
                mark.Child = new VectorIcon { Kind = "StyleSupported", StrokeThickness = 2,
                    [!VectorIcon.StrokeProperty] = this.GetResourceObservable(ThemeManager.Accent).ToBinding(),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            else
            {
                var symbol = Center(warning ? "!" : "—");
                symbol.FontWeight = FontWeight.Bold;
                symbol[!TextBlock.ForegroundProperty] = this.GetResourceObservable(warning ? ThemeManager.Warning : ThemeManager.Muted).ToBinding();
                mark.Child = symbol;
            }
            if (style == Selected) mark[!Border.BackgroundProperty] = this.GetResourceObservable(ThemeManager.AccentSoft).ToBinding();
            ToolTip.SetTip(mark, available ? "Supported" : "Unsupported");
            Place(line, mark, (int)style + 2);
        }
        var row = ActionButton("", () => SelectFeature(feature));
        row.Content = line;
        row.Tag = feature;
        row.Padding = new Thickness(0);
        row.HorizontalContentAlignment = row.HorizontalAlignment = HorizontalAlignment.Stretch;
        row.VerticalContentAlignment = VerticalAlignment.Stretch;
        row.Classes.Add("flat");
        row.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Up or Key.Down)) return;
            MoveFeature(e.Key == Key.Up ? -1 : 1);
            _rows[Feature].Focus();
            e.Handled = true;
        };
        AutomationProperties.SetName(row, $"{feature.Name}, {feature.Count} found. Supported by {string.Join(", ", supported)}.");
        _rows.Add(feature, row);
        _matrix.Children.Add(row);
    }

    private void MoveFeature(int offset)
    {
        var features = _rows.Keys.ToList();
        SelectFeature(features[(features.IndexOf(Feature) + offset + features.Count) % features.Count]);
    }

    private void SelectFeature(ProfileFeature feature)
    {
        if (_rows.TryGetValue(Feature, out var previous)) Highlight(previous, false);
        Feature = feature;
        Highlight(_rows[feature], true);
        _matrix.UpdateLayout();
        _rows[feature].BringIntoView();
        Render();
    }

    private async void Render()
    {
        _work?.Cancel();
        var sample = StylePreview.Example(Feature.Name);
        var example = Feature.Count == 0 || _example;
        _mode.IsVisible = Feature.Count > 0;
        _mode.Content = example ? "Your document" : "Show example";
        _jump.IsVisible = Feature.FirstLine.HasValue;
        _jump.Content = $"Go to line {Feature.FirstLine}";
        _detail.Text = $"{Feature.Name}  ·  {(example ? "Example" : "Your document")}   {sample.Description}";
        using var work = new CancellationTokenSource();
        _work = work;
        try
        {
            var docs = example ? null : _documents;
            if (docs == null)
            {
                foreach (var pane in _panes) pane.Document = null;
                var text = example ? sample.Source : _source;
                docs = await Task.Run(() => Enum.GetValues<MarkdownProfile>()
                    .Select(style => StylePreview.Build(text, style, work.Token)).ToArray(), work.Token);
                if (work.IsCancellationRequested) return;
                if (!example) _documents = docs;
            }
            for (int i = 0; i < docs.Length; i++)
            {
                _panes[i].Document = docs[i];
                _panes[i].UpdateLayout();
                _panes[i].ScrollToSourceLine(example ? 1 : Feature.FirstLine ?? 1);
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception) { if (!work.IsCancellationRequested) _detail.Text = "Preview unavailable. Choose another feature or example."; }
        finally { if (_work == work) _work = null; }
    }
}
