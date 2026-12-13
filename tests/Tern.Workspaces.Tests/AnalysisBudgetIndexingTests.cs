using Tern.Search;
using Tern.Workspaces;

namespace Tern.Workspaces.Tests;

[CollectionDefinition("Analysis budget indexing", DisableParallelization = true)]
public sealed class AnalysisBudgetIndexingDefinition;

[Collection("Analysis budget indexing")]
public sealed class AnalysisBudgetIndexingTests
{
    [Fact]
    public async Task Indexing_finishes_its_reserved_chunk_before_an_aged_full_capacity_request()
    {
        using var root = new TempDirectory();
        using var cache = new TempDirectory();
        for (var i = 0; i < 24; i++) root.Write($"note-{i:D2}.md", $"# Note {i}\n\nshared marker\n");
        using var index = SearchIndex.Open(cache.Combine("index.db"), root.Path);
        using var indexer = new WorkspaceIndexer(root.Path, index);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var resume = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        indexer.BeforeContentRead = _ =>
        {
            entered.TrySetResult();
            resume.Wait(timeout.Token);
        };

        var indexing = indexer.IndexWorkspaceAsync(cancellationToken: timeout.Token);
        Task<WorkspaceAnalysisBudget.AnalysisReservation>? large = null;
        Task<IDisposable>? delayed = null;
        var overtaking = new List<IDisposable>();
        try
        {
            await entered.Task.WaitAsync(timeout.Token);
            large = WorkspaceAnalysisBudget.AcquireAsync(WorkspaceAnalysisBudget.CapacityBytes, timeout.Token).AsTask();
            for (var i = 0; i < 4; i++)
            {
                var small = WorkspaceAnalysisBudget.AcquireBytesAsync(1024 * 1024, timeout.Token);
                overtaking.Add(await small);
                Assert.False(large.IsCompleted);
            }

            delayed = WorkspaceAnalysisBudget.AcquireBytesAsync(1024 * 1024, timeout.Token);
            Assert.False(delayed.IsCompleted);
            resume.Set();
            var summary = await indexing.WaitAsync(timeout.Token);
            Assert.Equal(24, summary.Indexed);
            Assert.Equal(24, index.DocumentCount);
            foreach (var lease in overtaking) lease.Dispose();
            using (await large.WaitAsync(timeout.Token))
                Assert.False(delayed.IsCompleted);
            using (await delayed.WaitAsync(timeout.Token)) { }
            Assert.Equal(24, indexer.CreateSearchService().Query("shared", new SearchOptions(30)).Hits.Count);
        }
        finally
        {
            resume.Set();
            timeout.Cancel();
            foreach (var lease in overtaking) lease.Dispose();
            if (!indexing.IsCompleted)
            {
                try { await indexing.WaitAsync(TimeSpan.FromSeconds(10)); }
                catch (OperationCanceledException) { }
            }
            if (large?.IsCompletedSuccessfully == true) (await large).Dispose();
            if (delayed?.IsCompletedSuccessfully == true) (await delayed).Dispose();
        }
    }
}
