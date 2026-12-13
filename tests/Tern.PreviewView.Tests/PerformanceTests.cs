using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Headless.XUnit;
using Xunit.Sdk;

namespace Tern.PreviewView.Tests;

public class PerformanceTests
{
    private static readonly double[] BlockHeights = [10d, 0d, 20d, 0d];
    private static readonly double[] ExpectedTops = [0d, 10d, 10d, 30d, 30d];
    private static readonly int[] ExpectedSlots = [0, 0, 0, 2, 2, 3, 3];

    [AvaloniaTheory]
    [InlineData(1000)]
    [InlineData(10000)]
    public void Scrolling_unchanged_heights_visits_only_the_viewport_and_does_not_rebuild_the_index(int count)
    {
        var node = Harness.Build("paragraph").Blocks[0];
        var panel = new BlockPanel();
        panel.SetFactory(slot => new BlockHost(slot) { Height = 10 });
        panel.SetSlots(Enumerable.Range(0, count).Select(_ => new BlockSlot(node, default, 10)));
        panel.SetViewport(0, 100);
        panel.Measure(new Size(400, 200));
        Assert.Equal(1, panel.HeightIndexRebuilds);
        foreach (var top in new[] { count * 2d, count * 5d, count * 8d, 0d })
        {
            panel.SetViewport(top, 100);
            panel.Measure(new Size(400, 200));
            Assert.True(panel.LastMeasureSlotVisits < 300, $"Visited {panel.LastMeasureSlotVisits} of {count} slots.");
            Assert.Equal(0, panel.LastMeasureHeightUpdates);
            Assert.Equal(1, panel.HeightIndexRebuilds);
        }
        Assert.Equal(count * 10d, panel.TopOf(count));
    }

    [AvaloniaFact]
    public void Height_index_tracks_measured_changes_zero_heights_and_document_replacement()
    {
        var node = Harness.Build("paragraph").Blocks[0];
        var panel = new BlockPanel();
        var emptyAndVisible = BlockHeights.Select(height => new BlockSlot(node, default, height)).ToArray();
        panel.SetSlots(emptyAndVisible);
        Assert.Equal(ExpectedTops, Enumerable.Range(0, 5).Select(panel.TopOf));
        Assert.Equal(ExpectedSlots,
            new[] { -1d, 0d, 9d, 10d, 29d, 30d, 100d }.Select(panel.IndexAtOffset));
        var random = new Random(243);
        var fractional = Enumerable.Range(0, 10000)
            .Select(_ => new BlockSlot(node, default, 0.1 + random.NextDouble() * 99.9)).ToArray();
        panel.SetSlots(fractional);
        for (var index = 0; index < fractional.Length; index++)
            Assert.Equal(index, panel.IndexAtOffset(panel.TopOf(index)));
        panel.SetSlots([]);
        Assert.Equal(-1, panel.IndexAtOffset(0));
        Assert.Equal(0, panel.TopOf(0));

        var slots = Enumerable.Range(0, 1000)
            .Select(index => new BlockSlot(node, default, 7.25 + index % 5)).ToArray();
        var heights = slots.Select((slot, index) => (slot, height: 8.1 + index % 7))
            .ToDictionary(item => item.slot, item => item.height);
        panel.SetFactory(slot => new BlockHost(slot) { Height = heights[slot] });
        panel.SetSlots(slots);
        panel.SetViewport(2700, 200);
        panel.Measure(new Size(400, 200));
        Assert.True(panel.LastMeasureHeightUpdates > 0);
        var sum = 0d;
        for (var index = 0; index < slots.Length; index++)
        {
            Assert.InRange(Math.Abs(panel.TopOf(index) - sum), 0, 0.000001);
            Assert.Equal(index, panel.IndexAtOffset(panel.TopOf(index)));
            sum += slots[index].Height;
        }
        Assert.InRange(Math.Abs(panel.TopOf(slots.Length) - sum), 0, 0.000001);
    }

    private static string Generate(int lines)
    {
        var text = new StringBuilder();
        var line = 0;
        var block = 0;
        while (line < lines)
        {
            switch (block++ % 6)
            {
                case 0:
                    text.Append("## Section ").Append(block).Append("\n\n");
                    line += 2;
                    break;
                case 1:
                case 2:
                    text.Append("Paragraph ").Append(block).Append(" has **bold**, *italic*, `code` and a [link](https://example.com/").Append(block).Append(") with enough words to wrap across lines in the reading column.\n\n");
                    line += 2;
                    break;
                case 3:
                    text.Append("- item a\n- item b\n- item c\n\n");
                    line += 4;
                    break;
                case 4:
                    text.Append("```csharp\nvar x = ").Append(block).Append(";\nConsole.WriteLine(x);\n```\n\n");
                    line += 5;
                    break;
                default:
                    text.Append("| A | B |\n|---|---|\n| 1 | 2 |\n\n");
                    line += 4;
                    break;
            }
        }

        return text.ToString();
    }

    [AvaloniaFact]
    public void FiveThousandLines_RenderAndReRenderQuickly()
    {
        var source = Generate(5000);
        var sw = Stopwatch.StartNew();
        var first = Harness.Build(source);
        var buildMs = sw.Elapsed.TotalMilliseconds;

        var view = new PreviewView();
        var window = new Avalonia.Controls.Window { Width = 900, Height = 700, Content = view };
        window.Show();
        sw.Restart();
        view.Document = first;
        Harness.Pump(window);
        var initialMs = sw.Elapsed.TotalMilliseconds;
        var realised = view.Panel.RealizedCount;

        view.ScrollToSourceLine(2500);
        Harness.Pump(window, 6);

        var edited = Harness.Build(source.Replace("Paragraph 2 ", "Paragraph two ", StringComparison.Ordinal));
        sw.Restart();
        view.Document = edited;
        Harness.Pump(window);
        var editMs = sw.Elapsed.TotalMilliseconds;

        sw.Restart();
        view.Scroller.Offset = new Avalonia.Vector(0, view.Scroller.Offset.Y + 3000);
        Harness.Pump(window);
        var scrollMs = sw.Elapsed.TotalMilliseconds;

        var message = FormattableString.Invariant(
            $"PERF blocks={first.Blocks.Count} lines={first.LineCount} model-build={buildMs:F0}ms initial-render={initialMs:F0}ms edit-rerender={editMs:F0}ms scroll-3000px={scrollMs:F0}ms realised-blocks={realised}");
        Console.WriteLine(message);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "tern-preview-perf.txt"), message);

        Assert.True(realised < 200, $"only the viewport should be realised ({realised})");
        Assert.True(initialMs < 2000, message);
        Assert.True(editMs < 1000, message);
        window.Close();
    }
}
