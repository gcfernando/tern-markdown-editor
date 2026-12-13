using Tern.App.Knowledge;
using Tern.App.Shell;
using Tern.Workspaces;

namespace Tern.App.Tests;

public sealed class KnowledgeSourceStateTests
{
    [Fact]
    public void Earlier_source_state_without_a_policy_revision_is_readable_but_not_current()
    {
        var session = Guid.NewGuid();
        var previous = System.Text.Json.JsonSerializer.Deserialize<KnowledgeSourceState>(
            $$"""{"PhysicalPath":"C:\\notes\\launch.md","Disk":null,"OverlayRevision":0,"SessionId":"{{session}}"}""");
        Assert.NotNull(previous);
        Assert.Null(previous.PolicyRevision);
        Assert.NotEqual(previous, previous with { PolicyRevision = "new-policy" });
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("disk")]
    [InlineData("exclude")]
    [InlineData("unreadable")]
    public async Task Source_read_rechecks_changes_and_exclusion_rules_before_returning_text(string change)
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Launch\nReviewed launch details.");
        var ignore = await f.WriteAsync(WorkspaceScanOptions.IgnoreFileName, "# Rules\n");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        FileStream? held = null;
        workspace.KnowledgeReadCompletedHook = async (_, token) =>
        {
            switch (change)
            {
                case "edit":
                    workspace.SetUnsavedText(path, "# Launch\nUnreviewed changes.");
                    break;
                case "disk":
                    await File.WriteAllTextAsync(path, "# Launch\nUnreviewed external changes.", token);
                    break;
                case "exclude":
                    await File.WriteAllTextAsync(ignore, "note.md\n", token);
                    break;
                case "unreadable":
                    held = new FileStream(ignore, FileMode.Open, FileAccess.Read, FileShare.None);
                    break;
            }
        };
        try
        {
            if (change == "unreadable")
                await Assert.ThrowsAnyAsync<IOException>(() => workspace.ReadKnowledgeTextAsync(path, 2000, CancellationToken.None));
            else
                await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.ReadKnowledgeTextAsync(path, 2000, CancellationToken.None));
        }
        finally { held?.Dispose(); }
    }

    [Fact]
    public async Task Report_uses_the_same_source_text_that_was_checked_against_the_reviewed_digest()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("note.md", "# Launch\nReviewed launch details.");
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        var retrieval = new KnowledgeRetrieval();
        var source = await retrieval.ReadChosenNoteAsync(workspace, path, "Launch", 1, new());
        var reads = 0;
        workspace.KnowledgeReadCompletedHook = (_, _) =>
        {
            Interlocked.Increment(ref reads);
            return Task.CompletedTask;
        };

        var notes = await retrieval.ReadForReportAsync(workspace, [source], new());

        Assert.Equal("# Launch\nReviewed launch details.", Assert.Single(notes).Text);
        Assert.Equal(1, reads);
        workspace.KnowledgeReadCompletedHook = null;
        workspace.SetUnsavedText(path, "# Launch\nUnreviewed changes.");
        await Assert.ThrowsAsync<InvalidOperationException>(() => retrieval.ReadForReportAsync(workspace, [source], new()));
    }

    [Fact]
    public async Task Equivalent_path_separators_share_one_overlay_revision_and_source_validation()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = new ShellFixture();
        var written = await f.WriteAsync("notes/launch.md", "# Launch\nLaunch is on 14 April.");
        var canonical = WorkspacePaths.Normalize(written);
        var alternative = canonical.Replace('\\', '/');
        using var workspace = await WorkspaceSession.OpenAsync(f.Docs, f.Root.File("index"));
        var retrieval = new KnowledgeRetrieval();
        var source = Assert.Single((await retrieval.SearchAsync(workspace, "Launch", new())).Sources);
        var before = workspace.CaptureKnowledgeState(canonical);
        workspace.SetUnsavedText(alternative, "# Launch\nLaunch is on 15 April.");
        var after = workspace.CaptureKnowledgeState(canonical);
        Assert.True(after.OverlayRevision > before.OverlayRevision);
        Assert.Equal(after, workspace.CaptureKnowledgeState(alternative));
        Assert.Equal(before.Disk, after.Disk);
        await Assert.ThrowsAnyAsync<Exception>(() => retrieval.ValidateAsync(workspace, [source], new()));
        workspace.ClearUnsavedText(alternative);
        await retrieval.ValidateAsync(workspace, [source], new());
        Assert.Equal("# Launch\nLaunch is on 14 April.", await File.ReadAllTextAsync(canonical));
    }
}
