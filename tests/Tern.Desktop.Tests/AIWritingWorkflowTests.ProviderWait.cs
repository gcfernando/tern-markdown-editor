using System.Net;
using System.Net.Http.Headers;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Tern.Desktop.Services;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed partial class AIWritingWorkflowTests
{
    private static HttpResponseMessage RateLimited()
    {
        var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
        return response;
    }

    [Fact]
    public async Task Budget_uses_the_reply_reservation_accepted_by_the_selected_model()
    {
        using var folder = new ReviewFolder();
        var model = Guid.NewGuid().ToString("N");
        var caps = new AIModelCapabilities(model, true, true, new(null, 8000));
        var profile = new AIConnectionProfile(Guid.NewGuid().ToString("N"), "Test", "anthropic-messages",
            "https://service.example/v1/messages", model) { FastModel = model, FastCapabilities = caps, SmartCapabilities = caps };
        new AIProfileStore(folder.Path).Save([profile]);
        var service = new AIWorkspaceService(folder.Path, new CountingVault("synthetic"));
        service.Reload();
        var request = Tern.App.AIRequest.Create(Tern.App.AIPurpose.Writing, "Write", "Text");
        var fits = service.RequestBudget(profile.Id, streaming: false)!;
        Assert.False(fits(request));
        var sent = 0;
        using var client = new AIConnectionClient(new Handler((_, _) =>
        {
            var response = ++sent == 1
                ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"error":{"type":"invalid_request_error","message":"max_tokens: 16000 > 4096, which is the maximum allowed number of output tokens"}}""") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"content":[{"type":"text","text":"Answer"}]}""") };
            return Task.FromResult(response);
        }));
        await client.SendAsync(new Uri(profile.Endpoint), model, "synthetic", profile.Bind(request) with { Capacity = null },
            AIProviders.For(profile), TestContext.Current.CancellationToken);
        Assert.Equal(2, sent);
        Assert.True(fits(request));
    }

    [Fact]
    public void Budget_uses_the_wire_shape_learned_for_the_selected_account_and_workspace()
    {
        using var folder = new ReviewFolder();
        var credential = Guid.NewGuid().ToString("N");
        var model = Guid.NewGuid().ToString("N");
        var profile = new AIConnectionProfile(Guid.NewGuid().ToString("N"), "Test", "chat-completions",
            "https://service.example/v1/chat/completions", model) { FastModel = model, WorkspaceId = "workspace" };
        var request = Tern.App.AIRequest.Create(Tern.App.AIPurpose.Writing, "Write", "Text");
        var adapter = AIProviders.For(profile);
        var bound = profile.Bind(request);
        var wire = AIWireOptions.For(bound, new Uri(profile.Endpoint), model, adapter, credential, profile.WorkspaceId);
        var role = adapter.Preset.W("systemRole");
        int bytes = System.Text.Encoding.UTF8.GetByteCount(adapter.CreateRequest(model, bound, role, wire));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(adapter.CreateStreamingRequest(model, bound, role, wire)) > bytes);
        var caps = new AIModelCapabilities(model, true, true, new(bytes, null));
        new AIProfileStore(folder.Path).Save([profile with { FastCapabilities = caps, SmartCapabilities = caps }]);
        var vault = new CountingVault(credential);
        var service = new AIWorkspaceService(folder.Path, vault);
        service.Reload();
        var fits = service.RequestBudget(profile.Id, streaming: true)!;
        Assert.False(fits(request));
        wire.RememberStreamingRejection();
        Assert.True(fits(request));
        var reads = vault.Reads;
        Assert.True(fits(request));
        Assert.Equal(reads, vault.Reads);
    }

    [Fact]
    public async Task Provider_wait_is_tracked_per_connection_and_keeps_its_own_message()
    {
        using var folder = new ReviewFolder();
        new AIProfileStore(folder.Path).Save([
            new(FirstId, "Writing", "chat-completions", "https://example.test/v1/chat/completions", "model-one", DiscoveryEndpoint: "https://example.test/v1/models"),
            new(SecondId, "Research", "chat-completions", "https://example.test/v1/chat/completions", "model-two", DiscoveryEndpoint: "https://example.test/v1/models"),
        ]);
        var service = new AIWorkspaceService(folder.Path, new CountingVault(),
            () => new AIConnectionClient(new Handler((_, _) => Task.FromResult(RateLimited()))));
        service.Reload();
        Assert.False(service.IsWaitingToRetry(FirstId));

        await Assert.ThrowsAsync<AIServiceException>(() => service.SendAsync(FirstId, "Question", CancellationToken.None));

        Assert.True(service.IsWaitingToRetry(FirstId));
        Assert.False(service.IsWaitingToRetry(SecondId));
        Assert.StartsWith("Wait until", service.WritingValidationError(FirstId, "Question"));
        Assert.Null(service.WritingValidationError(SecondId, "Question"));

        int additionalRequests = 0;
        var reopened = new AIWorkspaceService(folder.Path, new CountingVault(), () =>
            new AIConnectionClient(new Handler((_, _) =>
            {
                Interlocked.Increment(ref additionalRequests);
                return Task.FromResult(RateLimited());
            })));
        reopened.Reload();
        Assert.True(reopened.IsWaitingToRetry(FirstId));
        Assert.False(reopened.IsWaitingToRetry(SecondId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reopened.SendAsync(FirstId, "Question", CancellationToken.None));
        Assert.Equal(0, additionalRequests);
        using var separate = new ReviewFolder();
        Assert.False(new AIWorkspaceService(separate.Path, new CountingVault()).IsWaitingToRetry(FirstId));
    }

    [Fact]
    public async Task Provider_wait_applies_to_another_profile_using_the_same_account_endpoint_workspace_and_model()
    {
        using var folder = new ReviewFolder();
        var first = new AIConnectionProfile(FirstId, "First", "chat-completions",
            "https://example.test/v1/chat/completions", "model-one") { WorkspaceId = "shared" };
        var second = first with { Id = SecondId, Name = "Second" };
        new AIProfileStore(folder.Path).Save([first, second]);
        int requests = 0;
        var service = new AIWorkspaceService(folder.Path, new CountingVault("shared-test-account"),
            () => new AIConnectionClient(new Handler((_, _) =>
            {
                Interlocked.Increment(ref requests);
                return Task.FromResult(RateLimited());
            })));
        service.Reload();
        await Assert.ThrowsAsync<AIServiceException>(() => service.SendAsync(FirstId, "Question", CancellationToken.None));
        Assert.StartsWith("Wait until", service.WritingValidationError(SecondId, "Question"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SendAsync(SecondId, "Question", CancellationToken.None));
        Assert.Equal(1, requests);
        new AIProfileStore(folder.Path).Save([first, second with { WorkspaceId = "another" }]);
        service.Reload();
        Assert.Null(service.WritingValidationError(SecondId, "Question"));
    }

    [Fact]
    public async Task Earlier_success_cannot_clear_a_rate_limit_or_allow_a_writing_request_before_retry_after()
    {
        using var folder = new ReviewFolder();
        new AIProfileStore(folder.Path).Save([new(FirstId, "Writer", "chat-completions",
            "https://service.test/v1/chat/completions", "model", DiscoveryEndpoint: "https://service.test/v1/models")]);
        int calls = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new AIWorkspaceService(folder.Path, new CountingVault(), () => new AIConnectionClient(new Handler(async (_, token) =>
        {
            if (Interlocked.Increment(ref calls) != 1) return RateLimited();
            started.TrySetResult();
            await finish.Task.WaitAsync(token);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"choices":[{"message":{"content":"OK"}}]}""") };
        })));
        service.Reload();
        var pending = service.SendAsync(FirstId, "First", TestContext.Current.CancellationToken);
        try
        {
            await started.Task.WaitAsync(TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<AIServiceException>(() => service.SendAsync(FirstId, "Second", TestContext.Current.CancellationToken));
        }
        finally { finish.TrySetResult(); }
        Assert.Equal("OK", await pending);
        Assert.True(service.IsWaitingToRetry(FirstId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SendWritingAsync(FirstId, "Third", () => true, TestContext.Current.CancellationToken));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void Validating_a_connection_reads_its_credential_once()
    {
        using var folder = new ReviewFolder();
        new AIProfileStore(folder.Path).Save([
            new(FirstId, "Writing", "chat-completions", "https://example.test/v1/chat/completions", "model-one", DiscoveryEndpoint: "https://example.test/v1/models"),
        ]);
        var vault = new CountingVault();
        var service = new AIWorkspaceService(folder.Path, vault);
        service.Reload();
        vault.Reads = 0;

        Assert.Null(service.WritingValidationError(FirstId, "Question"));

        Assert.Equal(1, vault.Reads);
    }

    [Fact]
    public void Preparing_note_text_uses_loaded_connections_and_guards_only_copilot()
    {
        using var folder = new ReviewFolder();
        var vault = new CountingVault();
        var store = new IntegrationProfileStore(folder.Path, vault);
        var copilot = Guid.NewGuid().ToString("N");
        var mcp = Guid.NewGuid().ToString("N");
        store.Save(new IntegrationProfile(copilot, "copilot", "Copilot", Path.Combine(folder.Path, "copilot.exe")), "");
        store.Save(new IntegrationProfile(mcp, "mcp", "Tools", "https://tools.example/mcp"), "");
        new AIProfileStore(folder.Path).Save([
            new(FirstId, "Writing", "chat-completions", "https://example.test/v1/chat/completions", "model-one", DiscoveryEndpoint: "https://example.test/v1/models"),
        ]);
        var service = new AIWorkspaceService(folder.Path, vault);
        service.Reload();
        var multilingual = "a@b \uff20 c\u2063d";
        foreach (var id in new[] { copilot, FirstId })
            Assert.Equal(multilingual, service.TextPolicyFor(id).Restore(service.PrepareNoteText(id, multilingual)));
        Assert.Equal(multilingual, service.TextPolicyFor(FirstId).Restore(multilingual));
        // Preparing text runs on the UI thread, so it must not need the saved file again.
        File.Delete(store.FilePath);

        Assert.Equal("ask a＠example.test", service.PrepareNoteText(copilot, "ask a@example.test"));
        Assert.Equal("ask a@example.test", service.PrepareNoteText(mcp, "ask a@example.test"));
        Assert.Equal("ask a@example.test", service.PrepareNoteText(FirstId, "ask a@example.test"));
    }

    [AvaloniaTheory]
    [InlineData("chat-completions", "/v1/chat/completions")]
    [InlineData("anthropic-messages", "/v1/messages")]
    [InlineData("ollama-chat", "/api/chat")]
    public async Task Writing_review_and_apply_use_the_selected_protocol_and_preserve_unicode(string protocol, string path)
    {
        var label = Guid.NewGuid().ToString("N");
        var model = "writer-" + label;
        var endpoint = "https://" + label + ".example.test" + path;
        var original = "Caf\u00e9 \u6771\u4eac \uff20 @ " + label;
        var proposed = original + " - reviewed";
        var requests = 0;
        using var fixture = new DesktopFixture(directory =>
        {
            new AIProfileStore(directory).Save([
                new(FirstId, "Other", "chat-completions", "https://other.example.test/v1/chat/completions", "other"),
                new(SecondId, "Selected", protocol, endpoint, model),
            ]);
            return new AIWorkspaceService(directory, new EmptyVault(), () => new AIConnectionClient(new Handler(async (request, token) =>
            {
                Assert.Equal(new Uri(endpoint), request.RequestUri);
                Assert.Equal(System.Net.Http.HttpMethod.Post, request.Method);
                using var body = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                Assert.Equal(model, body.RootElement.GetProperty("model").GetString());
                requests++;
                object result = protocol switch
                {
                    "chat-completions" => new { choices = new[] { new { message = new { content = proposed }, finish_reason = "stop" } } },
                    "anthropic-messages" => new { content = new[] { new { type = "text", text = proposed } }, stop_reason = "end_turn" },
                    _ => new { message = new { role = "assistant", content = proposed }, done = true, done_reason = "stop" },
                };
                return new System.Net.Http.HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent(System.Text.Json.JsonSerializer.Serialize(result),
                        System.Text.Encoding.UTF8, "application/json"),
                };
            })));
        });
        fixture.Window.AIWorkspace.Select(SecondId);
        var note = fixture.Shell.NewDocument(original);
        fixture.Window.ShowAIWritingPrompt(preferredScope: "Entire document");
        Pump(fixture.Window);
        var panel = fixture.Window.WritingPanel!;
        Find<ProseBox>(panel, "AI writing question").Text = "Preserve the text and mark it reviewed";
        var send = Find<Button>(panel, "Generate AI suggestion");
        await Until(() => send.IsEnabled);
        Click(send);
        var review = await WaitForReview(fixture);
        Assert.Equal(original, note.CurrentText);
        Assert.Equal(proposed, Find<TextBox>(review, "Proposed Markdown").Text);
        Click(ButtonNamed(review, "Apply changes"));
        Assert.Equal(proposed, note.CurrentText);
        Assert.Equal(1, requests);
    }

    private sealed class CountingVault(string? credential = null) : IAICredentialStore
    {
        public int Reads { get; set; }
        public void Save(string profileId, string secret) { }
        public string? Read(string profileId) { Reads++; return credential; }
        public void Remove(string profileId) { }
    }

    private sealed class ReviewFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tern-ai-review-" + Guid.NewGuid().ToString("N"));
        public ReviewFolder() => Directory.CreateDirectory(Path);
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true); }
    }
}
