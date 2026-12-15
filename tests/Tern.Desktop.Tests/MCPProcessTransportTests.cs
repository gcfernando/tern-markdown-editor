using Tern.Desktop.Services;

namespace Tern.Desktop.Tests;

public sealed class MCPProcessTransportTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"command":"server","args":[null]}""")]
    [InlineData("""{"command":"server","env":{"A=B":"value"}}""")]
    [InlineData("""{"command":"server","args":"single string"}""")]
    public void Invalid_local_configuration_is_rejected_before_launch(string json) =>
        Assert.Throws<ArgumentException>(() => MCPProcessSettings.Parse(json));

    [Fact]
    public void Local_configuration_round_trips_as_a_vault_secret()
    {
        var config = MCPProcessSettings.Parse("""{"command":"server","args":["two words","a&b"],"env":{"TOKEN":"synthetic secret"}}""");
        var encoded = config.Protect();
        Assert.DoesNotContain("synthetic secret", encoded, StringComparison.Ordinal);
        var restored = MCPProcessSettings.FromSecret(encoded);
        Assert.Equal(config.Command, restored.Command);
        Assert.Equal(config.Arguments, restored.Arguments);
        Assert.Equal("synthetic secret", restored.Environment!["TOKEN"]);
    }

    [Fact]
    public async Task Local_process_negotiates_and_discovers_tools_over_stdio()
    {
        var directory = Directory.CreateTempSubdirectory("tern-mcp-test-");
        try
        {
            var script = Path.Combine(directory.FullName, "server.py");
            await File.WriteAllTextAsync(script, """
                import json
                import sys

                for line in sys.stdin.buffer:
                    request = json.loads(line)
                    method = request["method"]
                    if method == "initialize":
                        result = {"protocolVersion": request["params"]["protocolVersion"],
                                  "serverInfo": {"name": "Fixture", "version": "1"}, "capabilities": {"tools": {}}}
                    elif method == "notifications/initialized":
                        continue
                    elif method == "tools/list":
                        result = {"tools": [{"name": "show", "description": "Read data", "inputSchema": {"type": "object"},
                                             "annotations": {"readOnlyHint": True}}]}
                    else:
                        raise ValueError(method)
                    print(json.dumps({"jsonrpc": "2.0", "id": request["id"], "result": result}), flush=True)
                """, TestContext.Current.CancellationToken);
            var configuration = new MCPProcessSettings("python", ["-I", script], null);
            using var client = new MCPConnectionClient();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            var server = await client.InitializeAsync(configuration, deadline.Token);
            Assert.Equal("Fixture", server.Name);
            Assert.Equal(MCPConnectionClient.SupportedProtocol, server.ProtocolVersion);
            var tool = Assert.Single(await client.ListToolsAsync(deadline.Token));
            Assert.Equal("show", tool.Name);
            Assert.True(tool.ReadOnly);
            await client.DisconnectAsync(deadline.Token);
        }
        finally { directory.Delete(recursive: true); }
    }
}
