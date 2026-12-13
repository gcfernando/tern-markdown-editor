using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Shell;
using Tern.Desktop.ViewModels;
using Tern.Workspaces;

namespace Tern.Desktop.Tests;

public sealed class RecentReferenceAvailabilityTests
{
    [AvaloniaFact]
    public async Task Slow_reference_check_keeps_typing_and_focused_row_usable()
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("slow.md", "saved");
        var tab = fixture.Shell.NewDocument("draft");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        fixture.Window.RecentReferenceProbe = (_, _, token) =>
        {
            entered.TrySetResult();
            release.Wait(token);
            return new(RecentReferenceAvailability.Available, DateTimeOffset.UtcNow);
        };
        try
        {
            fixture.Shell.Recent.AddFile(path);
            await fixture.Window.ShowNavAsync("Files");
            Pump(fixture);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var row = Assert.Single(fixture.Window.SideList.Items.OfType<SideRow>(), item => item.Path == path);
            Assert.Contains("Checking availability", row.Detail);
            Assert.False(row.CanRename);
            Assert.True(fixture.Window.EditorControl.TextArea.Focus());
            fixture.Window.EditorControl.CaretOffset = tab.CurrentText.Length;
            fixture.Window.KeyTextInput(" edited");
            Assert.Equal("draft edited", tab.CurrentText);

            var button = Assert.Single(fixture.Window.SideList.GetVisualDescendants().OfType<Button>(),
                item => ReferenceEquals(item.DataContext, row) && AutomationProperties.GetName(item) == "File reference actions");
            Assert.True(button.Focus());
            release.Set();
            await Until(fixture, () => row.ReferenceHint is { IsChecking: false, Invalidated: false, Result: not null });
            Assert.Same(row, Assert.Single(fixture.Window.SideList.Items.OfType<SideRow>(), item => item.Path == path));
            Assert.True(button.IsFocused);
            Assert.True(row.CanRename);
            Assert.Contains("Checked", row.Detail);
        }
        finally { release.Set(); }
    }

    [AvaloniaFact]
    public async Task Recent_hints_distinguish_missing_unreachable_and_online_only_without_losing_references()
    {
        using var fixture = new DesktopFixture();
        var available = Path.Combine(fixture.Docs, "available.md");
        var missing = Path.Combine(fixture.Docs, "missing.md");
        var unavailable = Path.Combine(fixture.Docs, "unreachable.md");
        var onlineOnly = Path.Combine(fixture.Docs, "cloud.md");
        fixture.Window.RecentReferenceProbe = (path, _, _) => new(
            path == missing ? RecentReferenceAvailability.Missing
                : path == unavailable ? RecentReferenceAvailability.Unreachable
                : path == onlineOnly ? RecentReferenceAvailability.OnlineOnly
                : RecentReferenceAvailability.Available,
            DateTimeOffset.UtcNow);
        foreach (var path in new[] { available, missing, unavailable, onlineOnly }) fixture.Shell.Recent.AddFile(path);
        await fixture.Window.ShowNavAsync("Recent");
        await Until(fixture, () => fixture.Window.SideList.Items.OfType<SideRow>().Count() == 4
            && fixture.Window.SideList.Items.OfType<SideRow>().All(row => row.ReferenceHint is { IsChecking: false, Invalidated: false, Result: not null }));
        var rows = fixture.Window.SideList.Items.OfType<SideRow>().ToDictionary(row => row.Path!);
        Assert.True(rows[available].CanRename);
        Assert.True(rows[missing].IsMissing);
        Assert.Contains("Missing", rows[missing].Title);
        Assert.False(rows[unavailable].IsMissing);
        Assert.Contains("Unavailable", rows[unavailable].Title);
        Assert.Contains("Online-only", rows[onlineOnly].Title);
        Assert.All(new[] { rows[missing], rows[unavailable], rows[onlineOnly] }, row =>
        {
            Assert.False(row.CanRename);
            Assert.True(row.CanRemoveReference);
            Assert.Contains("Checked", row.Detail);
        });
        Assert.Equal(4, fixture.Shell.Recent.Files.Count);
    }

    [AvaloniaFact]
    public async Task Real_reference_checks_read_workspace_name_and_report_missing_files()
    {
        using var fixture = new DesktopFixture();
        var workspace = Path.Combine(fixture.Docs, "Folder");
        Directory.CreateDirectory(workspace);
        WorkspaceDefinition.Create(workspace, "Named workspace");
        var file = await fixture.WriteAsync("present.md", "saved");
        var missing = Path.Combine(fixture.Docs, "missing.md");
        fixture.Shell.Recent.AddWorkspace(workspace);
        fixture.Shell.Recent.AddFile(file);
        fixture.Shell.Recent.AddFile(missing);
        await fixture.Window.ShowNavAsync("Recent");
        await Until(fixture, () => fixture.Window.SideList.Items.OfType<SideRow>().Count() == 3
            && fixture.Window.SideList.Items.OfType<SideRow>().All(row => row.ReferenceHint is { IsChecking: false, Invalidated: false, Result: not null }));
        var rows = fixture.Window.SideList.Items.OfType<SideRow>().ToDictionary(row => row.Path!);
        Assert.Equal("Named workspace", rows[workspace].Title);
        Assert.True(rows[file].CanRename);
        Assert.True(rows[missing].IsMissing);
        Assert.Contains("remove reference", rows[missing].Detail, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Checks_are_bounded_and_forgetting_a_queued_reference_prevents_its_probe()
    {
        using var fixture = new DesktopFixture();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var started = new System.Collections.Concurrent.ConcurrentBag<string>();
        var active = 0;
        var maximum = 0;
        fixture.Window.RecentReferenceProbe = (path, _, token) =>
        {
            started.Add(path);
            var now = Interlocked.Increment(ref active);
            int prior;
            do { prior = maximum; } while (now > prior && Interlocked.CompareExchange(ref maximum, now, prior) != prior);
            if (now == 2) entered.TrySetResult();
            try { release.Wait(token); }
            finally { Interlocked.Decrement(ref active); }
            return new(RecentReferenceAvailability.Available, DateTimeOffset.UtcNow);
        };
        try
        {
            foreach (var index in Enumerable.Range(0, 8))
                fixture.Shell.Recent.AddFile(Path.Combine(fixture.Docs, $"reference-{index}.md"));
            await fixture.Window.ShowNavAsync("Recent");
            Pump(fixture);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var queued = fixture.Window.SideList.Items.OfType<SideRow>().First(row => row.ReferenceHint?.IsQueued == true);
            Assert.True(fixture.Shell.Recent.Remove(RecentKind.File, queued.Path!));
            Pump(fixture);
            release.Set();
            await Until(fixture, () => fixture.Window.SideList.Items.OfType<SideRow>().Count() == 7
                && fixture.Window.SideList.Items.OfType<SideRow>().All(row => row.ReferenceHint is { IsChecking: false, Invalidated: false, Result: not null }));
            Assert.Equal(2, maximum);
            Assert.DoesNotContain(queued.Path, started);
            Assert.DoesNotContain(fixture.Window.SideList.Items.OfType<SideRow>(), row => row.Path == queued.Path);
        }
        finally { release.Set(); }
    }

    [AvaloniaFact]
    public async Task A_newer_reference_change_discards_the_in_flight_result()
    {
        using var fixture = new DesktopFixture();
        var path = Path.Combine(fixture.Docs, "changing.md");
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseFirst = new ManualResetEventSlim();
        using var releaseSecond = new ManualResetEventSlim();
        var calls = 0;
        fixture.Window.RecentReferenceProbe = (_, _, token) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                firstEntered.TrySetResult();
                releaseFirst.Wait(token);
                return new(RecentReferenceAvailability.Missing, DateTimeOffset.UtcNow);
            }
            secondEntered.TrySetResult();
            releaseSecond.Wait(token);
            return new(RecentReferenceAvailability.Available, DateTimeOffset.UtcNow);
        };
        try
        {
            fixture.Shell.Recent.AddFile(path);
            await fixture.Window.ShowNavAsync("Recent");
            Pump(fixture);
            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var hint = Assert.Single(fixture.Window.SideList.Items.OfType<SideRow>()).ReferenceHint!;
            fixture.Shell.Recent.AddFile(path);
            Pump(fixture);
            Assert.True(hint.Invalidated);
            releaseFirst.Set();
            await Until(fixture, () => secondEntered.Task.IsCompleted);
            Assert.Null(hint.Result);
            Assert.True(hint.IsChecking);
            releaseSecond.Set();
            var row = await fixture.WaitForReferenceAsync(path);
            Assert.Same(hint, row.ReferenceHint);
            Assert.False(row.IsMissing);
            Assert.True(row.CanRename);
            Assert.True(calls >= 2);
        }
        finally { releaseFirst.Set(); releaseSecond.Set(); }
    }

    [AvaloniaFact]
    public async Task Recycling_revalidates_the_file_instead_of_trusting_a_cached_available_hint()
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("removed-after-check.md", "saved");
        fixture.Shell.Recent.AddFile(path);
        await fixture.Window.ShowNavAsync("Recent");
        var row = await fixture.WaitForReferenceAsync(path);
        Assert.True(row.CanRename);
        File.Delete(path);
        var recycle = new CountingRecycle();
        fixture.Window.LibraryDeletionFactory = () => recycle;
        var container = Assert.IsType<ListBoxItem>(fixture.Window.SideList.ContainerFromItem(row));
        container.Focus();
        container.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Delete });
        await Until(fixture, () => fixture.Shell.StatusSeverity == StatusSeverity.Error);
        Assert.Equal(0, recycle.Calls);
        Assert.Equal(0, fixture.Dialogs.DeletePrompts);
        Assert.Contains(fixture.Shell.Recent.Files, entry => entry.Path == path);
    }

    [AvaloniaFact]
    public async Task Closing_the_window_cancels_active_reference_checks()
    {
        using var fixture = new DesktopFixture();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Window.RecentReferenceProbe = (_, _, token) =>
        {
            entered.TrySetResult();
            try { token.WaitHandle.WaitOne(); token.ThrowIfCancellationRequested(); }
            catch (OperationCanceledException) { canceled.TrySetResult(); throw; }
            throw new InvalidOperationException("The check should have been canceled.");
        };
        fixture.Shell.Recent.AddFile(Path.Combine(fixture.Docs, "blocked.md"));
        await fixture.Window.ShowNavAsync("Recent");
        Pump(fixture);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        fixture.Window.Dispose();
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    private static async Task Until(DesktopFixture fixture, Func<bool> condition)
    {
        for (var attempt = 0; attempt < 300; attempt++)
        {
            Pump(fixture);
            if (condition()) return;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.True(condition());
    }

    private static void Pump(DesktopFixture fixture)
    {
        Dispatcher.UIThread.RunJobs();
        fixture.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class CountingRecycle : ILocalFileDeletion
    {
        public int Calls { get; private set; }
        public Task MoveToRecycleBinAsync(string path) { Calls++; return Task.CompletedTask; }
    }
}
