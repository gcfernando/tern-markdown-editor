using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Tern.App.Settings;
using Tern.Desktop.Themes;
using Tern.Desktop.Views;
using Xunit;

namespace Tern.Desktop.Tests;

public sealed class ThemeControlsTests
{
    public static TheoryData<ThemeChoice> AllThemes() => new(Enum.GetValues<ThemeChoice>());

    private static Color Solid(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static void Pump(Control control) { Dispatcher.UIThread.RunJobs(); control.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }

    private static Color Token(Control host, string key)
    {
        Assert.True(host.TryFindResource(key, host.ActualThemeVariant, out var value), $"{key} is not resolvable.");
        return Solid(value as IBrush);
    }

    [AvaloniaTheory]
    [MemberData(nameof(AllThemes))]
    public void Real_controls_take_their_colors_from_the_active_theme(ThemeChoice theme)
    {
        using var f = new DesktopFixture();
        f.Shell.Settings.Theme = theme;
        f.Window.ApplyTheme();
        var panel = new StackPanel();
        var button = new Button { Content = "Button" };
        var box = new TextBox { Text = "Text" };
        var check = new CheckBox { Content = "Check" };
        var combo = new ComboBox { ItemsSource = new[] { "One" }, SelectedIndex = 0 };
        var list = new ListBoxItem { Content = "Item" };
        var tree = new TreeViewItem { Header = "Node" };
        var tab = new TabItem { Header = "Tab" };
        foreach (var control in new Control[] { button, box, check, combo, list, tree, tab }) panel.Children.Add(control);
        var dialog = new Window { Content = panel, Width = 300, Height = 400 };
        try
        {
            dialog.Show(f.Window); Pump(dialog);
            var text = Token(dialog, ThemeManager.Text);
            Assert.Equal(Token(dialog, ThemeManager.Bg), Solid(dialog.Background));
            foreach (var control in new Control[] { button, box, check, list, tree, tab })
            {
                var foreground = Solid(((TemplatedControl)control).Foreground);
                Assert.True(ThemeManager.Contrast(foreground, Token(dialog, ThemeManager.Surface)) >= 4.5 ||
                    ThemeManager.Contrast(foreground, Token(dialog, ThemeManager.Bg)) >= 4.5,
                    $"{theme}: {control.GetType().Name} foreground {foreground} is unreadable on the theme surfaces.");
            }
            Assert.Equal(text, Solid(box.Foreground));
            Assert.Equal(text, Solid(button.Foreground));
            Assert.Equal(Token(dialog, ThemeManager.Surface), Solid(box.Background));
            Assert.Equal(dialog.ActualThemeVariant, ThemeManager.VariantFor(theme) == ThemeVariant.Default
                ? dialog.ActualThemeVariant : ThemeManager.VariantFor(theme));
        }
        finally { dialog.Close(); f.Shell.Settings.Theme = ThemeChoice.Midnight; f.Window.ApplyTheme(); }
    }

    [AvaloniaFact]
    public void Light_and_dark_themes_never_share_surface_or_text_colors_on_real_controls()
    {
        using var f = new DesktopFixture();
        var seen = new Dictionary<bool, HashSet<Color>> { [false] = [], [true] = [] };
        foreach (var theme in Enum.GetValues<ThemeChoice>().Where(t => ThemeManager.VariantFor(t) != ThemeVariant.Default))
        {
            f.Shell.Settings.Theme = theme; f.Window.ApplyTheme(); Pump(f.Window);
            var dark = ThemeManager.VariantFor(theme) == ThemeVariant.Dark;
            var box = new TextBox { Text = "x" };
            var host = new Window { Content = box, Width = 200, Height = 100 };
            host.Show(f.Window); Pump(host);
            var background = Solid(box.Background);
            var foreground = Solid(box.Foreground);
            host.Close();
            var luminance = background.R * .2126 + background.G * .7152 + background.B * .0722;
            Assert.True(dark ? luminance < 128 : luminance > 128, $"{theme}: text box background {background} is stale for the {(dark ? "dark" : "light")} variant.");
            Assert.True(ThemeManager.Contrast(foreground, background) >= 4.5, $"{theme}: text box text/background contrast.");
            seen[dark].Add(background);
        }
        Assert.Empty(seen[false].Intersect(seen[true]));
        f.Shell.Settings.Theme = ThemeChoice.Midnight; f.Window.ApplyTheme();
    }

    [AvaloniaFact]
    public void Editor_and_preview_follow_every_theme()
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument("# Title\n\ntext");
        foreach (var theme in Enum.GetValues<ThemeChoice>())
        {
            f.Shell.Settings.Theme = theme; f.Window.ApplyTheme(); Pump(f.Window);
            var dark = f.Window.ActualThemeVariant == ThemeVariant.Dark;
            var palette = ThemeManager.PaletteFor(theme, dark);
            Assert.Equal(Solid(palette[ThemeManager.Bg] as IBrush), Solid(f.Window.Background));
            Assert.Equal(Solid(palette[ThemeManager.LineHighlight] as IBrush), Solid(f.Window.Editor.TextArea.TextView.CurrentLineBackground));
            Assert.Equal(Solid(palette[ThemeManager.Selection] as IBrush), Solid(f.Window.Editor.TextArea.SelectionBrush));
        }
        f.Shell.Settings.Theme = ThemeChoice.Midnight; f.Window.ApplyTheme();
    }

    [AvaloniaFact]
    public void Switching_themes_repeatedly_does_not_throw_or_grow_resources()
    {
        using var f = new DesktopFixture();
        var app = Application.Current!;
        f.Shell.Settings.Theme = ThemeChoice.Midnight; f.Window.ApplyTheme();
        int Count() => app.Resources.MergedDictionaries.Count + app.Resources.ThemeDictionaries.Count + app.Resources.Count
            + app.Styles.Count + app.Styles.Resources.MergedDictionaries.Count;
        var baseline = Count();
        for (var round = 0; round < 3; round++)
            foreach (var theme in Enum.GetValues<ThemeChoice>())
            {
                f.Shell.Settings.Theme = theme;
                var exception = Record.Exception(() => { f.Window.ApplyTheme(); Pump(f.Window); });
                Assert.Null(exception);
                Assert.Equal(baseline, Count());
            }
    }

    [Fact]
    public void Views_and_markup_outside_the_theme_files_do_not_hard_code_colors()
    {
        var root = Path.Combine(Screenshots.RepositoryRoot, "src", "Tern.Desktop");
        var literal = new Regex(@"""#[0-9A-Fa-f]{3,8}""|Color\.Parse\(|Color\.From(Rgb|Argb)\(|new Color\(|Colors\.(?!Transparent)\w+|Brushes\.(?!Transparent)\w+|=""#[0-9A-Fa-f]{3,8}""");
        // Documented exceptions: none. Theme palettes live in Themes\ThemeManager.cs; the Windows contrast reader converts system colours.
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".cs", StringComparison.Ordinal) || path.EndsWith(".axaml", StringComparison.Ordinal))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}Themes{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var lineNumber = 0;
            foreach (var line in File.ReadLines(file))
            {
                lineNumber++;
                if (literal.IsMatch(line)) offenders.Add($"{Path.GetRelativePath(root, file)}:{lineNumber}: {line.Trim()}");
            }
        }
        Assert.True(offenders.Count == 0, "Hard-coded colours must come from theme tokens:\n" + string.Join("\n", offenders));
    }
}
