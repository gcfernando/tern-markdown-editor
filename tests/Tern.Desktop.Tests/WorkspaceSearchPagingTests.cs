using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.Desktop.ViewModels;
using Tern.Desktop.Views;
using Tern.Search;
using Tern.Workspaces;

namespace Tern.Desktop.Tests;

public sealed class WorkspaceSearchPagingTests
{
    [AvaloniaTheory]
    [InlineData(39)]
    [InlineData(40)]
    [InlineData(41)]
    [InlineData(49)]
    [InlineData(50)]
    [InlineData(51)]
    [InlineData(121)]
    public async Task Picker_and_sidebar_expose_every_page_without_duplicates(int count)
    {
        using var fixture = new DesktopFixture();
        await CreateDocuments(fixture, count);
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        await fixture.Window.RunCommandAsync(CommandIds.FindInWorkspace);
        var picker = fixture.Window.Picker!;
        picker.Input.Text = "shared";
        await WaitForCurrentQuery(fixture, picker);

        var pickerStatus = Find<TextBlock>(picker, "Search page status");
        var pickerNext = Find<Button>(picker, "Next search results");
        var pickerPrevious = Find<Button>(picker, "Previous search results");
        Assert.Equal(count > 40, pickerNext.IsEnabled);
        Assert.False(pickerPrevious.IsEnabled);
        Assert.Contains(count > 40 ? "Showing first 40; more matches available" : $"Showing all {count} match", pickerStatus.Text);
        var pickerPaths = new List<string>();
        while (true)
        {
            pickerPaths.AddRange(picker.Results.Items.OfType<PickerItem>().Select(item => Assert.IsType<SearchHit>(item.Payload).Path));
            if (!pickerNext.IsEnabled) break;
            Click(pickerNext);
            await picker.QueryWork;
            Pump(fixture);
        }
        Assert.Equal(count, pickerPaths.Count);
        Assert.Equal(count, pickerPaths.Distinct(WorkspacePaths.Comparer).Count());
        if (count > 40)
        {
            Assert.True(pickerPrevious.IsEnabled);
            Click(pickerPrevious);
            await picker.QueryWork;
            Assert.NotEmpty(picker.Results.Items);
        }

        fixture.Window.HideOverlay();
        fixture.Window.ShowSearchResults("shared");
        await WaitForSidebar(fixture);
        var sidebar = fixture.Window.FindControl<ListBox>("SideList")!;
        var sidebarStatus = fixture.Window.FindControl<TextBlock>("SearchPageStatus")!;
        var sidebarNext = fixture.Window.FindControl<Button>("SearchNextPage")!;
        var sidebarPrevious = fixture.Window.FindControl<Button>("SearchPreviousPage")!;
        Assert.Equal(count > 50, sidebarNext.IsEnabled);
        Assert.False(sidebarPrevious.IsEnabled);
        Assert.Contains(count > 50 ? "Showing first 50; more matches available" : $"Showing all {count} match", sidebarStatus.Text);
        var sidebarPaths = new List<string>();
        while (true)
        {
            sidebarPaths.AddRange(sidebar.Items.OfType<SideRow>().Select(row => Assert.IsType<string>(row.Path)));
            if (!sidebarNext.IsEnabled) break;
            Click(sidebarNext);
            await WaitForSidebar(fixture);
        }
        Assert.Equal(count, sidebarPaths.Count);
        Assert.Equal(count, sidebarPaths.Distinct(WorkspacePaths.Comparer).Count());
        Assert.Equal(pickerPaths, sidebarPaths);
        if (count > 50)
        {
            Assert.True(sidebarPrevious.IsEnabled);
            Click(sidebarPrevious);
            await WaitForSidebar(fixture);
            Assert.NotEmpty(sidebar.Items);
        }
    }

    [AvaloniaFact]
    public async Task Changed_unsaved_content_restarts_paging_instead_of_mixing_revisions()
    {
        using var fixture = new DesktopFixture();
        await CreateDocuments(fixture, 52);
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        await fixture.Window.RunCommandAsync(CommandIds.FindInWorkspace);
        var picker = fixture.Window.Picker!;
        picker.Input.Text = "shared";
        await WaitForCurrentQuery(fixture, picker);
        var firstPath = Assert.IsType<SearchHit>(Assert.IsType<PickerItem>(picker.Results.Items[0]).Payload).Path;
        fixture.Shell.Workspace!.SetUnsavedText(firstPath, "different unsaved content");
        Click(Find<Button>(picker, "Next search results"));
        await picker.QueryWork;
        Pump(fixture);
        Assert.Contains("changed", Find<TextBlock>(picker, "Search page status").Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(picker.Results.Items.OfType<PickerItem>(),
            item => WorkspacePaths.PathsEqual(Assert.IsType<SearchHit>(item.Payload).Path, firstPath));

        fixture.Window.HideOverlay();
        fixture.Window.ShowSearchResults("shared");
        await WaitForSidebar(fixture);
        var sidebar = fixture.Window.FindControl<ListBox>("SideList")!;
        var changedPath = Assert.IsType<string>(Assert.IsType<SideRow>(sidebar.Items[0]).Path);
        fixture.Shell.Workspace.SetUnsavedText(changedPath, "another unsaved change");
        Click(fixture.Window.FindControl<Button>("SearchNextPage")!);
        await WaitForSidebar(fixture);
        Assert.Contains("changed", fixture.Window.FindControl<TextBlock>("SearchPageStatus")!.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(sidebar.Items.OfType<SideRow>(), row => row.Path is not null && WorkspacePaths.PathsEqual(row.Path, changedPath));
    }

    [AvaloniaFact]
    public async Task Asynchronous_page_and_new_query_keep_previous_rows_inert_until_the_latest_result_arrives()
    {
        using var fixture = new DesktopFixture();
        await CreateDocuments(fixture, 51);
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        fixture.Shell.Workspace!.SetUnsavedText(Path.Combine(fixture.Docs, "n000.md"), "shared unsaved marker");
        Assert.Equal(51, fixture.Shell.Workspace.Search("shared", 51).Hits.Count);
        await fixture.Window.RunCommandAsync(CommandIds.FindInWorkspace);
        var picker = fixture.Window.Picker!;
        picker.Input.Text = "shared";
        await WaitForCurrentQuery(fixture, picker);
        Assert.Equal(PickerPresentationState.Results, picker.State);
        Assert.Equal(40, picker.Results.ItemCount);
        var next = Find<Button>(picker, "Next search results");
        Click(next);
        var oldPageWork = picker.QueryWork;
        Assert.Equal(PickerPresentationState.Searching, picker.State);
        Assert.Equal(40, picker.Results.ItemCount);
        Assert.False(picker.Results.IsEnabled);
        Assert.False(next.IsEnabled);
        picker.Input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Assert.True(fixture.Window.IsOverlayOpen);

        picker.Input.Text = "notpresent";
        await WaitForCurrentQuery(fixture, picker);
        await oldPageWork;
        Assert.Equal(PickerPresentationState.NoResults, picker.State);
        Assert.Equal(0, picker.Results.ItemCount);
    }

    [AvaloniaFact]
    public async Task Switching_workspace_invalidates_the_picker_and_resets_the_sidebar_page()
    {
        using var fixture = new DesktopFixture();
        var first = Path.Combine(fixture.Docs, "First");
        var second = Path.Combine(fixture.Docs, "Second");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        WorkspaceDefinition.Create(first, "First");
        WorkspaceDefinition.Create(second, "Second");
        for (var i = 0; i < 51; i++) await fixture.WriteAsync($"First\\n{i:000}.md", "shared marker");
        await fixture.WriteAsync("Second\\only.md", "shared second workspace");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(first));
        fixture.Window.ShowSearchResults("shared");
        await WaitForSidebar(fixture);
        Click(fixture.Window.FindControl<Button>("SearchNextPage")!);
        await WaitForSidebar(fixture);
        Assert.Single(fixture.Window.SideList.Items);
        await fixture.Window.RunCommandAsync(CommandIds.FindInWorkspace);
        var picker = fixture.Window.Picker!;
        picker.Input.Text = "shared";
        await WaitForCurrentQuery(fixture, picker);
        Assert.NotEmpty(picker.Results.Items);

        Assert.True(await fixture.Shell.OpenWorkspaceAsync(second));
        Assert.Equal(PickerPresentationState.Error, picker.State);
        Assert.Equal(0, picker.Results.ItemCount);
        fixture.Window.ShowSearchResults("shared");
        await WaitForSidebar(fixture);
        var only = Assert.Single(fixture.Window.SideList.Items.OfType<SideRow>());
        Assert.True(WorkspacePaths.PathsEqual(Path.Combine(second, "only.md"), only.Path!));
        Assert.False(fixture.Window.FindControl<Button>("SearchPreviousPage")!.IsEnabled);
    }

    [AvaloniaFact]
    public async Task Paging_failure_is_reported_in_both_surfaces()
    {
        using var fixture = new DesktopFixture();
        await CreateDocuments(fixture, 51);
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        await fixture.Window.RunCommandAsync(CommandIds.FindInWorkspace);
        var picker = fixture.Window.Picker!;
        picker.Input.Text = "shared";
        await picker.QueryWork;
        fixture.Window.ShowSearchResults("shared");
        await WaitForSidebar(fixture);
        var database = Path.Combine(fixture.Shell.Paths.IndexDirectory,
            Tern.App.Shell.WorkspaceSession.IndexFileName(fixture.Docs));
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE fts";
            command.ExecuteNonQuery();
        }
        Click(Find<Button>(picker, "Next search results"));
        await picker.QueryWork;
        Assert.Equal(PickerPresentationState.Error, picker.State);
        Assert.Contains("could not be read", Find<TextBlock>(picker, "Search result status").Text);
        Click(fixture.Window.FindControl<Button>("SearchNextPage")!);
        await WaitForSidebar(fixture);
        Assert.Contains("could not be read", fixture.Window.FindControl<TextBlock>("SearchPageStatus")!.Text);
        Assert.False(fixture.Window.FindControl<Button>("SearchNextPage")!.IsEnabled);
    }

    [AvaloniaFact]
    public async Task Slow_sidebar_search_keeps_ui_responsive_and_never_opens_or_publishes_stale_rows()
    {
        using var fixture = new DesktopFixture();
        await fixture.WriteAsync("old.md", "oldword");
        await fixture.WriteAsync("new.md", "newword");
        await fixture.WriteAsync("final.md", "finalword");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var tab = fixture.Shell.NewDocument("draft");
        fixture.Window.ShowSearchResults("oldword");
        await WaitForSidebar(fixture);
        Assert.Single(fixture.Window.SideList.Items);

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var workspace = fixture.Shell.Workspace!;
        workspace.SearchExecutionHook = async _ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.TrySetResult();
                await release.Task;
            }
        };
        try
        {
            fixture.Window.ShowSearchResults("newword");
            var oldWork = fixture.Window.SidebarSearchWork;
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(fixture.Window.SideList.IsEnabled);
            Assert.Single(fixture.Window.SideList.Items);
            Assert.Contains("previous results", fixture.Window.FindControl<TextBlock>("SearchPageStatus")!.Text);
            fixture.Window.SideList.SelectedIndex = 0;
            Assert.Same(tab, fixture.Shell.ActiveTab);
            fixture.Window.EditorControl.CaretOffset = tab.CurrentText.Length;
            Assert.True(fixture.Window.EditorControl.TextArea.Focus());
            fixture.Window.KeyTextInput(" edited");
            Assert.Equal("draft edited", tab.CurrentText);

            fixture.Window.ShowSearchResults("finalword");
            release.TrySetResult();
            await WaitForSidebar(fixture);
            await oldWork;
            var row = Assert.Single(fixture.Window.SideList.Items.OfType<SideRow>());
            Assert.True(WorkspacePaths.PathsEqual(Path.Combine(fixture.Docs, "final.md"), row.Path!));
            Assert.True(fixture.Window.SideList.IsEnabled);
        }
        finally
        {
            release.TrySetResult();
            workspace.SearchExecutionHook = null;
        }
    }

    [AvaloniaFact]
    public async Task Small_workspace_picker_runs_slow_search_off_the_ui_thread_and_discards_old_queries()
    {
        using var fixture = new DesktopFixture();
        await fixture.WriteAsync("first.md", "firstword");
        await fixture.WriteAsync("second.md", "secondword");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var tab = fixture.Shell.NewDocument("draft");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var workspace = fixture.Shell.Workspace!;
        workspace.SearchExecutionHook = async _ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.TrySetResult();
                await release.Task;
            }
        };
        try
        {
            await fixture.Window.RunCommandAsync(CommandIds.FindInWorkspace);
            var picker = fixture.Window.Picker!;
            picker.Input.Text = "firstword";
            var oldWork = picker.QueryWork;
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(PickerPresentationState.Searching, picker.State);
            Assert.Same(tab, fixture.Shell.ActiveTab);
            Assert.True(picker.Input.Focus());
            picker.Input.SelectAll();
            fixture.Window.KeyTextInput("secondword");
            Assert.Equal("secondword", picker.Input.Text);
            release.TrySetResult();
            await WaitForCurrentQuery(fixture, picker);
            await oldWork;
            var hit = Assert.IsType<SearchHit>(Assert.IsType<PickerItem>(Assert.Single(picker.Results.Items)).Payload);
            Assert.True(WorkspacePaths.PathsEqual(Path.Combine(fixture.Docs, "second.md"), hit.Path));
        }
        finally
        {
            release.TrySetResult();
            workspace.SearchExecutionHook = null;
        }
    }

    private static async Task CreateDocuments(DesktopFixture fixture, int count)
    {
        for (var i = 0; i < count; i++) await fixture.WriteAsync($"n{i:000}.md", "shared marker\n");
    }

    private static T Find<T>(Control parent, string name) where T : Control =>
        Assert.Single(parent.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetName(control) == name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Pump(DesktopFixture fixture)
    {
        for (var i = 0; i < 4; i++) { fixture.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private static async Task WaitForCurrentQuery(DesktopFixture fixture, QuickPicker picker)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            var work = picker.QueryWork;
            await work;
            Pump(fixture);
            if (ReferenceEquals(work, picker.QueryWork) && picker.State != PickerPresentationState.Searching) return;
        }
        throw new TimeoutException("The current workspace search did not settle.");
    }

    private static async Task WaitForSidebar(DesktopFixture fixture)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            var work = fixture.Window.SidebarSearchWork;
            await work;
            Pump(fixture);
            if (ReferenceEquals(work, fixture.Window.SidebarSearchWork) && fixture.Window.SideList.IsEnabled) return;
        }
        throw new TimeoutException("The current Library search did not settle.");
    }
}
