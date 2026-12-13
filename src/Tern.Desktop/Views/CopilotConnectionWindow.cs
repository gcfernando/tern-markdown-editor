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
        DialogParts.SetupWizard(this, "GitHub Copilot", DialogGuidance.Connections, DialogSizeFamily.Copilot);
        this[!FontSizeProperty] = GuideParts.Font("Body").ToBinding(); MinWidth = 640; MinHeight = 500;
        var executable = Field($"Installed native {AIConfig.Current.Copilot.ExecutableName}", CopilotTextClient.DefaultExecutable);
        var model = Field("Copilot model", ""); model.MaxLength = AIConfig.Limit("copilot.modelLength");
        var token = Field("GitHub token with Copilot Requests permission", ""); token.PasswordChar = '●'; token.MaxLength = AIConfig.Limit("credentialLength");
        var prompt = new ProseBox { MinHeight = 150, MaxLength = AIConnectionRules.MaximumSendCharacters }; prompt.SetAutomationName("Exact reviewed text to send");
        var response = Field("Copilot response", ""); response.IsReadOnly = true; response.AcceptsReturn = true; response.TextWrapping = TextWrapping.Wrap; response.MinHeight = 140;
        var send = new Button { Content = "Send request", IsEnabled = false };
        var cancel = new Button { Content = "Cancel request", IsEnabled = false, IsVisible = false };
        var close = new Button { Content = "Cancel", IsCancel = true };
        AutomationProperties.SetName(close, "Cancel and close");
        var status = MessageTones.Follow(Body("No CLI process or model request has been started.")); AutomationProperties.SetName(status, "Copilot connection status");
        var sendLimit = new SendLimitField(strongLabel: true);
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
        (string Executable, string Model, string Token, int? Characters, string? Limits)? validated = null;
        (string Executable, string Model, string Token, int? Characters, string? Limits) ValidationInputs() =>
            (executable.Text ?? "", model.Text ?? "", token.Text ?? "", sendLimit.Value, profiles.LimitsJson);
        int page = 0;
        CancellationTokenSource? operation = null;
        void RefreshNext() => next.IsEnabled = operation is null && sendLimit.Problem is null && (page != 0 || connected == (executable.Text ?? "", token.Text ?? ""));
        var parallelNotice = Body(ParallelDescription());
        static string ParallelDescription() =>
            $"Parts sent at the same time: {AIConfig.Limit("copilot.parallelParts")}. Change this connection's copilot.parallelParts setting in Advanced operational limits. {AIConnectionRules.TotalSizeNote}";
        void RefreshSave() => save.IsEnabled = operation is null && validated == ValidationInputs();
        (string Executable, string Model, string Token, string Prompt) Inputs() => (executable.Text ?? "", model.Text ?? "", token.Text ?? "", prompt.Text ?? "");
        const string promptRequired = "Enter text before sending.";
        string? MessageProblem() => sendLimit.Problem ?? (string.IsNullOrWhiteSpace(prompt.Text) ? promptRequired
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
        void Invalidate() { InvalidateMessage(); validated = null; validation.Text = "Settings changed. Validate this connection again."; RefreshSave(); }
        void Disconnect() { connected = null; connectStatus.Text = "Settings changed. Validate your key again."; Invalidate(); RefreshNext(); }
        profiles.LimitsChanged += Disconnect;
        profiles.LimitsApplied += () =>
        {
            parallelNotice.Text = ParallelDescription();
            model.MaxLength = AIConfig.Limit("copilot.modelLength");
            token.MaxLength = AIConfig.Limit("credentialLength");
            prompt.MaxLength = AIConnectionRules.MaximumSendCharacters;
        };
        executable.TextChanged += (_, _) => Disconnect(); model.TextChanged += (_, _) => Invalidate(); token.TextChanged += (_, _) => Disconnect(); prompt.TextChanged += (_, _) => InvalidateMessage();
        send.Click += async (_, _) =>
        {
            if (MessageProblem() is { } problem) { status.Text = problem; RefreshMessage(); return; }
            if (operation is not null) return;
            var approved = Inputs();
            var request = AIRequest.ConnectionTest(approved.Prompt);
            if (sendLimit.Value is { } allowed && request.CharacterCount > allowed)
            { status.Text = AIWorkspaceService.TooMuchText(request.CharacterCount, "This connection", allowed); return; }
            using var pending = new CancellationTokenSource(); operation = pending; send.IsEnabled = false; cancel.IsEnabled = true; cancel.IsVisible = true; next.IsEnabled = back.IsEnabled = save.IsEnabled = false;
            status.Text = "Waiting for the installed Copilot CLI…";
            try
            {
                using var settings = profiles.RequestSettings();
                response.Text = await client.SendAsync(approved.Executable, approved.Model, approved.Token, request, pending.Token);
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
        var pages = new Control[]
        {
            GuideParts.Card(GuideParts.Vertical(GuideParts.Title("Connect"), profiles.Content,
                Body("Use an account with Copilot access and the installed native Copilot CLI. Create a fine-grained personal access token with your personal account as Resource owner; under Account permissions, add Copilot Requests. Paste that token below, then choose Validate key. Next unlocks after the key is valid."),
                Body(CopilotInputNotice),
                Label("GitHub token (stored securely when you save)", token), advanced,
                GuideParts.ButtonRow(                connect), connectStatus)),
            GuideParts.Card(GuideParts.Vertical(GuideParts.Title("Choose models"),
                Body("Copilot decides which models your account can use, and the installed CLI has no model list to show here. Leave the model blank to use the CLI selection, or enter a model available to your account."),
                Label("Copilot model (blank uses the CLI selection)",                 model))),
            GuideParts.Card(GuideParts.Vertical(GuideParts.Title("Large input"),
                parallelNotice,
                sendLimit.View)),
            GuideParts.Card(GuideParts.Vertical(GuideParts.Title("Review and save"),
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
            steps.Content = GuideParts.ConnectionSteps(page, "Connect", "Models", "Large input", "Review and save");
            next.IsVisible = page < 3; save.IsVisible = validate.IsVisible = page == 3;
            actions.SetPrimary(page < 3 ? next : save);
            back.IsVisible = page > 0; cancel.IsVisible = operation is not null; scroll.Offset = default;
            RefreshMessage(); RefreshNext(); RefreshSave();
            if (IsActive) DialogParts.FocusPage(pages[page], page == 0 ? connect : validate);
        }
        next.Click += (_, _) =>
        {
            if (operation is not null || sendLimit.Problem is not null) return;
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
        back.Click += (_, _) => { if (operation is null) Page(Math.Max(0, page - 1)); };
        validate.Click += async (_, _) =>
        {
            if (operation is not null) return;
            validated = null; InvalidateMessage();
            var snapshot = ValidationInputs();
            using var pending = new CancellationTokenSource(); operation = pending;
            next.IsEnabled = back.IsEnabled = validate.IsEnabled = false; cancel.IsEnabled = true; cancel.IsVisible = true;
            status.Text = validation.Text = "Testing the installed CLI, authentication and model…";
            try
            {
                using var settings = profiles.RequestSettings();
                var probe = AIRequest.ConnectionTest(AIConnectionClient.ValidationMessage);
                if (sendLimit.Problem is { } problem) throw new InvalidOperationException(problem);
                if (snapshot.Characters is { } limit && probe.CharacterCount > limit)
                    throw new InvalidOperationException(AIWorkspaceService.TooMuchText(probe.CharacterCount, "This connection", limit));
                var answer = await client.SendAsync(snapshot.Executable, snapshot.Model, snapshot.Token, probe, pending.Token);
                if (snapshot != ValidationInputs()) throw new InvalidOperationException(AIConfig.Message("err.copilotConnectionWindow.settingsChangedDuringValidationValidateAgain"));
                if (string.IsNullOrWhiteSpace(answer)) throw new InvalidOperationException(AIConfig.Message("err.copilotConnectionWindow.theCliReturnedNoTextGenerationCouldNotBeVerified"));
                validated = snapshot; status.Text = validation.Text = "Validation passed. The CLI returned a model response. You can save this connection."; RefreshSave();
            }
            catch (OperationCanceledException) { status.Text = validation.Text = "Check canceled. Try again when you are ready."; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            { status.Text = validation.Text = "Validation failed. " + Tern.App.Shell.UserProblem.Plain(ex); }
            finally { operation = null; back.IsEnabled = validate.IsEnabled = true; RefreshNext(); RefreshSave(); cancel.IsEnabled = false; cancel.IsVisible = false; }
        };
        connect.Click += async (_, _) =>
        {
            if (operation is not null) return;
            connected = null;
            var reviewedLimits = profiles.LimitsJson;
            var snapshot = (Executable: executable.Text ?? "", Token: token.Text ?? "");
            using var pending = new CancellationTokenSource(); operation = pending;
            next.IsEnabled = back.IsEnabled = connect.IsEnabled = false; cancel.IsEnabled = true; cancel.IsVisible = true;
            status.Text = connectStatus.Text = "Validating your key with the installed Copilot CLI…";
            try
            {
                using var settings = profiles.RequestSettings();
                var answer = await client.SendAsync(snapshot.Executable, model.Text ?? "", snapshot.Token, AIConnectionClient.ValidationMessage, pending.Token);
                if (reviewedLimits != profiles.LimitsJson || snapshot != (executable.Text ?? "", token.Text ?? "")) throw new InvalidOperationException(AIConfig.Message("err.copilotConnectionWindow.settingsChangedWhileConnectingConnectAgain"));
                if (string.IsNullOrWhiteSpace(answer)) throw new InvalidOperationException(AIConfig.Message("err.copilotConnectionWindow.theCliReturnedNoTextTheConnectionCouldNotBe"));
                connected = snapshot; status.Text = connectStatus.Text = "Key is valid. Choose Next."; RefreshNext();
            }
            catch (OperationCanceledException) { status.Text = connectStatus.Text = "Check canceled. Try again when you are ready."; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            { status.Text = connectStatus.Text = "Could not connect. " + Tern.App.Shell.UserProblem.Plain(ex); }
            finally { operation = null; back.IsEnabled = connect.IsEnabled = true; RefreshNext(); cancel.IsEnabled = false; cancel.IsVisible = false; }
        };
        Content = GuideParts.Frame(GuideParts.Vertical(GuideParts.Title("GitHub Copilot"), steps), scroll,
            GuideParts.Vertical(status, actions));
        if (selectedProfileId is not null) profiles.Select(selectedProfileId);
        Page(0);
    }
    private static TextBox Field(string name, string text)
    { var field = new TextBox { Text = text, PlaceholderText = name, [!TextBox.FontSizeProperty] = GuideParts.Font("Body").ToBinding() }; AutomationProperties.SetName(field, name); return field; }
    private static StackPanel Label(string name, Control control) => GuideParts.Vertical(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, control);
    private static TextBlock Body(string text) => GuideParts.Body(text);
}
