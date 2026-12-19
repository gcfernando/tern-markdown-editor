using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Layout;
using Tern.Desktop.Themes;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

/// <summary>Shared dialog hierarchy and cards; colors follow the active Windows-aware theme.</summary>
internal static class GuideParts
{
    internal static void RefreshConnectionPicker(ComboBox picker, WorkspaceConnection[] available)
    {
        if (picker.ItemsSource is WorkspaceConnection[] current && current.SequenceEqual(available)) return;
        var id = (picker.SelectedItem as WorkspaceConnection)?.Id;
        picker.ItemsSource = available;
        picker.SelectedItem = available.FirstOrDefault(c => c.Id == id);
    }

    public static IObservable<object?> Font(string name) =>
        AppResourceFeed.Observe("Tern.FontSize." + name);

    public static IObservable<object?> LineHeight(string name) =>
        AppResourceFeed.Observe("Tern.LineHeight." + name);

    public static IObservable<object?> Space(int size) =>
        AppResourceFeed.Observe("Tern.Space." + size);

    /// <summary>A Tern.Pad.* density resource (Panel, Dialog, Card, Item).</summary>
    public static IObservable<object?> Pad(string name) =>
        AppResourceFeed.Observe("Tern.Pad." + name);

    public static IObservable<object?> Radius(string name) =>
        AppResourceFeed.Observe("Tern.Radius." + name);

    public static double SpaceValue(int size) =>
        (double)Application.Current!.Resources["Tern.Space." + size]!;

    // Geometry breakpoints are evaluated at layout time; text uses live bindings.
    public static double Scaled(double size)
    {
        var app = Application.Current;
        return app?.TryGetResource("Tern.FontSize.Body", app.ActualThemeVariant, out var value) == true && value is double uiSize
            ? size * uiSize / 14 : size;
    }
    public static TextBlock Title(string text) => new() { Text = text,
        [!TextBlock.FontSizeProperty] = Font("Title").ToBinding(), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    public static TextBlock Body(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap,
        [!TextBlock.FontSizeProperty] = Font("Body").ToBinding(), [!TextBlock.LineHeightProperty] = LineHeight("Body").ToBinding() };
    public static TextBlock Caption(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap,
        [!TextBlock.FontSizeProperty] = Font("Caption").ToBinding(), [!TextBlock.LineHeightProperty] = LineHeight("Caption").ToBinding() };
    public static Expander Details(string header, Control content) => new()
    {
        Header = header, Content = content, HorizontalAlignment = HorizontalAlignment.Stretch,
        Classes = { "tern-details", "library-shortcuts" },
        HeaderTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((text, _) =>
            new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center })
    };
    public static Border Card(Control content) => new()
    {
        BorderThickness = new Thickness(1), Child = content,
        [!Border.PaddingProperty] = content.GetResourceObservable("Tern.Pad.Card").ToBinding(),
        [!Border.CornerRadiusProperty] = content.GetResourceObservable("Tern.Radius.Card").ToBinding(),
        [!Border.BackgroundProperty] = content.GetResourceObservable(ThemeManager.Surface).ToBinding(),
        [!Border.BorderBrushProperty] = content.GetResourceObservable(ThemeManager.Border).ToBinding(),
    };
    public static StackPanel Vertical(params Control[] controls)
    {
        var panel = new StackPanel { [!StackPanel.SpacingProperty] = AppResourceFeed.Observe("Tern.Gap.Control").ToBinding() };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }

    /// <summary>Equal-width progress items; labels wrap rather than pushing dialog actions off screen.</summary>
    public static Grid ConnectionSteps(int activeStep, params string[] labels)
    {
        var grid = new Grid { [!Grid.ColumnSpacingProperty] = AppResourceFeed.Observe("Tern.Space.8").ToBinding() };
        AutomationProperties.SetName(grid, "Connection setup progress");
        for (var i = 0; i < labels.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var text = Caption($"{i + 1}  {labels[i]}");
            text.FontWeight = i == activeStep ? FontWeight.SemiBold : FontWeight.Normal;
            var item = new Border
            {
                [!Border.PaddingProperty] = AppResourceFeed.Observe("Tern.Inset.8").ToBinding(),
                [!Border.CornerRadiusProperty] = AppResourceFeed.Observe("Tern.Radius.Control").ToBinding(),
                BorderThickness = new Thickness(0, 0, 0, 2), Child = text,
                Classes = { "connection-step" }
            };
            if (i == activeStep) item.Classes.Add("current");
            if (i < activeStep) item.Classes.Add("complete");
            AutomationProperties.SetName(item, $"Step {i + 1}: {labels[i]}{(i == activeStep ? ", current" : i < activeStep ? ", complete" : "")}");
            Grid.SetColumn(item, i);
            grid.Children.Add(item);
        }
        return grid;
    }

    public static DialogActions Actions(Button primary, Button cancel, params Button[] secondary) => new(primary, cancel, secondary);

    public static DialogActions Actions(Button close) => new(close, close);

    public static WrapPanel ButtonRow(params Button[] buttons)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, [!WrapPanel.ItemSpacingProperty] = GuideParts.Space(8).ToBinding(), [!WrapPanel.LineSpacingProperty] = GuideParts.Space(8).ToBinding() };
        foreach (var button in buttons) { button.Classes.Add("dialog-action"); panel.Children.Add(button); }
        return panel;
    }

    /// <summary>A frame with a stable minimum space for its body and action footer.</summary>
    public static Grid FrameWithReachableFooter(Window window, Control header, Control body, Control footer, double minimumBody = 96)
    {
        window.MinHeight = Math.Max(window.MinHeight, Scaled(minimumBody + 224));
        return Frame(header, body, footer);
    }

    public static Grid Frame(Control header, Control body, Control footer)
    {
        var headerViewport = new ScrollViewer
        {
            Content = header,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Children = { headerViewport, body, footer },
            [!Grid.MarginProperty] = AppResourceFeed.Observe("Tern.Pad.Dialog").ToBinding(),
            [!Grid.RowSpacingProperty] = AppResourceFeed.Observe("Tern.Gap.Section").ToBinding() };
        Grid.SetRow(body, 1);
        Grid.SetRow(footer, 2);
        void BoundHeader()
        {
            if (grid.Bounds.Height <= 0) return;
            var extra = grid.Children.Where(child => Grid.GetRow(child) >= 3 && child.IsVisible)
                .Sum(child => child.Bounds.Height + child.Margin.Top + child.Margin.Bottom);
            var available = Math.Max(0, grid.Bounds.Height - footer.Bounds.Height - footer.Margin.Top - footer.Margin.Bottom
                - extra - grid.RowSpacing * (grid.RowDefinitions.Count - 1));
            var max = Math.Max(0, Math.Min(available - Math.Min(Scaled(64), available / 2), available * .5));
            if (Math.Abs(headerViewport.MaxHeight - max) > .5) headerViewport.MaxHeight = max;
        }
        grid.SizeChanged += (_, _) => BoundHeader();
        footer.SizeChanged += (_, _) => BoundHeader();
        grid.Children.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is not null)
                foreach (Control child in e.NewItems) child.SizeChanged += (_, _) => BoundHeader();
            BoundHeader();
        };
        return grid;
    }
}
