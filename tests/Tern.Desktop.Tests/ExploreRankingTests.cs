using Avalonia.Headless.XUnit;
using Tern.App.Explore;
using Tern.App.Shell;

namespace Tern.Desktop.Tests;

/// <summary>Runs the real index and ranking against a small realistic corpus with varied questions.</summary>
public sealed class ExploreRankingTests(ITestOutputHelper output)
{
    private static async Task<(DesktopFixture Fixture, ExploreTarget[] Targets)> CorpusAsync()
    {
        var f = new DesktopFixture();
        var docs = f.Docs;
        Directory.CreateDirectory(Path.Combine(docs, "licenses"));
        Directory.CreateDirectory(Path.Combine(docs, "recipes"));
        Directory.CreateDirectory(Path.Combine(docs, "TestMe", "V1", "licenses"));
        File.WriteAllText(Path.Combine(docs, "recipes", "apple-pie.md"), "# Apple pie\nMix sliced apple with sugar and cinnamon. Bake the apple pie for 45 minutes.");
        File.WriteAllText(Path.Combine(docs, "recipes", "pears.md"), "# Pears\nPoached pears with vanilla. No other fruit is needed.");
        File.WriteAllText(Path.Combine(docs, "licenses", "apple-notice.txt"), "License notice. Apple header files are provided under the Apple Public Source License.");
        File.WriteAllText(Path.Combine(docs, "TestMe", "V1", "licenses", "apple-copy.txt"), "License notice. Apple header files are provided under the Apple Public Source License.");
        File.WriteAllText(Path.Combine(docs, "README.md"), "# Tern\nKey features: Source, Split and Reading views. The beginner guide helps you start. Initial features include saving.");
        File.WriteAllText(Path.Combine(docs, "budget.md"), "# Q3 launch budget\nThe launch budget was approved by Maria on 12 March.");
        File.WriteAllText(Path.Combine(docs, "meeting.md"), "# Meeting\nWe talked about the launch. Budget came up briefly. Maria was absent.");
        Assert.True(await f.Shell.OpenWorkspaceAsync(docs));
        var workspace = f.Shell.Workspace!;
        for (var i = 0; i < 200 && workspace.ContentReadiness == WorkspaceContentReadiness.Preparing; i++) await Task.Delay(50);
        return (f, [new ExploreTarget(workspace, "")]);
    }

    [AvaloniaFact]
    public async Task Varied_questions_rank_the_files_that_really_answer_them_first_with_verified_words()
    {
        var (f, targets) = await CorpusAsync();
        using var _ = f;

        var apple = ExploreEngine.KeywordSearch(targets, "Apple").Candidates;
        Assert.Equal("recipes/apple-pie.md", apple[0].RelativePath.Replace('\\', '/'));
        Assert.All(apple, c => Assert.Contains("apple", c.Words!));
        Assert.True(apple.Select(c => c.RelativePath.Replace('\\', '/')).ToList().IndexOf("licenses/apple-notice.txt")
            < apple.Select(c => c.RelativePath.Replace('\\', '/')).ToList().IndexOf("TestMe/V1/licenses/apple-copy.txt"));

        var budget = ExploreEngine.KeywordSearch(targets, "Who approved the launch budget?").Candidates;
        Assert.Equal("budget.md", budget[0].RelativePath);
        Assert.Equal(100, budget[0].Coverage);
        Assert.True(budget[0].Coverage > budget.First(c => c.RelativePath == "meeting.md").Coverage);

        var features = ExploreEngine.KeywordSearch(targets, "What are the initial features in this tool").Candidates;
        Assert.Equal("README.md", features[0].RelativePath);
        Assert.DoesNotContain("in", features[0].Words!);

        Assert.Empty(ExploreEngine.KeywordSearch(targets, "zebra").Candidates);
        Assert.Empty(ExploreEngine.KeywordSearch(targets, "in the of").Candidates);
        Assert.Empty(ExploreEngine.KeywordSearch(targets, "   ").Candidates);

        // Misspelling finds nothing rather than something unrelated.
        Assert.DoesNotContain(ExploreEngine.KeywordSearch(targets, "Appple").Candidates, c => c.Coverage == 100);
    }

    [AvaloniaFact]
    public async Task An_exact_heading_survives_saturated_body_matches_and_an_unrelated_rare_word()
    {
        using var fixture = new DesktopFixture();
        for (var i = 0; i < 8; i++)
            File.WriteAllText(Path.Combine(fixture.Docs, $"log{i}.md"), $"# Log {i}\nAssembly report for the shift.");
        File.WriteAllText(Path.Combine(fixture.Docs, "owner.md"), "# Operations\n## Assembly report\nReviewed by the supervisor.");
        File.WriteAllText(Path.Combine(fixture.Docs, "schedule.md"), "# Schedule\nCalendar overview.");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        for (var i = 0; i < 200 && workspace.ContentReadiness == WorkspaceContentReadiness.Preparing; i++) await Task.Delay(50);
        using var settings = Tern.App.AI.AIConfig.ForRequest(new Dictionary<string, int> { ["explore.perTermLimit"] = 2 });
        var result = ExploreEngine.KeywordSearch([new ExploreTarget(workspace, "")], "Calendar details of the assembly report");
        Assert.Equal("owner.md", result.Candidates[0].RelativePath);
    }

    [AvaloniaFact]
    public async Task Unseen_multilingual_notes_rank_the_requested_subject_and_location_first()
    {
        using var fixture = new DesktopFixture();
        var groups = new[]
        {
            (Places: new[] { "ridge", "valley", "harbor", "meadow" }, Topics: new[] { "salinity", "humidity", "temperature" }, Question: "Which survey measured {0} near the {1}?"),
            (Places: new[] { "colina", "valle", "puerto", "pradera" }, Topics: new[] { "salinidad", "humedad", "temperatura" }, Question: "¿Dónde está la medición de {0} para {1}?"),
            (Places: new[] { "colline", "vallée", "falaise", "prairie" }, Topics: new[] { "salinité", "humidité", "température" }, Question: "Retrouver la mesure de {0} pour le site « {1} »."),
            (Places: new[] { "höjden", "dalen", "hamnen", "ängen" }, Topics: new[] { "salthalt", "luftfuktighet", "temperatur" }, Question: "Vilken rapport gäller {0} vid {1}?"),
            (Places: new[] { "λόφος", "κοιλάδα", "λιμάνι", "λιβάδι" }, Topics: new[] { "αλατότητα", "υγρασία", "θερμοκρασία" }, Question: "Πού καταγράφηκε η μέτρηση «{0}» για την περιοχή «{1}»;"),
        };
        var random = new Random(19411);
        var expected = new List<(string Question, string File)>();
        foreach (var group in groups)
        foreach (var place in group.Places)
        foreach (var topic in group.Topics)
        {
            var file = Guid.NewGuid().ToString("N") + ".md";
            var value = random.Next(10, 95);
            var text = random.Next(3) switch
            {
                0 => $"# {place}\n\n| {topic} | {value} |",
                1 => $"# {place}\n\n- {topic}: {value}",
                _ => $"# {place}\n\n```json\n{{\"{topic}\":{value}}}\n```",
            };
            File.WriteAllText(Path.Combine(fixture.Docs, file), text);
            expected.Add((string.Format(System.Globalization.CultureInfo.InvariantCulture, group.Question, topic, place), file));
        }
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        for (var i = 0; i < 400 && workspace.ContentReadiness == WorkspaceContentReadiness.Preparing; i++) await Task.Delay(50);
        var correct = 0;
        foreach (var sample in expected)
        {
            var search = ExploreEngine.KeywordSearch([new ExploreTarget(workspace, "")], sample.Question);
            var first = search.Candidates.Count > 0 ? search.Candidates[0] : null;
            if (first?.RelativePath == sample.File) correct++;
            else TestContext.Current.TestOutputHelper?.WriteLine($"{sample.Question} [{string.Join(", ", search.Terms)}] first: {first?.Title} {first?.Snippet}; expected: {File.ReadAllText(Path.Combine(fixture.Docs, sample.File))}");
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"Multilingual top-1 retrieval: {correct}/{expected.Count}.");
        Assert.True(correct * 100 >= 98 * expected.Count, $"Multilingual top-1 retrieval: {correct}/{expected.Count}.");
    }

    [AvaloniaFact]
    public async Task Incomplete_shared_subject_retains_conflicting_sources_and_their_duplicate()
    {
        using var fixture = new DesktopFixture();
        var subject = "lot" + Guid.NewGuid().ToString("N");
        var absent = "lot" + Guid.NewGuid().ToString("N");
        var filler = string.Join('\n', Enumerable.Repeat("Other observations were recorded here.", 80));
        var first = Path.Combine(fixture.Docs, "morning.md");
        var second = Path.Combine(fixture.Docs, "evening.md");
        var duplicate = Path.Combine(fixture.Docs, "archive", "morning.md");
        Directory.CreateDirectory(Path.GetDirectoryName(duplicate)!);
        File.WriteAllText(first, $"# Survey\n{subject} counted twelve.\n{filler}");
        File.WriteAllText(second, $"# Survey\n{filler}\n{subject} counted fifteen.");
        File.Copy(first, duplicate);
        File.WriteAllText(Path.Combine(fixture.Docs, "unrelated.md"), "# Survey\nNo count available.");
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        for (var i = 0; i < 400 && workspace.ContentReadiness == WorkspaceContentReadiness.Preparing; i++) await Task.Delay(50);
        ExploreTarget[] targets = [new(workspace, "")];
        foreach (var question in new[] { subject, $"What was counted for {subject}?" })
        {
            var matches = ExploreEngine.KeywordSearch(targets, question).Candidates;
            Assert.Contains(matches, c => c.Path == first);
            Assert.Contains(matches, c => c.Path == second);
            Assert.Contains(matches, c => c.Path == duplicate);
            Assert.True(matches.Single(c => c.Path == first).KeywordRank < matches.Single(c => c.Path == duplicate).KeywordRank);
            Assert.Contains(matches, c => c.Path == second && c.Snippet.Contains(subject, StringComparison.Ordinal));
        }
        Assert.Empty(ExploreEngine.KeywordSearch(targets, absent).Candidates);
    }

    [AvaloniaFact]
    public async Task Paraphrased_questions_retrieve_the_right_record_across_domains_with_shared_site_names()
    {
        using var fixture = new DesktopFixture();
        var domains = new[]
        {
            ("Library loans", "loans", "How many loans were recorded at {0}?", "Find the lending total in the library record for {0}."),
            ("Orchard harvest", "harvest", "What did the harvest at {0} yield?", "Show the orchard collection figure for {0}."),
            ("Clinic visits", "visits", "How many visits took place at {0}?", "Which clinic record gives the patient total at {0}?"),
            ("Rail freight", "freight", "How much freight moved through {0}?", "Find the rail shipment figure for {0}."),
        };
        var cases = new List<(string Question, string Path)>();
        foreach (var site in Enumerable.Range(0, 5).Select(_ => "site" + Guid.NewGuid().ToString("N")))
        foreach (var (title, measure, direct, paraphrase) in domains)
        {
            var file = Guid.NewGuid().ToString("N") + ".md";
            var value = System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, 1000);
            await File.WriteAllTextAsync(Path.Combine(fixture.Docs, file), $"# {title}\n\nLocation: {site}\n\n| Measure | Total |\n|---|---:|\n| {measure} | {value} |",
                TestContext.Current.CancellationToken);
            foreach (var template in new[] { direct, paraphrase })
                cases.Add((string.Format(System.Globalization.CultureInfo.InvariantCulture, template, site), file));
        }
        Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var workspace = fixture.Shell.Workspace!;
        for (var i = 0; i < 400 && workspace.ContentReadiness == WorkspaceContentReadiness.Preparing; i++)
            await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.NotEqual(WorkspaceContentReadiness.Preparing, workspace.ContentReadiness);
        var correct = cases.Count(sample =>
        {
            var candidates = ExploreEngine.KeywordSearch([new ExploreTarget(workspace, "")], sample.Question).Candidates;
            return candidates.Count > 0 && candidates[0].RelativePath == sample.Path;
        });
        output.WriteLine($"Cross-domain top-1 retrieval: {correct}/{cases.Count}.");
        Assert.True(correct * 100 >= 98 * cases.Count, $"Cross-domain top-1 retrieval: {correct}/{cases.Count}.");
    }

    [AvaloniaFact]
    public async Task A_large_folder_is_searched_fast_and_the_right_note_comes_first_at_least_98_percent_of_the_time()
    {
        using var f = new DesktopFixture();
        var docs = f.Docs;
        var filler = new[] { "report", "meeting", "budget", "schedule", "review", "summary", "draft", "notes", "plan", "status" };
        const int notes = 1500;
        var rng = new Random(7);
        for (var i = 0; i < notes; i++)
        {
            var folder = Path.Combine(docs, "area" + (i % 15));
            Directory.CreateDirectory(folder);
            var body = string.Join(' ', Enumerable.Range(0, 60).Select(_ => filler[rng.Next(filler.Length)]));
            File.WriteAllText(Path.Combine(folder, $"note{i}.md"), $"# Note {i}\n{body} zorblax{i}x quillon{i}y");
        }
        Assert.True(await f.Shell.OpenWorkspaceAsync(docs));
        var workspace = f.Shell.Workspace!;
        for (var i = 0; i < 1200 && workspace.ContentReadiness == WorkspaceContentReadiness.Preparing; i++) await Task.Delay(50);
        ExploreTarget[] targets = [new ExploreTarget(workspace, "")];

        var hits = 0;
        var total = 0;
        var slowest = TimeSpan.Zero;
        for (var i = 7; i < notes; i += 29)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var found = ExploreEngine.KeywordSearch(targets, $"Which note mentions zorblax{i}x and quillon{i}y?").Candidates;
            clock.Stop();
            if (clock.Elapsed > slowest) slowest = clock.Elapsed;
            total++;
            if (found.Count > 0 && found[0].RelativePath.EndsWith($"note{i}.md", StringComparison.Ordinal)) hits++;
        }

        Assert.True(hits * 100.0 / total >= 98, $"top-1 accuracy {hits}/{total}");
        Assert.True(slowest < TimeSpan.FromSeconds(2), $"slowest search {slowest.TotalMilliseconds:F0} ms");
        output.WriteLine($"Explore bench: {hits}/{total}, slowest {slowest.TotalMilliseconds:F0} ms");
    }
}
