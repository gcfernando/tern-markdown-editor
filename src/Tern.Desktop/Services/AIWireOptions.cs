using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tern.App;
using Tern.App.AI;

namespace Tern.Desktop.Services;

/// <summary>
/// The optional settings for one request, already limited to what this service is known to accept.
/// A setting a service rejects is dropped, remembered, and reported through <see cref="Dropped"/>.
/// </summary>
public sealed class AIWireOptions
{
    public const string SystemRole = "systemRole";

    private static readonly ConcurrentDictionary<string, byte> Unsupported = new(StringComparer.Ordinal);
    private static readonly byte[] AccountKey = RandomNumberGenerator.GetBytes(HMACSHA256.HashSizeInBytes);
    private readonly HashSet<string> _dropped = new(StringComparer.Ordinal);

    public required AIFeatureProfile Profile { get; init; }
    public required AIRequest Request { get; init; }
    public required AIProtocolPreset Preset { get; init; }
    public required string Key { get; init; }
    public IReadOnlyCollection<string> Dropped => _dropped;

    public static AIWireOptions For(AIRequest request, Uri endpoint, string model, IAIProviderAdapter adapter) =>
        For(request, endpoint, model, adapter, "", null);

    internal static AIWireOptions For(AIRequest request, Uri endpoint, string model, IAIProviderAdapter adapter,
        string credential, string? workspaceId) =>
        ForAccount(request, endpoint, model, adapter, AccountScope(credential), workspaceId);

    internal static byte[] AccountScope(string credential)
    {
        byte[] secret = Encoding.UTF8.GetBytes(credential);
        try { return HMACSHA256.HashData(AccountKey, secret); }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    internal static AIWireOptions ForAccount(AIRequest request, Uri endpoint, string model, IAIProviderAdapter adapter,
        byte[] account, string? workspaceId)
    {
        var scope = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.ConnectionId, endpoint.AbsoluteUri, adapter.Id, model, request.ReasoningEffort, request.ReasoningToggle, request.ReasoningTogglePath, request.ReasoningToggleValue, workspaceId, account, adapter.Preset
        });
        return new()
        {
            Profile = AIFeatureProfiles.For(request.Purpose), Request = request, Preset = adapter.Preset,
            Key = Convert.ToHexString(SHA256.HashData(scope))
        };
    }

    public bool Allows(string setting) => !Unsupported.ContainsKey(Key + "\n" + setting) && !_dropped.Contains(setting);

    private static readonly ConcurrentDictionary<string, DateTimeOffset> StreamingRejectedUntil = new(StringComparer.Ordinal);

    public bool CanStream => Request.ConnectionId is null || !StreamingRejectedUntil.TryGetValue(Key, out var until) || until <= DateTimeOffset.UtcNow;

    public void RememberStreamingRejection()
    {
        if (Request.ConnectionId is null) return;
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in StreamingRejectedUntil)
            if (pair.Value <= now) StreamingRejectedUntil.TryRemove(pair);
        StreamingRejectedUntil[Key] = now.AddMinutes(AIConfig.Limit("http.streamingProbeMinutes"));
    }

    /// <summary>Drops a rejected setting once. Returns false when the error does not point at one of our optional settings.</summary>
    public bool TryDrop(AIServiceException error)
    {
        if (error.StatusCode is not (400 or 422)) return false;
        var text = (error.Parameter + " " + error.ProviderMessage).ToLowerInvariant();
        foreach (var key in Preset.SettingKeys)
        {
            var setting = Preset.W(key);
            var named = error.Parameter.Equals(setting, StringComparison.OrdinalIgnoreCase)
                || error.Parameter.StartsWith(setting + ".", StringComparison.OrdinalIgnoreCase)
                || text.Contains(setting, StringComparison.Ordinal)
                || Preset.Items(key.Replace("Setting", "SettingAliases", StringComparison.Ordinal)).Any(alias => text.Contains(alias, StringComparison.Ordinal));
            if (!named) continue;
            if (Request.ReasoningEffort is { Length: > 0 } && (key == "reasoningEffortSetting" || key == "thinkSetting")) return false;
            if (Preset.ReplyTokenCap > 0 && key == "maxCompletionTokensSetting") return false;
            if (!_dropped.Add(setting)) continue;
            Unsupported.TryAdd(Key + "\n" + setting, 0);
            return true;
        }
        if (Preset.Pattern("patternSystemRole")?.IsMatch(text) == true && _dropped.Add(SystemRole))
        {
            Unsupported.TryAdd(Key + "\n" + SystemRole, 0);
            return true;
        }
        return false;
    }

    // Catalogs and explicit profile settings supply provider-defined values.
    public static bool IsValidEffort(string effort) => effort == effort.Trim() && !effort.Any(char.IsControl);

    public string? EffortFor() => Request.ReasoningEffort is { Length: > 0 } chosen && IsValidEffort(chosen) ? chosen : null;
    public static JsonNode? SchemaNode(AIOutputSchema schema) => JsonNode.Parse(schema.Json);

    internal static void ResetLearned() { Unsupported.Clear(); StreamingRejectedUntil.Clear(); }
}
