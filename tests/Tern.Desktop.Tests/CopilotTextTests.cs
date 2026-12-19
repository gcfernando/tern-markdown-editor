using System.Diagnostics;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.Desktop.Services;
using Tern.Desktop.Views;
using Tern.App;

namespace Tern.Desktop.Tests;

public sealed class CopilotTextTests
{
    [Fact]
    public async Task Explicit_reasoning_is_passed_as_its_own_argument_and_default_is_omitted()
    {
        using var installed = new FakeExecutable();
        var effort = Guid.NewGuid().ToString("N");
        var client = new CopilotTextClient((start, _, _) =>
        {
            var arguments = start.ArgumentList.Where(value => value.StartsWith("--reasoning-effort=", StringComparison.Ordinal)).ToArray();
            Assert.Equal("--reasoning-effort=" + effort, Assert.Single(arguments));
            return Task.FromResult(new CopilotProcessResult(0, "OK"));
        });
        await client.SendAsync(installed.Path, "model", "synthetic", AIRequest.ConnectionTest("Check") with { ReasoningEffort = effort }, TestContext.Current.CancellationToken);
        var defaults = new CopilotTextClient((start, _, _) =>
        {
            Assert.DoesNotContain(start.ArgumentList, value => value.StartsWith("--reasoning-effort", StringComparison.Ordinal));
            return Task.FromResult(new CopilotProcessResult(0, "OK"));
        });
        await defaults.SendAsync(installed.Path, "model", "synthetic", AIRequest.ConnectionTest("Check"), TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("HTTP 413 request too large")]
    [InlineData("ECONNRESET")]
    public async Task Decoded_assistant_text_is_not_reinterpreted_as_transport_diagnostics(string content)
    {
        using var installed = new FakeExecutable();
        var calls = 0;
        var client = new CopilotTextClient((_, _, _) =>
        {
            calls++;
            return Task.FromResult(new CopilotProcessResult(1,
                JsonSerializer.Serialize(new { type = "assistant.error", message = content }),
                "authentication failed", OutputIsReply: true));
        });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(installed.Path, "auto", "test-key",
            "Explain the sample log.", TestContext.Current.CancellationToken));
        Assert.IsNotType<AIServiceException>(error);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("ECONNRESET", 2)]
    [InlineData("HTTP 503", 2)]
    [InlineData("authentication failed", 1)]
    public async Task Only_recognized_transport_errors_retry_once(string diagnostic, int expectedCalls)
    {
        using var installed = new FakeExecutable(); var calls = 0;
        var scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var client = new CopilotTextClient((start, _) =>
        {
            Assert.True(scopes.Add(start.Environment["COPILOT_HOME"]!));
            Assert.False(File.Exists(Path.Combine(start.Environment["COPILOT_HOME"]!, "old-session-marker")));
            File.WriteAllText(Path.Combine(start.Environment["COPILOT_HOME"]!, "old-session-marker"), "synthetic previous attempt");
            Assert.DoesNotContain(start.ArgumentList, argument => argument.Contains("resume", StringComparison.OrdinalIgnoreCase) || argument.Contains("continue", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain("--no-remote", start.ArgumentList);
            Assert.DoesNotContain("--no-remote-export", start.ArgumentList);
            Assert.Contains("--deny-tool=read,write,shell,url,memory", start.ArgumentList);
            calls++; return Task.FromResult(new CopilotProcessResult(1, "", diagnostic));
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(installed.Path, "auto", "test-key", "How do I export?", TestContext.Current.CancellationToken));
        Assert.Equal(expectedCalls, calls);
        Assert.All(scopes, scope => Assert.False(Directory.Exists(scope)));
    }

    [Fact]
    public void Cli_managed_selection_omits_model_argument_and_explicit_models_round_trip()
    {
        using var installed = new FakeExecutable();
        var model = Guid.NewGuid().ToString("N");
        foreach (var choice in new[] { "", model })
        {
            var profile = new IntegrationProfile("fixture", IntegrationProfile.CopilotKind, "Writer", installed.Path, choice);
            var saved = JsonSerializer.Deserialize<IntegrationProfile>(JsonSerializer.Serialize(profile))!;
            Assert.Equal(choice, saved.Model);
            CopilotTextClient.ValidateInputs(installed.Path, saved.Model, "fixture-token", "Hello");
            var start = CopilotTextClient.CreateStartInfo(installed.Path, saved.Model, "fixture-token", "work", "config");
            var arguments = start.ArgumentList.Where(a => a.StartsWith("--model=", StringComparison.Ordinal)).ToArray();
            if (choice.Length == 0) Assert.Empty(arguments);
            else Assert.Equal("--model=" + choice, Assert.Single(arguments));
        }
    }

    [Fact]
    public async Task Native_process_arguments_and_configuration_use_isolated_text_mode_without_secrets_on_command_line()
    {
        using var installed = new FakeExecutable(); string? workingRoot = null;
        var client = new CopilotTextClient((start, input, _) =>
        {
            Assert.Equal(installed.Path, start.FileName); Assert.False(start.UseShellExecute); Assert.True(start.CreateNoWindow);
            Assert.True(start.RedirectStandardInput); Assert.True(start.RedirectStandardOutput); Assert.True(start.RedirectStandardError);
            Assert.Contains("--available-tools=ask_user", start.ArgumentList); Assert.Contains("--no-ask-user", start.ArgumentList);
            Assert.Contains("--disable-builtin-mcps", start.ArgumentList); Assert.Contains("--no-custom-instructions", start.ArgumentList);
            Assert.Contains("--no-auto-update", start.ArgumentList); Assert.Contains("--deny-tool=read,write,shell,url,memory", start.ArgumentList);
            Assert.Contains("--disable-client-telemetry", start.ArgumentList);
            Assert.DoesNotContain("--allow-all-tools", start.ArgumentList); Assert.DoesNotContain("--allow-all", start.ArgumentList);
            // R-07: the prompt travels on standard input; no argument carries any of its text.
            Assert.Equal(AIRequest.ConnectionTest("Explain café 😀 and --allow-all as ordinary text").Text, input);
            Assert.DoesNotContain(start.ArgumentList, value => value.StartsWith("--prompt", StringComparison.Ordinal) || value == "-p" || value.Contains("Explain", StringComparison.Ordinal));
            Assert.DoesNotContain(start.ArgumentList, value => value.Contains("artificial-test-key", StringComparison.Ordinal));
            Assert.Equal("artificial-test-key", start.Environment["COPILOT_GITHUB_TOKEN"]);
            Assert.DoesNotContain("COPILOT_PROVIDER_API_KEY_COMMAND", start.Environment.Keys);
            Assert.DoesNotContain("COPILOT_ALLOW_ALL", start.Environment.Keys);
            Assert.DoesNotContain("COPILOT_SKILLS_DIRS", start.Environment.Keys);
            Assert.DoesNotContain("GITHUB_TOKEN", start.Environment.Keys);
            Assert.DoesNotContain("GH_TOKEN", start.Environment.Keys);
            var configuration = start.Environment["COPILOT_HOME"]!;
            using var settings = JsonDocument.Parse(File.ReadAllText(System.IO.Path.Combine(configuration, "settings.json")));
            Assert.True(settings.RootElement.GetProperty("disableAllHooks").GetBoolean());
            Assert.False(settings.RootElement.GetProperty("ide").GetProperty("autoConnect").GetBoolean());
            Assert.Empty(Directory.EnumerateFileSystemEntries(start.WorkingDirectory));
            Assert.Equal(Directory.GetParent(start.WorkingDirectory)!.FullName, Directory.GetParent(configuration)!.FullName);
            workingRoot = Directory.GetParent(configuration)!.FullName;
            return Task.FromResult(new CopilotProcessResult(0, "Reviewed output artificial-test-key"));
        });
        var output = await client.SendAsync(installed.Path, "auto", "artificial-test-key", "Explain café 😀 and --allow-all as ordinary text", TestContext.Current.CancellationToken);
        Assert.Equal("Reviewed output [redacted]", output);
        Assert.NotNull(workingRoot); Assert.False(Directory.Exists(workingRoot));
    }

    [Theory]
    [InlineData("@C:\\private\\file.md")]
    [InlineData("/shell Get-Content private.md")]
    [InlineData("!whoami")]
    [InlineData("$")]
    public async Task Attachment_and_CLI_command_syntax_is_rejected_before_starting_a_process(string message)
    {
        using var installed = new FakeExecutable(); var calls = 0;
        var client = new CopilotTextClient((_, _) => { calls++; return Task.FromResult(new CopilotProcessResult(0, "")); });
        await Assert.ThrowsAsync<ArgumentException>(() => client.SendAsync(installed.Path, "auto", "test-key", message, TestContext.Current.CancellationToken));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Only_native_Copilot_executables_are_accepted()
    {
        var calls = 0;
        var client = new CopilotTextClient((_, _) => { calls++; return Task.FromResult(new CopilotProcessResult(0, "")); });
        await Assert.ThrowsAsync<ArgumentException>(() => client.SendAsync("copilot.cmd", "auto", "test-key", "text", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => client.SendAsync("\\\\server\\share\\copilot.exe", "auto", "test-key", "text", TestContext.Current.CancellationToken));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Cancellation_reaches_the_process_boundary_and_cleans_private_state()
    {
        using var installed = new FakeExecutable(); using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        string? root = null;
        var client = new CopilotTextClient(async (start, token) =>
        {
            root = Directory.GetParent(start.WorkingDirectory)!.FullName;
            cancel.Cancel(); await Task.Delay(Timeout.Infinite, token); return new CopilotProcessResult(0, "");
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(installed.Path, "auto", "test-key", "reviewed text", cancel.Token));
        Assert.NotNull(root); Assert.False(Directory.Exists(root));
    }

    [Fact]
    public async Task CLI_failures_are_actionable_without_copying_raw_diagnostics()
    {
        using var installed = new FakeExecutable();
        var client = new CopilotTextClient((_, _) => Task.FromResult(new CopilotProcessResult(3, "private prompt secret-key")));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.SendAsync(installed.Path, "auto", "secret-key", "private prompt", TestContext.Current.CancellationToken));
        Assert.Contains("code 3", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("private prompt", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-key", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_large_complete_reply_is_not_rejected_at_the_old_fixed_output_boundary()
    {
        using var installed = new FakeExecutable();
        var client = new CopilotTextClient((_, _) => Task.FromResult(new CopilotProcessResult(0, new string('x', 524_289))));
        var reply = await client.SendAsync(installed.Path, "auto", "test-key", "reviewed text", TestContext.Current.CancellationToken);
        Assert.Equal(new string('x', 524_289), reply);
    }

    [AvaloniaFact]
    public async Task Send_request_uses_the_current_message_and_needs_no_separate_consent()
    {
        using var installed = new FakeExecutable(); using var fixture = new DesktopFixture(); var calls = 0;
        var client = new CopilotTextClient((_, _, _) => { calls++; return Task.FromResult(new CopilotProcessResult(0, "unexpected")); }, DiscoverTestModel);
        var window = new CopilotConnectionWindow(client); window.Show(fixture.Window);
        try
        {
            window.GetVisualDescendants().OfType<Expander>().Single(e => Equals(e.Header, "Advanced: installed CLI and safety limits")).IsExpanded = true;
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var fields = window.GetVisualDescendants().OfType<TextBox>().ToArray();
            fields.Single(t => AutomationProperties.GetName(t) == "Installed native copilot.exe").Text = installed.Path;
            fields.Single(t => AutomationProperties.GetName(t)?.StartsWith("GitHub token", StringComparison.Ordinal) == true).Text = "artificial-test-key";
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(window.GetVisualDescendants().OfType<CheckBox>());
            var connect = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Validate key"));
            connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForKeyAsync(window);
            for (var i = 0; i < 3; i++) window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Next")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.GetVisualDescendants().OfType<Expander>().Single(e => Equals(e.Header, "Try a message (optional)")).IsExpanded = true;
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            window.GetVisualDescendants().OfType<ProseBox>().Single(t => AutomationProperties.GetName(t) == "Exact reviewed text to send").Text = "Current text";
            Dispatcher.UIThread.RunJobs();
            var before = calls;
            var send = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Send request")); Assert.True(send.IsEnabled);
            Assert.Equal(1, before);
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (var pass = 0; pass < 100 && calls < 2; pass++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(10, TestContext.Current.CancellationToken); }
            Assert.Equal(2, calls);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Prompt_edits_keep_connection_validation_but_failed_retest_blocks_save()
    {
        using var installed = new FakeExecutable(); using var fixture = new DesktopFixture(); var calls = 0;
        var client = new CopilotTextClient((_, _, _) => Task.FromResult(++calls <= 2
            ? new CopilotProcessResult(0, "OK") : new CopilotProcessResult(3, "authentication failed")), DiscoverTestModel);
        var directory = System.IO.Path.GetDirectoryName(installed.Path)!;
        var window = new CopilotConnectionWindow(client, directory); window.Show(fixture.Window);
        try
        {
            window.GetVisualDescendants().OfType<Expander>().Single(e => Equals(e.Header, "Advanced: installed CLI and safety limits")).IsExpanded = true;
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            var fields = window.GetVisualDescendants().OfType<TextBox>().ToArray();
            fields.Single(t => AutomationProperties.GetName(t) == "Installed native copilot.exe").Text = installed.Path;
            fields.Single(t => AutomationProperties.GetName(t)?.StartsWith("GitHub token", StringComparison.Ordinal) == true).Text = "test-key";
            fields.Single(t => AutomationProperties.GetName(t) == "Integration connection name").Text = "My Copilot";
            Dispatcher.UIThread.RunJobs();
            Button Button(string content) => window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, content));
            void Click(string content) => Button(content).RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Click("Validate key");
            await WaitForKeyAsync(window);
            Click("Next"); Click("Next"); Click("Next"); Click("Validate connection");
            async Task Finish()
            {
                for (var pass = 0; pass < 100 && !Button("Validate connection").IsEnabled; pass++)
                { Dispatcher.UIThread.RunJobs(); await Task.Delay(10, TestContext.Current.CancellationToken); }
                Dispatcher.UIThread.RunJobs(); Assert.True(Button("Validate connection").IsEnabled);
            }
            await Finish();
            bool Has(string prefix) => window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.StartsWith(prefix, StringComparison.Ordinal) == true);
            Assert.True(Has("Validation passed."));
            window.GetVisualDescendants().OfType<Expander>().Single(e => Equals(e.Header, "Try a message (optional)")).IsExpanded = true; window.UpdateLayout(); Dispatcher.UIThread.RunJobs();
            window.GetVisualDescendants().OfType<ProseBox>().Single(t => AutomationProperties.GetName(t) == "Exact reviewed text to send").Text = "New question";
            Dispatcher.UIThread.RunJobs(); Assert.True(Has("Validation passed."));
            Click("Back");
            var budget = window.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == SendLimitField.LabelText);
            budget.Text = (AIConnectionRules.DefaultSendCharacters - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            Click("Next");
            Assert.False(Button("Save connection").IsEnabled);
            Click("Validate connection"); await Finish(); Assert.True(Has("Validation failed."));
            Click("Save connection"); Dispatcher.UIThread.RunJobs();
            Assert.True(Has("Validate these settings successfully before saving."));
            Assert.False(File.Exists(System.IO.Path.Combine(directory, "integration-connections.json")));
        }
        finally { window.Close(); }
    }

    private static Task<string> DiscoverTestModel(ProcessStartInfo _, CancellationToken token) =>
        Task.FromResult("""{"models":[{"id":"test-model"}]}""");

    private static async Task WaitForKeyAsync(Window window)
    {
        var next = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Next"));
        for (var pass = 0; pass < 100 && !next.IsEnabled; pass++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.True(next.IsEnabled);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
            t => t.Text?.StartsWith("Key is valid.", StringComparison.Ordinal) == true);
    }

    private sealed class FakeExecutable : IDisposable
    {
        private readonly string _root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tern-copilot-test-" + Guid.NewGuid().ToString("N"));
        public FakeExecutable() { Directory.CreateDirectory(_root); Path = System.IO.Path.Combine(_root, "copilot.exe"); File.WriteAllText(Path, "This is a fake test boundary, never an executable invocation."); }
        public string Path { get; }
        public void Dispose() { File.Delete(Path); Directory.Delete(_root); }
    }
}
