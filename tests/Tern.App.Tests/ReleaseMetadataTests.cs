using System.Text.RegularExpressions;

namespace Tern.App.Tests;

public sealed class ReleaseMetadataTests
{
    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Tern.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    [Fact]
    public void Development_version_is_consistent_and_stays_unreleased()
    {
        var root = Root();
        var props = File.ReadAllText(Path.Combine(root, "Directory.Build.props"));
        var version = Regex.Match(props, @"<Version>([^<]+)</Version>").Groups[1].Value;
        Assert.Equal("1.0.7", version);

        var notesPath = Path.Combine(root, "docs", "release-notes-" + version + ".md");
        Assert.True(File.Exists(notesPath));
        Assert.Contains("(unreleased)", File.ReadLines(notesPath).First(), StringComparison.OrdinalIgnoreCase);

        var row = File.ReadLines(Path.Combine(root, "CHANGELOG.md")).Single(line => line.StartsWith("| [" + version + "]", StringComparison.Ordinal));
        Assert.Contains("release-notes-" + version + ".md", row, StringComparison.Ordinal);
        Assert.Contains("Unreleased", row, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\b(19|20)\d\d\b", row);

        var readme = File.ReadAllText(Path.Combine(root, "README.md"));
        Assert.Contains("current development version is **" + version + "**", readme, StringComparison.Ordinal);
        Assert.Contains("not an authorized release", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_changelog_link_resolves_and_notes_describe_the_shipped_library_work()
    {
        var root = Root();
        var changelog = File.ReadAllText(Path.Combine(root, "CHANGELOG.md"));
        foreach (Match link in Regex.Matches(changelog, @"\]\((docs/[^)]+)\)"))
            Assert.True(File.Exists(Path.Combine(root, link.Groups[1].Value)), link.Groups[1].Value);

        var notes = File.ReadAllText(Path.Combine(root, "docs", "release-notes-1.0.7.md"));
        Assert.Contains("drag", notes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("highlight", notes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("tab strip", notes, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("100,000 files open the tree in about two seconds", notes, StringComparison.Ordinal);
    }
}
