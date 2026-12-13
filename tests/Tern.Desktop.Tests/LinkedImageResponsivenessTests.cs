using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Tern.App.Commands;
using Tern.App.Shell;
using Tern.Desktop.ViewModels;
using Tern.Markdown;

namespace Tern.Desktop.Tests;

public sealed class LinkedImageResponsivenessTests
{
    [AvaloniaFact]
    public async Task Slow_image_check_keeps_typing_responsive_and_never_publishes_revoked_permissions()
    {
        using var f = new DesktopFixture();
        const string text = "![chosen](../image.png)\n";
        var note = await f.WriteAsync("note.md", text);
        var image = await f.WriteAsync(@"..\image.png", "synthetic image");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var workspace = f.Shell.Workspace!;
        await workspace.NotifySavedAsync(note, text);
        var tab = (await f.Shell.OpenFileAsync(note))!;
        await f.Window.RunCommandAsync(CommandIds.ViewSource);
        await WaitUntil(() => tab.AnalysisRevision == tab.Session.Revision
            && workspace.Graph.GetBrokenLinks().Any(link => link.Link.Kind == LinkKind.Image));
        await SettleHealth(f.Window, workspace);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        f.Shell.BeforeLinkHealthProbe = async _ =>
        {
            if (Interlocked.Increment(ref calls) != 1) return;
            started.TrySetResult();
            await release.Task;
        };
        try
        {
            tab.LinkedImageFiles = [image];
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Pump(f.Window);
            var links = f.Window.FindControl<ListBox>("LinkList")!;
            Assert.True(Assert.Single(links.Items.OfType<LinkRowView>(), row => row.Source?.Kind == LinkKind.Image).IsChecking);
            f.Window.EditorControl.CaretOffset = f.Window.EditorControl.Document.TextLength;
            Assert.True(f.Window.EditorControl.TextArea.Focus());
            f.Window.KeyTextInput("typed");
            Pump(f.Window);
            Assert.EndsWith("typed", tab.CurrentText);
            tab.LinkedImageFiles = [];
        }
        finally { release.TrySetResult(); }
        await workspace.GraphIdle.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitUntil(() => tab.AnalysisRevision == tab.Session.Revision);
        await SettleHealth(f.Window, workspace);
        var current = Assert.Single(f.Window.FindControl<ListBox>("LinkList")!.Items.OfType<LinkRowView>(),
            row => row.Source?.Kind == LinkKind.Image);
        Assert.True(current.IsBroken);
        Assert.False(current.IsChecking);
        await f.Window.ShowNavAsync("Broken");
        Assert.Contains(f.Window.FindControl<ListBox>("SideList")!.Items.OfType<SideRow>(),
            row => row.Path == note && row.Title.Contains("image.png", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Slow_open_image_identity_check_keeps_the_editor_responsive_and_rechecks_revocation()
    {
        using var f = new DesktopFixture();
        var note = await f.WriteAsync("note.md", "original");
        var image = await f.WriteAsync(@"..\image.png", "synthetic image");
        var tab = (await f.Shell.OpenFileAsync(note))!;
        tab.LinkedImageFiles = [image];
        await f.Window.RunCommandAsync(CommandIds.ViewSource);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Shell.BeforeLinkedImageLookup = async token =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(token);
        };
        var opening = f.Shell.OpenFileAsync(note, activate: false, duplicateBehavior: DuplicateOpenBehavior.NewTab);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Pump(f.Window);
            f.Window.EditorControl.CaretOffset = f.Window.EditorControl.Document.TextLength;
            Assert.True(f.Window.EditorControl.TextArea.Focus());
            f.Window.KeyTextInput(" typed");
            Pump(f.Window);
            Assert.Equal("original typed", tab.CurrentText);
            tab.LinkedImageFiles = [];
        }
        finally { release.TrySetResult(); }
        var duplicate = await opening.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(duplicate);
        Assert.Empty(duplicate.LinkedImageFiles);
        Assert.Same(tab, f.Shell.ActiveTab);
    }

    private static async Task SettleHealth(Tern.Desktop.Views.MainWindow window, WorkspaceSession workspace)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            var work = window.LinkHealthWork(workspace);
            await work.WaitAsync(TimeSpan.FromSeconds(5));
            Pump(window);
            if (ReferenceEquals(work, window.LinkHealthWork(workspace))) return;
        }
        throw new TimeoutException("Workspace link health did not settle.");
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 500 && !condition(); attempt++)
        { await Task.Delay(10); Dispatcher.UIThread.RunJobs(); }
        Assert.True(condition(), "The expected document or graph state did not settle.");
    }

    private static void Pump(Window window) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
}
