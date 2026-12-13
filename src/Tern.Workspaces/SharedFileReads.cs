using System.Collections.Concurrent;
using Tern.Filesystem;

namespace Tern.Workspaces;

/// <summary>
/// Shares a file read between the graph and index preparation only while a strong local file identity and change stamp
/// remain unchanged. Filesystems without that stamp use independent reads instead.
/// </summary>
public sealed class SharedFileReads
{
    private const int LockCount = 64;
    private readonly object[] _locks = Enumerable.Range(0, LockCount).Select(_ => new object()).ToArray();
    private readonly ConcurrentDictionary<string, Entry> _held = new(WorkspacePaths.Comparer);
    private readonly long _maximumHeldBytes;
    private readonly Func<string, FileContentStamp?> _stamp;
    private long _heldBytes;

    public SharedFileReads(long maximumHeldBytes = 64 * 1024 * 1024)
        : this(maximumHeldBytes, FileIdentity.TryGetContentStamp) { }

    internal SharedFileReads(long maximumHeldBytes, Func<string, FileContentStamp?> stamp)
    {
        _maximumHeldBytes = maximumHeldBytes;
        _stamp = stamp;
    }

    public long HeldBytes => Interlocked.Read(ref _heldBytes);

    public byte[]? Read(string path, Func<byte[]?> read, CancellationToken cancellationToken = default)
    {
        var normalized = WorkspacePaths.Normalize(path);
        var stripe = _locks[(WorkspacePaths.Comparer.GetHashCode(normalized) & int.MaxValue) % LockCount];
        while (!Monitor.TryEnter(stripe, 50)) cancellationToken.ThrowIfCancellationRequested();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var before = _stamp(normalized);
            if (_held.TryRemove(normalized, out var shared))
            {
                Interlocked.Add(ref _heldBytes, -shared.Bytes.Length);
                if (before is not null && shared.Version == before) return shared.Bytes;
            }
            if (before is null)
            {
                var independent = read();
                cancellationToken.ThrowIfCancellationRequested();
                return independent;
            }

            var bytes = read();
            cancellationToken.ThrowIfCancellationRequested();
            if (bytes is null) return null;
            var after = _stamp(normalized);
            if (after is null || before != after || bytes.LongLength != after.Length) return null;

            if (TryReserve(bytes.LongLength))
            {
                var added = false;
                try { added = _held.TryAdd(normalized, new Entry(bytes.ToArray(), after)); }
                finally { if (!added) Interlocked.Add(ref _heldBytes, -bytes.LongLength); }
            }
            return bytes;
        }
        finally { Monitor.Exit(stripe); }
    }

    private bool TryReserve(long length)
    {
        while (true)
        {
            var held = Interlocked.Read(ref _heldBytes);
            if (length > _maximumHeldBytes || held > _maximumHeldBytes - length) return false;
            if (Interlocked.CompareExchange(ref _heldBytes, held + length, held) == held) return true;
        }
    }

    private sealed record Entry(byte[] Bytes, FileContentStamp Version);
}
