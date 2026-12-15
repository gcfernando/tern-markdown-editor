using System.Text.Json;
using Tern.App.AI;

namespace Tern.Desktop.Services;

public sealed record IntegrationProfile(string Id, string Kind, string Name, string Destination, string Model = "", int? SendCharacters = null)
{
    public string? FastModel { get; init; }
    public string? ReasoningEffort { get; init; }
    public AIModelCapabilities? FastCapabilities { get; init; }
    public AIModelCapabilities? SmartCapabilities { get; init; }

    public string ModelFor(Tern.App.AIPurpose purpose) => Tern.App.AI.AIFeatureProfiles.For(purpose).Tier == Tern.App.AI.AIModelTier.Fast
        ? AIConnectionRules.EffectiveModel(FastModel, Model) : AIConnectionRules.EffectiveModel(Model, FastModel);

    internal Tern.App.AIRequest Bind(Tern.App.AIRequest request)
    {
        var model = ModelFor(request.Purpose);
        var capability = Tern.App.AI.AIFeatureProfiles.For(request.Purpose).Tier == Tern.App.AI.AIModelTier.Fast ? FastCapabilities : SmartCapabilities;
        if (capability?.Model != model) capability = null;
        if (!string.IsNullOrEmpty(ReasoningEffort) && capability?.ReasoningOptions is { } choices && !choices.Contains(ReasoningEffort, StringComparer.Ordinal))
            throw new InvalidOperationException(AIConfig.Message("err.copilotReasoningUnavailable"));
        return request with { Capacity = capability?.Capacity, ConnectionId = Id, ReasoningEffort = ReasoningEffort };
    }

    public string ModelSummary => AIConnectionRules.SummarizeModels(FastModel, Model);
    /// <summary>Characters Tern can send to Copilot at one time. MCP tool servers are not AI models and have no value.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(SendCharactersJsonConverter))]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? SendCharacters
    {
        get
        {
            if (ConnectionKinds.IsMcp(Kind)) return null;
            using var settings = AIConfig.ForRequest(ReadLimits(LimitsJson));
            return field ?? AIConnectionRules.DefaultSendCharacters;
        }
        init;
    } = SendCharacters;

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? LimitsJson { get; init; }

    internal static IReadOnlyDictionary<string, int>? ReadLimits(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var limits = JsonSerializer.Deserialize<Dictionary<string, int>>(json);
            if (limits is null || limits.Any(item => item.Value <= 0 || !AIConfig.Current.Limits.ContainsKey(item.Key)))
                throw new ArgumentException("Connection limits must use named operational settings and positive whole numbers.");
            var defaults = AIConfig.Current.Limits;
            var minimum = limits.GetValueOrDefault("concurrency.min", defaults["concurrency.min"]);
            var ceiling = limits.GetValueOrDefault("concurrency.ceiling", defaults["concurrency.ceiling"]);
            if (minimum > ceiling || limits.TryGetValue("concurrency.default", out var selected) && (selected < minimum || selected > ceiling)
                || limits.TryGetValue("copilot.parallelParts", out var parts) && (parts < minimum || parts > ceiling))
                throw new ArgumentException("Connection concurrency must be within the configured minimum and ceiling.");
            return limits;
        }
        catch (JsonException ex) { throw new ArgumentException("Enter connection limits as a JSON object of positive whole numbers.", ex); }
    }

    public static string McpKind => ConnectionKinds.Mcp;
    public static string CopilotKind => ConnectionKinds.Copilot;

    private (string Id, string Kind, string Name, string Destination, string Model, int? Limit, string? Options) Metadata =>
        (Id, Kind, Name, Destination, Model, SendCharacters, LimitsJson);

    public bool Equals(IntegrationProfile? other) => ReferenceEquals(this, other) || other is not null && Metadata.Equals(other.Metadata)
        && FastModel == other.FastModel && ReasoningEffort == other.ReasoningEffort && FastCapabilities == other.FastCapabilities && SmartCapabilities == other.SmartCapabilities;
    public override int GetHashCode() => HashCode.Combine(Metadata.GetHashCode(), FastModel, ReasoningEffort, FastCapabilities, SmartCapabilities);

    public override string ToString() => Name;
}

/// <summary>Nonsecret integration settings. Secrets live only in the credential vault.</summary>
public sealed class IntegrationProfileStore(string directory, IAICredentialStore vault)
{
    public static event EventHandler<AIConnectionsChangedEventArgs>? ConnectionsChanged;
    public string FilePath { get; } = Path.Combine(directory, "integration-connections.json");
    private object Gate => ProfileStorageLocks.For(FilePath);
    public IReadOnlyList<IntegrationProfile> Load()
    {
        lock (Gate)
        {
            using var defaults = AIConfig.ForRequest(null);
            if (!File.Exists(FilePath)) return [];
            byte[] saved;
            using (var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                if (stream.Length > AIConfig.Limit("profile.fileBytes")) throw new InvalidOperationException(AIConfig.Message("err.integrationTooLarge"));
                saved = new byte[stream.Length];
                stream.ReadExactly(saved);
            }
            var profiles = JsonSerializer.Deserialize<IntegrationProfile[]>(saved) ?? [];
            for (var index = 0; index < profiles.Length; index++)
            {
                var profile = profiles[index];
                if (profile is null) throw new InvalidOperationException(AIConfig.Message("err.integrationInvalid"));
                using var settings = AIConfig.ForRequest(IntegrationProfile.ReadLimits(profile.LimitsJson));
                if (ConnectionKinds.IsCopilot(profile.Kind))
                    profiles[index] = profile with { SendCharacters = AIConnectionRules.NormalizeSendCharacters(profile.SendCharacters) };
                Validate(profiles[index]);
            }
            if (profiles.Select(p => p.Id).Distinct().Count() != profiles.Length) throw new InvalidOperationException(AIConfig.Message("err.integrationDuplicate"));
            if (AIConnectionRules.NeedsSendCharactersUpdate(saved, profiles.Select(profile => profile.SendCharacters).ToArray()))
            {
                // The corrected value still applies this session if the file is read-only. Saving is tried again next time.
                try { Write(profiles); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {                 System.Diagnostics.Trace.TraceWarning(AIConfig.Message("err.integrationNotSaved"), ex.Message); }
            }
            return profiles;
        }
    }
    public string ReadSecret(IntegrationProfile profile)
    {
        Validate(profile);
        return vault.Read(profile.Id) ?? "";
    }
    public void Save(IntegrationProfile profile, string secret, IntegrationProfile? expected = null)
    {
        Validate(profile);
        if (secret is null || secret.Length > AIConfig.Limit("mcp.tokenLength") || secret.Any(c => c < 33 || c > 126)) throw new ArgumentException(AIConfig.Message("err.integrationToken", ("max", AIConnectionRules.FormatSendCharacters(AIConfig.Limit("mcp.tokenLength")))));
        lock (Gate)
        {
            var original = Load();
            var previous = original.FirstOrDefault(p => p.Id == profile.Id);
            if (expected is not null && expected != previous) throw new InvalidOperationException(AIConfig.Message("err.savedConnectionChanged"));
            if (previous is not null && previous.Kind != profile.Kind) throw new InvalidOperationException(AIConfig.Message("err.integrationKindChange"));
            if (original.Any(p => p.Id != profile.Id && p.Kind == profile.Kind && p.Name.Equals(profile.Name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException(AIConfig.Message("err.integrationNameExists"));
            Update(profile.Id, secret, original, original.Where(p => p.Id != profile.Id).Append(profile).ToArray());
            ConnectionsChanged?.Invoke(this, new AIConnectionsChangedEventArgs(directory));
        }
    }
    public void Remove(string id)
    {
        lock (Gate)
        {
            var original = Load();
            if (!original.Any(p => p.Id == id)) return;
            Update(id, "", original, original.Where(p => p.Id != id).ToArray());
            ConnectionsChanged?.Invoke(this, new AIConnectionsChangedEventArgs(directory));
        }
    }
    private void Update(string id, string secret, IReadOnlyList<IntegrationProfile> original, IReadOnlyList<IntegrationProfile> updated)
    {
        var oldSecret = vault.Read(id);
        Write(updated);
        try { if (secret.Length == 0) vault.Remove(id); else vault.Save(id, secret); }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException or PlatformNotSupportedException or IOException or UnauthorizedAccessException)
        {
            var restored = true;
            try { Write(original); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { restored = false; }
            try { if (oldSecret is null) vault.Remove(id); else vault.Save(id, oldSecret); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException or PlatformNotSupportedException or IOException or UnauthorizedAccessException) { restored = false; }
            throw new InvalidOperationException(AIConfig.Message(restored ? "err.integrationRestored" : "err.integrationRestoreIncomplete"));
        }
    }
    private void Write(IReadOnlyList<IntegrationProfile> profiles)
    {
        Directory.CreateDirectory(directory);
        var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(profiles));
            // Windows briefly denies replacing a file that a scanner, indexer or another reader has just opened.
            for (var attempt = 0; ; attempt++)
            {
                try { File.Move(temporary, FilePath, true); break; }
                catch (Exception ex) when (attempt < 8 && ex is IOException or UnauthorizedAccessException)
                { Thread.Sleep(10 * (attempt + 1)); }
            }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static void Validate(IntegrationProfile? profile)
    {
        using var settings = AIConfig.ForRequest(IntegrationProfile.ReadLimits(profile?.LimitsJson));
        if (profile is null || !Guid.TryParseExact(profile.Id, "N", out _) || (profile.Kind != ConnectionKinds.Mcp && profile.Kind != ConnectionKinds.Copilot)
            || string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > AIConfig.Limit("integration.nameLength") || string.IsNullOrWhiteSpace(profile.Destination)
            || profile.Destination.Length > AIConfig.Limit("integration.destinationLength") || ConnectionKinds.IsCopilot(profile.Kind) && (profile.Model is null || profile.Model.Any(c => c < 33 || c > 126) || profile.Model.Length > AIConfig.Limit("copilot.modelLength"))
            || (profile.Kind == ConnectionKinds.Mcp ? profile.SendCharacters is not null : !AIConnectionRules.IsValidSendCharacters(profile.SendCharacters)))
            throw new InvalidOperationException(AIConfig.Message("err.integrationInvalid"));
        if (profile.Kind == ConnectionKinds.Mcp && profile.Destination != MCPProcessSettings.Destination && (!Uri.TryCreate(profile.Destination, UriKind.Absolute, out var uri) || !AIConnectionClient.IsAllowedEndpoint(uri)))
            throw new InvalidOperationException(AIConfig.Message("err.mcpEndpoint"));
        if (profile.Kind == ConnectionKinds.Copilot && (!Path.IsPathFullyQualified(profile.Destination) || !profile.Destination.EndsWith(AIConfig.Current.Copilot.ExecutableName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(AIConfig.Message("err.copilotPath", ("name", AIConfig.Current.Copilot.ExecutableName)));
        if (ConnectionKinds.IsCopilot(profile.Kind) && (profile.FastModel is { } fast && (fast.Length > AIConfig.Limit("copilot.modelLength") || fast.Any(c => c < 33 || c > 126))
            || profile.ReasoningEffort is { Length: > 0 } effort && !AIWireOptions.IsValidEffort(effort)))
            throw new InvalidOperationException(AIConfig.Message("err.integrationInvalid"));
    }
}
