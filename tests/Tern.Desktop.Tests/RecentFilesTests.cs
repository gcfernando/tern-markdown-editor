using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Shell;
using Tern.Desktop.ViewModels;
using Tern.Desktop.Views;
using Tern.Workspaces;

namespace Tern.Desktop.Tests;

public sealed class RecentFilesTests
{
    [AvaloniaFact]
    public async Task More_virtualizes_a_large_history_and_marks_file_issues()
    {
        using var fixture = new DesktopFixture();
        var files = Enumerable.Range(0, 10_000)
            .Select(index => new RecentEntry(Path.Combine(fixture.Docs, $"recent-{index:D5}.md"), DateTime.UtcNow, false))
            .ToArray();
        string? opened = null;
        var window = new RecentFilesWindow(files, (path, _, _) =>
            new RecentReferenceProbeResult(path == files[0].Path ? RecentReferenceAvailability.Missing
                : path == files[1].Path ? RecentReferenceAvailability.OnlineOnly : RecentReferenceAvailability.Available,
                DateTimeOffset.UtcNow),
            path => { opened = path; return Task.CompletedTask; });
        window.Show(fixture.Window);
        try
        {
            Pump(window);
            var list = Assert.Single(window.GetVisualDescendants().OfType<ListBox>());
            Assert.Equal(files.Length, list.Items.Count);
            Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 100);
            bool Shows(string prefix) => list.GetVisualDescendants().OfType<TextBlock>()
                .Any(label => label.IsEffectivelyVisible && label.Text?.StartsWith(prefix, StringComparison.Ordinal) == true);
            await UntilAsync(window, () => Shows("Error ·") && Shows("Warning ·"));
            var open = FindButton(window, "Open");
            list.SelectedIndex = 0;
            Assert.False(open.IsEnabled);
            list.SelectedIndex = 1;
            Assert.False(open.IsEnabled);

            var filter = Assert.Single(window.GetVisualDescendants().OfType<TextBox>());
            filter.Text = "recent-09999";
            Pump(window);
            Assert.Single(list.Items);
            list.SelectedIndex = 0;
            Assert.True(open.IsEnabled);
            Pump(window);
            var item = Assert.Single(list.GetVisualDescendants().OfType<ListBoxItem>());
            var point = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump(window);
            Assert.Equal(files[^1].Path, opened);
        }
        finally { if (window.IsVisible) window.Close(); }
    }

    [AvaloniaFact]
    public async Task Clearing_discarded_drafts_requires_confirmation_and_preserves_open_work_and_recent_files()
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("retained.md", "Saved content");
        fixture.Shell.Recent.AddFile(path);
        var draft = fixture.Shell.NewDocument("Discarded content");
        fixture.Dialogs.SaveChoice = SaveChoice.Discard;
        Assert.True(await fixture.Shell.CloseTabAsync(draft));
        var openDraft = fixture.Shell.NewDocument("Keep editing");
        var menu = fixture.Window.FindControl<MenuItem>("OpenRecentMenu")!;
        menu.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent));
        var discarded = fixture.Window.FindControl<MenuItem>("DiscardedDraftsMenuItem")!;
        Assert.True(discarded.IsEnabled);
        discarded.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Pump(fixture.Window);
        var clear = FindButton(fixture.Window, "Clear discarded drafts…");

        Click(clear);
        Click(FindButton(Assert.Single(fixture.Window.OwnedWindows.OfType<PromptWindow>()), "Cancel"));
        await UntilAsync(fixture.Window, () => !fixture.Window.OwnedWindows.OfType<PromptWindow>().Any());
        Assert.Single(fixture.Shell.DiscardedDrafts.Scan().Entries);
        await UntilAsync(fixture.Window, () =>
        {
            if (!fixture.Window.OwnedWindows.OfType<PromptWindow>().Any()) Click(clear);
            return fixture.Window.OwnedWindows.OfType<PromptWindow>().Any();
        });
        Click(FindButton(Assert.Single(fixture.Window.OwnedWindows.OfType<PromptWindow>()), "Clear drafts"));
        await UntilAsync(fixture.Window, () => !discarded.IsEnabled);
        Assert.Empty(fixture.Shell.DiscardedDrafts.Scan().Entries);
        Assert.Same(openDraft, fixture.Shell.ActiveTab);
        Assert.Equal("Keep editing", openDraft.CurrentText);
        Assert.Equal("Saved content", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Single(fixture.Shell.Recent.Files);
    }

    private static Button FindButton(Window window, string name)
    {
        Pump(window);
        return Assert.Single(window.GetVisualDescendants().OfType<Button>(), b =>
            Equals(b.Content, name) || AutomationProperties.GetName(b) == name);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Pump(Window window) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }

    private static async Task UntilAsync(Window window, Func<bool> ready)
    {
        for (var attempt = 0; attempt < 150 && !ready(); attempt++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            Pump(window);
        }
        Assert.True(ready());
    }
}
