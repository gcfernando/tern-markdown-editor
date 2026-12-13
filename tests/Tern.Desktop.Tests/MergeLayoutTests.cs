using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.Desktop.Views;
using Tern.Domain.Merging;

namespace Tern.Desktop.Tests;

public sealed class MergeLayoutTests
{
    [AvaloniaTheory]
    [InlineData(700, 500)]
    [InlineData(1000, 700)]
    public void Supported_dialog_sizes_keep_merge_result_clear_of_footer(double width, double height)
    {
        var merge = ThreeWayMerger.Merge("one\nbase\nthree\n", "one\nmine\nthree\n", "one\ndisk\nthree\n");
        var window = new MergeWindow("sample.md", merge) { Width = width, Height = height };
        try
        {
            window.Show();
            Pump(window);
            var result = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), c => AutomationProperties.GetName(c) == "Merged result");
            var accept = Assert.Single(window.GetVisualDescendants().OfType<Button>(), c => AutomationProperties.GetName(c) == "Accept merged text");
            result.BringIntoView();
            Pump(window);
            var resultRect = new Rect(result.TranslatePoint(default, window)!.Value, result.Bounds.Size);
            var acceptRect = new Rect(accept.TranslatePoint(default, window)!.Value, accept.Bounds.Size);
            Assert.True(resultRect.Bottom <= acceptRect.Top - 8, "The editable result overlaps the acceptance footer.");
            Assert.True(acceptRect.Bottom <= window.ClientSize.Height);
            Assert.True(resultRect.Height >= 160);
            foreach (var label in new[] { "Keep mine", "Take disk", "Both", "Original" })
            {
                var button = Assert.Single(window.GetVisualDescendants().OfType<Button>(), c => AutomationProperties.GetName(c) == label);
                button.BringIntoView();
                Pump(window);
                var rect = new Rect(button.TranslatePoint(default, window)!.Value, button.Bounds.Size);
                Assert.True(rect.Right <= window.ClientSize.Width && rect.Left >= 0, $"Choice {label} is clipped horizontally.");
                var viewport = button.GetVisualAncestors().OfType<ScrollViewer>()
                    .First(control => AutomationProperties.GetName(control) == "Merge review viewport");
                var origin = button.TranslatePoint(default, viewport)!.Value;
                Assert.True(origin.Y >= -1 && origin.Y + button.Bounds.Height <= viewport.Bounds.Height + 1,
                    $"Choice {label} cannot be brought into the review viewport.");
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Compact_comparison_and_resize_preserve_manual_edits_conflict_selection_and_review()
    {
        var merge = new MergeResult([
            new ConflictRegion("base one\n", "mine one\n", "disk one\n"),
            new ConflictRegion("base two\n", "mine two\n", "disk two\n"),
        ]);
        var window = new MergeWindow("sample.md", merge) { Width = 1200, Height = 700 };
        try
        {
            window.Show();
            Pump(window);
            var result = Named<TextBox>(window, "Merged result");
            var conflicts = Named<ListBox>(window, "Conflicts");
            var accept = Named<Button>(window, "Accept merged text");
            result.Text = "Manually edited merged text\n";
            Named<Button>(window, "Mark this conflict resolved manually").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(accept.IsEnabled);

            window.Width = 700;
            window.Height = 500;
            Pump(window);
            var tabs = Named<TabControl>(window, "Merge comparison views");
            foreach (var (index, name, text) in new[]
            {
                (0, "Common ancestor", "base one\n"),
                (1, "My version", "mine one\n"),
                (2, "Version on disk", "disk one\n"),
            })
            {
                tabs.SelectedIndex = index;
                Pump(window);
                Assert.Equal(text, Named<TextBox>(window, name).Text);
            }
            Assert.Equal(0, conflicts.SelectedIndex);
            Assert.Equal("Manually edited merged text\n", result.Text);
            Assert.False(accept.IsEnabled);
            Named<Button>(window, "Next conflict").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Named<Button>(window, "Mark this conflict resolved manually").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(accept.IsEnabled);

            window.Width = 1200;
            window.Height = 700;
            Pump(window);
            Assert.Equal(1, conflicts.SelectedIndex);
            Assert.True(accept.IsEnabled);
            Assert.Equal("Manually edited merged text\n", result.Text);
            Assert.Equal("base two\n", Named<TextBox>(window, "Common ancestor").Text);
            Assert.Equal("mine two\n", Named<TextBox>(window, "My version").Text);
            Assert.Equal("disk two\n", Named<TextBox>(window, "Version on disk").Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Reflow_keeps_the_focused_comparison_and_its_scroll_position()
    {
        var lines = string.Concat(Enumerable.Range(1, 200).Select(i => $"Line {i:D3}\n"));
        var merge = new MergeResult([new ConflictRegion(lines, lines + "mine\n", lines + "disk\n")]);
        var window = new MergeWindow("sample.md", merge) { Width = 1300, Height = 750 };
        try
        {
            window.Show();
            Pump(window);
            var mine = Named<TextBox>(window, "My version");
            Assert.True(mine.Focus());
            mine.CaretIndex = 10;
            var scroll = Assert.Single(mine.GetVisualDescendants().OfType<ScrollViewer>());
            scroll.Offset = new Vector(0, 500);
            Pump(window);
            var originalOffset = scroll.Offset.Y;
            Assert.True(originalOffset > 0, $"TextBox={mine.Bounds}, viewport={scroll.Viewport}, extent={scroll.Extent}");

            window.Width = 700;
            Pump(window);
            var tabs = Named<TabControl>(window, "Merge comparison views");
            Assert.Equal(1, tabs.SelectedIndex);
            Assert.True(mine.IsKeyboardFocusWithin);
            Assert.Equal(10, mine.CaretIndex);
            var compactScroll = Assert.Single(mine.GetVisualDescendants().OfType<ScrollViewer>());
            Assert.InRange(Math.Abs(compactScroll.Offset.Y - originalOffset), 0, 2);

            window.Width = 1300;
            Pump(window);
            Assert.True(mine.IsKeyboardFocusWithin);
            Assert.Equal(10, mine.CaretIndex);
            var expandedScroll = Assert.Single(mine.GetVisualDescendants().OfType<ScrollViewer>());
            Assert.InRange(Math.Abs(expandedScroll.Offset.Y - originalOffset), 0, 2);
        }
        finally { window.Close(); }
    }

    private static T Named<T>(Window window, string name) where T : Control =>
        Assert.Single(window.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetName(control) == name);

    private static void Pump(Window window)
    {
        for (var i = 0; i < 5; i++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }
}
