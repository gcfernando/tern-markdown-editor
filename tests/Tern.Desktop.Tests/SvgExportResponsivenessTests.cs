using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Tern.App.Commands;
using Tern.Desktop.Services;
using Tern.Export;
using Tern.Rendering.Preview;

namespace Tern.Desktop.Tests;

[CollectionDefinition("SVG export measurement", DisableParallelization = true)]
public sealed class SvgExportMeasurementDefinition;

[Collection("SVG export measurement")]
public sealed class SvgExportResponsivenessTests
{
    [AvaloniaTheory]
    [InlineData("rectangles")]
    [InlineData("path")]
    [InlineData("polygon")]
    [InlineData("clip")]
    public async Task Many_distinct_svg_images_export_while_another_note_accepts_input(string scenario)
    {
        const int imageCount = 12;
        using var evidence = new StressEvidence();
        using var fixture = new DesktopFixture();
        var markdown = new StringBuilder("# Synthetic SVG export\n\n");
        for (var image = 0; image < imageCount; image++)
        {
            var shapes = scenario switch
            {
                "path" => $"<path fill='#{image:X2}6080' d='M0 0 "
                    + string.Concat(Enumerable.Range(0, 3_000).Select(index => $"L{index % 320} {index * 17 % 100} "))
                    + "Z'/>",
                "polygon" => $"<polygon fill='#{image:X2}6080' points='"
                    + string.Concat(Enumerable.Range(0, 3_000).Select(index => $"{index % 320},{index * 17 % 100} "))
                    + "'/>",
                "clip" => "<defs><clipPath id='cut'>"
                    + string.Concat(Enumerable.Range(0, 1_200).Select(index =>
                        $"<rect x='{index % 320}' y='{index * 17 % 100}' width='4' height='4'/>"))
                    + $"</clipPath></defs><rect width='320' height='100' fill='#{image:X2}6080' clip-path='url(#cut)'/>",
                _ => string.Concat(Enumerable.Range(0, 400).Select(index =>
                    $"<rect x='{index % 40 * 8}' y='{index / 40 * 8}' width='8' height='8' fill='#{image:X2}{index % 256:X2}80'/>")),
            };
            await fixture.WriteAsync(FormattableString.Invariant($"image-{image}.svg"),
                $"<svg xmlns='http://www.w3.org/2000/svg' width='320' height='100'><g opacity='.8'>{shapes}</g></svg>");
            markdown.Append(CultureInfo.InvariantCulture, $"![Image {image}](image-{image}.svg)\n\n");
        }

        var tab = fixture.Shell.NewDocument("# Separate working note\n\n");
        await fixture.Window.RunCommandAsync(CommandIds.ViewSource);
        WorkflowStressTests.Pump(fixture);
        var durations = new ConcurrentQueue<(string Phase, double Milliseconds)>();
        var pixels = new ConcurrentQueue<long>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == "Tern.Desktop.SvgExport") current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((_, value, tags, _) =>
        {
            foreach (var tag in tags)
                if (tag.Key == "phase" && tag.Value is string phase) durations.Enqueue((phase, value));
        });
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => pixels.Enqueue(value));
        listener.Start();

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var options = new PdfExportOptions
        {
            Preview = ExportDefaults.PreviewOptions with
            {
                DocumentPath = Path.Combine(fixture.Docs, "export-source.md"),
                WorkspaceRoot = fixture.Docs,
            },
            SvgImageBytesWithCancellation = (data, token) =>
            {
                started.TrySetResult();
                return SvgExportRasterizer.Render(data, token);
            },
        };
        var export = Task.Run(() => PdfExporter.Export(markdown.ToString(), options, cancellation.Token), cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            var inputs = 0;
            while (!export.IsCompleted && inputs < 30)
            {
                evidence.Type(fixture, "working ");
                fixture.Window.EditorControl.ScrollToLine(1);
                inputs++;
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            var result = await export.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
            Assert.True(inputs > 0);
            Assert.Contains("working ", tab.CurrentText, StringComparison.Ordinal);
            Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(result.Data.AsSpan(0, 5)), StringComparison.Ordinal);
            Assert.False(result.Truncated);
            Assert.Empty(result.Warnings);
            Assert.True(durations.Count(sample => sample.Phase == "prepare") > imageCount,
                "Each complex SVG must yield between preparation callbacks.");
            Assert.Equal(imageCount, durations.Count(sample => sample.Phase == "render"));
            Assert.Equal(imageCount, pixels.Count);
            Assert.All(durations, sample => Assert.True(double.IsFinite(sample.Milliseconds) && sample.Milliseconds >= 0));
            Assert.All(pixels, count => Assert.InRange(count, 1, 16_000_000));
            TestContext.Current.TestOutputHelper!.WriteLine(JsonSerializer.Serialize(new
            {
                scope = "Headless synthetic PDF export and input; UI timings are dispatcher callback durations, not native input-to-paint.",
                scenario,
                inputEvents = inputs,
                durations = durations.Select(sample => new { sample.Phase, sample.Milliseconds }).ToArray(),
                rasterPixels = pixels.ToArray(),
                maximumPrimaryRasterBytesAt32Bits = pixels.Max() * 4,
            }));
            evidence.Complete();
        }
        finally
        {
            cancellation.Cancel();
            if (!export.IsCompleted)
            {
                try { await export; }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            }
        }
    }

    [AvaloniaTheory]
    [InlineData("rectangles")]
    [InlineData("path")]
    [InlineData("polygon")]
    public async Task Canceling_between_svg_preparation_slices_releases_worker_admission(string scenario)
    {
        var content = scenario switch
        {
            "path" => "<path d='M0 0 " + string.Concat(Enumerable.Repeat("L1 1 ", 6_000)) + "'/>",
            "polygon" => "<polygon points='" + string.Concat(Enumerable.Repeat("1,1 ", 6_000)) + "'/>",
            _ => string.Concat(Enumerable.Repeat("<rect width='1' height='1'/>", 1_000)),
        };
        var svg = "<svg width='100' height='100'>" + content + "</svg>";
        var bytes = Encoding.UTF8.GetBytes(svg);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var preparationCallbacks = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == "Tern.Desktop.SvgExport" && instrument.Name == "tern.svg.ui_duration")
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
                if (tag.Key == "phase" && Equals(tag.Value, "prepare") && ++preparationCallbacks == 2)
                    cancellation.Cancel();
        });
        listener.Start();

        var export = Task.Run(() => SvgExportRasterizer.Render(bytes, cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => export.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(preparationCallbacks >= 2);
        Assert.True(await SvgExportRasterizer.RenderAdmission.WaitAsync(TimeSpan.FromSeconds(5)));
        SvgExportRasterizer.RenderAdmission.Release();
    }
}
