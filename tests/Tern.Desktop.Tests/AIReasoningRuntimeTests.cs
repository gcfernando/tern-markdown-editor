using System.Text;
using System.Text.Json;
using Tern.App;
using Tern.Desktop.Services;

namespace Tern.Desktop.Tests;

public sealed class AIReasoningRuntimeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Hybrid_reasoning_preserves_boolean_values_for_validation_and_every_feature(bool enabled)
    {
        var adapter = AIProviders.Get("chat-completions");
        var endpoint = new Uri("https://service.test/v1/chat/completions");
        var capabilities = new AIModelCapabilities("hybrid", true, true)
        {
            ReasoningOptions = ["true", "false"],
            ReasoningToggles = new("true", "false") { RequestPath = ["reasoning", "enabled"] }
        };
        var profile = new AIConnectionProfile("hybrid-connection", "Hybrid", adapter.Id, endpoint.AbsoluteUri, "hybrid")
        {
            FastModel = "hybrid", FastCapabilities = capabilities, SmartCapabilities = capabilities,
            FastReasoningEffort = enabled ? "true" : "false", ReasoningEffort = enabled ? "true" : "false"
        };
        foreach (var feature in Tern.App.AI.AIFeatureProfiles.All)
        {
            var request = profile.Bind(AIRequest.Create(feature.Purpose, "Instruction", "Question"));
            var options = AIWireOptions.For(request, endpoint, "hybrid", adapter);
            var body = JsonElement.Parse(AIConnectionClient.SerializeRequest(adapter, "hybrid", options, false, null));
            Assert.Equal(enabled, body.GetProperty("reasoning").GetProperty("enabled").GetBoolean());
            Assert.False(body.TryGetProperty("reasoning_effort", out _));
        }
        var input = new AIConnectionInputs("custom", adapter.Id, endpoint.AbsoluteUri, "hybrid", "")
        {
            ReasoningEffort = enabled ? "true" : "false", ReasoningToggle = enabled,
            ReasoningTogglePath = capabilities.ReasoningToggles.RequestPath
        };
        var validation = AIConnectionClient.ValidationRequest(input);
        var validationWire = AIWireOptions.For(validation, endpoint, "hybrid", adapter);
        var validationBody = JsonElement.Parse(AIConnectionClient.SerializeRequest(adapter, "hybrid", validationWire, false, null));
        Assert.Equal(enabled, validationBody.GetProperty("reasoning").GetProperty("enabled").GetBoolean());

        var restored = JsonSerializer.Deserialize<AIConnectionProfile>(JsonSerializer.Serialize(profile))!;
        Assert.Equal(capabilities, restored.SmartCapabilities);
        Assert.Equal(enabled, restored.Bind(AIRequest.ConnectionTest("Test")).ReasoningToggle);

        var defaults = (profile with { ReasoningEffort = null, FastReasoningEffort = null }).Bind(AIRequest.ConnectionTest("Test"));
        var defaultBody = JsonElement.Parse(AIConnectionClient.SerializeRequest(adapter, "hybrid", AIWireOptions.For(defaults, endpoint, "hybrid", adapter), false, null));
        Assert.False(defaultBody.TryGetProperty("reasoning", out _));
        Assert.False(defaultBody.TryGetProperty("reasoning_effort", out _));
    }

    [Fact]
    public void Gateway_metadata_filters_reasoning_choices_and_preserves_provider_default()
    {
        var adapter = AIProviders.Get("chat-completions");
        var metadata = JsonElement.Parse("""{"reasoning":{"supported_efforts":["high","low","none","high","bad\nvalue"],"default_effort":"high","mandatory":true}}""");
        Assert.Equal(new[] { "high", "low" }, adapter.ReasoningChoices(metadata));
        Assert.Equal(default, adapter.ReasoningRequirement(metadata, adapter.ReasoningChoices(metadata)));
    }

    [Fact]
    public void Live_schema_supplies_new_reasoning_identifiers_and_captions()
    {
        var adapter = AIProviders.Get("chat-completions");
        var metadata = JsonElement.Parse("""{"request_schema":{"properties":{"reasoning_effort":{"oneOf":[{"const":"unseen-value","title":"Careful analysis"},{"const":"another-value","title":"Quick answer"}]}}}}""");
        Assert.Equal(new[] { "unseen-value", "another-value" }, adapter.ReasoningChoices(metadata));
        Assert.Equal("Careful analysis", adapter.ReasoningLabels(metadata)["unseen-value"]);
        Assert.Equal("Quick answer", adapter.ReasoningLabels(metadata)["another-value"]);
        Assert.Null(adapter.ReasoningToggleControls(metadata));
        Assert.Empty(adapter.ReasoningChoices(JsonElement.Parse("{}")));
    }

    [Theory]
    [InlineData("{\"type\":\"boolean\"}", true, true)]
    [InlineData("{\"enum\":[false]}", false, true)]
    [InlineData("{\"const\":true}", true, false)]
    public void Live_boolean_schema_supplies_only_allowed_toggle_values(string schema, bool allowsTrue, bool allowsFalse)
    {
        var adapter = AIProviders.Get("chat-completions");
        var metadata = JsonElement.Parse("{\"request_schema\":{\"properties\":{\"reasoning\":{\"properties\":{\"enabled\":" + schema + "}}}}}");
        var controls = Assert.IsType<AIReasoningToggles>(adapter.ReasoningToggleControls(metadata));
        Assert.Equal(allowsTrue, controls.Enabled is not null);
        Assert.Equal(allowsFalse, controls.Disabled is not null);
        Assert.Equal(new[] { "reasoning", "enabled" }, controls.RequestPath);
    }

    [Theory]
    [InlineData("enabled")]
    [InlineData("disabled")]
    [InlineData("adaptive-next")]
    public void Live_thinking_type_schema_preserves_the_documented_string_wire_value(string selected)
    {
        var adapter = AIProviders.Get("chat-completions");
        var endpoint = new Uri("https://service.test/v1/chat/completions");
        var metadata = JsonElement.Parse("""{"request_schema":{"properties":{"thinking":{"properties":{"type":{"enum":["enabled","disabled","adaptive-next"],"enumNames":["Thinking on","Thinking off","Adaptive thinking"]}}}}}}""");
        var controls = Assert.IsType<AIReasoningToggles>(adapter.ReasoningToggleControls(metadata));
        var profile = new AIConnectionProfile("thinking", "Thinking", adapter.Id, endpoint.AbsoluteUri, "model")
        {
            ReasoningEffort = selected,
            SmartCapabilities = new("model", true, true)
            {
                ReasoningOptions = adapter.ReasoningChoices(metadata),
                ReasoningToggles = controls,
                ReasoningLabels = adapter.ReasoningLabels(metadata)
            }
        };
        var restored = JsonSerializer.Deserialize<AIConnectionProfile>(JsonSerializer.Serialize(profile))!;
        Assert.Equal(profile.SmartCapabilities, restored.SmartCapabilities);
        var request = restored.Bind(AIRequest.ConnectionTest("Test"));
        var body = JsonElement.Parse(AIConnectionClient.SerializeRequest(adapter, "model", AIWireOptions.For(request, endpoint, "model", adapter), false, null));
        Assert.Equal(selected, body.GetProperty("thinking").GetProperty("type").GetString());
        Assert.False(body.TryGetProperty("reasoning_effort", out _));
        Assert.Equal(selected switch { "enabled" => "Thinking on", "disabled" => "Thinking off", _ => "Adaptive thinking" }, restored.SmartCapabilities!.ReasoningLabels![selected]);
    }

    [Fact]
    public void Chat_reasoning_chunk_responses_return_final_text_in_order()
    {
        var adapter = AIProviders.Get("chat-completions");
        var response = JsonElement.Parse("""{"choices":[{"finish_reason":"stop","message":{"content":[{"type":"thinking","thinking":[{"type":"text","text":"Private deliberation"}]},{"type":"text","text":"Final "},{"type":"text","text":"answer"}]}}]}""");
        Assert.Equal("Final answer", adapter.ReadResponse(response));
    }

    [Fact]
    public async Task Chat_stream_can_transition_from_thinking_chunks_to_text_chunks_to_plain_text()
    {
        var wire = """
            data: {"choices":[{"index":0,"delta":{"content":[{"type":"thinking","thinking":[{"type":"text","text":"Private deliberation"}]}]},"finish_reason":null}]}

            data: {"choices":[{"index":0,"delta":{"content":[{"type":"thinking","thinking":[]},{"type":"text","text":"Final "}]},"finish_reason":null}]}

            data: {"choices":[{"index":0,"delta":{"content":"answer"},"finish_reason":null}]}

            data: {"choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}

            data: [DONE]


            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(wire));
        var collector = new Collector();
        var answer = await AIStreamingResponse.ReadAsync(AIProviders.Get("chat-completions"), stream, collector,
            Encoding.UTF8.GetByteCount(wire), TestContext.Current.CancellationToken);
        Assert.Equal("Final answer", answer);
        Assert.Equal(answer, string.Concat(collector.Deltas));
    }

    [Theory]
    [InlineData("[{\"type\":\"text\",\"text\":123}]")]
    [InlineData("[{\"type\":\"unknown\",\"text\":\"answer\"}]")]
    public void Malformed_chat_chunks_cannot_produce_a_completed_answer(string content)
    {
        var response = JsonElement.Parse("{\"choices\":[{\"message\":{\"content\":" + content + "}}]}");
        Assert.Throws<InvalidOperationException>(() => AIProviders.Get("chat-completions").ReadResponse(response));
    }

    private sealed class Collector : IProgress<string>
    {
        public List<string> Deltas { get; } = [];
        public void Report(string value) => Deltas.Add(value);
    }
}
