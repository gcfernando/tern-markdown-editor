using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tern.App;
using Tern.App.AI;
using Tern.Domain.Text;

namespace Tern.Desktop.Services;

/// <summary>The saved connection details of one MCP server.</summary>
public sealed record MCPTarget(string Name, Uri Endpoint, string Key, string Username, string Password)
{
    internal string? LocalConfiguration { get; init; }
    internal string? LimitsJson { get; init; }
    public override string ToString() => Name;
}

/// <summary>The tool the AI picked, already checked against the server's own list.</summary>
public sealed record MCPToolChoice(MCPTool Tool, string ArgumentsJson);

/// <summary>One MCP call already made while answering, with the text the server returned.</summary>
public sealed record MCPStep(string Tool, string ArgumentsJson, string Reply, bool Succeeded = true);

/// <summary>A finished answer: Markdown for the note plus how it was found.</summary>
public sealed record MCPAnswer(string Markdown, string Server, string Tool, string ArgumentsJson)
{
    internal string? DirectReply { get; init; }
}

public enum MCPInsertMode { Cursor, ReplaceSelection, EndOfDocument, NewSection }

/// <summary>A problem with a plain-language message that is safe to show as it is.</summary>
public sealed class MCPAnswerException(string message) : Exception(message);

/// <summary>
/// Rules for Connect with MCP. Local question matching and schema checks guide the AI's next method,
/// and gathered replies supply evidence for follow-up calls and the final answer.
/// </summary>
public static class MCPAnswerEngine
{
    public static int MaxQuestion => AIConfig.Limit("mcp.maxQuestion");
    public static int MaxArgumentCharacters => AIConfig.Limit("mcp.maxArgumentCharacters");
    private static int MaxTools => AIConfig.Limit("mcp.maxTools");
    private static int ToolListBudget => AIConfig.Limit("mcp.toolListBudget");
    private static int MaxReplyCharacters => AIConfig.Limit("mcp.maxReplyCharacters");
    private static int ReplyFloor => AIConfig.Limit("mcp.replyFloor");

    private static readonly JsonSerializerOptions Compact = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static bool HasUsableQuestion(string? question) => !string.IsNullOrWhiteSpace(question) && question.Trim().Length <= MaxQuestion
        && Tern.App.Explore.ExploreEngine.ExtractTerms(question).Count > 0;

    public static IReadOnlyList<MCPTool> ReadOnlyTools(IEnumerable<MCPTool> tools) => [.. tools.Where(t => t.ReadOnly)];

    /// <summary>A short plain description: the first sentence of the server's text, cut to fit one or two lines.</summary>
    public static string ShortDescription(string description, int? max = null)
    {
        var text = string.Join(' ', (description ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0) return AIConfig.Message("ui.noDescription");
        var limit = max ?? AIConfig.Limit("mcp.shortDescription");
        var end = text.IndexOfAny(['.', '!', '?']);
        while (end >= 0 && end + 1 < text.Length && !char.IsWhiteSpace(text[end + 1])) end = text.IndexOfAny(['.', '!', '?'], end + 1);
        var sentence = end > 0 ? text[..end] : text;
        return sentence.Length <= limit ? sentence : sentence[..limit].TrimEnd(' ', ',', ';', ':', '-', '—') + "…";
    }

    /// <summary>A readable method name: "wikipedia_search_articles" becomes "Search articles" when every method shares the "wikipedia" prefix.</summary>
    public static string FriendlyName(MCPTool tool, IReadOnlyList<MCPTool> all)
    {
        var words = tool.Name.Split(['_', '-', '.'], StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 1 && all.Count > 1 && all.All(t => t.Name.StartsWith(words[0] + "_", StringComparison.OrdinalIgnoreCase)
            || t.Name.StartsWith(words[0] + "-", StringComparison.OrdinalIgnoreCase) || t.Name.StartsWith(words[0] + ".", StringComparison.OrdinalIgnoreCase)))
            words = words[1..];
        var name = string.Join(' ', words);
        return name.Length == 0 ? tool.Name : char.ToUpperInvariant(name[0]) + name[1..];
    }

    /// <summary>The inputs a method asks for, in plain words, for example "query (required), limit".</summary>
    public static string Inputs(MCPTool tool)
    {
        try
        {
            if (JsonNode.Parse(tool.InputSchema) is not JsonObject schema || schema["properties"] is not JsonObject properties || properties.Count == 0) return "Nothing else needed";
            var required = (schema["required"] as JsonArray)?.Select(r => r?.GetValue<string>()).OfType<string>().ToHashSet() ?? [];
            return string.Join(", ", properties.Select(p => required.Contains(p.Key) ? p.Key + " (required)" : p.Key).Take(AIConfig.Limit("mcp.visibleParameters")));
        }
        catch (JsonException) { return AIConfig.Message("ui.notDescribed"); }
    }

    public static AIRequest BuildChoiceRequest(string question, IReadOnlyList<MCPTool> readOnlyTools, IReadOnlyList<MCPStep>? gathered = null, bool retry = false,
        string? validationFeedback = null)
    {
        return BuildPlanForTools(question, ReadOnlyTools(readOnlyTools), gathered, retry, validationFeedback);
    }

    internal static AIRequest BuildPlanForTools(string question, IReadOnlyList<MCPTool> readOnlyTools,
        IReadOnlyList<MCPStep>? gathered, bool retry, string? validationFeedback)
    {
        if (readOnlyTools.Count > MaxTools)
            throw new MCPAnswerException(AIConfig.Message("err.mcpCatalogBudget"));
        var terms = Tern.App.Explore.ExploreEngine.ExtractTerms(question, max: int.MaxValue);
        var matches = readOnlyTools.Select(tool => (Tool: tool, Schema: CompactSchema(tool.InputSchema))).Select(item => new
        {
            item.Tool, item.Schema,
            Terms = Tern.App.Explore.ExploreEngine.ExtractTerms(item.Tool.Name.Replace('_', ' ').Replace('-', ' ').Replace('.', ' ') + " " +
                Cut(item.Tool.Description, AIConfig.Limit("mcp.descriptionCut")) + " " +
                string.Join(' ', (item.Schema as JsonObject)?["properties"] is JsonObject parameters ? parameters.Select(p => p.Key.Replace('_', ' ').Replace('-', ' ')) : []),
                max: int.MaxValue).ToHashSet(StringComparer.OrdinalIgnoreCase),
        }).ToArray();
        // Inverse document frequency favors the part of the question that distinguishes these methods.
        // This is a local ordering hint. The AI still receives every method and checks its schema.
        var weights = terms.ToDictionary(term => term, term => Math.Log((1.0 + matches.Length) /
            (1 + matches.Count(match => match.Terms.Contains(term)))), StringComparer.OrdinalIgnoreCase);
        var ordered = matches.OrderByDescending(match => terms.Where(match.Terms.Contains).Sum(term => weights[term]));
        var used = 0;
        var list = new List<object>();
        foreach (var match in ordered)
        {
            var tool = match.Tool;
            var entry = new { name = tool.Name, description = Cut(tool.Description, AIConfig.Limit("mcp.descriptionCut")),
                inputSchema = match.Schema, matchingQuestionTerms = terms.Where(match.Terms.Contains).ToArray() };
            var size = JsonSerializer.Serialize(entry, Compact).Length;
            if (size > ToolListBudget - used)
                throw new MCPAnswerException(AIConfig.Message(readOnlyTools.Count == 1 ? "err.mcpSingleSchemaBudget" : "err.mcpCatalogBudget"));
            used += size;
            list.Add(entry);
        }
        var already = (gathered ?? []).Select(s => new { s.Tool, s.Succeeded, arguments = JsonNode.Parse(s.ArgumentsJson), reply = Ends(s.Reply, AIConfig.Limit("mcp.gatheredReplyCut")) }).ToArray();
        var followUp = AIConfig.Prompt(already.Length == 0 ? "mcp.choose.first" : "mcp.choose.followUp");
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return AIRequest.Create(AIPurpose.McpChoose,
            AIConfig.Prompt("mcp.choose.lead", ("today", today)) + followUp + (retry ? AIConfig.Prompt("mcp.choose.retry") : ""),
            JsonSerializer.Serialize(new { question, localAnalysis = new { questionTerms = terms,
                referenceCandidates = QuestionReferences(question, gathered), validationFeedback }, tools = list, gathered = already }, Compact));
    }

    // Reference candidates help distinguish discovery questions from questions that can already fetch an item.
    // Gathered replies also participate, so a search result can supply a reference for the next method.
    private static string[] QuestionReferences(string question, IReadOnlyList<MCPStep>? gathered)
    {
        var text = question + "\n" + string.Join('\n', (gathered ?? []).Where(step => step.Succeeded)
            .Select(step => Ends(step.Reply, AIConfig.Limit("mcp.gatheredReplyCut"))));
        return [.. System.Text.RegularExpressions.Regex.Matches(text, "https?://[^\\s\"<>\\[\\]{}]+", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .Select(match => match.Value.TrimEnd('\'', ')', ',', '.', ';'))
            .Where(word => Uri.TryCreate(word, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
            .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Keeps names, types, enums and required lists, and shortens the long per-argument text so every tool fits in the list.</summary>
    private static JsonNode? CompactSchema(string schema)
    {
        try
        {
            var node = JsonNode.Parse(schema);
            Shrink(node);
            return node;
        }
        catch (JsonException) { return new JsonObject(); }

        static void Shrink(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                obj.Remove("$schema");
                foreach (var key in obj.Select(p => p.Key).ToList())
                {
                    if (key == "description" && obj[key] is JsonValue v && v.TryGetValue<string>(out var text)) obj[key] = Cut(text, AIConfig.Limit("mcp.schemaDescriptionCut"));
                    else Shrink(obj[key]);
                }
            }
            else if (node is JsonArray array) foreach (var item in array) Shrink(item);
        }
    }

    /// <summary>True when the AI asked for another call; false when it says the gathered replies are enough.</summary>
    public static bool WantsAnotherCall(string reply)
    {
        try { return JsonNode.Parse(Json(reply)) is JsonObject root && root["tool"] is JsonValue v && v.TryGetValue<string>(out var name) && !string.IsNullOrWhiteSpace(name); }
        catch (JsonException) { return false; }
    }

    internal static bool DeclinesTool(string reply)
    {
        try
        {
            return JsonNode.Parse(Json(reply)) is JsonObject root && root.ContainsKey("tool") &&
                root["tool"] is null && root["arguments"] is JsonObject { Count: 0 };
        }
        catch (JsonException) { return false; }
    }

    internal static bool HasNoArguments(MCPTool tool)
    {
        try
        {
            // Only a closed, empty object schema proves that the choice of arguments is unique.
            var schema = JsonNode.Parse(tool.InputSchema) as JsonObject;
            return schema?["type"]?.ToString() == "object" && schema["additionalProperties"] is JsonValue extra &&
                extra.TryGetValue<bool>(out var allowed) && !allowed &&
                schema.All(pair => pair.Key is "type" or "properties" or "required" or "additionalProperties" or "description" or "title") &&
                (schema["properties"] is null or JsonObject { Count: 0 }) && (schema["required"] is null or JsonArray { Count: 0 });
        }
        catch (JsonException) { return false; }
    }

    internal static string? CompletedAnswer(string reply)
    {
        try
        {
            var root = JsonNode.Parse(Json(reply)) as JsonObject;
            return root?["done"] is JsonValue done && done.TryGetValue<bool>(out var finished) && finished &&
                root["answer"] is JsonValue value && value.TryGetValue<string>(out var answer) && !string.IsNullOrWhiteSpace(answer) ? answer : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Requires arguments for the selected, eligible method.</summary>
    public static MCPToolChoice ParseChoice(string reply, IReadOnlyList<MCPTool> readOnlyTools, MCPTool? chosen = null, string? question = null)
    {
        JsonObject root;
        try { root = JsonNode.Parse(Json(reply)) as JsonObject ?? throw new JsonException(); }
        catch (JsonException) { throw new MCPAnswerException(AIConfig.Message("err.mcpPickFormat")); }
        var name = root["tool"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        if (string.IsNullOrWhiteSpace(name)) throw new MCPAnswerException(AIConfig.Message("err.mcpNoTool"));
        if (chosen is not null && chosen.Name != name)
            throw new MCPAnswerException(AIConfig.Message("err.mcpDifferentMethod", ("tool", chosen.Name)));
        var tool = readOnlyTools.FirstOrDefault(t => t.Name == name && (t.ReadOnly || t.RequiresManualReview))
            ?? throw new MCPAnswerException(AIConfig.Message("err.mcpToolNotListed"));
        if (root["arguments"] is not JsonObject arguments)
            throw new MCPAnswerException(AIConfig.Message("err.mcpPickFormat"));
        var fitted = Fit(tool, arguments);
        var json = fitted.ToJsonString(Compact);
        if (json.Length > MaxArgumentCharacters) throw new MCPAnswerException(AIConfig.Message("err.mcpRequestTooLong"));
        return new MCPToolChoice(tool, json);
    }

    /// <summary>Keeps only arguments the schema names, requires the ones it demands, and rejects values of the wrong simple type.</summary>
    private static JsonObject Fit(MCPTool tool, JsonObject arguments)
    {
        JsonObject schema;
        try { schema = JsonNode.Parse(tool.InputSchema) as JsonObject ?? throw new JsonException(); }
        catch (JsonException) { throw new MCPAnswerException(AIConfig.Message("err.mcpInvalidToolSchema", ("tool", tool.Name))); }
        var properties = schema["properties"] as JsonObject;
        var requiredNames = new HashSet<string>(StringComparer.Ordinal);
        if (schema.TryGetPropertyValue("required", out var required))
        {
            if (required is not JsonArray names)
                throw new MCPAnswerException(AIConfig.Message("err.mcpInvalidToolSchema", ("tool", tool.Name)));
            foreach (var item in names)
            {
                if (item is not JsonValue key || !key.TryGetValue<string>(out var name))
                    throw new MCPAnswerException(AIConfig.Message("err.mcpInvalidToolSchema", ("tool", tool.Name)));
                requiredNames.Add(name);
            }
        }
        var result = new JsonObject();
        foreach (var (key, node) in arguments)
        {
            if (properties is not null && !properties.ContainsKey(key) && !requiredNames.Contains(key) && schema["patternProperties"] is null &&
                (schema["additionalProperties"] is null || schema["additionalProperties"] is JsonValue extra && extra.TryGetValue<bool>(out var allow) && !allow)) continue;
            result[key] = node?.DeepClone();
        }
        foreach (var name in requiredNames)
            if (!result.ContainsKey(name))
                throw new MCPAnswerException(AIConfig.Message("err.mcpMissingInput", ("key", name), ("tool", tool.Name)));
        if (InvalidArgument(schema, result) is { } invalid)
            throw new MCPAnswerException(AIConfig.Message("err.mcpWrongKind", ("key", invalid), ("tool", tool.Name)));
        return result;
    }

    // Build the editable shape from the advertised schema. Unknown scalar values are
    // left null so the user supplies them instead of silently sending guessed values.
    internal static string ArgumentTemplate(MCPTool tool)
    {
        var schema = JsonNode.Parse(tool.InputSchema) as JsonObject;
        var template = ObjectTemplate(schema);
        return template.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    internal static string ArgumentHint(MCPTool tool)
    {
        var schema = JsonNode.Parse(tool.InputSchema) as JsonObject;
        if (schema?["required"] is JsonArray { Count: > 0 } keys)
        {
            if (keys.Count == 1 && keys[0] is JsonValue field && field.TryGetValue<string>(out var name))
            {
                var definition = (schema["properties"] as JsonObject)?[name] as JsonObject;
                var kind = definition?["type"]?.ToString() switch
                {
                    "integer" => "a whole number", "number" => "a number", "string" => "text in double quotes",
                    "boolean" => "true or false", _ => "the requested value",
                };
                return AIConfig.Message("ui.mcpFillValue", ("kind", kind), ("name", name));
            }
            return AIConfig.Message("ui.mcpFillValues", ("inputs", Inputs(tool)));
        }
        return AIConfig.Message("ui.mcpOptionalValues", ("inputs", Inputs(tool)));
    }

    private static JsonObject ObjectTemplate(JsonObject? schema)
    {
        var result = new JsonObject();
        if (schema?["required"] is not JsonArray required) return result;
        var properties = schema["properties"] as JsonObject;
        foreach (var item in required.OfType<JsonValue>())
        {
            if (!item.TryGetValue<string>(out var name)) continue;
            var field = properties?[name] as JsonObject;
            result[name] = field?["const"]?.DeepClone() ?? field?["default"]?.DeepClone()
                ?? (field?["type"]?.ToString() switch
                {
                    "object" => ObjectTemplate(field),
                    "array" => new JsonArray(),
                    _ => null,
                });
        }
        return result;
    }

    internal static string? InvalidArgument(JsonNode? schema, JsonNode? value, string path = "$")
    {
        if (schema is JsonValue flag && flag.TryGetValue<bool>(out var allowed)) return allowed ? null : path;
        if (schema is not JsonObject definition) return null;
        if (!TypeFits(definition["type"], value)
            || definition["enum"] is JsonArray choices && !choices.Any(choice => JsonNode.DeepEquals(choice, value))
            || definition.ContainsKey("const") && !JsonNode.DeepEquals(definition["const"], value))
            return path;
        if (value is JsonObject obj)
        {
            if (definition["required"] is JsonArray required)
                foreach (var key in required.OfType<JsonValue>())
                    if (key.TryGetValue<string>(out var name) && !obj.ContainsKey(name)) return path + "." + name;
            foreach (var (name, child) in obj)
            {
                var rule = (definition["properties"] as JsonObject)?[name];
                // Pattern properties are evaluated by the server's full schema validator.
                if (rule is null && definition["patternProperties"] is null) rule = definition["additionalProperties"];
                if (rule is not null && InvalidArgument(rule, child, path + "." + name) is { } invalid) return invalid;
            }
        }
        if (value is JsonArray items && definition["items"] is { } itemRule && definition["prefixItems"] is null)
            for (var index = 0; index < items.Count; index++)
                if (InvalidArgument(itemRule, items[index], $"{path}[{index}]") is { } invalid) return invalid;
        return null;
    }

    private static bool TypeFits(JsonNode? type, JsonNode? value)
    {
        if (type is JsonArray alternatives) return alternatives.Any(option => TypeFits(option, value));
        if (type is not JsonValue single || !single.TryGetValue<string>(out var name)) return true;
        return name switch
        {
            "string" => value is JsonValue v && v.GetValueKind() == JsonValueKind.String,
            "number" => value is JsonValue v && v.GetValueKind() == JsonValueKind.Number,
            "integer" => value is JsonValue v && v.GetValueKind() == JsonValueKind.Number &&
                (v.ToJsonString().IndexOfAny(['.', 'e', 'E']) < 0 || v.TryGetValue<decimal>(out var number) && decimal.Truncate(number) == number),
            "null" => value is null,
            "boolean" => value is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
            "array" => value is JsonArray,
            "object" => value is JsonObject,
            _ => true,
        };
    }

    /// <summary>The readable text of a tool result. Images and other kinds are named, never passed on.</summary>
    public static string ResultText(string resultJson, out bool isError)
    {
        isError = false;
        JsonElement root;
        try { using var document = JsonDocument.Parse(resultJson); root = document.RootElement.Clone(); }
        catch (JsonException) { throw new MCPAnswerException(AIConfig.Message("err.mcpReplyUnreadable")); }
        if (root.ValueKind != JsonValueKind.Object) throw new MCPAnswerException(AIConfig.Message("err.mcpReplyUnreadable"));
        isError = root.TryGetProperty("isError", out var flag) && flag.ValueKind == JsonValueKind.True;
        var text = new StringBuilder();
        if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            foreach (var part in content.EnumerateArray())
            {
                if (part.ValueKind != JsonValueKind.Object) continue;
                var kind = part.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : "";
                if (kind == "text" && part.TryGetProperty("text", out var body) && body.ValueKind == JsonValueKind.String) text.AppendLine(body.GetString());
                else if (kind is { Length: > 0 }) text.AppendLine("[" + kind + " content left out]");
            }
        if (text.Length == 0 && root.TryGetProperty("structuredContent", out var structured)) text.Append(structured.GetRawText());
        return text.ToString().Trim();
    }

    public static AIRequest BuildAnswerRequest(string question, string tool, string serverReply, int charactersAllowed) =>
        BuildAnswerRequest(question, [new MCPStep(tool, "{}", serverReply)], charactersAllowed);

    public static AIRequest BuildAnswerRequest(string question, IReadOnlyList<MCPStep> steps, int charactersAllowed)
    {
        var replies = Replies(steps, charactersAllowed);
        return AIRequest.Create(AIPurpose.McpAnswer,
            AIConfig.Prompt("mcp.answer", ("maxWords", AIConfig.Limit("mcp.answerWords").ToString(System.Globalization.CultureInfo.InvariantCulture))),
            JsonSerializer.Serialize(new { question, replies }, Compact));
    }

    private static object[] Replies(IReadOnlyList<MCPStep> steps, int charactersAllowed)
    {
        var budget = Math.Clamp(charactersAllowed, ReplyFloor, MaxReplyCharacters);
        var shares = new int[steps.Count];
        var open = Enumerable.Range(0, steps.Count).ToList();
        while (open.Count > 0 && budget > 0)
        {
            var fair = budget / open.Count;
            var small = open.Where(i => steps[i].Reply.Length <= fair).ToList();
            if (small.Count == 0) { foreach (var i in open) shares[i] = fair; break; }
            foreach (var i in small) { shares[i] = steps[i].Reply.Length; budget -= shares[i]; open.Remove(i); }
        }
        return [.. steps.Select((s, i) => (object)new Dictionary<string, object?>
        {
            [AIConfig.Message("payload.tool")] = s.Tool,
            [AIConfig.Message("payload.arguments")] = JsonNode.Parse(s.ArgumentsJson),
            [AIConfig.Message("payload.serverReply")] = Cut(s.Reply, Math.Max(AIConfig.Limit("mcp.cutFloor"), shares[i]))
        })];
    }

    /// <summary>Check joins across tools, tables with column alignment risk, and figures absent from the source.</summary>
    public static bool NeedsCheck(string draft, IReadOnlyList<MCPStep> steps)
    {
        if (steps.Count > 1 || draft.Split('\n').Any(line => line.Contains('|') && line.Contains("---", StringComparison.Ordinal))) return true;
        if (steps.Count == 0 || !draft.Any(char.IsDigit)) return false;
        var sourceNumbers = Numbers.Matches(steps[0].Reply).Select(match => match.Value).ToHashSet(StringComparer.Ordinal);
        return Numbers.Matches(draft).Any(match => !sourceNumbers.Contains(match.Value));
    }

    private static readonly System.Text.RegularExpressions.Regex Numbers = new(@"[0-9]+(?:[.,][0-9]+)*",
        System.Text.RegularExpressions.RegexOptions.NonBacktracking);
    
    /// <summary>Asks the AI to compare its own draft with the server replies and return a corrected version.</summary>
    public static AIRequest BuildCheckRequest(string question, string draft, IReadOnlyList<MCPStep> steps, int charactersAllowed) =>
        AIRequest.Create(AIPurpose.McpCheck,
            AIConfig.Prompt("mcp.check"),
            JsonSerializer.Serialize(new { question, draft, replies = Replies(steps, charactersAllowed / 2) }, Compact));

    /// <summary>True when the replies together are larger than one request can carry, so a single answer call would cut items off.</summary>
    public static bool NeedsExtraction(IReadOnlyList<MCPStep> steps, int charactersAllowed) =>
        steps.Sum(s => (long)s.Reply.Length) > Math.Clamp(charactersAllowed, ReplyFloor, MaxReplyCharacters);

    /// <summary>Splits every reply at line breaks into parts that each fit one request.</summary>
    public static List<(int Step, string Text)> Chunks(IReadOnlyList<MCPStep> steps, int size, int maxParts)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxParts);
        var parts = new List<(int, string)>();
        for (var index = 0; index < steps.Count; index++)
        {
            foreach (var piece in AITextSplitter.Split(steps[index].Reply, size))
            {
                if (parts.Count >= maxParts) throw PartLimitExceeded(maxParts);
                parts.Add((index, piece));
            }
        }
        return parts;
    }

    internal static MCPAnswerException PartLimitExceeded(int maxParts) =>
        new MCPAnswerException(AIConfig.Message("err.partCountLimit", ("maximum", maxParts.ToString(System.Globalization.CultureInfo.CurrentCulture))));

    internal static int EncodedPartLength(string text) => JsonSerializer.Serialize(text, Compact).Length - 2;

    /// <summary>Asks the AI to pull out only what one part of a long reply holds for the question, so no part is cut off later.</summary>
    public static AIRequest BuildExtractRequest(string question, MCPStep step, string part, int number, int count) =>
        AIRequest.Create(AIPurpose.McpExtract,
            AIConfig.Prompt("mcp.extract", ("number", number.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("count", count.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("none", NoneToken)),
            JsonSerializer.Serialize(new { question, tool = step.Tool, arguments = JsonNode.Parse(step.ArgumentsJson), part }, Compact));

    /// <summary>What the AI writes when a part holds nothing relevant.</summary>
    private static string NoneToken => AIConfig.Message("mcp.none");

    /// <summary>
    /// When the extracted lines are too long for one answer call to write back without cutting items off, they are joined as they are:
    /// parts stay in order, empty parts are dropped, and a repeated line (such as a table header or an item that two pages share) is kept once.
    /// </summary>
    public static string Stitch(IReadOnlyList<(int Step, string Text)> extracted)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var lines = new List<string>();
        foreach (var (_, text) in extracted)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Trim().Equals(NoneToken, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
            {
                var line = raw.TrimEnd();
                if (line.Length == 0 || seen.Add(line)) lines.Add(line);
            }
        }
        return string.Join('\n', lines).Trim();
    }

    /// <summary>The real server data of a part is replaced by the extracted lines; parts that held nothing are dropped.</summary>
    public static List<MCPStep> Merge(IReadOnlyList<MCPStep> steps, IReadOnlyList<(int Step, string Text)> extracted)
    {
        var none = NoneToken;
        var parts = new List<string>?[steps.Count];
        foreach (var (index, text) in extracted)
        {
            if ((uint)index >= (uint)parts.Length || string.IsNullOrWhiteSpace(text)) continue;
            var line = text.Trim();
            if (!line.Equals(none, StringComparison.OrdinalIgnoreCase))
                (parts[index] ??= []).Add(line);
        }
        var merged = new List<MCPStep>();
        for (var i = 0; i < steps.Count; i++)
        {
            if (parts[i] is { } lines) merged.Add(steps[i] with { Reply = string.Join('\n', lines) });
        }
        return merged;
    }

    /// <summary>How much server text the AI may see, after the question, tool name and instructions are counted.</summary>
    public static int ReplyBudget(int sendCharacters) => Math.Clamp(sendCharacters - AIConfig.Limit("mcp.replyReserve"), ReplyFloor, MaxReplyCharacters);

    /// <summary>The note edit for the chosen place. Always one edit, so one Undo removes the whole answer.</summary>
    public static TextEdit BuildEdit(string document, string markdown, MCPInsertMode mode, int caret, int selectionStart, int selectionLength,
        string newline, string server, string tool, DateOnly date, string question)
    {
        var body = markdown.Trim().ReplaceLineEndings(newline);
        var block = body;
        if (mode == MCPInsertMode.NewSection) block = "## " + Cut(Plain(question).Replace('#', ' ').Trim(), AIConfig.Limit("mcp.sectionTitleCharacters")) + newline + newline + block;
        selectionStart = Math.Clamp(selectionStart, 0, document.Length);
        selectionLength = Math.Clamp(selectionLength, 0, document.Length - selectionStart);
        caret = Math.Clamp(caret, 0, document.Length);
        if (mode == MCPInsertMode.ReplaceSelection && selectionLength > 0) return new TextEdit(selectionStart, selectionLength, block);
        if (mode is MCPInsertMode.EndOfDocument or MCPInsertMode.NewSection)
        {
            var lead = document.Length == 0 ? "" : document.EndsWith('\n') ? newline : newline + newline;
            if (document.Length > 0 && document.EndsWith(newline + newline, StringComparison.Ordinal)) lead = "";
            return new TextEdit(document.Length, 0, lead + block + newline);
        }
        var atLineStart = caret == 0 || document[caret - 1] is '\n' or '\r';
        var before = atLineStart ? "" : newline + newline;
        var after = caret >= document.Length ? newline : document[caret] is '\r' or '\n' ? newline : newline + newline;
        return new TextEdit(caret, 0, before + block + after);
    }

    private static string Plain(string text) => string.Join(' ', text.Replace("--", "-").Replace(">", "").Replace("<", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max].TrimEnd() + "…";

    // Paging fields (a cursor, a total, a "has more" flag) usually sit at either end of a reply, so a long one keeps both ends.
    private static string Ends(string text, int max)
    {
        if (text.Length <= max) return text;
        var tail = max * 2 / 5;
        return text[..(max - tail)].TrimEnd() + " … [middle omitted] … " + text[^tail..].TrimStart();
    }

    private static string Json(string reply)
    {
        var text = reply.Trim();
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text[start..(end + 1)] : text;
    }
}

/// <summary>Connects, analyzes the eligible methods with the AI, gathers evidence and writes the answer.</summary>
public sealed class MCPAnswerRunner(AIWorkspaceService ai, Func<MCPConnectionClient>? createClient = null) : IDisposable
{
    private static int MaxCalls => AIConfig.Limit("mcp.maxCalls");

    private sealed record Discovery(string Id, MCPTarget Target, MCPConnectionClient Client,
        IReadOnlyList<MCPTool> Tools, IReadOnlyList<MCPTool> Advertised, long ExpiresAtTick);
    private readonly object _discoveryLock = new();
    private Discovery? _prepared;
    private Timer? _expiryTimer;
    private bool _disposed;
    private long _discoveryGeneration;

    // Called with _discoveryLock held. Once taken for a run, the session belongs to that run.
    private Discovery? TakePrepared()
    {
        var result = _prepared;
        _prepared = null;
        _expiryTimer?.Dispose();
        _expiryTimer = null;
        return result;
    }

    private void CheckPreparedExpiry()
    {
        Discovery? expired;
        lock (_discoveryLock)
        {
            if (_prepared is null) return;
            var remaining = _prepared.ExpiresAtTick - Environment.TickCount64;
            if (remaining > 0)
            {
                // Longer leases need another check after the largest supported timer interval.
                _expiryTimer!.Change(Math.Min(remaining, uint.MaxValue - 1L), Timeout.Infinite);
                return;
            }
            expired = TakePrepared();
        }
        if (expired is not null) _ = ReleaseAsync(expired.Client);
    }

    private static async Task ReleaseAsync(MCPConnectionClient client)
    {
        try { await client.DisconnectAsync(CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { }
        finally { client.Dispose(); }
    }

    public void ClearPreparedSession() => ClearPreparedSession(disposing: false);

    public void Dispose() => ClearPreparedSession(disposing: true);

    private void ClearPreparedSession(bool disposing)
    {
        Discovery? old;
        lock (_discoveryLock)
        {
            _disposed |= disposing;
            _discoveryGeneration++;
            old = TakePrepared();
        }
        if (old is not null) _ = ReleaseAsync(old.Client);
    }

    private async Task<Discovery> DiscoverAsync(string id, MCPTarget target, CancellationToken token)
    {
        var serverLimits = IntegrationProfile.ReadLimits(target.LimitsJson);
        using var settings = AIConfig.ForRequest(serverLimits);
        var client = createClient?.Invoke() ?? new MCPConnectionClient();
        client.ConnectionLimits = serverLimits;
        client.ConnectionId = id;
        client.NetworkAllowed = ai.NetworkAllowed;
        try
        {
            if (target.LocalConfiguration is { } config) await client.InitializeAsync(MCPProcessSettings.FromSecret(config), token).ConfigureAwait(false);
            else await client.InitializeAsync(target.Endpoint, target.Key, target.Username, target.Password, token).ConfigureAwait(false);
            var all = await client.ListToolsAsync(token).ConfigureAwait(false);
            var tools = MCPAnswerEngine.ReadOnlyTools(all);
            return new(id, target, client, tools, all, Environment.TickCount64 + 1000L * AIConfig.Limit("mcp.discoverySeconds"));
        }
        catch { _ = ReleaseAsync(client); throw; }
    }

    public async Task<(IReadOnlyList<MCPTool> ReadOnly, int Hidden)> ListToolsAsync(string mcpId, CancellationToken token, bool prepareForRun = false)
    {
        var result = await LoadCatalogAsync(mcpId, prepareForRun, token).ConfigureAwait(false);
        return (result.Tools, result.Advertised.Count - result.Tools.Count);
    }

    internal async Task<(IReadOnlyList<MCPTool> Tools, int Hidden)> ListWizardMethodsAsync(string mcpId, CancellationToken token)
    {
        var result = await LoadCatalogAsync(mcpId, true, token).ConfigureAwait(false);
        return (result.Advertised, result.Advertised.Count(t => !t.ReadOnly && !t.RequiresManualReview));
    }

    private async Task<Discovery> LoadCatalogAsync(string mcpId, bool prepareForRun, CancellationToken token)
    {
        using var settings = ai.RequestSettings(mcpId);
        long generation;
        Discovery? previous;
        lock (_discoveryLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            generation = ++_discoveryGeneration;
            previous = TakePrepared();
        }
        if (previous is not null) _ = ReleaseAsync(previous.Client);
        var target = ai.ReadMcp(mcpId) ?? throw new MCPAnswerException(AIConfig.Message("err.mcpRemoved"));
        var result = await DiscoverAsync(mcpId, target, token).ConfigureAwait(false);
        bool retained;
        lock (_discoveryLock)
        {
            retained = prepareForRun && generation == _discoveryGeneration && !token.IsCancellationRequested;
            if (retained)
            {
                _prepared = result;
                var due = Math.Clamp(result.ExpiresAtTick - Environment.TickCount64, 0, uint.MaxValue - 1L);
                _expiryTimer = new Timer(_ => CheckPreparedExpiry(), null, due, Timeout.Infinite);
            }
        }
        if (!retained) _ = ReleaseAsync(result.Client);
        token.ThrowIfCancellationRequested();
        return result;
    }

    private async Task<Discovery> StartRunSessionAsync(string mcpId, MCPTarget target, CancellationToken token)
    {
        Discovery? session;
        lock (_discoveryLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _discoveryGeneration++;
            session = TakePrepared();
        }
        if (session is not null && (session.Id != mcpId || session.Target != target ||
            Environment.TickCount64 >= session.ExpiresAtTick))
        {
            _ = ReleaseAsync(session.Client);
            session = null;
        }
        return session ?? await DiscoverAsync(mcpId, target, token).ConfigureAwait(false);
    }

    internal async Task<MCPAnswer> RunReviewedMethodAsync(string mcpId, MCPTool reviewed, string arguments,
        Func<Uri, Task<bool>> confirm, CancellationToken token)
    {
        if (ai.NetworkAllowed?.Invoke() == false)
            throw new MCPAnswerException(AIConfig.Message("err.mcpManualOffline"));
        var target = ai.ReadMcp(mcpId) ?? throw new MCPAnswerException(AIConfig.Message("err.mcpRemoved"));
        using var settings = ai.RequestSettings(mcpId);
        var session = await StartRunSessionAsync(mcpId, target, token).ConfigureAwait(false);
        try
        {
            var tool = session.Advertised.FirstOrDefault(tool => (tool.ReadOnly || tool.RequiresManualReview)
                && tool == reviewed)
                ?? throw new MCPAnswerException(AIConfig.Message("err.mcpMethodChanged"));
            if (!await confirm(target.Endpoint).ConfigureAwait(false))
                throw new OperationCanceledException("Method call declined.");
            token.ThrowIfCancellationRequested();
            if (ai.ReadMcp(mcpId) != target)
                throw new MCPAnswerException(AIConfig.Message("err.mcpDestinationChanged"));
            var raw = await session.Client.CallToolAsync(tool, arguments, token).ConfigureAwait(false);
            var result = MCPAnswerEngine.ResultText(raw, out var failed);
            if (failed || string.IsNullOrWhiteSpace(result))
                throw new MCPAnswerException(failed ? AIConfig.Message("err.mcpManualFailed") : AIConfig.Message("err.mcpManualEmpty"));
            // An untrusted server reply is displayed and inserted as literal text.
            var delimiter = new string('~', Math.Max(3, result.Split('\n').Max(line => line.TrimStart().TakeWhile(c => c == '~').Count()) + 1));
            return new MCPAnswer(delimiter + "text\n" + result + "\n" + delimiter, target.Name, tool.Name, arguments) { DirectReply = result };
        }
        finally { _ = ReleaseAsync(session.Client); }
    }

    /// <summary>Reports stages 0 to 3 for understanding, planning, calling the server and writing. A named tool runs once.</summary>
    public async Task<MCPAnswer> RunAsync(string mcpId, string aiId, string question, IProgress<int> stage, CancellationToken token, string? toolName = null, IProgress<string>? partial = null,
        Func<Uri, MCPToolChoice, Task<bool>>? reviewCall = null)
    {
        var target = ai.ReadMcp(mcpId) ?? throw new MCPAnswerException(AIConfig.Message("err.mcpRemoved"));
        using var settings = ai.RequestSettings(aiId);
        if (string.IsNullOrWhiteSpace(question) || question.Trim().Length > MCPAnswerEngine.MaxQuestion)
            throw new MCPAnswerException(AIConfig.Message("err.mcpQuestionLength", ("max", AIConnectionRules.FormatSendCharacters(MCPAnswerEngine.MaxQuestion))));
        var writer = ai.Connections.FirstOrDefault(connection => connection.Id == aiId && connection.CanWrite)
            ?? throw new MCPAnswerException(AIConfig.Message("err.chooseAvailable"));
        stage.Report(0);
        var session = await StartRunSessionAsync(mcpId, target, token).ConfigureAwait(false);
        var client = session.Client;
        try
        {
            token.ThrowIfCancellationRequested();
            IReadOnlyList<MCPTool> tools = reviewCall is null ? session.Tools
                : [.. session.Advertised.Where(t => t.ReadOnly || t.RequiresManualReview)];
            if (tools.Count == 0 && string.IsNullOrEmpty(toolName))
                throw new MCPAnswerException(AIConfig.Message("mcp.noReadOnlyTools", ("server", target.Name)));
            MCPTool? chosen = null;
            if (!string.IsNullOrEmpty(toolName))
                chosen = session.Advertised.FirstOrDefault(t => t.Name == toolName && (t.ReadOnly || reviewCall is not null && t.RequiresManualReview))
                    ?? throw new MCPAnswerException(AIConfig.Message("mcp.toolUnavailable", ("tool", toolName), ("server", target.Name)));

            stage.Report(1);
            var safeQuestion = ai.PrepareNoteText(aiId, question);
            var steps = new List<MCPStep>();
            var calls = new List<(MCPTool Tool, string Arguments)>();
            string? failure = null;
            string? completedAnswer = null;
            // A named method runs once. Automatic mode may follow a search with a second call that fetches the full content.
            var rounds = chosen is null ? MaxCalls : 1;
            for (var round = 0; round < rounds; round++)
            {
                var offered = chosen is null ? tools : [chosen];
                MCPToolChoice? choice = null;
                if (chosen is not null && MCPAnswerEngine.HasNoArguments(chosen))
                    choice = new MCPToolChoice(chosen, "{}");
                else
                {
                    string? feedback = null;
                    for (var attempt = 0; ; attempt++)
                    {
                        var ask = await AskAiAsync(MCPAnswerEngine.BuildPlanForTools(safeQuestion, offered, steps,
                            retry: attempt > 0, validationFeedback: feedback), token).ConfigureAwait(false);
                        if (round > 0 && !MCPAnswerEngine.WantsAnotherCall(ask) &&
                            (MCPAnswerEngine.DeclinesTool(ask) || MCPAnswerEngine.CompletedAnswer(ask) is not null))
                        {
                            if (failure is null && steps.All(step => step.Reply.Length <= AIConfig.Limit("mcp.gatheredReplyCut")))
                                completedAnswer = MCPAnswerEngine.CompletedAnswer(ask);
                            break;
                        }
                        try
                        {
                            choice = MCPAnswerEngine.ParseChoice(ask, offered, chosen);
                            break;
                        }
                        catch (MCPAnswerException ex) when (attempt + 1 < AIConfig.Limit("mcp.plannerAttempts") && !MCPAnswerEngine.DeclinesTool(ask))
                        {
                            feedback = ex.Message;
                        }
                    }
                }
                if (choice is null) break;
                if (calls.Any(c => c.Tool.Name == choice.Tool.Name && Same(choice.Tool, c.Arguments, choice.ArgumentsJson))) break;

                if (!choice.Tool.ReadOnly && (reviewCall is null || !choice.Tool.RequiresManualReview
                    || !await reviewCall(target.Endpoint, choice).ConfigureAwait(false)))
                    throw new OperationCanceledException("Method call declined.");
                token.ThrowIfCancellationRequested();
                if (round == 0) stage.Report(2);
                var raw = await client.CallToolAsync(choice.Tool, choice.ArgumentsJson, token).ConfigureAwait(false);
                var reply = MCPAnswerEngine.ResultText(raw, out var isError);
                if (isError || reply.Length == 0)
                {
                    // The AI sees the server's message and may fix its arguments; the person only sees an error when nothing worked.
                    failure = isError ? AIConfig.Message("mcp.toolFailure", ("server", target.Name), ("tool", choice.Tool.Name), ("problem", Short(reply))) : AIConfig.Message("mcp.toolEmpty", ("server", target.Name));
                    if (chosen is not null) break;
                    calls.Add((choice.Tool, choice.ArgumentsJson));
                    steps.Add(new MCPStep(choice.Tool.Name, choice.ArgumentsJson, isError ? Short(reply) : AIConfig.Message("mcp.emptyResult"), Succeeded: false));
                    continue;
                }
                failure = null;
                calls.Add((choice.Tool, choice.ArgumentsJson));
                steps.Add(new MCPStep(choice.Tool.Name, choice.ArgumentsJson, ai.PrepareNoteText(aiId, reply)));
            }
            if (failure is not null && !steps.Any(s => s.Succeeded))
                throw new MCPAnswerException(failure);
            var good = steps.Where(s => s.Succeeded).ToList();
            calls = [.. calls.Where(c => good.Any(g => g.Tool == c.Tool.Name && g.ArgumentsJson == c.Arguments))];
            if (good.Count != steps.Count) completedAnswer = null;
            steps = good;

            var budget = MCPAnswerEngine.ReplyBudget(ai.SendCharactersFor(aiId));
            string? stitched = null;
            if (MCPAnswerEngine.NeedsExtraction(steps, budget))
            {
                stage.Report(3);
                var parts = new List<(int Step, string Text)>();
                var requestLimit = ai.SendCharactersFor(aiId);
                var maxParts = AIConfig.Limit("mcp.extractMaxParts");
                var fitsModel = ai.RequestBudget(aiId, streaming: false);
                for (var index = 0; index < steps.Count; index++)
                {
                    var step = steps[index];
                    var overhead = MCPAnswerEngine.BuildExtractRequest(safeQuestion, step, "", maxParts, maxParts).CharacterCount;
                    var available = requestLimit - overhead;
                    if (available <= 0) throw new MCPAnswerException(AIConfig.Message("err.instructionTooLong"));
                    foreach (var piece in AITextSplitter.Split(step.Reply, available,
                        MCPAnswerEngine.EncodedPartLength, fitsModel is null ? null : value =>
                            fitsModel(MCPAnswerEngine.BuildExtractRequest(safeQuestion, step, value, maxParts, maxParts))))
                    {
                        if (parts.Count >= maxParts)
                            throw MCPAnswerEngine.PartLimitExceeded(maxParts);
                        parts.Add((index, piece));
                    }
                }
                var extracted = new (int Step, string Text)[parts.Count];
                var gate = ai.RequestGate(aiId);
                var parallel = new ParallelOptions { CancellationToken = token,
                    MaxDegreeOfParallelism = AIConfig.Limit("mcp.extractConcurrency") };
                await Parallel.ForEachAsync(Enumerable.Range(0, parts.Count), parallel, async (index, ct) =>
                {
                    var part = parts[index];
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        var request = MCPAnswerEngine.BuildExtractRequest(safeQuestion, steps[part.Step], part.Text, index + 1, parts.Count);
                        extracted[index] = (part.Step, await AskAiAsync(request, ct).ConfigureAwait(false));
                    }
                    finally { gate.Release(); }
                }).ConfigureAwait(false);
                var reduced = MCPAnswerEngine.Merge(steps, extracted);
                if (reduced.Count == 0) throw new MCPAnswerException(AIConfig.Message("err.mcpNoEvidence"));
                steps = reduced;
                if (reduced.Sum(s => (long)s.Reply.Length) > budget / 2) stitched = MCPAnswerEngine.Stitch(extracted);
            }

            stage.Report(3);
            if (!string.IsNullOrWhiteSpace(stitched))
            {
                var joined = string.Join(", ", calls.Select(c => c.Tool.Name).Distinct());
                var joinedArguments = calls.Count == 1 ? calls[0].Arguments : "[" + string.Join(",", calls.Select(c => c.Arguments)) + "]";
                return new MCPAnswer(writer.TextPolicy.Restore(stitched), target.Name, joined, joinedArguments);
            }
            var request = MCPAnswerEngine.BuildAnswerRequest(safeQuestion, steps, budget);
            string draft;
            for (var attempt = 1; ; attempt++)
            {
                try { draft = completedAnswer ?? await AskAiAsync(request, token).ConfigureAwait(false); break; }
                catch (AIServiceException ex) when (ex.SizeRejected && !token.IsCancellationRequested
                    && attempt < AIConfig.Limit("mcp.answerSizeAttempts") && budget > 1)
                {
                    budget /= 2;
                    request = MCPAnswerEngine.BuildAnswerRequest(safeQuestion, steps, budget);
                }
            }
            var markdown = AIWorkspaceService.MarkdownResponse(writer.TextPolicy.Restore(draft));
            if (string.IsNullOrWhiteSpace(markdown)) throw new MCPAnswerException(AIConfig.Message("err.mcpNoAnswer"));
            if (MCPAnswerEngine.NeedsCheck(markdown, steps))
            {
                var checkedText = AIWorkspaceService.MarkdownResponse(writer.TextPolicy.Restore(await AskAiAsync(
                    MCPAnswerEngine.BuildCheckRequest(safeQuestion, markdown, steps, budget), token).ConfigureAwait(false)));
                if (string.IsNullOrWhiteSpace(checkedText)) throw new MCPAnswerException(AIConfig.Message("err.mcpNoAnswer"));
                markdown = checkedText;
            }
            var names = string.Join(", ", calls.Select(c => c.Tool.Name).Distinct());
            var arguments = calls.Count == 1 ? calls[0].Arguments : "[" + string.Join(",", calls.Select(c => c.Arguments)) + "]";
            return new MCPAnswer(markdown, target.Name, names, arguments);
        }
        finally
        {
            _ = ReleaseAsync(client);
        }

        async Task<string> AskAiAsync(AIRequest request, CancellationToken outer)
        {
            // The chosen API or CLI enforces its configured deadline for the actual request.
            try { return await ai.SendAsync(aiId, request, outer, request.Purpose == AIPurpose.McpAnswer ? partial : null).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!outer.IsCancellationRequested) { throw new MCPAnswerException(AIConfig.Message("err.mcpTooSlow")); }

        }
    }

    private static string Short(string text) => text.Length <= AIConfig.Limit("mcp.shortText") ? text : text[..AIConfig.Limit("mcp.shortText")] + "…";

    // Two calls are the same when their arguments match after dropping values that only restate the schema's own default, ignoring key order.
    private static bool Same(MCPTool tool, string a, string b) => Normal(tool, a) == Normal(tool, b);

    private static string Normal(MCPTool tool, string arguments)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(arguments) is not System.Text.Json.Nodes.JsonObject o) return arguments;
            var properties = System.Text.Json.Nodes.JsonNode.Parse(tool.InputSchema)?["properties"] as System.Text.Json.Nodes.JsonObject;
            var canonical = new System.Text.Json.Nodes.JsonObject();
            foreach (var key in o.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal))
            {
                var fallback = properties?[key]?["default"];
                if (fallback is not null && o[key] is { } given && given.ToJsonString() == fallback.ToJsonString()) continue;
                canonical[key] = o[key]?.DeepClone();
            }
            return canonical.ToJsonString();
        }
        catch (System.Text.Json.JsonException) { return arguments; }
    }
}
