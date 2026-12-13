using Tern.App.Shell;
using Tern.Domain.Documents;
using Tern.Domain.Text;
using Tern.Recovery;
using Tern.Rendering.Resources;
using Tern.Workspaces;

namespace Tern.App.Tests;

public sealed class LinkedImageProbeTests
{
    [Fact]
    public async Task Workspace_link_health_uses_captured_grants_and_revocation_is_persisted()
    {
        using var f = new ShellFixture();
        const string text = "![chosen](../image.png)\n[missing](missing.md)\n";
        var note = await f.WriteAsync("note.md", text);
        var image = f.Root.File("image.png");
        await File.WriteAllBytesAsync(image, [1, 2, 3]);
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var workspace = f.Shell.Workspace!;
        await workspace.NotifySavedAsync(note, text);
        var tab = (await f.Shell.OpenFileAsync(note))!;
        tab.LinkedImageFiles = [image];
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Shell.BeforeLinkHealthProbe = async _ => { started.TrySetResult(); await release.Task; };
        var work = f.Shell.GetWorkspaceLinkHealthAsync(workspace);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            tab.LinkedImageFiles = [];
        }
        finally { release.TrySetResult(); }
        var previous = await work.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.DoesNotContain(previous.BrokenLinks, link => link.Link.Destination.Contains("image.png", StringComparison.Ordinal));
        Assert.Contains(previous.BrokenLinks, link => link.Link.Destination == "missing.md");
        var current = await f.Shell.GetWorkspaceLinkHealthAsync(workspace).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(current.BrokenLinks, link => link.Link.Destination.Contains("image.png", StringComparison.Ordinal));
        Assert.Empty(new LinkedImageStore(f.Shell.Paths.StateDirectory).Get(note));
    }

    [Fact]
    public async Task Workspace_link_health_limits_workers_and_cancels_waiting_requests()
    {
        using var f = new ShellFixture();
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var workspace = f.Shell.Workspace!;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0;
        f.Shell.BeforeLinkHealthProbe = async _ =>
        {
            if (Interlocked.Increment(ref active) == 2) started.TrySetResult();
            await release.Task;
        };
        var first = f.Shell.GetWorkspaceLinkHealthAsync(workspace);
        var second = f.Shell.GetWorkspaceLinkHealthAsync(workspace);
        using var cancellation = new CancellationTokenSource();
        var waiting = f.Shell.GetWorkspaceLinkHealthAsync(workspace, cancellation.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2, Volatile.Read(ref active));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }
        finally { release.TrySetResult(); }
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Opening_a_duplicate_rechecks_permissions_revoked_while_identity_lookup_is_stalled()
    {
        using var f = new ShellFixture();
        var note = await f.WriteAsync("note.md", "original");
        var image = f.Root.File("image.png");
        await File.WriteAllBytesAsync(image, [1]);
        var original = (await f.Shell.OpenFileAsync(note))!;
        original.LinkedImageFiles = [image];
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
            Assert.False(opening.IsCompleted);
            original.ApplyEdits([TextEdit.Insert(0, "typed ")]);
            original.LinkedImageFiles = [];
        }
        finally { release.TrySetResult(); }
        var duplicate = await opening.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(duplicate);
        Assert.Empty(duplicate.LinkedImageFiles);
        Assert.Equal("typed original", original.CurrentText);
        Assert.Same(original, f.Shell.ActiveTab);
    }

    [Fact]
    public async Task Same_tab_navigation_keeps_new_edits_if_image_identity_lookup_is_stalled()
    {
        using var f = new ShellFixture();
        var destination = await f.WriteAsync("destination.md", "destination");
        var image = f.Root.File("image.png");
        await File.WriteAllBytesAsync(image, [1]);
        var target = (await f.Shell.OpenFileAsync(destination))!;
        target.LinkedImageFiles = [image];
        Assert.True(await f.Shell.CloseTabAsync(target));
        var source = (await f.Shell.OpenFileAsync(await f.WriteAsync("source.md", "source")))!;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Shell.BeforeLinkedImageLookup = async token =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(token);
        };
        var navigating = f.Shell.ActivateLinkAsync(new LocalFile(destination, null, false, true), openInNewTab: false);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            source.ApplyEdits([TextEdit.Insert(0, "typed ")]);
        }
        finally { release.TrySetResult(); }
        var result = await navigating.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(LinkOutcome.Blocked, result.Outcome);
        Assert.Same(source, Assert.Single(f.Shell.Tabs));
        Assert.Equal("typed source", source.CurrentText);
    }

    [Fact]
    public async Task Recovery_rechecks_a_revoked_image_grant_before_opening_the_unsaved_copy()
    {
        using var f = new ShellFixture();
        var note = await f.WriteAsync("note.md", "disk");
        var image = f.Root.File("image.png");
        await File.WriteAllBytesAsync(image, [1]);
        var original = (await f.Shell.OpenFileAsync(note))!;
        original.LinkedImageFiles = [image];
        var record = new RecoveryRecord(Guid.NewGuid(), note, "note.md", 1, DateTime.UtcNow, null,
            LineEndingAnalyzer.Describe(TextEncodingKind.Utf8, false, "recovered"), "recovered");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Shell.BeforeLinkedImageLookup = async token =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(token);
        };
        var restoring = f.Shell.RestoreRecoveryAsync(record);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            original.LinkedImageFiles = [];
        }
        finally { release.TrySetResult(); }
        var recovered = await restoring.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(recovered.LinkedImageFiles);
        Assert.True(recovered.IsRecovered);
        Assert.True(recovered.IsDirty);
        Assert.Equal("recovered", recovered.CurrentText);
        Assert.Equal("disk", await File.ReadAllTextAsync(note));
    }

    [Fact]
    public async Task Disposing_the_shell_cancels_a_pending_open_image_lookup()
    {
        using var f = new ShellFixture();
        var note = await f.WriteAsync("note.md", "note");
        var image = f.Root.File("image.png");
        await File.WriteAllBytesAsync(image, [1]);
        var original = (await f.Shell.OpenFileAsync(note))!;
        original.LinkedImageFiles = [image];
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Shell.BeforeLinkedImageLookup = async token =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        };
        var opening = f.Shell.OpenFileAsync(note, duplicateBehavior: DuplicateOpenBehavior.NewTab);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        f.Shell.Dispose();
        Assert.Null(await opening.WaitAsync(TimeSpan.FromSeconds(5)));
    }
}
