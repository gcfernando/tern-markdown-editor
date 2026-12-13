using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Tern.App.Documents;
using Tern.App.Shell;
using Tern.App.Presentation;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private void UpdateProtection(DocumentTab? tab)
    {
        DocumentProblem.IsVisible = false;
        RetryRestoredDocumentButton.IsVisible = false;
        DocumentProblemDetails.IsVisible = true;
        if (tab is null) return;
        var state = DocumentProtection.For(tab, _shell.ActiveDocumentState, _shell.IsPrivateDocument(tab));
        StatusSaved.Text = state.Label;
        StatusSaved[!TextBlock.ForegroundProperty] = this.GetResourceObservable(state.Severity switch
        { ActivitySeverity.Error => "Tern.Danger", ActivitySeverity.Warning => "Tern.Warning", ActivitySeverity.Success => "Tern.Success", _ => "Tern.Muted" }).ToBinding();
        ToolTip.SetTip(StatusSaved, state.Details);
        if (tab.IsContentPending)
        {
            DocumentProblem.IsVisible = true;
            DocumentProblemDetails.IsVisible = false;
            ChangedOnDiskActions.IsVisible = false;
            RetryRestoredDocumentButton.IsVisible = !tab.IsLoadingContent;
            DocumentProblemText.Text = tab.IsLoadingContent ? "Loading the restored document…"
                : tab.ContentLoadError ?? "This restored document has not loaded.";
            return;
        }
        DocumentProblem.IsVisible = state.Severity is ActivitySeverity.Error or ActivitySeverity.Warning;
        var changed = _shell.ActiveDocumentState == DocumentState.ChangedOnDisk;
        ChangedOnDiskActions.IsVisible = changed;
        DocumentProblem[!Border.BackgroundProperty] = this.GetResourceObservable(changed ? "Tern.WarningBackground" : "Tern.ErrorBackground").ToBinding();
        var problemText = changed
            ? (tab.IsDirty ? "Changed on disk · your unsaved edits are kept" : "Changed on disk")
            : state.Label + ". Your open text is kept.";
        if (DocumentProblemText.Text != problemText) DocumentProblemText.Text = problemText;
        if (changed)
        {
            ChangedCompareButton.IsVisible = tab.IsDirty && tab.Conflict?.DiskNotLossless != true;
            ChangedKeepMineButton.IsVisible = tab.IsDirty;
        }
    }

    private async void OnRetryRestoredDocumentClick(object? sender, RoutedEventArgs e)
    {
        if (_shown is not { IsContentPending: true } tab) return;
        try { await _shell.LoadRestoredTabAsync(tab, allowOnlineOnly: true); }
        catch (Exception ex) { _shell.ReportUnexpectedError("load the restored document", ex); }
    }

    private async void OnChangedCompareClick(object? sender, RoutedEventArgs e)
    {
        if (_shown is not { } tab || _shell.IsBusy) return;
        try { await _shell.CompareWithDiskAsync(tab); }
        catch (Exception ex) { _shell.ReportUnexpectedError("compare with the version on disk", ex); }
    }

    private async void OnChangedReloadClick(object? sender, RoutedEventArgs e)
    {
        if (_shown is not { } tab || _shell.IsBusy) return;
        try { await _shell.ReloadFromDiskAsync(tab); }
        catch (Exception ex) { _shell.ReportUnexpectedError("reload from disk", ex); }
    }

    private async void OnChangedKeepMineClick(object? sender, RoutedEventArgs e)
    {
        if (_shown is not { } tab || _shell.IsBusy) return;
        try { await _shell.KeepMineAsync(tab); }
        catch (Exception ex) { _shell.ReportUnexpectedError("keep my version", ex); }
    }

    private void OnProtectionClick(object? sender, RoutedEventArgs e)
    {
        if (_shown is not { } tab) return;
        var state = DocumentProtection.For(tab, _shell.ActiveDocumentState, _shell.IsPrivateDocument(tab));
        var words = CurrentDocumentAnalysis(tab) is { } analysis ? $"{analysis.WordCount:N0} words" : "Word count unavailable";
        var details = new TextBox { Text = state.Details + $"\n{words} · Markdown profile: {tab.Profile.DisplayName()}" + (tab.SourceUrl is null ? "" : "\n" + (tab.IsCachedSource ? "Cached copy. " : "") + "Edits never update the source website.\n" + string.Join("\n", tab.SourceWarnings)), IsReadOnly = true, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxHeight = 260 };
        var close = new Button { Content = "Close" };
        close.Click += (_, _) => HideOverlay();
        var retry = new Button { Content = "Retry save", IsEnabled = !tab.IsReadOnly && !_shell.IsBusy };
        var copy = new Button { Content = "Save as…", IsEnabled = !tab.IsContentPending && !_shell.IsBusy };
        var recovery = new Button { Content = "Retry recovery checkpoint", IsVisible = tab.RecoveryError is not null && !_shell.IsPrivateDocument(tab), IsEnabled = !_shell.IsBusy };
        recovery.Click += async (_, _) => { if (!_shell.Tabs.Contains(tab) || _shell.IsBusy) return; HideOverlay(); await _shell.RetryRecoveryAsync(tab); };
        retry.Click += async (_, _) => { if (!_shell.Tabs.Contains(tab) || _shell.IsBusy) return; HideOverlay(); await _shell.SaveTabAsync(tab); };
        copy.Click += async (_, _) => { if (!_shell.Tabs.Contains(tab) || _shell.IsBusy) return; HideOverlay(); await _shell.SaveTabAsAsync(tab); };
        var latest = new Button { Content = "Fetch latest from URL…", IsVisible = tab.SourceUrl is not null };
        var profile = new Button { Content = "Change Markdown profile…" };
        profile.Click += (_, args) => { if (!ReferenceEquals(tab, _shown)) return; HideOverlay(); OnProfileClick(profile, args); };
        latest.Click += async (_, _) =>
        {
            if (!RequireNetwork() || !_shell.Tabs.Contains(tab) || tab.SourceUrl is not { } url) return;
            var revision = tab.Session.Revision;
            HideOverlay();
            var window = new OpenUrlWindow(CreateOnlineLoader(), url, cacheRoot: Services.MarkdownUrlCache.Root(_shell.Paths.StateDirectory), activities: _shell.Activities);
            if (await window.ShowDialog<Services.MarkdownUrlDocument?>(this) is not { } result) return;
            if (!_shell.Tabs.Contains(tab) || tab.SourceUrl != url || !tab.Session.IsCurrent(revision))
            { _shell.StatusMessage = "The source note changed during refresh. Your edits were kept; reopen Fetch latest to review a new copy."; return; }
            if (window.DownloadRequested) await DownloadUrlDocumentAsync(result);
            else await OpenUrlDocumentAsync(result, DuplicateOpenBehavior.Ask);
        };
        var body = new StackPanel { [!StackPanel.SpacingProperty] = GuideParts.Space(12).ToBinding(), Children =
        { new TextBlock { Text = tab.DisplayName + " · " + state.Label, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, details,
          GuideParts.ButtonRow(recovery, copy, latest, profile) } };
        var scroll = new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var actions = GuideParts.Actions(retry, close);
        var panel = new Grid { Margin = new Thickness(20), RowDefinitions = new("*,Auto"),
            [!Grid.RowSpacingProperty] = GuideParts.Space(12).ToBinding(), Children = { scroll, actions } };
        Grid.SetRow(actions, 1);
        ShowOverlay(new Border { MaxWidth = 640, MaxHeight = Math.Max(160, Bounds.Height - 100), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Classes = { "card" }, Child = panel });
        close.Focus();
    }
}
