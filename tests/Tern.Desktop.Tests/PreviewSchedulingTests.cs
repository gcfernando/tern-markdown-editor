using System.Collections.Concurrent;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Tern.App.Commands;
using Tern.Domain.Text;
using Tern.Rendering.Preview;

namespace Tern.Desktop.Tests;

public sealed class PreviewSchedulingTests
{
    [AvaloniaFact]
    public async Task Superseded_builds_cancel_and_only_the_latest_pending_revision_is_captured()
    {
        using var fixture = new DesktopFixture();
        var tab = fixture.Shell.NewDocument("# Initial\n");
        await fixture.Window.RunCommandAsync(CommandIds.ViewSplit);
        await fixture.Window.RebuildPreviewAsync();

        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sources = new ConcurrentQueue<string>();
        var snapshots = 0;
        var active = 0;
        var peak = 0;
        fixture.Window.PreviewSnapshotCaptured = () => snapshots++;
        fixture.Window.PreviewBuildOverride = (text, options, token) =>
        {
            var concurrent = Interlocked.Increment(ref active);
            InterlockedExtensions.UpdateMaximum(ref peak, concurrent);
            try
            {
                sources.Enqueue(text);
                if (sources.Count == 1)
                {
                    using var registration = token.Register(() => canceled.TrySetResult());
                    started.TrySetResult();
                    if (!release.Wait(TimeSpan.FromSeconds(15), cancellationToken: TestContext.Current.CancellationToken)) throw new TimeoutException("The test did not release the preview build.");
                    token.ThrowIfCancellationRequested();
                }
                return PreviewBuilder.Build(text, options, null, token);
            }
            finally { Interlocked.Decrement(ref active); }
        };
        try
        {
            var pending = fixture.Window.RebuildPreviewAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            for (var i = 0; i < 100; i++)
            {
                tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, "x")]);
                Assert.Same(pending, fixture.Window.RebuildPreviewAsync());
            }
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, snapshots);
            Assert.Single(sources);

            var finalText = tab.CurrentText;
            release.Set();
            await pending.WaitAsync(TimeSpan.FromSeconds(15));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, peak);
            Assert.InRange(snapshots, 2, 3);
            Assert.All(sources.Skip(1), source => Assert.Equal(finalText, source));
            Assert.Equal(finalText.Length, fixture.Window.PreviewControl.Document!.SourceLength);
            Assert.Equal("Initial", Assert.Single(fixture.Window.PreviewControl.Document.Outline).Text);
            Assert.False(fixture.Window.PreviewProblem.IsVisible);
        }
        finally
        {
            release.Set();
            fixture.Window.PreviewBuildOverride = null;
            fixture.Window.PreviewSnapshotCaptured = null;
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Source_mode_and_close_cancel_active_work_without_starting_hidden_builds(bool close)
    {
        using var fixture = new DesktopFixture();
        var tab = fixture.Shell.NewDocument("# Keep\n");
        await fixture.Window.RunCommandAsync(CommandIds.ViewSplit);
        await fixture.Window.RebuildPreviewAsync();

        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var builds = 0;
        fixture.Window.PreviewBuildOverride = (text, options, token) =>
        {
            if (Interlocked.Increment(ref builds) == 1)
            {
                using var registration = token.Register(() => canceled.TrySetResult());
                started.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(15), cancellationToken: TestContext.Current.CancellationToken)) throw new TimeoutException("The test did not release the preview build.");
                token.ThrowIfCancellationRequested();
            }
            return PreviewBuilder.Build(text, options, null, token);
        };
        try
        {
            var pending = fixture.Window.RebuildPreviewAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (close) fixture.Window.Dispose();
            else await fixture.Window.RunCommandAsync(CommandIds.ViewSource);
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(10));
            release.Set();
            await pending.WaitAsync(TimeSpan.FromSeconds(15));

            if (!close)
            {
                tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, "New text")]);
                await Task.Delay(250);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, builds);
                await fixture.Window.RunCommandAsync(CommandIds.ViewReading);
                await fixture.Window.RebuildPreviewAsync();
                Assert.Equal(tab.CurrentText.Length, fixture.Window.PreviewControl.Document!.SourceLength);
                Assert.True(builds >= 2);
            }
            else
            {
                Assert.Equal(1, builds);
                Assert.Null(fixture.Window.PreviewControl.Document);
            }
        }
        finally
        {
            release.Set();
            fixture.Window.PreviewBuildOverride = null;
        }
    }

    private static class InterlockedExtensions
    {
        public static void UpdateMaximum(ref int location, int value)
        {
            int current;
            while ((current = Volatile.Read(ref location)) < value
                && Interlocked.CompareExchange(ref location, value, current) != current) { }
        }
    }
}
