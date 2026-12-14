using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Tern.App.Commands;
using Tern.Desktop.Themes;
using Tern.Markdown;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private readonly List<Control> _formatControls = [];
    private readonly List<MenuItem> _formatOverflow = [];
    private bool _taskActivationBusy;
    private string? _styleLine;
    private IReadOnlyList<CharacterStyle> _characterStyles = [];

    private void OnFormatOpened(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem format || !ReferenceEquals(e.Source, format)) return;
        RefreshAuthoringState();
        var lines = new List<string>();
        if (HasValidAuthoringSelection())
        {
            var first = Editor.Document.GetLineByOffset(Editor.SelectionStart);
            var last = Editor.Document.GetLineByOffset(Editor.SelectionStart + Math.Max(0, Editor.SelectionLength - 1));
            for (var line = first; line is not null && line.LineNumber <= last.LineNumber; line = line.NextLine)
                lines.Add(Editor.Document.GetText(line));
        }
        foreach (var item in format.Items.OfType<MenuItem>())
        {
            switch (item.Tag)
            {
                case CommandIds.Bold: item.IsChecked = AuthoringBold.IsChecked == true; break;
                case CommandIds.Italic: item.IsChecked = AuthoringItalic.IsChecked == true; break;
                case CommandIds.Strikethrough: item.IsChecked = MarkedSelection("~~"); break;
                case CommandIds.InlineCode: item.IsChecked = MarkedSelection("`"); break;
                case CommandIds.ToggleBullet: item.IsChecked = AllPrefix(LinePrefix.Bullet); break;
                case CommandIds.ToggleNumbered: item.IsChecked = AllPrefix(LinePrefix.Numbered); break;
                case CommandIds.ToggleTask: item.IsChecked = AllPrefix(LinePrefix.Task); break;
                case CommandIds.ToggleQuote: item.IsChecked = AllPrefix(LinePrefix.Quote); break;
            }
            foreach (var style in item.Items.OfType<MenuItem>())
            {
                var level = style.Tag switch { CommandIds.Paragraph => 0, CommandIds.Heading1 => 1,
                    CommandIds.Heading2 => 2, CommandIds.Heading3 => 3, CommandIds.Heading4 => 4, CommandIds.Heading5 => 5, CommandIds.Heading6 => 6, _ => -1 };
                if (level >= 0) style.IsChecked = lines.Count > 0 && lines.All(line => Formatting.HeadingLevel(line) == level);
            }
        }
        bool AllPrefix(LinePrefix kind) => lines.Count > 0 && lines.All(line => Formatting.HasLinePrefix(line, kind));
    }

    private async void OnStyledSourceClick(object? sender, RoutedEventArgs e)
    {
        _shell.Settings.HybridSourceEnabled = StyledSource.IsChecked == true;
        RefreshHybridSource(force: true);
        Editor.Focus();
        await _shell.SaveSettingsAsync();
    }

    private void OnSourceWidthClick(object? sender, RoutedEventArgs e)
    {
        SetMode(_shell.ViewMode == Tern.App.Settings.ViewMode.Source ? Tern.App.Settings.ViewMode.Split : Tern.App.Settings.ViewMode.Source);
        Editor.Focus();
    }

    private void ConfigureAuthoringToolbar()
    {
        var headings = new MenuFlyout();
        foreach (var (title, id) in new[] { ("Normal text", CommandIds.Paragraph), ("Heading 1 · title", CommandIds.Heading1), ("Heading 2 · section", CommandIds.Heading2), ("Heading 3 · subsection", CommandIds.Heading3), ("Heading 4", CommandIds.Heading4), ("Heading 5", CommandIds.Heading5), ("Heading 6", CommandIds.Heading6) })
        {
            var item = FormatMenu(title, id); headings.Items.Add(item);
        }
        HeadingAction.Flyout = headings;
        var more = new MenuFlyout();
        foreach (var (title, id) in new[]
        {
            ("Normal text", CommandIds.Paragraph), ("Heading 1 · title", CommandIds.Heading1), ("Heading 2 · section", CommandIds.Heading2), ("Heading 3 · subsection", CommandIds.Heading3), ("Heading 4", CommandIds.Heading4), ("Heading 5", CommandIds.Heading5), ("Heading 6", CommandIds.Heading6),
            ("Bullet list", CommandIds.ToggleBullet), ("Numbered list", CommandIds.ToggleNumbered), ("Checklist", CommandIds.ToggleTask),
            ("Insert link…", CommandIds.InsertLink), ("Insert image…", CommandIds.InsertImage), ("Insert table…", CommandIds.InsertTable),
            ("Code block", CommandIds.InsertCodeBlock), ("Strikethrough", CommandIds.Strikethrough), ("Horizontal rule", CommandIds.InsertRule), ("Write with AI…", CommandIds.AskAI)
        })
        {
            var item = FormatMenu(title, id); more.Items.Add(item); _formatOverflow.Add(item);
        }
        AuthoringMore.Flyout = more;
        ConfigureTableEditing();
        AuthoringToolbar.SizeChanged += (_, _) => RefreshAuthoringState();
        PreviewHost.SizeChanged += (_, _) => RefreshAuthoringState();
        _formatControls.AddRange(AuthoringExtras.Children.OfType<Control>());
        _formatControls.Add(AuthoringBold); _formatControls.Add(AuthoringItalic);
        RefreshAuthoringState();
    }

    private MenuItem FormatMenu(string title, string id)
    {
        var item = new MenuItem { Header = title, Tag = id };
        AutomationProperties.SetName(item, title);
        item.Click += OnMenuCommandClick;
        _formatControls.Add(item);
        return item;
    }

    private void RefreshAuthoringState()
    {
        if (AuthoringToolbar is null) return;
        var width = AuthoringToolbar.Bounds.Width;
        ReadingNavActions.IsVisible = PreviewHost.Bounds.Width >= 500 * _shell.Settings.UiScale * DensityMetrics.BreakpointFactor;
        ReadingFlyoutNav.IsVisible = !ReadingNavActions.IsVisible;
        ReadingPaneLabel.IsVisible = !_shortScreen && PreviewHost.Bounds.Width >= 700 * _shell.Settings.UiScale * DensityMetrics.BreakpointFactor;
        AuthoringExtras.IsVisible = !_shortScreen && width >= 700 * _shell.Settings.UiScale * DensityMetrics.BreakpointFactor;
        HeadingAction.IsVisible = width >= 360 * _shell.Settings.UiScale * DensityMetrics.BreakpointFactor;
        SourceWidthButton.Content = _shell.ViewMode == Tern.App.Settings.ViewMode.Source ? "Show split" : "Expand Source";
        var context = CurrentCommandContext();
        foreach (var control in _formatControls)
        {
            if (control.Tag is not string id) continue;
            control.IsEnabled = CanRunCommand(id, context);
            ToolTip.SetTip(control, CommandHint(id));
            if (control is MenuItem item) item.InputGesture = DesktopGesture(_shell.Registry.GetGesture(id));
        }
        foreach (var item in _formatOverflow)
        {
            var id = item.Tag as string;
            item.IsVisible = id switch
            {
                CommandIds.Strikethrough or CommandIds.InsertRule or CommandIds.AskAI => true,
                CommandIds.Paragraph or CommandIds.Heading1 or CommandIds.Heading2 or CommandIds.Heading3 or CommandIds.Heading4 or CommandIds.Heading5 or CommandIds.Heading6 => !HeadingAction.IsVisible,
                _ => !AuthoringExtras.IsVisible
            };
        }
        SourceReadOnlyBadge.IsVisible = _shown?.IsReadOnly == true;
        AuthoringBold.IsChecked = MarkedSelection("**");
        AuthoringItalic.IsChecked = MarkedSelection("*");
        HeadingAction.Content = "Normal text";
        StyledSource.IsChecked = _shell.Settings.HybridSourceEnabled;
        TableActions.IsVisible = CurrentTable() is not null;
        if (HasValidAuthoringSelection() && !Editor.SelectedText.Contains('\n'))
        {
            var line = Editor.Document.GetLineByOffset(Editor.SelectionStart);
            var level = Formatting.HeadingLevel(Editor.Document.GetText(line));
            if (level > 0) HeadingAction.Content = "Heading " + level;
        }
    }

    private bool MarkedSelection(string marker)
    {
        if (!HasValidAuthoringSelection() || Editor.SelectedText.Contains('\n')) return false;
        var selected = Editor.SelectedText;
        if (selected.Length > marker.Length * 2 && selected.StartsWith(marker, StringComparison.Ordinal) && selected.EndsWith(marker, StringComparison.Ordinal)) return true;
        var start = Editor.SelectionStart;
        var end = start + Editor.SelectionLength;
        var document = Editor.Document;
        var line = document.GetLineByOffset(start);
        if (line.Length <= 8192)
        {
            var text = document.GetText(line);
            if (_styleLine != text) { _styleLine = text; _characterStyles = CharacterStyle.ReadLine(text); }
            if (_characterStyles.Any(style => style.Covers(start - line.Offset, end - line.Offset)))
                return _characterStyles.Any(style => style.Marker == marker && style.Covers(start - line.Offset, end - line.Offset));
        }
        return start >= marker.Length && end + marker.Length <= document.TextLength
            && document.GetText(start - marker.Length, marker.Length) == marker
            && document.GetText(end, marker.Length) == marker;
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(true, nameof(_shown))]
    private bool HasValidAuthoringSelection() => _shown is { IsContentPending: false } && Editor.Document is { } document
        && Editor.SelectionStart >= 0 && Editor.SelectionLength >= 0
        && Editor.SelectionStart <= document.TextLength - Editor.SelectionLength
        && document.TextLength == _shown.Session.Buffer.Length;

    private void UpdateCurrentSection(int? readingLine = null)
    {
        if (OutlineCurrent is null) return;
        var line = readingLine ?? (_shell.ViewMode == Tern.App.Settings.ViewMode.Reading ? CurrentReadingLine : Editor.TextArea.Caret.Line);
        var section = _shown is { } tab ? CurrentDocumentAnalysis(tab)?.Headings.LastOrDefault(h => h.Line <= line) : null;
        OutlineCurrent.Text = _shown is { } shown && CurrentDocumentAnalysis(shown) is null ? "Outline unavailable"
            : section is null ? "Beginning of document" : "Current section · " + section.Text;
    }

    private async void OnSyncScrollingClick(object? sender, RoutedEventArgs e)
    {
        _shell.Settings.SyncScroll = SyncScrollingCheck.IsChecked == true;
        await _shell.SaveSettingsAsync();
    }

    private async void OnReadingWidthClick(object? sender, RoutedEventArgs e)
    {
        _shell.Settings.PreviewFullWidth = FullReadingWidthCheck.IsChecked == true;
        Preview.UseFullWidth = _shell.Settings.PreviewFullWidth;
        UpdateBrowserAppearance();
        await _shell.SaveSettingsAsync();
    }
}
