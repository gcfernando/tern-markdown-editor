using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Shell;

namespace Tern.Desktop.Tests;

public sealed class FolderOperationResponsivenessTests
{
    [AvaloniaTheory]
    [InlineData("rename")]
    [InlineData("move")]
    [InlineData("duplicate")]
    [InlineData("recycle")]
    public async Task Delayed_folder_preparation_keeps_the_ui_responsive_and_can_be_canceled(string operation)
    {
        using var fixture = new DesktopFixture();
        var folder = Path.Combine(fixture.Docs, "Old");
        var destination = Path.Combine(fixture.Docs, "destination");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(destination);
        for (var index = 0; index < 128; index++)
            await File.WriteAllTextAsync(Path.Combine(folder, $"item-{index:D3}.bin"), "synthetic");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var draft = fixture.Shell.NewDocument("draft");
        await fixture.Window.RunCommandAsync(CommandIds.ViewSource);
        fixture.Window.UpdateLayout();

        var ownerThread = Environment.CurrentManagedThreadId;
        var workerThread = ownerThread;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = 0;
        fixture.Shell.BeforeFileTreePlanEntry = async (_, token) =>
        {
            if (Interlocked.Increment(ref seen) != 40) return;
            workerThread = Environment.CurrentManagedThreadId;
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
        };
        var recycle = new ForbiddenRecycle();
        var pending = operation switch
        {
            "rename" => fixture.Shell.RenameFolderAsync(folder, "New"),
            "move" => fixture.Shell.MovePathAsync(folder, destination),
            "duplicate" => fixture.Shell.DuplicatePathAsync(folder),
            _ => fixture.Shell.DeleteFolderAsync(folder, recycle),
        };
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            Assert.NotEqual(ownerThread, workerThread);
            Assert.False(pending.IsCompleted);
            var activity = Assert.Single(fixture.Shell.Activities.Items, item => item.Identity == folder && item.IsActive);
            Assert.True(activity.CanCancel);
            Assert.True(activity.Completed >= 32);

            var heartbeat = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.UIThread.Post(() => heartbeat.TrySetResult(), DispatcherPriority.Background);
            await heartbeat.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(fixture.Window.EditorControl.TextArea.Focus());
            fixture.Window.EditorControl.CaretOffset = draft.CurrentText.Length;
            fixture.Window.KeyTextInput(" edited");
            Assert.Equal("draft edited", draft.CurrentText);

            fixture.Window.ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            fixture.Window.UpdateLayout();
            var cancel = Assert.Single(fixture.Window.GetVisualDescendants().OfType<Button>(),
                button => Equals(button.Content, "Cancel"));
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(await pending.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Equal(ActivityState.Canceled,
                Assert.Single(fixture.Shell.Activities.Items, item => item.Id == activity.Id).State);
            Assert.Equal(0, recycle.Calls);
            Assert.Equal(128, Directory.EnumerateFiles(folder).Count());
            Assert.False(Directory.Exists(Path.Combine(fixture.Docs, "New")));
            Assert.False(Directory.Exists(Path.Combine(destination, "Old")));
            Assert.False(Directory.Exists(Path.Combine(fixture.Docs, "Old copy")));
        }
        finally
        {
            release.TrySetResult();
            await pending.WaitAsync(TimeSpan.FromSeconds(20));
            fixture.Shell.BeforeFileTreePlanEntry = null;
            fixture.Window.HideOverlay();
        }
    }

    private sealed class ForbiddenRecycle : ILocalFileDeletion
    {
        public int Calls { get; private set; }
        public Task MoveToRecycleBinAsync(string path)
        {
            Calls++;
            throw new InvalidOperationException("Recycling must not begin after preparation was canceled.");
        }
    }
}
