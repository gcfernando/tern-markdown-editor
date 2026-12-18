using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Settings;
using Tern.App.Commands;
using Tern.Desktop.ViewModels;
using Tern.Desktop.Services;
using Tern.Desktop.Views;
using Tern.Domain.Text;
using Tern.Markdown;

namespace Tern.Desktop.Tests;

public sealed class AdvancedWritingWorkflowTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clicking_source_task_marker_toggles_only_the_real_task(bool hybrid)
    {
        using var f = new DesktopFixture();
        f.Shell.Settings.HybridSourceEnabled = hybrid;
        f.Window.ApplySettings();
        const string original = "- [ ] Buy milk [x]\n\n```\n- [ ] example\n```\n";
        var tab = f.Shell.NewDocument(original["- [ ] ".Length..]);
        tab.SetProfile(MarkdownProfile.Gfm);
        var checklist = CommandSurfaceTests.Entries(f.Window.ApplicationMenu).Single(i => Equals(i.Tag, CommandIds.ToggleTask));
        checklist.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(original, tab.CurrentText);
        var editor = f.Window.EditorControl;
        var view = editor.TextArea.TextView;
        await Ready(tab);
        void Click(int line, int column)
        {
            Pump(f.Window);
            var start = view.GetVisualPosition(new AvaloniaEdit.TextViewPosition(line, column),
                AvaloniaEdit.Rendering.VisualYPosition.LineMiddle);
            var point = view.TranslatePoint(start - view.ScrollOffset + new Vector(view.WideSpaceWidth / 2, 0), f.Window)!.Value;
            f.Window.MouseDown(point, MouseButton.Left);
            f.Window.MouseUp(point, MouseButton.Left);
            Pump(f.Window);
        }
        Click(1, 4);
        Assert.InRange(editor.CaretOffset, 2, 5);
        for (var attempt = 0; attempt < 50 && tab.CurrentText == original; attempt++)
            await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Equal(original.Replace("[ ] Buy", "[x] Buy", StringComparison.Ordinal), tab.CurrentText);
        await f.Window.RunCommandAsync(CommandIds.Undo);
        Assert.Equal(original, tab.CurrentText);
        await Ready(tab);
        Click(1, 15);
        Assert.Equal(original, tab.CurrentText);
        Click(4, 4);
        Assert.Equal(original, tab.CurrentText);
        editor.CaretOffset = 0;
        Click(1, 3);
        Assert.Contains("[x] Buy milk", tab.CurrentText);
        await Ready(tab);
        Click(1, 5);
        Assert.Equal(original, tab.CurrentText);
        tab.SetProfile(MarkdownProfile.CommonMark);
        editor.CaretOffset = 0;
        await Ready(tab);
        Click(1, 4);
        Assert.Equal(original, tab.CurrentText);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Switching_between_long_selected_and_short_documents_preserves_each_selection_and_close_can_render_during_safety_copy(bool animated)
    {
        var reader = MotionPolicy.SystemAnimationsReader;
        MotionPolicy.SystemAnimationsReader = () => animated;
        try
        {
            using var f = new DesktopFixture();
            var shortTab = f.Shell.NewDocument("tiny");
            f.Window.EditorControl.Select(1, 2);
            var longTab = f.Shell.NewDocument("a substantially longer selected document");
            f.Window.EditorControl.Select(5, 25);
            Pump(f.Window);
            Assert.Equal(!animated, MotionPolicy.IsReduced);
            var tabPresenter = f.Window.FindControl<ListBox>("TabStrip")!.GetVisualDescendants().OfType<ListBoxItem>().First().GetVisualDescendants()
                .OfType<Avalonia.Controls.Presenters.ContentPresenter>().First(presenter => presenter.Name == "PART_ContentPresenter");
            Assert.Equal(animated, tabPresenter.Transitions?.Count > 0);
            for (var index = 0; index < 12; index++)
            {
                f.Shell.ActiveTab = shortTab;
                Pump(f.Window);
                Assert.Equal("in", f.Window.EditorControl.SelectedText);
                f.Shell.ActiveTab = longTab;
                Pump(f.Window);
                Assert.Equal(longTab.CurrentText.Substring(5, 25), f.Window.EditorControl.SelectedText);
                Assert.Equal(1, f.Window.EditorControl.Opacity);
                Assert.Equal(1, f.Window.EditorControl.TextArea.Opacity);
            }
            var originalLong = longTab.CurrentText;
            f.Window.EditorControl.SelectedText = "replacement";
            Assert.Equal("tiny", shortTab.CurrentText);
            Assert.NotEqual(originalLong, longTab.CurrentText);
            await f.Window.RunCommandAsync(CommandIds.Undo);
            Assert.Equal(originalLong, longTab.CurrentText);
            f.Shell.ActiveTab = shortTab;
            Pump(f.Window);
            f.Window.EditorControl.SelectedText = "Q";
            Assert.Equal("tQy", shortTab.CurrentText);
            Assert.Equal(originalLong, longTab.CurrentText);
            await f.Window.RunCommandAsync(CommandIds.Undo);
            Assert.Equal("tiny", shortTab.CurrentText);
            f.Shell.ActiveTab = longTab;
            f.Window.EditorControl.Select(5, 25);
            f.Dialogs.SaveChoice = Tern.App.Shell.SaveChoice.Discard;
            var closing = f.Shell.CloseDocumentsAsync();
            while (!closing.IsCompleted) { Pump(f.Window); await Task.Delay(10); }
            Assert.True(await closing);
            Pump(f.Window);
            Assert.Empty(f.Shell.Tabs);
            Assert.Equal(2, f.Shell.RecentlyDiscarded().Entries.Count);
        }
        finally { MotionPolicy.SystemAnimationsReader = reader; MotionPolicy.Apply(false); }
    }

    [AvaloniaFact]
    public async Task Hybrid_source_renders_real_safe_images_and_tasks_preserves_markdown_and_undo_and_can_be_disabled()
    {
        using var f = new DesktopFixture();
        using (var bitmap = new SkiaSharp.SKBitmap(32, 20))
        {
            bitmap.Erase(SkiaSharp.SKColors.SteelBlue);
            using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            await File.WriteAllBytesAsync(Path.Combine(f.Docs, "dot.png"), data.ToArray());
        }
        const string original = "Introduction\n\n# Heading\n\n- [ ] actual task\n\nbefore ![dot](dot.png) after\n\n**bold**\n";
        f.Shell.Settings.HybridSourceEnabled = true;
        f.Window.ApplySettings();
        var tab = (await f.Shell.OpenFileAsync(await f.WriteAsync("hybrid.md", original)))!;
        await Ready(tab);
        Pump(f.Window);
        var editor = f.Window.EditorControl;
        var thumbnail = Assert.Single(editor.GetVisualDescendants().OfType<Tern.PreviewView.SourceImageThumbnail>());
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!thumbnail.IsLoaded && DateTime.UtcNow < deadline) { await Task.Delay(20); Pump(f.Window); }
        Assert.True(thumbnail.IsLoaded);
        var heading = editor.TextArea.TextView.VisualLines.Single(line => line.FirstDocumentLine.LineNumber == 3);
        Assert.Contains(heading.Elements, element => element.TextRunProperties.FontRenderingEmSize > editor.FontSize);
        Assert.True(Application.Current!.TryGetResource(Tern.Desktop.Themes.ThemeManager.Muted, Application.Current.ActualThemeVariant, out var muted));
        Assert.Equal(muted?.ToString(), heading.Elements[0].TextRunProperties.ForegroundBrush?.ToString());
        var checkbox = Find<CheckBox>(editor, "Source task: actual task");
        Assert.True(checkbox.Focus());
        f.Window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        f.Window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        Assert.Contains("- [x] actual task", tab.CurrentText);
        await f.Window.RunCommandAsync(CommandIds.Undo);
        Assert.Equal(original, tab.CurrentText);
        await Ready(tab);
        Pump(f.Window);
        checkbox = Find<CheckBox>(editor, "Source task: actual task");
        checkbox.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Contains("- [x] actual task", tab.CurrentText);
        await f.Window.RunCommandAsync(CommandIds.Undo);
        Assert.Equal(original, tab.CurrentText);
        await Ready(tab);
        editor.CaretOffset = original.IndexOf("![dot]", StringComparison.Ordinal);
        Pump(f.Window);
        Assert.Empty(editor.GetVisualDescendants().OfType<Tern.PreviewView.SourceImageThumbnail>());
        editor.CaretOffset = 0;
        Pump(f.Window);
        Assert.Single(editor.GetVisualDescendants().OfType<Tern.PreviewView.SourceImageThumbnail>());
        f.Shell.Settings.HybridSourceEnabled = false;
        f.Window.ApplySettings();
        Pump(f.Window);
        Assert.Empty(editor.GetVisualDescendants().OfType<Tern.PreviewView.SourceImageThumbnail>());
        Assert.DoesNotContain(editor.GetVisualDescendants().OfType<CheckBox>(), box => AutomationProperties.GetName(box)?.StartsWith("Source task:", StringComparison.Ordinal) == true);
        Assert.Equal(original, tab.CurrentText);
    }

    [AvaloniaTheory]
    [InlineData(ExportFormat.Html, "html")]
    [InlineData(ExportFormat.Pdf, "pdf")]
    [InlineData(ExportFormat.Text, "txt")]
    public async Task Successful_exports_reuse_format_options_and_workspace_folder_without_bypassing_destination_choice(ExportFormat format, string extension)
    {
        using var f = new DesktopFixture();
        var preferences = new ExportPreferences();
        var commits = 0;
        var output = Path.Combine(f.Docs, "copy." + extension);
        var first = new ExportWindow("source.md", null, "# Note", MarkdownProfile.Extended, f.Docs, format,
            preferences: preferences, savePreferences: () => { commits++; return true; });
        first.Show(f.Window);
        try
        {
            Pump(first);
            Find<NumericUpDown>(first, "Margins · mm").Value = 27;
            Find<CheckBox>(first, "Include document properties (front matter)").IsChecked = true;
            Find<TextBox>(first, "Document language (for example en or sv)").Text = "sv";
            var expected = first.CaptureOptions();
            Assert.True(await first.ExportAsync(output));
            Assert.Equal(1, commits);
            var second = new ExportWindow("source.md", null, "# Note", MarkdownProfile.Extended, f.Docs, format, preferences: preferences);
            second.Show(f.Window);
            try
            {
                Assert.Equal(expected, second.CaptureOptions());
                Assert.Equal(f.Docs, second.SuggestedOutputFolder);
                var picked = false;
                second.PickOutputFile = _ => { picked = true; return Task.FromResult<string?>(null); };
                Assert.False(await second.RequestExportAsync());
                Assert.True(picked);
                var other = new ExportWindow("source.md", null, "# Note", MarkdownProfile.Extended,
                    Path.Combine(f.Docs, "another-workspace"), format, preferences: preferences);
                try { Assert.Null(other.SuggestedOutputFolder); }
                finally { other.Close(); }
            }
            finally { second.Close(); }
        }
        finally { first.Close(); }
    }

    [AvaloniaFact]
    public async Task Export_keeps_the_written_copy_and_reports_a_failed_async_preferences_save()
    {
        using var f = new DesktopFixture();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = Path.Combine(f.Docs, "copy.html");
        var window = new ExportWindow("source.md", null, "# Note", MarkdownProfile.Extended, f.Docs, ExportFormat.Html,
            preferences: new ExportPreferences(), savePreferencesAsync: async () =>
            {
                started.TrySetResult();
                await release.Task;
                return false;
            });
        window.Show(f.Window);
        try
        {
            var export = window.ExportAsync(output);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(window.IsExporting);
            Assert.True(File.Exists(output));
            release.TrySetResult();
            Assert.True(await export.WaitAsync(TimeSpan.FromSeconds(10)));
            var notes = Assert.Single(window.GetVisualDescendants().OfType<Expander>(),
                item => item.Header?.ToString()?.StartsWith("Export notes", StringComparison.Ordinal) == true);
            notes.IsExpanded = true;
            Pump(window);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBox>(),
                box => box.Text?.Contains("export preferences could not be saved", StringComparison.OrdinalIgnoreCase) == true);
            Assert.Contains("Note", await File.ReadAllTextAsync(output));
        }
        finally { release.TrySetResult(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task Outline_menu_moves_and_shifts_the_entire_subtree_in_one_undo_and_folding_survives_tab_switches()
    {
        using var f = new DesktopFixture();
        const string original = "# Root\n\n## First\none\n### Child\nchild\n\n## Second\ntwo";
        var tab = f.Shell.NewDocument(original);
        await Ready(tab);
        var outline = f.Window.FindControl<ListBox>("OutlineList")!;
        var row = outline.Items.OfType<OutlineRow>().Single(item => item.Text == "First");
        outline.SelectedItem = row;
        outline.RaiseEvent(new Avalonia.Input.ContextRequestedEventArgs { RoutedEvent = Control.ContextRequestedEvent });
        var move = outline.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Move Section Down"));
        move.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        outline.ContextMenu.Close();
        Assert.True(tab.CurrentText.IndexOf("## Second", StringComparison.Ordinal) < tab.CurrentText.IndexOf("## First", StringComparison.Ordinal));
        Assert.Contains("## First\none\n### Child\nchild", tab.CurrentText);
        await f.Window.RunCommandAsync(CommandIds.Undo);
        Assert.Equal(original, tab.CurrentText);
        f.Window.EditorControl.CaretOffset = original.IndexOf("## First", StringComparison.Ordinal);
        await f.Window.RunCommandAsync(CommandIds.DemoteSection);
        Assert.Contains("### First\none\n#### Child\nchild", tab.CurrentText);
        await f.Window.RunCommandAsync(CommandIds.Undo);
        Assert.Equal(original, tab.CurrentText);
        await Ready(tab);
        f.Window.EditorControl.CaretOffset = original.IndexOf("## First", StringComparison.Ordinal);
        await f.Window.RunCommandAsync(CommandIds.FoldSection);
        Assert.Contains(f.Window.HeadingFolds!.AllFoldings, folding => folding.IsFolded);
        f.Shell.NewDocument("# Other\nbody");
        f.Shell.ActiveTab = tab;
        await Ready(tab);
        Pump(f.Window);
        Assert.NotEmpty(f.Window.HeadingFolds!.AllFoldings);
        Assert.Equal(original, tab.CurrentText);
    }

    [AvaloniaFact]
    public async Task Stale_outline_analysis_runs_off_ui_and_applies_only_to_the_captured_revision()
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument("# First\nbody");
        await Ready(tab);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Window.BeforeOutlineAnalysis = () => { entered.TrySetResult(); return release.Task; };
        tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, "\nchanged")]);
        var captured = tab.CurrentText;
        var command = f.Window.RunCommandAsync(CommandIds.DemoteSection);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(command.IsCompleted);
        Assert.Equal(captured, tab.CurrentText);
        release.TrySetResult();
        await command.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.StartsWith("## First", tab.CurrentText);

        await Ready(tab);
        entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Window.BeforeOutlineAnalysis = () => { entered.TrySetResult(); return release.Task; };
        tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, "\nnew edit")]);
        command = f.Window.RunCommandAsync(CommandIds.DemoteSection);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, "\nnewer edit")]);
        var newest = tab.CurrentText;
        release.TrySetResult();
        await command.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(newest, tab.CurrentText);
    }

    [AvaloniaFact]
    public async Task Outline_worker_uses_the_caret_position_at_command_invocation()
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument("# First\none\n\n# Second\ntwo");
        await Ready(tab);
        tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, "\nchanged")]);
        f.Window.EditorControl.CaretOffset = tab.CurrentText.IndexOf("one", StringComparison.Ordinal);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Window.BeforeOutlineAnalysis = () => { entered.TrySetResult(); return release.Task; };
        var command = f.Window.RunCommandAsync(CommandIds.DemoteSection);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        f.Window.EditorControl.CaretOffset = tab.CurrentText.IndexOf("two", StringComparison.Ordinal);
        release.TrySetResult();
        await command.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.StartsWith("## First\none", tab.CurrentText);
        Assert.Contains("\n# Second\ntwo", tab.CurrentText);
    }

    [AvaloniaFact]
    public async Task Outline_worker_refuses_to_apply_analysis_from_a_previous_markdown_profile()
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument("# Heading\nbody");
        await Ready(tab);
        tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, "\nchanged")]);
        var before = tab.CurrentText;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Window.BeforeOutlineAnalysis = () => { entered.TrySetResult(); return release.Task; };
        var command = f.Window.RunCommandAsync(CommandIds.DemoteSection);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        tab.SetProfile(MarkdownProfile.CommonMark);
        release.TrySetResult();
        await command.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(before, tab.CurrentText);
        Assert.Contains("changed", f.Shell.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task Newer_outline_command_supersedes_pending_preparation()
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument("# First\none\n\n# Second\ntwo");
        await Ready(tab);
        tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, "\nchanged")]);
        var firstRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = 0;
        f.Window.BeforeOutlineAnalysis = () => ++entered == 1 ? firstRelease.Task : secondRelease.Task;
        f.Window.EditorControl.CaretOffset = tab.CurrentText.IndexOf("one", StringComparison.Ordinal);
        var first = f.Window.RunCommandAsync(CommandIds.DemoteSection);
        f.Window.EditorControl.CaretOffset = tab.CurrentText.IndexOf("two", StringComparison.Ordinal);
        var second = f.Window.RunCommandAsync(CommandIds.DemoteSection);
        Assert.Equal(2, entered);
        firstRelease.TrySetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.StartsWith("# First\none", tab.CurrentText);
        secondRelease.TrySetResult();
        await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.StartsWith("# First\none", tab.CurrentText);
        Assert.Contains("\n## Second\ntwo", tab.CurrentText);
    }

    [AvaloniaFact]
    public async Task Selection_and_session_statistics_follow_real_edits_and_keep_the_initial_baseline_after_save()
    {
        using var f = new DesktopFixture();
        var tab = (await f.Shell.OpenFileAsync(await f.WriteAsync("writing.md", "---\ntarget-words: 10\n---\n# First\n\none two\n")))!;
        await Ready(tab);
        var baseline = tab.Analysis!.WordCount;
        f.Window.EditorControl.Select(tab.CurrentText.IndexOf("one two", StringComparison.Ordinal), 7);
        Pump(f.Window);
        Assert.Contains("2 selected", f.Window.FindControl<TextBlock>("StatusWords")!.Text);
        tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, "three four")]);
        await Ready(tab);
        Assert.Equal(2, tab.WordsWrittenThisSession);
        Assert.Equal("+2", f.Window.FindControl<TextBlock>("InfoSessionWords")!.Text);
        Assert.Equal($"{baseline + 2:N0} / 10", f.Window.FindControl<TextBlock>("InfoWordTarget")!.Text);
        Assert.True(await f.Shell.SaveTabAsync(tab));
        Assert.Equal(2, tab.WordsWrittenThisSession);
    }

    private static T Find<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>()
        .Single(control => AutomationProperties.GetName(control) == name || control is ContentControl content && Equals(content.Content, name));
    private static void Pump(Window window) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    private static async Task Ready(Tern.App.Documents.DocumentTab tab)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (tab.AnalysisRevision != tab.Session.Revision && DateTime.UtcNow < deadline)
        { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        Assert.Equal(tab.Session.Revision, tab.AnalysisRevision);
        Dispatcher.UIThread.RunJobs();
    }
}
