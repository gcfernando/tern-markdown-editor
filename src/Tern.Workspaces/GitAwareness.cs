using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using Tern.Filesystem;

namespace Tern.Workspaces;

public enum GitFileState { Modified, Untracked, Added, Deleted }
public sealed record GitSnapshot(string? RepositoryRoot, IReadOnlyDictionary<string, GitFileState> Files);

public static partial class GitAwareness
{
    private const int MaximumGitOutputBytes = 8 * 1024 * 1024;
    private static readonly UTF8Encoding StrictGitUtf8 = new(false, true);
    private static readonly Meter GitMeter = new("Tern.Workspaces.Git");
    private static readonly Counter<long> GitProcessCounter = GitMeter.CreateCounter<long>("tern.git.process");

    public static Task<GitSnapshot> ReadAsync(string folder, CancellationToken cancellationToken = default) =>
        ReadAsync(folder, HasRepositoryAncestor, cancellationToken);

    internal static async Task<GitSnapshot> ReadAsync(string folder, Func<string, bool> repositoryProbe, CancellationToken cancellationToken)
    {
        var root = await FindRepositoryRootAsync(folder, repositoryProbe, cancellationToken).ConfigureAwait(false);
        return root is null ? new(null, new Dictionary<string, GitFileState>(WorkspacePaths.Comparer))
            : await ReadStatusAsync(folder, root, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<GitSnapshot> ReadStatusAsync(string folder, string root, CancellationToken cancellationToken)
    {
        var files = new Dictionary<string, GitFileState>(WorkspacePaths.Comparer);
        var status = await RunAsync(folder, ["status", "--porcelain=v1", "-z", "--untracked-files=all", "--ignore-submodules=all", "--", "."], cancellationToken).ConfigureAwait(false);
        EnsureSuccess(status);
        var entries = status.Output.Split('\0');
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry.Length < 4) continue;
            var path = Path.GetFullPath(Path.Combine(root, entry[3..]));
            if (!IsInside(root, path)) throw new IOException("Git returned a path outside its repository.");
            files[path] = ClassifyStatus(entry[0], entry[1]);
            if (entry[0] is 'R' or 'C' || entry[1] is 'R' or 'C') i++;
        }
        return new(root, files);
    }

    private static GitFileState ClassifyStatus(char index, char worktree)
    {
        if (index == '?' && worktree == '?') return GitFileState.Untracked;
        if (index == 'U' || worktree == 'U' || index == worktree && (index is 'A' or 'D'))
            return GitFileState.Modified;
        if (index == 'D' || worktree == 'D') return GitFileState.Deleted;
        if (index == 'A' || worktree == 'A') return GitFileState.Added;
        return GitFileState.Modified;
    }

    /// <summary>A bounded, short-lived repository identity cache for repeated status polling.</summary>
    public sealed class StatusSession
    {
        private const int MaximumEntries = 128;
        private const long MaximumConfigBytes = 256 * 1024;
        private static readonly TimeSpan IdentityLifetime = TimeSpan.FromSeconds(30);
        private readonly object _gate = new();
        private readonly Dictionary<string, Entry> _entries = new(WorkspacePaths.Comparer);

        private sealed record Entry(Marker Marker, string Root, Configuration Configuration, long VerifiedAt);
        private sealed record Marker(string Path, FileAttributes Attributes, DateTime CreatedUtc,
            DateTime ModifiedUtc, long Length, DateTime ConfigModifiedUtc, long ConfigLength, string? LinkTarget, bool Cacheable);
        private sealed record GitEnvironment(string? Global, string? System, string? NoSystem,
            string? Home, string? Xdg, string? UserProfile, string? HomeDrive, string? HomePath, string OverridesDigest);
        private sealed record ConfigFile(string Path, bool Exists, FileAttributes Attributes, DateTime CreatedUtc,
            DateTime ModifiedUtc, long Length, string? Digest);
        private sealed record Configuration(GitEnvironment Environment, ConfigFile[] Files);

        public async Task<GitSnapshot> ReadAsync(string folder, CancellationToken cancellationToken = default)
        {
            folder = WorkspacePaths.Normalize(folder);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                var marker = await Task.Run(() => FindMarker(folder), cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (marker is null)
                {
                    lock (_gate) _entries.Remove(folder);
                    return new(null, new Dictionary<string, GitFileState>(WorkspacePaths.Comparer));
                }

                Entry? cached;
                lock (_gate)
                    cached = marker.Cacheable && _entries.TryGetValue(folder, out var entry) && entry.Marker == marker
                        && Stopwatch.GetElapsedTime(entry.VerifiedAt) < IdentityLifetime ? entry : null;
                string? root = null;
                Configuration? configuration = null;
                if (cached is not null && await Task.Run(() => IsCurrent(folder, marker, cached.Configuration), cancellationToken).ConfigureAwait(false))
                {
                    root = cached.Root;
                    configuration = cached.Configuration;
                }
                if (root is null)
                {
                    lock (_gate) _entries.Remove(folder);
                    if (marker.Cacheable)
                        configuration = await ReadConfigurationAsync(folder, marker, cancellationToken).ConfigureAwait(false);
                    var result = await RunAsync(folder, ["rev-parse", "--show-toplevel"], cancellationToken).ConfigureAwait(false);
                    EnsureSuccess(result);
                    root = Path.GetFullPath(result.Output.TrimEnd('\r', '\n'));
                    if (!await Task.Run(() => IsCurrent(folder, marker, configuration), cancellationToken).ConfigureAwait(false))
                    {
                        lock (_gate) _entries.Remove(folder);
                        continue;
                    }
                    if (configuration is not null && WorkspacePaths.PathsEqual(root, Path.GetDirectoryName(marker.Path)!))
                    {
                        lock (_gate)
                        {
                            if (_entries.Count >= MaximumEntries && !_entries.ContainsKey(folder))
                                _entries.Remove(_entries.MinBy(pair => pair.Value.VerifiedAt).Key);
                            _entries[folder] = new(marker, root, configuration, Stopwatch.GetTimestamp());
                        }
                    }
                }

                try
                {
                    var snapshot = await ReadStatusAsync(folder, root, cancellationToken).ConfigureAwait(false);
                    if (await Task.Run(() => IsCurrent(folder, marker, configuration), cancellationToken).ConfigureAwait(false))
                    {
                        if (configuration is not null) return snapshot;
                        var verify = await RunAsync(folder, ["rev-parse", "--show-toplevel"], cancellationToken).ConfigureAwait(false);
                        EnsureSuccess(verify);
                        if (WorkspacePaths.PathsEqual(root, verify.Output.TrimEnd('\r', '\n'))
                            && await Task.Run(() => FindMarker(folder) == marker, cancellationToken).ConfigureAwait(false))
                            return snapshot;
                    }
                }
                catch (IOException)
                {
                    lock (_gate) _entries.Remove(folder);
                    throw;
                }
                lock (_gate) _entries.Remove(folder);
            }
            throw new IOException("The Git repository changed while its status was being read. Try again.");
        }

        private static async Task<Configuration?> ReadConfigurationAsync(string folder, Marker marker, CancellationToken token)
        {
            var environment = CurrentEnvironment();
            if (environment is null) return null;
            var global = RunAsync(folder, ["var", "GIT_CONFIG_GLOBAL"], token);
            var system = RunAsync(folder, ["var", "GIT_CONFIG_SYSTEM"], token);
            await Task.WhenAll(global, system).ConfigureAwait(false);
            var globalResult = await global.ConfigureAwait(false);
            var systemResult = await system.ConfigureAwait(false);
            if (globalResult.ExitCode != 0 || systemResult.ExitCode != 0
                || string.IsNullOrWhiteSpace(globalResult.Output) || string.IsNullOrWhiteSpace(systemResult.Output)) return null;

            string[] paths;
            try
            {
                paths = globalResult.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Concat(systemResult.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    .Select(path => Path.GetFullPath(path.TrimEnd('\r'), folder))
                    .Concat([Path.Combine(marker.Path, "config"), Path.Combine(marker.Path, "config.worktree")])
                    .Distinct(WorkspacePaths.Comparer).ToArray();
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
            var before = await Task.Run(() => CaptureFiles(paths), token).ConfigureAwait(false);
            if (before is null) return null;

            // Any include can change the worktree without changing the including file.
            var includes = await RunAsync(folder, ["config", "--no-includes", "--name-only", "--get-regexp", @"^include(if\..*)?\.path$"], token).ConfigureAwait(false);
            if (includes.ExitCode != 1 || CurrentEnvironment() != environment) return null;
            var after = await Task.Run(() => CaptureFiles(paths), token).ConfigureAwait(false);
            return after is not null && before.SequenceEqual(after) ? new(environment, after) : null;
        }

        private static bool IsCurrent(string folder, Marker marker, Configuration? configuration)
        {
            if (FindMarker(folder) != marker) return false;
            if (configuration is null) return true;
            if (CurrentEnvironment() != configuration.Environment) return false;
            var current = CaptureFiles(configuration.Files.Select(file => file.Path));
            return current is not null && configuration.Files.SequenceEqual(current);
        }

        private static GitEnvironment? CurrentEnvironment()
        {
            string? Get(string name) => Environment.GetEnvironmentVariable(name);
            string[] unsafeNames =
            [
                "GIT_DIR", "GIT_WORK_TREE", "GIT_COMMON_DIR", "GIT_NAMESPACE", "GIT_CONFIG",
                "GIT_CEILING_DIRECTORIES", "GIT_DISCOVERY_ACROSS_FILESYSTEM"
            ];
            if (unsafeNames.Any(name => !string.IsNullOrEmpty(Get(name)))) return null;
            var countText = Get("GIT_CONFIG_COUNT");
            var overrideCount = 0;
            if (countText is not null && (!int.TryParse(countText, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out overrideCount) || overrideCount > 128)) return null;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var totalLength = 0;
            bool Add(string? value)
            {
                if (value is null || value.Length > 256 * 1024 || (totalLength += value.Length) > 1024 * 1024) return false;
                var bytes = Encoding.UTF8.GetBytes(value);
                hash.AppendData(BitConverter.GetBytes(bytes.Length));
                hash.AppendData(bytes);
                return true;
            }
            if (!Add(countText ?? "") || !Add(Get("GIT_CONFIG_PARAMETERS") ?? "")) return null;
            for (var index = 0; index < overrideCount; index++)
                if (!Add(Get($"GIT_CONFIG_KEY_{index}")) || !Add(Get($"GIT_CONFIG_VALUE_{index}"))) return null;
            return new(Get("GIT_CONFIG_GLOBAL"), Get("GIT_CONFIG_SYSTEM"), Get("GIT_CONFIG_NOSYSTEM"),
                Get("HOME"), Get("XDG_CONFIG_HOME"), Get("USERPROFILE"), Get("HOMEDRIVE"), Get("HOMEPATH"),
                Convert.ToHexString(hash.GetHashAndReset()));
        }

        private static ConfigFile[]? CaptureFiles(IEnumerable<string> paths)
        {
            var result = new List<ConfigFile>();
            foreach (var path in paths)
            {
                try
                {
                    FileAttributes attributes;
                    try { attributes = File.GetAttributes(path); }
                    catch (FileNotFoundException) { result.Add(new(path, false, default, default, default, 0, null)); continue; }
                    catch (DirectoryNotFoundException) { result.Add(new(path, false, default, default, default, 0, null)); continue; }
                    if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 || CloudFiles.IsOnlineOnly(attributes))
                        return null;
                    var info = new FileInfo(path);
                    if (info.Length > MaximumConfigBytes) return null;
                    var created = info.CreationTimeUtc;
                    var modified = info.LastWriteTimeUtc;
                    var length = info.Length;
                    using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[8192];
                    long readTotal = 0;
                    while (true)
                    {
                        var read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, MaximumConfigBytes + 1 - readTotal));
                        if (read == 0) break;
                        readTotal += read;
                        if (readTotal > MaximumConfigBytes) return null;
                        hash.AppendData(buffer, 0, read);
                    }
                    var digest = Convert.ToHexString(hash.GetHashAndReset());
                    info.Refresh();
                    if (!info.Exists || info.Attributes != attributes || info.CreationTimeUtc != created
                        || info.LastWriteTimeUtc != modified || info.Length != length || readTotal != length)
                        return null;
                    result.Add(new(path, true, attributes, created, modified, length, digest));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                { return null; }
            }
            return result.ToArray();
        }

        public void RetainScopes(IEnumerable<string> scopes)
        {
            var retained = scopes.Select(WorkspacePaths.Normalize).ToHashSet(WorkspacePaths.Comparer);
            lock (_gate)
                foreach (var old in _entries.Keys.Where(path => !retained.Contains(path)).ToArray())
                    _entries.Remove(old);
        }

        private static Marker? FindMarker(string folder)
        {
            for (var current = new DirectoryInfo(folder); current is not null; current = current.Parent)
            {
                var path = Path.Combine(current.FullName, ".git");
                FileAttributes attributes;
                try { attributes = File.GetAttributes(path); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }

                var directory = (attributes & FileAttributes.Directory) != 0;
                FileSystemInfo info = directory ? new DirectoryInfo(path) : new FileInfo(path);
                info.Refresh();
                var config = directory ? new FileInfo(Path.Combine(path, "config")) : null;
                config?.Refresh();
                return new(path, attributes, info.CreationTimeUtc, directory ? default : info.LastWriteTimeUtc,
                    info is FileInfo file ? file.Length : 0, config?.Exists == true ? config.LastWriteTimeUtc : default,
                    config?.Exists == true ? config.Length : 0,
                    (attributes & FileAttributes.ReparsePoint) != 0 ? info.LinkTarget : null,
                    directory && (attributes & FileAttributes.ReparsePoint) == 0 && config?.Exists == true
                        && (config.Attributes & FileAttributes.ReparsePoint) == 0);
            }
            return null;
        }
    }

    public static async Task<string> ReadHeadTextAsync(string path, CancellationToken cancellationToken = default)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var root = await FindRepositoryRootAsync(folder, HasRepositoryAncestor, cancellationToken).ConfigureAwait(false)
            ?? throw new IOException("This file is not in a Git repository.");
        var relative = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
        if (!IsInside(root, Path.GetFullPath(path))) throw new IOException("The file is outside the Git repository.");
        var head = await RunAsync(root, ["rev-parse", "--verify", "--quiet", "HEAD"], cancellationToken).ConfigureAwait(false);
        if (head.ExitCode == 1) return string.Empty;
        EnsureSuccess(head);
        // A missing HEAD path is an added/untracked file, not a failed comparison.
        return await ReadTreeTextAsync(root, head.Output.Trim(), relative, allowMissing: true, cancellationToken).ConfigureAwait(false)
            ?? string.Empty;
    }

    public static async Task<bool> IsRepositoryFolderAsync(string folder, CancellationToken token)
    {
        try { return await FindRepositoryRootAsync(folder, HasRepositoryAncestor, token).ConfigureAwait(false) is not null; }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return false; }
    }

    private static async Task<string?> FindRepositoryRootAsync(string folder, Func<string, bool> repositoryProbe, CancellationToken cancellationToken)
    {
        if (!await Task.Run(() => repositoryProbe(folder), cancellationToken).ConfigureAwait(false)) return null;
        var result = await RunAsync(folder, ["rev-parse", "--show-toplevel"], cancellationToken).ConfigureAwait(false);
        EnsureSuccess(result);
        return Path.GetFullPath(result.Output.TrimEnd('\r', '\n'));
    }

    private static bool IsInside(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    public static bool HasRepositoryAncestor(string folder)
    {
        for (var current = new DirectoryInfo(folder); current is not null; current = current.Parent)
            if (Directory.Exists(Path.Combine(current.FullName, ".git")) || File.Exists(Path.Combine(current.FullName, ".git"))) return true;
        return false;
    }

    private sealed record Result(int ExitCode, string Output, string Error);
    private sealed record ByteResult(int ExitCode, byte[] Output, string Error);
    private static void EnsureSuccess(Result result)
    {
        if (result.ExitCode != 0) throw new IOException("Git could not read this repository: " + result.Error.Trim());
    }

    private static async Task<Result> RunAsync(string folder, string[] arguments, CancellationToken cancellationToken)
    {
        var result = await RunBytesAsync(folder, arguments, cancellationToken).ConfigureAwait(false);
        try { return new(result.ExitCode, StrictGitUtf8.GetString(result.Output), result.Error); }
        catch (DecoderFallbackException ex) { throw new IOException("Git returned metadata that is not valid UTF-8.", ex); }
    }

    private static async Task<ByteResult> RunBytesAsync(string folder, string[] arguments, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        var start = new ProcessStartInfo("git")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in new[] { "--no-pager", "--no-optional-locks", "--literal-pathspecs", "-c", "core.fsmonitor=false", "-c", "core.untrackedCache=false", "-C", folder }.Concat(arguments))
            start.ArgumentList.Add(argument);
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GIT_NO_LAZY_FETCH"] = "1";
        using var process = new Process { StartInfo = start };
        var started = false;
        try
        {
            started = process.Start();
            if (started)
                GitProcessCounter.Add(1, new KeyValuePair<string, object?>("operation",
                    arguments[0] is "rev-parse" or "status" or "ls-tree" or "show" or "log" or "cat-file" ? arguments[0] : "other"));
            var output = ReadBoundedBytesAsync(process.StandardOutput.BaseStream, MaximumGitOutputBytes, timeout.Token);
            var error = ReadBoundedAsync(process.StandardError, 8192, timeout.Token);
            await Task.WhenAll(output, error, process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            return new(process.ExitCode, await output.ConfigureAwait(false), await error.ConfigureAwait(false));
        }
        catch (Win32Exception ex) { throw new IOException("Git is unavailable. Install Git to use repository markers and comparisons.", ex); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new IOException("Reading Git data timed out; no repository changes were made."); }
        finally
        {
            if (started) StopIfRunning(() => process.HasExited, () => process.Kill(entireProcessTree: true));
        }
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(Stream stream, int limit, CancellationToken token)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int count;
        while ((count = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
        {
            if (output.Length + count > limit) throw new IOException("The Git result is too large to display safely.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    /// <summary>Git can exit between the check and the kill. That must not replace the real result or error.</summary>
    internal static void StopIfRunning(Func<bool> hasExited, Action kill)
    {
        try { if (!hasExited()) kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException) { }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, int limit, CancellationToken token)
    {
        var text = new StringBuilder();
        var buffer = new char[8192];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
        {
            if (text.Length + count > limit) throw new IOException("The Git result is too large to display safely.");
            text.Append(buffer, 0, count);
        }
        return text.ToString();
    }
}
