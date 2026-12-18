using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Tern.App.Documents;
using Tern.App.Shell;
using Tern.Desktop.Views;
using Tern.Domain.Merging;
using Tern.Domain.Text;
using Tern.Markdown;

namespace Tern.Desktop.Tests;

public sealed class GuiConfidenceTests
{
    private static T Named<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetName(c) == name);

    [AvaloniaFact]
    public void Protection_prioritizes_failures_and_never_calls_a_checkpoint_a_disk_save()
    {
        using var fixture = new DesktopFixture();
        var tab = fixture.Shell.NewDocument("Draft");
        tab.CheckpointRevision = tab.Session.Revision;
        var protectedState = DocumentProtection.For(tab, DocumentState.NewModified);
        Assert.Contains("Unsaved", protectedState.Label);
        Assert.Equal(ActivitySeverity.Neutral, protectedState.Severity);
        tab.RecoveryError = "Checkpoint unavailable";
        Assert.Equal(ActivitySeverity.Error, DocumentProtection.For(tab, DocumentState.NewModified).Severity);
        Assert.Null(fixture.Window.FindControl<Border>("DocumentProblem"));
        var notice = Assert.Single(fixture.Shell.Activities.Items, item => item.Phase.StartsWith("Recovery failed", StringComparison.Ordinal));
        Assert.Equal(ActivitySeverity.Error, notice.Severity);
        fixture.Shell.NewDocument("Other");
        fixture.Shell.Activities.DismissAll();
        fixture.Window.ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        fixture.Window.UpdateLayout();
        var details = Assert.Single(fixture.Window.GetVisualDescendants().OfType<Button>(),
            b => Equals(b.Content, "Details / save copy…"));
        details.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Same(tab, fixture.Shell.ActiveTab);
        fixture.Window.UpdateLayout();
        Assert.Contains(fixture.Window.GetVisualDescendants().OfType<TextBox>(), t => t.Text?.Contains("Checkpoint unavailable") == true);
        tab.RecoveryError = null;
        Assert.DoesNotContain(fixture.Shell.Activities.Items, item => item.Id == notice.Id);
    }

    [AvaloniaFact]
    public async Task Activity_records_external_deletion_while_editing_and_keeps_warning_after_recreation()
    {
        using var f = new DesktopFixture();
        var path = Path.Combine(f.Docs, "physical-delete.md");
        var tab = f.Shell.NewDocument("Saved");
        f.Dialogs.SavePath = path;
        Assert.True(await f.Shell.SaveTabAsAsync(tab));
        tab.ApplyEdits([TextEdit.Insert(0, "Editing ")]);
        f.Shell.Activities.DismissAll();
        File.Delete(path);
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        while (tab.Session.Baseline is not null && deadline.Elapsed < TimeSpan.FromSeconds(10))
            await Task.Delay(50);
        Assert.Null(tab.Session.Baseline);
        Assert.Equal("Editing Saved", tab.CurrentText);
        Assert.False(File.Exists(path));
        var warning = Assert.Single(f.Shell.Activities.Items, item => item.Severity == ActivitySeverity.Warning
            && item.Phase.Contains("physical-delete.md is missing", StringComparison.Ordinal));
        Assert.True(warning.CanDismiss);
        await f.Window.CheckExternalChangesAsync(tab);
        Assert.True(await f.Shell.SaveTabAsync(tab));
        Assert.Equal(tab.CurrentText, await File.ReadAllTextAsync(path));
        Assert.Equal(1, Assert.Single(f.Shell.Activities.Items, item => item.Id == warning.Id).Occurrences);
        f.Window.ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();
        var activity = Assert.Single(f.Window.GetVisualDescendants().OfType<ActivityPresenter>());
        Assert.Single(activity.GetVisualDescendants().OfType<ComboBox>()).SelectedIndex = 2;
        f.Window.UpdateLayout();
        Assert.Contains(activity.GetVisualDescendants().OfType<TextBlock>(),
            t => t.Name == "OperationPhase" && t.Text?.Contains("physical-delete.md", StringComparison.Ordinal) == true);
    }

    [AvaloniaFact]
    public async Task Activity_shows_one_live_warning_for_a_missing_file_and_updates_the_available_actions()
    {
        using var f = new DesktopFixture();
        var path = Path.Combine(f.Docs, "note.md");
        await File.WriteAllTextAsync(path, "Note");
        var tab = (await f.Shell.OpenFileAsync(path))!;
        tab.Conflict = new ConflictState(Tern.Filesystem.ConflictKind.DeletedOnDisk, null);
        ActivityItem Notice() => Assert.Single(f.Shell.Activities.Items, i => i.State == ActivityState.AttentionRequired);
        Assert.Equal("File missing. Your open text is kept.", Notice().Phase);
        Assert.Equal(ActivitySeverity.Warning, Notice().Severity);
        Assert.Equal("Details / save copy…", Assert.Single(Notice().Actions).Label);
        Assert.Null(f.Window.FindControl<Border>("DocumentProblem"));
        tab.Conflict = new ConflictState(Tern.Filesystem.ConflictKind.ModifiedOnDisk, null);
        Assert.Equal(["Reload", "Details / save copy…"], Notice().Actions.Select(a => a.Label));
        tab.ApplyEdits([new TextEdit(0, 0, "Draft")]);
        Assert.Equal(["Compare…", "Reload", "Keep mine", "Details / save copy…"], Notice().Actions.Select(a => a.Label));
        tab.Conflict = null;
        Assert.DoesNotContain(f.Shell.Activities.Items, i => i.State == ActivityState.AttentionRequired);
    }

    [AvaloniaFact]
    public async Task Export_locks_one_captured_request_and_preserves_all_warnings_and_output_actions()
    {
        using var fixture = new DesktopFixture();
        var path = Path.Combine(fixture.Docs, "output.html");
        var window = new ExportWindow("draft.md", null, "# Test\n\n![One](missing-a.png)\n\n![Two](missing-b.png)", MarkdownProfile.Gfm, null, ExportFormat.Html);
        var gate = new TaskCompletionSource();
        var calls = 0;
        window.BeforeExport = () => { calls++; return gate.Task; };
        window.Show();
        var work = window.ExportAsync(path);
        Assert.True(window.IsExporting);
        Assert.False(await window.ExportAsync(path));
        window.Format = ExportFormat.Pdf;
        Assert.Equal(ExportFormat.Html, window.Format);
        Assert.Equal(1, calls);
        gate.SetResult();
        Assert.True(await work);
        Assert.True(window.Warnings.Count >= 2);
        var notes = window.GetVisualDescendants().OfType<Expander>().Single(e => e.Header?.ToString()?.StartsWith("Export notes", StringComparison.Ordinal) == true);
        Assert.False(notes.IsExpanded);
        notes.IsExpanded = true;
        window.UpdateLayout();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Contains("One", Named<TextBox>(window, "All export warnings and omissions").Text);
        Assert.Contains("Two", Named<TextBox>(window, "All export warnings and omissions").Text);
        Assert.All(window.Warnings, warning => Assert.Contains(warning, Named<TextBox>(window, "All export warnings and omissions").Text));
        window.LaunchOutput = (_, _) => "No registered viewer";
        window.OpenResult(false);
        Assert.Contains("Output was created", window.StatusText);
        Assert.True(File.Exists(path));
        Assert.Equal(1, calls);
        window.Close();
    }

    [AvaloniaFact]
    public void Manual_merge_edits_do_not_review_other_conflicts_or_enable_implicit_acceptance()
    {
        var a = new ConflictRegion("old-a\n", "mine-a\n", "disk-a\n");
        var b = new ConflictRegion("old-b\n", "mine-b\n", "disk-b\n");
        var window = new MergeWindow("draft.md", new MergeResult([a, b]));
        window.Show();
        Named<TextBox>(window, "Merged result").Text = "Manual text\n";
        Assert.False(Named<Button>(window, "Accept merged text").IsEnabled);
        Named<Button>(window, "Mark this conflict resolved manually").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(Named<Button>(window, "Accept merged text").IsEnabled);
        Named<Button>(window, "Next conflict").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Named<Button>(window, "Mark this conflict resolved manually").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.True(Named<Button>(window, "Accept merged text").IsEnabled);
        Assert.Equal("Manual text\n", Named<TextBox>(window, "Merged result").Text);
        window.Close();
    }
}
