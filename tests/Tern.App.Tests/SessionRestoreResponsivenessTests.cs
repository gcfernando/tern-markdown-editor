using System.Security.Cryptography;
using System.Text;
using Tern.App.Commands;
using Tern.App.Shell;
using Tern.Domain.Text;
using Tern.Filesystem;
using Tern.Workspaces;

namespace Tern.App.Tests;

public sealed class SessionRestoreResponsivenessTests
{
    [Theory]
    [InlineData(100)]
    [InlineData(500)]
    [InlineData(2000)]
    public async Task Large_sessions_keep_every_descriptor_and_only_read_a_bounded_set(int count)
    {
        using var fixture = new ShellFixture();
        var (paths, states) = await SeedSessionAsync(fixture, count, count / 2);
        fixture.Shell.Dispose();
        using var restored = new ShellViewModel(fixture.Shell.Paths, new ScriptedDialogs(), new RecordingLauncher());
        var reads = 0;
        restored.FileService.AfterReadForLoadAsync = _ =>
        {
            Interlocked.Increment(ref reads);
            return Task.CompletedTask;
        };

        await restored.RestoreSessionAsync();

        Assert.Equal(paths, restored.Tabs.Select(tab => tab.FilePath));
        Assert.Equal(paths[count / 2], restored.ActiveTab!.FilePath);
        Assert.Equal(ShellViewModel.EagerRestoredTabLimit, reads);
        Assert.Equal(count - ShellViewModel.EagerRestoredTabLimit, restored.Tabs.Count(tab => tab.IsContentPending));
        Assert.All(restored.Tabs.Where(tab => tab.IsContentPending), tab =>
        {
            Assert.True(tab.IsReadOnly);
            Assert.False(tab.IsDirty);
            Assert.Throws<InvalidOperationException>(() => tab.Session.GetSnapshot());
        });
        Assert.True(restored.SaveSession());
        var saved = new SessionStore(restored.Paths.StateDirectory).Load();
        Assert.Equal(states, saved.Tabs);
        Assert.Equal(count / 2, saved.ActiveTabIndex);
    }

    [Fact]
    public async Task Restored_admission_releases_only_unedited_notes_and_retains_dirty_large_buffers()
    {
        using var fixture = new ShellFixture();
        var large = new string('x', 5 * 1024 * 1024);
        var paths = new[]
        {
            await fixture.WriteAsync("large-0.md", large),
            await fixture.WriteAsync("large-1.md", large),
            await fixture.WriteAsync("large-2.md", large),
            await fixture.WriteAsync("small.md", "# Small"),
        };
        Assert.True(new SessionStore(fixture.Shell.Paths.StateDirectory).Save(new SessionSnapshot(null,
            paths.Select(path => new TabState(path, 3, 10)).ToArray(), paths[0], null,
            new Dictionary<string, FileViewState>()) { ActiveTabIndex = 0 }));
        fixture.Shell.Dispose();
        using var restored = new ShellViewModel(fixture.Shell.Paths, new ScriptedDialogs(), new RecordingLauncher());
        await restored.RestoreSessionAsync();

        var first = restored.Tabs[0];
        var second = restored.Tabs[1];
        var third = restored.Tabs[2];
        Assert.False(first.IsContentPending);
        Assert.True(second.IsContentPending);
        Assert.True(third.IsContentPending);
        Assert.False(restored.Tabs[3].IsContentPending);
        first.ApplyEdits([TextEdit.Insert(0, "unsaved ")]);
        restored.SelectTab(second, TabActivationReason.User);
        Assert.True(await restored.LoadRestoredTabAsync(second));
        restored.SelectTab(third, TabActivationReason.User);
        Assert.True(await restored.LoadRestoredTabAsync(third));

        Assert.True(first.IsDirty);
        Assert.StartsWith("unsaved ", first.CurrentText);
        Assert.True(second.IsContentPending);
        Assert.False(third.IsContentPending);
        Assert.Equal(3, restored.Tabs.Count(tab => !tab.IsContentPending));
        Assert.Equal(large, await File.ReadAllTextAsync(paths[0]));
        Assert.Equal(new FileViewState(3, 10), restored.GetViewState(second));
    }

    [Fact]
    public async Task Full_residency_protects_unsaved_notes_and_refuses_to_save_a_placeholder()
    {
        using var fixture = new ShellFixture();
        var (paths, _) = await SeedSessionAsync(fixture, ShellViewModel.ResidentRestoredTabLimit + 1, 0);
        fixture.Shell.Dispose();
        var dialogs = new ScriptedDialogs { SaveChoice = SaveChoice.Discard, SavePath = Path.Combine(fixture.Docs, "copy.md") };
        using var restored = new ShellViewModel(fixture.Shell.Paths, dialogs, new RecordingLauncher());
        await restored.RestoreSessionAsync();
        var dirty = restored.Tabs.Take(ShellViewModel.ResidentRestoredTabLimit).ToArray();
        foreach (var tab in dirty)
        {
            restored.SelectTab(tab, TabActivationReason.Programmatic);
            Assert.True(await restored.LoadRestoredTabAsync(tab));
            tab.ApplyEdits([TextEdit.Insert(0, "unsaved ")]);
        }

        var pending = restored.Tabs[^1];
        restored.SelectTab(pending, TabActivationReason.User);
        Assert.False(await restored.LoadRestoredTabAsync(pending));
        Assert.True(pending.IsContentPending);
        Assert.Contains("memory limit", pending.ContentLoadError);
        Assert.False(DocumentCommandPolicy.CanExecute(CommandIds.SaveAs, new(pending.Session)));
        Assert.Throws<InvalidOperationException>(() => pending.Session.GetSnapshot());
        Assert.Throws<InvalidOperationException>(() => pending.ApplyEdits([TextEdit.Insert(0, "unsafe")]));
        Assert.IsType<SaveFailed>(await pending.SaveAsAsync(dialogs.SavePath!, overwriteExisting: true));
        Assert.IsType<SaveFailed>(await pending.SaveCopyAsync(dialogs.SavePath!, overwriteExisting: true));
        Assert.False(await restored.SaveTabAsAsync(pending));
        Assert.False(File.Exists(dialogs.SavePath));
        Assert.All(dirty, tab => { Assert.True(tab.IsDirty); Assert.StartsWith("unsaved ", tab.CurrentText); });

        Assert.True(await restored.CloseTabAsync(dirty[0]));
        Assert.Contains(restored.DiscardedDrafts.Scan().Entries, entry => entry.Record.Text.StartsWith("unsaved ", StringComparison.Ordinal));
        Assert.True(await restored.LoadRestoredTabAsync(pending));
        Assert.Equal("# Restored note\n", pending.CurrentText);
        Assert.Equal("# Restored note\n", await File.ReadAllTextAsync(paths[0]));
    }

    [Fact]
    public async Task A_saved_online_only_tab_does_not_read_until_the_user_explicitly_requests_loading()
    {
        using var fixture = new ShellFixture();
        var (paths, _) = await SeedSessionAsync(fixture, 1, 0);
        fixture.Shell.Dispose();
        using var restored = new ShellViewModel(fixture.Shell.Paths, new ScriptedDialogs(), new RecordingLauncher());
        restored.RestoredOnlineOnlyOverride = path => WorkspacePaths.PathsEqual(path, paths[0]);
        var reads = 0;
        restored.FileService.AfterReadForLoadAsync = _ =>
        {
            Interlocked.Increment(ref reads);
            return Task.CompletedTask;
        };

        await restored.RestoreSessionAsync();
        var tab = Assert.Single(restored.Tabs);
        Assert.False(await restored.LoadRestoredTabAsync(tab));
        Assert.True(tab.IsContentPending);
        Assert.Contains("online-only", tab.ContentLoadError);
        Assert.Equal(0, reads);
        Assert.True(await restored.LoadRestoredTabAsync(tab, allowOnlineOnly: true));
        Assert.Equal(1, reads);
        Assert.Equal("# Restored note\n", tab.CurrentText);
    }

    [Fact]
    public async Task A_file_that_becomes_online_only_after_the_initial_probe_is_not_opened_automatically()
    {
        using var fixture = new ShellFixture();
        var (paths, _) = await SeedSessionAsync(fixture, 1, 0);
        fixture.Shell.Dispose();
        using var restored = new ShellViewModel(fixture.Shell.Paths, new ScriptedDialogs(), new RecordingLauncher());
        var probes = 0;
        restored.RestoredOnlineOnlyOverride = path => WorkspacePaths.PathsEqual(path, paths[0])
            && Interlocked.Increment(ref probes) > 1;
        var reads = 0;
        restored.FileService.AfterReadForLoadAsync = _ =>
        {
            Interlocked.Increment(ref reads);
            return Task.CompletedTask;
        };

        await restored.RestoreSessionAsync();
        var tab = Assert.Single(restored.Tabs);
        Assert.False(await restored.LoadRestoredTabAsync(tab));
        Assert.True(tab.IsContentPending);
        Assert.Contains("online-only", tab.ContentLoadError);
        Assert.Equal(0, reads);
        Assert.Equal("# Restored note\n", await File.ReadAllTextAsync(paths[0]));
    }

    [Fact]
    public async Task An_eagerly_restored_file_changed_during_read_is_never_published_as_the_current_disk_content()
    {
        using var fixture = new ShellFixture();
        var (paths, _) = await SeedSessionAsync(fixture, 1, 0);
        fixture.Shell.Dispose();
        using var restored = new ShellViewModel(fixture.Shell.Paths, new ScriptedDialogs(), new RecordingLauncher());
        var changed = 0;
        restored.FileService.AfterReadForLoadAsync = async path =>
        {
            if (WorkspacePaths.PathsEqual(path, paths[0]) && Interlocked.Exchange(ref changed, 1) == 0)
                await File.WriteAllTextAsync(paths[0], "# Current disk version\n");
        };

        await restored.RestoreSessionAsync();
        var tab = Assert.Single(restored.Tabs);
        if (tab.IsContentPending) Assert.True(await restored.LoadRestoredTabAsync(tab));
        Assert.Equal("# Current disk version\n", tab.CurrentText);
        Assert.Equal("# Current disk version\n", await File.ReadAllTextAsync(paths[0]));
    }

    [Fact]
    public async Task Closing_a_pending_tab_during_a_disk_read_never_attaches_its_late_content()
    {
        using var fixture = new ShellFixture();
        var (paths, _) = await SeedSessionAsync(fixture, 12, 0);
        fixture.Shell.Dispose();
        using var restored = new ShellViewModel(fixture.Shell.Paths, new ScriptedDialogs(), new RecordingLauncher());
        await restored.RestoreSessionAsync();
        var tab = restored.Tabs[10];
        Assert.True(tab.IsContentPending);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        restored.FileService.AfterReadForLoadAsync = async path =>
        {
            if (!WorkspacePaths.PathsEqual(path, paths[10])) return;
            entered.TrySetResult();
            await release.Task;
        };
        var load = restored.LoadRestoredTabAsync(tab);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(await restored.CloseTabAsync(tab));
            Assert.DoesNotContain(tab, restored.Tabs);
        }
        finally
        {
            release.TrySetResult();
            Assert.False(await load.WaitAsync(TimeSpan.FromSeconds(10)));
        }
        Assert.Equal("# Restored note\n", await File.ReadAllTextAsync(paths[10]));
    }

    [Fact]
    public async Task A_file_changed_during_lazy_loading_is_not_published_as_the_current_disk_version()
    {
        using var fixture = new ShellFixture();
        var (paths, _) = await SeedSessionAsync(fixture, 12, 0);
        fixture.Shell.Dispose();
        using var restored = new ShellViewModel(fixture.Shell.Paths, new ScriptedDialogs(), new RecordingLauncher());
        await restored.RestoreSessionAsync();
        var tab = restored.Tabs[10];
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        restored.FileService.AfterReadForLoadAsync = async path =>
        {
            if (!WorkspacePaths.PathsEqual(path, paths[10])) return;
            entered.TrySetResult();
            await release.Task;
        };
        var load = restored.LoadRestoredTabAsync(tab);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await File.WriteAllTextAsync(paths[10], "# New external version\n");
        }
        finally { release.TrySetResult(); }
        Assert.False(await load.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(tab.IsContentPending);
        Assert.Contains("changed", tab.ContentLoadError);
        restored.FileService.AfterReadForLoadAsync = null;
        Assert.True(await restored.LoadRestoredTabAsync(tab));
        Assert.Equal("# New external version\n", tab.CurrentText);
        Assert.Equal("# New external version\n", await File.ReadAllTextAsync(paths[10]));
    }

    [Fact]
    public async Task Activating_a_pending_tab_reads_current_disk_content_and_reports_changes()
    {
        using var fixture = new ShellFixture();
        var (paths, states) = await SeedSessionAsync(fixture, 12, 0);
        fixture.Shell.Dispose();
        using var restored = new ShellViewModel(fixture.Shell.Paths, new ScriptedDialogs(), new RecordingLauncher());
        await restored.RestoreSessionAsync();
        var tab = restored.Tabs[10];
        Assert.True(tab.IsContentPending);
        await File.WriteAllTextAsync(paths[10], "# Changed outside Tern\n");

        restored.SelectTab(tab, TabActivationReason.User);
        Assert.True(await restored.LoadRestoredTabAsync(tab));

        Assert.Equal("# Changed outside Tern\n", tab.CurrentText);
        Assert.NotEqual(states[10].DiskSha256, tab.Session.Baseline!.Sha256);
        Assert.True(restored.Banner?.Text.Contains("changed on disk", StringComparison.OrdinalIgnoreCase) == true
            || restored.Activities.Items.Any(item => item.Phase.Contains("changed on disk", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(new FileViewState(states[10].CaretOffset, states[10].ScrollOffset), restored.GetViewState(tab));
    }

    private static async Task<(string[] Paths, TabState[] States)> SeedSessionAsync(ShellFixture fixture, int count, int active)
    {
        const string text = "# Restored note\n";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        var paths = new string[count];
        var states = new TabState[count];
        for (var index = 0; index < count; index++)
        {
            paths[index] = await fixture.WriteAsync($"descriptor-{index:D4}.md", text);
            states[index] = new TabState(paths[index], index % text.Length, index * 2) { DiskSha256 = hash };
        }
        Assert.True(new SessionStore(fixture.Shell.Paths.StateDirectory).Save(new SessionSnapshot(null,
            states, paths[active], null, new Dictionary<string, FileViewState>()) { ActiveTabIndex = active }));
        return (paths, states);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    [InlineData(63)]
    public async Task Large_restore_repositions_the_initial_active_tab_once_and_keeps_early_edits(int activeIndex)
    {
        using var fixture = new ShellFixture();
        var paths = new List<string>();
        for (var index = 0; index < 64; index++)
            paths.Add(await fixture.WriteAsync($"restore-{index:D2}.md", $"# Document {index}\n"));
        Assert.True(new SessionStore(fixture.Shell.Paths.StateDirectory).Save(new SessionSnapshot(null,
            paths.Select(path => new TabState(path, 0, 0)).ToArray(), paths[activeIndex], null,
            new Dictionary<string, FileViewState>())
        { ActiveTabIndex = activeIndex }));
        fixture.Shell.Dispose();
        using var restored = new ShellViewModel(fixture.Shell.Paths, new ScriptedDialogs(), new RecordingLauncher());
        var moves = 0;
        restored.Tabs.CollectionChanged += (_, e) =>
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Move) moves++;
        };
        await restored.RestoreSessionAsync(() =>
        {
            Assert.Equal(paths[activeIndex], Assert.Single(restored.Tabs).FilePath);
            restored.ActiveTab!.ApplyEdits([TextEdit.Insert(restored.ActiveTab.CurrentText.Length, "Early unsaved edit")]);
        });
        Assert.Equal(paths, restored.Tabs.Select(tab => tab.FilePath));
        Assert.Equal(paths[activeIndex], restored.ActiveTab!.FilePath);
        Assert.Equal($"# Document {activeIndex}\nEarly unsaved edit", restored.ActiveTab.CurrentText);
        Assert.Equal($"# Document {activeIndex}\n", await File.ReadAllTextAsync(paths[activeIndex]));
        Assert.InRange(moves, 0, activeIndex == 0 ? 0 : 1);
    }

    [Fact]
    public async Task Restoring_order_keeps_a_new_user_draft_created_during_the_active_document_callback()
    {
        using var fixture = new ShellFixture();
        var paths = new List<string>();
        for (var index = 0; index < 3; index++)
            paths.Add(await fixture.WriteAsync($"restore-{index}.md", $"# Document {index}\n"));
        Assert.True(new SessionStore(fixture.Shell.Paths.StateDirectory).Save(new SessionSnapshot(null,
            paths.Select(path => new TabState(path, 0, 0)).ToArray(), paths[1], null,
            new Dictionary<string, FileViewState>())
        { ActiveTabIndex = 1 }));
        fixture.Shell.Dispose();
        using var restored = new ShellViewModel(fixture.Shell.Paths, new ScriptedDialogs(), new RecordingLauncher());
        Tern.App.Documents.DocumentTab? draft = null;
        await restored.RestoreSessionAsync(() => draft = restored.NewDocument("New user draft"));
        Assert.Equal(paths, restored.Tabs.Take(3).Select(tab => tab.FilePath));
        Assert.Same(draft, restored.Tabs[3]);
        Assert.Same(draft, restored.ActiveTab);
        Assert.Equal("New user draft", draft!.CurrentText);
    }

    [Fact]
    public async Task Workspace_preparation_overlaps_a_paused_background_document_while_active_document_stays_editable()
    {
        using var fixture = new ShellFixture();
        var (background, active) = await PrepareSessionAsync(fixture);
        var recentPath = Path.Combine(fixture.Shell.Paths.StateDirectory, RecentItemsStore.FileName);
        var recentBefore = await File.ReadAllTextAsync(recentPath);
        using var restored = new ShellViewModel(fixture.Shell.Paths, new ScriptedDialogs(), new RecordingLauncher());
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var files = FilesFor(restored);
        files.AfterReadForLoadAsync = async path =>
        {
            if (!WorkspacePaths.PathsEqual(path, background)) return;
            paused.TrySetResult();
            await release.Task;
        };
        restored.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.Workspace) && restored.Workspace is not null) prepared.TrySetResult();
        };
        var ready = false;
        var pending = restored.RestoreSessionAsync(() =>
        {
            ready = true;
            Assert.Equal(active, restored.ActiveTab!.FilePath);
            Assert.Single(restored.Tabs);
            Assert.Null(restored.Workspace);
            restored.ActiveTab.ApplyEdits([TextEdit.Insert(restored.ActiveTab.CurrentText.Length, "\nEarly edit\n")]);
        });
        try
        {
            await Task.WhenAll(paused.Task, prepared.Task).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(ready);
            Assert.False(pending.IsCompleted);
            Assert.Single(restored.Tabs);
            Assert.Equal(active, restored.ActiveTab!.FilePath);
            Assert.Equal(fixture.Docs, Assert.Single(restored.OpenWorkspaces).Root);
        }
        finally
        {
            release.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
            files.AfterReadForLoadAsync = null;
        }
        Assert.Equal(new[] { background, active }, restored.Tabs.Select(t => t.FilePath));
        Assert.Equal(active, restored.ActiveTab!.FilePath);
        Assert.Equal("# Active\n\nEarly edit\n", restored.ActiveTab.CurrentText);
        Assert.True(restored.ActiveTab.IsDirty);
        Assert.Equal("# Active\n", await File.ReadAllTextAsync(active));
        Assert.Equal(fixture.Docs, restored.Workspace!.Root);
        Assert.Empty(restored.Recent.Files);
        Assert.Empty(restored.Recent.Workspaces);
        Assert.Equal(recentBefore, await File.ReadAllTextAsync(recentPath));
    }

    [Fact]
    public async Task Disposal_during_overlapping_restore_does_not_attach_the_paused_document_or_retain_workspace_handles()
    {
        using var fixture = new ShellFixture();
        var (background, active) = await PrepareSessionAsync(fixture);
        using var restored = new ShellViewModel(fixture.Shell.Paths, new ScriptedDialogs(), new RecordingLauncher());
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var files = FilesFor(restored);
        files.AfterReadForLoadAsync = async path =>
        {
            if (!WorkspacePaths.PathsEqual(path, background)) return;
            paused.TrySetResult();
            await release.Task;
        };
        restored.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ShellViewModel.Workspace) && restored.Workspace is not null) prepared.TrySetResult();
        };
        var pending = restored.RestoreSessionAsync();
        try
        {
            await Task.WhenAll(paused.Task, prepared.Task).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(active, Assert.Single(restored.Tabs).FilePath);
            restored.Dispose();
            Assert.Empty(restored.OpenWorkspaces);
        }
        finally
        {
            release.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(5));
            files.AfterReadForLoadAsync = null;
        }
        Assert.Empty(restored.OpenWorkspaces);
        Assert.Null(restored.Workspace);
        Assert.Equal(active, Assert.Single(restored.Tabs).FilePath);
        Assert.Empty(restored.Recent.Files);
        Assert.Empty(restored.Recent.Workspaces);
        var database = Path.Combine(restored.Paths.IndexDirectory, WorkspaceSession.IndexFileName(fixture.Docs));
        using var exclusive = new FileStream(database, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(exclusive.Length > 0);
    }

    private static DocumentFileService FilesFor(ShellViewModel shell)
    {
        // Reuse the existing filesystem interleaving seam; no production restoration abstraction is introduced.
        var field = typeof(ShellViewModel).GetField("_files", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsType<DocumentFileService>(field.GetValue(shell));
    }

    private static async Task<(string Background, string Active)> PrepareSessionAsync(ShellFixture fixture)
    {
        var background = await fixture.WriteAsync("background.md", "# Background\n");
        var active = await fixture.WriteAsync("active.md", "# Active\n");
        await fixture.Shell.OpenWorkspaceAsync(fixture.Docs);
        await fixture.Shell.OpenFileAsync(background);
        await fixture.Shell.OpenFileAsync(active);
        fixture.Shell.ClearRecentHistory();
        Assert.True(fixture.Shell.SaveSession());
        fixture.Shell.Dispose();
        return (background, active);
    }

    [Fact]
    public async Task Active_saved_document_is_ready_before_workspace_indexing_and_original_tab_order_returns()
    {
        using var fixture = new ShellFixture();
        var first = await fixture.WriteAsync("first.md", "# First\n");
        var active = await fixture.WriteAsync("active.md", "# Active\n");
        await fixture.Shell.OpenWorkspaceAsync(fixture.Docs);
        await fixture.Shell.OpenFileAsync(first);
        await fixture.Shell.OpenFileAsync(active);
        Assert.True(fixture.Shell.SaveSession());
        using var restored = new ShellViewModel(fixture.Shell.Paths, new ScriptedDialogs(), new RecordingLauncher());
        var ready = false;
        await restored.RestoreSessionAsync(() =>
        {
            ready = true;
            Assert.Equal(active, restored.ActiveTab!.FilePath);
            Assert.Null(restored.Workspace);
            Assert.Single(restored.Tabs);
            Assert.False(restored.IsBusy);
        });
        Assert.True(ready);
        Assert.Equal(new[] { first, active }, restored.Tabs.Select(t => t.FilePath));
        Assert.Equal(active, restored.ActiveTab!.FilePath);
        Assert.NotNull(restored.Workspace);
    }
}
