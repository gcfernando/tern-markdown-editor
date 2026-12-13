using Tern.Workspaces;

namespace Tern.Workspaces.Tests;

public sealed class AnalysisBudgetFairnessTests
{
    [Fact]
    public async Task Continuous_small_requests_cannot_starve_a_full_capacity_request()
    {
        var gate = new WorkspaceAnalysisBudget.WeightedGate(8);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var held = await gate.AcquireAsync(1, timeout.Token);
        var large = gate.AcquireAsync(8, timeout.Token);
        var overtaking = new List<IDisposable>();
        Task<IDisposable>? delayed = null;
        Task<IDisposable>? next = null;
        Task<IDisposable>? behind = null;
        try
        {
            for (var i = 0; i < 4; i++)
            {
                overtaking.Add(await gate.AcquireAsync(1, timeout.Token));
                Assert.False(large.IsCompleted);
            }
            delayed = gate.AcquireAsync(1, timeout.Token);
            Assert.False(delayed.IsCompleted);
            foreach (var lease in overtaking) lease.Dispose();
            using var admitted = await delayed.WaitAsync(timeout.Token);
            next = gate.AcquireAsync(1, timeout.Token);
            Assert.False(next.IsCompleted);
            admitted.Dispose();
            using var following = await next.WaitAsync(timeout.Token);
            held.Dispose();
            Assert.False(large.IsCompleted);
            following.Dispose();
            using (await large.WaitAsync(timeout.Token))
            {
                behind = gate.AcquireAsync(1, timeout.Token);
                Assert.False(behind.IsCompleted);
            }
            using (await behind.WaitAsync(timeout.Token)) { }
        }
        finally
        {
            timeout.Cancel();
            foreach (var lease in overtaking) lease.Dispose();
            if (large.IsCompletedSuccessfully) (await large).Dispose();
            if (delayed?.IsCompletedSuccessfully == true) (await delayed).Dispose();
            if (next?.IsCompletedSuccessfully == true) (await next).Dispose();
            if (behind?.IsCompletedSuccessfully == true) (await behind).Dispose();
        }
    }

    [Fact]
    public async Task Oversized_estimates_reserve_the_full_budget_without_overflow()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(long.MaxValue, timeout.Token);
        Assert.Equal(WorkspaceAnalysisBudget.CapacityBytes, WorkspaceAnalysisBudget.ReservedBytes);
    }

    [Fact]
    public async Task Canceling_an_aged_request_unblocks_smaller_waiters()
    {
        var gate = new WorkspaceAnalysisBudget.WeightedGate(8);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        using var held = await gate.AcquireAsync(1, timeout.Token);
        var large = gate.AcquireAsync(8, cancellation.Token);
        var overtaking = new List<IDisposable>();
        Task<IDisposable>? delayed = null;
        try
        {
            for (var i = 0; i < 4; i++) overtaking.Add(await gate.AcquireAsync(1, timeout.Token));
            delayed = gate.AcquireAsync(1, timeout.Token);
            Assert.False(delayed.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => large);
            using (await delayed.WaitAsync(timeout.Token)) { }
        }
        finally
        {
            cancellation.Cancel();
            timeout.Cancel();
            foreach (var lease in overtaking) lease.Dispose();
            if (large.IsCompletedSuccessfully) (await large).Dispose();
            if (delayed?.IsCompletedSuccessfully == true) (await delayed).Dispose();
        }
    }
}
