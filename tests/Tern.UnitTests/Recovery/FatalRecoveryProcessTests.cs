using System.ComponentModel;
using System.Diagnostics;
using Tern.Recovery;
using Tern.Search;
using Tern.UnitTests.Filesystem;
using Xunit.Abstractions;

namespace Tern.UnitTests.Recovery;

public sealed class FatalRecoveryProcessTests(ITestOutputHelper testOutput)
{
    [Theory]
    [InlineData("owner", true)]
    [InlineData("worker", false)]
    public async Task Fatal_flush_in_a_separate_process_reports_only_a_durable_checkpoint(string mode, bool expectedSaved)
    {
        using var directory = new TempDirectory();
        var start = CrashHostProcess.StartInfo(directory.Path, mode);
        using var process = new Process { StartInfo = start };
        var started = false;
        try
        {
            try { started = process.Start(); }
            catch (Win32Exception ex)
            {
                throw new Xunit.Sdk.XunitException("UNMET prerequisite: the .NET host is required for the isolated fatal-recovery fixture. " + ex.Message);
            }
            Assert.True(started);
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45));
            var details = await output + Environment.NewLine + await errors;
            Assert.NotEqual(0, process.ExitCode);
            var ready = directory.File("ready.txt");
            var result = directory.File("result.txt");
            Assert.True(File.Exists(ready), "The host did not create its dirty synthetic document. " + details);
            Assert.True(File.Exists(result), "The fatal handler did not report its flush result. " + details);
            Assert.StartsWith(".NET 10.", await File.ReadAllTextAsync(directory.File("runtime.txt")));
            Assert.Equal(expectedSaved ? "saved" : "unavailable", await File.ReadAllTextAsync(result));
            var scan = new RecoveryStore(directory.Path).Scan();
            Assert.Empty(scan.Corrupt);
            if (expectedSaved)
            {
                var entry = Assert.Single(scan.Entries);
                Assert.Equal(await File.ReadAllTextAsync(ready), entry.Record.SessionId.ToString("N"));
                Assert.Equal("before unsaved", entry.Record.Text);
            }
            else Assert.Empty(scan.Entries);
        }
        finally
        {
            if (started && !process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }

    [Fact]
    public async Task Reviewed_retirement_waits_for_a_writer_in_another_process()
    {
        using var directory = new TempDirectory();
        var store = new RecoveryStore(directory.Path);
        var original = new RecoveryRecord(Guid.NewGuid(), null, "gate.md", 1, DateTime.UtcNow, null,
            Tern.Domain.Text.TextFileFormat.NewFileDefault, "reviewed");
        await store.WriteCheckpointAsync(original);
        using var process = new Process { StartInfo = CrashHostProcess.StartInfo(directory.Path, "gate", original.SessionId.ToString("N")) };
        Assert.True(process.Start());
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        Task<RecoveryRetirement>? retirement = null;
        var waited = false;
        try
        {
            var ready = directory.File("gate-ready.txt");
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!File.Exists(ready) && !process.HasExited && DateTime.UtcNow < deadline) await Task.Delay(25);
            Assert.True(File.Exists(ready), "The separate writer did not reach its checkpoint gate.");
            retirement = store.RetireIfUnchangedAsync(original);
            await Task.Delay(150);
            waited = !retirement.IsCompleted;
        }
        finally
        {
            await File.WriteAllTextAsync(directory.File("gate-release.txt"), "release");
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        }
        var details = await output + Environment.NewLine + await errors;
        Assert.True(process.ExitCode == 0, details);
        Assert.True(waited, "Reviewed retirement must wait for the separate writer.");
        var result = await retirement!;
        Assert.False(result.Retired);
        Assert.Contains("changed", result.Problem);
        Assert.Equal("newer from separate process", Assert.Single(store.Scan().Entries).Record.Text);
    }

    [Fact]
    public async Task Terminated_rebuild_candidate_is_cleaned_but_the_live_candidate_and_previous_index_are_preserved()
    {
        using var directory = new TempDirectory();
        var workspace = directory.File("docs");
        Directory.CreateDirectory(workspace);
        await File.WriteAllTextAsync(Path.Combine(workspace, "note.md"), "new synthetic candidate content");
        var database = directory.File("index.db");
        using (var original = SearchIndex.Open(database, workspace))
            original.Apply([new IndexedDocument("note.md",
                new ExtractedDocument("old", [], [], "previoussearchword", 1), new IndexStamp(0, 0, "old"))], []);
        using var process = new Process { StartInfo = CrashHostProcess.StartInfo(directory.Path, "index-rebuild") };
        var started = false;
        try
        {
            started = process.Start();
            Assert.True(started);
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            var ready = directory.File("index-ready.txt");
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!File.Exists(ready) && !process.HasExited && DateTime.UtcNow < deadline) await Task.Delay(25);
            Assert.True(File.Exists(ready), process.HasExited ? await output + Environment.NewLine + await errors : "The rebuild did not reach its progress gate.");
            var candidate = Assert.Single(Directory.EnumerateFiles(directory.Path, "index.db.rebuild-*"),
                path => Path.GetFileName(path).Length == "index.db.rebuild-".Length + 32);
            using (var whileLive = SearchIndex.Open(database, workspace))
            {
                Assert.True(File.Exists(candidate));
                Assert.NotEmpty(whileLive.RebuildCleanupWarnings);
                Assert.Single(new SearchService(whileLive).Query("previoussearchword").Hits);
            }

            process.Kill();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            var release = Stopwatch.StartNew();
            IOException? locked = null;
            do
            {
                try
                {
                    using var exclusive = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.Delete);
                    locked = null;
                    break;
                }
                catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33)
                {
                    locked = ex;
                    await Task.Delay(25);
                }
            } while (release.Elapsed < TimeSpan.FromSeconds(5));
            Assert.True(locked is null, $"The terminated host did not release its candidate: {locked}");
            testOutput.WriteLine($"Candidate handle released after {release.Elapsed.TotalMilliseconds:F1} ms.");
            using var reopened = SearchIndex.Open(database, workspace);
            Assert.True(reopened.RebuildCleanupWarnings.Count == 0, string.Join(Environment.NewLine, reopened.RebuildCleanupWarnings));
            Assert.Empty(Directory.EnumerateFiles(directory.Path, "index.db.rebuild-*"));
            Assert.Single(new SearchService(reopened).Query("previoussearchword").Hits);
        }
        finally
        {
            if (started && !process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }

}
