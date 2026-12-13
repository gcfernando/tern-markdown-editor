namespace Tern.App.AI;

/// <summary>Published input and shared-context limits in tokens. Unknown limits stay unknown.</summary>
public sealed record AIModelCapacity(int? MaximumInputTokens, int? ContextTokens)
{
    public int? MaximumOutputTokens { get; init; }

    public int? LimitOutput(int? requested) => requested is { } count && MaximumOutputTokens is > 0
        ? Math.Min(count, MaximumOutputTokens.Value) : requested;
    /// <summary>A request cannot exceed the shared context, even when the provider chooses the output reservation.</summary>
    public int? InputCeiling(int? requestedOutputTokens)
    {
        var budget = InputBudget(requestedOutputTokens);
        if (ContextTokens is not > 0) return budget;
        return budget.HasValue ? Math.Min(budget.Value, ContextTokens.Value) : ContextTokens;
    }

    public int? InputBudget(int? requestedOutputTokens)
    {
        requestedOutputTokens = LimitOutput(requestedOutputTokens);
        int? shared = ContextTokens is > 0 && requestedOutputTokens is >= 0
            ? Math.Max(0, ContextTokens.Value - requestedOutputTokens.Value) : null;
        if (MaximumInputTokens is not > 0) return shared;
        return shared is null ? MaximumInputTokens : Math.Min(MaximumInputTokens.Value, shared.Value);
    }
}
