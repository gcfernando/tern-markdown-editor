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
        var opened = new List<string>();
        var window = new RecentFilesWindow(files, (path, _, _) =>
            new RecentReferenceProbeResult(path == files[0].Path ? RecentReferenceAvailability.Missing
                : path == files[1].Path ? RecentReferenceAvailability.OnlineOnly : RecentReferenceAvailability.Available,
                DateTimeOffset.UtcNow),
            path => { opened.Add(path); return Task.CompletedTask; });
        window.Show(fixture.Window);
        try
        {
            Pump(window);
            var list = window.GetVisualDescendants().OfType<ItemsControl>().Single(c => AutomationProperties.GetName(c) == "Recent files");
            Assert.Equal(files.Length, list.ItemCount);
            Assert.InRange(list.GetVisualDescendants().OfType<CheckBox>().Count(), 1, 100);
            CheckBox Box(int index) => list.GetVisualDescendants().OfType<CheckBox>()
                .Single(c => AutomationProperties.GetName(c) == Path.GetFileName(files[index].Path));
            await UntilAsync(window, () => Box(2).IsEnabled && Box(3).IsEnabled);
            Assert.False(Box(0).IsEnabled);
            Assert.False(Box(1).IsEnabled);
            Assert.Contains(list.GetVisualDescendants(), c => c is StackPanel panel &&
                ToolTip.GetTip(panel)?.ToString()?.Contains("Download it", StringComparison.Ordinal) == true);
            var open = FindButton(window, "Open");
            Assert.False(open.IsEnabled);
            var title = Box(2).GetVisualDescendants().OfType<TextBlock>().First();
            var point = title.TranslatePoint(new Point(4, 4), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Pump(window);
            Assert.True(Box(2).IsChecked);
            Assert.Empty(opened);
            var filter = Assert.Single(window.GetVisualDescendants().OfType<TextBox>());
            filter.Text = "recent-00003";
            Pump(window);
            Assert.Single(list.Items);
            Box(3).IsChecked = true;
            Assert.Equal("Open (2)", open.Content);
            filter.Text = "";
            Pump(window);
            Assert.True(Box(2).IsChecked);
            Assert.True(Box(3).IsChecked);
            using (var frame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(frame);
                frame.Save(Path.Combine(Screenshots.Folder, "recent-files-multiselect.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
            Click(open);
            await UntilAsync(fixture.Window, () => opened.Count == 2);
            Assert.Equal([files[2].Path, files[3].Path], opened);
        }
        finally { if (window.IsVisible) window.Close(); }
    }

    [AvaloniaFact]
    public async Task Checking_and_newly_unavailable_files_cannot_open()
    {
        using var fixture = new DesktopFixture();
        using var releaseProbe = new ManualResetEventSlim();
        var probes = 0;
        var opened = new List<string>();
        var path = Path.Combine(fixture.Docs, "changing.md");
        var window = new RecentFilesWindow([new RecentEntry(path, DateTime.UtcNow, false)], (_, _, token) =>
        {
            releaseProbe.Wait(token);
            return new(Interlocked.Increment(ref probes) == 1 ? RecentReferenceAvailability.Available
                : RecentReferenceAvailability.Unreachable, DateTimeOffset.UtcNow, Problem: "The drive was disconnected.");
        }, file => { opened.Add(file); return Task.CompletedTask; });
        window.Show(fixture.Window);
        try
        {
            Pump(window);
            var box = Assert.Single(window.GetVisualDescendants().OfType<CheckBox>());
            var open = FindButton(window, "Open");
            Assert.False(box.IsEnabled);
            Assert.False(open.IsEnabled);
            releaseProbe.Set();
            await UntilAsync(window, () => box.IsEnabled);
            box.IsChecked = true;
            Click(open);
            await UntilAsync(window, () => !box.IsEnabled && box.IsChecked == false);
            Assert.False(open.IsEnabled);
            Assert.True(window.IsVisible);
            Assert.Empty(opened);
        }
        finally { releaseProbe.Set(); window.Close(); }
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
