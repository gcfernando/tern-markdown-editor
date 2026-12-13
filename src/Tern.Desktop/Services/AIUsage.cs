using System.Text.Json;
using Tern.App.AI;

namespace Tern.Desktop.Services;

/// <summary>Token counts a provider reported for one finished request. Never contains request or reply text.</summary>
public readonly record struct AIUsage(long InputTokens, long OutputTokens)
{
    public bool InputReported { get; private init; } = true;
    public bool OutputReported { get; private init; } = true;
    public bool IsKnown => InputReported || OutputReported;

    internal static AIUsage FromReported(long? input, long? output) =>
        new(input.GetValueOrDefault(), output.GetValueOrDefault()) { InputReported = input.HasValue, OutputReported = output.HasValue };

    public string Describe() => AIConfig.Message((InputReported, OutputReported) switch
    {
        (true, true) => "status.usage",
        (true, false) => "status.inputUsage",
        (false, true) => "status.outputUsage",
        _ => "status.noUsage"
    }, ("input", InputTokens.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)), ("output", OutputTokens.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)));

    /// <summary>Raised once per finished request that reported usage. Handlers must not block.</summary>
    public static event Action<AIUsage>? Observed;
    private static readonly AsyncLocal<Action<AIUsage>?> LocalObserver = new();

    internal static async Task<string> ObserveSendAsync(Func<Task<string>> send, Action<AIUsage> observe)
    {
        var previous = LocalObserver.Value;
        LocalObserver.Value = observe;
        try { return await send().ConfigureAwait(false); }
        finally { LocalObserver.Value = previous; }
    }

    internal static void Publish(AIUsage usage)
    {
        if (!usage.IsKnown) return;
        if (LocalObserver.Value is { } observe) observe(usage);
        else Observed?.Invoke(usage);
    }

    /// <summary>Reads the usage fields the protocol names; missing and malformed fields remain unknown.</summary>
    internal static AIUsage Read(JsonElement root, AIProtocolPreset? preset = null)
    {
        if (root.ValueKind != JsonValueKind.Object) return default;
        preset ??= AIConfig.Current.DefaultProtocolPreset;
        var input = preset.Opt("topInputField") is { Length: > 0 } topIn ? Number(root, topIn) : null;
        var output = preset.Opt("topOutputField") is { Length: > 0 } topOut ? Number(root, topOut) : null;
        if (root.TryGetProperty(preset.W("usageField"), out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in preset.Items("usageInputFields")) input = Maximum(input, Number(usage, name));
            foreach (var name in preset.Items("usageOutputFields")) output = Maximum(output, Number(usage, name));
        }
        return FromReported(input, output);
    }

    internal static long? Maximum(long? first, long? second) => first is null ? second : second is null ? first : Math.Max(first.Value, second.Value);

    internal static long? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) && number >= 0 ? number : null;
}

/// <summary>Collects usage across the chunks of one stream, keeping the largest count seen for each direction.</summary>
internal sealed class AIUsageSink
{
    private long? _input, _output;
    public AIUsage Total => AIUsage.FromReported(_input, _output);

    public void Add(AIUsage usage)
    {
        if (usage.InputReported) _input = AIUsage.Maximum(_input, usage.InputTokens);
        if (usage.OutputReported) _output = AIUsage.Maximum(_output, usage.OutputTokens);
    }
}
