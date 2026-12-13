using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Tern.Desktop.Tests;

public sealed class TabStripLayoutStabilityTests
{
    [AvaloniaFact]
    public async Task Every_list_uses_the_resilient_virtualizing_panel()
    {
        using var f = new DesktopFixture();
        await f.Shell.OpenFileAsync(await f.WriteAsync("one.md", "# One\n\n[a](a.md)"));
        f.Window.UpdateLayout();
        foreach (var name in new[] { "TabStrip", "OutlineList", "LinkList" })
            Assert.IsType<Tern.Desktop.Views.ResilientVirtualizingStackPanel>(f.Window.FindControl<ListBox>(name)!.ItemsPanel.Build());
    }

    [AvaloniaFact]
    public async Task Repeating_the_Settings_or_Shortcuts_command_never_stacks_a_second_dialog()
    {
        using var f = new DesktopFixture();
        var settings = Enumerable.Range(0, 4).Select(_ => f.Window.RunCommandAsync(Tern.App.Commands.CommandIds.Settings)).ToArray();
        var shortcuts = Enumerable.Range(0, 4).Select(_ => f.Window.RunCommandAsync(Tern.App.Commands.CommandIds.Shortcuts)).ToArray();
        for (var i = 0; i < 40; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25, TestContext.Current.CancellationToken); }
        Assert.Single(f.Window.OwnedWindows.OfType<Tern.Desktop.Views.SettingsWindow>());
        Assert.Single(f.Window.OwnedWindows.OfType<Tern.Desktop.Views.ShortcutsWindow>());
        foreach (var w in f.Window.OwnedWindows.ToArray()) w.Close();
        await Task.WhenAll(settings.Concat(shortcuts)).WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
    }

    [AvaloniaFact]
    public async Task Inspector_lists_survive_rapid_document_switching_and_filtering()
    {
        using var f = new DesktopFixture();
        static string Doc(int n) => string.Join("\n\n", Enumerable.Range(0, n).Select(i => $"## Head {i}\n\n[Link {i}](t{i}.md)"));
        var a = await f.WriteAsync("many.md", Doc(60));
        var b = await f.WriteAsync("few.md", Doc(3));
        var c = await f.WriteAsync("none.md", "plain");
        var search = f.Window.FindControl<TextBox>("LinksSearchBox")!;
        for (var round = 0; round < 6; round++)
            foreach (var index in new[] { 0, 1 })
            {
                f.Window.InspectorContent.SelectedIndex = index;
                foreach (var path in new[] { a, b, c, a, c, b })
                {
                    await f.Shell.OpenFileAsync(path);
                    Dispatcher.UIThread.RunJobs(); f.Window.UpdateLayout();
                    if (f.Window.LinkList.Items.Count > 5) f.Window.LinkList.SelectedIndex = 40;
                    search.Text = round % 2 == 0 ? "link 1" : "";
                    f.Window.UpdateLayout();
                    await Task.Delay(30, TestContext.Current.CancellationToken);
                    Dispatcher.UIThread.RunJobs(); f.Window.UpdateLayout();
                }
            }
        Assert.NotNull(f.Window.LinkList);
    }

    [AvaloniaFact]
    public async Task Opening_closing_and_switching_tabs_never_breaks_tab_strip_layout()
    {
        using var f = new DesktopFixture();
        var paths = new List<string>();
        for (var i = 0; i < 40; i++) paths.Add(await f.WriteAsync($"doc{i}.md", $"# Doc {i}"));
        var strip = f.Window.TabStrip;
        void Settle() { Dispatcher.UIThread.RunJobs(); f.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); f.Window.UpdateLayout(); }

        for (var round = 0; round < 3; round++)
        {
            foreach (var path in paths) { await f.Shell.OpenFileAsync(path); Settle(); }
            for (var i = 0; i < f.Shell.Tabs.Count; i += 3) { f.Shell.ActiveTab = f.Shell.Tabs[i]; Settle(); }
            while (f.Shell.Tabs.Count > 1)
            {
                await f.Shell.CloseTabsRelativeAsync(f.Shell.Tabs[f.Shell.Tabs.Count / 2], Tern.App.Shell.TabCloseScope.This);
                Settle();
            }
        }
        Assert.NotNull(strip);
    }
}
