using Tern.Filesystem;

namespace Tern.UnitTests.Filesystem;

public sealed class FileChangeMonitorTests
{
    [Fact]
    public async Task Shared_directory_delivers_only_matching_changes_and_keeps_other_subscribers_after_disposal()
    {
        using var dir = new TempDirectory();
        var firstPath = dir.File("first.md");
        var secondPath = dir.File("second.md");
        await File.WriteAllTextAsync(firstPath, "first");
        await File.WriteAllTextAsync(secondPath, "second");
        using var first = new FileChangeMonitor(firstPath, TimeSpan.FromMilliseconds(30));
        using var duplicate = new FileChangeMonitor(firstPath, TimeSpan.FromMilliseconds(30));
        using var other = new FileChangeMonitor(secondPath, TimeSpan.FromMilliseconds(30));
        Assert.Same(first.DirectoryWatchIdentity, duplicate.DirectoryWatchIdentity);
        Assert.Same(first.DirectoryWatchIdentity, other.DirectoryWatchIdentity);
        var firstCalls = 0;
        var duplicateCalls = 0;
        var otherCalls = 0;
        first.Changed += (_, _) => Interlocked.Increment(ref firstCalls);
        duplicate.Changed += (_, _) => Interlocked.Increment(ref duplicateCalls);
        other.Changed += (_, _) => Interlocked.Increment(ref otherCalls);

        await File.AppendAllTextAsync(firstPath, " changed");
        await Until(() => Volatile.Read(ref firstCalls) > 0 && Volatile.Read(ref duplicateCalls) > 0);
        await Task.Delay(150);
        Assert.Equal(0, Volatile.Read(ref otherCalls));
        first.Dispose();
        var firstBefore = Volatile.Read(ref firstCalls);
        var duplicateBefore = Volatile.Read(ref duplicateCalls);
        await File.AppendAllTextAsync(firstPath, " again");
        await Until(() => Volatile.Read(ref duplicateCalls) > duplicateBefore);
        await Task.Delay(100);
        Assert.Equal(firstBefore, Volatile.Read(ref firstCalls));
        await File.AppendAllTextAsync(secondPath, " changed");
        await Until(() => Volatile.Read(ref otherCalls) > 0);
    }

    [Fact]
    public async Task Rename_delete_and_recreation_notify_the_affected_names()
    {
        using var dir = new TempDirectory();
        var oldPath = dir.File("old.md");
        var newPath = dir.File("new.md");
        await File.WriteAllTextAsync(oldPath, "content");
        using var oldMonitor = new FileChangeMonitor(oldPath, TimeSpan.FromMilliseconds(30));
        using var newMonitor = new FileChangeMonitor(newPath, TimeSpan.FromMilliseconds(30));
        var oldCalls = 0;
        var newCalls = 0;
        oldMonitor.Changed += (_, _) => Interlocked.Increment(ref oldCalls);
        newMonitor.Changed += (_, _) => Interlocked.Increment(ref newCalls);
        File.Move(oldPath, newPath);
        await Until(() => Volatile.Read(ref oldCalls) > 0 && Volatile.Read(ref newCalls) > 0);
        await Task.Delay(100);
        var beforeDelete = Volatile.Read(ref newCalls);
        File.Delete(newPath);
        await Until(() => Volatile.Read(ref newCalls) > beforeDelete);
        await Task.Delay(100);
        var beforeCreate = Volatile.Read(ref newCalls);
        await File.WriteAllTextAsync(newPath, "recreated");
        await Until(() => Volatile.Read(ref newCalls) > beforeCreate);
    }

    [Fact]
    public async Task Watcher_error_is_reported_and_schedules_checks_for_all_files()
    {
        using var dir = new TempDirectory();
        using var first = new FileChangeMonitor(dir.File("first.md"), TimeSpan.FromMilliseconds(10));
        using var second = new FileChangeMonitor(dir.File("second.md"), TimeSpan.FromMilliseconds(10));
        var expected = new IOException("Synthetic watcher failure");
        var firstError = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondError = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.MonitoringError += (_, e) => firstError.TrySetResult(e.GetException());
        second.MonitoringError += (_, e) => secondError.TrySetResult(e.GetException());
        first.Changed += (_, _) => firstChanged.TrySetResult();
        second.Changed += (_, _) => secondChanged.TrySetResult();
        first.SimulateWatcherError(expected);
        Assert.Same(expected, await firstError.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Same(expected, await secondError.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        await Task.WhenAll(firstChanged.Task, secondChanged.Task).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Two_thousand_tabs_share_one_directory_watcher_and_release_it_after_the_last_close()
    {
        using var dir = new TempDirectory();
        var monitors = Enumerable.Range(0, 2_000)
            .Select(index => new FileChangeMonitor(dir.File("note-" + index / 2 + ".md"))).ToArray();
        try
        {
            var shared = monitors[0].DirectoryWatchIdentity;
            Assert.All(monitors, monitor => Assert.Same(shared, monitor.DirectoryWatchIdentity));
            Assert.True(FileChangeMonitor.IsWatchingDirectory(dir.Path));
        }
        finally
        {
            foreach (var monitor in monitors) monitor.Dispose();
        }
        Assert.False(FileChangeMonitor.IsWatchingDirectory(dir.Path));
    }

    [Fact]
    public async Task Concurrent_subscription_churn_does_not_leave_directory_watchers_behind()
    {
        using var dir = new TempDirectory();
        await Task.WhenAll(Enumerable.Range(0, 12).Select(worker => Task.Run(() =>
        {
            for (var index = 0; index < 30; index++)
            {
                using var monitor = new FileChangeMonitor(dir.File($"note-{worker}-{index}.md"));
            }
        })));
        Assert.False(FileChangeMonitor.IsWatchingDirectory(dir.Path));
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && deadline.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(10);
        Assert.True(condition(), "The expected file-monitor notification did not arrive.");
    }
}
