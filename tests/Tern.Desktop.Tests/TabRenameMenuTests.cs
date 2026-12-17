using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.Desktop.Services;

namespace Tern.Desktop.Tests;

public sealed class TabRenameMenuTests
{
    private static readonly string[] ExpectedMenuItems = ["Open", "Rename…", "Move to…", "Duplicate", "Save Portable Copy…", "Copy Path", "Reveal in File Explorer", "Git History and Changes…", "Close Tab", "Close Tabs to the Right", "Close Other Tabs", "Close All Documents", "Close and Forget", "Move to Recycle Bin…"];

    [AvaloniaFact]
    public async Task Rename_menu_is_available_for_local_drafts_and_disabled_for_online_copies()
    {
        using var fixture = new DesktopFixture();
        var local = fixture.Shell.NewDocument();
        await fixture.Window.OpenUrlDocumentAsync(new MarkdownUrlDocument(new Uri("https://example.com/rename.md"), "rename.md", "# Online"));
        var online = fixture.Shell.ActiveTab!;
        var strip = fixture.Window.FindControl<ListBox>("TabStrip")!;
        foreach (var tab in new[] { local, online })
        {
            strip.SelectedItem = tab;
            Dispatcher.UIThread.RunJobs(); fixture.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var owner = Assert.Single(strip.GetVisualDescendants().OfType<StackPanel>(),
                panel => ReferenceEquals(panel.DataContext, tab) && panel.ContextMenu is not null);
            var menu = owner.ContextMenu!;
            menu.Open(owner); Dispatcher.UIThread.RunJobs();
            var rename = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, "tab.rename"));
            Assert.Equal(ReferenceEquals(tab, local), rename.IsEnabled);
            Assert.Equal(ExpectedMenuItems,
                menu.Items.OfType<MenuItem>().Select(item => item.Header as string));
            Assert.All(menu.Items.OfType<MenuItem>().Where(item => item.Tag is "tab.copyPath" or "tab.reveal"),
                item => Assert.False(item.IsEnabled));
            Assert.All(menu.Items.OfType<MenuItem>().Where(item => item.Tag is "git"),
                item => Assert.False(item.IsEnabled));
            Assert.Equal(2, fixture.Shell.Tabs.Count);
            menu.Close();
        }
    }
}
