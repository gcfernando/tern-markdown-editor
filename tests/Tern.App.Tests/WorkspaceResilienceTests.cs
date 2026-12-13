using Microsoft.Data.Sqlite;
using Tern.App.Shell;
using Tern.Search;
using Tern.Workspaces;

namespace Tern.App.Tests;

public sealed class WorkspaceResilienceTests
{
    [Fact]
    public async Task Linked_image_watcher_updates_resolution_without_rescanning_the_document_tree()
    {
        using var f = new ShellFixture();
        var source = await f.WriteAsync("source.md", "![picture](assets/picture.png) [[assets/picture.png]]");
        var directory = Path.Combine(f.Docs, "assets");
        Directory.CreateDirectory(directory);
        var image = Path.Combine(directory, "picture.png");
        var renamed = Path.Combine(directory, "renamed.png");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        var snapshot = workspace.Snapshot;
        Assert.Equal(LinkStatus.MissingFile, workspace.Graph.GetOutgoing(source)[0].Status);

        await File.WriteAllBytesAsync(image, [1, 2, 3]);
        await WaitForAsync(() => workspace.Graph.GetOutgoing(source).All(link => link.Status == LinkStatus.Ok));
        Assert.Equal(2, workspace.Graph.GetBacklinks(image).Count);
        Assert.Same(snapshot, workspace.Snapshot);

        File.Move(image, renamed);
        await WaitForAsync(() => workspace.Graph.GetOutgoing(source)[0].Status == LinkStatus.MissingFile);
        Assert.Equal(LinkStatus.Unchecked, workspace.Graph.GetOutgoing(source)[1].Status);
        Assert.Empty(workspace.Graph.GetBacklinks(image));
        Assert.Same(snapshot, workspace.Snapshot);

        File.Move(renamed, image);
        await WaitForAsync(() => workspace.Graph.GetOutgoing(source).All(link => link.Status == LinkStatus.Ok));
        File.Delete(image);
        await WaitForAsync(() => workspace.Graph.GetOutgoing(source)[0].Status == LinkStatus.MissingFile);
        Assert.Same(snapshot, workspace.Snapshot);
    }

    [Fact]
    public async Task Deleted_directory_refreshes_nested_documents_and_linked_images()
    {
        using var f = new ShellFixture();
        var source = await f.WriteAsync("source.md", "[note](assets/note.md) ![image](assets/picture.png)");
        var note = await f.WriteAsync("assets/note.md", "# Nested");
        var image = Path.Combine(f.Docs, "assets", "picture.png");
        await File.WriteAllBytesAsync(image, [1, 2, 3]);
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        Assert.All(workspace.Graph.GetOutgoing(source), link => Assert.Equal(LinkStatus.Ok, link.Status));

        Directory.Move(Path.Combine(f.Docs, "assets"), f.Root.File("moved-assets"));
        await WaitForAsync(() => !workspace.Graph.Contains(note)
            && workspace.Graph.GetOutgoing(source).All(link => link.Status == LinkStatus.MissingFile));
        Assert.DoesNotContain(workspace.Snapshot.Files, file => WorkspacePaths.PathsEqual(file.FullPath, note));
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var timeout = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < timeout) await Task.Delay(50);
        Assert.True(condition(), "The workspace watcher did not publish the expected graph state.");
    }

    [Fact]
    public async Task Workspace_search_workers_are_bounded_and_canceled_waiters_do_not_run()
    {
        using var f = new ShellFixture();
        var workspaces = new List<WorkspaceSession>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        try
        {
            for (var i = 0; i < 3; i++)
            {
                var root = f.Root.File("search-" + i);
                Directory.CreateDirectory(root);
                await File.WriteAllTextAsync(Path.Combine(root, "note.md"), "shared search");
                var workspace = await WorkspaceSession.OpenAsync(root, f.Root.File("search-index-" + i));
                workspace.SearchExecutionHook = async token =>
                {
                    if (Interlocked.Increment(ref count) == 2) entered.TrySetResult();
                    await release.Task.WaitAsync(token);
                };
                workspaces.Add(workspace);
            }

            var first = workspaces[0].SearchConsistentPageAsync("shared", 10, 0, null);
            var second = workspaces[1].SearchConsistentPageAsync("shared", 10, 0, null);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var cancellation = new CancellationTokenSource();
            var waiting = workspaces[2].SearchConsistentPageAsync("shared", 10, 0, null, cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            Assert.Equal(2, Volatile.Read(ref count));
            release.TrySetResult();
            Assert.Single((await first).Hits);
            Assert.Single((await second).Hits);
            Assert.Single((await workspaces[2].SearchConsistentPageAsync("shared", 10, 0, null)).Hits);
        }
        finally
        {
            release.TrySetResult();
            foreach (var workspace in workspaces) workspace.Dispose();
            foreach (var workspace in workspaces) await workspace.TeardownCompleted.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task Closing_cancels_active_and_queued_workspace_searches()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "shared search");
        var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.SearchExecutionHook = async token =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        };
        try
        {
            var active = workspace.SearchConsistentPageAsync("shared", 10, 0, null);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var queued = workspace.SearchConsistentPageAsync("shared", 10, 0, null);
            workspace.Dispose();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => active);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
            await workspace.TeardownCompleted.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { workspace.Dispose(); }
    }

    [Fact]
    public async Task Closing_during_refresh_stops_publication_after_the_refresh_unblocks()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "# Seed");
        var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var notifications = 0;
        workspace.ChangeProcessingHook = async _ => { started.TrySetResult(); await release.Task; };
        workspace.FilesChanged += (_, _) => Interlocked.Increment(ref notifications);
        var snapshot = workspace.Snapshot;
        var revision = workspace.Graph.Revision;

        workspace.RequestRescan();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        workspace.Dispose();
        release.TrySetResult();
        await workspace.TeardownCompleted.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(100);

        Assert.Same(snapshot, workspace.Snapshot);
        Assert.Equal(revision, workspace.Graph.Revision);
        Assert.Equal(0, Volatile.Read(ref notifications));
    }

    [Fact]
    public async Task Closing_cancels_a_rebuild_queued_behind_a_refresh_and_allows_reopening()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "# Seed zebra");
        var indexDirectory = f.Root.File("index");
        var workspace = await WorkspaceSession.OpenAsync(f.Docs, indexDirectory);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.ChangeProcessingHook = async _ => { started.TrySetResult(); await release.Task; };
        workspace.RequestRescan();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var rebuild = workspace.RebuildSearchAsync();
            Assert.False(rebuild.IsCompleted);
            workspace.Dispose();
            release.TrySetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rebuild);
            await workspace.TeardownCompleted.WaitAsync(TimeSpan.FromSeconds(10));

            using var reopened = await WorkspaceSession.OpenAsync(f.Docs, indexDirectory);
            Assert.Single(reopened.Search("zebra").Hits);
        }
        finally
        {
            release.TrySetResult();
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Canceling_an_active_rebuild_reports_incomplete_search_until_a_successful_rescan()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "# Seed rebuildingword");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        using var cancellation = new CancellationTokenSource();
        var progress = new CancelOnProgress(cancellation);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workspace.RebuildSearchAsync(progress, cancellation.Token));

        Assert.False(workspace.IsContentReady);
        Assert.Equal(WorkspaceContentReadiness.Canceled, workspace.ContentReadiness);
        Assert.Contains("canceled", workspace.ContentStatus, StringComparison.OrdinalIgnoreCase);
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.FilesChanged += (_, changes) => { if (changes.RescanRequired) recovered.TrySetResult(); };
        workspace.RequestRescan();
        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(workspace.IsContentReady);
        Assert.Single(workspace.Search("rebuildingword").Hits);
    }

    [Fact]
    public async Task Incomplete_rebuild_reports_that_the_previous_index_was_kept()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("seed.md", "# Seed rebuildingword");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var summary = await workspace.RebuildSearchAsync();
            Assert.Equal(1, summary.Failed);
            Assert.False(summary.WasPublished);
            Assert.False(workspace.IsContentReady);
            Assert.Equal(WorkspaceContentReadiness.Stale, workspace.ContentReadiness);
            Assert.Contains("previous index was kept", workspace.ContentStatus, StringComparison.OrdinalIgnoreCase);
            Assert.Single(workspace.Search("rebuildingword").Hits);
        }
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.FilesChanged += (_, changes) => { if (changes.RescanRequired) recovered.TrySetResult(); };
        workspace.RequestRescan();
        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(workspace.IsContentReady);
    }

    [Fact]
    public async Task Closing_during_index_backup_cancels_the_rebuild_and_reopens_the_previous_index()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "# Seed durablebackupword\n" +
            string.Join(' ', Enumerable.Range(0, 80_000).Select(i => $"distinct{i:D6}")));
        var indexDirectory = f.Root.File("index");
        var workspace = await WorkspaceSession.OpenAsync(f.Docs, indexDirectory);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        workspace.RebuildBackupStepCompleted = remaining =>
        {
            Assert.True(remaining > 0);
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Backup was not released.");
        };
        var rebuilding = workspace.RebuildSearchAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            workspace.Dispose();
            release.Set();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rebuilding);
            await workspace.TeardownCompleted.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Empty(Directory.EnumerateFiles(indexDirectory, "*.rebuild-*"));

            using var reopened = await WorkspaceSession.OpenAsync(f.Docs, indexDirectory);
            Assert.Single(reopened.Search("durablebackupword").Hits);
        }
        finally
        {
            release.Set();
            workspace.Dispose();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Exclusions_changed_during_backup_block_search_until_reconciliation(bool atCommit)
    {
        using var f = new ShellFixture();
        await f.WriteAsync("private.md", "# Secret policybackupword\n" +
            string.Join(' ', Enumerable.Range(0, 80_000).Select(i => $"distinct{i:D6}")));
        var ignore = await f.WriteAsync(WorkspaceScanOptions.IgnoreFileName, "# no exclusions\n");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        Assert.Single(workspace.Search("policybackupword").Hits);
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.ChangeProcessingHook = async _ => { refreshStarted.TrySetResult(); await release.Task; };
        workspace.FilesChanged += (_, changes) => { if (changes.RescanRequired) refreshed.TrySetResult(); };
        var changed = false;
        void ChangePolicy()
        {
            if (changed) return;
            changed = true;
            File.WriteAllText(ignore, "private.md\n");
        }
        if (atCommit) workspace.RebuildBackupCommitted = ChangePolicy;
        else workspace.RebuildBackupStepCompleted = remaining =>
        {
            Assert.True(remaining > 0);
            ChangePolicy();
        };
        try
        {
            await Assert.ThrowsAsync<WorkspacePolicyChangedException>(() => workspace.RebuildSearchAsync());
            await refreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(changed);
            Assert.NotNull(workspace.Search("policybackupword").Error);
            Assert.Empty(workspace.Search("policybackupword").Hits);
            Assert.NotNull(workspace.QuickOpen("private").Error);
        }
        finally
        {
            workspace.ChangeProcessingHook = null;
            release.TrySetResult();
        }
        await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Empty(workspace.Search("policybackupword").Hits);
        Assert.DoesNotContain(workspace.Snapshot.Files, file => file.RelativePath == "private.md");
    }

    [Fact]
    public async Task Closing_cancels_save_notification_and_tree_rescan_waiting_for_workspace_gate()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk");
        var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.ChangeProcessingHook = async _ => { started.TrySetResult(); await release.Task; };
        workspace.RequestRescan();
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var before = workspace.Snapshot;
            var saved = workspace.NotifySavedAsync(path, "# Saved");
            var rescan = workspace.RescanTreeAsync();
            workspace.Dispose();
            release.TrySetResult();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saved);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rescan);
            await workspace.TeardownCompleted.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Same(before, workspace.Snapshot);
            Assert.Equal("Disk", workspace.Graph.GetDocument(path)!.Title);
        }
        finally
        {
            release.TrySetResult();
            workspace.Dispose();
        }
    }

    [Fact]
    public async Task Closing_cancels_queued_unsaved_graph_work()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk");
        var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), indexContent: false);
        workspace.SetUnsavedText(path, "# Draft");
        workspace.Dispose();
        await workspace.GraphIdle.WaitAsync(TimeSpan.FromSeconds(10));
        await workspace.TeardownCompleted.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Disk", workspace.Graph.GetDocument(path)!.Title);
    }

    [Fact]
    public async Task Closing_cancels_a_graph_update_waiting_for_the_shared_analysis_budget()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk");
        var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), indexContent: false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(WorkspaceAnalysisBudget.CapacityBytes, timeout.Token);
        try
        {
            workspace.SetUnsavedText(path, "# Draft");
            await Task.Delay(350, timeout.Token);
            Assert.False(workspace.GraphIdle.IsCompleted);
            workspace.Dispose();
            await workspace.GraphIdle.WaitAsync(timeout.Token);
            await workspace.TeardownCompleted.WaitAsync(timeout.Token);
            Assert.Equal("Disk", workspace.Graph.GetDocument(path)!.Title);
        }
        finally { workspace.Dispose(); }
    }

    [Fact]
    public async Task Watcher_waits_for_analysis_budget_before_reading_changed_file()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk");
        var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), indexContent: false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(WorkspaceAnalysisBudget.CapacityBytes, timeout.Token);
        var processing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.ChangeProcessingHook = changes =>
        {
            if (changes.Changes.Any(change => WorkspacePaths.PathsEqual(change.Path, path))) processing.TrySetResult();
            return Task.CompletedTask;
        };
        workspace.GraphDiskReadStarting = file =>
        {
            if (WorkspacePaths.PathsEqual(file, path)) reading.TrySetResult();
        };
        try
        {
            await File.WriteAllTextAsync(path, "# Changed", timeout.Token);
            await processing.Task.WaitAsync(timeout.Token);
            await Task.Delay(300, timeout.Token);
            Assert.False(reading.Task.IsCompleted, "A changed file was read while the shared analysis budget was exhausted.");
            reservation.Dispose();
            await reading.Task.WaitAsync(timeout.Token);
            await WaitForAsync(() => workspace.Graph.GetDocument(path)?.Title == "Changed");
        }
        finally
        {
            reservation.Dispose();
            workspace.Dispose();
            await workspace.TeardownCompleted.WaitAsync(timeout.Token);
        }
    }

    [Fact]
    public async Task Growing_watcher_file_is_read_only_after_its_larger_payload_is_admitted()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), indexContent: false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var attempts = 0;
        var secondRead = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.GraphDiskReadStarting = file =>
        {
            if (!WorkspacePaths.PathsEqual(file, path)) return;
            if (Interlocked.Increment(ref attempts) == 1)
                File.WriteAllText(path, "# Expanded\n" + new string('a', 2 * 1024 * 1024));
            else
                secondRead.TrySetResult(WorkspaceAnalysisBudget.ReservedBytes);
        };
        await File.WriteAllTextAsync(path, "# Changed", timeout.Token);
        var reserved = await secondRead.Task.WaitAsync(timeout.Token);
        Assert.True(reserved >= 16L * 1024 * 1024, $"Only {reserved} bytes were reserved for the grown file.");
        await WaitForAsync(() => workspace.Graph.GetDocument(path)?.Title == "Expanded");
    }

    [Fact]
    public async Task Closing_cancels_a_save_graph_update_waiting_for_the_shared_analysis_budget()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk");
        var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), indexContent: false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(WorkspaceAnalysisBudget.CapacityBytes, timeout.Token);
        try
        {
            var saved = workspace.NotifySavedAsync(path, "# Saved", timeout.Token);
            Assert.False(saved.IsCompleted);
            workspace.Dispose();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => saved);
            await workspace.TeardownCompleted.WaitAsync(timeout.Token);
            Assert.Equal("Disk", workspace.Graph.GetDocument(path)!.Title);
        }
        finally { workspace.Dispose(); }
    }

    [Fact]
    public async Task Dispose_during_initial_content_preparation_drains_before_open_returns()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "# Seed");
        var session = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), treeReady: ready => ready.Dispose());
        await session.TeardownCompleted.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(session.Snapshot.Files);
    }

    [Fact]
    public async Task Watcher_removes_an_oversized_document_and_restores_it_after_it_shrinks()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("size.md", "# Initial searchablezebra");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        Assert.Single(workspace.Search("searchablezebra").Hits);
        var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.FilesChanged += (_, _) =>
        {
            if (!workspace.Snapshot.Files.Any(file => file.FullPath == path)) gone.TrySetResult();
            else if (workspace.Search("returnedzebra").Hits.Count > 0) returned.TrySetResult();
        };
        using (var stream = File.OpenWrite(path)) stream.SetLength(Tern.Filesystem.DocumentFileService.MaximumEagerLoadBytes + 1L);
        await gone.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Empty(workspace.Search("searchablezebra").Hits);
        Assert.Empty(workspace.Graph.GetOutgoing(path));

        await File.WriteAllTextAsync(path, "# Returned returnedzebra");
        await returned.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Contains(workspace.Snapshot.Files, file => file.FullPath == path);
        Assert.Single(workspace.Search("returnedzebra").Hits);
        Assert.Empty(workspace.Search("searchablezebra").Hits);
    }

    [Theory]
    [InlineData(13)]
    [InlineData(5)]
    public async Task Full_or_busy_background_index_is_reported_then_rescan_recovers_the_missed_file(int sqliteCode)
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "# Seed");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var workspace = f.Shell.Workspace!;
        var problem = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.ProblemReported += (_, _) => problem.TrySetResult();
        workspace.ChangeProcessingHook = _ => throw new SqliteException("injected index failure", sqliteCode);
        await f.WriteAsync("missed.md", "# Recoverable zebra");
        await problem.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.NotNull(workspace.UpdatesPausedReason);
        Assert.Contains(f.Shell.Activities.Items, item => item.Severity == ActivitySeverity.Error);
        Assert.NotNull(f.Shell.Banner);

        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.FilesChanged += (_, _) => recovered.TrySetResult();
        workspace.ChangeProcessingHook = null;
        workspace.RequestRescan();
        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Null(workspace.UpdatesPausedReason);
        Assert.Single(workspace.Search("zebra").Hits);
        Assert.Equal("# Recoverable zebra", await File.ReadAllTextAsync(Path.Combine(f.Docs, "missed.md")));
    }

    [Fact]
    public async Task Update_failure_pauses_with_a_reason_then_the_next_change_recovers_and_finds_missed_files()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "# Seed");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        var attempts = 0;
        workspace.ChangeProcessingHook = _ => ++attempts == 1 ? throw new InvalidDataException("index is damaged") : Task.CompletedTask;
        var problem = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.ProblemReported += (_, reason) => problem.TrySetResult(reason);

        await f.WriteAsync("missed.md", "# Missed zebra");
        Assert.Contains("index is damaged", await problem.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.NotNull(workspace.UpdatesPausedReason);
        Assert.Contains(workspace.Notices, n => n.Contains("Updates paused"));

        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.FilesChanged += (_, _) => recovered.TrySetResult();
        await f.WriteAsync("later.md", "# Later");
        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Null(workspace.UpdatesPausedReason);
        Assert.Contains(workspace.Snapshot.Files, x => x.FullPath.EndsWith("missed.md", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(workspace.Snapshot.Files, x => x.FullPath.EndsWith("later.md", StringComparison.OrdinalIgnoreCase));
        Assert.Single(workspace.Search("zebra").Hits);
    }

    [Fact]
    public async Task Request_rescan_resumes_after_a_pause()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "# Seed");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        var fail = true;
        workspace.ChangeProcessingHook = _ => fail ? throw new IOException("locked") : Task.CompletedTask;
        var problem = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.ProblemReported += (_, _) => problem.TrySetResult();
        await f.WriteAsync("one.md", "# One");
        await problem.Task.WaitAsync(TimeSpan.FromSeconds(15));

        fail = false;
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.FilesChanged += (_, _) => recovered.TrySetResult();
        workspace.RequestRescan();
        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Null(workspace.UpdatesPausedReason);
        Assert.Contains(workspace.Snapshot.Files, x => x.FullPath.EndsWith("one.md", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(11, "Press Rebuild")]
    [InlineData(26, "Press Rebuild")]
    [InlineData(13, "drive is full")]
    [InlineData(5, "busy")]
    [InlineData(6, "busy")]
    [InlineData(10, "Press Rescan")]
    public void Index_problem_text_matches_the_real_cause(int code, string expected)
    {
        var text = WorkspaceSession.ProblemText(new SqliteException("raw database wording", code));
        Assert.Contains(expected, text);
        Assert.DoesNotContain("database", text, StringComparison.OrdinalIgnoreCase);
        if (code is not (11 or 26)) Assert.DoesNotContain("damaged", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Index_failure_shows_an_error_banner_with_rescan_and_rebuild_actions()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "# Seed");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var workspace = f.Shell.Workspace!;
        var banner = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Shell.BannerChanged += (_, _) => { if (f.Shell.Banner is not null) banner.TrySetResult(); };
        workspace.ChangeProcessingHook = _ => throw new SqliteException("database disk image is malformed", 11);

        await f.WriteAsync("trigger.md", "# Trigger");
        await banner.Task.WaitAsync(TimeSpan.FromSeconds(15));

        var shown = f.Shell.Banner!;
        Assert.Equal(StatusSeverity.Error, shown.Severity);
        Assert.DoesNotContain("malformed", shown.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("database", shown.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SQLite", shown.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Press Rebuild", shown.Text);
        Assert.Contains(f.Shell.Activities.Items, a => a.Severity == ActivitySeverity.Error && (a.Phase + a.Details).Contains("malformed"));
        var rescanned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.ChangeProcessingHook = _ => { rescanned.TrySetResult(); return Task.CompletedTask; };
        Assert.Single(shown.Actions, a => a.Label == "Rescan").Invoke();
        await rescanned.Task.WaitAsync(TimeSpan.FromSeconds(15));
        workspace.ChangeProcessingHook = null;
        var rebuild = Assert.Single(shown.Actions, a => a.Label == "Rebuild");
        rebuild.Invoke();
        for (var i = 0; i < 1000 && f.Shell.Banner is not null; i++) await Task.Delay(10);
        Assert.Null(f.Shell.Banner);
        Assert.Contains("search index was rebuilt", f.Shell.StatusMessage);
    }

    [Fact]
    public async Task Notices_tolerate_concurrent_background_writers_and_readers()
    {
        var log = new NoticeLog();
        var writers = Enumerable.Range(0, 4).Select(w => Task.Run(() => { for (var i = 0; i < 2000; i++) log.Add($"{w}:{i}"); }));
        var reader = Task.Run(() => { for (var i = 0; i < 500; i++) _ = string.Join(" ", log).Length; });
        await Task.WhenAll(writers.Append(reader));
        Assert.Equal(8000, log.Count);
    }

    private sealed class CancelOnProgress(CancellationTokenSource cancellation) : IProgress<IndexProgress>
    {
        public void Report(IndexProgress value)
        {
            if (value.Processed > 0) cancellation.Cancel();
        }
    }
}
