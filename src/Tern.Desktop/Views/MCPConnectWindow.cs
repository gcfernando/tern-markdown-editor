using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using System.Text.Json;
using Avalonia.Media;
using Avalonia.Threading;
using Tern.App.Shell;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

/// <summary>What the Connect with MCP wizard needs from the main window. Apply adds the answer to the note and returns false if it could not.</summary>
internal sealed record MCPConnectHost(AIWorkspaceService Ai, IReadOnlyList<WorkspaceConnection> Servers, string? PreferredServer,
    string FileName, int Line, bool HasSelection, bool PrivateWorkspace, bool OfflineMode, Func<MCPAnswer, string, MCPInsertMode, bool> Apply,
    Func<string, CancellationToken, Task<(IReadOnlyList<MCPTool> Tools, int Hidden)>>? LoadMethods = null, MCPAnswerRunner? Runner = null);

/// <summary>One line in the method list: the automatic choice (no tool) or one read-only method of the server.</summary>
internal sealed record MethodChoice(MCPTool? Tool, string Title, string Summary);

/// <summary>
/// Four-step wizard: Question, Insert and AI, Review, Answer. Nothing is sent until the person agrees on Review, and the note
/// changes only when they choose Close on the last step.
/// </summary>
internal sealed class MCPConnectWindow : Window
{
    private static readonly string[] Steps = ["Question", "Insert and AI", "Review", "Answer"];

    private readonly MCPConnectHost _host;
    private readonly ContentControl _steps = new();
    private readonly Button _back = new() { Content = "Back" };
    private readonly Button _startOver = new() { Content = "Start over", IsVisible = false };
    private readonly Button _next = new() { Content = "Next", Classes = { "accent" } };
    private readonly Button _cancel = new() { Content = "Cancel", IsCancel = true };
    private readonly DialogActions _actions;
    private readonly ComboBox _server = new() { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "No MCP server saved" };
    private readonly ProseBox _question = new()
    {
        MinHeight = 140,
        PlaceholderText = "Enter the question you want this server to answer.",
    };
    private readonly CheckBox _manual = new() { Content = "Run a read-only method without AI" };
    private readonly TextBox _arguments = new() { Text = "{}", AcceptsReturn = true, MinHeight = 100, TextWrapping = TextWrapping.Wrap };
    private readonly ScrollViewer _schema = new() { MaxHeight = 140 };
    private readonly TextBlock _schemaText = GuideParts.Body("");
    private readonly TextBlock _questionLabel = GuideParts.Caption("What do you want to find?");
    private readonly TextBlock _argumentsLabel = GuideParts.Caption("Method arguments (JSON)");
    private readonly TextBlock _manualConsentText = GuideParts.Body("Tern sends the displayed arguments directly to the selected MCP method. Review the destination, method and values before the call.");
    private Control? _aiConsentText;
    private Control? _writerSection;
    private IReadOnlyList<MCPTool> _loadedTools = [];
    private int _hiddenTools;
    private readonly TextBlock _count = GuideParts.Caption("");
    private readonly ComboBox _method = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _methodStatus = GuideParts.Caption("");
    private readonly TextBlock _methodNote = GuideParts.Body("");
    private readonly Button _retryMethods = new() { Content = "Reload methods" };
    private bool _methodsReady;
    private CancellationTokenSource? _load;
    private Task _methodDiscovery = Task.CompletedTask;
    private readonly MessageBar _questionNote = new();
    private readonly RadioButton _atCursor = new() { GroupName = "place", IsChecked = true, Content = "At the cursor" };
    private readonly RadioButton _replace = new() { GroupName = "place", Content = "Replace the selected text" };
    private readonly RadioButton _atEnd = new() { GroupName = "place", Content = "At the end of the note" };
    private readonly RadioButton _section = new() { GroupName = "place", Content = "As a new section at the end" };
    private readonly ComboBox _ai = new() { HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "No AI connection saved" };
    private readonly MessageBar _aiNote = new();
    private readonly TextBlock _summary = GuideParts.Body("");
    private readonly CheckBox _consent = new();
    private readonly MessageBar _consentNote = new();
    private readonly TextBlock _status = GuideParts.Body("");
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, IsVisible = false };
    private readonly StackPanel _stageList = new() { Spacing = 4 };
    private readonly TextBlock[] _stages = [GuideParts.Body(""), GuideParts.Body(""), GuideParts.Body(""), GuideParts.Body("")];
    private readonly MessageBar _banner = new();
    private readonly SelectableTextBlock _answerText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _source = GuideParts.Caption("");
    private readonly TextBlock _how = GuideParts.Body("");
    private readonly Border _answerCard;
    private readonly Border _howCard;
    private readonly Control[] _pages;
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

    private int _page;
    private MCPAnswer? _result;
    private CancellationTokenSource? _run;
    private bool _closed;
    private bool _leaving;
    private bool _refreshingConnections;

    public MCPConnectWindow(MCPConnectHost host)
    {
        _host = host;
        DialogParts.Setup(this, "Connect with MCP", 900, 900, DialogGuidance.ConnectMcp, stableViewport: true, sizeFamily: DialogSizeFamily.ConnectMcp);
        CanMaximize = true; CanMinimize = false;
        Classes.Add("ai-connection-wizard");
        this[!FontSizeProperty] = GuideParts.Font("Body").ToBinding(); MinWidth = 640; MinHeight = 520;
        AutomationProperties.SetName(_server, "MCP connection");
        _question.SetAutomationName("Your question");
        AutomationProperties.SetName(_ai, "AI connection");
        AutomationProperties.SetName(_startOver, "Start over from the first screen");

        _server.ItemTemplate = new FuncDataTemplate<WorkspaceConnection>((c, _) => new TextBlock { Text = c is null ? "" : c.Name + " · " + c.Destination, TextTrimming = TextTrimming.CharacterEllipsis });
        _server.ItemsSource = host.Servers.ToArray();
        _server.SelectedItem = host.Servers.FirstOrDefault(s => s.Id == host.PreferredServer);
        var writers = host.Ai.Connections.Where(c => c.CanWrite).ToArray();
        _ai.ItemTemplate = new FuncDataTemplate<WorkspaceConnection>((c, _) => new TextBlock { Text = c is null ? "" : c.Name + " · " + c.Capabilities, TextTrimming = TextTrimming.CharacterEllipsis });
        _ai.ItemsSource = writers;
        _ai.SelectedItem = host.Ai.SelectedConnection is { CanWrite: true } current && writers.Contains(current) ? current : null;
        _manual.IsChecked = !writers.Any(writer => host.Ai.WritingConnectionProblem(writer) is null) || host.PrivateWorkspace;
        _replace.IsEnabled = host.HasSelection;
        _schema.Content = _schemaText;
        AutomationProperties.SetName(_arguments, "Method arguments in JSON");
        foreach (var stage in _stages) _stageList.Children.Add(stage);

        _actions = GuideParts.Actions(_next, _cancel, _back, _startOver);
        _actions.Leading = [_back, _startOver]; _actions.Refresh();

        _answerCard = Card("The answer", GuideParts.Vertical(_answerText, _source));
        _howCard = Card("How this was found", _how);
        _answerCard.IsVisible = _howCard.IsVisible = false;
        _pages = [QuestionPage(), InsertPage(), ReviewPage(), AnswerPage()];
        var stack = new StackPanel();
        foreach (var page in _pages) stack.Children.Add(page);
        _scroll.Content = stack;
        Content = GuideParts.Frame(GuideParts.Vertical(GuideParts.Title("Connect with MCP"), _steps), _scroll, _actions);

        _question.TextChanged += (_, _) => Refresh();
        _arguments.TextChanged += (_, _) => Refresh();
        _manual.IsCheckedChanged += (_, _) => { SetMethods(_loadedTools, _hiddenTools); Refresh(); };
        _retryMethods.Click += (_, _) => _methodDiscovery = LoadMethodsAsync();
        _server.SelectionChanged += (_, _) => { if (!_refreshingConnections) { Refresh(); _methodDiscovery = LoadMethodsAsync(); } };
        _method.SelectionChanged += (_, _) => { ShowMethodNote(); Refresh(); if (_page == 2) ReviewChanged(); };
        AutomationProperties.SetName(_method, "Method to run");
        _method.ItemTemplate = new FuncDataTemplate<MethodChoice>((m, _) => m is null ? new TextBlock() : GuideParts.Vertical(
            new TextBlock { Text = m.Title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
            new TextBlock { Text = m.Summary, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = .85 }));
        SetMethods([], 0);
        _ai.SelectionChanged += (_, _) => { Refresh(); if (_page == 2) ReviewChanged(); };
        _consent.IsCheckedChanged += (_, _) => { if (_page == 2) ReviewChanged(); Refresh(); };
        _next.Click += async (_, _) => await NextAsync();
        _back.Click += (_, _) => { StopRun(); Show(_page - 1); };
        _startOver.Click += (_, _) => { StopRun(); _consent.IsChecked = false; Show(0); };
        _cancel.Click += async (_, _) => await CancelAsync();
        host.Ai.Reloaded += ConnectionsChanged;
        Closed += (_, _) => { host.Ai.Reloaded -= ConnectionsChanged; _closed = true; StopRun(); try { _load?.Cancel(); } catch (ObjectDisposedException) { } };
        Show(0);
        _methodDiscovery = LoadMethodsAsync();
    }

    private void ConnectionsChanged(object? sender, EventArgs args)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => ConnectionsChanged(sender, args)); return; }
        if (_closed) return;
        var servers = _host.Ai.Connections.Where(c => ConnectionKinds.IsMcp(c.Kind)).ToArray();
        var writers = _host.Ai.Connections.Where(c => c.CanWrite).ToArray();
        var previousServer = Server;
        var previousWriter = Writer;
        _refreshingConnections = true;
        try
        {
            GuideParts.RefreshConnectionPicker(_server, servers);
            GuideParts.RefreshConnectionPicker(_ai, writers);
        }
        finally { _refreshingConnections = false; }

        if (previousServer == Server && previousWriter == Writer) return;
        bool serverChanged = previousServer?.Id != Server?.Id || previousServer?.Destination != Server?.Destination;
        StopRun();
        _consent.IsChecked = false;
        if (serverChanged) _methodDiscovery = LoadMethodsAsync();
        Show(Server is null ? 0 : Writer is null ? Math.Min(_page, 1) : Math.Min(_page, 2));
    }

    private MCPTool? ChosenTool => (_method.SelectedItem as MethodChoice)?.Tool;

    private void SetMethods(IReadOnlyList<MCPTool> tools, int hidden)
    {
        _loadedTools = tools;
        _hiddenTools = hidden;
        var previous = ChosenTool?.Name;
        var items = new List<MethodChoice>();
        if (!Manual && (tools.Any(t => t.ReadOnly) || _host.LoadMethods is null))
            items.Add(new(null, "Let Tern choose the best method (recommended)", "Choose automatically from the advertised read-only methods."));
        items.AddRange(tools.Where(t => t.ReadOnly || !Manual && t.RequiresManualReview).Select(t => new MethodChoice(t,
            MCPAnswerEngine.FriendlyName(t, tools), (t.RequiresManualReview ? "Review before running. " : "") + MCPAnswerEngine.ShortDescription(t.Description))));
        _method.ItemsSource = items;
        var existing = previous is null ? -1 : items.FindIndex(item => item.Tool?.Name == previous);
        _method.SelectedIndex = existing >= 0 ? existing
            : items.Count > 0 && (items[0].Tool is null || items.Count == 1) ? 0 : -1;
        _method.PlaceholderText = "Choose a method";
        _methodStatus.Text = tools.Count == 0 ? "" : $"{tools.Count} advertised methods. Choose a method to see its inputs.";
        if (hidden > 0) _methodStatus.Text += $" {hidden} excluded because the server marks them writable or destructive.";
        ShowMethodNote();
    }

    private void ShowMethodNote()
    {
        _methodNote.Text = ChosenTool is { } tool
            ? $"{MCPAnswerEngine.ShortDescription(tool.Description, Tern.App.AI.AIConfig.Limit("mcp.shortDescriptionDetail"))}\nInputs: {MCPAnswerEngine.Inputs(tool)}."
            : Manual ? "Select a method to see its input schema."
            : "Tern matches your question to the available methods and checks their required inputs. Your AI chooses a method and adapts after each reply. The Answer step shows the methods used.";
    }

    private async Task LoadMethodsAsync()
    {
        var old = _load; _load = null;
        try { old?.Cancel(); } catch (ObjectDisposedException) { }
        SetMethods([], 0);
        _methodsReady = _host.LoadMethods is null;
        _method.IsVisible = _methodNote.IsVisible = _methodsReady;
        _retryMethods.IsVisible = Server is not null && _host.LoadMethods is not null && !_host.OfflineMode;
        Refresh();
        if (Server is not { } server || _host.LoadMethods is null) return;
        if (_host.OfflineMode) { _methodStatus.Text = "Offline mode is on, so Tern cannot read the server's methods."; return; }
        var cts = new CancellationTokenSource(); _load = cts;
        _methodStatus.Text = "Loading this server's methods… Nothing from your note is sent.";
        try
        {
            var (tools, hidden) = await _host.LoadMethods(server.Id, cts.Token);
            if (_closed || cts.IsCancellationRequested) return;
            SetMethods(tools, hidden);
            _method.IsVisible = _methodNote.IsVisible = _methodsReady = tools.Any(t => t.ReadOnly || t.RequiresManualReview);
            if (!_methodsReady) _methodStatus.Text = "No eligible methods. Tern excludes methods marked writable or destructive.";
            Refresh();
        }
        catch (OperationCanceledException)
        {
            if (!_closed && !cts.IsCancellationRequested)
                _methodStatus.Text = "The server timed out while listing methods. Select Reload methods to try again.";
        }
        catch (Exception ex) when (ex is MCPAnswerException or InvalidOperationException or ArgumentException or IOException or TimeoutException)
        {
            if (_closed || cts.IsCancellationRequested) return;
            _methodStatus.Text = "Could not read this server's methods: " + (ex is MCPAnswerException ? ex.Message : UserProblem.Plain(ex)) + " Select Reload methods to try again.";
        }
        finally
        {
            if (ReferenceEquals(_load, cts)) _load = null;
            cts.Dispose();
        }
    }

    private static Border Card(string title, Control content)
    {
        var heading = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        return GuideParts.Card(GuideParts.Vertical(heading, content));
    }

    // Plain headed block: no border, so the wizard stays light. Only help text folds away.
    private static Control Section(string title, Control content, bool expanded)
    {
        if (!expanded)
        {
            var details = GuideParts.Details(title, content);
            details.IsExpanded = false; details.HeaderTemplate = null;
            details.Header = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
            return details;
        }
        return GuideParts.Vertical(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap }, content);
    }

    private StackPanel QuestionPage() => GuideParts.Vertical(
        Section("Which MCP connection?", GuideParts.Vertical(_server,
            GuideParts.Caption("Add or change connections in Edit → Settings → AI connections.")), true),
        Section("Which method should run?", GuideParts.Vertical(
            _manual,
            GuideParts.Caption("Each MCP server advertises its methods and required inputs."),
            _methodStatus, _method, _methodNote, _retryMethods), true),
        GuideParts.Vertical(_questionLabel, _question, _count, _argumentsLabel, _schema, _arguments, _questionNote),
        Section("How it works and tips", GuideParts.Vertical(
            GuideParts.Body("1  Choose a method. Automatic selection is available for read-only methods."),
            GuideParts.Body("2  Tern runs it (and follows up with more read-only calls if needed), after you agree on the Review step."),
            GuideParts.Body("3  Your AI writes the answer from the server's replies, and Close adds it to your note."),
            GuideParts.Body("Tip: name the thing you need, such as a product, a date or a ticket. For a list or table, say so."),
            GuideParts.Caption("Tern reads the server's list of methods, but sends nothing from your note until the Review step.")), false));

    private StackPanel InsertPage() => _host.FileName.Length == 0
        ? GuideParts.Vertical(GuideParts.Body("You can copy the result after reviewing it."), _ai, _aiNote)
        : GuideParts.Vertical(
        Section("You are here", GuideParts.Vertical(GuideParts.Body("Note: " + _host.FileName), GuideParts.Caption("Cursor on line " + _host.Line)), true),
        Section("Where should the answer go?", GuideParts.Vertical(_atCursor, _replace, _atEnd, _section,
            GuideParts.Caption("Tern adds a hidden note saying which server and tool the answer came from. One Undo removes all of it.")), true),
        _writerSection = Section("Which AI will write it?", GuideParts.Vertical(GuideParts.Caption("AI connection"), _ai, _aiNote,
            GuideParts.Caption("Tern analyzes available methods and validates inputs. Your AI uses that analysis and the server's replies to choose each next step and write the answer.")), true));

    private StackPanel ReviewPage() => GuideParts.Vertical(
        Section("Review before running", _summary, true),
        Section("What Tern will send and run", GuideParts.Vertical(
            _manualConsentText,
            _aiConsentText = GuideParts.Body("• To the MCP server: the tool and values your AI picks, and nothing else from your note.\n" +
                "• To your AI: your question, the descriptions and input fields of the eligible methods, and the server's replies to the calls needed for your question.\n" +
                "• Automatic selection uses read-only methods. For an unclassified method, review the exact request before allowing one call."),
            _consent, _consentNote), true));

    private StackPanel AnswerPage() => GuideParts.Vertical(_status, _stageList, _progress, _banner, _answerCard, _howCard);

    private WorkspaceConnection? Server => _server.SelectedItem as WorkspaceConnection;
    private bool Manual => _manual.IsChecked == true;
    private WorkspaceConnection? Writer => _ai.SelectedItem as WorkspaceConnection;
    private MCPInsertMode Mode => _replace.IsChecked == true ? MCPInsertMode.ReplaceSelection : _atEnd.IsChecked == true ? MCPInsertMode.EndOfDocument
        : _section.IsChecked == true ? MCPInsertMode.NewSection : MCPInsertMode.Cursor;

    private string? AiProblem() =>
        _host.OfflineMode ? "Offline mode is on, so Tern cannot use AI or MCP. Turn Offline off to continue."
        : Manual ? null
        : _host.PrivateWorkspace ? "This note is in a Private workspace. Choose the option to run a read-only method without AI."
        : Writer is not { } writer ? "Choose an AI connection or go back and run a read-only method without AI."
        : _host.Ai.WritingConnectionProblem(writer);

    private void Show(int page)
    {
        _page = Math.Clamp(page, 0, 3);
        _steps.Content = GuideParts.ConnectionSteps(_page, Steps);
        for (var i = 0; i < _pages.Length; i++) _pages[i].IsVisible = i == _page;
        _back.IsVisible = _page > 0;
        _startOver.IsVisible = _page == 3;
        _next.Content = _page == 3 ? _host.FileName.Length == 0 ? "Copy and close" : "Close" : "Next";
        _ai.IsVisible = !Manual;
        if (_writerSection is not null) _writerSection.IsVisible = !Manual;
        if (_aiConsentText is not null) _aiConsentText.IsVisible = !Manual;
        _manualConsentText.IsVisible = Manual;
        _progress.IsVisible = _run is not null;
        if (_page == 1) { var problem = AiProblem(); if (problem is null) _aiNote.Clear(); else _aiNote.Show(MessageTone.Warning, problem); }
        if (_page == 2) ReviewChanged();
        Refresh();
        _scroll.Offset = default;
        if (IsActive)
        {
            Control target = _page switch { 0 => Manual ? _arguments : _question.FocusTarget, 1 => _atCursor, 2 => _consent, _ => _next };
            Dispatcher.UIThread.Post(() => target.Focus(Avalonia.Input.NavigationMethod.Unspecified), DispatcherPriority.Loaded);
        }
    }

    private void Refresh()
    {
        using var settings = _host.Ai.RequestSettings(Writer?.Id);
        _questionLabel.IsVisible = _question.IsVisible = _count.IsVisible = !Manual;
        _argumentsLabel.IsVisible = _arguments.IsVisible = _schema.IsVisible = Manual;
        _schemaText.Text = Manual && ChosenTool is { ReadOnly: true } tool ? tool.InputSchema : "";
        var length = _question.Text?.Length ?? 0;
        var manualProblem = Manual ? ManualProblem() : null;
        var limit = MCPAnswerEngine.MaxQuestion;
        _question.MaxLength = Math.Max(length, limit);
        _count.Text = $"{length:N0} / {limit:N0}";
        _next.IsEnabled = _page switch
        {
            0 => _methodsReady && _method.SelectedItem is MethodChoice && Server is not null
                && (Manual ? manualProblem is null : MCPAnswerEngine.HasUsableQuestion(_question.Text)),
            1 => AiProblem() is null && (Manual ? manualProblem is null : length <= limit),
            2 => _consent.IsChecked == true && AiProblem() is null && (Manual ? manualProblem is null : length <= limit),
            _ => _result is not null && _run is null,
        };
        if (_page == 1 && !Manual && length > limit)
            _aiNote.Show(MessageTone.Warning, $"Go back and shorten the question to {limit:N0} characters for this connection.");
        else if (_page == 1)
        {
            if (AiProblem() is { } problem) _aiNote.Show(MessageTone.Warning, problem);
            else _aiNote.Clear();
        }
        if (_page == 0)
        {
            if (Server is null) _questionNote.Show(MessageTone.Info, "Choose an MCP connection.");
            else if (Manual && manualProblem is not null) _questionNote.Show(MessageTone.Info, manualProblem);
            else if (!Manual && !string.IsNullOrWhiteSpace(_question.Text) && !MCPAnswerEngine.HasUsableQuestion(_question.Text))
                _questionNote.Show(MessageTone.Info, "Add at least one specific word, such as a name, topic or date.");
            else _questionNote.Clear();
        }
    }

    private string? ManualProblem()
    {
        if (ChosenTool is not { ReadOnly: true }) return "Choose an advertised read-only method.";
        var input = _arguments.Text ?? "";
        if (input.Length > Tern.App.AI.AIConfig.Limit("mcp.callArgumentCharacters")) return "The JSON arguments are too long.";
        try
        {
            using var value = JsonDocument.Parse(input);
            return value.RootElement.ValueKind == JsonValueKind.Object ? null : "Enter a JSON object for the method arguments.";
        }
        catch (JsonException) { return "Enter valid JSON for the method arguments."; }
    }

    private void ReviewChanged()
    {
        var where = Mode switch
        {
            MCPInsertMode.ReplaceSelection => "Replace the selected text",
            MCPInsertMode.EndOfDocument => "At the end of the note",
            MCPInsertMode.NewSection => "As a new section at the end",
            _ => "At the cursor",
        };
        _summary.Text = $"Question: {(_question.Text ?? "").Trim()}\nMCP connection: {Server?.Name}\nMethod: {(_method.SelectedItem as MethodChoice)?.Title ?? "Let Tern choose"}\nAnswer goes: {where} in {_host.FileName}\nAI: {Writer?.Name}";
        var methodPermission = ChosenTool is null ? "run the read-only methods needed" : ChosenTool.RequiresManualReview ? "prepare the selected method for my review" : "run the selected read-only method once";
        _consent.Content = $"I allow Tern to send this to {Writer?.Name ?? "my AI connection"} and {methodPermission} on {Server?.Name}";
        if (Manual)
        {
            _summary.Text = $"MCP connection: {Server?.Name}\nRead-only method: {ChosenTool?.Name}\nArguments: {_arguments.Text}";
            _consent.Content = $"I allow Tern to send these arguments to the selected method on {Server?.Name}.";
        }
        if (AiProblem() is { } problem) _consentNote.Show(MessageTone.Warning, problem);
        else if (_consent.IsChecked == true) _consentNote.Show(MessageTone.Info, "Choose Next to start. Your note does not change until you choose Close on the last step.");
        else _consentNote.Show(MessageTone.Info, "Nothing has been sent. Tick the box to continue.");
    }

    private async Task NextAsync()
    {
        if (!_next.IsEnabled) return;
        if (_page == 3) { await ApplyAsync(); return; }
        if (_page < 2) { Show(_page + 1); return; }
        Show(3);
        await RunAsync();
    }

    private async Task ApplyAsync()
    {
        if (_result is not { } answer || Server is null) return;
        if (_host.FileName.Length == 0)
        {
            if (Clipboard is not { } clipboard) return;
            try { await clipboard.SetTextAsync(answer.Markdown); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                _banner.Show(MessageTone.Error, "Could not copy the result. Select and copy the response text, or try again.");
                return;
            }
        }
        else if (!_host.Apply(answer, Manual ? "" : _question.Text?.Trim() ?? "", Mode))
        {
            _banner.Show(MessageTone.Error, "The note could not take the answer, for example because it was closed or became read-only. Choose Cancel to leave, or Start over after fixing the note.");
            return;
        }
        _leaving = true;
        Close();
    }

    private async Task CancelAsync()
    {
        if (_leaving) return;
        var worth = _page > 0 || !string.IsNullOrWhiteSpace(_question.Text);
        if (worth)
        {
            var choice = await PromptWindow.AskAsync(this, "Close without adding the answer?",
                "Cancel closes this window and leaves your note exactly as it is." + (_result is not null ? " The answer found so far will be discarded." : ""),
                ["Close without adding", "Keep working"], 1, 1, destructiveIndex: 0);
            if (choice != 0) return;
        }
        _leaving = true;
        Close();
    }

    private void StopRun()
    {
        var run = _run; _run = null;
        try { run?.Cancel(); } catch (ObjectDisposedException) { }
        _result = null;
        _answerCard.IsVisible = _howCard.IsVisible = false;
        _progress.IsVisible = false;
    }

    private void SetStage(int stage)
    {
        static string Mark(int now, int mine) => now > mine ? "✓  " : now == mine ? "●  " : "○  ";
        string[] labels = ["Understanding your question and connecting", "Preparing the method and its values", "Asking the server", "Writing a short answer"];
        for (var i = 0; i < _stages.Length; i++) _stages[i].Text = Mark(stage, i) + labels[i];
        _stageList.IsVisible = stage < 4;
    }

    private async Task<bool> ReviewReadOnlyAsync(Uri endpoint, MCPTool tool, string arguments, CancellationTokenSource run)
    {
        return await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (_closed || run.IsCancellationRequested || !ReferenceEquals(_run, run)) return false;
            var decision = await PromptWindow.AskAsync(this, "Confirm read-only MCP call",
                $"{endpoint}\n{tool.Name}\n\n{arguments}", ["Cancel", "Run once"], 0, 0);
            return decision == 1 && !_closed && !run.IsCancellationRequested && ReferenceEquals(_run, run);
        });
    }

    private async Task RunAsync()
    {
        StopRun();
        if (Server is not { } server || !Manual && Writer is null) return;
        var writer = Manual ? null : Writer;
        using var settings = _host.Ai.RequestSettings(writer?.Id);
        var question = (_question.Text ?? "").Trim();
        using var run = new CancellationTokenSource();
        _run = run;
        _banner.Clear();
        _status.Text = Manual ? "Waiting for your confirmation or the server reply…" : "Working on your question…";
        _progress.IsVisible = true;
        SetStage(0);
        if (Manual) _stageList.IsVisible = false;
        Refresh();
        try
        {
            var progress = new Progress<int>(stage => { if (!_closed && ReferenceEquals(_run, run)) SetStage(stage); });
            var preview = new System.Text.StringBuilder();
            var previewLimit = Tern.App.AI.AIConfig.Limit("partialCharacters");
            var partial = new Progress<string>(delta =>
            {
                if (_closed || _result is not null || run.IsCancellationRequested || !ReferenceEquals(_run, run) || preview.Length >= previewLimit) return;
                preview.Append(delta.AsSpan(0, Math.Min(delta.Length, previewLimit - preview.Length)));
                _answerText.Text = writer!.TextPolicy.Restore(preview.ToString());
                _source.Text = Tern.App.AI.AIConfig.Message("mcp.partialAnswer");
                _answerCard.IsVisible = true;
            });
            if (_host.Runner is not null) await _methodDiscovery.WaitAsync(run.Token);
            var tool = ChosenTool?.Name;
            using var localRunner = _host.Runner is null ? new MCPAnswerRunner(_host.Ai) : null;
            var runner = _host.Runner ?? localRunner!;
            MCPAnswer answer;
            if (Manual && ChosenTool is { } reviewed)
            {
                var arguments = _arguments.Text ?? "";
                answer = await Task.Run(() => runner.RunReviewedReadOnlyAsync(server.Id, reviewed, arguments,
                    endpoint => ReviewReadOnlyAsync(endpoint, reviewed, arguments, run), run.Token), run.Token);
            }
            else
                answer = await Task.Run(() => runner.RunAsync(server.Id, writer!.Id, question, progress, run.Token, tool, partial, ReviewCall), run.Token);

            async Task<bool> ReviewCall(Uri endpoint, MCPToolChoice choice)
            {
                return await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if (_closed || run.IsCancellationRequested || !ReferenceEquals(_run, run)) return false;
                    var decision = await PromptWindow.AskAsync(this, "Review method call",
                        $"The server has not declared this method read-only. Check its destination and values before running it once.\n\n{endpoint}\n{choice.Tool.Name}\n\n{choice.ArgumentsJson}",
                        ["Cancel", "Run once"], 0, 0);
                    return decision == 1 && !_closed && !run.IsCancellationRequested && ReferenceEquals(_run, run);
                });
            }
            if (_closed || !ReferenceEquals(_run, run)) return;
            _result = answer;
            _answerText.Text = answer.Markdown;
            _source.Text = $"Source: {answer.Server} · {answer.Tool}";
            _how.Text = $"Server: {answer.Server}\nTool: {answer.Tool}\nValues sent to the tool: {answer.ArgumentsJson}";
            _answerCard.IsVisible = _howCard.IsVisible = true;
            _status.Text = _host.FileName.Length == 0 ? "Result ready. Choose Copy and close to copy it."
                : "Result ready. Choose Close to add it to the note, or Back to change something.";
            SetStage(4);
        }
        catch (OperationCanceledException) { if (!_closed && ReferenceEquals(_run, run)) _status.Text = "Stopped. Nothing was added to your note."; }
        catch (Exception ex) when (ex is MCPAnswerException or InvalidOperationException or ArgumentException or IOException or TimeoutException or JsonException)
        {
            if (_closed || !ReferenceEquals(_run, run)) return;
            _status.Text = "Tern could not finish. Your note has not changed.";
            _stageList.IsVisible = false;
            _banner.Show(MessageTone.Error, (ex is MCPAnswerException ? ex.Message : UserProblem.Plain(ex)) + " Choose Back to change a step, or Start over.");
        }
        finally
        {
            if (ReferenceEquals(_run, run))
            {
                _run = null;
                if (_result is null) { _answerCard.IsVisible = false; _answerText.Text = ""; }
            }
            if (!_closed) { _progress.IsVisible = false; Refresh(); }
        }
    }
}
