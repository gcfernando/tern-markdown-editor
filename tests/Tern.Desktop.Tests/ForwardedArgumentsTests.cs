using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.Desktop.Views;
using Tern.App.Commands;
using Tern.App.Shell;
using Tern.Desktop.Editing;
using Tern.Desktop.Services;
using Tern.Domain.Text;
using Tern.Workspaces;

namespace Tern.Desktop.Tests;

public sealed class ForwardedArgumentsTests
{
    private static Button OpenRetry(DesktopFixture f)
    {
        f.Window.ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();
        var activity = Assert.Single(f.Window.GetVisualDescendants().OfType<ActivityPresenter>());
        var buttons = activity.GetVisualDescendants().OfType<Button>().ToArray();
        Assert.DoesNotContain(buttons, b => Equals(b.Content, "Details / save copy…"));
        Assert.Contains(activity.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("could not be loaded") == true);
        return Assert.Single(buttons, b => Equals(b.Content, "Load document"));
    }

    [AvaloniaFact]
    public async Task Pending_tab_is_read_only_until_load_finishes_then_restores_its_caret_and_editing()
    {
        using var f = new DesktopFixture();
        var paths = await SeedDesktopSessionAsync(f, 12);
        await f.Shell.RestoreSessionAsync();
        var tab = f.Shell.Tabs[10];
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Shell.FileService.AfterReadForLoadAsync = async path =>
        {
            if (!WorkspacePaths.PathsEqual(path, paths[10])) return;
            entered.TrySetResult();
            await release.Task;
        };
        f.Shell.SelectTab(tab, TabActivationReason.User);
        var load = f.Shell.LoadRestoredTabAsync(tab);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Dispatcher.UIThread.RunJobs();
            f.Window.UpdateLayout();
            Assert.True(tab.IsContentPending);
            Assert.True(f.Window.Editor.IsReadOnly);
            Assert.False(f.Window.CanRunCommand(CommandIds.SaveAs));
            Assert.False(f.Window.CanRunCommand(CommandIds.ExportAs));
            Assert.Null(f.Window.FindControl<Border>("DocumentProblem"));
            Assert.Contains(f.Shell.Activities.Items, item => item.IsActive && item.Phase.Contains("Loading the restored document"));
            f.Window.Editor.Focus();
            f.Window.KeyTextInput("must not replace file");
            Assert.Equal("Document 10", await File.ReadAllTextAsync(paths[10]));
        }
        finally { release.TrySetResult(); }
        Assert.True(await load.WaitAsync(TimeSpan.FromSeconds(10)));
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();
        Assert.False(tab.IsContentPending);
        Assert.False(f.Window.Editor.IsReadOnly);
        Assert.Equal("Document 10", f.Window.Editor.Document.Text);
        Assert.Equal(5, f.Window.Editor.CaretOffset);
        Assert.True(f.Window.CanRunCommand(CommandIds.SaveAs));
        Assert.Equal("Document 10", await File.ReadAllTextAsync(paths[10]));
    }

    [AvaloniaFact]
    public async Task Missing_restored_tab_shows_retry_without_offering_a_blank_save_copy()
    {
        using var f = new DesktopFixture();
        var paths = await SeedDesktopSessionAsync(f, 12);
        await f.Shell.RestoreSessionAsync();
        var tab = f.Shell.Tabs[10];
        File.Delete(paths[10]);
        f.Shell.SelectTab(tab, TabActivationReason.User);
        Assert.False(await f.Shell.LoadRestoredTabAsync(tab));
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();

        var retry = OpenRetry(f);
        Assert.True(retry.IsVisible);
        Assert.True(f.Window.Editor.IsReadOnly);
        Assert.False(f.Window.CanRunCommand(CommandIds.SaveAs));
        await File.WriteAllTextAsync(paths[10], "Returned file");
        retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (tab.IsContentPending && deadline.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Assert.False(tab.IsContentPending);
        Assert.Equal("Returned file", f.Window.Editor.Document.Text);
        Assert.Equal("Returned file", await File.ReadAllTextAsync(paths[10]));
    }

    [AvaloniaFact]
    public async Task Missing_named_workspace_tab_shows_retry_and_keeps_its_position_when_the_file_returns()
    {
        using var f = new DesktopFixture();
        var root = Path.Combine(f.Docs, "Company");
        Directory.CreateDirectory(root);
        WorkspaceDefinition.Create(root, "Company");
        var path = Path.Combine(root, "missing.md");
        new WorkspaceContextStore(f.Shell.Paths.StateDirectory).Save(root,
            new WorkspaceWorkingContext([new("missing.md", 3, 10)], "missing.md", "Source"));

        Assert.True(await f.Shell.OpenWorkspaceAsync(root));
        var tab = Assert.Single(f.Shell.Tabs);
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();
        var retry = OpenRetry(f);
        Assert.True(tab.IsContentPending);
        Assert.True(retry.IsVisible);
        Assert.True(f.Window.Editor.IsReadOnly);
        Assert.False(f.Window.CanRunCommand(CommandIds.SaveAs));

        await File.WriteAllTextAsync(path, "Returned workspace note");
        retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (tab.IsContentPending && deadline.Elapsed < TimeSpan.FromSeconds(10))
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20);
        }
        Assert.False(tab.IsContentPending);
        Assert.Equal("Returned workspace note", f.Window.Editor.Document.Text);
        Assert.Equal(3, f.Window.Editor.CaretOffset);
        Assert.Equal("Returned workspace note", await File.ReadAllTextAsync(path));
    }

    [AvaloniaFact]
    public async Task Pending_reference_is_loaded_and_remains_pinned_during_restored_tab_admission()
    {
        using var f = new DesktopFixture();
        var paths = await SeedDesktopSessionAsync(f, 28);
        await f.Shell.RestoreSessionAsync();
        var reference = f.Shell.Tabs[20];
        Assert.True(reference.IsContentPending);
        f.Window.FindControl<ComboBox>("ReferenceTabs")!.SelectedItem = reference;
        Assert.True(await f.Shell.LoadRestoredTabAsync(reference));
        Dispatcher.UIThread.RunJobs();
        Assert.True(reference.PreventAutomaticUnload);

        foreach (var tab in f.Shell.Tabs.Where(tab => tab.FilePath != paths[20]).Take(20).ToArray())
        {
            f.Shell.SelectTab(tab, TabActivationReason.User);
            Assert.True(await f.Shell.LoadRestoredTabAsync(tab));
        }
        Dispatcher.UIThread.RunJobs();
        Assert.False(reference.IsContentPending);
        Assert.Equal("Document 20", f.Window.FindControl<AccessibleMarkdownEditor>("ReferenceEditor")!.Document.Text);
        Assert.True(f.Shell.Tabs.Count(tab => !tab.IsContentPending) <= ShellViewModel.ResidentRestoredTabLimit);
    }

    private static async Task<string[]> SeedDesktopSessionAsync(DesktopFixture fixture, int count)
    {
        var paths = new string[count];
        for (var index = 0; index < count; index++)
            paths[index] = await fixture.WriteAsync($"pending-desktop-{index:D2}.md", $"Document {index}");
        Assert.True(new SessionStore(fixture.Shell.Paths.StateDirectory).Save(new SessionSnapshot(null,
            paths.Select(path => new TabState(path, 5, 25)).ToArray(), paths[0], null,
            new Dictionary<string, FileViewState>()) { ActiveTabIndex = 0 }));
        return paths;
    }

    [AvaloniaFact]
    public async Task Restored_inactive_tabs_defer_editor_documents_and_keep_background_edits_undoable()
    {
        using var f = new DesktopFixture();
        var paths = new List<string>();
        for (var index = 0; index < 32; index++)
            paths.Add(await f.WriteAsync($"lazy-editor-{index:D2}.md", $"Document {index}"));
        Assert.True(new SessionStore(f.Shell.Paths.StateDirectory).Save(new SessionSnapshot(null,
            paths.Select(path => new TabState(path, 0, 0)).ToArray(), paths[15], null,
            new Dictionary<string, FileViewState>())
        { ActiveTabIndex = 15 }));

        await f.Shell.RestoreSessionAsync();

        Assert.Equal(paths, f.Shell.Tabs.Select(tab => tab.FilePath));
        Assert.Equal(24, f.Shell.Tabs.Count(tab => tab.IsContentPending));
        var buffers = f.Shell.Tabs.Where(tab => !tab.IsContentPending)
            .Select(tab => Assert.IsType<AvaloniaDocumentBuffer>(tab.Session.Buffer)).ToArray();
        Assert.Single(buffers, buffer => buffer.IsMaterialized);
        Assert.True(Assert.IsType<AvaloniaDocumentBuffer>(f.Shell.ActiveTab!.Session.Buffer).IsMaterialized);
        var background = f.Shell.Tabs[0];
        var deferred = Assert.IsType<AvaloniaDocumentBuffer>(background.Session.Buffer);
        Assert.False(deferred.IsMaterialized);
        var before = background.CurrentText;
        background.ApplyEdits([TextEdit.Insert(before.Length, " unsaved")]);
        Assert.True(deferred.IsMaterialized);
        Assert.True(background.IsDirty);
        Assert.True(deferred.Undo());
        Assert.Equal(before, background.CurrentText);
        Assert.False(background.IsDirty);
        Assert.Equal(before, await File.ReadAllTextAsync(paths[0]));

        var later = f.Shell.Tabs[20];
        Assert.True(later.IsContentPending);
        Assert.True(await f.Shell.LoadRestoredTabAsync(later));
        var laterBuffer = Assert.IsType<AvaloniaDocumentBuffer>(later.Session.Buffer);
        Assert.False(laterBuffer.IsMaterialized);
        later.ApplyEdits([TextEdit.Insert(later.CurrentText.Length, " unsaved")]);
        Assert.True(laterBuffer.Undo());
        Assert.Equal("Document 20", later.CurrentText);
        Assert.Equal("Document 20", await File.ReadAllTextAsync(paths[20]));
    }

    [AvaloniaFact]
    public async Task Bulk_session_restore_runs_queued_input_before_finishing_and_keeps_the_active_note_edit()
    {
        using var f = new DesktopFixture();
        var paths = new List<string>();
        for (var index = 0; index < 64; index++)
            paths.Add(await f.WriteAsync($"session-batch-{index:D2}.md", $"# Session {index}"));
        Assert.True(new SessionStore(f.Shell.Paths.StateDirectory).Save(new SessionSnapshot(null,
            paths.Select(path => new TabState(path, 0, 0)).ToArray(), paths[^1], null,
            new Dictionary<string, FileViewState>())
        { ActiveTabIndex = 63 }));
        f.Shell.UiDispatcher = new AvaloniaUiDispatcher();
        var queued = false;
        var typed = false;
        f.Shell.Tabs.CollectionChanged += (_, _) =>
        {
            if (queued || f.Shell.Tabs.Count != 2) return;
            queued = true;
            Dispatcher.UIThread.Post(() =>
            {
                Assert.InRange(f.Shell.Tabs.Count, 2, 9);
                f.Window.UpdateLayout();
                f.Window.Editor.CaretOffset = f.Window.Editor.Document.TextLength;
                f.Window.Editor.TextArea.Focus();
                f.Window.Editor.TextArea.RaiseEvent(new TextInputEventArgs
                { RoutedEvent = InputElement.TextInputEvent, Text = " typed during restore" });
                typed = true;
            }, DispatcherPriority.Input);
        };
        await Dispatcher.UIThread.InvokeAsync(() => f.Shell.RestoreSessionAsync());
        Assert.True(typed);
        Assert.Equal(paths, f.Shell.Tabs.Select(tab => tab.FilePath));
        Assert.Equal(paths[^1], f.Shell.ActiveTab!.FilePath);
        Assert.Equal("# Session 63 typed during restore", f.Shell.ActiveTab.CurrentText);
        Assert.True(f.Shell.ActiveTab.IsDirty);
        Assert.Equal("# Session 63", await File.ReadAllTextAsync(paths[^1]));
    }

    [AvaloniaFact]
    public async Task Bulk_arguments_keep_the_displayed_document_stable_for_real_input_until_the_last_file_is_ready()
    {
        using var f = new DesktopFixture();
        var live = f.Shell.NewDocument("# Existing unsaved document");
        var paths = new List<string>();
        for (var index = 0; index < 64; index++)
            paths.Add(await f.WriteAsync($"bulk-{index:D2}.md", $"# Requested {index}"));
        var selections = new List<string?>();
        f.Shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(f.Shell.ActiveTab)) selections.Add(f.Shell.ActiveTab?.FilePath);
        };
        var typed = false;
        f.Shell.Tabs.CollectionChanged += (_, _) =>
        {
            if (typed || f.Shell.Tabs.Count != 9) return;
            typed = true;
            Dispatcher.UIThread.RunJobs();
            f.Window.UpdateLayout();
            f.Window.Editor.CaretOffset = f.Window.Editor.Document.TextLength;
            f.Window.Editor.TextArea.Focus();
            f.Window.KeyTextInput(" typed during bulk open");
        };
        await Startup.OpenArgumentsAsync(f.Window, f.Shell, paths);
        Assert.True(typed);
        Assert.Equal([paths[0], paths[^1]], selections);
        Assert.Equal(paths[^1], f.Shell.ActiveTab!.FilePath);
        var first = Assert.Single(f.Shell.Tabs, tab => tab.FilePath == paths[0]);
        Assert.Equal("# Requested 0 typed during bulk open", first.CurrentText);
        Assert.True(first.IsDirty);
        Assert.Equal("# Requested 0", await File.ReadAllTextAsync(paths[0]));
        Assert.Equal("# Existing unsaved document", live.CurrentText);
        Assert.Contains(live, f.Shell.Tabs);
        Assert.Equal(65, f.Shell.Tabs.Count);
    }

    [AvaloniaFact]
    public async Task Forwarded_arguments_open_new_tabs_without_restoring_old_tabs_or_losing_live_edits()
    {
        using var f = new DesktopFixture();
        var previous = await f.WriteAsync("previous-session.md", "# Previous");
        var live = (await f.Shell.OpenFileAsync(await f.WriteAsync("live.md", "# Live")))!;
        live.ApplyEdits([TextEdit.Insert(live.CurrentText.Length, "\nunsaved live edit")]);
        var saved = new SessionStore(f.Shell.Paths.StateDirectory);
        Assert.True(saved.Save(new SessionSnapshot(null, [new(previous, 0, 0)], previous, null,
            new Dictionary<string, FileViewState>())));
        var forwarded = await f.WriteAsync("forwarded file.md", "# Forwarded");
        await Startup.OpenArgumentsAsync(f.Window, f.Shell, [forwarded]);
        Assert.Equal(2, f.Shell.Tabs.Count);
        Assert.DoesNotContain(f.Shell.Tabs, tab => tab.FilePath == previous);
        Assert.Equal(forwarded, f.Shell.ActiveTab!.FilePath);
        Assert.True(live.IsDirty);
        Assert.Contains("unsaved live edit", live.CurrentText);
    }
}
