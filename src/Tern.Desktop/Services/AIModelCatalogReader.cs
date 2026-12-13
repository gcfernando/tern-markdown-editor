using System.Text.Json;
using Tern.App.AI;

namespace Tern.Desktop.Services;

internal static class AIModelCatalogReader
{
    /// <summary>Reads token limits independently. An input limit and a shared context window have different meanings.</summary>
    internal static AIModelCapacity ReadCapacity(JsonElement entry)
    {
        int? input = null, context = null, output = null;
        Read(entry);
        if (entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty("limits", out var limits)) Read(limits);
        return new(input, context) { MaximumOutputTokens = output };

        void Read(JsonElement fields)
        {
            if (fields.ValueKind != JsonValueKind.Object) return;
            foreach (var field in fields.EnumerateObject())
            {
                if (field.Value.ValueKind != JsonValueKind.Number || !field.Value.TryGetInt32(out int value) || value <= 0) continue;
                if (field.Name is "max_input_tokens" or "inputTokenLimit") input = Math.Min(input ?? value, value);
                if (field.Name is "max_output_tokens" or "outputTokenLimit" or "max_completion_tokens") output = Math.Min(output ?? value, value);
                if (field.Name is "context_length" or "context_window" or "max_context_window_tokens") context = Math.Min(context ?? value, value);
            }
        }
    }

}
