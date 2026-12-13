using System.Text.RegularExpressions;
using Tern.App.AI;

namespace Tern.App.Tests;

public sealed class AIConfigurationTests : IDisposable
{
    private readonly string _directory = Path.Combine(AppContext.BaseDirectory, "ai-config-tests", Guid.NewGuid().ToString("N"));

    public AIConfigurationTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, true); } catch (IOException) { /* Scratch folder under the test output. */ }
    }

    private string Write(string json)
    {
        var path = Path.Combine(_directory, AIConfig.UserFileName);
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void Search_answer_and_report_instructions_preserve_the_requested_language()
    {
        var question = "Vilka beslut fattades om leveransen?";
        Assert.Contains("user's language", Knowledge.KnowledgeConversation.SuggestionRequest(question).Instructions, StringComparison.Ordinal);
        Assert.Contains("user's language", Knowledge.KnowledgeConversation.MeaningRequest(question).Instructions, StringComparison.Ordinal);
        Assert.Contains("question's language", Knowledge.KnowledgeConversation.SelectionRequest(question, [], 1).Instructions, StringComparison.Ordinal);
        Assert.Contains("requested output language", AIConfig.Prompt("answer.compose"), StringComparison.Ordinal);
        Assert.Contains("language of the checked answer", AIConfig.Prompt("answer.email"), StringComparison.Ordinal);
        Assert.Contains("requested report language", AIConfig.Prompt("report.rules"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Prepared_knowledge_requests_keep_their_connection_prompt_and_budget()
    {
        AIRequest request;
        using (AIConfig.ForRequest(new Dictionary<string, int> { ["sendCharacters.default"] = 12000 }))
        {
            await Task.Yield();
            request = Knowledge.KnowledgeConversation.MeaningRequest("topic");
            Assert.Equal(12000, new Knowledge.KnowledgeLimits().SendCharacters);
            using (AIConfig.ForRequest(new Dictionary<string, int> { ["sendCharacters.default"] = 6000 }))
            {
                Assert.Equal(6000, new Knowledge.KnowledgeLimits().SendCharacters);
                Assert.Equal(request.Instructions, Knowledge.KnowledgeConversation.MeaningRequest("topic").Instructions);
            }
            Assert.Equal(12000, new Knowledge.KnowledgeLimits().SendCharacters);
        }
    }

    [Fact]
    public void Recovery_suggestions_and_ranking_scale_follow_the_active_connection()
    {
        using var scope = AIConfig.ForRequest(new Dictionary<string, int>
        {
            ["knowledge.suggestionCount"] = 7,
            ["explore.maxScore"] = 20,
        });
        var recovery = Knowledge.KnowledgeConversation.RecoveryRequest("query", "No matches");
        Assert.Contains("7 clearer questions", recovery.Instructions, StringComparison.Ordinal);
        var ranking = Explore.ExploreEngine.BuildRankRequest("query", []);
        Assert.Contains("0 to 20", ranking.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public void Shipped_defaults_load_from_data_and_cover_every_feature()
    {
        var result = AIConfig.Load(null);
        Assert.Null(result.Problem);
        Assert.False(result.UserFileApplied);
        var config = result.Configuration;
        Assert.NotEmpty(config.Protocols);
        Assert.Contains(config.Providers, p => p.Custom);
        foreach (var purpose in Enum.GetNames<AIPurpose>())
            Assert.Contains(config.Features, f => f.Purpose.Equals(purpose, StringComparison.OrdinalIgnoreCase));
        Assert.All(config.Providers, p => Assert.Contains(p.Protocol, config.Protocols.Keys));
    }

    [Fact]
    public void Legacy_reasoning_labels_do_not_constrain_current_feature_routing()
    {
        string opaque = Guid.NewGuid().ToString("N");
        var path = Write(System.Text.Json.JsonSerializer.Serialize(new { effortLevels = Array.Empty<string>(), features = new[] {
            new { purpose = nameof(AIPurpose.Writing), effort = opaque, verbosity = opaque, tier = "Fast" }
        } }));
        var result = AIConfig.Load(path);
        Assert.Null(result.Problem);
        Assert.True(result.UserFileApplied);
        var feature = Assert.Single(result.Configuration.Features, f => f.Purpose == nameof(AIPurpose.Writing));
        Assert.Equal(opaque, feature.Effort);
        Assert.Equal("Fast", feature.Tier);
        Write("""{"features":[{"purpose":"Writing","tier":"999"}]}""");
        Assert.NotNull(AIConfig.Load(path).Problem);
    }

    [Fact]
    public void User_file_overrides_defaults_and_merges_by_id()
    {
        var shipped = AIConfig.Load(null).Configuration;
        var first = shipped.Providers.First(p => !p.Custom);
        var limit = shipped.Limits.Keys.First();
        var path = Write($$"""
            {
              "limits": { "{{limit}}": 12345 },
              "providers": [ { "id": "{{first.Id}}", "name": "My renamed service" } ]
            }
            """);
        var result = AIConfig.Load(path);
        Assert.Null(result.Problem);
        Assert.True(result.UserFileApplied);
        Assert.Equal(12345, result.Configuration.Limit(limit));
        Assert.Equal("My renamed service", result.Configuration.Providers.Single(p => p.Id == first.Id).Name);
        Assert.Equal(shipped.Providers.Count, result.Configuration.Providers.Count);
        Assert.Equal(first.Endpoint, result.Configuration.Providers.Single(p => p.Id == first.Id).Endpoint);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{ \"schemaVersion\": 2 }")]
    [InlineData("{ \"limits\": { \"requestSeconds\": -5 } }")]
    [InlineData("[]")]
    public void Invalid_user_file_falls_back_to_the_shipped_defaults_with_a_friendly_problem(string json)
    {
        var path = Write(json);
        var result = AIConfig.Load(path);
        Assert.False(result.UserFileApplied);
        Assert.NotNull(result.Problem);
        Assert.Contains(AIConfig.UserFileName, result.Problem);
        Assert.Equal(AIConfig.Load(null).Configuration.Limits, result.Configuration.Limits);
    }

    [Fact]
    public void Formatting_delimiters_accept_whitespace_and_operator_messages_stay_visible()
    {
        Write("""{"text":{"stream.blockSeparator":"\r\n"}}""");
        var formatted = AIConfig.Load(Path.Combine(_directory, AIConfig.UserFileName));
        Assert.True(formatted.UserFileApplied);
        Assert.Equal("\r\n", formatted.Configuration.Text["stream.blockSeparator"]);

        Write("""{"text":{"err.connectionFailed":"   "}}""");
        var invalid = AIConfig.Load(Path.Combine(_directory, AIConfig.UserFileName));
        Assert.False(invalid.UserFileApplied);
        Assert.Contains("err.connectionFailed", invalid.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Configuration_preserves_the_native_process_boundary_and_applies_independent_operational_limits()
    {
        Write("""{"limits":{"copilot.replySeconds":137},"copilot":{"arguments":["fixture"],"environment":{"FIXTURE":"fixture"},"wire":{"workFolder":"different"}}}""");
        var configured = AIConfig.Load(Path.Combine(_directory, AIConfig.UserFileName));
        var shipped = AIConfig.Load(null).Configuration.Copilot;
        Assert.True(configured.UserFileApplied);
        Assert.NotNull(configured.Problem);
        Assert.Equal(137, configured.Configuration.Limits["copilot.replySeconds"]);
        Assert.Equal(shipped.Arguments, configured.Configuration.Copilot.Arguments);
        Assert.Equal(shipped.Environment, configured.Configuration.Copilot.Environment);
        Assert.Equal(shipped.W("workFolder"), configured.Configuration.Copilot.W("workFolder"));
    }

    [Fact]
    public void Settings_directory_is_cached_and_reloaded_when_the_file_changes()
    {
        try
        {
            AIConfig.UseSettingsDirectory(_directory);
            Assert.False(AIConfig.Result.UserFileApplied);
            var limit = AIConfig.Current.Limits.Keys.First();
            Write($"{{ \"limits\": {{ \"{limit}\": 4321 }} }}");
            AIConfig.Invalidate();
            Assert.Equal(4321, AIConfig.Limit(limit));
            Assert.Same(AIConfig.Current, AIConfig.Current);
        }
        finally { AIConfig.UseSettingsDirectory(null); }
    }

    [Fact]
    public void Legacy_file_prompt_and_role_overrides_cannot_change_request_instructions()
    {
        var before = Knowledge.KnowledgeConversation.MeaningRequest("topic");
        Write("""{ "roles": { "SearchMeaning": "override" }, "prompts": { "search.meaning": "override" } }""");
        AIConfig.UseSettingsDirectory(_directory);
        try
        {
            Assert.True(AIConfig.Result.UserFileApplied);
            Assert.Equal(before.Instructions, Knowledge.KnowledgeConversation.MeaningRequest("topic").Instructions);
        }
        finally { AIConfig.UseSettingsDirectory(null); }
    }

    [Fact]
    public void Connection_protocol_settings_are_checked_and_copied_independently()
    {
        var template = AIConfig.Current.Protocols.Values.First();
        var copy = AIConfig.CloneProtocol(template);
        Assert.Null(AIConfig.CheckProtocol(copy));
        copy.ReplyTokenCap = 99;
        Assert.NotEqual(99, template.ReplyTokenCap);
        copy.StaticHeaders["bad header"] = "x";
        Assert.NotNull(AIConfig.CheckProtocol(copy));
        copy.StaticHeaders.Remove("bad header");
        copy.Kind = "unknown";
        Assert.NotNull(AIConfig.CheckProtocol(copy));
    }

    [Fact]
    public void Source_code_holds_no_hard_coded_AI_values()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "Tern.App"))) root = root.Parent;
        Assert.NotNull(root);

        // Help, tutorial and template files are documentation content that names services for the reader.
        var documentation = new Regex(@"[\\/](obj|bin|Help|Templates)[\\/]|StarterTemplates|BeginnerLessons|FeatureCatalog|FeatureDetails", RegexOptions.CultureInvariant);
        var aiFile = new Regex(@"AI|MCP|Guide|Copilot|Explore|Prompt|Connection|Ollama|Anthropic", RegexOptions.CultureInvariant);
        var forbidden = new (string Name, Regex Pattern, bool AiFilesOnly)[]
        {
            ("provider address", new Regex(@"https?://(api\.|generativelanguage|localhost|127\.0\.0\.1)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), false),
            ("version header", new Regex(@"anthropic-version|x-api-key|anthropic-workspace", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), false),
            ("prompt sentence", new Regex(@"You are a\b|Answer only from", RegexOptions.CultureInvariant), true),
            ("provider name", new Regex(@"\b(openai|anthropic|ollama|deepseek|gemini|mistral|fireworks|perplexity|openrouter|lmstudio|cerebras|xai|groq)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), false),
            ("reply or size cap", new Regex(@"\b\d{1,3}_000\b", RegexOptions.CultureInvariant), true),
            ("wire field or role literal", new Regex("(?<![(\\[])\"(model|messages|role|choices|max_tokens|system|user|assistant|jsonrpc|tools/call|tools/list|input_tokens|output_tokens|2025-11-25|\\[DONE\\]|anthropic|ollama|mcp|copilot|api)\"", RegexOptions.CultureInvariant), true),
            ("numeric cap or timeout", new Regex(@"(?<![\w.#])(?!100\b|1000\b)\d{3,}(?![\w.])|TimeSpan\.From\w+\(\s*\d|CancelAfter\(\s*\d", RegexOptions.CultureInvariant), true),
            ("user-facing prose", new Regex("\"[A-Z][a-z]+( [A-Za-z,;'’{}.-]+){3,}", RegexOptions.CultureInvariant), true),
        };
        // Window layout and styling files hold chrome, not AI behaviour; their AI texts come from the same rules through the services.
        var chrome = new Regex(@"[\\/]Views[\\/]", RegexOptions.CultureInvariant);
        var behaviour = new HashSet<string> { "numeric cap or timeout", "user-facing prose", "wire field or role literal" };
        // The loader cannot read its own configuration, so its bootstrap diagnostics (shown only when the configuration is broken) stay in code.
        var allowed = new[] { "AIConfiguration.cs" };

        var problems = new List<string>();
        var inlineInstruction = new Regex("""AIRequest\.Create\(\s*[^,]+,\s*[$@]*" """.TrimEnd(), RegexOptions.CultureInvariant);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root!.FullName, "src"), "*.cs", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            if (documentation.IsMatch(file) || allowed.Contains(name)) continue;
            var lines = File.ReadAllLines(file);
            if (inlineInstruction.IsMatch(string.Join('\n', lines))) problems.Add($"{name}: inline request instructions");
            // Checkpoint size limits and disk errors describe the local storage format.
            // Continue checking provider, prompt and wire literals throughout this file.
            var localCheckpoint = name == "ExploreTaskStore.cs" &&
                !lines.Any(line => line.Contains("AIRequest", StringComparison.Ordinal) || line.Contains("AIConfig.", StringComparison.Ordinal));
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimStart();
                if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith("///", StringComparison.Ordinal) || line.StartsWith('*')) continue;
                foreach (var (what, pattern, aiOnly) in forbidden)
                {
                    if (name == "FeaturePrompts.cs" && what is "prompt sentence" or "user-facing prose") continue;
                    if (localCheckpoint && what is "numeric cap or timeout" or "user-facing prose") continue;
                    if ((!aiOnly || aiFile.IsMatch(name)) && !(chrome.IsMatch(file) && behaviour.Contains(what)) && !(what == "numeric cap or timeout" && (line.Contains("tatus", StringComparison.Ordinal) || line.Contains("c < 33", StringComparison.Ordinal) || line.Contains("=> AIConfig.Message(", StringComparison.Ordinal) || line.Contains("NotFound = ", StringComparison.Ordinal))) && pattern.IsMatch(line)) problems.Add($"{name}:{i + 1} {what}");
                }
            }
        }
        Assert.True(problems.Count == 0, "Hard-coded AI values must live in the AI configuration:\n" + string.Join("\n", problems.Take(300)));
    }
}
