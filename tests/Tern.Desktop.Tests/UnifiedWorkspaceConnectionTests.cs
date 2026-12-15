using Avalonia;
﻿using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App;
using Tern.Desktop.Services;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed class UnifiedWorkspaceConnectionTests
{
    [AvaloniaFact]
    public void Mcp_availability_is_independent_of_the_writing_store_and_updates_after_profile_changes()
    {
        var vault = new Vault();
        using var fixture = new DesktopFixture(directory => new AIWorkspaceService(directory, vault));
        const string write = Tern.App.Commands.CommandIds.AskAI;
        const string mcp = Tern.App.Commands.CommandIds.ConnectWithMcp;
        Assert.False(fixture.Window.CanRunCommand(write));
        Assert.False(fixture.Window.CanRunCommand(mcp));

        var folder = fixture.Shell.Paths.SettingsDirectory;
        File.WriteAllText(new AIProfileStore(folder).FilePath, "{ broken");
        var store = new IntegrationProfileStore(folder, vault);
        var server = new IntegrationProfile(Guid.NewGuid().ToString("N"), "mcp", "Reference server", "https://example.test/mcp");
        store.Save(server, "");
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(fixture.Window.AIWorkspace.LoadProblem);
        Assert.False(fixture.Window.CanRunCommand(write));
        Assert.True(fixture.Window.CanRunCommand(mcp));
        store.Remove(server.Id);
        Dispatcher.UIThread.RunJobs();
        Assert.False(fixture.Window.CanRunCommand(mcp));
    }

    [Fact]
    public async Task Active_writer_tracks_authentication_failure_and_a_successful_recheck()
    {
        using var folder = new Folder();
        var vault = new Vault();
        var api = new AIConnectionProfile(Guid.NewGuid().ToString("N"), "Writer", "chat-completions",
            "https://api.openai.com/v1/chat/completions", "model", "openai");
        new AIProfileStore(folder.Path).Save([api]);
        var failure = true;
        var workspace = new AIWorkspaceService(folder.Path, vault, createClient: () =>
            new AIConnectionClient(new WritingHandler(() => failure)));
        workspace.Reload();
        var token = TestContext.Current.CancellationToken;
        await workspace.CheckWritingConfigurationAsync(api.Id, token);
        Assert.NotNull(workspace.WritingUnavailableReason);
        vault.Save(api.Id, "test-key");
        workspace.Reload();
        await workspace.CheckWritingConfigurationAsync(api.Id, token);
        Assert.Null(workspace.WritingUnavailableReason);
        var updates = 0;
        workspace.WritingAvailabilityChanged += (_, _) => updates++;
        await Assert.ThrowsAsync<AIServiceException>(() => workspace.CheckActiveWriterAsync(token));
        Assert.NotNull(workspace.WritingUnavailableReason);
        failure = false;
        await workspace.CheckActiveWriterAsync(token);
        Assert.Null(workspace.WritingUnavailableReason);
        Assert.Equal(2, updates);
    }

    private sealed class WritingHandler(Func<bool> failure) : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new System.Net.Http.HttpResponseMessage(failure() ? System.Net.HttpStatusCode.Unauthorized : System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.StringContent(failure() ? "{\"error\":{\"message\":\"Invalid API key\"}}"
                    : "{\"choices\":[{\"message\":{\"content\":\"OK\"},\"finish_reason\":\"stop\"}]}")
            });
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("removed-connection")]
    public void Discovery_waits_for_a_selected_MCP_server_when_the_preference_is_missing(string? preference)
    {
        using var f = new DesktopFixture();
        var servers = Enumerable.Range(0, 3).Select(_ => new WorkspaceConnection(Guid.NewGuid().ToString("N"),
            "Server", ConnectionKinds.Mcp, "", "https://service.test/mcp")).ToArray();
        var requested = new List<string>();
        var window = new MCPConnectWindow(new(f.Window.AIWorkspace, servers, preference, "Note", 1, false, false, false,
            (_, _, _) => false, (id, _) =>
            {
                requested.Add(id);
                return Task.FromResult<(IReadOnlyList<MCPTool>, int)>(([], 0));
            }));
        window.Show(f.Window);
        try
        {
            var selector = window.GetVisualDescendants().OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "MCP connection");
            Assert.Null(selector.SelectedItem);
            Assert.Empty(requested);
            selector.SelectedItem = servers[1];
            Assert.Equal(servers[1].Id, Assert.Single(requested));
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("Note")]
    [InlineData("")]
    public void Manual_mcp_keeps_the_editor_aligned_and_disables_the_writer_for_the_request(string note)
    {
        using var fixture = new DesktopFixture();
        var server = new WorkspaceConnection("orders", "Orders", ConnectionKinds.Mcp, "", "https://tools.example/mcp");
        const string schema = """{"type":"object","properties":{"id":{"type":"integer"}},"required":["id"]}""";
        var lookup = new MCPTool("get_order", "Look up an order", schema) { RequiresManualReview = true };
        var list = new MCPTool("list_orders", "List orders", "{}") { RequiresManualReview = true };
        var window = new MCPConnectWindow(new(fixture.Window.AIWorkspace, [server], server.Id, note, 1, false, false, false,
            (_, _, _) => false, (_, _) => Task.FromResult<(IReadOnlyList<MCPTool>, int)>(([lookup, list], 0))));
        window.Show(fixture.Window);
        try
        {
            var controls = window.GetVisualDescendants().ToArray();
            var toggle = controls.OfType<CheckBox>().Single(c => Equals(c.Content, "Run without AI"));
            var picker = controls.OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "Method to run");
            var editor = controls.OfType<TextBox>().Single(c => AutomationProperties.GetName(c) == "Details for this method");
            var writer = controls.OfType<ComboBox>().Single(c => AutomationProperties.GetName(c) == "AI connection");
            var next = controls.OfType<Button>().Single(c => Equals(c.Content, "Next") && c.IsEffectivelyVisible);
            toggle.IsChecked = false;
            window.UpdateLayout();
            var question = controls.OfType<ProseBox>().Single();
            var questionSize = question.Bounds.Size;
            var questionOrigin = question.TranslatePoint(default, window);
            Assert.Null(Assert.IsType<MethodChoice>(picker.SelectedItem).Tool);

            toggle.IsChecked = true;
            Assert.Equal(2, picker.ItemCount);
            Assert.All(picker.Items.Cast<MethodChoice>(), choice => Assert.NotNull(choice.Tool));
            picker.SelectedItem = picker.Items.Cast<MethodChoice>().Single(choice => choice.Tool == lookup);
            window.UpdateLayout();
            Assert.Equal(questionSize, editor.Bounds.Size);
            Assert.Equal(questionOrigin, editor.TranslatePoint(default, window));
            Assert.Contains("\"id\": null", editor.Text);
            Assert.False(next.IsEnabled);
            editor.Text = """{"id":4821}""";
            Dispatcher.UIThread.RunJobs();
            Assert.True(next.IsEnabled);
            next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(writer.IsEffectivelyVisible);
            Assert.False(writer.IsEffectivelyEnabled);
        }
        finally { window.Close(); }
    }

    [Fact]
    public async Task Copilot_writing_sends_no_validation_probe_even_after_credentials_change()
    {
        using var folder = new Folder();
        var vault = new Vault();
        var profile = Profile(folder, "copilot");
        File.WriteAllText(profile.Destination, "synthetic");
        var store = new IntegrationProfileStore(folder.Path, vault);
        store.Save(profile, "first-token");
        var probes = 0;
        var generations = 0;
        var service = new AIWorkspaceService(folder.Path, vault, createCopilotClient: () => new CopilotTextClient((start, input, _) =>
        {
            if (input == Tern.App.AIRequest.ConnectionTest(AIConnectionClient.ValidationMessage).Text) probes++;
            else generations++;
            return Task.FromResult(new CopilotProcessResult(0, "OK"));
        }));
        service.Reload();
        await service.SendWritingAsync(profile.Id, "Rewrite this", () => true, TestContext.Current.CancellationToken);
        await service.SendWritingAsync(profile.Id, "Summarize this", () => true, TestContext.Current.CancellationToken);
        Assert.Equal(0, probes);
        Assert.Equal(2, generations);
        store.Save(profile, "second-token");
        await service.SendWritingAsync(profile.Id, "Explain this", () => true, TestContext.Current.CancellationToken);
        Assert.Equal(0, probes);
        Assert.Equal(3, generations);
    }

    [Fact]
    public void All_connection_kinds_reload_and_remember_the_selected_connection()
    {
        using var folder = new Folder(); var vault = new Vault();
        var api = new AIConnectionProfile(Guid.NewGuid().ToString("N"), "API", "ollama-chat", "http://localhost:11434/api/chat", "local-model");
        new AIProfileStore(folder.Path).Save([api]);
        var integrations = new IntegrationProfileStore(folder.Path, vault);
        var copilot = Profile(folder, "copilot"); var mcp = Profile(folder, "mcp");
        integrations.Save(copilot, "copilot-token"); integrations.Save(mcp, "mcp-token");
        var workspace = new AIWorkspaceService(folder.Path, vault); workspace.Reload();
        Assert.Equal(3, workspace.Connections.Count); Assert.Single(workspace.Profiles);
        Assert.Null(workspace.SelectedConnection);
        workspace.Select(copilot.Id);
        var reopened = new AIWorkspaceService(folder.Path, vault); reopened.Reload();
        Assert.Equal(copilot.Id, reopened.SelectedId); Assert.True(reopened.SelectedConnection!.CanWrite);
        reopened.Select(mcp.Id); Assert.False(reopened.SelectedConnection!.CanWrite);
        integrations.Remove(mcp.Id); reopened.Reload();
        Assert.DoesNotContain(reopened.Connections, p => p.Id == mcp.Id);
        Assert.Null(reopened.SelectedConnection);
        reopened.Reload(); Assert.Null(reopened.SelectedConnection);
        reopened.Select(api.Id); Assert.Equal(api.Id, reopened.SelectedId);
    }

    [Fact]
    public async Task Copilot_writing_sends_only_the_exact_request_using_saved_credentials()
    {
        using var folder = new Folder(); var vault = new Vault(); var profile = Profile(folder, "copilot");
        File.WriteAllText(profile.Destination, "synthetic"); new IntegrationProfileStore(folder.Path, vault).Save(profile, "private-token");
        var prompts = new List<string>();
        var workspace = new AIWorkspaceService(folder.Path, vault, createCopilotClient: () => new CopilotTextClient((start, input, _) =>
        {
            Assert.Equal("private-token", start.Environment["COPILOT_GITHUB_TOKEN"]);
            Assert.DoesNotContain(start.ArgumentList, a => a.StartsWith("--prompt", StringComparison.Ordinal));
            prompts.Add(input);
            return Task.FromResult(new CopilotProcessResult(0, "# Updated"));
        }));
        workspace.Reload();
        var request = AIWorkspaceService.WritingRequest("Improve it", "# Original");
        Assert.Null(workspace.WritingValidationError(profile.Id, request));
        Assert.Equal("# Updated", await workspace.SendWritingAsync(profile.Id, request, () => true, TestContext.Current.CancellationToken));
        Assert.Equal([request.Text], prompts);
    }

    [Fact]
    public async Task Copilot_unsupported_mentions_are_rejected_before_any_probe()
    {
        using var folder = new Folder(); var vault = new Vault(); var profile = Profile(folder, "copilot");
        File.WriteAllText(profile.Destination, "synthetic"); new IntegrationProfileStore(folder.Path, vault).Save(profile, "token");
        var calls = 0;
        var workspace = new AIWorkspaceService(folder.Path, vault, createCopilotClient: () => new CopilotTextClient((_, _) =>
        { calls++; return Task.FromResult(new CopilotProcessResult(0, "OK")); }));
        workspace.Reload(); var request = AIWorkspaceService.WritingMessage("Improve", "Email name@example.test");
        Assert.Contains("@mentions", workspace.WritingValidationError(profile.Id, request));
        await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.SendWritingAsync(profile.Id, request, () => true, TestContext.Current.CancellationToken));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Stale_target_never_sends_document_and_MCP_never_generates()
    {
        using var folder = new Folder(); var vault = new Vault(); var copilot = Profile(folder, "copilot"); var mcp = Profile(folder, "mcp");
        File.WriteAllText(copilot.Destination, "synthetic"); var store = new IntegrationProfileStore(folder.Path, vault);
        store.Save(copilot, "token"); store.Save(mcp, ""); var targetCurrent = true; var calls = 0;
        var workspace = new AIWorkspaceService(folder.Path, vault, createCopilotClient: () => new CopilotTextClient((_, _) =>
        { calls++; return Task.FromResult(new CopilotProcessResult(0, "OK")); }));
        workspace.Reload();
        targetCurrent = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.SendWritingAsync(copilot.Id, "document", () => targetCurrent, TestContext.Current.CancellationToken));
        Assert.Equal(0, calls);
        Assert.Contains("tool server", workspace.WritingValidationError(mcp.Id, "document"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.SendAsync(mcp.Id, "document", TestContext.Current.CancellationToken));
        Assert.Equal(0, calls);
    }

    [AvaloniaFact]
    public async Task Copilot_updates_the_note_in_one_undoable_edit()
    {
        using var folder = new Folder(); var vault = new Vault(); var profile = Profile(folder, "copilot");
        File.WriteAllText(profile.Destination, "synthetic"); var calls = 0;
        using var f = new DesktopFixture(directory =>
        {
            new IntegrationProfileStore(directory, vault).Save(profile, "token");
            return new AIWorkspaceService(directory, vault, createCopilotClient: () => new CopilotTextClient((_, _) =>
            { calls++; return Task.FromResult(new CopilotProcessResult(0, "# Better draft")); }));
        });
        f.Window.AIWorkspace.Select(profile.Id);
        var note = f.Shell.NewDocument("# Original"); f.Window.ShowAIWritingPrompt();
        f.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var panel = f.Window.WritingPanel!;
        panel.GetVisualDescendants().OfType<ProseBox>().Single(t => AutomationProperties.GetName(t) == "AI writing question").Text = "Improve";
        panel.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Generate AI suggestion")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 150 && !f.Window.OverlayLayer.Children.OfType<AIEditReview>().Any(); i++)
        { await Task.Delay(20, TestContext.Current.CancellationToken); Dispatcher.UIThread.RunJobs(); }
        var review = Assert.Single(f.Window.OverlayLayer.Children.OfType<AIEditReview>());
        Assert.Equal("# Original", note.CurrentText);
        review.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Apply changes"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(f.Window.IsOverlayOpen); Assert.Equal("# Better draft", note.CurrentText); Assert.Equal(1, calls);
        await f.Window.RunCommandAsync(Tern.App.Commands.CommandIds.Undo); Assert.Equal("# Original", note.CurrentText);
    }

    [AvaloniaFact]
    public void Saving_modifying_and_removing_integrations_updates_the_main_toolbar_immediately()
    {
        using var f = new DesktopFixture(); var vault = new Vault();
        var store = new IntegrationProfileStore(f.Shell.Paths.SettingsDirectory, vault);
        var profile = new IntegrationProfile(Guid.NewGuid().ToString("N"), "mcp", "Research tools", "https://tools.example/mcp");
        store.Save(profile, ""); Dispatcher.UIThread.RunJobs();
        Assert.Null(f.Window.AIWorkspace.SelectedConnection);
        f.Window.AIWorkspace.Select(profile.Id);
        Assert.Equal(profile.Id, f.Window.AIWorkspace.SelectedConnection?.Id);
        store.Save(profile with { Name = "Renamed tools" }, ""); Dispatcher.UIThread.RunJobs();
        Assert.Equal("Renamed tools", f.Window.AIWorkspace.SelectedConnection?.Name);
        f.Shell.NewDocument("Text for writing");
        f.Window.ShowAIWritingPrompt();
        f.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Assert.Null(f.Window.WritingPanel);
        Assert.True(f.Window.CanRunCommand(Tern.App.Commands.CommandIds.ConnectWithMcp));
        Assert.Empty(f.Window.OwnedWindows.OfType<WriteWithAIWindow>());
        store.Remove(profile.Id); Dispatcher.UIThread.RunJobs(); Assert.Null(f.Window.AIWorkspace.SelectedConnection);
    }

    [AvaloniaFact]
    public void Open_integration_editor_follows_a_rename_and_clears_a_deleted_credential()
    {
        using var folder = new Folder();
        var vault = new Vault();
        var store = new IntegrationProfileStore(folder.Path, vault);
        var original = Profile(folder, ConnectionKinds.Mcp);
        store.Save(original, "synthetic");
        var destination = new TextBox();
        var secret = new TextBox();
        var editor = new IntegrationProfileEditor(original.Kind, destination, new TextBox(), secret, new TextBlock(), folder.Path, vault);
        var window = new Window { Content = editor.Content };
        window.Show();
        try
        {
            Assert.True(editor.Select(original.Id));
            store.Save(original with { Name = "Renamed" }, "synthetic");
            Dispatcher.UIThread.RunJobs();
            var name = window.GetVisualDescendants().OfType<TextBox>().Single(box => Avalonia.Automation.AutomationProperties.GetName(box) == "Integration connection name");
            Assert.Equal("Renamed", name.Text);
            store.Remove(original.Id);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(editor.SelectedId);
            Assert.Empty(secret.Text!);
            Assert.Empty(destination.Text!);
        }
        finally { window.Close(); }
    }

    [Theory]
    [InlineData("api")]
    [InlineData("mcp")]
    [InlineData("copilot")]
    public void Delete_removes_only_the_selected_profile_and_credential_across_restart(string kind)
    {
        using var folder = new Folder();
        var vault = new Vault();
        var service = AIServices.Get("openai");
        var keep = new AIConnectionProfile(Guid.NewGuid().ToString("N"), "Keep", service.Protocol, service.Endpoint, "model", service.Id);
        var id = Guid.NewGuid().ToString("N");
        new AIProfileStore(folder.Path).Save(kind == "api" ? [keep, keep with { Id = id, Name = "Remove" }] : [keep]);
        if (kind != "api") new IntegrationProfileStore(folder.Path, vault).Save(Profile(folder, kind) with { Id = id }, "");
        vault.Save(id, "removed"); vault.Save(keep.Id, "kept");
        var workspace = new AIWorkspaceService(folder.Path, vault);
        workspace.Reload(); workspace.Select(id);
        Assert.Null(workspace.Delete(id));
        var reopened = new AIWorkspaceService(folder.Path, vault);
        reopened.Reload();
        Assert.Null(reopened.SelectedId);
        Assert.Equal(keep.Id, Assert.Single(reopened.Connections).Id);
        Assert.Null(vault.Read(id));
        Assert.Equal("kept", vault.Read(keep.Id));
    }

    private static IntegrationProfile Profile(Folder folder, string kind) => new(Guid.NewGuid().ToString("N"), kind, kind,
        kind == "mcp" ? "https://tools.example/mcp" : System.IO.Path.Combine(folder.Path, "copilot.exe"));
    private sealed class Vault : IAICredentialStore
    {
        private readonly Dictionary<string, string> _values = [];
        public string? Read(string id) => _values.GetValueOrDefault(id);
        public void Save(string id, string secret) => _values[id] = secret;
        public void Remove(string id) => _values.Remove(id);
    }
    private sealed class Folder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tern-unified-" + Guid.NewGuid().ToString("N"));
        public Folder() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, true);
    }
}
