using Tern.App;
using Tern.Desktop.Services;

namespace Tern.Desktop.Tests;

public sealed class AIModelTierTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "tern-tier-" + Guid.NewGuid().ToString("N"));
    private static AIConnectionProfile Profile(string smart, string? fast) => new(Guid.NewGuid().ToString("N"), "Service", "chat-completions",
        AIServices.Get("openai").Endpoint, smart, "openai") { FastModel = fast };

    [Theory]
    [InlineData(AIPurpose.Writing, "fast-m", "smart-m", "fast-m")]
    [InlineData(AIPurpose.NoteSelection, "fast-m", "smart-m", "fast-m")]
    [InlineData(AIPurpose.Answer, "fast-m", "smart-m", "smart-m")]
    [InlineData(AIPurpose.ExtractFacts, "fast-m", "smart-m", "smart-m")]
    [InlineData(AIPurpose.Report, "", "smart-m", "smart-m")]
    [InlineData(AIPurpose.Help, "", "smart-m", "smart-m")]
    [InlineData(AIPurpose.Answer, "fast-m", "", "fast-m")]
    public void Each_feature_uses_its_tier_with_blank_field_fallback(AIPurpose purpose, string fast, string smart, string expected) =>
        Assert.Equal(expected, (Profile(smart, fast) with
        {
            FastCapabilities = new(fast, true, true),
            SmartCapabilities = new(smart, true, true)
        }).ModelFor(purpose));

    [Fact]
    public void Fallback_requires_matching_generation_and_structured_answer_evidence()
    {
        var id = Guid.NewGuid().ToString("N");
        var profile = Profile("", id);
        var structured = Tern.App.AI.AIFeatureProfiles.All.First(feature => feature.Json && feature.Tier == Tern.App.AI.AIModelTier.Smart).Purpose;
        Assert.Throws<InvalidOperationException>(() => profile.ModelFor(structured));
        Assert.Throws<InvalidOperationException>(() => (profile with { FastCapabilities = new(id, true, false) }).ModelFor(structured));
        Assert.Throws<InvalidOperationException>(() => (profile with { FastCapabilities = new("previous", true, true) }).ModelFor(structured));
        var primary = Profile(id, "") with { SmartCapabilities = new(id, true, false) };
        Assert.Throws<InvalidOperationException>(() => primary.ModelFor(structured));
        var verified = profile with { FastCapabilities = new(id, true, true) };
        new AIProfileStore(_directory).Save([verified]);
        Assert.Equal(id, Assert.Single(new AIProfileStore(_directory).Load()).ModelFor(structured));
    }

    [Fact]
    public void Fast_model_with_no_selected_effort_uses_its_own_provider_default()
    {
        var effort = Guid.NewGuid().ToString("N");
        var profile = Profile(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N")) with { ReasoningEffort = effort };
        Assert.Null(profile.Bind(AIRequest.Create(AIPurpose.Writing, "Write", "Draft")).ReasoningEffort);
        Assert.Equal(effort, profile.Bind(AIRequest.Create(AIPurpose.Answer, "Answer", "Question")).ReasoningEffort);
    }

    [Fact]
    public void Old_single_model_connections_are_upgraded_and_saved_in_the_new_format()
    {
        Directory.CreateDirectory(_directory);
        var store = new AIProfileStore(_directory);
        var id = Guid.NewGuid().ToString("N");
        File.WriteAllText(store.FilePath, $$"""[{"Id":"{{id}}","Name":"Old","Provider":"chat-completions","Endpoint":"{{AIServices.Get("openai").Endpoint}}","Model":"legacy-model","ServiceId":"openai","SendCharacters":256000}]""");
        var loaded = Assert.Single(store.Load());
        Assert.Equal("legacy-model", loaded.Model);
        Assert.Equal("legacy-model", loaded.FastModel);
        Assert.Contains("\"FastModel\":\"legacy-model\"", File.ReadAllText(store.FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void A_connection_with_both_models_blank_is_rejected()
    {
        var store = new AIProfileStore(_directory);
        Assert.Throws<InvalidOperationException>(() => store.Save([Profile("", " ")]));
        store.Save([Profile("", "fast-only")]);
        Assert.Equal("fast-only", Assert.Single(store.Load()).SmartEffective);
    }

    [Theory]
    [InlineData("a", "a", 1, "Fast and Smart")]
    [InlineData("", "b", 1, "Fast and Smart")]
    [InlineData("a", "", 1, "Fast and Smart")]
    [InlineData("a", "b", 2, "Fast")]
    public void Distinct_effective_models_are_tested_once(string fast, string smart, int count, string firstTiers)
    {
        var models = AIConnectionRules.DistinctModels(fast, smart);
        Assert.Equal(count, models.Count);
        Assert.Equal(firstTiers, models[0].Tiers);
    }

    [Fact]
    public void Failure_text_names_the_tier_and_model() =>
        Assert.Equal("Smart model 'gpt-5' failed: model not found", AIConnectionRules.TierFailure("Smart", "gpt-5", "model not found"));

    public void Dispose() { try { Directory.Delete(_directory, true); } catch (IOException) { } }
}
