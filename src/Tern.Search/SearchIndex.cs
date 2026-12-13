using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tern.Filesystem;
using Tern.Workspaces;

namespace Tern.Search;

/// <summary>Thrown when the bundled SQLite cannot do full-text search, so the app can show a clear message instead of failing on first use.</summary>
public sealed class FtsUnavailableException : Exception
{
    public FtsUnavailableException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>What is remembered about an indexed file so that unchanged files are skipped on the next run.</summary>
public sealed record IndexStamp(long MtimeTicks, long Size, string Hash, FileContentStamp? ContentVersion = null);

/// <summary>One row to write. <see cref="RelativePath"/> uses forward slashes and is relative to the workspace root.</summary>
public sealed record IndexedDocument(string RelativePath, ExtractedDocument Content, IndexStamp Stamp);

public sealed record CorpusStats(int DocumentCount, double AverageTokenCount);

/// <summary>
/// The on-disk SQLite FTS5 index. It is a disposable cache: a version or workspace mismatch, or a corrupt file, makes
/// <see cref="Open"/> delete it and start over (see <see cref="WasRecreated"/>). One writer connection guarded by a lock;
/// each read opens its own connection so queries never block on, or interleave with, a write transaction (WAL).
/// </summary>
public sealed class SearchIndex : IDisposable
{
    public const int SchemaVersion = 2;

    private const int SqliteCorrupt = 11;
    private const int SqliteNotADatabase = 26;

    private readonly Lock _writeGate = new();
    private readonly Lock _readGate = new();
    private readonly string _connectionString;
    private SqliteConnection? _writer;
    private SqliteConnection? _reader;
    private long _readerGeneration;
    private bool _disposed;
    private readonly List<string> _rebuildCleanupWarnings = [];

    private SearchIndex(string databasePath, string workspaceRoot, bool memoryOnly = false)
    {
        IsMemoryOnly = memoryOnly;
        DatabasePath = memoryOnly ? ":memory:" : Path.GetFullPath(databasePath);
        Root = WorkspacePaths.Normalize(workspaceRoot);
        // Pooling would keep file handles alive after Dispose, which blocks deleting the cache on Windows.
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = memoryOnly ? "tern-private-" + Guid.NewGuid().ToString("N") : DatabasePath,
            Pooling = false, Mode = memoryOnly ? SqliteOpenMode.Memory : SqliteOpenMode.ReadWriteCreate,
            Cache = memoryOnly ? SqliteCacheMode.Shared : SqliteCacheMode.Default
        }.ToString();
    }

    public string DatabasePath { get; }
    public bool IsMemoryOnly { get; }

    public string Root { get; }

    /// <summary>True when an existing cache was discarded and rebuilt during <see cref="Open"/> (or <see cref="Reset"/>).</summary>
    public bool WasRecreated { get; private set; }

    public string? RecreationReason { get; private set; }
    public IReadOnlyList<string> RebuildCleanupWarnings => _rebuildCleanupWarnings;

    internal Action<int>? RebuildBackupStepCompleted { get; set; }
    internal Action? RebuildBackupCommitted { get; set; }

    /// <summary>Verifies that the bundled SQLite has FTS5 and bm25. Throws <see cref="FtsUnavailableException"/> otherwise.</summary>
    public static void EnsureFtsAvailable()
    {
        try
        {
            using var connection = new SqliteConnection("Data Source=:memory:");
            connection.Open();
            using var create = connection.CreateCommand();
            create.CommandText = "CREATE VIRTUAL TABLE probe USING fts5(a, tokenize='unicode61 remove_diacritics 2')";
            create.ExecuteNonQuery();
            using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO probe(a) VALUES ('probe')";
            insert.ExecuteNonQuery();
            using var query = connection.CreateCommand();
            query.CommandText = "SELECT bm25(probe) FROM probe WHERE probe MATCH 'probe'";
            _ = query.ExecuteScalar();
        }
        catch (SqliteException ex)
        {
            throw new FtsUnavailableException("Full-text search is unavailable: the bundled SQLite library was built without FTS5 support (" + ex.Message + ").", ex);
        }
    }

    public static SearchIndex Open(string databasePath, string workspaceRoot)
    {
        EnsureFtsAvailable();
        var index = new SearchIndex(databasePath, workspaceRoot);
        index._rebuildCleanupWarnings.AddRange(CleanupRebuildCandidates(index.DatabasePath));
        index.OpenOrRecreate();
        return index;
    }

    public static SearchIndex OpenInMemory(string workspaceRoot)
    {
        EnsureFtsAvailable();
        var index = new SearchIndex("", workspaceRoot, memoryOnly: true);
        index.CreateFresh();
        return index;
    }

    public static bool IsCorruption(SqliteException ex) =>
        ex.SqliteErrorCode is SqliteCorrupt or SqliteNotADatabase;

    /// <summary>Removes abandoned, app-named rebuild caches without touching a candidate that is still in use.</summary>
    public static IReadOnlyList<string> CleanupRebuildCandidates(string databasePath)
    {
        var fullPath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(fullPath)!;
        var prefix = Path.GetFileName(fullPath) + ".rebuild-";
        var suffixes = new[] { string.Empty, "-wal", "-shm", "-journal" };
        var candidates = new HashSet<string>(WorkspacePaths.Comparer);
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, prefix + "*"))
            {
                var name = Path.GetFileName(path);
                if (name.Length < prefix.Length + 32 || !name.StartsWith(prefix, StringComparison.Ordinal)
                    || !Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out _)
                    || !suffixes.Contains(name[(prefix.Length + 32)..], StringComparer.Ordinal))
                    continue;
                candidates.Add(Path.Combine(directory, name[..(prefix.Length + 32)]));
            }
        }
        catch (DirectoryNotFoundException) { return []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return [$"Could not inspect temporary search indexes in {directory}: {ex.Message}"]; }

        var warnings = new List<string>();
        foreach (var candidate in candidates)
        {
            var operation = "checking";
            try
            {
                foreach (var suffix in suffixes)
                {
                    try
                    {
                        if ((File.GetAttributes(candidate + suffix) & FileAttributes.ReparsePoint) != 0)
                            throw new IOException("A temporary index file is a link; it was not removed.");
                    }
                    catch (FileNotFoundException) { }
                }
                FileStream? guard;
                operation = "opening";
                try { guard = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.Delete); }
                catch (FileNotFoundException) { guard = null; }
                using (guard)
                    foreach (var suffix in suffixes)
                    {
                        operation = "removing";
                        File.Delete(candidate + suffix);
                    }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                warnings.Add($"Could not remove temporary search index {Path.GetFileName(candidate)} ({operation}): {ex.Message}");
            }
        }
        return warnings;
    }

    /// <summary>Deletes everything and starts with an empty index. Used when corruption is detected after opening.</summary>
    public void Reset(string reason)
    {
        lock (_writeGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            CloseReader();
            CloseWriter();
            DeleteFiles();
            CreateFresh();
            WasRecreated = true;
            RecreationReason = reason;
        }
    }

    internal SearchIndex CreateRebuildCandidate()
    {
        var path = IsMemoryOnly ? string.Empty : DatabasePath + ".rebuild-" + Guid.NewGuid().ToString("N");
        var candidate = new SearchIndex(path, Root, IsMemoryOnly);
        try
        {
            candidate.CreateFresh();
            return candidate;
        }
        catch
        {
            candidate.DisposeRebuildCandidate();
            throw;
        }
    }

    internal void ReplaceWith(SearchIndex candidate, string reason, Action validateBeforeStep, CancellationToken cancellationToken)
    {
        if (ReferenceEquals(candidate, this) || !WorkspacePaths.PathsEqual(Root, candidate.Root)
            || IsMemoryOnly != candidate.IsMemoryOnly)
            throw new ArgumentException("The replacement index does not match this workspace.", nameof(candidate));
        lock (_writeGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            CloseReader();
            // SQLite commits at SQLITE_DONE; a later cancellation must not report a rollback.
            candidate.Read(source =>
            {
                var destination = Writer();
                cancellationToken.ThrowIfCancellationRequested();
                using var backup = SQLitePCL.raw.sqlite3_backup_init(destination.Handle, "main", source.Handle, "main");
                if (backup.IsInvalid)
                    SqliteException.ThrowExceptionForRC(SQLitePCL.raw.sqlite3_errcode(destination.Handle), destination.Handle);
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    validateBeforeStep();
                    cancellationToken.ThrowIfCancellationRequested();
                    var result = SQLitePCL.raw.sqlite3_backup_step(backup, 128);
                    if (result == SQLitePCL.raw.SQLITE_DONE)
                    {
                        RebuildBackupCommitted?.Invoke();
                        break;
                    }
                    SqliteException.ThrowExceptionForRC(result, destination.Handle);
                    RebuildBackupStepCompleted?.Invoke(SQLitePCL.raw.sqlite3_backup_remaining(backup));
                }
                return 0;
            }, CancellationToken.None);
            WasRecreated = true;
            RecreationReason = reason;
        }
    }

    internal void DisposeRebuildCandidate()
    {
        Dispose();
        if (IsMemoryOnly) return;
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            File.Delete(DatabasePath + suffix);
    }

    public int DocumentCount => Read(connection => Convert.ToInt32(Scalar(connection, "SELECT COUNT(*) FROM docs"), CultureInfo.InvariantCulture));


    internal static CorpusStats ReadCorpusStats(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*), COALESCE(AVG(token_count), 0) FROM docs";
        using var reader = command.ExecuteReader();
        reader.Read();
        return new CorpusStats(reader.GetInt32(0), reader.GetDouble(1));
    }

    public IReadOnlyDictionary<string, IndexStamp> GetAllStamps() => Read(connection =>
    {
        var result = new Dictionary<string, IndexStamp>(WorkspacePaths.Comparer);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT path, mtime_ticks, size, hash, content_version FROM docs";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result[reader.GetString(0)] = new IndexStamp(reader.GetInt64(1), reader.GetInt64(2), reader.GetString(3), ReadContentVersion(reader, 4));
        }

        return result;
    });

    public IndexStamp? GetStamp(string relativePath) => Read(connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT mtime_ticks, size, hash, content_version FROM docs WHERE path = @path";
        command.Parameters.AddWithValue("@path", relativePath);
        using var reader = command.ExecuteReader();
        return reader.Read() ? new IndexStamp(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), ReadContentVersion(reader, 3)) : null;
    });

    /// <summary>Applies upserts, removals of single files and removals of whole folders (prefix with trailing slash) in one transaction.</summary>
    public void Apply(IEnumerable<IndexedDocument> upserts, IEnumerable<string> removals, IEnumerable<string>? removedFolders = null,
        IEnumerable<(string RelativePath, IndexStamp Stamp)>? touches = null)
    {
        lock (_writeGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var connection = Writer();
            using var transaction = connection.BeginTransaction();
            foreach (var path in removals)
            {
                RemoveOne(connection, transaction, path);
            }

            foreach (var folder in removedFolders ?? [])
            {
                RemoveFolder(connection, transaction, folder.EndsWith('/') ? folder : folder + "/");
            }

            // Reuse compiled statements throughout the batch. Keep the document row id stable
            // when replacing its search content so readers see one committed version.
            using var documentCommand = connection.CreateCommand();
            documentCommand.Transaction = transaction;
            documentCommand.CommandText = "INSERT INTO docs (path, mtime_ticks, size, hash, content_version, title, tags, token_count) VALUES (@p, @m, @s, @h, @v, @t, @g, @c) "
                + "ON CONFLICT(path) DO UPDATE SET mtime_ticks = excluded.mtime_ticks, size = excluded.size, hash = excluded.hash, content_version = excluded.content_version, title = excluded.title, tags = excluded.tags, token_count = excluded.token_count RETURNING id";
            using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM fts WHERE rowid = @id";
            using var fts = connection.CreateCommand();
            fts.Transaction = transaction;
            fts.CommandText = "INSERT INTO fts (rowid, title, headings, tags, path, body) VALUES (@id, @t, @hd, @g, @p, @b)";
            foreach (var document in upserts) Upsert(documentCommand, delete, fts, document);

            using var touch = connection.CreateCommand();
            touch.Transaction = transaction;
            touch.CommandText = "UPDATE docs SET mtime_ticks = @m, size = @s, hash = @h, content_version = @v WHERE path = @p";
            foreach (var (path, stamp) in touches ?? [])
            {
                touch.Parameters.Clear();
                BindStamp(touch, path, stamp);
                touch.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    /// <summary>Records a new mtime/size for a file whose content hash did not change, so it is not re-hashed next time.</summary>
    /// <summary>
    /// Faster writes for a large index pass. The index is a disposable cache: if power is lost it is detected and rebuilt,
    /// and no note content depends on it.
    /// </summary>
    public IDisposable BeginBulkWrite()
    {
        lock (_writeGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var writer = Writer();
            Execute(writer, null, "PRAGMA synchronous = OFF");
            Execute(writer, null, "PRAGMA cache_size = -65536");
            Execute(writer, null, "PRAGMA wal_autocheckpoint = 20000");
        }
        return new BulkWrite(this);
    }

    private sealed class BulkWrite(SearchIndex index) : IDisposable
    {
        private int _ended;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) != 0) return;
            lock (index._writeGate)
                if (!index._disposed)
                {
                    var writer = index.Writer();
                    Execute(writer, null, "PRAGMA synchronous = NORMAL");
                    Execute(writer, null, "PRAGMA cache_size = -2000");
                    Execute(writer, null, "PRAGMA wal_autocheckpoint = 1000");
                }
        }
    }

    public void Touch(string relativePath, IndexStamp stamp)
    {
        lock (_writeGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var command = Writer().CreateCommand();
            command.CommandText = "UPDATE docs SET mtime_ticks = @m, size = @s, hash = @h, content_version = @v WHERE path = @p";
            BindStamp(command, relativePath, stamp);
            command.ExecuteNonQuery();
        }
    }

    public void Clear()
    {
        lock (_writeGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var connection = Writer();
            using var transaction = connection.BeginTransaction();
            Execute(connection, transaction, "DELETE FROM fts");
            Execute(connection, transaction, "DELETE FROM docs");
            transaction.Commit();
        }
    }

    // One long-lived reader: opening a WAL database costs tens of milliseconds, far more than a typical query.
    internal T Read<T>(Func<SqliteConnection, T> action, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsMemoryOnly)
        {
            lock (_writeGate) return ReadCore(action, cancellationToken);
        }
        return ReadCore(action, cancellationToken);
    }

    internal (long Reader, long Data) ReadRevision(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA data_version";
        return (_readerGeneration, Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture));
    }

    private T ReadCore<T>(Func<SqliteConnection, T> action, CancellationToken cancellationToken)
    {
        lock (_readGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_reader is null)
            {
                var opened = new SqliteConnection(_connectionString);
                try
                {
                    opened.Open();
                    if (IsMemoryOnly) Execute(opened, null, "PRAGMA temp_store = MEMORY");
                    opened.CreateCollation("TERN_PATH", (left, right) => WorkspacePaths.Comparer.Compare(left, right));
                }
                catch
                {
                    opened.Dispose();
                    throw;
                }

                _reader = opened;
                _readerGeneration++;
            }

            try
            {
                // The registration is disposed before the reader lock is released or the
                // connection is closed, so an interrupt cannot target a later query.
                var handle = _reader.Handle;
                if (cancellationToken.CanBeCanceled)
                    SQLitePCL.raw.sqlite3_progress_handler(handle, 1000,
                        static state => ((CancellationToken)state).IsCancellationRequested ? 1 : 0, cancellationToken);
                try
                {
                    using var interrupt = cancellationToken.Register(
                        static state => SQLitePCL.raw.sqlite3_interrupt((SQLitePCL.sqlite3)state!), handle);
                    cancellationToken.ThrowIfCancellationRequested();
                    var result = action(_reader);
                    cancellationToken.ThrowIfCancellationRequested();
                    return result;
                }
                finally
                {
                    if (cancellationToken.CanBeCanceled)
                        SQLitePCL.raw.sqlite3_progress_handler(handle, 0, null!, null!);
                }
            }
            catch (SqliteException ex)
            {
                CloseReader();
                if (ex.SqliteErrorCode == SQLitePCL.raw.SQLITE_INTERRUPT && cancellationToken.IsCancellationRequested)
                    throw new OperationCanceledException("Search was canceled.", ex, cancellationToken);
                throw;
            }
        }
    }

    private void CloseReader()
    {
        lock (_readGate)
        {
            _reader?.Dispose();
            _reader = null;
        }
    }

    public void Dispose()
    {
        lock (_writeGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CloseReader();
            CloseWriter();
        }
    }

    private SqliteConnection Writer()
    {
        if (_writer is not null)
        {
            return _writer;
        }

        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        if (IsMemoryOnly) Execute(connection, null, "PRAGMA temp_store = MEMORY");
        _writer = connection;
        return connection;
    }

    private void CloseWriter()
    {
        _writer?.Dispose();
        _writer = null;
    }

    private void OpenOrRecreate()
    {
        lock (_writeGate)
        {
            if (!File.Exists(DatabasePath))
            {
                CreateFresh();
                return;
            }

            string? problem = null;
            try
            {
                problem = ValidateExisting();
            }
            catch (SqliteException ex) when (IsCorruption(ex) || ex.SqliteErrorCode == 1)
            {
                // Error 1 (generic) covers damaged headers that parse but whose schema pages are unreadable.
                problem = "The index file was corrupt: " + ex.Message;
            }

            if (problem is null)
            {
                return;
            }

            CloseReader();
            CloseWriter();
            DeleteFiles();
            CreateFresh();
            WasRecreated = true;
            RecreationReason = problem;
        }
    }

    private string? ValidateExisting()
    {
        var connection = Writer();
        Execute(connection, null, "PRAGMA journal_mode = WAL");
        var version = MetaValue(connection, "schema_version");
        var root = MetaValue(connection, "root");
        if (root is null || !WorkspacePaths.PathsEqual(root, Root))
        {
            return "The index belongs to a different workspace folder.";
        }

        if (version == "1")
        {
            using var transaction = connection.BeginTransaction();
            Execute(connection, transaction, "ALTER TABLE docs ADD COLUMN content_version TEXT");
            SetMeta(connection, transaction, "schema_version", SchemaVersion.ToString(CultureInfo.InvariantCulture));
            transaction.Commit();
        }
        else if (version != SchemaVersion.ToString(CultureInfo.InvariantCulture))
        {
            return $"Index schema version {version ?? "(none)"} does not match {SchemaVersion}.";
        }

        // Touch both tables so damaged pages surface now rather than during the first search.
        _ = Scalar(connection, "SELECT COUNT(content_version) FROM docs");
        _ = Scalar(connection, "SELECT COUNT(*) FROM fts");
        return null;
    }

    private void CreateFresh()
    {
        var directory = IsMemoryOnly ? null : Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var connection = Writer();
        Execute(connection, null, "PRAGMA journal_mode = WAL");
        Execute(connection, null, "PRAGMA synchronous = NORMAL");
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, "CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL)");
        Execute(connection, transaction, """
            CREATE TABLE docs (
                id INTEGER PRIMARY KEY,
                path TEXT NOT NULL UNIQUE,
                mtime_ticks INTEGER NOT NULL,
                size INTEGER NOT NULL,
                hash TEXT NOT NULL,
                content_version TEXT,
                title TEXT NOT NULL,
                tags TEXT NOT NULL,
                token_count INTEGER NOT NULL)
            """);
        Execute(connection, transaction, "CREATE VIRTUAL TABLE fts USING fts5(title, headings, tags, path, body, tokenize = 'unicode61 remove_diacritics 2', prefix = '2 3')");
        SetMeta(connection, transaction, "schema_version", SchemaVersion.ToString(CultureInfo.InvariantCulture));
        SetMeta(connection, transaction, "root", Root);
        transaction.Commit();
    }

    private void DeleteFiles()
    {
        if (IsMemoryOnly) return;
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            var path = DatabasePath + suffix;
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Overwrite instead: an index we cannot delete must still not be trusted.
                if (suffix.Length == 0)
                {
                    File.WriteAllBytes(path, []);
                }
            }
        }
    }

    private static void Upsert(SqliteCommand documentCommand, SqliteCommand delete, SqliteCommand fts, IndexedDocument document)
    {
        var content = document.Content;
        var tags = string.Join(' ', content.Tags);
        documentCommand.Parameters.Clear();
        documentCommand.Parameters.AddWithValue("@p", document.RelativePath);
        BindDoc(documentCommand, document, tags);
        var id = Convert.ToInt64(documentCommand.ExecuteScalar(), CultureInfo.InvariantCulture);

        delete.Parameters.Clear();
        delete.Parameters.AddWithValue("@id", id);
        delete.ExecuteNonQuery();

        fts.Parameters.Clear();
        fts.Parameters.AddWithValue("@id", id);
        fts.Parameters.AddWithValue("@t", content.Title);
        fts.Parameters.AddWithValue("@hd", string.Join('\n', content.Headings));
        fts.Parameters.AddWithValue("@g", tags);
        fts.Parameters.AddWithValue("@p", document.RelativePath);
        fts.Parameters.AddWithValue("@b", content.Body);
        fts.ExecuteNonQuery();
    }

    private static void BindStamp(SqliteCommand command, string relativePath, IndexStamp stamp)
    {
        command.Parameters.AddWithValue("@m", stamp.MtimeTicks);
        command.Parameters.AddWithValue("@s", stamp.Size);
        command.Parameters.AddWithValue("@h", stamp.Hash);
        command.Parameters.AddWithValue("@v", SerializeContentVersion(stamp.ContentVersion));
        command.Parameters.AddWithValue("@p", relativePath);
    }

    private static void BindDoc(SqliteCommand command, IndexedDocument document, string tags)
    {
        command.Parameters.AddWithValue("@m", document.Stamp.MtimeTicks);
        command.Parameters.AddWithValue("@s", document.Stamp.Size);
        command.Parameters.AddWithValue("@h", document.Stamp.Hash);
        command.Parameters.AddWithValue("@v", SerializeContentVersion(document.Stamp.ContentVersion));
        command.Parameters.AddWithValue("@t", document.Content.Title);
        command.Parameters.AddWithValue("@g", tags);
        command.Parameters.AddWithValue("@c", document.Content.TokenCount);
    }

    private static object SerializeContentVersion(FileContentStamp? version) =>
        version?.Usn is not null ? JsonSerializer.Serialize(version) : DBNull.Value;

    private static FileContentStamp? ReadContentVersion(SqliteDataReader reader, int ordinal)
    {
        if (reader.GetValue(ordinal) is not string serialized) return null;
        try
        {
            var version = JsonSerializer.Deserialize<FileContentStamp>(serialized);
            return version?.Usn is not null ? version : null;
        }
        catch (JsonException) { return null; }
    }

    private static void RemoveOne(SqliteConnection connection, SqliteTransaction transaction, string path)
    {
        using var ids = connection.CreateCommand();
        ids.Transaction = transaction;
        ids.CommandText = "DELETE FROM fts WHERE rowid IN (SELECT id FROM docs WHERE path = @p)";
        ids.Parameters.AddWithValue("@p", path);
        ids.ExecuteNonQuery();

        using var docs = connection.CreateCommand();
        docs.Transaction = transaction;
        docs.CommandText = "DELETE FROM docs WHERE path = @p";
        docs.Parameters.AddWithValue("@p", path);
        docs.ExecuteNonQuery();
    }

    private static void RemoveFolder(SqliteConnection connection, SqliteTransaction transaction, string prefix)
    {
        using var ids = connection.CreateCommand();
        ids.Transaction = transaction;
        ids.CommandText = "DELETE FROM fts WHERE rowid IN (SELECT id FROM docs WHERE substr(path, 1, length(@p)) = @p)";
        ids.Parameters.AddWithValue("@p", prefix);
        ids.ExecuteNonQuery();

        using var docs = connection.CreateCommand();
        docs.Transaction = transaction;
        docs.CommandText = "DELETE FROM docs WHERE substr(path, 1, length(@p)) = @p";
        docs.Parameters.AddWithValue("@p", prefix);
        docs.ExecuteNonQuery();
    }

    private static string? MetaValue(SqliteConnection connection, string key)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM meta WHERE key = @k";
        command.Parameters.AddWithValue("@k", key);
        return command.ExecuteScalar() as string;
    }

    private static void SetMeta(SqliteConnection connection, SqliteTransaction transaction, string key, string value)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT OR REPLACE INTO meta (key, value) VALUES (@k, @v)";
        command.Parameters.AddWithValue("@k", key);
        command.Parameters.AddWithValue("@v", value);
        command.ExecuteNonQuery();
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
