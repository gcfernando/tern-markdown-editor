using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Tern.App.Commands;
using Tern.App.Settings;
using Tern.Desktop.Themes;

namespace Tern.Desktop.Tests;

public sealed class FindHighlightModeTests
{
    [AvaloniaTheory]
    [InlineData(ThemeChoice.Paper)]
    [InlineData(ThemeChoice.Midnight)]
    public async Task Current_and_other_search_matches_use_distinct_reference_colors_and_restore_selection(ThemeChoice theme)
    {
        using var f = new DesktopFixture();
        f.Shell.Settings.Theme = theme;
        f.Window.ApplyTheme();
        var path = await f.WriteAsync("color-find.md", "hot cold hot warm hot");
        var tab = (await f.Shell.OpenFileAsync(path))!;
        await f.Window.RunCommandAsync(CommandIds.ViewSplit);
        await f.Window.RebuildPreviewAsync();
        var originalSelection = f.Window.EditorControl.TextArea.SelectionBrush;
        f.Window.ShowFindBar(false);
        await f.Window.SearchAsync("hot");
        Pump(f);

        var selection = Assert.IsAssignableFrom<ISolidColorBrush>(f.Window.EditorControl.TextArea.SelectionBrush);
        var foreground = Assert.IsAssignableFrom<ISolidColorBrush>(f.Window.EditorControl.TextArea.SelectionForeground);
        Assert.Equal(Color.Parse("#EA8E07"), selection.Color);
        Assert.Equal(Color.Parse("#101010"), foreground.Color);
        Assert.True(f.Window.TryFindResource("Tern.FindMatchOtherOutline", f.Window.ActualThemeVariant, out var otherOutline));
        Assert.IsAssignableFrom<ISolidColorBrush>(otherOutline);
        using (var frame = f.Window.CaptureRenderedFrame())
        {
            Assert.NotNull(frame);
            frame.Save(Path.Combine(Screenshots.Folder, $"find-reference-{theme}.png"), new PngBitmapEncoderOptions());
            Assert.True(HighlightOutlinePixels(frame, f.Window.PreviewControl, f.Window) > 5);
            Assert.True(HighlightOutlinePixels(frame, f.Window.PreviewControl, f.Window, "Tern.FindMatchOtherOutline") > 5);
            Assert.True(HighlightOutlinePixels(frame, f.Window.EditorControl, f.Window, "Tern.FindMatchOtherOutline") > 5);
        }

        f.Window.EditorControl.Select(4, 0);
        Assert.Equal(originalSelection, f.Window.EditorControl.TextArea.SelectionBrush);
        f.Window.FindNext(true);
        Assert.Equal("2 of 3", f.Window.FindStatusText);
        Assert.Equal(Color.Parse("#EA8E07"),
            Assert.IsAssignableFrom<ISolidColorBrush>(f.Window.EditorControl.TextArea.SelectionBrush).Color);
        f.Window.FindBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Assert.Equal(originalSelection, f.Window.EditorControl.TextArea.SelectionBrush);
        Assert.Equal("hot cold hot warm hot", tab.CurrentText);
        Assert.False(tab.IsDirty);
    }

    [AvaloniaFact]
    public async Task Search_selection_tracks_high_contrast_and_restores_the_original_selection_style()
    {
        using var f = new DesktopFixture();
        var previous = ThemeManager.ContrastPaletteProvider;
        var palette = new SystemContrastPalette(Colors.Black, Colors.Yellow, Colors.White, Colors.Purple, Colors.White, Colors.Cyan);
        try
        {
            f.Shell.NewDocument("hot cold hot");
            f.Shell.Settings.Theme = ThemeChoice.Midnight;
            f.Window.ApplyTheme();
            var originalSelection = new SolidColorBrush(Colors.Cyan);
            var originalForeground = new SolidColorBrush(Colors.Navy);
            f.Window.EditorControl.TextArea.SelectionBrush = originalSelection;
            f.Window.EditorControl.TextArea.SelectionForeground = originalForeground;
            f.Window.ShowFindBar(false);
            await f.Window.SearchAsync("hot");
            Assert.Equal(Color.Parse("#EA8E07"),
                Assert.IsAssignableFrom<ISolidColorBrush>(f.Window.EditorControl.TextArea.SelectionBrush).Color);

            ThemeManager.ContrastPaletteProvider = _ => palette;
            f.Window.ApplyTheme();
            Assert.Equal(palette.Highlight,
                Assert.IsAssignableFrom<ISolidColorBrush>(f.Window.EditorControl.TextArea.SelectionBrush).Color);
            Assert.Equal(palette.HighlightText,
                Assert.IsAssignableFrom<ISolidColorBrush>(f.Window.EditorControl.TextArea.SelectionForeground).Color);
            Assert.True(f.Window.TryFindResource(ThemeManager.FindMatchOutline, f.Window.ActualThemeVariant, out var currentOutline));
            Assert.True(f.Window.TryFindResource(ThemeManager.FindMatchOtherOutline, f.Window.ActualThemeVariant, out var otherOutline));
            Assert.NotEqual(Assert.IsAssignableFrom<ISolidColorBrush>(currentOutline).Color,
                Assert.IsAssignableFrom<ISolidColorBrush>(otherOutline).Color);

            ThemeManager.ContrastPaletteProvider = _ => null;
            f.Window.ApplyTheme();
            Assert.Equal(Color.Parse("#EA8E07"),
                Assert.IsAssignableFrom<ISolidColorBrush>(f.Window.EditorControl.TextArea.SelectionBrush).Color);
            f.Window.FindBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Assert.Same(originalSelection, f.Window.EditorControl.TextArea.SelectionBrush);
            Assert.Same(originalForeground, f.Window.EditorControl.TextArea.SelectionForeground);
        }
        finally { ThemeManager.ContrastPaletteProvider = previous; f.Window.ApplyTheme(); }
    }

    [AvaloniaTheory]
    [InlineData(ThemeChoice.Paper)]
    [InlineData(ThemeChoice.Midnight)]
    public async Task Find_paints_the_selected_word_in_all_modes_and_clears_on_close(ThemeChoice theme)
    {
        using var f = new DesktopFixture();
        var path = await f.WriteAsync("find.md", "# Search example\n\nA hot word and another **hot** word.\n");
        var tab = (await f.Shell.OpenFileAsync(path))!;
        ThemeManager.Apply(Application.Current!, theme);
        f.Window.PreviewControl.ReduceMotion = true;
        f.Window.ShowFindBar(false);
        await f.Window.SearchAsync("hot");
        foreach (var mode in new[] { CommandIds.ViewSource, CommandIds.ViewSplit, CommandIds.ViewReading })
        {
            await f.Window.RunCommandAsync(mode);
            await f.Window.RebuildPreviewAsync();
            Pump(f);
            using var frame = f.Window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            Assert.Equal("hot", f.Window.EditorControl.SelectedText);
            if (f.Window.PreviewHost.IsVisible)
                Assert.True(HighlightOutlinePixels(frame, f.Window.PreviewControl, f.Window) > 5);
            frame.Save(Path.Combine(Screenshots.Folder, $"find-highlight-{theme}-{mode.Replace('.', '-')}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        f.Window.FindNext(true);
        Pump(f);
        Assert.Equal("2 of 2", f.Window.FindStatusText);
        using (var next = f.Window.CaptureRenderedFrame())
        {
            Assert.NotNull(next);
            Assert.True(HighlightOutlinePixels(next, f.Window.PreviewControl, f.Window) > 5);
        }
        f.Window.FindBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Pump(f);
        Assert.False(f.Window.FindBar.IsVisible);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
        using var closed = f.Window.CaptureRenderedFrame();
        Assert.NotNull(closed);
        closed.Save(Path.Combine(Screenshots.Folder, $"find-highlight-{theme}-closed.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        Assert.Equal(0, HighlightOutlinePixels(closed, f.Window.PreviewControl, f.Window));
        Assert.False(tab.IsDirty);
    }

    private static int HighlightOutlinePixels(WriteableBitmap bitmap, Control control, Window window, string key = ThemeManager.FindMatchOutline)
    {
        Assert.True(control.TryFindResource(key, control.ActualThemeVariant, out var value));
        var color = Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
        var origin = control.TranslatePoint(default, window)!.Value;
        using var buffer = bitmap.Lock();
        var row = new byte[buffer.RowBytes];
        var count = 0;
        for (var y = Math.Max(0, (int)origin.Y); y < Math.Min(buffer.Size.Height, origin.Y + control.Bounds.Height); y++)
        {
            Marshal.Copy(buffer.Address + y * buffer.RowBytes, row, 0, row.Length);
            for (var x = Math.Max(0, (int)origin.X); x < Math.Min(buffer.Size.Width, origin.X + control.Bounds.Width); x++)
                if (Math.Max(row[x * 4], row[x * 4 + 2]) == Math.Max(color.R, color.B)
                    && Math.Min(row[x * 4], row[x * 4 + 2]) == Math.Min(color.R, color.B)
                    && row[x * 4 + 1] == color.G) count++;
        }
        return count;
    }

    private static void Pump(DesktopFixture f)
    { for (var i = 0; i < 6; i++) { f.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); } }
}
