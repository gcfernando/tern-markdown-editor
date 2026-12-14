using Avalonia.Controls;
using Avalonia.Interactivity;
using Tern.Desktop.Services;
using Tern.App.Documents;
using Tern.App.Shell;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private DocumentTab? _referencePinnedTab;

    internal void ToggleReferencePane()
    {
        var show = !ReferencePane.IsVisible;
        _referenceRequested = show;
        _preferredPane = show ? ResponsivePane.Reference : ResponsivePane.None;
        if (show && ReferenceTabs.SelectedItem is null)
            ReferenceTabs.SelectedItem = _shell.ActiveTab;
        UpdateResponsiveLayout();
        if (show && ReferencePane.IsVisible) ReferenceEditor.Focus();
        else
        {
            if (show) _shell.StatusMessage = "Not enough room for Reference. Enlarge the window or hide another pane.";
            Editor.Focus();
        }
        RefreshMenuState();
    }

    private void OnCloseReferenceClick(object? sender, RoutedEventArgs e) => ToggleReferencePane();

    private void OnReferenceResizeCompleted(object? sender, RoutedEventArgs e)
    {
        var total = ContentGrid.Bounds.Width + ReferencePane.Bounds.Width;
        if (total > 0) _referenceShare = Math.Clamp(ReferencePane.Bounds.Width / total, .1, .9);
        UpdateResponsiveLayout();
    }

    private async void OnReferenceTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_referencePinnedTab is not null) _referencePinnedTab.PreventAutomaticUnload = false;
        var tab = ReferenceTabs.SelectedItem as DocumentTab;
        _referencePinnedTab = tab;
        if (tab is not null) tab.PreventAutomaticUnload = true;
        RefreshLongLineWrapping();
        ReferenceEditor.Document = new AvaloniaEdit.Document.TextDocument();
        if (tab is null) return;
        try
        {
            if (tab.IsContentPending && !await _shell.LoadRestoredTabAsync(tab))
            {
                if (!_windowClosed && ReferenceEquals(ReferenceTabs.SelectedItem, tab))
                    _shell.SetStatus(tab.ContentLoadError ?? "The reference document could not be loaded.", StatusSeverity.Warning);
                return;
            }
            if (!_windowClosed && _shell.Tabs.Contains(tab) && ReferenceEquals(ReferenceTabs.SelectedItem, tab))
            {
                _ = ContextFor(tab);
                RefreshLongLineWrapping();
                ReferenceEditor.Document = ContextFor(tab).Buffer.Document;
            }
        }
        catch (Exception ex) { _shell.ReportUnexpectedError("load the reference document", ex); }
    }

    private void RefreshLongLineWrapping()
    {
        var source = _shown is not null && _contexts.TryGetValue(_shown, out var sourceContext) ? sourceContext : null;
        var reference = _referencePinnedTab is not null && _contexts.TryGetValue(_referencePinnedTab, out var referenceContext) ? referenceContext : null;
        var sourceLong = source?.Buffer.HasLongLines == true;
        var referenceLong = reference?.Buffer.HasLongLines == true;
        var wrap = _shell.Settings.WordWrap;
        Editor.WordWrap = wrap && (!sourceLong || source?.WrapLongSourceLines == true);
        ReferenceEditor.WordWrap = wrap && (!referenceLong || reference?.WrapLongReferenceLines == true);
        Editor.HorizontalScrollBarVisibility = Editor.WordWrap ? Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        ReferenceEditor.HorizontalScrollBarVisibility = ReferenceEditor.WordWrap ? Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled : Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        SourceLongLineBanner.IsVisible = wrap && sourceLong;
        ReferenceLongLineBanner.IsVisible = wrap && referenceLong;
        SourceLongLineMessage.Text = source?.WrapLongSourceLines == true
            ? "Wrapping very long lines may slow Source."
            : "Very long lines use horizontal scrolling to keep Source responsive.";
        ReferenceLongLineMessage.Text = reference?.WrapLongReferenceLines == true
            ? "Wrapping very long lines may slow Reference."
            : "Very long lines use horizontal scrolling to keep Reference responsive.";
        SourceLongLineToggle.Content = source?.WrapLongSourceLines == true ? "Use scrolling" : "Wrap anyway";
        ReferenceLongLineToggle.Content = reference?.WrapLongReferenceLines == true ? "Use scrolling" : "Wrap anyway";
        Avalonia.Automation.AutomationProperties.SetName(SourceLongLineToggle, $"{SourceLongLineToggle.Content} in Source");
        Avalonia.Automation.AutomationProperties.SetName(ReferenceLongLineToggle, $"{ReferenceLongLineToggle.Content} in Reference");
    }

    private void OnSourceLongLineToggle(object? sender, RoutedEventArgs e)
    {
        if (_shown is null || !_contexts.TryGetValue(_shown, out var context)) return;
        context.WrapLongSourceLines = !context.WrapLongSourceLines;
        RefreshLongLineWrapping();
    }

    private void OnReferenceLongLineToggle(object? sender, RoutedEventArgs e)
    {
        if (_referencePinnedTab is null || !_contexts.TryGetValue(_referencePinnedTab, out var context)) return;
        context.WrapLongReferenceLines = !context.WrapLongReferenceLines;
        RefreshLongLineWrapping();
    }
}
