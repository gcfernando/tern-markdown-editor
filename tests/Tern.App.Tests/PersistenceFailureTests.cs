using Tern.App.Documents;
using Tern.App.Shell;
using Tern.Domain.Text;
using Tern.Filesystem;
using Tern.Markdown;
using Tern.Recovery;

namespace Tern.App.Tests;

public sealed class PersistenceFailureTests
{
    [Theory]
    [InlineData("temp-written-before-flush")]
    [InlineData("flushed-before-replace")]
    public async Task Failed_backing_save_retains_dirty_text_and_a_recoverable_checkpoint(string phase)
    {
        using var directory = new TempDir();
        var path = directory.File("source.md");
        await File.WriteAllTextAsync(path, "backing source\r\n");
        var files = new DocumentFileService();
        using var tab = await DocumentTab.OpenAsync(path, files, MarkdownProfile.Gfm);
        tab.ApplyEdits([TextEdit.Insert(0, "local edits ")]);
        var revision = tab.Session.Revision;
        var store = new RecoveryStore(directory.File("recovery"));
        using var scheduler = new RecoveryScheduler(store, TimeSpan.FromHours(1));
        scheduler.Track(tab.Session);
        files.SavePhase = reached =>
        {
            if (reached == phase) throw new IOException("Injected disk-full-style write failure.");
        };

        Assert.IsType<SaveFailed>(await tab.SaveAsync());
        Assert.True(tab.IsDirty);
        Assert.Equal(revision, tab.Session.Revision);
        Assert.Equal(0, tab.Session.SavedRevision);
        Assert.NotNull(tab.LastSaveError);
        Assert.Equal("backing source\r\n", await File.ReadAllTextAsync(path));
        Assert.True(await scheduler.FlushAllAsync());
        var checkpoint = Assert.Single(store.Scan().Entries).Record;
        Assert.Equal(tab.CurrentText, checkpoint.Text);
        Assert.Equal(revision, checkpoint.Revision);
    }

    [Fact]
    public async Task Failed_successor_checkpoint_does_not_retire_the_original_recovery()
    {
        using var fixture = new ShellFixture();
        var original = new RecoveryRecord(Guid.NewGuid(), null, "recover me.md", 7, DateTime.UtcNow, null,
            TextFileFormat.NewFileDefault, "only recoverable revision");
        await fixture.Shell.RecoveryStore.WriteCheckpointAsync(original);
        fixture.Shell.RecoveryStore.CheckpointPhase = reached =>
        {
            if (reached == "payload-written-before-flush") throw new IOException("Injected checkpoint persistence failure.");
        };

        var restored = await fixture.Shell.RestoreRecoveryAsync(original);

        Assert.True(restored.IsDirty);
        Assert.True(restored.IsUntitled);
        Assert.Equal(original.Text, restored.CurrentText);
        Assert.NotNull(restored.RecoveryError);
        Assert.Contains(fixture.Shell.RecoveryStore.Scan().Entries, entry => entry.Record.SessionId == original.SessionId && entry.Record.Text == original.Text);
        Assert.Null(restored.CheckpointRevision);
    }

    [Fact]
    public async Task Missing_reviewed_checkpoint_is_reported_without_claiming_it_was_kept()
    {
        using var fixture = new ShellFixture();
        var original = new RecoveryRecord(Guid.NewGuid(), null, "missing.md", 7, DateTime.UtcNow, null,
            TextFileFormat.NewFileDefault, "recoverable text");

        var restored = await fixture.Shell.RestoreRecoveryAsync(original);

        Assert.True(restored.IsDirty);
        Assert.Equal(original.Text, restored.CurrentText);
        Assert.Equal(StatusSeverity.Warning, fixture.Shell.StatusSeverity);
        Assert.Contains("no longer available", fixture.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("checkpoint was kept", fixture.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(fixture.Shell.RecoveryStore.Scan().Entries,
            entry => entry.Record.SessionId == restored.Session.Id && entry.Record.Text == original.Text);
    }

    [Fact]
    public async Task Replacing_open_document_keeps_original_checkpoint_until_equivalent_successor_is_verified()
    {
        using var fixture = new ShellFixture();
        var path = await fixture.WriteAsync("original.md", "saved text");
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        var original = new RecoveryRecord(Guid.NewGuid(), path, "original.md", 7, DateTime.UtcNow, null,
            tab.Session.Format, "recovered text");
        await fixture.Shell.RecoveryStore.WriteCheckpointAsync(original);

        var result = await fixture.Shell.ReplaceRecoveryContentsAsync(tab, original);

        Assert.Equal(RecoveryReplacementOutcome.AppliedCheckpointVerified, result);
        Assert.Equal("saved text", await File.ReadAllTextAsync(path));
        Assert.Equal(original.Text, tab.CurrentText);
        Assert.True(tab.IsDirty);
        var scan = fixture.Shell.RecoveryStore.Scan();
        Assert.DoesNotContain(scan.Entries, entry => entry.Record.SessionId == original.SessionId);
        var successor = Assert.Single(scan.Entries, entry => entry.Record.SessionId == tab.Session.Id).Record;
        Assert.Equal(original.Text, successor.Text);
        Assert.Equal(tab.Session.Revision, successor.Revision);
    }

    [Fact]
    public async Task Replacing_open_document_retains_original_checkpoint_when_successor_write_fails()
    {
        using var fixture = new ShellFixture();
        var path = await fixture.WriteAsync("original.md", "saved text");
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        var original = new RecoveryRecord(Guid.NewGuid(), path, "original.md", 7, DateTime.UtcNow, null,
            tab.Session.Format, "recovered text");
        await fixture.Shell.RecoveryStore.WriteCheckpointAsync(original);
        fixture.Shell.RecoveryStore.CheckpointPhase = phase =>
        {
            if (phase == "payload-written-before-flush") throw new IOException("Injected checkpoint persistence failure.");
        };

        var result = await fixture.Shell.ReplaceRecoveryContentsAsync(tab, original);

        Assert.Equal(RecoveryReplacementOutcome.AppliedOriginalRetained, result);
        Assert.Equal(original.Text, tab.CurrentText);
        Assert.Equal("saved text", await File.ReadAllTextAsync(path));
        Assert.Contains(fixture.Shell.RecoveryStore.Scan().Entries,
            entry => entry.Record.SessionId == original.SessionId && entry.Record.Text == original.Text);
        Assert.Equal(StatusSeverity.Warning, fixture.Shell.StatusSeverity);
        Assert.Contains("Injected checkpoint persistence failure", fixture.Shell.StatusMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replacing_retains_original_checkpoint_if_the_target_changes_or_closes_during_the_write(bool close)
    {
        using var fixture = new ShellFixture();
        var path = await fixture.WriteAsync("original.md", "saved text");
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        var original = new RecoveryRecord(Guid.NewGuid(), path, "original.md", 7, DateTime.UtcNow, null,
            tab.Session.Format, "recovered text");
        await fixture.Shell.RecoveryStore.WriteCheckpointAsync(original);
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Shell.RecoveryStore.CheckpointPhase = phase =>
        {
            if (phase != "flushed-before-publish") return;
            started.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new IOException("Synthetic checkpoint write timed out.");
        };
        var replace = Task.Run(() => fixture.Shell.ReplaceRecoveryContentsAsync(tab, original));
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (close)
            {
                fixture.Dialogs.SaveChoice = SaveChoice.Discard;
                Assert.True(await fixture.Shell.CloseTabAsync(tab));
            }
            else tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, " newer")]);
        }
        finally { release.Set(); }

        Assert.Equal(RecoveryReplacementOutcome.AppliedOriginalRetained, await replace);
        Assert.Contains(fixture.Shell.RecoveryStore.Scan().Entries,
            entry => entry.Record.SessionId == original.SessionId && entry.Record.Text == original.Text);
        Assert.Contains(close ? "closed" : "changed", fixture.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Replacing_with_identical_clean_text_retains_original_checkpoint_without_an_edit()
    {
        using var fixture = new ShellFixture();
        var path = await fixture.WriteAsync("original.md", "saved text");
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        var original = new RecoveryRecord(Guid.NewGuid(), path, "original.md", 7, DateTime.UtcNow, null,
            TextFileFormat.NewFileDefault, "saved text");
        await fixture.Shell.RecoveryStore.WriteCheckpointAsync(original);
        var revision = tab.Session.Revision;

        var result = await fixture.Shell.ReplaceRecoveryContentsAsync(tab, original);

        Assert.Equal(RecoveryReplacementOutcome.AppliedOriginalRetained, result);
        Assert.Equal(revision, tab.Session.Revision);
        Assert.False(tab.IsDirty);
        Assert.Contains(fixture.Shell.RecoveryStore.Scan().Entries, entry => entry.Record.SessionId == original.SessionId);
        Assert.DoesNotContain("Undo", fixture.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Replacing_text_keeps_original_checkpoint_when_its_format_differs()
    {
        using var fixture = new ShellFixture();
        var path = await fixture.WriteAsync("original.md", "saved text");
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        var format = tab.Session.Format with { Encoding = TextEncodingKind.Utf16BigEndian, HasBom = true };
        var original = new RecoveryRecord(Guid.NewGuid(), path, "original.md", 7, DateTime.UtcNow, null,
            format, "recovered text");
        await fixture.Shell.RecoveryStore.WriteCheckpointAsync(original);

        var result = await fixture.Shell.ReplaceRecoveryContentsAsync(tab, original);

        Assert.Equal(RecoveryReplacementOutcome.AppliedOriginalRetained, result);
        Assert.Equal(original.Text, tab.CurrentText);
        Assert.NotEqual(original.Format, tab.Session.Format);
        Assert.Contains(fixture.Shell.RecoveryStore.Scan().Entries,
            entry => entry.Record.SessionId == original.SessionId && entry.Record.Format == format);
        Assert.Contains("format", fixture.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Replacing_text_keeps_a_newer_original_checkpoint_created_after_review()
    {
        using var fixture = new ShellFixture();
        var path = await fixture.WriteAsync("original.md", "saved text");
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        var original = new RecoveryRecord(Guid.NewGuid(), path, "original.md", 7, DateTime.UtcNow, null,
            tab.Session.Format, "reviewed text");
        await fixture.Shell.RecoveryStore.WriteCheckpointAsync(original);
        var newer = original with { Revision = 8, SavedAtUtc = DateTime.UtcNow.AddSeconds(1), Text = "newer recovered text" };
        await fixture.Shell.RecoveryStore.WriteCheckpointAsync(newer);

        var result = await fixture.Shell.ReplaceRecoveryContentsAsync(tab, original);

        Assert.Equal(RecoveryReplacementOutcome.AppliedOriginalRetained, result);
        Assert.Equal(original.Text, tab.CurrentText);
        Assert.Contains(fixture.Shell.RecoveryStore.Scan().Entries,
            entry => entry.Record.SessionId == original.SessionId && entry.Record.Text == newer.Text);
        Assert.Contains("changed", fixture.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replacing_text_keeps_the_successor_durable_if_the_target_changes_during_retirement(bool close)
    {
        using var fixture = new ShellFixture();
        var path = await fixture.WriteAsync("original.md", "saved text");
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        var original = new RecoveryRecord(Guid.NewGuid(), path, "original.md", 7, DateTime.UtcNow, null,
            tab.Session.Format, "recovered text");
        await fixture.Shell.RecoveryStore.WriteCheckpointAsync(original);
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Shell.RecoveryStore.RetirementPhase = phase =>
        {
            if (phase != "before-retire") return;
            started.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new IOException("Synthetic retirement timed out.");
        };
        var replace = Task.Run(() => fixture.Shell.ReplaceRecoveryContentsAsync(tab, original));
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (close)
            {
                fixture.Dialogs.SaveChoice = SaveChoice.Discard;
                Assert.True(await fixture.Shell.CloseTabAsync(tab));
            }
            else tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, " newer")]);
        }
        finally { release.Set(); }

        Assert.Equal(RecoveryReplacementOutcome.AppliedCheckpointVerified, await replace);
        Assert.Contains(fixture.Shell.RecoveryStore.Scan().Entries,
            entry => entry.Record.SessionId == tab.Session.Id && entry.Record.Text == original.Text);
        Assert.Contains(close ? "closed" : "changed", fixture.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Replacing_text_reports_when_the_verified_original_checkpoint_cannot_be_removed()
    {
        using var fixture = new ShellFixture();
        var path = await fixture.WriteAsync("original.md", "saved text");
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        var original = new RecoveryRecord(Guid.NewGuid(), path, "original.md", 7, DateTime.UtcNow, null,
            tab.Session.Format, "recovered text");
        await fixture.Shell.RecoveryStore.WriteCheckpointAsync(original);
        var checkpoint = Assert.Single(Directory.EnumerateFiles(fixture.Shell.RecoveryStore.DirectoryPath, $"{original.SessionId:N}.*.tern-recovery"));

        using (var locked = new FileStream(checkpoint, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = await fixture.Shell.ReplaceRecoveryContentsAsync(tab, original);
            Assert.Equal(RecoveryReplacementOutcome.AppliedOriginalRetained, result);
            Assert.Contains("could not be removed", fixture.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
        }

        var scan = fixture.Shell.RecoveryStore.Scan();
        Assert.Contains(scan.Entries, entry => entry.Record.SessionId == original.SessionId);
        Assert.Contains(scan.Entries, entry => entry.Record.SessionId == tab.Session.Id && entry.Record.Text == original.Text);
    }

    [Fact]
    public async Task Restoring_a_copy_retains_original_when_the_copy_changes_during_checkpoint_write()
    {
        using var fixture = new ShellFixture();
        var original = new RecoveryRecord(Guid.NewGuid(), null, "original.md", 7, DateTime.UtcNow, null,
            TextFileFormat.NewFileDefault, "recovered text");
        await fixture.Shell.RecoveryStore.WriteCheckpointAsync(original);
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Shell.RecoveryStore.CheckpointPhase = phase =>
        {
            if (phase != "flushed-before-publish") return;
            started.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new IOException("Synthetic checkpoint write timed out.");
        };
        var restore = Task.Run(() => fixture.Shell.RestoreRecoveryAsync(original));
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var tab = Assert.Single(fixture.Shell.Tabs);
            tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, " newer")]);
        }
        finally { release.Set(); }

        var restored = await restore;
        Assert.Equal("recovered text newer", restored.CurrentText);
        Assert.Contains(fixture.Shell.RecoveryStore.Scan().Entries,
            entry => entry.Record.SessionId == original.SessionId && entry.Record.Text == original.Text);
        Assert.Equal(StatusSeverity.Warning, fixture.Shell.StatusSeverity);
    }

    [Fact]
    public async Task Replacing_in_private_workspace_keeps_original_without_creating_a_new_checkpoint()
    {
        using var fixture = new ShellFixture();
        var path = await fixture.WriteAsync("private.md", "saved text");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        Assert.True(await fixture.Shell.SetWorkspacePrivateAsync(fixture.Shell.Workspace!, true));
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        var original = new RecoveryRecord(Guid.NewGuid(), path, "private.md", 7, DateTime.UtcNow, null,
            TextFileFormat.NewFileDefault, "recovered text");
        await fixture.Shell.RecoveryStore.WriteCheckpointAsync(original);

        var result = await fixture.Shell.ReplaceRecoveryContentsAsync(tab, original);

        Assert.Equal(RecoveryReplacementOutcome.AppliedOriginalRetained, result);
        Assert.Equal(original.Text, tab.CurrentText);
        var scan = fixture.Shell.RecoveryStore.Scan();
        Assert.Contains(scan.Entries, entry => entry.Record.SessionId == original.SessionId);
        Assert.DoesNotContain(scan.Entries, entry => entry.Record.SessionId == tab.Session.Id);
    }

    [Fact]
    public async Task Failed_checkpoint_discard_is_reported_and_preserves_the_checkpoint()
    {
        using var fixture = new ShellFixture();
        var original = new RecoveryRecord(Guid.NewGuid(), null, "original.md", 7, DateTime.UtcNow, null,
            TextFileFormat.NewFileDefault, "recovered text");
        await fixture.Shell.RecoveryStore.WriteCheckpointAsync(original);
        var path = Assert.Single(Directory.EnumerateFiles(fixture.Shell.RecoveryStore.DirectoryPath, "*.tern-recovery"));
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(await fixture.Shell.DiscardRecoveryAsync(original));
            Assert.Equal(StatusSeverity.Warning, fixture.Shell.StatusSeverity);
            Assert.Contains("could not be removed", fixture.Shell.StatusMessage);
        }
        Assert.Contains(fixture.Shell.RecoveryStore.Scan().Entries, entry => entry.Record.SessionId == original.SessionId);
    }

    [Fact]
    public async Task Discarding_a_stale_review_keeps_the_newer_checkpoint()
    {
        using var fixture = new ShellFixture();
        var original = new RecoveryRecord(Guid.NewGuid(), null, "original.md", 7, DateTime.UtcNow, null,
            TextFileFormat.NewFileDefault, "reviewed text");
        await fixture.Shell.RecoveryStore.WriteCheckpointAsync(original);
        var newer = original with { Revision = 8, SavedAtUtc = DateTime.UtcNow.AddSeconds(1), Text = "newer recovered text" };
        await fixture.Shell.RecoveryStore.WriteCheckpointAsync(newer);

        Assert.False(await fixture.Shell.DiscardRecoveryAsync(original));

        Assert.Contains(fixture.Shell.RecoveryStore.Scan().Entries,
            entry => entry.Record.SessionId == original.SessionId && entry.Record.Text == newer.Text);
        Assert.Contains("changed", fixture.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }
}
