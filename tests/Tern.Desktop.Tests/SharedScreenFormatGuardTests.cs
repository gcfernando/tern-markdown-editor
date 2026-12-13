using System.Text.RegularExpressions;

namespace Tern.Desktop.Tests;

/// <summary>Every dialog window must be built by the shared scaffolding so all screens look and behave the same.</summary>
public sealed class SharedScreenFormatGuardTests
{
    private static string ViewsFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Tern.Desktop", "Views"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "src", "Tern.Desktop", "Views");
    }

    [Fact]
    public void Every_dialog_window_uses_the_shared_setup()
    {
        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(ViewsFolder(), "*Window*.cs"))
        {
            var text = File.ReadAllText(file);
            if (file.EndsWith("MainWindow.axaml.cs", StringComparison.Ordinal) || !Regex.IsMatch(text, @"class\s+\w+\s*:\s*Window\b")) continue;
            if (!text.Contains("DialogParts.Setup", StringComparison.Ordinal) && !text.Contains("SetupWizard", StringComparison.Ordinal))
                offenders.Add(Path.GetFileName(file));
        }
        Assert.True(offenders.Count == 0, "Windows bypassing the shared setup: " + string.Join(", ", offenders));
    }

    [Fact]
    public void Dialog_windows_never_enable_minimize()
    {
        var offenders = Directory.EnumerateFiles(ViewsFolder(), "*.cs")
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"CanMinimize\s*=\s*true"))
            .Select(Path.GetFileName).ToList();
        Assert.True(offenders.Count == 0, "Minimize enabled in: " + string.Join(", ", offenders));
    }
}
