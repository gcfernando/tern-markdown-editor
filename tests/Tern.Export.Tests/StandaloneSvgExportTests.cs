using System.Text;
using Tern.Rendering.Preview;
using Tern.Rendering.Resources;
using System.Threading;

namespace Tern.Export.Tests;

public sealed class StandaloneSvgExportTests
{
    [Fact]
    public void Actual_pcb_inline_svg_images_are_embedded_as_validated_data_images()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "MarkdownSamples", "pcb_circuit_diagram.md"));
        var model = PreviewBuilder.Build(source, new PreviewOptions());
        var result = HtmlExporter.Export(source);
        var imageData = model.Blocks.OfType<ParagraphNode>().SelectMany(p => p.Inlines).OfType<ImageNode>().Select(i => Assert.IsType<InlineImage>(i.Resolution).Data).ToArray();
        Assert.Equal(2, imageData.Length);
        Assert.Equal(2, result.EmbeddedImageCount);
        foreach (var data in imageData)
        {
            Assert.True(SafeSvgPolicy.IsSafe(data));
            Assert.Contains("data:image/svg+xml;base64," + Convert.ToBase64String(data), result.Html, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("<script", result.Html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("default-src 'none'", result.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void Local_circuit_svgs_embed_but_active_local_svg_stays_blocked()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "MarkdownSamples");
        var result = HtmlExporter.Export("![Circuit](assets/led-series.svg)\n\n![Divider](assets/voltage-divider.svg)",
            new HtmlExportOptions { Preview = new PreviewOptions { DocumentPath = Path.Combine(root, "circuits.md"), WorkspaceRoot = root } });
        Assert.Equal(2, result.EmbeddedImageCount);
        Assert.Empty(result.Warnings);
        foreach (var filename in new[] { "led-series.svg", "voltage-divider.svg" })
        {
            Assert.True(SafeSvgPolicy.TryNormalize(File.ReadAllBytes(Path.Combine(root, "assets", filename)), out var normalized, out _));
            Assert.Contains(Convert.ToBase64String(normalized), result.Html, StringComparison.Ordinal);
        }
        var active = "<svg xmlns='http://www.w3.org/2000/svg'><image href='https://example.com/tracker.svg'/></svg>";
        var blocked = HtmlExporter.Export(active);
        Assert.Equal(0, blocked.EmbeddedImageCount);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(active)), blocked.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("https://example.com", blocked.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void Pdf_svg_rasterizer_receives_and_propagates_export_cancellation()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures", "MarkdownSamples");
        using var cancellation = new CancellationTokenSource();
        var called = false;
        var options = new PdfExportOptions
        {
            Preview = new PreviewOptions { DocumentPath = Path.Combine(root, "circuits.md"), WorkspaceRoot = root },
            SvgImageBytesWithCancellation = (_, token) =>
            {
                called = true;
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
                return null;
            },
        };

        Assert.Throws<OperationCanceledException>(() =>
            PdfExporter.Export("![Circuit](assets/led-series.svg)", options, cancellation.Token));
        Assert.True(called);
    }

    [Fact]
    public void Pdf_reuses_identical_svg_rasters_only_within_the_same_export()
    {
        using var directory = new WorkDirectory();
        const string first = "<svg xmlns='http://www.w3.org/2000/svg' width='1' height='1'><rect width='1' height='1'/></svg>";
        directory.Write("first.svg", first);
        directory.Write("copy.svg", first);
        directory.Write("different.svg", first.Replace("<rect", "<rect fill='red'", StringComparison.Ordinal));
        var calls = 0;
        var options = new PdfExportOptions
        {
            Preview = ExportDefaults.PreviewOptions with { DocumentPath = directory.Combine("document.md"), WorkspaceRoot = directory.Path },
            SvgImageBytesWithCancellation = (data, token) =>
            {
                token.ThrowIfCancellationRequested();
                calls++;
                return Encoding.UTF8.GetString(data).Contains("red", StringComparison.Ordinal)
                    ? Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg==")
                    : SampleImages.Png;
            },
        };
        const string markdown = "![First](first.svg)\n\n![Copy](copy.svg)\n\n![Different](different.svg)";

        var firstExport = PdfExporter.Export(markdown, options);
        Assert.Empty(firstExport.Warnings);
        Assert.Equal(2, calls);
        using (var document = PdfText.Open(firstExport.Data))
        {
            var images = document.Pages[0].Resources.Elements.GetDictionary("/XObject");
            Assert.NotNull(images);
            Assert.Equal(2, images.Elements.Count);
        }

        var secondExport = PdfExporter.Export(markdown, options);
        Assert.Empty(secondExport.Warnings);
        Assert.Equal(4, calls);
    }

    [Fact]
    public void Pdf_identical_svg_reuse_does_not_bypass_the_source_embedding_budget()
    {
        using var directory = new WorkDirectory();
        const string svg = "<svg xmlns='http://www.w3.org/2000/svg' width='1' height='1'><rect width='1' height='1'/></svg>";
        directory.Write("first.svg", svg);
        directory.Write("copy.svg", svg);
        Assert.True(SafeSvgPolicy.TryNormalize(Encoding.UTF8.GetBytes(svg), out var normalized, out _));
        var calls = 0;
        var options = new PdfExportOptions
        {
            Preview = ExportDefaults.PreviewOptions with { DocumentPath = directory.Combine("document.md"), WorkspaceRoot = directory.Path },
            MaxTotalImageBytes = normalized.Length + 1,
            SvgImageBytesWithCancellation = (_, _) =>
            {
                calls++;
                return SampleImages.Png;
            },
        };

        var result = PdfExporter.Export("![First](first.svg)\n\n![Copy](copy.svg)", options);

        Assert.Equal(1, calls);
        Assert.Contains(result.Warnings, warning => warning.Contains("embedding budget", StringComparison.Ordinal));
    }
}
