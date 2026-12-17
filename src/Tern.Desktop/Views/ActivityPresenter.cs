using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Tern.App.Shell;

namespace Tern.Desktop.Views;

/// <summary>Reusable view of session operations; never owns or restarts the underlying work.</summary>
internal sealed class ActivityPresenter : UserControl
{
    internal static readonly DirectProperty<ActivityPresenter, bool> CanDismissAllProperty =
        AvaloniaProperty.RegisterDirect<ActivityPresenter, bool>(nameof(CanDismissAll), presenter => presenter.CanDismissAll);
    private bool _canDismissAll;
    public bool CanDismissAll => _canDismissAll;

    private readonly ActivityFeed _feed;
    private readonly StackPanel _rows = new() { [!StackPanel.SpacingProperty] = GuideParts.Space(12).ToBinding() };
    private readonly TextBlock _pageLabel = new();
    private readonly Button _older = new() { Content = "Older activity" };
    private readonly Button _newer = new() { Content = "Newer activity" };
    private int _page;
    private int _refreshQueued;
    private bool _attached;
    private readonly Dictionary<Guid, (ActivityItem Item, Control Row, LoadingState Loading)> _cache = [];
    private readonly HashSet<Guid> _cancelRequested = [];
    private readonly Control _navigation;
    private readonly StackPanel _empty;
    private readonly ComboBox _filter = new() { ItemsSource = new[] { "All operations", "Running", "Failed" }, SelectedIndex = 0 };

    public ActivityPresenter(ActivityFeed feed)
    {
        _feed = feed;
        _older.Click += (_, _) => { _page++; Refresh(); };
        _newer.Click += (_, _) => { _page = Math.Max(0, _page - 1); Refresh(); };
        _empty = GuideParts.Vertical(GuideParts.Title("No activity yet"),
            GuideParts.Body("Progress, completed operations and errors appear here as you work."));
        AutomationProperties.SetName(_filter, "Show operations");
        var navigation = GuideParts.ButtonRow(_newer, _older);
        navigation.Children.Insert(0, _filter);
        _navigation = navigation;
        _filter.SelectionChanged += (_, _) => { _page = 0; Refresh(); };
        var rows = new ScrollViewer { Content = _rows, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var content = new Grid { RowDefinitions = new("Auto,Auto,*"), [!Grid.RowSpacingProperty] = GuideParts.Space(8).ToBinding(),
            Children = { _navigation, _pageLabel, rows } };
        Grid.SetRow(_pageLabel, 1);
        Grid.SetRow(rows, 2);
        Content = content;
        AttachedToVisualTree += (_, _) => { _attached = true; _feed.Changed += Changed; Refresh(); };
        DetachedFromVisualTree += (_, _) => { _attached = false; _feed.Changed -= Changed; };
        Refresh();
    }
    internal void DismissAll()
    {
        _feed.DismissAll();
        Refresh();
    }

    private void Changed(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            if (_attached) Refresh();
        }, DispatcherPriority.Background);
    }
    private void Refresh()
    {
        var all = _feed.Items;
        SetAndRaise(CanDismissAllProperty, ref _canDismissAll, all.Any(item => !item.IsActive));
        var items = all.Where(item => _filter.SelectedIndex switch
        {
            1 => item.IsActive,
            2 => item.State == ActivityState.Failed,
            _ => true
        }).ToList();
        _navigation.IsVisible = all.Count > 0;
        _page = Math.Min(_page, Math.Max(0, (items.Count - 1) / 50));
        _older.IsVisible = _newer.IsVisible = items.Count > 50;
        _pageLabel.IsVisible = items.Count > 0;
        _older.IsEnabled = (_page + 1) * 50 < items.Count; _newer.IsEnabled = _page > 0;
        var occurrences = items.Sum(item => item.Occurrences);
        _pageLabel.Text = $"{occurrences} {(occurrences == 1 ? "occurrence" : "occurrences")} · {items.Count} {(items.Count == 1 ? "activity" : "activities")}";
        if (items.Count > 50) _pageLabel.Text += $" · showing {_page * 50 + 1}–{Math.Min(items.Count, (_page + 1) * 50)}";
        var visible = items.AsEnumerable().Reverse().Skip(_page * 50).Take(50).ToArray();
        var desired = visible.Select(RowFor).ToArray();
        foreach (var id in _cache.Keys.Where(id => !visible.Any(item => item.Id == id)).ToArray()) _cache.Remove(id);
        _cancelRequested.RemoveWhere(id => !all.Any(item => item.Id == id && item.IsActive));
        if (items.Count == 0)
        {
            _rows.Children.Clear();
            _rows.Children.Add(all.Count == 0 ? _empty : GuideParts.Body("No operations match this filter."));
            return;
        }
        for (var index = 0; index < desired.Length; index++)
        {
            if (index < _rows.Children.Count && ReferenceEquals(_rows.Children[index], desired[index])) continue;
            _rows.Children.Remove(desired[index]);
            _rows.Children.Insert(index, desired[index]);
        }
        while (_rows.Children.Count > desired.Length) _rows.Children.RemoveAt(_rows.Children.Count - 1);
    }

    private Control RowFor(ActivityItem item)
    {
        if (_cache.TryGetValue(item.Id, out var cached) &&
            cached.Item with { Phase = item.Phase, Completed = item.Completed, Total = item.Total, UnitLabel = item.UnitLabel } == item)
        {
            if (cached.Item != item) cached.Loading.Update(item);
            _cache[item.Id] = (item, cached.Row, cached.Loading);
            return cached.Row;
        }

        var row = new StackPanel { [!StackPanel.SpacingProperty] = GuideParts.Space(4).ToBinding() };
        var label = new LoadingState(item);
        label[!UserControl.ForegroundProperty] = this.GetResourceObservable(item.Severity switch
        { ActivitySeverity.Error => "Tern.Danger", ActivitySeverity.Warning => "Tern.Warning", ActivitySeverity.Success => "Tern.Success", _ => "Tern.Info" }).ToBinding();
        var heading = new WrapPanel { ItemSpacing = 8 };
        heading.Children.Add(new TextBlock { Text = item.Kind, FontWeight = Avalonia.Media.FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (item.Occurrences > 1)
        {
            var count = new TextBlock { Text = $"×{item.Occurrences}", Classes = { "muted" } };
            AutomationProperties.SetName(count, $"{item.Occurrences} occurrences");
            heading.Children.Add(new Border
            {
                Child = count, CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0), BorderThickness = new Thickness(1),
                [!Border.BorderBrushProperty] = this.GetResourceObservable("Tern.Border").ToBinding()
            });
        }
        row.Children.Add(heading);
        row.Children.Add(label);
        if (item.Identity is { } identity)
            row.Children.Add(new TextBlock { Text = identity, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        if (item.Details is { Length: > 0 } details && item.ShowDetailsInline)
        {
            var explanation = new SelectableTextBlock { Text = details, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
            AutomationProperties.SetName(explanation, "Failure explanation");
            row.Children.Add(explanation);
        }
        else if (item.Details is { Length: > 0 } detailsForDisclosure)
            row.Children.Add(GuideParts.Details("Details", new TextBox
            {
                Text = detailsForDisclosure, IsReadOnly = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxHeight = 180, AcceptsReturn = true
            }));

        var actions = GuideParts.ButtonRow();
        foreach (var action in item.Actions)
        {
            var button = new Button { Content = action.Label };
            button.Click += (_, _) =>
            {
                if (_feed.Items.Any(current => current.Id == item.Id && current.Actions.Contains(action))) action.Invoke();
            };
            actions.Children.Add(button);
        }
        if (item.CanCancel && item.Cancel is { } cancel)
        {
            var button = new Button { Content = "Cancel", IsEnabled = !_cancelRequested.Contains(item.Id) };
            button.Click += (_, _) =>
            {
                if (!_cancelRequested.Add(item.Id)) return;
                button.IsEnabled = false;
                if (!_feed.Items.Any(current => current.Id == item.Id && current.CanCancel)) return;
                try { cancel(); }
                catch (ObjectDisposedException) { label.Update(item with { State = ActivityState.Completed, Phase = "This operation has already ended." }); }
            };
            actions.Children.Add(button);
        }
        if (!item.IsActive)
        {
            var dismiss = new Button { Content = "Dismiss" };
            AutomationProperties.SetName(dismiss, "Dismiss " + item.Kind);
            dismiss.Click += (_, _) => _feed.Dismiss(item.Id);
            actions.Children.Add(dismiss);
        }
        if (actions.Children.Count > 0) row.Children.Add(actions);
        var card = GuideParts.Card(row);
        _cache[item.Id] = (item, card, label);
        return card;
    }
}
