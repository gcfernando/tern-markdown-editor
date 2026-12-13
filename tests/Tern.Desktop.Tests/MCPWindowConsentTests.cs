using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.Desktop.Services;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed class MCPWindowConsentTests
{
    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("My research server")]
    public async Task Save_needs_a_successful_validate_and_validate_shows_server_details_without_calling_tools(string? chosenName)
    {
        using var fixture = new DesktopFixture();
        var folder = Path.Combine(Path.GetTempPath(), "tern-mcp-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        var methods = new List<string?>(); string? authorization = null;
        using var client = new MCPConnectionClient(new Handler(async (request, token) =>
        {
            authorization = request.Headers.Authorization?.ToString();
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token)); var root = body.RootElement;
            var method = root.GetProperty("method").GetString(); methods.Add(method);
            if (method == "notifications/initialized") return new HttpResponseMessage(HttpStatusCode.Accepted);
            object result = method == "initialize"
                ? new { protocolVersion = MCPConnectionClient.SupportedProtocol, serverInfo = new { name = "Test server", version = "7.1" }, capabilities = new { tools = new { } } }
                : new { tools = new[] { new { name = "echo", description = "Echo only", inputSchema = new { type = "object" } } } };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = root.GetProperty("id").GetInt32(), result }), Encoding.UTF8, "application/json") };
        }));
        var window = new MCPConnectionsWindow(client, folder, new Vault()); window.Show(fixture.Window);
        try
        {
            Button[] Shown() => window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
            Button Visible(string name) => Shown().Single(b => Equals(b.Content, name));
            TextBox Field(string name) => window.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == name);
            Assert.DoesNotContain(Shown(), b => Equals(b.Content, "Validate") || Equals(b.Content, "Save") || Equals(b.Content, "Back"));
            Field("MCP username (optional)").Text = "ada"; Field("MCP password (optional)").Text = "pw";
            Assert.True(string.IsNullOrEmpty(Field("MCP server endpoint").Text));
            Field("MCP server endpoint").Text = "https://example.test/mcp";
            if (chosenName is not null) Field("Integration connection name").Text = chosenName;
            Visible("Next").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
            var save = Visible("Save"); Assert.False(save.IsEnabled);
            Assert.Single(Shown(), b => Equals(b.Content, "Back"));
            Assert.DoesNotContain(Shown(), b => Equals(b.Content, "Next"));
            Visible("Validate").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (var pass = 0; pass < 200 && !save.IsEnabled; pass++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10, TestContext.Current.CancellationToken); }
            Assert.True(save.IsEnabled);
            Assert.Equal(chosenName ?? "Test server", Field("Integration connection name").Text);
            window.UpdateLayout();
            var text = string.Join("|", window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
            Assert.Contains("Test server", text); Assert.Contains("7.1", text); Assert.Contains("MCP " + MCPConnectionClient.SupportedProtocol, text);
            Assert.Contains("echo", text); Assert.Contains("Echo only", text);
            Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("ada:pw")), authorization);
            Assert.DoesNotContain("tools/call", methods);
            Assert.DoesNotContain(window.GetVisualDescendants(), c => c is CheckBox);
            foreach (var viewer in window.GetVisualDescendants().OfType<ScrollViewer>())
                Assert.False(viewer.Extent.Height > viewer.Viewport.Height + 1, "The validate page must fit without a scroll bar.");

            Field("MCP username (optional)").Text = "someone"; Dispatcher.UIThread.RunJobs();
            Assert.False(save.IsEnabled);
        }
        finally { window.Close(); try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    [Fact]
    public void Username_and_password_round_trip_and_cannot_be_mixed_with_a_token()
    {
        var packed = MCPCredentials.Pack("", "ada", "p:w d");
        Assert.All(packed, c => Assert.InRange(c, (char)33, (char)126));
        Assert.Equal(("", "ada", "p:w d"), MCPCredentials.Unpack(packed));
        Assert.Equal(("plain-token", "", ""), MCPCredentials.Unpack("plain-token"));
        Assert.NotNull(MCPCredentials.Problem("token", "ada", "pw"));
        Assert.NotNull(MCPCredentials.Problem("", "a:b", "pw"));
        Assert.NotNull(MCPCredentials.Problem("", "", "pw"));
        Assert.Null(MCPCredentials.Problem("", "ada", ""));
    }

    private sealed class Vault : IAICredentialStore
    {
        private readonly Dictionary<string, string> _values = [];
        public void Save(string profileId, string secret) => _values[profileId] = secret;
        public string? Read(string profileId) => _values.GetValueOrDefault(profileId);
        public void Remove(string profileId) => _values.Remove(profileId);
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken); }
}
