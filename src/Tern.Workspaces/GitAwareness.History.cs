using System.Globalization;
using Tern.Filesystem;

namespace Tern.Workspaces;

public sealed record GitHistoryEntry(
    string CommitId, DateTimeOffset AuthoredAt, string Author, string Subject,
    string PathAtCommit, string Change, bool HasContent);

public sealed record GitHistoryCursor(string HeadId, int Offset, string PreviousPath);

public sealed record GitHistoryPage(
    string RepositoryRoot, IReadOnlyList<GitHistoryEntry> Entries, GitHistoryCursor? Next);

public static partial class GitAwareness
{
    private const int HistoryPageSize = 50;
    private const string HistoryMarker = "TERN-COMMIT";

    public static Task<GitHistoryPage> ReadHistoryAsync(
        string path, GitHistoryCursor? cursor = null, CancellationToken cancellationToken = default) =>
        ReadHistoryPageAsync(path, cursor, HistoryPageSize, cancellationToken);

    internal static async Task<GitHistoryPage> ReadHistoryPageAsync(
        string path, GitHistoryCursor? cursor, int pageSize, CancellationToken cancellationToken)
    {
        if (pageSize is < 1 or > HistoryPageSize) throw new ArgumentOutOfRangeException(nameof(pageSize));
        var fullPath = Path.GetFullPath(path);
        var folder = Path.GetDirectoryName(fullPath)!;
        var root = await FindRepositoryRootAsync(folder, HasRepositoryAncestor, cancellationToken).ConfigureAwait(false)
            ?? throw new IOException("This file is not in a Git repository.");
        if (!IsInside(root, fullPath)) throw new IOException("The file is outside the Git repository.");
        var relative = Path.GetRelativePath(root, fullPath).Replace(Path.DirectorySeparatorChar, '/');

        string headId;
        var previousPath = relative;
        var offset = 0;
        if (cursor is null)
        {
            var head = await RunAsync(root, ["rev-parse", "--verify", "--quiet", "HEAD"], cancellationToken).ConfigureAwait(false);
            if (head.ExitCode == 1) return new(root, [], null);
            EnsureSuccess(head);
            headId = head.Output.Trim();
        }
        else
        {
            headId = cursor.HeadId;
            offset = cursor.Offset;
            previousPath = cursor.PreviousPath;
            if (offset < 1 || !IsSafeGitPath(root, previousPath))
                throw new IOException("The Git history continuation is invalid. Reopen history and try again.");
        }
        if (!IsObjectId(headId)) throw new IOException("Git returned an invalid commit identifier.");

        if (offset > int.MaxValue - pageSize - 1)
            throw new IOException("The Git history continuation is too large. Reopen history and try again.");
        // Git applies --skip before following a rename, so re-read the bounded
        // prefix to preserve the same path traversal on every page.
        var result = await RunAsync(root,
            ["log", "--no-ext-diff", "--no-textconv", "--no-show-signature", "--no-notes",
                "--follow", "--find-renames", "--encoding=UTF-8", "--name-status", "-z", $"-n{offset + pageSize + 1}",
                "--format=format:%x00TERN-COMMIT%x00%H%x00%aI%x00%an%x00%s%x00", headId, "--", relative],
            cancellationToken).ConfigureAwait(false);
        EnsureSuccess(result);

        var entries = ParseHistory(root, result.Output, relative, offset, previousPath, pageSize,
            out var nextPath, out var hasMore);
        var next = hasMore ? new GitHistoryCursor(headId, checked(offset + entries.Count), nextPath) : null;
        return new(root, entries, next);
    }

    public static async Task<string> ReadRevisionTextAsync(
        string repositoryRoot, GitHistoryEntry entry, CancellationToken cancellationToken = default)
    {
        if (!entry.HasContent)
            throw new IOException("This commit deleted the file, so it has no file contents to compare.");
        return await ReadTreeTextAsync(Path.GetFullPath(repositoryRoot), entry.CommitId, entry.PathAtCommit,
            allowMissing: false, cancellationToken).ConfigureAwait(false)
            ?? throw new IOException("This file is not present in the selected commit.");
    }

    private static async Task<string?> ReadTreeTextAsync(
        string root, string commit, string relative, bool allowMissing, CancellationToken cancellationToken)
    {
        if (!IsObjectId(commit) || !IsSafeGitPath(root, relative))
            throw new IOException("The Git revision or file path is invalid.");
        var tree = await RunAsync(root, ["ls-tree", "-l", "-z", commit, "--", relative], cancellationToken).ConfigureAwait(false);
        EnsureSuccess(tree);
        if (tree.Output.Length == 0)
        {
            if (allowMissing) return null;
            throw new IOException("This file is not present in the selected commit.");
        }
        var records = tree.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (records.Length != 1) throw new IOException("Git returned an unexpected file listing.");
        var tab = records[0].IndexOf('\t');
        var metadata = tab < 0 ? [] : records[0][..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var returnedPath = tab < 0 ? string.Empty : records[0][(tab + 1)..];
        if (metadata.Length != 4 || !WorkspacePaths.Comparer.Equals(returnedPath, relative)
            || metadata[1] != "blob" || metadata[0] is not ("100644" or "100755") || !IsObjectId(metadata[2]))
            throw new IOException("The selected revision is not a regular Git file.");
        if (!long.TryParse(metadata[3], NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length < 0)
            throw new IOException("Git could not determine the size of the selected file.");
        if (length > MaximumGitOutputBytes)
            throw new IOException("The Git version is too large to display safely.");

        var blob = await RunBytesAsync(root, ["cat-file", "blob", metadata[2]], cancellationToken).ConfigureAwait(false);
        if (blob.ExitCode != 0) throw new IOException("Git could not read this revision: " + blob.Error.Trim());
        var decoded = TextFileCodec.Decode(blob.Output);
        if (!decoded.IsLossless)
            throw new IOException("The committed file is binary or its text encoding cannot be determined safely.");
        return decoded.Text;
    }

    private static List<GitHistoryEntry> ParseHistory(
        string root, string output, string initialPath, int offset, string expectedPath, int limit,
        out string nextPath, out bool hasMore)
    {
        var tokens = output.Split('\0');
        var entries = new List<GitHistoryEntry>(limit);
        var currentPath = initialPath;
        var index = 0;
        var seen = 0;
        hasMore = false;
        while (index < tokens.Length)
        {
            while (index < tokens.Length && tokens[index].Length == 0) index++;
            if (index == tokens.Length) break;
            if (tokens[index++] != HistoryMarker || index + 4 > tokens.Length)
                throw new IOException("Git returned an incomplete history record.");
            var commit = tokens[index++];
            var date = tokens[index++];
            var author = tokens[index++];
            var subject = tokens[index++];
            if (!IsObjectId(commit) || !DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var authoredAt))
                throw new IOException("Git returned invalid history metadata.");
            if (seen == offset && !WorkspacePaths.Comparer.Equals(currentPath, expectedPath))
                throw new IOException("The Git history changed while loading older versions. Reopen history and try again.");
            if (seen == offset + limit) { hasMore = true; break; }

            var pathAtCommit = currentPath;
            var olderPath = currentPath;
            var change = "Changed";
            var hasContent = true;
            while (index < tokens.Length)
            {
                var status = tokens[index].TrimStart('\r', '\n');
                if (status.Length == 0) { index++; continue; }
                if (status == HistoryMarker) break;
                index++;
                if (status[0] is not ('A' or 'M' or 'D' or 'R' or 'C' or 'T' or 'U' or 'X' or 'B')
                    || index >= tokens.Length)
                    throw new IOException("Git returned an invalid history change.");
                var first = tokens[index++];
                if (!IsSafeGitPath(root, first)) throw new IOException("Git returned an unsafe historical path.");
                var second = status[0] is 'R' or 'C' && index < tokens.Length ? tokens[index++] : null;
                if (status[0] is 'R' or 'C' && (second is null || !IsSafeGitPath(root, second)))
                    throw new IOException("Git returned an invalid historical rename.");
                var affected = second ?? first;
                if (!WorkspacePaths.Comparer.Equals(affected, currentPath)) continue;
                pathAtCommit = affected;
                change = status[0] switch
                {
                    'A' => "Added",
                    'D' => "Deleted",
                    'R' => "Renamed",
                    'C' => "Copied",
                    'T' => "Type changed",
                    _ => "Changed"
                };
                hasContent = status[0] != 'D';
                if (status[0] == 'R') olderPath = first;
            }
            if (seen >= offset)
                entries.Add(new(commit, authoredAt, author, subject, pathAtCommit, change, hasContent));
            seen++;
            currentPath = olderPath;
        }
        if (offset > 0 && seen <= offset)
            throw new IOException("The Git history changed while loading older versions. Reopen history and try again.");
        nextPath = currentPath;
        return entries;
    }

    private static bool IsObjectId(string value) =>
        value.Length is 40 or 64 && value.All(character => char.IsAsciiHexDigit(character));

    private static bool IsSafeGitPath(string root, string path)
    {
        if (string.IsNullOrEmpty(path) || Path.IsPathRooted(path)) return false;
        try { return IsInside(root, Path.GetFullPath(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)))); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }
}
