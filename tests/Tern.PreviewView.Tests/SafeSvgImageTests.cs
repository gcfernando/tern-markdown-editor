using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Tern.PreviewView.Tests;

public sealed class SafeSvgImageTests
{
    // Exact fetched Shields payload from the user-requested Python badge, including its embedded SVG logo.
    private static byte[] ActualBadge => Convert.FromBase64String("PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHdpZHRoPSIyMTMuNSIgaGVpZ2h0PSIyOCIgcm9sZT0iaW1nIiBhcmlhLWxhYmVsPSJQWVRIT046IE9CSkVDVCBNT0RFTCI+PHRpdGxlPlBZVEhPTjogT0JKRUNUIE1PREVMPC90aXRsZT48ZyBzaGFwZS1yZW5kZXJpbmc9ImNyaXNwRWRnZXMiPjxyZWN0IHdpZHRoPSI4OS41IiBoZWlnaHQ9IjI4IiBmaWxsPSIjNTU1Ii8+PHJlY3QgeD0iODkuNSIgd2lkdGg9IjEyNCIgaGVpZ2h0PSIyOCIgZmlsbD0iIzM3NzZhYiIvPjwvZz48ZyBmaWxsPSIjZmZmIiB0ZXh0LWFuY2hvcj0ibWlkZGxlIiBmb250LWZhbWlseT0iVmVyZGFuYSxHZW5ldmEsRGVqYVZ1IFNhbnMsc2Fucy1zZXJpZiIgdGV4dC1yZW5kZXJpbmc9Imdlb21ldHJpY1ByZWNpc2lvbiIgZm9udC1zaXplPSIxMDAiPjxpbWFnZSB4PSI5IiB5PSI3IiB3aWR0aD0iMTQiIGhlaWdodD0iMTQiIGhyZWY9ImRhdGE6aW1hZ2Uvc3ZnK3htbDtiYXNlNjQsUEhOMlp5Qm1hV3hzUFNKM2FHbDBaU0lnY205c1pUMGlhVzFuSWlCMmFXVjNRbTk0UFNJd0lEQWdNalFnTWpRaUlIaHRiRzV6UFNKb2RIUndPaTh2ZDNkM0xuY3pMbTl5Wnk4eU1EQXdMM04yWnlJK1BIUnBkR3hsUGxCNWRHaHZiand2ZEdsMGJHVStQSEJoZEdnZ1pEMGlUVEUwTGpJMUxqRTRiQzQ1TGpJdU56TXVNall1TlRrdU15NDBOUzR6TWk0ek5DNHpOQzR5TlM0ek5DNHhOaTR6TXk0eExqTXVNRFF1TWpZdU1ESXVNaTB1TURFdU1UTldPQzQxYkMwdU1EVXVOak10TGpFekxqVTFMUzR5TVM0ME5pMHVNall1TXpndExqTXVNekV0TGpNekxqSTFMUzR6TlM0eE9TMHVNelV1TVRRdExqTXpMakV0TGpNdU1EY3RMakkyTGpBMExTNHlNUzR3TWtnNExqYzNiQzB1TmprdU1EVXRMalU1TGpFMExTNDFMakl5TFM0ME1TNHlOeTB1TXpNdU16SXRMakkzTGpNMUxTNHlMak0yTFM0eE5TNHpOeTB1TVM0ek5TMHVNRGN1TXpJdExqQTBMakkzTFM0d01pNHlNWFl6TGpBMlNETXVNVGRzTFM0eU1TMHVNRE10TGpJNExTNHdOeTB1TXpJdExqRXlMUzR6TlMwdU1UZ3RMak0yTFM0eU5pMHVNell0TGpNMkxTNHpOUzB1TkRZdExqTXlMUzQxT1MwdU1qZ3RMamN6TFM0eU1TMHVPRGd0TGpFMExURXVNRFV0TGpBMUxURXVNak11TURZdE1TNHlNaTR4TmkweExqQTBMakkwTFM0NE55NHpNaTB1TnpFdU16WXRMalUzTGpRdExqUTBMalF5TFM0ek15NDBNaTB1TWpRdU5DMHVNVFl1TXpZdExqRXVNekl0TGpBMUxqSTBMUzR3TVdndU1UWnNMakEyTGpBeGFEZ3VNVFoyTFM0NE0wZzJMakU0YkMwdU1ERXRNaTQzTlMwdU1ESXRMak0zTGpBMUxTNHpOQzR4TVMwdU16RXVNVGN0TGpJNExqSTFMUzR5Tmk0ek1TMHVNak11TXpndExqSXVORFF0TGpFNExqVXhMUzR4TlM0MU9DMHVNVEl1TmpRdExqRXVOekV0TGpBMkxqYzNMUzR3TkM0NE5DMHVNRElnTVM0eU55NHdOWHB0TFRZdU15QXhMams0YkMwdU1qTXVNek10TGpBNExqUXhMakE0TGpReExqSXpMak0wTGpNekxqSXlMalF4TGpBNUxqUXhMUzR3T1M0ek15MHVNakl1TWpNdExqTTBMakE0TFM0ME1TMHVNRGd0TGpReExTNHlNeTB1TXpNdExqTXpMUzR5TWkwdU5ERXRMakE1TFM0ME1TNHdPWHB0TVRNdU1Ea2dNeTQ1Tld3dU1qZ3VNRFl1TXpJdU1USXVNelV1TVRndU16WXVNamN1TXpZdU16VXVNelV1TkRjdU16SXVOVGt1TWpndU56TXVNakV1T0RndU1UUWdNUzR3TkM0d05TQXhMakl6TFM0d05pQXhMakl6TFM0eE5pQXhMakEwTFM0eU5DNDROaTB1TXpJdU56RXRMak0yTGpVM0xTNDBMalExTFM0ME1pNHpNeTB1TkRJdU1qUXRMalF1TVRZdExqTTJMakE1TFM0ek1pNHdOUzB1TWpRdU1ESXRMakUyTFM0d01XZ3RPQzR5TW5ZdU9ESm9OUzQ0Tkd3dU1ERWdNaTQzTmk0d01pNHpOaTB1TURVdU16UXRMakV4TGpNeExTNHhOeTR5T1MwdU1qVXVNalV0TGpNeExqSTBMUzR6T0M0eUxTNDBOQzR4TnkwdU5URXVNVFV0TGpVNExqRXpMUzQyTkM0d09TMHVOekV1TURjdExqYzNMakEwTFM0NE5DNHdNUzB4TGpJM0xTNHdOQzB4TGpBM0xTNHhOQzB1T1MwdU1pMHVOek10TGpJMUxTNDFPUzB1TXkwdU5EVXRMak16TFM0ek5DMHVNelF0TGpJMUxTNHpOQzB1TVRZdExqTXpMUzR4TFM0ekxTNHdOQzB1TWpVdExqQXlMUzR5TGpBeExTNHhNM1l0TlM0ek5Hd3VNRFV0TGpZMExqRXpMUzQxTkM0eU1TMHVORFl1TWpZdExqTTRMak10TGpNeUxqTXpMUzR5TkM0ek5TMHVNaTR6TlMwdU1UUXVNek10TGpFdU15MHVNRFl1TWpZdExqQTBMakl4TFM0d01pNHhNeTB1TURGb05TNDROR3d1TmprdExqQTFMalU1TFM0eE5DNDFMUzR5TVM0ME1TMHVNamd1TXpNdExqTXlMakkzTFM0ek5TNHlMUzR6Tmk0eE5TMHVNell1TVMwdU16VXVNRGN0TGpNeUxqQTBMUzR5T0M0d01pMHVNakZXTmk0d04yZ3lMakE1YkM0eE5DNHdNWHB0TFRZdU5EY2dNVFF1TWpWc0xTNHlNeTR6TXkwdU1EZ3VOREV1TURndU5ERXVNak11TXpNdU16TXVNak11TkRFdU1EZ3VOREV0TGpBNExqTXpMUzR5TXk0eU15MHVNek11TURndExqUXhMUzR3T0MwdU5ERXRMakl6TFM0ek15MHVNek10TGpJekxTNDBNUzB1TURndExqUXhMakE0ZWlJdlBqd3ZjM1puUGc9PSIvPjx0ZXh0IHRyYW5zZm9ybT0ic2NhbGUoLjEpIiB4PSI1MzIuNSIgeT0iMTc1IiB0ZXh0TGVuZ3RoPSI0ODUiPlBZVEhPTjwvdGV4dD48dGV4dCB0cmFuc2Zvcm09InNjYWxlKC4xKSIgeD0iMTUxNSIgeT0iMTc1IiB0ZXh0TGVuZ3RoPSIxMDAwIiBmb250LXdlaWdodD0iYm9sZCI+T0JKRUNUIE1PREVMPC90ZXh0PjwvZz48L3N2Zz4=");

    [AvaloniaFact]
    public void Actual_shields_payload_keeps_intrinsic_dimensions_colors_text_and_logo()
    {
        Assert.True(SafeSvgImage.TryCreate(ActualBadge, out var control));
        Assert.NotNull(control);
        Assert.Equal("PYTHON: OBJECT MODEL", AutomationProperties.GetName(control));
        control.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        control.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        control.Measure(Size.Infinity);
        Assert.InRange(control.DesiredSize.Width, 213, 214);
        Assert.Equal(28, control.DesiredSize.Height);
        var window = new Window { Width = 300, Height = 80, Content = new Border { Padding = new Thickness(8), Child = control } };
        window.Show();
        try
        {
            Harness.Pump(window);
            using var frame = Harness.Capture(window);
            Assert.NotNull(frame);
            var origin = control.TranslatePoint(default, window)!.Value;
            Assert.Equal(Color.Parse("#555555"), Pixel(frame, (int)origin.X + 5, (int)origin.Y + 5));
            Assert.Equal(Color.Parse("#3776AB"), Pixel(frame, (int)origin.X + 100, (int)origin.Y + 5));
            Assert.True(WhitePixels(frame, (int)origin.X + 9, (int)origin.Y + 7, 14, 14) > 30, "The actual embedded Python logo must be drawn.");
            Assert.True(WhitePixels(frame, (int)origin.X + 102, (int)origin.Y + 7, 110, 15) > 100, "The actual right-hand text must be drawn.");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Worker_prepared_svg_preserves_the_rendered_nested_badge()
    {
        var bytes = ActualBadge;
        var expected = SvgRasterizer.RenderPng(bytes);
        Assert.NotNull(expected);
        var ownerThread = Environment.CurrentManagedThreadId;
        var preparation = await Task.Run(() =>
            (Thread: Environment.CurrentManagedThreadId, Svg: SvgRasterizer.Prepare(bytes, CancellationToken.None)));
        Assert.NotEqual(ownerThread, preparation.Thread);
        Assert.NotNull(preparation.Svg);
        Assert.Single(preparation.Svg.EmbeddedDocuments);
        Assert.True(preparation.Svg.Bytes > bytes.Length);
        Array.Fill(bytes, (byte)0);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.Run(() => SvgRasterizer.Render(preparation.Svg, CancellationToken.None)));
        var control = SvgRasterizer.CreateControl(preparation.Svg, CancellationToken.None);
        Assert.NotNull(control);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.Run(() => SvgRasterizer.RenderControl(control, CancellationToken.None)));
        using var canceledRender = new CancellationTokenSource();
        canceledRender.Cancel();
        Assert.Throws<OperationCanceledException>(() => SvgRasterizer.RenderControl(control, canceledRender.Token));
        using var raster = SvgRasterizer.Render(preparation.Svg, CancellationToken.None);
        Assert.NotNull(raster);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => SvgRasterizer.Finish(raster, cancellation.Token));
        var finished = await Task.Run(() =>
            (Thread: Environment.CurrentManagedThreadId, Bytes: SvgRasterizer.Finish(raster, CancellationToken.None)));
        Assert.NotEqual(ownerThread, finished.Thread);
        var actual = finished.Bytes;
        Assert.Equal(expected, actual);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Incremental_scene_creation_preserves_drawing_order_and_nested_image_output(bool nestedBadge)
    {
        var svg = "<svg width='100' height='100'><g opacity='.55'>" +
            string.Concat(Enumerable.Range(0, 700).Select(index =>
                $"<rect x='{index % 20 * 4}' y='{index % 25 * 3}' width='12' height='12' fill='#{index % 256:X2}60A0'/>")) +
            "</g></svg>";
        var bytes = nestedBadge ? ActualBadge : Encoding.UTF8.GetBytes(svg);
        var expected = SvgRasterizer.RenderPng(bytes);
        Assert.NotNull(expected);
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, CancellationToken.None);
        Assert.NotNull(creation);
        var slices = 0;
        while (!creation.IsComplete)
        {
            SvgRasterizer.AdvanceCreateControl(creation);
            slices++;
        }
        if (!nestedBadge) Assert.True(slices > 1, "A many-node scene must yield between preparation slices.");
        var control = Assert.IsAssignableFrom<Control>(creation.Control);
        using var raster = SvgRasterizer.RenderControl(control, CancellationToken.None);
        Assert.NotNull(raster);
        Assert.Equal(expected, await Task.Run(() => SvgRasterizer.Finish(raster, CancellationToken.None)));
    }

    [AvaloniaTheory]
    [InlineData("visible")]
    [InlineData("clip")]
    [InlineData("nested")]
    public async Task Single_complex_path_yields_between_geometry_slices_without_changing_output(string location)
    {
        var path = "M10 10 " + string.Concat(Enumerable.Range(0, 6_000).Select(index =>
            $"L{10 + index % 80} {10 + index * 17 % 80} ")) + "Z";
        var shape = $"<path d='{path}' fill='#3478AB' fill-rule='evenodd'/>";
        var content = location == "clip"
            ? $"<defs><clipPath id='cut'>{shape}</clipPath></defs><rect width='100' height='100' fill='red' clip-path='url(#cut)'/>"
            : shape;
        var svg = $"<svg width='100' height='100'>{content}</svg>";
        if (location == "nested")
            svg = "<svg width='100' height='100'><image width='100' height='100' href='data:image/svg+xml;base64,"
                + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg)) + "'/></svg>";

        var bytes = Encoding.UTF8.GetBytes(svg);
        var expected = SvgRasterizer.RenderPng(bytes);
        Assert.NotNull(expected);
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, CancellationToken.None);
        Assert.NotNull(creation);
        var slices = 0;
        var maximumMilliseconds = 0d;
        while (!creation.IsComplete)
        {
            var started = Stopwatch.GetTimestamp();
            SvgRasterizer.AdvanceCreateControl(creation);
            maximumMilliseconds = Math.Max(maximumMilliseconds, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            slices++;
        }

        Assert.True(slices >= 75, $"Complex path construction used only {slices} UI slices.");
        TestContext.Current.TestOutputHelper!.WriteLine($"Path construction: {slices} UI slices; longest {maximumMilliseconds:F3} ms.");
        using var raster = SvgRasterizer.RenderControl(Assert.IsAssignableFrom<Control>(creation.Control), CancellationToken.None);
        Assert.NotNull(raster);
        Assert.Equal(expected, await Task.Run(() => SvgRasterizer.Finish(raster, CancellationToken.None)));
    }

    [AvaloniaTheory]
    [InlineData("polygon", false)]
    [InlineData("polyline", false)]
    [InlineData("polygon", true)]
    [InlineData("polyline", true)]
    public async Task Single_complex_polygon_yields_between_geometry_slices_without_changing_output(string kind, bool clip)
    {
        var points = string.Concat(Enumerable.Range(0, 6_000).Select(index =>
            $"{10 + index % 80},{10 + index * 17 % 80} "));
        var shape = $"<{kind} points='{points}' fill='#3478AB' stroke='#CC5522'/>";
        var content = clip
            ? $"<defs><clipPath id='cut'>{shape}</clipPath></defs><rect width='100' height='100' fill='red' clip-path='url(#cut)'/>"
            : shape;
        var bytes = Encoding.UTF8.GetBytes($"<svg width='100' height='100'>{content}</svg>");
        var expected = SvgRasterizer.RenderPng(bytes);
        Assert.NotNull(expected);
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, CancellationToken.None);
        Assert.NotNull(creation);
        var slices = 0;
        while (!creation.IsComplete)
        {
            SvgRasterizer.AdvanceCreateControl(creation);
            slices++;
        }

        Assert.True(slices >= 75, $"Complex {kind} construction used only {slices} UI slices.");
        using var raster = SvgRasterizer.RenderControl(Assert.IsAssignableFrom<Control>(creation.Control), CancellationToken.None);
        Assert.NotNull(raster);
        Assert.Equal(expected, await Task.Run(() => SvgRasterizer.Finish(raster, CancellationToken.None)));
    }

    [AvaloniaFact]
    public async Task Large_clip_shape_collection_yields_during_validation_and_construction()
    {
        var shapes = string.Concat(Enumerable.Range(0, 2_048).Select(index =>
            $"<rect x='{index % 80}' y='{index * 17 % 80}' width='5' height='5'/>"));
        var svg = "<svg width='100' height='100'><defs><clipPath id='cut'>" + shapes
            + "</clipPath></defs><rect width='100' height='100' fill='red' clip-path='url(#cut)'/></svg>";
        var bytes = Encoding.UTF8.GetBytes(svg);
        var expected = SvgRasterizer.RenderPng(bytes);
        Assert.NotNull(expected);
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, CancellationToken.None);
        Assert.NotNull(creation);
        var slices = 0;
        while (!creation.IsComplete)
        {
            SvgRasterizer.AdvanceCreateControl(creation);
            slices++;
        }

        Assert.True(slices >= 60, $"Clip validation and construction used only {slices} UI slices.");
        using var raster = SvgRasterizer.RenderControl(Assert.IsAssignableFrom<Control>(creation.Control), CancellationToken.None);
        Assert.NotNull(raster);
        Assert.Equal(expected, await Task.Run(() => SvgRasterizer.Finish(raster, CancellationToken.None)));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sliced_clip_construction_rejects_late_invalid_shapes_and_honors_cancellation(bool cancel)
    {
        var shapes = string.Concat(Enumerable.Repeat("<rect width='1' height='1'/>", 1_024))
            + (cancel ? "" : "<g/>");
        var svg = "<svg width='10' height='10'><defs><clipPath id='cut'>" + shapes
            + "</clipPath></defs><rect width='10' height='10' clip-path='url(#cut)'/></svg>";
        using var cancellation = new CancellationTokenSource();
        var bytes = Encoding.UTF8.GetBytes(svg);
        if (!cancel) Assert.Null(SvgRasterizer.RenderPng(bytes));
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, cancellation.Token));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, cancellation.Token);
        Assert.NotNull(creation);
        if (cancel)
        {
            for (var index = 0; index < 19 && !creation.IsComplete; index++)
                SvgRasterizer.AdvanceCreateControl(creation);
            Assert.False(creation.IsComplete);
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => SvgRasterizer.AdvanceCreateControl(creation));
        }
        else while (!creation.IsComplete) SvgRasterizer.AdvanceCreateControl(creation);
        Assert.Null(creation.Control);
    }

    [AvaloniaTheory]
    [InlineData("evenodd")]
    [InlineData("nonzero")]
    public async Task Worker_prepared_path_commands_preserve_curves_arcs_figures_and_fill_rule(string fillRule)
    {
        var svg = "<svg width='100' height='100'><path fill='red' fill-rule='" + fillRule + "' d='"
            + "F1 M5 5 L30 5 H35 V10 C40 15 45 15 50 10 S60 5 65 15 "
            + "Q70 30 80 20 T90 30 A10 8 20 1 0 70 50 Z "
            + "M25 25 l20 0 v20 h-20 z'/></svg>";
        var bytes = Encoding.UTF8.GetBytes(svg);
        var expected = SvgRasterizer.RenderPng(bytes);
        Assert.NotNull(expected);
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, CancellationToken.None);
        Assert.NotNull(creation);
        while (!creation.IsComplete) SvgRasterizer.AdvanceCreateControl(creation);
        using var raster = SvgRasterizer.RenderControl(Assert.IsAssignableFrom<Control>(creation.Control), CancellationToken.None);
        Assert.NotNull(raster);
        Assert.Equal(expected, await Task.Run(() => SvgRasterizer.Finish(raster, CancellationToken.None)));
    }

    [AvaloniaFact]
    public async Task Complex_path_slicing_observes_cancellation_and_does_not_prepare_unused_definitions()
    {
        var path = "M0 0 " + string.Concat(Enumerable.Repeat("L1 1 ", 6_000));
        var svg = $"<svg width='10' height='10'><path d='{path}'/></svg>";
        using var cancellation = new CancellationTokenSource();
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(Encoding.UTF8.GetBytes(svg), cancellation.Token));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, cancellation.Token);
        Assert.NotNull(creation);
        SvgRasterizer.AdvanceCreateControl(creation);
        Assert.False(creation.IsComplete);
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => SvgRasterizer.AdvanceCreateControl(creation));
        Assert.Null(creation.Control);

        var unused = "<svg width='10' height='10'><defs><path d='M0 0 "
            + string.Concat(Enumerable.Repeat("L1 1 ", 10_001))
            + "'/></defs><rect width='10' height='10' fill='red'/></svg>";
        var bytes = Encoding.UTF8.GetBytes(unused);
        var expected = SvgRasterizer.RenderPng(bytes);
        Assert.NotNull(expected);
        var unusedPrepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.NotNull(unusedPrepared);
        var unusedCreation = SvgRasterizer.BeginCreateControl(unusedPrepared, CancellationToken.None);
        Assert.NotNull(unusedCreation);
        while (!unusedCreation.IsComplete) SvgRasterizer.AdvanceCreateControl(unusedCreation);
        using var raster = SvgRasterizer.RenderControl(Assert.IsAssignableFrom<Control>(unusedCreation.Control), CancellationToken.None);
        Assert.NotNull(raster);
        Assert.Equal(expected, await Task.Run(() => SvgRasterizer.Finish(raster, CancellationToken.None)));
    }

    [AvaloniaTheory]
    [InlineData("multiple")]
    [InlineData("reused-clip")]
    public async Task Prepared_paths_keep_the_shared_geometry_operation_budget(string scenario)
    {
        var path = "M0 0 " + string.Concat(Enumerable.Repeat("L1 1 ", 3_000));
        var content = scenario == "reused-clip"
            ? $"<defs><clipPath id='cut'><path d='{path}'/></clipPath></defs>"
                + string.Concat(Enumerable.Repeat("<rect width='1' height='1' clip-path='url(#cut)'/>", 4))
            : string.Concat(Enumerable.Repeat($"<path d='{path}'/>", 4));
        var bytes = Encoding.UTF8.GetBytes($"<svg width='10' height='10'>{content}</svg>");
        Assert.Null(SvgRasterizer.RenderPng(bytes));
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, CancellationToken.None);
        Assert.NotNull(creation);
        while (!creation.IsComplete) SvgRasterizer.AdvanceCreateControl(creation);
        Assert.Null(creation.Control);
    }

    [AvaloniaFact]
    public async Task Paths_and_polygons_share_the_same_geometry_operation_budget()
    {
        var path = "M0 0 " + string.Concat(Enumerable.Repeat("L1 1 ", 6_000));
        var points = string.Concat(Enumerable.Repeat("1,1 ", 4_000));
        var bytes = Encoding.UTF8.GetBytes($"<svg width='10' height='10'><path d='{path}'/><polygon points='{points}'/></svg>");
        Assert.Null(SvgRasterizer.RenderPng(bytes));
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, CancellationToken.None);
        Assert.NotNull(creation);
        while (!creation.IsComplete) SvgRasterizer.AdvanceCreateControl(creation);
        Assert.Null(creation.Control);
    }

    [AvaloniaFact]
    public async Task Prepared_path_rejects_data_changed_after_worker_preparation()
    {
        var bytes = Encoding.UTF8.GetBytes("<svg width='10' height='10'><path d='M0 0 L10 10'/></svg>");
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.NotNull(prepared);
        Assert.NotNull(SvgRasterizer.RenderPng(prepared, CancellationToken.None));
        prepared.Root.Descendants().Single(element => element.Name.LocalName == "path").SetAttributeValue("d", "M0 0 L1 1");
        Assert.Null(SvgRasterizer.RenderPng(prepared, CancellationToken.None));
        var creation = SvgRasterizer.BeginCreateControl(prepared, CancellationToken.None);
        Assert.NotNull(creation);
        while (!creation.IsComplete) SvgRasterizer.AdvanceCreateControl(creation);
        Assert.Null(creation.Control);
    }

    [AvaloniaFact]
    public async Task Prepared_polygon_rejects_points_or_kind_changed_after_worker_preparation()
    {
        var bytes = Encoding.UTF8.GetBytes("<svg width='10' height='10'><polygon points='0,0 10,10 10,0'/></svg>");
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.NotNull(prepared);
        var polygon = prepared.Root.Descendants().Single(element => element.Name.LocalName == "polygon");
        polygon.SetAttributeValue("points", "0,0 5,5 5,0");
        Assert.Null(SvgRasterizer.RenderPng(prepared, CancellationToken.None));
        polygon.SetAttributeValue("points", "0,0 10,10 10,0");
        polygon.Name = "polyline";
        Assert.Null(SvgRasterizer.RenderPng(prepared, CancellationToken.None));
    }

    [AvaloniaFact]
    public async Task Incremental_scene_creation_observes_cancellation_between_slices()
    {
        var svg = "<svg width='20' height='20'>" +
            string.Concat(Enumerable.Repeat("<rect width='1' height='1'/>", 700)) + "</svg>";
        using var cancellation = new CancellationTokenSource();
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(Encoding.UTF8.GetBytes(svg), cancellation.Token));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, cancellation.Token);
        Assert.NotNull(creation);
        SvgRasterizer.AdvanceCreateControl(creation);
        Assert.False(creation.IsComplete);
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => SvgRasterizer.AdvanceCreateControl(creation));
        Assert.Null(creation.Control);
    }

    [AvaloniaFact]
    public async Task Many_runs_in_one_text_element_yield_without_changing_the_rendered_result()
    {
        var svg = "<svg width='640' height='60'><text x='320' y='35' text-anchor='middle' font-size='10'>" +
            string.Concat(Enumerable.Range(0, 320).Select(index =>
                $"<tspan fill='#{index % 256:X2}4070' opacity='.8'>A<tspan baseline-shift='sub' font-size='8'>B</tspan></tspan>")) +
            "</text></svg>";
        var bytes = Encoding.UTF8.GetBytes(svg);
        var expected = SvgRasterizer.RenderPng(bytes);
        Assert.NotNull(expected);
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, CancellationToken.None);
        Assert.NotNull(creation);
        var slices = 0;
        var maximumMilliseconds = 0d;
        while (!creation.IsComplete)
        {
            var started = Stopwatch.GetTimestamp();
            SvgRasterizer.AdvanceCreateControl(creation);
            maximumMilliseconds = Math.Max(maximumMilliseconds, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            slices++;
        }
        Assert.True(slices >= 8, $"Text layout used only {slices} UI slices.");
        TestContext.Current.TestOutputHelper!.WriteLine($"Text layout: {slices} UI slices; longest {maximumMilliseconds:F3} ms.");
        using var raster = SvgRasterizer.RenderControl(Assert.IsAssignableFrom<Control>(creation.Control), CancellationToken.None);
        Assert.NotNull(raster);
        Assert.Equal(expected, await Task.Run(() => SvgRasterizer.Finish(raster, CancellationToken.None)));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sliced_text_layout_rejects_late_invalid_runs_and_observes_cancellation(bool cancel)
    {
        var svg = "<svg width='20' height='20'><text>" +
            string.Concat(Enumerable.Repeat("<tspan>A</tspan>", 300)) +
            "<tspan dx='1 2'>B</tspan></text></svg>";
        using var cancellation = new CancellationTokenSource();
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(Encoding.UTF8.GetBytes(svg), cancellation.Token));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, cancellation.Token);
        Assert.NotNull(creation);
        SvgRasterizer.AdvanceCreateControl(creation);
        Assert.False(creation.IsComplete);
        if (cancel)
        {
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => SvgRasterizer.AdvanceCreateControl(creation));
        }
        else
        {
            while (!creation.IsComplete) SvgRasterizer.AdvanceCreateControl(creation);
        }
        Assert.Null(creation.Control);
    }

    [AvaloniaFact]
    public async Task Incremental_text_layout_preserves_positioning_and_rejects_an_excessive_run_count()
    {
        const string positioned = "<svg width='120' height='70'><text x='10' y='35' font-size='20'>A" +
            "<tspan x='35' dy='3' opacity='.5'>B<tspan dx='4' baseline-shift='super'>C</tspan></tspan>" +
            "<!-- spacing --><tspan y='50' fill='red'>D</tspan></text></svg>";
        var bytes = Encoding.UTF8.GetBytes(positioned);
        var expected = SvgRasterizer.RenderPng(bytes);
        Assert.NotNull(expected);
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, CancellationToken.None);
        Assert.NotNull(creation);
        while (!creation.IsComplete) SvgRasterizer.AdvanceCreateControl(creation);
        using var raster = SvgRasterizer.RenderControl(Assert.IsAssignableFrom<Control>(creation.Control), CancellationToken.None);
        Assert.NotNull(raster);
        Assert.Equal(expected, await Task.Run(() => SvgRasterizer.Finish(raster, CancellationToken.None)));

        var excessive = "<svg width='20' height='20'><text>" +
            string.Concat(Enumerable.Repeat("<tspan>A</tspan>", 1_025)) + "</text></svg>";
        var excessiveBytes = Encoding.UTF8.GetBytes(excessive);
        Assert.False(SafeSvgImage.TryCreate(excessiveBytes, out _));
        var excessivePrepared = await Task.Run(() => SvgRasterizer.Prepare(excessiveBytes, CancellationToken.None));
        Assert.NotNull(excessivePrepared);
        var excessiveCreation = SvgRasterizer.BeginCreateControl(excessivePrepared, CancellationToken.None);
        Assert.NotNull(excessiveCreation);
        while (!excessiveCreation.IsComplete) SvgRasterizer.AdvanceCreateControl(excessiveCreation);
        Assert.Null(excessiveCreation.Control);
    }

    [AvaloniaFact]
    public async Task Large_definition_content_is_validated_over_multiple_ui_slices()
    {
        var svg = "<svg width='20' height='20'><defs>" +
            string.Concat(Enumerable.Repeat("<rect width='1' height='1'/>", 1_024)) +
            "</defs><rect width='20' height='20' fill='red'/></svg>";
        var bytes = Encoding.UTF8.GetBytes(svg);
        var expected = SvgRasterizer.RenderPng(bytes);
        Assert.NotNull(expected);
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, CancellationToken.None);
        Assert.NotNull(creation);
        var slices = 0;
        while (!creation.IsComplete)
        {
            SvgRasterizer.AdvanceCreateControl(creation);
            slices++;
        }
        Assert.True(slices >= 12, $"Definition validation used only {slices} UI slices.");
        using var raster = SvgRasterizer.RenderControl(Assert.IsAssignableFrom<Control>(creation.Control), CancellationToken.None);
        Assert.NotNull(raster);
        Assert.Equal(expected, await Task.Run(() => SvgRasterizer.Finish(raster, CancellationToken.None)));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sliced_definitions_reject_invalid_content_and_observe_cancellation(bool cancel)
    {
        var svg = "<svg width='20' height='20'><defs>" +
            string.Concat(Enumerable.Repeat("<rect width='1' height='1'/>", 1_024)) +
            "<text>Not allowed inside definitions</text></defs></svg>";
        using var cancellation = new CancellationTokenSource();
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(Encoding.UTF8.GetBytes(svg), cancellation.Token));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, cancellation.Token);
        Assert.NotNull(creation);
        SvgRasterizer.AdvanceCreateControl(creation);
        Assert.False(creation.IsComplete);
        if (cancel)
        {
            cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => SvgRasterizer.AdvanceCreateControl(creation));
        }
        else
        {
            while (!creation.IsComplete) SvgRasterizer.AdvanceCreateControl(creation);
        }
        Assert.Null(creation.Control);
    }

    [AvaloniaFact]
    public async Task Incremental_creation_keeps_definitions_scoped_to_each_embedded_svg()
    {
        const string inner = "<svg width='10' height='10'><linearGradient id='paint'><stop offset='0' stop-color='red'/></linearGradient>"
            + "<rect width='10' height='10' fill='url(#paint)'/></svg>";
        var outer = "<svg width='20' height='10'><linearGradient id='paint'><stop offset='0' stop-color='blue'/></linearGradient>"
            + "<rect width='10' height='10' fill='url(#paint)'/><image x='10' width='10' height='10' href='data:image/svg+xml;base64,"
            + Convert.ToBase64String(Encoding.UTF8.GetBytes(inner)) + "'/></svg>";
        var bytes = Encoding.UTF8.GetBytes(outer);
        var expected = SvgRasterizer.RenderPng(bytes);
        Assert.NotNull(expected);
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.NotNull(prepared);
        var creation = SvgRasterizer.BeginCreateControl(prepared, CancellationToken.None);
        Assert.NotNull(creation);
        while (!creation.IsComplete) SvgRasterizer.AdvanceCreateControl(creation);
        using var raster = SvgRasterizer.RenderControl(Assert.IsAssignableFrom<Control>(creation.Control), CancellationToken.None);
        Assert.NotNull(raster);
        Assert.Equal(expected, await Task.Run(() => SvgRasterizer.Finish(raster, CancellationToken.None)));
    }

    [AvaloniaFact]
    public async Task Worker_preparation_keeps_nested_svg_in_the_shared_safety_budget()
    {
        var nested = "<svg width='10' height='10'>" + string.Concat(Enumerable.Repeat("<rect width='1' height='1'/>", 6)) + "</svg>";
        var outer = "<svg width='10' height='10'>" + string.Concat(Enumerable.Repeat("<rect width='1' height='1'/>", 9_995))
            + "<image href='data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(nested)) + "'/></svg>";
        var bytes = Encoding.UTF8.GetBytes(outer);
        var preparation = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.Null(preparation);
        Assert.Null(SvgRasterizer.RenderPng(bytes));
    }

    [AvaloniaFact]
    public void Raster_pixel_budget_includes_rounded_bitmap_dimensions()
    {
        var svg = Encoding.UTF8.GetBytes("<svg width='4096' height='3906.25'/>");
        var preparation = SvgRasterizer.Prepare(svg, CancellationToken.None);
        Assert.NotNull(preparation);
        using var raster = SvgRasterizer.Render(preparation, CancellationToken.None);
        Assert.NotNull(raster);
        var size = raster.Bitmap.PixelSize;
        Assert.InRange((long)size.Width * size.Height, 1, 16_000_000);
        Assert.True(size.Width >= 4096 * raster.Dpi / 96);
        Assert.True(size.Height >= 3906.25 * raster.Dpi / 96);
    }

    [AvaloniaFact]
    public async Task Worker_prepares_nested_images_but_does_not_resolve_ignored_description_content()
    {
        const string inner = "<svg width='10' height='10'><rect width='10' height='10' fill='red'/></svg>";
        var image = "<image href='data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(inner)) + "'/>";
        var svg = "<svg width='10' height='10'><desc><image href='file:///not-read.svg'/></desc><g>" + image + "</g></svg>";
        var bytes = Encoding.UTF8.GetBytes(svg);

        var preparation = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));

        Assert.NotNull(preparation);
        Assert.Single(preparation.EmbeddedDocuments);
        var expected = SvgRasterizer.RenderPng(bytes);
        Assert.NotNull(expected);
        Assert.Equal(expected, SvgRasterizer.RenderPng(preparation, CancellationToken.None));
        var embedded = preparation.Root.Descendants().Single(element => element.Name.LocalName == "g").Element("image")!;
        embedded.SetAttributeValue("href", "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes("<svg/>")));
        Assert.Null(SvgRasterizer.RenderPng(preparation, CancellationToken.None));
    }

    [Fact]
    public async Task Worker_rejects_unsafe_nested_xml_and_external_images_before_ui_dispatch()
    {
        const string inner = "<!DOCTYPE svg [<!ENTITY x SYSTEM 'file:///private.txt'>]><svg><text>&x;</text></svg>";
        var svg = "<svg width='10' height='10'><image href='data:image/svg+xml;base64,"
            + Convert.ToBase64String(Encoding.UTF8.GetBytes(inner)) + "'/></svg>";
        Assert.Null(await Task.Run(() => SvgRasterizer.Prepare(Encoding.UTF8.GetBytes(svg), CancellationToken.None)));

        const string external = "<svg width='10' height='10'><image href='https://example.com/image.svg'/></svg>";
        Assert.Null(await Task.Run(() => SvgRasterizer.Prepare(Encoding.UTF8.GetBytes(external), CancellationToken.None)));
    }

    [Fact]
    public async Task Worker_validates_outer_and_embedded_definition_scopes_before_ui_dispatch()
    {
        const string invalid = "<svg><linearGradient id='duplicate'/><linearGradient id='duplicate'/></svg>";
        Assert.Null(await Task.Run(() => SvgRasterizer.Prepare(Encoding.UTF8.GetBytes(invalid), CancellationToken.None)));
        var nested = "<svg><image href='data:image/svg+xml;base64,"
            + Convert.ToBase64String(Encoding.UTF8.GetBytes(invalid)) + "'/></svg>";
        Assert.Null(await Task.Run(() => SvgRasterizer.Prepare(Encoding.UTF8.GetBytes(nested), CancellationToken.None)));
    }

    [AvaloniaTheory]
    [InlineData("<!DOCTYPE svg [<!ENTITY x SYSTEM 'file:///private.txt'>]><svg><text>&x;</text></svg>")]
    [InlineData("<svg width='10' height='10'><script>alert(1)</script></svg>")]
    [InlineData("<svg width='10' height='10'><image href='https://example.com/track.svg'/></svg>")]
    public async Task Worker_preparation_never_makes_rejected_svg_renderable(string svg)
    {
        var bytes = Encoding.UTF8.GetBytes(svg);
        var preparation = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        if (preparation is not null) Assert.Null(SvgRasterizer.RenderPng(preparation, CancellationToken.None));
        Assert.Null(SvgRasterizer.RenderPng(bytes));
    }

    [AvaloniaTheory]
    [InlineData("M0 0 L")]
    [InlineData("M0 0 R1 1")]
    [InlineData("M0 0 A1 1 0 2 0 2 2")]
    [InlineData("M0 0 L1 1e")]
    public async Task Malformed_path_is_rejected_by_direct_prepared_and_incremental_rendering(string path)
    {
        var bytes = Encoding.UTF8.GetBytes($"<svg width='10' height='10'><path d='{path}'/></svg>");
        Control? direct = null;
        var directException = Record.Exception(() => SafeSvgImage.TryCreate(bytes, out direct));
        var prepared = await Task.Run(() => SvgRasterizer.Prepare(bytes, CancellationToken.None));
        Assert.NotNull(prepared);
        byte[]? rendered = null;
        var preparedException = Record.Exception(() => rendered = SvgRasterizer.RenderPng(prepared, CancellationToken.None));
        var creation = SvgRasterizer.BeginCreateControl(prepared, CancellationToken.None);
        Assert.NotNull(creation);
        Exception? incrementalException = null;
        while (!creation.IsComplete && incrementalException is null)
            incrementalException = Record.Exception(() => SvgRasterizer.AdvanceCreateControl(creation));

        Assert.Null(directException);
        Assert.Null(direct);
        Assert.Null(preparedException);
        Assert.Null(rendered);
        Assert.Null(incrementalException);
        Assert.Null(creation.Control);
    }

    [Fact]
    public void Worker_preparation_honors_cancellation_before_parsing()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => SvgRasterizer.Prepare(ActualBadge, cancellation.Token));
    }

    [AvaloniaTheory]
    [InlineData("<!DOCTYPE svg [<!ENTITY x SYSTEM 'file:///private.txt'>]><svg width='10' height='10'><text>&x;</text></svg>")]
    [InlineData("<svg width='10' height='10'><script>alert(1)</script></svg>")]
    [InlineData("<svg width='10' height='10' onload='alert(1)'/>")]
    [InlineData("<svg width='10' height='10'><image href='https://example.com/track.svg'/></svg>")]
    [InlineData("<svg width='10' height='10'><image href='file:///private.svg'/></svg>")]
    [InlineData("<svg width='10' height='10'><use href='#shape'/></svg>")]
    [InlineData("<svg width='10' height='10'><foreignObject/></svg>")]
    [InlineData("<svg width='10' height='10'><rect style='fill:red' width='10' height='10'/></svg>")]
    [InlineData("<svg width='10' height='10'><rect fill='url(https://example.com/paint)' width='10' height='10'/></svg>")]
    [InlineData("<svg width='10' height='10'><text font-family='https://example.com/font'>x</text></svg>")]
    [InlineData("<svg width='4097' height='1'/>")]
    [InlineData("<svg width='4096' height='4096'/>")]
    [InlineData("<svg width='10' height='10'><g transform='scale(1000000) scale(1000000)'/></svg>")]
    public void Active_external_or_over_budget_content_is_rejected(string svg)
    {
        Assert.False(SafeSvgImage.TryCreate(Encoding.UTF8.GetBytes(svg), out var control));
        Assert.Null(control);
    }

    [AvaloniaFact]
    public void Nested_images_depth_and_geometry_share_the_same_limits()
    {
        var svg = "<svg width='10' height='10'><path d='M0 0 L1 1'/></svg>";
        for (var depth = 0; depth < 9; depth++)
            svg = "<svg width='10' height='10'><image href='data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg)) + "'/></svg>";
        Assert.False(SafeSvgImage.TryCreate(Encoding.UTF8.GetBytes(svg), out _));
        var deep = "<svg width='10' height='10'>" + string.Concat(Enumerable.Repeat("<g>", 33)) + string.Concat(Enumerable.Repeat("</g>", 33)) + "</svg>";
        Assert.False(SafeSvgImage.TryCreate(Encoding.UTF8.GetBytes(deep), out _));
        var many = "<svg width='10' height='10'>" + string.Concat(Enumerable.Repeat("<rect width='1' height='1'/>", 10_001)) + "</svg>";
        Assert.False(SafeSvgImage.TryCreate(Encoding.UTF8.GetBytes(many), out _));
        var path = "<svg width='10' height='10'><path d='M0 0 " + string.Concat(Enumerable.Repeat("L1 1 ", 10_001)) + "'/></svg>";
        Assert.False(SafeSvgImage.TryCreate(Encoding.UTF8.GetBytes(path), out _));
        Assert.False(SafeSvgImage.TryCreate(new byte[1024 * 1024 + 1], out _));
    }

    [AvaloniaFact]
    public void Local_gradient_clip_and_transform_primitives_are_accepted()
    {
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" width="100" height="20">
              <defs>
                <linearGradient id="paint" x2="0" y2="100%"><stop offset="0" stop-color="#bbb" stop-opacity=".1"/><stop offset="1" stop-opacity=".1"/></linearGradient>
                <clipPath id="round"><rect width="100" height="20" rx="3"/></clipPath>
              </defs>
              <g clip-path="url(#round)" transform="translate(1,0) scale(.9)">
                <rect width="100" height="20" fill="#555"/><rect width="100" height="20" fill="url(#paint)"/>
              </g>
            </svg>
            """;
        Assert.True(SafeSvgImage.TryCreate(Encoding.UTF8.GetBytes(svg), out _));
    }

    [AvaloniaFact]
    public void Actual_plain_shields_payload_keeps_gradient_clip_and_blurred_shadow()
    {
        const string svg = """<svg xmlns="http://www.w3.org/2000/svg" width="116" height="20" role="img" aria-label="Format: Markdown"><title>Format: Markdown</title><filter id="blur"><feGaussianBlur stdDeviation="16"/></filter><linearGradient id="s" x2="0" y2="100%"><stop offset="0" stop-color="#bbb" stop-opacity=".1"/><stop offset="1" stop-opacity=".1"/></linearGradient><clipPath id="r"><rect width="116" height="20" rx="3"/></clipPath><g clip-path="url(#r)"><rect width="49" height="20" fill="#555"/><rect x="49" width="67" height="20" fill="#7c3aed"/><rect width="116" height="20" fill="url(#s)"/></g><g fill="#fff" text-anchor="middle" font-family="Verdana,Geneva,DejaVu Sans,sans-serif" text-rendering="geometricPrecision" font-size="110"><g transform="scale(.1)"><g aria-hidden="true" fill="#010101"><text x="255" y="150" fill-opacity=".8" filter="url(#blur)" textLength="390">Format</text><text x="255" y="150" fill-opacity=".3" textLength="390">Format</text></g><text x="255" y="140" textLength="390">Format</text></g><g transform="scale(.1)"><g aria-hidden="true" fill="#010101"><text x="815" y="150" fill-opacity=".8" filter="url(#blur)" textLength="570">Markdown</text><text x="815" y="150" fill-opacity=".3" textLength="570">Markdown</text></g><text x="815" y="140" textLength="570">Markdown</text></g></g></svg>""";
        Assert.True(SafeSvgImage.TryCreate(Encoding.UTF8.GetBytes(svg), out var control));
        Assert.NotNull(control);
        control.Measure(Size.Infinity);
        Assert.Equal(new Size(116, 20), control.DesiredSize);
        Assert.Equal("Format: Markdown", AutomationProperties.GetName(control));
    }
    private static int WhitePixels(WriteableBitmap bitmap, int x, int y, int width, int height)
    {
        var count = 0;
        for (var row = y; row < y + height; row++)
            for (var column = x; column < x + width; column++)
            {
                var pixel = Pixel(bitmap, column, row);
                if (pixel.R > 230 && pixel.G > 230 && pixel.B > 230) count++;
            }
        return count;
    }

    private static unsafe Color Pixel(WriteableBitmap bitmap, int x, int y)
    {
        using var buffer = bitmap.Lock();
        var pixel = (byte*)buffer.Address + y * buffer.RowBytes + x * 4;
        return buffer.Format == Avalonia.Platform.PixelFormat.Rgba8888
            ? Color.FromArgb(pixel[3], pixel[0], pixel[1], pixel[2])
            : Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }
}
