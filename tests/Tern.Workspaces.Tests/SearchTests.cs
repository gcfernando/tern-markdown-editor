using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Tern.Search;
using Tern.Workspaces;
using Xunit.Abstractions;

namespace Tern.Workspaces.Tests;

public sealed class SearchTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempDirectory _root = new();
    private readonly TempDirectory _cache = new();
    private readonly List<IDisposable> _disposables = [];

    public void Dispose()
    {
        foreach (var item in _disposables)
        {
            item.Dispose();
        }

        _root.Dispose();
        _cache.Dispose();
    }

    private string DbPath => _cache.Combine("index.db");

    [Fact]
    public async Task Reconciliation_batches_metadata_refreshes_with_content_replacements_without_duplicate_search_rows()
    {
        var (index, indexer) = Create();
        indexer.ContentStamp = _ => null;
        for (var i = 0; i < 250; i++) _root.Write($"note{i}.md", $"# Note {i}\n\noriginal marker{i}\n");
        await indexer.IndexWorkspaceAsync();
        var before = index.GetAllStamps();
        for (var i = 0; i < 250; i++)
            File.SetLastWriteTimeUtc(_root.Combine($"note{i}.md"), new DateTime(before[$"note{i}.md"].MtimeTicks, DateTimeKind.Utc).AddMinutes(1));
        _root.Write("note123.md", "# Replaced\n\nreplacement marker123\n");

        var summary = await indexer.IndexWorkspaceAsync();

        Assert.Equal(1, summary.Indexed);
        Assert.Equal(249, summary.Unchanged);
        Assert.Equal(0, summary.Failed);
        Assert.Equal(250, index.DocumentCount);
        var after = index.GetAllStamps();
        for (var i = 0; i < 250; i++)
            Assert.Equal(File.GetLastWriteTimeUtc(_root.Combine($"note{i}.md")).Ticks, after[$"note{i}.md"].MtimeTicks);
        var search = indexer.CreateSearchService();
        Assert.Single(search.Query("replacement").Hits);
        Assert.Single(search.Query("marker123").Hits);
        Assert.DoesNotContain(search.Query("original", new SearchOptions(300)).Hits, hit => hit.RelativePath == "note123.md");
        Assert.Equal(0, (await indexer.IndexWorkspaceAsync()).Indexed);
    }

    [Fact]
    public async Task Path_prefix_limits_disk_and_unsaved_results_to_one_folder()
    {
        var (_, indexer) = Create();
        _root.Write("plans/launch.md", "launch date decision");
        _root.Write("plansmore/other.md", "launch date decision");
        var inside = _root.Write("plans/open.md", "saved");
        await indexer.IndexWorkspaceAsync();
        indexer.SetOverlay(inside, "launch unsaved");
        var page = indexer.CreateSearchService().Query("launch", new SearchOptions(PathPrefix: "plans"));
        Assert.Null(page.Error);
        Assert.Equal(["plans/launch.md", "plans/open.md"], page.Hits.Select(h => h.RelativePath.Replace('\\', '/')).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Failed_disk_search_preserves_unsaved_matches_and_reports_an_index_error()
    {
        var (index, indexer) = Create();
        var path = _root.Write("open.md", "saved text");
        await indexer.IndexWorkspaceAsync();
        indexer.SetOverlay(path, "unsaved match");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = index.DatabasePath, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE fts";
            command.ExecuteNonQuery();
        }
        var page = indexer.CreateSearchService().Query("unsaved");
        Assert.NotNull(page.Error);
        Assert.Contains("Reset Tern", page.Error);
        Assert.True(Assert.Single(page.Hits).FromUnsavedBuffer);
    }

    [Fact]
    public async Task Canceling_an_active_sqlite_read_interrupts_it_and_the_reader_can_be_reused()
    {
        var (index, _) = Create();
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = Task.Run(() => index.Read(connection =>
        {
            connection.CreateFunction<long, long>("tern_test_started", value =>
            {
                started.TrySetResult();
                return value;
            });
            using var command = connection.CreateCommand();
            command.CommandText = "WITH RECURSIVE seq(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM seq WHERE x < 1000000000) SELECT sum(tern_test_started(x)) FROM seq";
            return command.ExecuteScalar();
        }, cancellation.Token));

        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await work.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(0, index.DocumentCount);
    }

    [Fact]
    public async Task Cancellation_before_a_statement_starts_also_interrupts_the_subsequent_sqlite_work()
    {
        var (index, _) = Create();
        using var cancellation = new CancellationTokenSource();
        using var proceed = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = Task.Run(() => index.Read(connection =>
        {
            entered.TrySetResult();
            proceed.Wait();
            using var command = connection.CreateCommand();
            command.CommandText = "WITH RECURSIVE seq(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM seq WHERE x < 1000000000) SELECT sum(x) FROM seq";
            return command.ExecuteScalar();
        }, cancellation.Token));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            proceed.Set();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await work.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(0, index.DocumentCount);
        }
        finally { proceed.Set(); }
    }

    [Fact]
    public void Batched_body_reads_preserve_each_result_snippet_across_batch_boundaries()
    {
        var (index, _) = Create();
        var documents = Enumerable.Range(0, 251).Select(i => new IndexedDocument(
            $"n{i:000}.md",
            new ExtractedDocument($"Note {i:000}", [], [], $"shared marker{i:000}", 2),
            new IndexStamp(0, 0, "test")));
        index.Apply(documents, []);

        var page = new SearchService(index).Query("shared", new SearchOptions(251));
        Assert.Null(page.Error);
        Assert.Equal(251, page.Hits.Count);
        Assert.All(page.Hits, hit =>
        {
            var number = Path.GetFileNameWithoutExtension(hit.RelativePath)[1..];
            Assert.Contains("marker" + number, hit.Snippet);
            Assert.NotEmpty(hit.Highlights);
        });
    }

    private (SearchIndex Index, WorkspaceIndexer Indexer) Create()
    {
        var index = SearchIndex.Open(DbPath, _root.Path);
        var indexer = new WorkspaceIndexer(_root.Path, index);
        _disposables.Add(indexer);
        _disposables.Add(index);
        return (index, indexer);
    }

    [Fact]
    public async Task More_than_a_thousand_unsaved_buffers_still_hide_disk_content_and_paginate()
    {
        var (_, indexer) = Create();
        for (var i = 0; i < 1001; i++)
        {
            _root.Write($"n{i:D4}.md", "obsolete shared");
        }
        _root.Write("visible.md", "obsolete visible");
        await indexer.IndexWorkspaceAsync();
        for (var i = 0; i < 1001; i++)
        {
            indexer.SetOverlay(_root.Combine($"n{i:D4}.md"), "current shared");
        }
        var search = indexer.CreateSearchService();
        Assert.Equal("visible.md", Assert.Single(search.Query("obsolete").Hits).RelativePath);
        var hits = search.QueryAll("shared", pageSize: 200).ToList();
        Assert.Equal(1001, hits.Count);
        Assert.Equal(1001, hits.Select(h => h.Path).Distinct().Count());
        Assert.All(hits, h => Assert.True(h.FromUnsavedBuffer));
    }

    [Fact]
    public void Fts5_is_available_in_the_bundled_sqlite()
    {
        SearchIndex.EnsureFtsAvailable();
    }

    [Fact]
    public async Task Indexes_a_workspace_and_finds_documents_by_body_title_tag_and_path()
    {
        _root.Write("guide/intro.md", "---\ntitle: Getting Started\ntags: [setup, basics]\n---\n\n# Welcome\n\nInstall the toolchain first.\n");
        _root.Write("notes/ideas.md", "# Ideas\n\nA note about #gardening and compost.\n\n```csharp\nvar zebra = 1;\n```\n");
        var (_, indexer) = Create();

        var summary = await indexer.IndexWorkspaceAsync();
        var search = indexer.CreateSearchService();

        Assert.Equal(2, summary.Indexed);
        Assert.Equal("guide/intro.md", Assert.Single(search.Query("toolchain").Hits).RelativePath);
        Assert.Equal("Getting Started", search.Query("toolchain").Hits[0].Title);
        Assert.Equal("guide/intro.md", Assert.Single(search.Query("title:getting").Hits).RelativePath);
        Assert.Equal("guide/intro.md", Assert.Single(search.Query("tag:setup").Hits).RelativePath);
        Assert.Equal("notes/ideas.md", Assert.Single(search.Query("tag:gardening").Hits).RelativePath);
        Assert.Equal("notes/ideas.md", Assert.Single(search.Query("path:notes").Hits).RelativePath);
        Assert.Equal("notes/ideas.md", Assert.Single(search.Query("zebra").Hits).RelativePath);
    }

    [Fact]
    public async Task Canceled_reconciliation_keeps_completed_documents_without_flushing_pending_removals()
    {
        var old = _root.Write("old.md", "oldtext");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        File.Delete(old);
        _root.Write("new.md", "newtext");
        var snapshot = await new WorkspaceScanner().ScanAsync(_root.Path);
        using var cancellation = new CancellationTokenSource();
        var progress = new SyncProgress<IndexProgress>(p =>
        {
            if (p.Processed > 0) cancellation.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => indexer.IndexSnapshotAsync(snapshot, progress, cancellation.Token));
        var stamps = index.GetAllStamps();
        Assert.Contains("old.md", stamps.Keys);
        Assert.Contains("new.md", stamps.Keys);

        await indexer.IndexSnapshotAsync(snapshot);
        stamps = index.GetAllStamps();
        Assert.DoesNotContain("old.md", stamps.Keys);
        Assert.Contains("new.md", stamps.Keys);
    }

    [Fact]
    public async Task Partial_snapshot_does_not_remove_unvisited_documents_from_the_index()
    {
        _root.Write("keep.md", "preserved partialscan");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var partial = await new WorkspaceScanner(new WorkspaceScanOptions { MaxEntries = 0 }).ScanAsync(_root.Path);

        var summary = await indexer.IndexSnapshotAsync(partial);

        Assert.False(summary.IsComplete);
        Assert.Single(indexer.CreateSearchService().Query("partialscan").Hits);
    }

    [Fact]
    public async Task Rebuild_rejects_an_incomplete_scan_before_discarding_cached_results()
    {
        _root.Write("keep.md", "preserved rebuildword");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var partial = await new WorkspaceScanner(new WorkspaceScanOptions { MaxEntries = 0 }).ScanAsync(_root.Path);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => indexer.RebuildAsync(partial));

        Assert.Contains("incomplete", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, index.DocumentCount);
        Assert.Single(indexer.CreateSearchService().Query("rebuildword").Hits);
    }

    [Fact]
    public async Task Rebuild_rejects_unreadable_ignore_rules_before_discarding_cached_results()
    {
        _root.Write("keep.md", "preserved rebuildword");
        var ignore = _root.Write(WorkspaceScanOptions.IgnoreFileName, "# no exclusions\n");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        using var locked = new FileStream(ignore, FileMode.Open, FileAccess.Read, FileShare.None);
        var unreadable = await new WorkspaceScanner().ScanAsync(_root.Path);
        Assert.Contains(unreadable.Warnings, warning => warning.Kind == ScanWarningKind.IgnorePolicyUnavailable);

        await Assert.ThrowsAnyAsync<IOException>(() => indexer.RebuildAsync(unreadable));

        Assert.Equal(1, index.DocumentCount);
        Assert.Single(indexer.CreateSearchService().Query("rebuildword").Hits);
    }

    [Fact]
    public async Task Rebuild_rejects_a_snapshot_when_exclusions_changed_since_it_was_scanned()
    {
        _root.Write("keep.md", "preserved rebuildword");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var snapshot = await new WorkspaceScanner().ScanAsync(_root.Path);
        _root.Write(WorkspaceScanOptions.IgnoreFileName, "keep.md\n");

        var error = await Assert.ThrowsAnyAsync<IOException>(() => indexer.RebuildAsync(snapshot));

        Assert.Contains("exclusions", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, index.DocumentCount);
        Assert.Single(indexer.CreateSearchService().Query("rebuildword").Hits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Canceled_rebuild_keeps_the_previous_search_index(bool privateIndex)
    {
        var path = _root.Write("note.md", "# Previous cachedbefore");
        using var index = privateIndex ? SearchIndex.OpenInMemory(_root.Path) : SearchIndex.Open(DbPath, _root.Path);
        using var indexer = new WorkspaceIndexer(_root.Path, index);
        await indexer.IndexWorkspaceAsync();
        await File.WriteAllTextAsync(path, "# Changed cachedafter");
        var snapshot = await new WorkspaceScanner().ScanAsync(_root.Path);
        using var cancellation = new CancellationTokenSource();
        var progress = new SyncProgress<IndexProgress>(p =>
        {
            if (p.Processed > 0) cancellation.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => indexer.RebuildAsync(snapshot, progress, cancellation.Token));

        Assert.Single(indexer.CreateSearchService().Query("cachedbefore").Hits);
        Assert.Empty(indexer.CreateSearchService().Query("cachedafter").Hits);
        Assert.Equal("# Changed cachedafter", await File.ReadAllTextAsync(path));
        Assert.Empty(Directory.EnumerateFiles(_cache.Path, "index.db.rebuild-*"));
    }

    [Fact]
    public async Task Incomplete_rebuild_keeps_the_previous_search_index()
    {
        var path = _root.Write("note.md", "# Previous cachedbefore");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var snapshot = await new WorkspaceScanner().ScanAsync(_root.Path);

        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var summary = await indexer.RebuildAsync(snapshot);
            Assert.Equal(1, summary.Failed);
            Assert.False(summary.WasPublished);
        }

        Assert.Equal(1, index.DocumentCount);
        Assert.Single(indexer.CreateSearchService().Query("cachedbefore").Hits);
        Assert.Empty(Directory.EnumerateFiles(_cache.Path, "index.db.rebuild-*"));
    }

    [Fact]
    public async Task Rebuild_rechecks_exclusions_before_publishing_its_results()
    {
        _root.Write("note.md", "# Previous cachedbefore");
        var ignore = _root.Write(WorkspaceScanOptions.IgnoreFileName, "# no exclusions\n");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var snapshot = await new WorkspaceScanner().ScanAsync(_root.Path);
        var changed = 0;
        var progress = new SyncProgress<IndexProgress>(p =>
        {
            if (p.Processed > 0 && Interlocked.Exchange(ref changed, 1) == 0)
                File.WriteAllText(ignore, "note.md\n");
        });

        await Assert.ThrowsAsync<WorkspacePolicyChangedException>(() => indexer.RebuildAsync(snapshot, progress));

        Assert.Equal(1, index.DocumentCount);
        Assert.Single(indexer.CreateSearchService().Query("cachedbefore").Hits);
        Assert.Empty(Directory.EnumerateFiles(_cache.Path, "index.db.rebuild-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Successful_rebuild_replaces_a_damaged_index_and_keeps_unsaved_overlays(bool privateIndex)
    {
        var path = _root.Write("note.md", "# Saved rebuildingword");
        using var index = privateIndex ? SearchIndex.OpenInMemory(_root.Path) : SearchIndex.Open(DbPath, _root.Path);
        using var indexer = new WorkspaceIndexer(_root.Path, index);
        await indexer.IndexWorkspaceAsync();
        indexer.SetOverlay(path, "# Unsaved overlayword");
        index.Read(connection =>
        {
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE fts";
            command.ExecuteNonQuery();
            return 0;
        });
        var snapshot = await new WorkspaceScanner().ScanAsync(_root.Path);

        var summary = await indexer.RebuildAsync(snapshot);

        Assert.Equal(0, summary.Failed);
        Assert.True(summary.WasPublished);
        Assert.True(summary.IndexWasRecreated);
        Assert.Null(indexer.CreateSearchService().Query("overlayword").Error);
        Assert.True(Assert.Single(indexer.CreateSearchService().Query("overlayword").Hits).FromUnsavedBuffer);
        indexer.ClearOverlay(path);
        Assert.Single(indexer.CreateSearchService().Query("rebuildingword").Hits);
        Assert.Empty(Directory.EnumerateFiles(_cache.Path, "index.db.rebuild-*"));
    }

    [Fact]
    public async Task Rebuild_keeps_the_old_index_searchable_until_the_complete_replacement_is_published()
    {
        var path = _root.Write("note.md", "# Previous cachedbefore");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var search = indexer.CreateSearchService();
        var oldPage = search.Query("cachedbefore");
        Assert.Single(oldPage.Hits);
        await File.WriteAllTextAsync(path, "# Changed cachedafter");
        var snapshot = await new WorkspaceScanner().ScanAsync(_root.Path);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        indexer.BeforeContentRead = _ =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Rebuild read was not released.");
        };
        var rebuilding = indexer.RebuildAsync(snapshot);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Single(search.Query("cachedbefore").Hits);
            Assert.Empty(search.Query("cachedafter").Hits);
        }
        finally { release.Set(); }

        var summary = await rebuilding.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(summary.WasPublished);
        Assert.Empty(search.Query("cachedbefore").Hits);
        var newPage = search.Query("cachedafter");
        Assert.Single(newPage.Hits);
        Assert.NotEqual(oldPage.Revision, newPage.Revision);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Interrupted_sqlite_backup_rolls_back_the_previous_index(bool privateIndex, bool cancel)
    {
        var path = _root.Write("note.md", "# Previous cachedbefore");
        using var index = privateIndex ? SearchIndex.OpenInMemory(_root.Path) : SearchIndex.Open(DbPath, _root.Path);
        using var indexer = new WorkspaceIndexer(_root.Path, index);
        await indexer.IndexWorkspaceAsync();
        await File.WriteAllTextAsync(path, "# New uniquebackupword\n" +
            string.Join(' ', Enumerable.Range(0, 80_000).Select(i => $"distinct{i:D6}")));
        var snapshot = await new WorkspaceScanner().ScanAsync(_root.Path);
        using var cancellation = new CancellationTokenSource();
        var steps = 0;
        index.RebuildBackupStepCompleted = remaining =>
        {
            Assert.True(remaining > 0);
            steps++;
            if (cancel) cancellation.Cancel();
            else throw new IOException("Synthetic backup interruption");
        };

        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => indexer.RebuildAsync(snapshot, cancellationToken: cancellation.Token));
        else
            await Assert.ThrowsAsync<IOException>(() => indexer.RebuildAsync(snapshot));

        Assert.Equal(1, steps);
        Assert.Single(indexer.CreateSearchService().Query("cachedbefore").Hits);
        Assert.Empty(indexer.CreateSearchService().Query("uniquebackupword").Hits);
        Assert.Empty(Directory.EnumerateFiles(_cache.Path, "index.db.rebuild-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rebuild_rejects_exclusions_changed_during_backup_and_keeps_the_previous_index(bool privateIndex)
    {
        var path = _root.Write("note.md", "# Previous cachedbefore");
        var ignore = _root.Write(WorkspaceScanOptions.IgnoreFileName, "# no exclusions\n");
        using var index = privateIndex ? SearchIndex.OpenInMemory(_root.Path) : SearchIndex.Open(DbPath, _root.Path);
        using var indexer = new WorkspaceIndexer(_root.Path, index);
        await indexer.IndexWorkspaceAsync();
        await File.WriteAllTextAsync(path, "# New uniquebackupword\n" +
            string.Join(' ', Enumerable.Range(0, 80_000).Select(i => $"distinct{i:D6}")));
        var snapshot = await new WorkspaceScanner().ScanAsync(_root.Path);
        var changed = false;
        index.RebuildBackupStepCompleted = remaining =>
        {
            Assert.True(remaining > 0);
            if (changed) return;
            changed = true;
            File.WriteAllText(ignore, "note.md\n");
        };

        await Assert.ThrowsAsync<WorkspacePolicyChangedException>(() => indexer.RebuildAsync(snapshot));

        Assert.True(changed);
        Assert.Single(indexer.CreateSearchService().Query("cachedbefore").Hits);
        Assert.Empty(indexer.CreateSearchService().Query("uniquebackupword").Hits);
        Assert.Empty(Directory.EnumerateFiles(_cache.Path, "index.db.rebuild-*"));
    }

    [Fact]
    public async Task Busy_destination_keeps_the_old_index_and_can_be_rebuilt_after_the_lock_is_released()
    {
        var path = _root.Write("note.md", "# Previous cachedbefore");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        await File.WriteAllTextAsync(path, "# Changed cachedafter");
        var snapshot = await new WorkspaceScanner().ScanAsync(_root.Path);
        using var blocking = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString());
        blocking.Open();
        using var command = blocking.CreateCommand();
        command.CommandText = "BEGIN IMMEDIATE";
        command.ExecuteNonQuery();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var rebuild = indexer.RebuildAsync(snapshot, cancellationToken: cancellation.Token);
        try
        {
            var failure = await Assert.ThrowsAsync<SqliteException>(() => rebuild.WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.Equal(SQLitePCL.raw.SQLITE_BUSY, failure.SqliteErrorCode);
            Assert.Single(indexer.CreateSearchService().Query("cachedbefore").Hits);
            Assert.Empty(indexer.CreateSearchService().Query("cachedafter").Hits);
        }
        finally
        {
            command.CommandText = "ROLLBACK";
            command.ExecuteNonQuery();
            try { await rebuild.WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (Exception ex) when (ex is SqliteException or OperationCanceledException) { }
        }

        var summary = await indexer.RebuildAsync(snapshot);
        Assert.True(summary.WasPublished);
        Assert.Single(indexer.CreateSearchService().Query("cachedafter").Hits);
        Assert.Empty(Directory.EnumerateFiles(_cache.Path, "index.db.rebuild-*"));
    }

    [Fact]
    public async Task Full_destination_keeps_the_old_index_and_notes_until_a_rebuild_can_succeed()
    {
        var path = _root.Write("note.md", "# Previous cachedbefore");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var updated = "# New uniquebackupword\n" +
            string.Join(' ', Enumerable.Range(0, 80_000).Select(i => $"distinct{i:D6}"));
        await File.WriteAllTextAsync(path, updated);
        var snapshot = await new WorkspaceScanner().ScanAsync(_root.Path);
        var field = typeof(SearchIndex).GetField("_writer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        var writer = Assert.IsType<SqliteConnection>(field!.GetValue(index));
        using var command = writer.CreateCommand();
        command.CommandText = "PRAGMA max_page_count";
        var previousLimit = Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        command.CommandText = "PRAGMA page_count";
        var pages = Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        command.CommandText = $"PRAGMA max_page_count = {pages}";
        Assert.Equal(pages, Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture));
        try
        {
            var failure = await Assert.ThrowsAsync<SqliteException>(() => indexer.RebuildAsync(snapshot));
            Assert.Equal(SQLitePCL.raw.SQLITE_FULL, failure.SqliteErrorCode);
            Assert.Single(indexer.CreateSearchService().Query("cachedbefore").Hits);
            Assert.Empty(indexer.CreateSearchService().Query("uniquebackupword").Hits);
            Assert.Equal(updated, await File.ReadAllTextAsync(path));
        }
        finally
        {
            command.CommandText = $"PRAGMA max_page_count = {previousLimit}";
            command.ExecuteScalar();
        }

        var summary = await indexer.RebuildAsync(snapshot);
        Assert.True(summary.WasPublished);
        Assert.Single(indexer.CreateSearchService().Query("uniquebackupword").Hits);
        Assert.Empty(Directory.EnumerateFiles(_cache.Path, "index.db.rebuild-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancellation_after_backup_commit_reports_the_published_index(bool privateIndex)
    {
        var path = _root.Write("note.md", "# Previous cachedbefore");
        using var index = privateIndex ? SearchIndex.OpenInMemory(_root.Path) : SearchIndex.Open(DbPath, _root.Path);
        using var indexer = new WorkspaceIndexer(_root.Path, index);
        await indexer.IndexWorkspaceAsync();
        await File.WriteAllTextAsync(path, "# Changed cachedafter");
        var snapshot = await new WorkspaceScanner().ScanAsync(_root.Path);
        using var cancellation = new CancellationTokenSource();
        index.RebuildBackupCommitted = cancellation.Cancel;

        var summary = await indexer.RebuildAsync(snapshot, cancellationToken: cancellation.Token);

        Assert.True(cancellation.IsCancellationRequested);
        Assert.True(summary.WasPublished);
        Assert.Empty(indexer.CreateSearchService().Query("cachedbefore").Hits);
        Assert.Single(indexer.CreateSearchService().Query("cachedafter").Hits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rebuild_detects_policy_changes_that_happen_at_the_backup_commit(bool privateIndex)
    {
        var path = _root.Write("note.md", "# Previous cachedbefore");
        var ignore = _root.Write(WorkspaceScanOptions.IgnoreFileName, "# no exclusions\n");
        using var index = privateIndex ? SearchIndex.OpenInMemory(_root.Path) : SearchIndex.Open(DbPath, _root.Path);
        using var indexer = new WorkspaceIndexer(_root.Path, index);
        await indexer.IndexWorkspaceAsync();
        await File.WriteAllTextAsync(path, "# Changed cachedafter");
        var snapshot = await new WorkspaceScanner().ScanAsync(_root.Path);
        index.RebuildBackupCommitted = () => File.WriteAllText(ignore, "note.md\n");

        await Assert.ThrowsAsync<WorkspacePolicyChangedException>(() => indexer.RebuildAsync(snapshot));

        Assert.True(index.WasRecreated);
        Assert.Single(indexer.CreateSearchService().Query("cachedafter").Hits);
        Assert.Empty(Directory.EnumerateFiles(_cache.Path, "index.db.rebuild-*"));
    }

    [Fact]
    public async Task Opening_an_index_cleans_abandoned_rebuild_files_without_touching_other_files()
    {
        _root.Write("note.md", "# retained searchword");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var candidate = index.CreateRebuildCandidate();
        var abandoned = candidate.DatabasePath;
        candidate.Dispose();
        await File.WriteAllTextAsync(abandoned + "-journal", "abandoned journal");
        var sidecarOnly = DbPath + ".rebuild-" + Guid.NewGuid().ToString("N") + "-wal";
        await File.WriteAllTextAsync(sidecarOnly, "abandoned WAL");
        var unrelated = DbPath + ".rebuild-not-a-candidate";
        var unknownSuffix = DbPath + ".rebuild-" + Guid.NewGuid().ToString("N") + ".txt";
        await File.WriteAllTextAsync(unrelated, "keep");
        await File.WriteAllTextAsync(unknownSuffix, "keep");

        using var reopened = SearchIndex.Open(DbPath, _root.Path);

        Assert.False(File.Exists(abandoned));
        Assert.False(File.Exists(abandoned + "-journal"));
        Assert.False(File.Exists(sidecarOnly));
        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(unknownSuffix));
        Assert.Single(new SearchService(reopened).Query("searchword").Hits);
    }

    [Fact]
    public void Opening_an_index_does_not_remove_a_live_rebuild_candidate()
    {
        var (index, _) = Create();
        var candidate = index.CreateRebuildCandidate();
        try
        {
            using var reopened = SearchIndex.Open(DbPath, _root.Path);
            Assert.True(File.Exists(candidate.DatabasePath));
            Assert.Equal(0, candidate.DocumentCount);
            Assert.Contains(reopened.RebuildCleanupWarnings, warning =>
                warning.Contains("temporary search index", StringComparison.OrdinalIgnoreCase));
        }
        finally { candidate.DisposeRebuildCandidate(); }
    }

    [Fact]
    public async Task Partial_snapshot_removes_explicit_exclusions_but_keeps_other_unvisited_documents()
    {
        _root.Write("private.md", "secretpolicyword");
        _root.Write("keep.md", "retainedpolicyword");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        _root.Write(WorkspaceScanOptions.IgnoreFileName, "private.md\n");
        indexer.RefreshPolicy();
        var partial = await new WorkspaceScanner(new WorkspaceScanOptions { MaxEntries = 0 }).ScanAsync(_root.Path);
        Assert.False(partial.IsComplete);
        Assert.Empty(partial.Files);

        var summary = await indexer.IndexSnapshotAsync(partial);

        Assert.Equal(1, summary.Removed);
        Assert.Empty(indexer.CreateSearchService().Query("secretpolicyword").Hits);
        Assert.Single(indexer.CreateSearchService().Query("retainedpolicyword").Hits);
    }

    [Fact]
    public async Task Analysis_budget_releases_weight_and_cancels_waiters()
    {
        using var owner = await WorkspaceAnalysisBudget.AcquireAsync(WorkspaceAnalysisBudget.CapacityBytes, CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var waiting = WorkspaceAnalysisBudget.AcquireAsync(1024 * 1024, cancellation.Token).AsTask();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        owner.Dispose();
        using var next = await WorkspaceAnalysisBudget.AcquireAsync(WorkspaceAnalysisBudget.CapacityBytes, CancellationToken.None);
        Assert.InRange(WorkspaceAnalysisBudget.ReservedBytes, 0, WorkspaceAnalysisBudget.CapacityBytes);
        Assert.InRange(WorkspaceAnalysisBudget.PeakReservedBytes, 0, WorkspaceAnalysisBudget.CapacityBytes);
        Assert.InRange(WorkspaceAnalysisBudget.ActiveWorkers, 0, WorkspaceAnalysisBudget.WorkerCapacity);
        Assert.InRange(WorkspaceAnalysisBudget.PeakWorkers, 0, WorkspaceAnalysisBudget.WorkerCapacity);
    }

    [Fact]
    public async Task Small_reservations_can_finish_while_a_full_budget_request_waits()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var held = await WorkspaceAnalysisBudget.AcquireAsync(1024 * 1024, cancellation.Token);
        var large = WorkspaceAnalysisBudget.AcquireAsync(WorkspaceAnalysisBudget.CapacityBytes, cancellation.Token).AsTask();
        try
        {
            Assert.False(large.IsCompleted);
            using (var small = await WorkspaceAnalysisBudget.AcquireAsync(1024 * 1024, cancellation.Token))
                Assert.False(large.IsCompleted);
            held.Dispose();
            using var full = await large;
        }
        finally
        {
            cancellation.Cancel();
            try { (await large).Dispose(); }
            catch (OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task Indexing_releases_a_small_batch_before_waiting_for_a_full_budget_document()
    {
        _root.Write("a.md", "small shared");
        var largePath = _root.Combine("b.md");
        using (var stream = File.Create(largePath)) stream.SetLength(33L * 1024 * 1024);
        var (index, indexer) = Create();
        var info = new FileInfo(largePath);
        var version = Tern.Filesystem.FileIdentity.TryGetContentStamp(largePath);
        index.Apply([new IndexedDocument("b.md", new ExtractedDocument("Cached large", [], [], "", 0),
            new IndexStamp(info.LastWriteTimeUtc.Ticks, info.Length, "cached", version))], []);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        var summary = await indexer.IndexWorkspaceAsync(cancellationToken: cancellation.Token);

        Assert.Equal(version is null ? 2 : 1, summary.Indexed);
        Assert.Equal(version is null ? 0 : 1, summary.Unchanged);
        Assert.Equal("a.md", Assert.Single(indexer.CreateSearchService().Query("shared").Hits).RelativePath);
    }

    [Fact]
    public async Task Shared_reads_single_flight_and_invalidate_a_replaced_equal_length_file()
    {
        var path = _root.Write("shared.md", "old text");
        var shared = new SharedFileReads();
        var reads = 0;
        byte[]? ReadCurrent()
        {
            Interlocked.Increment(ref reads);
            return File.ReadAllBytes(path);
        }

        var first = await Task.Run(() => shared.Read(path, ReadCurrent));
        var second = await Task.Run(() => shared.Read(path, ReadCurrent));
        Assert.Equal("old text", System.Text.Encoding.UTF8.GetString(first!));
        Assert.Equal("old text", System.Text.Encoding.UTF8.GetString(second!));
        Assert.Equal(OperatingSystem.IsWindows() ? 1 : 2, reads);

        File.WriteAllText(path, "new text");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        var replacement = await Task.Run(() => shared.Read(path, ReadCurrent));
        var replacementPeer = await Task.Run(() => shared.Read(path, ReadCurrent));
        Assert.Equal("new text", System.Text.Encoding.UTF8.GetString(replacement!));
        Assert.Equal("new text", System.Text.Encoding.UTF8.GetString(replacementPeer!));
        Assert.Equal(OperatingSystem.IsWindows() ? 2 : 4, reads);
    }

    [Fact]
    public void Shared_read_discards_a_payload_changed_while_the_reader_was_active()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = _root.Write("unstable.md", "old text");
        Assert.NotNull(Tern.Filesystem.FileIdentity.TryGetContentStamp(path));
        var shared = new SharedFileReads();
        var unstable = shared.Read(path, () =>
        {
            var oldBytes = File.ReadAllBytes(path);
            var replacement = _root.Combine("unstable.new");
            File.WriteAllText(replacement, "new text");
            File.Move(replacement, path, overwrite: true);
            return oldBytes;
        });

        Assert.Null(unstable);
        Assert.Equal(0, shared.HeldBytes);
        Assert.Equal("new text", System.Text.Encoding.UTF8.GetString(shared.Read(path, () => File.ReadAllBytes(path))!));
    }

    [Fact]
    public void Shared_read_does_not_expose_cached_bytes_to_the_first_consumer()
    {
        var path = _root.Write("immutable.md", "original");
        var shared = new SharedFileReads();
        var first = shared.Read(path, () => File.ReadAllBytes(path))!;
        first[0] = (byte)'X';

        var second = shared.Read(path, () => File.ReadAllBytes(path));

        Assert.Equal("original", System.Text.Encoding.UTF8.GetString(second!));
    }

    [Fact]
    public async Task Simultaneous_shared_reads_use_one_verified_disk_read()
    {
        var path = _root.Write("concurrent.md", "shared content");
        var stamp = new Tern.Filesystem.FileContentStamp(1, 1, 1, 14, 1);
        var shared = new SharedFileReads(1024, _ => stamp);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var reads = 0;
        byte[] Read()
        {
            Interlocked.Increment(ref reads);
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("The read was not released.");
            return File.ReadAllBytes(path);
        }

        var first = Task.Run(() => shared.Read(path, Read));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var second = Task.Run(() =>
            {
                secondStarted.TrySetResult();
                return shared.Read(path, Read);
            });
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            release.Set();
            var results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.All(results, result => Assert.Equal("shared content", System.Text.Encoding.UTF8.GetString(result!)));
            Assert.Equal(1, reads);
            Assert.Equal(0, shared.HeldBytes);
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task A_shared_read_waiter_can_cancel_without_waiting_for_the_active_reader()
    {
        var path = _root.Write("waiting.md", "shared content");
        var stamp = new Tern.Filesystem.FileContentStamp(1, 1, 1, 14, 1);
        var shared = new SharedFileReads(1024, _ => stamp);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        var first = Task.Run(() => shared.Read(path, () =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("The read was not released.");
            return File.ReadAllBytes(path);
        }));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var second = Task.Run(() =>
            {
                waiting.TrySetResult();
                return shared.Read(path, () => File.ReadAllBytes(path), cancellation.Token);
            });
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await second.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(first.IsCompleted);
        }
        finally
        {
            release.Set();
            await first.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public void Shared_read_releases_held_bytes_when_a_content_stamp_becomes_unavailable()
    {
        var path = _root.Write("writer.md", "old text");
        var stamp = new Tern.Filesystem.FileContentStamp(1, 1, 1, 8, 1);
        var available = true;
        var shared = new SharedFileReads(1024, _ => available ? stamp : null);
        shared.Read(path, () => File.ReadAllBytes(path));
        Assert.Equal(8, shared.HeldBytes);
        available = false;

        var independent = shared.Read(path, () => "independent"u8.ToArray());

        Assert.Equal("independent", System.Text.Encoding.UTF8.GetString(independent!));
        Assert.Equal(0, shared.HeldBytes);
    }

    [Fact]
    public async Task Concurrent_shared_reads_never_exceed_the_held_byte_limit()
    {
        const int workers = 8;
        const int limit = 16;
        var paths = new List<string>();
        var stripes = new HashSet<int>();
        for (var i = 0; paths.Count < workers; i++)
        {
            var path = _root.Combine($"bounded-{i}.md");
            var stripe = (WorkspacePaths.Comparer.GetHashCode(WorkspacePaths.Normalize(path)) & int.MaxValue) % 64;
            if (!stripes.Add(stripe)) continue;
            File.WriteAllText(path, "0123456789abcdef");
            paths.Add(path);
        }
        using var barrier = new Barrier(workers);
        var stamp = new Tern.Filesystem.FileContentStamp(1, 1, 1, 16, 1);
        var shared = new SharedFileReads(limit, _ => stamp);
        var tasks = paths.Select(path => Task.Factory.StartNew(() => shared.Read(path, () =>
        {
            if (!barrier.SignalAndWait(TimeSpan.FromSeconds(15))) throw new TimeoutException("The readers did not meet.");
            return File.ReadAllBytes(path);
        }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

        var results = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.All(results, result => Assert.Equal(16, result!.Length));
        Assert.InRange(shared.HeldBytes, 0, limit);
    }

    [Fact]
    public async Task Link_destinations_are_not_searchable_but_link_text_is()
    {
        _root.Write("a.md", "See [the manual](secret-destination.md) now.\n");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var search = indexer.CreateSearchService();

        Assert.Single(search.Query("manual").Hits);
        Assert.Empty(search.Query("secret").Hits);
    }

    [Fact]
    public async Task Snippets_carry_highlight_ranges_and_the_first_match_line()
    {
        _root.Write("a.md", "# Title\n\nfirst paragraph\n\nthe quick brown fox jumps\n");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();

        var hit = Assert.Single(indexer.CreateSearchService().Query("brown fox").Hits);

        Assert.Equal(5, hit.Line);
        Assert.Equal(["brown", "fox"], hit.Highlights.Select(h => hit.Snippet.Substring(h.Start, h.Length)).ToArray());
    }

    [Fact]
    public async Task Phrases_prefixes_and_exclusions_work()
    {
        _root.Write("a.md", "red apple pie\n");
        _root.Write("b.md", "apple red pie\n");
        _root.Write("c.md", "applesauce and pie\n");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var search = indexer.CreateSearchService();

        Assert.Equal(["a.md"], search.Query("\"red apple\"").Hits.Select(h => h.RelativePath).ToArray());
        Assert.Equal(["c.md"], search.Query("applesa*").Hits.Select(h => h.RelativePath).ToArray());
        Assert.Equal(["b.md"], search.Query("pie red -\"red apple\"").Hits.Select(h => h.RelativePath).ToArray());
        Assert.Equal(["c.md"], search.Query("pie -red").Hits.Select(h => h.RelativePath).ToArray());
    }

    [Fact]
    public async Task Title_matches_outrank_body_matches()
    {
        _root.Write("body.md", "# Something else\n\nThis document mentions kubernetes once.\n");
        _root.Write("title.md", "# Kubernetes\n\nUnrelated text here.\n");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();

        var hits = indexer.CreateSearchService().Query("kubernetes").Hits;

        Assert.Equal(["title.md", "body.md"], hits.Select(h => h.RelativePath).ToArray());
        Assert.True(hits[0].Score > hits[1].Score);
        Assert.NotEmpty(hits[0].TitleHighlights);
    }

    [Fact]
    public async Task Diacritics_and_case_are_folded()
    {
        _root.Write("a.md", "Café Résumé naïve\n");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var search = indexer.CreateSearchService();

        Assert.Single(search.Query("cafe").Hits);
        Assert.Single(search.Query("RESUME").Hits);
        Assert.Single(search.Query("naïve").Hits);
    }

    [Fact]
    public async Task Pagination_and_streaming_return_every_hit_exactly_once()
    {
        for (var i = 0; i < 25; i++)
        {
            _root.Write($"n{i:00}.md", $"common word number{i}\n");
        }

        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var search = indexer.CreateSearchService();

        var first = search.Query("common", new SearchOptions(Limit: 10));
        var last = search.Query("common", new SearchOptions(Limit: 10, Offset: 20));
        var all = search.QueryAll("common", pageSize: 7).Select(h => h.RelativePath).ToList();

        Assert.Equal(10, first.Hits.Count);
        Assert.True(first.HasMore);
        Assert.Equal(5, last.Hits.Count);
        Assert.False(last.HasMore);
        Assert.Equal(25, all.Count);
        Assert.Equal(25, all.Distinct().Count());
    }

    [Theory]
    [InlineData(39, 40, false)]
    [InlineData(40, 40, false)]
    [InlineData(41, 40, true)]
    [InlineData(49, 50, false)]
    [InlineData(50, 50, false)]
    [InlineData(51, 50, true)]
    public async Task Page_boundaries_report_remaining_results_and_reach_each_document(int count, int size, bool hasMore)
    {
        for (var i = 0; i < count; i++) _root.Write($"n{i:000}.md", "shared marker");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var search = indexer.CreateSearchService();

        var first = search.Query("shared", new SearchOptions(size));
        var all = search.QueryAll("shared", size).ToArray();

        Assert.Null(first.Error);
        Assert.False(first.ChangedDuringQuery);
        Assert.NotNull(first.Revision);
        Assert.Equal(hasMore, first.HasMore);
        Assert.Equal(Math.Min(count, size), first.Hits.Count);
        Assert.Equal(count, all.Length);
        Assert.Equal(count, all.Select(hit => hit.Path).Distinct(WorkspacePaths.Comparer).Count());
    }

    [Fact]
    public async Task Page_revisions_change_for_index_and_unsaved_overlay_mutations()
    {
        for (var i = 0; i < 5; i++) _root.Write($"n{i:00}.md", "shared marker");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var search = indexer.CreateSearchService();
        var first = search.Query("shared", new SearchOptions(2));
        var second = search.Query("shared", new SearchOptions(2, 2));
        Assert.Equal(first.Revision, second.Revision);
        Assert.False(second.ChangedDuringQuery);

        indexer.SetOverlay(_root.Combine("n00.md"), "changed unsaved");
        var overlay = search.Query("shared", new SearchOptions(2, 2));
        Assert.NotEqual(first.Revision, overlay.Revision);
        Assert.DoesNotContain(search.QueryAll("shared", 2), hit => hit.RelativePath == "n00.md");
        var restarted = search.QueryConsistentPage("shared", new SearchOptions(2, 2), first.Revision);
        Assert.True(restarted.Restarted);
        Assert.Equal(0, restarted.Offset);
        Assert.Equal(overlay.Revision, restarted.Revision);
        Assert.DoesNotContain(restarted.Hits, hit => hit.RelativePath == "n00.md");

        _root.Write("additional.md", "shared marker");
        await indexer.IndexWorkspaceAsync();
        var indexed = search.Query("shared", new SearchOptions(2));
        Assert.NotEqual(overlay.Revision, indexed.Revision);
        Assert.False(indexed.ChangedDuringQuery);
        restarted = search.QueryConsistentPage("shared", new SearchOptions(2, 2), overlay.Revision);
        Assert.True(restarted.Restarted);
        Assert.Equal(0, restarted.Offset);
        Assert.Equal(indexed.Revision, restarted.Revision);
    }

    [Fact]
    public async Task Paging_uses_the_same_path_order_as_the_in_memory_merge()
    {
        foreach (var name in new[] { "A.md", "b.md", "C.md" }) _root.Write(name, "shared marker");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var search = indexer.CreateSearchService();
        var paths = search.QueryAll("shared", 1).Select(hit => hit.RelativePath).ToArray();
        Assert.Equal(paths.OrderBy(path => path, WorkspacePaths.Comparer).ThenBy(path => path, StringComparer.Ordinal), paths);

        if (WorkspacePaths.IsCaseInsensitive)
        {
            indexer.SetOverlay(_root.Combine("A.MD"), "unsaved replacement");
            var remaining = search.QueryAll("shared", 1).Select(hit => hit.RelativePath).ToArray();
            Assert.Equal(2, remaining.Length);
            Assert.DoesNotContain(remaining, path => WorkspacePaths.Comparer.Equals(path, "A.md"));
        }
    }

    [Fact]
    public async Task Streaming_does_not_silently_mix_pages_after_content_changes_or_index_failure()
    {
        for (var i = 0; i < 4; i++) _root.Write($"n{i:00}.md", "shared marker");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var search = indexer.CreateSearchService();
        using (var stream = search.QueryAll("shared", 2).GetEnumerator())
        {
            Assert.True(stream.MoveNext());
            Assert.True(stream.MoveNext());
            indexer.SetOverlay(_root.Combine("n00.md"), "different text");
            Assert.Contains("changed", Assert.Throws<InvalidOperationException>(() => stream.MoveNext()).Message);
        }

        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = index.DatabasePath, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DROP TABLE fts";
            command.ExecuteNonQuery();
        }
        Assert.Contains("could not be read", Assert.Throws<InvalidOperationException>(() => search.QueryAll("shared").ToArray()).Message);
    }

    [Fact]
    public async Task Query_cancellation_is_honoured()
    {
        _root.Write("a.md", "word\n");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => indexer.CreateSearchService().Query("word", cancellationToken: cts.Token));
    }

    [Fact]
    public async Task Random_punctuation_queries_never_throw()
    {
        _root.Write("a.md", "# Heading\n\nsome text with words and #tag\n");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var search = indexer.CreateSearchService();
        var random = new Random(12345);
        const string alphabet = "abc \"'*-:()^{}[]\\/~!@#$%&+=<>?|,.;_ \t\n title:tag:path:NEAR AND OR NOT \u00e9\u4e2d\ud83d\ude00";

        for (var i = 0; i < 2000; i++)
        {
            var length = random.Next(0, 24);
            var query = new string(Enumerable.Range(0, length).Select(_ => alphabet[random.Next(alphabet.Length)]).ToArray());
            var exception = Record.Exception(() => search.Query(query));
            Assert.True(exception is null, $"Query '{query}' threw {exception}");
        }

        Assert.Empty(search.Query("\" OR 1=1; DROP TABLE docs; --").Hits);
        Assert.Single(search.Query("heading").Hits);
    }

    [Fact]
    public void Query_parser_produces_only_quoted_words()
    {
        var parsed = QueryParser.Parse("title:\"Hello World\" foo* -bar tag:x");

        Assert.Equal(3, parsed.Positive.Count);
        Assert.Single(parsed.Negative);
        Assert.Matches("^[\"A-Za-z0-9 *:{}()]+$|^.*$", parsed.ToMatchExpression());
        Assert.True(QueryParser.Parse("   ").IsEmpty);
        Assert.True(QueryParser.Parse(null).IsEmpty);
    }

    [Fact]
    public async Task Incremental_indexing_only_touches_changed_files_and_removes_deleted_ones()
    {
        _root.Write("keep.md", "stable content\n");
        _root.Write("edit.md", "original wording\n");
        _root.Write("gone.md", "doomed text\n");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();

        var unchanged = await indexer.IndexWorkspaceAsync();
        Assert.Equal(0, unchanged.Indexed);
        Assert.Equal(3, unchanged.Unchanged);

        _root.Write("edit.md", "replacement wording that is longer\n");
        File.Delete(_root.Combine("gone.md"));
        _root.Write("new.md", "brand new\n");
        var summary = await indexer.IndexWorkspaceAsync();
        var search = indexer.CreateSearchService();

        Assert.Equal(2, summary.Indexed);
        Assert.Equal(1, summary.Removed);
        Assert.Empty(search.Query("doomed").Hits);
        Assert.Empty(search.Query("original").Hits);
        Assert.Single(search.Query("replacement").Hits);
        Assert.Single(search.Query("brand").Hits);
        Assert.Equal(3, index.DocumentCount);
    }

    [Fact]
    public async Task Same_size_and_mtime_edits_are_caught_by_hash_when_a_change_is_reported()
    {
        var path = _root.Write("a.md", "alpha beta\n");
        var stamp = File.GetLastWriteTimeUtc(path);
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();

        File.WriteAllText(path, "gamma delt\n");
        File.SetLastWriteTimeUtc(path, stamp);
        await indexer.ApplyChangesAsync(new WorkspaceChangeSet([new WorkspaceChange(WorkspaceChangeKind.Changed, path)], false));
        var search = indexer.CreateSearchService();

        Assert.Empty(search.Query("alpha").Hits);
        Assert.Single(search.Query("gamma").Hits);
    }

    [Fact]
    public async Task Reconciliation_finds_equal_size_edits_with_restored_timestamps_without_watcher_events()
    {
        var path = _root.Write("a.md", "alpha beta\n");
        var written = File.GetLastWriteTimeUtc(path);
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();

        File.WriteAllText(path, "gamma delt\n");
        File.SetLastWriteTimeUtc(path, written);
        await indexer.IndexWorkspaceAsync();
        Assert.Empty(indexer.CreateSearchService().Query("alpha").Hits);
        Assert.Single(indexer.CreateSearchService().Query("gamma").Hits);

        indexer.Dispose();
        index.Dispose();
        using var reopened = SearchIndex.Open(DbPath, _root.Path);
        using var again = new WorkspaceIndexer(_root.Path, reopened);
        File.WriteAllText(path, "theta zeta\n");
        File.SetLastWriteTimeUtc(path, written);
        await again.IndexWorkspaceAsync();
        Assert.Empty(again.CreateSearchService().Query("gamma").Hits);
        Assert.Single(again.CreateSearchService().Query("theta").Hits);
    }

    [Fact]
    public async Task Reconciliation_reports_an_active_writer_and_retries_after_it_closes()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = _root.Write("a.md", "alpha beta\n");
        var written = File.GetLastWriteTimeUtc(path);
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();

        using (var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            writer.Write("gamma delt\n"u8);
            writer.Flush(flushToDisk: true);
            File.SetLastWriteTimeUtc(path, written);
            var unstable = await indexer.IndexWorkspaceAsync();
            Assert.Equal(1, unstable.Failed);
            Assert.Single(indexer.CreateSearchService().Query("alpha").Hits);
        }

        var retried = await indexer.IndexWorkspaceAsync();
        Assert.Equal(0, retried.Failed);
        Assert.Empty(indexer.CreateSearchService().Query("alpha").Hits);
        Assert.Single(indexer.CreateSearchService().Query("gamma").Hits);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reconciliation_rejects_equal_length_edits_interleaved_with_a_shared_read(bool beforeRead)
    {
        var path = _root.Write("a.md", "alpha beta\n");
        var written = File.GetLastWriteTimeUtc(path);
        var (index, indexer) = Create();
        long version = 1;
        indexer.ContentStamp = _ => new Tern.Filesystem.FileContentStamp(1, 1, version, 11, version);
        indexer.SharedReads = new SharedFileReads();
        await indexer.IndexWorkspaceAsync();
        var originalStamp = index.GetStamp("a.md");
        void Change(string _)
        {
            File.WriteAllText(path, "gamma delt\n");
            File.SetLastWriteTimeUtc(path, written);
            version++;
        }
        if (beforeRead) indexer.BeforeContentRead = Change;
        else indexer.AfterContentRead = Change;

        var unstable = await indexer.ApplyChangesAsync(new([new(WorkspaceChangeKind.Changed, path)], false));

        Assert.Equal(1, unstable.Failed);
        Assert.Equal(originalStamp, index.GetStamp("a.md"));
        Assert.Single(indexer.CreateSearchService().Query("alpha").Hits);
        indexer.BeforeContentRead = null;
        indexer.AfterContentRead = null;
        var retried = await indexer.IndexWorkspaceAsync();
        Assert.Equal(0, retried.Failed);
        Assert.Empty(indexer.CreateSearchService().Query("alpha").Hits);
        Assert.Single(indexer.CreateSearchService().Query("gamma").Hits);
    }

    [Fact]
    public async Task Reconciliation_without_a_strong_stamp_rereads_instead_of_trusting_mtime_and_size()
    {
        var path = _root.Write("a.md", "alpha beta\n");
        var written = File.GetLastWriteTimeUtc(path);
        var (index, indexer) = Create();
        indexer.ContentStamp = _ => null;
        await indexer.IndexWorkspaceAsync();
        Assert.Null(index.GetStamp("a.md")!.ContentVersion);
        File.WriteAllText(path, "gamma delt\n");
        File.SetLastWriteTimeUtc(path, written);

        var summary = await indexer.IndexWorkspaceAsync();

        Assert.Equal(0, summary.Failed);
        Assert.Empty(indexer.CreateSearchService().Query("alpha").Hits);
        Assert.Single(indexer.CreateSearchService().Query("gamma").Hits);
        Assert.Null(index.GetStamp("a.md")!.ContentVersion);
    }

    [Fact]
    public async Task Reconciliation_rejects_a_stamp_that_becomes_available_during_the_read()
    {
        var path = _root.Write("a.md", "alpha beta\n");
        var (index, indexer) = Create();
        var calls = 0;
        var stamp = new Tern.Filesystem.FileContentStamp(1, 1, 1, 11, 1);
        indexer.ContentStamp = _ => Interlocked.Increment(ref calls) == 1 ? null : stamp;

        var unstable = await indexer.IndexWorkspaceAsync();

        Assert.Equal(1, unstable.Failed);
        Assert.Null(index.GetStamp("a.md"));
        indexer.ContentStamp = _ => stamp;
        var retried = await indexer.IndexWorkspaceAsync();
        Assert.Equal(0, retried.Failed);
        Assert.Single(indexer.CreateSearchService().Query("alpha").Hits);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Change_sets_create_update_rename_and_delete_documents()
    {
        var path = _root.Write("a.md", "first version\n");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var search = indexer.CreateSearchService();

        var created = _root.Write("b.md", "fresh file\n");
        await indexer.ApplyChangesAsync(new WorkspaceChangeSet([new WorkspaceChange(WorkspaceChangeKind.Created, created)], false));
        Assert.Single(search.Query("fresh").Hits);

        var renamed = _root.Combine("c.md");
        File.Move(path, renamed);
        await indexer.ApplyChangesAsync(new WorkspaceChangeSet([new WorkspaceChange(WorkspaceChangeKind.Renamed, renamed, path)], false));
        Assert.Equal("c.md", Assert.Single(search.Query("first").Hits).RelativePath);

        File.Delete(created);
        await indexer.ApplyChangesAsync(new WorkspaceChangeSet([new WorkspaceChange(WorkspaceChangeKind.Deleted, created)], false));
        Assert.Empty(search.Query("fresh").Hits);
    }

    [Fact]
    public async Task Deleting_a_folder_removes_everything_beneath_it()
    {
        var a = _root.Write("dir/a.md", "inside one\n");
        _root.Write("dir/deep/b.md", "inside two\n");
        _root.Write("other.md", "outside\n");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();

        Directory.Delete(_root.Combine("dir"), true);
        await indexer.ApplyChangesAsync(new WorkspaceChangeSet([new WorkspaceChange(WorkspaceChangeKind.Deleted, Path.GetDirectoryName(a)!, IsDirectory: true)], false));

        Assert.Equal(1, index.DocumentCount);
    }

    [Fact]
    public async Task A_watcher_drives_the_index_end_to_end()
    {
        _root.Write("seed.md", "seed\n");
        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        using var watcher = new WorkspaceWatcher(_root.Path, debounce: TimeSpan.FromMilliseconds(100));
        indexer.Attach(watcher);
        watcher.Start();

        _root.Write("live.md", "appeared while watching\n");
        var search = indexer.CreateSearchService();
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(15) && search.Query("appeared").Hits.Count == 0)
        {
            await Task.Delay(100);
        }

        indexer.Detach();
        Assert.Single(search.Query("appeared").Hits);
    }

    [Fact]
    public async Task Indexing_reports_progress_and_can_be_cancelled()
    {
        for (var i = 0; i < 400; i++)
        {
            _root.Write($"n{i}.md", $"note {i}\n");
        }

        var (_, indexer) = Create();
        var reports = new List<IndexProgress>();
        var summary = await indexer.IndexWorkspaceAsync(new SyncProgress<IndexProgress>(reports.Add));

        Assert.Equal(400, summary.Indexed);
        Assert.NotEmpty(reports);
        Assert.Equal(reports[^1].Total, reports[^1].Processed);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => indexer.IndexWorkspaceAsync(null, cts.Token));
    }

    [Fact]
    public async Task Overlay_results_reflect_unsaved_text_without_touching_disk_or_the_index()
    {
        var path = _root.Write("a.md", "# Saved\n\nsaved content only\n");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var search = indexer.CreateSearchService();
        var diskBefore = File.ReadAllText(path);
        var stampBefore = index.GetStamp("a.md");

        indexer.SetOverlay(path, "# Saved\n\nunsaved zeppelin content\n");
        var withOverlay = search.Query("zeppelin").Hits;
        var staleDisk = search.Query("only").Hits;
        var unsavedNew = _root.Combine("never-saved.md");
        indexer.SetOverlay(unsavedNew, "# Draft\n\nzeppelin draft\n");

        Assert.Equal(path, Assert.Single(withOverlay).Path);
        Assert.True(withOverlay[0].FromUnsavedBuffer);
        Assert.Empty(staleDisk);
        Assert.Equal(2, search.Query("zeppelin").Hits.Count);
        Assert.Equal(diskBefore, File.ReadAllText(path));
        Assert.Equal(stampBefore, index.GetStamp("a.md"));
        Assert.Equal(1, index.DocumentCount);

        indexer.ClearOverlay(path);
        indexer.ClearOverlay(unsavedNew);

        Assert.Empty(search.Query("zeppelin").Hits);
        Assert.Single(search.Query("only").Hits);
    }

    [Fact]
    public async Task The_index_survives_reopening()
    {
        _root.Write("a.md", "persistent text\n");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        indexer.Dispose();
        index.Dispose();

        using var reopened = SearchIndex.Open(DbPath, _root.Path);
        using var again = new WorkspaceIndexer(_root.Path, reopened);
        var summary = await again.IndexWorkspaceAsync();

        Assert.False(reopened.WasRecreated);
        Assert.Equal(1, summary.Unchanged);
        Assert.Single(again.CreateSearchService().Query("persistent").Hits);
    }

    [Fact]
    public async Task Version_one_index_is_migrated_without_trusting_legacy_timestamp_only_stamps()
    {
        var path = _root.Write("a.md", "alpha beta\n");
        var written = File.GetLastWriteTimeUtc(path);
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        indexer.Dispose();
        index.Dispose();
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "ALTER TABLE docs DROP COLUMN content_version; UPDATE meta SET value = '1' WHERE key = 'schema_version'";
            command.ExecuteNonQuery();
        }
        File.WriteAllText(path, "gamma delt\n");
        File.SetLastWriteTimeUtc(path, written);

        using var reopened = SearchIndex.Open(DbPath, _root.Path);
        using var again = new WorkspaceIndexer(_root.Path, reopened);
        Assert.False(reopened.WasRecreated);
        Assert.Null(reopened.GetStamp("a.md")!.ContentVersion);
        Assert.Single(again.CreateSearchService().Query("alpha").Hits);
        await again.IndexWorkspaceAsync();
        Assert.Empty(again.CreateSearchService().Query("alpha").Hits);
        Assert.Single(again.CreateSearchService().Query("gamma").Hits);
    }

    [Fact]
    public async Task A_corrupt_database_file_is_recreated_and_rebuilt()
    {
        _root.Write("a.md", "needle in a haystack\n");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        indexer.Dispose();
        index.Dispose();
        File.WriteAllBytes(DbPath, [.. Enumerable.Range(0, 5000).Select(i => (byte)(i * 31 + 7))]);

        using var reopened = SearchIndex.Open(DbPath, _root.Path);
        using var again = new WorkspaceIndexer(_root.Path, reopened);
        var summary = await again.IndexWorkspaceAsync();

        Assert.True(reopened.WasRecreated);
        Assert.NotNull(reopened.RecreationReason);
        Assert.Equal(1, summary.Indexed);
        Assert.Single(again.CreateSearchService().Query("needle").Hits);
    }

    [Fact]
    public async Task A_truncated_database_file_is_recreated()
    {
        for (var i = 0; i < 50; i++)
        {
            _root.Write($"n{i}.md", string.Join(' ', Enumerable.Range(0, 200).Select(j => "word" + ((i * j) % 97))));
        }

        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        indexer.Dispose();
        index.Dispose();
        foreach (var sidecar in new[] { DbPath + "-wal", DbPath + "-shm" })
        {
            File.Delete(sidecar);
        }

        var bytes = File.ReadAllBytes(DbPath);
        File.WriteAllBytes(DbPath, bytes[..(bytes.Length / 3)]);
        for (var i = 4096; i < bytes.Length / 3; i += 4096)
        {
            var corrupted = File.ReadAllBytes(DbPath);
            corrupted[i] ^= 0xFF;
            File.WriteAllBytes(DbPath, corrupted);
        }

        using var reopened = SearchIndex.Open(DbPath, _root.Path);
        using var again = new WorkspaceIndexer(_root.Path, reopened);
        await again.IndexWorkspaceAsync();

        Assert.Equal(50, reopened.DocumentCount);
        Assert.NotEmpty(again.CreateSearchService().Query("word1").Hits);
    }

    [Fact]
    public async Task A_schema_version_mismatch_rebuilds_the_index()
    {
        _root.Write("a.md", "versioned\n");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        indexer.Dispose();
        index.Dispose();
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE meta SET value = '999' WHERE key = 'schema_version'";
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        using var reopened = SearchIndex.Open(DbPath, _root.Path);

        Assert.True(reopened.WasRecreated);
        Assert.Equal(0, reopened.DocumentCount);
    }

    [Fact]
    public async Task An_index_built_for_another_workspace_root_is_discarded()
    {
        _root.Write("a.md", "versioned\n");
        var (index, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        indexer.Dispose();
        index.Dispose();

        using var other = new TempDirectory();
        using var reopened = SearchIndex.Open(DbPath, other.Path);

        Assert.True(reopened.WasRecreated);
        Assert.Equal(0, reopened.DocumentCount);
    }

    [Fact]
    public async Task Concurrent_queries_and_updates_are_safe()
    {
        for (var i = 0; i < 100; i++)
        {
            _root.Write($"n{i}.md", $"shared token{i}\n");
        }

        var (_, indexer) = Create();
        await indexer.IndexWorkspaceAsync();
        var search = indexer.CreateSearchService();
        var writer = Task.Run(async () =>
        {
            for (var i = 0; i < 30; i++)
            {
                var path = _root.Write($"w{i}.md", $"shared writer{i}\n");
                await indexer.RefreshFileAsync(path);
            }
        });
        var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                Assert.NotEmpty(search.Query("shared").Hits);
            }
        }));

        await Task.WhenAll(readers.Append(writer));

        Assert.Equal(130, search.QueryAll("shared", 40).Count());
    }

    [Fact]
    public async Task Indexing_2000_generated_notes_is_fast_and_search_is_well_under_100ms()
    {
        var random = new Random(7);
        var vocabulary = Enumerable.Range(0, 3000).Select(i => "term" + i.ToString("x", System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        for (var i = 0; i < 2000; i++)
        {
            var words = string.Join(' ', Enumerable.Range(0, 300).Select(_ => vocabulary[random.Next(vocabulary.Length)]));
            _root.Write($"folder{i % 20}/note{i}.md", $"# Note {i}\n\n{words}\n\n- [ ] task #tag{i % 10}\n\n{words}\n");
        }

        _root.Write("folder3/target.md", "# Needle title\n\nuniquexyzzy marker\n");
        var (_, indexer) = Create();

        var indexing = Stopwatch.StartNew();
        var summary = await indexer.IndexWorkspaceAsync();
        indexing.Stop();
        var search = indexer.CreateSearchService();
        search.Query("term1a");

        var timings = new List<double>();
        foreach (var query in new[] { "uniquexyzzy", "term1a term2b", "\"term1a term2b\"", "tag:tag3", "term5*", "title:needle", "term7 -term8" })
        {
            var watch = Stopwatch.StartNew();
            var page = search.Query(query);
            watch.Stop();
            timings.Add(watch.Elapsed.TotalMilliseconds);
            output.WriteLine($"query '{query}': {page.Hits.Count} hits in {watch.Elapsed.TotalMilliseconds:F1} ms");
        }

        output.WriteLine($"indexed {summary.Indexed} notes in {indexing.Elapsed.TotalSeconds:F2} s");
        output.WriteLine($"analysis budget peak: {WorkspaceAnalysisBudget.PeakReservedBytes / (1024d * 1024):F1} MiB; peak workers: {WorkspaceAnalysisBudget.PeakWorkers}");
        var reindex = Stopwatch.StartNew();
        var second = await indexer.IndexWorkspaceAsync();
        output.WriteLine($"no-change reconcile of {second.Scanned} files in {reindex.Elapsed.TotalMilliseconds:F0} ms");

        Assert.Equal(2001, summary.Indexed);
        Assert.Equal(2001, second.Unchanged);
        Assert.True(timings.Max() < 100, $"slowest warm query took {timings.Max():F1} ms");
        Assert.True(indexing.Elapsed < TimeSpan.FromSeconds(60));
        Assert.InRange(WorkspaceAnalysisBudget.PeakReservedBytes, 0, WorkspaceAnalysisBudget.CapacityBytes);
        Assert.InRange(WorkspaceAnalysisBudget.PeakWorkers, 0, WorkspaceAnalysisBudget.WorkerCapacity);
    }

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
