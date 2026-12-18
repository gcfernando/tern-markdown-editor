using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Tern.Desktop.Services;
using Tern.Workspaces;

namespace Tern.Desktop.Views;

internal sealed class ExploreRetainedTasksWindow : Window
{
    private readonly ExploreTaskStore _store;
    private readonly string _currentRoot;
    private readonly Func<bool> _ownerIsCurrent;
    private readonly ListBox _tasks = new();
    private readonly TextBlock _status = GuideParts.Body("");
    private readonly Button _retry = new() { Content = "Retry saving" };
    private readonly Button _discard = new() { Content = "Discard task…", Classes = { "danger" } };
    private bool _busy;
    private bool _closed;

    internal bool Changed { get; private set; }

    internal ExploreRetainedTasksWindow(ExploreTaskStore store, string currentRoot, Func<bool> ownerIsCurrent)
    {
        _store = store;
        _currentRoot = currentRoot;
        _ownerIsCurrent = ownerIsCurrent;
        DialogParts.Setup(this, "Manage kept Explore tasks", 700, 560, DialogGuidance.Confirmation, sizeFamily: DialogSizeFamily.RetainedTasks);
        AutomationProperties.SetName(_tasks, "Earlier Explore tasks kept in memory");
        AutomationProperties.SetName(_status, "Kept Explore task status");
        AutomationProperties.SetName(_retry, "Retry saving earlier Explore task");
        AutomationProperties.SetName(_discard, "Discard earlier Explore task");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _tasks.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<ExploreRetainedTask>((task, _) =>
            task is null ? new TextBlock() : GuideParts.Vertical(
                new TextBlock { Text = task.Root, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                GuideParts.Caption(task.IsPrivate ? "Private task · kept only in memory" : "Task not safely saved"),
                GuideParts.Body(string.IsNullOrWhiteSpace(task.Question) ? "Unfinished task" : task.Question)));
        _tasks.SelectionChanged += (_, _) => UpdateActions();
        _retry.Click += async (_, _) => await RetryAsync();
        _discard.Click += async (_, _) => await DiscardAsync();
        var close = new Button { Content = "Close", IsCancel = true };
        close.Click += (_, _) => Close();
        var scrollHint = GuideParts.Caption("Scroll to reach the task actions.");
        var header = GuideParts.Vertical(GuideParts.Title("Manage kept tasks"),
            GuideParts.Body("Your current task stays open. Choose an earlier task to retry saving, or explicitly discard it to make room. Tasks currently being saved are not listed."),
            scrollHint);
        var frame = GuideParts.Frame(header, _tasks, GuideParts.Vertical(_status, GuideParts.Actions(close, close, _retry, _discard)));
        var wholeTask = new ScrollViewer { Content = frame, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Content = wholeTask;
        void UpdateLayoutMode()
        {
            var compact = ClientSize.Height < GuideParts.Scaled(400) || ClientSize.Width < GuideParts.Scaled(360);
            scrollHint.IsVisible = compact;
            _tasks.MaxHeight = compact ? GuideParts.Scaled(240) : double.PositiveInfinity;
            wholeTask.VerticalScrollBarVisibility = compact ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        }
        SizeChanged += (_, _) => UpdateLayoutMode();
        UpdateLayoutMode();
        Closed += (_, _) => { _closed = true; _tasks.ItemsSource = null; };
        Refresh();
    }

    private void Refresh()
    {
        var previous = (_tasks.SelectedItem as ExploreRetainedTask)?.Root;
        if (_closed) return;
        if (!_ownerIsCurrent())
        {
            _tasks.ItemsSource = null;
            _status.Text = "The current task changed. Close this window and review it again.";
            UpdateActions();
            return;
        }
        IReadOnlyList<ExploreRetainedTask> tasks;
        try { tasks = _store.OtherRetainedTasks(_currentRoot); }
        catch (ObjectDisposedException)
        {
            _tasks.ItemsSource = null;
            _status.Text = "The Explore session has closed. No task was changed here.";
            UpdateActions();
            return;
        }
        _tasks.ItemsSource = tasks;
        _tasks.SelectedItem = tasks.FirstOrDefault(task => WorkspacePaths.Comparer.Equals(task.Root, previous));
        if (tasks.Count == 0) _status.Text = "No earlier tasks are available to manage now.";
        UpdateActions();
    }

    private void UpdateActions()
    {
        var selected = _tasks.SelectedItem as ExploreRetainedTask;
        _retry.IsEnabled = !_busy && selected?.CanRetry == true;
        _discard.IsEnabled = !_busy && selected is not null;
        _tasks.IsEnabled = !_busy;
    }

    private async Task RetryAsync()
    {
        if (_busy || !_ownerIsCurrent() || _tasks.SelectedItem is not ExploreRetainedTask task) return;
        _busy = true; UpdateActions();
        try
        {
            var retry = _store.RetryRetained(task);
            var generation = await retry.Validated;
            await retry.Completion;
            if (generation is null || !_store.IsPublishedAndReleased(task.Root, generation.Value))
                throw new InvalidOperationException("The task changed before its save finished. Review the list again.");
            Changed = true;
            if (!_closed) { Refresh(); _status.Text = "The task was safely saved and released from memory."; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!_closed) { Refresh(); _status.Text = "The task was not safely saved. It remains available. " + ex.Message; }
        }
        finally { if (!_closed) { _busy = false; UpdateActions(); } }
    }

    private async Task DiscardAsync()
    {
        if (_busy || !_ownerIsCurrent() || _tasks.SelectedItem is not ExploreRetainedTask task) return;
        _busy = true; UpdateActions();
        try
        {
            var choice = await PromptWindow.AskAsync(this, "Discard this earlier Explore task?",
                "Permanently discard the unfinished question, choices and draft for:\n\n" + task.Root
                + "\n\nTern will also remove its older saved copy if it can be checked safely. Your source notes and saved outputs are not removed.",
                ["Discard task", "Keep task"], defaultIndex: 1, cancelIndex: 1, destructiveIndex: 0);
            if (choice != 0 || _closed || !_ownerIsCurrent()) return;
            var removal = _store.DiscardRetainedAsync(task);
            Changed = true;
            try
            {
                await removal;
                if (!_closed) { Refresh(); _status.Text = "The earlier task was discarded."; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                if (!_closed) { Refresh(); _status.Text = "The in-memory task was discarded, but an older saved copy may remain. " + ex.Message; }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!_closed) { Refresh(); _status.Text = "No task was discarded. " + ex.Message; }
        }
        finally { if (!_closed) { _busy = false; UpdateActions(); } }
    }
}
