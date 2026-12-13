using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Tern.Desktop.Services;

namespace Tern.Desktop.Tests;

/// <summary>Provider behavior that decides whether a large request was really read.</summary>
public sealed class AIProviderLimitTests
{
    private sealed class Stub(Func<string, int, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Bodies.Add(body);
            return reply(body, Bodies.Count);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Theory]
    [InlineData(100)]
    [InlineData(256_000)]
    public void Ollama_rejects_context_loss_and_uses_the_servers_context_unless_explicitly_configured(int characters)
    {
        var request = new string('x', characters);
        var adapter = AIProviders.Get("ollama-chat");
        using var json = JsonDocument.Parse(adapter.CreateRequest("model", request));
        Assert.False(json.RootElement.GetProperty("truncate").GetBoolean());
        Assert.False(json.RootElement.GetProperty("shift").GetBoolean());
        Assert.False(json.RootElement.TryGetProperty("options", out _));
        var configured = Tern.App.AI.AIConfig.CloneProtocol(adapter.Preset);
        configured.ContextFloor = configured.ContextMaximum = characters;
        using var fixedRequest = JsonDocument.Parse(AIProviders.Create(configured).CreateRequest("model", request));
        Assert.Equal(characters, fixedRequest.RootElement.GetProperty("options").GetProperty("num_ctx").GetInt32());
    }

    [Fact]
    public async Task Published_context_blocks_oversized_input_before_transport_when_output_reservation_is_unknown()
    {
        var adapter = AIProviders.Get("ollama-chat");
        var request = Tern.App.AIRequest.CurrentText(new string('x', 2048)) with { Capacity = new(null, 1024) };
        Assert.Null(adapter.RequestedOutputTokens(request));
        var stub = new Stub((_, _) => throw new InvalidOperationException("Unexpected network request"));
        using var client = new AIConnectionClient(stub);
        await Assert.ThrowsAsync<AIModelBudgetException>(() => client.SendAsync(new Uri("http://localhost:11434/api/chat"),
            Guid.NewGuid().ToString("N"), "", request, adapter, TestContext.Current.CancellationToken));
        Assert.Empty(stub.Bodies);
    }

    [Fact]
    public void Local_context_respects_the_configured_range_and_each_selected_models_capacity()
    {
        var settings = Tern.App.AI.AIConfig.CloneProtocol(AIProviders.Get("ollama-chat").Preset);
        settings.ContextFloor = 701;
        settings.ContextMaximum = 6801;
        settings.ContextHeadroomTokens = 199;
        var adapter = AIProviders.Create(settings);
        var request = Tern.App.AIRequest.CurrentText(new string('x', 10000)) with { Capacity = new(null, 3007) };
        using var smaller = JsonDocument.Parse(adapter.CreateRequest(Guid.NewGuid().ToString("N"), request));
        Assert.Equal(3007, smaller.RootElement.GetProperty("options").GetProperty("num_ctx").GetInt32());
        using var larger = JsonDocument.Parse(adapter.CreateRequest(Guid.NewGuid().ToString("N"), request with { Capacity = new(null, 9001) }));
        Assert.Equal(6801, larger.RootElement.GetProperty("options").GetProperty("num_ctx").GetInt32());
        Assert.Throws<InvalidOperationException>(() => adapter.CreateRequest("opaque", request with { Capacity = new(null, 511) }));
    }

    [Theory]
    [InlineData(4096)]
    [InlineData(60000)]
    [InlineData(3)]
    public async Task Evaluated_token_counts_do_not_prove_truncation(int count)
    {
        string reply = JsonSerializer.Serialize(new { message = new { content = "Done" }, prompt_eval_count = count });
        using var client = new AIConnectionClient(new Stub((_, _) => Json(HttpStatusCode.OK, reply)));
        var answer = await client.SendAsync(new Uri("http://localhost:11434/api/chat"), "model", "", new string('x', 200_000),
            AIProviders.Get("ollama-chat"), TestContext.Current.CancellationToken);
        Assert.Equal("Done", answer);
    }

    [Fact]
    public async Task A_local_model_rejecting_the_rendered_prompt_is_a_size_rejection()
    {
        using var client = new AIConnectionClient(new Stub((_, _) => Json(HttpStatusCode.BadRequest, """{"error":"input is too long"}""")));
        var error = await Assert.ThrowsAsync<AIServiceException>(() => client.SendAsync(new Uri("http://localhost:11434/api/chat"),
            "model", "", new string('x', 200_000), AIProviders.Get("ollama-chat"), TestContext.Current.CancellationToken));
        Assert.True(AIWorkspaceService.IsSizeRejection(error));
    }

    [Fact]
    public async Task An_older_Claude_model_is_retried_with_its_own_reply_cap_and_not_treated_as_too_much_text()
    {
        var model = "older-model-" + Guid.NewGuid().ToString("N");
        var stub = new Stub((body, _) => body.Contains("\"max_tokens\":16000", StringComparison.Ordinal)
            ? Json(HttpStatusCode.BadRequest, """{"type":"error","error":{"type":"invalid_request_error","message":"max_tokens: 16000 > 4096, which is the maximum allowed number of output tokens"}}""")
            : Json(HttpStatusCode.OK, """{"content":[{"type":"text","text":"Answer"}]}"""));
        using var client = new AIConnectionClient(stub);
        var provider = AIProviders.Get("anthropic-messages");
        var endpoint = new Uri("https://api.anthropic.test/v1/messages");

        Assert.Equal("Answer", await client.SendAsync(endpoint, model, "key", "Question", provider, CancellationToken.None));
        Assert.Equal(2, stub.Bodies.Count);
        Assert.Contains("\"max_tokens\":4096", stub.Bodies[1]);
        Assert.Equal("Answer", await client.SendAsync(endpoint, model, "key", "Question", provider, CancellationToken.None));
        Assert.Equal(3, stub.Bodies.Count); // The cap is remembered, so later requests do not fail first.
    }

    [Fact]
    public void Claude_cap_hints_are_bounded_and_keep_recently_used_models()
    {
        var cache = new ReplyLimitCache();
        for (var i = 0; i < ReplyLimitCache.Capacity; i++)
            cache.Remember($"https://synthetic-{i}.example/model", 4096);
        Assert.True(cache.TryGetValue("https://synthetic-0.example/model", out var known));
        Assert.Equal(4096, known);
        cache.Remember("https://synthetic-new.example/model", 2048);
        Assert.True(cache.TryGetValue("https://synthetic-0.example/model", out _));
        Assert.False(cache.TryGetValue("https://synthetic-1.example/model", out _));
        Parallel.For(0, 10_000, i =>
        {
            var key = $"https://synthetic-{i}.example/model";
            cache.Remember(key, 1024 + i);
            cache.TryGetValue(key, out _);
        });
        Assert.Equal(ReplyLimitCache.Capacity, cache.Count);
    }

    [Theory]
    [InlineData(400, """{"error":{"code":"context_length_exceeded","message":"This model's maximum context length is 8192 tokens"}}""", true)]
    [InlineData(400, """{"error":{"message":"This model's maximum context length is 65536 tokens"}}""", true)]
    [InlineData(400, """{"type":"error","error":{"type":"invalid_request_error","message":"prompt is too long: 210000 tokens > 200000 maximum"}}""", true)]
    [InlineData(413, """{"error":{"type":"request_too_large","message":"Request exceeds the maximum size"}}""", true)]
    [InlineData(429, """{"error":{"code":"rate_limit_exceeded","message":"Request too large for gpt on tokens per min"}}""", true)]
    [InlineData(429, """{"error":{"code":"rate_limit_exceeded","message":"Rate limit reached"}}""", false)]
    [InlineData(400, """{"error":{"message":"max_tokens: 16000 > 4096"}}""", false)]
    [InlineData(400, """{"error":{"message":"The model name is too long"}}""", false)]
    [InlineData(404, """{"error":{"code":"model_not_found","message":"too large"}}""", false)]
    [InlineData(402, """{"error":{"message":"Insufficient balance"}}""", false)]
    public void Only_real_size_errors_make_explore_use_smaller_parts(int status, string body, bool expected) =>
        Assert.Equal(expected, AIWorkspaceService.IsSizeRejection(AIServiceException.From(status, body, "secret")));

    [Theory]
    [InlineData("HTTP 413 Payload Too Large", true)]
    [InlineData("status code: 413", true)]
    [InlineData("prompt is too long", true)]
    [InlineData("at run (index.js:413:12)", false)]
    public void Copilot_size_errors_ignore_stack_line_numbers(string diagnostics, bool expected) =>
        Assert.Equal(expected, CopilotTextClient.IsTooMuchText(diagnostics));

    [Fact]
    public void Accented_text_is_not_inflated_by_the_write_request()
    {
        var text = string.Concat(Enumerable.Repeat("é", 50_000));
        Assert.InRange(AIWorkspaceService.WritingMessage("Improve", text).Length, 50_000, 51_000);
    }

    [Fact]
    public void Size_messages_use_the_right_levels()
    {
        Assert.Equal(Tern.Desktop.Views.MessageTone.Error, Tern.Desktop.Views.MessageTones.Classify(AIServiceException.TooMuchTextMessage));
        Assert.Equal(Tern.Desktop.Views.MessageTone.Warning, Tern.Desktop.Views.MessageTones.Classify(AIWorkspaceService.TooMuchText(120_000, "Server A", 100_000)));
    }

    [Fact]
    public async Task A_long_prompt_cannot_deadlock_when_the_cli_writes_output_first()
    {
        var shell = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        Assert.True(File.Exists(shell));
        // Writes more than a pipe buffer before reading any input, then reads it all.
        var script = Path.Combine(Path.GetTempPath(), "tern-pipe-" + Guid.NewGuid().ToString("N") + ".cmd");
        await File.WriteAllTextAsync(script, "@echo off\r\nfor /L %%i in (1,1,2500) do echo early output line that fills the pipe buffer quickly\r\nmore > nul\r\necho finished\r\n", cancellationToken: TestContext.Current.CancellationToken);
        try
        {
            var start = new ProcessStartInfo(shell) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("/d"); start.ArgumentList.Add("/c"); start.ArgumentList.Add(script);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var result = await CopilotTextClient.RunProcessAsync(start, string.Concat(Enumerable.Repeat("A line of note text.\n", 12_000)), deadline.Token);
            Assert.Equal(0, result.ExitCode);
            Assert.Contains("finished", result.Output);
        }
        finally { File.Delete(script); }
    }
}
