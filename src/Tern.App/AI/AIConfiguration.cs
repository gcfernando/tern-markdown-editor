using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Tern.App.AI;

/// <summary>The three wire formats Tern can speak. A protocol in the AI configuration chooses one of them.</summary>
public enum AIWireKind { ChatCompletions, OllamaChat, AnthropicMessages }

public sealed class AIAuthPreset
{
    public string Header { get; set; } = "";
    /// <summary>The word before the key, such as a bearer scheme. Blank sends the key alone.</summary>
    public string Scheme { get; set; } = "";
}

/// <summary>How Tern talks to one kind of AI service: headers, reply caps and the protocol's own quirks.</summary>
public sealed class AIProtocolPreset
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public string Describe { get; set; } = "";
    public string StreamAccept { get; set; } = "";
    public List<string> StreamContentTypes { get; set; } = [];
    public AIAuthPreset Auth { get; set; } = new();
    public Dictionary<string, string> StaticHeaders { get; set; } = [];
    public string? WorkspaceHeader { get; set; }
    public string? WorkspaceLabel { get; set; }
    public List<string> RequestIdHeaders { get; set; } = [];
    /// <summary>An endpoint path ending in one of these belongs to this protocol.</summary>
    public List<string> PathSuffixes { get; set; } = [];
    /// <summary>An endpoint path ending in one of these never belongs to this protocol.</summary>
    public List<string> RejectPathSuffixes { get; set; } = [];
    /// <summary>The reply tokens requested when the protocol demands one. Zero means the protocol sets none.</summary>
    public int ReplyTokenCap { get; set; }
    public int MinimumReportedReplyCap { get; set; }
    /// <summary>Where a reply reports how many prompt tokens it read, for example ["usage","prompt_tokens"].</summary>
    public List<string> PromptTokensPath { get; set; } = [];
    public bool PromptTokensLoopbackOnly { get; set; }
    public string? KeepAlive { get; set; }
    public int ContextFloor { get; set; }
    public int ContextHeadroomTokens { get; set; }
    public int ContextMaximum { get; set; }
    public string UnreadableReplyMessage { get; set; } = "";
    public string CutShortMessage { get; set; } = "";
    /// <summary>Field names, role words, event names and error patterns of this protocol's wire format.</summary>
    public Dictionary<string, string> Wire { get; set; } = [];
    /// <summary>Limits that apply while this connection is selected. They win over the data-file limits.</summary>
    public Dictionary<string, int> Limits { get; set; } = [];

    /// <summary>A wire value the protocol must define.</summary>
    public string W(string key) => Wire.TryGetValue(key, out var value) && value.Length > 0 ? value
        : throw new InvalidOperationException(AIConfig.Message("err.wireMissing", ("key", key), ("protocol", Id)));

    /// <summary>A wire value that may be left out; blank when absent.</summary>
    public string Opt(string key) => Wire.TryGetValue(key, out var value) ? value : "";

    /// <summary>A comma-separated wire value as a list.</summary>
    public string[] Items(string key) => Opt(key).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The optional request settings this protocol knows, as wire keys ending in "Setting".</summary>
    public IEnumerable<string> SettingKeys => Wire.Keys.Where(key => key.EndsWith("Setting", StringComparison.Ordinal));

    /// <summary>A regular expression from the wire values, or null when none is defined.</summary>
    public System.Text.RegularExpressions.Regex? Pattern(string key) => Opt(key) is { Length: > 0 } text
        ? new System.Text.RegularExpressions.Regex(text, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Singleline, TimeSpan.FromMilliseconds(AIConfig.Limit("regexMilliseconds")))
        : null;

    [JsonIgnore]
    public AIWireKind WireKind => Enum.Parse<AIWireKind>(Kind, true);

    // Saved connections are compared by what they contain, so an unchanged connection is never mistaken for an edited one.
    public override bool Equals(object? obj) => obj is AIProtocolPreset other && JsonSerializer.Serialize(this, AIConfig.Options) == JsonSerializer.Serialize(other, AIConfig.Options);
    public override int GetHashCode() => JsonSerializer.Serialize(this, AIConfig.Options).GetHashCode(StringComparison.Ordinal);
}

/// <summary>Documented fallback capabilities for an exact model ID at the configured provider endpoint.</summary>
public sealed record AIModelPreset(string Id, [property: JsonConverter(typeof(JsonStringEnumConverter<AIModelTier>))] AIModelTier Tier, int ContextTokens, int MaximumOutputTokens, IReadOnlyList<string> Reasoning);

/// <summary>One service Tern offers in the connection list, and the rules its saved connections follow.</summary>
public sealed class AIProviderPreset
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Protocol { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public string? ModelsEndpoint { get; set; }
    public bool RequiresCredential { get; set; }
    public string Prerequisites { get; set; } = "";
    public string Documentation { get; set; } = "";
    /// <summary>Null accepts any protocol; otherwise only these.</summary>
    public List<string>? AllowedProtocols { get; set; }
    public bool ProtocolSelectable { get; set; }
    public bool Custom { get; set; }
    public bool Local { get; set; }
    /// <summary>"endpoint" or "protocol": how a connection saved without a service id is matched to this service.</summary>
    public string? LegacyMatch { get; set; }
    /// <summary>The default endpoint when a protocol other than the service's own is chosen.</summary>
    public Dictionary<string, string> ProtocolEndpoints { get; set; } = [];
    /// <summary>When set, a model name without this suffix also matches a listed name carrying it.</summary>
    public string? ModelTagSuffix { get; set; }
    public bool InstalledModelsOnly { get; set; }
    public List<AIModelPreset> ModelDefaults { get; set; } = [];
}

public sealed class AIFeatureSetting
{
    public string Purpose { get; set; } = "";
    public string Feature { get; set; } = "";
    public int PromptVersion { get; set; } = 1;
    // Preserve legacy metadata when a settings document is edited and saved.
    // Only the selected connection and model determine wire reasoning options.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Effort { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Verbosity { get; set; }
    public bool Json { get; set; }
    public bool Stream { get; set; }
    public int MaxOutputTokens { get; set; }
    public string Tier { get; set; } = "";
}

public sealed class AIQuickAction
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Description { get; set; } = "";
    public string Starter => FeaturePrompts.WritingStarter(Id);
    /// <summary>The reply is a new piece of text, not a replacement of the selection.</summary>
    public bool Standalone { get; set; }
    /// <summary>Long input is summarised in parts, then the parts are combined.</summary>
    public bool Synthesize { get; set; }
    /// <summary>Offered as a button in the writing panel.</summary>
    public bool Shortcut { get; set; }
}

public sealed class AICopilotPreset
{
    public string ExecutableName { get; set; } = "";
    /// <summary>Folders under the user's application data folder where the native executable is normally installed.</summary>
    public List<string> DefaultPath { get; set; } = [];
    /// <summary>Command-line switches. {model} stands for the connection's model.</summary>
    public List<string> Arguments { get; set; } = [];
    /// <summary>Environment values set for the process. {home}, {token} stand for the private folder and credential.</summary>
    public Dictionary<string, string> Environment { get; set; } = [];
    /// <summary>Environment variables copied from Tern's own process.</summary>
    public List<string> InheritedEnvironment { get; set; } = [];
    /// <summary>Words in CLI diagnostics that mark a temporary network failure.</summary>
    public List<string> TransientTerms { get; set; } = [];
    /// <summary>File names, event names, field names and diagnostic patterns of the CLI.</summary>
    public Dictionary<string, string> Wire { get; set; } = [];

    /// <summary>The CLI adapter owns the subprocess boundary, including the private working directory and credential channel.</summary>
    internal bool RestoreProcessIsolation(AICopilotPreset shipped)
    {
        bool changed = ExecutableName != shipped.ExecutableName || !Arguments.SequenceEqual(shipped.Arguments)
            || !InheritedEnvironment.SequenceEqual(shipped.InheritedEnvironment)
            || Environment.Count != shipped.Environment.Count || shipped.Environment.Any(pair => Environment.GetValueOrDefault(pair.Key) != pair.Value);
        ExecutableName = shipped.ExecutableName;
        Arguments = shipped.Arguments;
        InheritedEnvironment = shipped.InheritedEnvironment;
        Environment = shipped.Environment;
        foreach (var key in IsolationWireKeys)
        {
            var required = shipped.Wire[key];
            changed |= Wire.GetValueOrDefault(key) != required;
            Wire[key] = required;
        }
        return changed;
    }

    private static readonly string[] IsolationWireKeys =
        ["tempFolder", "workFolder", "configFolder", "settingsFile", "settingsJson", "pathVariable", "systemFolder", "tokenVariable", "redacted"];

    public string W(string key) => Wire.TryGetValue(key, out var value) && value.Length > 0 ? value
        : throw new InvalidOperationException(AIConfig.Message("err.wireMissing", ("key", key), ("protocol", ExecutableName)));
}

/// <summary>How Tern talks to an MCP tool server: protocol version, headers, method and field names, and limits.</summary>
public sealed class AIMcpPreset
{
    public Dictionary<string, string> Wire { get; set; } = [];
    public Dictionary<string, int> Limits { get; set; } = [];

    public string W(string key) => Wire.TryGetValue(key, out var value) && value.Length > 0 ? value
        : throw new InvalidOperationException(AIConfig.Message("err.wireMissing", ("key", key), ("protocol", "mcp")));

    /// <summary>The connection's own limit, or the data-file limit when the connection leaves it out.</summary>
    public int Limit(string key) => AIConfig.ConnectionLimits is { } connection && connection.TryGetValue(key, out var own) && own > 0 ? own
        : Limits.TryGetValue(key, out var value) && value > 0 ? value : AIConfig.Limit(key);
}

/// <summary>The whole AI configuration: services, protocols and limits. Defaults ship as data; a user file overrides them.</summary>
public sealed class AIConfiguration
{
    public int SchemaVersion { get; set; }
    /// <summary>The protocol used when nothing more specific is known, such as for a bare error body.</summary>
    public string DefaultProtocol { get; set; } = "";
    /// <summary>Legacy configuration data. Current reasoning choices come from each model's metadata.</summary>
    public List<string> EffortLevels { get; set; } = [];
    public AIMcpPreset Mcp { get; set; } = new();
    public Dictionary<string, AIProtocolPreset> Protocols { get; set; } = [];
    public List<AIProviderPreset> Providers { get; set; } = [];
    public Dictionary<string, string> Text { get; set; } = [];
    public Dictionary<string, int> Limits { get; set; } = [];
    public List<AIFeatureSetting> Features { get; set; } = [];
    public List<AIQuickAction> QuickActions { get; set; } = [];
    public List<string> GuideConnectionWords { get; set; } = [];
    public string[] KnowledgeChangeStems { get; set; } = [];
    public string[][] KnowledgeMeaningGroups { get; set; } = [];
    public List<string> GuideAiTerms { get; set; } = [];
    public AICopilotPreset Copilot { get; set; } = new();

    public int Limit(string key) => AIConfig.ConnectionLimits is { } mine && mine.TryGetValue(key, out var own) && own > 0 ? own
        : Limits.TryGetValue(key, out var value) ? value
        : throw new InvalidOperationException($"The AI configuration has no limit '{key}'.");

    public AIProtocolPreset DefaultProtocolPreset => Protocol(DefaultProtocol);

    public string Message(string key, params (string Name, string Value)[] values) => Fill(Text, "text", key, values);

    public AIProtocolPreset Protocol(string id) => Protocols.TryGetValue(id, out var protocol) ? protocol
        : throw new ArgumentException("Select a supported provider protocol.", nameof(id));

    public AIProviderPreset? FindProvider(string id) => Providers.FirstOrDefault(p => p.Id == id);

    private static string Fill(Dictionary<string, string> source, string kind, string key, (string Name, string Value)[] values)
    {
        if (!source.TryGetValue(key, out var text)) throw new InvalidOperationException($"The AI configuration has no {kind} '{key}'.");
        return Format(text, values);
    }

    internal static string Format(string text, (string Name, string Value)[] values)
    {
        if (values.Length == 0) return text;
        // One pass, so a value that happens to contain {name} is never filled in a second time.
        return Placeholder.Replace(text, match =>
        {
            foreach (var (name, value) in values) if (name == match.Groups[1].Value) return value;
            return match.Value;
        });
    }

    private static readonly System.Text.RegularExpressions.Regex Placeholder = new(@"\{([A-Za-z]+)\}",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
}

public sealed class AIConfigurationException(string message) : Exception(message);

public sealed record AIConfigLoadResult(AIConfiguration Configuration, string? Problem, bool UserFileApplied, string? UserFilePath);

/// <summary>
/// Loads the AI configuration: the shipped default data, with the user's ai-config.json layered over it. A damaged
/// user file never stops Tern; the shipped default is used and the problem is reported in plain words.
/// </summary>
public static class AIConfig
{
    public const string UserFileName = "ai-config.json";
    private const string DefaultResource = "Tern.AI.DefaultConfiguration.json";
    private const long CheckEveryMilliseconds = 2000;
    private const long MaximumUserFileBytes = 1_048_576;

    public sealed class SettingsSource
    {
        private readonly object _gate = new();
        private AIConfigLoadResult? _cached;
        private (bool Exists, long Ticks, long Length) _stamp;
        private long _checkedAt;
        internal string? FilePath { get; }

        internal SettingsSource(string? directory) => FilePath = PathFor(directory);

        internal void Invalidate() { lock (_gate) _cached = null; }

        internal AIConfigLoadResult Read()
        {
            lock (_gate)
            {
                var now = Environment.TickCount64;
                if (_cached is not null && now - _checkedAt < CheckEveryMilliseconds) return _cached;
                var stamp = Stamp(FilePath);
                if (_cached is null || stamp != _stamp)
                {
                    _cached = Load(FilePath);
                    _stamp = stamp;
                }
                _checkedAt = now;
                return _cached;
            }
        }

        public IDisposable ForRequest(IReadOnlyDictionary<string, int>? limits)
        {
            var previous = RequestSettings.Value;
            RequestSettings.Value = new Overrides(limits, this);
            return new RestoreOverrides(previous);
        }
    }

    private static volatile SettingsSource _activeSource = new(null);
    private static SettingsSource CurrentSource => RequestSettings.Value?.Source ?? _activeSource;

    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Points the configuration at the settings folder that holds the user's override file.</summary>
    public static void UseSettingsDirectory(string? directory) => SelectSettingsSource(directory);

    public static SettingsSource SelectSettingsSource(string? directory)
    {
        var source = new SettingsSource(directory);
        _activeSource = source;
        return source;
    }

    /// <summary>Forgets the cached configuration so the next use reads the files again.</summary>
    public static void Invalidate() => CurrentSource.Invalidate();

    public static string? UserFilePath => CurrentSource.FilePath;
    public static AIConfigLoadResult Result => CurrentSource.Read();

    public static AIConfiguration Current => Result.Configuration;

    private static volatile IReadOnlyDictionary<string, int>? _connectionLimits;

    /// <summary>The limits saved on the selected connection, or null. They win over the data-file limits.</summary>
    public static IReadOnlyDictionary<string, int>? ConnectionLimits => RequestSettings.Value is { } active ? active.Limits : _connectionLimits;

    public static void UseLimits(IReadOnlyDictionary<string, int>? limits) => _connectionLimits = limits is { Count: > 0 } ? limits : null;

    private sealed record Overrides(IReadOnlyDictionary<string, int>? Limits, SettingsSource Source);
    private static readonly AsyncLocal<Overrides?> RequestSettings = new();

    public static IDisposable ForRequest(IReadOnlyDictionary<string, int>? limits) => CurrentSource.ForRequest(limits);

    private sealed class RestoreOverrides(Overrides? previous) : IDisposable
    {
        public void Dispose() => RequestSettings.Value = previous;
    }

    private static readonly string[] CommonWire = ["modelField", "streamField", "roleField", "contentField", "userRole", "messageField", "errorField", "errorCodeField", "errorTypeField", "errorParamField", "errorMessageField", "usageField", "jsonMediaType", "modelIdField", "modelListField", "sseDataField"];
    private static readonly string[] ChatWire = ["messagesField", "systemRole", "choicesField", "finishReasonField", "deltaField", "indexField", "lengthReason", "stopReason", "streamDoneMarker", "toolCallsField", "functionCallField", "refusalField"];
    private static readonly string[] OllamaWire = ["messagesField", "systemRole", "optionsField", "numCtxField", "doneField", "doneReasonField", "lengthReason", "stopReason", "toolCallsField", "modelNameField", "modelsNativeField"];
    private static readonly string[] MessagesWire = ["maxTokensField", "systemField", "messagesField", "stopReasonField", "maxTokensReason", "typeField", "textField", "deltaField", "indexField", "textType", "streamDoneMarker",
        "pingEvent", "errorEvent", "messageStartEvent", "contentBlockStartEvent", "contentBlockDeltaEvent", "contentBlockStopEvent", "messageDeltaEvent", "messageStopEvent", "contentBlockField", "thinkingType", "textDeltaType", "thinkingDeltaTypes", "endReasons"];

    /// <summary>The wire value a protocol of its kind needs but does not define, as a plain-language problem.</summary>
    public static string? WireProblem(AIProtocolPreset protocol)
    {
        if (!Enum.TryParse<AIWireKind>(protocol.Kind, true, out var kind)) return null;
        var needed = CommonWire.Concat(kind switch { AIWireKind.OllamaChat => OllamaWire, AIWireKind.AnthropicMessages => MessagesWire, _ => ChatWire });
        var missing = needed.Where(key => !protocol.Wire.TryGetValue(key, out var value) || value.Length == 0).ToArray();
        if (missing.Length > 0) return $"the wire settings are missing: {string.Join(", ", missing)}.";
        foreach (var key in protocol.Wire.Keys.Where(k => k.StartsWith("pattern", StringComparison.Ordinal)))
            try { _ = new System.Text.RegularExpressions.Regex(protocol.Wire[key], System.Text.RegularExpressions.RegexOptions.CultureInvariant); }
            catch (ArgumentException) { return $"'{key}' is not a valid pattern."; }
        return null;
    }

    /// <summary>Checks one protocol saved on a connection and returns a plain-language problem, or null when it is usable.</summary>
    public static string? CheckProtocol(AIProtocolPreset? protocol)
    {
        if (protocol is null) return "The connection has no protocol settings.";
        if (protocol.Limits is null || protocol.Limits.Values.Any(value => value <= 0))
            return "Connection limits must be positive whole numbers.";
        if (protocol.Limits.Keys.Any(key => key.StartsWith("concurrency.", StringComparison.Ordinal)))
        {
            var defaults = Current.Limits;
            int Bound(string key) => protocol.Limits.GetValueOrDefault(key, defaults[key]);
            if (Bound("concurrency.min") > Bound("concurrency.ceiling") ||
                protocol.Limits.TryGetValue("concurrency.default", out var selected) && (selected < Bound("concurrency.min") || selected > Bound("concurrency.ceiling")))
                return "The default concurrency must be between the minimum and ceiling.";
        }
        if (!Enum.TryParse<AIWireKind>(protocol.Kind, true, out var kind) || !Enum.IsDefined(kind)) return $"Protocol kind '{protocol.Kind}' is not supported.";
        if (string.IsNullOrWhiteSpace(protocol.Auth?.Header)) return "The protocol needs an authentication header.";
        if (protocol.ReplyTokenCap < 0 || protocol.ContextFloor < 0 || protocol.ContextMaximum < 0 || protocol.ContextHeadroomTokens < 0 || protocol.MinimumReportedReplyCap < 0) return "The protocol has a negative number.";
        if (WireProblem(protocol) is { } wire) return "The protocol: " + wire;
        foreach (var header in protocol.StaticHeaders.Keys.Append(protocol.Auth.Header).Append(protocol.WorkspaceHeader ?? "").Concat(protocol.RequestIdHeaders))
            if (header.Any(c => c <= ' ' || c > '~' || c == ':')) return $"'{header}' is not a valid header name.";
        return null;
    }

    public static AIProtocolPreset CloneProtocol(AIProtocolPreset protocol) =>
        JsonSerializer.Deserialize<AIProtocolPreset>(JsonSerializer.Serialize(protocol, Options), Options)!;

    /// <summary>A plain-language problem with the user's file, or null when it is absent or applied.</summary>
    public static string? Problem => Result.Problem;

    public static int Limit(string key) => Current.Limit(key);

    public static string Prompt(string key, params (string Name, string Value)[] values) => AIConfiguration.Format(FeaturePrompts.Prompts(key), values);

    public static string Message(string key, params (string Name, string Value)[] values) => Current.Message(key, values);

    private static string? PathFor(string? directory) => string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, UserFileName);

    private static (bool, long, long) Stamp(string? path)
    {
        try
        {
            if (path is null || !File.Exists(path)) return (false, 0, 0);
            var info = new FileInfo(path);
            return (true, info.LastWriteTimeUtc.Ticks, info.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (false, -1, -1); }
    }

    /// <summary>The shipped default configuration, read from the data file embedded in the application.</summary>
    public static string DefaultJson()
    {
        using var stream = typeof(AIConfig).Assembly.GetManifestResourceStream(DefaultResource)
            ?? throw new InvalidOperationException("The shipped AI configuration is missing from this build.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Reads the default and, when the file exists, layers it over the default. Never throws for a bad user file.</summary>
    public static AIConfigLoadResult Load(string? userFile)
    {
        var defaults = JsonNode.Parse(DefaultJson(), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
            ?? throw new InvalidOperationException("The shipped AI configuration is not a JSON object.");
        var shipped = Validate(defaults);
        if (userFile is null || !File.Exists(userFile)) return new AIConfigLoadResult(shipped, null, false, userFile);
        try
        {
            var info = new FileInfo(userFile);
            if (info.Length > MaximumUserFileBytes) throw new AIConfigurationException("The file is larger than 1 MiB.");
            var text = File.ReadAllText(userFile);
            var user = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                ?? throw new AIConfigurationException("The file must hold one JSON object.");
            var merged = (JsonObject)defaults.DeepClone();
            Merge(merged, user);
            var configured = Validate(merged, shipped);
            var isolationChanged = configured.Copilot.RestoreProcessIsolation(shipped.Copilot);
            var warning = isolationChanged ? "The CLI process isolation settings are supplied by Tern. Other valid AI configuration settings were applied." : null;
            return new AIConfigLoadResult(configured, warning, true, userFile);
        }
        catch (Exception ex) when (ex is JsonException or AIConfigurationException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var reason = ex is JsonException ? "it is not valid JSON (" + ex.Message + ")" : ex.Message;
            return new AIConfigLoadResult(shipped, $"Tern could not use {UserFileName}: {reason} The built-in AI settings are being used instead.", false, userFile);
        }
    }

    private static readonly string[] ArrayKeys = ["id", "purpose"];

    private static void Merge(JsonObject target, JsonObject over)
    {
        foreach (var (key, value) in over.ToArray())
        {
            if (value is null) continue;
            if (target[key] is JsonObject inner && value is JsonObject overInner) Merge(inner, overInner);
            else if (target[key] is JsonArray list && value is JsonArray overList && KeyOf(list, overList) is { } name) MergeList(list, overList, name);
            else target[key] = value.DeepClone();
        }
    }

    private static string? KeyOf(JsonArray first, JsonArray second) =>
        ArrayKeys.FirstOrDefault(k => first.Concat(second).All(item => item is JsonObject o && o[k] is JsonValue));

    private static void MergeList(JsonArray list, JsonArray over, string key)
    {
        foreach (var item in over.OfType<JsonObject>())
        {
            var id = item[key]!.ToString();
            var existing = list.OfType<JsonObject>().FirstOrDefault(o => o[key]!.ToString() == id);
            if (item["remove"] is JsonValue { } flag && flag.TryGetValue<bool>(out var remove) && remove)
            {
                if (existing is not null) list.Remove(existing);
            }
            else if (existing is not null) Merge(existing, item);
            else list.Add(item.DeepClone());
        }
    }

    private static AIConfiguration Validate(JsonObject document, AIConfiguration? defaults = null)
    {
        AIConfiguration config;
        try { config = document.Deserialize<AIConfiguration>(Options) ?? throw new AIConfigurationException("The configuration is empty."); }
        catch (JsonException ex) { throw new AIConfigurationException("A value has the wrong type (" + ex.Message + ")."); }
        if (config.KnowledgeChangeStems is null || config.KnowledgeChangeStems.Any(string.IsNullOrWhiteSpace) ||
            config.KnowledgeMeaningGroups is null || config.KnowledgeMeaningGroups.Any(group => group is null || group.Any(string.IsNullOrWhiteSpace)))
            throw new AIConfigurationException("Knowledge search terms must contain nonempty strings.");
        if (config.SchemaVersion != 1) throw new AIConfigurationException("schemaVersion must be 1.");

        foreach (var (id, protocol) in config.Protocols)
        {
            protocol.Id = id;
            if (!Enum.TryParse<AIWireKind>(protocol.Kind, true, out var kind) || !Enum.IsDefined(kind)) throw new AIConfigurationException($"Protocol '{id}' has an unknown kind '{protocol.Kind}'.");
            if (string.IsNullOrWhiteSpace(protocol.Name)) throw new AIConfigurationException($"Protocol '{id}' needs a name.");
            if (string.IsNullOrWhiteSpace(protocol.Auth.Header)) throw new AIConfigurationException($"Protocol '{id}' needs an auth header.");
            if (protocol.ReplyTokenCap < 0 || protocol.ContextFloor < 0 || protocol.ContextMaximum < 0 || protocol.ContextHeadroomTokens < 0 || protocol.MinimumReportedReplyCap < 0)
                throw new AIConfigurationException($"Protocol '{id}' has a negative number.");
            foreach (var header in protocol.StaticHeaders.Keys.Append(protocol.Auth.Header).Append(protocol.WorkspaceHeader ?? "").Concat(protocol.RequestIdHeaders))
                if (header.Any(c => c <= ' ' || c > '~' || c == ':')) throw new AIConfigurationException($"Protocol '{id}' has an invalid header name '{header}'.");
        }
        if (config.Protocols.Count == 0) throw new AIConfigurationException("At least one protocol is required.");
        if (!config.Protocols.ContainsKey(config.DefaultProtocol)) throw new AIConfigurationException("defaultProtocol must name one of the protocols.");
        foreach (var (id, protocol) in config.Protocols)
            if (WireProblem(protocol) is { } wire) throw new AIConfigurationException($"Protocol '{id}': {wire}");
        if (config.Mcp.Wire.Count == 0) throw new AIConfigurationException("mcp needs its wire values.");

        if (config.Providers.Count == 0) throw new AIConfigurationException("At least one service is required.");
        if (config.Providers.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != config.Providers.Count)
            throw new AIConfigurationException("Service ids must be unique.");
        if (config.Providers.Count(p => p.Custom) != 1) throw new AIConfigurationException("Exactly one service must be marked custom.");
        foreach (var provider in config.Providers)
        {
            if (string.IsNullOrWhiteSpace(provider.Id) || provider.Id.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-'))) throw new AIConfigurationException($"Service id '{provider.Id}' may use only letters, digits and hyphens.");
            if (string.IsNullOrWhiteSpace(provider.Name)) throw new AIConfigurationException($"Service '{provider.Id}' needs a name.");
            if (!config.Protocols.ContainsKey(provider.Protocol)) throw new AIConfigurationException($"Service '{provider.Id}' uses unknown protocol '{provider.Protocol}'.");
            if (provider.AllowedProtocols?.Any(p => !config.Protocols.ContainsKey(p)) == true) throw new AIConfigurationException($"Service '{provider.Id}' allows an unknown protocol.");
            if (provider.LegacyMatch is not (null or "endpoint" or "protocol" or "fallback")) throw new AIConfigurationException($"Service '{provider.Id}' has an unknown legacyMatch.");
            if (provider.ModelDefaults is null || provider.ModelDefaults.Any(m => m is null || string.IsNullOrWhiteSpace(m.Id)
                || !Enum.IsDefined(m.Tier) || m.ContextTokens <= 0 || m.MaximumOutputTokens <= 0 || m.Reasoning is null
                || m.Reasoning.Any(level => string.IsNullOrWhiteSpace(level) || level != level.Trim() || level.Any(char.IsControl))))
                throw new AIConfigurationException($"Service '{provider.Id}' has invalid model defaults.");
            foreach (var url in provider.ProtocolEndpoints.Values.Append(provider.Endpoint).Append(provider.ModelsEndpoint ?? "").Append(provider.Documentation))
                if (url.Length > 0 && !IsUrl(url)) throw new AIConfigurationException($"Service '{provider.Id}' has an address that is not a full HTTPS (or local HTTP) URL: {url}");
            if (!provider.Custom && provider.Endpoint.Length == 0) throw new AIConfigurationException($"Service '{provider.Id}' needs an endpoint.");
        }

        foreach (var (key, value) in config.Text)
            if (string.IsNullOrEmpty(value) || defaults is not null && string.IsNullOrWhiteSpace(value)
                && !(defaults.Text.TryGetValue(key, out var original) && string.IsNullOrWhiteSpace(original)))
                throw new AIConfigurationException($"'{key}' must not be empty.");
        foreach (var (key, value) in config.Limits)
            if (value <= 0) throw new AIConfigurationException($"Limit '{key}' must be a positive number.");

        var purposes = Enum.GetNames<AIPurpose>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tiers = Enum.GetNames<AIModelTier>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var purpose in purposes)
            if (!config.Features.Any(f => string.Equals(f.Purpose, purpose, StringComparison.OrdinalIgnoreCase))) throw new AIConfigurationException($"features needs an entry for '{purpose}'.");
        foreach (var feature in config.Features)
        {
            if (!purposes.Contains(feature.Purpose) || !tiers.Contains(feature.Tier)
                || feature.MaxOutputTokens < 0 || feature.PromptVersion < 1 || string.IsNullOrWhiteSpace(feature.Feature))
                throw new AIConfigurationException($"Feature '{feature.Purpose}' has an invalid value.");
        }
        if (config.Features.Select(f => f.Purpose.ToUpperInvariant()).Distinct().Count() != config.Features.Count)
            throw new AIConfigurationException("Each purpose may appear only once in features.");

        if (config.QuickActions.Select(a => a.Id).Distinct(StringComparer.Ordinal).Count() != config.QuickActions.Count)
            throw new AIConfigurationException("Quick action ids must be unique.");
        foreach (var action in config.QuickActions)
            if (string.IsNullOrWhiteSpace(action.Id) || string.IsNullOrWhiteSpace(action.Label))
                throw new AIConfigurationException($"Quick action '{action.Id}' needs an id and label.");
        if (string.IsNullOrWhiteSpace(config.Copilot.ExecutableName) || config.Copilot.DefaultPath.Count == 0)
            throw new AIConfigurationException("copilot needs an executableName and defaultPath.");
        if (config.Copilot.Arguments.Count == 0 || config.Copilot.Wire.Values.Any(string.IsNullOrWhiteSpace) || config.Copilot.Wire.Count == 0)
            throw new AIConfigurationException("copilot needs arguments and wire values.");
        if (config.Limits.TryGetValue("sendCharacters.min", out var min) && config.Limits.TryGetValue("sendCharacters.max", out var max)
            && config.Limits.TryGetValue("sendCharacters.default", out var normal) && !(min <= normal && normal <= max))
            throw new AIConfigurationException("sendCharacters.default must lie between sendCharacters.min and sendCharacters.max.");
        return config;
    }

    private static bool IsUrl(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)
        && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment);
}
