using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Tern.App.Commands;
using Tern.App.Documents;
using Tern.Desktop.Editing;
using Tern.Domain.Documents;
using Tern.Domain.Text;
using Tern.Filesystem;
using Tern.Markdown;
using Tern.Workspaces;

namespace Tern.Desktop.Tests;

public sealed class AnalysisSchedulingTests
{
    [AvaloniaFact]
    public async Task Edit_burst_captures_only_the_latest_analysis_snapshot_on_the_owner()
    {
        var initial = "# Start\n" + new string('a', 250_000) + "\n";
        var session = new DocumentSession(null, initial, TextFileFormat.NewFileDefault, null);
        var buffer = new MeasuredBuffer(initial);
        session.AttachBuffer(buffer);
        using var tab = new DocumentTab(session, new DocumentFileService(), MarkdownProfile.Extended);
        await Until(() => tab.AnalysisRevision == session.Revision);
        buffer.ResetMeasurements();

        for (var i = 0; i < 100; i++)
            tab.ApplyEdits([TextEdit.Insert(buffer.Length, "x")]);

        Assert.Equal(0, buffer.Captures);
        var immediate = session.GetSnapshot();
        Assert.Equal(initial + new string('x', 100), immediate.Text);
        await Until(() => tab.AnalysisRevision == session.Revision);

        Assert.Equal(1, buffer.Captures);
        Assert.True(buffer.CapturedOnOwner);
        Assert.True(buffer.MaterializedOffOwner);
        Assert.Equal(immediate.Text.Length, tab.Analysis!.CharacterCount);
        Assert.Equal("Start", Assert.Single(tab.Analysis.Headings).Text);
        TestContext.Current.TestOutputHelper!.WriteLine($"100 edits: analysis captures={buffer.Captures}, owner allocation={buffer.AllocatedBytes} bytes, owner capture={buffer.CaptureTime.TotalMilliseconds:F3} ms");
    }

    [AvaloniaFact]
    public async Task Metadata_changes_do_not_reparse_and_pending_text_uses_the_latest_revision()
    {
        var session = new DocumentSession(null, "# Heading\n", TextFileFormat.NewFileDefault, null);
        var buffer = new MeasuredBuffer("# Heading\n");
        session.AttachBuffer(buffer);
        using var tab = new DocumentTab(session, new DocumentFileService(), MarkdownProfile.Extended);
        await Until(() => tab.AnalysisRevision == session.Revision);
        buffer.ResetMeasurements();
        var original = tab.Analysis;

        session.SetDraftName("Name");
        session.SetReadOnly(true);
        session.ChangeFormat(session.Format with { HasBom = true });
        Assert.Same(original, tab.Analysis);
        Assert.Equal(session.Revision, tab.AnalysisRevision);
        await Task.Delay(250);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, buffer.Captures);

        session.SetReadOnly(false);
        tab.ApplyEdits([TextEdit.Insert(buffer.Length, "New text")]);
        var textRevision = session.TextRevision;
        session.ChangeFormat(session.Format with { HasBom = false });
        Assert.Equal(textRevision, session.TextRevision);
        await Until(() => tab.AnalysisRevision == session.Revision);
        Assert.Equal(1, buffer.Captures);
        Assert.Equal(buffer.Length, tab.Analysis!.CharacterCount);
    }

    [AvaloniaFact]
    public async Task Avalonia_snapshot_remains_immutable_and_can_be_materialized_on_a_worker()
    {
        var buffer = new AvaloniaDocumentBuffer("before");
        var snapshot = buffer.CaptureTextSnapshot();
        buffer.Apply([TextEdit.Insert(buffer.Length, " after")]);
        Assert.Equal("before", await Task.Run(snapshot));
        Assert.Equal("before after", buffer.GetText());
    }

    [AvaloniaFact]
    public async Task Large_equal_length_edits_and_reverts_verify_without_reading_the_live_text_on_each_edit()
    {
        var initial = "# Large\n" + new string('a', 100_000);
        var session = new DocumentSession(null, initial, TextFileFormat.NewFileDefault, null);
        var buffer = new MeasuredBuffer(initial);
        session.AttachBuffer(buffer);
        using var tab = new DocumentTab(session, new DocumentFileService(), MarkdownProfile.Extended);
        await Until(() => tab.AnalysisRevision == session.Revision);
        buffer.ResetMeasurements();

        tab.ApplyEdits([new TextEdit(buffer.Length - 1, 1, "b")]);
        Assert.True(session.IsDirty);
        tab.ApplyEdits([new TextEdit(buffer.Length - 1, 1, "a")]);
        Assert.True(session.IsDirty);
        Assert.Equal(0, buffer.TextReads);
        await Until(() => !session.IsDirty && tab.AnalysisRevision == session.Revision);
        Assert.Equal(1, buffer.Captures);

        Assert.True(buffer.Undo());
        Assert.True(session.IsDirty);
        Assert.True(buffer.Undo());
        Assert.True(session.IsDirty);
        await Until(() => !session.IsDirty && tab.AnalysisRevision == session.Revision);
        Assert.True(buffer.Redo());
        Assert.True(session.IsDirty);
        Assert.True(buffer.Redo());
        await Until(() => !session.IsDirty && tab.AnalysisRevision == session.Revision);
        Assert.Equal(initial, session.GetSnapshot().Text);
    }

    [AvaloniaFact]
    public async Task Tab_analysis_waits_for_the_shared_budget_and_superseded_work_does_not_publish()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(WorkspaceAnalysisBudget.CapacityBytes, cancellation.Token);
        var session = new DocumentSession(null, "# Initial\n", TextFileFormat.NewFileDefault, null);
        var buffer = new MeasuredBuffer("# Initial\n");
        session.AttachBuffer(buffer);
        using var tab = new DocumentTab(session, new DocumentFileService(), MarkdownProfile.Extended);
        await Until(() => buffer.Captures > 0);
        Assert.Null(tab.Analysis);

        tab.ApplyEdits([new TextEdit(2, 7, "Latest")]);
        reservation.Dispose();
        await Until(() => tab.AnalysisRevision == session.Revision);

        Assert.Equal("Latest", Assert.Single(tab.Analysis!.Headings).Text);
        Assert.Equal(session.GetSnapshot().Text.Length, tab.Analysis.CharacterCount);
    }

    [AvaloniaFact]
    public async Task Large_note_shows_recoverable_analysis_state_without_reporting_partial_counts()
    {
        using var fixture = new DesktopFixture();
        await fixture.Window.RunCommandAsync(CommandIds.ViewSource);
        var paragraph = new string('x', 4096) + "\n\n";
        var source = "# Large\n\n" + string.Concat(Enumerable.Repeat(paragraph,
            DocumentTab.AutomaticAnalysisCharacterLimit / paragraph.Length + 1));
        var tab = (await fixture.Shell.OpenFileAsync(await fixture.WriteAsync("large.md", source)))!;
        Dispatcher.UIThread.RunJobs();
        await Until(() => tab.IsAnalysisDeferred);

        Assert.True(tab.IsAnalysisDeferred);
        Assert.True(fixture.Window.StatusAnalysisButton.IsVisible);
        Assert.Equal("Run full analysis", fixture.Window.StatusAnalysisButton.Content);
        Assert.Equal("Word count unavailable", fixture.Window.StatusWords.Text);
        Assert.Contains("paused", fixture.Window.OutlineEmpty.Text!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("paused", fixture.Window.LinksEmpty.Text!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("–", fixture.Window.InfoWords.Text);
        Assert.Equal(source.Length, fixture.Window.EditorControl.Document.TextLength);

        fixture.Window.StatusAnalysisButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Until(() => tab.AnalysisRevision == tab.Session.Revision);
        Assert.False(tab.IsAnalysisDeferred);
        Assert.False(fixture.Window.StatusAnalysisButton.IsVisible);
        Assert.Equal(source.Length, tab.Analysis!.CharacterCount);
        Assert.Contains("words", fixture.Window.StatusWords.Text);

        tab.ApplyEdits([TextEdit.Insert(tab.Session.Buffer.Length, "edited")]);
        await Until(() => tab.IsAnalysisDeferred && fixture.Window.StatusAnalysisButton.IsVisible);
        Assert.True(tab.IsAnalysisDeferred);
        Assert.Equal(source + "edited", tab.CurrentText);
    }

    private static async Task Until(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.Elapsed < TimeSpan.FromSeconds(15))
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(condition(), "The latest analysis was not published.");
    }

    private sealed class MeasuredBuffer(string text) : IDocumentBuffer
    {
        private readonly AvaloniaDocumentBuffer _inner = new(text);
        private readonly int _owner = Environment.CurrentManagedThreadId;

        public event EventHandler<BufferChangedEventArgs>? Changed
        {
            add => _inner.Changed += value;
            remove => _inner.Changed -= value;
        }

        public int Captures { get; private set; }
        public long AllocatedBytes { get; private set; }
        public TimeSpan CaptureTime { get; private set; }
        public bool CapturedOnOwner { get; private set; } = true;
        public bool MaterializedOffOwner { get; private set; }
        public int TextReads { get; private set; }
        public int Length => _inner.Length;
        public string GetText() { TextReads++; return _inner.GetText(); }
        public void Apply(IReadOnlyList<TextEdit> edits) => _inner.Apply(edits);
        public bool Undo() => _inner.Undo();
        public bool Redo() => _inner.Redo();

        public Func<string> CaptureTextSnapshot()
        {
            CapturedOnOwner &= Environment.CurrentManagedThreadId == _owner;
            var before = GC.GetAllocatedBytesForCurrentThread();
            var started = Stopwatch.GetTimestamp();
            var snapshot = _inner.CaptureTextSnapshot();
            CaptureTime += Stopwatch.GetElapsedTime(started);
            AllocatedBytes += GC.GetAllocatedBytesForCurrentThread() - before;
            Captures++;
            return () =>
            {
                MaterializedOffOwner |= Environment.CurrentManagedThreadId != _owner;
                return snapshot();
            };
        }

        public void ResetMeasurements()
        {
            Captures = 0;
            AllocatedBytes = 0;
            CaptureTime = TimeSpan.Zero;
            CapturedOnOwner = true;
            MaterializedOffOwner = false;
            TextReads = 0;
        }
    }
}
