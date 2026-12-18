using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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
    private const int PersistentScrollbarThreshold = 10;
    private readonly TextBlock _summary = new();
    private readonly ScrollViewer _cards = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private int _refreshQueued;
    private bool _attached;
    private readonly Dictionary<Guid, (ActivityItem Item, Control Row, LoadingState Loading)> _cache = [];
    private readonly HashSet<Guid> _cancelRequested = [];
    private readonly StackPanel _empty;
    private enum ActivityFilter { All, Information, Warning, Errors }
    private readonly ComboBox _filter = new()
    {
        ItemsSource = Enum.GetValues<ActivityFilter>(),
        SelectedItem = ActivityFilter.All,
        HorizontalAlignment = HorizontalAlignment.Right
    };

    public ActivityPresenter(ActivityFeed feed)
    {
        _feed = feed;
        _empty = GuideParts.Vertical(GuideParts.Title("No activity yet"),
            GuideParts.Body("Progress, completed operations and errors appear here as you work."));
        AutomationProperties.SetName(_filter, "Filter session activity");
        AutomationProperties.SetName(_cards, "Activity cards");
        _cards.Content = _rows;
        _filter.SelectionChanged += (_, _) =>
        {
            _cards.Offset = default;
            Refresh();
        };
        var content = new Grid { RowDefinitions = new("Auto,Auto,*"), [!Grid.RowSpacingProperty] = GuideParts.Space(8).ToBinding(),
            Children = { _filter, _summary, _cards } };
        Grid.SetRow(_summary, 1);
        Grid.SetRow(_cards, 2);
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
        SetAndRaise(CanDismissAllProperty, ref _canDismissAll, all.Any(item => item.CanDismiss));
        // A grouped card represents its latest occurrence. Break equal timestamps by feed order.
        var filter = _filter.SelectedItem;
        var items = all.Reverse().Where(item => filter switch
        {
            ActivityFilter.Information => item.Severity is ActivitySeverity.Neutral or ActivitySeverity.Success,
            ActivityFilter.Warning => item.Severity == ActivitySeverity.Warning,
            ActivityFilter.Errors => item.Severity == ActivitySeverity.Error,
            _ => true
        }).OrderByDescending(item => item.Finished ?? item.Started).ToArray();

        var persistent = items.Length >= PersistentScrollbarThreshold;
        // Keep the theme's non-overlay scrollbar so even short lists reserve space when they overflow.
        _cards.VerticalScrollBarVisibility = persistent ? ScrollBarVisibility.Visible : ScrollBarVisibility.Auto;
        _summary.IsVisible = items.Length > 0;
        var occurrences = items.Sum(item => item.Occurrences);
        _summary.Text = $"{occurrences} {(occurrences == 1 ? "occurrence" : "occurrences")} · {items.Length} {(items.Length == 1 ? "activity" : "activities")}";
        var desired = items.Select(RowFor).ToArray();
        var visible = items.Select(item => item.Id).ToHashSet();
        foreach (var id in _cache.Keys.Where(id => !visible.Contains(id)).ToArray()) _cache.Remove(id);
        _cancelRequested.RemoveWhere(id => !all.Any(item => item.Id == id && item.IsActive));
        if (items.Length == 0)
        {
            _rows.Children.Clear();
            _rows.Children.Add(all.Count == 0 ? _empty : GuideParts.Body("No activities match this filter."));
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
            if (action.ToolTip is not null) ToolTip.SetTip(button, action.ToolTip);
            if (action.AccessibleName is not null) AutomationProperties.SetName(button, action.AccessibleName);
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
        if (item.CanDismiss)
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
