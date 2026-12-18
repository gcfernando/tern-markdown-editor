using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Tern.App.Shell;
using Tern.Domain.Text;
using Tern.Filesystem;

namespace Tern.Desktop.Tests;

public sealed class FileMonitorWorkflowTests
{
    [AvaloniaFact]
    public async Task Shared_watchers_reload_clean_tabs_and_protect_dirty_duplicate_tabs()
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("watched.md", "Original\n");
        var clean = (await fixture.Shell.OpenFileAsync(path))!;
        var dirty = (await fixture.Shell.OpenFileAsync(path, duplicateBehavior: DuplicateOpenBehavior.NewTab))!;
        dirty.ApplyEdits([TextEdit.Insert(0, "My edit\n")]);
        await File.WriteAllTextAsync(path, "Outside change\n");
        await Until(() => clean.CurrentText == "Outside change\n" && dirty.IsChangedOnDisk);
        Assert.Equal("My edit\nOriginal\n", dirty.CurrentText);
        Assert.True(dirty.IsDirty);
        Assert.Equal("Outside change\n", await File.ReadAllTextAsync(path));
        Assert.Contains(fixture.Shell.Activities.Items, item => item.Severity == ActivitySeverity.Neutral
            && item.Phase.Contains("was updated because the file changed on disk", StringComparison.Ordinal));
        Assert.Contains(fixture.Shell.Activities.Items, item => item.Severity == ActivitySeverity.Warning
            && item.Phase.Contains("changed on disk", StringComparison.Ordinal) && item.Phase.Contains("Session activity", StringComparison.Ordinal));
        Assert.True(FileChangeMonitor.IsWatchingDirectory(fixture.Docs));

        fixture.Dialogs.SaveChoice = SaveChoice.Discard;
        Assert.True(await fixture.Shell.CloseTabAsync(dirty));
        Assert.True(FileChangeMonitor.IsWatchingDirectory(fixture.Docs));
        Assert.True(await fixture.Shell.CloseTabAsync(clean));
        Assert.False(FileChangeMonitor.IsWatchingDirectory(fixture.Docs));
    }

    [AvaloniaFact]
    public async Task Watcher_failure_is_visible_and_triggers_an_external_change_check()
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("watcher-error.md", "Original\n");
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        tab.ApplyEdits([TextEdit.Insert(0, "My edit\n")]);
        using var trigger = new FileChangeMonitor(path);
        await File.WriteAllTextAsync(path, "Outside change\n");
        trigger.SimulateWatcherError(new IOException("Synthetic monitor error"));
        await Until(() => tab.IsChangedOnDisk && fixture.Shell.Activities.Items.Any(item =>
            item.Phase.Contains("File monitoring reported a problem", StringComparison.Ordinal)));
        Assert.Equal("My edit\nOriginal\n", tab.CurrentText);
        Assert.Equal("Outside change\n", await File.ReadAllTextAsync(path));
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && deadline.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Assert.True(condition(), "The expected file-monitor workflow did not finish.");
    }
}
