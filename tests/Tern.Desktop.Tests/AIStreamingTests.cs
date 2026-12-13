using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Tern.App;
using Tern.Desktop.Services;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed class AIStreamingTests(ITestOutputHelper output)
{
    private static readonly Uri Endpoint = new("http://localhost:11434/api/chat");
    private static readonly AIRequest Request = AIRequest.Create(AIPurpose.Writing, "Return only the requested text.", "Reviewed input");

    [Theory]
    [InlineData("chat-completions", "text/event-stream")]
    [InlineData("anthropic-messages", "text/event-stream")]
    [InlineData("ollama-chat", "application/x-ndjson")]
    public async Task Fragmented_multibyte_provider_streams_complete_in_order(string provider, string mediaType)
    {
        var wire = provider switch
        {
            "chat-completions" => """
                data: {"choices":[{"index":0,"delta":{"content":"Café "},"finish_reason":null}]}

                data: {"choices":[{"index":0,"delta":{"content":"😀"},"finish_reason":null}]}

                data: {"choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}

                data: [DONE]


                """,
            "anthropic-messages" => """
                event: message_start
                data: {"type":"message_start","message":{"content":[]}}

                event: content_block_start
                data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}

                data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Café "}}

                data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"😀"}}

                data: {"type":"content_block_stop","index":0}

                data: {"type":"message_delta","delta":{"stop_reason":"end_turn"}}

                data: {"type":"message_stop"}


                """,
            _ => """
                {"message":{"role":"assistant","content":"Café "},"done":false}
                {"message":{"role":"assistant","content":"😀"},"done":false}
                {"message":{"role":"assistant","content":""},"done":true,"done_reason":"stop"}

                """
        };
        var progress = new Collector();
        using var client = Client(async (http, token) =>
        {
            using var body = JsonDocument.Parse(await http.Content!.ReadAsStringAsync(token));
            Assert.True(body.RootElement.GetProperty("stream").GetBoolean());
            Assert.Equal(mediaType, http.Headers.Accept.First().MediaType);
            Assert.Contains(http.Headers.Accept, value => value.MediaType == "application/json" && value.Quality == 0.9);
            AIWire.AssertIndependent(body.RootElement, Request);
            var response = Response(wire, mediaType, fragmentSize: 1);
            response.Content.Headers.ContentType!.CharSet = "utf-8";
            return response;
        });

        var answer = await client.SendStreamingAsync(Endpoint, "model", "key", Request, AIProviders.Get(provider), progress, TestContext.Current.CancellationToken);
        Assert.Equal("Café 😀", answer);
        Assert.Equal(answer, string.Concat(progress.Deltas));
    }

    [Fact]
    public void Missing_usage_is_distinct_from_reported_zero_in_plain_and_streamed_responses()
    {
        using var start = JsonDocument.Parse("""{"usage":{"input_tokens":0}}""");
        using var end = JsonDocument.Parse("""{"usage":{"input_tokens":"unknown","output_tokens":5}}""");
        var first = AIUsage.Read(start.RootElement);
        Assert.True(first.IsKnown);
        Assert.True(first.InputReported);
        Assert.False(first.OutputReported);
        Assert.DoesNotContain("0 output", first.Describe(), StringComparison.OrdinalIgnoreCase);
        var last = AIUsage.Read(end.RootElement);
        Assert.False(last.InputReported);
        Assert.True(last.OutputReported);
        var sink = new AIUsageSink();
        Assert.False(sink.Total.IsKnown);
        sink.Add(first);
        sink.Add(last);
        Assert.Equal(new AIUsage(0, 5), sink.Total);
    }

    [Fact]
    public async Task Streamed_and_plain_replies_report_token_usage_without_changing_the_text()
    {
        const string wire = "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"Hi\"},\"finish_reason\":\"stop\"}]}\n\n"
            + "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":1234,\"completion_tokens\":567}}\n\ndata: [DONE]\n\n";
        var seen = new List<AIUsage>();
        void Observe(AIUsage usage) { lock (seen) seen.Add(usage); }
        AIUsage.Observed += Observe;
        try
        {
            using var client = Client((_, _) => Task.FromResult(Response(wire, "text/event-stream")));
            var answer = await client.SendStreamingAsync(Endpoint, "model", "", Request, AIProviders.Get("chat-completions"), new Collector(), TestContext.Current.CancellationToken);
            Assert.Equal("Hi", answer);
            using var plain = JsonDocument.Parse("""{"message":{"content":"x"},"prompt_eval_count":21,"eval_count":9}""");
            Assert.Equal(new AIUsage(21, 9), AIUsage.Read(plain.RootElement));
            using var claude = JsonDocument.Parse("""{"usage":{"input_tokens":30,"output_tokens":4}}""");
            Assert.Equal(new AIUsage(30, 4), AIUsage.Read(claude.RootElement));
            lock (seen) Assert.Contains(new AIUsage(1234, 567), seen);
        }
        finally { AIUsage.Observed -= Observe; }
    }

    [Theory]
    [InlineData("{\"a\":1}", true)]
    [InlineData("```json\n{\"a\":[1,2]}\n```", true)]
    [InlineData("[{\"a\":1}]", true)]
    [InlineData("Sure! Here you go: {\"a\":", false)]
    [InlineData("plain words", false)]
    [InlineData("", false)]
    public void Invalid_json_is_detected_so_it_can_be_retried_once(string reply, bool valid) =>
        Assert.Equal(valid, AIWorkspaceService.LooksLikeJson(reply));

    [Fact]
    public async Task First_output_arrives_before_the_stream_completes()
    {
        const string first = "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"First\"},\"finish_reason\":null}]}\n\n";
        const string last = "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\" result\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var collector = new Collector(delta => seen.TrySetResult(delta));
        using var client = Client((_, _) => Task.FromResult(Response(new GatedStream(first, last, release.Task), "text/event-stream")));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var pending = client.SendStreamingAsync(Endpoint, "model", "", Request, AIProviders.Get("chat-completions"), collector, TestContext.Current.CancellationToken);
        Assert.Equal("First", await seen.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        var firstOutput = watch.Elapsed;
        Assert.False(pending.IsCompleted);
        await Task.Delay(120, TestContext.Current.CancellationToken);
        release.SetResult();
        Assert.Equal("First result", await pending);
        Assert.True(watch.Elapsed > firstOutput);
        Assert.Equal("First result", string.Concat(collector.Deltas));
        output.WriteLine($"Synthetic first useful output: {firstOutput.TotalMilliseconds:F1} ms; total completion: {watch.Elapsed.TotalMilliseconds:F1} ms (includes 120 ms held stream).");
    }

    [Theory]
    [InlineData("chat-completions", "text/event-stream", "data: {\"choices\":[{\"delta\":{\"content\":\"partial\"},\"finish_reason\":null}]}\n\n")]
    [InlineData("anthropic-messages", "text/event-stream", "data: {\"type\":\"message_start\"}\n\ndata: {\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"partial\"}}\n\n")]
    [InlineData("ollama-chat", "application/x-ndjson", "{\"message\":{\"content\":\"partial\"},\"done\":false}\n")]
    public async Task Missing_completion_is_an_error_and_never_replays_the_request(string provider, string mediaType, string wire)
    {
        var calls = 0;
        var progress = new Collector();
        using var client = Client((_, _) => { calls++; return Task.FromResult(Response(wire, mediaType)); });
        await Assert.ThrowsAsync<AIStreamInterruptedException>(() =>
            client.SendStreamingAsync(Endpoint, "model", "", Request, AIProviders.Get(provider), progress, TestContext.Current.CancellationToken));
        Assert.Equal("partial", string.Concat(progress.Deltas));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("data: {\"choices\":[{\"delta\":{\"content\":\"partial\"},\"finish_reason\":\"length\"}]}\n\n", true)]
    [InlineData("data: {\"choices\":[{\"delta\":{\"content\":\"partial\"},\"finish_reason\":\"stop\"}]}\n\n", false)]
    [InlineData("data: {\"choices\":[{\"delta\":{\"content\":\"partial\"},\"finish_reason\":null}]}\n\ndata: [DONE]\n\n", false)]
    public async Task Truncated_chat_streams_never_return_a_completed_answer(string wire, bool confirmedOutputLimit)
    {
        using var client = Client((_, _) => Task.FromResult(Response(wire, "text/event-stream")));
        var pending = client.SendStreamingAsync(Endpoint, "model", "", Request, AIProviders.Get("chat-completions"), new Collector(), TestContext.Current.CancellationToken);
        if (confirmedOutputLimit) await Assert.ThrowsAsync<AIReplyIncompleteException>(() => pending);
        else await Assert.ThrowsAsync<AIStreamInterruptedException>(() => pending);
    }

    [Fact]
    public async Task Stream_error_after_partial_text_is_sanitized_and_not_replayed()
    {
        const string wire = """
            data: {"choices":[{"delta":{"content":"partial"},"finish_reason":null}]}

            data: {"error":{"message":"secret-key and private diagnostics"}}


            """;
        var calls = 0;
        var progress = new Collector();
        using var client = Client((_, _) => { calls++; return Task.FromResult(Response(wire, "text/event-stream")); });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.SendStreamingAsync(Endpoint, "model", "secret-key", Request, AIProviders.Get("chat-completions"), progress, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("secret-key", error.Message);
        Assert.DoesNotContain("private diagnostics", error.Message);
        Assert.Equal("partial", string.Concat(progress.Deltas));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Cancel_after_partial_output_does_not_replay_or_return_a_reply()
    {
        const string first = "data: {\"choices\":[{\"delta\":{\"content\":\"partial\"},\"finish_reason\":null}]}\n\n";
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var client = Client((_, _) => { calls++; return Task.FromResult(Response(new GatedStream(first, "", release.Task), "text/event-stream")); });
        var pending = client.SendStreamingAsync(Endpoint, "model", "", Request, AIProviders.Get("chat-completions"),
            new Collector(_ => seen.TrySetResult()), cancel.Token);
        await seen.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Timeout_after_partial_output_is_reported_without_replaying()
    {
        const string first = "data: {\"choices\":[{\"delta\":{\"content\":\"partial\"},\"finish_reason\":null}]}\n\n";
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var progress = new Collector();
        using var client = Client((_, _) => { calls++; return Task.FromResult(Response(new GatedStream(first, "", release.Task), "text/event-stream")); });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.SendStreamingAsync(Endpoint, "model", "", Request, AIProviders.Get("chat-completions"), progress,
                TestContext.Current.CancellationToken, timeoutSeconds: 1));
        Assert.Contains("timed out", error.Message);
        Assert.Equal("partial", string.Concat(progress.Deltas));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Invalid_utf8_after_partial_output_fails_without_exposing_provider_bytes_or_replaying()
    {
        const string first = "data: {\"choices\":[{\"delta\":{\"content\":\"partial\"},\"finish_reason\":null}]}\n\n";
        var bytes = Encoding.UTF8.GetBytes(first).Concat(new byte[] { 0xff }).ToArray();
        var calls = 0;
        var progress = new Collector();
        using var client = Client((_, _) =>
        {
            calls++;
            return Task.FromResult(Response(new FragmentedStream(bytes, 1), "text/event-stream"));
        });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.SendStreamingAsync(Endpoint, "model", "", Request, AIProviders.Get("chat-completions"), progress, TestContext.Current.CancellationToken));
        Assert.Contains("incomplete", error.Message);
        Assert.Equal("partial", string.Concat(progress.Deltas));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("anthropic-messages", "text/event-stream", "data: {\"type\":\"message_start\"}\n\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"max_tokens\"}}\n\n")]
    [InlineData("ollama-chat", "application/x-ndjson", "{\"message\":{\"content\":\"partial\"},\"done\":true,\"done_reason\":\"length\"}\n")]
    public async Task Provider_output_limit_cannot_be_returned_as_a_complete_answer(string provider, string mediaType, string wire)
    {
        using var client = Client((_, _) => Task.FromResult(Response(wire, mediaType)));
        await Assert.ThrowsAsync<AIReplyIncompleteException>(() =>
            client.SendStreamingAsync(Endpoint, "model", "", Request, AIProviders.Get(provider), new Collector(), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("chat-completions", "text/event-stream", "data: {\"choices\":[{\"delta\":{\"content\":\"partial\"},\"finish_reason\":\"content_filter\"}]}\n\n")]
    [InlineData("anthropic-messages", "text/event-stream", "data: {\"type\":\"message_start\"}\n\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"}}\n\n")]
    [InlineData("ollama-chat", "application/x-ndjson", "{\"message\":{\"content\":\"partial\"},\"done\":true,\"done_reason\":\"unsupported\"}\n")]
    public async Task Unsupported_provider_outcomes_are_not_classified_as_retryable_output_limits(string provider, string mediaType, string wire)
    {
        var calls = 0;
        using var client = Client((_, _) => { calls++; return Task.FromResult(Response(wire, mediaType)); });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.SendStreamingAsync(Endpoint, "model", "", Request, AIProviders.Get(provider), new Collector(), TestContext.Current.CancellationToken));
        Assert.IsNotType<AIReplyIncompleteException>(error);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("chat-completions", "text/event-stream", "data: {\"choices\":[{\"delta\":{\"content\":\"partial\"},\"finish_reason\":\"stop\"}]}\n\ndata: {\"choices\":[],\"usage\":{\"prompt_tokens\":4096}}\n\ndata: [DONE]\n\n")]
    [InlineData("ollama-chat", "application/x-ndjson", "{\"message\":{\"content\":\"partial\"},\"done\":true,\"done_reason\":\"stop\",\"prompt_eval_count\":4096}\n")]
    public async Task Successful_streams_with_cached_or_compressed_input_are_preserved(string provider, string mediaType, string wire)
    {
        var request = AIRequest.CurrentText(new string('x', 200_000));
        using var client = Client((_, _) => Task.FromResult(Response(wire, mediaType)));
        var answer = await client.SendStreamingAsync(Endpoint, "model", "", request, AIProviders.Get(provider),
            new Collector(), TestContext.Current.CancellationToken);
        Assert.Equal("partial", answer);
    }

    [Fact]
    public async Task Adapter_without_streaming_support_uses_one_complete_request()
    {
        var calls = 0;
        using var client = Client(async (http, token) =>
        {
            calls++;
            using var body = JsonDocument.Parse(await http.Content!.ReadAsStringAsync(token));
            Assert.False(body.RootElement.GetProperty("stream").GetBoolean());
            Assert.Equal("application/json", http.Headers.Accept.Single().MediaType);
            return new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("""{"text":"Complete"}""", Encoding.UTF8, "application/json") };
        });
        var progress = new Collector();
        var result = await client.SendStreamingAsync(Endpoint, "model", "", Request, new CompleteOnlyAdapter(), progress, TestContext.Current.CancellationToken);
        Assert.Equal("Complete", result);
        Assert.Empty(progress.Deltas);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Oversized_stream_is_rejected_without_replay()
    {
        var wire = "data: {\"choices\":[{\"delta\":{\"content\":\"" + new string('x', 1_048_600) + "\"}}]}\n\n";
        var calls = 0;
        using var client = Client((_, _) => { calls++; return Task.FromResult(Response(wire, "text/event-stream")); });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.SendStreamingAsync(Endpoint, "model", "", Request, AIProviders.Get("chat-completions"), new Collector(), TestContext.Current.CancellationToken));
        Assert.Contains("1 MiB", error.Message);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Complete_json_response_is_accepted_without_a_second_request()
    {
        var calls = 0;
        using var client = Client((_, _) =>
        {
            calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("""{"choices":[{"message":{"content":"Complete"}}]}""", Encoding.UTF8, "application/json") });
        });
        var progress = new Collector();
        Assert.Equal("Complete", await client.SendStreamingAsync(Endpoint, "model", "", Request, AIProviders.Get("chat-completions"), progress, TestContext.Current.CancellationToken));
        Assert.Empty(progress.Deltas);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_a_specific_stream_parameter_rejection_allows_a_nonstreaming_retry(bool explicitRejection)
    {
        var calls = 0;
        using var client = Client(async (http, token) =>
        {
            calls++;
            using var payload = JsonDocument.Parse(await http.Content!.ReadAsStringAsync(token));
            Assert.Equal(calls == 1, payload.RootElement.GetProperty("stream").GetBoolean());
            if (calls == 1)
            {
                var parameter = explicitRejection ? "stream" : "model";
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                { Content = new StringContent("{\"error\":{\"code\":\"unsupported_parameter\",\"param\":\"" + parameter + "\",\"message\":\"Parameter not supported\"}}") };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("""{"choices":[{"message":{"content":"Complete"}}]}""", Encoding.UTF8, "application/json") };
        });
        var pending = client.SendStreamingAsync(Endpoint, "model", "", Request, AIProviders.Get("chat-completions"), new Collector(), TestContext.Current.CancellationToken);
        if (explicitRejection) Assert.Equal("Complete", await pending);
        else await Assert.ThrowsAsync<AIServiceException>(() => pending);
        Assert.Equal(explicitRejection ? 2 : 1, calls);
    }

    private static AIConnectionClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) => new(new Handler(send));
    private static HttpResponseMessage Response(string text, string mediaType, int fragmentSize = 4096) =>
        Response(new FragmentedStream(Encoding.UTF8.GetBytes(text), fragmentSize), mediaType);
    private static HttpResponseMessage Response(Stream input, string mediaType)
    {
        var content = new StreamContent(input);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private sealed class Collector(Action<string>? onReport = null) : IProgress<string>
    {
        public List<string> Deltas { get; } = [];
        public void Report(string value) { Deltas.Add(value); onReport?.Invoke(value); }
    }

    private sealed class CompleteOnlyAdapter : IAIProviderAdapter
    {
        public string Id => "complete-only";
        public string Name => "Complete-only test provider";
        public string Describe => "Synthetic complete JSON response";
        public Tern.App.AI.AIProtocolPreset Preset { get; } =
            Tern.App.AI.AIConfig.CloneProtocol(Tern.App.AI.AIConfig.Current.DefaultProtocolPreset);
        public string CreateRequest(string model, string reviewedMessage) => """{"stream":false}""";
        public string ReadResponse(JsonElement response) => response.GetProperty("text").GetString()!;
    }

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class FragmentedStream(byte[] bytes, int fragmentSize) : Stream
    {
        private int _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = Math.Min(Math.Min(fragmentSize, buffer.Length), bytes.Length - _position);
            bytes.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return ValueTask.FromResult(count);
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class GatedStream(string first, string last, Task release) : Stream
    {
        private readonly byte[] _first = Encoding.UTF8.GetBytes(first);
        private readonly byte[] _last = Encoding.UTF8.GetBytes(last);
        private int _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position >= _first.Length) await release.WaitAsync(cancellationToken);
            var source = _position < _first.Length ? _first : _last;
            var offset = _position < _first.Length ? _position : _position - _first.Length;
            var count = Math.Min(buffer.Length, source.Length - offset);
            source.AsMemory(offset, count).CopyTo(buffer);
            _position += count;
            return count;
        }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
