using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;

namespace Tern.Desktop.Tests;

public sealed class PreviewLinkTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clicking_each_fragment_scrolls_its_declared_target_into_view(bool reading)
    {
        string[] ids = ["highlights", "build-test-run", "publish-self-contained-win-x64", "benchmarks", "layout",
            "documentation", "closing-documents-and-workspaces", "known-limitations-summary"];
        var index = string.Join("\n\n", ids.Select(id => $"[Jump to {id}](#{id})"));
        var spacer = string.Join("\n\n", Enumerable.Range(1, 25).Select(n => $"Paragraph {n}"));
        var source = index + "\n\n" + spacer + "\n\n" + string.Join("\n", ids.Select(id => $"<a id=\"{id}\"></a>")) + "\n\nDestination paragraph\n\n" + spacer;
        using var f = new DesktopFixture();
        f.Window.AnchorNamesCheck.IsChecked = false; // Invisible targets resolve to the following paragraph.
        await f.Shell.OpenFileAsync(await f.WriteAsync("fragments.md", source));
        await f.Window.RunCommandAsync(reading ? CommandIds.ViewReading : CommandIds.ViewSplit);
        await f.Window.RebuildPreviewAsync();
        var preview = f.Window.PreviewControl;
        string? activated = null;
        preview.AnchorRequested += (_, e) => activated = e.Fragment;
        foreach (var id in ids)
        {
            await ClickReadmeLink(f, source, "#" + id, "Jump to " + id);
            Assert.Equal(id, activated);
            var targetLine = source[..source.IndexOf("Destination paragraph", StringComparison.Ordinal)].Count(c => c == '\n') + 1;
            Assert.Equal(targetLine, preview.Document!.FindAnchorSourceLine(id));
            f.Window.UpdateLayout();
            var target = Assert.Single(preview.GetVisualDescendants().OfType<SelectableTextBlock>(),
                b => b.Inlines is { } inlines && PlainText(inlines) == "Destination paragraph");
            Assert.True(new Rect(preview.Bounds.Size).Contains(target.TranslatePoint(new Rect(target.Bounds.Size).Center, preview)!.Value), id);
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Repository_readme_links_reach_the_browser_or_the_requested_document(bool reading)
    {
        using var f = new DesktopFixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tern.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var readme = Path.Combine(root.FullName, "README.md");
        var source = await File.ReadAllTextAsync(readme);
        f.Dialogs.AllowExternal = true;
        await f.Shell.OpenFileAsync(readme);
        await f.Window.RunCommandAsync(reading ? CommandIds.ViewReading : CommandIds.ViewSplit);
        await f.Window.RebuildPreviewAsync();
        Assert.True(f.Window.PreviewControl.ScrollToAnchor("license"));
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var preview = f.Window.PreviewControl;
        Assert.True(preview.ScrollToAnchor("configuration-and-local-data"));
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var paragraphs = preview.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Where(block => block.Inlines is not null).ToList();
        Rect BoundsOf(string prefix)
        {
            var block = Assert.Single(paragraphs, b => PlainText(b.Inlines!).StartsWith(prefix, StringComparison.Ordinal));
            return new Rect(block.TranslatePoint(default, preview)!.Value, block.Bounds.Size);
        }
        var settings = BoundsOf("Press Ctrl+,");
        var following = BoundsOf("AI and network features are optional.");
        var next = BoundsOf("The Offline switch");
        Assert.Equal(next.Top - following.Bottom, following.Top - settings.Bottom, precision: 1);
        Assert.DoesNotContain(paragraphs, b => PlainText(b.Inlines!).Contains("#benchmarks", StringComparison.Ordinal));
        if (!reading && Environment.GetEnvironmentVariable("TERN_PARITY_SCREENSHOTS") is { Length: > 0 } output)
        {
            Assert.True(preview.ScrollToAnchor("license"));
            f.Window.UpdateLayout();
            Directory.CreateDirectory(output);
            using var frame = f.Window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame.Save(Path.Combine(output, "readme-license-preview.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        await ClickReadmeLink(f, source, "https://sourceforge.net/projects/tern/files/latest/download", "SourceForge");
        Assert.Equal("https://sourceforge.net/projects/tern/files/latest/download", Assert.Single(f.Launcher.Opened).AbsoluteUri);
        await ClickReadmeLink(f, source, "https://github.com/gcfernando/tern-markdown-editor/releases", "GitHub Releases");
        Assert.Equal("https://github.com/gcfernando/tern-markdown-editor/releases", f.Launcher.Opened[1].AbsoluteUri);
        Assert.Equal(f.Launcher.Opened, f.Dialogs.ExternalAsked);

        await ClickReadmeLink(f, source, "docs/privacy.md", "privacy and network access");
        await WaitFor(() => f.Shell.ActiveTab?.FilePath == Path.Combine(root.FullName, "docs", "privacy.md"));
        Assert.Equal(Path.Combine(root.FullName, "docs", "privacy.md"), f.Shell.ActiveTab!.FilePath);
        await f.Shell.OpenFileAsync(readme);
        await f.Window.RebuildPreviewAsync();
        await ClickReadmeLink(f, source, "docs/user-guide.md#known-limits", "known limits");
        var target = Path.Combine(root.FullName, "docs", "user-guide.md");
        await WaitFor(() => f.Shell.ActiveTab?.FilePath == target);
        Assert.Equal(target, f.Shell.ActiveTab!.FilePath);
        await WaitFor(() => f.Window.PreviewControl.Document?.FindAnchorSourceLine("known-limits") is not null);
        for (var i = 0; i < 6; i++) { f.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); await Task.Delay(30); }
        await WaitFor(() => f.Window.PreviewControl.TopSourceLine > 100);
        Assert.Equal(0, f.Window.EditorControl.CaretOffset);
        f.Window.UpdateLayout();
        var heading = Assert.Single(f.Window.PreviewControl.GetVisualDescendants().OfType<SelectableTextBlock>(), b => PlainText(b.Inlines!) == "Known limits");
        var headingBounds = new Rect(heading.TranslatePoint(default, f.Window.PreviewControl)!.Value, heading.Bounds.Size);
        Assert.True(headingBounds.Intersects(new Rect(f.Window.PreviewControl.Bounds.Size)), $"Heading {headingBounds} must be visible after navigation.");
        Assert.False(f.Shell.ActiveTab.IsDirty);
        Assert.Equal(source, await File.ReadAllTextAsync(readme));
    }

    private static async Task ClickReadmeLink(DesktopFixture f, string source, string destination, string label)
    {
        var link = source.IndexOf($"[{label}]({destination})", StringComparison.Ordinal);
        Assert.True(link >= 0, $"Missing link to {destination} with label {label}");
        var line = source[..link].Count(c => c == '\n') + 1;
        f.Window.PreviewControl.ScrollToSourceLine(line);
        for (var i = 0; i < 4; i++) { f.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        var blocks = f.Window.PreviewControl.GetVisualDescendants().OfType<SelectableTextBlock>();
        var block = blocks.First(b => PlainText(b.Inlines!).Contains(label, StringComparison.Ordinal));
        var start = PlainText(block.Inlines!).IndexOf(label, StringComparison.Ordinal);
        var rect = block.TextLayout.HitTestTextRange(start, label.Length).First();
        var point = block.TranslatePoint(rect.Center, f.Window)!.Value;
        f.Window.MouseMove(point);
        f.Window.MouseDown(point, MouseButton.Left);
        f.Window.MouseUp(point, MouseButton.Left);
        await Task.Delay(30);
        Dispatcher.UIThread.RunJobs();
    }

    private static string PlainText(IEnumerable<Inline> inlines) => string.Concat(inlines.Select(inline => inline switch
    {
        Run run => run.Text,
        Span span => PlainText(span.Inlines),
        InlineUIContainer => "\uFFFC",
        _ => "",
    }));

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 50 && !condition(); i++) { await Task.Delay(30); Dispatcher.UIThread.RunJobs(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clicking_preview_link_opens_local_document(bool reading)
    {
        using var f = new DesktopFixture();
        var target = await f.WriteAsync("target.md", "# Target\n");
        await f.Shell.OpenFileAsync(await f.WriteAsync("source.md", "Read the [user guide](target.md).\n"));
        await f.Window.RunCommandAsync(reading ? CommandIds.ViewReading : CommandIds.ViewSplit);
        await f.Window.RebuildPreviewAsync();
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var block = Assert.Single(f.Window.PreviewControl.GetVisualDescendants().OfType<SelectableTextBlock>());
        var text = string.Concat(block.Inlines!.OfType<Run>().Select(run => run.Text));
        var rect = block.TextLayout.HitTestTextRange(text.IndexOf("user guide", StringComparison.Ordinal), 10).First();
        var point = block.TranslatePoint(rect.Center, f.Window)!.Value;
        f.Window.MouseMove(point);
        f.Window.MouseDown(point, MouseButton.Left);
        f.Window.MouseUp(point, MouseButton.Left);
        for (var i = 0; i < 10 && f.Shell.ActiveTab?.FilePath != target; i++)
        {
            await Task.Delay(30);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.Equal(target, f.Shell.ActiveTab!.FilePath);
        Assert.Single(f.Shell.Tabs);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shift_activation_opens_a_linked_note_in_a_separate_tab(bool keyboard)
    {
        using var f = new DesktopFixture();
        var target = await f.WriteAsync("target.md", "# Target\n");
        var source = (await f.Shell.OpenFileAsync(await f.WriteAsync("source.md", "Read the [user guide](target.md).\n")))!;
        await f.Window.RunCommandAsync(CommandIds.ViewReading);
        await f.Window.RebuildPreviewAsync();
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var block = Assert.Single(f.Window.PreviewControl.GetVisualDescendants().OfType<SelectableTextBlock>());
        if (keyboard)
        {
            Assert.True(block.Focus(NavigationMethod.Tab));
            f.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.Shift);
        }
        else
        {
            var text = string.Concat(block.Inlines!.OfType<Run>().Select(run => run.Text));
            var rect = block.TextLayout.HitTestTextRange(text.IndexOf("user guide", StringComparison.Ordinal), 10).First();
            var point = block.TranslatePoint(rect.Center, f.Window)!.Value;
            f.Window.MouseMove(point);
            f.Window.MouseDown(point, MouseButton.Left, RawInputModifiers.Shift);
            f.Window.MouseUp(point, MouseButton.Left, RawInputModifiers.Shift);
        }
        await WaitFor(() => f.Shell.ActiveTab?.FilePath == target);
        Assert.Equal(target, f.Shell.ActiveTab?.FilePath);
        Assert.Equal(2, f.Shell.Tabs.Count);
        Assert.Contains(source, f.Shell.Tabs);
    }

    [AvaloniaFact]
    public async Task Stale_preview_link_cannot_navigate_after_the_source_changes()
    {
        using var f = new DesktopFixture();
        await f.WriteAsync("target.md", "# Target\n");
        var source = (await f.Shell.OpenFileAsync(await f.WriteAsync("source.md", "Read the [user guide](target.md).\n")))!;
        await f.Window.RunCommandAsync(CommandIds.ViewReading);
        await f.Window.RebuildPreviewAsync();
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var block = Assert.Single(f.Window.PreviewControl.GetVisualDescendants().OfType<SelectableTextBlock>());
        var text = string.Concat(block.Inlines!.OfType<Run>().Select(run => run.Text));
        var rect = block.TextLayout.HitTestTextRange(text.IndexOf("user guide", StringComparison.Ordinal), 10).First();
        var point = block.TranslatePoint(rect.Center, f.Window)!.Value;
        source.ApplyEdits([Tern.Domain.Text.TextEdit.Insert(0, "Edited\n")]);
        f.Window.MouseMove(point);
        f.Window.MouseDown(point, MouseButton.Left);
        f.Window.MouseUp(point, MouseButton.Left);
        Assert.Same(source, Assert.Single(f.Shell.Tabs));
        Assert.True(source.IsDirty);
        Assert.Contains("preview changed", f.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }
}
