using System.Diagnostics;
using Tern.Workspaces;
using Xunit.Abstractions;

namespace Tern.Workspaces.Tests;

public sealed class WorkspaceScannerTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Regex_exclusions_apply_to_scans_and_watcher_admission_alongside_legacy_rules()
    {
        using var dir = new TempDirectory();
        foreach (var path in new[] { "build-17/a.md", "notes/build-18/b.md", "notes/build-doc.md",
            "notes/draft-20.md", "notes/draft-21.md", "archive/old.md", "legacy[1]/old.md", "main.md" })
            dir.Write(path, "content");

        var options = new WorkspaceScanOptions { ExcludePatterns =
            [IgnoreRules.FolderPattern("regex:^build-[0-9]+$"), IgnoreRules.FolderPattern("legacy[1]"),
             "regex:^notes/draft-[0-9]+[.]md$", "!regex:^notes/draft-21[.]md$", "archive/"] };
        var snapshot = await new WorkspaceScanner(options).ScanAsync(dir.Path);

        Assert.Equal(new[] { "main.md", "notes/build-doc.md", "notes/draft-21.md" },
            snapshot.Files.Select(file => file.RelativePath).Order(StringComparer.Ordinal));
        var filter = Assert.IsType<WorkspaceFilter>(snapshot.Policy);
        Assert.False(filter.IsRelevantChange(dir.Combine("notes/build-18/another.md")));
        Assert.False(filter.IsRelevantChange(dir.Combine("notes/draft-20.md")));
        Assert.True(filter.IsRelevantChange(dir.Combine("notes/draft-21.md")));
    }

    [Theory]
    [InlineData("regex:")]
    [InlineData("regex:[")]
    [InlineData("regex:(?<=a)b")]
    [InlineData("regex:(a)\\1")]
    public void Invalid_or_backtracking_only_expressions_are_rejected_without_breaking_other_patterns(string expression)
    {
        Assert.NotNull(IgnoreRules.ValidatePattern(expression, folders: true));
        Assert.NotNull(IgnoreRules.ValidatePattern(expression, folders: false));
        var rules = IgnoreRules.FromPatterns([expression, "legacy.md"], caseInsensitive: false);
        Assert.True(rules.IsIgnored("notes/legacy.md", isDirectory: false));
        Assert.False(rules.IsIgnored("keep.md", isDirectory: false));
    }

    [Fact]
    public void Nested_quantifiers_do_not_backtrack_catastrophically()
    {
        var rules = IgnoreRules.FromPatterns(["regex:^(a+)+$"], caseInsensitive: false);
        Assert.True(rules.IsIgnored("aaa", isDirectory: false));
        Assert.False(rules.IsIgnored(new string('a', 100_000) + "b", isDirectory: false));
    }

    [Fact]
    public async Task Entry_limit_is_reported_as_incomplete_without_materializing_the_remaining_directory()
    {
        using var dir = new TempDirectory();
        for (var i = 0; i < 300; i++) dir.Write($"note-{i:D3}.md", "content");

        var snapshot = await new WorkspaceScanner(new WorkspaceScanOptions { MaxEntries = 24 }).ScanAsync(dir.Path);

        Assert.False(snapshot.IsComplete);
        Assert.Contains(snapshot.Warnings, warning => warning.Kind == ScanWarningKind.EntryLimit);
        Assert.InRange(snapshot.Files.Count, 0, 24);
    }

    [Fact]
    public async Task Incremental_files_preserve_old_snapshots_and_copy_only_changed_ancestors()
    {
        using var dir = new TempDirectory();
        dir.Write("keep.md", "original");
        dir.Write("notes/existing.md", "existing");
        var scanner = new WorkspaceScanner();
        var before = await scanner.ScanAsync(dir.Path);
        var keptNode = Assert.Single(before.Tree.Children, child => child.Name == "keep.md");
        dir.Write("keep.md", "updated content");
        var updated = await scanner.TryRefreshFilesAsync(before,
            new WorkspaceChangeSet([new(WorkspaceChangeKind.Changed, dir.Combine("keep.md"))], false));
        Assert.NotNull(updated);
        Assert.Same(before.Tree, updated.Tree);
        Assert.Equal(15, Assert.Single(updated.Files, file => file.RelativePath == "keep.md").Length);
        Assert.Equal(8, Assert.Single(before.Files, file => file.RelativePath == "keep.md").Length);

        dir.Write("notes/new.md", "new");
        var added = await scanner.TryRefreshFilesAsync(updated,
            new WorkspaceChangeSet([new(WorkspaceChangeKind.Created, dir.Combine("notes/new.md"))], false));
        Assert.NotNull(added);
        Assert.Equal(3, added.Tree.FileCount);
        Assert.Equal(2, before.Tree.FileCount);
        Assert.Same(keptNode, Assert.Single(added.Tree.Children, child => child.Name == "keep.md"));
        Assert.Equal(["existing.md", "new.md"], Assert.Single(added.Tree.Children, child => child.Name == "notes").Children.Select(child => child.Name));
        Assert.Single(Assert.Single(before.Tree.Children, child => child.Name == "notes").Children);
    }

    [Fact]
    public async Task Incremental_files_recheck_exclusions_and_size_and_require_known_directories()
    {
        using var dir = new TempDirectory();
        dir.Write("keep.md", "ok");
        var scanner = new WorkspaceScanner(new WorkspaceScanOptions { MaxFileSizeBytes = 8 });
        var before = await scanner.ScanAsync(dir.Path);
        dir.Write(WorkspaceScanOptions.IgnoreFileName, "ignored.md");
        dir.Write("ignored.md", "ok");
        dir.Write("large.md", "too large to admit");
        dir.Write("new-folder/new.md", "ok");
        foreach (var path in new[] { "ignored.md", "large.md", "new-folder/new.md" })
            Assert.Null(await scanner.TryRefreshFilesAsync(before,
                new WorkspaceChangeSet([new(WorkspaceChangeKind.Created, dir.Combine(path))], false)));
        Assert.Null(await scanner.TryRefreshFilesAsync(before,
            new WorkspaceChangeSet([new(WorkspaceChangeKind.Deleted, dir.Combine("keep.md"))], false)));
        Assert.Equal(1, before.Tree.FileCount);
        Assert.Single(before.Files);
    }

    [Fact]
    public async Task Incremental_refresh_refuses_unreadable_ignore_rules_and_succeeds_after_retry()
    {
        using var dir = new TempDirectory();
        dir.Write("keep.md", "original");
        dir.Write(WorkspaceScanOptions.IgnoreFileName, "private.md\n");
        var scanner = new WorkspaceScanner();
        var before = await scanner.ScanAsync(dir.Path);
        dir.Write("keep.md", "updated");
        var changes = new WorkspaceChangeSet([new(WorkspaceChangeKind.Changed, dir.Combine("keep.md"))], false);

        using (var locked = new FileStream(dir.Combine(WorkspaceScanOptions.IgnoreFileName), FileMode.Open,
            FileAccess.Read, FileShare.None))
            await Assert.ThrowsAnyAsync<IOException>(() => scanner.TryRefreshFilesAsync(before, changes));

        var refreshed = await scanner.TryRefreshFilesAsync(before, changes);
        Assert.NotNull(refreshed);
        Assert.Equal(7, Assert.Single(refreshed.Files).Length);
    }

    [Fact]
    public async Task File_links_outside_the_workspace_are_excluded_but_internal_links_are_allowed()
    {
        using var dir = new TempDirectory();
        using var outside = new TempDirectory();
        dir.Write("real.md", "inside");
        outside.Write("secret.md", "outside confidential");
        try
        {
            File.CreateSymbolicLink(dir.Combine("outside.md"), outside.Combine("secret.md"));
            File.CreateSymbolicLink(dir.Combine("inside.md"), dir.Combine("real.md"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new Xunit.Sdk.XunitException($"UNMET acceptance: file-link confinement was not exercised because the environment refused file symlink creation. {ex.GetType().Name}: {ex.Message}");
        }
        var snapshot = await new WorkspaceScanner().ScanAsync(dir.Path);
        Assert.DoesNotContain(snapshot.Files, f => f.RelativePath == "outside.md");
        Assert.Contains(snapshot.Files, f => f.RelativePath == "inside.md");
        Assert.Contains(snapshot.Warnings, w => w.Path == dir.Combine("outside.md") && w.Kind == ScanWarningKind.SkippedLink);
        var graph = new LinkGraph(dir.Path);
        await graph.LoadAsync([dir.Combine("outside.md")], new DiskDocumentTextProvider());
        Assert.Equal(0, graph.DocumentCount);
    }

    [Fact]
    public async Task A_directory_link_escape_is_rejected_at_index_read_time()
    {
        using var dir = new TempDirectory();
        using var outside = new TempDirectory();
        outside.Write("secret.md", "confidentialtoken");
        if (!TryCreateDirectoryLink(dir.Combine("escape"), outside.Path, output)) return;
        using var cache = new TempDirectory();
        using var index = Tern.Search.SearchIndex.Open(cache.Combine("search.db"), dir.Path);
        using var indexer = new Tern.Search.WorkspaceIndexer(dir.Path, index);
        await indexer.RefreshFileAsync(dir.Combine("escape/secret.md"));
        Assert.Equal(0, index.DocumentCount);
        Assert.Empty(indexer.CreateSearchService().Query("confidentialtoken").Hits);
        Assert.False(WorkspacePaths.IsPhysicallyContained(dir.Path, dir.Combine("escape/secret.md")));
    }
    private static async Task<IReadOnlyList<string>> ScanRelative(string root, WorkspaceScanOptions? options = null)
    {
        var snapshot = await new WorkspaceScanner(options).ScanAsync(root);
        return [.. snapshot.Files.Select(f => f.RelativePath).Order(StringComparer.Ordinal)];
    }

    [Fact]
    public async Task Finds_markdown_files_recursively_with_relative_paths_and_metadata()
    {
        using var dir = new TempDirectory();
        dir.Write("a.md", "# A");
        dir.Write("notes/b.markdown", "bb");
        dir.Write("notes/deep/c.MDOWN", "ccc");
        dir.Write("notes/d.mkd", "d");
        dir.Write("readme.txt", "not markdown");
        dir.Write("image.png", "x");

        var snapshot = await new WorkspaceScanner().ScanAsync(dir.Path);

        Assert.Equal(["a.md", "notes/b.markdown", "notes/d.mkd", "notes/deep/c.MDOWN"], snapshot.Files.Select(f => f.RelativePath).Order(StringComparer.Ordinal));
        var b = snapshot.Files.Single(f => f.RelativePath == "notes/b.markdown");
        Assert.Equal(2, b.Length);
        Assert.Equal(File.GetLastWriteTimeUtc(dir.Combine("notes/b.markdown")), b.LastWriteUtc);
        Assert.Equal(dir.Combine("notes/b.markdown"), b.FullPath);
    }

    [Fact]
    public async Task Text_files_are_included_only_when_requested()
    {
        using var dir = new TempDirectory();
        dir.Write("a.md", "x");
        dir.Write("b.txt", "y");

        Assert.Equal(["a.md"], await ScanRelative(dir.Path));
        Assert.Equal(["a.md", "b.txt"], await ScanRelative(dir.Path, new WorkspaceScanOptions { IncludeTextFiles = true }));
    }

    [Fact]
    public async Task Default_exclusions_skip_tooling_folders_at_any_depth()
    {
        using var dir = new TempDirectory();
        dir.Write("keep.md", "x");
        dir.Write(".git/HEAD.md", "x");
        dir.Write("node_modules/pkg/readme.md", "x");
        dir.Write(".obsidian/workspace.md", "x");
        dir.Write("src/bin/out.md", "x");
        dir.Write("src/obj/out.md", "x");
        dir.Write("src/docs/keep2.md", "x");

        Assert.Equal(["keep.md", "src/docs/keep2.md"], await ScanRelative(dir.Path));
    }

    [Fact]
    public async Task Hidden_directories_are_included_unless_excluded()
    {
        using var dir = new TempDirectory();
        dir.Write(".secret/a.md", "x");
        dir.Write("b.md", "x");

        Assert.Equal([".secret/a.md", "b.md"], await ScanRelative(dir.Path));
        Assert.Equal(["b.md"], await ScanRelative(dir.Path, new WorkspaceScanOptions { ExcludeHiddenDirectories = true }));
    }

    [Fact]
    public async Task User_patterns_exclude_files_and_folders()
    {
        using var dir = new TempDirectory();
        dir.Write("a.md", "x");
        dir.Write("drafts/b.md", "x");
        dir.Write("notes/c.draft.md", "x");
        dir.Write("notes/d.md", "x");

        var options = new WorkspaceScanOptions { ExcludePatterns = ["drafts/", "*.draft.md"] };

        Assert.Equal(["a.md", "notes/d.md"], await ScanRelative(dir.Path, options));
    }

    [Fact]
    public async Task Ternignore_supports_comments_wildcards_directories_negation_and_anchoring()
    {
        using var dir = new TempDirectory();
        dir.Write(".ternignore", "# comment\n\n*.tmp.md\narchive/\n/only-root.md\ndocs/**/internal/\nsecret?.md\n!keep.tmp.md\n");
        dir.Write("a.md", "x");
        dir.Write("one.tmp.md", "x");
        dir.Write("keep.tmp.md", "x");
        dir.Write("archive/old.md", "x");
        dir.Write("sub/archive/old.md", "x");
        dir.Write("only-root.md", "x");
        dir.Write("sub/only-root.md", "x");
        dir.Write("docs/internal/a.md", "x");
        dir.Write("docs/x/y/internal/b.md", "x");
        dir.Write("docs/public/c.md", "x");
        dir.Write("secret1.md", "x");
        dir.Write("secret12.md", "x");

        var found = await ScanRelative(dir.Path);

        Assert.Equal(["a.md", "docs/public/c.md", "keep.tmp.md", "secret12.md", "sub/only-root.md"], found);
    }

    [Fact]
    public async Task Ternignore_trailing_slash_does_not_hide_a_file_with_that_name()
    {
        using var dir = new TempDirectory();
        dir.Write(".ternignore", "build/\n");
        dir.Write("build", "a file named build, not a folder");
        dir.Write("notes/build.md", "x");
        dir.Write("build.md", "x");

        Assert.Equal(["build.md", "notes/build.md"], await ScanRelative(dir.Path, new WorkspaceScanOptions { IncludeTextFiles = true }));
    }

    [Fact]
    public async Task Ternignore_can_be_disabled()
    {
        using var dir = new TempDirectory();
        dir.Write(".ternignore", "a.md\n");
        dir.Write("a.md", "x");

        Assert.Empty(await ScanRelative(dir.Path));
        Assert.Equal(["a.md"], await ScanRelative(dir.Path, new WorkspaceScanOptions { UseIgnoreFile = false }));
    }

    [Fact]
    public async Task Max_depth_limits_descent()
    {
        using var dir = new TempDirectory();
        dir.Write("a.md", "x");
        dir.Write("l1/b.md", "x");
        dir.Write("l1/l2/c.md", "x");

        Assert.Equal(["a.md"], await ScanRelative(dir.Path, new WorkspaceScanOptions { MaxDepth = 0 }));
        Assert.Equal(["a.md", "l1/b.md"], await ScanRelative(dir.Path, new WorkspaceScanOptions { MaxDepth = 1 }));
        Assert.Equal(3, (await ScanRelative(dir.Path)).Count);
    }

    [Fact]
    public async Task Files_over_the_size_cap_are_skipped_with_a_warning()
    {
        using var dir = new TempDirectory();
        dir.Write("small.md", "x");
        dir.Write("big.md", new string('x', 5000));

        var snapshot = await new WorkspaceScanner(new WorkspaceScanOptions { MaxFileSizeBytes = 1000 }).ScanAsync(dir.Path);

        Assert.Equal(["small.md"], snapshot.Files.Select(f => f.RelativePath));
        var warning = Assert.Single(snapshot.Warnings);
        Assert.Equal(ScanWarningKind.FileTooLarge, warning.Kind);
        Assert.EndsWith("big.md", warning.Path, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Warning_list_is_bounded_and_the_scan_stays_incomplete()
    {
        using var dir = new TempDirectory();
        dir.Write("small.md", "x");
        for (var i = 0; i < 30; i++) dir.Write($"big-{i}.md", new string('x', 50));

        var snapshot = await new WorkspaceScanner(new WorkspaceScanOptions { MaxFileSizeBytes = 10, MaxDetailedWarnings = 5 }).ScanAsync(dir.Path);

        Assert.Equal(["small.md"], snapshot.Files.Select(f => f.RelativePath));
        Assert.Equal(5, snapshot.Warnings.Count(w => w.Kind == ScanWarningKind.FileTooLarge));
        var summary = Assert.Single(snapshot.Warnings, w => w.Kind == ScanWarningKind.WarningsSuppressed);
        Assert.Contains("25", summary.Message);
        Assert.False(snapshot.IsComplete);
    }

    [Fact]
    public async Task A_very_deep_tree_is_walked_iteratively_and_a_partial_depth_scan_is_labelled_incomplete()
    {
        using var dir = new TempDirectory();
        var relative = "";
        for (var i = 0; i < 150; i++) relative = Path.Combine(relative, "d");
        dir.Write(Path.Combine(relative, "deep.md"), "# deep");

        var full = await new WorkspaceScanner().ScanAsync(dir.Path);
        Assert.Single(full.Files);
        Assert.True(full.IsComplete);

        var limited = await new WorkspaceScanner(new WorkspaceScanOptions { MaxDepth = 3 }).ScanAsync(dir.Path);
        Assert.Empty(limited.Files);
        Assert.False(limited.IsComplete);
        Assert.Contains(limited.Warnings, w => w.Kind == ScanWarningKind.DepthLimit);
    }

    [Fact]
    public async Task Tree_lists_folders_first_in_natural_order_and_counts_files()
    {
        using var dir = new TempDirectory();
        dir.Write("note10.md", "x");
        dir.Write("note2.md", "x");
        dir.Write("zeta/inner.md", "x");
        dir.Write("alpha/one.md", "x");
        dir.Write("alpha/two.md", "x");
        Directory.CreateDirectory(dir.Combine("empty"));

        var snapshot = await new WorkspaceScanner().ScanAsync(dir.Path);
        var names = snapshot.Tree.Children.Select(c => c.Name).ToList();

        Assert.Equal(["alpha", "zeta", "note2.md", "note10.md"], names);
        Assert.Equal(5, snapshot.Tree.FileCount);
        Assert.Equal(2, snapshot.Tree.Children.Single(c => c.Name == "alpha").FileCount);
        Assert.DoesNotContain("empty", names);
    }

    [Fact]
    public async Task Empty_folders_can_be_kept_for_the_explorer()
    {
        using var dir = new TempDirectory();
        Directory.CreateDirectory(dir.Combine("empty"));
        dir.Write("a.md", "x");

        var snapshot = await new WorkspaceScanner(new WorkspaceScanOptions { PruneEmptyDirectories = false }).ScanAsync(dir.Path);

        Assert.Contains(snapshot.Tree.Children, c => c.Name == "empty" && c.IsDirectory);
    }

    [Fact]
    public async Task Extensions_are_matched_case_insensitively()
    {
        using var dir = new TempDirectory();
        dir.Write("UPPER.MD", "x");

        Assert.Equal(["UPPER.MD"], await ScanRelative(dir.Path));
    }

    [Fact]
    public async Task Scan_can_be_cancelled()
    {
        using var dir = new TempDirectory();
        for (var i = 0; i < 50; i++)
        {
            dir.Write($"d{i}/f.md", "x");
        }

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new WorkspaceScanner().ScanAsync(dir.Path, null, cts.Token));
    }

    [Fact]
    public async Task Streaming_enumeration_yields_every_file()
    {
        using var dir = new TempDirectory();
        for (var i = 0; i < 30; i++)
        {
            dir.Write($"d{i % 3}/f{i}.md", "x");
        }

        var seen = new List<string>();
        await foreach (var file in new WorkspaceScanner().EnumerateFilesAsync(dir.Path))
        {
            seen.Add(file.RelativePath);
        }

        Assert.Equal(30, seen.Distinct().Count());
    }

    [Fact]
    public async Task Missing_root_is_reported_clearly()
    {
        using var dir = new TempDirectory();

        await Assert.ThrowsAnyAsync<IOException>(() => new WorkspaceScanner().ScanAsync(dir.Combine("nope")));
    }

    [Fact]
    public async Task Paths_longer_than_260_characters_are_scanned()
    {
        using var dir = new TempDirectory();
        var deep = string.Join('/', Enumerable.Repeat(new string('d', 40), 7));
        WriteLongFixture(dir, deep + "/long.md");

        var found = await ScanRelative(dir.Path);

        Assert.Single(found);
        Assert.EndsWith("/long.md", found[0], StringComparison.Ordinal);
        Assert.True(dir.Combine(found[0]).Length > 260);
    }

    private static void WriteLongFixture(TempDirectory dir, string relative)
    {
        try
        {
            dir.Write(relative, "x");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new Xunit.Sdk.XunitException($"UNMET acceptance: the environment could not create the long-path fixture required for traversal acceptance. {ex.GetType().Name}: {ex.Message}");
        }
    }

    [Fact]
    public async Task Directory_links_are_not_followed_by_default_and_loops_terminate()
    {
        using var dir = new TempDirectory();
        dir.Write("a.md", "x");
        dir.Write("sub/b.md", "x");
        if (!TryCreateDirectoryLink(dir.Combine("sub/loop"), dir.Path, output))
        {
            return;
        }

        var found = await ScanRelative(dir.Path);

        Assert.Equal(["a.md", "sub/b.md"], found);
    }

    [Fact]
    public async Task Following_links_never_enters_cycles_or_leaves_the_root()
    {
        using var dir = new TempDirectory();
        using var outside = new TempDirectory();
        outside.Write("secret.md", "outside the workspace");
        dir.Write("a.md", "x");
        dir.Write("sub/b.md", "x");
        var madeLoop = TryCreateDirectoryLink(dir.Combine("sub/loop"), dir.Path, output);
        var madeOut = TryCreateDirectoryLink(dir.Combine("escape"), outside.Path, output);
        if (!madeLoop || !madeOut)
        {
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        var found = await ScanRelative(dir.Path, new WorkspaceScanOptions { FollowDirectoryLinks = true });
        stopwatch.Stop();

        Assert.Equal(["a.md", "sub/b.md"], found);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task A_link_to_another_folder_inside_the_root_is_followed_only_when_enabled()
    {
        using var dir = new TempDirectory();
        dir.Write("real/note.md", "x");
        Directory.CreateDirectory(dir.Combine("other"));
        if (!TryCreateDirectoryLink(dir.Combine("other/alias"), dir.Combine("real"), output))
        {
            return;
        }

        var withoutFollow = await ScanRelative(dir.Path);
        var follow = await new WorkspaceScanner(new WorkspaceScanOptions { FollowDirectoryLinks = true }).ScanAsync(dir.Path);

        Assert.Equal(["real/note.md"], withoutFollow);
        Assert.Contains(follow.Files, f => f.RelativePath == "real/note.md");
        Assert.True(follow.Files.Count <= 2);
    }

    [Fact]
    public async Task Case_insensitive_comparison_applies_on_windows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var dir = new TempDirectory();
        dir.Write(".ternignore", "NOTES/\n");
        dir.Write("notes/a.md", "x");
        dir.Write("b.md", "x");

        Assert.Equal(["b.md"], await ScanRelative(dir.Path));
    }

    // Tries a symlink, then a junction. Windows acceptance fails explicitly if neither can be exercised.
    internal static bool TryCreateDirectoryLink(string link, string target, ITestOutputHelper output)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (OperatingSystem.IsWindows())
            {
                var info = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using var process = Process.Start(info)!;
                process.WaitForExit();
                if (process.ExitCode == 0 && Directory.Exists(link))
                {
                    return true;
                }
            }

            if (OperatingSystem.IsWindows())
            {
                throw new Xunit.Sdk.XunitException($"UNMET acceptance: the environment refused both symlink and junction creation, so directory-link safety was not exercised. {ex.GetType().Name}: {ex.Message}");
            }
            output.WriteLine("Not applicable to this Windows release: directory links could not be created on this platform. " + ex.Message);
            return false;
        }
    }
}
