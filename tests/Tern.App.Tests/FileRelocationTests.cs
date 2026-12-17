using System.Security.Cryptography;
using System.Text;
using Tern.App.Shell;
using Tern.Domain.Text;
using Tern.Filesystem;
using Tern.Recovery;
using Tern.Workspaces;

namespace Tern.App.Tests;

/// <summary>Move, Duplicate, folder rename and folder recycle must migrate every identity keyed by a path (SB-06).</summary>
public sealed class FileRelocationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Missing_file_cleanup_requires_acknowledgement(bool acknowledge)
    {
        using var fixture = new ShellFixture();
        var path = Path.Combine(fixture.Docs, "missing.md");
        fixture.Shell.Recent.AddFile(path);
        await fixture.Shell.HistoryStore.CaptureAsync(path, "Earlier saved text");
        fixture.Dialogs.AcknowledgeMissing = acknowledge;
        Assert.Null(await fixture.Shell.OpenFileAsync(path));
        Assert.Equal(!acknowledge, fixture.Shell.Recent.Files.Any(item => item.Path == path));
        Assert.Equal(!acknowledge, (await fixture.Shell.HistoryStore.ReadAsync(path)).Count > 0);
    }

    [Fact]
    public async Task Standalone_file_can_be_duplicated_and_moved_with_its_open_tab()
    {
        using var fixture = new ShellFixture();
        var note = await fixture.WriteAsync("standalone.md", "# Standalone");
        var tab = await fixture.Shell.OpenFileAsync(note);
        var destination = Directory.CreateDirectory(Path.Combine(fixture.Docs, "archive")).FullName;
        Assert.True(await fixture.Shell.DuplicatePathAsync(note), fixture.Shell.StatusMessage);
        Assert.Equal("# Standalone", await File.ReadAllTextAsync(Path.Combine(fixture.Docs, "standalone copy.md")));
        Assert.True(await fixture.Shell.MovePathAsync(note, destination), fixture.Shell.StatusMessage);
        Assert.Equal(Path.Combine(destination, "standalone.md"), tab!.FilePath);
        Assert.False(File.Exists(note));
    }

    [Fact]
    public async Task Moving_a_linked_note_repairs_links_and_carries_tabs_history_recent_and_view_state()
    {
        using var fixture = new ShellFixture();
        var source = await fixture.WriteAsync("index.md", "[note](note.md)\n");
        var note = await fixture.WriteAsync("note.md", "# Note\n");
        Directory.CreateDirectory(Path.Combine(fixture.Docs, "archive"));
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var tab = (await fixture.Shell.OpenFileAsync(note))!;
        fixture.Shell.RememberViewState(tab, 3, 40);
        await fixture.Shell.HistoryStore.CaptureAsync(note, "# Old\n");
        Assert.Contains(Path.Combine(fixture.Docs, "archive"), fixture.Shell.MoveDestinations(note));

        Assert.True(await fixture.Shell.MovePathAsync(note, Path.Combine(fixture.Docs, "archive")), fixture.Shell.StatusMessage);
        var movedActivity = Assert.Single(fixture.Shell.Activities.Items, item => item.Kind == "Moving Library item");
        Assert.Equal("Moved; link changes await review", movedActivity.Phase);
        Assert.Equal(ActivityState.Completed, movedActivity.State);
        Assert.Null(movedActivity.Cancel);

        var moved = Path.Combine(fixture.Docs, "archive", "note.md");
        Assert.False(File.Exists(note));
        Assert.Equal(moved, tab.FilePath);
        Assert.Contains(fixture.Shell.Recent.Files, e => e.Path == WorkspacePaths.Normalize(moved));
        Assert.Equal(40, fixture.Shell.GetViewState(moved)?.ScrollOffset);
        Assert.Equal("# Old\n", Assert.Single(await fixture.Shell.HistoryStore.ReadAsync(moved)).Text);
        Assert.Empty(await fixture.Shell.HistoryStore.ReadAsync(note));
        var plan = Assert.IsType<RepairPlan>(fixture.Shell.LastRenameRepairPlan);
        Assert.Contains(plan.Files, f => f.Path == source && f.ResultText.Contains("archive/note.md", StringComparison.Ordinal));
        Assert.True((await fixture.Shell.ApplyRenameRepairsAsync(plan)).Succeeded);
        Assert.Equal(ActivityState.Completed,
            Assert.Single(fixture.Shell.Activities.Items, item => item.Kind == "Applying reviewed link repairs").State);
    }

    [Fact]
    public async Task Link_repairs_keep_each_closed_files_earlier_version_and_can_be_undone_only_while_unchanged()
    {
        using var fixture = new ShellFixture();
        var index = await fixture.WriteAsync("index.md", "[note](note.md)\n");
        var other = await fixture.WriteAsync("other.md", "[note](note.md)\n");
        var note = await fixture.WriteAsync("note.md", "# Note\n");
        Directory.CreateDirectory(Path.Combine(fixture.Docs, "archive"));
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        Assert.True(await fixture.Shell.MovePathAsync(note, Path.Combine(fixture.Docs, "archive")));
        var plan = Assert.IsType<RepairPlan>(fixture.Shell.LastRenameRepairPlan);
        Assert.True((await fixture.Shell.ApplyRenameRepairsAsync(plan)).Succeeded);

        foreach (var path in new[] { index, other })
        {
            Assert.Contains("archive/note.md", await File.ReadAllTextAsync(path));
            Assert.Contains(await fixture.Shell.HistoryStore.ReadAsync(path), v => v.Text == "[note](note.md)\n");
        }

        Assert.Equal(2, fixture.Shell.LinkRepairUndoCount);
        await File.WriteAllTextAsync(other, "edited elsewhere\n");
        var (restored, skipped) = await fixture.Shell.UndoLinkRepairsAsync();
        Assert.Equal((1, 1), (restored, skipped));
        Assert.Equal("[note](note.md)\n", await File.ReadAllTextAsync(index));
        Assert.Equal("edited elsewhere\n", await File.ReadAllTextAsync(other));
        var partial = Assert.Single(fixture.Shell.Activities.Items, item => item.Kind == "Undoing reviewed link repairs");
        Assert.Equal(ActivityState.Completed, partial.State);
        Assert.Equal(ActivitySeverity.Warning, partial.Severity);
        Assert.Equal("1 restored; 1 skipped.", partial.Details);
    }

    [Fact]
    public async Task Moving_a_dirty_document_keeps_its_edits_and_rewrites_crash_recovery_path()
    {
        using var fixture = new ShellFixture();
        var note = await fixture.WriteAsync("note.md", "# Note\n");
        Directory.CreateDirectory(Path.Combine(fixture.Docs, "sub"));
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var tab = (await fixture.Shell.OpenFileAsync(note))!;
        tab.ApplyEdits([TextEdit.Insert(0, "edit ")]);

        Assert.True(await fixture.Shell.MovePathAsync(note, Path.Combine(fixture.Docs, "sub")));

        var moved = Path.Combine(fixture.Docs, "sub", "note.md");
        Assert.True(tab.IsDirty);
        Assert.Equal("edit # Note\n", tab.CurrentText);
        var entry = fixture.Shell.RecoveryStore.Scan().Entries.Single(e => e.Record.SessionId == tab.Session.Id);
        Assert.Equal(moved, entry.Record.OriginalPath);
    }

    [Fact]
    public async Task Renaming_a_folder_migrates_nested_files_and_repairs_links()
    {
        using var fixture = new ShellFixture();
        var index = await fixture.WriteAsync("index.md", "[a](Notes/a.md)\n");
        var a = await fixture.WriteAsync("Notes/a.md", "# A\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var tab = (await fixture.Shell.OpenFileAsync(a))!;
        await fixture.Shell.HistoryStore.CaptureAsync(a, "# Older\n");

        Assert.True(await fixture.Shell.RenameFolderAsync(Path.Combine(fixture.Docs, "Notes"), "Journal"), fixture.Shell.StatusMessage);

        var moved = Path.Combine(fixture.Docs, "Journal", "a.md");
        Assert.Equal(moved, tab.FilePath);
        Assert.Single(await fixture.Shell.HistoryStore.ReadAsync(moved));
        var plan = Assert.IsType<RepairPlan>(fixture.Shell.LastRenameRepairPlan);
        Assert.Contains(plan.Files, f => f.Path == index && f.ResultText.Contains("Journal/a.md", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Folder_rename_preserves_pending_tab_identity_and_plans_links_from_real_disk_text()
    {
        using var fixture = new ShellFixture();
        var first = new List<string>();
        for (var index = 0; index < ShellViewModel.EagerRestoredTabLimit; index++)
            first.Add(await fixture.WriteAsync($"opening-{index}.md", "# Opening\n"));
        var source = await fixture.WriteAsync("links.md", "[note](Notes/note.md)\n");
        var note = await fixture.WriteAsync("Notes/note.md", "# Note\n");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("# Note\n")));
        var states = first.Select(path => new TabState(path, 0, 0))
            .Concat([new TabState(source, 2, 8), new TabState(note, 3, 10) { DiskSha256 = hash }]).ToArray();
        fixture.Shell.Dispose();
        Assert.True(new SessionStore(fixture.Shell.Paths.StateDirectory).Save(new SessionSnapshot(fixture.Docs,
            states, first[0], null, new Dictionary<string, FileViewState>()) { OpenWorkspaceRoots = [fixture.Docs] }));
        using var restored = new ShellViewModel(fixture.Shell.Paths, new ScriptedDialogs(), new RecordingLauncher());
        await restored.RestoreSessionAsync();
        var pendingSource = restored.Tabs[^2];
        var pendingNote = restored.Tabs[^1];
        Assert.True(pendingSource.IsContentPending);
        Assert.True(pendingNote.IsContentPending);

        Assert.True(await restored.RenameFolderAsync(Path.Combine(fixture.Docs, "Notes"), "Journal"), restored.StatusMessage);
        var moved = Path.Combine(fixture.Docs, "Journal", "note.md");
        Assert.Equal(moved, pendingNote.FilePath);
        Assert.True(pendingNote.IsContentPending);
        Assert.Equal(new FileViewState(3, 10), restored.GetViewState(pendingNote));
        var persisted = new SessionStore(restored.Paths.StateDirectory).Load();
        Assert.Equal(hash, Assert.Single(persisted.Tabs, tab => WorkspacePaths.PathsEqual(tab.Path, moved)).DiskSha256);
        var plan = Assert.IsType<RepairPlan>(restored.LastRenameRepairPlan);
        var repair = Assert.Single(plan.Files, file => WorkspacePaths.PathsEqual(file.Path, source));
        Assert.Equal("[note](Notes/note.md)\n", repair.OriginalText);
        Assert.Contains("Journal/note.md", repair.ResultText, StringComparison.Ordinal);
        var refused = await restored.ApplyRenameRepairsAsync(plan);
        Assert.False(refused.Succeeded);
        Assert.Equal("[note](Notes/note.md)\n", await File.ReadAllTextAsync(source));

        Assert.True(await restored.LoadRestoredTabAsync(pendingSource));
        Assert.True((await restored.ApplyRenameRepairsAsync(plan)).Succeeded);
        Assert.Contains("Journal/note.md", pendingSource.CurrentText, StringComparison.Ordinal);
        Assert.True(pendingSource.IsDirty);
        Assert.Equal("[note](Notes/note.md)\n", await File.ReadAllTextAsync(source));
        Assert.True(await restored.LoadRestoredTabAsync(pendingNote));
        Assert.Equal("# Note\n", pendingNote.CurrentText);
        Assert.Equal("# Note\n", await File.ReadAllTextAsync(moved));
    }

    [Fact]
    public async Task Moving_or_renaming_never_overwrites_and_refuses_open_workspace_roots()
    {
        using var fixture = new ShellFixture();
        var note = await fixture.WriteAsync("note.md", "mine");
        await fixture.WriteAsync("dest/note.md", "theirs");
        await fixture.WriteAsync("inner/x.md", "x");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(Path.Combine(fixture.Docs, "inner")));

        Assert.False(await fixture.Shell.MovePathAsync(note, Path.Combine(fixture.Docs, "dest")));
        Assert.Equal("theirs", await File.ReadAllTextAsync(Path.Combine(fixture.Docs, "dest", "note.md")));
        Assert.True(File.Exists(note));
        var outside = Path.Combine(fixture.Root.Path, "other");
        Directory.CreateDirectory(outside);
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(outside));
        Assert.False(await fixture.Shell.RenameFolderAsync(outside, "renamed"), fixture.Shell.StatusMessage);
        Assert.True(Directory.Exists(outside));
        Assert.False(await fixture.Shell.RenameFolderAsync(fixture.Docs, "renamed"), fixture.Shell.StatusMessage);
        Assert.True(Directory.Exists(fixture.Docs));
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("move")]
    [InlineData("duplicate")]
    public async Task Folder_operations_can_be_canceled_while_preparing_without_changing_files(string operation)
    {
        using var fixture = new ShellFixture();
        var folder = Path.Combine(fixture.Docs, "Old");
        var file = await fixture.WriteAsync("Old/a.md", "# A\n");
        var destination = Path.Combine(fixture.Docs, "destination");
        Directory.CreateDirectory(destination);
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Shell.BeforeFileTreePlanEntry = async (_, token) =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
        };
        var pending = operation switch
        {
            "rename" => fixture.Shell.RenameFolderAsync(folder, "New"),
            "move" => fixture.Shell.MovePathAsync(folder, destination),
            _ => fixture.Shell.DuplicatePathAsync(folder),
        };
        try
        {
            Assert.Same(entered.Task, await Task.WhenAny(entered.Task, pending).WaitAsync(TimeSpan.FromSeconds(10)));
            var activity = Assert.Single(fixture.Shell.Activities.Items, item => item.Kind == (operation switch
            {
                "rename" => "Renaming Library folder",
                "move" => "Moving Library item",
                _ => "Duplicating Library item",
            }));
            Assert.True(activity.CanCancel);
            Assert.IsType<Action>(activity.Cancel)();
            Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(ActivityState.Canceled, Assert.Single(fixture.Shell.Activities.Items, item => item.Id == activity.Id).State);
            Assert.Equal("# A\n", await File.ReadAllTextAsync(file));
            Assert.False(Directory.Exists(Path.Combine(fixture.Docs, "New")));
            Assert.False(Directory.Exists(Path.Combine(destination, "Old")));
            Assert.False(Directory.Exists(Path.Combine(fixture.Docs, "Old copy")));
        }
        finally
        {
            release.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task Canceling_a_queued_folder_operation_completes_promptly_without_breaking_serialization()
    {
        using var fixture = new ShellFixture();
        var firstFolder = Path.Combine(fixture.Docs, "First");
        var secondFolder = Path.Combine(fixture.Docs, "Second");
        await fixture.WriteAsync("First/a.md", "first");
        var secondFile = await fixture.WriteAsync("Second/b.md", "second");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thirdEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Shell.BeforeFileTreePlanEntry = async (path, token) =>
        {
            if (WorkspacePaths.PathsEqual(path, firstFolder))
            {
                firstEntered.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            if (WorkspacePaths.PathsEqual(path, secondFolder)) thirdEntered.TrySetResult();
        };
        var first = fixture.Shell.DuplicatePathAsync(firstFolder);
        Task<bool>? second = null;
        Task<bool>? third = null;
        try
        {
            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            second = fixture.Shell.DuplicatePathAsync(secondFolder);
            var queued = Assert.Single(fixture.Shell.Activities.Items, item => item.Kind == "Duplicating Library item" && item.Identity == secondFolder);
            Assert.Equal(ActivityState.Queued, queued.State);
            Assert.True(queued.CanCancel);
            Assert.IsType<Action>(queued.Cancel)();
            Assert.False(await second.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.True(fixture.Shell.IsBusy);
            third = fixture.Shell.DuplicatePathAsync(secondFolder);
            await Task.Delay(150);
            Assert.False(thirdEntered.Task.IsCompleted);
            Assert.False(third.IsCompleted);
            Assert.False(Directory.Exists(Path.Combine(fixture.Docs, "Second copy")));
        }
        finally
        {
            release.TrySetResult();
            await first.WaitAsync(TimeSpan.FromSeconds(10));
            if (second is not null) await second.WaitAsync(TimeSpan.FromSeconds(10));
            if (third is not null) await third.WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(10)), fixture.Shell.StatusMessage);
        if (second is not null) Assert.False(await second.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.NotNull(third);
        Assert.True(await third.WaitAsync(TimeSpan.FromSeconds(10)), fixture.Shell.StatusMessage);
        Assert.Equal("second", await File.ReadAllTextAsync(secondFile));
        Assert.Equal("second", await File.ReadAllTextAsync(Path.Combine(fixture.Docs, "Second copy", "b.md")));
    }

    [Theory]
    [InlineData("rename", false)]
    [InlineData("move", false)]
    [InlineData("rename", true)]
    [InlineData("move", true)]
    public async Task Folder_relocation_refuses_disk_or_open_edit_changes_during_link_planning(string operation, bool editOpenTab)
    {
        using var fixture = new ShellFixture();
        var folder = Path.Combine(fixture.Docs, "Old");
        var file = await fixture.WriteAsync("Old/a.md", "# Before\n");
        var destination = Path.Combine(fixture.Docs, "destination");
        Directory.CreateDirectory(destination);
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var tab = (await fixture.Shell.OpenFileAsync(file))!;
        var lastWrite = File.GetLastWriteTimeUtc(file);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Shell.BeforeRenamePlanning = () => { entered.TrySetResult(); return release.Task; };
        var pending = operation == "rename"
            ? fixture.Shell.RenameFolderAsync(folder, "New")
            : fixture.Shell.MovePathAsync(folder, destination);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (editOpenTab) tab.ApplyEdits([TextEdit.Insert(0, "new edit ")]);
            else
            {
                await File.WriteAllTextAsync(file, "# After!\n");
                File.SetLastWriteTimeUtc(file, lastWrite);
            }
        }
        finally { release.TrySetResult(); }

        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(File.Exists(file));
        Assert.Contains(tab, fixture.Shell.Tabs);
        Assert.False(Directory.Exists(Path.Combine(fixture.Docs, "New")));
        Assert.False(Directory.Exists(Path.Combine(destination, "Old")));
        if (editOpenTab) Assert.StartsWith("new edit ", tab.CurrentText);
        else Assert.Equal("# After!\n", await File.ReadAllTextAsync(file));
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("move")]
    [InlineData("duplicate")]
    public async Task Folder_operations_refuse_an_incomplete_plan_at_the_entry_limit(string operation)
    {
        using var fixture = new ShellFixture();
        var folder = Path.Combine(fixture.Docs, "Old");
        var file = await fixture.WriteAsync("Old/a.md", "# A\n");
        Directory.CreateDirectory(Path.Combine(folder, "empty"));
        var destination = Path.Combine(fixture.Docs, "destination");
        Directory.CreateDirectory(destination);
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        fixture.Shell.FolderPlanEntryLimit = 2;

        var result = operation switch
        {
            "rename" => await fixture.Shell.RenameFolderAsync(folder, "New"),
            "move" => await fixture.Shell.MovePathAsync(folder, destination),
            _ => await fixture.Shell.DuplicatePathAsync(folder),
        };

        Assert.False(result);
        Assert.Contains("incomplete", fixture.Shell.StatusMessage);
        Assert.Equal("# A\n", await File.ReadAllTextAsync(file));
        Assert.True(Directory.Exists(Path.Combine(folder, "empty")));
        Assert.False(Directory.Exists(Path.Combine(fixture.Docs, "New")));
        Assert.False(Directory.Exists(Path.Combine(destination, "Old")));
        Assert.False(Directory.Exists(Path.Combine(fixture.Docs, "Old copy")));
    }

    [Fact]
    public async Task Folder_relocation_can_cancel_during_blocked_link_planning()
    {
        using var fixture = new ShellFixture();
        var folder = Path.Combine(fixture.Docs, "Old");
        var file = await fixture.WriteAsync("Old/a.md", "# A\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Shell.BeforeRenamePlanning = () => { entered.TrySetResult(); return release.Task; };
        var pending = fixture.Shell.RenameFolderAsync(folder, "New");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var activity = Assert.Single(fixture.Shell.Activities.Items, item => item.Kind == "Renaming Library folder");
            Assert.True(activity.CanCancel);
            Assert.IsType<Action>(activity.Cancel)();
            Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.True(File.Exists(file));
            Assert.False(Directory.Exists(Path.Combine(fixture.Docs, "New")));
        }
        finally
        {
            release.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task Folder_duplicate_refuses_content_changed_during_final_scanning()
    {
        using var fixture = new ShellFixture();
        var folder = Path.Combine(fixture.Docs, "Old");
        var file = await fixture.WriteAsync("Old/a.md", "# Before\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var visits = 0;
        var lastWrite = File.GetLastWriteTimeUtc(file);
        fixture.Shell.BeforeFileTreePlanEntry = (path, _) =>
        {
            if (WorkspacePaths.PathsEqual(path, file) && Interlocked.Increment(ref visits) == 2)
            {
                File.WriteAllText(file, "# After!\n");
                File.SetLastWriteTimeUtc(file, lastWrite);
            }
            return Task.CompletedTask;
        };

        Assert.False(await fixture.Shell.DuplicatePathAsync(folder));
        Assert.Equal(2, visits);
        Assert.Equal("# After!\n", await File.ReadAllTextAsync(file));
        Assert.False(Directory.Exists(Path.Combine(fixture.Docs, "Old copy")));
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("move")]
    [InlineData("duplicate")]
    [InlineData("recycle")]
    public async Task Folder_operations_refuse_a_replaced_file_even_with_identical_bytes_and_timestamps(string operation)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new ShellFixture();
        var folder = Path.Combine(fixture.Docs, "Old");
        var file = await fixture.WriteAsync("Old/a.md", "# Same\n");
        var destination = Path.Combine(fixture.Docs, "destination");
        Directory.CreateDirectory(destination);
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var before = Assert.IsType<FileContentStamp>(FileIdentity.TryGetContentStamp(file));
        var created = File.GetCreationTimeUtc(file);
        var written = File.GetLastWriteTimeUtc(file);
        var folderWritten = Directory.GetLastWriteTimeUtc(folder);
        var replacements = 0;
        void Replace()
        {
            replacements++;
            var other = Path.Combine(folder, "replacement.tmp");
            File.WriteAllText(other, "# Same\n");
            File.SetCreationTimeUtc(other, created);
            File.SetLastWriteTimeUtc(other, written);
            File.Move(other, file, overwrite: true);
            Directory.SetLastWriteTimeUtc(folder, folderWritten);
            Assert.Equal(created, File.GetCreationTimeUtc(file));
            Assert.Equal(written, File.GetLastWriteTimeUtc(file));
            Assert.Equal(folderWritten, Directory.GetLastWriteTimeUtc(folder));
            Assert.NotEqual(before.FileId, Assert.IsType<FileContentStamp>(FileIdentity.TryGetContentStamp(file)).FileId);
        }

        fixture.Dialogs.DeleteFolderChoice = true;
        fixture.Dialogs.OnFolderDeleteConfirmation = Replace;
        fixture.Shell.BeforeRenamePlanning = () => { Replace(); return Task.CompletedTask; };
        var visits = 0;
        fixture.Shell.BeforeFileTreePlanEntry = (path, _) =>
        {
            if (operation == "duplicate" && WorkspacePaths.PathsEqual(path, file) && Interlocked.Increment(ref visits) == 2) Replace();
            return Task.CompletedTask;
        };
        var recycle = new FolderRecycle(fixture.Root.File("fake-recycle"));
        var result = operation switch
        {
            "rename" => await fixture.Shell.RenameFolderAsync(folder, "New"),
            "move" => await fixture.Shell.MovePathAsync(folder, destination),
            "duplicate" => await fixture.Shell.DuplicatePathAsync(folder),
            _ => await fixture.Shell.DeleteFolderAsync(folder, recycle),
        };

        Assert.Equal(1, replacements);
        Assert.False(result);
        Assert.Equal("# Same\n", await File.ReadAllTextAsync(file));
        Assert.False(Directory.Exists(Path.Combine(fixture.Docs, "New")));
        Assert.False(Directory.Exists(Path.Combine(destination, "Old")));
        Assert.False(Directory.Exists(Path.Combine(fixture.Docs, "Old copy")));
        Assert.Equal(0, recycle.Calls);
    }

    [Fact]
    public async Task Folder_duplicate_reports_links_it_did_not_copy()
    {
        using var outside = new TempDir();
        var outsideFile = outside.File("outside.md");
        await File.WriteAllTextAsync(outsideFile, "outside");
        using (var fixture = new ShellFixture())
        {
            var folder = Path.Combine(fixture.Docs, "Old");
            await fixture.WriteAsync("Old/a.md", "# A\n");
            WorkspaceWorkingContextTests.CreateDirectoryLink(Path.Combine(folder, "linked"), outside.Path);
            Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));

            Assert.True(await fixture.Shell.DuplicatePathAsync(folder), fixture.Shell.StatusMessage);

            Assert.Equal(StatusSeverity.Warning, fixture.Shell.StatusSeverity);
            Assert.Contains("linked", fixture.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
            var activity = Assert.Single(fixture.Shell.Activities.Items, item => item.Kind == "Duplicating Library item");
            Assert.Equal(ActivitySeverity.Warning, activity.Severity);
            Assert.False(Directory.Exists(Path.Combine(fixture.Docs, "Old copy", "linked")));
            Assert.Equal("# A\n", await File.ReadAllTextAsync(Path.Combine(fixture.Docs, "Old copy", "a.md")));
            Directory.Delete(Path.Combine(folder, "linked"));
        }
        Assert.Equal("outside", await File.ReadAllTextAsync(outsideFile));
    }

    [Fact]
    public async Task Duplicate_creates_a_copy_with_linked_image_permissions_but_no_history()
    {
        using var fixture = new ShellFixture();
        var note = await fixture.WriteAsync("note.md", "# Note\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        await fixture.Shell.HistoryStore.CaptureAsync(note, "# Older\n");

        Assert.True(await fixture.Shell.DuplicatePathAsync(note), fixture.Shell.StatusMessage);

        var copy = Path.Combine(fixture.Docs, "note copy.md");
        Assert.Equal("# Note\n", await File.ReadAllTextAsync(copy));
        Assert.Empty(await fixture.Shell.HistoryStore.ReadAsync(copy));
        Assert.Single(await fixture.Shell.HistoryStore.ReadAsync(note));
        Assert.True(await fixture.Shell.DuplicatePathAsync(note));
        Assert.True(File.Exists(Path.Combine(fixture.Docs, "note copy 2.md")));
    }

    [Fact]
    public async Task Recycling_a_folder_requires_confirmation_then_clears_tabs_history_and_recent()
    {
        using var fixture = new ShellFixture();
        var a = await fixture.WriteAsync("Old/a.md", "# A\n");
        await fixture.WriteAsync("keep.md", "keep");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var tab = (await fixture.Shell.OpenFileAsync(a))!;
        await fixture.Shell.HistoryStore.CaptureAsync(a, "# Older\n");
        var recycle = new FolderRecycle(fixture.Root.File("fake-recycle"));

        Assert.False(await fixture.Shell.DeleteFolderAsync(Path.Combine(fixture.Docs, "Old"), recycle));
        Assert.Equal(0, recycle.Calls);
        Assert.True(File.Exists(a));
        Assert.Equal(ActivityState.Canceled,
            Assert.Single(fixture.Shell.Activities.Items, item => item.Kind == "Recycling Library folder").State);

        fixture.Dialogs.DeleteFolderChoice = true;
        Assert.True(await fixture.Shell.DeleteFolderAsync(Path.Combine(fixture.Docs, "Old"), recycle), fixture.Shell.StatusMessage);

        Assert.Equal(1, fixture.Dialogs.LastFolderFileCount);
        Assert.False(Directory.Exists(Path.Combine(fixture.Docs, "Old")));
        Assert.DoesNotContain(tab, fixture.Shell.Tabs);
        Assert.DoesNotContain(fixture.Shell.Recent.Files, e => e.Path.Contains("Old", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(await fixture.Shell.HistoryStore.ReadAsync(a));
        Assert.True(fixture.Shell.HistoryStore.HasTrashedHistory(a));
        Assert.Contains(RecycleMessages.HistoryNotice, fixture.Shell.StatusMessage);
        Assert.True(File.Exists(Path.Combine(fixture.Docs, "keep.md")));
    }

    [Fact]
    public async Task Failed_folder_recycle_keeps_everything()
    {
        using var fixture = new ShellFixture();
        var a = await fixture.WriteAsync("Old/a.md", "# A\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var tab = (await fixture.Shell.OpenFileAsync(a))!;
        fixture.Dialogs.DeleteFolderChoice = true;

        Assert.False(await fixture.Shell.DeleteFolderAsync(Path.Combine(fixture.Docs, "Old"),
            new FolderRecycle(fixture.Root.File("fake-recycle")) { Failure = new IOException("no bin") }));

        Assert.Contains(tab, fixture.Shell.Tabs);
        Assert.True(File.Exists(a));
    }

    [Fact]
    public async Task Folder_recycle_aborts_if_contents_change_during_confirmation()
    {
        using var fixture = new ShellFixture();
        var folder = Path.Combine(fixture.Docs, "Old");
        var original = await fixture.WriteAsync("Old/a.md", "# A\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        fixture.Dialogs.DeleteFolderChoice = true;
        fixture.Dialogs.OnFolderDeleteConfirmation = () => File.WriteAllText(Path.Combine(folder, "new.md"), "# New\n");
        var recycle = new FolderRecycle(fixture.Root.File("fake-recycle"));

        Assert.False(await fixture.Shell.DeleteFolderAsync(folder, recycle));

        Assert.Equal(0, recycle.Calls);
        Assert.True(File.Exists(original));
        Assert.True(File.Exists(Path.Combine(folder, "new.md")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Folder_recycle_refuses_a_file_changed_during_confirmation(bool open)
    {
        using var fixture = new ShellFixture();
        var folder = Path.Combine(fixture.Docs, "Old");
        var file = await fixture.WriteAsync("Old/a.md", "# Before\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var tab = open ? await fixture.Shell.OpenFileAsync(file) : null;
        fixture.Dialogs.DeleteFolderChoice = true;
        var lastWrite = File.GetLastWriteTimeUtc(file);
        fixture.Dialogs.OnFolderDeleteConfirmation = () =>
        {
            File.WriteAllText(file, "# After!\n");
            File.SetLastWriteTimeUtc(file, lastWrite);
        };
        var recycle = new FolderRecycle(fixture.Root.File("fake-recycle"));

        Assert.False(await fixture.Shell.DeleteFolderAsync(folder, recycle));

        Assert.Equal(0, recycle.Calls);
        Assert.Equal("# After!\n", await File.ReadAllTextAsync(file));
        if (tab is not null) Assert.Contains(tab, fixture.Shell.Tabs);
    }

    [Fact]
    public async Task Folder_recycle_refuses_an_empty_directory_added_during_confirmation()
    {
        using var fixture = new ShellFixture();
        var folder = Path.Combine(fixture.Docs, "Old");
        var file = await fixture.WriteAsync("Old/a.md", "# A\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        fixture.Dialogs.DeleteFolderChoice = true;
        fixture.Dialogs.OnFolderDeleteConfirmation = () => Directory.CreateDirectory(Path.Combine(folder, "new-empty-folder"));
        var recycle = new FolderRecycle(fixture.Root.File("fake-recycle"));

        Assert.False(await fixture.Shell.DeleteFolderAsync(folder, recycle));

        Assert.Equal(0, recycle.Calls);
        Assert.True(File.Exists(file));
        Assert.True(Directory.Exists(Path.Combine(folder, "new-empty-folder")));
    }

    [Fact]
    public async Task Folder_recycle_refuses_an_incomplete_plan_at_the_entry_limit()
    {
        using var fixture = new ShellFixture();
        var folder = Path.Combine(fixture.Docs, "Old");
        var file = await fixture.WriteAsync("Old/a.md", "# A\n");
        Directory.CreateDirectory(Path.Combine(folder, "empty"));
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        fixture.Shell.FolderPlanEntryLimit = 2;
        fixture.Dialogs.DeleteFolderChoice = true;
        var recycle = new FolderRecycle(fixture.Root.File("fake-recycle"));

        Assert.False(await fixture.Shell.DeleteFolderAsync(folder, recycle));

        Assert.Equal(0, recycle.Calls);
        Assert.Equal(0, fixture.Dialogs.LastFolderFileCount);
        Assert.True(File.Exists(file));
        Assert.True(Directory.Exists(Path.Combine(folder, "empty")));
        Assert.Contains("could not be fully reviewed", fixture.Shell.StatusMessage);
    }

    [Fact]
    public async Task Folder_recycle_allows_a_complete_plan_exactly_at_the_entry_limit()
    {
        using var fixture = new ShellFixture();
        var folder = Path.Combine(fixture.Docs, "Old");
        await fixture.WriteAsync("Old/a.md", "# A\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        fixture.Shell.FolderPlanEntryLimit = 2;
        fixture.Dialogs.DeleteFolderChoice = true;
        var recycle = new FolderRecycle(fixture.Root.File("fake-recycle"));

        Assert.True(await fixture.Shell.DeleteFolderAsync(folder, recycle), fixture.Shell.StatusMessage);
        Assert.Equal(1, fixture.Dialogs.LastFolderFileCount);
        Assert.Equal(1, recycle.Calls);
    }

    [Fact]
    public async Task Folder_recycle_refuses_a_directory_changed_during_final_scanning()
    {
        using var fixture = new ShellFixture();
        var folder = Path.Combine(fixture.Docs, "Old");
        var file = await fixture.WriteAsync("Old/a.md", "# A\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        fixture.Dialogs.DeleteFolderChoice = true;
        var visits = 0;
        var lastWrite = Directory.GetLastWriteTimeUtc(folder);
        fixture.Shell.BeforeFileTreePlanEntry = (path, _) =>
        {
            if (WorkspacePaths.PathsEqual(path, file) && Interlocked.Increment(ref visits) == 2)
            {
                File.WriteAllText(Path.Combine(folder, "new.md"), "# New\n");
                Directory.SetLastWriteTimeUtc(folder, lastWrite);
            }
            return Task.CompletedTask;
        };
        var recycle = new FolderRecycle(fixture.Root.File("fake-recycle"));

        Assert.False(await fixture.Shell.DeleteFolderAsync(folder, recycle));

        Assert.Equal(0, recycle.Calls);
        Assert.Equal(2, visits);
        Assert.True(File.Exists(file));
        Assert.True(File.Exists(Path.Combine(folder, "new.md")));
    }

    [Fact]
    public async Task Folder_recycle_can_be_canceled_during_slow_preparation_without_changing_files()
    {
        using var fixture = new ShellFixture();
        var folder = Path.Combine(fixture.Docs, "Old");
        var file = await fixture.WriteAsync("Old/a.md", "# A\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        fixture.Dialogs.DeleteFolderChoice = true;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Shell.BeforeFileTreePlanEntry = async (_, token) =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        };
        var recycle = new FolderRecycle(fixture.Root.File("fake-recycle"));
        var pending = fixture.Shell.DeleteFolderAsync(folder, recycle);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var activity = Assert.Single(fixture.Shell.Activities.Items, item => item.Kind == "Recycling Library folder");
        Assert.True(activity.CanCancel);
        Assert.NotNull(activity.Cancel);
        activity.Cancel();
        Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ActivityState.Canceled, Assert.Single(fixture.Shell.Activities.Items, item => item.Id == activity.Id).State);
        Assert.Equal(0, recycle.Calls);
        Assert.Equal("# A\n", await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task Folder_recycle_disables_preparation_cancellation_before_the_recycle_operation()
    {
        using var fixture = new ShellFixture();
        var folder = Path.Combine(fixture.Docs, "Old");
        var file = await fixture.WriteAsync("Old/a.md", "# A\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        fixture.Dialogs.DeleteFolderChoice = true;
        var planning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continuePlanning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstEntry = 0;
        fixture.Shell.BeforeFileTreePlanEntry = async (_, token) =>
        {
            if (Interlocked.Exchange(ref firstEntry, 1) != 0) return;
            planning.TrySetResult();
            await continuePlanning.Task.WaitAsync(token);
        };
        var enteredRecycle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueRecycle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recycle = new DelayedFolderRecycle(fixture.Root.File("fake-recycle"), enteredRecycle, continueRecycle);
        var pending = fixture.Shell.DeleteFolderAsync(folder, recycle);
        try
        {
            await planning.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var before = Assert.Single(fixture.Shell.Activities.Items, item => item.Kind == "Recycling Library folder");
            var staleCancel = Assert.IsType<Action>(before.Cancel);
            continuePlanning.TrySetResult();
            await enteredRecycle.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var during = Assert.Single(fixture.Shell.Activities.Items, item => item.Id == before.Id);
            Assert.False(during.CanCancel);
            Assert.Null(during.Cancel);
            staleCancel();
        }
        finally
        {
            continuePlanning.TrySetResult();
            continueRecycle.TrySetResult();
        }

        Assert.True(await pending.WaitAsync(TimeSpan.FromSeconds(5)), fixture.Shell.StatusMessage);
        Assert.False(File.Exists(file));
        Assert.Equal("# A\n", await File.ReadAllTextAsync(recycle.Destination));
    }

    [Fact]
    public async Task Save_As_copies_view_state_and_keeps_the_original_history()
    {
        using var fixture = new ShellFixture();
        var note = await fixture.WriteAsync("note.md", "# Note\n");
        var tab = (await fixture.Shell.OpenFileAsync(note))!;
        fixture.Shell.RememberViewState(tab, 2, 9);
        await fixture.Shell.HistoryStore.CaptureAsync(note, "# Older\n");
        var copy = Path.Combine(fixture.Docs, "copy.md");
        fixture.Dialogs.SavePath = copy;

        Assert.True(await fixture.Shell.SaveTabAsAsync(tab));

        Assert.Equal(9, fixture.Shell.GetViewState(copy)?.ScrollOffset);
        Assert.Equal(9, fixture.Shell.GetViewState(note)?.ScrollOffset);
        Assert.Single(await fixture.Shell.HistoryStore.ReadAsync(note));
    }

    private sealed class FolderRecycle(string directory) : ILocalFileDeletion
    {
        public int Calls { get; private set; }
        public Exception? Failure { get; init; }

        public Task MoveToRecycleBinAsync(string path)
        {
            Calls++;
            if (Failure is { } failure) throw failure;
            Directory.CreateDirectory(directory);
            Directory.Move(path, Path.Combine(directory, Guid.NewGuid().ToString("N")));
            return Task.CompletedTask;
        }
    }

    private sealed class DelayedFolderRecycle(string directory, TaskCompletionSource entered, TaskCompletionSource release) : ILocalFileDeletion
    {
        public string Destination { get; } = Path.Combine(directory, "a.md");

        public async Task MoveToRecycleBinAsync(string path)
        {
            entered.TrySetResult();
            await release.Task;
            Directory.Move(path, directory);
        }
    }
}
