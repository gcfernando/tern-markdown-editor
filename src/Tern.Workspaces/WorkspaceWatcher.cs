using System.Diagnostics;

namespace Tern.Workspaces;

/// <summary>
/// Watches a workspace folder and raises batched, coalesced change sets after activity has settled.
/// Notifications are hints only: consumers must re-read the disk before trusting them. When the operating
/// system drops events the next set has <see cref="WorkspaceChangeSet.RescanRequired"/> set.
/// </summary>
public sealed class WorkspaceWatcher : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private volatile WorkspaceFilter _filter;
    private readonly WorkspaceDebounce _debounce;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Timer _timer;
    private readonly Lock _gate = new();
    private readonly ChangeCoalescer _coalescer = new();
    private readonly Func<string, bool>? _includeNonDocument;
    private bool _policyPending;
    private long _policyGeneration;
    private bool _disposed;

    public WorkspaceWatcher(string root, WorkspaceFilter? filter = null, TimeSpan? debounce = null, TimeSpan? maxLatency = null,
        Func<string, bool>? includeNonDocument = null)
    {
        Root = WorkspacePaths.Normalize(root);
        _filter = filter ?? new WorkspaceFilter(Root);
        _includeNonDocument = includeNonDocument;
        _debounce = new WorkspaceDebounce(debounce ?? TimeSpan.FromMilliseconds(300), maxLatency ?? TimeSpan.FromSeconds(2));
        _timer = new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);

        _watcher = new FileSystemWatcher(Root)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
        };
        _watcher.Created += (_, e) => OnEvent(e.FullPath, WorkspaceChangeKind.Created);
        _watcher.Changed += (_, e) => OnEvent(e.FullPath, WorkspaceChangeKind.Changed);
        _watcher.Deleted += (_, e) => OnEvent(e.FullPath, WorkspaceChangeKind.Deleted);
        _watcher.Renamed += (_, e) => OnRenamed(e.OldFullPath, e.FullPath);
        _watcher.Error += (_, _) => OnError();
    }

    public string Root { get; }

    /// <summary>Raised on a thread-pool thread once events have been quiet for the debounce interval (or the maximum latency passed).</summary>
    public event EventHandler<WorkspaceChangeSet>? Changed;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _watcher.EnableRaisingEvents = true;
    }

    public void Stop() => _watcher.EnableRaisingEvents = false;

    public long PolicyGeneration { get { lock (_gate) return _policyGeneration; } }
    public bool IsPolicyPending { get { lock (_gate) return _policyPending; } }

    /// <summary>Buffers uncertain events until a pending settings policy has been scanned.</summary>
    public void BeginPolicyTransition()
    {
        lock (_gate)
        {
            _policyPending = true;
            _policyGeneration++;
        }
    }

    public void RefreshPolicy()
    {
        var generation = PolicyGeneration;
        SetPolicy(new WorkspaceFilter(Root, _filter.Options, requireReadableIgnoreFile: true), generation);
    }

    /// <summary>Uses the same captured admission policy as the current workspace scan.</summary>
    public void SetPolicy(WorkspaceFilter policy, long observedGeneration)
    {
        if (!WorkspacePaths.PathsEqual(Root, policy.Root))
            throw new ArgumentException("Policy belongs to another workspace.", nameof(policy));
        lock (_gate)
        {
            _filter = policy;
            if (_policyGeneration == observedGeneration) _policyPending = false;
        }
    }

    private void OnEvent(string path, WorkspaceChangeKind kind)
    {
        if (IsPolicyFile(path))
        {
            QueueRescan();
            return;
        }
        var filter = _filter;
        if (!filter.IsRelevantChange(path))
        {
            QueueUncertainChange(filter, path);
            return;
        }

        var isDirectory = kind != WorkspaceChangeKind.Deleted && Directory.Exists(path);
        if (kind != WorkspaceChangeKind.Deleted && !isDirectory && !filter.IsDocument(path))
        {
            if (_includeNonDocument?.Invoke(path) != true
                || filter.IsFileExcluded(WorkspacePaths.GetRelative(Root, path)))
            {
                QueueUncertainChange(filter, path);
                return;
            }
        }

        lock (_gate)
        {
            switch (kind)
            {
                case WorkspaceChangeKind.Created:
                    _coalescer.Created(path, isDirectory);
                    break;
                case WorkspaceChangeKind.Changed:
                    // A folder's timestamp changes whenever its contents do; that carries no information.
                    if (!isDirectory)
                    {
                        _coalescer.Changed(path, false);
                    }

                    break;
                default:
                    _coalescer.Deleted(path);
                    break;
            }

            Schedule();
        }
    }

    private void OnRenamed(string oldPath, string newPath)
    {
        if (IsPolicyFile(oldPath) || IsPolicyFile(newPath))
        {
            QueueRescan();
            return;
        }
        var filter = _filter;
        var oldRelevant = filter.IsRelevantChange(oldPath);
        var newRelevant = filter.IsRelevantChange(newPath);
        if (!oldRelevant) QueueUncertainChange(filter, oldPath);
        if (!newRelevant) QueueUncertainChange(filter, newPath);
        if (!oldRelevant && !newRelevant)
        {
            return;
        }

        var isDirectory = Directory.Exists(newPath);
        lock (_gate)
        {
            // Safe-save style "write temp, rename over target" shows up as a rename from an irrelevant name.
            if (!oldRelevant)
            {
                _coalescer.Changed(newPath, isDirectory);
            }
            else if (!newRelevant)
            {
                _coalescer.Deleted(oldPath);
            }
            else
            {
                _coalescer.Renamed(oldPath, newPath, isDirectory);
            }

            Schedule();
        }
    }

    private bool IsPolicyFile(string path)
        => WorkspacePaths.PathsEqual(path, Path.Combine(Root, WorkspaceScanOptions.IgnoreFileName));

    private void QueueRescan()
    {
        lock (_gate)
        {
            _policyPending = true;
            _policyGeneration++;
            _coalescer.RequireRescan();
            Schedule();
        }
    }

    private void QueueUncertainChange(WorkspaceFilter observed, string path)
    {
        if (!WorkspacePaths.IsUnder(Root, path)) return;
        lock (_gate)
        {
            if (!_policyPending && ReferenceEquals(observed, _filter)) return;
            _coalescer.RequireRescan();
            Schedule();
        }
    }

    private void OnError()
    {
        lock (_gate)
        {
            _policyPending = true;
            _policyGeneration++;
            _coalescer.RequireRescan();
            Schedule();
        }

        try
        {
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
        {
            // The folder itself may be gone; the rescan will report that.
        }
    }

    // Caller holds the lock.
    private void Schedule()
    {
        if (_disposed)
        {
            return;
        }

        _debounce.Record(_clock.Elapsed);
        _timer.Change(_debounce.Remaining(_clock.Elapsed), Timeout.InfiniteTimeSpan);
    }

    private void Flush()
    {
        WorkspaceChangeSet set;
        lock (_gate)
        {
            if (_disposed || _coalescer.IsEmpty)
            {
                _debounce.Reset();
                return;
            }

            // Timer.Change cannot retract a callback already queued on the thread
            // pool. Recheck the current batch's deadlines before draining it.
            var remaining = _debounce.Remaining(_clock.Elapsed);
            if (remaining > TimeSpan.Zero)
            {
                _timer.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }

            set = _coalescer.Drain();
            _debounce.Reset();
        }

        if (set.Changes.Count == 0 && !set.RescanRequired)
        {
            return;
        }

        try
        {
            Changed?.Invoke(this, set);
        }
#pragma warning disable CA1031 // A faulty subscriber must not take down the process from a timer thread.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
        _timer.Dispose();
    }
}
