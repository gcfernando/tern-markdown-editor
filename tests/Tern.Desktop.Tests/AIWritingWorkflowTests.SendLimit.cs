using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Tern.App.Commands;
using Tern.App;
using Tern.Desktop.Services;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

/// <summary>Every AI request is sized by the selected connection's saved value.</summary>
public sealed partial class AIWritingWorkflowTests
{
    private const string ChatEndpoint = "https://example.test/v1/chat/completions", ModelsEndpoint = "https://example.test/v1/models";
    private static string ValidationText => AIRequest.ConnectionTest(AIConnectionClient.ValidationMessage).Text;
    private static bool HasPurpose(string text, AIPurpose purpose) => text.StartsWith("TERN INSTRUCTIONS (" + purpose + ")\n", StringComparison.Ordinal);

    private static AIWorkspaceService TwoLimits(string folder, Func<string, HttpResponseMessage>? reply = null, List<string>? sent = null)
    {
        new AIProfileStore(folder).Save([
            new(FirstId, "Server A", "chat-completions", ChatEndpoint, "model-one", DiscoveryEndpoint: ModelsEndpoint, SendCharacters: 50_000),
            new(SecondId, "Server B", "chat-completions", ChatEndpoint, "model-two", DiscoveryEndpoint: ModelsEndpoint, SendCharacters: 80_000),
        ]);
        var service = new AIWorkspaceService(folder, new CountingVault(), () => new AIConnectionClient(new Handler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get) return Models();
            var text = SentText(await request.Content!.ReadAsStringAsync(token));
            sent?.Add(text);
            return reply?.Invoke(text) ?? Reply("Answer");
        })));
        service.Reload();
        return service;
    }

    private static string SentText(string body)
    {
        using var json = JsonDocument.Parse(body);
        return AIWire.Text(json.RootElement);
    }

    private static (AIWorkspaceService Service, IntegrationProfileStore Store) TwoCopilotLimits(string folder, List<string> sent, Func<string, string>? reply = null)
    {
        var executable = Path.Combine(folder, "native", "copilot.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, "Synthetic fixture; the injected process runner never starts this file.");
        var vault = new SendLimitVault();
        var store = new IntegrationProfileStore(folder, vault);
        store.Save(new(FirstId, "copilot", "Server A", executable, SendCharacters: 50_000), "synthetic-copilot-key");
        store.Save(new(SecondId, "copilot", "Server B", executable, SendCharacters: 80_000), "synthetic-copilot-key");
        var service = new AIWorkspaceService(folder, vault, createCopilotClient: () => new CopilotTextClient((start, input, _) =>
        {
            Assert.Equal(executable, start.FileName);
            Assert.True(start.RedirectStandardInput);
            Assert.DoesNotContain(input, start.ArgumentList);
            sent.Add(input);
            return Task.FromResult(new CopilotProcessResult(0, reply?.Invoke(input) ?? "Answer"));
        }));
        service.Reload();
        return (service, store);
    }

    private sealed class SendLimitVault : IAICredentialStore
    {
        private readonly Dictionary<string, string> _values = [];
        public string? Read(string id) => _values.GetValueOrDefault(id);
        public void Save(string id, string secret) => _values[id] = secret;
        public void Remove(string id) => _values.Remove(id);
    }

    private sealed class SendLimitProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    [Fact]
    public async Task Oversized_writing_text_is_split_in_order_without_losing_content_or_model_list_calls()
    {
        using var folder = new ReviewFolder();
        var sent = new List<string>();
        var lists = 0;
        new AIProfileStore(folder.Path).Save([new(SecondId, "Server B", "chat-completions", ChatEndpoint, "model-two", DiscoveryEndpoint: ModelsEndpoint, SendCharacters: 20_000)]);
        var service = new AIWorkspaceService(folder.Path, new CountingVault(), () => new AIConnectionClient(new Handler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get) { lists++; return Models(); }
            var body = await request.Content!.ReadAsStringAsync(token);
            lock (sent) sent.Add(SentText(body));
            using var json = JsonDocument.Parse(body);
            var user = json.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!;
            var document = JsonElement.Parse(user[(user.IndexOf('{'))..]).GetProperty("document").GetString()!;
            return Reply(document);
        })));
        service.Reload();
        var text = string.Concat(Enumerable.Range(0, 400).Select(i => $"Line {i} " + new string('w', 480) + "\n\n"));

        var result = await service.SendLargeWritingAsync(SecondId, "Fix", text, false, false, () => true, TestContext.Current.CancellationToken);

        Assert.Equal(text, result);
        Assert.True(sent.Count > 1);
        Assert.All(sent, part => Assert.True(part.Length <= 20_000));
        Assert.Equal(0, lists);
    }

    [AvaloniaFact]
    public async Task Copilot_writing_keeps_note_email_addresses_and_still_blocks_instruction_mentions()
    {
        var sent = new List<string>();
        using var f = new DesktopFixture(directory => TwoCopilotLimits(directory, sent,
            _ => "Contact qa＠example.test. Improved.").Service);
        f.Window.AIWorkspace.Select(FirstId);
        var note = f.Shell.NewDocument("Contact qa@example.test.");
        Pump(f.Window);
        f.Window.ShowAIWritingPrompt(); Pump(f.Window);
        var panel = f.Window.WritingPanel!;
        var instruction = Find<ProseBox>(panel, "AI writing question");
        var send = Find<Button>(panel, "Generate AI suggestion");
        instruction.Text = "Ask @someone"; Pump(f.Window);
        Assert.False(send.IsEnabled);
        Assert.Empty(sent);

        instruction.Text = "Proofread"; Pump(f.Window);
        Assert.True(send.IsEnabled);
        Click(send);
        var review = await WaitForReview(f);
        var message = Assert.Single(sent, text => text != ValidationText);
        Assert.DoesNotContain('@', message);
        Assert.Contains("qa＠example.test", message);
        Click(ButtonNamed(review, "Apply changes"));
        Assert.Equal("Contact qa@example.test. Improved.", note.CurrentText);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Lowering_the_saved_limit_during_progress_never_sends_an_oversized_request(bool copilot, bool finalCallback)
    {
        using var folder = new ReviewFolder();
        var sent = new List<string>();
        AIWorkspaceService service;
        Action lowerLimit;
        if (copilot)
        {
            var fixture = TwoCopilotLimits(folder.Path, sent);
            service = fixture.Service;
            lowerLimit = () => fixture.Store.Save(fixture.Store.Load().Single(profile => profile.Id == SecondId) with { SendCharacters = 50_000 }, "synthetic-copilot-key");
        }
        else
        {
            service = TwoLimits(folder.Path, sent: sent);
            var store = new AIProfileStore(folder.Path);
            lowerLimit = () => store.Save(store.Load().Select(profile => profile.Id == SecondId ? profile with { SendCharacters = 50_000 } : profile).ToArray());
        }
        var changed = false;
        var contacting = false;
        void ChangeLimit()
        {
            lowerLimit();
            changed = true;
        }
        var progress = new SendLimitProgress(phase =>
        {
            if (phase.StartsWith("Contacting", StringComparison.Ordinal))
            {
                contacting = true;
                if (!finalCallback) ChangeLimit();
            }
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.SendWritingAsync(SecondId,
            new string('x', 60_000), () =>
            {
                if (contacting && finalCallback && !changed) ChangeLimit();
                return true;
            }, TestContext.Current.CancellationToken, progress));

        Assert.True(changed);
        Assert.Equal(AIWorkspaceService.TooMuchText(AIRequest.CurrentText(new string('x', 60_000)).CharacterCount, "Server B", 50_000), error.Message);
        Assert.DoesNotContain(sent, text => text != ValidationText);
        Assert.Empty(sent);
    }

    [Theory]
    [InlineData(50_000, false)]
    [InlineData(80_000, false)]
    [InlineData(50_000, true)]
    [InlineData(80_000, true)]
    public async Task Central_Copilot_transport_uses_the_saved_value_and_standard_input(int limit, bool writing)
    {
        using var folder = new ReviewFolder();
        var sent = new List<string>();
        var (service, _) = TwoCopilotLimits(folder.Path, sent);
        var id = limit == 50_000 ? FirstId : SecondId;
        var text = new string('é', limit - AIRequest.CurrentText("").CharacterCount);
        Task<string> Send(string message) => writing
            ? service.SendWritingAsync(id, message, () => true, TestContext.Current.CancellationToken)
            : service.SendAsync(id, message, TestContext.Current.CancellationToken);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(text + "x"));
        Assert.Contains($"accepts {AIConnectionRules.FormatSendCharacters(limit)}", error.Message);
        Assert.Empty(sent);
        Assert.Equal("Answer", await Send(text));
        Assert.Equal(AIRequest.CurrentText(text).Text, Assert.Single(sent, message => message != ValidationText));
        Assert.All(sent, message => Assert.InRange(message.Length, 1, limit));
        Assert.Single(sent);
    }

    [Theory]
    [InlineData('x')]
    [InlineData('é')]
    [InlineData('漢')]
    public async Task Two_connections_each_use_their_own_saved_value(char character)
    {
        using var folder = new ReviewFolder();
        var sent = new List<string>();
        var service = TwoLimits(folder.Path, sent: sent);
        var text = new string(character, 60_000);

        Assert.Equal(50_000, service.SendCharactersFor(FirstId));
        Assert.Equal(80_000, service.SendCharactersFor(SecondId));
        Assert.Equal(AIWorkspaceService.TooMuchText(AIRequest.CurrentText(text).CharacterCount, "Server A", 50_000), service.WritingValidationError(FirstId, text));
        Assert.Null(service.WritingValidationError(SecondId, text));
        var blocked = await Assert.ThrowsAsync<InvalidOperationException>(() => service.SendWritingAsync(FirstId, text, () => true, CancellationToken.None));
        Assert.Contains("Server A accepts 50,000", blocked.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SendAsync(FirstId, text, CancellationToken.None));
        Assert.Empty(sent);

        Assert.Equal("Answer", await service.SendWritingAsync(SecondId, text, () => true, CancellationToken.None));
        Assert.Equal(AIRequest.CurrentText(text).CharacterCount, Assert.Single(sent).Length);
    }

    [Fact]
    public void Copilot_uses_its_saved_value_before_anything_starts()
    {
        using var folder = new ReviewFolder();
        var vault = new CountingVault();
        var id = Guid.NewGuid().ToString("N");
        new IntegrationProfileStore(folder.Path, vault).Save(new IntegrationProfile(id, "copilot", "Copilot", Path.Combine(folder.Path, "copilot.exe"), SendCharacters: 50_000), "");
        var service = new AIWorkspaceService(folder.Path, vault, createCopilotClient: () => throw new InvalidOperationException("Nothing may start."));
        service.Reload();
        Assert.Equal(AIWorkspaceService.TooMuchText(AIRequest.CurrentText(new string('x', 50_001)).CharacterCount, "Copilot", 50_000),
            service.WritingValidationError(id, new string('x', 50_001)));
    }

    [Fact]
    public void No_ai_feature_can_send_around_the_central_limit()
    {
        var src = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src"));
        var files = Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories).Where(path => !Regex.IsMatch(path, @"[\\/](bin|obj)[\\/]")).ToArray();
        Assert.NotEmpty(files);
        var direct = new Regex(@"\b(?:client|_client|copilotClient)\.SendAsync\(|CreateCopilot\(\)\.SendAsync\(", RegexOptions.CultureInvariant);
        var allowed = new[] { "AIWorkspaceService.cs", "AIConnectionClient.cs", "CopilotConnectionWindow.cs" };
        var bypass = files.Where(path => !allowed.Contains(Path.GetFileName(path)) && direct.IsMatch(File.ReadAllText(path))).Select(Path.GetFileName).ToArray();
        Assert.Empty(bypass);
        Assert.Contains("AIWorkspaceService.TooMuchText(", File.ReadAllText(Assert.Single(files, path => Path.GetFileName(path) == "CopilotConnectionWindow.cs")));
        var oldLimits = new Regex(@"MaximumMessageCharacters|MaximumPromptCharacters|KnowledgeContextLimit|KnowledgeSourceLimit|ContextCharacters|KnowledgeReportBuilder\.MaximumNoteCharacters|MaximumParts", RegexOptions.CultureInvariant);
        Assert.Empty(files.Where(path => oldLimits.IsMatch(File.ReadAllText(path))).Select(Path.GetFileName));
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Help_questions_fit_the_connection_value(bool copilot)
    {
        var registry = CommandRegistry.CreateDefault();
        var message = GuideQuestionPrompt.Build(registry, "How do I export a PDF?", copilot, AIConnectionRules.MinimumSendCharacters);
        Assert.InRange(message.Length, 1, AIConnectionRules.MinimumSendCharacters);
        Assert.EndsWith("How do I export a PDF?", message);
    }

    [Theory]
    [InlineData(413, "{}", true)]
    [InlineData(400, """{"error":{"code":"context_length_exceeded","message":"maximum context length"}}""", true)]
    [InlineData(400, """{"error":{"type":"invalid_request_error","message":"prompt is too long: 300000 tokens"}}""", true)]
    [InlineData(429, """{"error":{"message":"Request too large for model"}}""", true)]
    [InlineData(429, """{"error":{"message":"Slow down"}}""", false)]
    [InlineData(400, """{"error":{"message":"Unknown field"}}""", false)]
    [InlineData(401, """{"error":{"message":"too long ago"}}""", false)]
    public void Size_rejections_are_recognized_and_never_become_a_wait(int status, string body, bool expected)
    {
        var error = AIServiceException.From(status, body, "secret", retryAt: DateTimeOffset.UtcNow.AddMinutes(1));
        Assert.Equal(expected, AIWorkspaceService.IsSizeRejection(error));
        if (expected) Assert.Null(error.RetryAt);
    }

    [AvaloniaTheory]
    [InlineData(50_000, "Entire document")]
    [InlineData(80_000, "Entire document")]
    [InlineData(50_000, "Selected text")]
    [InlineData(80_000, "Selected text")]
    [InlineData(50_000, "Instruction only")]
    [InlineData(80_000, "Instruction only")]
    public async Task Every_writing_scope_uses_the_selected_limit_without_splitting(int limit, string scope)
    {
        var sent = new List<string>();
        using var f = new DesktopFixture(directory => TwoLimits(directory, sent: sent));
        f.Window.AIWorkspace.Select(limit == 50_000 ? FirstId : SecondId);
        var text = new string('é', limit - 4_000);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var note = f.Shell.NewDocument(scope == "Instruction only" ? "Keep the note" : text);
        Pump(f.Window);
        var editorReady = clock.Elapsed;
        if (scope == "Selected text") f.Window.Editor.Select(0, text.Length);
        f.Window.ShowAIWritingPrompt(preferredScope: scope); Pump(f.Window);
        var panel = f.Window.WritingPanel!;
        Find<ProseBox>(panel, "AI writing question").Text = scope == "Instruction only" ? "Write " + text : "Improve";
        Pump(f.Window);
        var promptReady = clock.Elapsed;
        var before = note.CurrentText;
        var send = Find<Button>(panel, "Generate AI suggestion");
        Assert.True(send.IsEnabled);
        Click(send);
        await WaitForReview(f);
        TestContext.Current.TestOutputHelper?.WriteLine($"Editor: {editorReady.TotalMilliseconds:F1} ms; prompt: {(promptReady - editorReady).TotalMilliseconds:F1} ms; generation/review: {(clock.Elapsed - promptReady).TotalMilliseconds:F1} ms.");
        Assert.Single(sent, message => message != ValidationText);
        Assert.All(sent, message => Assert.InRange(message.Length, 1, limit));
        Assert.Contains(sent, message => message.Contains(text, StringComparison.Ordinal));
        Assert.Equal(before, note.CurrentText);
    }

    [AvaloniaTheory]
    [InlineData(50_000)]
    [InlineData(80_000)]
    public async Task Help_and_Learn_questions_use_the_selected_saved_value_and_warn_before_sending(int limit)
    {
        var sent = new List<string>();
        using var f = new DesktopFixture(directory => TwoLimits(directory, sent: sent));
        var service = f.Window.AIWorkspace;
        using var tutor = new HelpTutorView(service, f.Shell.Registry, () => Task.CompletedTask, null, null, _ => { }, null);
        var selected = service.Connections.Single(connection => connection.SendCharacters == limit);
        tutor.Connections.SelectedItem = selected;
        tutor.Question.Text = "How do I export a PDF? " + new string('é', limit - 4_000);
        Pump(f.Window);
        await Until(() => tutor.SendButton.IsEnabled);
        Assert.True(tutor.SendButton.IsEnabled);
        Click(tutor.SendButton);
        await Until(() => sent.Count > 0 && tutor.SendButton.IsEnabled);
        Assert.All(sent, text => Assert.InRange(text.Length, limit - 4_000, limit));
        var calls = sent.Count;
        tutor.Question.Text = "How do I export a PDF? " + new string('é', limit);
        Pump(f.Window);
        await Until(() => ToolTip.GetTip(tutor.SendButton)?.ToString()?.Contains("too long", StringComparison.Ordinal) == true);
        Assert.False(tutor.SendButton.IsEnabled);
        Assert.Contains("too long", ToolTip.GetTip(tutor.SendButton)?.ToString());
        Assert.Equal(calls, sent.Count);
    }
}
