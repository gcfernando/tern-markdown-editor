using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private int _activityRefreshPending;
    private void OnActivityClick(object? sender, RoutedEventArgs e)
    {
        var close = new Button { Content = "Close activity" };
        close.Click += (_, _) => HideOverlay();
        var title = new TextBlock { Text = "Activity · this session", FontWeight = Avalonia.Media.FontWeight.SemiBold };
        var activity = new ActivityPresenter(_shell.Activities, async id => { HideOverlay(); await RunCommandAsync(id); });
        var panel = new Grid { [!Grid.RowSpacingProperty] = GuideParts.Space(12).ToBinding(), Margin = new Thickness(20),
            RowDefinitions = new("Auto,*,Auto"), Children = { title, activity, close } };
        Grid.SetRow(activity, 1);
        Grid.SetRow(close, 2);
        var card = new Border { Width = Math.Min(600, Math.Max(200, Bounds.Width - 48)), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, MaxHeight = Math.Max(160, Bounds.Height - 160), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Child = panel, Classes = { "card" } };
        void FitCard(object? _, SizeChangedEventArgs __) => card.MaxHeight = Math.Max(160, Bounds.Height - 160);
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
            var active = items.Count(i => i.IsActive);
            var failures = items.Count(i => i.State == Tern.App.Shell.ActivityState.Failed);
            ActivityButton.Content = active > 0 ? $"Working ({active})" : failures > 0 ? $"Activity · {failures} failed" : "Activity";
        }, DispatcherPriority.Background);
    }

    private void ApplyStatusSeverity()
    {
        var severity = _shell.StatusSeverity;
        AutomationProperties.SetLiveSetting(StatusMessage, severity == Tern.App.Shell.StatusSeverity.Error
            ? Avalonia.Automation.AutomationLiveSetting.Assertive : Avalonia.Automation.AutomationLiveSetting.Polite);
        var key = severity switch
        {
            Tern.App.Shell.StatusSeverity.Error => "Tern.Danger",
            Tern.App.Shell.StatusSeverity.Warning => "Tern.Warning",
            Tern.App.Shell.StatusSeverity.Success => "Tern.Success",
            _ when _shell.StatusMessage is "Ready" or "" => null,
            _ => "Tern.Info",
        };
        StatusGlyph.IsVisible = key is not null;
        StatusGlyph.Text = severity switch
        {
            Tern.App.Shell.StatusSeverity.Error => "×",
            Tern.App.Shell.StatusSeverity.Warning => "!",
            Tern.App.Shell.StatusSeverity.Success => "✓",
            _ => "i",
        };
        if (key is not null)
        {
            StatusMessage[!TextBlock.ForegroundProperty] = this.GetResourceObservable(key).ToBinding();
            StatusGlyph[!TextBlock.ForegroundProperty] = this.GetResourceObservable(key).ToBinding();
        }
        else StatusMessage.ClearValue(TextBlock.ForegroundProperty);
    }

    private void RefreshNotificationBanner()
    {
        if (_windowClosed) return;
        var banner = _shell.Banner;
        _bannerMotion!.SetVisible(banner is not null);
        NotificationBannerActions.Children.Clear();
        if (banner is null) return;
        NotificationBannerText.Text = banner.Text;
        AutomationProperties.SetLiveSetting(NotificationBannerText, banner.Severity == Tern.App.Shell.StatusSeverity.Error
            ? Avalonia.Automation.AutomationLiveSetting.Assertive : Avalonia.Automation.AutomationLiveSetting.Polite);
        NotificationBanner[!Border.BackgroundProperty] = this.GetResourceObservable(
            banner.Severity switch
            {
                Tern.App.Shell.StatusSeverity.Error => "Tern.ErrorBackground",
                Tern.App.Shell.StatusSeverity.Warning => "Tern.WarningBackground",
                Tern.App.Shell.StatusSeverity.Success => "Tern.SuccessBackground",
                _ => "Tern.InfoBackground",
            }).ToBinding();
        foreach (var action in banner.Actions)
        {
            var button = new Button { Content = action.Label };
            button.Click += (_, _) => action.Invoke();
            NotificationBannerActions.Children.Add(button);
        }
    }

    private void OnDismissBannerClick(object? sender, RoutedEventArgs e) => _shell.DismissBanner();

    private void WireStatusHold()
    {
        void Hold(bool value) => _shell.IsStatusHeld = value;
        StatusMessageButton.PointerEntered += (_, _) => Hold(true);
        StatusMessageButton.PointerExited += (_, _) => Hold(StatusMessageButton.IsKeyboardFocusWithin);
        StatusMessageButton.GotFocus += (_, _) => Hold(true);
        StatusMessageButton.LostFocus += (_, _) => Hold(StatusMessageButton.IsPointerOver);
    }
}
