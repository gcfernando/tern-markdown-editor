namespace Tern.App.AI;

/// <summary>Fast suits short, simple work. Smart suits reasoning over notes and long answers.</summary>
public enum AIModelTier { Fast, Smart }

/// <summary>The settings Tern wants for one feature. Adapters map them to each service's own names and drop what it does not support.</summary>
public sealed record AIFeatureProfile(
    AIPurpose Purpose, string Feature, int PromptVersion,
    bool Json, bool Stream, int MaxOutputTokens, AIModelTier Tier)
{
    public string DisplayName => Purpose switch
    {
        AIPurpose.McpChoose => AIConfig.Message("ui.feature.chooseTool"),
        AIPurpose.McpAnswer => AIConfig.Message("ui.feature.toolAnswer"),
        AIPurpose.McpCheck => AIConfig.Message("ui.feature.toolCheck"),
        AIPurpose.McpExtract => AIConfig.Message("ui.feature.toolExtract"),
        AIPurpose.ExploreRanking => AIConfig.Message("ui.feature.exploreRank"),
        AIPurpose.Writing => AIConfig.Message("ui.feature.writing"),
        AIPurpose.General => AIConfig.Message("ui.feature.general"),
        _ => System.Text.RegularExpressions.Regex.Replace(Purpose.ToString(), "(?<=[a-z])(?=[A-Z])", " ")
    };

    /// <summary>The prompt-version label sent as metadata, so a changed prompt is traceable.</summary>
    public string PromptLabel => $"{Feature}-v{PromptVersion}";
}

/// <summary>The per-feature settings, read from the AI configuration.</summary>
public static class AIFeatureProfiles
{
    private sealed record Cache(AIConfiguration Source, Dictionary<AIPurpose, AIFeatureProfile> Table);
    private static volatile Cache? _cache;

    public static IReadOnlyCollection<AIFeatureProfile> All => Table().Values;

    public static AIFeatureProfile For(AIPurpose purpose) => Table().TryGetValue(purpose, out var profile) ? profile : throw new ArgumentOutOfRangeException(nameof(purpose), purpose, AIConfig.Message("ui.feature.missingRequirements"));

    private static Dictionary<AIPurpose, AIFeatureProfile> Table()
    {
        var config = AIConfig.Current;
        if (_cache is { } cached && ReferenceEquals(cached.Source, config)) return cached.Table;
        var table = config.Features.ToDictionary(f => Enum.Parse<AIPurpose>(f.Purpose, true), f => new AIFeatureProfile(
            Enum.Parse<AIPurpose>(f.Purpose, true), f.Feature, f.PromptVersion,
            f.Json, f.Stream, f.MaxOutputTokens, Enum.Parse<AIModelTier>(f.Tier, true)));
        _cache = new Cache(config, table);
        return table;
    }
}
