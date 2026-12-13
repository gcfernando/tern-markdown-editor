using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;

namespace Tern.Workspaces.Tests;

[CollectionDefinition("Git environment isolation", DisableParallelization = true)]
public sealed class GitEnvironmentIsolationDefinition;

[Collection("Git environment isolation")]
public sealed class GitAwarenessTests
{
    [Fact]
    public async Task Status_distinguishes_staged_and_untracked_additions_modifications_and_deletions_without_writing_git()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        await Git(root.Path, "init", "--quiet");
        var modified = root.Write("modified.md", "original");
        var deleted = root.Write("deleted.md", "original");
        var stagedDelete = root.Write("staged-delete.md", "original");
        await Git(root.Path, "add", "--all");
        await Git(root.Path, "-c", "user.name=Tern fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgSign=false", "-c", "core.hooksPath=" + root.Combine("no-hooks"), "commit", "--quiet", "-m", "Synthetic baseline");
        root.Write("modified.md", "changed");
        File.Delete(deleted);
        await Git(root.Path, "rm", "--quiet", "--", "staged-delete.md");
        var stagedAdd = root.Write("staged-add.md", "added");
        await Git(root.Path, "add", "--", "staged-add.md");
        root.Write("staged-add.md", "added and then edited");
        var untracked = root.Write("untracked.md", "new");
        var index = await File.ReadAllBytesAsync(root.Combine(".git/index"));

        var status = await GitAwareness.ReadAsync(root.Path);
        Assert.Equal(GitFileState.Modified, status.Files[modified]);
        Assert.Equal(GitFileState.Deleted, status.Files[deleted]);
        Assert.Equal(GitFileState.Deleted, status.Files[stagedDelete]);
        Assert.Equal(GitFileState.Added, status.Files[stagedAdd]);
        Assert.Equal(GitFileState.Untracked, status.Files[untracked]);
        Assert.Equal(index, await File.ReadAllBytesAsync(root.Combine(".git/index")));
        Assert.Equal("changed", root.Read("modified.md"));
    }

    [Fact]
    public async Task Status_and_committed_comparison_handle_unicode_renames_untracked_and_literal_paths_without_changing_the_index()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        await Git(root.Path, "init", "--quiet");
        root.Write("nested/note [1].md", "# Original\n");
        root.Write("rename.md", "rename this");
        await Git(root.Path, "add", "--all");
        await Git(root.Path, "-c", "user.name=Tern fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgSign=false", "-c", "core.hooksPath=" + root.Combine("no-hooks"), "commit", "--quiet", "-m", "Synthetic baseline");
        root.Write("nested/note [1].md", "# Changed\n");
        var untracked = root.Write("nested/new \u00e9 note.md", "new");
        await Git(root.Path, "mv", "rename.md", "renamed.md");
        var index = await File.ReadAllBytesAsync(root.Combine(".git/index"));
        var status = await GitAwareness.ReadAsync(root.Combine("nested"));
        Assert.Equal(GitFileState.Modified, status.Files[root.Combine("nested/note [1].md")]);
        Assert.Equal(GitFileState.Untracked, status.Files[untracked]);
        Assert.Equal("# Original\n", await GitAwareness.ReadHeadTextAsync(root.Combine("nested/note [1].md")));
        Assert.Equal("", await GitAwareness.ReadHeadTextAsync(untracked));
        Assert.Equal(index, await File.ReadAllBytesAsync(root.Combine(".git/index")));
        var full = await GitAwareness.ReadAsync(root.Path);
        Assert.Equal(GitFileState.Modified, full.Files[root.Combine("renamed.md")]);
        Assert.Equal("# Changed\n", root.Read("nested/note [1].md"));
    }

    [Fact]
    public async Task Nonrepository_and_unborn_repository_are_explicit_and_never_require_a_commit()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        Assert.Null((await GitAwareness.ReadAsync(root.Path)).RepositoryRoot);
        var path = root.Write("new.md", "new note");
        await Assert.ThrowsAsync<IOException>(() => GitAwareness.ReadHeadTextAsync(path));
        await Git(root.Path, "init", "--quiet");
        Assert.Equal(GitFileState.Untracked, (await GitAwareness.ReadAsync(root.Path)).Files[path]);
        Assert.Equal("", await GitAwareness.ReadHeadTextAsync(path));
    }

    [Fact]
    public async Task Committed_comparison_does_not_run_a_worktree_status_query()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        await Git(root.Path, "init", "--quiet");
        var path = root.Write("note.md", "# Committed\n");
        await Git(root.Path, "add", "note.md");
        await Git(root.Path, "-c", "user.name=Tern fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgSign=false", "-c", "core.hooksPath=" + root.Combine("no-hooks"), "commit", "--quiet", "-m", "Synthetic baseline");
        root.Write("note.md", "# Changed\n");

        var operations = new List<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == "Tern.Workspaces.Git" && instrument.Name == "tern.git.process")
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, count, tags, _) =>
        {
            foreach (var tag in tags)
                if (tag.Key == "operation" && tag.Value is string operation)
                    for (var index = 0; index < count; index++) operations.Add(operation);
        });
        listener.Start();

        Assert.Equal("# Committed\n", await GitAwareness.ReadHeadTextAsync(path));
        Assert.Equal(2, operations.Count(operation => operation == "rev-parse"));
        Assert.Equal(1, operations.Count(operation => operation == "ls-tree"));
        Assert.Equal(1, operations.Count(operation => operation == "cat-file"));
        Assert.DoesNotContain("status", operations);
        await GitAwareness.ReadAsync(root.Path);
        Assert.Single(operations, operation => operation == "status");
    }

    [Fact]
    public async Task Paged_history_follows_renames_and_reads_the_selected_revision_without_mutating_the_worktree()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        await Git(root.Path, "init", "--quiet");
        var oldPath = root.Write("nested/old [1].md", "# First\n");
        await Commit(root.Path, "First version");
        root.Write("nested/old [1].md", "# Second\n");
        await Commit(root.Path, "Second version");
        await Git(root.Path, "mv", "nested/old [1].md", "nested/new \u00e9 [1].md");
        await Commit(root.Path, "Rename note");
        var path = root.Write("nested/new \u00e9 [1].md", "# Latest\n");
        await Commit(root.Path, "Latest version");
        root.Write("nested/new \u00e9 [1].md", "# Unsaved on disk\n");
        var index = await File.ReadAllBytesAsync(root.Combine(".git/index"));
        await Git(root.Path, "config", "diff.external", "tern-nonexistent-external-diff");

        var first = await GitAwareness.ReadHistoryPageAsync(path, null, 2, CancellationToken.None);
        Assert.Equal(["Latest version", "Rename note"], first.Entries.Select(entry => entry.Subject));
        Assert.Equal("Renamed", first.Entries[1].Change);
        Assert.NotNull(first.Next);
        Assert.Equal("nested/old [1].md", first.Next.PreviousPath);
        Assert.Equal("# Latest\n", await GitAwareness.ReadRevisionTextAsync(first.RepositoryRoot, first.Entries[0]));
        Assert.Equal("# Second\n", await GitAwareness.ReadRevisionTextAsync(first.RepositoryRoot, first.Entries[1]));

        var second = await GitAwareness.ReadHistoryPageAsync(path, first.Next, 2, CancellationToken.None);
        Assert.Equal(["Second version", "First version"], second.Entries.Select(entry => entry.Subject));
        Assert.Null(second.Next);
        Assert.All(second.Entries, entry => Assert.Equal("nested/old [1].md", entry.PathAtCommit));
        Assert.Equal("# Second\n", await GitAwareness.ReadRevisionTextAsync(second.RepositoryRoot, second.Entries[0]));
        Assert.Equal("# First\n", await GitAwareness.ReadRevisionTextAsync(second.RepositoryRoot, second.Entries[1]));
        Assert.Equal("# Unsaved on disk\n", root.Read("nested/new \u00e9 [1].md"));
        Assert.Equal(index, await File.ReadAllBytesAsync(root.Combine(".git/index")));
        Assert.True(File.Exists(oldPath) == false);
    }

    [Fact]
    public async Task History_pages_preserve_the_path_across_multiple_renames()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        await Git(root.Path, "init", "--quiet");
        root.Write("first.md", "Original\n");
        await Commit(root.Path, "Original");
        await Git(root.Path, "mv", "first.md", "second.md");
        await Commit(root.Path, "First rename");
        root.Write("second.md", "Revised\n");
        await Commit(root.Path, "Revised");
        await Git(root.Path, "mv", "second.md", "third.md");
        await Commit(root.Path, "Second rename");
        var path = root.Write("third.md", "Current\n");
        await Commit(root.Path, "Current");
        var index = await File.ReadAllBytesAsync(root.Combine(".git/index"));

        var entries = new List<GitHistoryEntry>();
        GitHistoryCursor? cursor = null;
        do
        {
            var page = await GitAwareness.ReadHistoryPageAsync(path, cursor, 1, CancellationToken.None);
            entries.AddRange(page.Entries);
            cursor = page.Next;
        } while (cursor is not null);

        Assert.Equal(["Current", "Second rename", "Revised", "First rename", "Original"],
            entries.Select(entry => entry.Subject));
        Assert.Equal(["third.md", "third.md", "second.md", "second.md", "first.md"],
            entries.Select(entry => entry.PathAtCommit));
        Assert.Equal(["Current\n", "Revised\n", "Revised\n", "Original\n", "Original\n"],
            await Task.WhenAll(entries.Select(entry => GitAwareness.ReadRevisionTextAsync(root.Path, entry))));
        Assert.Equal(index, await File.ReadAllBytesAsync(root.Combine(".git/index")));
        Assert.Equal("Current\n", root.Read("third.md"));
    }

    [Fact]
    public async Task Revision_comparisons_decode_bom_text_and_refuse_binary_or_invalid_text()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        await Git(root.Path, "init", "--quiet");
        var path = root.Combine("note.md");
        await File.WriteAllBytesAsync(path, Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("Unicode \u00e9\r\n")).ToArray());
        await Commit(root.Path, "UTF-16 note");
        Assert.Equal("Unicode \u00e9\r\n", await GitAwareness.ReadHeadTextAsync(path));

        await File.WriteAllBytesAsync(path, [0x61, 0x00, 0xff]);
        await Commit(root.Path, "Binary note");
        var history = await GitAwareness.ReadHistoryAsync(path);
        Assert.Equal(2, history.Entries.Count);
        await Assert.ThrowsAsync<IOException>(() => GitAwareness.ReadHeadTextAsync(path));
        await Assert.ThrowsAsync<IOException>(() => GitAwareness.ReadRevisionTextAsync(history.RepositoryRoot, history.Entries[0]));
        Assert.Equal("Unicode \u00e9\r\n", await GitAwareness.ReadRevisionTextAsync(history.RepositoryRoot, history.Entries[1]));
    }

    [Fact]
    public async Task History_reports_empty_unborn_and_untracked_files_and_rejects_invalid_continuations()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        var path = root.Write("new.md", "new");
        await Assert.ThrowsAsync<IOException>(() => GitAwareness.ReadHistoryAsync(path));
        await Git(root.Path, "init", "--quiet");
        Assert.Empty((await GitAwareness.ReadHistoryAsync(path)).Entries);
        root.Write("tracked.md", "tracked");
        await Git(root.Path, "add", "tracked.md");
        await Git(root.Path, "-c", "user.name=Tern fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgSign=false", "-c", "core.hooksPath=" + root.Combine("no-hooks"),
            "commit", "--quiet", "-m", "Tracked file");
        Assert.Empty((await GitAwareness.ReadHistoryAsync(path)).Entries);
        var tracked = await GitAwareness.ReadHistoryAsync(root.Combine("tracked.md"));
        await Assert.ThrowsAsync<IOException>(() => GitAwareness.ReadHistoryAsync(path,
            new GitHistoryCursor(tracked.Entries[0].CommitId, 1, "../outside.md")));
        await Assert.ThrowsAsync<IOException>(() => GitAwareness.ReadRevisionTextAsync(root.Path,
            tracked.Entries[0] with { CommitId = "--help" }));
    }

    [Fact]
    public async Task History_identifies_a_deleted_version_and_keeps_earlier_commits_pinned_to_the_original_head()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        await Git(root.Path, "init", "--quiet");
        var path = root.Write("note.md", "First");
        await Commit(root.Path, "First");
        await Git(root.Path, "rm", "--quiet", "note.md");
        await Commit(root.Path, "Deleted");
        root.Write("note.md", "Recreated");
        await Commit(root.Path, "Recreated");

        var page = await GitAwareness.ReadHistoryPageAsync(path, null, 2, CancellationToken.None);
        Assert.Equal(["Recreated", "Deleted"], page.Entries.Select(entry => entry.Subject));
        Assert.Equal("Deleted", page.Entries[1].Change);
        Assert.False(page.Entries[1].HasContent);
        await Assert.ThrowsAsync<IOException>(() => GitAwareness.ReadRevisionTextAsync(page.RepositoryRoot, page.Entries[1]));
        Assert.NotNull(page.Next);
        root.Write("note.md", "New head");
        await Commit(root.Path, "New head");

        var older = await GitAwareness.ReadHistoryPageAsync(path, page.Next, 2, CancellationToken.None);
        var first = Assert.Single(older.Entries);
        Assert.Equal("First", first.Subject);
        Assert.Equal("First", await GitAwareness.ReadRevisionTextAsync(older.RepositoryRoot, first));
        Assert.Null(older.Next);
    }

    [Fact]
    public async Task Oversized_committed_files_are_rejected_before_loading_the_blob()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        await Git(root.Path, "init", "--quiet");
        var path = root.Combine("large.md");
        await File.WriteAllBytesAsync(path, Enumerable.Repeat((byte)'a', 8 * 1024 * 1024 + 1).ToArray());
        await Commit(root.Path, "Large file");
        var error = await Assert.ThrowsAsync<IOException>(() => GitAwareness.ReadHeadTextAsync(path));
        Assert.Contains("too large", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Missing_partial_clone_blob_never_starts_the_configured_local_fetch_helper()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        await Git(root.Path, "init", "--quiet");
        var path = root.Write("note.md", "Stored only in the first commit");
        await Commit(root.Path, "Initial");
        var blob = (await GitResult(root.Path, "rev-parse", "HEAD:note.md")).Output.Trim();
        var objectPath = root.Combine(Path.Combine(".git", "objects", blob[..2], blob[2..]));
        Assert.True(File.Exists(objectPath));
        File.SetAttributes(objectPath, File.GetAttributes(objectPath) & ~FileAttributes.ReadOnly);
        File.Delete(objectPath);

        var marker = root.Combine("fetch-attempted.txt").Replace('\\', '/');
        var helper = root.Combine("fake-upload-pack.sh").Replace('\\', '/');
        await File.WriteAllTextAsync(helper, $"#!/bin/sh\nprintf attempted > \"{marker}\"\nexit 1\n");
        await Git(root.Path, "config", "extensions.partialClone", "origin");
        await Git(root.Path, "config", "remote.origin.promisor", "true");
        await Git(root.Path, "config", "remote.origin.url", new Uri(root.Path + Path.DirectorySeparatorChar).AbsoluteUri);
        await Git(root.Path, "config", "remote.origin.uploadpack", $"sh \"{helper}\"");

        var control = await GitResult(root.Path, "fetch", "--no-write-fetch-head", "origin", blob);
        Assert.NotEqual(0, control.ExitCode);
        Assert.True(File.Exists(marker), "The local fetch instrumentation did not run: " + control.Error);
        File.Delete(marker);
        await Assert.ThrowsAsync<IOException>(() => GitAwareness.ReadHeadTextAsync(path));
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Status_session_reuses_repository_identity_and_detects_repository_and_config_changes()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        await Git(root.Path, "init", "--quiet");
        var path = root.Write("nested/note.md", "untracked");
        var nested = Path.GetDirectoryName(path)!;
        using var nestedGitFiles = new GitFixtureFiles(nested);
        var operations = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == "Tern.Workspaces.Git" && instrument.Name == "tern.git.process")
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, count, tags, _) =>
        {
            foreach (var tag in tags)
                if (tag.Key == "operation" && tag.Value is string operation)
                    for (var index = 0; index < count; index++) operations.Enqueue(operation);
        });
        listener.Start();
        var session = new GitAwareness.StatusSession();

        var first = await session.ReadAsync(nested);
        var second = await session.ReadAsync(nested);
        Assert.Equal(root.Path, first.RepositoryRoot);
        Assert.Equal(GitFileState.Untracked, second.Files[path]);
        Assert.Equal(1, operations.Count(operation => operation == "rev-parse"));
        Assert.Equal(2, operations.Count(operation => operation == "status"));
        for (var poll = 0; poll < 4; poll++)
            Assert.Equal(GitFileState.Untracked, (await session.ReadAsync(nested)).Files[path]);
        Assert.Equal(1, operations.Count(operation => operation == "rev-parse"));
        Assert.Equal(6, operations.Count(operation => operation == "status"));
        Assert.True(operations.Count < 12, "Repeated status polling must use fewer Git processes than uncached polling.");

        await Git(root.Path, "config", "tern-cache-test.marker", "a distinctly longer value");
        Assert.Equal(root.Path, (await session.ReadAsync(nested)).RepositoryRoot);
        Assert.Equal(2, operations.Count(operation => operation == "rev-parse"));

        await Git(nested, "init", "--quiet");
        var nestedStatus = await session.ReadAsync(nested);
        Assert.Equal(nested, nestedStatus.RepositoryRoot);
        Assert.Equal(GitFileState.Untracked, nestedStatus.Files[path]);
        Assert.Equal(3, operations.Count(operation => operation == "rev-parse"));
        Directory.Move(Path.Combine(nested, ".git"), Path.Combine(nested, ".git-hidden"));
        Assert.Equal(root.Path, (await session.ReadAsync(nested)).RepositoryRoot);
        Assert.Equal(4, operations.Count(operation => operation == "rev-parse"));

        session.RetainScopes([]);
        Assert.Equal(root.Path, (await session.ReadAsync(nested)).RepositoryRoot);
        Assert.Equal(5, operations.Count(operation => operation == "rev-parse"));
        Assert.False(File.Exists(root.Combine(".git/index")));
    }

    [Fact]
    public async Task Status_session_reads_included_configuration_changes_without_caching_identity()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        await Git(root.Path, "init", "--quiet");
        var path = root.Write("nested/note.md", "untracked");
        var nested = Path.GetDirectoryName(path)!;
        var allowed = root.Write("allow.ignore", "");
        var ignored = root.Write("block.ignore", "*.md\n");
        static string Config(string excludes) => "[core]\n\texcludesfile = \"" + excludes.Replace('\\', '/') + "\"\n";
        root.Write("included-config", Config(allowed));
        await Git(root.Path, "config", "--local", "include.path", "../included-config");
        var operations = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == "Tern.Workspaces.Git" && instrument.Name == "tern.git.process")
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, count, tags, _) =>
        {
            foreach (var tag in tags)
                if (tag.Key == "operation" && tag.Value is string operation)
                    for (var index = 0; index < count; index++) operations.Enqueue(operation);
        });
        listener.Start();
        var session = new GitAwareness.StatusSession();

        var first = await session.ReadAsync(nested);
        Assert.Equal(root.Path, first.RepositoryRoot);
        Assert.Equal(GitFileState.Untracked, first.Files[path]);

        root.Write("included-config", Config(ignored));
        var second = await session.ReadAsync(nested);
        Assert.Equal(root.Path, second.RepositoryRoot);
        Assert.DoesNotContain(path, second.Files.Keys);
        Assert.Equal(4, operations.Count(operation => operation == "rev-parse"));
    }

    [Fact]
    public async Task Status_session_detects_environment_worktree_changes_without_reusing_the_old_root()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        var originalWorktree = Environment.GetEnvironmentVariable("GIT_WORK_TREE");
        try
        {
            Environment.SetEnvironmentVariable("GIT_WORK_TREE", null);
            await Git(root.Path, "init", "--quiet");
            var path = root.Write("alternate/nested/note.md", "untracked");
            var nested = Path.GetDirectoryName(path)!;
            var alternate = Path.GetDirectoryName(nested)!;
            var session = new GitAwareness.StatusSession();
            Assert.Equal(root.Path, (await session.ReadAsync(nested)).RepositoryRoot);

            Environment.SetEnvironmentVariable("GIT_WORK_TREE", alternate);
            var expectedRoot = await GitResult(nested, "rev-parse", "--show-toplevel");
            Assert.Equal(0, expectedRoot.ExitCode);
            Assert.Equal(alternate, Path.GetFullPath(expectedRoot.Output.Trim()));
            var changed = await session.ReadAsync(nested);
            Assert.Equal(alternate, changed.RepositoryRoot);
            Assert.Equal(GitFileState.Untracked, changed.Files[path]);
        }
        finally { Environment.SetEnvironmentVariable("GIT_WORK_TREE", originalWorktree); }
    }

    [Fact]
    public async Task Status_session_invalidates_global_config_changes_even_with_unchanged_file_metadata()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        var originalGlobal = Environment.GetEnvironmentVariable("GIT_CONFIG_GLOBAL");
        try
        {
            var globalPath = root.Combine("global-config");
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", globalPath);
            await Git(root.Path, "init", "--quiet");
            var path = root.Write("nested/note.md", "untracked");
            var nested = Path.GetDirectoryName(path)!;
            var allowed = root.Write("allow.ignore", "");
            var ignored = root.Write("block.ignore", "*.md\n");
            static string Config(string excludes) => "[core]\n\texcludesfile = \"" + excludes.Replace('\\', '/') + "\"\n";
            var included = root.Write("included-config", Config(ignored));
            root.Write("global-config", Config(allowed).PadRight(1024));
            var originalModified = File.GetLastWriteTimeUtc(globalPath);
            var originalLength = new FileInfo(globalPath).Length;

            var operations = new System.Collections.Concurrent.ConcurrentQueue<string>();
            using var listener = new MeterListener();
            listener.InstrumentPublished = (instrument, current) =>
            {
                if (instrument.Meter.Name == "Tern.Workspaces.Git" && instrument.Name == "tern.git.process")
                    current.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((_, count, tags, _) =>
            {
                foreach (var tag in tags)
                    if (tag.Key == "operation" && tag.Value is string operation)
                        for (var index = 0; index < count; index++) operations.Enqueue(operation);
            });
            listener.Start();
            var session = new GitAwareness.StatusSession();
            Assert.Equal(GitFileState.Untracked, (await session.ReadAsync(nested)).Files[path]);
            Assert.Equal(GitFileState.Untracked, (await session.ReadAsync(nested)).Files[path]);
            Assert.Equal(1, operations.Count(operation => operation == "rev-parse"));

            root.Write("global-config", ("[include]\n\tpath = \"" + included.Replace('\\', '/') + "\"\n").PadRight(1024));
            File.SetLastWriteTimeUtc(globalPath, originalModified);
            Assert.Equal(originalLength, new FileInfo(globalPath).Length);
            Assert.Equal(originalModified, File.GetLastWriteTimeUtc(globalPath));
            Assert.DoesNotContain(path, (await session.ReadAsync(nested)).Files.Keys);
            Assert.Equal(3, operations.Count(operation => operation == "rev-parse"));

            root.Write("included-config", Config(allowed));
            Assert.Equal(GitFileState.Untracked, (await session.ReadAsync(nested)).Files[path]);
            Assert.Equal(5, operations.Count(operation => operation == "rev-parse"));
        }
        finally { Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", originalGlobal); }
    }

    [Fact]
    public async Task Status_session_invalidates_changed_git_config_environment_values()
    {
        using var root = new TempDirectory();
        using var gitFiles = new GitFixtureFiles(root.Path);
        var originalCount = Environment.GetEnvironmentVariable("GIT_CONFIG_COUNT");
        const string keyName = "GIT_CONFIG_KEY_0";
        const string valueName = "GIT_CONFIG_VALUE_0";
        var originalKey = Environment.GetEnvironmentVariable(keyName);
        var originalValue = Environment.GetEnvironmentVariable(valueName);
        try
        {
            await Git(root.Path, "init", "--quiet");
            var path = root.Write("nested/note.md", "untracked");
            var nested = Path.GetDirectoryName(path)!;
            var allowed = root.Write("allow.ignore", "");
            var ignored = root.Write("block.ignore", "*.md\n");
            Environment.SetEnvironmentVariable(keyName, "core.excludesfile");
            Environment.SetEnvironmentVariable(valueName, allowed);
            Environment.SetEnvironmentVariable("GIT_CONFIG_COUNT", "1");

            var operations = new System.Collections.Concurrent.ConcurrentQueue<string>();
            using var listener = new MeterListener();
            listener.InstrumentPublished = (instrument, current) =>
            {
                if (instrument.Meter.Name == "Tern.Workspaces.Git" && instrument.Name == "tern.git.process")
                    current.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((_, amount, tags, _) =>
            {
                foreach (var tag in tags)
                    if (tag.Key == "operation" && tag.Value is string operation)
                        for (var index = 0; index < amount; index++) operations.Enqueue(operation);
            });
            listener.Start();
            var session = new GitAwareness.StatusSession();
            Assert.Equal(GitFileState.Untracked, (await session.ReadAsync(nested)).Files[path]);
            Assert.Equal(GitFileState.Untracked, (await session.ReadAsync(nested)).Files[path]);
            Assert.Equal(1, operations.Count(operation => operation == "rev-parse"));

            Environment.SetEnvironmentVariable(valueName, ignored);
            Assert.DoesNotContain(path, (await session.ReadAsync(nested)).Files.Keys);
            Assert.Equal(2, operations.Count(operation => operation == "rev-parse"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_CONFIG_COUNT", originalCount);
            Environment.SetEnvironmentVariable(keyName, originalKey);
            Environment.SetEnvironmentVariable(valueName, originalValue);
        }
    }

    [Fact]
    public async Task Status_session_rechecks_linked_worktree_identity_on_each_poll()
    {
        using var root = new TempDirectory();
        var repository = root.Combine("repository");
        var worktree = root.Combine("linked");
        Directory.CreateDirectory(repository);
        using var gitFiles = new GitFixtureFiles(repository);
        await Git(repository, "init", "--quiet");
        await File.WriteAllTextAsync(Path.Combine(repository, "note.md"), "# Original\n");
        await Git(repository, "add", "note.md");
        await Git(repository, "-c", "user.name=Tern fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgSign=false", "-c", "core.hooksPath=" + Path.Combine(repository, "no-hooks"),
            "commit", "--quiet", "-m", "Synthetic baseline");
        await Git(repository, "worktree", "add", "--quiet", "-b", "fixture-linked", worktree);
        var path = Path.Combine(worktree, "note.md");
        await File.WriteAllTextAsync(path, "# Changed\n");

        var operations = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == "Tern.Workspaces.Git" && instrument.Name == "tern.git.process")
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, count, tags, _) =>
        {
            foreach (var tag in tags)
                if (tag.Key == "operation" && tag.Value is string operation)
                    for (var index = 0; index < count; index++) operations.Enqueue(operation);
        });
        listener.Start();
        var session = new GitAwareness.StatusSession();
        for (var poll = 0; poll < 2; poll++)
        {
            var status = await session.ReadAsync(worktree);
            Assert.Equal(worktree, status.RepositoryRoot);
            Assert.Equal(GitFileState.Modified, status.Files[path]);
        }
        Assert.Equal(4, operations.Count(operation => operation == "rev-parse"));
        Assert.Equal(2, operations.Count(operation => operation == "status"));
    }

    [Fact]
    public async Task Slow_repository_probe_does_not_block_the_caller()
    {
        using var root = new TempDirectory();
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var returned = new TaskCompletionSource<Task<GitSnapshot>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var caller = Task.Run(() =>
        {
            var read = GitAwareness.ReadAsync(root.Path, _ =>
            {
                started.TrySetResult();
                release.Wait();
                return false;
            }, CancellationToken.None);
            returned.TrySetResult(read);
        });
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var read = await returned.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(read.IsCompleted);
            release.Set();
            Assert.Null((await read.WaitAsync(TimeSpan.FromSeconds(5))).RepositoryRoot);
        }
        finally
        {
            release.Set();
            await caller.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task Cancelled_repository_probe_is_not_started()
    {
        using var root = new TempDirectory();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var called = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            GitAwareness.ReadAsync(root.Path, _ => { called = true; return false; }, cancelled.Token));
        Assert.False(called);
    }

    private static async Task Git(string root, params string[] arguments)
    {
        var result = await GitResult(root, arguments);
        Assert.True(result.ExitCode == 0, result.Error);
    }

    private static async Task<(int ExitCode, string Output, string Error)> GitResult(string root, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-C"); start.ArgumentList.Add(root);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await Task.WhenAll(output, error, process.WaitForExitAsync(timeout.Token));
        return (process.ExitCode, await output, await error);
    }

    private static async Task Commit(string root, string subject)
    {
        await Git(root, "add", "--all");
        await Git(root, "-c", "user.name=Tern fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgSign=false", "-c", "core.hooksPath=" + Path.Combine(root, "no-hooks"),
            "commit", "--quiet", "-m", subject);
    }

    private sealed class GitFixtureFiles(string root) : IDisposable
    {
        public void Dispose()
        {
            var git = Path.Combine(root, ".git");
            if (!Directory.Exists(git)) return;
            foreach (var file in Directory.EnumerateFiles(git, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
        }
    }
}
