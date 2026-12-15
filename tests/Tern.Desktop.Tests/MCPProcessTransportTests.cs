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
            var script = Path.Combine(directory.FullName, "server.ps1");
            await File.WriteAllTextAsync(script, """
                while ($null -ne ($line = [Console]::ReadLine())) {
                    $message = ConvertFrom-Json $line;
                    if ($message.method -eq 'initialize') {
                        $result = @{
                            protocolVersion = $message.params.protocolVersion;
                            serverInfo = @{name='Fixture';version='1'};
                            capabilities = @{tools=@{}}
                        };
                    } elseif ($message.method -eq 'tools/list') {
                        $result = @{tools=@(@{name='show';description='Read data';inputSchema=@{type='object'};annotations=@{readOnlyHint=$true}})};
                    } elseif ($message.method -eq 'notifications/initialized') {
                        continue;
                    } else { throw 'Unexpected request'; }
                    [Console]::WriteLine((@{jsonrpc='2.0';id=$message.id;result=$result} | ConvertTo-Json -Compress -Depth 10));
                }
                """, TestContext.Current.CancellationToken);
            var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
            var configuration = new MCPProcessSettings(powershell, ["-NoProfile", "-NonInteractive", "-File", script], null);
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
