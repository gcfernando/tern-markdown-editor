using Tern.App;
using Tern.App.AI;

namespace Tern.Desktop.Services;

public sealed record AIReasoningToggles(string? Enabled, string? Disabled)
{
    public IReadOnlyList<string>? RequestPath { get; init; }
    public string[] StringValues { get; init; } = [];
    public string? StringFor(string? choice) => choice is not null && StringValues.Contains(choice, StringComparer.Ordinal) ? choice : null;

    public bool? For(string? choice) => choice is null ? null : choice == Enabled ? true : choice == Disabled ? false : null;

    public bool Equals(AIReasoningToggles? other) => other is not null && Enabled == other.Enabled && Disabled == other.Disabled && StringValues.SequenceEqual(other.StringValues, StringComparer.Ordinal) &&
        (RequestPath is null ? other.RequestPath is null : other.RequestPath is not null && RequestPath.SequenceEqual(other.RequestPath, StringComparer.Ordinal));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Enabled); hash.Add(Disabled);
        foreach (var value in StringValues) hash.Add(value);
        if (RequestPath is not null)
            foreach (var field in RequestPath) hash.Add(field, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

public sealed record AIModelCapabilities(string Model, bool? TextGeneration, bool? StructuredOutput, AIModelCapacity? Capacity = null)
{
    public IReadOnlyList<string>? ReasoningOptions { get; init; }
    public IReadOnlyDictionary<string, string>? ReasoningLabels { get; init; }
    public string? RequiredReasoningDefault { get; init; }
    public bool RequiresReasoning { get; init; }
    public AIReasoningToggles? ReasoningToggles { get; init; }
    internal string MissingReasoningMessage => AIConfig.Message(ReasoningOptions is { Count: > 0 }
        ? "err.reasoningValueRequired" : "err.reasoningChoicesMissing", ("model", Model));

    internal string? ResolveReasoning(string? manual)
    {
        var effort = string.IsNullOrEmpty(manual) ? RequiredReasoningDefault : manual;
        return effort is not null && (ReasoningOptions is null || ReasoningOptions.Contains(effort, StringComparer.Ordinal)) ? effort : null;
    }

    public bool Equals(AIModelCapabilities? other) => ReferenceEquals(this, other) ||
        other is not null && Model == other.Model && TextGeneration == other.TextGeneration &&
        StructuredOutput == other.StructuredOutput && Capacity == other.Capacity && RequiredReasoningDefault == other.RequiredReasoningDefault && RequiresReasoning == other.RequiresReasoning && ReasoningToggles == other.ReasoningToggles &&
        (ReasoningLabels is null ? other.ReasoningLabels is null : other.ReasoningLabels is not null && ReasoningLabels.Count == other.ReasoningLabels.Count
            && ReasoningLabels.All(pair => other.ReasoningLabels.TryGetValue(pair.Key, out var label) && label == pair.Value)) &&
        (ReasoningOptions is null ? other.ReasoningOptions is null :
            other.ReasoningOptions is not null && ReasoningOptions.SequenceEqual(other.ReasoningOptions, StringComparer.Ordinal));

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Model); hash.Add(TextGeneration); hash.Add(StructuredOutput); hash.Add(Capacity);
        hash.Add(RequiredReasoningDefault, StringComparer.Ordinal);
        hash.Add(RequiresReasoning);
        hash.Add(ReasoningToggles);
        if (ReasoningLabels is not null)
            foreach (var pair in ReasoningLabels.OrderBy(pair => pair.Key, StringComparer.Ordinal)) { hash.Add(pair.Key, StringComparer.Ordinal); hash.Add(pair.Value, StringComparer.Ordinal); }
        if (ReasoningOptions is not null)
            foreach (var option in ReasoningOptions) hash.Add(option, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

internal sealed class AIModelBudgetException(int budget) : InvalidOperationException(
    AIConfig.Message("err.modelRoute.budget", ("budget", budget.ToString("N0", System.Globalization.CultureInfo.CurrentCulture))));

internal sealed record AIModelRoute(string Model, AIModelTier Tier, bool Alternative, string? Problem)
{
    internal static AIModelRoute For(AIFeatureProfile feature, string? fast, string? smart,
        AIModelCapabilities? fastCapabilities, AIModelCapabilities? smartCapabilities, string? fastEffort = null, string? smartEffort = null)
    {
        bool prefersFast = feature.Tier == AIModelTier.Fast;
        bool alternative = string.IsNullOrWhiteSpace(prefersFast ? fast : smart);
        bool usesFast = alternative ? !prefersFast : prefersFast;
        string model = (usesFast ? fast : smart)?.Trim() ?? "";
        var known = usesFast ? fastCapabilities : smartCapabilities;
        if (known?.Model != model) known = null;
        string? problem = null;
        if (model.Length == 0) problem = AIConfig.Message("err.modelRoute.choose");
        else if (known?.TextGeneration == false || alternative && known?.TextGeneration != true)
            problem = AIConfig.Message("err.modelRoute.text", ("model", model));
        else if (feature.Json && (known?.StructuredOutput == false || alternative && known?.StructuredOutput != true))
            problem = AIConfig.Message("err.modelRoute.structure", ("model", model));
        else if (known is { RequiresReasoning: true } && known.ResolveReasoning(usesFast ? fastEffort : smartEffort) is null)
            problem = known.MissingReasoningMessage;
        return new(model, usesFast ? AIModelTier.Fast : AIModelTier.Smart, alternative, problem);
    }
}
