using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Settings;
using Tern.Domain.Text;
using Tern.Rendering.Preview;

namespace Tern.Desktop.Tests;

public sealed class ReadingNavigationTests
{
    private static string LongDocument(string name) => string.Join("\n\n", Enumerable.Range(1, 200).Select(i => $"## {name} section {i}\n\nParagraph {i} with readable content."));

    [AvaloniaFact]
    public async Task Reading_find_and_next_scroll_visible_matches_without_stealing_find_focus()
    {
        using var f = new DesktopFixture();
        var source = LongDocument("Search")
            .Replace("Paragraph 101 with readable content.", "Needle match one.", StringComparison.Ordinal)
            .Replace("Paragraph 151 with readable content.", "Needle match two.", StringComparison.Ordinal);
        var path = await f.WriteAsync("find-reading.md", source);
        var tab = (await f.Shell.OpenFileAsync(path))!;
        await f.Window.RunCommandAsync(CommandIds.ViewReading);
        await f.Window.RebuildPreviewAsync();
        await Settle(f);
        var revision = tab.Session.Revision;
        f.Window.ShowFindBar(false);
        await f.Window.SearchAsync("Needle");
        await f.Window.RebuildPreviewAsync();
        await Settle(f);

        Assert.InRange(f.Window.PreviewControl.TopSourceLine, 400, 406);
        Assert.Equal(source.IndexOf("Needle", StringComparison.Ordinal), f.Window.EditorControl.SelectionStart);
        Assert.Equal("Needle", f.Window.EditorControl.SelectedText);
        Assert.Equal("1 of 2", f.Window.FindStatusText);
        Assert.True(f.Window.FindBox.IsKeyboardFocusWithin);

        f.Window.FindNext(true);
        await Settle(f);
        Assert.InRange(f.Window.PreviewControl.TopSourceLine, 600, 606);
        Assert.Equal(source.LastIndexOf("Needle", StringComparison.Ordinal), f.Window.EditorControl.SelectionStart);
        Assert.Equal("Needle", f.Window.EditorControl.SelectedText);
        Assert.Equal("2 of 2", f.Window.FindStatusText);
        Assert.True(f.Window.FindBox.IsKeyboardFocusWithin);

        f.Window.FindBox.RaiseEvent(new KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Key.Escape });
        await Settle(f);
        Assert.False(f.Window.FindBar.IsVisible);
        Assert.True(f.Window.PreviewControl.IsKeyboardFocusWithin);
        Assert.False(f.Window.EditorHost.IsVisible);
        Assert.Equal(source, tab.CurrentText);
        Assert.Equal(source, await File.ReadAllTextAsync(path));
        Assert.Equal(revision, tab.Session.Revision);
        Assert.False(tab.IsDirty);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reading_navigation_reaches_requested_line_after_same_or_new_tab_preview(bool newTab)
    {
        using var f = new DesktopFixture();
        var firstPath = await f.WriteAsync("first.md", LongDocument("First"));
        var targetPath = newTab ? await f.WriteAsync("target.md", LongDocument("Target")) : firstPath;
        await f.Shell.OpenFileAsync(firstPath);
        await f.Window.RunCommandAsync(CommandIds.ViewReading);
        await f.Window.RebuildPreviewAsync();
        await Settle(f);
        if (!newTab) f.Shell.ActiveTab!.ApplyEdits([TextEdit.Insert(0, "Unsaved introductory paragraph.\n\n")]);
        var targetText = newTab ? await File.ReadAllTextAsync(targetPath) : f.Shell.ActiveTab!.CurrentText;
        var expectedDirty = !newTab;

        Assert.True(await f.Shell.GoToAsync(targetPath, 401, 1));
        var tab = f.Shell.ActiveTab!;
        var revision = tab.Session.Revision;
        var baseline = tab.Session.Baseline;
        await f.Window.RebuildPreviewAsync();
        await Settle(f);

        Assert.InRange(f.Window.PreviewControl.TopSourceLine, 398, 404);
        Assert.Equal(targetText, tab.CurrentText);
        Assert.Equal(revision, tab.Session.Revision);
        Assert.Equal(baseline, tab.Session.Baseline);
        Assert.Equal(expectedDirty, tab.IsDirty);
        Assert.False(f.Window.EditorHost.IsVisible);
        Assert.True(f.Window.PreviewHost.IsVisible);

        // Top-of-file navigation must also survive replacing a model that was scrolled.
        Assert.True(await f.Shell.GoToAsync(targetPath, 1, 1));
        await f.Window.RebuildPreviewAsync();
        await Settle(f);
        Assert.InRange(f.Window.PreviewControl.TopSourceLine, 1, 3);
        Assert.Equal(revision, tab.Session.Revision);
        Assert.Equal(expectedDirty, tab.IsDirty);
    }

    [AvaloniaFact]
    public async Task Bounded_reading_block_copies_current_source_and_opens_the_editor()
    {
        using var f = new DesktopFixture();
        var source = "# Tasks\r\n\r\n" + string.Join("\r\n", Enumerable.Range(1, 150).Select(i => $"- [ ] Task {i}"));
        var tab = f.Shell.NewDocument(source);
        await f.Window.RunCommandAsync(CommandIds.ViewReading);
        await f.Window.RebuildPreviewAsync();
        await Settle(f);
        var list = Assert.Single(f.Window.PreviewControl.Document!.Blocks.OfType<ListNode>());
        var expected = source.Substring(list.Source.StartOffset, list.Source.EndOffset - list.Source.StartOffset);
        var clipboard = Assert.IsAssignableFrom<IClipboard>(f.Window.Clipboard);
        await clipboard.SetTextAsync("not the source");
        Click(f, "Copy complete list source");
        await WaitForClipboard(clipboard, expected);
        Assert.Equal(expected, await clipboard.TryGetTextAsync());
        Assert.Equal(ViewMode.Reading, f.Shell.ViewMode);
        Assert.Equal(source, tab.CurrentText);

        Click(f, "Edit complete list source");
        await Settle(f);
        Assert.Equal(ViewMode.Source, f.Shell.ViewMode);
        Assert.True(f.Window.EditorHost.IsVisible);
        Assert.Equal(list.Source.StartLine, f.Window.EditorControl.Document.GetLineByOffset(f.Window.EditorControl.CaretOffset).LineNumber);
        Assert.Equal(source, tab.CurrentText);
    }

    [AvaloniaFact]
    public async Task Bounded_source_copy_refuses_a_stale_preview_and_a_change_during_copy()
    {
        using var f = new DesktopFixture();
        var source = string.Join("\n", Enumerable.Range(1, 500).Select(i => $"- Item {i}"));
        var tab = f.Shell.NewDocument(source);
        await f.Window.RunCommandAsync(CommandIds.ViewReading);
        await f.Window.RebuildPreviewAsync();
        await Settle(f);
        var clipboard = Assert.IsAssignableFrom<IClipboard>(f.Window.Clipboard);
        await clipboard.SetTextAsync("sentinel");
        Click(f, "Copy complete list source");
        tab.ApplyEdits([TextEdit.Insert(0, "Intro\n\n")]);
        await Settle(f);
        Assert.Equal("sentinel", await clipboard.TryGetTextAsync());

        // The old control can still be visible while the next preview is pending.
        if (f.Window.PreviewControl.Document?.FindBlockAtLine(1) is ListNode)
        {
            Click(f, "Copy complete list source");
            Assert.Equal("sentinel", await clipboard.TryGetTextAsync());
        }
        await f.Window.RebuildPreviewAsync();
        await Settle(f);
        Click(f, "Copy complete list source");
        await WaitForClipboard(clipboard, source);
        Assert.Equal(source, await clipboard.TryGetTextAsync());
    }

    private static void Click(DesktopFixture f, string name)
    {
        var button = Assert.Single(f.Window.PreviewControl.GetVisualDescendants().OfType<Button>(),
            b => AutomationProperties.GetName(b) == name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static async Task WaitForClipboard(IClipboard clipboard, string expected)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (await clipboard.TryGetTextAsync() == expected) return;
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        throw new TimeoutException("The block source was not copied.");
    }

    private static async Task Settle(DesktopFixture f)
    {
        for (var i = 0; i < 4; i++)
        {
            f.Window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(50);
        }
    }
}
