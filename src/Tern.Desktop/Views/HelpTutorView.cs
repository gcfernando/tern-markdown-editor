using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Text;
using Tern.App.Commands;
using Tern.App.Help;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

/// <summary>Window-owned answer display. Each submitted question is an independent AI request.</summary>
internal sealed class HelpTutorView : UserControl, IDisposable
{
    private static readonly string[] StarterQuestions = ["How do I save a note?", "How do I find text?", "How do I make a PDF?"];

    private const int InlineDestinationQuestionLength = 16_384;
    internal ComboBox Connections { get; } = new() { PlaceholderText = "Offline guides (no AI connection)", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
    internal CheckBox UseOffline { get; } = new() { Content = "Use offline guides only" };
    internal ProseBox Question { get; } = new() { MinHeight = 160, MaxHeight = 240, MaxLength = AIConnectionRules.MaximumSendCharacters, PlaceholderText = "Ask about a Tern feature or describe the screen you need help with…" };
    internal Button SendButton { get; } = new() { Content = "Send question", Classes = { "accent" } };
    internal HelpAnswerView Transcript { get; } = new();
    private readonly GuidanceStrip _guidance = new("Choose a connection, or ask using the installed offline guides.", "help");
    private readonly TextBlock _destination = GuideParts.Caption("");
    private readonly TextBlock _offlineNotice = GuideParts.Body("");
    private readonly TextBlock _status = MessageTones.Follow(GuideParts.Body("Type a Tern question, such as ‘How do I export a PDF?’, to get started."));
    private readonly TextBlock _provisional = GuideParts.Body("");
    private readonly StackPanel _references = new() { [!StackPanel.SpacingProperty] = GuideParts.Space(8).ToBinding() };
    private readonly AIWorkspaceService _workspace;
    private readonly CommandRegistry _registry;
    private readonly Func<string, Task>? _open;
    private readonly Func<string, bool>? _canOpen;
    private readonly Action<FeatureHelp> _lesson;
    private readonly Action<string>? _practice;
    private string[] _lastFeatureIds = [];
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _request;
    private bool _refreshing;
    private bool _disposed;
    private int _generation;
    private int _questionVersion;
    private ConnectionTroubleshooting? _troubleshooting;
    private int _classifiedQuestionVersion = -1;
    private int _destinationErrorVersion = -1;
    private bool _classifiedAsLocal;
    private string? _conversationProfile;
    private string? _sizeProblem;
    private string? _destinationError;
    internal Task? DestinationCheck { get; private set; }
    internal Action<CancellationToken>? QuestionPreparationStarting { get; set; }

    private sealed record RegistrySnapshot(CommandRegistry Registry, IReadOnlyDictionary<string, string> Overrides, HashSet<string> ExplicitIds);
    private sealed record PreparedQuestion(string? Problem, string? LocalAnswer, IReadOnlyList<FeatureHelp>? Context,
        GuideQuestionRequest? Plan, bool SizeProblem = false);

    public HelpTutorView(AIWorkspaceService workspace, CommandRegistry registry, Func<Task> configure,
        Func<string, Task>? open, Func<string, bool>? canOpen, Action<FeatureHelp> lesson, Action<string>? practice,
        Func<string, string?>? disabledReason = null)
    {
        _workspace = workspace; _registry = registry; _open = open; _canOpen = canOpen; _lesson = lesson; _practice = practice;
        Connections.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<WorkspaceConnection>((p, _) => new TextBlock { Text = p?.Name, TextWrapping = TextWrapping.Wrap });
        AutomationProperties.SetName(Connections, "Help AI connection");
        AutomationProperties.SetName(UseOffline, "Use offline guides only");
        Question.SetAutomationName("Tutor question");
        AutomationProperties.SetName(Transcript, "Current Tern answer");
        AutomationProperties.SetName(_destination, "Help AI destination and capability");
        AutomationProperties.SetName(_provisional, "Incomplete guide selection");
        _provisional.IsVisible = false;
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        var longLineNotice = GuideParts.Caption("Very long lines use horizontal scrolling so the complete question stays responsive.");
        longLineNotice.IsVisible = false;
        Question.TextChanged += (_, _) =>
        {
            if (!_disposed)
            {
                _questionVersion++;
                if (_troubleshooting?.Question != Question.Text) _troubleshooting = null;
                if (Transcript.IsVisible)
                {
                    Transcript.Text = null;
                    _references.Children.Clear();
                    _status.Text = "Choose Send question or Find guide steps for your new question.";
                }
                if (_request is { IsCancellationRequested: false } request)
                {
                    _generation++;
                    request.Cancel();
                    _provisional.IsVisible = false;
                    _status.Text = "Your question changed. The previous answer was canceled; review and send your new question.";
                }
                longLineNotice.IsVisible = LongLineText.Configure(Question);
                _sizeProblem = null;
                UpdateDestination();
            }
        };
        UseOffline.IsCheckedChanged += (_, _) =>
        {
            if (_disposed) return;
            if (_request is { IsCancellationRequested: false } request)
            {
                _generation++;
                request.Cancel();
                _provisional.IsVisible = false;
                _status.Text = "The destination changed. Your question is kept; review it before sending again.";
            }
            UpdateDestination();
        };
        var setup = new Button { Content = "Manage connections" };
        setup.Click += async (_, _) => { await configure(); workspace.Reload(); };
        var cancel = new Button { Content = "Cancel answer", IsEnabled = false };
        cancel.Click += (_, _) => _request?.Cancel();
        var clear = new Button { Content = "New question" };
        clear.Click += (_, _) => { _generation++; _request?.Cancel(); _provisional.IsVisible = false; _lastFeatureIds = []; Transcript.Text = ""; _references.Children.Clear(); Question.Text = ""; _status.Text = "Enter a new Tern question."; _guidance.Message = "Type a question about Tern, then choose the button shown: Find guide steps or Send question."; Question.Focus(); };
        var copy = new Button { Content = "Copy answer" };
        clear.IsEnabled = copy.IsEnabled = false;
        Transcript.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) clear.IsEnabled = copy.IsEnabled = Transcript.IsVisible; };
        copy.Click += async (_, _) =>
        {
            try { if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(Transcript.Text ?? ""); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException) { _status.Text = "Could not copy: " + Tern.App.Shell.UserProblem.Plain(ex); }
        };
        Connections.SelectionChanged += (_, _) =>
        {
            if (_refreshing) return;
            var selected = Connections.SelectedItem as WorkspaceConnection;
            try { workspace.SelectHelp(selected?.Id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _status.Text = "The Help selection could not be saved. " + Tern.App.Shell.UserProblem.Plain(ex); }
            if (_conversationProfile != selected?.Id)
            {
                _generation++; _request?.Cancel(); _provisional.IsVisible = false; _lastFeatureIds = []; Transcript.Text = ""; Transcript.IsVisible = false; _references.Children.Clear();
                _conversationProfile = selected?.Id;

                _status.Text = "Each request starts fresh. Earlier questions and answers are not sent.";
            }
            _sizeProblem = null;
            UpdateDestination();
        };
        SendButton.Click += async (_, _) =>
        {
            if (!SendButton.IsEnabled || _request is not null || string.IsNullOrWhiteSpace(Question.Text)) return;
            var exactQuestion = Question.Text;
            var candidate = UseOffline.IsChecked != true && workspace.NetworkAllowed?.Invoke() != false
                && Connections.SelectedItem is WorkspaceConnection { CanWrite: true } connection ? connection : null;
            if (candidate is null && _troubleshooting is { } troubleshooting && exactQuestion == troubleshooting.Question)
            {
                await ShowTroubleshootingAsync(troubleshooting);
                return;
            }
            var previousFeatureIds = _lastFeatureIds;
            var recoveryGuide = _troubleshooting?.Guide;
            var useWorker = exactQuestion.Length > InlineDestinationQuestionLength;
            Transcript.Text = null;
            _references.Children.Clear();
            _lastFeatureIds = [];
            var preparationStarting = QuestionPreparationStarting;
            var generation = ++_generation;
            using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token); _request = request;
            SendButton.IsEnabled = false; Connections.IsEnabled = false; UseOffline.IsEnabled = false; cancel.IsEnabled = true;
            _provisional.IsVisible = false;
            _status.Text = "Answering your Tern question…";
            _guidance.Message = "Preparing your answer. Cancel answer stops waiting and keeps your question.";
            try
            {
                var snapshot = CaptureRegistry();
                var prepared = await RunQuestionWorkAsync(useWorker, () =>
                {
                    preparationStarting?.Invoke(request.Token);
                    return PrepareQuestion(snapshot.Registry, exactQuestion, previousFeatureIds, candidate, recoveryGuide, request.Token);
                }, request.Token);
                request.Token.ThrowIfCancellationRequested();
                if (_disposed || generation != _generation || !CanUseSnapshot(snapshot, generation)) return;
                if (prepared.Problem is not null)
                {
                    _status.Text = prepared.Problem;
                    if (prepared.SizeProblem) { _sizeProblem = prepared.Problem; UpdateDestination(); }
                    return;
                }
                var plan = prepared.Plan;
                var selected = plan is { OfferedIds.Count: > 0 } ? candidate : null;
                if (selected is null || plan is null)
                {
                    await ShowOfflineAnswer(exactQuestion, generation, snapshot, useWorker, request.Token,
                        features: prepared.LocalAnswer is null ? prepared.Context : [], forcedAnswer: prepared.LocalAnswer);
                    return;
                }
                bool TargetIsCurrent() => !_disposed && generation == _generation && !request.IsCancellationRequested
                    && ReferenceEquals(_request, request) && UseOffline.IsChecked != true
                    && workspace.HelpSelectedId == selected.Id && workspace.Connections.Contains(selected)
                    && RegistryMatches(snapshot);
                if (!TargetIsCurrent())
                {
                    _status.Text = "The connection changed. Your question is kept; review the destination before sending again.";
                    return;
                }
                try
                {
                    var fragments = new StringBuilder();
                    var receiving = true;
                    var announced = false;
                    var overLimit = false;
                    var partial = new Progress<string>(delta =>
                    {
                        if (!receiving || overLimit || !TargetIsCurrent()) return;
                        if (!announced)
                        {
                            announced = true;
                            _status.Text = "Receiving an incomplete guide selection. Tern checks it before showing steps.";
                        }
                        if (delta.Length > 8192 - fragments.Length)
                        {
                            overLimit = true;
                            fragments.Clear();
                            _provisional.IsVisible = false;
                            return;
                        }
                        fragments.Append(delta);
                        if (GuideQuestionPrompt.TryResolve(snapshot.Registry, plan, fragments.ToString(), out var resolvedGuide))
                        {
                            _provisional.Text = resolvedGuide.NoMatch
                                ? "The incomplete response suggests no installed guide. Tern will check the completed selection."
                                : "Possible installed guide for the submitted question: "
                                    + string.Join(", ", resolvedGuide.Features.Select(feature => feature.Name))
                                    + ". This selection is incomplete and may change.";
                            _provisional.IsVisible = true;
                        }
                        else _provisional.IsVisible = false;
                    });
                    string response;
                    try
                    {
                        response = await workspace.SendWritingAsync(selected.Id, plan.Request,
                            TargetIsCurrent, request.Token, partial: partial);
                    }
                    finally
                    {
                        receiving = false;
                        if (!_disposed && generation == _generation) _provisional.IsVisible = false;
                    }
                    request.Token.ThrowIfCancellationRequested();
                    if (_disposed || generation != _generation || !CanUseSnapshot(snapshot, generation)) return;
                    if (!TargetIsCurrent())
                    {
                        _status.Text = "The connection changed. Your question is kept; review the destination before sending again.";
                        return;
                    }
                    if (string.IsNullOrWhiteSpace(response)) throw new InvalidOperationException("The model returned an empty answer. Your question is kept for retry.");
                    var completed = await RunQuestionWorkAsync(useWorker, () =>
                    {
                        request.Token.ThrowIfCancellationRequested();
                        var answer = GuideQuestionPrompt.Resolve(snapshot.Registry, exactQuestion, plan, response, request.Token);
                        return (answer, localGuideIds: FollowUpGuides(answer.Features, exactQuestion), display: FormatAnswer(exactQuestion, answer.Text));
                    }, request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    if (_disposed || generation != _generation || !CanUseSnapshot(snapshot, generation) || !TargetIsCurrent()) return;
                    if (completed.answer.Features.Count == 0 && plan.OfferedIds is [var guideId]
                        && guideId == FeatureCatalog.SavedConnectionRecovery.Id)
                    {
                        await ShowOfflineAnswer(exactQuestion, generation, snapshot, useWorker, request.Token,
                            "The provider did not confirm the recovery guide.", [FeatureCatalog.SavedConnectionRecovery]);
                        return;
                    }
                    if (!await Transcript.ShowAsync(WithContext(completed.display, completed.answer.Features), () => TargetIsCurrent(), request.Token))
                    {
                        CanUseSnapshot(snapshot, generation);
                        return;
                    }
                    var answer = completed.answer;
                    _lastFeatureIds = completed.localGuideIds;

                    _status.Text = answer.NoMatch
                        ? "No matching installed guide was identified. Name the feature or describe the task."
                        : answer.Matched
                        ? "The selected steps come from Tern's installed guides. No note was changed."
                        : "The service's answer could not be checked. Name the command or describe the result you want.";
                    _status.Text += DisplayLimitNotice();
                    _guidance.Message = "Use Related installed guides for local follow-ups. A new AI question should include the feature name.";
                    PopulateReferences(answer.Features);
                }
                catch (OperationCanceledException) when (!request.IsCancellationRequested)
                {
                    if (!_disposed && generation == _generation && CanUseSnapshot(snapshot, generation))
                        await ShowOfflineAnswer(exactQuestion, generation, snapshot, useWorker, request.Token,
                            "The provider timed out.", prepared.Context);
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
                {
                    if (!_disposed && generation == _generation && CanUseSnapshot(snapshot, generation))
                        await ShowOfflineAnswer(exactQuestion, generation, snapshot, useWorker, request.Token,
                            Tern.App.Shell.UserProblem.Plain(ex), prepared.Context);
                }
            }
            catch (OperationCanceledException)
            {
                if (!_disposed && generation == _generation)
                    _status.Text = "Answer canceled. Your question is kept for retry.";
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
            { if (!_disposed && generation == _generation) _status.Text = "Tern could not show the guide answer. Your question is kept. " + Tern.App.Shell.UserProblem.Plain(ex); }
            finally { if (ReferenceEquals(_request, request)) _request = null; if (!_disposed) { Connections.IsEnabled = true; UseOffline.IsEnabled = true; cancel.IsEnabled = false; UpdateDestination(); } }
        };
        var privacyButton = new Button { Content = "What is shared?", Classes = { "flat" } };
        var privacyPopup = DialogParts.PanelFlyout(GuideParts.Caption("Tern sends its instructions, your current question and candidate guide descriptions to the selected service. Earlier questions and answers are not sent. Notes, selections and paths are not attached automatically. Do not include passwords or confidential information in your question."));
        privacyPopup.Content = new Border { MaxWidth = 400, Child = (Control)privacyPopup.Content! };
        privacyButton.Flyout = privacyPopup;
        cancel.IsVisible = false;
        cancel.PropertyChanged += (_, e) => { if (e.Property == Button.IsEnabledProperty) cancel.IsVisible = cancel.IsEnabled; };
        AutomationProperties.SetName(_status, "Tern help status");
        var connectionRow = new Grid { ColumnDefinitions = new("*,Auto"), [!Grid.ColumnSpacingProperty] = GuideParts.Space(8).ToBinding(), Children = { Connections, setup } };
        Grid.SetColumn(setup, 1);
        var browse = new Button { Content = "Browse installed guides" };
        ToolTip.SetTip(browse, "Offline help remembers the last guide for simple follow-up questions.");
        browse.Click += (_, _) => { if (this.FindAncestorOfType<Window>() is { } window && window.Content is TabControl tabs) tabs.SelectedIndex = 0; };
        var conversation = GuideParts.ButtonRow(clear, copy, privacyButton, browse); conversation.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        AutomationProperties.SetName(conversation, "Question options");
        var notice = _offlineNotice;
        var header = GuideParts.Vertical(GuideParts.Title("Ask about Tern"), notice, GuideParts.Caption("AI connection · shared across Tern"), connectionRow, UseOffline, _destination, conversation);
        header[!StackPanel.SpacingProperty] = GuideParts.Space(8).ToBinding();
        var starters = StarterQuestions
            .Select(text =>
            {
                var button = new Button { Content = text };
                AutomationProperties.SetName(button, "Suggested question: " + text);
                button.Click += (_, _) => { Question.Text = text; Question.Focus(); };
                return button;
            }).ToArray();
        var starterRow = GuideParts.ButtonRow(starters);
        var questionBody = GuideParts.Vertical(GuideParts.Caption("Your Tern question"), Question, longLineNotice, starterRow);
        questionBody[!StackPanel.SpacingProperty] = GuideParts.Space(8).ToBinding();
        var questionPane = new ScrollViewer { Content = questionBody, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var questionActions = GuideParts.ButtonRow(cancel, SendButton);
        var composer = new Grid { RowDefinitions = new("*,Auto"), [!Grid.RowSpacingProperty] = GuideParts.Space(8).ToBinding(), Children = { questionPane, questionActions } };
        Grid.SetRow(questionActions, 1);
        void FitQuestion()
        {
            // Keep a generous composer before submission; give reading the larger
            // share once an answer arrives. The question remains available for follow-ups.
            notice.IsVisible = !Transcript.IsVisible;
            browse.IsVisible = !Transcript.IsVisible;
            starterRow.IsVisible = !Transcript.IsVisible;
            Question.MinHeight = Transcript.IsVisible ? 80 : 160;
            Question.MaxHeight = Transcript.IsVisible ? 112 : 240;
            _destination.IsVisible = !Transcript.IsVisible;
            composer.MaxHeight = Math.Max(100, Bounds.Height * (Transcript.IsVisible ? .18 : .38));
        }
        composer.MaxHeight = 280;
        SizeChanged += (_, _) => FitQuestion();
        Transcript.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) FitQuestion(); };
        _disabledReason = disabledReason;
        var related = GuideParts.Details("Related installed guides", new ScrollViewer { MaxHeight = 140, Content = _references, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        related.IsVisible = false;
        _references.Children.CollectionChanged += (_, _) => related.IsVisible = _references.Children.Count > 0;
        var empty = GuideParts.Body("Installed guidance or an AI answer will appear here after submission. Try a Tern question about search, export or printing.");
        AutomationProperties.SetName(empty, "Answer area guidance");
        var answers = new Grid { Children = { empty, Transcript } };
        Transcript.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) empty.IsVisible = !Transcript.IsVisible; };
        var answerPanel = new Grid { RowDefinitions = new("Auto,Auto,*,Auto"), [!Grid.RowSpacingProperty] = GuideParts.Space(8).ToBinding(), Children = { _status, _provisional, answers, related } };
        Grid.SetRow(_provisional, 1); Grid.SetRow(answers, 2); Grid.SetRow(related, 3);
        var content = new Grid { RowDefinitions = new("Auto,*"), [!Grid.RowSpacingProperty] = GuideParts.Space(8).ToBinding(), Children = { composer, GuideParts.Card(answerPanel) } };
        Grid.SetRow(content.Children[1], 1);
        Content = GuideParts.Frame(header, content, _guidance);
        workspace.Reloaded += OnReloaded; RefreshConnections();
    }

    private void OnReloaded(object? sender, EventArgs e) { if (!_disposed) Dispatcher.UIThread.Post(RefreshConnections); }
    private void RefreshConnections()
    {
        if (_disposed) return;
        var previous = Connections.SelectedItem as WorkspaceConnection;
        _refreshing = true;
        Connections.ItemsSource = _workspace.Connections.Where(c => c.CanWrite).ToArray();
        Connections.SelectedItem = _workspace.HelpSelectedConnection;
        _refreshing = false;
        if (_conversationProfile != _workspace.HelpSelectedId || previous is not null && !Equals(previous, Connections.SelectedItem))
        { _generation++; _request?.Cancel(); _provisional.IsVisible = false; _lastFeatureIds = []; Transcript.Text = ""; Transcript.IsVisible = false; _references.Children.Clear(); _conversationProfile = _workspace.HelpSelectedId; _status.Text = "The connection changed. Your question is kept; review the destination before sending."; }
        _sizeProblem = null;
        UpdateDestination();
    }
    private void UpdateDestination()
    {
        var blocked = _workspace.NetworkAllowed?.Invoke() == false;
        var question = Question.Text ?? "";
        var alwaysOffline = blocked || UseOffline.IsChecked == true || Connections.SelectedItem is not WorkspaceConnection { CanWrite: true };
        if (!alwaysOffline && _classifiedQuestionVersion != _questionVersion)
        {
            if (_destinationErrorVersion == _questionVersion)
            {
                _destination.Text = "Tern could not check this question's destination.";
                _offlineNotice.Text = "No information was sent. Edit the question to try again, or use offline guides.";
                _status.Text = _destinationError;
                SendButton.Content = "Destination unavailable";
                SendButton.IsEnabled = false;
                ToolTip.SetTip(SendButton, _destinationError);
                ToolTip.SetShowOnDisabled(SendButton, true);
                return;
            }
            if (question.Length > InlineDestinationQuestionLength)
            {
                _destination.Text = "Checking whether this question uses offline guides or the selected service…";
                _offlineNotice.Text = "Your question will not be sent while Tern checks its destination.";
                SendButton.Content = "Checking question…";
                SendButton.IsEnabled = false;
                ToolTip.SetTip(SendButton, "Wait for the destination check before sending.");
                ToolTip.SetShowOnDisabled(SendButton, true);
                DestinationCheck ??= CheckDestinationAsync(question, _questionVersion);
                return;
            }
            _classifiedAsLocal = IsLocalQuestion(question);
            _classifiedQuestionVersion = _questionVersion;
        }
        var localQuestion = !alwaysOffline && _classifiedAsLocal;
        var offline = alwaysOffline || localQuestion;
        _destination.Text = offline ? "This question uses installed offline guides; the shared AI connection is unchanged."
            : Connections.SelectedItem is WorkspaceConnection profile ? profile.Name + " · " + profile.ProviderLabel + " · " + profile.Summary : "";
        _offlineNotice.Text = blocked ? "Offline mode is on. Installed guide steps are available without sending your question."
            : UseOffline.IsChecked == true || localQuestion ? "This question stays on this computer and uses installed guidance."
            : _workspace.Connections.Count == 0
            ? "No AI connection is configured. Use the installed guides locally, or configure a connection for AI-assisted guide selection."
            : offline ? "Offline guides are selected. AI-assisted guide selection requires a text-generation connection."
            : "Send question shares this question and matching guide entries. Earlier questions and answers stay in this window.";
        SendButton.Content = offline ? "Find guide steps" : "Send question";
        _sizeProblem = !offline && Connections.SelectedItem is WorkspaceConnection selected
            ? GuideQuestionPrompt.MinimumSizeProblem(question, _workspace.SendCharactersFor(selected.Id))
            : null;
        SendButton.IsEnabled = _request is null && !string.IsNullOrWhiteSpace(Question.Text) && _sizeProblem is null;
        ToolTip.SetTip(SendButton, _sizeProblem ?? (offline ? "Find steps in the installed guides without sending your question." : "Send your question using the selected connection."));
        ToolTip.SetShowOnDisabled(SendButton, true);
        if (_sizeProblem is not null) _status.Text = _sizeProblem;
    }

    private static bool IsLocalQuestion(string question) =>
        GuideQuestionPrompt.LocalAnswer(question) is not null || GuideQuestionPrompt.IsFollowUp(question) || GuideQuestionPrompt.PrefersOffline(question);

    private async Task CheckDestinationAsync(string question, int version)
    {
        await Task.Yield();
        try
        {
            var local = await Task.Run(() => IsLocalQuestion(question));
            if (!_disposed && version == _questionVersion)
            {
                _classifiedAsLocal = local;
                _classifiedQuestionVersion = version;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_disposed && version == _questionVersion)
            {
                _destinationErrorVersion = version;
                _destinationError = "Tern could not check the question. No information was sent. " + Tern.App.Shell.UserProblem.Plain(ex);
            }
        }
        finally
        {
            DestinationCheck = null;
            if (!_disposed) UpdateDestination();
        }
    }
    internal async Task ShowTroubleshootingAsync(ConnectionTroubleshooting troubleshooting)
    {
        if (_disposed) return;
        _request?.Cancel();
        _generation++;
        Question.Text = troubleshooting.Question;
        _troubleshooting = troubleshooting;
        var generation = _generation;
        _provisional.IsVisible = false;
        _lastFeatureIds = [];
        Transcript.Text = null;
        _references.Children.Clear();
        _status.Text = "Showing installed troubleshooting steps for this error…";
        try
        {
            if (await Transcript.ShowAsync("## Troubleshooting this error\n\n" + troubleshooting.Steps,
                () => !_disposed && generation == _generation && Question.Text == troubleshooting.Question, _lifetime.Token))
            {
                if (troubleshooting.Guide is { } guide)
                {
                    _lastFeatureIds = [guide.Id];
                    PopulateReferences([guide]);
                }
                _status.Text = "Troubleshooting steps for the error shown in Tern." + DisplayLimitNotice();
                _guidance.Message = "Review the steps. You can edit the question before sending it to a configured Help connection.";
            }
        }
        catch (OperationCanceledException) when (_disposed || _lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
        {
            if (!_disposed && generation == _generation) _status.Text = troubleshooting.Steps;
        }
    }

    private RegistrySnapshot CaptureRegistry()
    {
        var overrides = _registry.Overrides;
        var explicitIds = _registry.ExplicitOverrideIds.ToHashSet(StringComparer.Ordinal);
        var snapshot = new CommandRegistry(_registry.Commands);
        snapshot.LoadOverrides(overrides, explicitIds);
        return new(snapshot, overrides, explicitIds);
    }

    private bool RegistryMatches(RegistrySnapshot snapshot)
    {
        var current = _registry.Overrides;
        return current.Count == snapshot.Overrides.Count
            && snapshot.Overrides.All(pair => current.TryGetValue(pair.Key, out var value) && value == pair.Value)
            && snapshot.ExplicitIds.SetEquals(_registry.ExplicitOverrideIds);
    }

    private bool CanUseSnapshot(RegistrySnapshot snapshot, int generation)
    {
        if (RegistryMatches(snapshot)) return true;
        if (!_disposed && generation == _generation)
            _status.Text = "Keyboard shortcuts changed while Tern was preparing this answer. Your question is kept; review and send it again.";
        return false;
    }

    private static Task<T> RunQuestionWorkAsync<T>(bool useWorker, Func<T> work, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return useWorker ? Task.Run(work, token) : Task.FromResult(work());
    }

    private static PreparedQuestion PrepareQuestion(CommandRegistry registry, string question, IReadOnlyList<string> previousFeatureIds,
        WorkspaceConnection? candidate, FeatureHelp? recoveryGuide, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var localAnswer = GuideQuestionPrompt.LocalAnswer(question, token);
        token.ThrowIfCancellationRequested();
        var followUp = localAnswer is null && GuideQuestionPrompt.IsFollowUp(question, token);
        FeatureHelp[]? context = recoveryGuide is null ? null : [recoveryGuide];
        if (followUp)
        {
            var catalog = FeatureCatalog.Search(registry, null, token);
            context = previousFeatureIds.Select(id => catalog.FirstOrDefault(feature => feature.Id == id)).OfType<FeatureHelp>().ToArray();
            if (context.Length != 1)
                return new("Which Tern feature do you mean? Ask about one feature, such as saving a note.", localAnswer, context, null);
        }
        token.ThrowIfCancellationRequested();
        if (!GuideQuestionPrompt.CanAnswer(registry, question, token) && !followUp)
            return new(GuideQuestionPrompt.ScopeMessage, localAnswer, context, null);
        if (followUp || localAnswer is not null || candidate is null || GuideQuestionPrompt.PrefersOffline(question, token))
            return new(null, localAnswer, context, null);
        token.ThrowIfCancellationRequested();
        try
        {
            var plan = GuideQuestionPrompt.BuildPlan(registry, question, candidate.TextPolicy, candidate.SendCharacters, context, token);
            return new(null, localAnswer, context, plan);
        }
        catch (InvalidOperationException ex)
        {
            return new(ex.Message, localAnswer, context, null, SizeProblem: true);
        }
    }

    private readonly Func<string, string?>? _disabledReason;

    // Keep local availability checks on the UI thread, outside any provider request.
    private string WithContext(string answer, IReadOnlyList<FeatureHelp> features)
    {
        if (features is not [{ LaunchCommandId: { } id }] || _disabledReason?.Invoke(id) is not { Length: > 0 } reason)
            return answer;
        return "**In your current window** — " + reason + "\n\n" + answer;
    }

    private void PopulateReferences(IReadOnlyList<FeatureHelp> features)
    {
        _references.Children.Clear();
        foreach (var feature in features)
        {
            var show = new Button { Content = "Show lesson · " + feature.Name };
            show.Click += (_, _) => _lesson(feature);
            var actions = GuideParts.ButtonRow(show);
            if (FeatureCatalog.CanLaunchFromGuide(feature.LaunchCommandId) && _open is not null)
            {
                var tool = new Button { Content = "Open this tool" };
                tool.Click += async (_, _) =>
                {
                    if (_canOpen?.Invoke(feature.LaunchCommandId!) != false) await _open(feature.LaunchCommandId!);
                    else _status.Text = "This tool is unavailable in the current document or workspace.";
                };
                actions.Children.Add(tool);
            }
            var tryIt = new Button { Content = "Try in practice document", IsVisible = _practice is not null };
            tryIt.Click += (_, _) => _practice?.Invoke(feature.MarkdownExample ?? "# Practice · " + feature.Name + "\n\n");
            actions.Children.Add(tryIt);
            if (features.Count == 1)
            {
                void FollowUp(string label, string query)
                {
                    var button = new Button { Content = label };
                    button.Click += (_, _) => { Question.Text = query; Question.Focus(); };
                    actions.Children.Add(button);
                }
                FollowUp("First step", "What is the first step?");
                FollowUp("Simpler steps", "Explain that more simply");
                FollowUp("Troubleshoot", "It doesn't work");
            }
            _references.Children.Add(GuideParts.Card(GuideParts.Vertical(GuideParts.Caption(feature.Name + " · installed guide"), GuideParts.Body(feature.Description), actions)));
        }
    }

    private static string? SimpleFollowUp(CommandRegistry registry, string question, IReadOnlyList<FeatureHelp> features,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!GuideQuestionPrompt.IsFollowUp(question, token) || features.Count != 1)
            return null;
        if (GuideQuestionPrompt.WantsFirstStep(question, token))
            return GuideQuestionPrompt.FirstStepAnswer(features[0]);
        var feature = features[0];
        var words = GuideQuery.Words(question, token);
        if (words.Any(w => w is "disabled" or "work" or "working" or "stuck" or "unavailable") && feature.Troubleshooting is { } fix)
            return $"### {feature.Name}\n\n{feature.Prerequisite}\n\n{fix}\n\n" +
                string.Join("\n\n", feature.Steps.Select((s, i) => $"{i + 1}. {s}"));
        if (question.Contains("where", StringComparison.OrdinalIgnoreCase) && feature.MenuPath is { } path)
            return $"**{path}**\n\n{feature.Prerequisite}\n\n{feature.Description}";
        if (!GuideQuestionPrompt.WantsSimplerSteps(question, token)) return null;
        var topic = features[0].Name;
        token.ThrowIfCancellationRequested();
        return GuideQuestionPrompt.SimplerAnswer(registry, feature, topic, token)
            ?? "### " + topic + "\n\n" + feature.Prerequisite + "\n\n"
            + string.Join("\n\n", feature.Steps.Select((s, i) => $"{i + 1}. {s}"));
    }

    private async Task ShowOfflineAnswer(string question, int generation, RegistrySnapshot snapshot,
        bool useWorker, CancellationToken token, string? failure = null,
        IReadOnlyList<FeatureHelp>? features = null, string? forcedAnswer = null)
    {
        var completed = await RunQuestionWorkAsync(useWorker, () =>
        {
            token.ThrowIfCancellationRequested();
            var related = features ?? GuideQuestionPrompt.Relevant(snapshot.Registry, question, token).Take(1).ToArray();
            token.ThrowIfCancellationRequested();
            var answer = forcedAnswer ?? SimpleFollowUp(snapshot.Registry, question, related, token)
                ?? (related.Count > 0 ? GuideQuestionPrompt.FormatForQuestion(related, question, token) : GuideQuestionPrompt.OfflineAnswer(snapshot.Registry, question, token));
            return (related, localGuideIds: FollowUpGuides(related, question), display: FormatAnswer(question, answer + "\n\n*Installed Tern guide \u00b7 offline answer*"));
        }, token);
        token.ThrowIfCancellationRequested();
        if (_disposed || generation != _generation || !CanUseSnapshot(snapshot, generation)) return;
        if (!await Transcript.ShowAsync(WithContext(completed.display, completed.related), () => !_disposed && generation == _generation && RegistryMatches(snapshot), token))
        {
            CanUseSnapshot(snapshot, generation);
            return;
        }
        _lastFeatureIds = completed.localGuideIds;
        PopulateReferences(completed.related);
        _status.Text = forcedAnswer is not null ? "No information was sent. Read the response below."
            : failure is null ? "Answered from the installed guides. No AI connection or network is needed."
            : "The AI connection failed. Tern recovered with an installed-guide answer below. Your question is kept. Connection details: " + failure;
        _status.Text += DisplayLimitNotice();
        _guidance.Message = "Read the installed-guide answer below. You can copy it or choose a connection and send the question again.";
    }

    private static string[] FollowUpGuides(IReadOnlyList<FeatureHelp> features, string question)
    {
        if (features is [var feature] && feature.Id == CommandIds.ExportAs && GuideQuery.Lesson(question) == "pdf")
            return ["beginner.pdf"];
        return features.Select(feature => feature.Id).ToArray();
    }

    private static string FormatAnswer(string question, string answer) =>
        "## Tern answer\n\n" + answer + "\n\n### You asked\n\n> " + question.Replace("\n", "\n> ", StringComparison.Ordinal);

    private string DisplayLimitNotice() => Transcript.Preview.Document?.Truncated == true
        ? " The answer display is shortened. Copy answer includes the full response." : "";
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _workspace.Reloaded -= OnReloaded;
        _lifetime.Cancel();
        _request?.Cancel();
        _provisional.Text = "";
        _provisional.IsVisible = false;
        _lifetime.Dispose();
        _lastFeatureIds = [];
        _references.Children.Clear();
        Transcript.Text = null;
        Question.Text = "";
    }
}
