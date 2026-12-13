using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Settings;
using Tern.Desktop.ViewModels;
using Tern.Desktop.Views;
using Tern.Domain.Text;
using Tern.Workspaces;

namespace Tern.Desktop.Tests;

public sealed class WorkspaceSearchFeedbackTests
{
    [AvaloniaFact]
    public async Task Failed_saved_search_does_not_leak_into_a_later_successful_save()
    {
        using var fixture = new DesktopFixture();
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        Assert.True(fixture.Shell.SaveSettings());
        var path = Path.Combine(fixture.Shell.Paths.SettingsDirectory, "settings.json");
        Task<bool> later;
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var first = fixture.Window.SaveWorkspaceSearchAsync("tag:first");
            await Task.Delay(150);
            later = fixture.Window.SaveWorkspaceSearchAsync("tag:second");
            Assert.False(later.IsCompleted);
            Assert.False(await first.WaitAsync(TimeSpan.FromSeconds(6)));
        }
        Assert.True(await later.WaitAsync(TimeSpan.FromSeconds(5)));
        var saved = new SettingsStore(fixture.Shell.Paths.SettingsDirectory).Load().SavedWorkspaceSearches;
        Assert.Equal(["tag:second"], saved[fixture.Docs]);
        Assert.Equal(["tag:second"], fixture.Shell.Settings.SavedWorkspaceSearches[fixture.Docs]);
    }

    [AvaloniaFact]
    public async Task Damaged_search_index_reports_recovery_and_reset_rebuilds_results()
    {
        using var fixture = new DesktopFixture();
        await fixture.Window.CreateWorkspaceAtAsync(fixture.Docs, "Company");
        var root = fixture.Shell.Workspace!.Root;
        await File.WriteAllTextAsync(Path.Combine(root, "people.md"), "# People\nEmployees and teams.");
        await fixture.Shell.Workspace.NotifySavedAsync(Path.Combine(root, "people.md"), "# People\nEmployees and teams.");
        Assert.Single(fixture.Shell.Workspace.Search("Employees").Hits);
        var database = Path.Combine(fixture.Shell.Paths.IndexDirectory, Tern.App.Shell.WorkspaceSession.IndexFileName(root));
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE fts";
            command.ExecuteNonQuery();
        }
        await fixture.Window.RunCommandAsync(CommandIds.FindInWorkspace);
        fixture.Window.Picker!.Input.Text = "Employees";
        await WaitForQueryAsync(fixture.Window);
        Pump(fixture.Window);
        var status = Assert.Single(fixture.Window.Picker.GetVisualDescendants().OfType<TextBlock>(), block => AutomationProperties.GetName(block) == "Search result status");
        Assert.Contains("search index could not be read", status.Text);
        Assert.Contains("Reset Tern", status.Text);
        Assert.DoesNotContain("No matching documents", status.Text);
        fixture.Window.HideOverlay();
        Assert.True(await fixture.Shell.CloseAllWorkspacesAsync());
        Assert.True(await fixture.Shell.ResetApplicationAsync(new Tern.App.Shell.ResetOptions(RecentHistory: false, Caches: true)));
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(root));
        Assert.Null(fixture.Shell.Workspace!.Search("Employees").Error);
        Assert.Single(fixture.Shell.Workspace.Search("Employees").Hits);
        Assert.Equal("# People\nEmployees and teams.", await File.ReadAllTextAsync(Path.Combine(root, "people.md")));
    }

    [AvaloniaFact]
    public async Task Rebuild_with_an_unreadable_note_reports_that_the_previous_index_was_kept_then_can_retry()
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("note.md", "# Rebuild retryword");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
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
        await fixture.Window.RunCommandAsync(CommandIds.FindInWorkspace);
        var picker = fixture.Window.Picker!;
        picker.Input.Text = "retryword";
        await WaitForQueryAsync(fixture.Window);
        Assert.Equal(PickerPresentationState.Error, picker.State);
        var rebuild = Assert.Single(picker.GetVisualDescendants().OfType<Button>(),
            button => AutomationProperties.GetName(button) == "Rebuild this workspace's search index");
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            rebuild.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await EventuallyAsync(fixture.Window, () => workspace.ContentStatus.Contains("previous index was kept", StringComparison.OrdinalIgnoreCase));
            var scope = Assert.Single(picker.GetVisualDescendants().OfType<TextBlock>(),
                block => AutomationProperties.GetName(block) == "Search scope");
            await EventuallyAsync(fixture.Window, () => scope.Text?.Contains("previous index was kept", StringComparison.OrdinalIgnoreCase) == true
                && picker.State == PickerPresentationState.Error && rebuild.IsEnabled);
        }
        rebuild.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await EventuallyAsync(fixture.Window, () => workspace.IsContentReady
            && picker.State == PickerPresentationState.Results && picker.Results.ItemCount == 1);
        Assert.Equal("# Rebuild retryword", await File.ReadAllTextAsync(path));
    }

    [AvaloniaFact]
    public async Task Typed_workspace_or_folder_name_reports_no_document_matches_instead_of_claiming_search_has_not_started()
    {
        using var fixture = new DesktopFixture();
        var root = Path.Combine(fixture.Docs, "Diagrams");
        Directory.CreateDirectory(root);
        WorkspaceDefinition.Create(root, "Diagrams");
        await fixture.WriteAsync("Diagrams/note.md", "# People\nEmployees and teams.");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(root));
        await fixture.Window.RunCommandAsync(CommandIds.FindInWorkspace);
        await WaitForQueryAsync(fixture.Window);
        Pump(fixture.Window);
        var picker = Assert.Single(fixture.Window.GetVisualDescendants().OfType<QuickPicker>());
        var status = Assert.Single(picker.GetVisualDescendants().OfType<TextBlock>(), block => AutomationProperties.GetName(block) == "Search result status");
        Assert.True(status.IsEffectivelyVisible);
        Assert.Contains("Type a word or phrase", status.Text, StringComparison.Ordinal);
        picker.Input.Text = "Diagrams";
        await WaitForQueryAsync(fixture.Window);
        Pump(fixture.Window);
        Assert.Equal(0, picker.Results.ItemCount);
        Assert.True(status.IsEffectivelyVisible);
        Assert.Contains("No matching documents", status.Text, StringComparison.Ordinal);
        Assert.Contains("Library tree", status.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Type to search", status.Text, StringComparison.Ordinal);
        picker.Input.Text = "Employees";
        await WaitForQueryAsync(fixture.Window);
        Pump(fixture.Window);
        Assert.Equal(1, picker.Results.ItemCount);
        Assert.False(status.IsVisible);
    }

    [AvaloniaFact]
    public async Task Quick_open_searches_a_small_workspace_asynchronously_and_keeps_only_the_latest_query()
    {
        using var fixture = new DesktopFixture();
        await fixture.WriteAsync("alpha.md", "# Alpha");
        await fixture.WriteAsync("beta.md", "# Beta");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));

        fixture.Window.ShowQuickOpen("alpha");
        var picker = fixture.Window.Picker!;
        Assert.Equal(PickerPresentationState.Searching, picker.State);
        picker.Input.Text = "beta";
        Assert.Equal(PickerPresentationState.Searching, picker.State);
        await WaitForQueryAsync(fixture.Window);

        var result = Assert.Single(picker.Results.Items.OfType<PickerItem>());
        Assert.EndsWith("beta.md", Assert.IsType<string>(result.Payload), StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task Quick_open_removes_stale_rows_during_unavailable_or_changed_workspace_exclusions()
    {
        using var fixture = new DesktopFixture();
        await fixture.WriteAsync("private.md", "# Private heading");
        var ignore = await fixture.WriteAsync(WorkspaceScanOptions.IgnoreFileName, "# no exclusions\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        fixture.Window.ShowQuickOpen("private");
        var picker = fixture.Window.Picker!;
        await WaitForQueryAsync(fixture.Window);
        Assert.Single(picker.Results.Items.OfType<PickerItem>());

        using (var locked = await LockPolicyFileAsync(ignore))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => workspace.RescanTreeAsync());
            await EventuallyAsync(fixture.Window, () => picker.State == PickerPresentationState.Error && picker.Results.ItemCount == 0);
            var status = Assert.Single(picker.GetVisualDescendants().OfType<TextBlock>(),
                block => AutomationProperties.GetName(block) == "Search result status");
            Assert.Contains("exclusions", status.Text, StringComparison.OrdinalIgnoreCase);
        }

        workspace.RequestRescan();
        await EventuallyAsync(fixture.Window, () => workspace.PolicyBlockReason is null && picker.Results.ItemCount == 1);
        await File.WriteAllTextAsync(ignore, "private.md\n");
        await EventuallyAsync(fixture.Window, () => workspace.PolicyBlockReason is null
            && !workspace.Snapshot.Files.Any(file => file.RelativePath == "private.md")
            && picker.State == PickerPresentationState.NoResults && picker.Results.ItemCount == 0);
    }

    [AvaloniaFact]
    public async Task Workspace_search_sidebar_hides_stale_rows_until_exclusions_can_be_checked()
    {
        using var fixture = new DesktopFixture();
        await fixture.WriteAsync("private.md", "# Private confidentialsidebar");
        var ignore = await fixture.WriteAsync(WorkspaceScanOptions.IgnoreFileName, "# no exclusions\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        fixture.Window.ShowSearchResults("confidentialsidebar");
        await fixture.Window.SidebarSearchWork;
        Pump(fixture.Window);
        var list = fixture.Window.FindControl<ListBox>("SideList")!;
        Assert.Single(list.Items.OfType<SideRow>(), row => row.Path?.EndsWith("private.md", StringComparison.OrdinalIgnoreCase) == true);

        using (var locked = await LockPolicyFileAsync(ignore))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => workspace.RescanTreeAsync());
            var status = fixture.Window.FindControl<TextBlock>("SearchPageStatus")!;
            await EventuallyAsync(fixture.Window, () => list.Items.OfType<SideRow>().All(row => row.Path is null)
                && status.Text?.Contains("exclusions", StringComparison.OrdinalIgnoreCase) == true);
        }

        workspace.RequestRescan();
        await EventuallyAsync(fixture.Window, () => workspace.PolicyBlockReason is null
            && list.Items.OfType<SideRow>().Any(row => row.Path?.EndsWith("private.md", StringComparison.OrdinalIgnoreCase) == true));

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.PolicyScanCompletedHook = async (_, token) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(token);
        };
        try
        {
            await File.WriteAllTextAsync(ignore, "private.md\n");
            await started.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var status = fixture.Window.FindControl<TextBlock>("SearchPageStatus")!;
            await EventuallyAsync(fixture.Window, () => list.Items.OfType<SideRow>().All(row => row.Path is null)
                && status.Text?.Contains("exclusions", StringComparison.OrdinalIgnoreCase) == true);
        }
        finally
        {
            workspace.PolicyScanCompletedHook = null;
            release.TrySetResult();
        }
        await EventuallyAsync(fixture.Window, () => workspace.PolicyBlockReason is null
            && !workspace.Snapshot.Files.Any(file => file.RelativePath == "private.md"));
        Assert.DoesNotContain(list.Items.OfType<SideRow>(), row => row.Path?.EndsWith("private.md", StringComparison.OrdinalIgnoreCase) == true);
    }

    [AvaloniaTheory]
    [InlineData("sidebar")]
    [InlineData("picker")]
    public async Task Completed_exclusion_change_cannot_open_an_old_search_row_before_ui_notifications(string surface)
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("private.md", "# Private stalechooser");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        ListBox list;
        if (surface == "sidebar")
        {
            fixture.Window.ShowSearchResults("stalechooser");
            await fixture.Window.SidebarSearchWork;
            list = fixture.Window.FindControl<ListBox>("SideList")!;
        }
        else
        {
            await fixture.Window.RunCommandAsync(CommandIds.FindInWorkspace);
            fixture.Window.Picker!.Input.Text = "stalechooser";
            await WaitForQueryAsync(fixture.Window);
            list = fixture.Window.Picker.Results;
        }
        Assert.Single(list.Items);

        var oldPolicy = workspace.Snapshot.Policy!.Revision;
        workspace.ApplyExclusionPatterns(["private.md"]);
        // Hold the UI thread until reconciliation finishes, so queued notifications cannot refresh the old row.
        Task.Run(async () =>
        {
            while (workspace.PolicyBlockReason is not null || workspace.Snapshot.Policy!.Revision == oldPolicy)
                await Task.Delay(10);
        }).WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        Assert.Single(list.Items);

        list.SelectedIndex = 0;
        if (surface == "picker")
        {
            fixture.Window.Picker!.Input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Assert.True(fixture.Window.IsOverlayOpen);
        }
        await Task.Delay(300);
        Pump(fixture.Window);
        Assert.DoesNotContain(fixture.Shell.Tabs, tab => tab.FilePath is { } open && WorkspacePaths.PathsEqual(open, path));
        await EventuallyAsync(fixture.Window, () => list.Items.Count == 0);
    }

    [AvaloniaTheory]
    [InlineData("quick-open")]
    [InlineData("picker")]
    [InlineData("sidebar")]
    public async Task Unobserved_exclusion_change_cannot_open_a_previously_displayed_result(string surface)
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("private.md", "# Private unobservedchooser");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        ListBox list;
        if (surface == "sidebar")
        {
            fixture.Window.ShowSearchResults("unobservedchooser");
            await fixture.Window.SidebarSearchWork;
            list = fixture.Window.FindControl<ListBox>("SideList")!;
        }
        else
        {
            if (surface == "quick-open") fixture.Window.ShowQuickOpen("private");
            else
            {
                await fixture.Window.RunCommandAsync(CommandIds.FindInWorkspace);
                fixture.Window.Picker!.Input.Text = "unobservedchooser";
            }
            await WaitForQueryAsync(fixture.Window);
            list = fixture.Window.Picker!.Results;
        }
        Assert.Single(list.Items);

        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.PolicyWatcherForTests!.Stop();
        workspace.PolicyScanCompletedHook = (_, token) => release.Task.WaitAsync(token);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(fixture.Docs, WorkspaceScanOptions.IgnoreFileName), "private.md\n");
            list.SelectedIndex = 0;
            if (surface != "sidebar")
                fixture.Window.Picker!.Input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await EventuallyAsync(fixture.Window, () => workspace.PolicyBlockReason is not null
                || fixture.Shell.Tabs.Any(tab => tab.FilePath is { } open && WorkspacePaths.PathsEqual(open, path)));
            Assert.DoesNotContain(fixture.Shell.Tabs, tab => tab.FilePath is { } open && WorkspacePaths.PathsEqual(open, path));
            Assert.NotNull(workspace.PolicyBlockReason);
        }
        finally
        {
            release.TrySetResult();
            workspace.PolicyScanCompletedHook = null;
        }
    }

    [AvaloniaTheory]
    [InlineData("quick-open")]
    [InlineData("picker")]
    public async Task Changing_the_selected_row_during_policy_validation_does_not_open_the_previous_row(string surface)
    {
        using var fixture = new DesktopFixture();
        await fixture.WriteAsync("first.md", "# First sharedselection");
        await fixture.WriteAsync("second.md", "# Second sharedselection");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        var list = await ShowActivationResultsAsync(fixture, surface, "", "sharedselection");
        Assert.Equal(2, list.ItemCount);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.PolicyValidationHook = async token =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(token);
        };
        try
        {
            list.SelectedIndex = 0;
            fixture.Window.Picker!.Input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(fixture.Window.ResultActivationInProgress);
            list.SelectedIndex = 1;
            release.TrySetResult();
            await EventuallyAsync(fixture.Window, () => !fixture.Window.ResultActivationInProgress);
            Assert.Empty(fixture.Shell.Tabs);
            Assert.True(fixture.Window.IsOverlayOpen);
        }
        finally
        {
            release.TrySetResult();
            workspace.PolicyValidationHook = null;
        }
    }

    [AvaloniaTheory]
    [InlineData("quick-open")]
    [InlineData("picker")]
    [InlineData("sidebar")]
    public async Task Closing_the_window_cancels_pending_result_policy_validation(string surface)
    {
        using var fixture = new DesktopFixture();
        await fixture.WriteAsync("current.md", "# Current closevalidation");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        var list = await ShowActivationResultsAsync(fixture, surface, "current", "closevalidation");
        Assert.Single(list.Items);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        workspace.PolicyValidationHook = async token =>
        {
            started.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            finally { stopped.TrySetResult(); }
        };
        try
        {
            list.SelectedIndex = 0;
            if (surface != "sidebar")
                fixture.Window.Picker!.Input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            fixture.Window.Close();
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await EventuallyAsync(fixture.Window, () => !fixture.Window.ResultActivationInProgress);
            Assert.Empty(fixture.Shell.Tabs);
        }
        finally
        {
            workspace.PolicyValidationHook = null;
            fixture.Window.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData("quick-open")]
    [InlineData("picker")]
    [InlineData("sidebar")]
    public async Task Current_admitted_result_still_opens_after_policy_validation(string surface)
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("current.md", "# Current admittedresult");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var list = await ShowActivationResultsAsync(fixture, surface, "current", "admittedresult");
        Assert.Single(list.Items);
        list.SelectedIndex = 0;
        if (surface != "sidebar")
            fixture.Window.Picker!.Input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        await EventuallyAsync(fixture.Window, () => fixture.Shell.ActiveTab?.FilePath is { } open && WorkspacePaths.PathsEqual(open, path));
        Assert.Equal("# Current admittedresult", fixture.Shell.ActiveTab!.CurrentText);
    }

    private static async Task<ListBox> ShowActivationResultsAsync(DesktopFixture fixture, string surface, string fileQuery, string contentQuery)
    {
        if (surface == "sidebar")
        {
            fixture.Window.ShowSearchResults(contentQuery);
            var list = fixture.Window.FindControl<ListBox>("SideList")!;
            for (var attempt = 0; attempt < 30; attempt++)
            {
                var work = fixture.Window.SidebarSearchWork;
                await work;
                Pump(fixture.Window);
                if (ReferenceEquals(work, fixture.Window.SidebarSearchWork) && list.IsEnabled) return list;
            }
            throw new TimeoutException("The current Library search did not settle.");
        }
        if (surface == "quick-open") fixture.Window.ShowQuickOpen(fileQuery);
        else
        {
            await fixture.Window.RunCommandAsync(CommandIds.FindInWorkspace);
            fixture.Window.Picker!.Input.Text = contentQuery;
        }
        await WaitForQueryAsync(fixture.Window);
        return fixture.Window.Picker!.Results;
    }

    [AvaloniaTheory]
    [InlineData("sidebar")]
    [InlineData("picker")]
    public async Task Search_after_exclusion_change_can_still_activate_an_admitted_missing_dirty_draft(string surface)
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("draft.md", "# Disk");
        await fixture.WriteAsync("excluded.md", "# Excluded");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        var draft = (await fixture.Shell.OpenFileAsync(path))!;
        draft.ApplyEdits([new TextEdit(0, draft.CurrentText.Length, "# Missingdraftmarker")]);
        File.Delete(path);
        workspace.RequestRescan();
        await EventuallyAsync(fixture.Window, () => workspace.PolicyBlockReason is null
            && !workspace.Snapshot.Files.Any(file => WorkspacePaths.PathsEqual(file.FullPath, path))
            && workspace.Search("Missingdraftmarker").Hits.Any(hit => hit.FromUnsavedBuffer));
        workspace.ApplyExclusionPatterns(["excluded.md"]);
        await EventuallyAsync(fixture.Window, () => workspace.PolicyBlockReason is null
            && !workspace.Snapshot.Files.Any(file => file.RelativePath == "excluded.md"));
        fixture.Shell.NewDocument("another tab");

        if (surface == "sidebar")
        {
            fixture.Window.ShowSearchResults("Missingdraftmarker");
            await fixture.Window.SidebarSearchWork;
            var list = fixture.Window.FindControl<ListBox>("SideList")!;
            list.SelectedItem = Assert.Single(list.Items.OfType<SideRow>(), row => row.Path is not null && WorkspacePaths.PathsEqual(row.Path, path));
        }
        else
        {
            await fixture.Window.RunCommandAsync(CommandIds.FindInWorkspace);
            var picker = fixture.Window.Picker!;
            picker.Input.Text = "Missingdraftmarker";
            await WaitForQueryAsync(fixture.Window);
            picker.Results.SelectedItem = Assert.Single(picker.Results.Items.OfType<PickerItem>());
            picker.Input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        }

        await EventuallyAsync(fixture.Window, () => ReferenceEquals(fixture.Shell.ActiveTab, draft));
        Assert.True(draft.IsDirty);
        Assert.Equal("# Missingdraftmarker", draft.CurrentText);
        Assert.False(File.Exists(path));
    }

    [AvaloniaFact]
    public void Preparation_status_stays_visible_with_partial_results_and_resets_when_picker_is_reused()
    {
        var picker = new QuickPicker();
        var window = new Window { Width = 800, Height = 600, Content = picker };
        try
        {
            window.Show();
            string? preparation = "Indexing 200/420";
            var searches = 0;
            picker.Open("Search workspace", "word", _ => { searches++; return [new PickerItem("Partial match", "", "", null)]; }, _ => { }, () => { },
                scopeStatusProvider: () => preparation);
            var scope = Assert.Single(picker.GetVisualDescendants().OfType<TextBlock>(), block => AutomationProperties.GetName(block) == "Search scope");
            Assert.Single(picker.Results.Items);
            Assert.Contains(preparation, scope.Text);
            preparation = "Search and links may be incomplete";
            picker.RefreshScopeStatus();
            Assert.Equal(1, searches);
            Assert.Contains(preparation, scope.Text);
            picker.RefreshResults();
            Assert.Contains(preparation, scope.Text);
            preparation = null;
            picker.RefreshResults();
            Assert.Equal("Search workspace", scope.Text);
            preparation = "stale";
            picker.Open("Go to file", "", _ => [], _ => { }, () => { });
            Assert.Equal("Go to file", scope.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Reusing_picker_resets_custom_empty_feedback_for_the_next_feature()
    {
        var picker = new QuickPicker();
        var window = new Window { Width = 800, Height = 600, Content = picker };
        window.Show();
        picker.Open("Search workspace", "missing", _ => [], _ => { }, () => { }, emptyTextProvider: _ => "No workspace documents");
        var status = Assert.Single(picker.GetVisualDescendants().OfType<TextBlock>(), block => AutomationProperties.GetName(block) == "Search result status");
        Assert.Equal("No workspace documents", status.Text);
        picker.Open("Go to file", "missing", _ => [], _ => { }, () => { });
        Assert.Equal("No matches", status.Text);
        window.Close();
    }

    private static async Task WaitForQueryAsync(Window window)
    {
        var picker = ((MainWindow)window).Picker!;
        for (var attempt = 0; attempt < 30; attempt++)
        {
            var work = picker.QueryWork;
            await work;
            Pump(window);
            if (ReferenceEquals(work, picker.QueryWork) && picker.State != PickerPresentationState.Searching) return;
        }
        throw new TimeoutException("The current workspace search did not settle.");
    }

    private static async Task<FileStream> LockPolicyFileAsync(string path)
    {
        // The initial index scan can briefly hold a shared reader. Establish the
        // exclusive fixture lock before exercising a rescan with unreadable policy.
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33 && timer.Elapsed < TimeSpan.FromSeconds(3))
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
        }
    }

    private static void Pump(Window window)
    {
        for (var i = 0; i < 4; i++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private static async Task EventuallyAsync(Window window, Func<bool> condition)
    {
        for (var attempt = 0; attempt < 300; attempt++)
        {
            Pump(window);
            if (condition()) return;
            await Task.Delay(50);
        }
        throw new TimeoutException("The picker did not converge to the expected workspace state.");
    }
}
