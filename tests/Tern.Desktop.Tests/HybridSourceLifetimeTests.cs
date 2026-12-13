using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Tern.Desktop.Editing;
using Tern.PreviewView;
using Tern.Rendering.Resources;

namespace Tern.Desktop.Tests;

public sealed class HybridSourceLifetimeTests
{
    [AvaloniaFact]
    public void Reparenting_keeps_a_decoration_but_final_detach_releases_it()
    {
        var decoration = new SourceDecoration(0, 1, 1, () => new DisposableButton());
        var first = new StackPanel();
        var second = new StackPanel();
        var root = new StackPanel { Children = { first, second } };
        var window = new Window { Width = 400, Height = 300, Content = root };
        try
        {
            window.Show();
            var control = Assert.IsType<DisposableButton>(decoration.Element);
            first.Children.Add(control);
            Pump(window);
            first.Children.Remove(control);
            second.Children.Add(control);
            Pump(window);
            Assert.False(control.Disposed);
            Assert.Same(control, decoration.Element);

            second.Children.Remove(control);
            Pump(window);
            Assert.True(control.Disposed);
            Assert.NotSame(control, decoration.Element);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Scrolling_ten_thousand_decorations_does_not_retain_visited_controls()
    {
        const int count = 10_000;
        var created = new List<WeakReference<DisposableButton>>();
        var disposed = 0;
        var generator = new HybridSourceGenerator();
        generator.SetContent(Enumerable.Range(0, count).Reverse().Select(index => new SourceDecoration(index * 2, 1, index + 1, () =>
        {
            var control = new DisposableButton(() => disposed++) { Width = 12, Height = 12, MinWidth = 0, MinHeight = 0, Padding = default };
            created.Add(new WeakReference<DisposableButton>(control));
            return control;
        })), () => true);
        var editor = new TextEditor { Text = string.Concat(Enumerable.Repeat("x\n", count)) };
        editor.TextArea.TextView.ElementGenerators.Add(generator);
        var window = new Window { Width = 500, Height = 360, Content = editor };
        try
        {
            window.Show();
            Pump(window);
            var focused = Assert.IsType<DisposableButton>(editor.GetVisualDescendants().OfType<DisposableButton>().First());
            window.Activate();
            editor.TextArea.Focus();
            Assert.True(focused.Focus(), $"focusable={focused.Focusable} visible={focused.IsEffectivelyVisible} enabled={focused.IsEffectivelyEnabled} attached={focused.IsAttachedToVisualTree()} disposed={focused.Disposed} top={TopLevel.GetTopLevel(focused) is not null}");
            Assert.True(focused.IsKeyboardFocusWithin);
            editor.TextArea.TextView.Redraw();
            Pump(window);
            Assert.Contains(editor.GetVisualDescendants(), visual => ReferenceEquals(visual, focused));
            Assert.True(focused.IsKeyboardFocusWithin);

            for (var line = 1; line <= count; line += 12)
            {
                editor.ScrollToLine(line);
                Pump(window);
            }
            editor.ScrollToLine(count);
            Pump(window);
            Assert.True(created.Count > 8_000, $"Only {created.Count} decorations were visited.");
            Assert.InRange(editor.GetVisualDescendants().OfType<DisposableButton>().Count(), 1, 60);
            Assert.True(disposed > 8_000, $"Only {disposed} detached controls were disposed.");

            AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
            Pump(window);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var alive = created.Count(reference => reference.TryGetTarget(out _));
            Assert.InRange(alive, 1, 80);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Mixed_ten_thousand_tasks_and_thumbnails_release_decoded_pixels_after_scrolling_and_close()
    {
        const int count = 10_000;
        using var bitmap = new SkiaSharp.SKBitmap(32, 20);
        bitmap.Erase(SkiaSharp.SKColors.SteelBlue);
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var uri = "data:image/png;base64," + Convert.ToBase64String(data.ToArray());
        var resolver = new SafeResourceResolver(new ResourceResolverOptions());
        var baseline = ImageView.LivePixels;
        var tasksCreated = 0;
        var imagesCreated = 0;
        var generator = new HybridSourceGenerator();
        generator.SetContent(Enumerable.Range(0, count).Select(index => new SourceDecoration(index * 2, 1, index + 1, () =>
        {
            if (index % 2 == 0)
            {
                tasksCreated++;
                return new CheckBox { Height = 20, MinHeight = 0, MinWidth = 0 };
            }
            imagesCreated++;
            return new SourceImageThumbnail(resolver, uri, "synthetic") { Width = 40, Height = 24 };
        })), () => true);
        var editor = new TextEditor { Text = string.Concat(Enumerable.Repeat("x\n", count)) };
        editor.TextArea.TextView.ElementGenerators.Add(generator);
        var window = new Window { Width = 500, Height = 360, Content = editor };
        try
        {
            window.Show();
            Pump(window);
            await WaitForAsync(() => editor.GetVisualDescendants().OfType<SourceImageThumbnail>().Any(thumbnail => thumbnail.IsLoaded), window);
            Assert.True(ImageView.LivePixels > baseline);
            for (var line = 1; line <= count; line += 8)
            {
                editor.ScrollToLine(line);
                Pump(window);
                if (line % 400 == 1) { await Task.Delay(1); Pump(window); }
            }
            editor.ScrollToLine(count);
            Pump(window);
            await WaitForAsync(() => editor.GetVisualDescendants().OfType<SourceImageThumbnail>().Any(thumbnail => thumbnail.IsLoaded), window);
            Assert.True(tasksCreated > 4_000, $"Only {tasksCreated} task controls were visited.");
            Assert.True(imagesCreated > 4_000, $"Only {imagesCreated} thumbnails were visited.");
            Assert.InRange(editor.GetVisualDescendants().OfType<SourceImageThumbnail>().Count(), 1, 60);
            Assert.InRange(ImageView.LivePixels - baseline, 1, 80L * 32 * 20);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
        await WaitForAsync(() => ImageView.ActiveDecodes == 0 && ImageView.LivePixels <= baseline, window);
        Assert.True(ImageView.LivePixels <= baseline);
    }

    private static async Task WaitForAsync(Func<bool> condition, Window window)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
            Pump(window);
        }
        Assert.True(condition(), "The image lifecycle did not settle.");
    }

    private static void Pump(Window window)
    {
        for (var round = 0; round < 3; round++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private sealed class DisposableButton(Action? onDispose = null) : Button, IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose()
        {
            if (Disposed) return;
            Disposed = true;
            onDispose?.Invoke();
        }
    }
}
