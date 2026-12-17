using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Shell;

namespace Tern.Desktop.Tests;

public sealed class TabContextTests
{
    [AvaloniaFact]
    public async Task Saved_tab_context_copies_and_reveals_its_path_and_go_reopens_a_closed_file()
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("target.md", "# Target");
        var target = await fixture.Shell.OpenFileAsync(path);
        fixture.Shell.NewDocument("Other unsaved work");
        Settle(fixture);
        var owner = Assert.Single(fixture.Window.TabStrip.GetVisualDescendants().OfType<StackPanel>(),
            panel => ReferenceEquals(panel.DataContext, target) && panel.ContextMenu is not null);
        var menu = owner.ContextMenu!;
        menu.Open(owner); Settle(fixture);
        MenuItem Action(string tag) => Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, tag));
        Assert.EndsWith("…", Action("tab.rename").Header!.ToString());
        Action("tab.copyPath").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(path, await fixture.Window.Clipboard!.TryGetTextAsync());
        Action("tab.reveal").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal([path], fixture.Launcher.Revealed);
        Action("tab.close").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Settle(fixture);
        Assert.DoesNotContain(target, fixture.Shell.Tabs);
        Assert.Equal("Other unsaved work", fixture.Shell.ActiveTab!.CurrentText);
        menu.Close();
        await fixture.Window.RunCommandAsync(CommandIds.ReopenClosedTab);
        for (var attempt = 0; attempt < 100 && fixture.Shell.ActiveTab?.FilePath != path; attempt++)
        { await Task.Delay(10, TestContext.Current.CancellationToken); Settle(fixture); }
        Assert.Equal(path, fixture.Shell.ActiveTab!.FilePath);
        Assert.Equal("# Target", fixture.Shell.ActiveTab.CurrentText);
        Assert.Contains(fixture.Shell.Tabs, tab => tab.CurrentText == "Other unsaved work" && tab.IsDirty);
        menu.Close();
    }

    [AvaloniaFact]
    public async Task Git_menu_is_disabled_with_a_reason_for_unsaved_tabs_and_files_outside_a_repository()
    {
        using var fixture = new DesktopFixture();
        var unsaved = fixture.Shell.NewDocument("draft");
        var (enabled, tip) = await fixture.Window.GitMenuStateAsync(unsaved);
        Assert.False(enabled);
        Assert.Contains("Save this file first", tip);

        var path = await fixture.WriteAsync("in-repo.md", "# Saved");
        var saved = await fixture.Shell.OpenFileAsync(path);
        Assert.False((await fixture.Window.GitMenuStateAsync(saved)).Enabled);

        var missing = new Tern.Desktop.ViewModels.SideRow("gone.md", "", Path.Combine(Path.GetTempPath(), "gone.md"), 0, IsMissing: true);
        var (missingEnabled, missingTip) = await fixture.Window.GitMenuStateAsync(missing);
        Assert.False(missingEnabled);
        Assert.Contains("missing", missingTip);
        var online = new Tern.Desktop.ViewModels.SideRow("cloud.md", "", path, 0, IsOnline: true);
        Assert.Contains("online-only", (await fixture.Window.GitMenuStateAsync(online)).Tip);
    }

    [AvaloniaTheory]
    [InlineData("tab.close", 2)]
    [InlineData("tab.closeAll", 0)]
    [InlineData("tab.closeRight", 2)]
    [InlineData("tab.closeOthers", 1)]
    public void Tab_context_actions_use_the_clicked_tab_and_preserve_cancel(string tag, int expected)
    {
        using var fixture = new DesktopFixture();
        fixture.Shell.NewDocument("first");
        var target = fixture.Shell.NewDocument("target");
        fixture.Shell.NewDocument("last");
        Settle(fixture);
        var strip = fixture.Window.FindControl<ListBox>("TabStrip")!;
        var owner = Assert.Single(strip.GetVisualDescendants().OfType<StackPanel>(),
            p => ReferenceEquals(p.DataContext, target) && p.ContextMenu is not null);
        var menu = owner.ContextMenu!;
        menu.Open(owner);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["open", "tab.rename", "move", "duplicate", "download", "tab.copyPath", "tab.reveal", "git",
            "tab.close", "tab.closeRight", "tab.closeOthers", "tab.closeAll", "forget", "recycle"],
            menu.Items.OfType<MenuItem>().Select(item => item.Tag));
        Assert.All(menu.Items.OfType<MenuItem>(), item => Assert.NotNull(item.Icon));
        Assert.Equal(4, menu.Items.OfType<Separator>().Count());
        Assert.DoesNotContain(menu.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>(), bar => bar.IsEffectivelyVisible);
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            var top = item.TranslatePoint(default, menu)!.Value.Y;
            Assert.InRange(top, 0, menu.Bounds.Height - item.Bounds.Height + 1);
        }
        var action = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, tag));
        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Settle(fixture);
        Assert.Equal(3, fixture.Shell.Tabs.Count);
        Assert.Contains(target, fixture.Shell.Tabs);
        fixture.Dialogs.SaveChoice = SaveChoice.Discard;
        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Settle(fixture);
        Assert.Equal(expected, fixture.Shell.Tabs.Count);
        menu.Close();
    }

    [AvaloniaFact]
    public void Arrow_navigation_scrolls_overflow_and_selected_tab_is_brought_back_into_view()
    {
        using var fixture = new DesktopFixture();
        fixture.Window.Width = 1000;
        var first = fixture.Shell.NewDocument();
        for (var index = 0; index < 15; index++) fixture.Shell.NewDocument();
        Settle(fixture);
        var strip = fixture.Window.FindControl<ListBox>("TabStrip")!;
        var scroll = Assert.Single(strip.GetVisualDescendants().OfType<ScrollViewer>());
        var left = fixture.Window.FindControl<Button>("TabsPrevious")!;
        var right = fixture.Window.FindControl<Button>("TabsNext")!;
        Assert.True(left.IsEnabled);
        var previous = scroll.Offset.X;
        left.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(fixture);
        Assert.True(scroll.Offset.X < previous);
        strip.SelectedItem = first;
        Settle(fixture);
        Assert.InRange(scroll.Offset.X, 0, .5);
        Assert.False(left.IsEnabled);
        Assert.True(right.IsEnabled);
        var container = strip.ContainerFromItem(first)!;
        var selectedPoint = container.TranslatePoint(default, scroll)!.Value;
        Assert.True(selectedPoint.X >= 0 && selectedPoint.X + container.Bounds.Width <= scroll.Bounds.Width);
        right.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(fixture);
        Assert.True(scroll.Offset.X > 0);
        var folder = Path.Combine(Screenshots.Folder, "tabs"); Directory.CreateDirectory(folder);
        using var bitmap = fixture.Window.CaptureRenderedFrame(); Assert.NotNull(bitmap);
        using var stream = File.Create(Path.Combine(folder, "tab-arrow-overflow.png"));
        bitmap.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private static void Settle(DesktopFixture fixture)
    { Dispatcher.UIThread.RunJobs(); fixture.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
}
