namespace Tern.Tests.Shared;

/// <summary>
/// Where tests save screenshots and exports. By default this is a temporary folder removed when the test process ends,
/// so test runs add nothing to the repository. Set TERN_TEST_OUTPUT to keep the files, as the documentation capture does.
/// </summary>
internal static class TestOutput
{
    private static readonly string Root = Resolve(Environment.GetEnvironmentVariable("TERN_TEST_OUTPUT"), Path.GetTempPath());

    public static string Folder(params string[] parts)
    {
        var folder = Path.Combine([Root, .. parts]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    internal static string Resolve(string? kept, string temporaryPath)
    {
        if (kept is { Length: > 0 }) return Path.GetFullPath(kept);
        var parent = Path.Combine(temporaryPath, "tern-test-output");
        var root = Path.Combine(parent, $"{Environment.ProcessId}-{Guid.NewGuid():N}");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => TryDelete(root);
        return root;
    }

    private static void TryDelete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
