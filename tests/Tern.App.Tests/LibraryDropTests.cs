using Tern.App.Shell;
using Tern.Workspaces;

namespace Tern.App.Tests;

public sealed class LibraryDropTests
{
    [Theory]
    [InlineData(false, false, false, true, LibraryDropEffect.Move)]
    [InlineData(false, false, false, false, LibraryDropEffect.Copy)]
    [InlineData(true, false, false, true, LibraryDropEffect.Copy)]
    [InlineData(false, true, false, false, LibraryDropEffect.Move)]
    [InlineData(true, true, false, true, LibraryDropEffect.None)]
    [InlineData(false, false, true, true, LibraryDropEffect.None)]
    public void Modifiers_map_to_the_explorer_effect(bool ctrl, bool shift, bool alt, bool sameDrive, LibraryDropEffect expected) =>
        Assert.Equal(expected, LibraryDrop.EffectFor(ctrl, shift, alt, sameDrive));

    [Fact]
    public void Invalid_targets_are_rejected()
    {
        var root = Path.Combine(Path.GetTempPath(), "drop-root");
        var folder = Path.Combine(root, "a");
        Assert.Equal(LibraryDropEffect.None, LibraryDrop.Evaluate(folder, folder, LibraryDropEffect.Move));
        Assert.Equal(LibraryDropEffect.None, LibraryDrop.Evaluate(folder, Path.Combine(folder, "b", "c"), LibraryDropEffect.Copy));
        Assert.Equal(LibraryDropEffect.None, LibraryDrop.Evaluate(Path.Combine(folder, "n.md"), folder, LibraryDropEffect.Move));
        Assert.Equal(LibraryDropEffect.None, LibraryDrop.Evaluate(folder, Path.Combine(root, "b"), LibraryDropEffect.None));
        Assert.Equal(LibraryDropEffect.Move, LibraryDrop.Evaluate(folder, Path.Combine(root, "ab"), LibraryDropEffect.Move));
        Assert.Equal(LibraryDropEffect.Copy, LibraryDrop.Evaluate(Path.Combine(folder, "n.md"), folder, LibraryDropEffect.Copy));
    }

    [Fact]
    public void Nested_and_repeated_requests_collapse_to_the_outermost_folder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "drop-root", "folder");
        var collapsed = WorkspaceSession.CollapseNested([
            new WorkspaceChange(WorkspaceChangeKind.Created, Path.Combine(folder, "a.md")),
            new WorkspaceChange(WorkspaceChangeKind.Created, folder, IsDirectory: true),
            new WorkspaceChange(WorkspaceChangeKind.Created, folder, IsDirectory: true),
            new WorkspaceChange(WorkspaceChangeKind.Created, Path.Combine(folder + "-other", "b.md")),
        ]);
        Assert.Equal([folder, Path.Combine(folder + "-other", "b.md")], collapsed.Select(change => change.Path).Order().ToArray());
    }

    [Fact]
    public async Task Rapid_repeated_requests_are_indexed_in_one_pass()
    {
        using var f = new ShellFixture();
        var note = await f.WriteAsync("note.md", "# Note\n");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"), indexContent: false);
        workspace.ReindexDelay = TimeSpan.FromMilliseconds(400);
        var passes = 0;
        workspace.ChangeProcessingHook = _ => { Interlocked.Increment(ref passes); return Task.CompletedTask; };

        for (var i = 0; i < 20; i++)
            workspace.QueueReindex([new WorkspaceChange(WorkspaceChangeKind.Changed, note), new WorkspaceChange(WorkspaceChangeKind.Created, note)]);
        await Task.Delay(1500);

        Assert.Equal(1, passes);
    }

    [Fact]
    public async Task A_moved_folder_leaves_no_stale_entries_and_is_found_at_its_final_location()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("old\\topic.md", "# Topic\n\nquokkaneedle\n");
        Directory.CreateDirectory(Path.Combine(f.Docs, "dest"));
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var workspace = f.Shell.Workspace!;
        Assert.Single(workspace.Search("quokkaneedle").Hits);

        Assert.True(await f.Shell.DropPathAsync(Path.Combine(f.Docs, "old"), Path.Combine(f.Docs, "dest"), LibraryDropEffect.Move));

        var final = Path.Combine(f.Docs, "dest", "old", "topic.md");
        await WaitAsync(() => workspace.Search("quokkaneedle").Hits is [{ } hit] && WorkspacePaths.PathsEqual(hit.Path, final));
        Assert.False(Directory.Exists(Path.Combine(f.Docs, "old")));
    }

    [Fact]
    public async Task Copy_keeps_the_original_and_indexes_the_copy()
    {
        using var f = new ShellFixture();
        var note = await f.WriteAsync("note.md", "# Note\n\nmarmotneedle\n");
        Directory.CreateDirectory(Path.Combine(f.Docs, "dest"));
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var workspace = f.Shell.Workspace!;

        Assert.True(await f.Shell.DropPathAsync(note, Path.Combine(f.Docs, "dest"), LibraryDropEffect.Copy));

        Assert.True(File.Exists(note));
        await WaitAsync(() => workspace.Search("marmotneedle").Hits.Count == 2);
    }

    [Fact]
    public async Task A_taken_name_fails_without_keep_both_and_keeps_both_when_asked()
    {
        using var f = new ShellFixture();
        var note = await f.WriteAsync("note.md", "# One\n");
        await f.WriteAsync("dest\\note.md", "# Two\n");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var dest = Path.Combine(f.Docs, "dest");

        Assert.False(await f.Shell.DropPathAsync(note, dest, LibraryDropEffect.Move));
        Assert.True(File.Exists(note));
        Assert.Equal("# Two\n", await File.ReadAllTextAsync(Path.Combine(dest, "note.md")));

        Assert.True(await f.Shell.DropPathAsync(note, dest, LibraryDropEffect.Move, keepBoth: true));
        Assert.False(File.Exists(note));
        Assert.True(File.Exists(Path.Combine(dest, "note (2).md")));
        Assert.Equal("# Two\n", await File.ReadAllTextAsync(Path.Combine(dest, "note.md")));
    }

    [Fact]
    public async Task A_rejected_drop_changes_neither_files_nor_index()
    {
        using var f = new ShellFixture();
        var folder = Path.Combine(f.Docs, "a");
        await f.WriteAsync("a\\n.md", "# N\n");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var workspace = f.Shell.Workspace!;
        var passes = 0;
        workspace.ReindexDelay = TimeSpan.FromMilliseconds(50);
        workspace.ChangeProcessingHook = _ => { Interlocked.Increment(ref passes); return Task.CompletedTask; };

        Assert.False(await f.Shell.DropPathAsync(folder, folder, LibraryDropEffect.Move));
        Assert.False(await f.Shell.DropPathAsync(folder, Path.Combine(folder, "inner"), LibraryDropEffect.Copy));
        Assert.False(await f.Shell.DropPathAsync(folder, f.Docs, LibraryDropEffect.None));
        await Task.Delay(400);

        Assert.True(File.Exists(Path.Combine(folder, "n.md")));
        Assert.Equal(0, passes);
    }

    [Fact]
    public async Task Dropping_a_large_folder_does_not_hold_the_calling_thread()
    {
        using var f = new ShellFixture();
        for (var i = 0; i < 300; i++) await f.WriteAsync($"big\\n{i:D3}.md", $"# Note {i}\n");
        Directory.CreateDirectory(Path.Combine(f.Docs, "dest"));
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var drop = f.Shell.DropPathAsync(Path.Combine(f.Docs, "big"), Path.Combine(f.Docs, "dest"), LibraryDropEffect.Move);
        var returned = watch.ElapsedMilliseconds;

        Assert.True(returned < 250, $"The drop held the calling thread for {returned} ms.");
        Assert.True(await drop);
        Assert.Equal(300, Directory.GetFiles(Path.Combine(f.Docs, "dest", "big")).Length);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        var timeout = DateTime.UtcNow.AddSeconds(20);
        while (!condition() && DateTime.UtcNow < timeout) await Task.Delay(50);
        Assert.True(condition(), "The index did not reach the expected state.");
    }
}
