using Tern.App.Explore;

namespace Tern.App.Tests;

public sealed class ExploreEngineTests
{
    private static ExploreCandidate Candidate(int n) => new($"C:\\w\\{n}.md", $"{n}.md", $"Note {n}", "text", 1, n, 1);

    [Fact]
    public void Ranking_orders_by_ai_score_ignores_unknown_ids_and_keeps_unranked_files_in_keyword_order()
    {
        var candidates = Enumerable.Range(1, 4).Select(Candidate).ToArray();
        var reply = """
            ```json
            {"answer":"See [2].","ranking":[{"id":3,"score":250,"reason":"best"},{"id":2,"score":40,"quote":"text"},{"id":99,"score":90},{"id":3,"score":1}]}
            ```
            """;
        var parsed = ExploreEngine.ParseRanking(reply, candidates);
        Assert.Equal("See [2].", parsed.Answer);
        Assert.Equal(["3.md", "2.md", "1.md", "4.md"], parsed.Ranked.Select(r => r.Candidate.RelativePath));
        Assert.Equal(100, parsed.Ranked[0].Score);
        Assert.Null(parsed.Ranked[2].Score);
    }

    [Theory]
    [InlineData("[2]", true)]
    [InlineData("[1]", false)]
    [InlineData("[2, 1]", false)]
    [InlineData("[8]", false)]
    public void Citations_use_the_original_source_id_after_sorting(string reference, bool supported)
    {
        var candidates = new[] { Candidate(11), Candidate(27) };
        var answer = "Source " + reference;
        var reply = System.Text.Json.JsonSerializer.Serialize(new { answer, ranking = new[] { new { id = 2, score = 96, quote = "text" }, new { id = 1, score = 0, quote = "text" } } });
        var result = ExploreEngine.ParseRanking(reply, candidates);
        Assert.Equal(candidates[1], result.Ranked[0].Candidate);
        Assert.Equal(2, result.Ranked[0].SourceId);
        Assert.Equal(supported ? answer : Tern.App.AI.AIConfig.Message("err.exploreUnsupportedCitation"), result.Answer);
    }

    [Fact]
    public void Even_a_high_score_cannot_authorize_a_quote_taken_from_another_source()
    {
        string evidence = Guid.NewGuid().ToString("N");
        var candidates = new[] { Candidate(1) with { Snippet = evidence }, Candidate(2) };
        var answer = evidence + " [2]";
        var reply = System.Text.Json.JsonSerializer.Serialize(new { answer, ranking = new[] { new { id = 2, score = 100, quote = evidence } } });
        Assert.Equal(Tern.App.AI.AIConfig.Message("err.exploreUnsupportedCitation"), ExploreEngine.ParseRanking(reply, candidates).Answer);
    }

    [Fact]
    public void Expansion_terms_are_filtered_and_capped()
    {
        var terms = ExploreEngine.ParseTerms("{\"terms\":[\"launch\",\"the\",\"x\",\"release\",\"ship\"]}");
        Assert.Equal(["release", "launch", "ship", "the"], terms);
    }

    [Fact]
    public void Expanded_identifiers_use_the_same_tokenization_as_user_input()
    {
        var identifier = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        var reply = System.Text.Json.JsonSerializer.Serialize(new { terms = new[] { identifier } });
        Assert.Equal(new[] { identifier }, ExploreEngine.ExtractTerms(identifier));
        Assert.Equal(ExploreEngine.ExtractTerms(identifier), ExploreEngine.ParseTerms(reply));
    }

    [Fact]
    public void Explore_requires_an_available_ranking_route_and_optionally_a_term_expansion_route()
    {
        Assert.Equal(new ExploreAIPlan(false, false), ExploreAIPlan.From(purpose => purpose == Tern.App.AIPurpose.SearchMeaning));
        Assert.Equal(new ExploreAIPlan(true, false), ExploreAIPlan.From(purpose => purpose == Tern.App.AIPurpose.ExploreRanking));
        Assert.Equal(new ExploreAIPlan(true, true), ExploreAIPlan.From(purpose => purpose is Tern.App.AIPurpose.SearchMeaning or Tern.App.AIPurpose.ExploreRanking));
    }

    [Fact]
    public void Word_proof_matches_whole_words_and_endings_but_never_fragments_and_filler_words_are_dropped()
    {
        Assert.True(ExploreEngine.Contains("Key features of Tern", "feature"));
        Assert.True(ExploreEngine.Contains("Apple pie", "apple"));
        Assert.False(ExploreEngine.Contains("A beginner guide, starting", "in"));
        Assert.False(ExploreEngine.Contains("An apple", "pple"));
        Assert.Equal(["features", "initial", "what", "this", "tool", "are", "the", "in"], ExploreEngine.ExtractTerms("What are the initial features in this tool"));
    }

    [Fact]
    public void Coverage_is_the_share_of_question_words_found()
    {
        var c = new ExploreCandidate("C:\\a.md", "a.md", "A", "x", 1, 1, 1, ["apple", "pie"], 4, false, 2);
        Assert.Equal(50, c.Coverage);
    }

    [Fact]
    public void Scope_membership_does_not_match_sibling_folders_with_a_shared_prefix()
    {
        Assert.True(ExploreScope.IsInside(@"C:\work\notes", @"C:\work\notes\sub"));
        Assert.False(ExploreScope.IsInside(@"C:\work\notes", @"C:\work\notes-old"));
    }
}
