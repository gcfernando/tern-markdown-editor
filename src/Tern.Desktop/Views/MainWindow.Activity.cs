using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Tern.App.Shell;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private int _activityRefreshPending;
    private void OnActivityClick(object? sender, RoutedEventArgs e)
    {
        var close = new Button { Content = "Close activity", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        AutomationProperties.SetName(close, "Close activity");
        close.Click += (_, _) => HideOverlay();
        var dismiss = new Button { Content = "Dismiss All", Classes = { "accent" } };
        ToolTip.SetTip(dismiss, "Dismiss all finished activities");
        var help = new Button { Content = "Activity help" };
        help.Click += (_, _) => HelpWindow.ShowFor(this, () => CreateHelpWindow(), "controls.activity");
        var actions = GuideParts.Actions(dismiss, close, help);
        var title = GuideParts.Title("Session activity");
        var activity = new ActivityPresenter(_shell.Activities);
        dismiss.Click += (_, _) => activity.DismissAll();
        dismiss[!Button.IsEnabledProperty] = activity.GetObservable(ActivityPresenter.CanDismissAllProperty).ToBinding();
        var panel = new Grid { [!Grid.RowSpacingProperty] = GuideParts.Space(12).ToBinding(), Margin = new Thickness(20),
            RowDefinitions = new("Auto,*,Auto"), Children = { title, activity, actions } };
        Grid.SetRow(activity, 1);
        Grid.SetRow(actions, 2);
        var card = new Border { Width = Math.Min(600, Math.Max(200, Bounds.Width - 48)), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, MaxHeight = Math.Max(160, Bounds.Height - 160), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Child = panel, Classes = { "card" } };
        void FitCard(object? _, SizeChangedEventArgs __)
        {
            card.Width = Math.Min(600, Math.Max(200, Bounds.Width - 48));
            card.MaxHeight = Math.Max(160, Bounds.Height - 160);
        }
        SizeChanged += FitCard;
        card.DetachedFromVisualTree += (_, _) => SizeChanged -= FitCard;
        ShowOverlay(card);
        close.Focus();
    }

    private void OnActivityChanged(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _activityRefreshPending, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _activityRefreshPending, 0);
            if (_windowClosed) return;
            var items = _shell.Activities.Items;
            var active = items.Count(item => item.IsActive);
            var errors = items.Where(item => !item.IsActive && item.Severity == ActivitySeverity.Error).Sum(item => item.Occurrences);
            var warnings = items.Where(item => !item.IsActive && item.Severity == ActivitySeverity.Warning).Sum(item => item.Occurrences);
            var information = items.Sum(item => item.Occurrences) - active - errors - warnings;
            ActivityLabel.Text = active > 0 ? $"Working ({active})" : "Activity";
            ActivityErrors.Text = errors.ToString();
            ActivityWarnings.Text = warnings.ToString();
            ActivityInfo.Text = information.ToString();
            var summary = $"{errors} errors, {warnings} warnings, {information} informational messages, {active} in progress";
            AutomationProperties.SetName(ActivityButton, "Session activity. " + summary);
            ToolTip.SetTip(ActivityButton, "Open activity. " + summary);
        }, DispatcherPriority.Background);
    }

}
