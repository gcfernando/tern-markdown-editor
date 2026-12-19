using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using Tern.App.Explore;
using Tern.App.Shell;

namespace Tern.Desktop.Tests;

/// <summary>Copies the repository's own .md files, asks positive and false questions, and prints a score report.</summary>
public sealed partial class ExploreAccuracyTests(ITestOutputHelper output)
{
    private static readonly string[] Skipped = ["bin", "obj", "artifacts", ".runtime", "TestMe", ".git", "node_modules", "Tern_Requirment"];

    [GeneratedRegex(@"^#{1,3}\s+(.+?)\s*#*\s*$", RegexOptions.Multiline)]
    private static partial Regex HeadingRegex();

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Tern.slnx")) && !Directory.Exists(Path.Combine(d.FullName, "src", "Tern.App"))) d = d.Parent;
        return d!.FullName;
    }

    [AvaloniaFact]
    public async Task Positive_and_false_questions_over_the_repository_markdown_score_report()
    {
        var root = RepoRoot();
        using var f = new DesktopFixture();
        var report = new StringBuilder();
        void Say(string s) { report.AppendLine(s); output.WriteLine(s); }

        var files = Directory.EnumerateFiles(root, "*.md", SearchOption.AllDirectories)
            .Where(p => !Path.GetRelativePath(root, p).Split(Path.DirectorySeparatorChar).Any(s => Skipped.Contains(s, StringComparer.OrdinalIgnoreCase)))
            .ToList();
        var content = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in files)
        {
            var rel = Path.GetRelativePath(root, p).Replace('\\', '/');
            var dest = Path.Combine(f.Docs, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var text = File.ReadAllText(p);
            File.WriteAllText(dest, text);
            content[rel] = text;
        }

        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var ws = f.Shell.Workspace!;
        for (var i = 0; i < 400 && ws.ContentReadiness == WorkspaceContentReadiness.Preparing; i++) await Task.Delay(50);
        ExploreTarget[] targets = [new ExploreTarget(ws, "")];

        Say($"CORPUS: {content.Count} markdown files from the Tern repo");
        Say("");
        Say("=== POSITIVE QUESTIONS (answer exists; PASS = a file that has that heading is in the top 3) ===");

        var questions = File.ReadAllLines(Path.Combine(root, "tests", "Fixtures", "ExploreAccuracyHeadings.txt"));
        Assert.Equal(60, questions.Length);
        var owned = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rel, text) in content)
        {
            foreach (var h in HeadingRegex().Matches(text).Select(m => Regex.Replace(m.Groups[1].Value, @"[`*_\[\]()]|\p{So}|\p{Cs}", "").Trim()).Where(h => h.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2 && h.Length is > 8 and < 60).Distinct())
            {
                if (!owned.TryGetValue(h, out var set)) owned[h] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(rel);
            }
        }
        int posPass = 0, top1 = 0, n = 0;
        foreach (var heading in questions)
        {
            n++;
            var owners = owned[heading];
            var q = $"What does the documentation say about {heading}?";
            var res = ExploreEngine.KeywordSearch(targets, q).Candidates;
            var rank = res.Select((c, i) => (c, i)).Where(x => owners.Contains(x.c.RelativePath.Replace('\\', '/'))).Select(x => x.i + 1).DefaultIfEmpty(0).First();
            var ok = rank is >= 1 and <= 3;
            if (ok) posPass++;
            if (rank == 1) top1++;
            var best = res.Count > 0 ? res[0] : null;
            Say($"[{(ok ? "PASS" : "FAIL")}] Q{n:00}: \"{q}\"  -> expected rank {(rank == 0 ? "not found" : "#" + rank)} | top result: {best?.RelativePath ?? "(none)"} ({best?.Coverage ?? 0}% words, {best?.Covered}/{best?.TermsAsked})");
        }

        Say("");
        Say("=== FALSE QUESTIONS (topic is NOT in the docs; PASS = no result matches 100% of the asked words) ===");
        string[] falseQs =
        [
            "How do I configure the zorblax quantum teleporter?",
            "What is the recipe for chocolate lasagna?",
            "Who won the football championship in Brazil?",
            "Explain the blockchain mining difficulty of dogecoin",
            "How to feed a pet hamster properly",
            "What is the airspeed velocity of a swallow flying over Madagascar?",
            "Where is the submarine reactor coolant schedule?",
            "Tell me about volcano insurance premiums for Iceland",
            "How do I knit a sweater with alpaca wool?",
            "xqzvjk plmnbv wrtyqs",
            "Why does the giraffe migration stop in winter?",
            "Who approved the lunar mining budget?",
            "Stock price of Nvidia tomorrow",
            "Apple",
            "Instructions for a skateboard kickflip",
        ];
        int falsePass = 0, m = 0;
        foreach (var q in falseQs)
        {
            m++;
            var res = ExploreEngine.KeywordSearch(targets, q).Candidates;
            var fullMatch = res.FirstOrDefault(c => c.Coverage == 100);
            var terms = string.Join(", ", ExploreEngine.ExtractTerms(q));
            var ok = fullMatch is null;
            if (ok) falsePass++;
            Say($"[{(ok ? "PASS" : "FAIL")}] F{m:00}: \"{q}\"  terms [{terms}] -> {res.Count} weak hit(s), best coverage {(res.Count == 0 ? 0 : res.Max(c => c.Coverage))}%{(fullMatch is null ? "" : " <- 100% match: " + fullMatch.RelativePath)}");
        }

        var total = n + m;
        var passed = posPass + falsePass;
        Say("");
        Say("=== SCORE REPORT ===");
        Say($"Positive questions : {posPass}/{n} correct in top 3 ({(n == 0 ? 0 : 100 * posPass / n)}%), correct at #1: {top1}/{n} ({(n == 0 ? 0 : 100 * top1 / n)}%)");
        Say($"False questions    : {falsePass}/{m} correctly NOT answered with a 100% match ({100 * falsePass / m}%)");
        Say($"OVERALL            : {passed}/{total} ({(total == 0 ? 0 : 100 * passed / total)}%)");
        var reportDirectory = Directory.CreateDirectory(Path.Combine(root, "artifacts", "test-results"));
        File.WriteAllText(Path.Combine(reportDirectory.FullName, "ExploreAccuracyReport.txt"), report.ToString());
        Assert.True(passed * 100 >= 98 * total, $"Retrieval accuracy {passed}/{total} is below 98%.");
    }
}
