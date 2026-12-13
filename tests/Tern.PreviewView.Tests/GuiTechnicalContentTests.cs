using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using System.Runtime.CompilerServices;
using Tern.Rendering.Preview;

namespace Tern.PreviewView.Tests;

public sealed class GuiTechnicalContentTests
{
    [AvaloniaFact]
    public async Task Repeated_image_inspection_releases_closed_windows()
    {
        using var bitmap = new WriteableBitmap(new PixelSize(80, 60), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var encoded = new MemoryStream();
        bitmap.Save(encoded, new PngBitmapEncoderOptions());
        var (owner, preview) = Harness.Show(Harness.Build($"![Synthetic image](data:image/png;base64,{Convert.ToBase64String(encoded.ToArray())})"));
        try
        {
            var source = Assert.Single(Harness.All<ImageView>(preview));
            for (var attempt = 0; attempt < 200 && source.State == ImageState.Loading; attempt++) await Task.Delay(10);
            Assert.Equal(ImageState.Loaded, source.State);
            var open = Assert.Single(Harness.All<Button>(source), button => Equals(button.Content, "Inspect image"));
            var windows = new List<WeakReference>();
            for (var round = 0; round < 100; round++)
            {
                windows.Add(OpenAndCloseImageInspector(owner, open));
                if ((round + 1) % 20 != 0) continue;
                for (var attempt = 0; attempt < 40 && windows.Count(window => window.IsAlive) > 1; attempt++)
                {
                    Dispatcher.UIThread.RunJobs();
                    await Task.Delay(25);
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                }
                Assert.True(windows.Count(window => window.IsAlive) <= 1,
                    $"{windows.Count(window => window.IsAlive)} of {round + 1} closed image inspectors stayed in memory.");
            }
        }
        finally { owner.Close(); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndCloseImageInspector(Window owner, Button open)
    {
        open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var inspector = Assert.Single(owner.OwnedWindows);
        var reference = new WeakReference(inspector);
        inspector.Close();
        Harness.Pump(owner);
        return reference;
    }

    [Theory]
    [InlineData(1366, 728, 1)]
    [InlineData(1920, 1040, 1.5)]
    [InlineData(640, 480, 2.5)]
    public void Inspector_limits_fit_scaled_work_area_and_allow_smaller_windows(int width, int height, double scale)
    {
        var work = new PixelRect(30, 20, width, height);
        var decoration = new Size(16, 40);
        var limits = InspectorWindowGeometry.FitLimits(360, 300, work, scale, decoration);
        Assert.InRange(limits.MaxWidth + decoration.Width, 0, width / scale);
        Assert.InRange(limits.MaxHeight + decoration.Height, 0, height / scale);
        Assert.InRange(limits.MinWidth, 1, limits.MaxWidth);
        Assert.InRange(limits.MinHeight, 1, limits.MaxHeight);
        if (width / scale - 32 < 360) Assert.True(limits.MinWidth < 360);
        if (height / scale - 56 < 300) Assert.True(limits.MinHeight < 300);
    }

    [AvaloniaFact]
    public void Larger_diagram_reuses_layout_and_supports_zoom_fit_reset_and_keyboard_exit()
    {
        var document = Harness.Build("```mermaid\nflowchart LR\n A[Long descriptive first step] --> B[Review the result]\n```");
        var (window, preview) = Harness.Show(document);
        try
        {
            var open = Harness.All<Button>(preview).Single(b => Equals(b.Content, "Open larger view"));
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var larger = Assert.IsType<DiagramWindow>(Assert.Single(window.OwnedWindows)); Harness.Pump(larger);
            var diagram = Assert.Single(Harness.All<DiagramControl>(larger));
            void Click(string label) => Harness.All<Button>(larger).Single(b => Equals(b.Content, label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click("Zoom in"); Assert.True(diagram.Zoom > 1);
            Click("Zoom out"); Assert.Equal(1, diagram.Zoom);
            Click("Fit width"); Assert.Null(diagram.Zoom);
            Click("Reset"); Assert.Equal(1, diagram.Zoom);
            larger.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Assert.Empty(window.OwnedWindows); Assert.Same(document, preview.Document);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Diagram_inspector_keeps_controls_reachable_and_restores_focus_after_the_block_is_removed()
    {
        var document = Harness.Build("```mermaid\nflowchart LR\n A[First] --> B[Second]\n```");
        var (owner, preview) = Harness.Show(document);
        try
        {
            var open = Harness.All<Button>(preview).Single(b => Equals(b.Content, "Open larger view"));
            Assert.True(open.Focus());
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var inspector = Assert.IsType<DiagramWindow>(Assert.Single(owner.OwnedWindows));
            Assert.True(inspector.CanResize);
            Assert.True(inspector.CanMaximize);
            inspector.MinWidth = 0;
            inspector.MinHeight = 0;
            inspector.Width = 300;
            inspector.Height = 200;
            Harness.Pump(inspector, 8);
            var header = Assert.Single(Harness.All<ScrollViewer>(inspector), s => AutomationProperties.GetName(s) == "Inspector controls");
            var buttons = Harness.All<Button>(inspector).Where(b => b.Content is string).ToArray();
            Assert.Equal(5, buttons.Length);
            Assert.True(header.Viewport.Height > 0);
            foreach (var button in buttons)
                Assert.InRange(button.Bounds.Width, 1, header.Viewport.Width + 1);
            var close = Assert.Single(buttons, b => Equals(b.Content, "Close"));
            close.BringIntoView();
            Harness.Pump(inspector);
            Assert.True(close.Focus());

            inspector.Close();
            Harness.Pump(owner);
            Assert.True(open.IsFocused);
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            inspector = Assert.IsType<DiagramWindow>(Assert.Single(owner.OwnedWindows));
            preview.Document = Harness.Build("# Replacement");
            Harness.Pump(owner, 8);
            inspector.Close();
            Harness.Pump(owner);
            Assert.True(preview.IsFocused);
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task Image_inspector_keeps_its_lease_and_manual_zoom_when_preview_is_replaced()
    {
        using var bitmap = new WriteableBitmap(new PixelSize(1200, 900), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var encoded = new MemoryStream();
        bitmap.Save(encoded, new PngBitmapEncoderOptions());
        var data = Convert.ToBase64String(encoded.ToArray());
        var paragraphs = string.Join("\n\n", Enumerable.Range(0, 400).Select(i => $"Paragraph {i} with enough text to occupy the reading column."));
        var (owner, preview) = Harness.Show(Harness.Build($"![A large image](data:image/png;base64,{data})\n\n{paragraphs}"));
        try
        {
            var source = Assert.Single(Harness.All<ImageView>(preview));
            for (var i = 0; i < 200 && source.State == ImageState.Loading; i++) await Task.Delay(10);
            Assert.Equal(ImageState.Loaded, source.State);
            var open = Assert.Single(Harness.All<Button>(source), b => Equals(b.Content, "Inspect image"));
            Assert.True(open.Focus());
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var inspector = Assert.Single(owner.OwnedWindows);
            Harness.Pump(inspector, 8);
            Assert.True(inspector.CanResize);
            Assert.True(inspector.CanMaximize);
            var transform = Assert.Single(Harness.All<LayoutTransformControl>(inspector));
            double Scale() => (transform.LayoutTransform as ScaleTransform)?.ScaleX ?? 1;
            void Click(string label) => Assert.Single(Harness.All<Button>(inspector), b => Equals(b.Content, label))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.InRange(Scale(), .01, .99);
            Click("Reset");
            Assert.Equal(1, Scale());
            inspector.Width = 600;
            inspector.Height = 400;
            Harness.Pump(inspector, 8);
            Assert.Equal(1, Scale());
            var scroll = Assert.Single(Harness.All<ScrollViewer>(inspector), s => ReferenceEquals(s.Content, transform));
            Assert.True(scroll.Extent.Width > scroll.Viewport.Width && scroll.Extent.Height > scroll.Viewport.Height);
            scroll.Offset = new Vector(50, 60);
            Harness.Pump(inspector);
            var offset = scroll.Offset;
            Assert.Equal(new Vector(50, 60), offset);
            inspector.Width = 560;
            inspector.Height = 380;
            Harness.Pump(inspector, 8);
            Assert.Equal(1, Scale());
            Assert.Equal(offset, scroll.Offset);
            Click("Zoom in");
            Assert.True(Scale() > 1);
            Click("Fit image");
            Harness.Pump(inspector, 8);
            Assert.InRange(Scale(), .01, .99);

            var inspected = Assert.IsType<Bitmap>(Assert.Single(Harness.All<Image>(inspector)).Source);
            preview.ScrollToSourceLine(601);
            Harness.Pump(owner, 8);
            Assert.Empty(Harness.All<ImageView>(preview));
            await preview.ImageCleanupCompletion.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(ImageView.LivePixels > 0);
            Assert.Equal(new PixelSize(1200, 900), inspected.PixelSize);
            inspector.Close();
            Harness.Pump(owner);
            Assert.Equal(0, ImageView.LivePixels);
            Assert.True(preview.IsFocused);
        }
        finally
        {
            owner.Close();
            Dispatcher.UIThread.RunJobs();
            await preview.ImageCleanupCompletion.WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    [AvaloniaFact]
    public void Unsupported_diagram_exposes_source_and_a_current_source_line_action()
    {
        var (window, preview) = Harness.Show(Harness.Build("# Example\n\n```mermaid\nunsupportedDiagram abc\n```"));
        try
        {
            int? line = null; preview.SourceLineActivated += (_, e) => line = e.Line;
            var code = Assert.Single(Harness.All<CodeBlockView>(preview));
            Assert.Contains("unsupportedDiagram abc", code.Code, StringComparison.Ordinal);
            Harness.All<Button>(preview).Single(b => Equals(b.Content, "Edit source")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(3, line);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Task_markers_in_an_informational_preview_cannot_request_mutation()
    {
        var document = Harness.Build("- [ ] A task\n");
        var (window, preview) = Harness.Show(document);
        try
        {
            var called = false; preview.TaskActivated += (_, _) => called = true;
            var marker = Assert.Single(Harness.All<CheckBox>(preview));
            Assert.False(preview.CanToggleTasks); Assert.False(marker.IsEnabled);
            marker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(called); Assert.Same(document, preview.Document);
        }
        finally { window.Close(); }
    }
}
