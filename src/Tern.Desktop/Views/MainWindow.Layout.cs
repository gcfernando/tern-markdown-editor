using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Tern.App.Commands;
using Tern.Desktop.Themes;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private bool _inspectorForcedCompact;
    private bool _libraryAutoCollapsed;
    private bool _libraryForcedOpen;
    private bool _librarySpaceSuppressed;
    private double _libraryDisplayWidth;
    private bool _previewSpaceSuppressed;
    private bool _referenceRequested;
    private ResponsivePane _preferredPane;
    private double _referenceShare = 1d / 3;
    private bool _shortScreen;
    private SurfaceMotion? _libraryMotion;
    private SurfaceMotion? _inspectorMotion;
    private SurfaceMotion? _bannerMotion;
    private SurfaceMotion? _statusMotion;

    private void ConfigureSurfaceMotion()
    {
        _libraryMotion = new(Sidebar, ChromeMotionLayer, ReturnFromChrome);
        _inspectorMotion = new(RightPanel, ChromeMotionLayer, ReturnFromChrome);
        _bannerMotion = new(NotificationBanner, ChromeMotionLayer, ReturnFromChrome);
        _statusMotion = new(StatusMessage, ChromeMotionLayer, ReturnFromChrome);
        MotionPolicy.Changed += OnMotionPolicyChanged;
    }

    private void ReturnFromChrome()
    {
        if (_shown is null) NewTabButton.Focus();
        else FocusVisibleContent();
    }

    private void OnMotionPolicyChanged(object? sender, EventArgs e)
    {
        _libraryMotion?.Cancel();
        _inspectorMotion?.Cancel();
        _bannerMotion?.Cancel();
        _statusMotion?.Cancel();
    }

    internal bool LibraryAutoCollapsed => _libraryAutoCollapsed;
    internal bool IsShortScreen => _shortScreen;
    private double EffectiveWidth => Bounds.Width > 0 ? Bounds.Width : Width;
    private double EffectiveHeight => Bounds.Height > 0 ? Bounds.Height : Height;

    // Below ~1000 effective px the Library collapses; the Expand Library button and its shortcut still toggle it.
    private void ApplyLibraryVisibility()
    {
        var shown = _shell.Settings.SidebarVisible && (!_libraryAutoCollapsed || _libraryForcedOpen) && !_librarySpaceSuppressed;
        _libraryMotion!.SetVisible(shown);
        Body.ColumnDefinitions[0].Width = shown ? new GridLength(_libraryDisplayWidth > 0 ? _libraryDisplayWidth : _shell.Settings.SidebarWidth) : new GridLength(0);
    }

    private void UpdateResponsiveLayout()
    {
        if (_windowClosed) return;
        var scale = ThemeMetrics.LayoutScale(_shell.Settings);
        var width = EffectiveWidth;
        var height = EffectiveHeight;
        var collapse = WindowSizing.IsCompactWidth(width, scale);
        if (collapse != _libraryAutoCollapsed)
        {
            _libraryAutoCollapsed = collapse;
        }
        var short_ = WindowSizing.IsShortHeight(height, scale);
        _shortScreen = short_;
        DocumentFrame.Classes.Set("short", short_);
        // On very short windows the Format menu replaces the toolbar so the editor keeps its space.
        if (AuthoringToolbar?.Parent is Control toolbarFrame) toolbarFrame.IsVisible = !short_;
        ContextGuidance.IsVisible = !short_ && _shell.Settings.ShowContextGuidance;
        var compact = width < 1180 * scale;
        FindResults.MaxHeight = Math.Clamp((height / scale - 480) * .5, 28, 160);
        UpdateFindLayout(compact);
        Breadcrumb.IsVisible = VersionLabel.IsVisible = TitleGuideButton.IsVisible = TitleSettingsButton.IsVisible = !compact;
        DocumentCaption.IsVisible = false;
        TitleLayout.ColumnDefinitions[0].Width = new GridLength((compact ? 100 : 220) * scale);
        SearchBox.MaxWidth = (compact ? 180 : 300) * scale;
        SearchHint.IsVisible = !compact;
        if (_shown is not null) LocationBadge.IsVisible = !compact;
        Grid.SetRow(DocumentActions, compact ? 1 : 0);
        Grid.SetColumn(DocumentActions, compact ? 0 : 2);
        Grid.SetColumnSpan(DocumentActions, compact ? 3 : 1);
        DocumentActions.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        FocusButton.IsVisible = !compact;
        MainToolbarGrid.RowSpacing = compact ? GuideParts.SpaceValue(4) : 0;
        StatusFields.ItemSpacing = GuideParts.SpaceValue(compact ? 4 : 12);
        StatusViewport.HorizontalScrollBarVisibility = short_ && compact
            ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
            : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        Grid.SetColumn(StatusViewport, compact ? 0 : 1);
        Grid.SetColumnSpan(StatusViewport, compact ? 2 : 1);
        UpdateResponsiveStatus();
        var scrollLibrary = height < 700 * Math.Min(1.4, scale);
        SidebarScroll.VerticalScrollBarVisibility = scrollLibrary ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto : Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        LibraryContent.MaxHeight = scrollLibrary ? Math.Max(120, (height - 200) * .5) : double.PositiveInfinity;

        _compactInspector = compact && !_inspectorForcedCompact;
        var libraryWanted = !_focusMode && _shell.Settings.SidebarVisible && (!_libraryAutoCollapsed || _libraryForcedOpen);
        var inspectorWanted = !_focusMode && _shell.Settings.InspectorVisible && !_compactInspector;
        var splitWanted = _shown is not null && _shell.ViewMode == Tern.App.Settings.ViewMode.Split;
        var frameInset = DocumentFrame.Margin.Left + DocumentFrame.Margin.Right
            + DocumentFrame.BorderThickness.Left + DocumentFrame.BorderThickness.Right;
        var fit = WindowSizing.FitPanes(width, scale, _shell.Settings.SidebarWidth, _shell.Settings.InspectorWidth, frameInset,
            libraryWanted, inspectorWanted, _shown is not null && _referenceRequested, splitWanted, _preferredPane);
        _librarySpaceSuppressed = libraryWanted && !fit.Library;
        _libraryDisplayWidth = fit.LibraryWidth;
        _previewSpaceSuppressed = splitWanted && !fit.Reading;
        if (!_focusMode)
        {
            ApplyLibraryVisibility();
            _inspectorMotion!.SetVisible(fit.Inspector);
            Body.ColumnDefinitions[4].Width = RightPanel.IsVisible ? new GridLength(fit.InspectorWidth) : new GridLength(0);
            if (RightPanel.IsVisible && _inspectorRefreshPending) RefreshPanels();
        }
        ApplyDocumentPaneSpace(fit, width, frameInset);
        UpdatePanelRestoreButtons();
        RefreshAuthoringState();
    }

    private void ApplyDocumentPaneSpace(ResponsivePaneFit fit, double width, double frameInset)
    {
        var mode = _shell.ViewMode;
        var hasTab = _shown is not null;
        var split = hasTab && mode == Tern.App.Settings.ViewMode.Split && fit.Reading;
        var reference = hasTab && fit.Reference;
        var returnFocus = ReferencePane.IsVisible && !reference && ReferencePane.IsKeyboardFocusWithin
            || PreviewHost.IsVisible && mode == Tern.App.Settings.ViewMode.Split && !split && PreviewHost.IsKeyboardFocusWithin;
        ReferencePane.IsVisible = ReferenceSplitter.IsVisible = reference;
        EditorHost.IsVisible = hasTab && mode != Tern.App.Settings.ViewMode.Reading;
        PreviewHost.IsVisible = hasTab && mode != Tern.App.Settings.ViewMode.Source && (mode != Tern.App.Settings.ViewMode.Split || split);
        ContentSplitter.IsVisible = split;
        SyncScrollingCheck.IsEnabled = split;

        var available = Math.Max(1, width - (fit.Library ? fit.LibraryWidth : 0)
            - (fit.Inspector ? fit.InspectorWidth : 0) - frameInset - 2 - (reference ? 4 : 0));
        var minimumReferenceShare = Math.Min(1, fit.MinimumDocumentWidth / available);
        var maximumReferenceShare = Math.Max(minimumReferenceShare,
            1 - (fit.MinimumDocumentWidth * (split ? 2 : 1) + (split ? 1 : 0)) / available);
        var referenceShare = reference ? Math.Clamp(_referenceShare, minimumReferenceShare, maximumReferenceShare) : 0;
        DocumentPanes.ColumnDefinitions[0].Width = new GridLength(reference ? 1 - referenceShare : 1, GridUnitType.Star);
        DocumentPanes.ColumnDefinitions[1].Width = new GridLength(reference ? 4 : 0);
        DocumentPanes.ColumnDefinitions[2].Width = reference ? new GridLength(referenceShare, GridUnitType.Star) : new GridLength(0);
        var contentWidth = Math.Max(1, available * (1 - referenceShare) - (split ? 1 : 0));
        var minimumShare = Math.Min(.5, fit.MinimumDocumentWidth / contentWidth);
        var sourceShare = Math.Clamp(_shell.Settings.SourceShare, minimumShare, 1 - minimumShare);
        ContentGrid.ColumnDefinitions[0].Width = mode == Tern.App.Settings.ViewMode.Reading ? new GridLength(0)
            : new GridLength(split ? sourceShare : 1, GridUnitType.Star);
        ContentGrid.ColumnDefinitions[1].Width = new GridLength(split ? 1 : 0);
        ContentGrid.ColumnDefinitions[2].Width = mode == Tern.App.Settings.ViewMode.Source || _previewSpaceSuppressed
            ? new GridLength(0) : new GridLength(split ? 1 - sourceShare : 1, GridUnitType.Star);
        if (returnFocus) FocusVisibleContent();
    }

    private void UpdateResponsiveStatus()
    {
        var compact = EffectiveWidth < 1180 * ThemeMetrics.LayoutScale(_shell.Settings);
        StatusPath.IsVisible = StatusProfile.IsVisible = _shown is not null && !compact && !_shortScreen;
        StatusWords.IsVisible = _shown is not null && (Editor.SelectionLength > 0 || !compact && !_shortScreen);
        // Long recovery descriptions remain in the tooltip/details action. Keep
        // the explicit Encoding and Line endings controls on a compact row.
        StatusSaved.MaxWidth = compact ? 100 : double.PositiveInfinity;
    }

    private async Task SetInspectorVisibilityAsync(bool visible)
    {
        if (_focusMode) ToggleFocusMode();
        _shell.Settings.InspectorVisible = visible;
        _inspectorForcedCompact = visible;
        _preferredPane = visible ? ResponsivePane.Inspector : ResponsivePane.None;
        UpdateResponsiveLayout();
        if (visible && !RightPanel.IsVisible) _shell.StatusMessage = "Not enough room for Inspector. Enlarge the window or hide another pane.";
        await _shell.SaveSettingsAsync();
    }

    private async Task ResetLayoutAsync()
    {
        if (_focusMode) ToggleFocusMode();
        var settings = _shell.Settings;
        settings.SidebarVisible = settings.InspectorVisible = true;
        settings.SidebarWidth = 280;
        settings.InspectorWidth = 260;
        settings.SourceShare = .5;
        _inspectorForcedCompact = false;
        _libraryForcedOpen = false;
        _preferredPane = ResponsivePane.None;
        ContentGrid.ColumnDefinitions[0].Width = ContentGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        ApplySettings();
        ApplyViewMode();
        if (await _shell.SaveSettingsAsync())
            _shell.StatusMessage = "Layout reset. Fonts, shortcuts, connections and documents were kept.";
    }

    private async void OnLayoutResizeCompleted(object? sender, RoutedEventArgs e)
    {
        if (_focusMode) return;
        if (ReferenceEquals(sender, ContentSplitter) && _shell.ViewMode == Tern.App.Settings.ViewMode.Split
            && PreviewHost.IsVisible && EditorHost.Bounds.Width + PreviewHost.Bounds.Width > 0)
            _shell.Settings.SourceShare = EditorHost.Bounds.Width / (EditorHost.Bounds.Width + PreviewHost.Bounds.Width);
        else if (sender is GridSplitter splitter && Grid.GetColumn(splitter) == 1 && Sidebar.IsVisible)
            _shell.Settings.SidebarWidth = Sidebar.Bounds.Width;
        else if (sender is GridSplitter rightSplitter && Grid.GetColumn(rightSplitter) == 3 && RightPanel.IsVisible)
            _shell.Settings.InspectorWidth = RightPanel.Bounds.Width;
        UpdateResponsiveLayout();
        await _shell.SaveSettingsAsync();
    }
}
