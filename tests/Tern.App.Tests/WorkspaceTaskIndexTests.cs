using System.Text;
using Tern.App.Panels;
using Tern.Filesystem;
using Tern.Markdown;
using Tern.Workspaces;

namespace Tern.App.Tests;

public sealed class WorkspaceTaskIndexTests
{
    [Fact]
    public async Task Ten_thousand_files_reuse_disk_facts_and_reuse_current_buffer_analysis()
    {
        var source = new FakeSource();
        var files = Enumerable.Range(0, 10_000)
            .Select(i => source.Add($"{i}.md", "- [ ] original\n"))
            .ToArray();
        var index = source.CreateIndex();
        var empty = new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer);
        var first = await index.ScanAsync(files, MarkdownProfile.Extended, empty);
        Assert.True(first.IsCurrent);
        Assert.Equal(10_000, first.Entries.Count);
        Assert.Equal(10_000, source.Reads);

        var edited = "---\ntags: [changed]\n---\n- [x] edited\n";
        var analysis = MarkdownAnalyzer.Analyze(edited, MarkdownProfile.Extended);
        var session = Guid.NewGuid();
        var buffers = new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer)
        {
            [files[123].FullPath] = new(session, 1, edited.Length, true,
                () => throw new InvalidOperationException("The existing analysis should be reused."), analysis),
        };
        var second = await index.ScanAsync(files, MarkdownProfile.Extended, buffers);
        Assert.Equal(10_000, source.Reads);
        var changed = Assert.Single(second.Entries, entry => entry.Path == files[123].FullPath);
        Assert.True(changed.Checked);
        Assert.Contains("changed", changed.Tags);
        Assert.Equal(9_999, TaskIndex.OpenCount(second.Entries));

        var bufferReads = 0;
        var newer = "- [ ] newer\n";
        buffers[files[123].FullPath] = new(session, 2, newer.Length, true,
            () => { bufferReads++; return newer; }, null);
        var third = await index.ScanAsync(files, MarkdownProfile.Extended, buffers);
        Assert.Equal(10_000, source.Reads);
        Assert.Equal(1, bufferReads);
        Assert.Contains(third.Entries, entry => entry.Path == files[123].FullPath && entry.Text.Contains("newer"));
        await index.ScanAsync(files, MarkdownProfile.Extended, buffers);
        Assert.Equal(1, bufferReads);
        Assert.Equal(10_000, source.Reads);
    }

    [Fact]
    public async Task Changes_add_remove_rename_and_overflow_reconcile_without_reparsing_unchanged_files()
    {
        var source = new FakeSource();
        var a = source.Add("a.md", "- [ ] one\n");
        var b = source.Add("b.md", "- [ ] two\n");
        var index = source.CreateIndex();
        var buffers = new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer);
        await index.ScanAsync([a, b], MarkdownProfile.Extended, buffers);
        Assert.Equal(2, source.Reads);

        source.Set(a.FullPath, "- [x] one\n");
        index.Invalidate(new([new(WorkspaceChangeKind.Changed, a.FullPath)], false));
        var edited = await index.ScanAsync([a, b], MarkdownProfile.Extended, buffers);
        Assert.Equal(3, source.Reads);
        Assert.True(Assert.Single(edited.Entries, item => item.Path == a.FullPath).Checked);

        var renamed = source.Add("renamed.md", "- [ ] two\n");
        source.Remove(b.FullPath);
        index.Invalidate(new([new(WorkspaceChangeKind.Renamed, renamed.FullPath, b.FullPath)], false));
        var afterRename = await index.ScanAsync([a, renamed], MarkdownProfile.Extended, buffers);
        Assert.Equal(4, source.Reads);
        Assert.DoesNotContain(afterRename.Entries, item => item.Path == b.FullPath);
        Assert.Contains(afterRename.Entries, item => item.RelativePath == "renamed.md");

        var added = source.Add("new.md", "- [ ] new\n");
        source.Remove(a.FullPath);
        index.Invalidate(new([new(WorkspaceChangeKind.Deleted, a.FullPath), new(WorkspaceChangeKind.Created, added.FullPath)], false));
        var afterChanges = await index.ScanAsync([renamed, added], MarkdownProfile.Extended, buffers);
        Assert.Equal(5, source.Reads);
        Assert.Equal(["renamed.md", "new.md"], afterChanges.Entries.Select(item => item.RelativePath));

        index.Invalidate(new([], true));
        var reconciled = await index.ScanAsync([renamed, added], MarkdownProfile.Extended, buffers);
        Assert.True(reconciled.IsCurrent);
        Assert.Equal(7, source.Reads);
    }

    [Fact]
    public async Task Replacement_snapshots_verify_stamps_and_unverified_reads_are_never_cached()
    {
        var source = new FakeSource();
        var file = source.Add("a.md", "- [ ] one\n");
        var index = source.CreateIndex();
        var buffers = new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer);
        await index.ScanAsync([file], MarkdownProfile.Extended, buffers);

        var rebuilt = file with { };
        await index.ScanAsync([rebuilt], MarkdownProfile.Extended, buffers);
        Assert.Equal(1, source.Reads);
        source.Set(file.FullPath, "- [x] one\n");
        var refreshed = await index.ScanAsync([file with { }], MarkdownProfile.Extended, buffers);
        Assert.Equal(2, source.Reads);
        Assert.True(Assert.Single(refreshed.Entries).Checked);

        var unverified = new WorkspaceTaskIndex(source.Root, source, _ => null, _ => false);
        var result = await unverified.ScanAsync([file], MarkdownProfile.Extended, buffers);
        Assert.Equal(1, result.UnverifiedFiles);
        await unverified.ScanAsync([file], MarkdownProfile.Extended, buffers);
        Assert.Equal(4, source.Reads);
    }

    [Fact]
    public async Task Unstable_disk_content_is_reported_as_unavailable_and_retried()
    {
        var source = new FakeSource();
        var file = source.Add("changing.md", "- [ ] old\n");
        var index = source.CreateIndex();
        var buffers = new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer);
        source.BeforeRead = (path, _) =>
        {
            source.Set(path, "- [x] new\n");
            return Task.CompletedTask;
        };
        var unstable = await index.ScanAsync([file], MarkdownProfile.Extended, buffers);
        Assert.Empty(unstable.Entries);
        Assert.Equal(1, unstable.UnavailableFiles);
        Assert.Equal(2, source.Reads);
        source.BeforeRead = null;
        var retried = await index.ScanAsync([file], MarkdownProfile.Extended, buffers);
        Assert.True(Assert.Single(retried.Entries).Checked);
        Assert.Equal(0, retried.UnavailableFiles);
        Assert.Equal(3, source.Reads);
    }

    [Fact]
    public async Task Profiles_online_only_buffers_and_unsaved_missing_drafts_keep_correct_coverage()
    {
        var source = new FakeSource();
        var online = source.Add("online.md", "- [ ] disk\n") with { IsOnlineOnly = true };
        var missing = Path.Combine(source.Root, "deleted.md");
        var index = new WorkspaceTaskIndex(source.Root, source, source.Stamp, path => path == missing);
        var text = "---\ntags: [project]\n---\n- [ ] draft\n";
        var buffers = new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer)
        {
            [missing] = new(Guid.NewGuid(), 1, text.Length, true, () => text, null),
        };
        var result = await index.ScanAsync([online], MarkdownProfile.Extended, buffers);
        Assert.Equal(1, result.UnavailableFiles);
        Assert.Equal(0, source.Reads);
        var draft = Assert.Single(result.Entries);
        Assert.Equal("deleted.md", draft.RelativePath);
        Assert.Contains("project", draft.Tags);

        buffers[online.FullPath] = new(Guid.NewGuid(), 0, text.Length, false, () => text, null);
        var withOnlineBuffer = await index.ScanAsync([online], MarkdownProfile.Extended, buffers);
        Assert.Equal(0, withOnlineBuffer.UnavailableFiles);
        Assert.Equal(2, withOnlineBuffer.Entries.Count);
        Assert.Equal(0, source.Reads);

        var commonMark = await index.ScanAsync([online], MarkdownProfile.CommonMark, buffers);
        Assert.Empty(commonMark.Entries);
        buffers[missing] = buffers[missing] with { IsDirty = false };
        var noLongerDirty = await index.ScanAsync([online], MarkdownProfile.Extended, buffers);
        Assert.Single(noLongerDirty.Entries);
        Assert.DoesNotContain(noLongerDirty.Entries, entry => entry.Path == missing);
    }

    [Fact]
    public async Task Disposal_allows_registered_scans_to_finish_before_releasing_the_gate()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var source = new FakeSource();
        var note = source.Add("note.md", "- [ ] open");
        using var index = source.CreateIndex();
        var buffers = new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.BeforeRead = (_, token) => { started.TrySetResult(); return release.Task.WaitAsync(token); };
        var first = index.ScanAsync([note], MarkdownProfile.Extended, buffers, deadline.Token);
        await started.Task.WaitAsync(deadline.Token);
        var queued = index.ScanAsync([note], MarkdownProfile.Extended, buffers, deadline.Token);
        index.Dispose();
        release.SetResult();
        Assert.Single((await first).Entries);
        Assert.Single((await queued).Entries);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => index.ScanAsync([note], MarkdownProfile.Extended, buffers));
    }

    [Fact]
    public async Task Cancellation_and_concurrent_invalidation_do_not_commit_partial_or_stale_facts()
    {
        var source = new FakeSource();
        var a = source.Add("a.md", "- [ ] old\n");
        var b = source.Add("b.md", "- [ ] other\n");
        var index = source.CreateIndex();
        var buffers = new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer);
        await index.ScanAsync([a, b], MarkdownProfile.Extended, buffers);

        source.Set(a.FullPath, "- [x] new\n");
        index.Invalidate(new([new(WorkspaceChangeKind.Changed, a.FullPath)], false));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.BeforeRead = async (path, token) =>
        {
            if (path == a.FullPath) { started.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, token); }
        };
        using (var cancellation = new CancellationTokenSource())
        {
            var scan = Task.Run(() => index.ScanAsync([a, b], MarkdownProfile.Extended, buffers, cancellation.Token));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scan);
        }
        source.BeforeRead = null;
        var retried = await index.ScanAsync([a, b], MarkdownProfile.Extended, buffers);
        Assert.True(Assert.Single(retried.Entries, item => item.Path == a.FullPath).Checked);
        Assert.Equal(3, source.Reads);

        source.Set(a.FullPath, "- [ ] latest\n");
        index.Invalidate(new([new(WorkspaceChangeKind.Changed, a.FullPath)], false));
        started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.BeforeRead = async (path, token) =>
        {
            if (path == a.FullPath) { started.TrySetResult(); await release.Task.WaitAsync(token); }
        };
        var staleScan = Task.Run(() => index.ScanAsync([a, b], MarkdownProfile.Extended, buffers));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        source.Set(b.FullPath, "- [x] other\n");
        index.Invalidate(new([new(WorkspaceChangeKind.Changed, b.FullPath)], false));
        release.SetResult();
        Assert.False((await staleScan).IsCurrent);
        source.BeforeRead = null;
        var current = await index.ScanAsync([a, b], MarkdownProfile.Extended, buffers);
        Assert.True(current.IsCurrent);
        Assert.False(Assert.Single(current.Entries, item => item.Path == a.FullPath).Checked);
        Assert.True(Assert.Single(current.Entries, item => item.Path == b.FullPath).Checked);
        Assert.Equal(6, source.Reads);
    }

    private sealed class FakeSource : IDocumentTextProvider
    {
        private readonly Dictionary<string, (string Text, long Version)> _items = new(WorkspacePaths.Comparer);
        private long _version;
        private int _reads;
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "tern-task-index", Guid.NewGuid().ToString("N"));
        public int Reads => Volatile.Read(ref _reads);
        public Func<string, CancellationToken, Task>? BeforeRead { get; set; }

        public WorkspaceFile Add(string name, string text)
        {
            var path = Path.Combine(Root, name);
            Set(path, text);
            return new(path, name, Encoding.UTF8.GetByteCount(text), DateTime.UnixEpoch);
        }

        public void Set(string path, string text) => _items[path] = (text, ++_version);
        public void Remove(string path) => _items.Remove(path);
        public FileContentStamp? Stamp(string path) => _items.TryGetValue(path, out var item)
            ? new FileContentStamp(1, (ulong)WorkspacePaths.Comparer.GetHashCode(path), item.Version, Encoding.UTF8.GetByteCount(item.Text))
            : null;
        public WorkspaceTaskIndex CreateIndex() => new(Root, this, Stamp, _ => false);

        public async ValueTask<string?> ReadTextAsync(string path, CancellationToken cancellationToken)
        {
            if (BeforeRead is { } before) await before(path, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _reads);
            return _items.TryGetValue(path, out var item) ? item.Text : null;
        }
    }
}
