using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Settings;
using Tern.Desktop.Services;

namespace Tern.Desktop.Tests;

public sealed class WritingSpaceTests
{
    [AvaloniaFact]
    public async Task Empty_startup_and_last_close_show_home_but_blank_tabs_never_do()
    {
        using var f = new DesktopFixture();
        await Startup.RunAsync(f.Window, f.Shell, []);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(f.Shell.Tabs);
        Assert.True(f.Window.EmptyText.IsEffectivelyVisible);
        Assert.False(f.Window.DocumentActions.IsVisible);
        Assert.False(f.Window.EditorHost.IsVisible);
        Assert.False(f.Window.PreviewHost.IsVisible);
        Assert.False(f.Window.StatusProtection.IsVisible);
        Assert.False(f.Window.InspectorContent.IsVisible);

        var create = f.Window.EmptyText.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, CommandIds.NewFile));
        Assert.True(create.IsFocused);
        create.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var draft = Assert.Single(f.Shell.Tabs);
        Assert.True(f.Window.EditorControl.TextArea.IsKeyboardFocusWithin,
            $"Mode {f.Shell.ViewMode}, editor visible {f.Window.EditorHost.IsEffectivelyVisible}, focus {f.Window.FocusManager?.GetFocusedElement()}");
        Assert.True(f.Window.DocumentActions.IsVisible);
        Assert.False(f.Window.EmptyText.IsVisible);
        f.Window.EditorControl.Document.Insert(0, "Test");
        f.Window.EditorControl.Document.Remove(0, 4);
        foreach (var mode in new[] { ViewMode.Source, ViewMode.Reading, ViewMode.Split })
        {
            f.Shell.ViewMode = mode;
            Dispatcher.UIThread.RunJobs();
            Assert.False(f.Window.EmptyText.IsVisible);
        }

        await f.Window.RunCommandAsync(CommandIds.NewFile);
        Assert.Equal(2, f.Shell.Tabs.Count);
        Assert.True(await f.Shell.CloseTabAsync(f.Shell.ActiveTab!));
        Assert.False(f.Window.EmptyText.IsVisible);
        Assert.True(await f.Shell.CloseTabAsync(draft));
        Assert.True(f.Window.EmptyText.IsVisible);
        Assert.Equal(ViewMode.Split, f.Shell.ViewMode);
    }

    [AvaloniaFact]
    public async Task Opening_an_empty_file_at_launch_and_replaying_quick_start_keep_home_hidden()
    {
        using var f = new DesktopFixture();
        var path = await f.WriteAsync("empty.md", "");
        await Startup.RunAsync(f.Window, f.Shell, [path]);
        Assert.Equal(path, Assert.Single(f.Shell.Tabs).FilePath);
        Assert.False(f.Window.EmptyText.IsVisible);
        await f.Window.RunCommandAsync(CommandIds.Welcome);
        Assert.True(f.Window.OverlayLayer.IsVisible);
        Assert.DoesNotContain(f.Window.OverlayLayer.GetVisualDescendants().OfType<TextBlock>(),
            t => t.Text is "Your writing space" or "Recent documents");
        f.Window.HideOverlay();
        Assert.False(f.Window.EmptyText.IsVisible);
    }

    [AvaloniaFact]
    public async Task Home_lists_five_recent_files_and_refreshes_when_history_is_cleared()
    {
        using var f = new DesktopFixture();
        Button[] RecentButtons() => f.Window.EmptyText.GetVisualDescendants().OfType<Button>()
            .Where(b => AutomationProperties.GetName(b)?.StartsWith("Open " + f.Docs, StringComparison.Ordinal) == true).ToArray();
        Assert.Empty(RecentButtons());
        f.Shell.Recent.AddWorkspace(f.Docs);
        f.Shell.Recent.AddUrl("https://example.test/online.md");
        for (int i = 0; i < 6; i++)
            f.Shell.Recent.AddFile(await f.WriteAsync($"note-{i}.md", "# Recent"));
        Dispatcher.UIThread.RunJobs();
        var buttons = RecentButtons();
        Assert.Equal(5, buttons.Length);
        var path = Path.Combine(f.Docs, "note-5.md");
        Assert.Equal("Open " + path, AutomationProperties.GetName(buttons[0]));
        buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 200 && f.Shell.ActiveTab is null; i++) await Task.Delay(10);
        Assert.Equal(path, Assert.Single(f.Shell.Tabs).FilePath);
        Assert.False(f.Window.EmptyText.IsVisible);
        Assert.True(await f.Shell.CloseTabAsync(f.Shell.ActiveTab!));
        Assert.True(f.Window.EmptyText.IsVisible);
        f.Shell.Recent.ClearAll();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(RecentButtons());
    }
}
