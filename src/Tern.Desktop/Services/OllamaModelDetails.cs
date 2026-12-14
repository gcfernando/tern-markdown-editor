using System.Text.Json;
using Tern.App.AI;

namespace Tern.Desktop.Services;

internal static class OllamaModelDetails
{
    internal static Uri? Endpoint(AIProtocolPreset preset, string generationEndpoint)
    {
        if (preset.WireKind != AIWireKind.OllamaChat || !Uri.TryCreate(generationEndpoint, UriKind.Absolute, out var uri)
            || !AIConnectionClient.IsAllowedEndpoint(uri) || !uri.AbsolutePath.EndsWith("/api/chat", StringComparison.Ordinal)) return null;
        var destination = new UriBuilder(uri) { Path = uri.AbsolutePath[..^"chat".Length] + "show", Fragment = "" };
        return destination.Uri;
    }

    internal static AIModelCapabilities Read(string model, JsonElement document, IAIProviderAdapter adapter, Uri generationEndpoint)
    {
        if (document.ValueKind != JsonValueKind.Object) throw new InvalidOperationException(AIConfig.Message("err.modelDetailsFormat"));
        var result = new AIModelCapabilities(model, adapter.SupportsTextGeneration(document, generationEndpoint), null);
        if (document.TryGetProperty("model_info", out var info) && info.ValueKind == JsonValueKind.Object
            && info.TryGetProperty("general.architecture", out var architecture) && architecture.ValueKind == JsonValueKind.String
            && info.TryGetProperty(architecture.GetString() + ".context_length", out var length)
            && length.ValueKind == JsonValueKind.Number && length.TryGetInt32(out var context) && context > 0)
            result = result with { Capacity = new AIModelCapacity(null, context) };
        if (document.TryGetProperty("parameters", out var parameters) && parameters.ValueKind == JsonValueKind.String)
        {
            foreach (var line in (parameters.GetString() ?? "").Split('\n'))
            {
                var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (fields is ["num_ctx", var size] && int.TryParse(size, out var configured) && configured > 0)
                    result = result with { Capacity = new AIModelCapacity(null, Math.Min(configured, result.Capacity?.ContextTokens ?? configured)) };
            }
        }
        if (!document.TryGetProperty("thinking", out var thinking) || thinking.ValueKind != JsonValueKind.Object ||
            !thinking.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array) return result;
        var levels = new List<string>();
        bool on = false, off = false;
        foreach (var value in values.EnumerateArray())
        {
            if (value.ValueKind == JsonValueKind.True) on = true;
            else if (value.ValueKind == JsonValueKind.False) off = true;
            else if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } level && AIWireOptions.IsValidEffort(level)
                && !levels.Contains(level, StringComparer.Ordinal)) levels.Add(level);
        }
        if (!on && levels.Count == 0) return result with { ReasoningOptions = [] };
        string? enabled = on ? AddToggle("On") : null;
        string? disabled = off ? AddToggle("Off") : null;
        return result with { ReasoningOptions = levels, ReasoningToggles = on || off ? new(enabled, disabled) : null };

        string AddToggle(string label)
        {
            while (levels.Contains(label, StringComparer.Ordinal)) label += " (boolean)";
            levels.Add(label);
            return label;
        }
    }
}
