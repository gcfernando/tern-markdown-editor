using System.Text.Json;
using Tern.App.AI;
using Tern.Desktop.Services;
using Xunit;

namespace Tern.Desktop.Tests;

public sealed class AIConnectionSettingsTests
{
    [Fact]
    public async Task Writing_sends_the_saved_model_prompt_and_reply_cap_to_the_selected_endpoint()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var protocol = AIConfig.CloneProtocol(AIConfig.Current.Protocols.Values.First(p => p.WireKind == AIWireKind.ChatCompletions));
        protocol.ReplyTokenCap = 4321;
        var profile = new AIConnectionProfile(Guid.NewGuid().ToString("N"), "Local", protocol.Id,
            "http://localhost:9000/v1/chat/completions", "my-model", ServiceId: AIConfig.Current.Providers.First(p => p.Custom).Id)
        { Settings = protocol };
        var store = new AIProfileStore(directory);
        store.Save([profile]);
        var handler = new CaptureRequest();
        var service = new AIWorkspaceService(directory, new EmptyVault(), () => new AIConnectionClient(handler));
        try
        {
            service.Reload();
            service.Select(profile.Id);
            var prompt = AIWorkspaceService.WritingRequest("Edit", "My draft");
            Assert.Equal("OK", await service.SendWritingAsync(profile.Id, prompt, () => true, CancellationToken.None));
            Assert.Equal(profile.Endpoint, handler.Endpoint);
            using var json = JsonDocument.Parse(handler.Body);
            var body = json.RootElement;
            Assert.Equal(profile.Model, body.GetProperty(protocol.W("modelField")).GetString());
            Assert.Equal(4321, body.GetProperty(protocol.W("maxCompletionTokensSetting")).GetInt32());
            Assert.Contains(AIConfig.Prompt("writing.editLead"), body.GetProperty(protocol.W("messagesField"))[0].GetProperty(protocol.W("contentField")).GetString());
            var checkedConnection = service.Summary(Assert.Single(service.Connections));
            Assert.Equal(AIConfig.Message("check.modelGenerated"), checkedConnection.State);
            Assert.NotNull(checkedConnection.TestedAt);
            service.Reload();
            Assert.Equal(checkedConnection, service.Summary(Assert.Single(service.Connections)));
            // This changes request behavior while leaving the displayed destination and model identical.
            store.Save([profile with { PartsAtOnce = profile.PartsAtOnce is null ? 1 : null }]);
            service.Reload();
            var afterEdit = service.Summary(Assert.Single(service.Connections));
            Assert.Equal(AIConfig.Message("ui.notChecked"), afterEdit.State);
            Assert.Null(afterEdit.TestedAt);
        }
        finally { service.Select(null); Directory.Delete(directory, true); }
    }

    private sealed class EmptyVault : IAICredentialStore
    {
        public string? Read(string id) => null;
        public void Save(string id, string secret) => throw new NotSupportedException();
        public void Remove(string id) => throw new NotSupportedException();
    }

    private sealed class CaptureRequest : System.Net.Http.HttpMessageHandler
    {
        internal string? Endpoint { get; private set; }
        internal string Body { get; private set; } = "";
        protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken token)
        {
            Endpoint = request.RequestUri?.AbsoluteUri;
            Body = await request.Content!.ReadAsStringAsync(token);
            return new(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent("""{"choices":[{"message":{"content":"OK"}}]}""") };
        }
    }

    [Fact]
    public void Switching_saved_connections_preserves_feature_instructions_and_replaces_limit_overrides()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var store = new AIProfileStore(directory);
        var first = new AIConnectionProfile(Guid.NewGuid().ToString("N"), "First", "ollama-chat", "http://localhost:11434/api/chat", "one");
        var second = first with { Id = Guid.NewGuid().ToString("N"), Name = "Second", Model = "two" };
        var protocol = Tern.App.AI.AIConfig.CloneProtocol(first.Protocol);
        protocol.Limits["knowledge.fitRounds"] = 7;
        first = first with { Settings = protocol };
        store.Save([first, second]);
        var workspace = new AIWorkspaceService(directory);
        try
        {
            workspace.Reload();
            workspace.Select(first.Id);
            Assert.True(store.Load()[0].Matches(store.Load()[0]));
            Assert.Equal(7, Tern.App.AI.AIConfig.Limit("knowledge.fitRounds"));
            var instructions = Tern.App.Knowledge.KnowledgeConversation.MeaningRequest("subject").Instructions;
            var expected = AIConfig.Prompt("search.meaning",
                ("terms", AIConfig.Limit("knowledge.termCount").ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("suggestions", AIConfig.Limit("knowledge.suggestionCount").ToString(System.Globalization.CultureInfo.InvariantCulture)));
            Assert.Contains(expected, instructions);
            Assert.DoesNotContain("{terms}", instructions);
            Assert.DoesNotContain("{suggestions}", instructions);
            workspace.Select(second.Id);
            Assert.Equal(4, Tern.App.AI.AIConfig.Limit("knowledge.fitRounds"));
            Assert.Equal(instructions, Tern.App.Knowledge.KnowledgeConversation.MeaningRequest("subject").Instructions);
        }
        finally { workspace.Select(null); Directory.Delete(directory, true); }
    }

    [Fact]
    public void A_saved_connection_without_settings_is_filled_from_its_template_on_load()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "ai-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new AIProfileStore(directory);
            store.Save([new AIConnectionProfile(Guid.NewGuid().ToString("N"), "Local", "ollama-chat", "http://localhost:11434/api/chat", "m")]);
            var loaded = Assert.Single(store.Load());
            Assert.NotNull(loaded.Settings);
            Assert.Equal("ollama-chat", loaded.Settings!.Id);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public void The_connections_own_reply_cap_is_what_the_request_uses()
    {
        var preset = AIConfig.CloneProtocol(AIConfig.Current.Protocol("anthropic-messages"));
        preset.ReplyTokenCap = 1234;
        using var body = JsonDocument.Parse(AIProviders.Create(preset).CreateRequest("any-model", "hello"));
        Assert.Contains("1234", body.RootElement.GetRawText());
    }
}
