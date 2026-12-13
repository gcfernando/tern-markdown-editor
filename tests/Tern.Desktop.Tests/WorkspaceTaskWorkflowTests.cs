using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Shell;
using Tern.Desktop.ViewModels;
using Tern.Desktop.Views;
using Tern.Domain.Text;
using Tern.Workspaces;

namespace Tern.Desktop.Tests;

public sealed class WorkspaceTaskWorkflowTests
{
    [AvaloniaFact]
    public async Task Dirty_duplicate_wins_and_deleted_draft_remains_editable_without_recreating_the_file()
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("tasks.md", "- [ ] disk\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        var first = (await fixture.Shell.OpenFileAsync(path))!;
        var second = (await fixture.Shell.OpenFileAsync(path, duplicateBehavior: DuplicateOpenBehavior.NewTab))!;
        first.ApplyEdits([new TextEdit(0, first.CurrentText.Length, "- [ ] first draft\n")]);
        Assert.Same(second, fixture.Shell.ActiveTab);
        await fixture.Window.ShowNavAsync("Tasks");
        await Until(() => TaskRows(fixture).Any(row => row.Title.Contains("first draft", StringComparison.Ordinal)));
        Assert.DoesNotContain(TaskRows(fixture), row => row.Title.Contains("disk", StringComparison.Ordinal));

        second.ApplyEdits([new TextEdit(0, second.CurrentText.Length, "- [ ] second draft\n")]);
        await Until(() => TaskRows(fixture).Any(row => row.Title.Contains("second draft", StringComparison.Ordinal)));
        fixture.Shell.ActiveTab = first;
        await Until(() => TaskRows(fixture).Any(row => row.Title.Contains("first draft", StringComparison.Ordinal)));

        File.Delete(path);
        await workspace.RescanTreeAsync();
        await fixture.Window.ShowNavAsync("Tasks");
        await Until(() => !workspace.Snapshot.Files.Any(file => WorkspacePaths.PathsEqual(file.FullPath, path))
            && TaskRows(fixture).Any(row => row.Title.Contains("first draft", StringComparison.Ordinal)));
        var task = Assert.Single(TaskRows(fixture), row => row.Title.Contains("first draft", StringComparison.Ordinal)).Task!;
        Assert.True(await fixture.Window.ToggleWorkspaceTaskAsync(task));
        Assert.Contains("[x] first draft", first.CurrentText);
        Assert.Contains("[ ] second draft", second.CurrentText);
        Assert.False(File.Exists(path));
    }

    [AvaloniaFact]
    public async Task Editing_during_a_blocked_scan_never_publishes_the_old_buffer()
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("editing.md", "- [ ] before\n");
        var other = await fixture.WriteAsync("other.md", "- [ ] other\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        var workspace = fixture.Shell.Workspace!;
        workspace.Tasks.Invalidate(new WorkspaceChangeSet([], true));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        workspace.Tasks.BeforeDiskRead = async (candidate, token) =>
        {
            if (WorkspacePaths.PathsEqual(candidate, other) && Interlocked.Increment(ref attempts) == 1)
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
        };
        var opening = fixture.Window.ShowNavAsync("Tasks");
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        tab.ApplyEdits([new TextEdit(0, tab.CurrentText.Length, "- [ ] after\n")]);
        await opening.WaitAsync(TimeSpan.FromSeconds(10));
        await Until(() => TaskRows(fixture).Any(row => row.Title.Contains("after", StringComparison.Ordinal)));
        Assert.DoesNotContain(TaskRows(fixture), row => row.Title.Contains("before", StringComparison.Ordinal));
        Assert.Contains(TaskRows(fixture), row => row.Title.Contains("other", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Applying_workspace_exclusions_updates_the_visible_tasks_and_keeps_the_open_draft()
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("private.md", "- [ ] disk private\n");
        await fixture.WriteAsync("keep.md", "- [ ] keep visible\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        tab.ApplyEdits([new TextEdit(0, tab.CurrentText.Length, "- [ ] unsaved private\n")]);
        await fixture.Window.ShowNavAsync("Tasks");
        await Until(() => TaskRows(fixture).Any(row => row.Title.Contains("unsaved private", StringComparison.Ordinal)));

        var opening = fixture.Window.RunCommandAsync(CommandIds.Settings);
        await Until(() => fixture.Window.OwnedWindows.OfType<SettingsWindow>().Any());
        var dialog = Assert.Single(fixture.Window.OwnedWindows.OfType<SettingsWindow>());
        var search = dialog.GetVisualDescendants().OfType<TextBox>()
            .Single(control => AutomationProperties.GetName(control) == "Find a setting");
        search.Text = "Workspace exclusion patterns";
        await Until(() => dialog.GetVisualDescendants().OfType<TextBox>()
            .Any(control => AutomationProperties.GetName(control) == "Workspace exclusion patterns" && control.IsEffectivelyVisible));
        var exclusions = dialog.GetVisualDescendants().OfType<TextBox>()
            .Single(control => AutomationProperties.GetName(control) == "Workspace exclusion patterns");
        exclusions.Text = "private.md";
        dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Apply"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        await Until(() => workspace.PolicyBlockReason is null
            && !workspace.Snapshot.Files.Any(file => WorkspacePaths.PathsEqual(file.FullPath, path))
            && TaskRows(fixture).Any(row => row.Title.Contains("keep visible", StringComparison.Ordinal))
            && TaskRows(fixture).All(row => !row.Title.Contains("unsaved private", StringComparison.Ordinal)));
        Assert.Empty(workspace.Search("unsaved").Hits);
        Assert.True(tab.IsDirty);
        Assert.Equal("- [ ] unsaved private\n", tab.CurrentText);
        Assert.Equal("- [ ] disk private\n", await File.ReadAllTextAsync(path));
        await opening.WaitAsync(TimeSpan.FromSeconds(15));
    }

    [AvaloniaFact]
    public async Task Unreadable_exclusions_show_an_actionable_tasks_error_instead_of_stale_tasks()
    {
        using var fixture = new DesktopFixture();
        await fixture.WriteAsync("private.md", "- [ ] secret task\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        await fixture.Window.ShowNavAsync("Tasks");
        await Until(() => TaskRows(fixture).Any(row => row.Title.Contains("secret task", StringComparison.Ordinal)));
        var ignore = Path.Combine(fixture.Docs, WorkspaceScanOptions.IgnoreFileName);
        using (var locked = new FileStream(ignore, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            await locked.WriteAsync(System.Text.Encoding.UTF8.GetBytes("private.md\n"));
            await locked.FlushAsync();
            await Until(() => workspace.PolicyBlockReason?.Contains("unavailable", StringComparison.OrdinalIgnoreCase) == true
                && fixture.Window.FindControl<TextBlock>("TaskScopeCount")!.Text?.Contains("unavailable", StringComparison.OrdinalIgnoreCase) == true);
            Assert.Empty(TaskRows(fixture));
            Assert.NotNull(workspace.Search("secret").Error);
        }
        workspace.RequestRescan();
        await Until(() => workspace.PolicyBlockReason is null && workspace.IsContentReady);
        Assert.Empty(workspace.Search("secret").Hits);
    }

    private static SideRow[] TaskRows(DesktopFixture fixture) =>
        fixture.Window.FindControl<ListBox>("SideList")!.Items.OfType<SideRow>().Where(row => row.IsTask).ToArray();

    private static async Task Until(Func<bool> condition)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(15))
        {
            await Task.Delay(20);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(condition(), "The task view did not reach the expected current state.");
    }
}
