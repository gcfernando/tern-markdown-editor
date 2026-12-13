using Tern.App.AI;
using Avalonia.Controls;
using Avalonia.Threading;
using Tern.App.Knowledge;
using Tern.App.Shell;
using Tern.Desktop.Services;
using Tern.Workspaces;

namespace Tern.Desktop.Views;

internal sealed partial class KnowledgeAssistantPanel
{
    private readonly ExploreTaskStore _taskStore;
    private WorkspaceSession? _taskRoot;
    private Guid _taskId = Guid.NewGuid();
    private bool _restoringTask, _evidenceNeedsRefresh, _insertionPending;
    private string? _retryStep;
    private KnowledgeReportDraft? _retainedDraft;
    private readonly Button _done = new() { Content = "Done" };
    private readonly Button _retry = new() { Content = "Retry", IsVisible = false };
    private readonly Button _refreshNotes = new() { Content = "Refresh notes", IsVisible = false };
    private readonly Button _resolveTaskConflict = new() { Content = "Choose which task to keep", IsVisible = false };
    private readonly Button _resolveUnreadableTask = new() { Content = "Resolve saved task", IsVisible = false };
    private readonly Button _manageRetainedTasks = new() { Content = "Manage kept tasks", IsVisible = false };
    private readonly MessageBar _taskBar = new();
    private readonly DispatcherTimer _checkpointDebounce = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private long _taskLoadGeneration;
    private long _checkpointRevision;
    private long _switchGeneration;
    private CancellationTokenSource? _taskLoadCancellation;
    private bool _taskLoadInProgress;
    private ExploreTaskCheckpoint? _taskLoadConflict;
    private ExploreRecoveredCheckpoint? _recoveredTaskConflict;
    private bool _recoveredTaskPrivate;
    private bool _resolvingTaskConflict;
    private bool _checkpointPreparedForClose;
    internal long CheckpointRevision => _checkpointRevision;
    internal bool ClosePreparedAt(long revision) => !_disposed && _checkpointPreparedForClose && _checkpointRevision == revision;
    internal bool HasPendingTask => !string.IsNullOrWhiteSpace(QuestionText) || _choices.Count > 0 || _conversation.Turns.Count > 0
        || _draft is not null || _retainedDraft is not null || _work is not null || _retryStep is not null || _insertionPending || _taskLoadConflict is not null;

    private void QueueCheckpoint()
    {
        if (_restoringTask || _disposed) return;
        _checkpointRevision++;
        _checkpointPreparedForClose = false;
        if (_taskLoadConflict is not null) return;
        _checkpointDebounce.Stop();
        _checkpointDebounce.Start();
    }

    private ExploreCheckpointWrite? SaveCheckpoint(bool interrupted = false)
    {
        _checkpointDebounce.Stop();
        if (_restoringTask || _taskLoadInProgress || _taskLoadConflict is not null || _taskRoot is not { } root) return null;
        if (!HasPendingTask)
        {
            if (!_taskStore.HasUnreadableCheckpoint(root.Root))
                ObserveCheckpointWrite(_taskStore.RemoveAsync(root.Root), root, _taskId);
            return null;
        }
        CaptureReportEdits();
        var write = _taskStore.SaveTracked(new ExploreTaskCheckpoint
        {
            TaskId = _taskId, WorkspaceRoot = root.Root, Question = _question.Text ?? "", Operation = _task, Stage = _stage,
            Choices = _choices.Select(choice => new ExploreNoteChoice(choice.Source, choice.Include.IsChecked == true)).ToArray(),
            AddedNotes = _addedNotes.ToArray(), Answer = _conversation.LastTurn, AnswerSources = _answerSources.ToArray(),
            Draft = _draft, RetainedDraft = _retainedDraft, ReportMaterial = _reportMaterial, ReportCoverage = _reportCoverage,
            ReportIssues = _reportIssues.ToArray(), ReportIssuesKey = _reportIssuesKey,
            CachedNotes = _cachedNotes.ToArray(), SourceStates = new(_sourceStates, WorkspacePaths.Comparer), CheckedContentKey = _checkedContent?.Key,
            CachedCoverage = _cachedCoverage,
            CheckWitness = _checkWitness,
            Output = _sharePdf.IsChecked == true ? "pdf" : _shareNote.IsChecked == true ? "note" : _sharePrint.IsChecked == true ? "print" : "email",
            EmailTemplateId = _emailTemplateId, PdfTemplateId = _pdfTemplateId, NoteTemplateId = _noteTemplateId,
            Status = _status.Text ?? "", NotFoundReason = _notFoundReason.Text ?? "", Interrupted = interrupted || _work is not null,
            RetryStep = _retryStep, InsertionPending = _insertionPending, NeedsRefresh = _evidenceNeedsRefresh,
        }, root.IsPrivate);
        ObserveCheckpointWrite(write.Completion, root, _taskId);
        return write;
    }

    private void OnCheckpointDebounceTick(object? sender, EventArgs e)
    {
        _checkpointDebounce.Stop();
        if (!_disposed) SaveCheckpoint();
    }

    private async Task<long?> KeepCheckpointAsync(WorkspaceSession root, Guid taskId, long revision, bool interrupted)
    {
        var write = SaveCheckpoint(interrupted);
        var generation = write is { } pending ? await pending.Validated : null;
        if (generation is not null || _disposed || !ReferenceEquals(_taskRoot, root) || _taskId != taskId
            || _checkpointRevision != revision) return generation;

        // A failed protected write may occupy the remaining budget itself.
        // Retry that retained snapshot before attempting to capture newer UI work.
        var retry = _taskStore.RetryRetained(root.Root, root.IsPrivate);
        if (retry is not { } retained) return null;
        ObserveCheckpointWrite(retained.Completion, root, taskId);
        try { await retained.Completion; }
        catch (Exception ex)
        {
            _shell.SetStatus("Tern could not retry the retained Explore task: " + ex.Message, StatusSeverity.Warning);
            return null;
        }
        if (_disposed || !ReferenceEquals(_taskRoot, root) || _taskId != taskId || _checkpointRevision != revision) return null;
        write = SaveCheckpoint(interrupted);
        return write is { } latest ? await latest.Validated : null;
    }

    private async void ObserveCheckpointWrite(Task write, WorkspaceSession root, Guid taskId)
    {
        string? failure = null;
        try { await write.ConfigureAwait(false); }
        catch (Exception ex) { failure = ex.Message; }
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || _taskId != taskId || !ReferenceEquals(_taskRoot, root)) return;
            _resolveUnreadableTask.IsVisible = _taskStore.HasUnreadableCheckpoint(root.Root);
            if (failure is not null)
            {
                if (!RefreshRetainedTasks(root)) return;
                _taskBar.Show(MessageTone.Warning, "Tern could not save your Explore task. It remains in memory while this window is open. " + failure);
            }
            else if (_taskStore.Problem is { } problem) _taskBar.Show(MessageTone.Warning, problem);
            else
            {
                _manageRetainedTasks.IsVisible = false;
                if (root.IsPrivate) _taskBar.Show(MessageTone.Info, "Private workspace: your unfinished task is kept while Tern is open. Closing Tern will remove it.");
            }
        }, DispatcherPriority.Background);
    }

    private async void SwitchTask()
    {
        var next = Scope;
        var previous = _taskRoot;
        if (ReferenceEquals(next, previous)) return;
        RevokeTaskConsent();
        if (_operationUsesAI) _work?.Cancel();
        var attempt = ++_switchGeneration;
        if (_taskLoadConflict is not null)
        {
            SetScope(previous);
            _taskBar.Show(MessageTone.Warning, "Choose which Explore task to keep before switching folders. Both are still available.");
            return;
        }
        var carryUnscopedQuestion = previous is null && next is not null && HasPendingTask;
        var unscopedQuestion = _question.Text;
        var unscopedOperation = _task;
        var unscopedStarter = _starterPrefix;
        var unscopedVagueCheck = _vagueChecked;
        if (previous is not null && _taskLoadInProgress && HasPendingTask)
        {
            SetScope(previous);
            _taskBar.Show(MessageTone.Warning, "Wait for the saved task to finish opening before switching folders. Your current wording is still here.");
            return;
        }
        if (previous is not null && !_taskLoadInProgress && HasPendingTask)
        {
            SetScope(previous);
            var previousTaskId = _taskId;
            var revision = _checkpointRevision;
            var checkpointGeneration = await KeepCheckpointAsync(previous, previousTaskId, revision, interrupted: _work is not null);
            if (_disposed || attempt != _switchGeneration || !ReferenceEquals(_taskRoot, previous) || _taskId != previousTaskId) return;
            if (revision != _checkpointRevision)
            {
                _taskBar.Show(MessageTone.Warning, "Your task changed while it was being kept. Select the other folder again when you are ready.");
                return;
            }
            if (checkpointGeneration is null || !_taskStore.IsCurrent(previous.Root, checkpointGeneration.Value))
            {
                ShowCheckpointBlocked(previous);
                return;
            }
            if (next is not null && !_shell.OpenWorkspaces.Contains(next))
            {
                _taskBar.Show(MessageTone.Warning, "That folder is no longer open. Your current task is kept.");
                return;
            }
            SetScope(next);
        }
        else if (!_taskLoadInProgress) SaveCheckpoint(interrupted: _work is not null);
        _taskLoadCancellation?.Cancel();
        _taskLoadCancellation?.Dispose();
        _taskLoadInProgress = false;
        var cancellation = new CancellationTokenSource();
        _taskLoadCancellation = cancellation;
        var generation = ++_taskLoadGeneration;
        _restoringTask = true;
        WorkspaceSession? root;
        try
        {
            StartConversation();
            root = _taskRoot = Scope;
            _taskId = Guid.NewGuid(); _retryStep = null; _retainedDraft = null; _insertionPending = false; _evidenceNeedsRefresh = false;
            _resolveUnreadableTask.IsVisible = false;
            _manageRetainedTasks.IsVisible = false;
            if (carryUnscopedQuestion)
            {
                _refreshing = true;
                _question.Text = unscopedQuestion;
                _refreshing = false;
                _task = unscopedOperation; _starterPrefix = unscopedStarter; _vagueChecked = unscopedVagueCheck;
            }
            _taskBar.Clear();
        }
        finally { _restoringTask = false; RefreshAvailability(); }
        if (root is null) return;
        var taskId = _taskId;
        var taskGeneration = _generation;

        ExploreTaskCheckpoint? saved;
        _taskLoadInProgress = true;
        RefreshAvailability();
        try { saved = await _taskStore.LoadAsync(root.Root, root.IsPrivate, cancellation.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!_disposed && generation == _taskLoadGeneration)
                _taskBar.Show(MessageTone.Warning, "Tern could not reopen the saved Explore task. Start a new question. " + ex.Message);
            return;
        }
        finally
        {
            if (generation == _taskLoadGeneration)
            {
                _taskLoadInProgress = false;
                if (!_disposed) RefreshAvailability();
            }
        }
        if (_disposed || cancellation.IsCancellationRequested || generation != _taskLoadGeneration
            || _taskId != taskId || !ReferenceEquals(_taskRoot, root) || !ReferenceEquals(Scope, root)) return;
        var changedWhileLoading = _generation != taskGeneration;
        if (saved is null)
        {
            if (carryUnscopedQuestion || changedWhileLoading) QueueCheckpoint();
            _resolveUnreadableTask.IsVisible = _taskStore.HasUnreadableCheckpoint(root.Root);
            if (_taskStore.ProblemFor(root.Root) is { } problem) _taskBar.Show(MessageTone.Warning, problem);
            else if (root.IsPrivate) _taskBar.Show(MessageTone.Info, "Private workspace: your unfinished task is kept while Tern is open. Closing Tern will remove it.");
            return;
        }

        if (carryUnscopedQuestion || changedWhileLoading)
        {
            _taskLoadConflict = saved;
            _resolveTaskConflict.IsVisible = true;
            _taskBar.Show(MessageTone.Warning, "This folder already has an unfinished Explore task. Choose which task to keep; neither has been discarded.");
            RefreshAvailability();
            await ResolveTaskConflictAsync();
            return;
        }
        RestoreTask(root, saved);
    }

    private async Task ResolveUnreadableTaskAsync()
    {
        if (_taskRoot is not { } root || !_taskStore.HasUnreadableCheckpoint(root.Root)
            || TopLevel.GetTopLevel(this) is not Window owner) return;
        var taskId = _taskId;
        var revision = _checkpointRevision;
        var privateWorkspace = _taskStore.IsPrivateRoot(root.Root, root.IsPrivate);
        _resolveUnreadableTask.IsEnabled = false;
        try
        {
            var stamp = await _taskStore.UnreadableStampAsync(root.Root);
            if (_disposed || !ReferenceEquals(root, _taskRoot) || taskId != _taskId) return;
            var choice = await PromptWindow.AskAsync(owner, "Resolve saved Explore task",
                privateWorkspace
                    ? "The older saved task could not be opened safely. Try opening it again, or permanently delete it to finish private cleanup. Your source notes and current question are not deleted."
                    : "The older saved task could not be opened safely. Try opening it again, or set it aside to keep its bytes in Tern's data folder and allow a new checkpoint. Setting it aside does not repair it.",
                ["Retry opening", privateWorkspace ? "Delete older saved copy" : "Set aside older copy", "Keep older copy"],
                defaultIndex: 2, cancelIndex: 2, destructiveIndex: privateWorkspace ? 1 : -1);
            if (choice == 2 || _disposed || !ReferenceEquals(root, _taskRoot) || taskId != _taskId) return;
            if (revision != _checkpointRevision)
            {
                _taskBar.Show(MessageTone.Warning, "Your task changed while deciding. Both copies were kept; review the choice again.");
                return;
            }
            if (choice == 0)
            {
                var recovered = await _taskStore.InspectUnreadableAsync(root.Root);
                if (_disposed || !ReferenceEquals(root, _taskRoot) || taskId != _taskId) return;
                if (recovered.Checkpoint is { } saved && HasPendingTask)
                {
                    _taskLoadConflict = saved;
                    _recoveredTaskConflict = recovered;
                    _recoveredTaskPrivate = privateWorkspace;
                    _resolveTaskConflict.IsVisible = true;
                    _resolveUnreadableTask.IsVisible = false;
                    _taskBar.Show(MessageTone.Warning, "The older task opened, and your current question is different. Choose which task to keep.");
                    RefreshAvailability();
                    await ResolveTaskConflictAsync();
                    return;
                }
                var inspectedRevision = _checkpointRevision;
                await _taskStore.AcceptRecoveredAsync(root.Root, privateWorkspace, recovered.Stamp);
                if (_disposed || !ReferenceEquals(root, _taskRoot) || taskId != _taskId) return;
                _resolveUnreadableTask.IsVisible = false;
                if (recovered.Checkpoint is { } reopened)
                {
                    if (inspectedRevision != _checkpointRevision)
                    {
                        _taskLoadConflict = reopened;
                        _recoveredTaskConflict = null;
                        _resolveTaskConflict.IsVisible = true;
                        _taskBar.Show(MessageTone.Warning, "Your task changed while the older copy was opening. Choose which task to keep.");
                        RefreshAvailability();
                        await ResolveTaskConflictAsync();
                        return;
                    }
                    RestoreTask(root, reopened);
                    if (privateWorkspace) QueueCheckpoint();
                }
                else if (HasPendingTask) SaveCheckpoint(interrupted: _work is not null);
                else _taskBar.Show(MessageTone.Info, "No older saved task remains at this location.");
                return;
            }
            var backup = await _taskStore.ResolveUnreadableAsync(root.Root, privateWorkspace, stamp);
            if (_disposed || !ReferenceEquals(root, _taskRoot) || taskId != _taskId) return;
            _resolveUnreadableTask.IsVisible = false;
            _taskBar.Show(MessageTone.Info, backup is not null
                ? "The older copy was set aside at " + backup + ". Your current task can now be saved."
                : privateWorkspace ? "The older saved copy was removed. Your current private task remains in memory."
                : "No older saved copy remained at its previous location. Your current task can now be saved.");
            if (HasPendingTask) SaveCheckpoint(interrupted: _work is not null);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
            or ObjectDisposedException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
        {
            if (!_disposed && ReferenceEquals(root, _taskRoot))
                _taskBar.Show(MessageTone.Warning, "The older saved task was not changed. " + ex.Message);
        }
        finally { if (!_disposed) _resolveUnreadableTask.IsEnabled = true; }
    }

    private void RestoreTask(WorkspaceSession root, ExploreTaskCheckpoint saved)
    {
        RevokeTaskConsent();
        if (_operationUsesAI) _work?.Cancel();
        _restoringTask = true;
        try
        {
            _taskId = saved.TaskId; _task = saved.Operation; _retryStep = saved.RetryStep;
            _insertionPending = saved.InsertionPending; _evidenceNeedsRefresh = saved.NeedsRefresh;
            _refreshing = true;
            _question.Text = saved.Question;
            _conversation.RestoreCurrent(root.Root, saved.Answer);
            _answerSources = saved.AnswerSources;
            foreach (var choice in saved.Choices)
            {
                var (row, include) = NoteRow(root, choice.Source, choice.Included);
                _choices.Add((choice.Source, include)); _noteRows.Children.Add(row);
                _userChoices[choice.Source.Path] = choice.Included;
            }
            _addedNotes.AddRange(saved.AddedNotes);
            _chooseTitle.Text = $"{_choices.Count} notes in this task"; _reviewQuestion.Text = saved.Question;
            if (saved.Answer is { } turn) RenderAnswer(root, turn.Answer);
            _draft = saved.Draft; _retainedDraft = saved.RetainedDraft; _draftTurn = saved.Draft is null ? null : _conversation.LastTurn;
            _reportMaterial = saved.ReportMaterial; _reportCoverage = saved.ReportCoverage;
            _cachedNotes = saved.CachedNotes; _cachedCoverage = saved.CachedCoverage; _sourceStates = new(saved.SourceStates, WorkspacePaths.Comparer);
            _contentSourceKey = KnowledgeCheckedContent.SourceKey(_answerSources, _cachedNotes); _checkWitness = saved.CheckWitness;
            if (_draft is not null) LoadReport(_draft);
            _reportIssues = saved.ReportIssues; _reportIssuesKey = saved.ReportIssuesKey;
            _emailTemplateId = saved.EmailTemplateId; _pdfTemplateId = saved.PdfTemplateId; _noteTemplateId = saved.NoteTemplateId;
            _shareCopy.IsChecked = saved.Output == "email"; _sharePdf.IsChecked = saved.Output == "pdf";
            _shareNote.IsChecked = saved.Output == "note"; _sharePrint.IsChecked = saved.Output == "print";
            RefreshTemplateControls();
            _notFoundReason.Text = saved.NotFoundReason;
            _refreshing = false;
            ShowStage(saved.Stage); RefreshPrepared();
            ShowReportIssues();
            _status.Text = saved.Interrupted ? "This step was interrupted. Your task is kept. Press Retry when you are ready."
                : saved.InsertionPending ? "Your report is kept. Review Add to my note again before inserting it."
                : "Your unfinished task is restored. Nothing has been sent to AI.";
            if (saved.Interrupted && _retryStep is null) _retryStep = saved.Stage switch { ChooseStage => "answer", ReportStage => "finish", AnswerStage => "share", _ => "find" };
            if (_draft is not null && WitnessMatches(_draft.Report) && _reportIssues.Length == 0)
            {
                var restoredTask = _taskId;
                Dispatcher.UIThread.Post(async () =>
                {
                    if (!_disposed && _taskId == restoredTask && _work is null) await RunAsync(RestoreCheckedContentAsync);
                }, DispatcherPriority.Background);
            }
        }
        finally { _refreshing = false; _restoringTask = false; RefreshAvailability(); }
        _ = InspectRestoredEvidenceAsync();
    }

    private async Task ResolveTaskConflictAsync()
    {
        if (_resolvingTaskConflict || _taskLoadConflict is not { } saved || _taskRoot is not { } root) return;
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            _taskBar.Show(MessageTone.Warning, "Choose which Explore task to keep before continuing.");
            return;
        }
        _resolvingTaskConflict = true;
        _resolveTaskConflict.IsEnabled = false;
        var revision = _checkpointRevision;
        var recoveredConflict = _recoveredTaskConflict is not null;
        try
        {
            var choice = await PromptWindow.AskAsync(owner, "Choose an Explore task",
                "This folder already has a saved task, and your current question is different. Keeping one will replace the other. Decide later keeps both for now.",
                ["Keep current question", "Open saved task", "Decide later"], defaultIndex: 2, cancelIndex: 2, destructiveIndex: 0);
            if (_disposed || !ReferenceEquals(_taskRoot, root) || !ReferenceEquals(_taskLoadConflict, saved)) return;
            if (choice != 2 && revision != _checkpointRevision)
            {
                _taskBar.Show(MessageTone.Warning, "Your task changed while deciding. Both tasks were kept; review the choice again.");
                return;
            }
            if (choice != 2 && _recoveredTaskConflict is { } recovered)
            {
                try { await _taskStore.AcceptRecoveredAsync(root.Root, _recoveredTaskPrivate, recovered.Stamp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or ObjectDisposedException)
                {
                    _taskBar.Show(MessageTone.Warning, "The older saved task was not changed. " + ex.Message);
                    return;
                }
                _recoveredTaskConflict = null;
                if (_disposed || !ReferenceEquals(_taskRoot, root) || !ReferenceEquals(_taskLoadConflict, saved)) return;
                if (revision != _checkpointRevision)
                {
                    _taskBar.Show(MessageTone.Warning, "Your task changed while deciding. Both tasks were kept; review the choice again.");
                    return;
                }
            }
            if (choice == 0)
            {
                _taskLoadConflict = null;
                _resolveTaskConflict.IsVisible = false;
                _taskBar.Clear();
                RefreshAvailability();
                QueueCheckpoint();
            }
            else if (choice == 1)
            {
                _taskLoadConflict = null;
                _resolveTaskConflict.IsVisible = false;
                _taskBar.Clear();
                RestoreTask(root, saved);
                if (recoveredConflict || _taskStore.IsPrivateRoot(root.Root, root.IsPrivate)) QueueCheckpoint();
            }
        }
        finally { _resolvingTaskConflict = false; _resolveTaskConflict.IsEnabled = true; }
    }

    private void SetScope(WorkspaceSession? root)
    {
        _refreshing = true;
        _scope.SelectedItem = root is not null && _shell.OpenWorkspaces.Contains(root) ? root : null;
        _refreshing = false;
    }

    private bool RefreshRetainedTasks(WorkspaceSession root)
    {
        // A pending dispatcher callback can outlive the shell and its task store.
        try { _manageRetainedTasks.IsVisible = _taskStore.OtherRetainedTasks(root.Root).Count > 0; }
        catch (ObjectDisposedException) { return false; }
        return true;
    }

    private void ShowCheckpointBlocked(WorkspaceSession root)
    {
        var problem = _taskStore.ProblemFor(root.Root)
            ?? "Tern could not safely keep the current Explore task.";
        if (!RefreshRetainedTasks(root)) return;
        _taskBar.Show(MessageTone.Warning, problem + " Stay here to keep your wording, or choose Done to discard this task.");
        _shell.SetStatus(problem + " The workspace remains open.", StatusSeverity.Warning);
    }

    private async Task ManageRetainedTasksAsync()
    {
        if (_taskRoot is not { } root || TopLevel.GetTopLevel(this) is not Window owner) return;
        var window = new ExploreRetainedTasksWindow(_taskStore, root.Root, () => !_disposed && ReferenceEquals(root, _taskRoot));
        await window.ShowDialog(owner);
        if (_disposed || !ReferenceEquals(root, _taskRoot)) return;
        if (!RefreshRetainedTasks(root)) return;
        if (window.Changed && HasPendingTask) SaveCheckpoint(interrupted: _work is not null);
    }

    private async Task<bool> BeforeWorkspaceClosingAsync(WorkspaceSession workspace)
    {
        if (_disposed || !ReferenceEquals(_taskRoot, workspace) || !HasPendingTask) return true;
        if (_taskLoadConflict is not null)
        {
            const string message = "Choose which Explore task to keep before closing this workspace.";
            _taskBar.Show(MessageTone.Warning, message);
            _shell.SetStatus(message, StatusSeverity.Warning);
            return false;
        }
        if (_taskLoadInProgress)
        {
            const string message = "Wait for the saved Explore task to finish opening before closing this workspace.";
            _taskBar.Show(MessageTone.Warning, message);
            _shell.SetStatus(message, StatusSeverity.Warning);
            return false;
        }
        var taskId = _taskId;
        var revision = _checkpointRevision;
        var generation = await KeepCheckpointAsync(workspace, taskId, revision, interrupted: _work is not null);
        if (_disposed || !ReferenceEquals(_taskRoot, workspace) || _taskId != taskId || revision != _checkpointRevision)
        {
            _shell.SetStatus("The Explore task changed while the workspace was closing. Review it and try again.", StatusSeverity.Warning);
            return false;
        }
        if (generation is not null && _taskStore.IsCurrent(workspace.Root, generation.Value)) return true;
        ShowCheckpointBlocked(workspace);
        return false;
    }

    private void DoneTask()
    {
        if (_work is not null || _taskLoadConflict is not null) return;
        var root = _taskRoot;
        _restoringTask = true;
        try
        {
            _taskId = Guid.NewGuid(); _retryStep = null; _retainedDraft = null; _insertionPending = false; _evidenceNeedsRefresh = false; StartConversation();
            if (_taskStore.Problem is { } problem) _taskBar.Show(MessageTone.Warning, problem); else _taskBar.Clear();
        }
        finally { _restoringTask = false; RefreshAvailability(); }
        if (root is not null) ObserveCheckpointWrite(_taskStore.RemoveAsync(root.Root), root, _taskId);
    }

    internal async Task<bool> FlushPendingAsync()
    {
        if (_taskLoadConflict is not null)
        {
            const string message = "Choose which Explore task to keep before closing this window.";
            _taskBar.Show(MessageTone.Warning, message);
            _shell.SetStatus(message, StatusSeverity.Warning);
            return false;
        }
        if (_taskRoot is null && HasPendingTask)
        {
            const string message = "Open a folder to keep your Explore question, or choose Done to discard it before closing.";
            _taskBar.Show(MessageTone.Warning, message);
            _shell.SetStatus(message, StatusSeverity.Warning);
            return false;
        }
        if (_taskLoadInProgress && HasPendingTask)
        {
            const string message = "Wait for the saved Explore task to finish opening before closing this window.";
            _taskBar.Show(MessageTone.Warning, message);
            _shell.SetStatus(message, StatusSeverity.Warning);
            return false;
        }
        _checkpointDebounce.Stop();
        _taskLoadCancellation?.Cancel();
        var interrupted = _work is not null;
        _work?.Cancel();
        while (true)
        {
            var revision = _checkpointRevision;
            var taskId = _taskId;
            var root = _taskRoot;
            if (!_taskLoadInProgress && !_checkpointPreparedForClose)
            {
                if (root is not null && HasPendingTask)
                {
                    var generation = await KeepCheckpointAsync(root, taskId, revision, interrupted);
                    if (revision == _checkpointRevision && taskId == _taskId && ReferenceEquals(root, _taskRoot)
                        && (generation is null || !_taskStore.IsCurrent(root.Root, generation.Value)))
                    {
                        ShowCheckpointBlocked(root);
                        return false;
                    }
                }
                else SaveCheckpoint(interrupted);
            }
            if (!await _taskStore.FlushPendingAsync())
            {
                _shell.SetStatus(_taskStore.Problem ?? "Tern could not finish saving the Explore task.", StatusSeverity.Warning);
                return false;
            }
            if (revision == _checkpointRevision && taskId == _taskId && ReferenceEquals(root, _taskRoot))
            {
                _checkpointPreparedForClose = true;
                return true;
            }
            _checkpointPreparedForClose = false;
            interrupted |= _work is not null;
            _work?.Cancel();
        }
    }

    private async Task RetryTaskAsync()
    {
        switch (_retryStep)
        {
            case "find": await RunAsync(FindAsync); break;
            case "answer": ShowStage(ChooseStage); RefreshPrepared(); await RunAsync(SendAsync); break;
            case "share": await RunAsync(ShareAsync); break;
            case "finish": ShowStage(ReportStage); await RunAsync(FinishReportAsync); break;
            case "revise": ShowStage(ReportStage); await RunAsync(CorrectReportAsync); break;
        }
    }

    private async Task RefreshTaskNotesAsync(CancellationToken token)
    {
        CaptureReportEdits();
        var retained = _draft ?? _retainedDraft;
        _retainedDraft = retained;
        _evidenceNeedsRefresh = false;
        await FindAsync(token);
        _retainedDraft = retained;
        if (retained is not null) _taskBar.Show(MessageTone.Info, "Your report wording is kept. Get a fresh answer, then create the report to check it against the refreshed notes.");
    }

    private async Task InspectRestoredEvidenceAsync()
    {
        try { await ValidateTaskEvidenceAsync(CancellationToken.None); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException) { }
    }

    private async Task ValidateTaskEvidenceAsync(CancellationToken token)
    {
        if (_taskRoot is not { } root || !ScopeCurrent(root)) throw new InvalidOperationException(AIConfig.Message("err.knowledgeAssistantPanel.reopenThisTaskSFolderBeforeContinuing"));
        if (_evidenceNeedsRefresh) throw new InvalidOperationException(AIConfig.Message("err.knowledgeAssistantPanel.yourNotesChangedPressRefreshNotesBeforeUsingThisTask"));
        var id = _taskId; var generation = _generation;
        var sources = _answerSources.Count > 0 ? _answerSources : _choices.Where(choice => choice.Include.IsChecked == true).Select(choice => choice.Source).ToArray();
        try
        {
            var observed = CaptureSourceStates(root, sources);
            var same = _sourceStates.Count > 0 && SameSourceStates(_sourceStates, observed);
            var newSession = _sourceStates.Count == observed.Count && observed.Count > 0
                && observed.All(item => _sourceStates.TryGetValue(item.Key, out var saved) && saved.SessionId != item.Value.SessionId);
            if (_sourceStates.Count > 0 && !same && !newSession) throw new InvalidOperationException(AIConfig.Message("err.knowledgeAssistantPanel.yourSourceNotesChangedRefreshYourNotes"));
            // Strong Windows change time + file identity and overlay revision allow reuse without
            // rereading content. Other filesystems retain the original full digest check.
            if (!same || observed.Values.Any(state => state.Disk is null))
            {
                FullDigestChecks++;
                await _retrieval.ValidateAsync(root, sources, Limits, token);
                var after = CaptureSourceStates(root, sources);
                if (!SameSourceStates(observed, after)) throw new InvalidOperationException(AIConfig.Message("err.knowledgeAssistantPanel.yourSourceNotesChangedWhileBeingCheckedRefreshYourNotes"));
                _sourceStates = after;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!_disposed && id == _taskId && generation == _generation)
            {
                _evidenceNeedsRefresh = true; _reportReviewed.IsChecked = false; InvalidateCheckedContent();
                _taskBar.Show(MessageTone.Warning, "Your notes changed or are unavailable. Your wording is kept. Press Refresh notes before using this task.");
                RefreshAvailability(); QueueCheckpoint();
            }
            throw;
        }
        token.ThrowIfCancellationRequested();
        if (_disposed || id != _taskId || generation != _generation || !ScopeCurrent(root)) throw new OperationCanceledException("The Explore task changed.", token);
    }

    internal void MarkInsertionComplete() { _insertionPending = false; QueueCheckpoint(); }
}
