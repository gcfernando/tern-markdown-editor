using System.Text.Json;
using System.Text.Json.Nodes;
using Tern.App;
using Tern.App.AI;

namespace Tern.Desktop.Services;

public interface IAIProviderAdapter
{
    string Id { get; }
    string Name { get; }
    string Describe { get; }
    /// <summary>The protocol settings this adapter speaks: the ones saved on the connection.</summary>
    AIProtocolPreset Preset { get; }
    /// <summary>Null means this catalog entry does not establish text generation support.</summary>
    bool? SupportsTextGeneration(JsonElement catalogEntry, Uri generationEndpoint) => null;
    IReadOnlyList<string> ReasoningChoices(JsonElement catalogEntry) => [];
    IReadOnlyDictionary<string, string> ReasoningLabels(JsonElement catalogEntry) => new Dictionary<string, string>();
    AIReasoningToggles? ReasoningToggleControls(JsonElement catalogEntry) => null;
    (bool Required, string? Default) ReasoningRequirement(JsonElement catalogEntry, IReadOnlyList<string> choices) => default;
    AIModelCapacity ReadCapacity(JsonElement catalogEntry) => AIModelCatalogReader.ReadCapacity(catalogEntry);
    int? RequestedOutputTokens(AIRequest request) => RequestedOutputTokens(request.Purpose);
    int? RequestedOutputTokens(AIPurpose purpose) => null;
    string CreateRequest(string model, string reviewedMessage);
    string CreateRequest(string model, AIRequest request) => CreateRequest(model, request.Text);
    string CreateRequest(string model, AIRequest request, string instructionRole) => CreateRequest(model, request);
    bool SupportsStreaming => false;
    string CreateStreamingRequest(string model, AIRequest request, string instructionRole) =>
        throw new NotSupportedException(AIConfig.Message("err.noStreaming"));
    string CreateRequest(string model, AIRequest request, string instructionRole, AIWireOptions options) => CreateRequest(model, request, instructionRole);
    string CreateStreamingRequest(string model, AIRequest request, string instructionRole, AIWireOptions options) => CreateStreamingRequest(model, request, instructionRole);
    string ReadResponse(JsonElement response);
}

internal interface IReplyTokenLimitAdapter
{
    string CreateCappedRequest(string model, AIRequest request, int replyTokens, bool stream);
}

public static class AIProviders
{
    private sealed record Catalog(AIConfiguration Source, IReadOnlyList<IAIProviderAdapter> Adapters);
    private static volatile Catalog? _catalog;

    /// <summary>One adapter for each protocol in the AI configuration, rebuilt when the configuration changes.</summary>
    public static IReadOnlyList<IAIProviderAdapter> All
    {
        get
        {
            var config = AIConfig.Current;
            if (_catalog is { } cached && ReferenceEquals(cached.Source, config)) return cached.Adapters;
            var adapters = config.Protocols.Values.Select(Create).ToArray();
            _catalog = new Catalog(config, adapters);
            return adapters;
        }
    }

    /// <summary>An adapter for protocol settings, such as the ones saved on a connection.</summary>
    public static IAIProviderAdapter Create(AIProtocolPreset preset) => preset.WireKind switch
    {
        AIWireKind.OllamaChat => new OllamaChatAdapter(preset),
        AIWireKind.AnthropicMessages => new AnthropicMessagesAdapter(preset),
        AIWireKind.ChatCompletions => new ChatCompletionsAdapter(preset),
        _ => throw new NotSupportedException(AIConfig.Message("err.selectProtocol")),
    };

    /// <summary>The adapter for a saved connection, built from that connection's own protocol settings.</summary>
    public static IAIProviderAdapter For(AIConnectionProfile profile) => Create(profile.Protocol);

    public static IAIProviderAdapter Get(string id) => All.FirstOrDefault(p => p.Id == id)
        ?? throw new ArgumentException(AIConfig.Message("err.selectProtocol"), nameof(id));

    /// <summary>Reads a text field without failing when a service sends another JSON type.</summary>
    private static bool Says(JsonElement element, string name, string value) => element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String && field.GetString() == value;

    /// <summary>A present but empty message is an empty answer, which callers explain. Null means the model wrote nothing.</summary>
    private static string? MessageText(AIProtocolPreset preset, JsonElement holder)
    {
        if (holder.ValueKind != JsonValueKind.Object || !holder.TryGetProperty(preset.W("messageField"), out var message) || message.ValueKind != JsonValueKind.Object
            || !message.TryGetProperty(preset.W("contentField"), out var content)) return null;
        return ReadChatContent(preset, content);
    }

    /// <summary>Reads final text chunks from chat responses and stream deltas, preserving their order.</summary>
    internal static string? ReadChatContent(AIProtocolPreset preset, JsonElement content)
    {
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
        if (content.ValueKind == JsonValueKind.Null) return "";
        if (content.ValueKind != JsonValueKind.Array) return null;
        var text = new System.Text.StringBuilder();
        foreach (var chunk in content.EnumerateArray())
        {
            if (chunk.ValueKind != JsonValueKind.Object || !chunk.TryGetProperty(preset.W("typeField"), out var type)) return null;
            if (type.ValueKind != JsonValueKind.String) return null;
            if (type.ValueEquals("thinking")) continue;
            if (!type.ValueEquals("text") || !chunk.TryGetProperty(preset.W("textField"), out var value) || value.ValueKind != JsonValueKind.String) return null;
            text.Append(value.GetString());
        }
        return text.ToString();
    }

    private sealed class ChatCompletionsAdapter(AIProtocolPreset preset) : IAIProviderAdapter
    {
        public (bool Required, string? Default) ReasoningRequirement(JsonElement entry, IReadOnlyList<string> choices)
        {
            var field = preset.W("reasoningEffortSetting");
            if (!entry.TryGetProperty("request_schema", out var schema) || schema.ValueKind != JsonValueKind.Object
                || !schema.TryGetProperty("required", out var required) || required.ValueKind != JsonValueKind.Array
                || !required.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.String && value.ValueEquals(field))) return default;
            if (choices.Count == 0) return (true, null);
            if (choices.Count == 1) return (true, choices[0]);
            return (true, ReasoningParameter(entry) is { } parameter && parameter.TryGetProperty("default", out var value) && value.ValueKind == JsonValueKind.String
                && choices.Contains(value.GetString(), StringComparer.Ordinal) ? value.GetString() : null);
        }
        public int? RequestedOutputTokens(AIPurpose purpose)
        {
            var limit = preset.ReplyTokenCap > 0 ? preset.ReplyTokenCap : AIFeatureProfiles.For(purpose).MaxOutputTokens;
            return limit > 0 ? limit : null;
        }
        public IReadOnlyList<string> ReasoningChoices(JsonElement entry)
        {
            if (entry.TryGetProperty("reasoning", out var reasoning) && reasoning.ValueKind == JsonValueKind.Object
                && reasoning.TryGetProperty("supported_efforts", out var supported) && supported.ValueKind == JsonValueKind.Array)
            {
                bool mandatory = reasoning.TryGetProperty("mandatory", out var required) && required.ValueKind == JsonValueKind.True;
                return supported.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
                    .Select(value => value.GetString()!).Where(value => value.Length > 0 && AIWireOptions.IsValidEffort(value) && (!mandatory || value != "none"))
                    .Distinct(StringComparer.Ordinal).ToArray();
            }
            var result = new List<string>();
            if (entry.TryGetProperty("capabilities", out var capabilities) && capabilities.ValueKind == JsonValueKind.Object
                && capabilities.TryGetProperty(preset.W("reasoningEffortSetting"), out var levels) && levels.ValueKind == JsonValueKind.Array)
                result.AddRange(levels.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String)
                    .Select(value => value.GetString()!).Where(value => value.Length > 0 && AIWireOptions.IsValidEffort(value)));
            if (ReasoningParameter(entry) is { } parameter) result.AddRange(ReadEnum(parameter, false));
            if (ReasoningToggleControls(entry) is { } toggles)
                result.AddRange(new[] { toggles.Enabled, toggles.Disabled }.OfType<string>().Concat(toggles.StringValues));
            return result.Distinct(StringComparer.Ordinal).ToArray();
        }

        public IReadOnlyDictionary<string, string> ReasoningLabels(JsonElement entry)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (ReasoningParameter(entry) is { } parameter) ReadLabels(parameter, result);
            if (ToggleParameter(entry) is { } toggle) ReadLabels(toggle.Schema, result);
            return result;
        }

        public AIReasoningToggles? ReasoningToggleControls(JsonElement entry)
        {
            if (ToggleParameter(entry) is not { } parameter) return null;
            var choices = ReadEnum(parameter.Schema, true);
            if (parameter.Boolean)
            {
                if (choices.Count == 0 && parameter.Schema.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String && type.ValueEquals("boolean")
                    && !parameter.Schema.TryGetProperty("enum", out _) && !parameter.Schema.TryGetProperty("const", out _)
                    && !parameter.Schema.TryGetProperty("oneOf", out _)) choices = [bool.TrueString.ToLowerInvariant(), bool.FalseString.ToLowerInvariant()];
                return choices.Count == 0 ? null : new(choices.FirstOrDefault(value => value == "true"), choices.FirstOrDefault(value => value == "false")) { RequestPath = parameter.Path };
            }
            return choices.Count == 0 ? null : new(null, null) { RequestPath = parameter.Path, StringValues = choices.ToArray() };
        }

        private JsonElement? ReasoningParameter(JsonElement entry) => PropertySchema(entry, [preset.W("reasoningEffortSetting")]);

        private static (JsonElement Schema, string[] Path, bool Boolean)? ToggleParameter(JsonElement entry)
        {
            if (PropertySchema(entry, ["reasoning", "enabled"]) is { } enabled) return (enabled, ["reasoning", "enabled"], true);
            if (PropertySchema(entry, ["thinking", "type"]) is { } type) return (type, ["thinking", "type"], false);
            return null;
        }

        private static JsonElement? PropertySchema(JsonElement entry, IReadOnlyList<string> path)
        {
            if (!entry.TryGetProperty("request_schema", out var schema) || schema.ValueKind != JsonValueKind.Object) return null;
            foreach (var field in path)
                if (!schema.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object
                    || !properties.TryGetProperty(field, out schema) || schema.ValueKind != JsonValueKind.Object) return null;
            return schema;
        }

        private static IReadOnlyList<string> ReadEnum(JsonElement schema, bool allowBoolean)
        {
            static string? Value(JsonElement value, bool boolean) => value.ValueKind == JsonValueKind.String ? value.GetString()
                : boolean && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetRawText() : null;
            bool hasEnum = schema.TryGetProperty("enum", out var values);
            if (schema.TryGetProperty("const", out var constant))
            {
                var choice = Value(constant, allowBoolean);
                if (string.IsNullOrEmpty(choice) || !AIWireOptions.IsValidEffort(choice)
                    || hasEnum && (values.ValueKind != JsonValueKind.Array || !values.EnumerateArray().Any(value => Value(value, allowBoolean) == choice))) return [];
                return [choice];
            }
            if (hasEnum)
                return values.ValueKind != JsonValueKind.Array ? [] : values.EnumerateArray().Select(value => Value(value, allowBoolean))
                    .OfType<string>().Where(value => value.Length > 0 && AIWireOptions.IsValidEffort(value)).Distinct(StringComparer.Ordinal).ToArray();
            return schema.TryGetProperty("oneOf", out var variants) && variants.ValueKind == JsonValueKind.Array
                ? variants.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.Object).SelectMany(value => ReadEnum(value, allowBoolean)).Distinct(StringComparer.Ordinal).ToArray() : [];
        }

        private static void ReadLabels(JsonElement schema, Dictionary<string, string> labels)
        {
            if (schema.TryGetProperty("const", out var constant) && schema.TryGetProperty("title", out var title))
                Add(constant.ValueKind == JsonValueKind.String ? constant.GetString() : constant.GetRawText(), title);
            if (schema.TryGetProperty("enum", out var values) && values.ValueKind == JsonValueKind.Array
                && (schema.TryGetProperty("enumNames", out var names) || schema.TryGetProperty("x-enumNames", out names)) && names.ValueKind == JsonValueKind.Array)
            {
                var options = values.EnumerateArray().ToArray();
                var titles = names.EnumerateArray().ToArray();
                for (int index = 0; index < Math.Min(options.Length, titles.Length); index++)
                    Add(options[index].ValueKind == JsonValueKind.String ? options[index].GetString() : options[index].GetRawText(), titles[index]);
            }
            if (schema.TryGetProperty("oneOf", out var variants) && variants.ValueKind == JsonValueKind.Array)
                foreach (var variant in variants.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.Object)) ReadLabels(variant, labels);

            void Add(string? value, JsonElement label)
            {
                if (!string.IsNullOrEmpty(value) && label.ValueKind == JsonValueKind.String && label.GetString()?.Trim() is { Length: > 0 } text
                    && !text.Any(char.IsControl)) labels[value] = text;
            }
        }
        public bool? SupportsTextGeneration(JsonElement entry, Uri generationEndpoint)
        {
            static bool? IncludesText(JsonElement metadata, string field)
            {
                if (metadata.ValueKind != JsonValueKind.Object || !metadata.TryGetProperty(field, out var values) || values.ValueKind != JsonValueKind.Array) return null;
                bool found = false;
                foreach (var value in values.EnumerateArray())
                {
                    if (value.ValueKind != JsonValueKind.String) return null;
                    found |= value.ValueEquals("text");
                }
                return found;
            }
            entry.TryGetProperty("architecture", out var architecture);
            var modalities = IncludesText(architecture, "input_modalities") & IncludesText(architecture, "output_modalities");
            if (modalities == false) return false;
            if (!entry.TryGetProperty("supported_endpoints", out var endpoints) || endpoints.ValueKind != JsonValueKind.Array
                || !endpoints.EnumerateArray().All(endpoint => endpoint.ValueKind == JsonValueKind.String)) return null;
            return modalities & endpoints.EnumerateArray().Any(endpoint =>
            {
                string address = endpoint.GetString()!;
                if (address.StartsWith('/')) return string.Equals(address.TrimEnd('/'), generationEndpoint.AbsolutePath.TrimEnd('/'), StringComparison.Ordinal)
                    || address == "/chat/completions";
                if (Uri.TryCreate(address, UriKind.Absolute, out var absolute)) return absolute == generationEndpoint;
                return address == "chat/completions";
            });
        }
        public AIProtocolPreset Preset => preset;
        public string Id => preset.Id;
        public string Name => preset.Name;
        public string Describe => preset.Describe;
        public bool SupportsStreaming => true;
        public string CreateRequest(string model, string reviewedMessage) => CreateRequest(model, AIRequest.CurrentText(reviewedMessage));
        public string CreateRequest(string model, AIRequest request) => CreateRequest(model, request, preset.W("systemRole"));
        public string CreateRequest(string model, AIRequest request, string instructionRole) => Request(model, request, instructionRole, false);
        public string CreateStreamingRequest(string model, AIRequest request, string instructionRole) => Request(model, request, instructionRole, true);
        public string CreateRequest(string model, AIRequest request, string instructionRole, AIWireOptions options) => Request(model, request, instructionRole, false, options);
        public string CreateStreamingRequest(string model, AIRequest request, string instructionRole, AIWireOptions options) => Request(model, request, instructionRole, true, options);
        private string Request(string model, AIRequest request, string instructionRole, bool stream, AIWireOptions? options = null)
        {
            var messages = new JsonArray();
            string Field(string key) => preset.W(key);
            // A service that refuses the system role is learned once; its instructions then travel at the top of the user message.
            if (options is null || options.Allows(AIWireOptions.SystemRole))
            {
                messages.Add(new JsonObject { [Field("roleField")] = instructionRole, [Field("contentField")] = request.Instructions });
                messages.Add(new JsonObject { [Field("roleField")] = Field("userRole"), [Field("contentField")] = request.UserInput });
            }
            else messages.Add(new JsonObject { [Field("roleField")] = Field("userRole"), [Field("contentField")] = request.Instructions + request.UserInput });
            var body = new JsonObject { [Field("modelField")] = model, [Field("streamField")] = stream, [Field("messagesField")] = messages };
            if (options is null) return body.ToJsonString();
            var profile = options.Profile;
            // Every optional setting is offered to any service; one that rejects a setting is learned and not asked again.
            if (stream && options.Allows(Field("streamOptionsSetting"))) body[Field("streamOptionsSetting")] = new JsonObject { [Field("includeUsageField")] = true };
            if (options.EffortFor() is { } effort)
            {
                if (request.ReasoningTogglePath is { Count: > 0 } path && (request.ReasoningToggle.HasValue || request.ReasoningToggleValue is not null))
                    SetReasoningToggle(body, path, request.ReasoningToggleValue is { } word ? JsonValue.Create(word)! : JsonValue.Create(request.ReasoningToggle!.Value)!);
                else if (options.Allows(Field("reasoningEffortSetting"))) body[Field("reasoningEffortSetting")] = effort;
            }
            if (RequestedOutputTokens(request.Purpose) is { } replyCap && options.Allows(Field("maxCompletionTokensSetting")))
                body[Field("maxCompletionTokensSetting")] = request.Capacity?.LimitOutput(replyCap) ?? replyCap;
            if (profile.Json && options.Allows(Field("responseFormatSetting")))
                body[Field("responseFormatSetting")] = request.Schema is { } schema
                    ? new JsonObject { [Field("typeField")] = Field("jsonSchemaType"), [Field("jsonSchemaField")] = new JsonObject { [Field("nameField")] = schema.Name, [Field("strictField")] = true, [Field("schemaField")] = AIWireOptions.SchemaNode(schema) } }
                    : new JsonObject { [Field("typeField")] = Field("jsonObjectType") };
            return body.ToJsonString();
        }
        private static void SetReasoningToggle(JsonObject body, IReadOnlyList<string> path, JsonNode value)
        {
            if (path.Any(field => string.IsNullOrWhiteSpace(field) || field.Any(char.IsControl)))
                throw new InvalidOperationException(AIConfig.Message("err.reasoningRequestPath"));
            var parent = body;
            for (int index = 0; index < path.Count - 1; index++)
            {
                if (parent[path[index]] is JsonObject existing) { parent = existing; continue; }
                if (parent.ContainsKey(path[index])) throw new InvalidOperationException(AIConfig.Message("err.reasoningRequestConflict"));
                var child = new JsonObject();
                parent[path[index]] = child;
                parent = child;
            }
            if (parent.ContainsKey(path[^1])) throw new InvalidOperationException(AIConfig.Message("err.reasoningRequestConflict"));
            parent[path[^1]] = value;
        }
        public string ReadResponse(JsonElement response)
        {
            if (response.TryGetProperty(preset.W("choicesField"), out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                if (Says(choices[0], preset.W("finishReasonField"), preset.W("lengthReason")))
                    throw new AIReplyIncompleteException(preset.CutShortMessage);
                if (MessageText(preset, choices[0]) is { } text) return text;
            }
            throw new InvalidOperationException(preset.UnreadableReplyMessage);
        }
    }

    private sealed class OllamaChatAdapter(AIProtocolPreset preset) : IAIProviderAdapter
    {
        public bool? SupportsTextGeneration(JsonElement entry, Uri generationEndpoint) =>
            entry.TryGetProperty("capabilities", out var capabilities) && capabilities.ValueKind == JsonValueKind.Array
                && capabilities.EnumerateArray().All(value => value.ValueKind == JsonValueKind.String)
                ? capabilities.EnumerateArray().Any(value => value.ValueEquals("completion")) : null;
        public AIProtocolPreset Preset => preset;
        public string Id => preset.Id;
        public string Name => preset.Name;
        public string Describe => preset.Describe;
        public bool SupportsStreaming => true;
        // Require the server to reject an oversized prompt rather than silently dropping history.
        public string CreateRequest(string model, string reviewedMessage) => CreateRequest(model, AIRequest.CurrentText(reviewedMessage));
        public string CreateRequest(string model, AIRequest request) => Request(model, request, false);
        public string CreateStreamingRequest(string model, AIRequest request, string instructionRole) => Request(model, request, true);
        public string CreateRequest(string model, AIRequest request, string instructionRole, AIWireOptions options) => Request(model, request, false, options);
        public string CreateStreamingRequest(string model, AIRequest request, string instructionRole, AIWireOptions options) => Request(model, request, true, options);
        private string Request(string model, AIRequest request, bool stream, AIWireOptions? options = null)
        {
            var messages = new JsonArray { new JsonObject { [preset.W("roleField")] = preset.W("systemRole"), [preset.W("contentField")] = request.Instructions } };
            messages.Add(new JsonObject { [preset.W("roleField")] = preset.W("userRole"), [preset.W("contentField")] = request.UserInput });
            var body = new JsonObject
            {
                [preset.W("modelField")] = model, [preset.W("streamField")] = stream,
                ["truncate"] = false, ["shift"] = false,
                [preset.W("messagesField")] = messages,
            };
            if (options is not null && options.Profile.Json && options.Allows(preset.W("formatSetting")))
                body[preset.W("formatSetting")] = request.Schema is { } schema ? AIWireOptions.SchemaNode(schema) : preset.W("jsonFormatValue");
            if (options is not null && preset.KeepAlive is { Length: > 0 } keepAlive && options.Allows(preset.W("keepAliveSetting"))) body[preset.W("keepAliveSetting")] = keepAlive;
            if (options?.EffortFor() is { } effort && options.Allows(preset.W("thinkSetting")))
                body[preset.W("thinkSetting")] = request.ReasoningToggle is { } toggle ? JsonValue.Create(toggle) : JsonValue.Create(effort);

            // Without explicit sizing preferences the server manages its own context.
            // For a user-defined range, budget the serialized request conservatively in UTF-8 bytes.
            if (preset.ContextFloor > 0 || preset.ContextMaximum > 0 || preset.ContextHeadroomTokens > 0)
            {
                var maximum = Math.Min(preset.ContextMaximum > 0 ? preset.ContextMaximum : int.MaxValue,
                    request.Capacity?.ContextTokens ?? int.MaxValue);
                if (preset.ContextFloor > maximum) throw new InvalidOperationException(AIConfig.Message("err.contextBounds"));
                long estimate = (long)System.Text.Encoding.UTF8.GetByteCount(body.ToJsonString()) + preset.ContextHeadroomTokens;
                body[preset.W("optionsField")] = new JsonObject
                {
                    [preset.W("numCtxField")] = (int)Math.Clamp(estimate, preset.ContextFloor, maximum)
                };
            }
            return body.ToJsonString();
        }

        public string ReadResponse(JsonElement response)
        {
            if (Says(response, preset.W("doneReasonField"), preset.W("lengthReason")))
                throw new AIReplyIncompleteException(preset.CutShortMessage);
            if (MessageText(preset, response) is { } text) return text;
            throw new InvalidOperationException(preset.UnreadableReplyMessage);
        }
    }

    private sealed class AnthropicMessagesAdapter(AIProtocolPreset preset) : IAIProviderAdapter, IReplyTokenLimitAdapter
    {
        public int? RequestedOutputTokens(AIPurpose purpose) => preset.ReplyTokenCap > 0 ? preset.ReplyTokenCap : null;
        public bool? SupportsTextGeneration(JsonElement entry, Uri generationEndpoint) =>
            Says(entry, preset.W("typeField"), preset.W("modelObjectType")) && entry.TryGetProperty("capabilities", out var capabilities)
            && capabilities.ValueKind == JsonValueKind.Object && entry.TryGetProperty("max_input_tokens", out var input)
            && input.ValueKind == JsonValueKind.Number && input.TryGetInt64(out var capacity) && capacity > 0 ? true : null;

        public IReadOnlyList<string> ReasoningChoices(JsonElement entry)
        {
            if (!entry.TryGetProperty("capabilities", out var capabilities) || capabilities.ValueKind != JsonValueKind.Object
                || !capabilities.TryGetProperty("effort", out var effort) || effort.ValueKind != JsonValueKind.Object
                || !effort.TryGetProperty("supported", out var supported) || supported.ValueKind != JsonValueKind.True) return [];
            return effort.EnumerateObject().Where(option => option.Value.ValueKind == JsonValueKind.Object
                && option.Value.TryGetProperty("supported", out var allowed) && allowed.ValueKind == JsonValueKind.True)
                .Select(option => option.Name).Where(name => name.Length > 0 && AIWireOptions.IsValidEffort(name)).Distinct(StringComparer.Ordinal).ToArray();
        }

        public string CreateCappedRequest(string model, AIRequest request, int replyTokens, bool stream = false)
        {
            var body = new JsonObject
            {
                [preset.W("modelField")] = model, [preset.W("maxTokensField")] = request.Capacity?.LimitOutput(replyTokens) ?? replyTokens, [preset.W("streamField")] = stream,
                [preset.W("systemField")] = request.Instructions,
                [preset.W("messagesField")] = new JsonArray(new JsonObject { [preset.W("roleField")] = preset.W("userRole"), [preset.W("contentField")] = request.UserInput }),
            };
            if (request.ReasoningEffort is { Length: > 0 } effort && AIWireOptions.IsValidEffort(effort))
                body["output_config"] = new JsonObject { ["effort"] = effort };
            return body.ToJsonString();
        }

        public AIProtocolPreset Preset => preset;
        public string Id => preset.Id;
        public string Name => preset.Name;
        public string Describe => preset.Describe;
        public bool SupportsStreaming => true;
        public string CreateRequest(string model, string reviewedMessage) => CreateRequest(model, AIRequest.CurrentText(reviewedMessage));
        public string CreateRequest(string model, AIRequest request) => CreateCappedRequest(model, request, preset.ReplyTokenCap);
        public string CreateStreamingRequest(string model, AIRequest request, string instructionRole) => CreateCappedRequest(model, request, preset.ReplyTokenCap, true);
        public string ReadResponse(JsonElement response)
        {
            if (Says(response, preset.W("stopReasonField"), preset.W("maxTokensReason")))
                throw new AIReplyIncompleteException(preset.CutShortMessage);
            if (response.TryGetProperty(preset.W("contentField"), out var content) && content.ValueKind == JsonValueKind.Array)
            {
                var parts = content.EnumerateArray().Where(p => Says(p, preset.W("typeField"), preset.W("textType"))
                    && p.TryGetProperty(preset.W("textField"), out var text) && text.ValueKind == JsonValueKind.String)
                    .Select(p => p.GetProperty(preset.W("textField")).GetString()).ToArray();
                if (parts.Length > 0) return string.Join("\n", parts);
                if (content.GetArrayLength() == 0) return "";
            }
            throw new InvalidOperationException(preset.UnreadableReplyMessage);
        }
    }
}

public sealed record AIConnectionProfile(string Id, string Name, string Provider, string Endpoint, string Model,
    string? ServiceId = null, bool UseCustomEndpoint = false, string? DiscoveryEndpoint = null, string? WorkspaceId = null, int? TimeoutSeconds = null, int? SendCharacters = null)
{
    /// <summary>Characters Tern can send to this AI at one time. Older saved connections receive the default.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(SendCharactersJsonConverter))]
    public int? SendCharacters
    {
        get
        {
            using var settings = AIConfig.ForRequest(Settings?.Limits);
            return field ?? AIConnectionRules.DefaultSendCharacters;
        }
        init;
    } = SendCharacters;

    /// <summary>The explicit reasoning option for the Smart role. A blank value uses the selected provider's default.</summary>
    public string? ReasoningEffort { get; init; }

    /// <summary>The independent Fast-role option. A missing or empty value leaves effort to the selected provider.</summary>
    public string? FastReasoningEffort { get; init; }

    public string? EffortFor(AIPurpose purpose) => EffortFor(RouteFor(purpose));

    private string? EffortFor(AIModelRoute route)
    {
        var known = route.Tier == AIModelTier.Fast ? FastCapabilities : SmartCapabilities;
        var effort = route.Tier == AIModelTier.Fast ? FastReasoningEffort : ReasoningEffort;
        if (known is null) return string.IsNullOrEmpty(effort) ? null : effort;
        return known.Model == route.Model ? known.ResolveReasoning(effort) : null;
    }

    /// <summary>How many parts can be sent together. Blank uses the configured default.</summary>
    public int? PartsAtOnce { get; init; }

    /// <summary>The Fast model, used for short, simple features. <see cref="Model"/> is the Smart model. Either may be blank, never both.</summary>
    public string? FastModel { get; init; }

    /// <summary>Read only: an earlier format kept the Smart model under its own name.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("SmartModel"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacySmartModel { get; init; }

    /// <summary>The model used for the Smart tier: its own field, or the Fast model when it is blank.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string SmartEffective => AIConnectionRules.EffectiveModel(Model, FastModel);

    /// <summary>The model used for the Fast tier: its own field, or the Smart model when it is blank.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string FastEffective => AIConnectionRules.EffectiveModel(FastModel, Model);

    /// <summary>Short text for lists and summaries: one name when both tiers share a model, otherwise both.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string ModelSummary => AIConnectionRules.SummarizeModels(FastModel, Model);

    public AIModelCapabilities? FastCapabilities { get; init; }
    public AIModelCapabilities? SmartCapabilities { get; init; }

    internal AIRequest Bind(AIRequest request)
    {
        var route = RouteFor(request.Purpose);
        if (route.Problem is not null) throw new InvalidOperationException(route.Problem);
        var selected = route.Tier == AIModelTier.Fast ? FastCapabilities : SmartCapabilities;
        if (selected?.Model != route.Model) selected = null;
        var effort = EffortFor(route);
        var toggle = selected?.ReasoningToggles?.For(effort);
        return request with { Capacity = selected?.Capacity, ConnectionId = Id, ReasoningEffort = effort,
            ReasoningToggle = toggle, ReasoningTogglePath = selected?.ReasoningToggles?.RequestPath,
            ReasoningToggleValue = selected?.ReasoningToggles?.StringFor(effort) };
    }

    internal AIModelRoute RouteFor(AIPurpose purpose) =>
        AIModelRoute.For(AIFeatureProfiles.For(purpose), FastModel, Model, FastCapabilities, SmartCapabilities, FastReasoningEffort, ReasoningEffort);

    public string ModelFor(AIPurpose purpose)
    {
        var route = RouteFor(purpose);
        return route.Problem is null ? route.Model : throw new InvalidOperationException(route.Problem);
    }

    /// <summary>How Tern talks to this connection: wire format, authentication and extra headers, reply cap and protocol rules. Saved with the connection.</summary>
    public Tern.App.AI.AIProtocolPreset? Settings { get; init; }

    /// <summary>The saved protocol settings. A connection saved before they existed starts from the data-file template of its protocol until it is upgraded.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Tern.App.AI.AIProtocolPreset Protocol => Settings ?? Tern.App.AI.AIConfig.Current.Protocol(Provider);

    // A legacy implicit send limit and its serialized explicit value describe the same profile.
    private (string Id, string Name, string Provider, string Endpoint, string Model, string? Service,
        bool CustomEndpoint, string? Discovery, string? Workspace, int? Timeout, int? SendLimit,
        string? Effort, string? FastEffort, int? Parts, string? Fast, string? LegacySmart, AIProtocolPreset? Settings) Metadata =>
        (Id, Name, Provider, Endpoint, Model, ServiceId, UseCustomEndpoint, DiscoveryEndpoint, WorkspaceId,
            TimeoutSeconds, SendCharacters, ReasoningEffort, FastReasoningEffort, PartsAtOnce, FastModel, LegacySmartModel, Settings);

    public bool Equals(AIConnectionProfile? other) => ReferenceEquals(this, other) || other is not null && Metadata.Equals(other.Metadata)
        && FastCapabilities == other.FastCapabilities && SmartCapabilities == other.SmartCapabilities;
    public override int GetHashCode() => HashCode.Combine(Metadata, FastCapabilities, SmartCapabilities);
    public override string ToString() => Name;

    internal bool Matches(AIConnectionProfile? other) => this == other;

    /// <summary>Older connections have one model: both tiers start with it.</summary>
    internal AIConnectionProfile Upgraded()
    {
        var smart = !string.IsNullOrWhiteSpace(LegacySmartModel) ? LegacySmartModel.Trim() : Model;
        var settings = Settings ?? Tern.App.AI.AIConfig.CloneProtocol(Tern.App.AI.AIConfig.Current.Protocol(Provider));
        return FastModel is not null && LegacySmartModel is null && Settings is not null ? this
            : this with { Model = smart, FastModel = FastModel ?? smart, LegacySmartModel = null, Settings = settings };
    }
}
public sealed class AIConnectionsChangedEventArgs(string directory) : EventArgs
{
    public string Directory { get; } = directory;
}

/// <summary>Connection metadata only. Secrets never enter this JSON store.</summary>
public interface IAIProfileStore
{
    IReadOnlyList<AIConnectionProfile> Load();
    void Save(IReadOnlyList<AIConnectionProfile> profiles);
}

public sealed class AIProfileStore(string directory) : IAIProfileStore
{
    public string FilePath { get; } = Path.Combine(directory, "ai-connections.json");
    public IReadOnlyList<AIConnectionProfile> Load()
    {
        lock (ProfileStorageLocks.For(FilePath)) return LoadCore();
    }
    private AIConnectionProfile[] LoadCore()
    {
        using var defaults = AIConfig.ForRequest(null);
        if (!File.Exists(FilePath)) return [];
        // Readers must permit atomic replacement while another window saves.
        byte[] saved;
        using (var input = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            if (input.Length > AIConfig.Limit("profileFileBytes")) throw new InvalidOperationException(AIConfig.Message("err.profileFileSize"));
            saved = new byte[input.Length];
            input.ReadExactly(saved);
        }
        var loaded = JsonSerializer.Deserialize<AIConnectionProfile[]>(saved) ?? [];
        var upgraded = loaded.Any(profile => profile is { FastModel: null } or { LegacySmartModel: not null });
        var profiles = loaded.Select(profile =>
        {
            if (profile is null) throw new InvalidOperationException(AIConfig.Message("err.profileInvalid"));
            var upgradedProfile = profile.Upgraded();
            using var settings = AIConfig.ForRequest(upgradedProfile.Protocol.Limits);
            return upgradedProfile with { SendCharacters = AIConnectionRules.NormalizeSendCharacters(upgradedProfile.SendCharacters) };
        }).ToArray();
        foreach (var profile in profiles) Validate(profile);
        if (upgraded || AIConnectionRules.NeedsSendCharactersUpdate(saved, profiles.Select(profile => profile.SendCharacters).ToArray()))
        {
            // The corrected value still applies this session if the file is read-only. Saving is tried again next time.
            try { SaveCore(profiles); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.TraceWarning("AI connection update was not saved: {0}", ex.Message); }
        }
        return profiles;
    }
    public void Save(IReadOnlyList<AIConnectionProfile> profiles)
    {
        lock (ProfileStorageLocks.For(FilePath)) SaveCore(profiles);
    }
    private void SaveCore(IReadOnlyList<AIConnectionProfile> profiles)
    {
        using var defaults = AIConfig.ForRequest(null);
        foreach (var profile in profiles) Validate(profile);
        Directory.CreateDirectory(directory);
        var temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(profiles));
            for (var attempt = 0; ; attempt++)
            {
                try { File.Move(temporary, FilePath, true); break; }
                catch (Exception ex) when (attempt < 5 && ex is IOException or UnauthorizedAccessException)
                { Thread.Sleep(10 * (attempt + 1)); }
            }
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Nonsecret temporary metadata can be cleaned up on a later run. */ }
        }
    }
    internal static void Validate(AIConnectionProfile? profile)
    {
        using var settings = AIConfig.ForRequest(profile?.Settings?.Limits);
        if (profile is null || !Guid.TryParseExact(profile.Id, "N", out _) || string.IsNullOrWhiteSpace(profile.Name) || profile.Name.Length > AIConfig.Limit("profile.nameLength")
            || string.IsNullOrWhiteSpace(profile.SmartEffective) || (profile.Model?.Length ?? 0) > AIConfig.Limit("modelLength") || (profile.FastModel?.Length ?? 0) > AIConfig.Limit("modelLength") || (profile.ReasoningEffort is { } effort && !AIWireOptions.IsValidEffort(effort)) || (profile.FastReasoningEffort is { } fastEffort && !AIWireOptions.IsValidEffort(fastEffort)) || !AIConnectionRules.IsValidSendCharacters(profile.SendCharacters) || !AIConcurrency.IsValid(profile.PartsAtOnce)
            || !Uri.TryCreate(profile.Endpoint, UriKind.Absolute, out var endpoint) || !AIConnectionClient.IsAllowedEndpoint(endpoint))
            throw new InvalidOperationException(AIConfig.Message("err.profileInvalid"));
        if (AIConfig.CheckProtocol(profile.Protocol) is not null) throw new InvalidOperationException(AIConfig.Message("err.profileProtocol"));
        _ = AIProviders.For(profile);
        var serviceId = AIServices.ServiceFor(profile);
        var errors = AIConnectionRules.Errors(new AIConnectionInputs(serviceId, profile.Provider, profile.Endpoint, profile.SmartEffective,
            "", profile.DiscoveryEndpoint ?? "", profile.WorkspaceId ?? "", profile.TimeoutSeconds, Settings: profile.Protocol), requireCredential: false);
        if (errors.Count > 0) throw new InvalidOperationException(AIConfig.Message("err.profileEndpoint"));
    }
}

/// <summary>Coordinates atomic metadata replacement with vault updates; a failed vault update restores prior state.</summary>
public sealed class AIConnectionManager(IAIProfileStore profilesStore, IAICredentialStore credentials)
{
    public static event EventHandler<AIConnectionsChangedEventArgs>? ConnectionsChanged;

    private object Gate => profilesStore is AIProfileStore store ? ProfileStorageLocks.For(store.FilePath) : profilesStore;

    public IReadOnlyList<AIConnectionProfile> Save(AIConnectionProfile profile, string? key, IReadOnlyList<AIConnectionProfile> current, bool allowCredentialReuse = false)
    {
        IReadOnlyList<AIConnectionProfile> updated;
        lock (Gate)
        {
            var latest = profilesStore.Load();
            var expected = current.FirstOrDefault(p => p.Id == profile.Id);
            var saved = latest.FirstOrDefault(p => p.Id == profile.Id);
            if (expected?.Name != saved?.Name) throw new InvalidOperationException(AIConfig.Message("err.savedConnectionChanged"));
            updated = SaveCore(profile, key, latest, allowCredentialReuse);
        }
        NotifyChanged();
        return updated;
    }

    private AIConnectionProfile[] SaveCore(AIConnectionProfile profile, string? key, IReadOnlyList<AIConnectionProfile> current, bool allowCredentialReuse)
    {
        AIProfileStore.Validate(profile);
        if (current.Any(p => p.Id != profile.Id && p.Name.Trim().Equals(profile.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException(AIConfig.Message("err.nameExists"), nameof(profile));
        var previous = current.FirstOrDefault(p => p.Id == profile.Id);
        var previousKey = previous is null ? null : credentials.Read(profile.Id);
        if (previous is not null && !string.IsNullOrEmpty(previousKey) && (key is null || key == previousKey)
            && (!AIConnectionRules.SameOrigin(previous.Endpoint, profile.Endpoint) || previous.Provider != profile.Provider
                || AIServices.ServiceFor(previous) != AIServices.ServiceFor(profile)) && !allowCredentialReuse)
            throw new InvalidOperationException(AIConfig.Message("err.approveCredential"));
        var updated = current.Where(p => p.Id != profile.Id).Append(profile).ToArray();
        Update(profile.Id, key ?? credentials.Read(profile.Id) ?? "", current, updated);
        return updated;
    }
    public IReadOnlyList<AIConnectionProfile> Remove(string id, IReadOnlyList<AIConnectionProfile> current)
    {
        IReadOnlyList<AIConnectionProfile> updated;
        lock (Gate)
        {
            var latest = profilesStore.Load();
            if (!latest.Any(p => p.Id == id)) return latest;
            updated = latest.Where(p => p.Id != id).ToArray();
            Update(id, string.Empty, latest, updated);
        }
        NotifyChanged();
        return updated;
    }
    private void NotifyChanged()
    {
        if (profilesStore is AIProfileStore store)
            ConnectionsChanged?.Invoke(this, new AIConnectionsChangedEventArgs(Path.GetDirectoryName(store.FilePath)!));
    }
    private void Update(string id, string key, IReadOnlyList<AIConnectionProfile> original, IReadOnlyList<AIConnectionProfile> updated)
    {
        var previousKey = credentials.Read(id);
        profilesStore.Save(updated); // A metadata failure must not touch the vault.
        try
        {
            if (key.Length > 0) credentials.Save(id, key); else credentials.Remove(id);
        }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException or PlatformNotSupportedException)
        {
            var restored = true;
            try { profilesStore.Save(original); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { restored = false; }
            try { if (previousKey is null) credentials.Remove(id); else credentials.Save(id, previousKey); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException or PlatformNotSupportedException) { restored = false; }
            throw new InvalidOperationException(restored
                ? AIConfig.Message("err.vaultRestored")
                : AIConfig.Message("err.vaultPartial"));
        }
    }
}
