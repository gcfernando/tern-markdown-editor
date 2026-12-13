using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tern.App.AI;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

/// <summary>Two-step MCP server setup: configure, then validate and save. Discovery only; no tool is ever called and no document or AI-model access.</summary>
public sealed class MCPConnectionsWindow : Window
{

    public MCPConnectionsWindow() : this(new MCPConnectionClient()) { }
    public MCPConnectionsWindow(string? settingsDirectory, IAICredentialStore? credentialStore = null, string? selectedProfileId = null, bool useTools = false)
        : this(new MCPConnectionClient(), settingsDirectory, credentialStore, selectedProfileId, useTools) { }
    internal MCPConnectionsWindow(MCPConnectionClient client, string? settingsDirectory = null, IAICredentialStore? credentialStore = null, string? selectedProfileId = null, bool useTools = false)
    {
        DialogParts.SetupWizard(this, "MCP servers", DialogGuidance.Connections, DialogSizeFamily.MCPServers);
        this[!FontSizeProperty] = GuideParts.Font("Body").ToBinding(); MinWidth = 640; MinHeight = 580;
        var endpoint = Field("MCP server endpoint", "");
        endpoint.PlaceholderText = AIConfig.Message("ui.mcpEndpointExample");
        var key = Field("Bearer token (optional)", ""); key.PasswordChar = '●'; key.MaxLength = AIConfig.Current.Mcp.Limit("mcp.keyLength");
        var username = Field("MCP username (optional)", ""); username.MaxLength = AIConfig.Current.Mcp.Limit("mcp.credentialBytes");
        var password = Field("MCP password (optional)", ""); password.PasswordChar = '●'; password.MaxLength = AIConfig.Current.Mcp.Limit("mcp.credentialBytes");
        var secret = new TextBox();
        var close = new Button { Content = "Cancel", IsCancel = true };
        AutomationProperties.SetName(close, "Cancel and close");
        var next = new Button { Content = "Next", Classes = { "accent" } };
        var back = new Button { Content = "Back" };
        var validate = new Button { Content = "Validate" };
        var save = new Button { Content = "Save", IsEnabled = false };
        var status = MessageTones.Follow(Body("Opening this dialog makes no network request. Validate contacts only the server you entered."));
        var profiles = new IntegrationProfileEditor(ConnectionKinds.Mcp, endpoint, new TextBox { Text = "" }, secret, status, settingsDirectory, credentialStore);
        var actions = GuideParts.Actions(save, close, back, next, validate);
        actions.Leading = [back]; actions.Refresh();

        var serverName = Value(); var serverVersion = Value(); var protocol = Value(); var toolSupport = Value(); var address = Value(); var signIn = Value();
        var validation = Body("Not validated yet. Choose Validate to check this server.");
        validation.FontWeight = FontWeight.SemiBold;
        var toolList = GuideParts.Vertical();
        var details = new Grid { ColumnDefinitions = new("Auto,*,Auto,*"), RowDefinitions = new("Auto,Auto,Auto") };
        details[!Grid.ColumnSpacingProperty] = GuideParts.Space(16).ToBinding(); details[!Grid.RowSpacingProperty] = GuideParts.Space(8).ToBinding();
        void Detail(int row, int column, string name, TextBlock value)
        {
            var label = new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Top };
            Grid.SetRow(label, row); Grid.SetColumn(label, column); Grid.SetRow(value, row); Grid.SetColumn(value, column + 1);
            details.Children.Add(label); details.Children.Add(value);
        }
        Detail(0, 0, "Server", serverName); Detail(0, 2, "Version", serverVersion);
        Detail(1, 0, "Protocol", protocol); Detail(1, 2, "Tools", toolSupport);
        Detail(2, 0, "Endpoint", address); Detail(2, 2, "Sign-in", signIn);

        var pages = Array.Empty<Control>();
        var steps = new ContentControl();
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        int page = 0;
        CancellationTokenSource? operation = null;
        (string Endpoint, string Key, string User, string Password, string? Limits)? validated = null;
        var syncing = false;
        (string Endpoint, string Key, string User, string Password, string? Limits) Inputs() => ((endpoint.Text ?? "").Trim(), key.Text ?? "", username.Text ?? "", password.Text ?? "", profiles.LimitsJson);
        string SignIn() => (username.Text ?? "").Length > 0 ? "Username and password" : (key.Text ?? "").Length > 0 ? "Bearer token" : "None";
        void ClearResult()
        {
            serverName.Text = serverVersion.Text = protocol.Text = toolSupport.Text = "—";
            address.Text = (endpoint.Text ?? "").Trim().Length > 0 ? (endpoint.Text ?? "").Trim() : "—"; signIn.Text = SignIn();
            toolList.Children.Clear();
            toolList.Children.Add(GuideParts.Caption("Tools appear here after you validate."));
        }
        void Refresh()
        {
            var busy = operation is not null;
            var current = validated is { } v && v == Inputs();
            validate.IsEnabled = !busy; save.IsEnabled = !busy && current; next.IsEnabled = !busy; back.IsEnabled = !busy;
        }
        void Invalidate()
        {
            if (validated is not null)
            {
                validated = null; ClearResult();
                validation.Text = "Settings changed. Choose Validate again before saving.";
            }
            else { address.Text = (endpoint.Text ?? "").Trim().Length > 0 ? (endpoint.Text ?? "").Trim() : "—"; signIn.Text = SignIn(); }
            Refresh();
        }
        void Pack()
        {
            if (syncing) return;
            syncing = true;
            try { secret.Text = MCPCredentials.Pack(key.Text ?? "", username.Text ?? "", password.Text ?? ""); }
            finally { syncing = false; }
        }
        profiles.LimitsChanged += Invalidate;
        profiles.LimitsApplied += () =>
        {
            key.MaxLength = AIConfig.Current.Mcp.Limit("mcp.keyLength");
            username.MaxLength = password.MaxLength = AIConfig.Current.Mcp.Limit("mcp.credentialBytes");
        };
        endpoint.TextChanged += (_, _) => Invalidate();
        key.TextChanged += (_, _) => { Pack(); Invalidate(); };
        username.TextChanged += (_, _) => { Pack(); Invalidate(); };
        password.TextChanged += (_, _) => { Pack(); Invalidate(); };
        secret.GetObservable(TextBox.TextProperty).Subscribe(new Avalonia.Reactive.AnonymousObserver<string?>(_ =>
        {
            if (syncing) return;
            syncing = true;
            try { (key.Text, username.Text, password.Text) = MCPCredentials.Unpack(secret.Text ?? ""); }
            finally { syncing = false; }
            Invalidate();
        }));
        Uri Endpoint()
        {
            if (!Uri.TryCreate((endpoint.Text ?? "").Trim(), UriKind.Absolute, out var uri) || !AIConnectionClient.IsAllowedEndpoint(uri))
                throw new ArgumentException(AIConfig.Message("err.mCPConnectionsWindow.enterAnHttpsMcpEndpointOrHttpOnLocalhostWithout"));
            return uri;
        }
        void CheckCredentials()
        {
            if (MCPCredentials.Problem(key.Text ?? "", username.Text ?? "", password.Text ?? "") is { } problem) throw new ArgumentException(problem);
        }
        async Task RunAsync(Func<CancellationToken, Task> action)
        {
            if (operation is not null) return;
            using var request = new CancellationTokenSource(); operation = request; Refresh();
            try
            {
                using var settings = profiles.RequestSettings();
                client.ConnectionLimits = AIConfig.ConnectionLimits;
                client.ConnectionId = profiles.SelectedId;
                await action(request.Token);
            }
            catch (OperationCanceledException) { status.Text = "Canceled. Nothing was saved."; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
            { status.Text = ex is System.Text.Json.JsonException ? "The server response was not valid JSON." : Tern.App.Shell.UserProblem.Plain(ex); }
            finally { operation = null; Refresh(); }
        }
        validate.Click += (_, _) => _ = RunAsync(async token =>
        {
            validated = null; ClearResult(); Refresh();
            validation.Text = "Validating…";
            var target = Endpoint(); CheckCredentials();
            var inputs = Inputs();
            status.Text = "Contacting the server to check its address, sign-in, protocol and tools. No tool is called.";
            try
            {
                var info = await client.InitializeAsync(target, inputs.Key, inputs.User, inputs.Password, token);
                var found = await client.ListToolsAsync(token);
                if (inputs != Inputs()) { validation.Text = "Settings changed while validating. Choose Validate again."; return; }
                profiles.SuggestName(info.Name);
                serverName.Text = info.Name.Length > 0 ? info.Name : "—"; serverVersion.Text = info.Version.Length > 0 ? info.Version : "—";
                protocol.Text = "MCP " + info.ProtocolVersion;
                toolSupport.Text = info.HasTools ? found.Count + (found.Count == 1 ? " tool" : " tools") : "Not offered by this server";
                toolList.Children.Clear();
                if (found.Count == 0) toolList.Children.Add(GuideParts.Caption("This server did not list any tools."));
                foreach (var tool in found) toolList.Children.Add(ToolRow(tool));
                validated = inputs;
                validation.Text = "Validated successfully.";
                status.Text = info.HasTools ? "The server is reachable and signed in. Choose Save to keep this connection." : "The server answered but does not advertise tools. You can still save it.";
            }
            catch { validation.Text = "Validation failed. Nothing was saved."; throw; }
        });
        next.Click += (_, _) =>
        {
            if (operation is not null) return;
            try { Endpoint(); CheckCredentials(); }
            catch (ArgumentException ex) { status.Text = ex.Message; return; }
            Page(1);
        };
        back.Click += (_, _) => { if (operation is null) Page(0); };
        save.Click += (_, _) =>
        {
            if (operation is not null) return;
            if (validated is not { } v || v != Inputs()) { status.Text = "Validate these settings successfully before saving."; Refresh(); return; }
            if (profiles.Save()) Close();
        };
        close.Click += (_, _) => Close();
        Closed += async (_, _) =>
        {
            operation?.Cancel(); key.Text = ""; password.Text = ""; secret.Text = ""; validated = null;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(AIConfig.Limit("mcp.disconnectSeconds")));
            try { await client.DisconnectAsync(deadline.Token); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { }
            finally { client.Dispose(); }
        };

        var compatibility = new Expander { Header = "Advanced: server compatibility and limits", HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = Body($"Supported: MCP {MCPConnectionClient.SupportedProtocol} over Streamable HTTP, JSON and request-scoped SSE, bearer tokens, and username and password (HTTP Basic). Not supported: stdio, OAuth sign-in, server-initiated sampling/elicitation, background event streams, resume/reconnect or the newer 2026 protocol. Limits: {AIConfig.Current.Mcp.Limit("mcp.discoveryTools"):N0} tools, {AIConfig.Current.Mcp.Limit("mcp.pages"):N0} pages, {MCPConnectionClient.MaximumResponseBytes:N0} response bytes and a {AIConfig.Current.Mcp.Limit("mcp.deadlineSeconds"):N0}-second deadline.") };
        var credentials = new Grid { ColumnDefinitions = new("*,*") };
        credentials[!Grid.ColumnSpacingProperty] = GuideParts.Space(12).ToBinding();
        var userBox = Label("Username", username); var passwordBox = Label("Password", password);
        Grid.SetColumn(passwordBox, 1); credentials.Children.Add(userBox); credentials.Children.Add(passwordBox);
        pages = new Control[]
        {
            GuideParts.Card(GuideParts.Vertical(GuideParts.Title("Configure your MCP server"), profiles.Content,
                Label("Server address", endpoint),
                GuideParts.Caption("Sign-in. Fill in only what the server asks for: a bearer token, or a username and password. Both are stored securely when you save."),
                Label("Bearer token", key),                 credentials, compatibility)),
            GuideParts.Vertical(
                GuideParts.Card(GuideParts.Vertical(GuideParts.Title("Validate and save"),
                    Body("Validate checks the address, sign-in, protocol and tool list. It never calls a tool or sends document content. Save becomes available once validation succeeds."),
                                    validation, details)),
                GuideParts.Card(GuideParts.Vertical(GuideParts.Title("Tools offered by this server"),
                    new ScrollViewer { Content = toolList, MaxHeight = 520, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                                        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto })))
        };
        var stack = new StackPanel(); foreach (var item in pages) stack.Children.Add(item);
        scroll.Content = stack;
        void Page(int selected)
        {
            page = selected; for (var i = 0; i < pages.Length; i++) pages[i].IsVisible = i == page;
            steps.Content = GuideParts.ConnectionSteps(page, "Configure", "Validate and save");
            back.IsVisible = page == 1; next.IsVisible = page == 0; validate.IsVisible = save.IsVisible = page == 1;
            actions.SetPrimary(page == 0 ? next : save);
            if (page == 1) { address.Text = (endpoint.Text ?? "").Trim(); signIn.Text = SignIn(); }
            scroll.Offset = default; Refresh();
            if (IsActive) DialogParts.FocusPage(pages[page], validate);
        }
        Content = GuideParts.Frame(GuideParts.Vertical(GuideParts.Title("MCP Servers"), steps), scroll,
            GuideParts.Vertical(status, actions));
        ClearResult();
        var selected = selectedProfileId is not null && profiles.Select(selectedProfileId);
        Page(selected && useTools ? 1 : 0);
        if (selected && useTools) status.Text = "MCP server loaded. Choose Validate to check it. Tern has not contacted it yet.";
    }
    private static TextBox Field(string name, string text)
    { var field = new TextBox { Text = text, PlaceholderText = name, [!TextBox.FontSizeProperty] = GuideParts.Font("Body").ToBinding() }; AutomationProperties.SetName(field, name); return field; }
    private static StackPanel Label(string name, Control control) => GuideParts.Vertical(new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, control);
    private static TextBlock Body(string text) => GuideParts.Body(text);
    private static TextBlock Value() => new() { TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2, HorizontalAlignment = HorizontalAlignment.Stretch };
    private static StackPanel ToolRow(MCPTool tool)
    {
        var name = new TextBlock { Text = tool.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var description = new TextBlock { Text = MCPAnswerEngine.ShortDescription(tool.Description, AIConfig.Limit("mcp.shortDescriptionList")), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = .85 };
        ToolTip.SetTip(description, string.Join(' ', tool.Description.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        var badge = tool.ReadOnly ? "" : "  ·  not marked read-only, so Connect with MCP will not run it";
        var row = GuideParts.Vertical(name, description);
        if (badge.Length > 0) row.Children.Add(GuideParts.Caption(badge.TrimStart(' ', '·')));
        return row;
    }
}
