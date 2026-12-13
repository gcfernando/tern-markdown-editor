using Tern.Markdown;
using Tern.Workspaces;

namespace Tern.App.Shell;

/// <summary>A worker-built hint; file operations must still validate their targets.</summary>
public sealed class WorkspaceLinkHealth
{
    internal readonly record struct ImageKey(string SourcePath, int Line, string Destination);

    internal sealed class ImageKeyComparer : IEqualityComparer<ImageKey>
    {
        public bool Equals(ImageKey x, ImageKey y) =>
            WorkspacePaths.Comparer.Equals(x.SourcePath, y.SourcePath)
            && x.Line == y.Line && string.Equals(x.Destination, y.Destination, StringComparison.Ordinal);

        public int GetHashCode(ImageKey value) =>
            HashCode.Combine(WorkspacePaths.Comparer.GetHashCode(value.SourcePath), value.Line,
                StringComparer.Ordinal.GetHashCode(value.Destination));
    }

    private readonly Dictionary<ImageKey, bool> _selectedImages;

    internal WorkspaceLinkHealth(IEnumerable<ResolvedLink> brokenLinks, Dictionary<ImageKey, bool> selectedImages)
    {
        BrokenLinks = Array.AsReadOnly(brokenLinks.ToArray());
        _selectedImages = selectedImages;
    }

    public IReadOnlyList<ResolvedLink> BrokenLinks { get; }

    public bool? SelectedImageAvailable(string sourcePath, LinkInfo link) =>
        _selectedImages.TryGetValue(new ImageKey(sourcePath, link.Line, link.Destination), out var available) ? available : null;
}
