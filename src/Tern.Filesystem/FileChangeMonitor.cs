using System.Diagnostics;

namespace Tern.Filesystem;

/// <summary>
/// Raises a debounced notification when a watched file changes on disk. Watcher events are only a hint:
/// callers must still compare content before acting, and again before saving.
/// </summary>
public sealed class FileChangeMonitor : IDisposable
{
    private static readonly object Gate = new();
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly Dictionary<string, DirectoryWatch> Directories = new(PathComparer);

    private readonly string _fileName;
    private readonly TimeSpan _debounce;
    private readonly DirectoryWatch _directory;
    private int _disposed;

    public FileChangeMonitor(string path, TimeSpan? debounce = null)
    {
        var fullPath = Path.GetFullPath(path);
        _fileName = Path.GetFileName(fullPath);
        _debounce = debounce ?? TimeSpan.FromMilliseconds(250);
        if (_debounce < TimeSpan.Zero && _debounce != Timeout.InfiniteTimeSpan
            || _debounce.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(debounce));
        var directory = Path.GetDirectoryName(fullPath)!;
        lock (Gate)
        {
            if (!Directories.TryGetValue(directory, out var watch))
            {
                watch = new DirectoryWatch(directory);
                Directories.Add(directory, watch);
            }
            _directory = watch;
            watch.Add(this);
        }
    }

    /// <summary>Raised on a thread-pool thread; marshal to the UI thread before touching UI state.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised when the directory watcher reports an error; callers should also check current disk state.</summary>
    public event EventHandler<ErrorEventArgs>? MonitoringError;

    internal object DirectoryWatchIdentity => _directory;
    internal static int DirectoryWatchCount { get { lock (Gate) return Directories.Count; } }
    internal static bool IsWatchingDirectory(string path) { lock (Gate) return Directories.ContainsKey(Path.GetFullPath(path)); }
    internal void SimulateWatcherError(Exception exception) => _directory.OnError(this, new ErrorEventArgs(exception));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        DirectoryWatch? toDispose = null;
        lock (Gate)
        {
            _directory.Remove(this);
            if (_directory.IsEmpty)
            {
                Directories.Remove(_directory.Path);
                _directory.Retire();
                toDispose = _directory;
            }
        }
        toDispose?.Dispose();
    }

    private void NotifyChanged()
    {
        if (Volatile.Read(ref _disposed) == 0) Changed?.Invoke(this, EventArgs.Empty);
    }

    private void NotifyError(ErrorEventArgs error)
    {
        if (Volatile.Read(ref _disposed) == 0) MonitoringError?.Invoke(this, error);
    }

    private sealed class DirectoryWatch : IDisposable
    {
        private readonly FileSystemWatcher _watcher;
        private readonly Timer _timer;
        private readonly Dictionary<string, HashSet<FileChangeMonitor>> _monitors = new(PathComparer);
        private readonly Dictionary<FileChangeMonitor, long> _pending = [];
        private bool _retired;

        public DirectoryWatch(string path)
        {
            Path = path;
            _watcher = new FileSystemWatcher(path)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                IncludeSubdirectories = false,
            };
            _timer = new Timer(OnTimer, null, Timeout.Infinite, Timeout.Infinite);
            _watcher.Changed += OnFileEvent;
            _watcher.Created += OnFileEvent;
            _watcher.Deleted += OnFileEvent;
            _watcher.Renamed += OnRenamed;
            _watcher.Error += OnError;
            try { _watcher.EnableRaisingEvents = true; }
            catch { _timer.Dispose(); _watcher.Dispose(); throw; }
        }

        public string Path { get; }
        public bool IsEmpty => _monitors.Count == 0;

        public void Add(FileChangeMonitor monitor)
        {
            if (!_monitors.TryGetValue(monitor._fileName, out var entries))
                _monitors.Add(monitor._fileName, entries = []);
            entries.Add(monitor);
        }

        public void Remove(FileChangeMonitor monitor)
        {
            if (_monitors.TryGetValue(monitor._fileName, out var entries))
            {
                entries.Remove(monitor);
                if (entries.Count == 0) _monitors.Remove(monitor._fileName);
            }
            if (_pending.Remove(monitor)) ArmTimer();
        }

        public void Retire() => _retired = true;

        public void Dispose()
        {
            _watcher.Dispose();
            _timer.Dispose();
        }

        private void OnFileEvent(object sender, FileSystemEventArgs e)
        {
            lock (Gate)
            {
                if (_retired) return;
                ScheduleName(e.Name);
                ArmTimer();
            }
        }

        private void OnRenamed(object sender, RenamedEventArgs e)
        {
            lock (Gate)
            {
                if (_retired) return;
                ScheduleName(e.OldName);
                ScheduleName(e.Name);
                ArmTimer();
            }
        }

        internal void OnError(object sender, ErrorEventArgs error)
        {
            FileChangeMonitor[] monitors;
            lock (Gate)
            {
                if (_retired) return;
                monitors = _monitors.Values.SelectMany(entries => entries).ToArray();
                foreach (var monitor in monitors) Schedule(monitor);
                ArmTimer();
            }
            foreach (var monitor in monitors) monitor.NotifyError(error);
        }

        private void ScheduleName(string? name)
        {
            if (name is null)
            {
                foreach (var monitor in _monitors.Values.SelectMany(entries => entries)) Schedule(monitor);
            }
            else if (_monitors.TryGetValue(name, out var entries))
                foreach (var monitor in entries) Schedule(monitor);
        }

        private void Schedule(FileChangeMonitor monitor)
        {
            if (monitor._debounce == Timeout.InfiniteTimeSpan) return;
            _pending[monitor] = Stopwatch.GetTimestamp() + (long)(monitor._debounce.TotalSeconds * Stopwatch.Frequency);
        }

        private void ArmTimer()
        {
            if (_retired || _pending.Count == 0)
            {
                _timer.Change(Timeout.Infinite, Timeout.Infinite);
                return;
            }
            var remaining = Math.Max(0, _pending.Values.Min() - Stopwatch.GetTimestamp());
            var milliseconds = (long)Math.Ceiling(remaining * 1000d / Stopwatch.Frequency);
            _timer.Change(TimeSpan.FromMilliseconds(Math.Min(milliseconds, uint.MaxValue - 1)), Timeout.InfiniteTimeSpan);
        }

        private void OnTimer(object? state)
        {
            FileChangeMonitor[] ready;
            lock (Gate)
            {
                if (_retired) return;
                var now = Stopwatch.GetTimestamp();
                ready = _pending.Where(pair => pair.Value <= now).Select(pair => pair.Key).ToArray();
                foreach (var monitor in ready) _pending.Remove(monitor);
                ArmTimer();
            }
            foreach (var monitor in ready) monitor.NotifyChanged();
        }
    }
}
