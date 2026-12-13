using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Tern.App.AI;

namespace Tern.Desktop.Services;

/// <summary>Reads the CLI's models.list RPC without creating a session or running a model.</summary>
internal static class CopilotModelCatalog
{
    internal static AIConnectionCheck Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("models", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException(AIConfig.Message("err.copilotCatalog"));
        var models = new List<string>();
        var support = new Dictionary<string, bool?>(StringComparer.Ordinal);
        var choices = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var capacities = new Dictionary<string, AIModelCapacity>(StringComparer.Ordinal);
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("id", out var idField) || idField.ValueKind != JsonValueKind.String
                || idField.GetString() is not { Length: > 0 } id || id.Length > AIConfig.Limit("copilot.modelLength") || id.Any(c => c < 33 || c > 126)) continue;
            if (models.Contains(id, StringComparer.Ordinal)) continue;
            models.Add(id);
            support[id] = !(row.TryGetProperty("policy", out var policy) && policy.ValueKind == JsonValueKind.Object
                && policy.TryGetProperty("state", out var state) && state.ValueKind == JsonValueKind.String && state.ValueEquals("disabled"));
            var levels = new List<string>();
            bool disabled = false;
            if (row.TryGetProperty("capabilities", out var capabilities) && capabilities.ValueKind == JsonValueKind.Object)
            {
                if (capabilities.TryGetProperty("supports", out var features) && features.ValueKind == JsonValueKind.Object
                    && (features.TryGetProperty("reasoningEffort", out var efforts) || features.TryGetProperty("reasoning_effort", out efforts)))
                {
                    disabled = efforts.ValueKind == JsonValueKind.False;
                    if (efforts.ValueKind == JsonValueKind.Array) ReadLevels(efforts, levels);
                }
                if (capabilities.TryGetProperty("limits", out var limits) && limits.ValueKind == JsonValueKind.Object)
                {
                    var capacity = AIModelCatalogReader.ReadCapacity(limits);
                    if (limits.TryGetProperty("max_prompt_tokens", out var prompt) && prompt.TryGetInt32(out var maximum) && maximum > 0)
                        capacity = capacity with { MaximumInputTokens = maximum };
                    capacities[id] = capacity;
                }
            }
            // CLI releases also expose effort levels alongside capabilities.
            if (row.TryGetProperty("supportedReasoningEfforts", out var direct) && direct.ValueKind == JsonValueKind.Array)
                ReadLevels(direct, levels);
            if (disabled) choices[id] = [];
            else if (levels.Count > 0) choices[id] = levels.Distinct(StringComparer.Ordinal).ToArray();
        }
        return new(DateTimeOffset.Now, AIConfig.Message("check.modelsResponded"), AIConfig.Message("check.listingSucceeded"),
            AIConfig.Message("check.modelListed"), AIConfig.Message("check.listingNotGeneration"), models)
        { TextGeneration = support, ReasoningChoices = choices, Capacities = capacities };
    }

    private static void ReadLevels(JsonElement efforts, List<string> levels)
    {
        foreach (var item in efforts.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } level && AIWireOptions.IsValidEffort(level))
                levels.Add(level);
    }

    internal static async Task<string> ReadProcessAsync(ProcessStartInfo start, CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = start };
        if (!process.Start()) throw new InvalidOperationException(AIConfig.Message("err.copilotNotStarted"));
        var diagnostics = DrainAsync(process.StandardError, cancellationToken);
        try
        {
            var output = process.StandardOutput.BaseStream;
            var input = process.StandardInput.BaseStream;
            await SendAsync(input, 1, "ping", cancellationToken).ConfigureAwait(false);
            await ResponseAsync(output, 1, cancellationToken).ConfigureAwait(false);
            await SendAsync(input, 2, "models.list", cancellationToken).ConfigureAwait(false);
            return await ResponseAsync(output, 2, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try { process.StandardInput.Close(); } catch (IOException) { }
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
            }
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            try { await diagnostics.ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
        }
    }

    private static async Task DrainAsync(StreamReader reader, CancellationToken token)
    {
        var buffer = new char[AIConfig.Limit("io.copilotBufferBytes")];
        while (await reader.ReadAsync(buffer, token).ConfigureAwait(false) > 0) { }
    }

    private static async Task SendAsync(Stream input, int id, string method, CancellationToken token)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new { jsonrpc = "2.0", id, method, @params = new { } });
        var header = Encoding.ASCII.GetBytes("Content-Length: " + body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");
        await input.WriteAsync(header, token).ConfigureAwait(false);
        await input.WriteAsync(body, token).ConfigureAwait(false);
        await input.FlushAsync(token).ConfigureAwait(false);
    }

    internal static async Task<string> ResponseAsync(Stream output, int id, CancellationToken token)
    {
        var next = new byte[1];
        while (true)
        {
            var header = new StringBuilder();
            while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                await output.ReadExactlyAsync(next, token).ConfigureAwait(false);
                header.Append((char)next[0]);
                if (header.Length > AIConfig.Limit("copilot.replyChunkBytes")) throw new InvalidOperationException(AIConfig.Message("err.copilotCatalog"));
            }
            int length = 0;
            foreach (var line in header.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    int.TryParse(line.AsSpan("Content-Length:".Length).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out length);
            if (length <= 0 || length > AIConfig.Limit("profile.fileBytes")) throw new InvalidOperationException(AIConfig.Message("err.copilotCatalog"));
            var bytes = new byte[length];
            await output.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            using var document = JsonDocument.Parse(bytes);
            var response = document.RootElement;
            if (response.ValueKind != JsonValueKind.Object || !response.TryGetProperty("id", out var responseId)
                || responseId.ValueKind != JsonValueKind.Number || !responseId.TryGetInt32(out var received) || received != id) continue;
            if (response.TryGetProperty("error", out _) || !response.TryGetProperty("result", out var result))
                throw new InvalidOperationException(AIConfig.Message("err.copilotCatalog"));
            return result.GetRawText();
        }
    }
}
