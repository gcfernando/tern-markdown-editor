using System.Text.Json;
using System.Text.Json.Nodes;
using Tern.Domain.Text;
using Tern.Recovery;

namespace Tern.UnitTests.Recovery;

public sealed class RecoveryStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tern-rec-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private static RecoveryRecord Record(Guid id, string text, long revision = 1) =>
        new(id, @"C:\docs\a.md", "a.md", revision, DateTime.UtcNow, "abc", TextFileFormat.NewFileDefault with { HasBom = true }, text);

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1048577)]
    public async Task Invalid_header_lengths_are_reported_and_previous_recovery_is_offered(int length)
    {
        var store = new RecoveryStore(_dir);
        var id = Guid.NewGuid();
        await store.WriteCheckpointAsync(Record(id, "safe previous revision"));
        var malformed = Path.Combine(_dir, $"{id:N}.00000002.tern-recovery");
        await File.WriteAllBytesAsync(malformed, [.. "TERNREC1"u8.ToArray(), .. BitConverter.GetBytes(length)]);
        var scan = store.Scan();
        Assert.Equal("safe previous revision", Assert.Single(scan.Entries).Record.Text);
        Assert.Single(scan.Corrupt);
        Assert.True(File.Exists(malformed));
    }

    [Fact]
    public async Task Quarantined_damaged_files_are_reported_once_and_valid_checkpoints_stay()
    {
        var store = new RecoveryStore(_dir);
        var id = Guid.NewGuid();
        await store.WriteCheckpointAsync(Record(id, "valid"));
        var bad = Path.Combine(_dir, $"{Guid.NewGuid():N}.00000001.tern-recovery");
        await File.WriteAllTextAsync(bad, "garbage");

        var first = store.Scan();
        Assert.Single(first.Corrupt);
        Assert.Equal(1, store.Quarantine(first.Corrupt.Select(c => c.Path)));

        var second = store.Scan();
        Assert.Empty(second.Corrupt);
        Assert.Equal("valid", Assert.Single(second.Entries).Record.Text);
        Assert.Equal("garbage", await File.ReadAllTextAsync(Path.Combine(store.DamagedDirectory, Path.GetFileName(bad))));
    }

    [Fact]
    public async Task Quarantine_never_overwrites_an_earlier_quarantined_file()
    {
        var store = new RecoveryStore(_dir);
        var name = $"{Guid.NewGuid():N}.00000001.tern-recovery";
        for (var i = 0; i < 2; i++)
        {
            var path = Path.Combine(_dir, name);
            await File.WriteAllTextAsync(path, "garbage" + i);
            Assert.Equal(1, store.Quarantine([path]));
        }
        Assert.Equal(2, Directory.GetFiles(store.DamagedDirectory).Length);
    }

    [Fact]
    public async Task Delete_damaged_removes_only_checkpoint_files_in_the_recovery_folder()
    {
        var store = new RecoveryStore(_dir);
        var id = Guid.NewGuid();
        await store.WriteCheckpointAsync(Record(id, "valid"));
        var bad = Path.Combine(_dir, $"{Guid.NewGuid():N}.00000001.tern-recovery");
        await File.WriteAllTextAsync(bad, "garbage");
        var outside = Path.Combine(Path.GetTempPath(), "tern-outside-" + Guid.NewGuid().ToString("N") + ".tern-recovery");
        var notes = Path.Combine(_dir, "notes.txt");
        await File.WriteAllTextAsync(outside, "x");
        await File.WriteAllTextAsync(notes, "x");
        try
        {
            Assert.Equal(1, store.DeleteDamaged([bad, outside, notes]));
            Assert.False(File.Exists(bad));
            Assert.True(File.Exists(outside));
            Assert.True(File.Exists(notes));
            Assert.Equal("valid", Assert.Single(store.Scan().Entries).Record.Text);
        }
        finally { File.Delete(outside); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Damaged_cleanup_keeps_a_checkpoint_repaired_after_the_scan(bool quarantine)
    {
        var store = new RecoveryStore(_dir);
        var original = Record(Guid.NewGuid(), "recoverable", 1);
        await store.WriteCheckpointAsync(original);
        var path = Assert.Single(Directory.EnumerateFiles(_dir, "*.tern-recovery"));
        var valid = await File.ReadAllBytesAsync(path);
        await File.WriteAllTextAsync(path, "damaged");
        var damaged = Assert.Single(store.Scan().Corrupt);
        await File.WriteAllBytesAsync(path, valid);

        var removed = quarantine ? await store.QuarantineAsync([damaged]) : await store.DeleteDamagedAsync([damaged]);

        Assert.Equal(0, removed);
        Assert.Equal(original, Assert.Single(store.Scan().Entries).Record);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_reviewed_unopenable_protected_checkpoint_can_be_explicitly_removed_or_kept(bool quarantine)
    {
        var store = new RecoveryStore(_dir);
        var original = Record(Guid.NewGuid(), "recoverable", 1);
        await store.WriteCheckpointAsync(original);
        var path = Assert.Single(Directory.EnumerateFiles(_dir, "*.tern-recovery"));
        await File.WriteAllBytesAsync(path, [.. "TERNDP01"u8.ToArray(), 1, 2, 3]);
        var damaged = Assert.Single(store.Scan().Corrupt);

        var removed = quarantine ? await store.QuarantineAsync([damaged]) : await store.DeleteDamagedAsync([damaged]);

        Assert.Equal(1, removed);
        Assert.False(File.Exists(path));
        if (quarantine) Assert.True(File.Exists(Path.Combine(store.DamagedDirectory, Path.GetFileName(path))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Damaged_cleanup_keeps_a_different_unreadable_generation_after_review(bool quarantine)
    {
        var store = new RecoveryStore(_dir);
        var original = Record(Guid.NewGuid(), "recoverable", 1);
        await store.WriteCheckpointAsync(original);
        var path = Assert.Single(Directory.EnumerateFiles(_dir, "*.tern-recovery"));
        await File.WriteAllBytesAsync(path, [.. "TERNDP01"u8.ToArray(), 1, 2, 3]);
        var damaged = Assert.Single(store.Scan().Corrupt);
        byte[] replacement = [.. "TERNDP01"u8.ToArray(), 3, 2, 1];
        await File.WriteAllBytesAsync(path, replacement);

        var removed = quarantine ? await store.QuarantineAsync([damaged]) : await store.DeleteDamagedAsync([damaged]);

        Assert.Equal(0, removed);
        Assert.Equal(replacement, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task Overlapping_scheduler_flushes_leave_the_newest_revision_recoverable()
    {
        var store = new RecoveryStore(_dir);
        var session = new Tern.Domain.Documents.DocumentSession("a.md", "", TextFileFormat.NewFileDefault, null);
        using var scheduler = new RecoveryScheduler(store, TimeSpan.FromHours(1));
        scheduler.Track(session);
        var written = new List<RecoveryRecord>();
        scheduler.CheckpointWritten += (_, record) => written.Add(record);
        session.ApplyEdits([TextEdit.Insert(0, new string('a', 500000))]);
        var first = scheduler.FlushAllAsync();
        session.ApplyEdits([TextEdit.Insert(0, "newest ")]);
        var second = scheduler.FlushAllAsync();
        Assert.All(await Task.WhenAll(first, second), success => Assert.True(success));
        Assert.Equal(session.GetSnapshot().Text, Assert.Single(store.Scan().Entries).Record.Text);
        Assert.Contains(written, r => r.Revision == session.Revision);
    }

    [Fact]
    public async Task Stale_equal_text_verification_never_retires_a_dirty_recovery_checkpoint()
    {
        var saved = new string('a', 100_000);
        var session = new Tern.Domain.Documents.DocumentSession("a.md", saved, TextFileFormat.NewFileDefault, null);
        session.ContentVerificationRequested += (_, _) => { };
        var store = new RecoveryStore(_dir);
        using var scheduler = new RecoveryScheduler(store, TimeSpan.FromHours(1));
        scheduler.Track(session);

        session.ApplyEdits([new TextEdit(0, 1, "b")]);
        Assert.True(await scheduler.FlushAllAsync());
        Assert.Single(store.Scan().Entries);
        session.ApplyEdits([new TextEdit(0, 1, "a")]);
        var staleRevision = session.TextRevision;
        session.ApplyEdits([new TextEdit(0, 1, "c")]);
        session.CompleteContentVerification(staleRevision, Tern.Domain.Documents.ContentHasher.Hash(saved));
        Assert.True(session.IsDirty);
        Assert.Single(store.Scan().Entries);

        session.ApplyEdits([new TextEdit(0, 1, "a")]);
        Assert.True(session.IsDirty);
        session.CompleteContentVerification(session.TextRevision, Tern.Domain.Documents.ContentHasher.Hash(saved));
        Assert.False(session.IsDirty);
        Assert.Empty(store.Scan().Entries);
    }

    [Fact]
    public async Task Crash_flush_timeout_keeps_the_session_write_gate_until_the_checkpoint_finishes()
    {
        var store = new RecoveryStore(_dir);
        using var enteredFlush = new ManualResetEventSlim();
        using var releaseFlush = new ManualResetEventSlim();
        var blockFirstFlush = 1;
        store.CheckpointPhase = phase =>
        {
            if (phase == "payload-written-before-flush" && Interlocked.Exchange(ref blockFirstFlush, 0) == 1)
            {
                enteredFlush.Set();
                releaseFlush.Wait();
            }
        };
        var session = new Tern.Domain.Documents.DocumentSession("a.md", "", TextFileFormat.NewFileDefault, null);
        using var scheduler = new RecoveryScheduler(store, TimeSpan.FromHours(1));
        scheduler.Track(session);
        session.ApplyEdits([TextEdit.Insert(0, "dirty")]);

        Assert.False(scheduler.TryFlushCapturedForCrash(TimeSpan.FromSeconds(1)));
        var normalFlush = scheduler.FlushAllAsync();
        try
        {
            Assert.True(enteredFlush.Wait(TimeSpan.FromSeconds(5)));
            await Task.Delay(50);
            Assert.False(normalFlush.IsCompleted);
        }
        finally { releaseFlush.Set(); }
        Assert.True(await normalFlush);
        Assert.Equal("dirty", Assert.Single(store.Scan().Entries).Record.Text);
    }

    [Fact]
    public async Task A_checkpoint_round_trips_exactly_including_lone_surrogates()
    {
        var store = new RecoveryStore(_dir);
        var id = Guid.NewGuid();
        var text = "line\r\nwith \U0001F600 and lone \uD800 surrogate\0";

        await store.WriteCheckpointAsync(Record(id, text));
        var scan = store.Scan();

        var entry = Assert.Single(scan.Entries);
        Assert.Equal(text, entry.Record.Text);
        Assert.True(entry.Record.Format.HasBom);
        Assert.Equal(@"C:\docs\a.md", entry.Record.OriginalPath);
        Assert.True(entry.OwnerIsAlive);
        Assert.Empty(scan.Corrupt);
    }

    [Fact]
    public async Task Only_the_two_newest_generations_are_kept()
    {
        var store = new RecoveryStore(_dir);
        var id = Guid.NewGuid();

        for (var i = 1; i <= 5; i++)
        {
            await store.WriteCheckpointAsync(Record(id, $"v{i}", i));
        }

        Assert.Equal(2, Directory.GetFiles(_dir, "*.tern-recovery").Length);
        Assert.Equal("v5", Assert.Single(store.Scan().Entries).Record.Text);
    }

    [Fact]
    public async Task A_corrupt_newest_checkpoint_falls_back_to_the_previous_one()
    {
        var store = new RecoveryStore(_dir);
        var id = Guid.NewGuid();
        await store.WriteCheckpointAsync(Record(id, "good", 1));
        await store.WriteCheckpointAsync(Record(id, "newer", 2));
        var newest = Directory.GetFiles(_dir, "*.tern-recovery").OrderBy(f => f).Last();
        var bytes = await File.ReadAllBytesAsync(newest);
        bytes[^3] ^= 0xFF;
        await File.WriteAllBytesAsync(newest, bytes);

        var scan = store.Scan();

        Assert.Equal("good", Assert.Single(scan.Entries).Record.Text);
        Assert.Single(scan.Corrupt);
    }

    [Fact]
    public async Task A_truncated_checkpoint_is_reported_not_trusted()
    {
        var store = new RecoveryStore(_dir);
        var id = Guid.NewGuid();
        await store.WriteCheckpointAsync(Record(id, "some longer text to truncate"));
        var file = Directory.GetFiles(_dir, "*.tern-recovery").Single();
        var bytes = await File.ReadAllBytesAsync(file);
        await File.WriteAllBytesAsync(file, bytes[..(bytes.Length - 10)]);

        var scan = store.Scan();

        Assert.Empty(scan.Entries);
        Assert.Single(scan.Corrupt);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task An_interrupted_write_leaves_the_previous_checkpoint_readable()
    {
        var store = new RecoveryStore(_dir);
        var id = Guid.NewGuid();
        await store.WriteCheckpointAsync(Record(id, "stable", 1));
        await File.WriteAllBytesAsync(Path.Combine(_dir, $"{id:N}.00000002.tern-recovery.tmp"), [1, 2, 3]);

        Assert.Equal("stable", Assert.Single(store.Scan().Entries).Record.Text);
    }

    [Fact]
    public async Task Retiring_a_session_removes_its_checkpoints()
    {
        var store = new RecoveryStore(_dir);
        var id = Guid.NewGuid();
        await store.WriteCheckpointAsync(Record(id, "x"));

        store.Retire(id);

        Assert.Empty(store.Scan().Entries);
    }

    [Fact]
    public async Task Reviewed_retirement_waits_for_an_inflight_writer_and_preserves_its_newer_record()
    {
        var store = new RecoveryStore(_dir);
        var writerStore = new RecoveryStore(_dir);
        var original = Record(Guid.NewGuid(), "reviewed", 1);
        await store.WriteCheckpointAsync(original);
        var newer = original with { Revision = 2, SavedAtUtc = DateTime.UtcNow.AddSeconds(1), Text = "newer" };
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        writerStore.CheckpointPhase = phase =>
        {
            if (phase != "flushed-before-publish") return;
            started.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new IOException("Synthetic checkpoint write timed out.");
        };
        var writer = Task.Run(() => writerStore.WriteCheckpointAsync(newer));
        Task<RecoveryRetirement>? retirement = null;
        var waited = false;
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            retirement = store.RetireIfUnchangedAsync(original);
            await Task.Delay(150);
            waited = !retirement.IsCompleted;
            Assert.False(store.Retire(original.SessionId));
        }
        finally { release.Set(); }

        await writer;
        var result = await retirement!;
        Assert.True(waited, "Reviewed retirement must wait until the in-flight write is published.");
        Assert.False(result.Retired);
        Assert.Contains("changed", result.Problem);
        Assert.Equal(newer, Assert.Single(store.Scan().Entries).Record);
    }

    [Fact]
    public async Task Reviewed_retirement_keeps_unreadable_generations_for_separate_review()
    {
        var store = new RecoveryStore(_dir);
        var original = Record(Guid.NewGuid(), "readable", 1);
        await store.WriteCheckpointAsync(original);
        var damaged = Path.Combine(_dir, $"{original.SessionId:N}.00000002.tern-recovery");
        await File.WriteAllTextAsync(damaged, "unreadable newer generation");

        var result = await store.RetireIfUnchangedAsync(original);

        Assert.False(result.Retired);
        Assert.Contains("could not be verified", result.Problem);
        Assert.True(File.Exists(damaged));
        Assert.Equal(original, Assert.Single(store.Scan().Entries).Record);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reviewed_transfer_keeps_its_successor_durable_until_the_original_is_retired(bool sameStripe)
    {
        var store = new RecoveryStore(_dir);
        var otherStore = new RecoveryStore(_dir);
        var original = Record(Guid.NewGuid(), "recoverable", 1);
        var successorBytes = original.SessionId.ToByteArray();
        successorBytes[1] ^= 0x5a;
        if (!sameStripe) successorBytes[0] ^= 0x80;
        var successor = Record(new Guid(successorBytes), original.Text, 4) with { Format = original.Format };
        await store.WriteCheckpointAsync(original);
        await store.WriteCheckpointAsync(successor);
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.RetirementPhase = phase =>
        {
            if (phase != "before-retire") return;
            started.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new IOException("Synthetic retirement timed out.");
        };
        var transfer = store.RetireIfProtectedAsync(original, successor);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(otherStore.Retire(successor.SessionId));
        }
        finally { release.Set(); }

        Assert.True((await transfer).Retired);
        Assert.Equal(successor, Assert.Single(store.Scan().Entries).Record);
    }

    [Fact]
    public async Task Reviewed_transfer_keeps_the_original_when_the_successor_changes_before_commit()
    {
        var store = new RecoveryStore(_dir);
        var original = Record(Guid.NewGuid(), "recoverable", 1);
        var successor = Record(Guid.NewGuid(), original.Text, 4) with { Format = original.Format };
        await store.WriteCheckpointAsync(original);
        await store.WriteCheckpointAsync(successor);
        var newer = successor with { Revision = 5, SavedAtUtc = DateTime.UtcNow.AddSeconds(1), Text = "newer" };
        await store.WriteCheckpointAsync(newer);

        var result = await store.RetireIfProtectedAsync(original, successor);

        Assert.False(result.Retired);
        Assert.Contains("replacement", result.Problem);
        var entries = store.Scan().Entries;
        Assert.Contains(entries, entry => entry.Record == original);
        Assert.Contains(entries, entry => entry.Record == newer);
    }

    [Fact]
    public async Task Rewriting_a_stale_recovery_path_does_not_replace_newer_content()
    {
        var store = new RecoveryStore(_dir);
        var original = Record(Guid.NewGuid(), "reviewed", 1);
        await store.WriteCheckpointAsync(original);
        var path = Assert.Single(Directory.EnumerateFiles(_dir, "*.tern-recovery"));
        var bytes = await File.ReadAllBytesAsync(path);
        var headerLength = BitConverter.ToInt32(bytes, 8);
        var header = JsonNode.Parse(bytes.AsSpan(12, headerLength))!.AsObject();
        header["OwnerStartTicks"] = 0;
        var updatedHeader = JsonSerializer.SerializeToUtf8Bytes(header);
        var updated = new byte[12 + updatedHeader.Length + bytes.Length - 12 - headerLength];
        bytes.AsSpan(0, 8).CopyTo(updated);
        BitConverter.GetBytes(updatedHeader.Length).CopyTo(updated, 8);
        updatedHeader.CopyTo(updated, 12);
        bytes.AsSpan(12 + headerLength).CopyTo(updated.AsSpan(12 + updatedHeader.Length));
        await File.WriteAllBytesAsync(path, updated);

        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rewrite = Task.Run(() => store.RewriteOriginalPathsAsync(_ =>
        {
            started.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new IOException("Synthetic path rewrite timed out.");
            return @"C:\docs\moved.md";
        }));
        var newer = original with { Revision = 2, SavedAtUtc = DateTime.UtcNow.AddSeconds(1), Text = "newer" };
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await new RecoveryStore(_dir).WriteCheckpointAsync(newer);
        }
        finally { release.Set(); }

        var error = await Assert.ThrowsAsync<IOException>(() => rewrite);
        Assert.Contains("changed", error.Message);
        Assert.Equal(newer, Assert.Single(store.Scan().Entries).Record);
    }

    [Fact]
    public async Task Retiring_a_missing_directory_or_session_never_throws_and_checkpoints_self_heal()
    {
        var store = new RecoveryStore(Path.Combine(_dir, "gone"));
        Assert.True(store.Retire(Guid.NewGuid()));

        var id = Guid.NewGuid();
        await store.WriteCheckpointAsync(Record(id, "x"));
        Directory.Delete(Path.Combine(_dir, "gone"), true);
        await store.WriteCheckpointAsync(Record(id, "y"));
        Assert.Single(store.Scan().Entries);
    }

    [Fact]
    public async Task Garbage_files_in_the_directory_are_ignored()
    {
        var store = new RecoveryStore(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, "notes.txt"), "hi");
        await File.WriteAllBytesAsync(Path.Combine(_dir, $"{Guid.NewGuid():N}.00000001.tern-recovery"), [0, 1, 2]);

        var scan = store.Scan();

        Assert.Empty(scan.Entries);
        Assert.Single(scan.Corrupt);
    }

    [Fact]
    public async Task Continuous_half_second_edits_for_thirty_seconds_produce_multiple_checkpoints()
    {
        var store = new RecoveryStore(_dir);
        var session = new Tern.Domain.Documents.DocumentSession("stream.md", "", TextFileFormat.NewFileDefault, null);
        using var scheduler = new RecoveryScheduler(store);
        scheduler.Track(session);
        var checkpoints = 0;
        scheduler.CheckpointWritten += (_, _) => Interlocked.Increment(ref checkpoints);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(30))
        {
            session.ApplyEdits([TextEdit.Insert(session.Buffer.Length, "x")]);
            await Task.Delay(500);
        }
        Assert.True(Volatile.Read(ref checkpoints) >= 2, "Continuous editing must not postpone recovery indefinitely.");
        Assert.True(await scheduler.FlushAllAsync());
        Assert.Equal(session.GetSnapshot().Text, Assert.Single(store.Scan().Entries).Record.Text);
    }

    [Fact]
    public async Task Edits_during_a_slow_write_are_checkpointed_next_without_duplicate_timer_writes()
    {
        var store = new RecoveryStore(_dir);
        var session = new Tern.Domain.Documents.DocumentSession("slow.md", "", TextFileFormat.NewFileDefault, null);
        using var scheduler = new RecoveryScheduler(store, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(80));
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        store.CheckpointPhase = phase =>
        {
            if (phase != "flushed-before-publish" || Interlocked.Increment(ref writes) != 1) return;
            started.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new IOException("Synthetic write barrier timed out.");
        };
        scheduler.Track(session);
        session.ApplyEdits([TextEdit.Insert(0, "first")]);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (var i = 0; i < 10; i++)
            {
                session.ApplyEdits([TextEdit.Insert(session.Buffer.Length, " newer")]);
                await Task.Delay(15);
            }
        }
        finally { release.Set(); }
        await WaitFor(() => store.Scan().Entries.SingleOrDefault()?.Record.Text == session.GetSnapshot().Text);
        await Task.Delay(150);
        Assert.Equal(2, Volatile.Read(ref writes));
    }

    [Theory]
    [InlineData("save")]
    [InlineData("untrack")]
    [InlineData("dispose")]
    public async Task Pending_checkpoint_cannot_revive_after_save_untrack_or_disposal(string action)
    {
        var store = new RecoveryStore(_dir);
        var session = new Tern.Domain.Documents.DocumentSession("retired.md", "", TextFileFormat.NewFileDefault, null);
        using var scheduler = new RecoveryScheduler(store, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.CheckpointPhase = phase =>
        {
            if (phase != "flushed-before-publish") return;
            started.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new IOException("Synthetic write barrier timed out.");
        };
        scheduler.Track(session);
        session.ApplyEdits([TextEdit.Insert(0, "unsaved")]);
        var flush = Task.Run(scheduler.FlushAllAsync);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (action == "save")
                session.MarkSaved(session.GetSnapshot(), session.Format, new Tern.Domain.Documents.DiskBaseline(1, DateTime.UtcNow, "saved"));
            else if (action == "untrack") scheduler.Untrack(session, retire: true);
            else scheduler.Dispose();
        }
        finally { release.Set(); }
        Assert.True(await flush);
        Assert.Empty(store.Scan().Entries);
    }

    [Fact]
    public async Task The_scheduler_checkpoints_dirty_documents_and_retires_clean_ones()
    {
        var store = new RecoveryStore(_dir);
        var session = new Tern.Domain.Documents.DocumentSession("a.md", "hello", TextFileFormat.NewFileDefault, null);
        using var scheduler = new RecoveryScheduler(store, TimeSpan.FromMilliseconds(30));
        scheduler.Track(session);

        session.ApplyEdits([TextEdit.Insert(5, " world")]);
        await WaitFor(() => store.Scan().Entries.Count == 1);
        Assert.Equal("hello world", store.Scan().Entries[0].Record.Text);

        session.MarkSaved(session.GetSnapshot(), session.Format, new Tern.Domain.Documents.DiskBaseline(1, DateTime.UtcNow, "x"));
        await WaitFor(() => store.Scan().Entries.Count == 0);
    }

    [Fact]
    public void Crash_flush_captures_on_owner_context_and_reports_worker_context_unavailability()
    {
        var previous = SynchronizationContext.Current;
        var ownerContext = new NonPumpingSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(ownerContext);
        try
        {
            var store = new RecoveryStore(_dir);
            var session = new Tern.Domain.Documents.DocumentSession("crash.md", "before", TextFileFormat.NewFileDefault, null);
            using var scheduler = new RecoveryScheduler(store, TimeSpan.FromHours(1));
            scheduler.Track(session);
            session.ApplyEdits([TextEdit.Insert(session.Buffer.Length, " unsaved")]);

            Assert.True(scheduler.TryFlushCapturedForCrash(TimeSpan.FromSeconds(3)));
            Assert.Equal("before unsaved", Assert.Single(store.Scan().Entries).Record.Text);
            SynchronizationContext.SetSynchronizationContext(null);
            session.ApplyEdits([TextEdit.Insert(session.Buffer.Length, " again")]);
            Assert.True(scheduler.TryFlushCapturedForCrash(TimeSpan.FromSeconds(3)));
            Assert.Equal("before unsaved again", Assert.Single(store.Scan().Entries).Record.Text);
            SynchronizationContext.SetSynchronizationContext(ownerContext);
            Assert.False(FlushFromWorker(scheduler, ownerContext));
            var restricted = new Tern.Domain.Documents.DocumentSession("private.md", "", TextFileFormat.NewFileDefault, null);
            scheduler.Track(restricted, allowCheckpoint: () => false);
            restricted.ApplyEdits([TextEdit.Insert(0, "private text")]);
            Assert.False(scheduler.TryFlushCapturedForCrash(TimeSpan.FromSeconds(3)));
            Assert.Single(store.Scan().Entries);
            Assert.False(FlushFromWorker(scheduler, null));
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private static bool FlushFromWorker(RecoveryScheduler scheduler, SynchronizationContext? context)
    {
        bool saved = false;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        var worker = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(context);
            try { saved = scheduler.TryFlushCapturedForCrash(TimeSpan.FromSeconds(1)); }
            catch (Exception error) { failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error); }
        }) { IsBackground = true };
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(10)), "The crash flush worker did not finish within its deadline.");
        failure?.Throw();
        return saved;
    }

    private sealed class NonPumpingSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) { }
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 100; i++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.True(condition(), "Condition was not met in time.");
    }
}
