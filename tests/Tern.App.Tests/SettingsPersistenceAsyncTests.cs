using Tern.App.Settings;
using Tern.App.Shell;
using Tern.Workspaces;

namespace Tern.App.Tests;

public sealed class SettingsPersistenceAsyncTests
{
    [Fact]
    public void New_preferences_round_trip_alongside_legacy_settings_and_regex_rules()
    {
        using var directory = new TempDir();
        var store = new SettingsStore(directory.Path);
        store.Save(new AppSettings { DefaultCodeLanguage = "C#", PromptForTypedCodeFence = false,
            WorkspaceSearchPageSize = 1, LibrarySearchPageSize = 73,
            SkippedFolders = ["bin", @"regex:^build-\d+$"], WorkspaceExclusions = ["archive/", "regex:[.]draft[.]md$"] });

        var saved = store.Load();
        Assert.Equal("csharp", saved.DefaultCodeLanguage);
        Assert.False(saved.PromptForTypedCodeFence);
        Assert.Equal(10, saved.WorkspaceSearchPageSize);
        Assert.Equal(73, saved.LibrarySearchPageSize);
        Assert.Equal(["bin", @"regex:^build-\d+$"], saved.SkippedFolders);
        Assert.Equal(["archive/", "regex:[.]draft[.]md$"], saved.WorkspaceExclusions);

        File.WriteAllText(store.FilePath, """{"WordWrap":false}""");
        var legacy = store.Load();
        Assert.False(legacy.WordWrap);
        Assert.True(legacy.PromptForTypedCodeFence);
        Assert.Equal("text", legacy.DefaultCodeLanguage);
        Assert.Equal(40, legacy.WorkspaceSearchPageSize);
        Assert.Equal(50, legacy.LibrarySearchPageSize);
    }

    [Fact]
    public async Task Settings_store_persists_a_deep_snapshot_after_a_locked_file_becomes_available()
    {
        using var directory = new TempDir();
        var store = new SettingsStore(directory.Path);
        store.Save(new AppSettings());
        var settings = new AppSettings
        {
            WordWrap = false,
            WorkspaceExclusions = ["before"],
            SavedWorkspaceSearches = { ["workspace"] = ["first"] },
            RemoteImageTrustedFiles = ["approved-before"]
        };
        Task save;
        using (var locked = new FileStream(store.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            save = store.SaveAsync(settings);
            settings.WordWrap = true;
            settings.WorkspaceExclusions.Add("after");
            settings.SavedWorkspaceSearches["workspace"].Add("second");
            settings.RemoteImageTrustedFiles.Clear();
            await Task.Delay(150);
            Assert.False(save.IsCompleted);
        }
        await save.WaitAsync(TimeSpan.FromSeconds(5));
        var saved = store.Load();
        Assert.False(saved.WordWrap);
        Assert.Equal(["before"], saved.WorkspaceExclusions);
        Assert.Equal(["first"], saved.SavedWorkspaceSearches["workspace"]);
        Assert.Equal(["approved-before"], saved.RemoteImageTrustedFiles);
    }

    [Fact]
    public async Task Cancellation_while_retrying_a_locked_settings_file_keeps_the_existing_values()
    {
        using var directory = new TempDir();
        var store = new SettingsStore(directory.Path);
        store.Save(new AppSettings { WordWrap = true });
        using var cancellation = new CancellationTokenSource();
        using (var locked = new FileStream(store.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var save = store.SaveAsync(new AppSettings { WordWrap = false }, cancellation.Token);
            await Task.Delay(150);
            Assert.False(save.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => save);
        }
        Assert.True(store.Load().WordWrap);
    }

    [Fact]
    public async Task Atomic_async_write_waits_without_blocking_for_a_locked_target_and_honours_cancellation()
    {
        using var directory = new TempDir();
        var path = Path.Combine(directory.Path, "target.json");
        await File.WriteAllTextAsync(path, "old");

        Task write;
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            write = AtomicFile.WriteAllBytesAsync(path, "new"u8.ToArray());
            await Task.Delay(100);
            Assert.False(write.IsCompleted);
        }
        await write.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("new", await File.ReadAllTextAsync(path));

        using var cancellation = new CancellationTokenSource();
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var cancelled = AtomicFile.WriteAllBytesAsync(path, "newer"u8.ToArray(), cancellation.Token);
            await Task.Delay(60);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        }
        Assert.Equal("new", await File.ReadAllTextAsync(path));
        Assert.Empty(Directory.GetFiles(directory.Path, ".*.tmp"));
    }

    [Fact]
    public async Task Queue_coalesces_adjacent_preferences_but_keeps_transaction_barriers_in_order()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var written = new List<double>();
        var queue = new SettingsWriteQueue(async (settings, _) =>
        {
            written.Add(settings.EditorFontSize);
            if (settings.EditorFontSize == 11)
            {
                started.TrySetResult();
                await release.Task;
            }
        });
        var first = queue.Enqueue(new AppSettings { EditorFontSize = 11 }, coalesce: true);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var second = queue.Enqueue(new AppSettings { EditorFontSize = 12 }, coalesce: true);
            var third = queue.Enqueue(new AppSettings { EditorFontSize = 13 }, coalesce: true);
            var transaction = queue.Enqueue(new AppSettings { EditorFontSize = 14 }, coalesce: false);
            var latest = queue.Enqueue(new AppSettings { EditorFontSize = 15 }, coalesce: true);
            Assert.Same(second, third);
            release.TrySetResult();
            await Task.WhenAll(first, second, third, transaction, latest).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal([11, 13, 14, 15], written);
            Assert.Equal(13, (await second).Snapshot.EditorFontSize);
            Assert.Equal((await second).Sequence, (await third).Sequence);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task Failed_queue_entry_does_not_hide_the_failure_or_block_later_writes()
    {
        var written = new List<double>();
        var queue = new SettingsWriteQueue((settings, _) =>
        {
            if (settings.EditorFontSize == 11) throw new IOException("Synthetic failure");
            written.Add(settings.EditorFontSize);
            return Task.CompletedTask;
        });
        var failed = queue.Enqueue(new AppSettings { EditorFontSize = 11 }, coalesce: false);
        var next = queue.Enqueue(new AppSettings { EditorFontSize = 12 }, coalesce: false);
        await Assert.ThrowsAsync<IOException>(() => failed);
        await next.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal([12], written);
    }

    [Fact]
    public async Task Rapid_shell_settings_writes_leave_the_last_intended_values_on_disk()
    {
        using var f = new ShellFixture();
        Assert.True(f.Shell.SaveSettings());
        var path = Path.Combine(f.Shell.Paths.SettingsDirectory, "settings.json");
        Task<bool>[] saves;
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            f.Shell.Settings.WordWrap = false;
            var first = f.Shell.SaveSettingsAsync();
            await Task.Delay(150);
            Assert.False(first.IsCompleted);
            f.Shell.Settings.WordWrap = true;
            var second = f.Shell.SaveSettingsAsync();
            f.Shell.Settings.WordWrap = false;
            f.Shell.Settings.EditorFontSize = 23;
            var last = f.Shell.SaveSettingsAsync();
            saves = [first, second, last];
        }
        Assert.All(await Task.WhenAll(saves).WaitAsync(TimeSpan.FromSeconds(10)), Assert.True);
        var loaded = new SettingsStore(f.Shell.Paths.SettingsDirectory).Load();
        Assert.False(loaded.WordWrap);
        Assert.Equal(23, loaded.EditorFontSize);
    }

    [Fact]
    public async Task Applied_exclusions_reconcile_open_workspaces_and_browsed_folders_without_losing_dirty_text()
    {
        using var f = new ShellFixture();
        var firstPath = await f.WriteAsync("private.md", "# Disk initial");
        var otherRoot = f.Root.File("other");
        Directory.CreateDirectory(otherRoot);
        var secondPath = Path.Combine(otherRoot, "private.md");
        await File.WriteAllTextAsync(secondPath, "# Other initial");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs, recordRecent: false));
        var first = f.Shell.Workspace!;
        Assert.True(await f.Shell.OpenFolderAsync(otherRoot, recordRecent: false));
        var second = f.Shell.Workspace!;
        first.SetUnsavedText(firstPath, "# Dirty retainedsettings");
        await first.GraphIdle;
        Assert.Single(first.Search("retainedsettings").Hits);

        var firstExcluded = WaitForRescan(first);
        var secondExcluded = WaitForRescan(second);
        Assert.True(await f.Shell.CommitSettingsAsync(
            () => f.Shell.Settings.WorkspaceExclusions = ["private.md"],
            () => f.Shell.Settings.WorkspaceExclusions = []));
        await Task.WhenAll(firstExcluded, secondExcluded).WaitAsync(TimeSpan.FromSeconds(6));
        Assert.DoesNotContain(first.Snapshot.Files, file => WorkspacePaths.PathsEqual(file.FullPath, firstPath));
        Assert.DoesNotContain(second.Snapshot.Files, file => WorkspacePaths.PathsEqual(file.FullPath, secondPath));
        Assert.Null(first.Graph.GetDocument(firstPath));
        Assert.Null(second.Graph.GetDocument(secondPath));
        Assert.Empty(first.Search("retainedsettings").Hits);
        Assert.Equal("# Disk initial", await File.ReadAllTextAsync(firstPath));

        var firstAdmitted = WaitForRescan(first);
        var secondAdmitted = WaitForRescan(second);
        Assert.True(await f.Shell.CommitSettingsAsync(
            () => f.Shell.Settings.WorkspaceExclusions = [],
            () => f.Shell.Settings.WorkspaceExclusions = ["private.md"]));
        await Task.WhenAll(firstAdmitted, secondAdmitted).WaitAsync(TimeSpan.FromSeconds(6));
        Assert.Equal("Dirty retainedsettings", first.Graph.GetDocument(firstPath)!.Title);
        Assert.Single(first.Search("retainedsettings").Hits);
        Assert.NotNull(second.Graph.GetDocument(secondPath));
    }

    [Fact]
    public async Task Skipped_folders_default_to_generated_folders_and_can_be_edited()
    {
        using var f = new ShellFixture();
        var cached = await f.WriteAsync(Path.Combine("__pycache__", "cached.md"), "# Cached");
        var kept = await f.WriteAsync("kept.md", "# Kept");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs, recordRecent: false));
        var workspace = f.Shell.Workspace!;
        Assert.Contains(workspace.Snapshot.Files, file => WorkspacePaths.PathsEqual(file.FullPath, kept));
        Assert.DoesNotContain(workspace.Snapshot.Files, file => WorkspacePaths.PathsEqual(file.FullPath, cached));

        var admitted = WaitForRescan(workspace);
        Assert.True(await f.Shell.CommitSettingsAsync(
            () => f.Shell.Settings.SkippedFolders = [".git", "node_modules"],
            () => f.Shell.Settings.SkippedFolders = [.. AppSettings.DefaultSkippedFolders]));
        await admitted.WaitAsync(TimeSpan.FromSeconds(6));
        Assert.Contains(workspace.Snapshot.Files, file => WorkspacePaths.PathsEqual(file.FullPath, cached));
    }

    [Fact]
    public async Task Failed_exclusion_settings_transaction_does_not_change_open_workspace_admission()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("private.md", "# Still visible");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs, recordRecent: false));
        var workspace = f.Shell.Workspace!;
        Assert.True(f.Shell.SaveSettings());
        var settings = Path.Combine(f.Shell.Paths.SettingsDirectory, "settings.json");
        using (var locked = new FileStream(settings, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(await f.Shell.CommitSettingsAsync(
                () => f.Shell.Settings.WorkspaceExclusions = ["private.md"],
                () => f.Shell.Settings.WorkspaceExclusions = []).WaitAsync(TimeSpan.FromSeconds(6)));
        }
        Assert.Empty(f.Shell.Settings.WorkspaceExclusions);
        Assert.Contains(workspace.Snapshot.Files, file => WorkspacePaths.PathsEqual(file.FullPath, path));
        Assert.NotNull(workspace.Graph.GetDocument(path));
        Assert.Single(workspace.Search("visible").Hits);
    }

    [Fact]
    public async Task Reset_application_with_a_locked_settings_file_stays_asynchronous_and_completes_when_released()
    {
        using var f = new ShellFixture();
        f.Shell.Settings.EditorFontSize = 24;
        Assert.True(f.Shell.SaveSettings());
        var settings = Path.Combine(f.Shell.Paths.SettingsDirectory, "settings.json");
        Task<bool> reset;
        using (var locked = new FileStream(settings, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            reset = f.Shell.ResetApplicationAsync(new ResetOptions(RecentHistory: false, Preferences: true));
            await Task.Delay(300);
            Assert.False(reset.IsCompleted);
        }
        Assert.True(await reset.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(new AppSettings().EditorFontSize, f.Shell.Settings.EditorFontSize);
    }

    [Fact]
    public async Task Coalesced_exclusion_writes_apply_the_latest_durable_policy()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("private.md", "# Coalesced visible");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs, recordRecent: false));
        var workspace = f.Shell.Workspace!;
        Assert.True(f.Shell.SaveSettings());
        var settings = Path.Combine(f.Shell.Paths.SettingsDirectory, "settings.json");
        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.FilesChanged += (_, changes) =>
        {
            if (changes.RescanRequired && workspace.PolicyBlockReason is null
                && !workspace.Snapshot.Files.Any(file => WorkspacePaths.PathsEqual(file.FullPath, path)))
                applied.TrySetResult();
        };
        Task<bool>[] saves;
        using (var locked = new FileStream(settings, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            f.Shell.Settings.WorkspaceExclusions = ["unrelated.md"];
            var first = f.Shell.SaveSettingsAsync();
            await Task.Delay(150);
            f.Shell.Settings.WorkspaceExclusions = [];
            var second = f.Shell.SaveSettingsAsync();
            f.Shell.Settings.WorkspaceExclusions = ["private.md"];
            var last = f.Shell.SaveSettingsAsync();
            saves = [first, second, last];
        }
        Assert.All(await Task.WhenAll(saves).WaitAsync(TimeSpan.FromSeconds(10)), Assert.True);
        await applied.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(["private.md"], new SettingsStore(f.Shell.Paths.SettingsDirectory).Load().WorkspaceExclusions);
        Assert.Equal("private.md", workspace.Options.ExcludePatterns.Last());
        Assert.Contains("__pycache__/", workspace.Options.ExcludePatterns);
        Assert.Empty(workspace.Search("visible").Hits);
    }

    private static Task WaitForRescan(WorkspaceSession workspace)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<WorkspaceChangeSet>? handler = null;
        handler = (_, changes) =>
        {
            if (!changes.RescanRequired) return;
            workspace.FilesChanged -= handler;
            completed.TrySetResult();
        };
        workspace.FilesChanged += handler;
        return completed.Task;
    }

    [Fact]
    public async Task Failed_transaction_rolls_back_before_a_later_preference_snapshot_is_captured()
    {
        using var f = new ShellFixture();
        Assert.True(f.Shell.SaveSettings());
        var path = Path.Combine(f.Shell.Paths.SettingsDirectory, "settings.json");
        Task<bool> later;
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var transaction = f.Shell.CommitSettingsAsync(
                () => f.Shell.Settings.WordWrap = false,
                () => f.Shell.Settings.WordWrap = true);
            await Task.Delay(150);
            f.Shell.Settings.EditorFontSize = 23;
            later = f.Shell.SaveSettingsAsync();
            Assert.False(later.IsCompleted);
            Assert.False(await transaction.WaitAsync(TimeSpan.FromSeconds(6)));
            Assert.True(f.Shell.Settings.WordWrap);
        }
        Assert.True(await later.WaitAsync(TimeSpan.FromSeconds(5)));
        var loaded = new SettingsStore(f.Shell.Paths.SettingsDirectory).Load();
        Assert.True(loaded.WordWrap);
        Assert.Equal(23, loaded.EditorFontSize);
    }

    [Fact]
    public async Task Exit_flush_includes_preferences_changed_while_an_earlier_write_is_blocked()
    {
        using var f = new ShellFixture();
        Assert.True(f.Shell.SaveSettings());
        var path = Path.Combine(f.Shell.Paths.SettingsDirectory, "settings.json");
        Task<bool> flush;
        Task<bool> changed;
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            flush = f.Shell.FlushSettingsAsync();
            await Task.Delay(150);
            f.Shell.Settings.WordWrap = false;
            changed = f.Shell.SaveSettingsAsync();
            Assert.False(flush.IsCompleted);
        }
        Assert.True(await changed.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(await flush.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(new SettingsStore(f.Shell.Paths.SettingsDirectory).Load().WordWrap);
    }

    [Fact]
    public async Task Failed_reset_preserves_newer_changes_and_does_not_restore_default_settings_later()
    {
        using var f = new ShellFixture();
        f.Shell.Settings.WordWrap = false;
        f.Shell.Settings.EditorFontSize = 18;
        Assert.True(f.Shell.SaveSettings());
        var path = Path.Combine(f.Shell.Paths.SettingsDirectory, "settings.json");
        Task<bool> later;
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var reset = f.Shell.ResetApplicationAsync(new ResetOptions(RecentHistory: false, Preferences: true));
            await Task.Delay(150);
            Assert.True(f.Shell.Settings.WordWrap);
            f.Shell.Settings.EditorFontSize = 23;
            later = f.Shell.SaveSettingsAsync();
            Assert.False(await reset.WaitAsync(TimeSpan.FromSeconds(6)));
            Assert.False(f.Shell.Settings.WordWrap);
            Assert.Equal(23, f.Shell.Settings.EditorFontSize);
        }
        Assert.True(await later.WaitAsync(TimeSpan.FromSeconds(5)));
        var loaded = new SettingsStore(f.Shell.Paths.SettingsDirectory).Load();
        Assert.False(loaded.WordWrap);
        Assert.Equal(23, loaded.EditorFontSize);
    }
}
