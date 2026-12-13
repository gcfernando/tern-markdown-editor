using System.Diagnostics;
using System.Diagnostics.Metrics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Tern.App.Commands;
using Tern.Desktop.ViewModels;
using Tern.Domain.Text;
using Tern.Markdown;
using Tern.Rendering.Preview;

namespace Tern.Desktop.Tests;

[CollectionDefinition("Desktop parse measurement", DisableParallelization = true)]
public sealed class DesktopParseMeasurementDefinition;

[Collection("Desktop parse measurement")]
public sealed class SharedAnalysisDesktopTests
{
    [AvaloniaFact]
    public async Task Split_edit_with_workspace_and_tasks_parses_the_editor_and_preview_once_each()
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("note.md", "# Initial\n\n- [ ] initial task\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        await fixture.Window.RunCommandAsync(CommandIds.ViewSplit);
        await fixture.Window.RebuildPreviewAsync();
        await fixture.Window.ShowNavAsync("Tasks");
        await Until(() => tab.AnalysisRevision == tab.Session.Revision
            && fixture.Window.PreviewControl.Document?.Outline.Any(item => item.Text == "Initial") == true);
        await Task.Delay(800);
        Dispatcher.UIThread.RunJobs();

        var parses = 0L;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == "Tern.Markdown" && instrument.Name == "tern.markdown.parse")
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => Interlocked.Increment(ref parses));
        listener.Start();

        const string text = "# Measured 😀\n\n- [ ] updated task\n\n[Link](missing.md#heading)\n\n"
            + "| A | B |\n| --- | --- |\n| C | D |\n";
        tab.ApplyEdits([new TextEdit(0, tab.Session.Buffer.Length, text)]);
        await Until(() => tab.AnalysisRevision == tab.Session.Revision
            && workspace.Graph.GetDocument(path)?.Title == "Measured 😀"
            && fixture.Window.PreviewControl.Document?.Outline.Any(item => item.Text == "Measured 😀") == true
            && fixture.Window.SideList.Items.OfType<SideRow>().Any(row => row.IsTask && row.Title == "updated task"));
        await Task.Delay(600);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, Interlocked.Read(ref parses));
        Assert.Equal(MarkdownProfile.Extended, tab.Analysis!.Profile);
        Assert.Single(tab.Analysis.Tasks);
        Assert.Single(tab.Analysis.Tables);
        Assert.Single(workspace.Graph.GetOutgoing(path));
        Assert.Equal(text.Length, fixture.Window.PreviewControl.Document!.SourceLength);
        TestContext.Current.TestOutputHelper!.WriteLine("Observed 2 parses: one complete editor analysis and one independent preview.");
        listener.Dispose();

        var limitedPreview = PreviewBuilder.Build(text, new PreviewOptions
        {
            Profile = MarkdownProfile.Extended,
            MaxSourceLength = 12,
        });
        Assert.True(limitedPreview.Truncated);
        Assert.True(limitedPreview.SourceLength < text.Length);
        Assert.Single(tab.Analysis.Tasks);
        Assert.Single(tab.Analysis.Tables);
    }

    [AvaloniaFact]
    public async Task Toggling_a_workspace_task_reuses_the_tabs_analysis_instead_of_parsing_again()
    {
        using var fixture = new DesktopFixture();
        var path = await fixture.WriteAsync("reuse.md", "# Reuse\n\n- [ ] one\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        await fixture.Window.ShowNavAsync("Tasks");
        await Until(() => tab.AnalysisRevision == tab.Session.Revision
            && fixture.Window.SideList.Items.OfType<SideRow>().Any(row => row.IsTask && row.Title == "one"));
        await Task.Delay(800);
        Dispatcher.UIThread.RunJobs();
        var task = fixture.Window.SideList.Items.OfType<SideRow>().First(row => row.IsTask && row.Title == "one").Task!;

        var parses = 0L;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == "Tern.Markdown" && instrument.Name == "tern.markdown.parse")
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => Interlocked.Increment(ref parses));
        listener.Start();
        Assert.True(await fixture.Window.ToggleWorkspaceTaskAsync(task));
        var duringToggle = Interlocked.Read(ref parses);
        listener.Dispose();

        Assert.Contains("[x] one", tab.CurrentText);
        Assert.Equal(2, duringToggle); // the edit's own re-analysis and the follow-up task scan; the toggle itself must not add a third
    }

    [AvaloniaFact]
    public async Task On_demand_outline_command_awaits_the_in_flight_analysis_without_parsing_again()
    {
        using var fixture = new DesktopFixture();
        var tab = fixture.Shell.NewDocument("# First\nbody");
        await fixture.Window.RunCommandAsync(CommandIds.ViewSource);
        await Until(() => tab.AnalysisRevision == tab.Session.Revision);
        Dispatcher.UIThread.RunJobs();

        var parses = 0L;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == "Tern.Markdown" && instrument.Name == "tern.markdown.parse")
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => Interlocked.Increment(ref parses));
        listener.Start();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var reservation = await Tern.Workspaces.WorkspaceAnalysisBudget.AcquireAsync(Tern.Workspaces.WorkspaceAnalysisBudget.CapacityBytes, timeout.Token);
        try
        {
            tab.ApplyEdits([new TextEdit(tab.Session.Buffer.Length, 0, "\nmore")]);
            await Task.Delay(800); // let the tab's debounced analysis be captured and queue behind the budget
            Dispatcher.UIThread.RunJobs();
            var command = fixture.Window.RunCommandAsync(CommandIds.DemoteSection);
            await Task.Delay(300);
            Dispatcher.UIThread.RunJobs();
            Assert.False(command.IsCompleted);
            Assert.Equal(0, Interlocked.Read(ref parses));
            reservation.Dispose();
            await command.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally { reservation.Dispose(); }
        await Until(() => tab.AnalysisRevision == tab.Session.Revision);
        await Task.Delay(300);
        Dispatcher.UIThread.RunJobs();

        Assert.StartsWith("## First", tab.CurrentText);
        Assert.Equal(2, Interlocked.Read(ref parses)); // one for the edit, one for the demote's own edit; the command itself added none
    }

    private static async Task Until(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.Elapsed < TimeSpan.FromSeconds(15))
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(condition(), "The editor, preview, graph and Tasks did not settle on the edited revision.");
    }
}
