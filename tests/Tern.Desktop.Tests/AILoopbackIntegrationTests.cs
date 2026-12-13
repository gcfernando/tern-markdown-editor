using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Tern.App;
using Tern.Desktop.Services;

namespace Tern.Desktop.Tests;

public sealed class AILoopbackIntegrationTests
{
    private static readonly string[] ExpectedReplies = ["ok", "ok"];

    [Fact]
    public async Task Interleaved_profiles_keep_independent_concurrency_and_reuse_connections()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var uri = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        HttpClient Open(string id, int limit)
        {
            using var scope = Tern.App.AI.AIConfig.ForRequest(new Dictionary<string, int> { ["http.maxConnections"] = limit });
            return AIConnectionClient.OpenTransport(uri, id);
        }
        using var first = Open("writer", 1);
        var firstReply = first.GetStringAsync(uri, deadline.Token);
        using var firstSocket = await listener.AcceptTcpClientAsync(deadline.Token);
        using var other = Open("server", 2);
        var otherReplies = Task.WhenAll(other.GetStringAsync(uri, deadline.Token), other.GetStringAsync(uri, deadline.Token));
        using var secondSocket = await listener.AcceptTcpClientAsync(deadline.Token);
        using var thirdSocket = await listener.AcceptTcpClientAsync(deadline.Token);
        using var again = Open("writer", 1);
        var queued = again.GetStringAsync(uri, deadline.Token);
        async Task Reply(TcpClient socket)
        {
            var stream = socket.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            while (await reader.ReadLineAsync(deadline.Token) is { Length: > 0 }) { }
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok"u8.ToArray(), deadline.Token);
        }
        await Task.WhenAll(Reply(firstSocket), Reply(secondSocket), Reply(thirdSocket));
        Assert.Equal("ok", await firstReply);
        Assert.Equal(ExpectedReplies, await otherReplies);
        await Reply(firstSocket);
        Assert.Equal("ok", await queued);
        Assert.False(listener.Pending());
    }

    [Theory]
    [InlineData("chat-completions")]
    [InlineData("ollama-chat")]
    public async Task Reviewed_message_round_trips_through_real_loopback_transport(string providerId)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var provider = AIProviders.Get(providerId);
        var server = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(deadline.Token);
            await using var stream = connection.GetStream();
            var header = new StringBuilder();
            var one = new byte[1];
            while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                Assert.True(header.Length < 16384);
                await stream.ReadExactlyAsync(one, deadline.Token);
                header.Append((char)one[0]);
            }
            var length = int.Parse(header.ToString().Split("\r\n").Single(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)).Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
            var body = new byte[length];
            await stream.ReadExactlyAsync(body, deadline.Token);
            using var json = JsonDocument.Parse(body);
            AIWire.AssertIndependent(json.RootElement, Tern.App.AIRequest.ConnectionTest("Reviewed loopback text café 😀"));
            Assert.Contains("Authorization: Bearer artificial-test-key", header.ToString(), StringComparison.OrdinalIgnoreCase);
            var response = Encoding.UTF8.GetBytes(providerId == "chat-completions"
                ? "{\"choices\":[{\"message\":{\"content\":\"local protocol verified\"}}]}"
                : "{\"message\":{\"content\":\"local protocol verified\"},\"done\":true}");
            var responseHeader = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {response.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(responseHeader, deadline.Token);
            await stream.WriteAsync(response, deadline.Token);
        }, deadline.Token);
        using var client = new AIConnectionClient();
        var answer = await client.SendAsync(new Uri($"http://127.0.0.1:{port}/chat"), "test-model", "artificial-test-key", "Reviewed loopback text café 😀", provider, deadline.Token);
        Assert.Equal("local protocol verified", answer);
        await server;
    }

    [Fact]
    public async Task Streaming_reply_is_presented_before_completion_over_real_loopback_http()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deltas = new List<string>();
        var progress = new InlineProgress(delta => { deltas.Add(delta); seen.TrySetResult(delta); });
        var request = AIRequest.Create(AIPurpose.Writing, "Return the synthetic text.", "Reviewed loopback input");
        var server = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(deadline.Token);
            await using var stream = connection.GetStream();
            var header = new StringBuilder();
            var one = new byte[1];
            while (!header.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
            {
                Assert.True(header.Length < 16384);
                await stream.ReadExactlyAsync(one, deadline.Token);
                header.Append((char)one[0]);
            }
            var headerText = header.ToString();
            var length = int.Parse(headerText.Split("\r\n").Single(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)).Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
            var body = new byte[length];
            await stream.ReadExactlyAsync(body, deadline.Token);
            using var json = JsonDocument.Parse(body);
            Assert.True(json.RootElement.GetProperty("stream").GetBoolean());
            AIWire.AssertIndependent(json.RootElement, request);
            Assert.Contains("Accept: text/event-stream", headerText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Authorization: Bearer synthetic-key", headerText, StringComparison.OrdinalIgnoreCase);
            var first = Encoding.UTF8.GetBytes("data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"Café 😀\"},\"finish_reason\":null}]}\n\n");
            var last = Encoding.UTF8.GetBytes("data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\" done\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n");
            var responseHeader = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nContent-Length: {first.Length + last.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(responseHeader, deadline.Token);
            foreach (var value in first)
                await stream.WriteAsync(new byte[] { value }, deadline.Token);
            await stream.FlushAsync(deadline.Token);
            await release.Task.WaitAsync(deadline.Token);
            await stream.WriteAsync(last, deadline.Token);
        }, deadline.Token);

        using var client = new AIConnectionClient();
        var pending = client.SendStreamingAsync(new Uri($"http://127.0.0.1:{port}/chat"), "test-model", "synthetic-key", request,
            AIProviders.Get("chat-completions"), progress, deadline.Token);
        try
        {
            Assert.Equal("Café 😀", await seen.Task.WaitAsync(deadline.Token));
            Assert.False(pending.IsCompleted);
            release.TrySetResult();
            Assert.Equal("Café 😀 done", await pending);
            Assert.Equal("Café 😀 done", string.Concat(deltas));
            await server;
        }
        finally { release.TrySetResult(); }
    }

    private sealed class InlineProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}
