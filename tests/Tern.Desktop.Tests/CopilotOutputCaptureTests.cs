using System.Text;
using System.Text.Json;
using Tern.App;
using Tern.Desktop.Services;

namespace Tern.Desktop.Tests;

public sealed class CopilotOutputCaptureTests
{
    [Theory]
    [InlineData(173)]
    [InlineData(2003)]
    public async Task Encrypted_reply_blocks_keep_the_creating_connections_limit(int chunkSize)
    {
        var token = TestContext.Current.CancellationToken;
        using var settings = Tern.App.AI.AIConfig.ForRequest(new Dictionary<string, int> { ["copilot.replyChunkBytes"] = chunkSize });
        await using var spool = new CopilotReplySpool();
        var data = System.Security.Cryptography.RandomNumberGenerator.GetBytes(chunkSize * 3 + 1);
        await spool.WriteAsync(data, token);
        spool.Rewind();
        using var otherConnection = Tern.App.AI.AIConfig.ForRequest(new Dictionary<string, int> { ["copilot.replyChunkBytes"] = 37 });
        using var restored = new MemoryStream();
        await spool.CopyToAsync(restored, token);
        Assert.Equal(data, restored.ToArray());
    }

    [Theory]
    [InlineData(false, 10, 4)]
    [InlineData(true, 13, 6)]
    public async Task Usage_counts_calls_or_the_session_total_once(bool includeSession, long expectedInput, long expectedOutput)
    {
        const string calls = """
            {"type":"assistant.usage","data":{"inputTokens":7,"outputTokens":2}}
            {"type":"assistant.usage","data":{"inputTokens":3,"outputTokens":2}}
            {"type":"assistant.message","data":{"content":"answer","inputTokens":9999}}
            """;
        const string session = """
            {"type":"session.shutdown","data":{"modelMetrics":{"first":{"usage":{"inputTokens":10,"outputTokens":4}},"second":{"usage":{"inputTokens":3,"outputTokens":2}}}}}
            """;
        await using var capture = new CopilotOutputCapture();
        var token = TestContext.Current.CancellationToken;
        var events = includeSession ? calls + "\n" + session : calls;
        await capture.AppendAsync(events.AsMemory(), token);
        var result = await capture.CompleteAsync(token);
        Assert.Equal("answer", result.Output);
        Assert.Equal(new AIUsage(expectedInput, expectedOutput), result.Usage);
    }

    [Fact]
    public async Task Partial_cli_usage_requires_complete_counts_per_direction()
    {
        const string events = """
            {"type":"assistant.usage","data":{"inputTokens":7,"outputTokens":0}}
            {"type":"assistant.usage","data":{"outputTokens":2}}
            {"type":"assistant.message","data":{"content":"answer"}}
            """;
        async Task<AIUsage> Capture(string wire)
        {
            await using var capture = new CopilotOutputCapture();
            await capture.AppendAsync(wire.AsMemory(), TestContext.Current.CancellationToken);
            return (await capture.CompleteAsync(TestContext.Current.CancellationToken)).Usage;
        }
        var partial = await Capture(events);
        Assert.False(partial.InputReported);
        Assert.True(partial.OutputReported);
        Assert.Equal(2, partial.OutputTokens);
        var complete = await Capture(events + "\n" + """{"type":"session.shutdown","data":{"modelMetrics":{"opaque":{"usage":{"inputTokens":10}}}}}""");
        Assert.Equal(new AIUsage(10, 2), complete);
    }

    [Fact]
    public async Task Large_event_noise_and_escaped_multimegabyte_messages_do_not_share_an_output_ceiling()
    {
        var answer = string.Concat(Enumerable.Repeat("Currency € — Unicode 😀 and \"quoted text\".\n", 30_000)) + "FINAL_ANSWER_CANARY";
        var noise = JsonSerializer.Serialize(new { type = "user.message", data = new { content = new string('n', 700_000) } });
        var final = JsonSerializer.Serialize(new { type = "assistant.message", data = new { content = answer } });
        var events = noise + "\n" + JsonSerializer.Serialize(new { type = "assistant.message", data = new { content = "Earlier intermediate message" } })
            + "\n" + final + "\n{\"type\":\"result\",\"exitCode\":0}\n";
        string path;
        await using (var capture = new CopilotOutputCapture())
        {
            path = capture.Path;
            Assert.Throws<IOException>(() => File.ReadAllBytes(path));
            for (var at = 0; at < events.Length; at += 997)
                await capture.AppendAsync(events.AsMemory(at, Math.Min(997, events.Length - at)), TestContext.Current.CancellationToken);
            Assert.True(capture.CompletionObserved);
            var result = await capture.CompleteAsync(TestContext.Current.CancellationToken);
            Assert.True(result.OutputIsReply);
            Assert.Equal(answer, result.Output);
            Assert.DoesNotContain(new string('n', 100), result.Output);
        }
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Encrypted_blocks_roundtrip_original_bytes_across_boundaries_and_are_deleted()
    {
        var bytes = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Raw € 😀\r\n", 40_000)));
        string path;
        await using (var spool = new CopilotReplySpool())
        {
            path = spool.FilePath;
            await spool.WriteAsync(bytes, TestContext.Current.CancellationToken);
            await spool.FlushAsync(TestContext.Current.CancellationToken);
            Assert.Throws<IOException>(() => File.ReadAllBytes(path));
            spool.Rewind();
            using var restored = new MemoryStream();
            await spool.CopyToAsync(restored, TestContext.Current.CancellationToken);
            Assert.Equal(bytes, restored.ToArray());
        }
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Credentials_split_across_reads_are_redacted_and_internal_error_events_remain_errors()
    {
        const string secret = "synthetic-credential-key";
        var events = "{\"type\":\"assistant.message\",\"data\":{\"content\":\"" + secret + "\"}}\n"
            + "{\"type\":\"session.error\",\"data\":{\"message\":\"HTTP 413 request too large\"}}\n";
        await using var capture = new CopilotOutputCapture(secret);
        for (var at = 0; at < events.Length; at += 5)
            await capture.AppendAsync(events.AsMemory(at, Math.Min(5, events.Length - at)), TestContext.Current.CancellationToken);
        var result = await capture.CompleteAsync(TestContext.Current.CancellationToken);
        Assert.Equal("[redacted]", result.Output);
        Assert.True(result.EventError);
        Assert.Contains("HTTP 413", result.Error);
        Assert.DoesNotContain(secret, result.Output + result.Error);
    }

    [Fact]
    public async Task Incomplete_event_stream_never_returns_an_earlier_partial_answer()
    {
        await using var capture = new CopilotOutputCapture();
        await capture.AppendAsync("{\"type\":\"assistant.message\",\"data\":{\"content\":\"Partial\"}}\n{\"type\":\"result\"".AsMemory(), TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<AIReplyIncompleteException>(() => capture.CompleteAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Malformed_but_complete_event_json_is_not_a_transport_truncation_signal()
    {
        await using var capture = new CopilotOutputCapture();
        await capture.AppendAsync("{\"type\":\"session.started\"}\n{\"type\":\"assistant.message\",\"data\":oops}\n".AsMemory(), TestContext.Current.CancellationToken);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => capture.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.IsNotType<AIReplyIncompleteException>(error);
    }

    [Fact]
    public async Task Legacy_plain_text_remains_intact_and_cancellation_leaves_no_spool()
    {
        var text = new string('x', 700_000) + " € 😀\r\nFINAL";
        string path;
        await using (var capture = new CopilotOutputCapture())
        {
            path = capture.Path;
            await capture.AppendAsync(text.AsMemory(), TestContext.Current.CancellationToken);
            var result = await capture.CompleteAsync(TestContext.Current.CancellationToken);
            Assert.Equal(text, result.Output);
            Assert.False(result.OutputIsReply);
        }
        Assert.False(File.Exists(path));
        await using (var capture = new CopilotOutputCapture())
        {
            path = capture.Path;
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => capture.AppendAsync("Not saved".AsMemory(), cancel.Token));
        }
        Assert.False(File.Exists(path));
    }
}
