using Tern.App.AI;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Tern.App;
using AIConfig = Tern.App.AI.AIConfig;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Tern.Desktop.Services;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

/// <summary>Each AI connection keeps its own "Characters to send at one time" value.</summary>
public sealed class ConnectionSendLimitTests
{
    private static readonly string[] TextModalities = ["text"];
    private static readonly string[] ChatOperations = ["/v1/chat/completions"];
    private static readonly string[] SharedReasoningLevels = ["medium", "high"];
    private const string Label = SendLimitField.LabelText;
    private const int OllamaIndex = 2;

    [Theory]
    [InlineData("", 32768)]
    [InlineData("num_ctx 4096", 4096)]
    public void Native_model_uses_its_own_architecture_and_configured_context(string parameters, int expected)
    {
        var metadata = JsonSerializer.SerializeToElement(new { model_info = new Dictionary<string, object>
        {
            ["general.architecture"] = "sample", ["sample.context_length"] = 32768, ["vision.context_length"] = 512
        }, parameters });
        var details = OllamaModelDetails.Read("sample:latest", metadata, AIProviders.Get("ollama-chat"), new Uri("http://localhost:11434/api/chat"));
        Assert.Equal(expected, details.Capacity?.ContextTokens);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"thinking\":{\"values\":[false]}}")]
    [InlineData("{\"thinking\":{\"values\":[123,null]}}")]
    public void Native_models_without_configurable_thinking_omit_the_wire_setting(string json)
    {
        var adapter = AIProviders.Get("ollama-chat");
        var endpoint = new Uri("http://localhost:11434/api/chat");
        var model = Guid.NewGuid().ToString("N");
        var details = OllamaModelDetails.Read(model, JsonElement.Parse(json), adapter, endpoint);
        Assert.Empty(details.ReasoningOptions ?? []);
        var request = AIRequest.ConnectionTest("Synthetic");
        var wire = AIWireOptions.For(request, endpoint, model, adapter);
        Assert.False(JsonElement.Parse(AIConnectionClient.SerializeRequest(adapter, model, wire, false, null)).TryGetProperty("think", out _));
    }

    [Fact]
    public void Messages_adapter_only_sends_advertised_manual_reasoning_levels()
    {
        var model = Guid.NewGuid().ToString("N");
        var level = Guid.NewGuid().ToString("N");
        var levels = new Dictionary<string, object> { ["supported"] = true, [level] = new { supported = true },
            ["unavailable"] = new { supported = false }, ["invalid\nvalue"] = new { supported = true } };
        var metadata = JsonSerializer.SerializeToElement(new { capabilities = new { effort = levels } });
        var adapter = AIProviders.Get("anthropic-messages");
        var available = adapter.ReasoningChoices(metadata);
        Assert.Equal(level, Assert.Single(available));
        var endpoint = new Uri("https://service.test/v1/messages");
        var saved = new AIConnectionProfile(Guid.NewGuid().ToString("N"), "Synthetic", adapter.Id, endpoint.AbsoluteUri, model)
        { SmartCapabilities = new(model, true, true) { ReasoningOptions = available } };
        foreach (var selection in new string?[] { null, "unavailable", level })
        {
            var request = (saved with { ReasoningEffort = selection }).Bind(AIRequest.ConnectionTest("Synthetic"));
            var wire = AIWireOptions.For(request, endpoint, model, adapter);
            var body = JsonElement.Parse(AIConnectionClient.SerializeRequest(adapter, model, wire, false, null));
            Assert.Equal(selection == level, body.TryGetProperty("output_config", out var output));
            if (selection == level) Assert.Equal(level, output.GetProperty("effort").GetString());
        }
    }

    [Theory]
    [InlineData("chat-completions")]
    [InlineData("anthropic-messages")]
    public void Every_feature_serializes_the_reasoning_choice_of_its_routed_model(string protocol)
    {
        var adapter = AIProviders.Get(protocol);
        var endpoint = new Uri("https://service.test/generate");
        string fast = Guid.NewGuid().ToString("N"), smart = Guid.NewGuid().ToString("N");
        string fastEffort = Guid.NewGuid().ToString("N"), smartEffort = Guid.NewGuid().ToString("N");
        var profile = new AIConnectionProfile(Guid.NewGuid().ToString("N"), "Synthetic", protocol, endpoint.AbsoluteUri, smart)
        {
            FastModel = fast, FastReasoningEffort = fastEffort, ReasoningEffort = smartEffort,
            FastCapabilities = new(fast, true, true) { ReasoningOptions = [fastEffort] },
            SmartCapabilities = new(smart, true, true) { ReasoningOptions = [smartEffort] }
        };
        foreach (var feature in Tern.App.AI.AIFeatureProfiles.All)
        {
            var bound = profile.Bind(AIRequest.Create(feature.Purpose, "Instruction", "Synthetic text"));
            string model = profile.ModelFor(feature.Purpose);
            var wire = AIWireOptions.For(bound, endpoint, model, adapter);
            var body = JsonElement.Parse(AIConnectionClient.SerializeRequest(adapter, model, wire, false, null));
            bool usesFast = feature.Tier == Tern.App.AI.AIModelTier.Fast;
            Assert.Equal(usesFast ? fast : smart, body.GetProperty("model").GetString());
            var setting = protocol == "chat-completions" ? body.GetProperty("reasoning_effort") : body.GetProperty("output_config").GetProperty("effort");
            Assert.Equal(usesFast ? fastEffort : smartEffort, setting.GetString());
        }
    }

    [Theory]
    [InlineData("{\"const\":\"opaque\"}", true)]
    [InlineData("{\"const\":\"opaque\",\"enum\":[\"other\",\"opaque\"]}", true)]
    [InlineData("{\"const\":\"opaque\",\"enum\":[\"other\"]}", false)]
    [InlineData("{\"const\":null}", false)]
    [InlineData("{\"const\":\"surrounded \"}", false)]
    [InlineData("{\"const\":\"embedded\\ncontrol\"}", false)]
    public void Reasoning_discovery_respects_a_constant_schema_constraint(string parameter, bool allowed)
    {
        var metadata = JsonElement.Parse("{\"request_schema\":{\"properties\":{\"reasoning_effort\":" + parameter + "}}}");
        var choices = AIProviders.Get("chat-completions").ReasoningChoices(metadata);
        if (allowed) Assert.Equal("opaque", Assert.Single(choices));
        else Assert.Empty(choices);
    }

    [Theory]
    [InlineData("chat-completions", "max_completion_tokens")]
    [InlineData("anthropic-messages", "max_tokens")]
    public void Catalog_output_limit_caps_the_wire_and_shared_context_reservation(string protocol, string field)
    {
        var metadata = JsonElement.Parse("""{"context_window":1000,"max_output_tokens":30,"limits":{"max_output_tokens":20}}""");
        var capacity = AIModelCatalogReader.ReadCapacity(metadata);
        Assert.Equal(20, capacity.MaximumOutputTokens);
        Assert.Equal(980, capacity.InputCeiling(64));
        Assert.Equal(990, capacity.InputCeiling(10));
        Assert.Null(capacity.LimitOutput(null));
        var adapter = AIProviders.Get(protocol);
        var model = Guid.NewGuid().ToString("N");
        var request = AIRequest.ConnectionTest("Synthetic") with { Capacity = capacity };
        var wire = AIWireOptions.For(request, new Uri("https://example.test/generate"), model, adapter);
        var body = AIConnectionClient.SerializeRequest(adapter, model, wire, false, null);
        Assert.Equal(20, JsonElement.Parse(body).GetProperty(field).GetInt32());
    }

    [Theory]
    [InlineData("8000", 8_000)]
    [InlineData("8,000", 8_000)]
    [InlineData(" 256,000 ", 256_000)]
    [InlineData("1000000", 1_000_000)]
    [InlineData("1,000,000", 1_000_000)]
    public void Valid_numbers_are_accepted(string text, int expected)
    {
        Assert.True(AIConnectionRules.TryParseSendCharacters(text, out var value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("-8000")]
    [InlineData("abc")]
    [InlineData("12.5")]
    [InlineData("1,2,3")]
    [InlineData("7999")]
    [InlineData("1000001")]
    [InlineData("99999999999")]
    public void Invalid_numbers_are_refused(string? text) => Assert.False(AIConnectionRules.TryParseSendCharacters(text, out _));

    [Fact]
    public void Older_api_file_gets_the_default_once_and_a_changed_value_then_stays()
    {
        using var folder = new TempFolder();
        var store = new AIProfileStore(folder.Path);
        var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(folder.Path);
        File.WriteAllText(store.FilePath, $$"""[{"Id":"{{id}}","Name":"Old","Provider":"ollama-chat","Endpoint":"http://localhost:11434/api/chat","Model":"m"}]""");

        Assert.Equal(256_000, Assert.Single(store.Load()).SendCharacters);
        using (var file = JsonDocument.Parse(File.ReadAllText(store.FilePath)))
            Assert.Equal(256_000, file.RootElement[0].GetProperty("SendCharacters").GetInt32());

        store.Save([Assert.Single(store.Load()) with { SendCharacters = 40_000 }]);
        var written = File.GetLastWriteTimeUtc(store.FilePath);
        var content = File.ReadAllText(store.FilePath);
        Assert.Equal(40_000, Assert.Single(store.Load()).SendCharacters);
        Assert.Equal(content, File.ReadAllText(store.FilePath));
        Assert.Equal(written, File.GetLastWriteTimeUtc(store.FilePath));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("5000000")]
    [InlineData("\"lots\"")]
    [InlineData("null")]
    public void Damaged_saved_value_is_repaired_and_keeps_the_connection(string value)
    {
        using var folder = new TempFolder();
        var store = new AIProfileStore(folder.Path);
        Directory.CreateDirectory(folder.Path);
        File.WriteAllText(store.FilePath, $$"""[{"Id":"{{Guid.NewGuid():N}}","Name":"Old","Provider":"ollama-chat","Endpoint":"http://localhost:11434/api/chat","Model":"m","SendCharacters":{{value}}}]""");
        Assert.Equal(256_000, Assert.Single(store.Load()).SendCharacters);
        using var file = JsonDocument.Parse(File.ReadAllText(store.FilePath));
        Assert.Equal(256_000, file.RootElement[0].GetProperty("SendCharacters").GetInt32());
    }

    [Fact]
    public void Older_copilot_file_gets_the_default_and_mcp_never_gets_a_value()
    {
        using var folder = new TempFolder();
        var store = new IntegrationProfileStore(folder.Path, new MemoryVault());
        Directory.CreateDirectory(folder.Path);
        var executable = JsonEncodedText.Encode(Path.Combine(folder.Path, "copilot.exe"));
        File.WriteAllText(store.FilePath, $$"""[{"Id":"{{Guid.NewGuid():N}}","Kind":"copilot","Name":"Old Copilot","Destination":"{{executable}}","Model":"auto"},{"Id":"{{Guid.NewGuid():N}}","Kind":"mcp","Name":"Tools","Destination":"https://tools.example/mcp","Model":"auto"}]""");
        var loaded = store.Load();
        Assert.Equal(256_000, loaded.Single(profile => profile.Kind == "copilot").SendCharacters);
        Assert.Null(loaded.Single(profile => profile.Kind == "mcp").SendCharacters);
        using var file = JsonDocument.Parse(File.ReadAllText(store.FilePath));
        var items = file.RootElement.EnumerateArray().ToArray();
        Assert.Equal(256_000, items.Single(item => item.GetProperty("Kind").GetString() == "copilot").GetProperty("SendCharacters").GetInt32());
        Assert.False(items.Single(item => item.GetProperty("Kind").GetString() == "mcp").TryGetProperty("SendCharacters", out _));
    }

    [Fact]
    public void Stores_refuse_to_save_an_invalid_value()
    {
        using var folder = new TempFolder();
        var profile = new AIConnectionProfile(Guid.NewGuid().ToString("N"), "Local", "ollama-chat", "http://localhost:11434/api/chat", "m");
        Assert.Equal(256_000, profile.SendCharacters);
        Assert.Throws<InvalidOperationException>(() => new AIProfileStore(folder.Path).Save([profile with { SendCharacters = 0 }]));
        var copilot = new IntegrationProfile(Guid.NewGuid().ToString("N"), "copilot", "Copilot", Path.Combine(folder.Path, "copilot.exe"));
        Assert.Throws<InvalidOperationException>(() => new IntegrationProfileStore(folder.Path, new MemoryVault()).Save(copilot with { SendCharacters = 1_000_001 }, ""));
    }

    [Fact]
    public void Reading_saved_profiles_preserves_their_independent_send_bounds()
    {
        using var folder = new TempFolder();
        var api = new AIProfileStore(folder.Path);
        var protocol = Tern.App.AI.AIConfig.CloneProtocol(Tern.App.AI.AIConfig.Current.Protocol("ollama-chat"));
        protocol.Limits["sendCharacters.min"] = 100;
        var apiProfile = new AIConnectionProfile(Guid.NewGuid().ToString("N"), "Local", "ollama-chat",
            "http://localhost:11434/api/chat", "m", SendCharacters: 521) { Settings = protocol, FastModel = "m" };
        api.Save([apiProfile]);
        var integrations = new IntegrationProfileStore(folder.Path, new MemoryVault());
        integrations.Save(new IntegrationProfile(Guid.NewGuid().ToString("N"), "copilot", "Other",
            Path.Combine(folder.Path, "copilot.exe"), SendCharacters: 733) { LimitsJson = """{"sendCharacters.min":200}""" }, "");
        var originalApi = File.ReadAllBytes(api.FilePath);
        var originalIntegration = File.ReadAllBytes(integrations.FilePath);
        var service = new AIWorkspaceService(folder.Path, new MemoryVault());
        service.Reload();
        Assert.Equal(521, service.SendCharactersFor(apiProfile.Id));
        Assert.Equal(733, service.Connections.Single(connection => connection.Kind == "copilot").SendCharacters);
        Assert.Equal(originalApi, File.ReadAllBytes(api.FilePath));
        Assert.Equal(originalIntegration, File.ReadAllBytes(integrations.FilePath));
    }

    [Fact]
    public void Workspace_connection_carries_the_saved_value()
    {
        using var folder = new TempFolder();
        new AIProfileStore(folder.Path).Save([new AIConnectionProfile(Guid.NewGuid().ToString("N"), "Local", "ollama-chat", "http://localhost:11434/api/chat", "m", SendCharacters: 75_000)]);
        var integrations = new IntegrationProfileStore(folder.Path, new MemoryVault());
        integrations.Save(new IntegrationProfile(Guid.NewGuid().ToString("N"), "copilot", "Copilot", Path.Combine(folder.Path, "copilot.exe"), SendCharacters: 90_000), "");
        var service = new AIWorkspaceService(folder.Path, new MemoryVault());
        service.Reload();
        Assert.Equal(75_000, service.Connections.Single(connection => connection.Kind == "api").SendCharacters);
        Assert.Equal(90_000, service.Connections.Single(connection => connection.Kind == "copilot").SendCharacters);
    }

    [AvaloniaFact]
    public void Mcp_screen_has_no_send_limit_field()
    {
        using var folder = new TempFolder();
        var window = new MCPConnectionsWindow(folder.Path, new MemoryVault());
        try
        {
            window.Show(); Pump(window);
            Assert.DoesNotContain(window.GetLogicalDescendants().OfType<TextBox>(), box => AutomationProperties.GetName(box) == Label);
            Assert.DoesNotContain(window.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == Label);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Blank_writing_instruction_explains_why_generation_is_disabled()
    {
        using var folder = new TempFolder();
        new AIProfileStore(folder.Path).Save([
            new(Guid.NewGuid().ToString("N"), "Synthetic server", "chat-completions", "https://example.test/v1/chat/completions", "synthetic-model", SendCharacters: 50_000)
        ]);
        var workspace = new AIWorkspaceService(folder.Path, new MemoryVault()); workspace.Reload();
        var calls = 0;
        workspace.Select(Assert.Single(workspace.Connections).Id);
        using var panel = new AIPromptPanel("Synthetic note", workspace,
            (_, _, _) => { calls++; return Task.FromResult("Must not generate"); },
            () => { }, () => Task.CompletedTask, workspace.Select, initialInstruction: " \n ");
        var window = new Window { Content = panel };
        try
        {
            window.Show(); Pump(window);
            var send = Named<Button>(window, "Generate AI suggestion");
            const string reason = "Enter a question or instruction before generating.";
            Assert.False(send.IsEnabled);
            Assert.True(ToolTip.GetShowOnDisabled(send));
            Assert.Equal(reason, ToolTip.GetTip(send));
            var message = Named<TextBlock>(window, "AI writing validation");
            Assert.True(message.IsEffectivelyVisible);
            Assert.Equal(reason, message.Text);
            Click(send);
            Assert.Equal(0, calls);
        }
        finally { window.Close(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Legacy_service_resolution_preserves_ambiguous_destinations_regardless_of_catalog_order(bool reverse)
    {
        using var folder = new TempFolder();
        var previousDirectory = Path.GetDirectoryName(AIConfig.Result.UserFilePath);
        var endpoint = "https://example.test/" + Guid.NewGuid().ToString("N");
        var first = Guid.NewGuid().ToString("N");
        var second = Guid.NewGuid().ToString("N");
        var providers = new[] { first, second }.Select(id => new { id, name = id, protocol = "chat-completions",
            endpoint, legacyMatch = "endpoint" }).ToArray();
        if (reverse) Array.Reverse(providers);
        File.WriteAllText(Path.Combine(folder.Path, AIConfig.UserFileName), JsonSerializer.Serialize(new { providers }));
        try
        {
            AIConfig.UseSettingsDirectory(folder.Path);
            Assert.True(AIConfig.Result.UserFileApplied, AIConfig.Result.Problem);
            var profile = new AIConnectionProfile(Guid.NewGuid().ToString("N"), "Legacy", "chat-completions", endpoint, "opaque");
            Assert.Equal(AIServices.All.Single(service => service.Custom).Id, AIServices.ServiceFor(profile));
            Assert.Equal(second, AIServices.ServiceFor(profile with { ServiceId = second }));
        }
        finally { AIConfig.UseSettingsDirectory(previousDirectory); }
    }

    [AvaloniaFact]
    public void Identical_protocol_display_names_keep_independent_selections_and_workspace_labels()
    {
        using var folder = new TempFolder();
        var previousDirectory = Path.GetDirectoryName(AIConfig.Result.UserFilePath);
        var label = Guid.NewGuid().ToString("N");
        var overrides = new Dictionary<string, object>
        {
            ["chat-completions"] = new { name = label, workspaceHeader = "X-First", workspaceLabel = "First scope" },
            ["ollama-chat"] = new { name = label, workspaceHeader = "X-Second", workspaceLabel = "Second scope" }
        };
        File.WriteAllText(Path.Combine(folder.Path, AIConfig.UserFileName), JsonSerializer.Serialize(new { protocols = overrides }));
        try
        {
            AIConfig.UseSettingsDirectory(folder.Path);
            using var window = Open(folder);
            Next(window);
            var choice = Named<ComboBox>(window, "AI provider protocol");
            var ids = AIProviders.All.Where(adapter => AIServices.Get("ollama").AllowedProtocols!.Contains(adapter.Id)).ToList();
            Assert.Equal(2, choice.Items.Cast<string>().Count(name => name == label));
            foreach (var adapter in ids)
            {
                choice.SelectedIndex = ids.IndexOf(adapter);
                Pump(window);
                var field = Named<TextBox>(window, adapter.Preset.WorkspaceLabel!);
                Assert.Equal(adapter.Preset.WorkspaceLabel + " " + AIConfig.Message("ui.optionalSuffix"),
                    Assert.IsType<TextBlock>(AutomationProperties.GetLabeledBy(field)).Text);
            }
            window.Close();
        }
        finally { AIConfig.UseSettingsDirectory(previousDirectory); }
    }

    [AvaloniaTheory]
    [InlineData(false, 1.0)]
    [InlineData(false, 1.5)]
    [InlineData(false, 2.0)]
    [InlineData(true, 1.0)]
    [InlineData(true, 1.5)]
    [InlineData(true, 2.0)]
    public async Task Main_button_stays_reachable_at_minimum_size_without_a_size_field(bool copilot, double scale)
    {
        using var fixture = new DesktopFixture();
        using var folder = new TempFolder();
        fixture.Shell.Settings.UiScale = scale;
        fixture.Window.ApplySettings();
        Window window = copilot ? new CopilotConnectionWindow(folder.Path, new MemoryVault()) : Open(folder);
        try
        {
            if (copilot) window.Show(fixture.Window);
            else ToModels((AIConnectionsWindow)window);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            await Task.Delay(40);
            Pump(window); Pump(window);
            var main = window.GetLogicalDescendants().OfType<Button>().Single(button => button.IsEffectivelyVisible && button.Classes.Contains("accent"));
            var origin = main.TranslatePoint(default, window)!.Value;
            Assert.True(origin.X >= -1 && origin.X + main.Bounds.Width <= window.ClientSize.Width + 1 && origin.Y >= -1 && origin.Y + main.Bounds.Height <= window.ClientSize.Height + 1,
                $"Main button is outside the window at {scale:P0}.");
        }
        finally { window.Close(); fixture.Shell.Settings.UiScale = 1; fixture.Window.ApplySettings(); }
    }

    [AvaloniaFact]
    public void Connection_screen_has_fast_and_smart_models_reasoning_effort_size_and_parts()
    {
        using var folder = new TempFolder();
        using var window = Open(folder);
        ToModels(window);
        Assert.NotNull(Named<TextBox>(window, "Smart model")); Assert.NotNull(Named<TextBox>(window, "Fast model"));
        Assert.NotNull(Named<Button>(window, "Validate key"));
        Assert.NotNull(Named<ComboBox>(window, "Reasoning effort"));
        var words = window.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text ?? "")
            .Concat(window.GetLogicalDescendants().OfType<Button>().Select(button => button.Content as string ?? "")).ToArray();
        Assert.Contains(words, text => text.Contains("Parts sent at the same time", StringComparison.Ordinal));
        Assert.Contains(words, text => text.Contains(Label, StringComparison.Ordinal));
        Assert.Equal(4, Named<ComboBox>(window, "Parts sent at the same time").Items.Count);
        window.Close();
    }

    [AvaloniaFact]
    public void Switching_provider_loads_its_protocol_defaults_and_preserves_manual_limits()
    {
        using var folder = new TempFolder();
        using var window = Open(folder);
        var services = Named<ComboBox>(window, "AI service preset");
        services.SelectedItem = AIServices.Get("anthropic").Name;
        Pump(window);
        var settings = Named<TextBox>(window, "Connection settings (JSON)");
        var preset = JsonSerializer.Deserialize<AIProtocolPreset>(settings.Text!, AIConfig.Options);
        Assert.Equal(AIServices.Get("anthropic").Protocol, preset!.Id);
        Assert.Equal(AIConfig.Current.Protocol(preset.Id).WireKind, preset.WireKind);
        Assert.Equal(AIServices.Get("anthropic").Endpoint, Named<TextBox>(window, "Full AI endpoint").Text);
        var ceiling = Named<TextBox>(window, SendLimitField.LabelText);
        ceiling.Text = "38500";
        Named<TextBox>(window, "Smart model").Text = "custom-model";
        Pump(window);
        Assert.Equal("38500", ceiling.Text);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(0, "any-model")]
    [InlineData(0, "other-model")]
    [InlineData(1, "some-model")]
    [InlineData(2, "local-model")]
    public void Undiscovered_models_start_at_provider_default_and_allow_a_custom_override(int service, string model)
    {
        using var folder = new TempFolder();
        using var window = Open(folder);
        Named<ComboBox>(window, "AI service preset").SelectedIndex = service; Pump(window);
        ToModels(window);
        Named<TextBox>(window, "Smart model").Text = model; Pump(window);
        var effort = Named<ComboBox>(window, "Reasoning effort");
        Assert.True(effort.IsEnabled);
        Assert.False(string.IsNullOrWhiteSpace(ToolTip.GetTip(effort)?.ToString()));
        Assert.Equal("Provider default", Assert.IsType<ComboBoxItem>(effort.SelectedItem).Content);
        Assert.Contains(effort.Items.Cast<ComboBoxItem>(), item => Equals(item.Content, "Custom"));
        window.Close();
    }

    [Fact]
    public async Task Interleaved_workspace_requests_keep_their_own_settings_directory_across_await()
    {
        using var first = new TempFolder();
        using var second = new TempFolder();
        AIWorkspaceService Create(TempFolder folder, int limit)
        {
            File.WriteAllText(Path.Combine(folder.Path, AIConfig.UserFileName),
                JsonSerializer.Serialize(new { limits = new Dictionary<string, int> { ["mcp.extractConcurrency"] = limit } }));
            return new AIWorkspaceService(folder.Path, new MemoryVault(folder.Secrets));
        }
        var a = Create(first, 3);
        var b = Create(second, 7);
        async Task Check(AIWorkspaceService service, int expected)
        {
            using var selected = service.RequestSettings(null);
            await Task.Yield();
            using var nested = AIConfig.ForRequest(null);
            Assert.Equal(expected, AIConfig.Limit("mcp.extractConcurrency"));
        }
        await Task.WhenAll(Check(a, 3), Check(b, 7));
    }

    [Fact]
    public void Independently_saved_connections_with_matching_ids_do_not_share_request_slots()
    {
        using var first = new TempFolder();
        using var second = new TempFolder();
        var id = Guid.NewGuid().ToString("N");
        AIWorkspaceService Load(TempFolder folder)
        {
            var service = new AIWorkspaceService(folder.Path, new MemoryVault(folder.Secrets));
            service.Reload();
            return service;
        }
        foreach (var folder in new[] { first, second })
            new AIProfileStore(folder.Path).Save([new(id, "Writing", "chat-completions",
                "https://service.test/generate", Guid.NewGuid().ToString("N"))]);
        var gate = Load(first).RequestGate(id);
        Assert.Same(gate, Load(first).RequestGate(id));
        Assert.NotSame(gate, Load(second).RequestGate(id));
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Clearing_either_recommended_role_survives_navigation_validation_and_workspace_reload(bool clearFast)
    {
        using var folder = new TempFolder();
        string model = Guid.NewGuid().ToString("N");
        int generations = 0;
        int inputTokens = Random.Shared.Next(6_000, 7_000);
        using var client = new AIConnectionClient(new SyntheticTransport(async (request, token) =>
        {
            string json;
            if (request.Method == HttpMethod.Get)
            {
                var metadata = new { input_modalities = TextModalities, output_modalities = TextModalities };
                json = JsonSerializer.Serialize(new { data = new[] { new { id = model, max_input_tokens = inputTokens, architecture = metadata, supported_endpoints = ChatOperations } } });
            }
            else
            {
                generations++;
                var body = JsonElement.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal(model, body.GetProperty("model").GetString());
                json = JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = JsonSerializer.Serialize(new { reply = "OK" }) } } } });
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) };
        }));
        using var window = Open(folder, client);
        Named<ComboBox>(window, "AI service preset").SelectedItem = AIServices.Get("openai").Name;
        Next(window);
        Named<TextBox>(window, "Connection name").Text = "Single role";
        Named<TextBox>(window, "API key (saved only when you choose Save connection)").Text = "synthetic";
        Click(Named<Button>(window, "Validate key"));
        await Until(window, () => Named<Button>(window, "Next step").IsEnabled);
        Next(window);
        var cleared = Named<AutoCompleteBox>(window, clearFast ? "Fast model choice" : "Smart model choice");
        Assert.Equal(model, cleared.Text);
        cleared.Text = "";
        Pump(window);
        var features = Tern.App.AI.AIFeatureProfiles.All;
        var modelNotes = Named<TextBlock>(window, "Feature availability");
        Assert.True(modelNotes.IsEffectivelyVisible);
        var preferredTier = clearFast ? Tern.App.AI.AIModelTier.Smart : Tern.App.AI.AIModelTier.Fast;
        foreach (var feature in features.Where(feature => feature.Json && feature.Tier != preferredTier))
            Assert.Contains(modelNotes.Text!.Split('\n'), line => line.Contains("need verification", StringComparison.OrdinalIgnoreCase)
                && line.Contains(feature.DisplayName, StringComparison.Ordinal));
        Next(window);
        var budget = Named<TextBlock>(window, "Effective model input budgets");
        Assert.True(budget.IsEffectivelyVisible);
        Assert.Contains($"{preferredTier} ({model})", budget.Text, StringComparison.Ordinal);
        Assert.Contains($"{inputTokens:N0} effective input tokens", budget.Text, StringComparison.Ordinal);
        var ceiling = Named<TextBox>(window, SendLimitField.LabelText);
        Assert.True(AIConnectionRules.TryParseSendCharacters(ceiling.Text, out var automaticCeiling));
        Assert.Equal(Math.Max(inputTokens, AIConnectionRules.MinimumSendCharacters), automaticCeiling);
        Assert.Contains("smaller request budget still controls automatic splitting", budget.Text, StringComparison.Ordinal);
        ceiling.Text = "38500";
        Pump(window);
        Assert.Contains("Your character ceiling", budget.Text, StringComparison.Ordinal);
        Next(window);
        Click(Named<Button>(window, "Validate AI connection"));
        await Until(window, () => Named<Button>(window, "Save connection").IsEnabled);
        var review = Named<TextBlock>(window, "Reviewed AI destination");
        Assert.True(review.IsEffectivelyVisible);
        Assert.Contains(budget.Text!, review.Text, StringComparison.Ordinal);
        var reviewedLines = review.Text!.Split('\n');
        Click(Named<Button>(window, "Save connection")); Pump(window);
        var service = new AIWorkspaceService(folder.Path, new MemoryVault(folder.Secrets));
        service.Reload();
        var profile = Assert.Single(service.Profiles);
        Assert.True(string.IsNullOrEmpty(clearFast ? profile.FastModel : profile.Model));
        Assert.Equal(model, clearFast ? profile.Model : profile.FastModel);
        foreach (var feature in features)
        {
            var label = feature.Tier == preferredTier ? (clearFast ? "Smart model:" : "Fast model:")
                : (clearFast ? "Using Smart," : "Using Fast,");
            Assert.Contains(reviewedLines, line => line.StartsWith(label, StringComparison.Ordinal)
                && line.Contains(feature.DisplayName, StringComparison.Ordinal));
            Assert.Equal(model, profile.ModelFor(feature.Purpose));
        }
        Assert.Equal(38_500, profile.SendCharacters);
        Assert.Equal(1, generations);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Incompatible_catalog_explains_the_missing_generation_operation_without_probing_models()
    {
        using var folder = new TempFolder();
        int discoveries = 0;
        var entries = Enumerable.Range(0, 3).Select(_ => new
        {
            id = Guid.NewGuid().ToString("N"),
            supported_endpoints = new[] { "/specialized/" + Guid.NewGuid().ToString("N") }
        }).ToArray();
        using var client = new AIConnectionClient(new SyntheticTransport((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            discoveries++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { data = entries }))
            });
        }));
        using var window = Open(folder, client);
        Named<ComboBox>(window, "AI service preset").SelectedItem = AIServices.Get("openai").Name;
        Next(window);
        Named<TextBox>(window, "Connection name").Text = "API";
        Named<TextBox>(window, "API key (saved only when you choose Save connection)").Text = "synthetic";
        Click(Named<Button>(window, "Validate key"));
        await Until(window, () => Named<Button>(window, "Next step").IsEnabled);
        Next(window);
        Assert.True(string.IsNullOrEmpty(Named<TextBox>(window, "Fast model").Text));
        Assert.True(string.IsNullOrEmpty(Named<TextBox>(window, "Smart model").Text));
        Assert.Contains(window.GetLogicalDescendants().OfType<TextBlock>(), block =>
            block.IsEffectivelyVisible && block.Text?.Contains("None of the listed models advertises compatible text generation", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(window.GetLogicalDescendants().OfType<TextBox>(), control => AutomationProperties.GetName(control) == "Search models");
        foreach (var role in new[] { "Fast model choice", "Smart model choice" })
        {
            var picker = Named<AutoCompleteBox>(window, role);
            Assert.True(picker.IsEffectivelyVisible);
            Assert.Equal(AutoCompleteFilterMode.Contains, picker.FilterMode);
            Assert.Equal(entries.Length, picker.ItemsSource!.Cast<string>().Count());
        }
        Assert.False(Named<Button>(window, "Next step").IsEnabled);
        Assert.Equal(1, discoveries);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task Catalog_recommendation_respects_generation_results_after_manual_role_edits(bool? unavailable)
    {
        using var folder = new TempFolder();
        string model = Guid.NewGuid().ToString("N");
        int generations = 0;
        using var client = new AIConnectionClient(new SyntheticTransport((request, _) =>
        {
            string response;
            if (request.Method == HttpMethod.Get)
            {
                var architecture = new { input_modalities = TextModalities, output_modalities = TextModalities };
                response = JsonSerializer.Serialize(new { data = new[] { new { id = model, architecture, supported_endpoints = ChatOperations,
                    max_input_tokens = unavailable is null ? 1 : (int?)null } } });
            }
            else
            {
                generations++;
                if (unavailable == true) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
                    { Content = new StringContent("""{"error":{"code":"model_not_found","message":"model not found"}}""") });
                response = """{"choices":[{"message":{"content":"plain text"}}]}""";
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) });
        }));
        using var window = Open(folder, client);
        Named<ComboBox>(window, "AI service preset").SelectedItem = AIServices.Get("openai").Name;
        Next(window);
        Named<TextBox>(window, "Connection name").Text = "Structured probe";
        Named<TextBox>(window, "API key (saved only when you choose Save connection)").Text = "synthetic";
        Click(Named<Button>(window, "Validate key"));
        await Until(window, () => Named<Button>(window, "Next step").IsEnabled);
        Next(window);
        var fast = Named<TextBox>(window, "Fast model");
        var smart = Named<TextBox>(window, "Smart model");
        if (unavailable is null)
        {
            Click(Named<Button>(window, "Use recommended Fast and Smart models"));
            Assert.True(string.IsNullOrEmpty(fast.Text));
            Assert.True(string.IsNullOrEmpty(smart.Text));
            Assert.Contains(window.GetLogicalDescendants().OfType<TextBlock>(), block =>
                block.Text?.Contains("cannot fit the validation request", StringComparison.Ordinal) == true);
            Assert.Equal(0, generations);
            window.Close();
            return;
        }
        Assert.Equal(model, fast.Text);
        Assert.Equal(model, smart.Text);
        Next(window); Next(window);
        Click(Named<Button>(window, "Validate AI connection"));
        await Until(window, () => unavailable == true
            ? Named<TextBlock>(window, "AI connection status").Text?.Contains("failed", StringComparison.OrdinalIgnoreCase) == true
            : Named<Button>(window, "Save connection").IsEnabled);
        Click(Named<Button>(window, "Previous step")); Click(Named<Button>(window, "Previous step"));
        fast.Text = ""; smart.Text = ""; Pump(window);
        Click(Named<Button>(window, "Use recommended Fast and Smart models"));
        Assert.True(string.IsNullOrEmpty(fast.Text));
        Assert.True(string.IsNullOrEmpty(smart.Text));
        Assert.Equal(1, generations);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Native_discovery_loads_recommended_model_reasoning_once_and_manual_refresh_preserves_it_through_save()
    {
        using var folder = new TempFolder();
        string fast = Guid.NewGuid().ToString("N"), smart = Guid.NewGuid().ToString("N");
        var inspected = new List<string>();
        var generated = new List<(string Model, JsonValueKind Type, string Value)>();
        using var client = new AIConnectionClient(new SyntheticTransport(async (request, token) =>
        {
            string response;
            if (request.Method == HttpMethod.Get)
                response = JsonSerializer.Serialize(new { models = new[] { new { name = fast }, new { name = smart } } });
            else
            {
                var body = JsonElement.Parse(await request.Content!.ReadAsStringAsync(token));
                var model = body.GetProperty("model").GetString()!;
                if (request.RequestUri!.AbsolutePath == "/api/show")
                {
                    Assert.Single(body.EnumerateObject());
                    inspected.Add(model);
                    response = """{"capabilities":["completion"],"thinking":{"values":[true,false,"On"],"default":false}}""";
                }
                else
                {
                    var setting = body.GetProperty("think");
                    generated.Add((model, setting.ValueKind, setting.GetRawText()));
                    response = """{"message":{"content":"OK"},"done":true}""";
                }
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) };
        }));
        using var window = Open(folder, client);
        Named<ComboBox>(window, "AI service preset").SelectedItem = AIServices.Get("ollama").Name;
        Next(window);
        Named<TextBox>(window, "Connection name").Text = "Local";
        Click(Named<Button>(window, "Validate key"));
        await Until(window, () => Named<Button>(window, "Next step").IsEnabled);
        Next(window);
        Assert.Equal(new[] { fast }, inspected);
        var initialReasoning = Named<ComboBox>(window, "Reasoning effort");
        Assert.True(initialReasoning.IsEnabled);
        Assert.Equal("", Assert.IsType<ComboBoxItem>(initialReasoning.SelectedItem).Tag);
        Assert.Contains(initialReasoning.Items.OfType<ComboBoxItem>(), item => Equals(item.Tag, "On (boolean)"));
        Click(Named<Button>(window, "Previous step")); Pump(window);
        Named<TextBox>(window, "Connection name").Text = "Local renamed";
        Next(window);
        Assert.Equal(new[] { fast }, inspected);
        Named<TextBox>(window, "Fast model").Text = fast;
        Named<TextBox>(window, "Smart model").Text = smart; Pump(window);
        Assert.Equal(new[] { fast }, inspected);
        var inspect = Named<Button>(window, "Read selected model details");
        Assert.True(inspect.IsEnabled); Click(inspect);
        await Until(window, () => inspect.IsEnabled && inspected.Count == 3);
        Assert.Equal(new[] { fast, fast, smart }, inspected);
        Assert.Empty(generated);
        var reasoning = Named<ComboBox>(window, "Reasoning effort");
        Assert.True(reasoning.IsEnabled);
        reasoning.SelectedItem = reasoning.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "On (boolean)"));
        Next(window); Next(window);
        Click(Named<Button>(window, "Validate AI connection"));
        await Until(window, () => Named<Button>(window, "Save connection").IsEnabled);
        Assert.Equal([(fast, JsonValueKind.True, "true"), (smart, JsonValueKind.True, "true")], generated);
        Click(Named<Button>(window, "Save connection")); Pump(window);
        var saved = Assert.Single(new AIProfileStore(folder.Path).Load());
        Assert.True(saved.FastCapabilities!.ReasoningToggles!.For(saved.FastReasoningEffort));
        Assert.True(saved.SmartCapabilities!.ReasoningToggles!.For(saved.ReasoningEffort));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Selecting_a_model_without_reasoning_resets_the_shared_preference_before_validation()
    {
        using var folder = new TempFolder();
        string reasoningModel = Guid.NewGuid().ToString("N"), plainModel = Guid.NewGuid().ToString("N");
        var sent = new List<string>();
        using var client = new AIConnectionClient(new SyntheticTransport(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get)
                return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new
                {
                    data = new object[]
                    {
                        new { id = reasoningModel, supported_endpoints = ChatOperations,
                            request_schema = new { properties = new { reasoning_effort = new { @enum = SharedReasoningLevels } } } },
                        new { id = plainModel, supported_endpoints = ChatOperations,
                            request_schema = new { properties = new { reasoning_effort = new { @enum = Array.Empty<string>() } } } }
                    }
                })) };
            var body = JsonElement.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.False(body.TryGetProperty("reasoning_effort", out _));
            sent.Add(body.GetProperty("model").GetString()!);
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"choices":[{"message":{"content":"OK"}}]}""") };
        }));
        using var window = Open(folder, client);
        Named<ComboBox>(window, "AI service preset").SelectedItem = AIServices.Get("openai").Name;
        Next(window);
        Named<TextBox>(window, "Connection name").Text = "Shared preference";
        Named<TextBox>(window, "API key (saved only when you choose Save connection)").Text = "synthetic";
        Click(Named<Button>(window, "Validate key"));
        await Until(window, () => Named<Button>(window, "Next step").IsEnabled);
        Next(window);
        var fast = Named<AutoCompleteBox>(window, "Fast model choice");
        var smart = Named<AutoCompleteBox>(window, "Smart model choice");
        fast.Text = smart.Text = reasoningModel;
        Pump(window);
        var reasoning = Named<ComboBox>(window, "Reasoning effort");
        Assert.True(reasoning.IsEnabled);
        reasoning.SelectedItem = reasoning.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, "high"));
        fast.Text = plainModel;
        Pump(window);
        Assert.True(reasoning.IsEnabled);
        Assert.Equal("", Assert.IsType<ComboBoxItem>(reasoning.SelectedItem).Tag);
        Assert.Contains("reset to Provider default", ToolTip.GetTip(reasoning)?.ToString(), StringComparison.Ordinal);
        Next(window); Next(window);
        Click(Named<Button>(window, "Validate AI connection"));
        await Until(window, () => Named<Button>(window, "Save connection").IsEnabled);
        Assert.Equal(new[] { plainModel, reasoningModel }, sent);
        Click(Named<Button>(window, "Save connection"));
        Pump(window);
        var saved = Assert.Single(new AIProfileStore(folder.Path).Load());
        Assert.True(string.IsNullOrEmpty(saved.ReasoningEffort));
        Assert.True(string.IsNullOrEmpty(saved.FastReasoningEffort));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Existing_distinct_model_reasoning_preferences_reset_to_default_when_edited_and_saved()
    {
        using var folder = new TempFolder();
        string fast = Guid.NewGuid().ToString("N"), smart = Guid.NewGuid().ToString("N");
        var profile = new AIConnectionProfile(Guid.NewGuid().ToString("N"), "Existing role preferences", "chat-completions",
            AIServices.Get("openai").Endpoint, smart, ServiceId: "openai")
        {
            FastModel = fast, FastReasoningEffort = "low", ReasoningEffort = "high",
            FastCapabilities = new(fast, true, true) { ReasoningOptions = ["low"] },
            SmartCapabilities = new(smart, true, true) { ReasoningOptions = ["high"] }
        };
        new AIProfileStore(folder.Path).Save([profile]);
        folder.Secrets[profile.Id] = "synthetic";
        var sent = new List<(string Model, string? Effort)>();
        using var client = new AIConnectionClient(new SyntheticTransport(async (request, token) =>
        {
            var body = JsonElement.Parse(await request.Content!.ReadAsStringAsync(token));
            sent.Add((body.GetProperty("model").GetString()!, body.TryGetProperty("reasoning_effort", out var effort) ? effort.GetString() : null));
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"choices":[{"message":{"content":"OK"}}]}""") };
        }));
        using var window = Open(folder, client);
        Named<ComboBox>(window, "Saved AI connections").SelectedIndex = 0;
        Pump(window);
        Next(window); Next(window);
        var reasoning = Named<ComboBox>(window, "Reasoning effort");
        Assert.True(reasoning.IsEnabled);
        Assert.Equal("Provider default", Assert.IsType<ComboBoxItem>(reasoning.SelectedItem).Content);
        Assert.Contains("reset to Provider default", ToolTip.GetTip(reasoning)?.ToString(), StringComparison.Ordinal);
        Next(window); Next(window);
        Click(Named<Button>(window, "Validate AI connection"));
        await Until(window, () => Named<Button>(window, "Save connection").IsEnabled);
        Assert.Equal(new[] { (fast, (string?)null), (smart, (string?)null) }, sent);
        Click(Named<Button>(window, "Save connection"));
        Pump(window);
        var saved = Assert.Single(new AIProfileStore(folder.Path).Load());
        Assert.Equal("", saved.FastReasoningEffort ?? "");
        Assert.Equal("", saved.ReasoningEffort ?? "");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Shared_reasoning_preference_reaches_both_models_and_survives_reload(bool manual, bool hasDefault)
    {
        using var folder = new TempFolder();
        string fast = Guid.NewGuid().ToString("N"), smart = Guid.NewGuid().ToString("N");
        string fastEffort = Guid.NewGuid().ToString("N"), smartEffort = Guid.NewGuid().ToString("N");
        string alternative = Guid.NewGuid().ToString("N");
        var sent = new List<(string Model, string Effort)>();
        object Entry(string model, string effort) => new
        {
            id = model,
            request_schema = new { required = new[] { "reasoning_effort" }, properties = new { reasoning_effort = new { @default = hasDefault ? (manual ? alternative : effort) : null, @enum = new[] { effort, alternative }, enumNames = new[] { "Individual setting", "Shared setting" } } } }
        };
        using var client = new AIConnectionClient(new SyntheticTransport(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get)
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { data = new[] { Entry(fast, fastEffort), Entry(smart, smartEffort) } })) };
            var body = JsonElement.Parse(await request.Content!.ReadAsStringAsync(token));
            sent.Add((body.GetProperty("model").GetString()!, body.GetProperty("reasoning_effort").GetString()!));
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"choices":[{"message":{"content":"OK"}}]}""") };
        }));
        using var window = Open(folder, client);
        Named<ComboBox>(window, "AI service preset").SelectedIndex = 0; Pump(window);
        Next(window);
        Named<TextBox>(window, "Connection name").Text = "Work";
        Named<TextBox>(window, "API key (saved only when you choose Save connection)").Text = "synthetic";
        Click(Named<Button>(window, "Validate key"));
        await Until(window, () => Named<Button>(window, "Next step").IsEnabled);
        Next(window);
        Named<TextBox>(window, "Fast model").Text = fast;
        Named<TextBox>(window, "Smart model").Text = smart; Pump(window);
        var reasoning = Named<ComboBox>(window, "Reasoning effort");
        Assert.True(reasoning.IsEnabled);
        Assert.Equal("Shared setting", reasoning.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, alternative)).Content);
        Assert.DoesNotContain(window.GetLogicalDescendants().OfType<ComboBox>(), control => AutomationProperties.GetName(control) == "Fast model reasoning effort");
        if (!hasDefault)
        {
            Click(Named<Button>(window, "Next step")); Pump(window);
            Assert.Contains("requires an explicit value", Named<TextBlock>(window, "AI model error").Text, StringComparison.Ordinal);
            Assert.Empty(sent);
        }
        if (manual)
        {
            reasoning.SelectedItem = reasoning.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, alternative));
        }
        Next(window); Next(window);
        Click(Named<Button>(window, "Validate AI connection"));
        await Until(window, () => Named<Button>(window, "Save connection").IsEnabled);
        Assert.Equal([(fast, manual ? alternative : fastEffort), (smart, manual ? alternative : smartEffort)], sent);
        Click(Named<Button>(window, "Save connection")); Pump(window);
        var saved = Assert.Single(new AIProfileStore(folder.Path).Load());
        Assert.Equal(manual ? alternative : "", saved.FastReasoningEffort ?? "");
        Assert.Equal(manual ? alternative : "", saved.ReasoningEffort ?? "");
        Assert.Equal(manual ? alternative : fastEffort, saved.FastCapabilities!.ResolveReasoning(saved.FastReasoningEffort));
        Assert.Equal(manual ? alternative : smartEffort, saved.SmartCapabilities!.ResolveReasoning(saved.ReasoningEffort));
        Assert.Equal(smart, saved.Model);
        Assert.Equal(fast, saved.FastModel);
        Assert.Contains(alternative, saved.FastCapabilities!.ReasoningOptions!);
        Assert.Contains(alternative, saved.SmartCapabilities!.ReasoningOptions!);
        Assert.Equal(saved, Assert.Single(new AIProfileStore(folder.Path).Load()));
        var changed = saved with { SmartCapabilities = saved.SmartCapabilities with { ReasoningOptions = [] },
            FastCapabilities = saved.FastCapabilities with { ReasoningOptions = [] } };
        var request = Tern.App.AIRequest.CurrentText("text");
        Assert.Throws<InvalidOperationException>(() => changed.Bind(request));
        var optional = changed with { FastCapabilities = changed.FastCapabilities with { RequiresReasoning = false },
            SmartCapabilities = changed.SmartCapabilities with { RequiresReasoning = false } };
        Assert.Null(optional.Bind(request).ReasoningEffort);
        window.Close();
        using var reopened = Open(folder, client);
        Named<ComboBox>(reopened, "Saved AI connections").SelectedIndex = 0;
        Pump(reopened);
        Next(reopened);
        Next(reopened);
        Assert.Contains(Named<ComboBox>(reopened, "Reasoning effort").Items.OfType<ComboBoxItem>(), item => Equals(item.Tag, alternative) && Equals(item.Content, "Shared setting"));
        Assert.Equal(2, sent.Count);
        reopened.Close();
    }

    [Fact]
    public void Older_file_with_fast_and_smart_models_keeps_the_smart_model_then_the_fast_model()
    {
        using var folder = new TempFolder();
        var store = new AIProfileStore(folder.Path);
        Directory.CreateDirectory(folder.Path);
        string Row(string name, string model, string? fast, string? smart) =>
            $$"""{"Id":"{{Guid.NewGuid():N}}","Name":"{{name}}","Provider":"ollama-chat","Endpoint":"http://localhost:11434/api/chat","Model":"{{model}}","FastModel":{{(fast is null ? "null" : "\"" + fast + "\"")}},"SmartModel":{{(smart is null ? "null" : "\"" + smart + "\"")}},"PartsAtOnce":3}""";
        File.WriteAllText(store.FilePath, "[" + string.Join(',', Row("Both", "fast-a", "fast-a", "smart-a"), Row("FastOnly", "fast-b", "fast-b", null), Row("Neither", "plain", null, null)) + "]");
        var loaded = store.Load();
        Assert.Equal("smart-a", loaded.Single(p => p.Name == "Both").Model);
        Assert.Equal("fast-b", loaded.Single(p => p.Name == "FastOnly").Model);
        Assert.Equal("plain", loaded.Single(p => p.Name == "Neither").Model);
        var rewritten = File.ReadAllText(store.FilePath);
        Assert.Equal("fast-a", loaded.Single(p => p.Name == "Both").FastModel); Assert.Equal("plain", loaded.Single(p => p.Name == "Neither").FastModel); Assert.DoesNotContain("SmartModel", rewritten); Assert.Equal(3, loaded.Single(p => p.Name == "Both").PartsAtOnce);
    }

    [Fact]
    public void Request_body_sends_an_effort_only_when_the_user_chose_one_whatever_the_model_is()
    {
        var endpoint = new Uri("https://service.example/v1/chat/completions");
        var adapter = AIProviders.Get("chat-completions");
        string Body(string model, string? effort)
        {
            var request = AIRequest.Create(AIPurpose.Writing, "Instructions", "Input") with { ReasoningEffort = effort };
            return adapter.CreateRequest(model, request, "system", AIWireOptions.For(request, endpoint, model, adapter));
        }
        foreach (var model in new[] { "any-model", "another/model:7b" })
        {
            using (var chosen = JsonDocument.Parse(Body(model, "high"))) Assert.Equal("high", chosen.RootElement.GetProperty("reasoning_effort").GetString());
            using (var automatic = JsonDocument.Parse(Body(model, null))) Assert.False(automatic.RootElement.TryGetProperty("reasoning_effort", out _));
            using (var future = JsonDocument.Parse(Body(model, "future-mode"))) Assert.Equal("future-mode", future.RootElement.GetProperty("reasoning_effort").GetString());
        }
    }
    private static AIConnectionsWindow Open(TempFolder folder, AIConnectionClient? client = null)
    {
        var window = new AIConnectionsWindow(folder.Path, new MemoryVault(folder.Secrets), connectionClient: client, confirmDiscard: _ => Task.FromResult(true));
        window.Show(); Pump(window);
        Named<ComboBox>(window, "AI service preset").SelectedIndex = OllamaIndex;
        Pump(window);
        return window;
    }

    private static void ToModels(AIConnectionsWindow window)
    {
        Next(window);
        var key = Named<TextBox>(window, "API key (saved only when you choose Save connection)");
        if (string.IsNullOrEmpty(key.Text)) key.Text = "sk-test-key";
        window.AssumeConnectedForTests(); Next(window);
    }
    private sealed class OkHandler : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{\"choices\":[{\"message\":{\"content\":\"OK\"}}]}") }); }
    private static void Next(Window window)
    {
        var start = Named<TextBlock>(window, "AI setup step").Text?.EndsWith("Start", StringComparison.Ordinal) == true;
        Click(Named<Button>(window, "Next step")); Pump(window);
        if (start && Named<TextBlock>(window, "AI setup step").Text?.EndsWith("Choose service", StringComparison.Ordinal) == true) { Click(Named<Button>(window, "Next step")); Pump(window); }
    }
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Pump(Window window) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    private static async Task Until(Window window, Func<bool> ready, Func<string>? diagnostic = null)
    {
        for (var attempt = 0; attempt < 200 && !ready(); attempt++)
        { Pump(window); await Task.Delay(10, TestContext.Current.CancellationToken); }
        Pump(window); Assert.True(ready(), "The synthetic request did not finish."
            + (diagnostic is null ? "" : " Status: " + diagnostic()));
    }
    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetLogicalDescendants().OfType<T>().Single(control => AutomationProperties.GetName(control) == name);

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tern-send-limit-" + Guid.NewGuid().ToString("N"));
        public Dictionary<string, string> Secrets { get; } = [];
        public TempFolder() => Directory.CreateDirectory(Path);
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
    }

    private sealed class MemoryVault(Dictionary<string, string>? values = null) : IAICredentialStore
    {
        private readonly Dictionary<string, string> _values = values ?? [];
        public string? Read(string profileId) => _values.GetValueOrDefault(profileId);
        public void Save(string profileId, string secret) => _values[profileId] = secret;
        public void Remove(string profileId) => _values.Remove(profileId);
    }

    private sealed class SyntheticTransport(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}

internal static class SendLimitTestExtensions
{
    /// <summary>The controls that share the field's own group, such as its message bar.</summary>
    public static IEnumerable<ILogical> GetLogicalSiblings(this Control control) =>
        ((ILogical)control).LogicalParent is { } parent ? parent.LogicalChildren : Enumerable.Empty<ILogical>();
}
