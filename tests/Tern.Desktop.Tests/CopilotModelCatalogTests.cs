using System.Text;
using System.Text.Json;
using Tern.App;
using Tern.App.AI;
using Tern.Desktop.Services;

namespace Tern.Desktop.Tests;

public sealed class CopilotModelCatalogTests
{
    [Fact]
    public void Discovery_reads_opaque_model_names_effort_levels_and_capacity_from_runtime()
    {
        string model = Guid.NewGuid().ToString("N"), effort = Guid.NewGuid().ToString("N");
        var catalog = CopilotModelCatalog.Read(JsonSerializer.Serialize(new
        {
            models = new object[]
            {
                new { id = model, supportedReasoningEfforts = new[] { effort }, capabilities = new { limits = new { max_prompt_tokens = 23456, max_context_window_tokens = 34567, max_output_tokens = 4567 } } },
                new { id = "policy-disabled", policy = new { state = "disabled" } },
                new { id = "unknown-controls" },
                new { id = "unspecified", supportedReasoningEfforts = Array.Empty<string>() },
                new { id = "unsupported", capabilities = new { supports = new { reasoningEffort = false } } }
            }
        }));
        Assert.Equal(effort, Assert.Single(catalog.ReasoningChoices[model]));
        Assert.Equal(23456, catalog.Capacities[model].MaximumInputTokens);
        Assert.Equal(34567, catalog.Capacities[model].ContextTokens);
        Assert.Equal(4567, catalog.Capacities[model].MaximumOutputTokens);
        Assert.False(catalog.TextGeneration["policy-disabled"]);
        Assert.False(catalog.ReasoningChoices.ContainsKey("unknown-controls"));
        Assert.False(catalog.ReasoningChoices.ContainsKey("unspecified"));
        Assert.Empty(catalog.ReasoningChoices["unsupported"]);
    }

    [Fact]
    public void Saved_model_roles_and_reasoning_apply_to_every_feature_and_survive_serialization()
    {
        string fast = Guid.NewGuid().ToString("N"), smart = Guid.NewGuid().ToString("N"), effort = Guid.NewGuid().ToString("N");
        var profile = new IntegrationProfile("fixture", ConnectionKinds.Copilot, "Writer", "copilot.exe", smart)
        {
            FastModel = fast, ReasoningEffort = effort,
            FastCapabilities = new(fast, true, true) { ReasoningOptions = [effort] },
            SmartCapabilities = new(smart, true, true) { ReasoningOptions = [effort] }
        };
        var restored = JsonSerializer.Deserialize<IntegrationProfile>(JsonSerializer.Serialize(profile))!;
        Assert.Equal(profile, restored);
        foreach (var feature in AIFeatureProfiles.All)
        {
            Assert.Equal(feature.Tier == AIModelTier.Fast ? fast : smart, restored.ModelFor(feature.Purpose));
            Assert.Equal(effort, restored.Bind(AIRequest.Create(feature.Purpose, "Instruction", "Question")).ReasoningEffort);
        }
        var old = new IntegrationProfile("fixture", ConnectionKinds.Copilot, "Old", "copilot.exe", smart);
        Assert.All(AIFeatureProfiles.All, feature => Assert.Equal(smart, old.ModelFor(feature.Purpose)));
        Assert.Null(old.Bind(AIRequest.ConnectionTest("Check")).ReasoningEffort);
    }

    [Fact]
    public async Task Framed_discovery_ignores_notifications_and_matches_the_response_id()
    {
        string Frame(object value)
        {
            var json = JsonSerializer.Serialize(value);
            return "Content-Length: " + Encoding.UTF8.GetByteCount(json) + "\r\n\r\n" + json;
        }
        var wire = Frame(new { jsonrpc = "2.0", method = "status", @params = new { } })
            + Frame(new { jsonrpc = "2.0", id = 2, result = new { models = new[] { new { id = "model" } } } });
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(wire));
        var result = await CopilotModelCatalog.ResponseAsync(stream, 2, TestContext.Current.CancellationToken);
        Assert.Equal("model", Assert.Single(CopilotModelCatalog.Read(result).Models));
    }
}
