using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Tern.App.Commands;
using Tern.App.Settings;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed class ApplicationMenuWorkflowTests
{
    [AvaloniaFact]
    public async Task Duplicate_and_close_all_workspaces_keep_both_copies()
    {
        using var f = new DesktopFixture();
        var path = await f.WriteAsync("original.md", "Example");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        await f.Shell.OpenFileAsync(path);
        Click(f, CommandIds.DuplicateDocument);
        await Until(() => Directory.GetFiles(f.Docs, "*.md").Length == 2 && !f.Shell.IsBusy);
        Click(f, CommandIds.CloseAllWorkspaces);
        await Until(() => f.Shell.OpenWorkspaces.Count == 0);
        var files = Directory.GetFiles(f.Docs, "*.md");
        Assert.Equal(2, files.Length);
        foreach (var file in files)
            Assert.Equal("Example", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public async Task Discarded_draft_is_available_in_the_recent_menu()
    {
        using var f = new DesktopFixture();
        var path = await f.WriteAsync("note.md", "Original");
        await f.Shell.OpenFileAsync(path);
        Click(f, CommandIds.SelectAll);
        Click(f, CommandIds.Bold);
        f.Dialogs.SaveChoice = Tern.App.Shell.SaveChoice.Discard;
        Click(f, CommandIds.CloseTab);
        await Until(() => f.Shell.ActiveTab is null && f.Shell.HasRecentlyDiscarded);
        f.Window.OpenRecentMenu.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
        Click(f, CommandIds.RecentlyDiscarded);
        Assert.Single(f.Window.Picker!.Results.Items.OfType<PickerItem>());
        Assert.Equal("Original", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public async Task Edit_connections_open_locally_and_missing_mcp_is_disabled()
    {
        using var f = new DesktopFixture(DesktopFixture.WithLocalWriter);
        f.Window.AIWorkspace.Reload();
        f.Window.AIWorkspace.Select(f.Window.AIWorkspace.Connections.Single().Id);
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        f.Shell.NewDocument("Draft");
        Click(f, CommandIds.AskAI);
        var writing = Assert.Single(f.Window.OwnedWindows.OfType<WriteWithAIWindow>());
        writing.Close();
        await Until(() => !writing.IsVisible);
        Click(f, CommandIds.ExploreNotes);
        var explore = Assert.Single(f.Window.OwnedWindows.OfType<ExploreWindow>());
        explore.Close();
        await Until(() => !explore.IsVisible);
        Assert.False(Item(f, CommandIds.ConnectWithMcp).IsEnabled);
        Assert.Equal("Draft", f.Shell.ActiveTab?.CurrentText);
    }

    [AvaloniaFact]
    public async Task Reading_section_fold_and_layout_reset_reveal_their_effect()
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument("# Heading\nBody line\nMore text\n");
        Click(f, CommandIds.ViewReading);
        Click(f, CommandIds.FoldSection);
        await Until(() => f.Window.HeadingFolds?.AllFoldings.Any(x => x.IsFolded) == true);
        Assert.True(f.Window.EditorHost.IsVisible);
        Click(f, CommandIds.FoldSection);
        await Until(() => f.Window.HeadingFolds?.AllFoldings.Any(x => x.IsFolded) == false);
        Click(f, CommandIds.ToggleFocus);
        Click(f, CommandIds.ResetLayout);
        Assert.True(f.Window.Sidebar.IsVisible);
        Assert.True(f.Window.RightPanel.IsVisible);
        Click(f, CommandIds.ReadCurrentLine);
        Assert.Contains("Heading", Avalonia.Automation.AutomationProperties.GetName(f.Window.StatusPosition));
        Click(f, CommandIds.ReadDocumentStatus);
        Assert.Contains("unsaved", Avalonia.Automation.AutomationProperties.GetName(f.Window.StatusPosition));
    }

    [AvaloniaFact]
    public async Task File_and_edit_pickers_open_for_a_saved_workspace_note()
    {
        using var f = new DesktopFixture();
        var path = await f.WriteAsync("note.md", "# Heading\nBody");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var tab = await f.Shell.OpenFileAsync(path);
        foreach (var id in new[] { CommandIds.ChangeEncoding, CommandIds.ReopenWithEncoding,
            CommandIds.FindInWorkspace })
        {
            Click(f, id);
            Assert.NotNull(f.Window.Picker);
            f.Window.HideOverlay();
        }
        Click(f, CommandIds.ReviewSaveFragments);
        Assert.Contains("No leftover save files", f.Shell.StatusMessage);
        Click(f, CommandIds.Find);
        Assert.True(f.Window.FindBar.IsVisible);
        Assert.False(f.Window.ReplaceRow.IsVisible);
        Click(f, CommandIds.Replace);
        Assert.True(f.Window.ReplaceRow.IsVisible);
        Assert.False(tab!.IsDirty);
        Click(f, CommandIds.ChangeLineEnding);
        var endings = Assert.IsType<ContextMenu>(f.Window.StatusLineEnding.ContextMenu);
        Assert.True(endings.IsOpen);
        var windows = endings.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "CRLF (Windows)"));
        windows.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        endings.Close();
        Assert.Equal("# Heading\r\nBody", tab.CurrentText);
        Assert.Equal("# Heading\nBody", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public async Task Opening_a_folder_restores_the_hidden_file_tree()
    {
        using var f = new DesktopFixture();
        await f.WriteAsync("note.md", "# Note");
        if (f.Window.Sidebar.IsVisible) await f.Window.RunCommandAsync(CommandIds.ToggleSidebar);
        await f.Window.OpenFolderSelectionAsync(f.Docs);
        Dispatcher.UIThread.RunJobs();
        Assert.True(f.Window.Sidebar.IsVisible);
        Assert.True(f.Window.FileTree.IsVisible);
        Assert.Equal("Files", f.Window.ActiveNav);
        Click(f, CommandIds.CloseWorkspace);
        await Until(() => f.Shell.Workspace is null);
    }

    [AvaloniaFact]
    public async Task File_menu_saves_real_files_and_exits_without_discarding_changes()
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument("Example");
        var tab = f.Shell.ActiveTab!;
        var first = Path.Combine(f.Docs, "first.md");
        var second = Path.Combine(f.Docs, "copy.md");
        f.Dialogs.SavePath = first;
        Click(f, CommandIds.Save);
        await Until(() => tab.FilePath == first && !tab.IsDirty && !f.Shell.IsBusy);
        f.Dialogs.SavePath = second;
        Click(f, CommandIds.SaveAs);
        await Until(() => tab.FilePath == second && !tab.IsDirty && !f.Shell.IsBusy);
        Click(f, CommandIds.SelectAll);
        Click(f, CommandIds.Italic);
        Click(f, CommandIds.SaveAll);
        await Until(() => !tab.IsDirty && !f.Shell.IsBusy);
        Assert.Equal("Example", await File.ReadAllTextAsync(first, TestContext.Current.CancellationToken));
        Assert.Equal("*Example*", await File.ReadAllTextAsync(second, TestContext.Current.CancellationToken));
        Click(f, CommandIds.RevealInExplorer);
        Assert.Contains(second, f.Launcher.Revealed);
        Click(f, CommandIds.CloseTab);
        await Until(() => f.Shell.ActiveTab is null);
        Click(f, CommandIds.Exit);
        await Until(() => !f.Window.IsVisible);
    }

    [AvaloniaFact]
    public async Task Format_menu_updates_the_document_and_each_change_is_undoable()
    {
        using var f = new DesktopFixture();
        f.Window.CodeLanguagePicker = () => Task.FromResult<string?>("json");
        var commands = new[]
        {
            CommandIds.Bold, CommandIds.Italic, CommandIds.InlineCode, CommandIds.Strikethrough,
            CommandIds.Heading1, CommandIds.Heading2, CommandIds.Heading3, CommandIds.Heading4,
            CommandIds.Heading5, CommandIds.Heading6, CommandIds.Paragraph, CommandIds.ToggleQuote,
            CommandIds.ToggleBullet, CommandIds.ToggleNumbered, CommandIds.ToggleTask, CommandIds.ToggleTaskAtCaret,
            CommandIds.Indent, CommandIds.Outdent, CommandIds.InsertTable, CommandIds.InsertLink,
            CommandIds.InsertCodeBlock, CommandIds.InsertRule, CommandIds.FormatCodeBlock,
            CommandIds.MoveSectionUp, CommandIds.MoveSectionDown, CommandIds.PromoteSection, CommandIds.DemoteSection
        };
        foreach (var id in commands)
        {
            var (text, offset) = id switch
            {
                CommandIds.Paragraph => ("# Example", 2),
                CommandIds.Outdent => ("    Example", 4),
                CommandIds.ToggleTaskAtCaret => ("- [ ] Example", 6),
                CommandIds.FormatCodeBlock => ("```json\n{\"a\":1}\n```\n", 9),
                CommandIds.MoveSectionUp => ("# A\nfirst\n# B\nsecond\n", 12),
                CommandIds.MoveSectionDown => ("# A\nfirst\n# B\nsecond\n", 2),
                CommandIds.PromoteSection or CommandIds.DemoteSection => ("## Example\nbody\n", 3),
                _ => ("Example", 0)
            };
            f.Shell.NewDocument(text);
            var tab = f.Shell.ActiveTab!;
            var original = tab.CurrentText;
            f.Window.EditorControl.CaretOffset = offset;
            Click(f, id);
            await Until(() => tab.CurrentText != original);
            Click(f, CommandIds.Undo);
            Assert.Equal(original, tab.CurrentText);
        }
    }

    [AvaloniaFact]
    public async Task Document_dialogs_open_and_cancel_without_changing_the_file()
    {
        using var f = new DesktopFixture();
        var path = await f.WriteAsync("example.md", "Example");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var tab = await f.Shell.OpenFileAsync(path);
        foreach (var (id, type) in new[]
        {
            (CommandIds.ExportAs, typeof(ExportWindow)), (CommandIds.Settings, typeof(SettingsWindow)),
            (CommandIds.NewFromTemplate, typeof(StarterTemplatesWindow)), (CommandIds.Rename, typeof(FileNameWindow)),
            (CommandIds.CreateWorkspace, typeof(CreateItemWindow)), (CommandIds.NewFolder, typeof(CreateItemWindow)),
            (CommandIds.NewWorkspaceFile, typeof(CreateItemWindow)), (CommandIds.WorkspacePrivacy, typeof(PromptWindow)),
            (CommandIds.ClearFileHistory, typeof(PromptWindow)), (CommandIds.ClearWorkspaceHistory, typeof(PromptWindow)),
            (CommandIds.ClearRecent, typeof(PromptWindow)),
            (CommandIds.ReplaceInWorkspace, typeof(WorkspaceReplaceWindow)), (CommandIds.OpenUrl, typeof(OpenUrlWindow))
        })
        {
            Click(f, id);
            await Until(() => f.Window.OwnedWindows.Any(w => w.IsVisible && w.GetType() == type), id);
            f.Window.OwnedWindows.Single(w => w.GetType() == type).Close();
            await Until(() => f.Window.IsEnabled && !f.Window.OwnedWindows.Any(w => w.IsVisible && w.GetType() == type));
        }
        Assert.Same(tab, f.Shell.ActiveTab);
        Assert.Equal("Example", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
    }

    private static async Task Until(Func<bool> ready, string? action = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!ready() && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(ready(), action);
    }

    [AvaloniaFact]
    public async Task History_reports_the_unavailable_direction_and_preserves_a_missing_file_error()
    {
        using var f = new DesktopFixture();
        var a = await f.WriteAsync("first.md", "First");
        var b = await f.WriteAsync("second.md", "Second");
        await f.Shell.OpenFileAsync(a);
        await f.Shell.ActivateLinkAsync(new Tern.Rendering.Resources.LocalFile(b, null, false, true));
        Assert.True(f.Shell.CanGoBackInLinks);
        Click(f, CommandIds.LinkForward);
        Assert.Contains("no later note", f.Shell.StatusMessage);
        Click(f, CommandIds.LinkBack);
        await Until(() => f.Shell.CanGoForwardInLinks);
        Assert.Equal(a, f.Shell.ActiveTab?.FilePath);
        Click(f, CommandIds.LinkForward);
        await Until(() => f.Shell.CanGoBackInLinks);
        Assert.Equal(b, f.Shell.ActiveTab?.FilePath);
        File.Delete(a);
        Click(f, CommandIds.LinkBack);
        Assert.Contains("first.md", f.Shell.StatusMessage);
    }

    [AvaloniaFact]
    public async Task Theme_menu_and_zoom_controls_update_the_active_settings()
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument("Example");
        var themes = CommandSurfaceTests.Entries(f.Window.ApplicationMenu)
            .Where(item => item.GroupName == "Theme").ToArray();
        Assert.Equal(Enum.GetValues<ThemeChoice>().Length, themes.Length);
        foreach (var item in themes)
        {
            var choice = Enum.Parse<ThemeChoice>((string)item.Tag!);
            Click(f, (string)item.Tag!);
            Assert.Equal(choice, f.Shell.Settings.Theme);
            Assert.True(item.IsChecked);
            await f.WaitForSettingsAsync(s => s.Theme == choice);
        }
        var original = f.Shell.Settings.EditorFontSize;
        Click(f, CommandIds.ZoomIn);
        Assert.True(f.Shell.Settings.EditorFontSize > original);
        Click(f, CommandIds.ZoomOut);
        Assert.Equal(original, f.Shell.Settings.EditorFontSize);
        Click(f, CommandIds.ZoomOut);
        Click(f, CommandIds.ZoomReset);
        Assert.Equal(new AppSettings().EditorFontSize, f.Shell.Settings.EditorFontSize);
    }

    [AvaloniaFact]
    public async Task Help_menu_opens_the_requested_windows_without_applying_a_reset()
    {
        using var f = new DesktopFixture();
        foreach (var (id, type) in new[]
        {
            (CommandIds.Help, typeof(HelpWindow)), (CommandIds.Shortcuts, typeof(ShortcutsWindow)),
            (CommandIds.About, typeof(AboutWindow)), (CommandIds.Reset, typeof(ResetWindow))
        })
        {
            Click(f, id);
            await Until(() => f.Window.OwnedWindows.Any(w => w.IsVisible && w.GetType() == type));
            f.Window.OwnedWindows.Single(w => w.GetType() == type).Close();
            await Until(() => f.Window.IsEnabled && !f.Window.OwnedWindows.Any(w => w.IsVisible && w.GetType() == type));
        }
    }

    [AvaloniaFact]
    public async Task File_menu_opens_todays_note_and_closes_and_reopens_a_saved_file()
    {
        using var f = new DesktopFixture();
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        Click(f, CommandIds.OpenTodaysNote);
        await Until(() => f.Shell.ActiveTab?.FilePath is not null && !f.Shell.IsBusy);
        var path = f.Shell.ActiveTab!.FilePath!;
        Assert.True(File.Exists(path));
        Click(f, CommandIds.CloseDocuments);
        await Until(() => f.Shell.Tabs.Count == 0);
        Click(f, CommandIds.ReopenClosedTab);
        await Until(() => f.Shell.ActiveTab?.FilePath == path);
    }

    private static MenuItem Item(DesktopFixture f, string id) =>
        CommandSurfaceTests.Entries(f.Window.ApplicationMenu).Single(i => Equals(i.Tag, id));

    private static void Click(DesktopFixture f, string id)
    {
        Dispatcher.UIThread.RunJobs();
        var item = Item(f, id);
        Assert.True(item.IsEnabled, id);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Every_static_command_in_all_six_menus_dispatches_exactly_once()
    {
        using var f = new DesktopFixture();
        var received = new List<string>();
        f.Window.CommandExecutorOverride = id => { received.Add(id); return Task.CompletedTask; };
        var roots = f.Window.ApplicationMenu.Items.OfType<MenuItem>().ToArray();
        Assert.Equal(["File", "Edit", "Format", "View", "Go", "Help"],
            roots.Select(r => r.Header!.ToString()!.Replace("_", "", StringComparison.Ordinal)));
        foreach (var root in roots)
        {
            var commands = CommandSurfaceTests.Entries(root).Where(i => i.Tag is string id && f.Shell.Registry.TryGet(id, out _)).ToArray();
            Assert.NotEmpty(commands);
            foreach (var command in commands)
            {
                received.Clear();
                // Check the routed event binding independently of the current document's eligibility.
                command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal((string)command.Tag!, Assert.Single(received));
            }
        }
    }

    [AvaloniaFact]
    public async Task Library_menu_reveals_each_requested_view_even_when_the_sidebar_was_hidden()
    {
        using var f = new DesktopFixture();
        var file = await f.WriteAsync("shopping.md", "# Shopping\n\n- [ ] Milk\n");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        Assert.NotNull(await f.Shell.OpenFileAsync(file));
        foreach (var (id, nav) in new[]
        {
            (CommandIds.LibraryRecent, "Recent"), (CommandIds.LibraryFiles, "Files"),
            (CommandIds.LibrarySearch, "Search"), (CommandIds.LibraryBacklinks, "Backlinks"),
            (CommandIds.LibraryBrokenLinks, "Broken"), (CommandIds.LibraryTags, "Tags"),
            (CommandIds.LibraryGraph, "Graph"), (CommandIds.LibraryMentions, "Mentions"),
            (CommandIds.LibraryTasks, "Tasks")
        })
        {
            if (f.Window.Sidebar.IsVisible) await f.Window.RunCommandAsync(CommandIds.ToggleSidebar);
            Assert.False(f.Window.Sidebar.IsVisible);
            Click(f, id);
            Assert.Equal(nav, f.Window.ActiveNav);
            Assert.True(f.Window.Sidebar.IsVisible, id);
        }
    }

    [AvaloniaFact]
    public void View_library_from_focus_mode_restores_the_panel()
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument("Example");
        Assert.True(f.Window.Sidebar.IsVisible);
        Click(f, CommandIds.ToggleFocus);
        Assert.False(f.Window.Sidebar.IsVisible);
        Click(f, CommandIds.ToggleSidebar);
        Assert.True(f.Window.Sidebar.IsVisible);
        Assert.False(Item(f, CommandIds.ToggleFocus).IsChecked);
    }

    [AvaloniaFact]
    public void Reading_view_edit_commands_show_the_source_selection_before_editing()
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument("Example");
        Click(f, CommandIds.ViewReading);
        Click(f, CommandIds.SelectAll);
        Assert.True(f.Window.EditorHost.IsVisible);
        Assert.Equal("Example", f.Window.EditorControl.SelectedText);
    }

    [AvaloniaFact]
    public void Real_menu_clicks_edit_undo_navigate_and_open_search()
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument("Example");
        var first = f.Shell.ActiveTab!;
        Click(f, CommandIds.SelectAll);
        Click(f, CommandIds.Bold);
        Assert.Equal("**Example**", first.CurrentText);
        Click(f, CommandIds.Undo);
        Assert.Equal("Example", first.CurrentText);
        Click(f, CommandIds.Redo);
        Assert.Equal("**Example**", first.CurrentText);
        Click(f, CommandIds.NewFile);
        var second = f.Shell.ActiveTab!;
        Assert.NotSame(first, second);
        Click(f, CommandIds.PreviousTab);
        Assert.Same(first, f.Shell.ActiveTab);
        Click(f, CommandIds.NextTab);
        Assert.Same(second, f.Shell.ActiveTab);
        foreach (var id in new[] { CommandIds.QuickOpen, CommandIds.GoToHeading, CommandIds.GoToLine, CommandIds.CommandPalette })
        {
            Click(f, id);
            Assert.NotNull(f.Window.Picker);
            f.Window.HideOverlay();
        }
    }
}
