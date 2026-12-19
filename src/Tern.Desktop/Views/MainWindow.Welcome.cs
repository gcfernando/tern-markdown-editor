using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tern.App.Commands;
using Tern.App.Help;
using Avalonia.VisualTree;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private readonly StackPanel _homeRecents = new() { IsVisible = false };
    private bool _replayingWelcome;
    private bool _onboardingSession;
    private readonly HashSet<Guid> _previewedNotes = [];

    internal void FocusHome()
    {
        if (_shell.Tabs.Count != 0 || IsOverlayOpen) return;
        UpdateLayout();
        EmptyText.GetVisualDescendants().OfType<Button>().FirstOrDefault()?.Focus();
    }

    private void ConfigureWelcome()
    {
        foreach (var child in WelcomeContent().Children.ToArray())
        {
            ((Panel)child.Parent!).Children.Remove(child);
            EmptyText.Children.Add(child);
        }
        UpdateHomeVisibility();
    }

    private void UpdateHomeVisibility()
    {
        EmptyText.IsVisible = _shell.Tabs.Count == 0;
        if (EmptyText.IsVisible) RefreshHomeRecents();
    }

    private void RefreshHomeRecents()
    {
        _homeRecents.Children.Clear();
        var files = _shell.Recent.Files.OrderByDescending(file => file.LastOpenedUtc).Take(5).ToArray();
        _homeRecents.IsVisible = files.Length > 0;
        if (files.Length == 0) return;
        _homeRecents.Children.Add(GuideParts.Caption("Recent documents"));
        foreach (var file in files)
        {
            var name = Path.GetFileName(file.Path);
            var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
            row.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
            var date = GuideParts.Caption(file.LastOpenedUtc.ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture));
            Grid.SetColumn(date, 1);
            row.Children.Add(date);
            var open = new Button
            {
                Classes = { "flat" }, Content = row, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 32
            };
            AutomationProperties.SetName(open, "Open " + file.Path);
            ToolTip.SetTip(open, file.Path);
            open.Click += async (_, _) =>
            {
                await OpenDocumentPathAsync(file.Path);
                FocusVisibleContent();
            };
            _homeRecents.Children.Add(open);
        }
    }

    private StackPanel WelcomeContent()
    {
        var panel = new StackPanel { [!StackPanel.SpacingProperty] = GuideParts.Space(12).ToBinding() };
        panel.Children.Add(GuideParts.Title(_replayingWelcome ? "Tern Quick Start" : "Your writing space"));
        panel.Children.Add(GuideParts.Body("Start a note or open your files. Write in Source, then switch to Reading."));
        var choices = new WrapPanel { [!WrapPanel.ItemSpacingProperty] = GuideParts.Space(8).ToBinding(), [!WrapPanel.LineSpacingProperty] = GuideParts.Space(8).ToBinding() };
        foreach (var id in new[] { CommandIds.NewFile, CommandIds.OpenFile, CommandIds.OpenFolder, CommandIds.NewFromTemplate })
        {
            var button = new Button { Content = _shell.Registry.Commands.Single(c => c.Id == id).Title, Tag = id, MinWidth = 130, MinHeight = 36 };
            if (id == CommandIds.NewFile) button.Classes.Add("accent");
            button.Click += async (_, _) => { HideOverlay(); await RunCommandAsync(id); UpdateChrome(); };
            choices.Children.Add(button);
        }
        panel.Children.Add(choices);
        if (!_replayingWelcome) panel.Children.Add(_homeRecents);
        var example = new Grid { ColumnDefinitions = new("*,*"), [!Grid.ColumnSpacingProperty] = GuideParts.Space(24).ToBinding() };
        var sourceHeading = new TextBlock { Text = "# A heading", FontFamily = new FontFamily("Cascadia Code, Consolas, monospace"), TextWrapping = TextWrapping.Wrap };
        sourceHeading[!TextBlock.ForegroundProperty] = this.GetResourceObservable("Tern.Accent").ToBinding();
        example.Children.Add(GuideParts.Vertical(sourceHeading, new TextBlock { Text = "**Important words**", FontFamily = new FontFamily("Cascadia Code, Consolas, monospace"), TextWrapping = TextWrapping.Wrap }));
        var rendered = GuideParts.Vertical(new TextBlock { Text = "A heading", [!TextBlock.FontSizeProperty] = GuideParts.Font("Section").ToBinding(), FontWeight = FontWeight.SemiBold }, new TextBlock { Text = "Important words", FontWeight = FontWeight.Bold });
        Grid.SetColumn(rendered, 1); example.Children.Add(rendered);
        var teachingHint = GuideParts.Caption("");
        teachingHint[!TextBlock.TextProperty] = this.GetResourceObservable("Tern.QuickStartHint").ToBinding();
        var teaching = GuideParts.Card(GuideParts.Vertical(teachingHint, example));
        teaching.Tag = "quick-start-teaching";
        panel.Children.Add(teaching);
        var sample = new Button { Content = "Try a sample document" };
        sample.Click += (_, _) => OpenStarter("Practice note.md", BeginnerPractice.Text);
        var guide = new Button { Content = _shell.Registry.Commands.Single(c => c.Id == CommandIds.Help).Title, Tag = CommandIds.Help };
        guide.Click += async (_, _) => { HideOverlay(); await RunCommandAsync(CommandIds.Help); };
        panel.Children.Add(GuideParts.Caption("A little help getting started"));
        var reopen = new Button { Content = _shell.Registry.Commands.Single(c => c.Id == CommandIds.Welcome).Title, Tag = "quick-start-reopen", IsVisible = _shell.Settings.OnboardingDismissed && !_replayingWelcome };
        reopen.Click += (_, _) => ReplayWelcome();
        panel.Children.Add(new WrapPanel { [!WrapPanel.ItemSpacingProperty] = GuideParts.Space(8).ToBinding(), [!WrapPanel.LineSpacingProperty] = GuideParts.Space(8).ToBinding(), Children = { sample, guide, reopen } });
        var divider = new Border { Height = 1, Margin = new Thickness(0, 8), Tag = "quick-start-teaching" };
        divider[!Border.BackgroundProperty] = this.GetResourceObservable("Tern.Border").ToBinding();
        panel.Children.Add(divider);
        var dismiss = new Button { Content = "Hide Quick Start tips", Tag = "quick-start-teaching" };
        dismiss.Click += (_, _) => DismissOnboarding();
        panel.Children.Add(dismiss);
        return panel;
    }

    private void OpenStarter(string name, string text)
    {
        _onboardingSession = true;
        HideOverlay();
        var tab = _shell.NewDocument(text.ReplaceLineEndings(_shell.Settings.NewFileFormat.NewLineText), standalone: true);
        tab.Session.SetDraftName(name);
        UpdateChrome();
        FocusNewDocument();
    }

    private async Task ShowStarterTemplatesAsync()
    {
        HideOverlay();
        var catalog = await _shell.LoadStarterTemplatesAsync();
        if (_windowClosed) return;
        if (await new StarterTemplatesWindow(catalog.Items, catalog.Warnings, _shell.UserTemplatesDirectory)
            .ShowDialog<StarterTemplate?>(this) is not { } item) return;
        _onboardingSession = true;
        _shell.NewDocumentFromTemplate(item);
        UpdateChrome();
        FocusNewDocument();
    }

    private void ReplayWelcome()
    {
        _onboardingSession = true;
        _replayingWelcome = true;
        var close = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => { _replayingWelcome = false; HideOverlay(); UpdateFirstNoteChecklist(); };
        var content = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = WelcomeContent() };
        var frame = new Grid { RowDefinitions = new("*,Auto"), [!Grid.RowSpacingProperty] = GuideParts.Space(12).ToBinding(),
            Children = { content, close } };
        Grid.SetRow(close, 1);
        ShowOverlay(new Border { MaxWidth = 780, MaxHeight = Math.Max(180, Bounds.Height - 80),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Classes = { "card" }, Padding = new Thickness(28), Child = frame });
        UpdateLayout();
        OverlayLayer.GetVisualDescendants().OfType<Button>().FirstOrDefault()?.Focus();
        UpdateFirstNoteChecklist();
    }

    private async void DismissOnboarding()
    {
        _shell.Settings.OnboardingDismissed = true;
        _onboardingSession = false;
        _replayingWelcome = false;
        HideOverlay();
        UpdateChrome();
        await _shell.SaveSettingsAsync();
    }

    private void OnDismissChecklistClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => DismissOnboarding();

    private void UpdateFirstNoteChecklist()
    {
        FirstNoteChecklist.IsVisible = _onboardingSession && !_shell.Settings.OnboardingDismissed && _shown is not null;
        if (_shown is not { } tab) return;
        if (_shell.ViewMode != Tern.App.Settings.ViewMode.Source && ReferenceEquals(_renderedPreviewTab, tab) && tab.Session.IsCurrent(_renderedPreviewRevision))
            _previewedNotes.Add(tab.Session.Id);
        SetChecklistStep(FirstHeadingStep, "Write a heading", tab.Analysis?.Headings.Count > 0);
        SetChecklistStep(FirstPreviewStep, "Preview your note", _previewedNotes.Contains(tab.Session.Id));
        SetChecklistStep(FirstSaveStep, "Save your note", !tab.IsUntitled && !tab.IsDirty);
    }

    private static void SetChecklistStep(TextBlock step, string label, bool done)
    {
        step.Text = (done ? "✓ " : "○ ") + label;
        AutomationProperties.SetName(step, label + (done ? ", done" : ", not done"));
        AutomationProperties.SetLiveSetting(step, AutomationLiveSetting.Polite);
    }
    private void SetWelcomeDetailsVisibility()
    {
        // Dismiss only the teaching. Samples, templates and help remain useful
        // after dismissal, including in an empty workspace after a restart.
        var showDetails = !_shell.Settings.OnboardingDismissed;
        foreach (var control in EmptyText.Children.Where(control => control.Tag is "quick-start-teaching"))
            control.IsVisible = showDetails;
        foreach (var control in EmptyText.GetVisualDescendants().OfType<Button>().Where(control => control.Tag is "quick-start-reopen"))
            control.IsVisible = !showDetails;
    }

}
