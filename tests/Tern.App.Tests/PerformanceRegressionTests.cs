using System.Runtime.CompilerServices;
using Tern.App.Shell;
using Tern.Domain.Documents;
using Tern.Domain.Text;
using Tern.Search;
using Tern.Workspaces;

namespace Tern.App.Tests;

public sealed class PerformanceRegressionTests
{
    [Fact]
    public async Task Atomic_save_and_its_watcher_hints_preserve_the_existing_tree()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Original");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var workspace = f.Shell.Workspace!;
        var tree = workspace.Snapshot.Tree;
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.FilesChanged += (_, _) => changed.TrySetResult();
        var tab = (await f.Shell.OpenFileAsync(path))!;
        tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, " changed")]);
        Assert.True(await f.Shell.SaveTabAsync(tab));
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Same(tree, workspace.Snapshot.Tree);
        Assert.Equal("Original changed", workspace.Graph.GetDocument(path)!.Title);
    }

    [Fact]
    public async Task Saving_existing_file_reuses_tree_but_new_files_refresh_membership()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Before");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var workspace = f.Shell.Workspace!;
        var tree = workspace.Snapshot.Tree;
        await File.WriteAllTextAsync(path, "# After with more text");
        await workspace.NotifySavedAsync(path, "# After with more text");
        Assert.Same(tree, workspace.Snapshot.Tree);
        Assert.Equal(new FileInfo(path).Length, Assert.Single(workspace.Snapshot.Files).Length);
        var added = await f.WriteAsync("new.md", "# New");
        await workspace.NotifySavedAsync(added, "# New");
        Assert.Equal(2, workspace.Snapshot.Files.Count);
        Assert.Single(workspace.Search("New").Hits);
    }

    [Fact]
    public async Task Latest_unsaved_graph_wins_and_cleared_work_cannot_overwrite_a_save()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var workspace = f.Shell.Workspace!;
        for (var i = 0; i < 50; i++) workspace.SetUnsavedText(path, "# Draft " + i);
        await workspace.GraphIdle;
        Assert.Equal("Draft 49", workspace.Graph.GetDocument(path)!.Title);
        workspace.ClearUnsavedText(path);
        workspace.ClearUnsavedText(path); // Clean-tab activation must not cancel the restore.
        await workspace.GraphIdle;
        Assert.Equal("Disk", workspace.Graph.GetDocument(path)!.Title);
        workspace.SetUnsavedText(path, "# Obsolete");
        await workspace.NotifySavedAsync(path, "# Saved");
        await workspace.GraphIdle;
        Assert.Equal("Saved", workspace.Graph.GetDocument(path)!.Title);
    }

    [Fact]
    public async Task Oversized_watcher_change_is_not_read_into_graph()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Small");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), new WorkspaceScanOptions { MaxFileSizeBytes = 1024 });
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.FilesChanged += (_, _) => changed.TrySetResult();
        await File.WriteAllTextAsync(path, new string('x', 4096));
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(workspace.Graph.Contains(path));
        Assert.Empty(workspace.Snapshot.Files);
    }

    [Fact]
    public async Task Deletion_hint_preserves_an_unsaved_buffer_in_the_graph()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        workspace.SetUnsavedText(path, "# Unsaved draft");
        await workspace.GraphIdle;
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.FilesChanged += (_, _) => changed.TrySetResult();
        File.Delete(path);
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Unsaved draft", workspace.Graph.GetDocument(path)!.Title);
        Assert.Single(workspace.Search("Unsaved").Hits);
    }

    [Fact]
    public async Task Browsed_folder_discard_restores_disk_text_in_graph_and_text_provider()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk\noriginal");
        Assert.True(await f.Shell.OpenFolderAsync(f.Docs));
        var folder = Assert.Single(f.Shell.OpenWorkspaces);
        Assert.False(folder.HasContentIndex);
        var tab = (await f.Shell.OpenFileAsync(path))!;
        tab.ApplyEdits([TextEdit.Insert(0, "# Draft\n")]);
        await folder.GraphIdle;
        Assert.Equal("Draft", folder.Graph.GetDocument(path)!.Title);

        f.Dialogs.SaveChoice = SaveChoice.Discard;
        Assert.True(await f.Shell.CloseTabAsync(tab));
        await folder.GraphIdle;
        Assert.Equal("Disk", folder.Graph.GetDocument(path)!.Title);
        var preview = await folder.CreateFindReplace().PreviewAsync([path], new FindOptions("original", "replacement"));
        Assert.Equal("# Disk\noriginal", Assert.Single(preview.Files).OriginalText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Browsed_folder_disk_events_keep_dirty_overlay_until_it_is_cleared(bool delete)
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk");
        using var folder = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), indexContent: false);
        folder.SetUnsavedText(path, "# Draft");
        await folder.GraphIdle;
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        folder.FilesChanged += (_, _) => changed.TrySetResult();
        if (delete) File.Delete(path);
        else await File.WriteAllTextAsync(path, "# New disk");
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Draft", folder.Graph.GetDocument(path)!.Title);

        folder.ClearUnsavedText(path);
        folder.ClearUnsavedText(path);
        await folder.GraphIdle;
        if (delete) Assert.Null(folder.Graph.GetDocument(path));
        else Assert.Equal("New disk", folder.Graph.GetDocument(path)!.Title);
    }

    [Fact]
    public async Task Browsed_folder_closing_one_duplicate_preserves_the_other_dirty_tab()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk");
        Assert.True(await f.Shell.OpenFolderAsync(f.Docs));
        var folder = Assert.Single(f.Shell.OpenWorkspaces);
        var first = (await f.Shell.OpenFileAsync(path))!;
        f.Dialogs.DuplicateChoice = DuplicateOpenChoice.NewTab;
        var second = (await f.Shell.OpenFileAsync(path, duplicateBehavior: DuplicateOpenBehavior.Ask))!;
        first.ApplyEdits([TextEdit.Insert(0, "# First draft\n")]);
        second.ApplyEdits([TextEdit.Insert(0, "# Second draft\n")]);
        f.Dialogs.SaveChoice = SaveChoice.Discard;
        Assert.True(await f.Shell.CloseTabAsync(second));
        await folder.GraphIdle;
        Assert.Equal("First draft", folder.Graph.GetDocument(path)!.Title);
        Assert.True(first.IsDirty);
        Assert.True(await f.Shell.CloseTabAsync(first));
        await folder.GraphIdle;
        Assert.Equal("Disk", folder.Graph.GetDocument(path)!.Title);
    }

    [Fact]
    public async Task Browsed_folder_clearing_many_overlays_restores_each_disk_document()
    {
        using var f = new ShellFixture();
        var paths = new List<string>();
        for (var i = 0; i < 100; i++)
            paths.Add(await f.WriteAsync($"note-{i}.md", $"# Disk {i}"));
        using var folder = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), indexContent: false);
        var drafts = new List<WeakReference<string>>();
        foreach (var path in paths)
            drafts.Add(SetAndClearLargeOverlay(folder, path));
        await folder.GraphIdle;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.All(drafts, draft => Assert.False(draft.TryGetTarget(out _)));
        var preview = await folder.CreateFindReplace().PreviewAsync(paths, new FindOptions("Disk", "Other", MaxTotalMatches: 200));
        Assert.Equal(100, preview.Files.Count);
        for (var i = 0; i < paths.Count; i++)
            Assert.Equal($"Disk {i}", folder.Graph.GetDocument(paths[i])!.Title);
        Assert.All(preview.Files, file => Assert.StartsWith("# Disk ", file.OriginalText));
    }

    [Fact]
    public async Task Browsed_folder_save_clears_the_overlay_and_keeps_saved_graph()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk");
        Assert.True(await f.Shell.OpenFolderAsync(f.Docs));
        var folder = Assert.Single(f.Shell.OpenWorkspaces);
        var tab = (await f.Shell.OpenFileAsync(path))!;
        tab.ApplyEdits([TextEdit.Insert(0, "# Saved draft\n")]);
        Assert.True(await f.Shell.SaveTabAsync(tab));
        await folder.GraphIdle;
        Assert.Equal("Saved draft", folder.Graph.GetDocument(path)!.Title);
        var preview = await folder.CreateFindReplace().PreviewAsync([path], new FindOptions("Saved draft", "Other"));
        Assert.Equal(await File.ReadAllTextAsync(path), Assert.Single(preview.Files).OriginalText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rescan_preserves_a_dirty_document_deleted_from_disk(bool indexed)
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk");
        using var folder = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), indexContent: indexed);
        folder.SetUnsavedText(path, "# Unsaved");
        await folder.GraphIdle;
        var deleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        folder.FilesChanged += (_, change) =>
        {
            if (change.Changes.Any(c => WorkspacePaths.PathsEqual(c.Path, path)))
                deleted.TrySetResult();
        };
        File.Delete(path);
        await deleted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var rescanned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        folder.FilesChanged += (_, change) =>
        {
            if (change.RescanRequired) rescanned.TrySetResult();
        };
        folder.RequestRescan();
        await rescanned.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Unsaved", folder.Graph.GetDocument(path)!.Title);

        folder.ClearUnsavedText(path);
        await folder.GraphIdle;
        Assert.Null(folder.Graph.GetDocument(path));
    }

    [Fact]
    public async Task Rescan_does_not_restore_a_deleted_draft_excluded_by_current_rules()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk");
        using var folder = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), indexContent: false);
        folder.SetUnsavedText(path, "# Unsaved");
        await folder.GraphIdle;
        var deleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        folder.FilesChanged += (_, change) =>
        {
            if (change.Changes.Any(c => WorkspacePaths.PathsEqual(c.Path, path)))
                deleted.TrySetResult();
        };
        File.Delete(path);
        await deleted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await File.WriteAllTextAsync(Path.Combine(f.Docs, ".ternignore"), "note.md\n");

        var rescanned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        folder.FilesChanged += (_, change) =>
        {
            if (change.RescanRequired) rescanned.TrySetResult();
        };
        folder.RequestRescan();
        await rescanned.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(folder.Graph.GetDocument(path));
        var preview = await folder.CreateFindReplace().PreviewAsync([path], new FindOptions("Unsaved", "Other"));
        Assert.Equal("# Unsaved", Assert.Single(preview.Files).OriginalText);
    }

    [Fact]
    public async Task Rescan_does_not_restore_a_deleted_draft_in_a_hidden_directory()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = new ShellFixture();
        var path = await f.WriteAsync(Path.Combine("folder", "note.md"), "# Disk");
        using var folder = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"),
            new WorkspaceScanOptions { ExcludeHiddenDirectories = true }, indexContent: false);
        folder.SetUnsavedText(path, "# Unsaved");
        await folder.GraphIdle;
        var deleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        folder.FilesChanged += (_, change) =>
        {
            if (change.Changes.Any(c => WorkspacePaths.PathsEqual(c.Path, path)))
                deleted.TrySetResult();
        };
        File.Delete(path);
        await deleted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var directory = Path.GetDirectoryName(path)!;
        File.SetAttributes(directory, File.GetAttributes(directory) | FileAttributes.Hidden);
        try
        {
            var rescanned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            folder.FilesChanged += (_, change) =>
            {
                if (change.RescanRequired) rescanned.TrySetResult();
            };
            folder.RequestRescan();
            await rescanned.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(folder.Graph.GetDocument(path));
        }
        finally
        {
            File.SetAttributes(directory, File.GetAttributes(directory) & ~FileAttributes.Hidden);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cleared_overlay_text_is_collectible_without_closing_the_folder(bool indexed)
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Disk");
        using var folder = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), indexContent: indexed);
        var reference = SetAndClearLargeOverlay(folder, path);
        await folder.GraphIdle;
        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.False(reference.TryGetTarget(out _));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<string> SetAndClearLargeOverlay(WorkspaceSession folder, string path)
    {
        var draft = "# Unsaved\n" + new string('x', 100_000);
        var reference = new WeakReference<string>(draft);
        folder.SetUnsavedText(path, draft);
        folder.ClearUnsavedText(path);
        return reference;
    }
}
