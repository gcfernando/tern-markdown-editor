using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Tern.App.Shell;
using Tern.Domain.Merging;
using Tern.Desktop.Services;
using Tern.Desktop.Themes;
using Tern.Workspaces;

namespace Tern.Desktop.Views;

/// <summary>Read-only Git commits and their file contents, separate from Tern's local saved-text history.</summary>
public sealed class GitHistoryWindow : Window, IAsyncDisposable
{
    private enum ViewMode { Changes, Current }

    private readonly string _path;
    private readonly string _current;
    private readonly string _currentLabel;
    private readonly CancellationTokenSource _lifetime = new();
    private Task? _disposal;
    private Task _refreshWork = Task.CompletedTask;
    private readonly ObservableCollection<GitHistoryEntry> _entries = [];
    private readonly ListBox _list = new() { Name = "GitCommitList" };
    private readonly ComboBox _compactList = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _status = GuideParts.Body("Loading Git history…");
    private readonly Border _statusBar;
    private readonly Button _older = new() { Content = "Load older commits", IsVisible = false };
    private readonly TextBox _search = new() { PlaceholderText = "Search messages, authors or IDs…" };
    private readonly ComboBox _authors = new() { MinWidth = 130 };
    private readonly Button _openVersion = new() { Content = "Open read-only", IsEnabled = false };
    private readonly Button _modeChanges = new() { Content = "Changes in this version", Name = "GitModeChanges", IsEnabled = false };
    private readonly Button _modeCurrent = new() { Content = "Compare with current file", Name = "GitModeCurrent", IsEnabled = false };
    private readonly TextBlock _detailTitle = GuideParts.Title("Choose a version");
    private readonly TextBlock _detailMeta = GuideParts.Caption("");
    private readonly ContentControl _detailStats = new();
    private readonly TextBlock _subtitle = GuideParts.Caption("");
    private string? _selectedText;
    private string? _selectedOlder;
    private string _previousLabel = "";
    private bool _olderKnown;
    private ViewMode _mode = ViewMode.Changes;
    private readonly List<GitHistoryEntry> _all = [];
    private const string AllAuthors = "All authors";
    private readonly DiffView _diff;
    private CancellationTokenSource? _revisionCancellation;
    private GitHistoryCursor? _next;
    private string? _root;
    private bool _syncing;
    private bool _loading;
    private bool _closed;
    private int _revisionGeneration;

    internal Func<string, GitHistoryCursor?, CancellationToken, Task<GitHistoryPage>> HistoryReader { get; set; }
        = GitAwareness.ReadHistoryAsync;
    internal Func<string, GitHistoryEntry, CancellationToken, Task<string>> RevisionReader { get; set; }
        = GitAwareness.ReadRevisionTextAsync;
    internal string? StartHint { get; init; }
    internal Func<string, CancellationToken, Task<string>> HeadReader { get; set; } = GitAwareness.ReadHeadTextAsync;
    private readonly GitHistoryEntry _working;
    private bool _loaded;
    private readonly Avalonia.Threading.DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _refreshing;
    internal Task HistoryWork { get; private set; } = Task.CompletedTask;
    internal Task RevisionWork { get; private set; } = Task.CompletedTask;

    public GitHistoryWindow(string path, string current, string currentLabel)
    {
        _path = path;
        _working = new GitHistoryEntry(new string('0', 40), DateTimeOffset.Now, "You", "Your changes now", path, "Working", true);
        _current = current;
        _currentLabel = currentLabel;
        DialogParts.Setup(this, "Git history and changes — " + Path.GetFileName(path), 1100, 720,         DialogGuidance.History, sizeFamily: DialogSizeFamily.GitHistory);
        CanMaximize = true; CanMinimize = false;
        _statusBar = GitUi.StatusBar(_status);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(_status, "Git history status");
        AutomationProperties.SetName(_list, "Git commits");
        AutomationProperties.SetName(_compactList, "Git commits");
        AutomationProperties.SetName(_older, "Load older Git commits");
        _list.ItemsSource = _entries;
        _compactList.ItemsSource = _entries;
        _list.ItemTemplate = new FuncDataTemplate<GitHistoryEntry>((entry, _) =>
            entry is null ? new TextBlock() : CommitCard(entry));
        _compactList.ItemTemplate = new FuncDataTemplate<GitHistoryEntry>((entry, _) =>
            new TextBlock { Text = entry is null ? "Choose a commit" : CommitSummary(entry), TextTrimming = TextTrimming.CharacterEllipsis });
        _list.SelectionChanged += (_, _) => Select(_list.SelectedItem as GitHistoryEntry);
        _compactList.SelectionChanged += (_, _) => Select(_compactList.SelectedItem as GitHistoryEntry);
        _older.Click += (_, _) => StartPage(_next);
        AutomationProperties.SetName(_search, "Search Git commits");
        AutomationProperties.SetName(_authors, "Filter by author");
        _authors.ItemsSource = new[] { AllAuthors };
        _authors.SelectedIndex = 0;
        _search.TextChanged += (_, _) => ApplyFilter();
        _authors.SelectionChanged += (_, _) => ApplyFilter();
        ToolTip.SetTip(_modeChanges, "Show exactly what this commit changed compared with the version before it.");
        ToolTip.SetTip(_modeCurrent, "Show how this old version differs from the file you have open now.");
        ToolTip.SetTip(_openVersion, "Read the selected version in its own window. Nothing is written.");
        AutomationProperties.SetHelpText(_openVersion, "Read the selected commit's version of the file in its own window. Nothing is written.");
        _modeChanges.Click += (_, _) => SetMode(ViewMode.Changes);
        _modeCurrent.Click += (_, _) => SetMode(ViewMode.Current);
        _openVersion.Click += async (_, _) =>
        {
            if (_list.SelectedItem is not GitHistoryEntry chosen || _selectedText is null) return;
            await new GitVersionWindow(Path.GetFileName(_path), $"Git {chosen.CommitId[..8]} · {chosen.AuthoredAt.ToLocalTime():g} · {chosen.Author}", _selectedText).ShowDialog(this);
        };
        MarkModes();

        _diff = new DiffView("Selected Git version", currentLabel);
        _diff.Show(null, _current, "Select a Git commit to see what changed.");

        var filters = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), [!Grid.ColumnSpacingProperty] = GuideParts.Space(8).ToBinding() };
        filters.Children.Add(_search);
        Grid.SetColumn(_authors, 1);
        filters.Children.Add(_authors);
        var source = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), [!Grid.RowSpacingProperty] = GuideParts.Space(8).ToBinding() };
        source.Children.Add(filters);
        var listHost = new Grid { Children = { _list, _compactList } };
        _compactList.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRow(listHost, 1);
        source.Children.Add(listHost);

        var modes = new WrapPanel { Orientation = Orientation.Horizontal, Children = { _modeChanges, _modeCurrent } };
        foreach (var chip in modes.Children.OfType<Button>()) { chip.CornerRadius = new CornerRadius(16); chip.Padding = new Thickness(14, 6); chip.Margin = new Thickness(0, 0, 8, 4); }
        var meta = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _detailMeta, _detailStats } };
        var openRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _openVersion } };
        _openVersion.Classes.Add("dialog-action");
        var detail = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), [!Grid.RowSpacingProperty] = GuideParts.Space(8).ToBinding() };
        detail.Children.Add(GuideParts.Vertical(_detailTitle, meta));
        Grid.SetRow(modes, 1);
        detail.Children.Add(modes);
        Grid.SetRow(_diff, 2);
        detail.Children.Add(_diff);
        Grid.SetRow(openRow, 3);
        detail.Children.Add(openRow);
        var detailCard = GuideParts.Card(detail);

        var panes = new Grid { [!Grid.RowSpacingProperty] = GuideParts.Space(8).ToBinding() };
        panes.Children.Add(source);
        panes.Children.Add(detailCard);
        var splitter = new GridSplitter { Width = 12, ResizeDirection = GridResizeDirection.Columns, Cursor = new Cursor(StandardCursorType.SizeWestEast), HorizontalAlignment = HorizontalAlignment.Stretch, Name = "PaneSplitter" };
        AutomationProperties.SetName(splitter, "Resize the version list");
        ToolTip.SetTip(splitter, "Drag to resize the version list");
        Grid.SetColumn(splitter, 1);
        panes.Children.Add(splitter);
        bool? compactLayout = null;
        void ArrangePanes()
        {
            var compact = ClientSize.Width < GuideParts.Scaled(800);
            if (compactLayout == compact) return;
            compactLayout = compact;
            _list.IsVisible = !compact;
            _compactList.IsVisible = compact;
            splitter.IsVisible = !compact;
            panes.ColumnDefinitions = compact ? new ColumnDefinitions("*") : new ColumnDefinitions("340,12,*");
            if (!compact) { panes.ColumnDefinitions[0].MinWidth = GuideParts.Scaled(220); panes.ColumnDefinitions[2].MinWidth = GuideParts.Scaled(320); }
            panes.RowDefinitions = new RowDefinitions(compact ? "Auto,*" : "*");
            Grid.SetRow(detailCard, compact ? 1 : 0);
            Grid.SetColumn(detailCard, compact ? 0 : 2);
        }
        SizeChanged += (_, _) => ArrangePanes();
        var close = new Button { Content = "Close", IsCancel = true, IsDefault = true };
        close.Click += (_, _) => Close();
        _older.Classes.Add("dialog-action");
        close.Classes.Add("dialog-action");
        var actions = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), [!Grid.ColumnSpacingProperty] = GuideParts.Space(8).ToBinding() };
        actions.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _older } });
        Grid.SetColumn(close, 1);
        actions.Children.Add(close);

        var title = GuideParts.Title("Git history and changes");
        var pathLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new TextBlock { Text = "📄" }, _subtitle } };
        _subtitle.Text = path;
        var header = GuideParts.Vertical(title, pathLine,
            GitUi.Tip("The top card is your current work; the cards below are saved commits. Pick one to see what changed. Green = added, blue = edited, red = removed. Nothing is staged, committed or changed."));
        Content = GuideParts.Frame(header, panes, GuideParts.Vertical(actions, _statusBar));
        _refresh.Tick += async (_, _) =>
        {
            if (!_refreshing) await (_refreshWork = RefreshLatestAsync());
        };
        Opened += (_, _) => { ArrangePanes(); StartPage(null); _refresh.Start(); };
        Closed += async (_, _) => await DisposeAsync();
    }

    public ValueTask DisposeAsync() => new(_disposal ??= ReleaseAsync());

    private async Task ReleaseAsync()
    {
        _closed = true;
        _refresh.Stop();
        _lifetime.Cancel();
        try { await Task.WhenAll(HistoryWork, RevisionWork, _refreshWork); }
        finally { _lifetime.Dispose(); }
    }

    private bool IsLatest(GitHistoryEntry entry) => _all.Count > 0 && ReferenceEquals(_all[0], entry);

    private bool IsCreated(GitHistoryEntry entry) =>
        entry.Change == "Added" && _next is null && _all.Count > 0 && ReferenceEquals(_all[^1], entry);

    private StackPanel CommitCard(GitHistoryEntry entry)
    {
        if (ReferenceEquals(entry, _working))
        {
            var head = GuideParts.Body("✎ Your changes now");
            head.FontWeight = FontWeight.SemiBold;
            var top0 = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            top0.Children.Add(head);
            var chip = GitUi.Chip("Not committed", ThemeManager.WarningBackground, ThemeManager.Warning);
            Grid.SetColumn(chip, 1);
            top0.Children.Add(chip);
            var card0 = GuideParts.Vertical(top0, GuideParts.Caption("Compared with the last commit · unsaved edits included"));
            card0.Margin = new Thickness(2, 4);
            return card0;
        }
        var subject = GuideParts.Body(string.IsNullOrWhiteSpace(entry.Subject) ? "(No commit message)" : entry.Subject);
        subject.FontWeight = FontWeight.SemiBold;
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Top };
        if (IsLatest(entry)) chips.Children.Add(GitUi.Chip("Latest", ThemeManager.SuccessBackground, ThemeManager.Success));
        if (IsCreated(entry)) chips.Children.Add(GitUi.Chip("Created", ThemeManager.InfoBackground, ThemeManager.Info));
        if (entry.Change is "Deleted") chips.Children.Add(GitUi.Chip("Deleted", ThemeManager.ErrorBackground, ThemeManager.Danger));
        else if (entry.Change is "Renamed") chips.Children.Add(GitUi.Chip("Renamed", ThemeManager.WarningBackground, ThemeManager.Warning));
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        top.Children.Add(subject);
        Grid.SetColumn(chips, 1);
        top.Children.Add(chips);
        var who = GuideParts.Caption($"{entry.Author} · {GitUi.When(entry.AuthoredAt)}");
        var person = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { GitUi.Avatar(entry.Author), who } };
        who.VerticalAlignment = VerticalAlignment.Center;
        var id = new TextBlock { Text = entry.CommitId[..8], FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"), FontSize = 11, Opacity = .7 };
        ToolTip.SetTip(id, $"{entry.Change} · {entry.PathAtCommit} · {entry.AuthoredAt.ToLocalTime():f}");
        var card = GuideParts.Vertical(top, person, id);
        card.Margin = new Thickness(2, 4);
        return card;
    }

    private string CommitSummary(GitHistoryEntry entry) => ReferenceEquals(entry, _working) ? "✎ Your changes now (not committed)" :
        $"{entry.CommitId[..8]} · {entry.Subject} · {entry.AuthoredAt.ToLocalTime():g}";

    private void SetStatus(string text, GitUi.Tone tone = GitUi.Tone.Info)
    {
        _status.Text = text;
        GitUi.Tint(_statusBar, tone);
    }

    private void SetMode(ViewMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        MarkModes();
        ShowMode();
    }

    private static void Highlight(Button chip, bool on)
    {
        chip.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
        if (on) GitUi.Paint(chip, Button.BackgroundProperty, ThemeManager.AccentSoft);
        else chip.ClearValue(Button.BackgroundProperty);
    }

    private void MarkModes()
    {
        Highlight(_modeChanges, _mode == ViewMode.Changes);
        Highlight(_modeCurrent, _mode == ViewMode.Current);
        AutomationProperties.SetItemStatus(_modeChanges, _mode == ViewMode.Changes ? "Selected" : "");
        AutomationProperties.SetItemStatus(_modeCurrent, _mode == ViewMode.Current ? "Selected" : "");
    }

    private void StartPage(GitHistoryCursor? cursor)
    {
        if (_closed || _loading) return;
        _loading = true;
        _older.IsEnabled = false;
        SetStatus(cursor is null ? "Loading Git history…" : "Loading older commits…");
        HistoryWork = LoadPageAsync(cursor);
    }

    private async Task LoadPageAsync(GitHistoryCursor? cursor)
    {
        try
        {
            var page = await HistoryReader(_path, cursor, _lifetime.Token);
            if (_closed) return;
            if (_root is not null && !WorkspacePaths.PathsEqual(_root, page.RepositoryRoot))
                throw new IOException("The repository changed while loading history. Reopen this window.");
            _root = page.RepositoryRoot;
            _all.AddRange(page.Entries);
            _loaded = true;
            RefreshAuthors();
            ApplyFilter();
            _next = page.Next;
            _older.IsVisible = _next is not null;
            _subtitle.Text = $"{_path} · {_all.Count:N0} commit{(_all.Count == 1 ? "" : "s")}{(_next is null ? "" : " so far")}";
            if (_all.Count == 0)
                SetStatus("No committed history was found for this path. An untracked file or an uncommitted rename has no Git version here yet.", GitUi.Tone.Warning);
            else
                SetStatus($"✓ {_all.Count:N0} commit{(_all.Count == 1 ? "" : "s")} loaded" +
                    (_next is null ? "." : "; choose Load older commits for earlier history.") + " Green = added · Blue = edited · Red = removed", GitUi.Tone.Ok);
            if (_list.SelectedItem is null && _entries.Count > 0) _list.SelectedIndex = 0;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_closed) SetStatus("Git history could not be loaded: " + UserProblem.Plain(ex), GitUi.Tone.Error);
        }
        finally
        {
            _loading = false;
            if (!_closed) _older.IsEnabled = _next is not null;
        }
    }

    /// <summary>Picks up new commits made while this window is open; it only reads, so nothing in the repository changes.</summary>
    private async Task RefreshLatestAsync()
    {
        if (_closed || _loading || _refreshing || _all.Count == 0 || WindowState == WindowState.Minimized || !IsActive) return;
        _refreshing = true;
        try
        {
            var page = await HistoryReader(_path, null, _lifetime.Token);
            if (_closed || page.Entries.Count == 0 || page.Entries[0].CommitId == _all[0].CommitId) return;
            var known = _all.Select(entry => entry.CommitId).ToHashSet(StringComparer.Ordinal);
            var fresh = page.Entries.TakeWhile(entry => !known.Contains(entry.CommitId)).ToArray();
            if (fresh.Length == 0) return;
            _all.InsertRange(0, fresh);
            RefreshAuthors();
            ApplyFilter();
            SetStatus($"{fresh.Length:N0} new commit{(fresh.Length == 1 ? "" : "s")} found. The list updated by itself.", GitUi.Tone.Info);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException) { }
        finally { _refreshing = false; }
    }

    private void RefreshAuthors()
    {
        var chosen = _authors.SelectedItem as string ?? AllAuthors;
        var names = new List<string> { AllAuthors };
        names.AddRange(_all.Select(entry => entry.Author).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase));
        _authors.ItemsSource = names;
        _authors.SelectedItem = names.Contains(chosen) ? chosen : AllAuthors;
    }

    private void ApplyFilter()
    {
        var text = _search.Text?.Trim() ?? "";
        var author = _authors.SelectedItem as string ?? AllAuthors;
        var keep = _list.SelectedItem as GitHistoryEntry;
        _syncing = true;
        _entries.Clear();
        if (_loaded && text.Length == 0 && author == AllAuthors) _entries.Add(_working);
        foreach (var entry in _all)
        {
            if (author != AllAuthors && !string.Equals(entry.Author, author, StringComparison.OrdinalIgnoreCase)) continue;
            if (text.Length > 0 && !(entry.Subject.Contains(text, StringComparison.OrdinalIgnoreCase)
                || entry.Author.Contains(text, StringComparison.OrdinalIgnoreCase) || entry.CommitId.StartsWith(text, StringComparison.OrdinalIgnoreCase))) continue;
            _entries.Add(entry);
        }
        if (keep is not null && _entries.Contains(keep)) { _list.SelectedItem = keep; _compactList.SelectedItem = keep; }
        _syncing = false;
        if (_all.Count > 0 && _list.SelectedItem is null && _entries.Count > 0) _list.SelectedIndex = 0;
        if (_all.Count > 0 && _entries.Count == 0) SetStatus("No commits match. Clear the search or choose All authors.", GitUi.Tone.Warning);
    }

    private void Select(GitHistoryEntry? entry)
    {
        if (_syncing || _closed || entry is null || _root is null) return;
        _openVersion.IsEnabled = false;
        _modeChanges.IsEnabled = _modeCurrent.IsEnabled = false;
        _selectedText = null;
        _selectedOlder = null;
        _olderKnown = false;
        _syncing = true;
        _list.SelectedItem = entry;
        _compactList.SelectedItem = entry;
        _syncing = false;
        _revisionCancellation?.Cancel();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _revisionCancellation = cancellation;
        var generation = ++_revisionGeneration;
        _detailTitle.Text = string.IsNullOrWhiteSpace(entry.Subject) ? "(No commit message)" : entry.Subject;
        _detailMeta.Text = $"{entry.Author} · {entry.AuthoredAt.ToLocalTime():d MMM yyyy, HH:mm} · {entry.CommitId[..8]}";
        _detailStats.Content = null;
        if (ReferenceEquals(entry, _working))
        {
            _modeChanges.IsVisible = _modeCurrent.IsVisible = false;
            _detailMeta.Text = "What differs between the last commit and your open file";
            _diff.LeftLabel = "Last commit (HEAD)";
            _diff.RightLabel = _currentLabel;
            _diff.Show(null, _current, "Loading the last commit…");
            RevisionWork = LoadWorkingAsync(generation, cancellation);
            return;
        }
        _modeChanges.IsVisible = _modeCurrent.IsVisible = true;
        _diff.LeftLabel = $"Git {entry.CommitId[..8]} · {entry.AuthoredAt.ToLocalTime():g}";
        _diff.RightLabel = _currentLabel;
        _diff.Show(null, _current, entry.HasContent ? "Loading the selected Git version…" : "This commit deleted the file; it has no contents to compare.");
        if (entry.HasContent) RevisionWork = LoadRevisionAsync(entry, generation, cancellation);
        else
        {
            _revisionCancellation = null;
            cancellation.Dispose();
            RevisionWork = Task.CompletedTask;
        }
    }

    /// <summary>The version just before this commit; unknown only when older commits are not loaded yet.</summary>
    private async Task<(string? Text, bool Known, string Label)> ReadPreviousAsync(GitHistoryEntry entry, CancellationToken token)
    {
        var index = _all.IndexOf(entry);
        if (index >= 0 && index + 1 < _all.Count)
        {
            var previous = _all[index + 1];
            if (!previous.HasContent) return ("", true, "Before · file was deleted");
            return (await RevisionReader(_root!, previous, token), true, $"Before · {previous.CommitId[..8]}");
        }
        return entry.Change == "Added" || _next is null ? ("", true, "Before · file did not exist") : (null, false, "");
    }

    private void ShowMode()
    {
        if (_selectedText is not { } text || _list.SelectedItem is not GitHistoryEntry entry) return;
        if (_mode == ViewMode.Changes && _olderKnown)
        {
            _diff.LeftLabel = _previousLabel;
            _diff.RightLabel = $"This version · {entry.CommitId[..8]}";
            _diff.Show(_selectedOlder, text);
            return;
        }
        _diff.LeftLabel = $"Git {entry.CommitId[..8]} · {entry.AuthoredAt.ToLocalTime():g}";
        _diff.RightLabel = _currentLabel;
        _diff.Show(text, _current);
        if (_mode == ViewMode.Changes)
            SetStatus("Older commits are not loaded yet, so this shows the version next to your current file. Choose Load older commits to see what this version changed.", GitUi.Tone.Warning);
    }

    private async Task LoadWorkingAsync(int generation, CancellationTokenSource cancellation)
    {
        try
        {
            string head;
            try { head = await HeadReader(_path, cancellation.Token); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                if (_closed || generation != _revisionGeneration) return;
                _diff.Show(null, _current, "This file has no committed version yet, so there is nothing to compare. " + UserProblem.Plain(ex));
                SetStatus("This file has no committed version yet. Commit it first, then your changes will appear here.", GitUi.Tone.Warning);
                return;
            }
            var map = await Task.Run(() => DiffMap.Compute(head, _current, cancellation.Token), cancellation.Token);
            if (_closed || generation != _revisionGeneration || cancellation.IsCancellationRequested) return;
            _selectedText = null;
            _diff.Show(head, _current);
            if (map is { Analyzed: true })
            {
                _detailStats.Content = GitUi.Stats(map.RightChangedCount, map.LeftChangedCount);
                SetStatus(map.Blocks.Count == 0 ? "✓ No changes since the last commit." : $"{map.Blocks.Count:N0} change{(map.Blocks.Count == 1 ? "" : "s")} since the last commit: +{map.RightChangedCount:N0} −{map.LeftChangedCount:N0} lines. Nothing was saved or staged.",
                    map.Blocks.Count == 0 ? GitUi.Tone.Ok : GitUi.Tone.Info);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_closed && generation == _revisionGeneration)
            {
                _diff.Show(null, _current, "The last commit could not be loaded: " + UserProblem.Plain(ex));
                SetStatus("The last commit could not be loaded: " + UserProblem.Plain(ex), GitUi.Tone.Error);
            }
        }
        finally
        {
            if (ReferenceEquals(_revisionCancellation, cancellation)) _revisionCancellation = null;
            cancellation.Dispose();
        }
    }

    private async Task LoadRevisionAsync(GitHistoryEntry entry, int generation, CancellationTokenSource cancellation)
    {
        try
        {
            var text = await RevisionReader(_root!, entry, cancellation.Token);
            var (older, known, label) = await ReadPreviousAsync(entry, cancellation.Token);
            DiffMap? map = null;
            if (known) map = await Task.Run(() => DiffMap.Compute(older ?? string.Empty, text, cancellation.Token), cancellation.Token);
            if (_closed || generation != _revisionGeneration || cancellation.IsCancellationRequested) return;
            _selectedText = text;
            _selectedOlder = older;
            _olderKnown = known;
            _previousLabel = label;
            _openVersion.IsEnabled = true;
            _modeChanges.IsEnabled = _modeCurrent.IsEnabled = true;
            if (map is { Analyzed: true })
            {
                _detailStats.Content = GitUi.Stats(map.RightChangedCount, map.LeftChangedCount);
                SetStatus($"{entry.CommitId[..8]}: +{map.RightChangedCount:N0} −{map.LeftChangedCount:N0} lines" + (label.EndsWith("did not exist", StringComparison.Ordinal) ? " (file created)." : " compared with the previous version."), GitUi.Tone.Ok);
            }
            ShowMode();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_closed && generation == _revisionGeneration)
            {
                _diff.Show(null, _current, "This Git version could not be loaded: " + UserProblem.Plain(ex));
                SetStatus("This Git version could not be loaded: " + UserProblem.Plain(ex), GitUi.Tone.Error);
            }
        }
        finally
        {
            if (ReferenceEquals(_revisionCancellation, cancellation)) _revisionCancellation = null;
            cancellation.Dispose();
        }
    }
}
