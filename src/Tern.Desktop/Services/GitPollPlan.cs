using Tern.Workspaces;

namespace Tern.Desktop.Services;

internal static class GitPollPlan
{
    internal static IReadOnlyDictionary<string, string> Create(IEnumerable<string> roots, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(WorkspacePaths.Comparer);
        var scopes = new List<string>();
        foreach (var root in roots.Select(WorkspacePaths.Normalize).Distinct(WorkspacePaths.Comparer)
                     .OrderBy(path => path.Length))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var shared = scopes.FirstOrDefault(scope => WorkspacePaths.IsUnder(scope, root)
                && CanShare(scope, root, cancellationToken));
            result.Add(root, shared ?? root);
            if (shared is null) scopes.Add(root);
        }
        return result;
    }

    private static bool CanShare(string ancestor, string descendant, CancellationToken cancellationToken)
    {
        try
        {
            for (var current = new DirectoryInfo(descendant); current is not null; current = current.Parent)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((current.Attributes & FileAttributes.ReparsePoint) != 0) return false;
                if (WorkspacePaths.PathsEqual(current.FullName, ancestor)) return true;
                try
                {
                    _ = File.GetAttributes(Path.Combine(current.FullName, ".git"));
                    return false;
                }
                catch (FileNotFoundException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or ArgumentException or NotSupportedException)
        {
            return false;
        }
        return false;
    }
}
