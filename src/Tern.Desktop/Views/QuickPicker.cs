using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Tern.Desktop.Views;

/// <summary>One selectable row in a <see cref="QuickPicker"/>.</summary>
public sealed record PickerItem(string Title, string Detail, string Hint, object? Payload, Action? RemoveReference = null,
    IReadOnlyList<Tern.Search.HighlightRange>? TitleRanges = null, IReadOnlyList<Tern.Search.HighlightRange>? DetailRanges = null,
    Func<Task>? CloseDocument = null, bool IsEnabled = true, string? DisabledReason = null,
    string? Icon = null, Action? ToggleFavorite = null, bool Favorite = false);
public enum PickerPresentationState { EmptyQuery, Searching, Results, NoResults, Canceled, Error }

/// <summary>
/// The floating search-and-pick box used by the command palette, quick open, go to line and workspace search.
/// The owner supplies the rows for the current text; Enter accepts the highlighted row, Escape dismisses.
/// </summary>
public sealed class QuickPicker : Border, IDismissibleOverlay
{
    public bool DismissWithEscape => false;

    private readonly TextBox _input = new() { Padding = new Thickness(12, 10) };
    private readonly ListBox _list = new() { MaxHeight = 380 };
    private readonly StackPanel _extra = new() { Margin = new Thickness(14, 4), Spacing = 6, IsVisible = false };
    private readonly Decorator _confirmation = new();
    private bool _confirmSelection;
    internal bool Compact { get; set; }
    private readonly TextBlock _empty = new() { Margin = new Thickness(14, 10), IsVisible = false };
    private Func<string, IReadOnlyList<PickerItem>> _provider = _ => [];
    private Action<PickerItem>? _accept;
    private Action? _dismiss;
    private string _emptyText = "No matches";
    private Func<string, string>? _emptyTextProvider;
    private Func<string, CancellationToken, Task<IReadOnlyList<PickerItem>>>? _asyncProvider;
    private CancellationTokenSource? _queryCancellation;
    private long _queryGeneration;
    private long _sessionGeneration;
    private string? _lastQuery;
    private bool _isOpen;
    private Func<bool>? _isCurrent;
    private Func<string?>? _errorProvider;
    private Func<string?>? _scopeStatusProvider;
    private string _scopeLabel = string.Empty;
    private readonly TextBlock _scope = new() { Margin = new Thickness(14, 8), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _count = new() { Margin = new Thickness(14, 4), IsVisible = false };
    private readonly TextBlock _pageStatus = new() { Margin = new Thickness(14, 4), TextWrapping = TextWrapping.Wrap };
    private readonly Button _previousPage = new() { Content = "Previous results", Classes = { "flat" } };
    private readonly Button _nextPage = new() { Content = "Next results", Classes = { "flat" } };
    private readonly StackPanel _paging = new() { IsVisible = false };
    private Action? _goToPreviousPage;
    private Action? _goToNextPage;
    private bool _canGoToPreviousPage;
    private bool _canGoToNextPage;
    private readonly Button _recovery = new() { Margin = new Thickness(14, 8), IsVisible = false };
    private readonly WrapPanel _syntax = new() { Margin = new Thickness(14, 4), IsVisible = false };
    private readonly WrapPanel _actions = new() { Margin = new Thickness(14, 4), IsVisible = false };
    private readonly List<(Button Button, EventHandler<RoutedEventArgs> Handler)> _actionHandlers = [];
    private readonly ScrollViewer _scopeViewport = new()
    {
        MaxHeight = 100, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
    };
    private readonly ScrollViewer _optionsViewport = new()
    {
        MaxHeight = 140, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
    };
    private readonly ScrollViewer _footerViewport = new()
    {
        MaxHeight = 160, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
    };
    private Func<Task>? _recover;
    internal PickerPresentationState State { get; private set; }

    public QuickPicker()
    {
        MaxWidth = 840;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(12, 32, 12, 12);
        this[!CornerRadiusProperty] = GuideParts.Radius("Popup").ToBinding();
        BorderThickness = new Thickness(1);
        this[!BackgroundProperty] = this.GetResourceObservable("Tern.Panel").ToBinding();
        this[!BorderBrushProperty] = this.GetResourceObservable("Tern.Border").ToBinding();
        _empty.Classes.Add("muted");
        _input.Classes.Add("onPanel");
        _input[!TextBox.FontSizeProperty] = this.GetResourceObservable("Tern.UiFontSize").ToBinding();
        _input.Background = null;
        _input[!BackgroundProperty] = this.GetResourceObservable("Tern.Panel").ToBinding();
        AutomationProperties.SetName(this, "Quick picker");
        AutomationProperties.SetName(_input, "Search");
        AutomationProperties.SetName(_list, "Results");
        AutomationProperties.SetName(_empty, "Search result status");
        AutomationProperties.SetName(_scope, "Search scope");
        AutomationProperties.SetLiveSetting(_scope, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(_count, "Completed result count");
        AutomationProperties.SetName(_pageStatus, "Search page status");
        AutomationProperties.SetLiveSetting(_pageStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(_previousPage, "Previous search results");
        AutomationProperties.SetName(_nextPage, "Next search results");
        AutomationProperties.SetLiveSetting(_empty, AutomationLiveSetting.Polite);
        _empty.TextWrapping = TextWrapping.Wrap;

        _list.ItemTemplate = new FuncDataTemplate<PickerItem>((item, _) =>
        {
            if (item is null)
            {
                return new Grid();
            }

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), [!Grid.ColumnSpacingProperty] = GuideParts.Space(8).ToBinding(), MinHeight = 44 };
            var rowReference = new WeakReference<PickerItem>(item);
            ContentPresenter? presenter = null;
            grid.AttachedToVisualTree += (sender, _) =>
                presenter = (sender as Control)?.GetVisualParent() as ContentPresenter;
            grid.DetachedFromVisualTree += (_, _) =>
            {
                // A detached Avalonia presenter can retain its previous data context after clearing content.
                if (presenter is not null && rowReference.TryGetTarget(out var row) && ReferenceEquals(presenter.DataContext, row))
                    presenter.DataContext = null;
                presenter = null;
            };
            var text = new StackPanel();
            var title = Highlighted(item.Title, item.TitleRanges);
            if (!item.IsEnabled)
            {
                title.Classes.Add("muted");
                AutomationProperties.SetHelpText(grid, item.DisabledReason ?? item.Detail);
            }
            text.Children.Add(title);
            if (item.Detail.Length > 0)
            {
                var detail = Highlighted(item.Detail, item.DetailRanges);
                detail[!TextBlock.FontSizeProperty] = this.GetResourceObservable("Tern.SmallFontSize").ToBinding();
                detail.Classes.Add("muted");
                text.Children.Add(detail);
            }

            if (item.RemoveReference is not null)
            {
                var remove = new Button { Content = new VectorIcon { Kind = "More" }, Classes = { "icon-button" }, Width = 36, MinHeight = 36, Padding = new Thickness(8), VerticalAlignment = VerticalAlignment.Center };
                remove.Classes.Add("flat");
                AutomationProperties.SetName(remove, "Recent entry actions");
                ToolTip.SetTip(remove, "Recent entry actions; the file and open edits are kept.");
                var forget = new MenuItem { Icon = MenuIconExtension.Create("history_dismiss"), Header = "Forget Recent Entry" };
                AutomationProperties.SetName(forget, "Forget recent entry");
                remove.Flyout = new MenuFlyout { Items = { forget } };
                forget.Click += (_, e) =>
                {
                    e.Handled = true;
                    if (remove.DataContext is not PickerItem row || !IsCurrentRow(row)
                        || row.RemoveReference is not { } removeReference) return;
                    removeReference();
                    RefreshResults();
                    _input.Focus();
                };
                grid.Children.Add(remove);
                Grid.SetColumn(remove, 2);
            }
            if (item.CloseDocument is not null)
            {
                var close = new Button { Content = new VectorIcon { Kind = "Close" }, Width = 36, MinHeight = 36, Classes = { "flat", "icon-button" } };
                AutomationProperties.SetName(close, "Close document " + item.Title);
                ToolTip.SetTip(close, "Close document " + item.Title);
                close.Click += async (sender, e) =>
                {
                    e.Handled = true;
                    if (sender is not Button { DataContext: PickerItem row } || !IsCurrentRow(row)
                        || row.CloseDocument is not { } closeDocument) return;
                    var session = _sessionGeneration;
                    await closeDocument();
                    if (_isOpen && session == _sessionGeneration && _isCurrent?.Invoke() != false)
                    {
                        RefreshResults();
                        _input.Focus();
                    }
                };
                grid.Children.Add(close); Grid.SetColumn(close, 2);
            }

            if (item.ToggleFavorite is { } toggle)
            {
                var favorite = new Button { Content = item.Favorite ? "★" : "☆", Classes = { "flat" }, MinWidth = 34 };
                AutomationProperties.SetName(favorite, (item.Favorite ? "Remove from favorites: " : "Add to favorites: ") + item.Title);
                favorite.Click += (_, _) => { if (IsCurrentRow(item)) toggle(); };
                grid.Children.Add(favorite);
                Grid.SetColumn(favorite, 2);
            }
            if (item.Icon is { } name)
            {
                var icon = MenuIconExtension.Create(name);
                icon.Width = icon.Height = 18;
                icon.Margin = new Thickness(0, 0, 10, 0);
                grid.Children.Add(new DockPanel { Children = { icon, text } });
            }
            else grid.Children.Add(text);
            if (item.Hint.Length > 0)
            {
                var hint = new TextBlock { Text = item.Hint, VerticalAlignment = VerticalAlignment.Center };
                hint.Classes.Add("muted");
                grid.Children.Add(hint);
                Grid.SetColumn(hint, 1);
            }

            return grid;
        });

        _input.PropertyChanged += (_, change) =>
        {
            if (change.Property == TextBox.TextProperty) Refresh();
        };
        _list.ContainerClearing += (_, e) =>
        {
            if (e.Container.DataContext is PickerItem)
                e.Container.ClearValue(StyledElement.DataContextProperty);
        };
        DetachedFromVisualTree += (_, _) => ResetSession();
        AddHandler(KeyDownEvent, OnPickerKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.Tapped += (_, e) =>
        {
            if (_confirmSelection) return;
            if (e.Source is Control source && (source is Button || source.GetVisualAncestors().OfType<Button>().Any()))
            { e.Handled = true; return; }
            if (e.Source is Control row && (row is ListBoxItem || row.GetVisualAncestors().OfType<ListBoxItem>().Any()))
                AcceptSelected();
        };

        var rule = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 4) };
        rule[!BackgroundProperty] = this.GetResourceObservable("Tern.Border").ToBinding();
        _recovery.Click += async (_, _) =>
        {
            if (_recover is not { } action || _isCurrent?.Invoke() == false) return;
            _recovery.IsEnabled = false;
            try { await action(); }
            finally { _recovery.IsEnabled = true; }
        };
        _previousPage.Click += (_, _) => _goToPreviousPage?.Invoke();
        _nextPage.Click += (_, _) => _goToNextPage?.Invoke();
        _paging.Children.Add(_pageStatus);
        _paging.Children.Add(new WrapPanel { Margin = new Thickness(14, 4), ItemSpacing = 8, LineSpacing = 8, Children = { _previousPage, _nextPage } });
        _scopeViewport.Content = _scope;
        _optionsViewport.Content = new StackPanel { Children = { _syntax, _actions } };
        _footerViewport.Content = new StackPanel { Children = { _paging, _empty, _recovery, _extra } };
        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,*,Auto,Auto"), MaxHeight = 480 };
        void Add(Control control, int row) { Grid.SetRow(control, row); layout.Children.Add(control); }
        Add(_scopeViewport, 0);
        Add(_input, 1);
        Add(_optionsViewport, 2);
        Add(rule, 3);
        Add(_count, 4);
        Add(_list, 5);
        Add(_footerViewport, 6);
        Add(_confirmation, 7);
        Child = layout;
    }

    internal TextBox Input => _input;

    internal void Options(Control control)
    {
        _syntax.Children.Add(control);
        _syntax.IsVisible = true;
        _syntax.ItemSpacing = _syntax.LineSpacing = 6;
    }

    internal void Footer(Control control)
    {
        _extra.Children.Add(control);
        _extra.IsVisible = true;
    }

    internal void Confirm(string label, bool searchable = true)
    {
        _confirmSelection = true;
        _count.IsVisible = false;
        _input.IsVisible = searchable;
        var apply = new Button { Content = label, Classes = { "accent" } };
        var cancel = new Button { Content = "Cancel" };
        apply.Click += (_, _) => AcceptSelected();
        cancel.Click += (_, _) => _dismiss?.Invoke();
        var actions = GuideParts.ButtonRow(cancel, apply);
        actions.Margin = new Thickness(14, 8);
        _confirmation.Child = actions;
        Compact = true;
        if (Parent is Control parent) FitAvailableBounds(parent.Bounds.Size);
        if (!searchable) _list.Focus();
    }

    internal void FitAvailableBounds(Size available)
    {
        var width = Math.Max(0, available.Width - Margin.Left - Margin.Right);
        var height = Math.Max(0, available.Height - Margin.Top - Margin.Bottom);
        MaxWidth = Math.Min(840, width);
        MaxHeight = height;
        if (Child is Grid layout) layout.MaxHeight = height;
        _scopeViewport.MaxHeight = Math.Min(100, height * .12);
        _optionsViewport.MaxHeight = Math.Min(140, height * (Compact ? .22 : .16));
        _footerViewport.MaxHeight = _confirmSelection
            ? Math.Min(320, height * (_input.IsVisible ? .25 : .42)) : Math.Min(160, height * .22);
        _list.MaxHeight = Compact ? Math.Min(560, height * .68) : height;
    }

    private TextBlock Highlighted(string text, IReadOnlyList<Tern.Search.HighlightRange>? ranges)
    {
        var block = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        var position = 0;
        foreach (var range in (ranges ?? []).OrderBy(r => r.Start))
        {
            if (range.Start < position || range.Length <= 0 || range.Start + range.Length > text.Length) continue;
            if (range.Start > position) block.Inlines!.Add(new Avalonia.Controls.Documents.Run(text[position..range.Start]));
            var run = new Avalonia.Controls.Documents.Run(text.Substring(range.Start, range.Length));
            run[!Avalonia.Controls.Documents.Inline.BackgroundProperty] = this.GetResourceObservable("Tern.AccentSoft").ToBinding();
            run[!Avalonia.Controls.Documents.TextElement.ForegroundProperty] = this.GetResourceObservable("Tern.Text").ToBinding();
            block.Inlines!.Add(run);
            position = range.Start + range.Length;
        }
        if (position < text.Length) block.Inlines!.Add(new Avalonia.Controls.Documents.Run(text[position..]));
        return block;
    }

    internal ListBox Results => _list;
    internal Task QueryWork { get; private set; } = Task.CompletedTask;

    /// <summary>Refresh current rows without accepting one or dismissing the picker.</summary>
    public void RefreshResults() => Refresh(true);

    internal void SuspendResults(string reason)
    {
        if (!_isOpen) return;
        _queryGeneration++;
        _queryCancellation?.Cancel();
        _queryCancellation = null;
        QueryWork = Task.CompletedTask;
        PresentError(reason);
    }

    public void RefreshScopeStatus()
    {
        var status = _scopeStatusProvider?.Invoke();
        _scope.Text = string.IsNullOrEmpty(status) ? _scopeLabel : _scopeLabel + Environment.NewLine + status;
    }

    public void InvalidateScopeIfChanged()
    {
        if (_isCurrent?.Invoke() != false) return;
        _queryGeneration++;
        _queryCancellation?.Cancel();
        _queryCancellation = null;
        QueryWork = Task.CompletedTask;
        ReleaseScope();
        _isCurrent = static () => false;
        PresentError("The workspace changed. Start a new search in the current workspace.");
    }

    private void ResetSession()
    {
        _isOpen = false;
        _sessionGeneration++;
        _queryGeneration++;
        _queryCancellation?.Cancel();
        _queryCancellation = null;
        QueryWork = Task.CompletedTask;
        ReleaseScope();
        _dismiss = null;
        _lastQuery = null;
        _scopeLabel = string.Empty;
        _scope.Text = string.Empty;
        _empty.Text = string.Empty;
        _pageStatus.Text = string.Empty;
        _input.Text = string.Empty;
        _input.PlaceholderText = null;
        ClearResults();
        State = PickerPresentationState.EmptyQuery;
    }

    private void ReleaseScope()
    {
        _confirmSelection = Compact = false;
        _confirmation.Child = null;
        _input.IsVisible = true;
        _extra.Children.Clear();
        _extra.IsVisible = false;
        _provider = static _ => [];
        _accept = null;
        _asyncProvider = null;
        _isCurrent = null;
        _errorProvider = null;
        _emptyTextProvider = null;
        _scopeStatusProvider = null;
        _recover = null;
        _goToPreviousPage = _goToNextPage = null;
        _syntax.Children.Clear();
        _syntax.IsVisible = false;
        ClearActions();
        _recovery.IsVisible = false;
    }

    private void ClearActions()
    {
        foreach (var (button, handler) in _actionHandlers) button.Click -= handler;
        _actionHandlers.Clear();
        _actions.Children.Clear();
        _actions.IsVisible = false;
    }

    public void Open(string watermark, string initialText, Func<string, IReadOnlyList<PickerItem>> provider, Action<PickerItem> accept, Action dismiss, string emptyText = "No matches", Func<string, string>? emptyTextProvider = null,
        Func<string, CancellationToken, Task<IReadOnlyList<PickerItem>>>? asyncProvider = null, Func<bool>? isCurrent = null, Func<string?>? errorProvider = null,
        Func<string?>? scopeStatusProvider = null)
    {
        _sessionGeneration++;
        _queryGeneration++;
        _queryCancellation?.Cancel();
        _isOpen = true;
        _list.ItemsSource = Array.Empty<PickerItem>();
        _list.SelectedIndex = -1;
        _list.IsVisible = _count.IsVisible = false;
        _list.IsEnabled = true;
        _paging.IsVisible = false;
        _goToPreviousPage = _goToNextPage = null;
        _lastQuery = null;
        _asyncProvider = asyncProvider;
        _isCurrent = isCurrent;
        _errorProvider = errorProvider;
        _scopeLabel = watermark.TrimEnd('…');
        AutomationProperties.SetName(_input, _scopeLabel);
        AutomationProperties.SetName(this, _scopeLabel + " picker");
        _scopeStatusProvider = scopeStatusProvider;
        _recover = null;
        _syntax.Children.Clear();
        _syntax.IsVisible = false;
        ClearActions();
        _recovery.IsVisible = false;
        _provider = provider;
        _accept = accept;
        _dismiss = dismiss;
        _emptyText = emptyText;
        _emptyTextProvider = emptyTextProvider;
        _input.PlaceholderText = watermark;
        _input.Text = initialText;
        _input.CaretIndex = initialText.Length;
        Refresh();
        TopLevel.GetTopLevel(this)?.UpdateLayout();
        _input.Focus();
    }

    private void Refresh(bool force = false)
    {
        if (!_isOpen) return;
        var query = _input.Text ?? string.Empty;
        if (!force && _lastQuery == query) return;
        RefreshScopeStatus();
        _lastQuery = query;
        var generation = ++_queryGeneration;
        _queryCancellation?.Cancel();
        if (_isCurrent?.Invoke() == false) { PresentError("The workspace changed. Start a new search in the current workspace."); return; }
        if (_asyncProvider is { } provider) { QueryWork = RefreshAsync(query, generation, provider); return; }
        QueryWork = Task.CompletedTask;
        try { Present(query, _provider(query)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException) { PresentError(Tern.App.Shell.UserProblem.Plain(ex)); }
    }

    public void AddAction(string label, Action action)
    {
        var button = new Button { Content = label, Classes = { "flat" } };
        AutomationProperties.SetName(button, label);
        EventHandler<RoutedEventArgs> handler = (_, _) => action();
        button.Click += handler;
        _actionHandlers.Add((button, handler));
        _actions.Children.Add(button);
        _actions.IsVisible = true;
    }

    public void SetRecoveryAction(string label, Func<Task> action)
    {
        _recovery.Content = label;
        AutomationProperties.SetName(_recovery, label);
        _recover = action;
        _recovery.IsVisible = State == PickerPresentationState.Error;
    }

    internal void SetSearchPage(Tern.Search.SearchPage page, Action previous, Action next)
    {
        _goToPreviousPage = previous;
        _goToNextPage = next;
        _pageStatus.Text = SearchPagePresentation.Describe(page);
        _paging.IsVisible = page.Error is null && page.Hits.Count > 0;
        _canGoToPreviousPage = page.Error is null && page.Offset > 0;
        _canGoToNextPage = page.Error is null && page.HasMore && page.Hits.Count > 0;
        UpdatePagingEnabled();
    }

    private void UpdatePagingEnabled()
    {
        _previousPage.IsEnabled = State != PickerPresentationState.Searching && _canGoToPreviousPage;
        _nextPage.IsEnabled = State != PickerPresentationState.Searching && _canGoToNextPage;
    }

    public void ShowSearchSyntax()
    {
        _syntax.Children.Clear();
        foreach (var token in new[] { "tag:", "title:", "path:", "\"phrase\"", "-exclude" })
        {
            var button = new Button { Content = token, Classes = { "flat" } };
            AutomationProperties.SetName(button, "Insert search filter " + token);
            ToolTip.SetTip(button, "Insert " + token + " at the search cursor, then edit its value.");
            button.Click += (_, _) =>
            {
                if (_isCurrent?.Invoke() == false) return;
                var text = _input.Text ?? "";
                var start = Math.Min(_input.SelectionStart, _input.SelectionEnd);
                var end = Math.Max(_input.SelectionStart, _input.SelectionEnd);
                var inserted = (start > 0 && !char.IsWhiteSpace(text[start - 1]) ? " " : "") + token;
                _input.Text = text[..start] + inserted + text[end..];
                _input.CaretIndex = start + inserted.Length;
                _input.Focus();
            };
            _syntax.Children.Add(button);
        }
        _syntax.IsVisible = true;
    }

    private async Task RefreshAsync(string query, long generation, Func<string, CancellationToken, Task<IReadOnlyList<PickerItem>>> provider)
    {
        _queryCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _queryCancellation = cancellation;
        State = PickerPresentationState.Searching;
        UpdatePagingEnabled();
        var hasPrevious = _list.ItemCount > 0;
        _list.IsVisible = hasPrevious;
        _list.IsEnabled = false;
        _count.IsVisible = hasPrevious;
        if (hasPrevious) _count.Text = $"{_list.ItemCount} previous result(s)";
        _recovery.IsVisible = false;
        _empty.Text = hasPrevious ? "Updating results; previous matches cannot be opened." : "Searching…";
        _empty.IsVisible = true;
        try
        {
            await Task.Delay(100, cancellation.Token);
            var items = await provider(query, cancellation.Token);
            if (!cancellation.IsCancellationRequested && generation == _queryGeneration)
            {
                if (_isCurrent?.Invoke() == false) InvalidateScopeIfChanged();
                else Present(query, items);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested || generation != _queryGeneration) { }
        catch (OperationCanceledException)
        { if (generation == _queryGeneration) PresentCanceled(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ObjectDisposedException)
        { if (generation == _queryGeneration && !cancellation.IsCancellationRequested) PresentError(Tern.App.Shell.UserProblem.Plain(ex)); }
        finally { if (ReferenceEquals(_queryCancellation, cancellation)) _queryCancellation = null; }
    }

    private void Present(string query, IReadOnlyList<PickerItem> items)
    {
        var selected = _list.SelectedItem as PickerItem;
        var error = _errorProvider?.Invoke();
        State = error is not null ? PickerPresentationState.Error : items.Count > 0 ? PickerPresentationState.Results
            : string.IsNullOrWhiteSpace(query) ? PickerPresentationState.EmptyQuery : PickerPresentationState.NoResults;
        UpdatePagingEnabled();
        _empty.Text = _emptyTextProvider?.Invoke(query) ?? _emptyText;
        if (error is not null) _empty.Text = error;
        _list.ItemsSource = items;
        var selectedIndex = selected is null ? -1 : Enumerable.Range(0, items.Count).FirstOrDefault(
            i => SameIdentity(selected, items[i]), -1);
        _list.SelectedIndex = selectedIndex >= 0 ? selectedIndex : items.Count > 0 ? 0 : -1;
        _list.IsEnabled = true;
        _empty.IsVisible = items.Count == 0 || error is not null;
        _list.IsVisible = items.Count > 0;
        _count.Text = items.Count == 1 ? "1 result" : $"{items.Count} results";
        _count.IsVisible = !_confirmSelection && items.Count > 0;
        _recovery.IsVisible = error is not null && _recover is not null;
    }

    private static bool SameIdentity(PickerItem left, PickerItem right)
    {
        if (left.Payload is Tern.Search.SearchHit first && right.Payload is Tern.Search.SearchHit second)
            return Tern.Workspaces.WorkspacePaths.PathsEqual(first.Path, second.Path);
        return left.Payload is not null && right.Payload is not null
            ? Equals(left.Payload, right.Payload)
            : left.Title == right.Title && left.Detail == right.Detail && left.Hint == right.Hint;
    }

    internal bool IsCurrentRow(PickerItem row) =>
        _isOpen && _isCurrent?.Invoke() != false && _list.IsEnabled
        && (State is PickerPresentationState.Results or PickerPresentationState.Error)
        && _list.Items.OfType<PickerItem>().Any(item => ReferenceEquals(item, row));

    internal bool IsCurrentSelection(PickerItem row) =>
        IsCurrentRow(row) && ReferenceEquals(_list.SelectedItem, row);

    private void PresentError(string error)
    {
        State = PickerPresentationState.Error;
        ClearResults();
        _empty.Text = "Search unavailable: " + error;
        _empty.IsVisible = true;
        _recovery.IsVisible = _recover is not null;
    }

    private void PresentCanceled()
    {
        State = PickerPresentationState.Canceled;
        ClearResults();
        _empty.Text = "Search canceled. Try again.";
        _empty.IsVisible = true;
        _recovery.IsVisible = false;
    }

    private void ClearResults()
    {
        _list.SelectedItem = null;
        _list.ItemsSource = Array.Empty<PickerItem>();
        _list.IsVisible = _count.IsVisible = false;
        _list.IsEnabled = true;
        _paging.IsVisible = false;
    }

    private void OnPickerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _dismiss?.Invoke();
            e.Handled = true;
            return;
        }
        if (_confirmSelection && _list.IsKeyboardFocusWithin && e.Key == Key.Enter)
        {
            AcceptSelected();
            e.Handled = true;
            return;
        }
        if (!_input.IsKeyboardFocusWithin && !ReferenceEquals(e.Source, _input)) return;
        switch (e.Key)
        {
            case Key.Down:
                Step(1);
                e.Handled = true;
                break;
            case Key.Up:
                Step(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                AcceptSelected();
                e.Handled = true;
                break;
        }
    }

    private void Step(int delta)
    {
        if (State == PickerPresentationState.Searching) return;
        var count = _list.ItemCount;
        if (count == 0)
        {
            return;
        }

        _list.SelectedIndex = (_list.SelectedIndex + delta + count) % count;
        _list.ScrollIntoView(_list.SelectedIndex);
    }

    internal void AcceptSelected()
    {
        if (State is PickerPresentationState.Results or PickerPresentationState.Error && _isCurrent?.Invoke() != false && _list.SelectedItem is PickerItem item)
        {
            _accept?.Invoke(item);
        }
    }
}
