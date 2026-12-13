using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tern.App;
using Tern.App.AI;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

public sealed class CopilotConnectionWindow : Window
{
    /// <summary>Accurate input disclosure for the reviewed text-only CLI request.</summary>
    internal static string CopilotInputNotice => CopilotTextClient.TextPolicy.Notice;
    public CopilotConnectionWindow() : this(new CopilotTextClient()) { }
    public CopilotConnectionWindow(string? settingsDirectory, IAICredentialStore? credentialStore = null, string? selectedProfileId = null)
        : this(new CopilotTextClient(), settingsDirectory, credentialStore, selectedProfileId) { }
    internal CopilotConnectionWindow(CopilotTextClient client, string? settingsDirectory = null, IAICredentialStore? credentialStore = null, string? selectedProfileId = null)
    {
        DialogParts.SetupWizard(this, "AI connections", DialogGuidance.Connections, DialogSizeFamily.AIConnections);
        this[!FontSizeProperty] = GuideParts.Font("Body").ToBinding(); MinWidth = 640; MinHeight = 500;
        var executable = Field($"Installed native {AIConfig.Current.Copilot.ExecutableName}", CopilotTextClient.DefaultExecutable);
        var model = Field("Copilot model", ""); model.MaxLength = AIConfig.Limit("copilot.modelLength"); model.IsVisible = false;
        var fastModel = Field("Fast model", ""); fastModel.IsVisible = false; fastModel.MaxLength = model.MaxLength;
        var fastPick = AIModelSelectionPanel.CreatePicker("Search or choose the Fast model");
        var smartPick = AIModelSelectionPanel.CreatePicker("Search or choose the Smart model");
        AutomationProperties.SetName(fastPick, "Fast model choice"); AutomationProperties.SetName(smartPick, "Smart model choice");
        var reasoning = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(reasoning, "Reasoning effort");
        var customReasoning = Field("Provider reasoning value", ""); customReasoning.IsVisible = false; customReasoning.PlaceholderText = "Enter the provider's exact reasoning value";
        var validateReasoning = new Button { Content = "Validate reasoning" };
        AutomationProperties.SetName(validateReasoning, "Validate reasoning");
        bool customSelected = false, reasoningPassed = false;
        int reasoningRevision = 0;
        string? reasoningResult = null;
        var reasoningNote = GuideParts.Caption("");
        var modelsStatus = GuideParts.Body("Validate your key to load the models available to your account.");
        var recommend = new Button { Content = "Use recommended pair" };
        AutomationProperties.SetName(recommend, "Use recommended Fast and Smart models");
        AIConnectionCheck? catalog = null;
        string effort = "";
        bool syncingModels = false, refreshingReasoning = false;
        var customReasoningTag = new object();
        var token = Field("GitHub token with Copilot Requests permission", ""); token.PasswordChar = '●'; token.MaxLength = AIConfig.Limit("credentialLength");
        var prompt = new ProseBox { MinHeight = 150, MaxLength = AIConnectionRules.MaximumSendCharacters }; prompt.SetAutomationName("Exact reviewed text to send");
        var response = Field("Copilot response", ""); response.IsReadOnly = true; response.AcceptsReturn = true; response.TextWrapping = TextWrapping.Wrap; response.MinHeight = 140;
        var send = new Button { Content = "Send request", IsEnabled = false };
        var cancel = new Button { Content = "Cancel request", IsEnabled = false, IsVisible = false };
        var close = new Button { Content = "Cancel", IsCancel = true };
        AutomationProperties.SetName(close, "Cancel and close");
        var status = MessageTones.Follow(Body("No CLI process or model request has been started.")); AutomationProperties.SetName(status, "Copilot connection status");
        var sendLimit = new SendLimitField(strongLabel: true);
        var parts = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = Enumerable.Range(AIConcurrency.MinimumParts, AIConcurrency.ParallelPartsCeiling - AIConcurrency.MinimumParts + 1),
            SelectedItem = AIConfig.Limit("copilot.parallelParts")
        };
        AutomationProperties.SetName(parts, "Parts sent at the same time");
        bool refreshingParts = false;
        var reviewSummary = Body("");
        AutomationProperties.SetName(reviewSummary, "Reviewed AI destination");
        var messageSize = GuideParts.Caption("");
        var tryMessage = new Expander { Header = "Try a message (optional)", HorizontalAlignment = HorizontalAlignment.Stretch };
        var profiles = new IntegrationProfileEditor(ConnectionKinds.Copilot, executable, model, token, status, settingsDirectory, credentialStore, sendLimit);
        var next = new Button { Content = "Next", Classes = { "accent" } };
        var back = new Button { Content = "Back" };
        var validate = new Button { Content = "Validate connection" };
        var save = new Button { Content = "Save connection", IsEnabled = false };
        var actions = GuideParts.Actions(next, close, back, validate, save);
        actions.Leading = [back]; actions.Refresh();
        var connect = new Button { Content = "Validate key", Classes = { "accent" } };
        var connectStatus = MessageTones.Follow(Body("Not connected yet."));
        (string Executable, string Token)? connected = null;
        var validation = MessageTones.Follow(Body("Not tested yet."));
        (string Executable, string Model, string FastModel, string Effort, string Token, int? Characters, string? Limits)? validated = null;
        (string Executable, string Model, string FastModel, string Effort, string Token, int? Characters, string? Limits) ValidationInputs() =>
            (executable.Text ?? "", model.Text ?? "", fastModel.Text ?? "", effort, token.Text ?? "", sendLimit.Value, profiles.LimitsJson);
        int page = 0;
        CancellationTokenSource? operation = null;
        var reasoningHelp = AIModelSelectionPanel.ErrorHelp(this, () => page switch
        {
            1 when customSelected && ReasoningProblem() is not null => "How do I correct a custom reasoning value for my selected models in Tern?",
            1 => "How do I troubleshoot a Copilot CLI connection that fails custom reasoning validation in Tern?",
            0 => "How do I fix a GitHub Copilot CLI connection or token error on the Connect step in Tern?",
            _ => "How do I troubleshoot validating or saving a GitHub Copilot connection in Tern?"
        });
        void RefreshErrorHelp() => reasoningHelp.IsVisible =
            MessageTones.Classify(status.Text ?? "") is MessageTone.Error or MessageTone.Warning ||
            page == 1 && customSelected && (ReasoningProblem() is not null || !reasoningPassed && reasoningResult is not null);
        status.PropertyChanged += (_, change) => { if (change.Property == TextBlock.TextProperty) RefreshErrorHelp(); };
        void RefreshNext() => next.IsEnabled = operation is null && sendLimit.Problem is null && (page != 1 || !customSelected || reasoningPassed && ReasoningProblem() is null) && (page != 0 || connected == (executable.Text ?? "", token.Text ?? ""));
        var parallelNotice = Body(ParallelDescription());
        static string ParallelDescription() =>
            $"Parts sent at the same time: {AIConfig.Limit("copilot.parallelParts")}. {AIConnectionRules.TotalSizeNote}";
        void RefreshSave()
        {
            validateReasoning.IsEnabled = customReasoning.IsVisible;
            RefreshErrorHelp();
            reasoningNote.Text = customReasoning.IsVisible
                ? ReasoningProblem() ?? reasoningResult ?? "Choose Validate reasoning to test this value with your selected models. Provider usage may apply."
                : "Provider default uses each model's default.";
            save.IsEnabled = operation is null && validated == ValidationInputs() && ReasoningProblem() is null;
            fastPick.IsEnabled = smartPick.IsEnabled = reasoning.IsEnabled = customReasoning.IsEnabled = recommend.IsEnabled = operation is null;
        }
        string? ReasoningProblem() => customReasoning.IsVisible
            ? AIModelSelectionPanel.CustomProblem(effort, [fastModel.Text, model.Text],
                name => catalog?.ReasoningChoices.GetValueOrDefault(name) ?? [])
            : null;
        AIModelCapabilities? Capabilities(string selected)
        {
            if (catalog is null || selected.Length == 0) return null;
            return new(selected, catalog.TextGeneration.GetValueOrDefault(selected), null, catalog.Capacities.GetValueOrDefault(selected))
            {
                ReasoningOptions = catalog.ReasoningChoices.TryGetValue(selected, out var choices) &&
                    (effort.Length == 0 || choices.Contains(effort, StringComparer.Ordinal)) ? choices : null,
                ReasoningLabels = catalog.ReasoningLabels.GetValueOrDefault(selected)
            };
        }
        IntegrationProfile CurrentProfile() => new("preview", ConnectionKinds.Copilot, "Preview", executable.Text ?? "", model.Text ?? "", sendLimit.Value)
        {
            FastModel = fastModel.Text ?? "", ReasoningEffort = string.IsNullOrEmpty(effort) ? null : effort,
            FastCapabilities = Capabilities(fastModel.Text ?? ""), SmartCapabilities = Capabilities(model.Text ?? "")
        };
        profiles.ConfigureProfile = profile => profile with
        {
            FastModel = fastModel.Text ?? "", ReasoningEffort = string.IsNullOrEmpty(effort) ? null : effort,
            FastCapabilities = Capabilities(fastModel.Text ?? ""), SmartCapabilities = Capabilities(model.Text ?? "")
        };
        void RefreshReasoning()
        {
            if (refreshingReasoning) return;
            refreshingReasoning = true;
            try
            {
                var selected = new[] { fastModel.Text, model.Text }.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!).Distinct(StringComparer.Ordinal).ToArray();
                var lists = selected.Where(value => catalog?.ReasoningChoices.ContainsKey(value) == true)
                    .Select(value => catalog!.ReasoningChoices[value]).ToArray();
                var shared = lists.Length == 0 ? [] : lists.Skip(1).Aggregate(lists[0].AsEnumerable(), (values, other) => values.Intersect(other, StringComparer.Ordinal)).ToArray();
                var items = new List<ComboBoxItem> { new() { Content = "Provider default", Tag = "" } };
                items.AddRange(shared.Select(value =>
                {
                    var captions = selected.Select(name => catalog?.ReasoningLabels.GetValueOrDefault(name)?.GetValueOrDefault(value))
                        .Distinct(StringComparer.Ordinal).ToArray();
                    return new ComboBoxItem { Content = captions is [{ Length: > 0 } caption] ? caption : AIConnectionRules.ReasoningLabel(value), Tag = value };
                }));
                var custom = new ComboBoxItem { Content = "Custom", Tag = customReasoningTag };
                items.Add(custom); reasoning.ItemsSource = items;
                if (!customSelected && !shared.Contains(effort, StringComparer.Ordinal)) effort = "";
                reasoning.SelectedItem = customSelected ? custom : items.First(item => Equals(item.Tag, effort));
                customReasoning.IsVisible = ReferenceEquals(reasoning.SelectedItem, custom);
                if (customReasoning.IsVisible && customReasoning.Text != effort) customReasoning.Text = effort;

            }
            finally { refreshingReasoning = false; }
        }
        void SyncModels()
        {
            if (syncingModels) return;
            syncingModels = true;
            try
            {
                if (fastPick.Text != fastModel.Text) fastPick.Text = fastModel.Text;
                if (smartPick.Text != model.Text) smartPick.Text = model.Text;
            }
            finally { syncingModels = false; }
            RefreshReasoning();
        }
        void ApplyRecommendation()
        {
            var models = catalog?.Models ?? [];
            if (models.Count == 0)
            {
                modelsStatus.Text = "The connection has no model catalog to recommend from. Enter models accepted by your account, or leave them blank to use the CLI selection.";
                return;
            }
            var pair = AIConnectionRules.RecommendModels(models, catalog!.TextGeneration, catalog.Capacities);
            if (pair.Fast.Length == 0 && pair.Smart.Length == 0)
            {
                modelsStatus.Text = "The account catalog offers no available models for this connection. Review the account policy or enter a permitted model ID.";
                return;
            }
            fastModel.Text = pair.Fast; model.Text = pair.Smart; customSelected = false; effort = ""; RefreshReasoning();
            modelsStatus.Text = "Recommended pair applied from your account's available models. You can change either model or Reasoning.";
        }
        void LoadCatalog(AIConnectionCheck discovered)
        {
            reasoningPassed = false; reasoningResult = null; reasoningRevision++;
            catalog = discovered;
            var names = discovered.Models.Where(name => discovered.TextGeneration.GetValueOrDefault(name) != false)
                .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            fastPick.ItemsSource = smartPick.ItemsSource = names;
            if (string.IsNullOrWhiteSpace(fastModel.Text) && string.IsNullOrWhiteSpace(model.Text)) ApplyRecommendation();
            else RefreshReasoning();
            modelsStatus.Text = names.Length > 0 ? $"{names.Length} models loaded from your connection. Search or choose either model." : "No model catalog was returned. You can enter the model IDs and validate them.";
        }
        profiles.ProfileLoaded += profile =>
        {
            customSelected = false; catalog = null; fastModel.Text = profile?.FastModel ?? ""; effort = profile?.ReasoningEffort ?? "";
            if (profile is not null)
            {
                var capabilities = new[] { profile.FastCapabilities, profile.SmartCapabilities }.OfType<AIModelCapabilities>().ToArray();
                customSelected = effort.Length > 0 && !capabilities.Any(value => value.ReasoningOptions?.Contains(effort, StringComparer.Ordinal) == true);
                var names = new[] { profile.Model, profile.FastModel }.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!).Distinct(StringComparer.Ordinal).ToArray();
                LoadCatalog(new AIConnectionCheck(DateTimeOffset.Now, "Saved metadata", "Not checked", "Not checked", "Not checked", names)
                {
                    TextGeneration = capabilities.GroupBy(value => value.Model).ToDictionary(group => group.Key, group => group.First().TextGeneration),
                    ReasoningChoices = capabilities.Where(value => value.ReasoningOptions is not null).GroupBy(value => value.Model).ToDictionary(group => group.Key, group => group.First().ReasoningOptions ?? (IReadOnlyList<string>)[])
                });
            }
            SyncModels(); RefreshReasoning(); Invalidate();
        };
        fastPick.PropertyChanged += (_, change) => { if (!syncingModels && !AIModelSelectionPanel.OpeningCatalog(fastPick) && change.Property == AutoCompleteBox.TextProperty) fastModel.Text = fastPick.Text; };
        smartPick.PropertyChanged += (_, change) => { if (!syncingModels && !AIModelSelectionPanel.OpeningCatalog(smartPick) && change.Property == AutoCompleteBox.TextProperty) model.Text = smartPick.Text; };
        reasoning.SelectionChanged += (_, _) =>
        {
            if (refreshingReasoning || reasoning.SelectedItem is not ComboBoxItem selected) return;
            customReasoning.IsVisible = customSelected = Equals(selected.Tag, customReasoningTag);
            effort = customReasoning.IsVisible ? customReasoning.Text ?? "" : selected.Tag as string ?? "";
            Invalidate(); RefreshNext(); status.Text = reasoningNote.Text;
        };
        customReasoning.PropertyChanged += (_, change) =>
        {
            if (change.Property != TextBox.TextProperty || refreshingReasoning || !customReasoning.IsVisible) return;
            effort = customReasoning.Text ?? ""; Invalidate(); RefreshNext();
            status.Text = reasoningNote.Text;
        };
        recommend.Click += async (_, _) =>
        {
            if (operation is not null) return;
            if (catalog?.Models.Count > 0) { ApplyRecommendation(); Invalidate(); RefreshNext(); return; }
            using var pending = new CancellationTokenSource();
            operation = pending; RefreshNext(); RefreshSave();
            try
            {
                using var settings = profiles.RequestSettings();
                LoadCatalog(await client.DiscoverModelsAsync(executable.Text ?? "", token.Text ?? "", pending.Token));
                ApplyRecommendation(); Invalidate();
            }
            catch (OperationCanceledException) { modelsStatus.Text = "Model discovery canceled."; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            { modelsStatus.Text = "Models could not be loaded. " + Tern.App.Shell.UserProblem.Plain(ex); }
            finally { operation = null; RefreshNext(); RefreshSave(); }
        };
        (string Executable, string Model, string Token, string Prompt) Inputs() => (executable.Text ?? "", model.Text ?? "", token.Text ?? "", prompt.Text ?? "");
        const string promptRequired = "Enter text before sending.";
        string? MessageProblem() => ReasoningProblem() ?? sendLimit.Problem ?? (string.IsNullOrWhiteSpace(prompt.Text) ? promptRequired
            : sendLimit.Value is { } limit && AIRequest.ConnectionTest(prompt.Text).CharacterCount > limit
            ? AIWorkspaceService.TooMuchText(AIRequest.ConnectionTest(prompt.Text).CharacterCount, "This connection", limit) : null);
        void RefreshMessage()
        {
            var problem = MessageProblem();
            messageSize.Text = $"{AIConnectionRules.FormatSendCharacters(AIRequest.ConnectionTest(prompt.Text ?? "").CharacterCount)} characters including Tern's test instructions and text labels.";
            send.IsEnabled = operation is null && problem is null;
            ToolTip.SetTip(send, problem ?? "Sends the message above using the installed Copilot CLI.");
            ToolTip.SetShowOnDisabled(send, true);
            if (problem is not null && page == 3 && tryMessage.IsExpanded) status.Text = problem;
            else if (status.Text == promptRequired || status.Text?.StartsWith("This text has ", StringComparison.Ordinal) == true) status.Text = "Review the text, then choose Send request.";
        }
        void InvalidateMessage() => RefreshMessage();
        sendLimit.Changed += () => { Invalidate(); RefreshNext(); };
        void Invalidate() { reasoningRevision++; reasoningPassed = false; reasoningResult = null; InvalidateMessage(); validated = null; validation.Text = "Settings changed. Validate this connection again."; RefreshSave(); }
        void Disconnect() { connected = null; connectStatus.Text = "Settings changed. Validate your key again."; Invalidate(); RefreshNext(); }
        profiles.LimitsChanged += () => { Invalidate(); RefreshNext(); };
        profiles.LimitsApplied += () =>
        {
            parallelNotice.Text = ParallelDescription();
            refreshingParts = true;
            try
            {
                parts.ItemsSource = Enumerable.Range(AIConcurrency.MinimumParts, AIConcurrency.ParallelPartsCeiling - AIConcurrency.MinimumParts + 1);
                parts.SelectedItem = AIConfig.Limit("copilot.parallelParts");
            }
            finally { refreshingParts = false; }
            model.MaxLength = AIConfig.Limit("copilot.modelLength");
            token.MaxLength = AIConfig.Limit("credentialLength");
            prompt.MaxLength = AIConnectionRules.MaximumSendCharacters;
        };
        parts.SelectionChanged += (_, _) =>
        {
            if (!refreshingParts && parts.SelectedItem is int count)
                profiles.SetOperationalLimit("copilot.parallelParts", count);
        };
        void DisconnectModels() { catalog = null; fastPick.ItemsSource = smartPick.ItemsSource = Array.Empty<string>(); RefreshReasoning(); Disconnect(); }
        executable.TextChanged += (_, _) => DisconnectModels();
        model.TextChanged += (_, _) => { SyncModels(); Invalidate(); };
        fastModel.TextChanged += (_, _) => { SyncModels(); Invalidate(); };
        token.TextChanged += (_, _) => DisconnectModels(); prompt.TextChanged += (_, _) => InvalidateMessage();
        send.Click += async (_, _) =>
        {
            if (MessageProblem() is { } problem) { status.Text = problem; RefreshMessage(); return; }
            if (operation is not null) return;
            var approved = Inputs();
            var request = AIRequest.ConnectionTest(approved.Prompt);
            if (sendLimit.Value is { } allowed && request.CharacterCount > allowed)
            { status.Text = AIWorkspaceService.TooMuchText(request.CharacterCount, "This connection", allowed); return; }
            using var pending = new CancellationTokenSource(); operation = pending; send.IsEnabled = false; cancel.IsEnabled = true; cancel.IsVisible = true; next.IsEnabled = back.IsEnabled = save.IsEnabled = false;
            RefreshSave();
            status.Text = "Waiting for the installed Copilot CLI…";
            try
            {
                using var settings = profiles.RequestSettings();
                var selected = CurrentProfile();
                response.Text = await client.SendAsync(approved.Executable, selected.ModelFor(request.Purpose), approved.Token, selected.Bind(request), pending.Token);
                status.Text = "Response received. Review it before copying text into a document.";
            }
            catch (OperationCanceledException) { status.Text = "Canceled. The AI may already have received the text. Your documents are unchanged."; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { status.Text = Tern.App.Shell.UserProblem.Plain(ex); }
            catch (IOException) { status.Text = "The private Copilot session files could not be read or cleaned up. Check Windows access and the temporary Tern-Copilot-Text folder before retrying."; }
            catch (UnauthorizedAccessException) { status.Text = "Windows denied access to the CLI or its private temporary session folder."; }
            finally { operation = null; cancel.IsEnabled = false; cancel.IsVisible = false; back.IsEnabled = true; RefreshNext(); RefreshSave(); InvalidateMessage(); }
        };
        cancel.Click += (_, _) => operation?.Cancel(); close.Click += (_, _) => Close();
        Closed += (_, _) => { operation?.Cancel(); token.Text = ""; prompt.Text = ""; response.Text = ""; };
        var advanced = new Expander { Header = "Advanced: installed CLI and safety limits", HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = GuideParts.Vertical(Label("Native copilot.exe location", executable),
                Body("Verified with CLI 1.0.95. Tern uses a fresh configuration and empty working folder; hooks, IDE context, custom instructions, built-in MCPs, remote export and auto-updates are disabled. Filesystem, shell and URL tools are removed. This is not an operating-system sandbox or a guarantee about future CLI versions."),
                Body("The token is passed only in the child process environment, never in command-line arguments or plaintext Tern settings. Temporary CLI session files are removed afterward; a crash can leave them. The external CLI and GitHub handle their own service data.")) };
        Control BuildTry()
        {
            tryMessage.Content = GuideParts.Vertical(
                Body("Tern sends the test instructions shown above and your message below. No document, earlier conversation or workspace is attached. @mentions and CLI commands are not accepted."),
                Body(CopilotInputNotice), Label("Text you want Copilot to answer", prompt), messageSize,
                GuideParts.ButtonRow(send, cancel), Label("Response (review before copying)", response));
            return tryMessage;
        }
        var howItWorks = new Button { Content = "How it works" };
        AutomationProperties.SetName(howItWorks, "How model choice and large text work");
        var modelNotes = GuideParts.Caption("Leave both model fields blank to use the CLI selection. Entering a model ID remains available when the account catalog cannot be loaded.");
        var featureRoles = string.Join("\n", AIFeatureProfiles.All.GroupBy(feature => feature.Tier)
            .Select(group => group.Key + " model: " + string.Join(", ", group.Select(feature => feature.DisplayName))));
        var modelHelp = GuideParts.Card(GuideParts.Body(featureRoles)); modelHelp.IsVisible = false;
        howItWorks.Click += (_, _) => modelHelp.IsVisible = !modelHelp.IsVisible;
        var pages = new Control[]
        {
            GuideParts.Card(GuideParts.Vertical(GuideParts.Title("Connect"), profiles.Content,
                Body("Use an account with Copilot access and the installed native Copilot CLI. Create a fine-grained personal access token with your personal account as Resource owner; under Account permissions, add Copilot Requests. Paste that token below, then choose Validate key. Next unlocks after the key is valid."),
                Body(CopilotInputNotice),
                Label("GitHub token (stored securely when you save)", token), advanced,
                GuideParts.ButtonRow(                connect), connectStatus)),
            AIModelSelectionPanel.Create(fastPick, smartPick, reasoning, customReasoning, validateReasoning, recommend, howItWorks,
                modelHelp, modelsStatus, reasoningNote, modelNotes, out var modelActions, stateControls: [model, fastModel]),
            GuideParts.Card(GuideParts.Vertical(GuideParts.Title("Large input"),
                sendLimit.View, Label("Parts sent at the same time", parts), parallelNotice)),
            GuideParts.Card(GuideParts.Vertical(GuideParts.Title("Review and save"),
                reviewSummary,
                Body("Validate starts the installed CLI and sends the test instructions below with this message: Reply with exactly: OK. It checks the executable, token and selected model. GitHub usage limits or charges may apply."),
                new Expander { Header = "Tern's test instructions", Content = Body(AIRequest.ConnectionTest("").Instructions.Trim()) },
                Body("Your documents and question are not included in this test."), validation,
                Body("Save connection becomes available after a successful validation. It stores the settings on this device and protects the token in Windows Credential Manager."),
                BuildTry()))
        };
        var stack = new StackPanel(); foreach (var item in pages) stack.Children.Add(item);
        var steps = new ContentControl();
        var scroll = new ScrollViewer { Content = stack, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        void Page(int selected)
        {
            page = selected; for (var i = 0; i < pages.Length; i++) pages[i].IsVisible = i == page;
            AIModelSelectionPanel.PlaceErrorHelp(reasoningHelp, modelActions, stack, page == 1);
            steps.Content = GuideParts.ConnectionSteps(page + 1, "Choose service", "Connect", "Choose models", "Large input", "Review and save");
            next.IsVisible = page < 3; save.IsVisible = validate.IsVisible = page == 3;
            actions.SetPrimary(page < 3 ? next : save);
            back.IsVisible = true; cancel.IsVisible = operation is not null; scroll.Offset = default;
            RefreshMessage(); RefreshNext(); RefreshSave();
            using (profiles.RequestSettings())
            {
                var fast = AIConnectionRules.EffectiveModel(fastModel.Text, model.Text);
                var smart = AIConnectionRules.EffectiveModel(model.Text, fastModel.Text);
                reviewSummary.Text = $"Service: GitHub Copilot\nDestination: {executable.Text}\nFast model: {(fast.Length == 0 ? "Provider default" : fast)}\nSmart model: {(smart.Length == 0 ? "Provider default" : smart)}\nReasoning: {(effort.Length == 0 ? "Provider default" : AIConnectionRules.ReasoningLabel(effort))}\nCharacters to send at one time: {sendLimit.Input.Text}\nParts sent at the same time: {AIConfig.Limit("copilot.parallelParts")}\nRequest timeout: {AIConfig.Limit("copilot.replySeconds")} seconds";
            }
            if (IsActive) DialogParts.FocusPage(pages[page], page == 0 ? connect : validate);
        }
        next.Click += (_, _) =>
        {
            if (operation is not null || sendLimit.Problem is not null || page == 1 && ReasoningProblem() is not null) return;
            if (page == 1 && customReasoning.IsVisible && !reasoningPassed) return;
            if (page == 0 && connected != (executable.Text ?? "", token.Text ?? ""))
            { status.Text = "Choose Validate key and wait for it to pass before continuing."; return; }
            if (page < 3) Page(page + 1);
        };
        save.Click += (_, _) =>
        {
            if (operation is not null) return;
            if (validated != ValidationInputs())
            { status.Text = "Validate these settings successfully before saving."; return; }
            if (profiles.Save()) { status.Text = "Connection saved."; Close(); }
        };
        back.Click += (_, _) =>
        {
            if (operation is not null) return;
            if (page == 0) Close();
            else Page(page - 1);
        };
        validate.Click += async (_, _) => await ValidateAsync(false);
        validateReasoning.Click += async (_, _) => await ValidateAsync(true);
        async Task ValidateAsync(bool reasoningOnly)
        {
            if (operation is not null || reasoningOnly && (page != 1 || !customReasoning.IsVisible)) return;
            if (reasoningOnly)
            {
                reasoningPassed = false;
                if (ReasoningProblem() is { } problemText)
                {
                    status.Text = reasoningResult = problemText;
                    RefreshNext(); RefreshSave();
                    customReasoning.Focus();
                    return;
                }
            }
            int revision = reasoningRevision;
            validated = null; InvalidateMessage();
            var snapshot = ValidationInputs();
            using var pending = new CancellationTokenSource(); operation = pending;
            next.IsEnabled = back.IsEnabled = validate.IsEnabled = false; cancel.IsEnabled = true; cancel.IsVisible = true;
            RefreshSave();
            status.Text = validation.Text = "Testing the installed CLI, authentication and model…";
            try
            {
                using var settings = profiles.RequestSettings();
                var probe = AIRequest.ConnectionTest(AIConnectionClient.ValidationMessage);
                if (sendLimit.Problem is { } problem) throw new InvalidOperationException(problem);
                if (snapshot.Characters is { } limit && probe.CharacterCount > limit)
                    throw new InvalidOperationException(AIWorkspaceService.TooMuchText(probe.CharacterCount, "This connection", limit));
                var selectedModels = new[] { AIConnectionRules.EffectiveModel(snapshot.FastModel, snapshot.Model), AIConnectionRules.EffectiveModel(snapshot.Model, snapshot.FastModel) }.Distinct(StringComparer.Ordinal).ToArray();
                foreach (var selectedModel in selectedModels)
                {
                    var answer = await client.SendAsync(snapshot.Executable, selectedModel, snapshot.Token, probe with { ReasoningEffort = string.IsNullOrEmpty(snapshot.Effort) ? null : snapshot.Effort }, pending.Token);
                    if (string.IsNullOrWhiteSpace(answer)) throw new InvalidOperationException(AIConfig.Message("err.copilotConnectionWindow.theCliReturnedNoTextGenerationCouldNotBeVerified"));
                }
                if (snapshot != ValidationInputs() || revision != reasoningRevision) throw new InvalidOperationException(AIConfig.Message("err.copilotConnectionWindow.settingsChangedDuringValidationValidateAgain"));
                if (reasoningOnly)
                {
                    reasoningPassed = true;
                    status.Text = reasoningResult = "Reasoning validated for the selected models.";
                    return;
                }
                validated = snapshot; status.Text = validation.Text = "Validation passed. The CLI returned a model response. You can save this connection."; RefreshSave();
            }
            catch (OperationCanceledException) { status.Text = validation.Text = "Check canceled. Try again when you are ready."; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            { status.Text = validation.Text = "Validation failed. " + Tern.App.Shell.UserProblem.Plain(ex); }
            finally { if (reasoningOnly && !reasoningPassed && revision == reasoningRevision) reasoningResult = status.Text;
                operation = null; back.IsEnabled = validate.IsEnabled = true; RefreshNext(); RefreshSave(); cancel.IsEnabled = false; cancel.IsVisible = false; }
        }
        connect.Click += async (_, _) =>
        {
            if (operation is not null) return;
            connected = null;
            var reviewedLimits = profiles.LimitsJson;
            var snapshot = (Executable: executable.Text ?? "", Token: token.Text ?? "");
            using var pending = new CancellationTokenSource(); operation = pending;
            next.IsEnabled = back.IsEnabled = connect.IsEnabled = false; cancel.IsEnabled = true; cancel.IsVisible = true;
            RefreshSave();
            status.Text = connectStatus.Text = "Validating your key with the installed Copilot CLI…";
            try
            {
                using var settings = profiles.RequestSettings();
                AIConnectionCheck? discovered = null;
                string? discoveryProblem = null;
                try { discovered = await client.DiscoverModelsAsync(snapshot.Executable, snapshot.Token, pending.Token); }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException) { discoveryProblem = Tern.App.Shell.UserProblem.Plain(ex); }
                var answer = await client.SendAsync(snapshot.Executable, model.Text ?? "", snapshot.Token, AIConnectionClient.ValidationMessage, pending.Token);
                if (reviewedLimits != profiles.LimitsJson || snapshot != (executable.Text ?? "", token.Text ?? "")) throw new InvalidOperationException(AIConfig.Message("err.copilotConnectionWindow.settingsChangedWhileConnectingConnectAgain"));
                if (string.IsNullOrWhiteSpace(answer)) throw new InvalidOperationException(AIConfig.Message("err.copilotConnectionWindow.theCliReturnedNoTextTheConnectionCouldNotBe"));
                connected = snapshot;
                if (discovered is not null) LoadCatalog(discovered);
                else modelsStatus.Text = "Model discovery could not complete. Enter models accepted by your account and validate them. " + discoveryProblem;
                status.Text = connectStatus.Text = "Key is valid. Choose Next."; RefreshNext();
            }
            catch (OperationCanceledException) { status.Text = connectStatus.Text = "Check canceled. Try again when you are ready."; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            { status.Text = connectStatus.Text = "Could not connect. " + Tern.App.Shell.UserProblem.Plain(ex); }
            finally { operation = null; back.IsEnabled = connect.IsEnabled = true; RefreshNext(); cancel.IsEnabled = false; cancel.IsVisible = false; }
        };
        Content = GuideParts.Frame(GuideParts.Vertical(GuideParts.Title("AI connections"), steps), scroll,
            GuideParts.Vertical(status, actions));
        if (selectedProfileId is not null) profiles.Select(selectedProfileId);
        SyncModels(); RefreshReasoning(); Page(0);
    }
    private static TextBox Field(string name, string text)
    { var field = new TextBox { Text = text, PlaceholderText = name, [!TextBox.FontSizeProperty] = GuideParts.Font("Body").ToBinding() }; AutomationProperties.SetName(field, name); return field; }
    private static StackPanel Label(string name, Control control) => GuideParts.Vertical(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, control);
    private static TextBlock Body(string text) => GuideParts.Body(text);
}
