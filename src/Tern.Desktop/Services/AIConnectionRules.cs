using Tern.App;
using Tern.App.AI;

namespace Tern.Desktop.Services;

public sealed record AIServiceDefinition(string Id, string Name, string Protocol, string Endpoint, string? ModelsEndpoint,
    bool RequiresCredential, string Prerequisites, string Documentation)
{
    /// <summary>Null accepts any protocol; otherwise only these.</summary>
    public IReadOnlyList<string>? AllowedProtocols { get; init; }
    public bool ProtocolSelectable { get; init; }
    public bool Custom { get; init; }
    public bool Local { get; init; }
    public string? LegacyMatch { get; init; }
    public IReadOnlyDictionary<string, string> ProtocolEndpoints { get; init; } = new Dictionary<string, string>();
    public string? ModelTagSuffix { get; init; }
    public bool InstalledModelsOnly { get; init; }
}

public static class AIServices
{
    private sealed record Catalog(AIConfiguration Source, IReadOnlyList<AIServiceDefinition> Services);
    private static volatile Catalog? _catalog;

    /// <summary>The services in the AI configuration, rebuilt when the configuration changes.</summary>
    public static IReadOnlyList<AIServiceDefinition> All
    {
        get
        {
            var config = AIConfig.Current;
            if (_catalog is { } cached && ReferenceEquals(cached.Source, config)) return cached.Services;
            var services = config.Providers.Select(p => new AIServiceDefinition(p.Id, p.Name, p.Protocol, p.Endpoint, p.ModelsEndpoint, p.RequiresCredential, p.Prerequisites, p.Documentation)
            {
                AllowedProtocols = p.AllowedProtocols, ProtocolSelectable = p.ProtocolSelectable, Custom = p.Custom, Local = p.Local,
                LegacyMatch = p.LegacyMatch, ProtocolEndpoints = p.ProtocolEndpoints, ModelTagSuffix = p.ModelTagSuffix, InstalledModelsOnly = p.InstalledModelsOnly,
            }).ToArray();
            _catalog = new Catalog(config, services);
            return services;
        }
    }

    public static AIServiceDefinition Get(string id) => All.FirstOrDefault(s => s.Id == id)
        ?? throw new ArgumentException(AIConfig.Message("err.chooseService"), nameof(id));

    /// <summary>The service a connection saved before service ids existed belongs to, found by the matching rule each service declares.</summary>
    public static string ServiceFor(AIConnectionProfile profile)
    {
        if (profile.ServiceId is { } saved) return saved;
        var services = All;
        var protocol = services.Where(service => service.Protocol == profile.Provider).ToArray();
        var endpoints = protocol.Where(service => service.LegacyMatch is "endpoint" or "protocol" && service.Endpoint == profile.Endpoint).ToArray();
        var matches = endpoints.Length > 0 ? endpoints : protocol.Where(service => service.LegacyMatch == "protocol").ToArray();
        // An ambiguous legacy definition stays on its stored protocol and endpoint as a custom connection.
        return matches.Length == 1 ? matches[0].Id : services.Single(service => service.Custom).Id;
    }

    public static string DefaultEndpoint(string serviceId, string protocol)
    {
        var service = Get(serviceId);
        return service.ProtocolEndpoints.TryGetValue(protocol, out var endpoint) ? endpoint : service.Endpoint;
    }
}

public sealed record AIConnectionInputs(string ServiceId, string Protocol, string Endpoint, string Model, string Credential,
    string DiscoveryEndpoint = "", string WorkspaceId = "", int? TimeoutSeconds = null, string FastModel = "", AIProtocolPreset? Settings = null)
{
    public string? ReasoningEffort { get; init; }
    public bool? ReasoningToggle { get; init; }
    public IReadOnlyList<string>? ReasoningTogglePath { get; init; }
    public string? ReasoningToggleValue { get; init; }
    public bool CheckStructuredReply { get; init; }
    public AIModelCapacity? Capacity { get; init; }
    public string? ConnectionId { get; init; }

    /// <summary>The connection's own protocol settings. Without them (a connection not yet saved with any) the data-file template of the protocol is the starting point.</summary>
    public AIProtocolPreset Preset => Settings ?? AIConfig.Current.Protocol(Protocol);
    public override string ToString()
    {
        var origin = Uri.TryCreate(Endpoint, UriKind.Absolute, out var address) && address.Scheme is "http" or "https"
            ? address.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) : "";
        return AIConfig.Message("ui.inputsSummary", ("service", ServiceId), ("protocol", Protocol), ("endpoint", origin), ("model", Model));
    }
}

public static class AIConnectionRules
{
    internal static string AvailableName(string suggestion, IEnumerable<string> existingNames, int maxLength)
    {
        var names = existingNames.Select(name => name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stem = suggestion.Trim();
        if (stem.Length > maxLength) stem = stem[..maxLength];
        if (!names.Contains(stem)) return stem;
        for (int number = 2; number <= names.Count + 2; number++)
        {
            var digits = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var room = maxLength - digits.Length - 1;
            var candidate = room > 0 ? stem[..Math.Min(stem.Length, room)].TrimEnd() + " " + digits : digits;
            if (candidate.Length <= maxLength && !names.Contains(candidate)) return candidate;
        }
        return "";
    }

    public static string ReasoningLabel(string value)
    {
        if (value.Length == 0) return value;
        var words = value.Replace('_', ' ').Replace('-', ' ');
        return char.ToUpperInvariant(words[0]) + words[1..];
    }

    public static int DefaultSendCharacters => AIConfig.Limit("sendCharacters.default");
    public static int MinimumSendCharacters => AIConfig.Limit("sendCharacters.min");
    public static int MaximumSendCharacters => AIConfig.Limit("sendCharacters.max");

    /// <summary>Prefer confirmed text models,
    /// then the largest advertised input ceiling for the Smart role. Catalogue order breaks ties.</summary>
    public static (string Fast, string Smart) RecommendModels(IReadOnlyList<string> models,
        IReadOnlyDictionary<string, bool?> textGeneration, IReadOnlyDictionary<string, AIModelCapacity>? capacities = null)
    {
        var eligible = models.Where(id => textGeneration.GetValueOrDefault(id) != false).ToArray();
        if (eligible.Length == 0) return ("", "");
        var confirmed = eligible.Where(id => textGeneration.GetValueOrDefault(id) == true).ToArray();
        if (confirmed.Length > 0) eligible = confirmed;
        return (eligible[0], eligible.MaxBy(id => capacities?.GetValueOrDefault(id)?.InputCeiling(0) ?? 0)!);
    }
    /// <summary>A tier's own model, or the other tier's model when its own field is blank.</summary>
    public static string EffectiveModel(string? own, string? other) =>
        !string.IsNullOrWhiteSpace(own) ? own.Trim() : other?.Trim() ?? "";

    public static string SummarizeModels(string? fast, string? smart)
    {
        var fastModel = EffectiveModel(fast, smart);
        var smartModel = EffectiveModel(smart, fast);
        return string.Equals(fastModel, smartModel, StringComparison.Ordinal) ? smartModel : AIConfig.Message("ui.modelsSummary", ("fast", fastModel), ("smart", smartModel));
    }

    /// <summary>Each distinct effective model once, with the tier names it serves, so a shared or fallback model is tested only once.</summary>
    public static IReadOnlyList<(string Model, string Tiers)> DistinctModels(string? fast, string? smart)
    {
        var fastModel = EffectiveModel(fast, smart);
        var smartModel = EffectiveModel(smart, fast);
        if (fastModel.Length == 0 && smartModel.Length == 0) return [];
        return string.Equals(fastModel, smartModel, StringComparison.Ordinal)
            ? [(smartModel, AIConfig.Message("ui.tierBoth"))]
            : [(fastModel, AIConfig.Message("ui.tierFast")), (smartModel, AIConfig.Message("ui.tierSmart"))];
    }

    public static string TierFailure(string tiers, string model, string reason) => AIConfig.Message("err.tierFailure", ("tiers", tiers), ("model", model), ("reason", reason));

    /// <summary>Total input a user can submit in one operation; larger text is split automatically.</summary>
    public static int MaximumTotalCharacters => AIConfig.Limit("total.characters");
    public static string TotalSizeNote => AIConfig.Message("ui.totalSizeNote",
        ("words", FormatSendCharacters(AIInputSize.MaximumWords)), ("characters", FormatSendCharacters(MaximumTotalCharacters)));
    public static string SendCharactersProblem => AIConfig.Message("ui.sendLimitProblem",
        ("min", FormatSendCharacters(MinimumSendCharacters)), ("max", FormatSendCharacters(MaximumSendCharacters)));
    private const string SendCharactersPattern = @"^(\d{1,3}(,\d{3})+|\d+)$";

    public static bool IsValidSendCharacters(int? value) => value is { } v && v >= MinimumSendCharacters && v <= MaximumSendCharacters;
    public static int NormalizeSendCharacters(int? value) => IsValidSendCharacters(value) ? value!.Value : DefaultSendCharacters;
    public static string FormatSendCharacters(int value) => value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Reads a whole number, with or without thousands commas, and accepts it only inside the allowed range.</summary>
    public static bool TryParseSendCharacters(string? text, out int value)
    {
        value = 0;
        var trimmed = text?.Trim() ?? "";
        if (trimmed.Length is 0 or > 12 || !System.Text.RegularExpressions.Regex.IsMatch(trimmed, SendCharactersPattern,
            System.Text.RegularExpressions.RegexOptions.ECMAScript | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(AIConfig.Limit("regexMilliseconds")))) return false;
        return int.TryParse(trimmed.Replace(",", "", StringComparison.Ordinal), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out value) && IsValidSendCharacters(value);
    }

    /// <summary>True when a saved file has a connection whose value is missing or unusable, so it must be written back once.</summary>
    internal static bool NeedsSendCharactersUpdate(byte[] json, IReadOnlyList<int?> effective)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array) return false;
        return document.RootElement.EnumerateArray().Select((item, index) => effective[index] is { } limit &&
            (!item.TryGetProperty("SendCharacters", out var saved) || saved.ValueKind != System.Text.Json.JsonValueKind.Number
            || !saved.TryGetInt32(out var number) || number != limit)).Any(changed => changed);
    }

    public static bool SameOrigin(string first, string second) => Uri.TryCreate(first, UriKind.Absolute, out var a)
        && Uri.TryCreate(second, UriKind.Absolute, out var b) && a.Scheme == b.Scheme
        && a.Host.Equals(b.Host, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port;

    public static IReadOnlyDictionary<string, string> Errors(AIConnectionInputs input, bool requireModel = true, bool requireCredential = true)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var service = AIServices.Get(input.ServiceId);
        if (input.TimeoutSeconds < AIConfig.Limit("timeout.min") || input.TimeoutSeconds > AIConfig.Limit("timeout.max"))
            errors["timeout"] = AIConfig.Message("err.timeoutRange", ("min", FormatSendCharacters(AIConfig.Limit("timeout.min"))), ("max", FormatSendCharacters(AIConfig.Limit("timeout.max"))));
        var maximumModelLength = AIConfig.Limit("modelLength");
        if ((requireModel && string.IsNullOrWhiteSpace(input.Model))
            || input.Model.Length > maximumModelLength || input.FastModel.Length > maximumModelLength)
            errors["model"] = AIConfig.Message("err.modelId", ("max", FormatSendCharacters(maximumModelLength)));
        if (!Uri.TryCreate(input.Endpoint, UriKind.Absolute, out var endpoint) || !AIConnectionClient.IsAllowedEndpoint(endpoint))
            errors["endpoint"] = AIConfig.Message("err.endpointFull");
        else
        {
            var path = endpoint.AbsolutePath.TrimEnd('/');
            // Each protocol names the endpoint paths that belong to it and the ones it can never use.
            var own = input.Settings ?? AIConfig.Current.Protocols.GetValueOrDefault(input.Protocol);
            bool MatchesPath(string suffix) => path.EndsWith(suffix, StringComparison.Ordinal);
            if (own?.RejectPathSuffixes.Any(MatchesPath) == true ||
                (own?.PathSuffixes.Any(MatchesPath) != true &&
                 AIConfig.Current.Protocols.Values.Any(p => p.Id != input.Protocol && p.PathSuffixes.Any(MatchesPath))))
                errors["endpoint"] = AIConfig.Message("ui.endpointMismatch");
        }
        if (input.Settings is not null && AIConfig.CheckProtocol(input.Settings) is { } settingsProblem)
            errors["settings"] = settingsProblem;
        if ((input.Settings is null && !AIProviders.All.Any(p => p.Id == input.Protocol))
            || (service.AllowedProtocols is { } allowed && !allowed.Contains(input.Protocol)))
            errors["protocol"] = AIConfig.Message("err.protocolChoose");
        if (requireCredential && service.RequiresCredential && string.IsNullOrWhiteSpace(input.Credential))
            errors["credential"] = AIConfig.Message("err.credentialRequired");
        else if (input.Credential.Length > AIConfig.Limit("credentialLength") || input.Credential.Any(c => c < 33 || c > 126))
            errors["credential"] = AIConfig.Message("err.credentialInvalid", ("max", FormatSendCharacters(AIConfig.Limit("credentialLength"))));
        if (input.WorkspaceId.Length > AIConfig.Limit("workspaceLength") || input.WorkspaceId.Any(c => c < 33 || c > 126))
            errors["workspace"] = AIConfig.Message("err.workspaceInvalid", ("max", FormatSendCharacters(AIConfig.Limit("workspaceLength"))));
        if (!string.IsNullOrWhiteSpace(input.DiscoveryEndpoint)
            && (!Uri.TryCreate(input.DiscoveryEndpoint, UriKind.Absolute, out var models) || !AIConnectionClient.IsAllowedEndpoint(models)
                || !SameOrigin(input.Endpoint, input.DiscoveryEndpoint)))
            errors["discovery"] = AIConfig.Message("err.discoveryInvalid");
        return errors;
    }

    public static string? ModelListEndpoint(AIConnectionInputs input)
    {
        if (!string.IsNullOrWhiteSpace(input.DiscoveryEndpoint)) return input.DiscoveryEndpoint;
        return input.Endpoint == AIServices.DefaultEndpoint(input.ServiceId, input.Protocol)
            ? AIServices.Get(input.ServiceId).ModelsEndpoint : null;
    }
}

/// <summary>Reads a saved limit. A damaged value becomes empty, so one bad field cannot lose every saved connection.</summary>
internal sealed class SendCharactersJsonConverter : System.Text.Json.Serialization.JsonConverter<int?>
{
    public override int? Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
    {
        if (reader.TokenType == System.Text.Json.JsonTokenType.Number && reader.TryGetInt32(out var value)) return value;
        reader.Skip();
        return null;
    }

    public override void Write(System.Text.Json.Utf8JsonWriter writer, int? value, System.Text.Json.JsonSerializerOptions options)
    {
        if (value is { } number) writer.WriteNumberValue(number);
        else writer.WriteNullValue();
    }
}

public sealed record AIConnectionCheck(DateTimeOffset CheckedAt, string Connectivity, string Authentication, string Model,
    string Generation, IReadOnlyList<string> Models, bool ModelInvalid = false)
{
    /// <summary>Context window in tokens per model id, when the service's model list publishes it.</summary>
    public IReadOnlyDictionary<string, int> ContextTokens { get; init; } = new Dictionary<string, int>();
    public IReadOnlyDictionary<string, bool?> TextGeneration { get; init; } = new Dictionary<string, bool?>();
    public IReadOnlyDictionary<string, IReadOnlyList<string>> ReasoningChoices { get; init; } = new Dictionary<string, IReadOnlyList<string>>();
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> ReasoningLabels { get; init; } = new Dictionary<string, IReadOnlyDictionary<string, string>>();
    public IReadOnlyDictionary<string, AIReasoningToggles> ReasoningToggles { get; init; } = new Dictionary<string, AIReasoningToggles>();
    public IReadOnlyDictionary<string, string?> RequiredReasoningDefaults { get; init; } = new Dictionary<string, string?>();
    public IReadOnlyDictionary<string, AIModelCapacity> Capacities { get; init; } = new Dictionary<string, AIModelCapacity>();
    public AIModelCapabilities? ValidatedModel { get; init; }
    internal IReadOnlySet<string> ModelsWithCapabilityMetadata { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    public string? RecommendedFastModel { get; init; }
    public string? RecommendedSmartModel { get; init; }

    public string Describe() => AIConfig.Message("check.describe", ("connectivity", Connectivity), ("authentication", Authentication), ("model", Model), ("generation", Generation), ("checked", CheckedAt.ToString(AIConfig.Message("ui.dateTimeFormat"), System.Globalization.CultureInfo.CurrentCulture)));
}
