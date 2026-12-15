using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Tern.App.Panels;
using Tern.App.Shell;
using Tern.Search;
using Tern.Workspaces;

namespace Tern.App.Tests;

public sealed class WorkspacePreparationTests
{
    [Fact]
    public async Task Incomplete_workspace_action_does_not_retain_or_retarget_a_closed_session()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "# Seed zebra");
        var (oldOwner, rescan) = await OpenIncompleteAndCloseAsync(f);

        for (var attempt = 0; attempt < 20 && oldOwner.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Delay(25);
        }
        Assert.False(oldOwner.IsAlive, "The retained notice must not keep the closed workspace alive.");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs, recordRecent: false));
        var current = f.Shell.Workspace;

        rescan.Invoke();

        Assert.Same(current, f.Shell.Workspace);
        Assert.Contains("no longer open", f.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(WeakReference Owner, BannerAction Rescan)> OpenIncompleteAndCloseAsync(ShellFixture f)
    {
        System.ComponentModel.PropertyChangedEventHandler cancelPreparation = (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.Workspace) && f.Shell.Workspace is { IsPreparingContent: true } workspace)
                workspace.CancelContentPreparation();
        };
        f.Shell.PropertyChanged += cancelPreparation;
        try { Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs, recordRecent: false)); }
        finally { f.Shell.PropertyChanged -= cancelPreparation; }
        var workspace = f.Shell.Workspace!;
        Assert.False(workspace.IsContentReady);
        var rescan = Assert.Single(f.Shell.Banner!.Actions, action => action.Label == "Rescan");
        var reference = new WeakReference(workspace);
        Assert.True(await f.Shell.CloseWorkspaceAsync(workspace));
        await workspace.TeardownCompleted.WaitAsync(TimeSpan.FromSeconds(10));
        return (reference, rescan);
    }

    [Fact]
    public async Task Index_problem_actions_do_not_retain_or_retarget_a_closed_session()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "# Seed");
        var (oldOwner, rescan, rebuild) = await OpenFailedAndCloseAsync(f);

        for (var attempt = 0; attempt < 20 && oldOwner.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Delay(25);
        }
        Assert.False(oldOwner.IsAlive, "Retained index problem actions must not keep the closed workspace alive.");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs, recordRecent: false));
        var current = f.Shell.Workspace;

        rescan.Invoke();
        Assert.Same(current, f.Shell.Workspace);
        Assert.Contains("no longer open", f.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
        rebuild.Invoke();
        Assert.Same(current, f.Shell.Workspace);
        Assert.Contains("no longer open", f.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(WeakReference Owner, BannerAction Rescan, BannerAction Rebuild)> OpenFailedAndCloseAsync(ShellFixture f)
    {
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs, recordRecent: false));
        var workspace = f.Shell.Workspace!;
        var bannerShown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler handler = (_, _) => bannerShown.TrySetResult();
        f.Shell.BannerChanged += handler;
        workspace.ChangeProcessingHook = static _ => throw new SqliteException("injected index failure", 11);
        try
        {
            await f.WriteAsync("trigger.md", "# Trigger");
            await bannerShown.Task.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            f.Shell.BannerChanged -= handler;
            workspace.ChangeProcessingHook = null;
        }
        var rescan = Assert.Single(f.Shell.Banner!.Actions, action => action.Label == "Rescan");
        var rebuild = Assert.Single(f.Shell.Banner.Actions, action => action.Label == "Rebuild");
        var reference = new WeakReference(workspace);
        Assert.True(await f.Shell.CloseWorkspaceAsync(workspace));
        await workspace.TeardownCompleted.WaitAsync(TimeSpan.FromSeconds(10));
        return (reference, rescan, rebuild);
    }

    [Fact]
    public async Task Shell_publishes_the_tree_before_content_loading_and_cancellation_keeps_it()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "# Seed zebra");
        WorkspaceSession? published = null;
        f.Shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ShellViewModel.Workspace) || f.Shell.Workspace is not { IsPreparingContent: true } workspace) return;
            published = workspace;
            Assert.Single(workspace.Snapshot.Files);
            Assert.Empty(workspace.Search("zebra").Hits);
            workspace.CancelContentPreparation();
        };

        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));

        Assert.Same(published, f.Shell.Workspace);
        Assert.False(published!.IsPreparingContent);
        Assert.False(published.IsContentReady);
        Assert.Single(published.QuickOpen("seed").Files);
        Assert.Contains("incomplete", published.ContentStatus);
        Assert.Contains(f.Shell.Banner!.Actions, action => action.Label == "Rescan");
        Assert.DoesNotContain(f.Shell.Activities.Items, item => item.State == ActivityState.Active);
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        published.FilesChanged += (_, _) => refreshed.TrySetResult();
        published.RequestRescan();
        await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(published.IsContentReady);
        Assert.Single(published.Search("zebra").Hits);
    }

    [Fact]
    public async Task Real_indexing_reports_actual_units_and_can_stop_between_batches_without_losing_tree()
    {
        using var f = new ShellFixture();
        for (var i = 0; i < 420; i++) await f.WriteAsync($"note-{i:D3}.md", $"# Note {i}\nzebra");
        WorkspaceSession? published = null;
        var reports = new List<IndexProgress>();
        var progress = new CallbackProgress<IndexProgress>(p =>
        {
            reports.Add(p);
            if (p.Processed >= 200) published!.CancelContentPreparation();
        });
        using var session = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), progress: progress,
            treeReady: ready =>
            {
                published = ready;
                Assert.Equal(420, ready.Snapshot.Files.Count);
                Assert.Empty(ready.Search("zebra").Hits);
            });

        Assert.False(session.IsPreparingContent);
        Assert.False(session.IsContentReady);
        Assert.Contains(reports, p => p.Processed >= 200 && p.Processed < p.Total && p.Total == 420);
        Assert.All(reports, p => Assert.InRange(p.Processed, 0, p.Total));
        Assert.Equal(420, session.Snapshot.Files.Count);
        Assert.NotEmpty(session.Search("zebra").Hits);
        Assert.Contains("incomplete", session.ContentStatus);
    }

    [Fact]
    public async Task Fatal_index_preparation_cancels_and_observes_graph_sibling()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "# Seed");
        var graphStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var graphCanceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var brokenProgress = new CallbackProgress<IndexProgress>(_ => throw new IOException("injected index preparation failure"));
        WorkspaceSession? session = null;
        using var opened = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), progress: brokenProgress,
            treeReady: ready =>
            {
                session = ready;
                ready.GraphPreparationHook = async token =>
                {
                    graphStarted.TrySetResult();
                    try { await Task.Delay(Timeout.Infinite, token); }
                    catch (OperationCanceledException) { graphCanceled.TrySetResult(); throw; }
                };
            });

        await graphStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await graphCanceled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Same(opened, session);
        Assert.False(opened.IsContentReady);
        Assert.Contains("incomplete", opened.ContentStatus);
    }

    [Fact]
    public async Task Unreadable_initial_note_is_searchable_as_partial_coverage_until_rescan_succeeds()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "# Seed searchable");
        var lockedPath = await f.WriteAsync("locked.md", "# Locked retryablezebra");
        using var hold = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None);
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));

        Assert.False(workspace.IsContentReady);
        Assert.True(workspace.IsContentAvailable);
        Assert.Equal(WorkspaceContentReadiness.Partial, workspace.ContentReadiness);
        Assert.Equal(1, workspace.IncompleteDocumentCount);
        Assert.Single(workspace.Search("searchable").Hits);
        Assert.Contains("Rescan", workspace.ContentStatus);

        hold.Dispose();
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.FilesChanged += (_, changes) =>
        {
            if (changes.RescanRequired && workspace.IsContentReady) recovered.TrySetResult();
        };
        workspace.RequestRescan();
        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.Equal(WorkspaceContentReadiness.Complete, workspace.ContentReadiness);
        Assert.Equal(0, workspace.IncompleteDocumentCount);
        Assert.Single(workspace.Search("retryablezebra").Hits);
    }

    [Fact]
    public async Task Ignore_file_changes_reconcile_tree_search_and_future_watcher_events()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("private.md", "# Ignore policyxylophone");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        Assert.Single(workspace.Search("policyxylophone").Hits);

        var excluded = WatchForRescan(workspace);
        await File.WriteAllTextAsync(Path.Combine(f.Docs, WorkspaceScanOptions.IgnoreFileName), "private.md\n");
        await excluded.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.DoesNotContain(workspace.Snapshot.Files, file => file.RelativePath == "private.md");
        Assert.Empty(workspace.Search("policyxylophone").Hits);
        await File.WriteAllTextAsync(Path.Combine(f.Docs, "private.md"), "# Excluded changed content");
        await Task.Delay(TimeSpan.FromMilliseconds(900));
        Assert.Empty(workspace.Search("changed").Hits);

        var admitted = WatchForRescan(workspace);
        await File.WriteAllTextAsync(Path.Combine(f.Docs, WorkspaceScanOptions.IgnoreFileName), "# no exclusions\n");
        await admitted.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Contains(workspace.Snapshot.Files, file => file.RelativePath == "private.md");
        Assert.Single(workspace.Search("changed").Hits);

        var changed = WatchForFileChange(workspace, Path.Combine(f.Docs, "private.md"));
        await File.WriteAllTextAsync(Path.Combine(f.Docs, "private.md"), "# Post-policy watcher refresh");
        await changed.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Single(workspace.Search("watcher").Hits);
    }

    [Fact]
    public async Task Unreadable_initial_ignore_rules_do_not_open_an_unrestricted_workspace()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("private.md", "# Secret");
        var ignore = await f.WriteAsync(WorkspaceScanOptions.IgnoreFileName, "private.md\n");
        using var locked = new FileStream(ignore, FileMode.Open, FileAccess.Read, FileShare.None);

        await Assert.ThrowsAnyAsync<IOException>(async () =>
        {
            using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        });
    }

    [Fact]
    public async Task Unreadable_changed_ignore_rules_block_stale_results_until_a_successful_rescan()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("private.md", "# Secret confidentialpolicy\n\n- [ ] private task");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        Assert.Single(workspace.Search("confidentialpolicy").Hits);
        var problem = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.ProblemReported += (_, _) => problem.TrySetResult();
        var ignore = Path.Combine(f.Docs, WorkspaceScanOptions.IgnoreFileName);
        using (var locked = new FileStream(ignore, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes("private.md\n");
            await locked.WriteAsync(bytes);
            await locked.FlushAsync();
            await problem.Task.WaitAsync(TimeSpan.FromSeconds(15));

            var search = workspace.Search("confidentialpolicy");
            Assert.NotNull(search.Error);
            Assert.Empty(search.Hits);
            var quickOpen = workspace.QuickOpen("private");
            Assert.NotNull(quickOpen.Error);
            Assert.Empty(quickOpen.Files);
            Assert.Null(workspace.Graph.GetDocument(path));
            var tasks = await workspace.Tasks.ScanAsync(workspace.Snapshot.Files, workspace.Profile,
                new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer));
            Assert.NotNull(tasks.Error);
            Assert.Empty(tasks.Entries);
        }

        var recovered = WatchForRescan(workspace);
        workspace.RequestRescan();
        await recovered.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Null(workspace.Search("confidentialpolicy").Error);
        Assert.Empty(workspace.Search("confidentialpolicy").Hits);
        Assert.Null(workspace.Graph.GetDocument(path));
    }

    [Fact]
    public async Task A_queued_policy_transition_blocks_cached_results_before_the_debounced_refresh()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("private.md", "# Secret policyword\n\n- [ ] private task");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        Assert.Single(workspace.Search("policyword").Hits);

        workspace.PolicyWatcherForTests!.BeginPolicyTransition();

        var search = workspace.Search("policyword");
        Assert.NotNull(search.Error);
        Assert.Empty(search.Hits);
        var quickOpen = workspace.QuickOpen("private");
        Assert.NotNull(quickOpen.Error);
        Assert.Empty(quickOpen.Files);
        var tasks = await workspace.Tasks.ScanAsync(workspace.Snapshot.Files, workspace.Profile,
            new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer));
        Assert.NotNull(tasks.Error);
        Assert.Empty(tasks.Entries);
    }

    [Theory]
    [InlineData("search")]
    [InlineData("quick-open")]
    [InlineData("tasks")]
    public async Task Unobserved_ignore_changes_block_cached_workspace_results(string surface)
    {
        using var f = new ShellFixture();
        await f.WriteAsync("private.md", "# Secret policyword\n\n- [ ] private task");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        Assert.Single(workspace.Search("policyword").Hits);
        workspace.PolicyWatcherForTests!.Stop();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.PolicyScanCompletedHook = (_, token) => release.Task.WaitAsync(token);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(f.Docs, WorkspaceScanOptions.IgnoreFileName), "private.md\n");
            switch (surface)
            {
                case "search":
                    var search = workspace.Search("policyword");
                    Assert.NotNull(search.Error);
                    Assert.Empty(search.Hits);
                    break;
                case "quick-open":
                    var quickOpen = workspace.QuickOpen("private");
                    Assert.NotNull(quickOpen.Error);
                    Assert.Empty(quickOpen.Files);
                    break;
                case "tasks":
                    var tasks = await workspace.Tasks.ScanAsync(workspace.Snapshot.Files, workspace.Profile,
                        new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer));
                    Assert.NotNull(tasks.Error);
                    Assert.Empty(tasks.Entries);
                    break;
            }
        }
        finally
        {
            release.TrySetResult();
            workspace.PolicyScanCompletedHook = null;
        }
    }

    [Theory]
    [InlineData("save")]
    [InlineData("tree")]
    [InlineData("rebuild")]
    public async Task Direct_workspace_operations_block_results_when_rules_become_unreadable(string operation)
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("private.md", "# Secret confidentialpolicy\n\n- [ ] private task");
        var ignore = await f.WriteAsync(WorkspaceScanOptions.IgnoreFileName, "# no exclusions\n");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        Assert.Single(workspace.Search("confidentialpolicy").Hits);

        using (var locked = new FileStream(ignore, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            if (operation == "save")
                await Assert.ThrowsAnyAsync<IOException>(() => workspace.NotifySavedAsync(path, "# Secret confidentialpolicy\n\n- [ ] private task"));
            else if (operation == "tree")
                await Assert.ThrowsAnyAsync<IOException>(() => workspace.RescanTreeAsync());
            else
                await Assert.ThrowsAnyAsync<IOException>(() => workspace.RebuildSearchAsync());

            var search = workspace.Search("confidentialpolicy");
            Assert.NotNull(search.Error);
            Assert.Empty(search.Hits);
            Assert.Null(workspace.Graph.GetDocument(path));
            var tasks = await workspace.Tasks.ScanAsync(workspace.Snapshot.Files, workspace.Profile,
                new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer));
            Assert.NotNull(tasks.Error);
            Assert.Empty(tasks.Entries);
        }

        if (operation == "tree")
        {
            await workspace.RescanTreeAsync();
            Assert.Null(workspace.UpdatesPausedReason);
            Assert.True(workspace.IsContentAvailable);
        }
        else
        {
            var recovered = WatchForRescan(workspace);
            workspace.RequestRescan();
            await recovered.WaitAsync(TimeSpan.FromSeconds(15));
        }
        Assert.Null(workspace.Search("confidentialpolicy").Error);
        Assert.Single(workspace.Search("confidentialpolicy").Hits);
        Assert.NotNull(workspace.Graph.GetDocument(path));
    }

    [Fact]
    public async Task Failed_save_notification_keeps_the_other_dirty_tab_as_the_workspace_overlay()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk");
        var ignore = await f.WriteAsync(WorkspaceScanOptions.IgnoreFileName, "# no exclusions\n");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var workspace = f.Shell.Workspace!;
        var saved = (await f.Shell.OpenFileAsync(path))!;
        var draft = (await f.Shell.OpenFileAsync(path, duplicateBehavior: DuplicateOpenBehavior.NewTab))!;
        saved.ApplyEdits([new Tern.Domain.Text.TextEdit(0, saved.CurrentText.Length, "# Saved version")]);
        draft.ApplyEdits([new Tern.Domain.Text.TextEdit(0, draft.CurrentText.Length, "# Unreadableduplicate")]);

        using (var locked = new FileStream(ignore, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.True(await f.Shell.SaveTabAsync(saved));

        Assert.False(saved.IsDirty);
        Assert.True(draft.IsDirty);
        Assert.Equal("# Unreadableduplicate", draft.CurrentText);
        Assert.Equal("# Saved version", await File.ReadAllTextAsync(path));
        var recovered = WatchForRescan(workspace);
        workspace.RequestRescan();
        await recovered.WaitAsync(TimeSpan.FromSeconds(15));
        await workspace.GraphIdle.WaitAsync(TimeSpan.FromSeconds(15));
        var result = Assert.Single(workspace.Search("Unreadableduplicate").Hits);
        Assert.True(result.FromUnsavedBuffer);
        Assert.Equal("Unreadableduplicate", workspace.Graph.GetDocument(path)!.Title);
    }

    [Fact]
    public async Task Direct_policy_retry_does_not_complete_previously_canceled_preparation()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("note.md", "# Retryable");
        var ignore = await f.WriteAsync(WorkspaceScanOptions.IgnoreFileName, "# no exclusions\n");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"),
            treeReady: ready => ready.CancelContentPreparation());
        Assert.False(workspace.IsContentReady);

        using (var locked = new FileStream(ignore, FileMode.Open, FileAccess.Read, FileShare.None))
            await Assert.ThrowsAnyAsync<IOException>(() => workspace.RescanTreeAsync());

        await workspace.RescanTreeAsync();
        Assert.False(workspace.IsContentReady);
        Assert.False(workspace.IsContentAvailable);
        Assert.Contains("paused", workspace.UpdatesPausedReason!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("exclusions are unavailable", workspace.UpdatesPausedReason!, StringComparison.OrdinalIgnoreCase);
        var resumed = WatchForRescan(workspace);
        workspace.RequestRescan();
        await resumed.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(workspace.IsContentReady);
        Assert.True(workspace.IsContentAvailable);
        Assert.Null(workspace.UpdatesPausedReason);
        Assert.Single(workspace.Search("Retryable").Hits);
    }

    [Fact]
    public async Task A_rescan_requested_while_a_failed_refresh_finishes_is_not_lost()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("note.md", "# Retryable");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.ChangeProcessingHook = _ => throw new IOException("Synthetic refresh failure");
        workspace.FailedRefreshHook = async () =>
        {
            failed.TrySetResult();
            await release.Task;
        };
        try
        {
            workspace.RequestRescan();
            await failed.Task.WaitAsync(TimeSpan.FromSeconds(15));
            workspace.ChangeProcessingHook = null;
            workspace.FailedRefreshHook = null;
            var completed = WatchForRescan(workspace);
            workspace.RequestRescan();
            release.TrySetResult();
            await completed.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(workspace.IsContentReady);
            Assert.Null(workspace.UpdatesPausedReason);
            Assert.Single(workspace.Search("retryable").Hits);
        }
        finally
        {
            release.TrySetResult();
            workspace.ChangeProcessingHook = null;
            workspace.FailedRefreshHook = null;
        }
    }

    [Fact]
    public async Task Ignore_change_during_an_incremental_update_reconciles_every_consumer_before_publishing()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("private.md", "# Initial secretpolicy");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstPublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        workspace.ChangeProcessingHook = async _ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                firstStarted.TrySetResult();
                await releaseFirst.Task;
            }
            else
            {
                secondStarted.TrySetResult();
                await releaseSecond.Task;
            }
        };
        workspace.FilesChanged += (_, _) => firstPublished.TrySetResult();

        try
        {
            await File.WriteAllTextAsync(path, "# Changed secretpolicy");
            await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await f.WriteAsync(WorkspaceScanOptions.IgnoreFileName, "private.md\n");
            await Task.Delay(900);
            releaseFirst.TrySetResult();
            await firstPublished.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));

            Assert.DoesNotContain(workspace.Snapshot.Files, file => WorkspacePaths.PathsEqual(file.FullPath, path));
            Assert.Null(workspace.Graph.GetDocument(path));
            Assert.Empty(workspace.Search("secretpolicy").Hits);
        }
        finally
        {
            releaseFirst.TrySetResult();
            releaseSecond.TrySetResult();
            workspace.ChangeProcessingHook = null;
        }
    }

    [Fact]
    public async Task Atomic_ignore_replacement_during_a_scan_uses_the_replacement_policy_everywhere()
    {
        using var f = new ShellFixture();
        var first = await f.WriteAsync("first.md", "# First policyalpha\n\n- [ ] first task");
        var second = await f.WriteAsync("second.md", "# Second policybeta\n\n- [ ] second task");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        var ignore = Path.Combine(f.Docs, WorkspaceScanOptions.IgnoreFileName);
        var replacement = Path.Combine(f.Docs, ".ternignore-replacement");
        var replaced = 0;
        var processing = 0;
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.ChangeProcessingHook = async _ =>
        {
            if (Interlocked.Increment(ref processing) <= 1) return;
            secondStarted.TrySetResult();
            await releaseSecond.Task;
        };
        workspace.PolicyScanCompletedHook = async (_, token) =>
        {
            if (Interlocked.Exchange(ref replaced, 1) != 0) return;
            await File.WriteAllTextAsync(replacement, "second.md\n", token);
            File.Move(replacement, ignore, overwrite: true);
        };
        try
        {
            var finished = WatchForRescan(workspace);
            await File.WriteAllTextAsync(ignore, "first.md\n");
            await finished.WaitAsync(TimeSpan.FromSeconds(15));
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));

            Assert.Equal(1, replaced);
            Assert.Contains(workspace.Snapshot.Files, file => WorkspacePaths.PathsEqual(file.FullPath, first));
            Assert.DoesNotContain(workspace.Snapshot.Files, file => WorkspacePaths.PathsEqual(file.FullPath, second));
            Assert.NotNull(workspace.Graph.GetDocument(first));
            Assert.Null(workspace.Graph.GetDocument(second));
            Assert.NotNull(workspace.Search("policyalpha").Error);
            Assert.Empty(workspace.Search("policyalpha").Hits);
            var stabilized = WatchForRescan(workspace);
            releaseSecond.TrySetResult();
            await stabilized.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Null(workspace.Search("policyalpha").Error);
            Assert.Single(workspace.Search("policyalpha").Hits);
            Assert.Empty(workspace.Search("policybeta").Hits);
            var tasks = await workspace.Tasks.ScanAsync(workspace.Snapshot.Files, workspace.Profile,
                new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer));
            Assert.Contains(tasks.Entries, entry => WorkspacePaths.PathsEqual(entry.Path, first));
            Assert.DoesNotContain(tasks.Entries, entry => WorkspacePaths.PathsEqual(entry.Path, second));
        }
        finally
        {
            releaseSecond.TrySetResult();
            workspace.ChangeProcessingHook = null;
            workspace.PolicyScanCompletedHook = null;
        }
    }

    [Fact]
    public async Task Ignore_replacement_during_content_reconciliation_is_retried_before_publication()
    {
        using var f = new ShellFixture();
        var first = await f.WriteAsync("first.md", "# First policyalpha");
        var second = await f.WriteAsync("second.md", "# Second policybeta");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        var ignore = Path.Combine(f.Docs, WorkspaceScanOptions.IgnoreFileName);
        var replacement = Path.Combine(f.Docs, ".ternignore-replacement");
        var processing = 0;
        var replaced = 0;
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.ChangeProcessingHook = async _ =>
        {
            if (Interlocked.Increment(ref processing) <= 1) return;
            secondStarted.TrySetResult();
            await releaseSecond.Task;
        };
        workspace.PolicyReconcileCompletedHook = async (_, token) =>
        {
            if (Interlocked.Exchange(ref replaced, 1) != 0) return;
            await File.WriteAllTextAsync(replacement, "second.md\n", token);
            File.Move(replacement, ignore, overwrite: true);
        };
        try
        {
            var finished = WatchForRescan(workspace);
            await File.WriteAllTextAsync(ignore, "first.md\n");
            await finished.WaitAsync(TimeSpan.FromSeconds(15));
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));

            Assert.Contains(workspace.Snapshot.Files, file => WorkspacePaths.PathsEqual(file.FullPath, first));
            Assert.DoesNotContain(workspace.Snapshot.Files, file => WorkspacePaths.PathsEqual(file.FullPath, second));
            Assert.NotNull(workspace.Graph.GetDocument(first));
            Assert.Null(workspace.Graph.GetDocument(second));
            Assert.NotNull(workspace.Search("policyalpha").Error);
            Assert.Empty(workspace.Search("policyalpha").Hits);
            var stabilized = WatchForRescan(workspace);
            releaseSecond.TrySetResult();
            await stabilized.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Null(workspace.Search("policyalpha").Error);
            Assert.Single(workspace.Search("policyalpha").Hits);
            Assert.Empty(workspace.Search("policybeta").Hits);
        }
        finally
        {
            releaseSecond.TrySetResult();
            workspace.ChangeProcessingHook = null;
            workspace.PolicyReconcileCompletedHook = null;
        }
    }

    [Fact]
    public async Task Ignore_change_removes_cached_excluded_results_even_when_preparation_was_canceled()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("private.md", "# Cached sensitivepolicy");
        var indexDirectory = f.Root.File("index");
        using (var initial = await WorkspaceSession.OpenAsync(f.Docs, indexDirectory))
        {
            Assert.Single(initial.Search("sensitivepolicy").Hits);
            initial.Dispose();
            await initial.TeardownCompleted.WaitAsync(TimeSpan.FromSeconds(10));
        }

        using var paused = await WorkspaceSession.OpenAsync(f.Docs, indexDirectory,
            treeReady: ready => ready.CancelContentPreparation());
        Assert.False(paused.IsContentReady);
        Assert.Single(paused.Search("sensitivepolicy").Hits);

        var finished = WatchForRescan(paused);
        await f.WriteAsync(WorkspaceScanOptions.IgnoreFileName, "private.md\n");
        await finished.WaitAsync(TimeSpan.FromSeconds(15));

        Assert.False(paused.IsContentReady);
        Assert.DoesNotContain(paused.Snapshot.Files, file => WorkspacePaths.PathsEqual(file.FullPath, path));
        Assert.Null(paused.Graph.GetDocument(path));
        Assert.Empty(paused.Search("sensitivepolicy").Hits);
    }

    [Fact]
    public async Task A_new_file_in_a_readmitted_folder_is_not_lost_during_the_policy_scan()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("archive\\old.md", "# Old");
        var ignore = await f.WriteAsync(WorkspaceScanOptions.IgnoreFileName, "archive/\n");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        var newPath = Path.Combine(f.Docs, "archive", "new.md");
        var scanStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseScan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var converged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scans = 0;
        workspace.PolicyScanCompletedHook = async (_, _) =>
        {
            if (Interlocked.Increment(ref scans) != 1) return;
            scanStarted.TrySetResult();
            await releaseScan.Task;
        };
        workspace.FilesChanged += (_, _) =>
        {
            if (workspace.Snapshot.Files.Any(file => WorkspacePaths.PathsEqual(file.FullPath, newPath))
                && workspace.Search("readmittednew").Hits.Any(hit => WorkspacePaths.PathsEqual(hit.Path, newPath)))
                converged.TrySetResult();
        };
        try
        {
            File.Delete(ignore);
            await scanStarted.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await File.WriteAllTextAsync(newPath, "# Readmittednew");
            await Task.Delay(900);
            releaseScan.TrySetResult();
            await converged.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotNull(workspace.Graph.GetDocument(newPath));
        }
        finally
        {
            releaseScan.TrySetResult();
            workspace.PolicyScanCompletedHook = null;
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Ignore_changes_exclude_dirty_buffers_without_losing_them_and_readmit_the_latest_text(bool indexed, bool deleted)
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("private.md", "# Disk\n\n- [ ] disk task");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), indexContent: indexed);
        var text = "# Initialdraft\n\n- [ ] initial task";
        workspace.SetUnsavedText(path, text);
        await workspace.GraphIdle;
        Assert.Equal("Initialdraft", workspace.Graph.GetDocument(path)!.Title);
        if (indexed) Assert.Single(workspace.Search("Initialdraft").Hits);

        if (deleted)
        {
            var removal = WatchForFileChange(workspace, path);
            File.Delete(path);
            await removal.WaitAsync(TimeSpan.FromSeconds(15));
        }

        var ignoreFile = Path.Combine(f.Docs, WorkspaceScanOptions.IgnoreFileName);
        var excluded = WatchForRescan(workspace, policy => !policy.IsRelevantChange(path));
        await File.WriteAllTextAsync(ignoreFile, "private.md\n");
        await excluded.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.DoesNotContain(workspace.Snapshot.Files, file => WorkspacePaths.PathsEqual(file.FullPath, path));
        Assert.Null(workspace.Graph.GetDocument(path));
        if (indexed) Assert.Empty(workspace.Search("Initialdraft").Hits);

        text = "# Latestdraft\n\n- [ ] latest task";
        workspace.SetUnsavedText(path, text);
        await workspace.GraphIdle;
        Assert.Null(workspace.Graph.GetDocument(path));
        if (indexed) Assert.Empty(workspace.Search("Latestdraft").Hits);
        var preview = await workspace.CreateFindReplace().PreviewAsync([path], new FindOptions("Latestdraft", "Other"));
        Assert.Equal(text, Assert.Single(preview.Files).OriginalText);
        var buffers = new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer)
        {
            [path] = new(Guid.NewGuid(), 1, text.Length, true, () => text, null),
        };
        var excludedTasks = await workspace.Tasks.ScanAsync(workspace.Snapshot.Files, workspace.Profile, buffers);
        Assert.Empty(excludedTasks.Entries);

        var admitted = WatchForRescan(workspace, policy => policy.IsRelevantChange(path));
        File.Delete(ignoreFile);
        await admitted.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal("Latestdraft", workspace.Graph.GetDocument(path)!.Title);
        if (indexed) Assert.Single(workspace.Search("Latestdraft").Hits);
        var admittedTasks = await workspace.Tasks.ScanAsync(workspace.Snapshot.Files, workspace.Profile, buffers);
        Assert.Contains(admittedTasks.Entries, entry => WorkspacePaths.PathsEqual(entry.Path, path)
            && entry.Text.Contains("latest", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Saving_an_excluded_buffer_does_not_restore_it_to_workspace_results(bool indexed)
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("private.md", "# Disk");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), indexContent: indexed);
        workspace.SetUnsavedText(path, "# Pending");
        await workspace.GraphIdle;
        var excluded = WatchForRescan(workspace);
        await File.WriteAllTextAsync(Path.Combine(f.Docs, WorkspaceScanOptions.IgnoreFileName), "private.md\n");
        await excluded.WaitAsync(TimeSpan.FromSeconds(15));
        await File.WriteAllTextAsync(path, "# Savedexcluded");
        await workspace.NotifySavedAsync(path, "# Savedexcluded");
        Assert.Null(workspace.Graph.GetDocument(path));
        if (indexed) Assert.Empty(workspace.Search("Savedexcluded").Hits);
    }

    [Fact]
    public async Task Ignore_changes_evict_explicitly_excluded_results_even_when_tree_scan_is_incomplete()
    {
        using var f = new ShellFixture();
        var excludedPath = await f.WriteAsync("private.md", "# Secretpolicyword");
        var keepPath = await f.WriteAsync("keep.md", "# Retainedpolicyword");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"),
            new WorkspaceScanOptions { MaxEntries = 2 });
        Assert.True(workspace.Snapshot.IsComplete);
        Assert.Single(workspace.Search("Secretpolicyword").Hits);
        Assert.Single(workspace.Search("Retainedpolicyword").Hits);
        for (var index = 0; index < 8; index++)
            await f.WriteAsync($"overflow-{index}.bin", "not a note");

        var rescanned = WatchForRescan(workspace);
        await File.WriteAllTextAsync(Path.Combine(f.Docs, WorkspaceScanOptions.IgnoreFileName), "private.md\n");
        await rescanned.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.False(workspace.Snapshot.IsComplete);
        Assert.Null(workspace.Graph.GetDocument(excludedPath));
        Assert.Empty(workspace.Search("Secretpolicyword").Hits);
        Assert.NotNull(workspace.Graph.GetDocument(keepPath));
        Assert.Single(workspace.Search("Retainedpolicyword").Hits);
    }

    [Fact]
    public async Task Successful_content_loading_finishes_ready_and_a_failed_load_keeps_tree_with_problem()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("seed.md", "# Seed zebra");
        using (var ready = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index-ok"), treeReady: _ => { }))
        {
            Assert.True(ready.IsContentReady);
            Assert.False(ready.IsPreparingContent);
            Assert.Equal("Search ready", ready.ContentStatus);
            Assert.Single(ready.Search("zebra").Hits);
        }

        var brokenProgress = new CallbackProgress<IndexProgress>(_ => throw new IOException("synthetic progress failure"));
        using var failed = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index-fail"), progress: brokenProgress, treeReady: _ => { });
        Assert.Single(failed.Snapshot.Files);
        Assert.False(failed.IsContentReady);
        Assert.False(failed.IsPreparingContent);
        Assert.Contains("synthetic progress failure", failed.UpdatesPausedReason);
        Assert.Contains("incomplete", failed.ContentStatus);
    }

    [Fact]
    public async Task Cancelling_before_scan_without_a_published_tree_preserves_the_original_cancellation_contract()
    {
        using var f = new ShellFixture();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), cancellationToken: cancelled.Token));
    }

    private static Task WatchForRescan(WorkspaceSession session, Func<WorkspaceFilter, bool>? matches = null)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<WorkspaceChangeSet>? handler = null;
        handler = (_, changes) =>
        {
            if (!changes.RescanRequired || matches is not null && (session.Snapshot.Policy is not { } policy || !matches(policy))) return;
            session.FilesChanged -= handler;
            completed.TrySetResult();
        };
        session.FilesChanged += handler;
        return completed.Task;
    }

    private static Task WatchForFileChange(WorkspaceSession session, string path)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<WorkspaceChangeSet>? handler = null;
        handler = (_, changes) =>
        {
            if (changes.RescanRequired || !changes.Changes.Any(change => WorkspacePaths.PathsEqual(change.Path, path))) return;
            session.FilesChanged -= handler;
            completed.TrySetResult();
        };
        session.FilesChanged += handler;
        return completed.Task;
    }

    private sealed class CallbackProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
