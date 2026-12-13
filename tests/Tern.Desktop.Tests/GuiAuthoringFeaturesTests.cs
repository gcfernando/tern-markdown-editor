using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Editing;
using Tern.Desktop.Views;
using Tern.Domain.Text;
using Tern.Markdown;
using Tern.Workspaces;

namespace Tern.Desktop.Tests;

public sealed class GuiAuthoringFeaturesTests
{
    [AvaloniaFact]
    public async Task Link_dialog_result_is_undoable_and_stale_result_cannot_replace_newer_text()
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument("chosen label");
        f.Window.EditorControl.Select(0, 12);
        f.Window.LinkInputPicker = _ => Task.FromResult<LinkInput?>(new("label [with] brackets", "notes/my file.md#part"));
        await f.Window.RunCommandAsync(CommandIds.InsertLink);
        Assert.Equal("[label \\[with\\] brackets](notes/my%20file.md#part)", tab.CurrentText);
        await f.Window.RunCommandAsync(CommandIds.Undo);
        Assert.Equal("chosen label", tab.CurrentText);
        var result = new TaskCompletionSource<LinkInput?>();
        f.Window.LinkInputPicker = _ => result.Task;
        var pending = f.Window.RunCommandAsync(CommandIds.InsertLink);
        tab.ApplyEdits([Tern.Domain.Text.TextEdit.Insert(0, "new ")]);
        result.SetResult(new("old", "old.md")); await pending;
        Assert.Equal("new chosen label", tab.CurrentText);
    }

    [AvaloniaFact]
    public async Task Reading_task_changes_only_its_marker_and_stale_preview_is_rejected()
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument("# Tasks\n\n- [ ] first\n- [x] second\n");
        await f.Window.RebuildPreviewAsync(); f.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var boxes = f.Window.PreviewControl.GetVisualDescendants().OfType<CheckBox>().ToArray();
        Assert.Equal(2, boxes.Length);
        Assert.True(f.Window.PreviewControl.CanToggleTasks);
        Assert.True(boxes[0].IsHitTestVisible);
        Assert.True(f.Window.CanRunCommand(CommandIds.ToggleTask));
        boxes[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 100 && !tab.CurrentText.Contains("[x] first", StringComparison.Ordinal); i++) { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Assert.Equal("# Tasks\n\n- [x] first\n- [x] second\n", tab.CurrentText);
        await f.Window.RunCommandAsync(CommandIds.Undo);
        Assert.Contains("- [ ] first", tab.CurrentText);
        tab.ApplyEdits([Tern.Domain.Text.TextEdit.Insert(0, "new\n")]);
        boxes[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("- [x] second", tab.CurrentText);
        Assert.Contains("preview changed", f.Shell.StatusMessage);
    }

    [AvaloniaFact]
    public async Task Reading_task_uses_current_analysis_when_the_new_preview_overtakes_analysis()
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument("- [ ] a\n- [ ] b\n");
        await Until(() => tab.AnalysisRevision == tab.Session.Revision);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(WorkspaceAnalysisBudget.CapacityBytes, timeout.Token);

        tab.ApplyEdits([TextEdit.Insert(6, "zzzz[ ] ")]);
        await f.Window.RebuildPreviewAsync(); f.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var boxes = f.Window.PreviewControl.GetVisualDescendants().OfType<CheckBox>().ToArray();
        Assert.Equal(2, boxes.Length);
        boxes[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("- [ ] zzzz[ ] a\n- [ ] b\n", tab.CurrentText);
        reservation.Dispose();
        await Until(() => tab.CurrentText.Contains("- [x] b", StringComparison.Ordinal));
        Assert.Equal("- [ ] zzzz[ ] a\n- [x] b\n", tab.CurrentText);
    }

    [AvaloniaFact]
    public async Task Toggle_task_at_caret_refuses_stale_analysis_instead_of_changing_the_wrong_range()
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument("- [ ] a\n- [ ] b\n");
        await Until(() => tab.AnalysisRevision == tab.Session.Revision);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(WorkspaceAnalysisBudget.CapacityBytes, timeout.Token);
        tab.ApplyEdits([TextEdit.Insert(6, "zzzz[ ] ")]);
        f.Window.EditorControl.CaretOffset = tab.CurrentText.Length - 2;
        await f.Window.RunCommandAsync(CommandIds.ToggleTaskAtCaret);
        Assert.Equal("- [ ] zzzz[ ] a\n- [ ] b\n", tab.CurrentText);
        Assert.Contains("analysis", f.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Enter_preserves_fast_list_continuation_without_using_stale_fence_ranges(bool fenced)
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument(fenced ? "- " : "- item");
        await Until(() => tab.AnalysisRevision == tab.Session.Revision);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(WorkspaceAnalysisBudget.CapacityBytes, timeout.Token);
        if (fenced)
            tab.ApplyEdits([new TextEdit(0, tab.CurrentText.Length, "```\n- \n```")]);
        else
            tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, "x")]);
        f.Window.EditorControl.CaretOffset = fenced ? 6 : tab.CurrentText.Length;
        Assert.True(f.Window.EditorControl.TextArea.Focus());
        f.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        f.Window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(fenced ? "```\n- \n\n```" : "- itemx" + tab.Session.Format.NewLineText + "- ", tab.CurrentText);
    }

    [AvaloniaFact]
    public async Task Metadata_dialog_refuses_to_apply_after_the_markdown_profile_changes()
    {
        using var f = new DesktopFixture();
        const string source = "---\ntags: [old]\n---\n# Note\n";
        var tab = (await f.Shell.OpenFileAsync(await f.WriteAsync("metadata.md", source)))!;
        f.Window.EditTagsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => f.Window.OwnedWindows.Any(window => window.Title == "Edit tags"));
        var dialog = Assert.Single(f.Window.OwnedWindows, window => window.Title == "Edit tags");
        var input = Assert.Single(dialog.GetVisualDescendants().OfType<TextBox>());
        input.Text = "new";
        tab.SetProfile(MarkdownProfile.CommonMark);
        var apply = dialog.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Apply tags"));
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(source, tab.CurrentText);
        Assert.False(apply.IsEnabled);
        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(),
            text => text.Text?.Contains("document changed", StringComparison.OrdinalIgnoreCase) == true);
        dialog.Close();
    }

    [Theory]
    [InlineData("# Note\r\n", "---\r\ntags: [\"new tag\", \"other\"]\r\n---\r\n\r\n# Note\r\n")]
    [InlineData("---\r\n# keep comment\r\ntags: [old]\r\ncustom: untouched\r\n---\r\n# Note", "---\r\n# keep comment\r\ntags: [\"new tag\", \"other\"]\r\ncustom: untouched\r\n---\r\n# Note")]
    public void Tags_preserve_unknown_metadata_and_newline_style(string source, string expected)
    {
        var edit = TagEdits.Create(source, MarkdownAnalyzer.Analyze(source, MarkdownProfile.Gfm, cancellationToken: TestContext.Current.CancellationToken), "new tag, other", "\r\n");
        Assert.NotNull(edit);
        Assert.Equal(expected, Tern.Domain.Text.TextEdit.ApplyAll(source, [edit.Value]));
    }

    [Theory]
    [InlineData("tags: &shared [one]")]
    [InlineData("tags:\n  - one")]
    [InlineData("tags: [one] # preserve")]
    public void Complex_tags_require_source_editing(string yaml)
    {
        var text = "---\n" + yaml + "\n---\n# Note";
        Assert.Null(TagEdits.Create(text, MarkdownAnalyzer.Analyze(text, MarkdownProfile.Gfm, cancellationToken: TestContext.Current.CancellationToken), "two", "\n"));
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 250 && !condition(); i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        Assert.True(condition());
    }
}
