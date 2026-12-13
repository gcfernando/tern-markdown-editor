namespace Tern.Desktop.Services;

/// <summary>Fixed lock stripes keep same-file operations serialized without retaining every path.</summary>
internal static class ProfileStorageLocks
{
    private static readonly object[] Gates = Enumerable.Range(0, 128).Select(_ => new object()).ToArray();

    public static object For(string path)
    {
        var hash = unchecked((uint)StringComparer.OrdinalIgnoreCase.GetHashCode(Path.GetFullPath(path)));
        return Gates[hash % (uint)Gates.Length];
    }
}
