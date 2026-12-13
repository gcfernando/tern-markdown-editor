namespace Tern.App.Shell;

public enum LibraryDropEffect
{
    None,
    Move,
    Copy,
}

/// <summary>Windows File Explorer rules for dropping Library files and folders onto a folder.</summary>
public static class LibraryDrop
{
    /// <summary>
    /// Ctrl copies and Shift moves; with no modifier the item moves within a drive and copies across drives.
    /// Ctrl+Shift or Alt would create a link, which the Library does not offer.
    /// </summary>
    public static LibraryDropEffect EffectFor(bool ctrl, bool shift, bool alt, bool sameDrive)
    {
        if (alt || ctrl && shift) return LibraryDropEffect.None;
        if (ctrl) return LibraryDropEffect.Copy;
        if (shift) return LibraryDropEffect.Move;
        return sameDrive ? LibraryDropEffect.Move : LibraryDropEffect.Copy;
    }

    public static bool SameDrive(string first, string second) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(first)), Path.GetPathRoot(Path.GetFullPath(second)), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The effect that applies when <paramref name="source"/> is dropped on <paramref name="folder"/>:
    /// <see cref="LibraryDropEffect.None"/> for a folder into itself or a descendant, or a move into the folder it is already in.
    /// </summary>
    public static LibraryDropEffect Evaluate(string source, string folder, LibraryDropEffect requested)
    {
        if (requested == LibraryDropEffect.None || string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(folder)) return LibraryDropEffect.None;
        var from = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var into = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (string.Equals(from, into, StringComparison.OrdinalIgnoreCase)) return LibraryDropEffect.None;
        if (into.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return LibraryDropEffect.None;
        var parent = Path.GetDirectoryName(from);
        if (requested == LibraryDropEffect.Move && parent is not null && string.Equals(parent, into, StringComparison.OrdinalIgnoreCase)) return LibraryDropEffect.None;
        return requested;
    }
}
