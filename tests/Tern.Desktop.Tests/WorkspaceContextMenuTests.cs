using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.Desktop.ViewModels;
using Tern.Desktop.Views;
using Tern.Domain.Text;
using Tern.Workspaces;

namespace Tern.Desktop.Tests;

public sealed class WorkspaceContextMenuTests
{
    [AvaloniaTheory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    public async Task Right_click_child_uses_its_visible_menu_without_opening_or_retargeting(bool directory, bool open, bool padding)
    {
        using var fixture = new DesktopFixture();
        var root = Path.Combine(fixture.Docs, "Company");
        var folder = Path.Combine(root, "Department");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(root, "Review.md");
        await File.WriteAllTextAsync(file, "# Review");
        WorkspaceDefinition.Create(root, "Company");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(root));
        var company = fixture.Shell.Workspace!;
        fixture.Window.RefreshLibraryContents();
        if (open) await fixture.Shell.OpenFileAsync(file);
        await fixture.Window.ShowNavAsync("Files");
        Pump(fixture);
        Assert.Single(fixture.Window.FileTree.Items.OfType<TreeRow>()).IsExpanded = true;
        Pump(fixture);
        var target = directory ? folder : file;
        var container = Assert.Single(fixture.Window.FileTree.GetVisualDescendants().OfType<TreeViewItem>(),
            item => item.DataContext is TreeRow row && WorkspacePaths.PathsEqual(row.FullPath, target));
        var grid = Assert.Single(container.GetVisualDescendants().OfType<Grid>(), control =>
            control.ContextMenu is not null && control.IsEffectivelyVisible
            && control.FindAncestorOfType<TreeViewItem>() == container);
        var tab = fixture.Shell.ActiveTab;
        var tabs = fixture.Shell.Tabs.Count;
        Assert.Empty(grid.ContextMenu!.Items);
        var point = (padding ? (Control)container : grid).TranslatePoint(new Point(padding ? 2 : 35, 15), fixture.Window)!.Value;
        fixture.Window.MouseDown(point, MouseButton.Right);
        fixture.Window.MouseUp(point, MouseButton.Right);
        Pump(fixture);
        Assert.True(grid.ContextMenu!.IsOpen);
        var labels = grid.ContextMenu.Items.OfType<MenuItem>().Where(item => item.IsVisible).Select(item => item.Header?.ToString()).ToArray();
        Assert.Equal(directory
            ? ["Create File…", "Create Folder…", "Create Workspace…", "Rename Folder…", "Move Folder to…", "Duplicate Folder", "Reveal in File Explorer", "Close Folder Documents", "Collapse Folder", "Move Folder to Recycle Bin…"]
            : ["Open", "Rename…", "Move to…", "Duplicate", "Save Portable Copy…", "Copy Path", "Reveal in File Explorer",
               "Git History and Changes…", "Close Tab", "Close Tabs to the Right", "Close Other Tabs", "Close All Documents",
               "Close and Forget", "Move to Recycle Bin…"], labels);
        var visible = grid.ContextMenu.Items.OfType<Control>().Where(control => control.IsVisible).ToArray();
        Assert.IsType<Separator>(visible[directory ? ^2 : ^3]);
        Assert.EndsWith("Recycle Bin…", Assert.IsType<MenuItem>(visible[^1]).Header?.ToString());
        if (directory)
            Assert.DoesNotContain(visible.OfType<MenuItem>(), item => item.Tag is "tab.closeAll" or "tab.closeRight" or "tab.closeOthers");
        else
        {
            MenuItem Command(string tag) => Assert.Single(visible.OfType<MenuItem>(), item => Equals(item.Tag, tag));
            Assert.Equal(open, Command("tab.close").IsEnabled);
            Assert.False(Command("download").IsEnabled);
            Assert.False(Command("forget").IsEnabled);
        }
        Assert.Same(tab, fixture.Shell.ActiveTab);
        Assert.Equal(tabs, fixture.Shell.Tabs.Count);
        Assert.Same(company, fixture.Shell.Workspace);
        grid.ContextMenu.Close();
    }

    [AvaloniaTheory]
    [InlineData("file", "File name", "targeted.md")]
    [InlineData("workspace", "Folder name", "HR")]
    public async Task Right_click_workspace_name_creates_in_that_card_without_another_destination_question(string action, string fieldName, string itemName)
    {
        using var fixture = new DesktopFixture();
        Assert.True(await fixture.Window.CreateWorkspaceAtAsync(fixture.Docs, "Company"));
        var company = fixture.Shell.Workspace!;
        Assert.True(await fixture.Window.CreateWorkspaceAtAsync(fixture.Docs, "Diagrams"));
        var diagrams = fixture.Shell.Workspace!;
        await fixture.Window.ShowNavAsync("Files");
        Pump(fixture);
        var card = Assert.Single(fixture.Window.FileTree.GetVisualDescendants().OfType<Border>(), border => border.Name == "WorkspaceSectionCard"
            && border.DataContext is TreeRow row && WorkspacePaths.PathsEqual(row.FullPath, company.Root));
        var title = Assert.Single(card.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "Company");
        var point = title.TranslatePoint(new Point(Math.Max(1, title.Bounds.Width / 2), Math.Max(1, title.Bounds.Height / 2)), fixture.Window)!.Value;
        fixture.Window.MouseDown(point, MouseButton.Right);
        fixture.Window.MouseUp(point, MouseButton.Right);
        Pump(fixture);
        var menu = Assert.IsType<ContextMenu>(card.ContextMenu);
        Assert.True(menu.IsOpen);
        Assert.Contains(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Create File…"));
        Assert.Contains(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Create Workspace…"));
        Assert.Same(diagrams, fixture.Shell.Workspace); // Merely asking for a context menu must not retarget the application.
        var command = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, action));
        command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        await UntilAsync(fixture, () => fixture.Window.OwnedWindows.Count > 0);
        var dialog = Assert.IsType<CreateItemWindow>(Assert.Single(fixture.Window.OwnedWindows));
        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == company.Root
            || text.Text is { } detail && detail.EndsWith(company.Root, StringComparison.Ordinal));
        var input = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>(), text => AutomationProperties.GetName(text) == (action == "workspace" ? "Workspace name" : fieldName));
        input.Text = itemName;
        var create = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Create"));
        create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var target = Path.Combine(company.Root, itemName);
        await UntilAsync(fixture, () => fixture.Window.OwnedWindows.Count == 0
            && (action == "file" ? File.Exists(target) : fixture.Shell.OpenWorkspaces.Any(workspace => WorkspacePaths.PathsEqual(workspace.Root, target))));
        Assert.False(File.Exists(Path.Combine(diagrams.Root, itemName)));
        Assert.False(Directory.Exists(Path.Combine(diagrams.Root, itemName)));
        if (action == "workspace") Assert.NotNull(WorkspaceDefinition.Load(target));
        Assert.Empty(fixture.Window.OwnedWindows);
    }

    [AvaloniaFact]
    public async Task Workspace_card_manage_rescans_the_target_without_changing_selection()
    {
        using var fixture = new DesktopFixture();
        Assert.True(await fixture.Window.CreateWorkspaceAtAsync(fixture.Docs, "Company"));
        var company = fixture.Shell.Workspace!;
        Assert.True(await fixture.Window.CreateWorkspaceAtAsync(fixture.Docs, "Diagrams"));
        var selected = fixture.Shell.Workspace!;
        await fixture.Window.ShowNavAsync("Files");
        Pump(fixture);

        var rescan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        company.ChangeProcessingHook = changes =>
        {
            if (changes.RescanRequired) rescan.TrySetResult();
            return Task.CompletedTask;
        };
        var card = SectionCard(fixture, company.Root);
        var manage = Assert.Single(card.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Create and manage this section");
        var flyout = Assert.IsType<MenuFlyout>(manage.Flyout);
        flyout.ShowAt(manage);
        Pump(fixture);
        var action = Assert.Single(flyout.Items.OfType<MenuItem>(), item => Equals(item.Header, "Rescan This Section"));
        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await rescan.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Same(selected, fixture.Shell.Workspace);
        Assert.Contains("Rescanning Company", fixture.Shell.StatusMessage);
    }

    [AvaloniaFact]
    public async Task Browsed_folder_manage_offers_rescan_but_not_workspace_privacy_or_history()
    {
        using var fixture = new DesktopFixture();
        Assert.True(await fixture.Shell.OpenFolderAsync(fixture.Docs));
        await fixture.Window.ShowNavAsync("Files");
        Pump(fixture);
        var card = SectionCard(fixture, fixture.Docs);
        var manage = Assert.Single(card.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "Create and manage this section");
        var flyout = Assert.IsType<MenuFlyout>(manage.Flyout);
        flyout.ShowAt(manage);
        Pump(fixture);
        Assert.True(Assert.Single(flyout.Items.OfType<MenuItem>(), item => Equals(item.Header, "Rescan This Section")).IsVisible);
        Assert.False(Assert.Single(flyout.Items.OfType<MenuItem>(), item => Equals(item.Header, "Change Workspace Privacy…")).IsVisible);
        Assert.False(Assert.Single(flyout.Items.OfType<MenuItem>(), item => Equals(item.Header, "Clear History for This Workspace…")).IsVisible);
    }

    [AvaloniaFact]
    public async Task Workspace_card_history_confirmation_clears_only_the_named_target()
    {
        using var fixture = new DesktopFixture();
        Assert.True(await fixture.Window.CreateWorkspaceAtAsync(fixture.Docs, "Company"));
        var company = fixture.Shell.Workspace!;
        var companyFile = Path.Combine(company.Root, "company.md");
        await File.WriteAllTextAsync(companyFile, "Company file");
        Assert.True(await fixture.Window.CreateWorkspaceAtAsync(fixture.Docs, "Diagrams"));
        var selected = fixture.Shell.Workspace!;
        var selectedFile = Path.Combine(selected.Root, "diagrams.md");
        await File.WriteAllTextAsync(selectedFile, "Diagram file");
        await fixture.Shell.HistoryStore.CaptureAsync(companyFile, "Company history");
        await fixture.Shell.HistoryStore.CaptureAsync(selectedFile, "Diagram history");
        await fixture.Window.ShowNavAsync("Files");
        Pump(fixture);

        var menu = OpenSectionMenu(fixture, company.Root);
        Assert.Same(selected, fixture.Shell.Workspace);
        Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Clear History for This Workspace…"))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UntilAsync(fixture, () => fixture.Window.OwnedWindows.OfType<PromptWindow>().Any());
        var prompt = Assert.Single(fixture.Window.OwnedWindows.OfType<PromptWindow>());
        var message = Assert.Single(prompt.GetVisualDescendants().OfType<SelectableTextBlock>()).Text;
        Assert.Contains(company.Root, message);
        Assert.DoesNotContain(selected.Root, message);
        Assert.Single(prompt.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Clear history"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(fixture, () => fixture.Shell.StatusMessage?.StartsWith("Saved-text history cleared.", StringComparison.Ordinal) == true);

        Assert.Empty(await fixture.Shell.HistoryStore.ReadAsync(companyFile));
        Assert.NotEmpty(await fixture.Shell.HistoryStore.ReadAsync(selectedFile));
        Assert.Equal("Company file", await File.ReadAllTextAsync(companyFile));
        Assert.Equal("Diagram file", await File.ReadAllTextAsync(selectedFile));
        Assert.Same(selected, fixture.Shell.Workspace);
    }

    [AvaloniaFact]
    public async Task Workspace_card_history_does_not_clear_a_workspace_closed_during_confirmation()
    {
        using var fixture = new DesktopFixture();
        Assert.True(await fixture.Window.CreateWorkspaceAtAsync(fixture.Docs, "Company"));
        var company = fixture.Shell.Workspace!;
        var companyFile = Path.Combine(company.Root, "company.md");
        await File.WriteAllTextAsync(companyFile, "Company file");
        await fixture.Shell.HistoryStore.CaptureAsync(companyFile, "Company history");
        await fixture.Window.ShowNavAsync("Files");
        Pump(fixture);

        var menu = OpenSectionMenu(fixture, company.Root);
        Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Clear History for This Workspace…"))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UntilAsync(fixture, () => fixture.Window.OwnedWindows.OfType<PromptWindow>().Any());
        var prompt = Assert.Single(fixture.Window.OwnedWindows.OfType<PromptWindow>());
        Assert.True(await fixture.Shell.CloseWorkspaceAsync(company));
        Assert.Single(prompt.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Clear history"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(fixture, () => fixture.Shell.StatusMessage?.Contains("History was not cleared", StringComparison.Ordinal) == true);
        Assert.NotEmpty(await fixture.Shell.HistoryStore.ReadAsync(companyFile));
        Assert.Equal("Company file", await File.ReadAllTextAsync(companyFile));
    }

    [AvaloniaFact]
    public async Task Workspace_card_privacy_changes_the_target_and_keeps_other_workspace_edits()
    {
        using var fixture = new DesktopFixture();
        Assert.True(await fixture.Window.CreateWorkspaceAtAsync(fixture.Docs, "Company"));
        var company = fixture.Shell.Workspace!;
        Assert.True(await fixture.Window.CreateWorkspaceAtAsync(fixture.Docs, "Diagrams"));
        var selected = fixture.Shell.Workspace!;
        var selectedFile = Path.Combine(selected.Root, "diagrams.md");
        await File.WriteAllTextAsync(selectedFile, "Original");
        var tab = (await fixture.Shell.OpenFileAsync(selectedFile))!;
        tab.ApplyEdits([TextEdit.Insert(0, "Unsaved ")]);
        await fixture.Window.ShowNavAsync("Files");
        Pump(fixture);

        var menu = OpenSectionMenu(fixture, company.Root);
        Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Change Workspace Privacy…"))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UntilAsync(fixture, () => fixture.Window.OwnedWindows.OfType<PromptWindow>().Any());
        var prompt = Assert.Single(fixture.Window.OwnedWindows.OfType<PromptWindow>());
        var message = Assert.Single(prompt.GetVisualDescendants().OfType<SelectableTextBlock>()).Text;
        Assert.Contains(company.Root, message);
        Assert.DoesNotContain(selected.Root, message);
        Assert.Single(prompt.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Make private"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(fixture, () => fixture.Shell.OpenWorkspaces.Any(workspace =>
            WorkspacePaths.PathsEqual(workspace.Root, company.Root) && workspace.IsPrivate)
            && ReferenceEquals(fixture.Shell.Workspace, selected));

        Assert.True(WorkspaceDefinition.Load(company.Root)!.Private);
        Assert.False(WorkspaceDefinition.Load(selected.Root)!.Private);
        Assert.Contains(tab, fixture.Shell.Tabs);
        Assert.True(tab.IsDirty);
        Assert.Equal("Unsaved Original", tab.CurrentText);
        Assert.Equal("Original", await File.ReadAllTextAsync(selectedFile));
    }

    [AvaloniaFact]
    public async Task Workspace_privacy_confirmation_is_single_and_refuses_a_closed_target()
    {
        using var fixture = new DesktopFixture();
        Assert.True(await fixture.Window.CreateWorkspaceAtAsync(fixture.Docs, "Company"));
        var company = fixture.Shell.Workspace!;
        await fixture.Window.ShowNavAsync("Files");
        Pump(fixture);

        var menu = OpenSectionMenu(fixture, company.Root);
        var action = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "Change Workspace Privacy…"));
        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await UntilAsync(fixture, () => fixture.Window.OwnedWindows.OfType<PromptWindow>().Any());
        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var prompt = Assert.Single(fixture.Window.OwnedWindows.OfType<PromptWindow>());
        Assert.True(await fixture.Shell.CloseWorkspaceAsync(company));
        Assert.Single(prompt.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Make private"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(fixture, () => fixture.Shell.StatusMessage?.Contains("Privacy was not changed", StringComparison.Ordinal) == true);
        Assert.False(WorkspaceDefinition.Load(company.Root)!.Private);
    }

    private static Border SectionCard(DesktopFixture fixture, string root) =>
        Assert.Single(fixture.Window.FileTree.GetVisualDescendants().OfType<Border>(), border =>
            border.Name == "WorkspaceSectionCard" && border.DataContext is TreeRow row && WorkspacePaths.PathsEqual(row.FullPath, root));

    private static ContextMenu OpenSectionMenu(DesktopFixture fixture, string root)
    {
        var card = SectionCard(fixture, root);
        var point = card.TranslatePoint(new Point(20, 15), fixture.Window)!.Value;
        fixture.Window.MouseDown(point, MouseButton.Right);
        fixture.Window.MouseUp(point, MouseButton.Right);
        Pump(fixture);
        var menu = Assert.IsType<ContextMenu>(card.ContextMenu);
        Assert.True(menu.IsOpen);
        return menu;
    }

    private static async Task UntilAsync(DesktopFixture fixture, Func<bool> completed)
    {
        for (var attempt = 0; attempt < 160; attempt++)
        { Pump(fixture); if (completed()) return; await Task.Delay(10, TestContext.Current.CancellationToken); }
        Assert.True(completed(), "The contextual creation did not finish. " + fixture.Shell.StatusMessage);
    }

    private static void Pump(DesktopFixture fixture)
    { Dispatcher.UIThread.RunJobs(); fixture.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
}
