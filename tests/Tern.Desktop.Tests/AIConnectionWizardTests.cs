using System.Net;
using System.Net.Http;
using System.Text.Json;
using Tern.App;
using Tern.App.AI;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.Desktop.Services;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed class AIConnectionWizardTests
{
    private static readonly string[] ExpectedMessageRoles = ["system", "user"];

    [AvaloniaTheory]
    [InlineData(650, 540)]
    [InlineData(1100, 770)]
    public async Task Saved_profile_errors_align_with_help_and_open_the_exact_error(int width, int height)
    {
        using var fixture = new DesktopFixture();
        var directory = fixture.Shell.Paths.SettingsDirectory;
        File.WriteAllText(new AIProfileStore(directory).FilePath, "{ broken");
        using var window = new AIConnectionsWindow(directory, new Vault()) { Width = width, Height = height };
        window.Show(fixture.Window);
        Pump(window);
        var status = Find<TextBlock>(window, "AI connection status");
        var help = Assert.Single(window.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Help with this error"));
        Assert.True(help.IsEffectivelyVisible);
        var helpOrigin = help.TranslatePoint(default, window)!.Value;
        var errorOrigin = status.TranslatePoint(default, window)!.Value;
        Assert.InRange(Math.Abs(helpOrigin.X - errorOrigin.X), 0, 1);
        Assert.True(errorOrigin.Y >= helpOrigin.Y + help.Bounds.Height);
        Assert.True(status.Bounds.Width > 0);
        Assert.Equal(Avalonia.Media.TextWrapping.Wrap, status.TextWrapping);

        Click(help);
        var guide = Assert.Single(window.OwnedWindows.OfType<HelpWindow>());
        Pump(guide);
        var tutor = Assert.Single(guide.GetVisualDescendants().OfType<HelpTutorView>());
        Assert.Contains("on Start", tutor.Question.Text);
        Assert.Contains(status.Text!, tutor.Question.Text);
        for (var attempt = 0; attempt < 50 && !tutor.Transcript.IsVisible; attempt++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            Pump(guide);
        }
        Assert.Contains("known-good backup", tutor.Transcript.Text);
        Assert.Contains("%APPDATA%", tutor.Transcript.Text);
        Assert.Contains("ai-connections.json", tutor.Transcript.Text);
        Assert.Contains("Check writing connection", tutor.Transcript.Text);
        var relatedGuides = Assert.Single(tutor.GetVisualDescendants().OfType<Expander>(), control =>
            Equals(control.Header, "Related installed guides"));
        Assert.True(relatedGuides.IsEffectivelyVisible);
        relatedGuides.IsExpanded = true;
        Pump(guide);
        var reference = Assert.Single(tutor.GetVisualDescendants().OfType<Button>(), button =>
            Equals(button.Content, "Show lesson · Recover saved AI, Copilot and MCP connection settings"));
        Click(reference);
        Pump(guide);
        Assert.Contains(guide.GetVisualDescendants().OfType<TextBlock>(), block =>
            block.IsEffectivelyVisible && block.Text?.Contains("Recover saved AI, Copilot and MCP connection settings", StringComparison.Ordinal) == true);
        guide.Close();
        window.Close();
    }

    [AvaloniaFact]
    public void Activity_keeps_a_plain_language_explanation_when_saved_connections_cannot_be_read()
    {
        using var fixture = new DesktopFixture(directory =>
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(new AIProfileStore(directory).FilePath, "{ invalid");
            return new AIWorkspaceService(directory, new Vault());
        });

        var failure = Assert.Single(fixture.Shell.Activities.Items, item => item.ShowDetailsInline);
        Assert.Equal(Tern.App.Shell.ActivityState.Failed, failure.State);
        Assert.Contains("invalid or unsupported format", failure.Details);
        Assert.Contains("original files were kept", failure.Details);
        Assert.Equal("Help with this error", Assert.Single(failure.Actions).Label);
    }

    [AvaloniaFact]
    public void New_connection_starts_with_the_active_service_and_its_own_defaults()
    {
        using var fixture = new DesktopFixture();
        var service = AIServices.Get("xai");
        var profile = Profile() with { ServiceId = service.Id, Endpoint = service.Endpoint, Name = service.Name };
        new AIProfileStore(fixture.Shell.Paths.SettingsDirectory).Save([profile]);
        var vault = new Vault();
        vault.Save(profile.Id, "previous-account-secret");
        using var window = new AIConnectionsWindow(fixture.Shell.Paths.SettingsDirectory, vault, activeConnectionId: profile.Id);
        window.Show(fixture.Window);
        Pump(window);
        Click(Find<Button>(window, "Next step"));
        Pump(window);
        Assert.Equal(service.Name, Find<ListBox>(window, "AI services").SelectedItem);
        Next(window);
        Assert.Equal(service.Name + " 2", Find<TextBox>(window, "Connection name").Text);
        Assert.True(string.IsNullOrEmpty(Find<TextBox>(window, "API key (saved only when you choose Save connection)").Text));
        Advanced(window);
        Assert.Equal(service.ModelsEndpoint, Find<TextBox>(window, "Model discovery URL").Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Service_selection_fills_connection_defaults_and_starts_reasoning_at_provider_default()
    {
        using var fixture = new DesktopFixture();
        var provider = AIConfig.Current.Providers.Single(p => p.Id == "openai");
        string fast = Guid.NewGuid().ToString("N"), smart = Guid.NewGuid().ToString("N");
        using var window = Create(fixture, (_, _) => Task.FromResult(Json(JsonSerializer.Serialize(new
        {
            data = new[] { new { id = fast, max_input_tokens = 16000 }, new { id = smart, max_input_tokens = 32000 } }
        }))));
        Click(Find<Button>(window, "Next step")); Pump(window);
        var services = Find<ListBox>(window, "AI services");
        var names = services.Items.Cast<string>().ToArray();
        Assert.Equal(names.Order(StringComparer.CurrentCultureIgnoreCase), names);
        services.SelectedItem = AIServices.Get("ollama").Name;
        Assert.Equal(services.SelectedItem, Find<ComboBox>(window, "AI service preset").SelectedItem);
        services.SelectedItem = provider.Name;
        Next(window); Advanced(window);
        var address = Find<TextBox>(window, "Model discovery URL");
        Assert.Equal(provider.ModelsEndpoint, address.Text);
        Assert.Equal("300", Find<TextBox>(window, "Request timeout in seconds (blank uses connection settings)").Text);
        var features = window.GetVisualDescendants().OfType<Expander>().Single(e => Equals(e.Header, "How Tern asks for each feature (view only)"));
        Assert.Equal(Avalonia.Layout.HorizontalAlignment.Stretch, features.HorizontalAlignment);
        Find<TextBox>(window, "API key (saved only when you choose Save connection)").Text = "synthetic";
        Click(Find<Button>(window, "Validate key"));
        await Until(() => Find<Button>(window, "Next step").IsEnabled);
        Next(window);
        Assert.Equal(fast, Find<TextBox>(window, "Fast model").Text);
        Assert.Equal(smart, Find<TextBox>(window, "Smart model").Text);
        var reasoning = Find<ComboBox>(window, "Reasoning effort");
        var selected = Assert.IsType<ComboBoxItem>(reasoning.SelectedItem).Content!.ToString();
        Assert.Equal("Provider default", selected);
        Assert.Equal("", Assert.IsType<ComboBoxItem>(reasoning.SelectedItem).Tag);
        Assert.DoesNotContain(reasoning.Items.OfType<ComboBoxItem>(), item => item.Tag is null);
        Assert.All(reasoning.Items.OfType<ComboBoxItem>().Where(item => item.Tag is string { Length: > 0 }), item =>
            Assert.Equal(AIConnectionRules.ReasoningLabel((string)item.Tag!), item.Content));
        window.Close();
    }

    [AvaloniaFact]
    public void Manually_entered_models_keep_provider_default_until_capabilities_are_reported()
    {
        using var fixture = new DesktopFixture();
        int calls = 0;
        using var window = Create(fixture, (_, _) => { calls++; return Task.FromResult(Json("{}")); });
        Next(window);
        Find<ComboBox>(window, "AI service preset").SelectedItem = AIServices.Get("perplexity").Name;
        Find<TextBox>(window, "API key (saved only when you choose Save connection)").Text = "synthetic";
        window.AssumeConnectedForTests();
        Next(window);
        Find<TextBox>(window, "Smart model").Text = Guid.NewGuid().ToString("N");
        Pump(window);
        var reasoning = Find<ComboBox>(window, "Reasoning effort");
        Assert.True(reasoning.IsEnabled);
        Assert.Equal("Provider default", Assert.IsType<ComboBoxItem>(reasoning.SelectedItem).Content);
        Assert.Equal(2, reasoning.ItemCount);
        Next(window); Back(window);
        Assert.Equal("", Assert.IsType<ComboBoxItem>(reasoning.SelectedItem).Tag);
        Assert.Equal(0, calls);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Custom_reasoning_is_tested_and_saved_when_the_model_list_has_no_enum()
    {
        using var fixture = new DesktopFixture();
        var chosen = Guid.NewGuid().ToString("N");
        var requests = new List<string>();
        var vault = new Vault();
        using var window = Create(fixture, async (request, token) =>
        {
            var body = await request.Content!.ReadAsStringAsync(token);
            requests.Add(body);
            if (JsonElement.Parse(body).GetProperty("reasoning_effort").GetString() == "rejected")
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("""{"error":{"message":"Unsupported effort"}}""") };
            return Json("""{"choices":[{"message":{"content":"OK"}}]}""");
        }, vault);
        Next(window); Fill(window); Next(window);
        var reasoning = Find<ComboBox>(window, "Reasoning effort");
        reasoning.SelectedItem = reasoning.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Content, "Custom"));
        var custom = Find<TextBox>(window, "Provider reasoning value");
        Assert.True(Find<Button>(window, "Validate reasoning").IsEnabled);
        Click(Find<Button>(window, "Validate reasoning"));
        Assert.Empty(requests);
        Assert.False(Find<Button>(window, "Next step").IsEnabled);
        custom.Text = "rejected";
        Click(Find<Button>(window, "Validate reasoning"));
        await Until(() => Find<TextBlock>(window, "AI connection status").Text?.Contains("Try Provider default", StringComparison.Ordinal) == true);
        Assert.False(Find<Button>(window, "Next step").IsEnabled);
        custom.Text = chosen;
        Pump(window);
        Assert.True(reasoning.IsEnabled);
        Assert.False(Find<Button>(window, "Next step").IsEnabled);
        Click(Find<Button>(window, "Validate reasoning"));
        await Until(() => Find<Button>(window, "Next step").IsEnabled);
        Next(window); Next(window);
        Click(Find<Button>(window, "Validate AI connection"));
        await Until(() => Find<Button>(window, "Save connection").IsEnabled);
        Assert.Equal(3, requests.Count);
        Assert.All(requests.Skip(1), body => Assert.Equal(chosen, JsonElement.Parse(body).GetProperty("reasoning_effort").GetString()));
        Click(Find<Button>(window, "Save connection"));
        var saved = Assert.Single(new AIProfileStore(fixture.Shell.Paths.SettingsDirectory).Load());
        Assert.Equal(chosen, saved.ReasoningEffort);
        Assert.Equal(chosen, saved.Bind(AIRequest.ConnectionTest("Test")).ReasoningEffort);
        window.Close();
        using var loaded = Create(fixture, (_, _) => throw new InvalidOperationException("Reopening must use saved settings."), vault);
        Find<ComboBox>(loaded, "Saved AI connections").SelectedIndex = 0;
        Pump(loaded);
        Assert.Equal("Custom", Assert.IsType<ComboBoxItem>(Find<ComboBox>(loaded, "Reasoning effort").SelectedItem).Content);
        Assert.Equal(chosen, Find<TextBox>(loaded, "Provider reasoning value").Text);
        loaded.Close();
    }

    [AvaloniaFact]
    public void Recommendation_remains_visible_without_a_catalog_and_explains_the_required_action()
    {
        using var fixture = new DesktopFixture();
        using var window = Create(fixture, (_, _) => Task.FromResult(Json("{}")));
        Next(window); Fill(window); Next(window);
        var recommend = Find<Button>(window, "Use recommended Fast and Smart models");
        Assert.True(recommend.IsEffectivelyVisible);
        Click(recommend);
        Assert.Contains("No model catalog is loaded", Find<TextBlock>(window, "AI connection status").Text);
        var reasoning = Find<ComboBox>(window, "Reasoning effort");
        Assert.True(reasoning.IsEnabled);
        Assert.Equal("Provider default", Assert.IsType<ComboBoxItem>(reasoning.SelectedItem).Content);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Model_search_uses_keyboard_input_and_recommendation_restores_the_pair()
    {
        using var fixture = new DesktopFixture();
        string[] models = ["alpha-fast", "beta-smart", "gamma-match"];
        using var window = Create(fixture, (_, _) => Task.FromResult(Json(JsonSerializer.Serialize(new
        {
            data = models.Select((id, index) => new { id, max_input_tokens = 20000 * (index + 1) })
        }))));
        Next(window);
        Find<TextBox>(window, "API key (saved only when you choose Save connection)").Text = "synthetic";
        Click(Find<Button>(window, "Validate key"));
        await Until(() => Find<Button>(window, "Next step").IsEnabled);
        Next(window);
        var picker = Find<AutoCompleteBox>(window, "Fast model choice");
        Click(picker.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Browse")));
        await Until(() => picker.IsDropDownOpen);
        Assert.Equal("alpha-fast", Find<TextBox>(window, "Fast model").Text);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Pump(window);
        Assert.Equal("alpha-fast", picker.Text);
        var input = picker.GetVisualDescendants().OfType<TextBox>().Single();
        input.Focus();
        input.SelectAll();
        window.KeyTextInput("match");
        await Until(() => picker.IsDropDownOpen);
        Assert.Equal("match", picker.Text);
        Assert.Equal("match", Find<TextBox>(window, "Fast model").Text);
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Pump(window);
        Assert.Equal("gamma-match", Find<TextBox>(window, "Fast model").Text);
        var reasoning = Find<ComboBox>(window, "Reasoning effort");
        reasoning.SelectedItem = reasoning.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Content, "Custom"));
        Find<TextBox>(window, "Provider reasoning value").Text = "user-value";
        Click(Find<Button>(window, "Use recommended Fast and Smart models"));
        Pump(window);
        Assert.Equal("alpha-fast", picker.Text);
        Assert.Equal("gamma-match", Find<TextBox>(window, "Smart model").Text);
        Assert.Equal("Provider default", Assert.IsType<ComboBoxItem>(reasoning.SelectedItem).Content);
        Click(Find<Button>(window, "Use recommended Fast and Smart models"));
        Assert.Contains("already selected", Find<TextBlock>(window, "AI connection status").Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Native_model_detail_failure_keeps_discovered_models_and_manual_retry_loads_the_controls()
    {
        using var fixture = new DesktopFixture();
        string model = Guid.NewGuid().ToString("N");
        bool unavailable = true;
        int inspections = 0;
        using var window = Create(fixture, (request, _) =>
        {
            if (request.Method == HttpMethod.Get)
                return Task.FromResult(Json(JsonSerializer.Serialize(new { models = new[] { new { name = model } } })));
            Assert.Equal("/api/show", request.RequestUri!.AbsolutePath);
            inspections++;
            return Task.FromResult(unavailable
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") }
                : Json("""{"capabilities":["completion"],"thinking":{"values":[true,false]}}"""));
        });
        Click(Find<Button>(window, "Next step")); Pump(window);
        Find<ListBox>(window, "AI services").SelectedItem = AIServices.Get("ollama").Name;
        Next(window);
        Click(Find<Button>(window, "Validate key"));
        await Until(() => Find<Button>(window, "Next step").IsEnabled);
        Assert.Equal(1, inspections);
        Assert.Contains("Model details could not be read", Find<TextBlock>(window, "AI connection status").Text);
        Next(window);
        Assert.Equal(model, Find<TextBox>(window, "Fast model").Text);
        var reasoning = Find<ComboBox>(window, "Reasoning effort");
        Assert.True(reasoning.IsEnabled);
        unavailable = false;
        var inspect = Find<Button>(window, "Read selected model details");
        Click(inspect);
        await Until(() => inspect.IsEnabled && reasoning.IsEnabled);
        Assert.Equal(2, inspections);
        Assert.Equal("Provider default", Assert.IsType<ComboBoxItem>(reasoning.SelectedItem).Content);
        Assert.Equal(4, reasoning.ItemCount);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Saving_and_reloading_a_tested_profile_stores_no_message_and_makes_no_extra_request()
    {
        using var f = new DesktopFixture(); var calls = 0; var vault = new Vault();
        using (var window = Create(f, (_, _) => { calls++; return Task.FromResult(Json("{\"choices\":[{\"message\":{\"content\":\"OK\"}}]}")); }, vault))
        {
            Next(window); Fill(window);
            Find<TextBox>(window, "Connection name").Text = "Tested service";
            window.AssumeConnectedForTests();
            Next(window); Next(window); Next(window);
            Assert.False(Find<Button>(window, "Save connection").IsEnabled);
            Click(Find<Button>(window, "Validate AI connection"));
            await Until(() => Find<Button>(window, "Save connection").IsEnabled);
            Assert.Equal(1, calls);
            Click(Find<Button>(window, "Save connection"));
            Assert.Contains("Connection saved", Find<TextBlock>(window, "AI connection status").Text, StringComparison.Ordinal);
            Assert.Equal(1, calls);
            var metadata = File.ReadAllText(new AIProfileStore(f.Shell.Paths.SettingsDirectory).FilePath);
            Assert.DoesNotContain("test-only-key", metadata, StringComparison.Ordinal);
            window.Close();
        }
        using var loaded = Create(f, (_, _) => { calls++; return Task.FromResult(Json("{}")); }, vault);
        Find<ComboBox>(loaded, "Saved AI connections").SelectedIndex = 0; Pump(loaded);
        Assert.Equal(1, calls);
        Assert.Empty(Find<TextBox>(loaded, "API key (saved only when you choose Save connection)").Text!);
        loaded.Close();
    }
    [AvaloniaFact]
    public void Required_fields_gate_validation_and_review_only_offers_the_generation_probe()
    {
        using var f = new DesktopFixture(); var calls = 0;
        using var window = Create(f, (_, _) => { calls++; return Task.FromResult(Json("{}")); });
        Next(window); Next(window);
        Assert.StartsWith("Step 2", Find<TextBlock>(window, "AI setup step").Text, StringComparison.Ordinal);
        Assert.True(Find<TextBlock>(window, "AI credential error").IsVisible);
        Fill(window); Next(window); Next(window); Next(window);
        Assert.Contains("Model not verified", Find<TextBlock>(window, "AI validation status").Text, StringComparison.Ordinal);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Expander>(), e => Equals(e.Header, "Try a message (optional)"));
        Assert.Equal(0, calls);
        window.Close();
    }

    [AvaloniaFact]
    public void Custom_endpoint_overrides_reset_and_provider_switches_resolve_unsaved_edits()
    {
        using var f = new DesktopFixture(); var discard = false; var decisions = 0;
        using var window = new AIConnectionsWindow(f.Shell.Paths.SettingsDirectory, new Vault(),
            confirmDiscard: _ => { decisions++; return Task.FromResult(discard); });
        window.Show(f.Window); Next(window); Advanced(window);
        var custom = Find<CheckBox>(window, "Use custom AI endpoint");
        custom.IsChecked = true;
        var endpoint = Find<TextBox>(window, "Full AI endpoint"); endpoint.Text = "https://custom.test/team/chat";
        custom.IsChecked = false;
        Assert.Equal(AIServices.Get("openai").Endpoint, endpoint.Text);
        custom.IsChecked = true;
        Assert.Equal("https://custom.test/team/chat", endpoint.Text);
        Find<ComboBox>(window, "AI service preset").SelectedIndex = 1;
        Assert.Equal(1, decisions);
        Assert.Equal("OpenAI API", Find<ComboBox>(window, "AI service preset").SelectedItem);
        Assert.Equal("https://custom.test/team/chat", endpoint.Text);
        Find<TextBox>(window, "API key (saved only when you choose Save connection)").Text = "test-openai-key";
        discard = true; Find<ComboBox>(window, "AI service preset").SelectedIndex = 1;
        Assert.Equal(AIServices.Get("anthropic").Endpoint, endpoint.Text);
        Assert.Empty(Find<TextBox>(window, "API key (saved only when you choose Save connection)").Text!);
        Assert.Contains("Anthropic", Assert.IsType<string>(Find<ComboBox>(window, "AI provider protocol").SelectedItem), StringComparison.Ordinal);
        Advanced(window); custom.IsChecked = true; endpoint.Text = "https://custom.test/messages";
        Click(Find<Button>(window, "Reset AI endpoint to default"));
        Assert.False(custom.IsChecked);
        Assert.Equal(AIServices.Get("anthropic").Endpoint, endpoint.Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Saved_custom_urls_and_blank_stored_credentials_survive_rename_and_deletion_can_be_canceled()
    {
        using var f = new DesktopFixture(); var vault = new Vault(); var delete = false;
        var profile = Profile() with { Endpoint = "https://custom.test/team/chat", UseCustomEndpoint = true, ServiceId = "openai" };
        var store = new AIProfileStore(f.Shell.Paths.SettingsDirectory); store.Save([profile]); vault.Save(profile.Id, "test-stored-secret");
        using var window = new AIConnectionsWindow(f.Shell.Paths.SettingsDirectory, vault,
            connectionClient: new AIConnectionClient(new Handler((_, _) => Task.FromResult(Json("""{"choices":[{"message":{"content":"OK"}}]}""")))),
            confirmDiscard: _ => Task.FromResult(true), confirmDelete: _ => Task.FromResult(delete), confirmAnother: _ => Task.FromResult(true));
        window.Show(f.Window); Find<ComboBox>(window, "Saved AI connections").SelectedIndex = 0; Pump(window); Next(window);
        Assert.Equal(profile.Endpoint, Find<TextBox>(window, "Full AI endpoint").Text);
        Assert.True(Find<CheckBox>(window, "Use custom AI endpoint").IsChecked);
        Assert.Empty(Find<TextBox>(window, "API key (saved only when you choose Save connection)").Text!);
        Find<TextBox>(window, "Connection name").Text = "Renamed";
        Next(window);
        Click(Find<Button>(window, "Validate AI connection"));
        await Until(() => Find<Button>(window, "Save connection").IsEnabled);
        Click(Find<Button>(window, "Save connection"));
        Assert.Equal("test-stored-secret", vault.Read(profile.Id));
        var saved = Assert.Single(store.Load());
        Assert.Equal("Renamed", saved.Name);
        Assert.Equal(profile.Id, saved.Id); Assert.Equal(profile.Endpoint, saved.Endpoint);
        Assert.Equal("openai", saved.ServiceId); Assert.Equal("chat-completions", saved.Provider);
        Assert.DoesNotContain("test-stored-secret", File.ReadAllText(store.FilePath), StringComparison.Ordinal);
        Find<ComboBox>(window, "Saved AI connections").SelectedIndex = 0; Pump(window);
        Click(Find<Button>(window, "Delete AI connection"));
        Assert.Single(store.Load()); Assert.Equal("test-stored-secret", vault.Read(profile.Id));
        delete = true; Click(Find<Button>(window, "Delete AI connection"));
        Assert.Empty(store.Load()); Assert.Null(vault.Read(profile.Id));
        Assert.Null(f.Window.AIWorkspace.SelectedConnection);
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_stored_credential_cannot_be_forwarded_to_a_new_origin_without_explicit_permission()
    {
        using var f = new DesktopFixture(); var vault = new Vault(); var calls = 0;
        var profile = Profile();
        var protocol = AIConfig.CloneProtocol(profile.Protocol);
        protocol.Name = Guid.NewGuid().ToString("N");
        profile = profile with { Settings = protocol };
        var store = new AIProfileStore(f.Shell.Paths.SettingsDirectory);
        store.Save([profile]); vault.Save(profile.Id, "test-stored-secret");
        using var window = Create(f, (request, _) =>
        {
            calls++;
            Assert.Equal("https://changed.test/team/chat", request.RequestUri!.AbsoluteUri);
            Assert.Equal("test-stored-secret", request.Headers.Authorization?.Parameter);
            return Task.FromResult(Json("""{"choices":[{"message":{"content":"OK"}}]}"""));
        }, vault);
        Find<ComboBox>(window, "Saved AI connections").SelectedIndex = 0; Pump(window); Next(window); Advanced(window);
        Find<CheckBox>(window, "Use custom AI endpoint").IsChecked = true;
        Find<TextBox>(window, "Full AI endpoint").Text = "https://changed.test/team/chat";
        Next(window);
        Assert.StartsWith("Step 2", Find<TextBlock>(window, "AI setup step").Text, StringComparison.Ordinal);
        Assert.Equal(0, calls);
        Assert.Contains("origin", Find<TextBlock>(window, "AI credential error").Text, StringComparison.Ordinal);
        Assert.Equal(profile.Endpoint, Assert.Single(store.Load()).Endpoint);
        var consent = Find<CheckBox>(window, "Allow credential at changed destination");
        Assert.Contains(protocol.Name, Assert.IsType<string>(consent.Content), StringComparison.Ordinal);
        consent.IsChecked = true;
        Next(window);
        Assert.Contains(protocol.Name, Find<TextBlock>(window, "Reviewed AI destination").Text, StringComparison.Ordinal);
        Click(Find<Button>(window, "Save connection"));
        Assert.Equal(profile.Endpoint, Assert.Single(store.Load()).Endpoint);
        Click(Find<Button>(window, "Validate AI connection"));
        await Until(() => Find<Button>(window, "Save connection").IsEnabled);
        Assert.Equal(1, calls);
        Click(Find<Button>(window, "Save connection"));
        Assert.Equal("https://changed.test/team/chat", Assert.Single(store.Load()).Endpoint);
        Assert.Equal("test-stored-secret", vault.Read(profile.Id));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Late_validation_results_cannot_reverify_edited_settings()
    {
        using var f = new DesktopFixture();
        var completed = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var window = Create(f, (_, _) => completed.Task);
        Next(window); Fill(window); Next(window); Next(window); Next(window);
        Click(Find<Button>(window, "Validate AI connection"));
        Find<TextBox>(window, "Smart model").Text = "changed-model"; Pump(window);
        completed.SetResult(Json("{\"choices\":[{\"message\":{\"content\":\"OK\"}}]}"));
        await Until(() => Find<Button>(window, "Validate AI connection").IsEnabled);
        Assert.Contains("Model not verified", Find<TextBlock>(window, "AI validation status").Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Model is listed", Find<TextBlock>(window, "AI validation status").Text, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Validation_sends_a_small_generation_probe_to_the_selected_model_before_saving()
    {
        using var f = new DesktopFixture(); var calls = 0; string? body = null; HttpMethod? method = null;
        using var window = Create(f, async (request, token) =>
        {
            calls++; method = request.Method; body = await request.Content!.ReadAsStringAsync(token);
            return Json("{\"choices\":[{\"message\":{\"content\":\"OK\"}}]}");
        });
        Next(window); Fill(window); Next(window); Next(window); Next(window);
        Assert.Contains("Review and save", Find<TextBlock>(window, "AI setup step").Text, StringComparison.Ordinal);
        Assert.True(Find<Button>(window, "Validate AI connection").IsEffectivelyVisible);
        Assert.True(Find<Button>(window, "Save connection").IsEffectivelyVisible);
        Assert.Equal(0, calls);
        Click(Find<Button>(window, "Validate AI connection"));
        await Until(() => Find<TextBlock>(window, "AI connection status").Text?.Contains("Validation succeeded", StringComparison.Ordinal) == true);
        Assert.Equal(HttpMethod.Post, method); Assert.Equal(1, calls);
        using var json = JsonDocument.Parse(body!);
        Assert.Equal("ssss", json.RootElement.GetProperty("model").GetString());
        var messages = json.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.Equal(ExpectedMessageRoles, messages.Select(item => item.GetProperty("role").GetString()));
        Assert.Equal(AIRequest.ConnectionTest(AIConnectionClient.ValidationMessage).Instructions, messages[0].GetProperty("content").GetString());
        Assert.Equal(AIRequest.ConnectionTest(AIConnectionClient.StructuredValidationMessage).UserInput, messages[1].GetProperty("content").GetString());
        Assert.Contains("Generation endpoint responded", Find<TextBlock>(window, "AI validation status").Text, StringComparison.Ordinal);
        Click(Find<Button>(window, "Save connection"));
        Assert.Equal(1, calls); Assert.Single(new AIProfileStore(f.Shell.Paths.SettingsDirectory).Load());
        window.Close();
    }

    [AvaloniaFact]
    public async Task Validation_shows_provider_errors_instead_of_claiming_a_successful_connection()
    {
        using var f = new DesktopFixture();
        var calls = 0;
        using var window = Create(f, (_, _) => Task.FromResult(++calls == 1
            ? Json("{\"choices\":[{\"message\":{\"content\":\"OK\"}}]}")
            : new HttpResponseMessage(HttpStatusCode.Unauthorized)
            { Content = new StringContent("{\"error\":{\"message\":\"invalid API key\"}}") }));
        Next(window); Fill(window); Next(window); Next(window); Next(window);
        Click(Find<Button>(window, "Validate AI connection"));
        await Until(() => Find<TextBlock>(window, "AI connection status").Text?.Contains("Validation succeeded", StringComparison.Ordinal) == true);
        Click(Find<Button>(window, "Validate AI connection"));
        await Until(() => Find<Button>(window, "Validate AI connection").IsEnabled);
        Assert.Contains("Check failed", Find<TextBlock>(window, "AI validation status").Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Validation succeeded", Find<TextBlock>(window, "AI connection status").Text, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(Find<TextBlock>(window, "AI connection status").Text));
        Assert.False(Find<Button>(window, "Save connection").IsEnabled);
        Assert.DoesNotContain("ready to use", Find<TextBlock>(window, "AI connection status").Text, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaFact]
    public void Configuration_has_one_next_action_and_keeps_validation_and_saving_in_the_final_step()
    {
        using var f = new DesktopFixture();
        using var window = Create(f, (_, _) => throw new InvalidOperationException("No automatic requests expected"));
        Next(window);
        Assert.True(Find<Button>(window, "Next step").IsEffectivelyVisible);
        Assert.False(Find<Button>(window, "Validate AI connection").IsEffectivelyVisible);
        Assert.False(Find<Button>(window, "Save connection").IsEffectivelyVisible);
        Assert.True(Find<TextBox>(window, "Connection name").IsEffectivelyVisible);
        Fill(window); Next(window); Next(window); Next(window);
        Assert.False(Find<Button>(window, "Next step").IsEffectivelyVisible);
        Assert.True(Find<Button>(window, "Validate AI connection").IsEffectivelyVisible);
        Assert.True(Find<Button>(window, "Save connection").IsEffectivelyVisible);
        window.Close();
    }

    [Fact]
    public void Recommended_model_comes_from_published_data_and_never_from_model_names()
    {
        var ids = Enumerable.Range(0, 94).Select(_ => Guid.NewGuid().ToString("N")).ToArray();
        var capabilities = ids.ToDictionary(id => id, _ => (bool?)null, StringComparer.Ordinal);
        Assert.Equal((ids[0], ids[0]), AIConnectionRules.RecommendModels(ids, capabilities));
        var compatible = ids[Random.Shared.Next(ids.Length)];
        foreach (var id in ids) capabilities[id] = id == compatible;
        Random.Shared.Shuffle(ids);
        Assert.Equal((compatible, compatible), AIConnectionRules.RecommendModels(ids, capabilities));
        var other = ids.First(id => id != compatible);
        capabilities[other] = null;
        Assert.Equal((compatible, compatible), AIConnectionRules.RecommendModels(ids, capabilities));
        capabilities[other] = true;
        var first = ids.First(id => capabilities[id] == true);
        Assert.Equal((first, first), AIConnectionRules.RecommendModels(ids, capabilities));
        capabilities[other] = false;
        capabilities[compatible] = false;
        Assert.Equal(("", ""), AIConnectionRules.RecommendModels(ids, capabilities));
        Assert.Equal(("", ""), AIConnectionRules.RecommendModels([], capabilities));
    }

    [Fact]
    public async Task Discovery_uses_the_configured_operation_and_modalities_for_an_opaque_mixed_catalog()
    {
        string compatible = Guid.NewGuid().ToString("N"), unknown = Guid.NewGuid().ToString("N");
        string url = "https://service.test/tenant/generate-text";
        var architecture = new { input_modalities = new[] { "image", "text" }, output_modalities = new[] { "text" } };
        var unrelatedOperations = new[] { "/other-operation" };
        var rows = Enumerable.Range(0, 94).Select(_ => (object)new
        {
            id = Guid.NewGuid().ToString("N"), supported_endpoints = unrelatedOperations
        }).Append(new { id = compatible, architecture, supported_endpoints = new[] { new Uri(url).AbsolutePath } })
          .Append(new { id = unknown }).ToArray();
        Random.Shared.Shuffle(rows);
        using var client = new AIConnectionClient(new Handler((_, _) =>
            Task.FromResult(Json(JsonSerializer.Serialize(new { data = rows })))));
        var input = new AIConnectionInputs("openai", "chat-completions", url, "", "synthetic", DiscoveryEndpoint: "https://service.test/tenant/models");
        var catalog = await client.CheckAsync(input, TestContext.Current.CancellationToken);
        Assert.Equal(96, catalog.Models.Count);
        Assert.Equal(true, catalog.TextGeneration[compatible]);
        Assert.Null(catalog.TextGeneration[unknown]);
        Assert.Equal(94, catalog.TextGeneration.Values.Count(support => support == false));
        Assert.Equal((compatible, compatible), AIConnectionRules.RecommendModels(catalog.Models, catalog.TextGeneration));
    }

    [Fact]
    public async Task Id_only_catalog_keeps_capabilities_unknown_and_recommends_a_stable_pair()
    {
        string[] ids = [Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N")];
        using var client = new AIConnectionClient(new Handler((_, _) =>
            Task.FromResult(Json(JsonSerializer.Serialize(new { data = ids.Select(id => new { id }) })))));
        var service = AIServices.Get("openai");
        var input = new AIConnectionInputs(service.Id, service.Protocol, service.Endpoint, "", "synthetic");
        var catalog = await client.CheckAsync(input, TestContext.Current.CancellationToken);
        Assert.Equal(ids.Length, catalog.Models.Count);
        Assert.Equal((ids[0], ids[0]), AIConnectionRules.RecommendModels(catalog.Models, catalog.TextGeneration, catalog.Capacities));
        foreach (var id in ids)
        {
            Assert.Null(catalog.TextGeneration[id]);
            Assert.Empty(catalog.ReasoningChoices[id]);
            Assert.False(catalog.Capacities.ContainsKey(id));
        }
        var custom = input with { Endpoint = "https://example.test/generate", DiscoveryEndpoint = "https://example.test/models" };
        var other = await client.CheckAsync(custom, TestContext.Current.CancellationToken);
        Assert.Null(other.TextGeneration[ids[0]]);
        Assert.Empty(other.ReasoningChoices[ids[1]]);
    }

    [Fact]
    public async Task Grok_model_list_loads_only_the_efforts_reported_for_this_account()
    {
        var service = AIServices.Get("xai");
        var effort = Guid.NewGuid().ToString("N");
        var name = Guid.NewGuid().ToString("N");
        object[] models = [new { id = name, capabilities = new { reasoning_effort = new[] { effort }, default_reasoning_effort = effort } },
            new { id = "id-only" }];
        using var client = new AIConnectionClient(new Handler((_, _) =>
            Task.FromResult(Json(JsonSerializer.Serialize(new { data = models })))));
        var input = new AIConnectionInputs(service.Id, service.Protocol, service.Endpoint, "", "synthetic");
        var result = await client.CheckAsync(input, TestContext.Current.CancellationToken);
        Assert.Equal(effort, Assert.Single(result.ReasoningChoices[name]));
        Assert.Empty(result.ReasoningChoices["id-only"]);
        Assert.Empty(result.RequiredReasoningDefaults);
    }

    [Fact]
    public async Task Gateway_without_enumerated_levels_preserves_provider_default()
    {
        const string catalog = """
            {"data":[{"id":"all","reasoning":{"supported_efforts":null,"mandatory":true}},
                     {"id":"absent","reasoning":{}},{"id":"empty","reasoning":{"supported_efforts":[]}}]}
            """;
        using var client = new AIConnectionClient(new Handler((_, _) => Task.FromResult(Json(catalog))));
        var service = AIServices.Get("openrouter");
        var input = new AIConnectionInputs(service.Id, service.Protocol, service.Endpoint, "", "synthetic");
        var result = await client.CheckAsync(input, TestContext.Current.CancellationToken);
        Assert.Empty(result.ReasoningChoices["all"]);
        Assert.Empty(result.ReasoningChoices["absent"]);
        Assert.Empty(result.ReasoningChoices["empty"]);
    }

    [Fact]
    public void Published_context_windows_are_read_whatever_the_provider_calls_them()
    {
        int? Read(string json) { using var d = System.Text.Json.JsonDocument.Parse(json); var limits = AIModelCatalogReader.ReadCapacity(d.RootElement); return limits.MaximumInputTokens ?? limits.ContextTokens; }
        Assert.Equal(131072, Read("""{"id":"a","context_length":131072}"""));
        Assert.Equal(1048576, Read("""{"name":"b","inputTokenLimit":1048576,"outputTokenLimit":8192}"""));
        Assert.Equal(200000, Read("""{"id":"c","limits":{"max_input_tokens":200000}}"""));
        Assert.Null(Read("""{"id":"d","created":1700000000}"""));
        using var entry = JsonDocument.Parse("""{"id":"opaque","context_window":100000,"max_input_tokens":5100,"unrelated":{"max_input_tokens":999999}}""");
        var capacity = AIModelCatalogReader.ReadCapacity(entry.RootElement);
        Assert.Equal(5100, capacity.InputBudget(1000));
        Assert.Equal(2000, capacity.InputBudget(98000));
        Assert.Equal(0, capacity.InputBudget(110000));
        Assert.Equal(5100, capacity.InputCeiling(null));
        Assert.Equal(3200, new AIModelCapacity(null, 3200).InputCeiling(null));
        Assert.Equal(3200, new AIModelCapacity(8000, 3200).InputCeiling(null));
        Assert.Null(new AIModelCapacity(null, null).InputCeiling(null));

    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Discovery_retains_independent_restrictive_limits_for_duplicate_ids(bool reverse)
    {
        string id = Guid.NewGuid().ToString("N");
        var rows = new[] {
            new { id, max_input_tokens = 7100, context_window = 15000 },
            new { id, max_input_tokens = 12000, context_window = 9100 }
        };
        if (reverse) Array.Reverse(rows);
        using var client = new AIConnectionClient(new Handler((_, _) =>
            Task.FromResult(Json(JsonSerializer.Serialize(new { data = rows })))));
        var input = new AIConnectionInputs("openai", "chat-completions", "https://service.test/v1/chat/completions", id, "synthetic", DiscoveryEndpoint: "https://service.test/v1/models");
        var result = await client.CheckAsync(input, TestContext.Current.CancellationToken);
        Assert.Equal(id, Assert.Single(result.Models));
        Assert.Equal(7100, result.Capacities[id].MaximumInputTokens);
        Assert.Equal(9100, result.Capacities[id].ContextTokens);
    }

    [AvaloniaFact]
    public void Start_page_separates_new_from_manage_and_footer_keeps_back_left_and_next_cancel_right()
    {
        using var f = new DesktopFixture();
        using var window = Create(f, (_, _) => throw new InvalidOperationException("No automatic requests expected"));
        Assert.EndsWith("Start", Find<TextBlock>(window, "AI setup step").Text, StringComparison.Ordinal);
        Assert.False(Find<Button>(window, "Previous step").IsEffectivelyVisible);
        Next(window);
        Assert.True(Find<Button>(window, "Previous step").IsEffectivelyVisible);
        var back = Find<Button>(window, "Previous step").TranslatePoint(default, window)!.Value.X;
        var next = Find<Button>(window, "Next step").TranslatePoint(default, window)!.Value.X;
        var cancel = Find<Button>(window, "Cancel and close").TranslatePoint(default, window)!.Value.X;
        Assert.True(back < next && next < cancel);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<CheckBox>(), c => AutomationProperties.GetName(c)?.Contains("Send the shown", StringComparison.Ordinal) == true);
        window.Close();
    }
    [AvaloniaFact]
    public async Task Validate_tests_each_distinct_model_once_and_names_the_failing_tier()
    {
        using var f = new DesktopFixture(); var models = new List<string>();
        using var window = Create(f, (request, _) =>
        {
            var body = request.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken).Result;
            var model = JsonElement.Parse(body).GetProperty("model").GetString()!; models.Add(model);
            return Task.FromResult(model == "big-smart" ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"error":{"message":"model not found"}}""") }
                : Json("""{"choices":[{"message":{"content":"OK"}}]}"""));
        });
        Next(window); Fill(window);
        Find<TextBox>(window, "Fast model").Text = "small-fast"; Find<TextBox>(window, "Smart model").Text = "big-smart"; Pump(window);
        Next(window); Click(Find<Button>(window, "Validate AI connection"));
        await Until(() => models.Count == 2);
        await Until(() => Find<TextBlock>(window, "AI connection status").Text!.Contains("Smart model 'big-smart' failed", StringComparison.Ordinal));
        Assert.Equal(["small-fast", "big-smart"], models);
        Assert.DoesNotContain("Fast model 'small-fast' failed", Find<TextBlock>(window, "AI connection status").Text, StringComparison.Ordinal);
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("same", "same")]
    [InlineData("", "only-smart")]
    [InlineData("only-fast", "")]
    public async Task Validate_sends_one_request_when_both_tiers_use_the_same_effective_model(string fast, string smart)
    {
        using var f = new DesktopFixture(); var calls = 0;
        using var window = Create(f, (_, _) => { calls++; return Task.FromResult(Json("""{"choices":[{"message":{"content":"OK"}}]}""")); });
        Next(window); Fill(window);
        Find<TextBox>(window, "Fast model").Text = fast; Find<TextBox>(window, "Smart model").Text = smart; Pump(window);
        Next(window); Click(Find<Button>(window, "Validate AI connection"));
        await Until(() => Find<TextBlock>(window, "AI connection status").Text!.StartsWith("Validation succeeded", StringComparison.Ordinal));
        Assert.Equal(1, calls);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Connect_rejects_duplicate_names_before_discovery_and_keeps_the_model_count_for_a_unique_name()
    {
        using var fixture = new DesktopFixture();
        new AIProfileStore(fixture.Shell.Paths.SettingsDirectory).Save([Profile() with
        {
            Name = "OpenAI API", Model = "model-two", SmartCapabilities = new("model-two", true, true),
            FastModel = "unavailable-model", FastCapabilities = new("unavailable-model", true, true)
        }]);
        int calls = 0;
        using var window = Create(fixture, (_, _) =>
        {
            calls++;
            return Task.FromResult(Json("""{"data":[{"id":"model-one"},{"id":"model-two"}]}"""));
        });
        Next(window);
        var name = Find<TextBox>(window, "Connection name");
        Assert.Equal("OpenAI API 2", name.Text);
        var validate = Find<Button>(window, "Validate key");
        var error = Find<TextBlock>(window, "AI name error");
        Find<TextBox>(window, "API key (saved only when you choose Save connection)").Text = "synthetic";
        name.Text = "  OPENai Api ";
        Pump(window);
        Assert.True(error.IsEffectivelyVisible);
        Assert.Contains("already exists", error.Text);
        Assert.False(validate.IsEnabled);
        Assert.False(Find<Button>(window, "Next step").IsEnabled);
        Click(validate);
        Assert.Equal(0, calls);
        name.Text = "OpenAI research";
        Pump(window);
        Assert.False(error.IsVisible);
        Assert.True(validate.IsEnabled);
        Click(validate);
        await Until(() => Find<Button>(window, "Next step").IsEnabled);
        Assert.Equal(1, calls);
        Assert.Contains("2 models loaded", Find<TextBlock>(window, "AI connection status").Text);
        Next(window);
        Assert.Equal("model-two", Find<TextBox>(window, "Smart model").Text);
        Assert.Equal("model-one", Find<TextBox>(window, "Fast model").Text);
        window.Close();
    }

    [AvaloniaFact]
    public void Next_stays_off_until_the_connection_name_is_valid()
    {
        using var f = new DesktopFixture();
        using var window = Create(f, (_, _) => Task.FromResult(Json("{}")));
        Next(window); Fill(window);
        Find<TextBox>(window, "Connection name").Text = ""; Pump(window);
        Assert.False(Find<Button>(window, "Next step").IsEnabled);
        Find<TextBox>(window, "Connection name").Text = "Work service"; Pump(window);
        Assert.True(Find<Button>(window, "Next step").IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Saving_asks_about_another_connection_and_No_closes_the_window()
    {
        using var f = new DesktopFixture(); var asked = 0;
        var window = Create(f, (_, _) => Task.FromResult(Json("{\"choices\":[{\"message\":{\"content\":\"OK\"}}]}")), another: _ => { asked++; return Task.FromResult(false); });
        Next(window); Fill(window); Find<TextBox>(window, "Connection name").Text = "Ask service";
        Next(window); Next(window); Next(window);
        Click(Find<Button>(window, "Validate AI connection"));
        await Until(() => Find<Button>(window, "Save connection").IsEnabled);
        Click(Find<Button>(window, "Save connection"));
        await Until(() => !window.IsVisible);
        Assert.Equal(1, asked);
    }

    [AvaloniaFact]
    public async Task A_saved_connection_can_be_renamed_from_the_manage_list_without_opening_it()
    {
        using var f = new DesktopFixture();
        var window = Create(f, (_, _) => Task.FromResult(Json("{\"choices\":[{\"message\":{\"content\":\"OK\"}}]}")), another: _ => Task.FromResult(false));
        Next(window); Fill(window); Find<TextBox>(window, "Connection name").Text = "Old name";
        Next(window); Next(window); Next(window);
        Click(Find<Button>(window, "Validate AI connection"));
        await Until(() => Find<Button>(window, "Save connection").IsEnabled);
        Click(Find<Button>(window, "Save connection"));
        await Until(() => !window.IsVisible);
        using var again = Create(f, (_, _) => Task.FromResult(Json("{}")));
        Find<RadioButton>(again, "Manage a saved connection").IsChecked = true; Pump(again);
        Assert.DoesNotContain(again.GetVisualDescendants().OfType<Button>(), x => Equals(x.Content, "Rename"));
        var label = Find<InlineRename>(again, "Connection name Old name");
        label.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.F2 }); Pump(again);
        var box = Find<TextBox>(again, "New name for Old name"); box.Text = "New name";
        box.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter }); Pump(again);
        Assert.Equal("New name", new AIProfileStore(f.Shell.Paths.SettingsDirectory).Load().Single().Name);
        again.Close();
    }
    [AvaloniaFact]
    public void Both_model_fields_blank_shows_a_clear_error()
    {
        using var f = new DesktopFixture();
        using var window = Create(f, (_, _) => Task.FromResult(Json("{}")));
        Next(window); Fill(window); Find<TextBox>(window, "Smart model").Text = ""; Find<TextBox>(window, "Fast model").Text = ""; Pump(window);
        Next(window); Next(window);
        Assert.Contains("Fast model, a Smart model, or both", Find<TextBlock>(window, "AI model error").Text, StringComparison.Ordinal);
        window.Close();
    }

    private static AIConnectionProfile Profile() => new(Guid.NewGuid().ToString("N"), "Saved service", "chat-completions", AIServices.Get("openai").Endpoint, "test-model", "openai");
    private static AIConnectionsWindow Create(DesktopFixture f, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send, Vault? vault = null, Func<string, Task<bool>>? another = null)
    {
        var window = new AIConnectionsWindow(f.Shell.Paths.SettingsDirectory, vault ?? new Vault(), connectionClient: new AIConnectionClient(new Handler(send)), confirmDiscard: _ => Task.FromResult(true), confirmAnother: another);
        window.Show(f.Window); Pump(window); return window;
    }
    private static void Fill(Window window)
    {
        Find<TextBox>(window, "Smart model").Text = "ssss";
        Find<TextBox>(window, "API key (saved only when you choose Save connection)").Text = "test-only-key"; Pump(window);
        ((AIConnectionsWindow)window).AssumeConnectedForTests();
    }
    private static void Advanced(Window window) { window.GetVisualDescendants().OfType<Expander>().Single(e => Equals(e.Header, "Advanced: service address and protocol")).IsExpanded = true; Pump(window); }
    private static void Next(Window window)
    {
        var start = Find<TextBlock>(window, "AI setup step").Text?.EndsWith("Start", StringComparison.Ordinal) == true;
        Click(Find<Button>(window, "Next step")); Pump(window);
        if (start && Find<TextBlock>(window, "AI setup step").Text?.EndsWith("Choose service", StringComparison.Ordinal) == true) { Click(Find<Button>(window, "Next step")); Pump(window); }
    }
    private static void Back(Window window) { Click(Find<Button>(window, "Previous step")); Pump(window); }
    private static T Find<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetName(c) == name);
    private static Button Button(Visual root, string content) => root.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, content));
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    private static void Pump(Window window) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
    private static async Task Until(Func<bool> complete)
    {
        for (var i = 0; i < 150 && !complete(); i++) { await Task.Delay(20, TestContext.Current.CancellationToken); Dispatcher.UIThread.RunJobs(); }
        Assert.True(complete());
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken); }
    private sealed class Vault : IAICredentialStore
    {
        private readonly Dictionary<string, string> _values = [];
        public string? Read(string profileId) => _values.GetValueOrDefault(profileId);
        public void Save(string profileId, string secret) => _values[profileId] = secret;
        public void Remove(string profileId) => _values.Remove(profileId);
    }
}
