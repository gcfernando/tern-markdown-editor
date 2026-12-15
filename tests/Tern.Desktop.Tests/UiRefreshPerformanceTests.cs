using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Tern.App.Commands;
using Tern.App.Documents;
using Tern.App.Shell;
using Tern.Desktop.ViewModels;
using Tern.Desktop.Views;
using Tern.Filesystem;
using Tern.Workspaces;

namespace Tern.Desktop.Tests;

public sealed class UiRefreshPerformanceTests(ITestOutputHelper output)
{
    [AvaloniaFact]
    public async Task Typing_and_caret_bursts_refresh_only_affected_state_and_keep_protection_current()
    {
        using var fixture = new DesktopFixture();
        for (var index = 0; index < 120; index++)
            await fixture.WriteAsync($"note{index:000}.md", "# Note\nSome text\n");
        var path = Path.Combine(fixture.Docs, "note000.md");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        Pump(fixture);
        var row = Assert.Single(fixture.Window.FileTree.Items.OfType<TreeRow>()
            .SelectMany(root => root.Flatten()), item => WorkspacePaths.PathsEqual(item.FullPath, path));
        var counts = new Dictionary<MainWindow.UiRefreshMetric, int>();
        fixture.Window.ObserveUiRefresh = metric => counts[metric] = counts.GetValueOrDefault(metric) + 1;

        for (var index = 0; index < 5; index++)
            fixture.Window.Editor.Document.Insert(fixture.Window.Editor.Document.TextLength, "x");
        Assert.True(tab.IsDirty);
        Assert.True(row.IsDirty);
        Assert.Contains("unsaved", fixture.Window.StatusSaved.Text, StringComparison.OrdinalIgnoreCase);
        Pump(fixture);
        output.WriteLine("typing: " + Describe(counts));
        Assert.InRange(counts.GetValueOrDefault(MainWindow.UiRefreshMetric.TreeRow), 1, 2);
        Assert.InRange(counts.GetValueOrDefault(MainWindow.UiRefreshMetric.Chrome), 1, 2);
        Assert.InRange(counts.GetValueOrDefault(MainWindow.UiRefreshMetric.CommandAvailability), 1, 3);
        Assert.InRange(counts.GetValueOrDefault(MainWindow.UiRefreshMetric.Status), 1, 3);
        Assert.True(fixture.Window.CanRunCommand(CommandIds.Save));
        Assert.Contains("unsaved", fixture.Window.StatusSaved.Text, StringComparison.OrdinalIgnoreCase);

        counts.Clear();
        fixture.Window.Editor.Select(2, 4);
        for (var offset = 3; offset < 8; offset++)
            fixture.Window.Editor.CaretOffset = offset;
        Pump(fixture);
        output.WriteLine("caret: " + Describe(counts));
        Assert.Equal(0, counts.GetValueOrDefault(MainWindow.UiRefreshMetric.Chrome));
        Assert.Equal(0, counts.GetValueOrDefault(MainWindow.UiRefreshMetric.CommandAvailability));
        Assert.Equal(0, counts.GetValueOrDefault(MainWindow.UiRefreshMetric.TreeRow));
        Assert.Equal(0, counts.GetValueOrDefault(MainWindow.UiRefreshMetric.Status));
        Assert.Contains("Ln", fixture.Window.StatusPosition.Text);

        fixture.Window.Editor.Select(2, 4);
        var selection = (fixture.Window.Editor.SelectionStart, fixture.Window.Editor.SelectionLength);
        counts.Clear();
        fixture.Shell.SetStatus("First notification", StatusSeverity.Info);
        fixture.Shell.SetStatus("Second notification", StatusSeverity.Warning);
        Pump(fixture);
        Assert.Contains("warnings", Avalonia.Automation.AutomationProperties.GetName(fixture.Window.ActivityButton));
        Assert.Equal(selection, (fixture.Window.Editor.SelectionStart, fixture.Window.Editor.SelectionLength));
        output.WriteLine("notifications: " + Describe(counts));
        Assert.Equal(0, counts.GetValueOrDefault(MainWindow.UiRefreshMetric.CommandAvailability));

        counts.Clear();
        Assert.True(await fixture.Shell.SaveTabAsync(tab));
        Pump(fixture);
        output.WriteLine("save: " + Describe(counts));
        Assert.InRange(counts.GetValueOrDefault(MainWindow.UiRefreshMetric.TreeRow), 1, 2);
        Assert.InRange(counts.GetValueOrDefault(MainWindow.UiRefreshMetric.Chrome), 1, 2);
        Assert.InRange(counts.GetValueOrDefault(MainWindow.UiRefreshMetric.CommandAvailability), 1, 4);
        Assert.InRange(counts.GetValueOrDefault(MainWindow.UiRefreshMetric.Status), 1, 5);
        Assert.False(tab.IsDirty);
        Assert.False(row.IsDirty);
        Assert.False(fixture.Window.CanRunCommand(CommandIds.Save));
        Assert.DoesNotContain("unsaved", fixture.Window.StatusSaved.Text, StringComparison.OrdinalIgnoreCase);
        fixture.Window.ObserveUiRefresh = null;
    }

    [AvaloniaFact]
    public void Rapid_busy_and_workspace_changes_coalesce_into_one_command_refresh()
    {
        using var fixture = new DesktopFixture();
        Pump(fixture);
        var commands = 0;
        fixture.Window.ObserveUiRefresh = metric =>
        {
            if (metric == MainWindow.UiRefreshMetric.CommandAvailability) commands++;
        };
        var raise = typeof(Tern.App.Shell.ShellViewModel).GetMethod("OnPropertyChanged",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public,
            null, [typeof(string)], null)!;
        for (var index = 0; index < 50; index++)
        {
            raise.Invoke(fixture.Shell, [nameof(Tern.App.Shell.ShellViewModel.IsBusy)]);
            raise.Invoke(fixture.Shell, [nameof(Tern.App.Shell.ShellViewModel.HasWorkspace)]);
        }
        Assert.Equal(0, commands);
        Pump(fixture);
        Assert.Equal(1, commands);
        fixture.Window.ObserveUiRefresh = null;
    }

    [AvaloniaFact]
    public async Task Hidden_inspector_refreshes_on_reveal_and_nonactive_edits_update_save_all()
    {
        using var fixture = new DesktopFixture();
        var firstPath = await fixture.WriteAsync("first.md", "# First\n");
        var secondPath = await fixture.WriteAsync("second.md", "# Second\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var first = (await fixture.Shell.OpenFileAsync(firstPath))!;
        var second = (await fixture.Shell.OpenFileAsync(secondPath))!;
        Pump(fixture);
        var host = Assert.IsAssignableFrom<Panel>(fixture.Window.Content);
        var saveAll = new Button { Tag = CommandIds.SaveAll };
        host.Children.Add(saveAll);
        Assert.False(saveAll.IsEnabled);

        await fixture.Window.RunCommandAsync(CommandIds.ToggleRightPanel);
        Assert.False(fixture.Window.RightPanel.IsVisible);
        var inspectorBuilds = 0;
        fixture.Window.ObserveUiRefresh = metric =>
        {
            if (metric == MainWindow.UiRefreshMetric.Inspector) inspectorBuilds++;
        };
        first.ApplyEdits([new Tern.Domain.Text.TextEdit(0, 0, "Other edit\n")]);
        Pump(fixture);
        Assert.True(first.IsDirty);
        Assert.True(saveAll.IsEnabled);
        Assert.Same(second, fixture.Shell.ActiveTab);

        fixture.Window.Editor.Document.Insert(0, "# New heading\n");
        for (var attempt = 0; attempt < 200 && second.AnalysisRevision != second.Session.Revision; attempt++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.Equal(second.Session.Revision, second.AnalysisRevision);
        Assert.Equal(0, inspectorBuilds);
        await fixture.Window.RunCommandAsync(CommandIds.ToggleRightPanel);
        Assert.True(fixture.Window.RightPanel.IsVisible);
        Assert.True(inspectorBuilds > 0);
        Assert.Contains(fixture.Window.OutlineList.Items.OfType<OutlineRow>(),
            item => item.Text == "New heading");
        fixture.Window.ObserveUiRefresh = null;
    }

    [AvaloniaFact]
    public async Task Duplicate_tabs_and_rebuilt_tree_keep_dirty_changed_and_active_markers_correct()
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("shared.md", "# Shared\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var first = (await fixture.Shell.OpenFileAsync(path))!;
        var second = (await fixture.Shell.OpenFileAsync(path, duplicateBehavior: DuplicateOpenBehavior.NewTab))!;
        Pump(fixture);
        TreeRow Row(string file) => Assert.Single(fixture.Window.FileTree.Items.OfType<TreeRow>()
            .SelectMany(root => root.Flatten()), item => WorkspacePaths.PathsEqual(item.FullPath, file));
        var row = Row(path);
        Assert.True(row.IsOpen);
        Assert.True(row.IsActive);
        first.ApplyEdits([new Tern.Domain.Text.TextEdit(0, 0, "First\n")]);
        Assert.True(row.IsDirty);
        second.Conflict = new ConflictState(ConflictKind.ModifiedOnDisk, null);
        Assert.True(row.IsChangedOnDisk);
        Assert.Equal("Changed on disk", fixture.Window.StatusSaved.Text);
        second.Conflict = null;
        Assert.False(row.IsChangedOnDisk);
        fixture.Shell.ActiveTab = first;
        Assert.True(await fixture.Shell.SaveTabAsync(first));
        Pump(fixture);
        Assert.False(row.IsDirty);

        first.ApplyEdits([new Tern.Domain.Text.TextEdit(0, 0, "Still unsaved\n")]);
        Assert.True(await fixture.Shell.RenameDocumentAsync(first, "renamed.md"));
        await fixture.Shell.Workspace!.RescanTreeAsync();
        fixture.Window.RefreshLibraryContents();
        Pump(fixture);
        var renamed = Row(Path.Combine(fixture.Docs, "renamed.md"));
        Assert.True(renamed.IsOpen);
        Assert.True(renamed.IsActive);
        Assert.True(renamed.IsDirty);
        Assert.True(first.IsDirty);
        Assert.StartsWith("Still unsaved", first.CurrentText);
    }

    private static string Describe(Dictionary<MainWindow.UiRefreshMetric, int> counts) =>
        string.Join(", ", Enum.GetValues<MainWindow.UiRefreshMetric>().Select(metric => $"{metric}={counts.GetValueOrDefault(metric)}"));

    private static void Pump(DesktopFixture fixture)
    {
        Dispatcher.UIThread.RunJobs();
        fixture.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }
}
