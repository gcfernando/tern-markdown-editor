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
        if (tab is null) return;
        var state = UpdateDocumentNotice(tab);
        StatusSaved.Text = state.Label;
        StatusSaved[!TextBlock.ForegroundProperty] = this.GetResourceObservable(state.Severity switch
        { ActivitySeverity.Error => "Tern.Danger", ActivitySeverity.Warning => "Tern.Warning", ActivitySeverity.Success => "Tern.Success", _ => "Tern.Muted" }).ToBinding();
        ToolTip.SetTip(StatusSaved, state.Details);
    }

    private DocumentProtection UpdateDocumentNotice(DocumentTab tab)
    {
        var documentState = _shell.GetDocumentState(tab);
        var state = DocumentProtection.For(tab, documentState, _shell.IsPrivateDocument(tab));
        if (!tab.IsContentPending && state.Severity is not (ActivitySeverity.Warning or ActivitySeverity.Error))
        {
            _shell.Activities.ClearDocumentNotice(tab);
            return state;
        }

        var actions = new List<BannerAction>();
        string phase;
        if (tab.IsContentPending)
        {
            phase = tab.IsLoadingContent ? "Loading the restored document…"
                : tab.ContentLoadError ?? "This restored document has not loaded.";
            if (!tab.IsLoadingContent)
                actions.Add(new("Load document", () => Run("load the restored document", () => _shell.LoadRestoredTabAsync(tab, allowOnlineOnly: true))));
        }
        else
        {
            phase = state.Label + ". Your open text is kept.";
            if (documentState == DocumentState.ChangedOnDisk)
            {
                if (state.Severity != ActivitySeverity.Error)
                    phase = tab.IsDirty ? "Changed on disk · your unsaved edits are kept" : "Changed on disk";
                if (tab.IsDirty && tab.Conflict?.DiskNotLossless != true)
                    actions.Add(new("Compare…", () => Run("compare with the version on disk", () => _shell.CompareWithDiskAsync(tab)))
                    { ToolTip = "Review your version and the disk version side by side", AccessibleName = "Compare my version with the version on disk" });
                actions.Add(new("Reload", () => Run("reload from disk", () => _shell.ReloadFromDiskAsync(tab)))
                { ToolTip = "Replace the editor text with the version on disk", AccessibleName = "Reload the version on disk" });
                if (tab.IsDirty)
                    actions.Add(new("Keep mine", () => Run("keep my version", () => _shell.KeepMineAsync(tab)))
                    { ToolTip = "Replace the file on disk with your version; the previous disk version may be kept in History unless this workspace is Private",
                      AccessibleName = "Keep my version and replace the file on disk" });
            }
            actions.Add(new("Details / save copy…", () => { if (Activate()) ShowProtection(tab); }));
        }
        _shell.Activities.SetDocumentNotice(tab, phase, state.Severity, actions);
        return state;

        bool Activate()
        {
            if (!_shell.Tabs.Contains(tab)) return false;
            HideOverlay();
            if (_shell.ActiveTab != tab) _shell.SelectTab(tab, TabActivationReason.User);
            return ReferenceEquals(tab, _shell.ActiveTab);
        }

        async void Run(string operation, Func<Task> execute)
        {
            try { if (!_shell.IsBusy && Activate()) await execute(); }
            catch (Exception ex) { _shell.ReportUnexpectedError(operation, ex); }
        }
    }

    private void OnProtectionClick(object? sender, RoutedEventArgs e)
    {
        if (_shown is { } tab) ShowProtection(tab);
    }

    private void ShowProtection(DocumentTab tab)
    {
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
