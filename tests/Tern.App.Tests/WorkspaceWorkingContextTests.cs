using System.Diagnostics;
using Tern.App.Settings;
using Tern.App.Shell;
using Tern.Domain.Text;
using Tern.Workspaces;

namespace Tern.App.Tests;

public sealed class WorkspaceWorkingContextTests
{
    private static readonly string[] ExpectedTabPaths = ["first.md", "second.md"];

    [Fact]
    public async Task Opening_named_workspace_keeps_current_unsaved_buffer_and_view_of_already_open_document()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        Directory.CreateDirectory(root);
        var path = await fixture.WriteAsync("Company/live.md", "saved");
        WorkspaceDefinition.Create(root, "Company");
        WorkspaceDefinition.SaveWorkingContext(root, "Company", new WorkspaceWorkingContext([new("live.md", 1, 10)], "live.md", "Reading"));
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        tab.ApplyEdits([TextEdit.Insert(0, "keep live ")]);
        fixture.Shell.RememberViewState(tab, 8, 90);
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(root));
        Assert.Same(tab, Assert.Single(fixture.Shell.Tabs));
        Assert.Equal("keep live saved", tab.CurrentText);
        Assert.True(tab.IsDirty);
        Assert.Equal(new FileViewState(8, 90), fixture.Shell.GetViewState(tab.FilePath!));
    }

    [Fact]
    public async Task Existing_custom_metadata_is_never_rewritten_on_close_even_when_it_is_unsupported()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        Directory.CreateDirectory(root);
        var descriptor = Path.Combine(root, WorkspaceDefinition.FileName);
        const string custom = "{\"Version\":1,\"Name\":\"Company\",\"CustomMetadata\":{\"Preserve\":true}}";
        await File.WriteAllTextAsync(descriptor, custom);
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(root));
        Assert.True(await fixture.Shell.CloseWorkspaceAsync());
        Assert.Equal(custom, await File.ReadAllTextAsync(descriptor));
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(root));
        const string unsupported = "{\"Version\":99,\"Name\":\"Do not replace\"}";
        await File.WriteAllTextAsync(descriptor, unsupported);
        Assert.True(await fixture.Shell.CloseWorkspaceAsync());
        Assert.Empty(fixture.Shell.OpenWorkspaces);
        Assert.Equal(unsupported, await File.ReadAllTextAsync(descriptor));
    }

    [Fact]
    public async Task Legacy_in_file_context_is_migrated_once_to_local_state_preserving_other_metadata()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        Directory.CreateDirectory(root);
        var path = await fixture.WriteAsync("Company/live.md", "saved");
        var descriptor = Path.Combine(root, WorkspaceDefinition.FileName);
        await File.WriteAllTextAsync(descriptor, "{\"Version\":1,\"Name\":\"Company\",\"CustomMetadata\":{\"Preserve\":true},\"WorkingContext\":{\"Tabs\":[{\"Path\":\"live.md\",\"CaretOffset\":2,\"ScrollOffset\":5}],\"ActiveTab\":\"live.md\",\"ViewMode\":\"Reading\"}}");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(root));
        Assert.True(WorkspacePaths.PathsEqual(path, Assert.Single(fixture.Shell.Tabs).FilePath!));
        Assert.Equal(ViewMode.Reading, fixture.Shell.ViewMode);
        var store = new WorkspaceContextStore(fixture.Shell.Paths.StateDirectory);
        Assert.Equal("live.md", Assert.Single(store.Load(root)!.Tabs).Path);
        var shared = await File.ReadAllTextAsync(descriptor);
        Assert.DoesNotContain("WorkingContext", shared, StringComparison.Ordinal);
        Assert.Contains("\"Preserve\":true", shared, StringComparison.Ordinal);
        Assert.Equal("Company", WorkspaceDefinition.Load(root)!.Name);
    }

    [Fact]
    public async Task Legacy_context_is_left_in_a_read_only_workspace_file_and_still_restores()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        Directory.CreateDirectory(root);
        var path = await fixture.WriteAsync("Company/live.md", "saved");
        WorkspaceDefinition.Create(root, "Company");
        WorkspaceDefinition.SaveWorkingContext(root, "Company", new WorkspaceWorkingContext([new("live.md", 1, 0)], "live.md", "Source"));
        var descriptor = Path.Combine(root, WorkspaceDefinition.FileName);
        var before = await File.ReadAllBytesAsync(descriptor);
        File.SetAttributes(descriptor, FileAttributes.ReadOnly);
        try
        {
            Assert.True(await fixture.Shell.OpenWorkspaceAsync(root));
            Assert.True(WorkspacePaths.PathsEqual(path, Assert.Single(fixture.Shell.Tabs).FilePath!));
            Assert.True(await fixture.Shell.CloseWorkspaceAsync());
            Assert.Equal(before, await File.ReadAllBytesAsync(descriptor));
            Assert.NotNull(new WorkspaceContextStore(fixture.Shell.Paths.StateDirectory).Load(root));
        }
        finally { File.SetAttributes(descriptor, FileAttributes.Normal); }
    }

    [Fact]
    public async Task Closing_and_exiting_never_write_into_the_workspace_folder()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        Assert.True(await fixture.Shell.CreateWorkspaceAsync(root));
        await fixture.Shell.OpenFileAsync(await fixture.WriteAsync("Company/a.md", "a"));
        var descriptor = Path.Combine(root, WorkspaceDefinition.FileName);
        var before = await File.ReadAllBytesAsync(descriptor);
        var files = Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories).Order().ToArray();
        Assert.True(await fixture.Shell.PrepareExitAsync(new WindowLayoutHint(0, 0, 800, 600, false, 260, true)));
        Assert.Equal(before, await File.ReadAllBytesAsync(descriptor));
        Assert.Equal(files, Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories).Order().ToArray());
        Assert.NotNull(new WorkspaceContextStore(fixture.Shell.Paths.StateDirectory).Load(root));
    }


    [Fact]
    public async Task Explicit_named_workspace_reopens_its_saved_documents_active_view_and_recorded_positions()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        Assert.True(await fixture.Shell.CreateWorkspaceAsync(root));
        var first = await fixture.WriteAsync("Company/first.md", "first");
        var second = await fixture.WriteAsync("Company/second.md", "second");
        var firstTab = (await fixture.Shell.OpenFileAsync(first))!;
        var secondTab = (await fixture.Shell.OpenFileAsync(second))!;
        fixture.Shell.RememberViewState(firstTab, 2, 20);
        fixture.Shell.RememberViewState(secondTab, 3, 40);
        fixture.Shell.ActiveTab = firstTab;
        fixture.Shell.ViewMode = ViewMode.Reading;
        Assert.True(await fixture.Shell.CloseWorkspaceAsync());
        Assert.Empty(fixture.Shell.Tabs);
        var context = Assert.IsType<WorkspaceWorkingContext>(new WorkspaceContextStore(fixture.Shell.Paths.StateDirectory).Load(root));
        Assert.Equal(ExpectedTabPaths, context.Tabs.Select(tab => tab.Path));
        Assert.Equal("first.md", context.ActiveTab);
        Assert.Equal("Reading", context.ViewMode);
        fixture.Shell.ViewMode = ViewMode.Source;
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(root));
        Assert.Equal(2, fixture.Shell.Tabs.Count);
        Assert.True(WorkspacePaths.PathsEqual(first, fixture.Shell.ActiveTab!.FilePath!));
        Assert.Equal(ViewMode.Reading, fixture.Shell.ViewMode);
        Assert.Equal(new FileViewState(2, 20), fixture.Shell.GetViewState(fixture.Shell.Tabs[0].FilePath!));
        Assert.Equal(new FileViewState(3, 40), fixture.Shell.GetViewState(fixture.Shell.Tabs[1].FilePath!));
    }

    [Fact]
    public async Task Named_workspace_context_keeps_order_and_lazily_restores_without_downloading_an_online_only_active_tab()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        Directory.CreateDirectory(root);
        WorkspaceDefinition.Create(root, "Company");
        var paths = new List<string>();
        for (var index = 0; index < 20; index++)
            paths.Add(await fixture.WriteAsync(Path.Combine("Company", $"note-{index:D2}.md"), $"# Note {index}\n"));
        var active = paths[12];
        var saved = paths.Select((path, index) => new TabState(Path.GetFileName(path), index, index * 2)).ToArray();
        new WorkspaceContextStore(fixture.Shell.Paths.StateDirectory).Save(root,
            new WorkspaceWorkingContext(saved, Path.GetFileName(active), "Reading"));
        fixture.Shell.RestoredOnlineOnlyOverride = path => WorkspacePaths.PathsEqual(path, active);
        var reads = new List<string>();
        fixture.Shell.FileService.AfterReadForLoadAsync = path =>
        {
            reads.Add(path);
            return Task.CompletedTask;
        };

        Assert.True(await fixture.Shell.OpenWorkspaceAsync(root));

        Assert.Equal(paths, fixture.Shell.Tabs.Select(tab => tab.FilePath));
        Assert.Equal(active, fixture.Shell.ActiveTab!.FilePath);
        Assert.True(fixture.Shell.ActiveTab.IsContentPending);
        Assert.Contains("online-only", fixture.Shell.ActiveTab.ContentLoadError);
        Assert.DoesNotContain(reads, path => WorkspacePaths.PathsEqual(path, active));
        Assert.Equal(ShellViewModel.EagerRestoredTabLimit, reads.Count);
        Assert.Equal(paths.Count - ShellViewModel.EagerRestoredTabLimit, fixture.Shell.Tabs.Count(tab => tab.IsContentPending));
        Assert.Equal(new FileViewState(12, 24), fixture.Shell.GetViewState(fixture.Shell.ActiveTab));
        Assert.Equal(ViewMode.Reading, fixture.Shell.ViewMode);
        Assert.True(await fixture.Shell.LoadRestoredTabAsync(fixture.Shell.ActiveTab, allowOnlineOnly: true));
        Assert.Equal("# Note 12\n", fixture.Shell.ActiveTab.CurrentText);
    }

    [Fact]
    public async Task Named_workspace_context_and_session_are_not_overwritten_while_context_restore_is_in_progress()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        Directory.CreateDirectory(root);
        WorkspaceDefinition.Create(root, "Company");
        var first = await fixture.WriteAsync(Path.Combine("Company", "first.md"), "# First");
        var second = await fixture.WriteAsync(Path.Combine("Company", "second.md"), "# Second");
        var previous = await fixture.WriteAsync("previous.md", "# Previous");
        var contexts = new WorkspaceContextStore(fixture.Shell.Paths.StateDirectory);
        contexts.Save(root, new WorkspaceWorkingContext([new("first.md", 1, 10), new("second.md", 2, 20)], "first.md", "Source"));
        var beforeContext = await File.ReadAllBytesAsync(contexts.PathFor(root));
        var sessions = new SessionStore(fixture.Shell.Paths.StateDirectory);
        Assert.True(sessions.Save(new SessionSnapshot(null, [new(previous, 0, 0)], previous, null, new Dictionary<string, FileViewState>())));
        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Shell.FileService.AfterReadForLoadAsync = async path =>
        {
            if (!WorkspacePaths.PathsEqual(path, second)) return;
            paused.TrySetResult();
            await release.Task;
        };
        var opening = fixture.Shell.OpenWorkspaceAsync(root);
        try
        {
            await paused.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(800);
            Assert.False(fixture.Shell.SaveSession());
            Assert.False(await fixture.Shell.PrepareExitAsync(new WindowLayoutHint(0, 0, 800, 600, false, 260, true)));
            Assert.Equal(beforeContext, await File.ReadAllBytesAsync(contexts.PathFor(root)));
            Assert.Equal(previous, Assert.Single(sessions.Load().Tabs).Path);
        }
        finally { release.TrySetResult(); }
        Assert.True(await opening.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(new[] { first, second }, fixture.Shell.Tabs.Select(tab => tab.FilePath));
        Assert.True(fixture.Shell.SaveSession());
        Assert.Equal(new[] { first, second }, sessions.Load().Tabs.Select(tab => tab.Path));
    }

    [Fact]
    public async Task A_pending_workspace_tab_rechecks_a_retargeted_directory_link_before_reading()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        var inside = Path.Combine(root, "inside");
        var outside = Path.Combine(fixture.Docs, "outside");
        var link = Path.Combine(root, "linked");
        Directory.CreateDirectory(inside);
        Directory.CreateDirectory(outside);
        WorkspaceDefinition.Create(root, "Company");
        await File.WriteAllTextAsync(Path.Combine(inside, "note.md"), "# Inside");
        var outsideNote = Path.Combine(outside, "note.md");
        await File.WriteAllTextAsync(outsideNote, "# Outside private content");
        var states = new List<TabState>();
        for (var index = 0; index < ShellViewModel.EagerRestoredTabLimit; index++)
        {
            var name = $"first-{index}.md";
            await File.WriteAllTextAsync(Path.Combine(root, name), "# First");
            states.Add(new TabState(name, 0, 0));
        }
        CreateDirectoryLink(link, inside);
        try
        {
            states.Add(new TabState(Path.Combine("linked", "note.md"), 0, 0));
            new WorkspaceContextStore(fixture.Shell.Paths.StateDirectory).Save(root,
                new WorkspaceWorkingContext(states, states[0].Path, "Source"));
            Assert.True(await fixture.Shell.OpenWorkspaceAsync(root));
            var pending = fixture.Shell.Tabs[^1];
            Assert.True(pending.IsContentPending);
            Directory.Delete(link);
            CreateDirectoryLink(link, outside);

            Assert.False(await fixture.Shell.LoadRestoredTabAsync(pending));
            Assert.True(pending.IsContentPending);
            Assert.Contains("outside the workspace", pending.ContentLoadError);
            Assert.Equal("# Outside private content", await File.ReadAllTextAsync(outsideNote));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);
        }
    }

    [Fact]
    public async Task Open_folder_refuses_named_workspace_without_restoring_or_rewriting_its_context()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        Assert.True(await fixture.Shell.CreateWorkspaceAsync(root));
        var path = await fixture.WriteAsync("Company/saved.md", "saved");
        await fixture.Shell.OpenFileAsync(path);
        fixture.Shell.ViewMode = ViewMode.Reading;
        Assert.True(await fixture.Shell.CloseWorkspaceAsync());
        var descriptor = Path.Combine(root, WorkspaceDefinition.FileName);
        var original = await File.ReadAllBytesAsync(descriptor);
        fixture.Shell.ViewMode = ViewMode.Source;
        Assert.False(await fixture.Shell.OpenFolderAsync(root));
        Assert.Empty(fixture.Shell.OpenWorkspaces);
        Assert.Empty(fixture.Shell.Tabs);
        Assert.False(fixture.Shell.HasWorkspace);
        Assert.Equal(ViewMode.Source, fixture.Shell.ViewMode);
        Assert.True(await fixture.Shell.CloseWorkspaceAsync());
        Assert.Equal(original, await File.ReadAllBytesAsync(descriptor));
    }

    [Fact]
    public async Task Cancel_does_not_save_context_or_close_dirty_documents()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        Assert.True(await fixture.Shell.CreateWorkspaceAsync(root));
        var path = await fixture.WriteAsync("Company/unsaved.md", "saved");
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        tab.ApplyEdits([TextEdit.Insert(0, "keep ")]);
        var descriptor = Path.Combine(root, WorkspaceDefinition.FileName);
        var original = await File.ReadAllBytesAsync(descriptor);
        fixture.Dialogs.SaveChoice = SaveChoice.Cancel;
        Assert.False(await fixture.Shell.CloseWorkspaceAsync());
        Assert.Contains(tab, fixture.Shell.Tabs);
        Assert.True(tab.IsDirty);
        Assert.Equal(original, await File.ReadAllBytesAsync(descriptor));
    }

    [Fact]
    public async Task Context_store_failure_offers_retry_close_anyway_or_cancel_and_keeps_tabs_on_cancel()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        Assert.True(await fixture.Shell.CreateWorkspaceAsync(root));
        var path = await fixture.WriteAsync("Company/keep.md", "saved");
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        var descriptor = Path.Combine(root, WorkspaceDefinition.FileName);
        var original = await File.ReadAllBytesAsync(descriptor);
        var blocker = Path.Combine(fixture.Shell.Paths.StateDirectory, WorkspaceContextStore.DirectoryName);
        Directory.CreateDirectory(fixture.Shell.Paths.StateDirectory);
        await File.WriteAllTextAsync(blocker, "not a directory"); // Deterministic unwritable context location on every platform.
        fixture.Dialogs.MetadataResponses.Enqueue(MetadataFailureChoice.Cancel);
        Assert.False(await fixture.Shell.CloseWorkspaceAsync());
        Assert.Single(fixture.Shell.OpenWorkspaces);
        Assert.Contains(tab, fixture.Shell.Tabs);
        Assert.Equal("saved", tab.CurrentText);
        Assert.Equal(original, await File.ReadAllBytesAsync(descriptor));
        Assert.Contains("No documents were closed", fixture.Shell.StatusMessage, StringComparison.Ordinal);
        Assert.Single(fixture.Dialogs.MetadataPrompts);

        fixture.Dialogs.MetadataResponses.Enqueue(MetadataFailureChoice.Continue);
        Assert.True(await fixture.Shell.CloseWorkspaceAsync());
        Assert.Empty(fixture.Shell.OpenWorkspaces);
        Assert.DoesNotContain(tab, fixture.Shell.Tabs);
        Assert.Equal(original, await File.ReadAllBytesAsync(descriptor));
    }

    [Fact]
    public async Task Closing_all_saves_separate_contexts_and_excludes_documents_owned_by_nested_workspace()
    {
        using var fixture = new ShellFixture();
        var company = Path.Combine(fixture.Docs, "Company");
        var hr = Path.Combine(company, "HR");
        Assert.True(await fixture.Shell.CreateWorkspaceAsync(company));
        var first = await fixture.WriteAsync("Company/company.md", "company");
        var companyTab = (await fixture.Shell.OpenFileAsync(first))!;
        fixture.Shell.ViewMode = ViewMode.Source;
        Assert.True(await fixture.Shell.CreateWorkspaceAsync(hr));
        var nested = await fixture.WriteAsync("Company/HR/people.md", "people");
        await fixture.Shell.OpenFileAsync(nested);
        fixture.Shell.ViewMode = ViewMode.Reading;
        fixture.Shell.ActiveTab = companyTab;
        Assert.Equal(ViewMode.Source, fixture.Shell.ViewMode);
        Assert.True(await fixture.Shell.CloseAllWorkspacesAsync());
        var store = new WorkspaceContextStore(fixture.Shell.Paths.StateDirectory);
        var parentState = store.Load(company)!;
        var childState = store.Load(hr)!;
        Assert.Equal("company.md", Assert.Single(parentState.Tabs).Path);
        Assert.Equal("people.md", Assert.Single(childState.Tabs).Path);
        Assert.Equal("Source", parentState.ViewMode);
        Assert.Equal("Reading", childState.ViewMode);
    }

    [Fact]
    public async Task Global_session_restore_does_not_add_workspace_context_tabs_a_second_time()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        Assert.True(await fixture.Shell.CreateWorkspaceAsync(root));
        var first = await fixture.WriteAsync("Company/first.md", "one");
        var second = await fixture.WriteAsync("Company/second.md", "two");
        await fixture.Shell.OpenFileAsync(first);
        await fixture.Shell.OpenFileAsync(second);
        Assert.True(await fixture.Shell.CloseWorkspaceAsync());
        // A restart must stop the previous shell's delayed session writer first.
        fixture.Shell.Dispose();
        var store = new SessionStore(fixture.Shell.Paths.StateDirectory);
        Assert.True(store.Save(new SessionSnapshot(root, [new TabState(first, 0, 0)], first, null, new Dictionary<string, FileViewState>())
        { OpenWorkspaceRoots = [root] }));
        using var restarted = new ShellViewModel(fixture.Shell.Paths, fixture.Dialogs, new RecordingLauncher());
        await restarted.RestoreSessionAsync();
        Assert.True(WorkspacePaths.PathsEqual(first, Assert.Single(restarted.Tabs).FilePath!));
    }

    [Fact]
    public async Task Invalid_or_outside_saved_paths_are_ignored_while_valid_and_missing_tabs_are_retained()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        Directory.CreateDirectory(root);
        var valid = await fixture.WriteAsync(Path.Combine("Company", "valid.md"), "valid");
        var outside = await fixture.WriteAsync("outside.md", "outside");
        WorkspaceDefinition.Create(root, "Company");
        WorkspaceDefinition.SaveWorkingContext(root, "Company", new WorkspaceWorkingContext(
            [new("valid.md", 2, 30), new("../outside.md", 0, 0), new(outside, 0, 0), new("missing.md", 0, 0)], "../outside.md", "Reading"));
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(root));
        Assert.Equal(new[] { valid, Path.Combine(root, "missing.md") }, fixture.Shell.Tabs.Select(tab => tab.FilePath));
        Assert.True(fixture.Shell.Tabs[1].IsContentPending);
        Assert.NotNull(fixture.Shell.Tabs[1].ContentLoadError);
        Assert.Contains(fixture.Shell.Workspace!.Notices, notice => notice.Contains("unavailable", StringComparison.Ordinal));
        Assert.Equal("outside", await File.ReadAllTextAsync(outside));
    }

    [Fact]
    public async Task Missing_workspace_tabs_keep_active_order_and_view_through_close_and_retry_when_files_return()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        Directory.CreateDirectory(root);
        WorkspaceDefinition.Create(root, "Company");
        var available = await fixture.WriteAsync(Path.Combine("Company", "available.md"), "# Available");
        var first = Path.Combine(root, "missing-active.md");
        var last = Path.Combine(root, "missing-folder", "later.md");
        var states = new[] { new TabState("available.md", 2, 20), new TabState("missing-active.md", 3, 10), new TabState(Path.Combine("missing-folder", "later.md"), 4, 30) };
        var contexts = new WorkspaceContextStore(fixture.Shell.Paths.StateDirectory);
        contexts.Save(root, new WorkspaceWorkingContext(states, states[1].Path, "Reading"));

        Assert.True(await fixture.Shell.OpenWorkspaceAsync(root));
        Assert.Equal(new[] { available, first, last }, fixture.Shell.Tabs.Select(tab => tab.FilePath));
        Assert.Same(fixture.Shell.Tabs[1], fixture.Shell.ActiveTab);
        Assert.True(fixture.Shell.Tabs[1].IsContentPending);
        Assert.True(fixture.Shell.Tabs[1].IsReadOnly);
        Assert.NotNull(fixture.Shell.Tabs[1].ContentLoadError);
        Assert.True(fixture.Shell.Tabs[2].IsContentPending);
        Assert.Equal(new FileViewState(3, 10), fixture.Shell.GetViewState(fixture.Shell.Tabs[1]));
        Assert.Equal(ViewMode.Reading, fixture.Shell.ViewMode);

        Assert.True(await fixture.Shell.CloseWorkspaceAsync());
        var saved = Assert.IsType<WorkspaceWorkingContext>(contexts.Load(root));
        Assert.Equal(states.Select(state => state.Path), saved.Tabs.Select(state => state.Path));
        Assert.Equal(states[1].Path, saved.ActiveTab);
        Assert.Equal(states.Select(state => (state.CaretOffset, state.ScrollOffset)),
            saved.Tabs.Select(state => (state.CaretOffset, state.ScrollOffset)));

        await File.WriteAllTextAsync(first, "# Returned active");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(root));
        Assert.Equal(new[] { available, first, last }, fixture.Shell.Tabs.Select(tab => tab.FilePath));
        Assert.Same(fixture.Shell.Tabs[1], fixture.Shell.ActiveTab);
        Assert.False(fixture.Shell.Tabs[1].IsContentPending);
        Assert.Equal("# Returned active", fixture.Shell.Tabs[1].CurrentText);
        Assert.True(fixture.Shell.Tabs[2].IsContentPending);

        Directory.CreateDirectory(Path.GetDirectoryName(last)!);
        await File.WriteAllTextAsync(last, "# Returned later");
        Assert.True(await fixture.Shell.LoadRestoredTabAsync(fixture.Shell.Tabs[2]));
        Assert.Equal("# Returned later", fixture.Shell.Tabs[2].CurrentText);
        Assert.Equal(new FileViewState(4, 30), fixture.Shell.GetViewState(fixture.Shell.Tabs[2]));
    }

    [Fact]
    public async Task Workspace_context_keeps_an_outside_link_pending_without_reading_it_and_retries_after_repair()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        var inside = Path.Combine(root, "inside");
        var outside = Path.Combine(fixture.Docs, "outside");
        var link = Path.Combine(root, "linked");
        Directory.CreateDirectory(inside);
        Directory.CreateDirectory(outside);
        WorkspaceDefinition.Create(root, "Company");
        await File.WriteAllTextAsync(Path.Combine(inside, "note.md"), "# Inside");
        var outsideNote = Path.Combine(outside, "note.md");
        await File.WriteAllTextAsync(outsideNote, "# Outside private content");
        var relative = Path.Combine("linked", "note.md");
        new WorkspaceContextStore(fixture.Shell.Paths.StateDirectory).Save(root,
            new WorkspaceWorkingContext([new(relative, 2, 10)], relative, "Source"));
        var reads = new List<string>();
        fixture.Shell.FileService.AfterReadForLoadAsync = path =>
        {
            reads.Add(path);
            return Task.CompletedTask;
        };
        CreateDirectoryLink(link, outside);
        try
        {
            Assert.True(await fixture.Shell.OpenWorkspaceAsync(root));
            var pending = Assert.Single(fixture.Shell.Tabs);
            Assert.Same(pending, fixture.Shell.ActiveTab);
            Assert.True(pending.IsContentPending);
            Assert.Contains("outside the workspace", pending.ContentLoadError);
            Assert.Empty(reads);
            Assert.Equal("# Outside private content", await File.ReadAllTextAsync(outsideNote));

            Directory.Delete(link);
            CreateDirectoryLink(link, inside);
            Assert.True(await fixture.Shell.LoadRestoredTabAsync(pending));
            Assert.Equal("# Inside", pending.CurrentText);
            Assert.Equal(new FileViewState(2, 10), fixture.Shell.GetViewState(pending));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);
        }
    }

    [Fact]
    public async Task Workspace_context_rechecks_an_inflight_global_pending_tab_under_its_workspace_root()
    {
        using var fixture = new ShellFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        Directory.CreateDirectory(root);
        WorkspaceDefinition.Create(root, "Company");
        var path = await fixture.WriteAsync(Path.Combine("Company", "note.md"), "# Current");
        new WorkspaceContextStore(fixture.Shell.Paths.StateDirectory).Save(root,
            new WorkspaceWorkingContext([new("note.md", 2, 10)], "note.md", "Source"));
        fixture.Shell.Dispose();
        var sessions = new SessionStore(fixture.Shell.Paths.StateDirectory);
        Assert.True(sessions.Save(new SessionSnapshot(null, [new(path, 0, 0)], path, null, new Dictionary<string, FileViewState>())));
        using var restored = new ShellViewModel(fixture.Shell.Paths, fixture.Dialogs, new RecordingLauncher());
        var onlineOnly = 1;
        restored.RestoredOnlineOnlyOverride = _ => Volatile.Read(ref onlineOnly) == 1;
        await restored.RestoreSessionAsync();
        var tab = Assert.Single(restored.Tabs);
        Assert.False(await restored.LoadRestoredTabAsync(tab));
        Volatile.Write(ref onlineOnly, 0);

        var paused = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        restored.FileService.AfterReadForLoadAsync = async _ =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                paused.TrySetResult();
                await release.Task;
            }
        };
        var previousLoad = restored.LoadRestoredTabAsync(tab);
        var opening = Task.FromResult(false);
        try
        {
            await paused.Task.WaitAsync(TimeSpan.FromSeconds(10));
            opening = restored.OpenWorkspaceAsync(root);
            var deadline = Stopwatch.StartNew();
            while (tab.RestoredWorkspaceRoot is null && deadline.Elapsed < TimeSpan.FromSeconds(10))
                await Task.Delay(10);
            Assert.Equal(root, tab.RestoredWorkspaceRoot);
        }
        finally { release.TrySetResult(); }

        Assert.False(await previousLoad.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(await opening.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Same(tab, Assert.Single(restored.Tabs));
        Assert.False(tab.IsContentPending);
        Assert.Equal("# Current", tab.CurrentText);
        Assert.Equal(2, reads);
        Assert.Equal("# Current", await File.ReadAllTextAsync(path));
    }

    internal static void CreateDirectoryLink(string link, string target)
    {
        try { Directory.CreateSymbolicLink(link, target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!OperatingSystem.IsWindows()) throw;
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            }) ?? throw new IOException("Could not start the junction creation command.", ex);
            process.WaitForExit();
            if (process.ExitCode != 0 || !Directory.Exists(link))
                throw new IOException("The environment refused both a directory symlink and junction: " + process.StandardError.ReadToEnd(), ex);
        }
    }
}
