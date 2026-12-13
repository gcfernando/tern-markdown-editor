using System.Diagnostics;
using Tern.App.Shell;

namespace Tern.App.Tests;

/// <summary>Times opening a 100,000-file workspace end to end (tree, links, search index). Run with TERN_PERF=1.</summary>
public sealed class LargeLibrarySessionPerformanceTests
{
    [Fact]
    public async Task Opening_one_hundred_thousand_files_shows_the_tree_fast_and_finishes_preparing_within_five_minutes()
    {
        if (Environment.GetEnvironmentVariable("TERN_PERF") != "1") return;
        using var f = new ShellFixture();
        await Parallel.ForEachAsync(Enumerable.Range(0, 1000), async (folder, token) =>
        {
            var dir = Path.Combine(f.Docs, "area" + folder % 20, "topic" + folder);
            Directory.CreateDirectory(dir);
            for (var i = 0; i < 100; i++)
                await File.WriteAllTextAsync(Path.Combine(dir, $"note{i}.md"), $"# Note {folder}-{i}\n[next](note{(i + 1) % 100}.md)\n", token);
        });

        var watch = Stopwatch.StartNew();
        var treeAt = TimeSpan.Zero;
        using var session = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), treeReady: _ => treeAt = watch.Elapsed);
        File.AppendAllText(Path.Combine(Path.GetTempPath(), "tern-perf.log"),
            $"session open: tree callback={treeAt.TotalSeconds:F1}s fully prepared={watch.Elapsed.TotalSeconds:F1}s ready={session.IsContentReady}{Environment.NewLine}");
        Assert.True(treeAt < TimeSpan.FromSeconds(2), $"Tree callback after {treeAt}.");
        Assert.True(watch.Elapsed < TimeSpan.FromMinutes(5), $"Preparing took {watch.Elapsed}.");
    }
}
