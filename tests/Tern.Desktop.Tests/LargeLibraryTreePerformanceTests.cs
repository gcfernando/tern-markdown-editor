using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Tern.Desktop.ViewModels;

namespace Tern.Desktop.Tests;

/// <summary>Measures the Library tree with 100,000 files against the Issue 5 targets. Run with TERN_PERF=1.</summary>
public sealed class LargeLibraryTreePerformanceTests
{
    [AvaloniaFact]
    public async Task Library_with_one_hundred_thousand_files_stays_responsive()
    {
        if (Environment.GetEnvironmentVariable("TERN_PERF") != "1") return;
        using var f = new DesktopFixture();
        await Parallel.ForEachAsync(Enumerable.Range(0, 1000), async (folder, token) =>
        {
            var dir = Path.Combine(f.Docs, "area" + folder % 20, "topic" + folder);
            Directory.CreateDirectory(dir);
            for (var i = 0; i < 100; i++) await File.WriteAllTextAsync(Path.Combine(dir, $"note{i}.md"), $"# Note {folder}-{i}\n", token);
        });

        var watch = Stopwatch.StartNew();
        var treeAt = TimeSpan.Zero; Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs, treeReady: () => treeAt = watch.Elapsed)); var openedWs = watch.Elapsed;
        Pump(f);
        var treeReady = treeAt;
        var root = f.Window.FileTree.Items.OfType<TreeRow>().Single();
        Assert.Equal(20, root.Children.Count);

        watch.Restart();
        var expand = new Button { Tag = "expand" };
        Invoke(f, "OnExpandAllRootsClick", expand);
        var expandHandler = watch.Elapsed;
        Pump(f);
        var expandAll = watch.Elapsed;

        watch.Restart();
        Invoke(f, "OnExpandAllRootsClick", new Button { Tag = "collapse" });
        Pump(f);
        var collapseAll = watch.Elapsed;

        var folder1 = root.Children[0].Children[0];
        watch.Restart();
        folder1.IsExpanded = true;
        Pump(f);
        var oneFolder = watch.Elapsed;
        watch.Restart();
        folder1.IsExpanded = false;
        Pump(f);
        var oneCollapse = watch.Elapsed;

        var target = root.Children[1].Children[1].Children[^1].FullPath;
        watch.Restart();
        var tab = await f.Shell.OpenFileAsync(target); var openCall = watch.Elapsed;
        Pump(f);
        var open = watch.Elapsed;
        Assert.NotNull(tab);

        File.AppendAllText(Path.Combine(Path.GetTempPath(), "tern-perf.log"),
            $"openWs={openedWs.TotalSeconds:F1}s treeCallback={treeAt.TotalSeconds:F1}s tree ready={treeReady.TotalSeconds:F1}s expandAll handler={expandHandler.TotalMilliseconds:F0}ms total={expandAll.TotalSeconds:F1}s collapseAll={collapseAll.TotalMilliseconds:F0}ms one folder expand={oneFolder.TotalMilliseconds:F0}ms collapse={oneCollapse.TotalMilliseconds:F0}ms open file={open.TotalMilliseconds:F0}ms (call {openCall.TotalMilliseconds:F0}ms){Environment.NewLine}");
        // The headless renderer adds noise to the 2-second target measured without UI by the App test, so allow a margin here.
        Assert.True(treeReady < TimeSpan.FromSeconds(3), $"Tree ready after {treeReady}.");
        Assert.True(oneFolder < TimeSpan.FromMilliseconds(100), $"One folder expand took {oneFolder}.");
        Assert.True(openCall < TimeSpan.FromMilliseconds(300), $"File open took {openCall}.");
        Assert.True(expandAll < TimeSpan.FromSeconds(5), $"Expand all took {expandAll}.");
    }

    private static void Invoke(DesktopFixture f, string method, Button sender) =>
        typeof(Tern.Desktop.Views.MainWindow).GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(f.Window, [sender, new RoutedEventArgs()]);

    private static void Pump(DesktopFixture f) { f.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); f.Window.UpdateLayout(); }
}
