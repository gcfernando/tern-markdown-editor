using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System.Text;
using Tern.Desktop.Services;
using Tern.App.AI;
using Tern.App.Shell;

namespace Tern.Desktop.Views;

/// <summary>A focused, multiline writing prompt over the current document.</summary>
public sealed class AIPromptPanel : Border, IDisposable, IDismissibleOverlay
{
    public bool DismissWithEscape => false;

    private readonly CancellationTokenSource _lifetime = new();
    private static readonly SemaphoreSlim ConfigurationChecks = new(2, 2);
    private CancellationTokenSource? _configurationCheck;
    private int _configurationGeneration;
    private bool _checkingConfiguration;
    private string? _configurationFailure;
    private bool _busy;
    private bool _disposed;
    private readonly ProseBox _question;
    private readonly TextBox _partial = new() { AcceptsReturn = true, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80, MaxHeight = 220, IsVisible = false };
    private readonly TextBlock _partialLabel = GuideParts.Body("Receiving an incomplete suggestion. It cannot be reviewed or applied until generation finishes.");
    private readonly StringBuilder _partialText = new();
    private static int PartialCharacterLimit => AIConfig.Limit("partialCharacters");
    private bool _partialTruncated;
    private int _requestGeneration;
    private readonly ComboBox _connections;
    private readonly bool _writingOnly;
    private bool _refreshingConnections;
    private Action _checkConfiguration = () => { };
    private Action _refresh = () => { };
    private string? _validationFailure;
    private readonly Func<string, string, CancellationToken, Task<string?>>? _validate;
    internal ActivityScope? CurrentActivity { get; private set; }
    internal int RequestGeneration => _requestGeneration;

    internal void ShowPartial(int generation, string delta)
    {
        if (_disposed || !_busy || _lifetime.IsCancellationRequested || generation != _requestGeneration || delta.Length == 0) return;
        if (_partialTruncated) return;
        var first = !_partial.IsVisible;
        var available = Math.Max(0, PartialCharacterLimit - _partialText.Length);
        var take = Math.Min(available, delta.Length);
        if (take > 0 && take < delta.Length && char.IsHighSurrogate(delta[take - 1]) && char.IsLowSurrogate(delta[take])) take--;
        if (take == 0 && _partialText.Length > 0 && char.IsHighSurrogate(_partialText[^1]) && char.IsLowSurrogate(delta[0]))
            _partialText.Length--;
        _partialText.Append(delta.AsSpan(0, take));
        _partialTruncated = delta.Length > take;
        _partial.Text = _partialText.ToString() + (_partialTruncated ? "\n\nPreview limited; it does not contain the full reply." : "");
        _partialLabel.IsVisible = _partial.IsVisible = true;
        if (first) _partial.BringIntoView();
    }

    internal void FitAvailableBounds(Size available)
    {
        var width = Math.Max(0, available.Width - Margin.Left - Margin.Right);
        var height = Math.Max(0, available.Height - Margin.Top - Margin.Bottom);
        MaxWidth = Math.Min(840, width);
        MaxHeight = height;
        var contentHeight = Math.Max(0, height - Padding.Top - Padding.Bottom);
        _question.MinHeight = Math.Min(260, Math.Max(80, contentHeight * .4));
        _question.MaxHeight = Math.Max(_question.MinHeight, Math.Min(480, contentHeight * .55));
    }

    public AIPromptPanel(string documentName, AIWorkspaceService workspace, Func<string, string, CancellationToken, Task<string>> generate,
        Action close, Func<Task> configure, Action<string> select, string shortcut = "F9",
        Func<string, string, CancellationToken, Task<string?>>? validate = null, Func<string, Task>? openTools = null,
        ComboBox? scope = null, string? initialAction = null, Action<string>? changeAction = null, bool writingOnly = false,
        bool isEmptyDraft = false, string? initialInstruction = null, ActivityFeed? activities = null)
    {
        _validate = validate;
        _writingOnly = writingOnly;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        Padding = new Thickness(20);
        Classes.Add("ai-writing-workbench");
        var question = _question = new ProseBox { MinHeight = 260, MaxHeight = 380, MaxLength = AIConnectionRules.MaximumTotalCharacters };
        var longLineNotice = GuideParts.Caption("Very long lines use horizontal scrolling so the complete text stays responsive.");
        longLineNotice.IsVisible = false;
        void RefreshLongLines()
        {
            var questionLong = LongLineText.Configure(question);
            var partialLong = LongLineText.Configure(_partial);
            longLineNotice.IsVisible = questionLong || partialLong;
        }
        _partial.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) RefreshLongLines();
        };
        question.SetAutomationName("AI writing question");
        AutomationProperties.SetName(_partial, "Incomplete AI suggestion");
        _partialLabel.IsVisible = false;
        var connections = _connections = new ComboBox
        {
            MaxWidth = 280,
            PlaceholderText = "Choose an AI connection", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<WorkspaceConnection>((p, _) =>
                new TextBlock { Text = p is null ? "" : p.Name + " · " + p.Capabilities + " · " + p.Location, TextTrimming = TextTrimming.CharacterEllipsis }),
        };
        LoadConnections(workspace);
        AutomationProperties.SetName(connections, "Writing AI connection");
        var destination = GuideParts.Caption("");
        AutomationProperties.SetName(destination, "AI writing destination");
        var status = MessageTones.Follow(GuideParts.Body(""));
        AutomationProperties.SetName(status, "AI writing status");
        var validation = MessageTones.Follow(GuideParts.Body(""));
        AutomationProperties.SetName(validation, "AI writing validation");
        var progress = new ContentControl { IsVisible = false };
        AutomationProperties.SetName(progress, "AI generation progress");
        var send = new Button { Content = "Generate for review", MinHeight = 36, MinWidth = 88 };
        send.Classes.Add("accent");
        AutomationProperties.SetName(send, "Generate AI suggestion");
        var cancel = new Button { Content = "Close", MinHeight = 36, MinWidth = 88 };
        var retry = new Button { Content = "Retry generation", IsVisible = false, MinHeight = 36, MinWidth = 88 };
        var settings = new Button { Content = "Manage connections", Classes = { "flat" }, MinHeight = 36, MinWidth = 88 };
        var tools = new Button { Content = "Open MCP tools", MinHeight = 36, MinWidth = 88, IsVisible = false };
        tools.Classes.Add("accent"); AutomationProperties.SetName(tools, "Open selected MCP tools");
        var promptTitle = GuideParts.Title("");
        var promptHelp = GuideParts.Body("");
        AutomationProperties.SetName(promptHelp, "How to write an AI instruction");
        var scopeHelp = GuideParts.Caption("");
        AutomationProperties.SetName(scopeHelp, "What the selected text scope shares");
        var shortcuts = new WrapPanel { [!WrapPanel.ItemSpacingProperty] = GuideParts.Space(8).ToBinding(), [!WrapPanel.LineSpacingProperty] = GuideParts.Space(4).ToBinding() };
        var connectionField = GuideParts.Vertical(GuideParts.Caption("Connection"), connections);
        var setup = new Button { Content = "Set up connection", Classes = { "accent" } };
        var setupHint = GuideParts.Caption("Choose Set up connection to add a local or remote writing model.");
        string? failure = null;
        static string Starter(string? action) => AIConfig.Current.QuickActions.FirstOrDefault(a => a.Id == action)?.Starter ?? "";
        question.Text = initialInstruction ?? Starter(initialAction);
        foreach (var quick in AIConfig.Current.QuickActions.Where(a => a.Shortcut))
        {
            var (label, action, description) = (quick.Label, quick.Id, quick.Description);
            var button = new Button { Content = label };
            ToolTip.SetTip(button, description);
            button.Click += (_, _) =>
            {
                changeAction?.Invoke(action);
                question.Text = Starter(action);
                question.Focus();
                question.CaretIndex = question.Text.Length;
            };
            shortcuts.Children.Add(button);
        }
        string? ValidationError()
        {
            if (_disposed) return "This writing panel is closed.";
            if (connections.SelectedItem is not WorkspaceConnection profile) return "Choose an AI connection before generating.";
            if (!profile.CanWrite) return "MCP connections provide tools. Open the tool workspace to select a tool and review its arguments.";
            if (_writingOnly && workspace.WritingConnectionProblem(profile) is { } connectionProblem) return connectionProblem;
            var instruction = question.Text ?? "";
            if (string.IsNullOrWhiteSpace(instruction)) return "Enter a question or instruction before generating.";
            if (profile.TextPolicy.Problem(instruction) is { } problem) return problem;
            if (_checkingConfiguration) return "Checking the selected connection settings.";
            return _configurationFailure ?? failure ?? _validationFailure;
        }
        void Refresh()
        {
            var profile = connections.SelectedItem as WorkspaceConnection;
            var error = ValidationError();
            send.IsEnabled = !_busy && error is null;
            ToolTip.SetTip(send, error ?? "Generate a suggestion to review before applying it.");
            ToolTip.SetShowOnDisabled(send, true);
            retry.IsVisible = failure is not null;
            retry.IsEnabled = !_busy && !_disposed && (profile is null || !_writingOnly || workspace.WritingConnectionProblem(profile) is null);
            send.Opacity = send.IsEnabled ? 1 : .45;
            var isTool = profile is { CanWrite: false };
            var selected = Equals(scope?.SelectedItem, "Selected text");
            var needsSetup = connections.ItemCount == 0;
            promptTitle.Text = selected ? "What would you like me to do with this text?" : "What would you like to write or change?";
            promptHelp.Text = selected
                ? "Choose a starter to fill in an instruction you can edit, or type your own. Generate for review shows the result before you apply it."
                : isEmptyDraft
                    ? "Describe what you want to create, such as an outline or checklist. Generate for review shows a draft you can review before applying."
                    : "Describe what to write or change. For shortcuts like Rewrite or Summarize, close this panel, select text in Source, and reopen Write with AI.";
            promptHelp.IsVisible = !isTool;
            scopeHelp.Text = scope?.SelectedItem switch
            {
                "Selected text" => "Shares only the text you highlighted in Source. After review, Apply changes replaces that selection.",
                "Instruction only" => "Shares only your instruction. The generated result is inserted; existing note text is kept.",
                _ when isEmptyDraft => "This note is empty, so only your instruction is shared.",
                _ when scope is null => "Shares the entire note. To share only part of it, select that text in Source before opening Write with AI.",
                _ => "Shares all the text in this note. Choose a smaller scope to share less."
            };
            scopeHelp.IsVisible = !isTool;
            question.PlaceholderText = selected ? "e.g. Make this shorter and keep the warning" : "e.g. Draft a short introduction for this note";
            question.IsEnabled = !isTool;
            shortcuts.IsVisible = selected && !isTool;
            shortcuts.IsEnabled = !_busy;
            if (scope is not null) scope.IsEnabled = !_busy && !isTool;
            connectionField.IsVisible = !needsSetup;
            setupHint.IsVisible = setup.IsVisible = needsSetup;
            settings.IsVisible = !needsSetup;
            tools.IsVisible = isTool; tools.IsEnabled = !_busy && openTools is not null;
            send.IsVisible = !isTool && !needsSetup;
            validation.Text = isTool
                ? "Choose a tool, inspect its description and JSON arguments, then run only the call you approve. Tool results never replace your note automatically."
                : needsSetup ? "" : error ?? "";
            validation.IsVisible = !string.IsNullOrEmpty(validation.Text);
            status.IsVisible = !string.IsNullOrEmpty(status.Text);
            destination.Text = profile is null
                ? ""
                : isTool ? "Tool server: " + profile.Destination + ". Your note is not sent when opening tools."
                : $"{scope?.SelectedItem ?? "Entire document"} and your instruction go to:\n{workspace.Summary(profile).Description}"
                    + (profile.TextPolicy.Notice.Length > 0 ? "\n" + profile.TextPolicy.Notice : "");
            destination.IsVisible = !string.IsNullOrEmpty(destination.Text);
        }
        void CheckConfiguration()
        {
            _configurationCheck?.Cancel();
            _configurationCheck?.Dispose();
            _configurationCheck = null;
            var generation = ++_configurationGeneration;
            _configurationFailure = null;
            _checkingConfiguration = false;
            if (_disposed || connections.SelectedItem is not WorkspaceConnection { CanWrite: true } profile)
            {
                Refresh();
                return;
            }
            _configurationCheck = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            var token = _configurationCheck.Token;
            _checkingConfiguration = true;
            Refresh();
            _ = CheckAsync(profile.Id, generation, token);
        }
        async Task CheckAsync(string profileId, int generation, CancellationToken token)
        {
            try
            {
                var error = _writingOnly ? await workspace.CheckWritingConfigurationAsync(profileId, token) : await Task.Run(async () =>
                {
                    await ConfigurationChecks.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        return workspace.WritingValidationError(profileId, "Check connection settings");
                    }
                    finally { ConfigurationChecks.Release(); }
                }, token);
                if (_disposed || token.IsCancellationRequested || generation != _configurationGeneration) return;
                _configurationFailure = error;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("AI connection validation failed ({0}).", ex.GetType().Name);
                if (_disposed || token.IsCancellationRequested || generation != _configurationGeneration) return;
                _configurationFailure = "The AI connection could not be checked. Review its settings and try again.";
            }
            _checkingConfiguration = false;
            Refresh();
        }
        connections.SelectionChanged += (_, _) =>
        {
            failure = null;
            _validationFailure = null;
            if (!_refreshingConnections && connections.SelectedItem is WorkspaceConnection profile) select(profile.Id);
            if (!_refreshingConnections) CheckConfiguration();
        };
        question.TextChanged += (_, _) =>
        {
            RefreshLongLines();
            _validationFailure = null;
            Refresh();
        };
        RefreshLongLines();
        if (scope is not null) scope.SelectionChanged += (_, _) => { _validationFailure = null; Refresh(); };
        tools.Click += async (_, _) =>
        {
            if (!_busy && connections.SelectedItem is WorkspaceConnection { CanWrite: false } selected && openTools is not null)
            { close(); await openTools(selected.Id); }
        };
        cancel.Click += (_, _) => { _lifetime.Cancel(); close(); };
        async Task ConfigureAsync()
        {
            if (_busy) return;
            await configure();
            if (!_disposed) FocusQuestion();
        }
        settings.Click += async (_, _) => await ConfigureAsync();
        setup.Click += async (_, _) => await ConfigureAsync();
        void Retry()
        {
            if (_busy || _disposed || failure is null) return;
            failure = null;
            status.Text = "";
            Refresh();
            if (send.IsEnabled) send.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }
        retry.Click += (_, _) => Retry();
        send.Click += async (_, _) =>
        {
            if (_busy || ValidationError() is not null || connections.SelectedItem is not WorkspaceConnection profile) { Refresh(); return; }
            _requestGeneration++;
            _partialText.Clear();
            _partialTruncated = false;
            _partial.Text = "";
            _partialLabel.Text = "Receiving an incomplete suggestion. It cannot be reviewed or applied until generation finishes.";
            _partialLabel.IsVisible = _partial.IsVisible = false;
            _busy = true; question.IsReadOnly = true; connections.IsEnabled = settings.IsEnabled = false;
            cancel.Content = "Cancel request"; send.Content = "Generating…"; status.Text = "Validating connection and model before generation…"; Refresh();
            var token = _lifetime.Token;
            var activity = activities?.Begin("AI generation", documentName, cancel: () => { if (!_disposed) _lifetime.Cancel(); });
            CurrentActivity = activity;
            if (activity is not null)
            {
                activity.Report("Validating connection and model");
                progress.Content = new LoadingState(activities!, activity.Id);
                progress.IsVisible = true;
            }
            try
            {
                var validationError = _validate is not null
                    ? await _validate(profile.Id, question.Text ?? "", token)
                    : await Task.Run(() => workspace.WritingValidationError(profile.Id, question.Text ?? ""), token);
                token.ThrowIfCancellationRequested();
                if (validationError is not null)
                {
                    _validationFailure = validationError;
                    status.Text = validationError;
                    activity?.Fail(validationError, showDetailsInline: true);
                    return;
                }

                status.Text = "";
                Refresh();
                status.Text = await generate(profile.Id, question.Text ?? "", token);
                activity?.Complete(outcome: "Suggestion ready for review; not applied");
                if (!_disposed && !token.IsCancellationRequested) close();
            }
            catch (OperationCanceledException)
            {
                if (token.IsCancellationRequested)
                {
                    activity?.Cancel("Canceled; no suggestion was applied. Already transmitted text cannot be recalled.");
                    status.Text = "Request canceled. Your note has not changed.";
                }
                else
                {
                    activity?.Fail("The provider took too long to reply. Check the connection and try again. Your note was kept.", showDetailsInline: true);
                    status.Text = failure = "The model request timed out. Your note has not changed. Retry after checking the connection.";
                    if (_partial.IsVisible) _partialLabel.Text = "Incomplete suggestion: generation timed out. Nothing has been applied.";
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException
                or System.Text.Json.JsonException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
            {
                var explanation = ConnectionTroubleshooting.RequestProblem(ex);
                activity?.Fail(explanation, showDetailsInline: true);
                status.Text = "Generation failed. Your note has not changed. " + explanation;
                failure = "Generation stopped. " + explanation;
                if (_partial.IsVisible) _partialLabel.Text = "Incomplete suggestion: generation failed. Nothing has been applied.";
                activities?.Post("AI generation failed. Your note has not changed.", ActivitySeverity.Error,
                    [new BannerAction("Retry", Retry), new BannerAction("Manage connections", async () => { if (!_disposed) await ConfigureAsync(); })],
                    explanation);
            }
            catch (Exception ex)
            {
                activity?.Fail("Tern hit an unexpected error while generating a suggestion. The note was kept. Try again or check the connection in Settings.");
                status.Text = "Tern could not finish the suggestion. Your note has not changed.";
                failure = status.Text;
                System.Diagnostics.Trace.TraceError("Unexpected AI generation failure: {0}", ex.GetType().Name);
            }
            finally
            {
                activity?.Dispose();
                CurrentActivity = null;
                progress.Content = null; progress.IsVisible = false;
                _busy = false; question.IsReadOnly = false; connections.IsEnabled = settings.IsEnabled = true;
                cancel.Content = "Close"; send.Content = "Generate for review"; Refresh();
            }
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) { _lifetime.Cancel(); close(); e.Handled = true; }
            else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control)
            { send.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DetachedFromVisualTree += (_, _) => Dispose();
        var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), [!Grid.ColumnSpacingProperty] = GuideParts.Space(16).ToBinding(), Children =
        {
            GuideParts.Caption("Note: " + documentName),
            new TextBlock { Text = "Shortcut " + shortcut, Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center },
        } };
        Grid.SetColumn(heading.Children[1], 1);
        var options = new WrapPanel { [!WrapPanel.ItemSpacingProperty] = GuideParts.Space(12).ToBinding(), [!WrapPanel.LineSpacingProperty] = GuideParts.Space(8).ToBinding() };
        if (scope is not null) options.Children.Add(GuideParts.Vertical(GuideParts.Caption("Text to share"), scope));
        options.Children.Add(connectionField);
        var instructionCard = GuideParts.Card(GuideParts.Vertical(
            promptTitle, promptHelp, shortcuts, question, longLineNotice, _partialLabel, _partial));
        var shareCard = GuideParts.Card(GuideParts.Vertical(options, scopeHelp, setupHint, destination));
        var contentScroll = new ScrollViewer
        {
            Content = GuideParts.Vertical(instructionCard, shareCard, validation, status,
                DialogHelp.Cards(DialogGuidance.WriteWithAI, "Write with AI")),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        };
        var actions = new DialogActions(send, cancel, settings, setup, tools, retry) { Leading = [settings] };
        var footer = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 10, 0, 0),
            Child = GuideParts.Vertical(progress, actions) };
        footer.Bind(BorderBrushProperty, this.GetResourceObservable("Tern.Border"));
        Child = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), [!Grid.RowSpacingProperty] = GuideParts.Space(12).ToBinding(), Children = { heading, contentScroll, footer } };
        Grid.SetRow(contentScroll, 1); Grid.SetRow(footer, 2);
        CheckConfiguration();
        _checkConfiguration = CheckConfiguration;
        _refresh = Refresh;
        AttachedToVisualTree += (_, _) => FocusQuestion();
    }

    internal void RefreshAvailability() { if (!_disposed) _refresh(); }

    internal void RefreshConnections(AIWorkspaceService workspace)
    {
        if (_busy || _disposed) return;
        _validationFailure = null;
        _refreshingConnections = true;
        try { LoadConnections(workspace); }
        finally { _refreshingConnections = false; }
        _checkConfiguration();
    }

    private void LoadConnections(AIWorkspaceService workspace)
    {
        var available = _writingOnly ? workspace.Connections.Where(profile => profile.CanWrite).ToArray() : workspace.Connections;
        _connections.ItemsSource = available;
        _connections.SelectedItem = workspace.SelectedConnection is { } current && available.Contains(current)
            ? current : _writingOnly ? workspace.ActiveWriter : null;
    }

    internal void FocusQuestion() => DispatcherTimer.RunOnce(() =>
    {
        if (!_disposed) _question.Focus();
    }, TimeSpan.FromMilliseconds(80));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _configurationCheck?.Cancel();
        _configurationCheck?.Dispose();
        _configurationCheck = null;
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }
}
