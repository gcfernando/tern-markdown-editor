using System.Diagnostics;
using Tern.Search;
using Tern.Workspaces;

namespace Tern.Workspaces.Tests;

/// <summary>Measures a 100,000-file library against the Issue 5 targets. Run with TERN_PERF=1; it is skipped otherwise because writing the files takes minutes.</summary>
[Collection("Analysis budget indexing")]
public sealed class LargeLibraryPerformanceTests
{
    [Fact]
    public async Task One_hundred_thousand_files_scan_index_reopen_and_refresh_within_the_targets()
    {
        if (Environment.GetEnvironmentVariable("TERN_PERF") != "1") return;
        using var root = new TempDirectory();
        using var cache = new TempDirectory();
        const int folders = 1000, perFolder = 100;
        await Parallel.ForEachAsync(Enumerable.Range(0, folders), async (folder, token) =>
        {
            var dir = Path.Combine(root.Path, "area" + (folder % 20), "topic" + folder);
            Directory.CreateDirectory(dir);
            for (var i = 0; i < perFolder; i++)
                await File.WriteAllTextAsync(Path.Combine(dir, $"note{i}.md"), $"# Note {folder}-{i}\n\nBody text about project {folder} item {i} marker{i % 7}.\n", token);
        });

        var scanner = new WorkspaceScanner();
        var watch = Stopwatch.StartNew();
        var snapshot = await scanner.ScanAsync(root.Path);
        var scanTime = watch.Elapsed;
        Assert.Equal(folders * perFolder, snapshot.Files.Count);
        Assert.True(snapshot.IsComplete, "The scan stopped early: " + string.Join("; ", snapshot.Warnings.Take(3).Select(w => w.Message)));
        Assert.True(scanTime < TimeSpan.FromSeconds(10), $"Scan took {scanTime}.");

        var database = cache.Combine("index.db");
        watch.Restart();
        using (var index = SearchIndex.Open(database, root.Path))
        using (var indexer = new WorkspaceIndexer(root.Path, index))
        {
            var summary = await indexer.IndexSnapshotAsync(snapshot);
            Assert.Equal(folders * perFolder, index.DocumentCount);
            Assert.True(watch.Elapsed < TimeSpan.FromMinutes(5), $"Indexing took {watch.Elapsed}.");
            Log($"scan={scanTime.TotalSeconds:F1}s full index={watch.Elapsed.TotalSeconds:F1}s indexed={summary.Indexed}");
        }

        watch.Restart();
        using (var index = SearchIndex.Open(database, root.Path))
        using (var indexer = new WorkspaceIndexer(root.Path, index))
        {
            Assert.Equal(folders * perFolder, index.DocumentCount);
            var ready = watch.Elapsed;
            Assert.True(ready < TimeSpan.FromSeconds(5), $"The persisted index was ready after {ready}.");
            watch.Restart();
            var summary = await indexer.IndexSnapshotAsync(snapshot);
            Assert.Equal(0, summary.Indexed);
            Log($"persisted index ready={ready.TotalSeconds:F2}s, background re-check of 100,000 files={watch.Elapsed.TotalSeconds:F1}s");
            var target = snapshot.Files[snapshot.Files.Count / 2].FullPath;
            await File.AppendAllTextAsync(target, "\nchanged");
            watch.Restart();
            Assert.True(await indexer.RefreshFileAsync(target));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"Re-indexing one file took {watch.Elapsed}.");
            Log($"refresh={watch.Elapsed.TotalMilliseconds:F0}ms");
        }
    }

    private static void Log(string line) => File.AppendAllText(Path.Combine(Path.GetTempPath(), "tern-perf.log"), line + Environment.NewLine);
}
