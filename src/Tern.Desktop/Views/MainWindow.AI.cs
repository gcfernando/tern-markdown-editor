using Tern.App.AI;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Tern.App.Commands;
using Tern.Desktop.Themes;
using Tern.App.Documents;
using Tern.App.Shell;
using Tern.Desktop.Services;
using Tern.Domain.Text;
using Avalonia.Threading;
using System.Net.NetworkInformation;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private readonly AIWorkspaceService _aiWorkspace;
    private FileSystemWatcher? _aiWatcher;
    private bool _networkAvailable;
    private readonly DispatcherTimer _writingRetryTimer = new();
    private readonly DispatcherTimer _aiReloadTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    internal Action<CancellationToken>? BeforeAIReviewDiff { get; set; }

    internal AIWorkspaceService AIWorkspace => _aiWorkspace;

    private void OnAIUsageObserved(AIUsage usage) => Dispatcher.UIThread.Post(() =>
    {
        if (!_windowClosed) _shell.SetStatus(usage.Describe() + " for the last request.", StatusSeverity.Info);
    });

    private void ReloadAIConnections()
    {
        try
        {
            _aiWorkspace.Reload();
            if (_aiWorkspace.LoadProblem is { } problem) ReportConnectionLoadProblem(problem);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
        { ReportConnectionLoadProblem(ConnectionTroubleshooting.SavedSettingsProblem("connection", ex)); }
    }

    private void ReportConnectionLoadProblem(string problem)
    {
        // Keep the status brief and put the reason and recovery steps in Activity.
        const string summary = "Some AI connection settings could not be opened.";
        var help = ConnectionTroubleshooting.For("AI connections", "Start", problem);
        _shell.SetStatus(summary, StatusSeverity.Error);
        _shell.Activities.Post(summary, ActivitySeverity.Error,
            [new BannerAction("Help with this error", () => HelpWindow.ShowFor(this, () => CreateHelpWindow(), troubleshooting: help))],
            problem + " Reopen AI connections to retry. Use Help with this error for recovery steps.", showDetailsInline: true);
    }

    private void ObserveAIConnections()
    {
        _aiWorkspace.Reloaded += OnWorkspaceAIConnectionsReloaded;
        _aiWorkspace.WritingAvailabilityChanged += OnWritingAvailabilityChanged;
        _networkAvailable = NetworkInterface.GetIsNetworkAvailable();
        _aiWorkspace.NetworkAvailable ??= () => _networkAvailable;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        _writingRetryTimer.Tick += (_, _) =>
        {
            RefreshAICommandState();
            WritingPanel?.RefreshAvailability();
        };
        AIConnectionManager.ConnectionsChanged += OnSavedAIConnectionsChanged;
        IntegrationProfileStore.ConnectionsChanged += OnSavedAIConnectionsChanged;
        _aiReloadTimer.Tick += (_, _) => { _aiReloadTimer.Stop(); if (!_windowClosed) ReloadAIConnections(); };
        try
        {
            Directory.CreateDirectory(_shell.Paths.SettingsDirectory);
            _aiWatcher = new FileSystemWatcher(_shell.Paths.SettingsDirectory, "*connections.json")
            { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            _aiWatcher.Changed += (_, _) => QueueAIRefresh();
            _aiWatcher.Created += (_, _) => QueueAIRefresh();
            _aiWatcher.Deleted += (_, _) => QueueAIRefresh();
            _aiWatcher.Renamed += (_, _) => QueueAIRefresh();
            _aiWatcher.Error += (_, _) => QueueAIRefresh();
            _aiWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { _shell.StatusMessage = "AI connections will refresh when Settings closes; live file updates are unavailable: " + _shell.PlainProblem(ex); }
    }

    private void QueueAIRefresh() => Dispatcher.UIThread.Post(() =>
    { if (!_windowClosed) { _aiReloadTimer.Stop(); _aiReloadTimer.Start(); } });

    private void OnSavedAIConnectionsChanged(object? sender, AIConnectionsChangedEventArgs e)
    {
        if (!Path.GetFullPath(e.Directory).Equals(Path.GetFullPath(_shell.Paths.SettingsDirectory), StringComparison.OrdinalIgnoreCase)) return;
        if (Dispatcher.UIThread.CheckAccess()) { if (!_windowClosed) ReloadAIConnections(); }
        else QueueAIRefresh();
    }

    private void StopObservingAIConnections()
    {
        _aiWorkspace.Reloaded -= OnWorkspaceAIConnectionsReloaded;
        _aiWorkspace.WritingAvailabilityChanged -= OnWritingAvailabilityChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        _writingRetryTimer.Stop();
        AIConnectionManager.ConnectionsChanged -= OnSavedAIConnectionsChanged;
        IntegrationProfileStore.ConnectionsChanged -= OnSavedAIConnectionsChanged;
        _aiReloadTimer.Stop();
        _aiWatcher?.Dispose();
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => UpdateNetworkAvailability(e.IsAvailable);

    private void UpdateNetworkAvailability(bool available) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_windowClosed) return;
            _networkAvailable = available;
            RefreshAICommandState();
            WritingPanel?.RefreshAvailability();
        });

    private void OnWritingAvailabilityChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_windowClosed) return;
            RefreshAICommandState();
            WritingPanel?.RefreshAvailability();
        });

    private void RefreshAICommandState()
    {
        RefreshCommandAvailability();
        RefreshAuthoringState();
        if (_isCommandPalette) _picker?.RefreshResults();
        _writingRetryTimer.Stop();
        if (_aiWorkspace.WritingRetryDeadline is { } deadline)
        {
            var minimum = AIConfig.Limit("writer.retryTimerMinMs");
            var maximum = Math.Max(minimum, AIConfig.Limit("writer.retryTimerMaxMs"));
            _writingRetryTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp((deadline - DateTimeOffset.UtcNow).TotalMilliseconds, minimum, maximum));
            _writingRetryTimer.Start();
        }
    }

    private void OnWorkspaceAIConnectionsReloaded(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnWorkspaceAIConnectionsReloaded(sender, e));
            return;
        }
        if (_windowClosed) return;
        RefreshAICommandState();
        WritingPanel?.RefreshConnections(_aiWorkspace);
        if (_aiWorkspace.ActiveWriter is { } writer) _ = RefreshWriterConfigurationAsync(writer.Id);
    }

    private async Task RefreshWriterConfigurationAsync(string writerId)
    {
        await _aiWorkspace.CheckWritingConfigurationAsync(writerId);
        if (!_windowClosed) _aiWorkspace.NotifyWritingAvailabilityChanged();
    }

    private void SelectAIConnection(string id)
    {
        try { _aiWorkspace.Select(id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _shell.StatusMessage = "The AI choice could not be saved: " + _shell.PlainProblem(ex);
            OnWorkspaceAIConnectionsReloaded(this, EventArgs.Empty);
        }
    }

    private async Task ShowAIConnectionsAsync(Window owner)
    {
        if (!RequireNetwork()) return;
        await new AIConnectionsWindow(_shell.Paths.SettingsDirectory,
            openCopilot: parent => new CopilotConnectionWindow(_shell.Paths.SettingsDirectory).ShowDialog(parent),
            writingShortcut: WritingShortcut(), activeConnectionId: _aiWorkspace.SelectedId).ShowDialog(owner);
        ReloadAIConnections();
    }


    private WriteWithAIWindow? _writingWindow;
    internal AIPromptPanel? WritingPanel => _writingWindow?.Panel;

    internal void ShowAIWritingPrompt(string? initialAction = null, string? instruction = null, string? preferredScope = null, string? codeLanguage = null)
    {
        if (!RequireNetwork()) return;
        if (_shown is not { IsReadOnly: false } tab || !CanRunCommand(CommandIds.AskAI)) return;
        _writingWindow?.Close();
        HideOverlay();
        var snapshot = tab.Session.GetSnapshot();
        var selection = (Start: Editor.SelectionStart, Length: Editor.IsEffectivelyVisible ? Editor.SelectionLength : 0);
        var caret = Editor.CaretOffset;
        // A selection is the user's stated target, so the whole note is offered only without one.
        if (codeLanguage is not null && selection.Length == 0) return;
        var scopes = codeLanguage is not null ? new[] { "Selected text" } : selection.Length > 0 ? new[] { "Selected text", "Instruction only" } : new[] { "Entire document", "Instruction only" };
        var scope = new ComboBox { ItemsSource = scopes, SelectedIndex = Math.Max(0, Array.IndexOf(scopes, preferredScope)) };
        AutomationProperties.SetName(scope, "AI text scope");
        var action = initialAction;
        (int Start, int Length) Range() => Equals(scope.SelectedItem, "Instruction only") ? (caret, 0)
            : Equals(scope.SelectedItem, "Selected text") ? selection : (0, snapshot.Text.Length);
        bool TargetIsCurrent() => !_windowClosed && _shell.Tabs.Contains(tab) && ReferenceEquals(_shell.ActiveTab, tab)
            && !tab.IsReadOnly && tab.Session.IsCurrent(snapshot.Revision);
        bool ActionIs(Func<Tern.App.AI.AIQuickAction, bool> flag) => Tern.App.AI.AIConfig.Current.QuickActions.Any(a => a.Id == action && flag(a));
        bool StandaloneResult() => Equals(scope.SelectedItem, "Instruction only") || ActionIs(a => a.Standalone);
        // Selected text is always replaced after review; a whole-note summary is inserted so it cannot overwrite the note.
        bool InsertsResult() => StandaloneResult() && !Equals(scope.SelectedItem, "Selected text");
        Tern.App.AIRequest Message(string profileId, string question, string text) =>
            AIWorkspaceService.WritingRequest(question, _aiWorkspace.PrepareNoteText(profileId, text), StandaloneResult());
        void ReviewAtCurrentCursor(string result)
        {
            if (_windowClosed || _shown is not { IsReadOnly: false } target || !_shell.Tabs.Contains(target))
            {
                _shell.SetStatus("Open an editable note before inserting the AI result. Copy remains available.", StatusSeverity.Warning);
                return;
            }
            var currentSnapshot = target.Session.GetSnapshot();
            var offset = Math.Clamp(Editor.CaretOffset, 0, currentSnapshot.Text.Length);
            if (offset > 0 && offset < currentSnapshot.Text.Length && currentSnapshot.Text[offset - 1] == '\r' && currentSnapshot.Text[offset] == '\n')
                offset++;
            var text = result.ReplaceLineEndings(target.Session.Format.NewLineText);
            bool CurrentTarget() => !_windowClosed && _shell.Tabs.Contains(target) && ReferenceEquals(_shown, target)
                && !target.IsReadOnly && target.Session.IsCurrent(currentSnapshot.Revision);
            ShowWritingReviewAsync(currentSnapshot.Text, text, offset, edits =>
            {
                if (!CurrentTarget()) return false;
                ContextFor(target).Buffer.Apply(edits);
                _shell.SetStatus("AI result inserted. Undo to restore the previous draft.", StatusSeverity.Success);
                return true;
            }, HideOverlay, CopyAIResult, () => ShowAIWritingPrompt(), target,
                insertResult: true, copyText: text, canApply: CurrentTarget, reanchorInsert: () => ReviewAtCurrentCursor(result));
            _shell.SetStatus($"Review insertion into {target.DisplayName} at the current cursor. Nothing has been applied.", StatusSeverity.Info);
        }
        AIPromptPanel? panel = null;
        Action closeWriting = () => { };
        panel = new AIPromptPanel(tab.DisplayName, _aiWorkspace, async (profileId, question, token) =>
        {
            if (!TargetIsCurrent())
                throw new InvalidOperationException(AIConfig.Message("err.mainWindow.theNoteChangedReopenWriteWithAi"));
            var range = Range();
            var original = snapshot.Text.Substring(range.Start, range.Length);
            var insert = InsertsResult();
            string response;
            var textPolicy = _aiWorkspace.TextPolicyFor(profileId);
            var activity = panel?.CurrentActivity;
            var requestGeneration = panel?.RequestGeneration ?? 0;
            try { response = await _aiWorkspace.SendLargeWritingAsync(profileId, question, _aiWorkspace.PrepareNoteText(profileId, original), StandaloneResult(),
                ActionIs(a => a.Synthesize), TargetIsCurrent, token,
                new Progress<string>(phase => activity?.Report(phase)),
                partial: new Progress<string>(delta => panel?.ShowPartial(requestGeneration, delta))); }
            finally { }
            token.ThrowIfCancellationRequested();
            activity?.Report("Checking the returned Markdown before review");
            var newline = tab.Session.Format.NewLineText;
            var markdown = AIWorkspaceService.MarkdownResponse(textPolicy.Restore(response)).ReplaceLineEndings(newline);
            if (string.IsNullOrWhiteSpace(markdown)) throw new InvalidOperationException(AIConfig.Message("err.mainWindow.aiReturnedNoMarkdownYourNoteHasNotChanged"));
            if (codeLanguage is not null && !Tern.PreviewView.CodeSyntaxHighlighter.PreservesCode(original, markdown, codeLanguage))
                throw new InvalidOperationException("The formatter changed code characters, a quoted literal or a comment. Generate another suggestion to review a formatting-only edit.");
            var offset = range.Start;
            string? copyText = null;
            if (insert)
            {
                offset += range.Length;
                var atLineStart = offset == 0 || snapshot.Text[offset - 1] is '\r' or '\n';
                if (offset < snapshot.Text.Length && offset > 0 && snapshot.Text[offset - 1] == '\r' && snapshot.Text[offset] == '\n')
                    offset++;
                if (!atLineStart)
                    while (offset < snapshot.Text.Length && snapshot.Text[offset] is not ('\r' or '\n')) offset++;
                var suffix = offset == snapshot.Text.Length ? "" : atLineStart ? newline + newline : newline;
                copyText = markdown.TrimStart('\r', '\n').TrimEnd();
                markdown = (offset == 0 ? "" : atLineStart ? newline : newline + newline) + copyText + suffix;
            }
            else
            {
                if (StandaloneResult()) markdown = markdown.TrimStart('\r', '\n').TrimEnd();
                if (range.Start + range.Length < snapshot.Text.Length && original.EndsWith('\n') && !markdown.EndsWith('\n'))
                    markdown += newline;
            }
            ShowWritingReviewAsync(original, markdown, offset, edits =>
            {
                if (!TargetIsCurrent()) return false;
                ContextFor(tab).Buffer.Apply(edits);
                _shell.StatusMessage = "AI changes applied. Undo to restore the previous draft.";
                return true;
            }, HideOverlay, CopyAIResult, () =>
            {
                if (!ReferenceEquals(_shown, tab)) { HideOverlay(); return; }
                var current = TargetIsCurrent();
                if (current)
                {
                    Editor.CaretOffset = caret;
                    Editor.Select(selection.Start, selection.Length);
                }
                if (codeLanguage is null || current) ShowAIWritingPrompt(action, question, current ? scope?.SelectedItem as string : null, codeLanguage);
            }, tab, insert, copyText, canApply: TargetIsCurrent, reanchorInsert: () => ReviewAtCurrentCursor(copyText ?? markdown));
            return "Suggestion ready for review.";
        }, () => closeWriting(), () => ShowAIConnectionsAsync(_writingWindow ?? (Window)this), SelectAIConnection, WritingShortcut(),
            async (profileId, question, token) =>
            {
                if (!TargetIsCurrent()) return "The note changed. Reopen Write with AI.";
                var range = Range();
                var request = Message(profileId, question, snapshot.Text.Substring(range.Start, range.Length));
                return await Task.Run(() => _aiWorkspace.WritingValidationError(profileId, request, allowSplit: true), token);
            }, scope: scope, initialAction: initialAction, changeAction: selected => action = selected, writingOnly: true,
            isEmptyDraft: snapshot.Text.Length == 0, initialInstruction: instruction, activities: _shell.Activities);
        var writingWindow = new WriteWithAIWindow(panel)
        {
            IsToggleGesture = e => Gesture.TryParse(new Gesture(e.KeyModifiers.HasFlag(KeyModifiers.Control), e.KeyModifiers.HasFlag(KeyModifiers.Alt),
                e.KeyModifiers.HasFlag(KeyModifiers.Shift), e.KeyModifiers.HasFlag(KeyModifiers.Meta), e.Key.ToString()).ToString(), out var normalized)
                && _shell.Registry.FindCommandFor(normalized) == CommandIds.AskAI
        };
        _writingWindow = writingWindow;
        closeWriting = () => writingWindow.Close();
        writingWindow.Closed += (_, _) => { if (ReferenceEquals(_writingWindow, writingWindow)) _writingWindow = null; };
        _ = writingWindow.ShowDialog(this);
    }

    internal void ShowWritingReview(AIEditReview review, DocumentTab target)
    {
        HideOverlay();
        review.Activities = _shell.Activities;
        review.ActivityIdentity = target.DisplayName;
        void Changed(object? sender, EventArgs e) => review.RefreshTargetState();
        void ShellChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ShellViewModel.ActiveTab)) review.RefreshTargetState();
        }
        target.Session.StateChanged += Changed;
        _shell.PropertyChanged += ShellChanged;
        review.DetachedFromVisualTree += (_, _) =>
        {
            target.Session.StateChanged -= Changed;
            _shell.PropertyChanged -= ShellChanged;
        };
        ShowOverlay(review);
        review.RefreshTargetState();
    }

    private void ShowWritingReviewAsync(string original, string proposed, int offset,
        Func<IReadOnlyList<TextEdit>, bool> apply, Action close, Action<string> copy, Action back, DocumentTab target,
        bool insertResult = false, string? copyText = null, Func<CancellationToken, Task<bool>>? validateApply = null,
        Func<bool>? canApply = null, Action? reanchorInsert = null)
    {
        HideOverlay();
        var preparation = new CancellationTokenSource();
        var status = GuideParts.Body("Preparing the comparison. Your note is unchanged.");
        AutomationProperties.SetName(status, "AI review preparation status");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Assertive);
        var copyButton = new Button { Content = "Copy result" };
        var closeButton = new Button { Content = "Close" };
        copyButton.Click += (_, _) => copy(copyText ?? proposed);
        closeButton.Click += (_, _) => close();
        var content = new ScrollViewer
        {
            Content = GuideParts.Vertical(GuideParts.Title("Preparing AI suggestion"), status),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        var actions = new ScrollViewer
        {
            Content = GuideParts.Actions(copyButton, closeButton),
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        };
        var layout = new Grid
        {
            RowDefinitions = new RowDefinitions("*,Auto"),
            [!Grid.RowSpacingProperty] = GuideParts.Space(12).ToBinding(),
            Children = { content, actions },
        };
        Grid.SetRow(actions, 1);
        var preparing = new Border
        {
            Margin = new Thickness(24),
            Padding = new Thickness(22),
            MaxWidth = 720,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            Child = layout,
            [!Border.CornerRadiusProperty] = GuideParts.Radius("Popup").ToBinding(),
            BorderThickness = new Thickness(1),
        };
        preparing.SizeChanged += (_, _) => actions.MaxHeight = Math.Max(0, (preparing.Bounds.Height - preparing.Padding.Top - preparing.Padding.Bottom) * .5);
        preparing.Bind(Border.BackgroundProperty, preparing.GetResourceObservable("Tern.Surface"));
        preparing.Bind(Border.BorderBrushProperty, preparing.GetResourceObservable("Tern.Border"));
        EventHandler<Avalonia.VisualTreeAttachmentEventArgs> detached = (_, _) => preparation.Cancel();
        preparing.DetachedFromVisualTree += detached;
        ShowOverlay(preparing);

        _ = CompleteAsync();
        async Task CompleteAsync()
        {
            try
            {
                IReadOnlyList<TextEdit> changes = await Task.Run<IReadOnlyList<TextEdit>>(() =>
                {
                    BeforeAIReviewDiff?.Invoke(preparation.Token);
                    return insertResult
                        ? new[] { TextEdit.Insert(offset, proposed) }
                        : AIEditReview.Changes(original, proposed, offset, preparation.Token);
                }, preparation.Token);
                if (preparation.IsCancellationRequested || _windowClosed || !OverlayLayer.Children.Contains(preparing)) return;
                var review = new AIEditReview(original, proposed, offset, apply, close, copy, back, insertResult, copyText,
                    validateApply, canApply, reanchorInsert, changes);
                ShowWritingReview(review, target);
            }
            catch (OperationCanceledException) when (preparation.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _shell.ReportUnexpectedError("prepare AI suggestion review", ex);
                if (!preparation.IsCancellationRequested && !_windowClosed && OverlayLayer.Children.Contains(preparing))
                    status.Text = "The review could not be prepared. Your note is unchanged. " + _shell.PlainProblem(ex);
            }
            finally
            {
                preparing.DetachedFromVisualTree -= detached;
                preparation.Dispose();
            }
        }
    }

    private async void CopyAIResult(string text)
    {
        try
        {
            if (Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        { _shell.StatusMessage = "Could not copy the AI result: " + _shell.PlainProblem(ex); }
    }

    private string WritingShortcut() => Gesture.Describe(_shell.Registry.GetGesture(CommandIds.AskAI)) is { Length: > 0 } shortcut ? shortcut : "Edit → Write with AI";

    private async Task<string> AnswerGuideQuestionAsync(string question, CancellationToken token)
    {
        if (GuideQuestionPrompt.LocalAnswer(question, cancellationToken: token) is { } local) return local;
        if (GuideQuestionPrompt.PrefersOffline(question, cancellationToken: token))
            return "Installed Tern guide · offline answer\n\n" + GuideQuestionPrompt.OfflineAnswer(_shell.Registry, question, cancellationToken: token);
        if (!GuideQuestionPrompt.CanAnswer(_shell.Registry, question, cancellationToken: token)) return GuideQuestionPrompt.ScopeMessage;
        if (_aiWorkspace.HelpSelectedConnection is not { } profile)
            return "Installed Tern guide · offline answer\n\n" + GuideQuestionPrompt.OfflineAnswer(_shell.Registry, question, cancellationToken: token);
        var plan = GuideQuestionPrompt.BuildPlan(_shell.Registry, question, profile.TextPolicy, _aiWorkspace.SendCharactersFor(profile.Id), cancellationToken: token);
        if (plan.OfferedIds.Count == 0)
            return "Installed Tern guide · offline answer\n\n" + GuideQuestionPrompt.OfflineAnswer(_shell.Registry, question, cancellationToken: token);
        try
        {
            var response = await _aiWorkspace.SendAsync(profile.Id, plan.Request, token);
            var answer = GuideQuestionPrompt.Resolve(_shell.Registry, question, plan, response, cancellationToken: token);
            return (answer.NoMatch ? "No matching installed guide was identified.\n\n" :
                answer.Matched ? "Installed Tern guide\n\n" : "The service's answer could not be checked.\n\n") + answer.Text;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { return "Provider timed out. Installed Tern guide · offline answer\n\n" + GuideQuestionPrompt.OfflineAnswer(_shell.Registry, question, cancellationToken: token); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            token.ThrowIfCancellationRequested();
            return "AI unavailable. Recovered from the installed Tern guide · offline answer\n\n" + GuideQuestionPrompt.OfflineAnswer(_shell.Registry, question, cancellationToken: token);
        }
    }
}
