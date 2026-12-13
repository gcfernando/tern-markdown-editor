using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Tern.App.Settings;
using Tern.Desktop.Themes;
using Tern.Desktop.Views;
using Tern.Recovery;

namespace Tern.Desktop.Tests;

public sealed class DiffViewWorkflowTests(ITestOutputHelper output)
{
    [AvaloniaFact]
    public async Task Whole_file_view_shows_one_pane_with_every_line_and_steps_through_changes()
    {
        var diff = new DiffView("Before", "After");
        var window = new Window { Width = 900, Height = 520, Content = diff };
        try
        {
            window.Show();
            Assert.False(diff.WholeFileToggle.IsEnabled);
            diff.Show("one\ntwo\nthree\nfour\nfive\nsix\n", "one\nTWO\nthree\nfour\nfive\nsix\nseven\n");
            await diff.ComparisonWork.WaitAsync(TimeSpan.FromSeconds(10));
            Pump(window);
            Assert.True(diff.WholeFileToggle.IsEnabled);
            Assert.True(diff.LeftPane.IsEffectivelyVisible);

            diff.WholeFileToggle.IsChecked = true;
            await diff.WholeFileWork.WaitAsync(TimeSpan.FromSeconds(10));
            Pump(window);
            Assert.True(diff.ShowingWholeFile);
            Assert.False(diff.LeftPane.IsEffectivelyVisible);
            Assert.True(diff.WholeFilePane.IsEffectivelyVisible);
            Assert.Equal("one\ntwo\nTWO\nthree\nfour\nfive\nsix\nseven\n", diff.WholeFilePane.Document!.Text);
            Assert.True(diff.WholeFilePane.IsReadOnly);

            diff.Step(1);
            Assert.Contains("Change 1 of 2", diff.SummaryText, StringComparison.Ordinal);
            Assert.Equal(2, diff.WholeFilePane.Document.GetLineByOffset(diff.WholeFilePane.SelectionStart).LineNumber);

            diff.WholeFileToggle.IsChecked = false;
            Pump(window);
            Assert.True(diff.LeftPane.IsEffectivelyVisible);
            Assert.False(diff.WholeFilePane.IsEffectivelyVisible);

            diff.Show("x", "y");
            Assert.False(diff.WholeFileToggle.IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(ThemeChoice.Paper, false)]
    [InlineData(ThemeChoice.Midnight, false)]
    [InlineData(ThemeChoice.Paper, true)]
    public async Task Changed_lines_have_visible_non_color_markers_in_each_theme(ThemeChoice theme, bool highContrast)
    {
        using var f = new DesktopFixture();
        var previous = ThemeManager.ContrastPaletteProvider;
        var palette = new SystemContrastPalette(Colors.Black, Colors.Yellow, Colors.White, Colors.Purple, Colors.White, Colors.Cyan);
        var diff = new DiffView("Before", "After");
        var window = new Window { Width = 900, Height = 520, Content = diff };
        try
        {
            ThemeManager.ContrastPaletteProvider = _ => highContrast ? palette : null;
            f.Shell.Settings.Theme = theme;
            f.Window.ApplyTheme();
            window.Show();
            diff.Show("first\nold text\nlast", "first\nold text\nlast");
            await diff.ComparisonWork.WaitAsync(TimeSpan.FromSeconds(10));
            Pump(window);
            using var baseline = window.CaptureRenderedFrame();
            Assert.NotNull(baseline);
            diff.Show("first\nold text\nlast", "first\nnew text\nlast");
            await diff.ComparisonWork.WaitAsync(TimeSpan.FromSeconds(10));
            Pump(window);
            Assert.Contains("(-)", diff.SummaryText, StringComparison.Ordinal);
            Assert.Contains("(+)", diff.SummaryText, StringComparison.Ordinal);
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame.Save(Path.Combine(Screenshots.Folder, $"comparison-markers-{theme}-{highContrast}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            if (theme == ThemeChoice.Midnight && !highContrast)
            {
                Assert.True(ColorPixels(frame, window, diff.LeftPane.TextArea.TextView, Color.Parse("#12304F")) > 50);
                Assert.True(ColorPixels(frame, window, diff.RightPane.TextArea.TextView, Color.Parse("#12304F")) > 50);
            }
            foreach (var pane in new[] { diff.LeftPane, diff.RightPane })
            {
                var marker = Assert.Single(pane.TextArea.LeftMargins,
                    margin => AutomationProperties.GetName(margin) == "Changed line markers");
                var lines = pane.TextArea.TextView.VisualLines;
                var unchanged = Assert.Single(lines, line => line.FirstDocumentLine.LineNumber == 1);
                var changed = Assert.Single(lines, line => line.FirstDocumentLine.LineNumber == 2);
                Assert.Equal(0, MarkerDifference(baseline, frame, window, marker, pane.TextArea.TextView, unchanged));
                Assert.True(MarkerDifference(baseline, frame, window, marker, pane.TextArea.TextView, changed) > 2);
                Assert.Contains("only on this side", AutomationProperties.GetHelpText(pane), StringComparison.Ordinal);
            }
        }
        finally
        {
            window.Close();
            ThemeManager.ContrastPaletteProvider = previous;
            f.Window.ApplyTheme();
        }
    }

    [AvaloniaFact]
    public async Task Markers_follow_scrolling_live_text_size_and_theme_changes()
    {
        using var f = new DesktopFixture();
        var previous = ThemeManager.ContrastPaletteProvider;
        var palette = new SystemContrastPalette(Colors.Black, Colors.Yellow, Colors.White, Colors.Purple, Colors.White, Colors.Cyan);
        var highContrast = true;
        var lines = Enumerable.Range(1, 260).Select(number => $"line {number}").ToArray();
        var left = string.Join('\n', lines);
        lines[130] = "changed line 131";
        var right = string.Join('\n', lines);
        var diff = new DiffView("Before", "After");
        var window = new Window { Width = 900, Height = 520, Content = diff };
        try
        {
            ThemeManager.ContrastPaletteProvider = _ => highContrast ? palette : null;
            f.Shell.Settings.Theme = ThemeChoice.Paper;
            f.Window.ApplyTheme();
            window.Show();
            diff.LeftPane.FontSize = 24;
            diff.RightPane.FontSize = 24;
            diff.Show(left, left);
            await diff.ComparisonWork.WaitAsync(TimeSpan.FromSeconds(10));
            await Settle(window);
            MoveToLine(diff.LeftPane, 125);
            await Settle(window);
            using var baseline = window.CaptureRenderedFrame();
            Assert.NotNull(baseline);

            diff.Show(left, right);
            await diff.ComparisonWork.WaitAsync(TimeSpan.FromSeconds(10));
            await Settle(window);
            MoveToLine(diff.LeftPane, 125);
            await Settle(window);
            using var contrast = window.CaptureRenderedFrame();
            Assert.NotNull(contrast);
            foreach (var pane in new[] { diff.LeftPane, diff.RightPane })
            {
                var marker = Assert.Single(pane.TextArea.LeftMargins,
                    margin => AutomationProperties.GetName(margin) == "Changed line markers");
                Assert.True(marker.Bounds.Width >= 36);
                var unchanged = Assert.Single(pane.TextArea.TextView.VisualLines, line => line.FirstDocumentLine.LineNumber == 125);
                var changed = Assert.Single(pane.TextArea.TextView.VisualLines, line => line.FirstDocumentLine.LineNumber == 131);
                Assert.Equal(0, MarkerDifference(baseline, contrast, window, marker, pane.TextArea.TextView, unchanged));
                Assert.True(MarkerDifference(baseline, contrast, window, marker, pane.TextArea.TextView, changed) > 2);
            }

            highContrast = false;
            f.Window.ApplyTheme();
            await Settle(window);
            using var paper = window.CaptureRenderedFrame();
            Assert.NotNull(paper);
            highContrast = true;
            f.Window.ApplyTheme();
            await Settle(window);
            using var restored = window.CaptureRenderedFrame();
            Assert.NotNull(restored);
            foreach (var pane in new[] { diff.LeftPane, diff.RightPane })
            {
                var marker = Assert.Single(pane.TextArea.LeftMargins,
                    margin => AutomationProperties.GetName(margin) == "Changed line markers");
                var changed = Assert.Single(pane.TextArea.TextView.VisualLines, line => line.FirstDocumentLine.LineNumber == 131);
                Assert.True(MarkerDifference(contrast, paper, window, marker, pane.TextArea.TextView, changed) > 2);
                Assert.Equal(0, MarkerDifference(contrast, restored, window, marker, pane.TextArea.TextView, changed));
            }

            diff.LeftPane.FontSize = 30;
            diff.RightPane.FontSize = 30;
            await Settle(window);
            Assert.All(new[] { diff.LeftPane, diff.RightPane }, pane =>
            {
                var marker = Assert.Single(pane.TextArea.LeftMargins,
                    margin => AutomationProperties.GetName(margin) == "Changed line markers");
                Assert.True(marker.Bounds.Width >= 45);
            });
        }
        finally
        {
            window.Close();
            ThemeManager.ContrastPaletteProvider = previous;
            f.Window.ApplyTheme();
        }
    }

    [AvaloniaFact]
    public async Task Large_comparison_virtualizes_both_panes_and_copies_exact_text()
    {
        var source = new StringBuilder();
        for (var line = 0; line < 100_000; line++) source.Append("line ").Append(line).Append(line % 2 == 0 ? "\r\n" : "\n");
        source.Append("last \u03bb");
        var left = source.ToString();
        var right = "prefix\r\n" + left;
        var diff = new DiffView("Before", "After");
        var window = new Window { Width = 900, Height = 520, Content = diff };
        try
        {
            window.Show();
            var elapsed = Stopwatch.StartNew();
            diff.Show(left, right);
            var showMs = elapsed.Elapsed.TotalMilliseconds;
            await diff.ComparisonWork.WaitAsync(TimeSpan.FromSeconds(30));
            var preparedMs = elapsed.Elapsed.TotalMilliseconds;
            Pump(window);
            Assert.Contains("too large to compare line by line", diff.SummaryText);
            Assert.False(diff.CanStep);
            Assert.True(diff.LeftPane.IsReadOnly);
            Assert.True(diff.RightPane.IsReadOnly);
            Assert.Equal(100_001, diff.LeftPane.Document.LineCount);
            Assert.Equal(100_002, diff.RightPane.Document.LineCount);
            Assert.Equal(left, diff.LeftPane.Document.Text);
            Assert.Equal(right, diff.RightPane.Document.Text);
            Assert.InRange(diff.LeftPane.TextArea.TextView.VisualLines.Count, 1, 150);
            Assert.InRange(diff.RightPane.TextArea.TextView.VisualLines.Count, 1, 150);
            output.WriteLine($"DIFF lines=100001 show-return={showMs:F0}ms prepared={preparedMs:F0}ms left-realized={diff.LeftPane.TextArea.TextView.VisualLines.Count} right-realized={diff.RightPane.TextArea.TextView.VisualLines.Count}");

            var clipboard = Assert.IsAssignableFrom<Avalonia.Input.Platform.IClipboard>(window.Clipboard);
            await clipboard.SetTextAsync("not the comparison");
            var copy = Assert.Single(diff.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button) == "Copy all Before text");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForClipboard(clipboard, left);
            Assert.Equal(left, await clipboard.TryGetTextAsync());

            diff.LeftPane.Select(3, 21);
            Assert.Equal(left.Substring(3, 21), diff.LeftPane.SelectedText);
            diff.LeftPane.Copy();
            await WaitForClipboard(clipboard, left.Substring(3, 21));
            Assert.Equal(left.Substring(3, 21), await clipboard.TryGetTextAsync());
        }
        finally
        {
            window.Close();
        }
        Assert.Null(diff.LeftPane.Document);
        Assert.Null(diff.RightPane.Document);
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(1000)]
    public async Task Scrolling_maps_corresponding_lines_across_insertions_without_a_feedback_loop(int inserted)
    {
        var lines = Enumerable.Range(0, 1400).Select(i => $"line {i}\n").ToArray();
        var left = string.Concat(lines);
        var right = string.Concat(lines.Take(150)
            .Concat(Enumerable.Range(0, inserted).Select(i => $"inserted {i}\n"))
            .Concat(lines.Skip(150)));
        var diff = new DiffView("Before", "After");
        var window = new Window { Width = 860, Height = 440, Content = diff };
        try
        {
            window.Show();
            diff.Show(left, right);
            await diff.ComparisonWork.WaitAsync(TimeSpan.FromSeconds(15));
            Pump(window);
            var scrollEvents = 0;
            diff.LeftPane.TextArea.TextView.ScrollOffsetChanged += (_, _) => scrollEvents++;
            diff.RightPane.TextArea.TextView.ScrollOffsetChanged += (_, _) => scrollEvents++;

            diff.Step(1);
            await Settle(window);
            Assert.Equal(0, diff.LeftPane.SelectionLength);
            Assert.Equal(string.Concat(Enumerable.Range(0, inserted).Select(i => $"inserted {i}\n")), diff.RightPane.SelectedText);
            Assert.Contains(diff.RightPane.TextArea.TextView.VisualLines, visual => visual.FirstDocumentLine.LineNumber == 151);

            MoveToLine(diff.LeftPane, 901);
            await Settle(window);
            var leftTop = TopLine(diff.LeftPane);
            var rightTop = TopLine(diff.RightPane);
            Assert.Equal(leftTop + inserted, rightTop);

            MoveToLine(diff.RightPane, 701 + inserted);
            await Settle(window);
            leftTop = TopLine(diff.LeftPane);
            rightTop = TopLine(diff.RightPane);
            Assert.Equal(rightTop - inserted, leftTop);
            Assert.InRange(scrollEvents, 2, 30);

            diff.SynchronizeScrolling.IsChecked = false;
            await Settle(window);
            var previousRight = diff.RightPane.TextArea.TextView.ScrollOffset.Y;
            MoveToLine(diff.LeftPane, 301);
            await Settle(window);
            Assert.Equal(previousRight, diff.RightPane.TextArea.TextView.ScrollOffset.Y);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Previous_and_next_wrap_between_the_first_and_final_line_changes_and_reveal_each_exactly()
    {
        var lines = Enumerable.Range(0, 300).Select(i => $"line {i}\n").ToArray();
        var left = string.Concat(lines);
        var right = string.Concat(lines.Take(10).Append("early\n").Concat(lines.Skip(10)).Append("final"));
        var diff = new DiffView("Before", "After");
        var window = new Window { Width = 800, Height = 420, Content = diff };
        try
        {
            window.Show();
            diff.Show(left, right);
            await diff.ComparisonWork.WaitAsync(TimeSpan.FromSeconds(10));
            Pump(window);
            diff.Step(-1);
            await Settle(window);
            Assert.Equal("final", diff.RightPane.SelectedText);
            Assert.Contains(diff.RightPane.TextArea.TextView.VisualLines, line => line.FirstDocumentLine.LineNumber == diff.RightPane.Document.LineCount);
            diff.Step(-1);
            await Settle(window);
            Assert.Equal("early\n", diff.RightPane.SelectedText);
            Assert.Contains(diff.RightPane.TextArea.TextView.VisualLines, line => line.FirstDocumentLine.LineNumber == 11);
            diff.Step(1);
            await Settle(window);
            Assert.Equal("final", diff.RightPane.SelectedText);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("", "added", 0, 0)]
    [InlineData("head\n", "head\nlast", 5, 5)]
    [InlineData("head\nremoved", "head\n", 5, 5)]
    public async Task Navigation_reaches_empty_and_final_line_changes(string left, string right, int leftOffset, int rightOffset)
    {
        var diff = new DiffView("Before", "After");
        var window = new Window { Width = 800, Height = 420, Content = diff };
        try
        {
            window.Show();
            diff.Show(left, right);
            await diff.ComparisonWork.WaitAsync(TimeSpan.FromSeconds(10));
            Pump(window);
            Assert.True(diff.CanStep);
            diff.Step(1);
            await Settle(window);
            Assert.Equal(leftOffset, diff.LeftPane.CaretOffset);
            Assert.Equal(rightOffset, diff.RightPane.CaretOffset);
            Assert.Contains(diff.LeftPane.TextArea.TextView.VisualLines,
                line => line.FirstDocumentLine.LineNumber == diff.LeftPane.Document.GetLineByOffset(leftOffset).LineNumber);
            Assert.Contains(diff.RightPane.TextArea.TextView.VisualLines,
                line => line.FirstDocumentLine.LineNumber == diff.RightPane.Document.GetLineByOffset(rightOffset).LineNumber);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Replacing_and_closing_a_comparison_cancel_inflight_work_and_release_documents()
    {
        var diff = new DiffView("Before", "After");
        var window = new Window { Width = 800, Height = 420, Content = diff };
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        diff.BeforeComparison = token =>
        {
            if (Interlocked.Increment(ref calls) != 1) return;
            started.TrySetResult();
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
            canceled.TrySetResult(token.IsCancellationRequested);
            token.ThrowIfCancellationRequested();
        };
        try
        {
            window.Show();
            diff.Show("obsolete\n", "current\n");
            var old = diff.ComparisonWork;
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            diff.Show("latest\n", "current\n");
            var latest = diff.ComparisonWork;
            Assert.True(await canceled.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            await Task.WhenAll(old, latest).WaitAsync(TimeSpan.FromSeconds(10));
            Pump(window);
            Assert.Equal("latest\n", diff.LeftSource);
            Assert.Equal("latest\n", diff.LeftPane.Document.Text);
            Assert.Equal("current\n", diff.RightPane.Document.Text);
            Assert.Equal(1, diff.ChangeCount);

            var closingStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var closingCanceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            diff.BeforeComparison = token =>
            {
                closingStarted.TrySetResult();
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
                closingCanceled.TrySetResult(token.IsCancellationRequested);
                token.ThrowIfCancellationRequested();
            };
            diff.Show("closing\n", "current\n");
            var closing = diff.ComparisonWork;
            await closingStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            window.Close();
            Assert.True(await closingCanceled.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            await closing.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(diff.LeftPane.Document);
            Assert.Null(diff.RightPane.Document);
        }
        finally { window.Close(); }
    }

    private static int TopLine(TextEditor editor)
    {
        var view = editor.TextArea.TextView;
        return view.GetDocumentLineByVisualTop(view.ScrollOffset.Y).LineNumber;
    }

    private static void MoveToLine(TextEditor editor, int line)
    {
        var view = editor.TextArea.TextView;
        var scroll = Assert.Single(editor.GetVisualDescendants().OfType<ScrollViewer>());
        scroll.Offset = new Vector(scroll.Offset.X, view.GetVisualTopByDocumentLine(line));
    }

    private static void Pump(Window window)
    {
        for (var i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    }

    private static unsafe int MarkerDifference(WriteableBitmap baseline, WriteableBitmap frame, Window window, Control marker,
        AvaloniaEdit.Rendering.TextView textView, AvaloniaEdit.Rendering.VisualLine line)
    {
        var origin = marker.TranslatePoint(default, window)!.Value;
        var left = (int)Math.Ceiling(origin.X);
        var top = (int)Math.Ceiling(origin.Y + line.VisualTop - textView.ScrollOffset.Y);
        var width = Math.Max(1, (int)Math.Floor(marker.Bounds.Width));
        var height = Math.Max(1, (int)Math.Floor(line.Height));
        using var before = baseline.Lock();
        using var after = frame.Lock();
        Assert.Equal(before.Size, after.Size);
        Assert.InRange(left + width, 1, after.Size.Width);
        Assert.InRange(top + height, 1, after.Size.Height);
        var oldPixels = (byte*)before.Address;
        var newPixels = (byte*)after.Address;
        var count = 0;
        for (var y = top; y < top + height; y++)
            for (var x = left; x < left + width; x++)
                if (*(uint*)(oldPixels + (y * before.RowBytes) + (x * 4))
                    != *(uint*)(newPixels + (y * after.RowBytes) + (x * 4))) count++;
        return count;
    }

    private static unsafe int ColorPixels(WriteableBitmap bitmap, Window window, Control control, Color color)
    {
        var origin = control.TranslatePoint(default, window)!.Value;
        using var buffer = bitmap.Lock();
        var pixels = (byte*)buffer.Address;
        var count = 0;
        for (var y = Math.Max(0, (int)origin.Y); y < Math.Min(buffer.Size.Height, origin.Y + control.Bounds.Height); y++)
            for (var x = Math.Max(0, (int)origin.X); x < Math.Min(buffer.Size.Width, origin.X + control.Bounds.Width); x++)
            {
                var pixel = pixels + y * buffer.RowBytes + x * 4;
                if (pixel[1] == color.G && Math.Max(pixel[0], pixel[2]) == Math.Max(color.R, color.B)
                    && Math.Min(pixel[0], pixel[2]) == Math.Min(color.R, color.B)) count++;
            }
        return count;
    }

    private static async Task Settle(Window window)
    {
        for (var i = 0; i < 4; i++) { Pump(window); await Task.Delay(10); }
        Pump(window);
    }

    private static async Task WaitForClipboard(Avalonia.Input.Platform.IClipboard clipboard, string expected)
    {
        for (var i = 0; i < 100; i++)
        {
            if (await clipboard.TryGetTextAsync() == expected) return;
            await Task.Delay(10);
        }
    }
}
