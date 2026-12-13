using System.Diagnostics.Metrics;
using Tern.App.Documents;
using Tern.App.Panels;
using Tern.Domain.Text;
using Tern.Markdown;
using Tern.Workspaces;

namespace Tern.App.Tests;

[CollectionDefinition("Parse measurement", DisableParallelization = true)]
public sealed class ParseMeasurementDefinition;

[Collection("Parse measurement")]
public sealed class SharedDocumentAnalysisTests
{
    [Fact]
    public async Task One_edit_shares_complete_analysis_with_graph_tasks_and_search()
    {
        using var fixture = new ShellFixture();
        var path = await fixture.WriteAsync("note.md", "# Initial\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        await Until(() => tab.AnalysisRevision == tab.Session.Revision);

        var parses = 0L;
        using var listener = Listen(() => Interlocked.Increment(ref parses));
        const string text = "---\r\ntitle: Shared facts\r\n---\r\n\r\n# Heading 😀\r\n\r\n"
            + "- [ ] sharedneedle\r\n\r\n[Target](missing.md#section)\r\n\r\n"
            + "| A | B |\r\n| --- | --- |\r\n| C | D |\r\n";
        tab.ApplyEdits([new TextEdit(0, tab.Session.Buffer.Length, text)]);
        var pending = Assert.IsType<DocumentAnalysisSnapshot>(
            tab.CaptureAnalysisSnapshot(MarkdownProfile.Extended));
        var buffers = new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer)
        {
            [path] = new(tab.Session.Id, tab.Session.TextRevision, text.Length, true,
                () => throw new InvalidOperationException("The current analysis should be shared."), null)
            { PendingAnalysis = pending },
        };
        var scan = workspace.Tasks.ScanAsync(workspace.Snapshot.Files, MarkdownProfile.Extended, buffers);
        await Task.WhenAll(scan, workspace.GraphIdle).WaitAsync(TimeSpan.FromSeconds(15));

        var task = Assert.Single((await scan).Entries);
        Assert.Contains("sharedneedle", task.Text);
        Assert.Equal("Shared facts", workspace.Graph.GetDocument(path)!.Title);
        Assert.Equal("Heading 😀", Assert.Single(workspace.Graph.GetDocument(path)!.Headings).Text);
        var link = Assert.Single(workspace.Graph.GetOutgoing(path)).Link;
        Assert.Equal("missing.md#section", text[link.Range.Start..link.Range.End]);
        Assert.Single(workspace.Search("sharedneedle").Hits);
        await Until(() => tab.AnalysisRevision == tab.Session.Revision);
        Assert.Single(tab.Analysis!.Tasks);
        Assert.Single(tab.Analysis.Tables);
        Assert.Equal(1, Interlocked.Read(ref parses));
    }

    [Fact]
    public async Task Superseded_and_cross_profile_snapshots_cannot_supply_tasks_or_graph_facts()
    {
        using var fixture = new ShellFixture();
        var path = await fixture.WriteAsync("note.md", "# Initial\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        await Until(() => tab.AnalysisRevision == tab.Session.Revision);

        const string oldText = "# Old\n- [ ] earlier\n";
        const string newText = "# New\n- [x] current\n";
        tab.ApplyEdits([new TextEdit(0, tab.Session.Buffer.Length, oldText)]);
        var old = tab.CaptureAnalysisSnapshot(MarkdownProfile.Extended)!;
        tab.ApplyEdits([new TextEdit(0, tab.Session.Buffer.Length, newText)]);
        Assert.Null(await old.GetAsync(MarkdownProfile.Extended, oldText.Length, CancellationToken.None));
        var buffers = new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer)
        {
            [path] = new(tab.Session.Id, tab.Session.TextRevision, newText.Length, true, () => newText, null)
            { PendingAnalysis = old },
        };
        var latest = await workspace.Tasks.ScanAsync(workspace.Snapshot.Files, MarkdownProfile.Extended, buffers);
        Assert.True(Assert.Single(latest.Entries).Checked);
        Assert.Contains("current", latest.Entries[0].Text);
        await workspace.GraphIdle.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal("New", workspace.Graph.GetDocument(path)!.Title);

        tab.SetProfile(MarkdownProfile.CommonMark);
        const string profileText = "---\ntitle: Workspace title\n---\n\n# Visible\n- [ ] task\n";
        tab.ApplyEdits([new TextEdit(0, tab.Session.Buffer.Length, profileText)]);
        Assert.Null(tab.CaptureAnalysisSnapshot(MarkdownProfile.Extended));
        await workspace.GraphIdle.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal("Workspace title", workspace.Graph.GetDocument(path)!.Title);
        await Until(() => tab.AnalysisRevision == tab.Session.Revision);
        Assert.Equal(MarkdownProfile.CommonMark, tab.Analysis!.Profile);
        Assert.Null(tab.Analysis.FrontMatter);
    }

    [Fact]
    public async Task Task_scan_rejects_another_sessions_analysis_even_when_revision_and_length_match()
    {
        using var fixture = new ShellFixture();
        var path = await fixture.WriteAsync("note.md", "# Disk\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        const string current = "- [x] new\n";
        const string other = "- [ ] old\n";
        var foreign = new DocumentAnalysisSnapshot(Guid.NewGuid(), 1, other.Length, MarkdownProfile.Extended,
            Task.FromResult<MarkdownAnalysis?>(MarkdownAnalyzer.Analyze(other, MarkdownProfile.Extended)));
        var reads = 0;
        var buffers = new Dictionary<string, TaskBufferSnapshot>(WorkspacePaths.Comparer)
        {
            [path] = new(Guid.NewGuid(), 1, current.Length, true, () => { reads++; return current; }, null)
            { PendingAnalysis = foreign },
        };
        var result = await workspace.Tasks.ScanAsync(workspace.Snapshot.Files, MarkdownProfile.Extended, buffers);
        Assert.Equal(1, reads);
        Assert.True(Assert.Single(result.Entries).Checked);
        Assert.Contains("new", result.Entries[0].Text);
    }

    [Fact]
    public async Task Search_does_not_wait_for_analysis_when_the_editor_worker_is_blocked()
    {
        using var fixture = new ShellFixture();
        var path = await fixture.WriteAsync("note.md", "# Initial\n");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        var tab = (await fixture.Shell.OpenFileAsync(path))!;
        await Until(() => tab.AnalysisRevision == tab.Session.Revision);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(WorkspaceAnalysisBudget.CapacityBytes, timeout.Token);
        tab.ApplyEdits([TextEdit.Insert(tab.Session.Buffer.Length, "\nsearchbeforeanalysis\n")]);
        var result = await Task.Run(() => workspace.Search("searchbeforeanalysis"), timeout.Token);
        Assert.Single(result.Hits);
        reservation.Dispose();
        await workspace.GraphIdle.WaitAsync(timeout.Token);
        await Until(() => tab.AnalysisRevision == tab.Session.Revision);
    }

    private static MeterListener Listen(Action parsed)
    {
        var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == "Tern.Markdown" && instrument.Name == "tern.markdown.parse")
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => parsed());
        listener.Start();
        return listener;
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.True(condition(), "The current document analysis did not finish.");
    }
}
