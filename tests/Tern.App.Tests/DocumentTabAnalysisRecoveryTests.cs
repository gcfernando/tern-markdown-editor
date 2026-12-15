using System.Reflection;
using System.Runtime.CompilerServices;
using Tern.App.Documents;
using Tern.Domain.Documents;
using Tern.Domain.Text;
using Tern.Filesystem;
using Tern.Markdown;
using Tern.Workspaces;

namespace Tern.App.Tests;

public sealed class DocumentTabAnalysisRecoveryTests
{
    [Fact]
    public async Task A_failed_analysis_does_not_stop_later_analysis_of_the_document()
    {
        using var dir = new TempDir();
        var path = dir.File("note.md");
        await File.WriteAllTextAsync(path, "# First");
        using var tab = await DocumentTab.OpenAsync(path, new DocumentFileService(), MarkdownProfile.Extended);
        await UntilAnalyzed(tab);

        typeof(DocumentTab).GetField("_analysisWork", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(tab, Task.FromException(new InvalidOperationException("Synthetic analysis failure")));
        tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, "\n\n## Second")]);
        await UntilAnalyzed(tab);

        Assert.Equal(tab.Session.Revision, tab.AnalysisRevision);
        Assert.Contains(tab.Analysis!.Headings, heading => heading.Text == "Second");
    }

    [Fact]
    public async Task Starting_text_can_be_collected_after_its_count_and_new_saved_baseline_are_established()
    {
        using var dir = new TempDir();
        var (tab, initial) = CreateLargeTab();
        using (tab)
        {
            await UntilAnalyzed(tab);
            Assert.Equal(0, tab.WordsWrittenThisSession);
            for (var i = 0; i < 3; i++)
            {
                tab.ApplyEdits([TextEdit.Insert(tab.Session.Buffer.Length, " extra")]);
                await UntilAnalyzed(tab);
                var result = i == 0 ? await tab.SaveAsAsync(dir.File("note.md"), false) : await tab.SaveAsync();
                Assert.IsType<SaveSucceeded>(result);
            }

            Assert.Equal(3, tab.WordsWrittenThisSession);
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Assert.False(initial.TryGetTarget(out _));
        }
    }

    [Fact]
    public async Task Initial_analysis_failure_keeps_the_original_word_count_reference_for_a_retry()
    {
        const string startingText = "# Original words\n\none two";
        var session = new DocumentSession(null, startingText, TextFileFormat.NewFileDefault, null);
        using var tab = new DocumentTab(session, new DocumentFileService(), (MarkdownProfile)999);
        var failurePublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tab.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(DocumentTab.AnalysisError) && tab.AnalysisError is not null)
                failurePublished.TrySetResult();
        };
        if (tab.AnalysisError is null) await failurePublished.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(tab.Analysis);
        Assert.Contains("could not finish", tab.AnalysisError);

        tab.ApplyEdits([TextEdit.Insert(session.Buffer.Length, " three four")]);
        tab.SetProfile(MarkdownProfile.Extended);
        await UntilAnalyzed(tab);
        Assert.Null(tab.AnalysisError);
        Assert.Equal(2, tab.WordsWrittenThisSession);
    }

    [Fact]
    public async Task Large_document_analysis_is_deferred_recoverable_and_does_not_change_saved_source()
    {
        using var dir = new TempDir();
        var paragraph = new string('x', 4096) + "\n\n";
        var source = "# Large\n\n" + string.Concat(Enumerable.Repeat(paragraph,
            DocumentTab.AutomaticAnalysisCharacterLimit / paragraph.Length + 1));
        var path = dir.File("large.md");
        await File.WriteAllTextAsync(path, source);
        using var tab = await DocumentTab.OpenAsync(path, new DocumentFileService(), MarkdownProfile.Extended);

        Assert.True(tab.IsAnalysisDeferred);
        Assert.False(tab.IsAnalysisPending);
        Assert.Null(tab.Analysis);
        Assert.Equal(-1, tab.AnalysisRevision);

        tab.ApplyEdits([TextEdit.Insert(tab.Session.Buffer.Length, "added")]);
        var edited = source + "added";
        Assert.True(tab.IsDirty);
        Assert.IsType<SaveSucceeded>(await tab.SaveAsync());
        Assert.Equal(edited, await File.ReadAllTextAsync(path));

        tab.RequestFullAnalysis();
        Assert.False(tab.IsAnalysisDeferred);
        await UntilAnalyzed(tab, TimeSpan.FromSeconds(30));
        Assert.Equal(edited.Length, tab.Analysis!.CharacterCount);
        Assert.Equal("Large", Assert.Single(tab.Analysis.Headings).Text);

        tab.ApplyEdits([TextEdit.Insert(tab.Session.Buffer.Length, " again")]);
        Assert.True(tab.IsAnalysisDeferred);
        Assert.Null(tab.Analysis);
        Assert.Equal(-1, tab.AnalysisRevision);
        Assert.IsType<SaveSucceeded>(await tab.SaveAsync());
        Assert.Equal(edited + " again", await File.ReadAllTextAsync(path));

        tab.ApplyEdits([new TextEdit(0, tab.Session.Buffer.Length, "# Small\n")]);
        Assert.False(tab.IsAnalysisDeferred);
        await UntilAnalyzed(tab);
        Assert.Equal("Small", Assert.Single(tab.Analysis!.Headings).Text);
    }

    [Fact]
    public async Task Deferred_analysis_still_verifies_equal_length_reverts_and_cancels_superseded_full_analysis()
    {
        var text = "# Large\n" + new string('a', DocumentTab.AutomaticAnalysisCharacterLimit);
        var context = new HeldContext();
        var previous = SynchronizationContext.Current;
        DocumentTab tab;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            tab = new DocumentTab(new DocumentSession(null, text, TextFileFormat.NewFileDefault, null),
                new DocumentFileService(), MarkdownProfile.Extended);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }

        using (tab)
        {
            tab.ApplyEdits([new TextEdit(text.Length - 1, 1, "b")]);
            tab.ApplyEdits([new TextEdit(text.Length - 1, 1, "a")]);
            Assert.True(tab.IsDirty);
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (tab.IsDirty && DateTime.UtcNow < deadline)
            {
                context.Drain();
                await Task.Delay(10);
            }
            context.Drain();
            Assert.False(tab.IsDirty);
            Assert.True(tab.IsAnalysisDeferred);
            Assert.Null(tab.Analysis);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(WorkspaceAnalysisBudget.CapacityBytes, timeout.Token);
            tab.RequestFullAnalysis();
            context.Drain();
            tab.ApplyEdits([TextEdit.Insert(tab.Session.Buffer.Length, "changed")]);
            reservation.Dispose();
            for (var i = 0; i < 50; i++) { context.Drain(); await Task.Delay(10); }
            Assert.True(tab.IsAnalysisDeferred);
            Assert.Null(tab.Analysis);
            Assert.Equal(-1, tab.AnalysisRevision);
        }
    }

    [Fact]
    public async Task Canceled_initial_analysis_uses_the_initial_text_after_a_profile_change()
    {
        const string startingText = "---\ntitle: Some words\n---\n\n# Original\n";
        var context = new HeldContext();
        var previous = SynchronizationContext.Current;
        DocumentTab tab;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            tab = new DocumentTab(new DocumentSession(null, startingText, TextFileFormat.NewFileDefault, null),
                new DocumentFileService(), MarkdownProfile.Extended);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }

        using (tab)
        {
            tab.ApplyEdits([TextEdit.Insert(tab.Session.Buffer.Length, "added words")]);
            tab.SetProfile(MarkdownProfile.CommonMark);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (tab.AnalysisRevision != tab.Session.Revision && DateTime.UtcNow < deadline)
            {
                context.Drain();
                await Task.Delay(10);
            }
            context.Drain();
            Assert.Equal(tab.Session.Revision, tab.AnalysisRevision);
            var expected = MarkdownAnalyzer.Analyze(tab.CurrentText, MarkdownProfile.CommonMark).WordCount
                - MarkdownAnalyzer.Analyze(startingText, MarkdownProfile.CommonMark).WordCount;
            Assert.Equal(expected, tab.WordsWrittenThisSession);
        }
    }

    [Fact]
    public async Task Pathological_inputs_finish_bounded_and_cancel_promptly()
    {
        var inputs = new Dictionary<string, string>
        {
            ["single line"] = "word " + new string('x', 1_500_000) + " [a](b) `c",
            ["nested quotes"] = string.Concat(Enumerable.Repeat(">", 5000)) + " text\n" + string.Concat(Enumerable.Repeat("> ", 5000)) + "end\n",
            ["nested brackets"] = string.Concat(Enumerable.Repeat("[", 5000)) + "x" + string.Concat(Enumerable.Repeat("](", 5000)) + "\n"
                + string.Concat(Enumerable.Repeat("![", 5000)) + "\n",
        };
        foreach (var (name, text) in inputs)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // Markdig's depth guard rejects hostile nesting with ArgumentException, which every consumer already handles.
            var outcome = await Task.Run(() =>
            {
                try { return MarkdownAnalyzer.Analyze(text, MarkdownProfile.Extended); }
                catch (ArgumentException) { return null; }
            }).WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{name} took {clock.Elapsed}");
            if (outcome is not null) Assert.Equal(text.Length, outcome.CharacterCount);

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            clock.Restart();
            await Assert.ThrowsAnyAsync<Exception>(
                () => Task.Run(() => MarkdownAnalyzer.Analyze(text, MarkdownProfile.Extended, cts.Token)).WaitAsync(TimeSpan.FromSeconds(30)));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"{name} ignored cancellation for {clock.Elapsed}");
        }
    }

    [Fact]
    public async Task Many_tabs_never_exceed_the_worker_cap_and_a_closed_tab_never_publishes()
    {
        var text = "# Title\n\n" + string.Concat(Enumerable.Repeat("paragraph with [link](x.md) and `code`\n\n", 20_000));
        var tabs = Enumerable.Range(0, 16)
            .Select(_ => new DocumentTab(new DocumentSession(null, text, TextFileFormat.NewFileDefault, null),
                new DocumentFileService(), MarkdownProfile.Extended)).ToList();
        var doomed = new DocumentTab(new DocumentSession(null, text, TextFileFormat.NewFileDefault, null),
            new DocumentFileService(), MarkdownProfile.Extended);
        var published = 0;
        doomed.AnalysisChanged += (_, _) => Interlocked.Increment(ref published);
        doomed.Dispose();
        try
        {
            foreach (var tab in tabs) await UntilAnalyzed(tab, TimeSpan.FromSeconds(60));
            Assert.Equal(Math.Max(1, Environment.ProcessorCount - 1), WorkspaceAnalysisBudget.WorkerCapacity);
            Assert.InRange(WorkspaceAnalysisBudget.PeakWorkers, 1, WorkspaceAnalysisBudget.WorkerCapacity);
            Assert.InRange(WorkspaceAnalysisBudget.PeakReservedBytes, 1L, WorkspaceAnalysisBudget.CapacityBytes);
            // The budget is process-wide and other test classes run in parallel, so let their workers drain.
            var settle = DateTime.UtcNow.AddSeconds(30);
            while (WorkspaceAnalysisBudget.ActiveWorkers != 0 && DateTime.UtcNow < settle) await Task.Delay(20);
            Assert.Equal(0, WorkspaceAnalysisBudget.ActiveWorkers);
            Assert.Equal(0, Volatile.Read(ref published));
            Assert.Null(doomed.Analysis);
            Assert.Equal(-1, doomed.AnalysisRevision);
        }
        finally { foreach (var tab in tabs) tab.Dispose(); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (DocumentTab Tab, WeakReference<string> StartingText) CreateLargeTab()
    {
        var text = "# Start\n" + new string('x', 100_000);
        var reference = new WeakReference<string>(text);
        var session = new DocumentSession(null, text, TextFileFormat.NewFileDefault, null);
        return (new DocumentTab(session, new DocumentFileService(), MarkdownProfile.Extended), reference);
    }

    private static async Task UntilAnalyzed(DocumentTab tab, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow.Add(timeout ?? TimeSpan.FromSeconds(10));
        while (tab.AnalysisRevision != tab.Session.Revision && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.Equal(tab.Session.Revision, tab.AnalysisRevision);
    }

    private sealed class HeldContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _pending = new();
        public override void Post(SendOrPostCallback callback, object? state) => _pending.Enqueue((callback, state));
        public void Drain()
        {
            while (_pending.TryDequeue(out var item)) item.Callback(item.State);
        }
    }
}
