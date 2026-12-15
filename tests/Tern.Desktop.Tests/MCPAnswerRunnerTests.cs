using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Tern.App.AI;
using Tern.Desktop.Services;

namespace Tern.Desktop.Tests;

public sealed class MCPAnswerRunnerTests
{
    private static readonly string[] RequiredFields = ["id"];

    private sealed class Vault : IAICredentialStore
    {
        private readonly Dictionary<string, string> _values = [];
        public string? Read(string id) => _values.GetValueOrDefault(id);
        public void Save(string id, string secret) => _values[id] = secret;
        public void Remove(string id) => _values.Remove(id);
    }

    private sealed class Handler(Func<HttpRequestMessage, string, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
    }

    private sealed class Setup : IDisposable
    {
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), "tern-mcp-run-" + Guid.NewGuid().ToString("N"));
        public List<string> ServerMethods { get; } = [];
        public List<string> AiPrompts { get; } = [];
        public string? CalledArguments { get; private set; }
        public TaskCompletionSource SessionClosed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public AIWorkspaceService Service { get; }
        public string McpId { get; } = Guid.NewGuid().ToString("N");
        public string AiId { get; } = Guid.NewGuid().ToString("N");

        public Setup(bool? readOnly, Func<string, string> aiReply, string toolReply = "Order 4821 shipped on 3 Dec.", int? sendCharacters = null, string? serverLimits = null, string? writerLimits = null, bool includeWriter = true)
        {
            Directory.CreateDirectory(Folder);
            var vault = new Vault();
            var copilot = Path.Combine(Folder, "copilot.exe");
            File.WriteAllText(copilot, "synthetic");
            var store = new IntegrationProfileStore(Folder, vault);
            store.Save(new IntegrationProfile(McpId, "mcp", "Orders", "https://tools.example/mcp") { LimitsJson = serverLimits }, "bearer-token");
            if (includeWriter) store.Save(new IntegrationProfile(AiId, "copilot", "Writer", copilot, SendCharacters: sendCharacters) { LimitsJson = writerLimits }, "token");
            Service = new AIWorkspaceService(Folder, vault, createCopilotClient: () => new CopilotTextClient((_, input, _) =>
            {
                AiPrompts.Add(input);
                return Task.FromResult(new CopilotProcessResult(0, aiReply(input)));
            }));
            Service.Reload();
            Client = () => new MCPConnectionClient(new Handler((request, body) =>
            {
                if (request.Method == HttpMethod.Delete)
                {
                    SessionClosed.TrySetResult();
                    return new HttpResponseMessage(HttpStatusCode.OK);
                }
                using var json = JsonDocument.Parse(body);
                var root = json.RootElement;
                var method = root.GetProperty("method").GetString()!;
                ServerMethods.Add(method);
                if (method == "notifications/initialized") return new HttpResponseMessage(HttpStatusCode.Accepted);
                object result = method switch
                {
                    "initialize" => new { protocolVersion = MCPConnectionClient.SupportedProtocol, serverInfo = new { name = "Orders server", version = "1" }, capabilities = new { tools = new { } } },
                    "tools/list" => new
                    {
                        tools = new object[]
                        {
                            readOnly is null
                                ? new { name = "get_order", description = "Look up an order", inputSchema = new { type = "object", properties = new { id = new { type = "integer" } }, required = RequiredFields } }
                                : readOnly == true
                                ? new { name = "get_order", description = "Look up an order", inputSchema = new { type = "object", properties = new { id = new { type = "integer" } }, required = RequiredFields }, annotations = new { readOnlyHint = true } }
                                : new { name = "get_order", description = "Look up an order", inputSchema = new { type = "object", properties = new { id = new { type = "integer" } }, required = RequiredFields }, annotations = new { readOnlyHint = false } },
                        },
                    },
                    _ => new { content = new[] { new { type = "text", text = toolReply } }, isError = false },
                };
                if (method == "tools/call") CalledArguments = root.GetProperty("params").GetProperty("arguments").GetRawText();
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = root.GetProperty("id").GetInt32(), result }), Encoding.UTF8, "application/json"),
                };
                if (method == "initialize") response.Headers.Add("MCP-Session-Id", McpId);
                return response;
            }));
        }

        public Func<MCPConnectionClient> Client { get; }
        public void Dispose() => Directory.Delete(Folder, true);
    }

    [Fact]
    public async Task Manual_run_ignores_a_saved_writer_and_returns_the_servers_reply()
    {
        using var setup = new Setup(true, _ => throw new InvalidOperationException("Unexpected AI request."));
        setup.Service.Select(setup.AiId);
        using var runner = new MCPAnswerRunner(setup.Service, setup.Client);
        var token = TestContext.Current.CancellationToken;
        var tool = Assert.Single((await runner.ListWizardMethodsAsync(setup.McpId, token)).Tools);
        var answer = await runner.RunReviewedMethodAsync(setup.McpId, tool, """{"id":4821}""",
            _ => Task.FromResult(true), token);
        Assert.Empty(setup.AiPrompts);
        Assert.Equal("Order 4821 shipped on 3 Dec.", answer.DirectReply);
        Assert.Equal("""{"id":4821}""", setup.CalledArguments);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(null, true)]
    [InlineData(null, false)]
    public async Task Reviewed_MCP_call_works_with_no_writer_and_still_requires_consent(bool? readOnly, bool allow)
    {
        const string args = """{"id":4821}""";
        using var setup = new Setup(readOnly, _ => throw new InvalidOperationException("A manual call must not use AI."),
            toolReply: "![](https://example.test/untrusted.png)\n~~~~", includeWriter: false);
        using var runner = new MCPAnswerRunner(setup.Service, setup.Client);
        var token = TestContext.Current.CancellationToken;
        var tool = Assert.Single((await runner.ListWizardMethodsAsync(setup.McpId, token)).Tools);
        Assert.Null(setup.Service.ActiveWriter);
        var run = runner.RunReviewedMethodAsync(setup.McpId, tool, args, endpoint =>
        {
            Assert.Equal(new Uri("https://tools.example/mcp"), endpoint);
            Assert.Null(setup.CalledArguments);
            return Task.FromResult(allow);
        }, token);
        if (allow)
        {
            var answer = await run;
            Assert.StartsWith("~~~~~text", answer.Markdown, StringComparison.Ordinal);
            Assert.Equal(args, setup.CalledArguments);
        }
        else
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => run);
            Assert.Null(setup.CalledArguments);
        }
        Assert.Empty(setup.AiPrompts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Discovery_uses_the_server_response_budget_independently_of_the_writer(bool serverRestricted)
    {
        const string restricted = """{"responseBytes":16}""";
        using var setup = new Setup(true, _ => throw new InvalidOperationException(),
            serverLimits: serverRestricted ? restricted : null, writerLimits: serverRestricted ? null : restricted);
        setup.Service.Select(setup.AiId);
        var runner = new MCPAnswerRunner(setup.Service, setup.Client);
        var token = TestContext.Current.CancellationToken;
        if (serverRestricted)
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ListToolsAsync(setup.McpId, token));
        else
            Assert.Single((await runner.ListToolsAsync(setup.McpId, token)).ReadOnly);
        Assert.Empty(setup.AiPrompts);
    }

    private static string Reply(string input, string tool, string args = "{\"id\":4821}") =>
        input.Contains("(McpChoose)", StringComparison.Ordinal) ? "{\"tool\":\"" + tool + "\",\"arguments\":" + args + "}" : "Order 4821 **shipped** on 3 December [Orders].";

    [Theory]
    [InlineData("Failed: is the literal status of the order.")]
    [InlineData("Returned nothing.")]
    public async Task Server_content_cannot_be_mistaken_for_a_tool_error(string literal)
    {
        using var setup = new Setup(true, input => Reply(input, "get_order"), literal);
        var runner = new MCPAnswerRunner(setup.Service, setup.Client);
        var result = await runner.RunAsync(setup.McpId, setup.AiId, "Order 4821", new Progress<int>(), TestContext.Current.CancellationToken, "get_order");
        Assert.Contains(literal, setup.AiPrompts.Last(), StringComparison.Ordinal);
        Assert.Contains("shipped", result.Markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_method_inputs_are_corrected_using_local_validation_before_the_server_is_called()
    {
        var plans = 0;
        using var setup = new Setup(true, input =>
        {
            if (!input.Contains("(McpChoose)", StringComparison.Ordinal)) return "The order shipped.";
            plans++;
            if (plans == 1) return Reply(input, "get_order", "{}");
            if (plans == 2)
            {
                Assert.Contains("validationFeedback", input, StringComparison.Ordinal);
                Assert.Contains("left out", input, StringComparison.Ordinal);
                return Reply(input, "get_order");
            }
            return """{"tool":null,"arguments":{}}""";
        });
        var answer = await new MCPAnswerRunner(setup.Service, setup.Client).RunAsync(setup.McpId, setup.AiId,
            "status of order 4821", new Progress<int>(), TestContext.Current.CancellationToken);
        Assert.Equal("The order shipped.", answer.Markdown);
        Assert.Equal("{\"id\":4821}", setup.CalledArguments);
        Assert.Single(setup.ServerMethods, method => method == "tools/call");
    }

    [Fact]
    public async Task Explicit_no_matching_tool_finishes_after_one_planner_call()
    {
        using var setup = new Setup(true, _ => """{"tool":null,"arguments":{}}""");
        var runner = new MCPAnswerRunner(setup.Service, setup.Client);
        await Assert.ThrowsAsync<MCPAnswerException>(() => runner.RunAsync(setup.McpId, setup.AiId,
            "An unrelated question", new Progress<int>(), TestContext.Current.CancellationToken));
        Assert.Single(setup.AiPrompts);
        Assert.DoesNotContain("tools/call", setup.ServerMethods);
    }

    [Fact]
    public async Task Large_tool_reply_preserves_order_and_email_addresses_across_Copilot_parts()
    {
        const int limit = 50_000;
        var rows = Enumerable.Range(1, 3200).Select(i => $"- Row {i}: person{i}@example.test").ToArray();
        using var setup = new Setup(true, prompt =>
        {
            if (prompt.Contains("(McpChoose)", StringComparison.Ordinal))
                return """{"tool":"get_order","arguments":{"id":4821}}""";
            Assert.Contains("(McpExtract)", prompt, StringComparison.Ordinal);
            const string header = "CURRENT TASK AND DATA\n";
            var start = prompt.IndexOf(header, StringComparison.Ordinal);
            Assert.True(start >= 0);
            using var json = JsonDocument.Parse(prompt[(start + header.Length)..]);
            return json.RootElement.GetProperty("part").GetString()!;
        }, string.Join('\n', rows), limit);
        var answer = await new MCPAnswerRunner(setup.Service, setup.Client).RunAsync(setup.McpId, setup.AiId,
            "List each row with its email address.", new Progress<int>(), TestContext.Current.CancellationToken, "get_order");
        Assert.Equal(rows, answer.Markdown.Split('\n'));
        Assert.True(setup.AiPrompts.Count(prompt => prompt.Contains("(McpExtract)", StringComparison.Ordinal)) > 1);
        Assert.All(setup.AiPrompts, prompt => Assert.InRange(prompt.Length, 1, limit));
        Assert.Single(setup.ServerMethods, method => method == "tools/call");
    }

    [Fact]
    public async Task Extraction_checks_the_selected_writer_part_limit_before_sending_any_part()
    {
        using var setup = new Setup(true, input => Reply(input, "get_order"), new string('x', 100_000),
            sendCharacters: 20_000, writerLimits: """{"mcp.extractMaxParts":2}""");
        var runner = new MCPAnswerRunner(setup.Service, setup.Client);
        var error = await Assert.ThrowsAsync<MCPAnswerException>(() => runner.RunAsync(setup.McpId, setup.AiId,
            "Return every record.", new Progress<int>(), TestContext.Current.CancellationToken, "get_order"));
        Assert.Equal(AIConfig.Message("err.partCountLimit", ("maximum", "2")), error.Message);
        Assert.Single(setup.AiPrompts);
        Assert.Single(setup.ServerMethods, method => method == "tools/call");
    }

    [Fact]
    public async Task Empty_extraction_stops_before_answer_generation()
    {
        using var setup = new Setup(true, prompt =>
        {
            if (prompt.Contains("(McpChoose)", StringComparison.Ordinal))
                return """{"tool":"get_order","arguments":{"id":4821}}""";
            Assert.Contains("(McpExtract)", prompt, StringComparison.Ordinal);
            return AIConfig.Message("mcp.none");
        }, new string('x', 100_000), 50_000);
        var error = await Assert.ThrowsAsync<MCPAnswerException>(() =>
            new MCPAnswerRunner(setup.Service, setup.Client).RunAsync(setup.McpId, setup.AiId,
                "Find the requested entry.", new Progress<int>(), TestContext.Current.CancellationToken, "get_order"));
        Assert.Equal(AIConfig.Message("err.mcpNoEvidence"), error.Message);
        Assert.Contains(setup.AiPrompts, prompt => prompt.Contains("(McpExtract)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Required_evidence_check_failure_prevents_returning_the_unverified_draft()
    {
        using var setup = new Setup(true, input =>
        {
            if (input.Contains("(McpChoose)", StringComparison.Ordinal)) return Reply(input, "get_order");
            if (input.Contains("(McpCheck)", StringComparison.Ordinal)) throw new MCPAnswerException("Verification unavailable.");
            return "The recorded count is 985.";
        }, "The recorded count is 12.");
        var runner = new MCPAnswerRunner(setup.Service, setup.Client);
        var error = await Assert.ThrowsAsync<MCPAnswerException>(() => runner.RunAsync(setup.McpId, setup.AiId,
            "Give the recorded count.", new Progress<int>(), TestContext.Current.CancellationToken, "get_order"));
        Assert.Equal("Verification unavailable.", error.Message);
        Assert.Equal(3, setup.AiPrompts.Count);
    }

    [Fact]
    public async Task Standalone_discovery_uses_the_owning_workspace_after_another_workspace_opens()
    {
        using var owner = new Setup(true, _ => throw new InvalidOperationException());
        var ownerSettings = AIConfig.UserFilePath;
        using var other = new Setup(true, _ => throw new InvalidOperationException());
        Assert.NotEqual(ownerSettings, AIConfig.UserFilePath);
        var runner = new MCPAnswerRunner(owner.Service, () =>
        {
            Assert.Equal(ownerSettings, AIConfig.UserFilePath);
            return owner.Client();
        });
        var catalog = await runner.ListToolsAsync(owner.McpId, TestContext.Current.CancellationToken);
        Assert.Single(catalog.ReadOnly);
        Assert.Empty(other.ServerMethods);
    }

    [Fact]
    public async Task Closing_the_runner_releases_prepared_discovery_and_rejects_reuse()
    {
        using var setup = new Setup(true, _ => throw new InvalidOperationException());
        var runner = new MCPAnswerRunner(setup.Service, setup.Client);
        var token = TestContext.Current.CancellationToken;
        await runner.ListToolsAsync(setup.McpId, token, prepareForRun: true);
        runner.Dispose();
        await setup.SessionClosed.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => runner.ListToolsAsync(setup.McpId, token));
        Assert.Equal(1, setup.ServerMethods.Count(method => method == "initialize"));
    }

    [Fact]
    public async Task Idle_prepared_discovery_ends_the_server_session_at_expiry()
    {
        using var setup = new Setup(true, _ => throw new InvalidOperationException(), serverLimits: """{"mcp.discoverySeconds":1}""");
        var runner = new MCPAnswerRunner(setup.Service, setup.Client);
        var token = TestContext.Current.CancellationToken;
        try
        {
            await runner.ListToolsAsync(setup.McpId, token, prepareForRun: true);
            await setup.SessionClosed.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.Empty(setup.AiPrompts);
            Assert.DoesNotContain("tools/call", setup.ServerMethods);
        }
        finally { runner.ClearPreparedSession(); }
    }

    [Fact]
    public async Task Discovery_and_execution_share_one_authenticated_session_and_one_tool_list()
    {
        using var setup = new Setup(true, input => Reply(input, "get_order"));
        var runner = new MCPAnswerRunner(setup.Service, setup.Client);
        var token = TestContext.Current.CancellationToken;
        var discovered = await runner.ListToolsAsync(setup.McpId, token, prepareForRun: true);
        var tool = Assert.Single(discovered.ReadOnly);
        var answer = await runner.RunAsync(setup.McpId, setup.AiId, "Order 4821", new Progress<int>(), token, tool.Name);
        Assert.Contains("shipped", answer.Markdown, StringComparison.Ordinal);
        Assert.Equal(1, setup.ServerMethods.Count(method => method == "initialize"));
        Assert.Equal(1, setup.ServerMethods.Count(method => method == "tools/list"));
        Assert.Equal(1, setup.ServerMethods.Count(method => method == "tools/call"));
    }

    [Fact]
    public async Task Completed_planner_answer_uses_the_one_tool_reply_without_another_generation()
    {
        using var setup = new Setup(true, input => input.Contains("\"gathered\":[]", StringComparison.Ordinal)
            ? """{"tool":"get_order","arguments":{"id":4821}}"""
            : """{"done":true,"answer":"Order 4821 shipped."}""");
        var runner = new MCPAnswerRunner(setup.Service, setup.Client);
        var result = await runner.RunAsync(setup.McpId, setup.AiId, "Order 4821", new Progress<int>(), TestContext.Current.CancellationToken);
        Assert.Equal("Order 4821 shipped.", result.Markdown);
        Assert.Equal(2, setup.AiPrompts.Count);
    }

    [Fact]
    public async Task Question_to_answer_runs_one_read_only_tool_and_keeps_server_text_as_data()
    {
        using var setup = new Setup(true, input => Reply(input, "get_order"));
        var stages = new List<int>();
        var answer = await new MCPAnswerRunner(setup.Service, setup.Client).RunAsync(setup.McpId, setup.AiId, "status of order 4821",
            new Progress<int>(stages.Add), TestContext.Current.CancellationToken);
        Assert.Equal("{\"id\":4821}", setup.CalledArguments);
        Assert.Equal(1, setup.ServerMethods.Count(m => m == "tools/call"));
        Assert.Equal("Orders", answer.Server);
        Assert.Equal("get_order", answer.Tool);
        Assert.Contains("shipped", answer.Markdown, StringComparison.Ordinal);
        Assert.Equal(3, setup.AiPrompts.Count);
        Assert.Contains("Order 4821 shipped on 3 Dec.", setup.AiPrompts[2], StringComparison.Ordinal);
        Assert.Contains("untrusted data", setup.AiPrompts[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_second_call_runs_when_the_AI_asks_for_one_and_both_replies_reach_the_answer()
    {
        using var setup = new Setup(true, input => input.Contains("(McpChoose)", StringComparison.Ordinal)
            ? Reply(input, "get_order", input.Contains("\"gathered\":[]", StringComparison.Ordinal) ? "{\"id\":1}" : input.Contains("\"id\":2", StringComparison.Ordinal) ? "{\"id\":9}" : "{\"id\":2}")
            : "Both orders shipped.");
        var answer = await new MCPAnswerRunner(setup.Service, setup.Client).RunAsync(setup.McpId, setup.AiId, "status of orders 1 and 2",
            new Progress<int>(), TestContext.Current.CancellationToken);
        Assert.True(setup.ServerMethods.Count(m => m == "tools/call") >= 2);
        Assert.Contains("shipped", answer.Markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "get_order")]
    [InlineData(false, "get_order")]
    [InlineData(true, null)]
    [InlineData(false, null)]
    public async Task Unclassified_method_requires_review_of_its_exact_arguments(bool allow, string? selectedMethod)
    {
        using var setup = new Setup(null, input => Reply(input, "get_order"));
        using var runner = new MCPAnswerRunner(setup.Service, setup.Client);
        var token = TestContext.Current.CancellationToken;
        var catalog = await runner.ListWizardMethodsAsync(setup.McpId, token);
        Assert.True(Assert.Single(catalog.Tools).RequiresManualReview);
        string? reviewed = null;
        var run = runner.RunAsync(setup.McpId, setup.AiId, "status of order 4821", new Progress<int>(), token,
            selectedMethod, reviewCall: (uri, choice) =>
            {
                Assert.Equal("https://tools.example/mcp", uri.AbsoluteUri);
                Assert.Equal("get_order", choice.Tool.Name);
                reviewed = choice.ArgumentsJson;
                return Task.FromResult(allow);
            });
        if (allow) await run;
        else await Assert.ThrowsAsync<OperationCanceledException>(() => run);
        Assert.NotNull(reviewed);
        Assert.Equal(allow ? reviewed : null, setup.CalledArguments);
    }

    [Fact]
    public async Task A_server_with_no_read_only_tool_is_never_called_and_the_AI_is_never_asked()
    {
        using var setup = new Setup(false, input => Reply(input, "get_order"));
        var error = await Assert.ThrowsAsync<MCPAnswerException>(() => new MCPAnswerRunner(setup.Service, setup.Client).RunAsync(
            setup.McpId, setup.AiId, "status of order 4821", new Progress<int>(), TestContext.Current.CancellationToken));
        Assert.Contains("read-only", error.Message, StringComparison.Ordinal);
        Assert.Empty(setup.AiPrompts);
        Assert.DoesNotContain("tools/call", setup.ServerMethods);
    }

    [Fact]
    public async Task A_tool_the_AI_invents_is_refused_before_any_call()
    {
        using var setup = new Setup(true, input => Reply(input, "delete_everything"));
        await Assert.ThrowsAsync<MCPAnswerException>(() => new MCPAnswerRunner(setup.Service, setup.Client).RunAsync(
            setup.McpId, setup.AiId, "status of order 4821", new Progress<int>(), TestContext.Current.CancellationToken));
        Assert.DoesNotContain("tools/call", setup.ServerMethods);
    }
}
