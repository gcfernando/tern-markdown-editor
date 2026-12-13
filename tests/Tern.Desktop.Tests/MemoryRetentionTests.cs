using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Shell;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed partial class AIWritingWorkflowTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closed_assistant_windows_and_workspaces_are_released_from_memory(bool namedWorkspace)
    {
        using var f = Fixture((_, _) => Task.FromResult(Models()));
        await f.WriteAsync("notes/a.md", "# A\n\nLaunch notes.");
        var folder = Path.Combine(f.Docs, "notes");
        var windows = new List<WeakReference>();
        var sessions = new List<WeakReference>();
        const int cycles = 100;
        for (var round = 0; round < cycles; round++)
        {
            sessions.Add(await OpenAndCloseWorkspace(f, folder, namedWorkspace));
            Dispatcher.UIThread.RunJobs();
            if ((round + 1) % 20 != 0) continue;

            // The framework may briefly keep the most recent window for focus.
            Assert.True(await Released(sessions), $"{sessions.Count(item => item.IsAlive)} of {round + 1} closed workspaces stayed in memory.");
        }
    }

    [AvaloniaFact]
    public async Task Closed_main_windows_and_shells_do_not_accumulate()
    {
        var windows = new List<WeakReference>();
        var shells = new List<WeakReference>();
        var tabs = new List<Tern.App.Documents.DocumentTab>();
        for (var round = 0; round < 5; round++)
        {
            var (window, shell, tab) = await OpenAndCloseMainWindow();
            shells.Add(shell);
            tabs.Add(tab);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(windows.Count(item => item.IsAlive) <= 1, $"{windows.Count(item => item.IsAlive)} of 5 closed main windows stayed in memory.");
        await Released(shells);
        Assert.True(shells.Count(item => item.IsAlive) <= 1, $"{shells.Count(item => item.IsAlive)} of 5 closed shells stayed in memory.");
        GC.KeepAlive(tabs);
    }

    [AvaloniaFact]
    public async Task Closed_help_settings_and_replaced_overlays_do_not_accumulate()
    {
        using var f = new DesktopFixture();
        f.Shell.NewDocument("Synthetic retention note");
        var guides = new List<WeakReference>();
        var settings = new List<WeakReference>();
        var overlays = new List<WeakReference>();
        for (var round = 0; round < 100; round++)
        {
            var (guide, setting, overlay) = await OpenAndCloseSurfaces(f);
            guides.Add(guide);
            settings.Add(setting);
            overlays.Add(overlay);
            if ((round + 1) % 20 != 0) continue;

            await Released(guides);
            Assert.True(guides.Count(item => item.IsAlive) <= 1, $"{guides.Count(item => item.IsAlive)} of {round + 1} closed guides stayed in memory.");
            await Released(settings);
            Assert.True(settings.Count(item => item.IsAlive) <= 1, $"{settings.Count(item => item.IsAlive)} of {round + 1} closed settings windows stayed in memory.");
            await Released(overlays);
            Assert.True(overlays.Count(item => item.IsAlive) <= 1, $"{overlays.Count(item => item.IsAlive)} of {round + 1} dismissed overlays stayed in memory.");
        }
    }

    [AvaloniaFact]
    public async Task Closed_and_reopened_tabs_do_not_accumulate()
    {
        using var f = new DesktopFixture();
        var path = await f.WriteAsync("notes/retention.md", "# Retention\n\nSynthetic content.");
        var tabs = new List<WeakReference>();
        for (var round = 0; round < 100; round++)
        {
            tabs.Add(await OpenAndCloseTab(f, path));
            if ((round + 1) % 20 != 0) continue;

            Assert.True(await Released(tabs), $"{tabs.Count(item => item.IsAlive)} of {round + 1} closed tabs stayed in memory.");
        }
    }

    [AvaloniaFact]
    public async Task Closed_tab_is_released_after_the_open_documents_picker_is_dismissed()
    {
        using var f = new DesktopFixture();
        var path = await f.WriteAsync("notes/picker-retention.md", "# Picker retention\n\nSynthetic content.");
        var tab = await OpenPickerAndCloseTab(f, path);

        Assert.True(await Released([tab]), "The dismissed open-documents picker retained the closed tab.");
    }

    [AvaloniaFact]
    public async Task Closed_tab_is_released_while_the_open_documents_picker_remains_open()
    {
        using var f = new DesktopFixture();
        var path = await f.WriteAsync("notes/picker-close-retention.md", "# Picker close\n\nSynthetic content.");
        var tab = await CloseTabFromPicker(f, path);

        Assert.True(f.Window.IsOverlayOpen);
        Assert.True(await Released([tab]), "The open-documents picker retained the tab it closed.");
    }

    [AvaloniaFact]
    public async Task Closed_tab_is_released_after_the_reference_selector_is_opened()
    {
        using var f = new DesktopFixture();
        var path = await f.WriteAsync("notes/reference-retention.md", "# Reference\n\nSynthetic content.");
        var tab = await OpenReferenceAndCloseTab(f, path);

        Assert.True(await Released([tab]), "The reference selector retained the closed tab.");
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Closed_workspace_or_folder_is_released_after_picker_dismissal_or_scope_change(bool namedWorkspace, bool dismissFirst)
    {
        using var f = Fixture((_, _) => Task.FromResult(Models()));
        await f.WriteAsync("notes/a.md", "# A\n\nLaunch notes.");
        var folder = Path.Combine(f.Docs, "notes");
        var reference = await SearchAndCloseWorkspace(f, folder, namedWorkspace, dismissFirst);

        Assert.True(await Released([reference]), "The closed workspace or folder is retained by its former picker.");
        if (!dismissFirst) f.Window.HideOverlay();
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Closed_workspace_is_released_after_sidebar_search_even_when_another_section_is_visible(bool switchAway)
    {
        using var f = Fixture((_, _) => Task.FromResult(Models()));
        await f.WriteAsync("notes/a.md", "# A\n\nLaunch notes.");
        var reference = await SearchSidebarAndCloseWorkspace(f, Path.Combine(f.Docs, "notes"), switchAway);

        Assert.True(await Released([reference]), "The closed workspace is retained by its former sidebar search.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> SearchAndCloseWorkspace(DesktopFixture f, string folder, bool namedWorkspace, bool dismissFirst)
    {
        Assert.True(namedWorkspace
            ? await f.Shell.OpenWorkspaceAsync(folder, recordRecent: false)
            : await f.Shell.OpenFolderAsync(folder, recordRecent: false), f.Shell.StatusMessage);
        var workspace = f.Shell.Workspace!;
        var reference = new WeakReference(workspace);
        if (namedWorkspace) await f.Window.RunCommandAsync(CommandIds.FindInWorkspace);
        else f.Window.ShowQuickOpen("a");
        var picker = Assert.IsType<QuickPicker>(f.Window.Picker);
        picker.Input.Text = namedWorkspace ? "Launch" : "a";
        await picker.QueryWork;
        if (dismissFirst) f.Window.HideOverlay();
        Assert.True(await f.Shell.CloseWorkspaceAsync(workspace));
        await workspace.TeardownCompleted.WaitAsync(TimeSpan.FromSeconds(10));
        if (!dismissFirst)
        {
            Assert.True(f.Window.IsOverlayOpen);
            Assert.Equal(PickerPresentationState.Error, picker.State);
        }
        return reference;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> SearchSidebarAndCloseWorkspace(DesktopFixture f, string folder, bool switchAway)
    {
        Assert.True(await f.Shell.OpenWorkspaceAsync(folder, recordRecent: false));
        var workspace = f.Shell.Workspace!;
        var reference = new WeakReference(workspace);
        f.Window.ShowSearchResults("Launch");
        await f.Window.SidebarSearchWork;
        if (switchAway) await f.Window.ShowNavAsync("Files");
        Assert.True(await f.Shell.CloseWorkspaceAsync(workspace));
        await workspace.TeardownCompleted.WaitAsync(TimeSpan.FromSeconds(10));
        return reference;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(WeakReference Guide, WeakReference Settings, WeakReference Overlay)> OpenAndCloseSurfaces(DesktopFixture f)
    {
        var guide = HelpWindow.ShowFor(f.Window, () => f.Window.CreateHelpWindow());
        var guideReference = new WeakReference(guide);
        guide.Close();
        var settings = new SettingsWindow(f.Shell.Settings, f.Shell.Registry);
        settings.Show(f.Window);
        var settingsReference = new WeakReference(settings);
        settings.Close();
        await f.Window.RunCommandAsync(CommandIds.Welcome);
        var overlay = Assert.Single(f.Window.OverlayLayer.Children.OfType<Border>());
        var overlayReference = new WeakReference(overlay);
        f.Window.HideOverlay();
        Dispatcher.UIThread.RunJobs();
        return (guideReference, settingsReference, overlayReference);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> OpenAndCloseTab(DesktopFixture f, string path)
    {
        var tab = Assert.IsType<Tern.App.Documents.DocumentTab>(await f.Shell.OpenFileAsync(path));
        var reference = new WeakReference(tab);
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.True(await f.Shell.CloseTabAsync(tab));
        Dispatcher.UIThread.RunJobs();
        return reference;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> OpenPickerAndCloseTab(DesktopFixture f, string path)
    {
        var tab = Assert.IsType<Tern.App.Documents.DocumentTab>(await f.Shell.OpenFileAsync(path));
        var reference = new WeakReference(tab);
        f.Window.FindControl<Button>("OpenDocumentsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.NotEmpty(Assert.IsType<QuickPicker>(f.Window.Picker).Results.Items);
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        f.Window.HideOverlay();
        Assert.True(await f.Shell.CloseTabAsync(tab));
        Dispatcher.UIThread.RunJobs();
        return reference;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> CloseTabFromPicker(DesktopFixture f, string path)
    {
        var tab = Assert.IsType<Tern.App.Documents.DocumentTab>(await f.Shell.OpenFileAsync(path));
        var reference = new WeakReference(tab);
        f.Window.FindControl<Button>("OpenDocumentsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var picker = Assert.IsType<QuickPicker>(f.Window.Picker);
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var close = Assert.Single(picker.Results.GetVisualDescendants().OfType<Button>(), button =>
            Avalonia.Automation.AutomationProperties.GetName(button) == "Close document " + tab.DisplayName);
        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => !f.Shell.Tabs.Contains(tab) && picker.Results.ItemCount == 0);
        Dispatcher.UIThread.RunJobs();
        return reference;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> OpenReferenceAndCloseTab(DesktopFixture f, string path)
    {
        var tab = Assert.IsType<Tern.App.Documents.DocumentTab>(await f.Shell.OpenFileAsync(path));
        var reference = new WeakReference(tab);
        f.Window.Width = 1600;
        f.Window.ToggleReferencePane();
        f.Window.ReferenceTabs.IsDropDownOpen = true;
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(f.Window.ReferenceTabs.ContainerFromItem(tab));
        f.Window.ReferenceTabs.IsDropDownOpen = false;
        Assert.True(await f.Shell.CloseTabAsync(tab));
        Dispatcher.UIThread.RunJobs();
        return reference;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<(WeakReference Window, WeakReference Shell, Tern.App.Documents.DocumentTab Tab)> OpenAndCloseMainWindow()
    {
        var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("notes/retention.md", "# Retention\n\nA synthetic note.");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(Path.GetDirectoryName(path)!));
        var tab = Assert.IsType<Tern.App.Documents.DocumentTab>(await fixture.Shell.OpenFileAsync(path));
        var window = new WeakReference(fixture.Window);
        var shell = new WeakReference(fixture.Shell);
        fixture.Dispose();
        Assert.False(fixture.Window.IsVisible, "The fixture must finish closing the main window.");
        return (window, shell, tab);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> OpenAndCloseWorkspace(DesktopFixture f, string folder, bool namedWorkspace)
    {
        Assert.True(namedWorkspace
            ? await f.Shell.OpenWorkspaceAsync(folder, recordRecent: false)
            : await f.Shell.OpenFolderAsync(folder, recordRecent: false));
        var session = f.Shell.Workspace!;
        var reference = new WeakReference(session);
        Assert.True(await f.Shell.CloseWorkspaceAsync(session));
        return reference;
    }

    [AvaloniaFact]
    public async Task Wizard_page_swaps_do_not_retain_earlier_step_indicators()
    {
        using var f = new DesktopFixture();
        var window = new MCPConnectionsWindow(f.Docs);
        var released = new List<WeakReference>();
        try
        {
            window.Show(f.Window);
            Dispatcher.UIThread.RunJobs();
            window.GetVisualDescendants().OfType<TextBox>().Single(box =>
                Avalonia.Automation.AutomationProperties.GetName(box) == "MCP server endpoint").Text = "https://example.test/mcp";
            var next = window.GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == "Next");
            var back = window.GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == "Back");
            for (var round = 0; round < 25; round++)
            {
                released.AddRange(SwapPages(window, next, back));
                Dispatcher.UIThread.RunJobs();
            }
            Assert.True(released.Count >= 50);
            Assert.True(await Released(released), $"{released.Count(item => item.IsAlive)} of {released.Count} replaced wizard step indicators stayed in memory.");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Wizard_dialog_page_controls_are_released_after_navigation_and_close()
    {
        using var f = new DesktopFixture();
        var closed = new List<List<WeakReference>>();
        for (var round = 0; round < 6; round++) closed.Add(OpenNavigateAndCloseWizard(f));
        var references = closed.Take(closed.Count - 1).SelectMany(item => item).ToList();
        Assert.True(references.Count > 500);
        Assert.True(await Released(references), $"{references.Count(item => item.IsAlive)} of {references.Count} controls from closed wizard dialogs stayed in memory.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> OpenNavigateAndCloseWizard(DesktopFixture f)
    {
        var references = new List<WeakReference>();
        var window = new MCPConnectionsWindow(f.Docs);
        window.Show(f.Window);
        Dispatcher.UIThread.RunJobs();
        window.GetVisualDescendants().OfType<TextBox>().Single(box =>
            Avalonia.Automation.AutomationProperties.GetName(box) == "MCP server endpoint").Text = "https://example.test/mcp";
        var next = window.GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == "Next");
        var back = window.GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == "Back");
        for (var round = 0; round < 3; round++)
        {
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            references.AddRange(window.GetVisualDescendants().Select(control => new WeakReference(control)));
            back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        references.Add(new WeakReference(window));
        window.Close();
        Dispatcher.UIThread.RunJobs();
        return references;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> SwapPages(MCPConnectionsWindow window, Button next, Button back)
    {
        var steps = window.GetVisualDescendants().OfType<ContentControl>()
            .Single(control => control.GetType() == typeof(ContentControl) && control.Content is Control);
        var old = new List<WeakReference> { new(steps.Content) };
        next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        old.Add(new WeakReference(steps.Content));
        back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        return old;
    }

    /// <summary>
    /// QA-05 scripted soak: a short synthetic stand-in for a workday (edit, save, close, workspace and overlay churn).
    /// It does not replace the unverified 8-hour native session; it only checks plateau behaviour of a few rounds.
    /// </summary>
    [AvaloniaFact]
    public async Task Scripted_soak_keeps_live_heap_handles_and_closed_owners_on_a_plateau()
    {
        using var f = new DesktopFixture();
        var source = string.Concat(Enumerable.Repeat("# Heading\n\nSynthetic paragraph with [link](other.md).\n\n- [ ] task\n\n", 3_000));
        var path = await f.WriteAsync("soak/note.md", source);
        await f.WriteAsync("soak/other.md", "# Other");
        var folder = Path.GetDirectoryName(path)!;
        // A directory recorded as a named workspace cannot also be opened as a plain folder.
        var plainNote = await f.WriteAsync("plain-soak/note.md", source);
        await f.WriteAsync("plain-soak/other.md", "# Other");
        var plainFolder = Path.GetDirectoryName(plainNote)!;
        var tabs = new List<WeakReference>();
        var sessions = new List<WeakReference>();
        var heap = new List<long>();
        var handles = new List<int>();
        const int rounds = 30, warmup = 6;
        for (var round = 0; round < rounds; round++)
        {
            var namedWorkspace = round % 2 == 0;
            tabs.Add(await EditSaveAndCloseTab(f, namedWorkspace ? path : plainNote, round));
            sessions.Add(await OpenAndCloseWorkspace(f, namedWorkspace ? folder : plainFolder, namedWorkspace));
            await OpenAndCloseSurfaces(f);
            Dispatcher.UIThread.RunJobs();
            if (round + 1 < warmup || (round + 1 - warmup) % 12 != 0) continue;

            Assert.True(await Released(tabs), $"{tabs.Count(item => item.IsAlive)} of {round + 1} closed tabs stayed in memory.");
            Assert.True(await Released(sessions), $"{sessions.Count(item => item.IsAlive)} of {round + 1} closed workspaces stayed in memory.");
            heap.Add(GC.GetTotalMemory(forceFullCollection: true));
            handles.Add(System.Diagnostics.Process.GetCurrentProcess().HandleCount);
        }

        Assert.Equal(3, heap.Count);
        Assert.True(heap[^1] <= heap[0] + 64L * 1024 * 1024, $"Live managed heap grew from {heap[0]:N0} to {heap[^1]:N0} bytes over {rounds - warmup} rounds.");
        Assert.True(handles[^1] <= handles[0] + 300, $"Process handles grew from {handles[0]} to {handles[^1]}.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> EditSaveAndCloseTab(DesktopFixture f, string path, int round)
    {
        var tab = Assert.IsType<Tern.App.Documents.DocumentTab>(await f.Shell.OpenFileAsync(path));
        var reference = new WeakReference(tab);
        f.Window.UpdateLayout();
        f.Window.EditorControl.TextArea.Focus();
        f.Window.EditorControl.TextArea.RaiseEvent(new Avalonia.Input.TextInputEventArgs
        { RoutedEvent = Avalonia.Input.InputElement.TextInputEvent, Text = $"edit {round} " });
        Dispatcher.UIThread.RunJobs();
        Assert.True(await f.Shell.SaveTabAsync(tab));
        Assert.True(await f.Shell.CloseTabAsync(tab));
        Dispatcher.UIThread.RunJobs();
        return reference;
    }

    private static async Task<bool> Released(List<WeakReference> references)
    {
        for (var attempt = 0; attempt < 40 && references.Any(item => item.IsAlive); attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(25);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        return references.All(item => !item.IsAlive);
    }

}
