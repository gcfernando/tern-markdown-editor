using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Tern.App.Commands;
using Tern.App.Documents;
using Tern.App.Settings;
using Tern.App.Shell;
using Tern.Desktop.Editing;
using Tern.Desktop.Services;
using Tern.Desktop.Themes;
using Tern.Domain.Documents;
using Tern.Rendering.Preview;
using Tern.Rendering.Resources;
using Tern.Filesystem;
using Tern.Workspaces;

namespace Tern.Desktop.Views;

/// <summary>
/// The single main window. It only presents <see cref="ShellViewModel"/>: tabs, one editor and one preview that swap
/// documents, and panels derived from the active tab. Each tab keeps its own AvaloniaEdit document so undo history survives tab switches.
/// </summary>
public sealed partial class MainWindow : Window, IDisposable, Tern.PreviewView.IInspectorWindowHost
{
    internal enum UiRefreshMetric { Status, Chrome, CommandAvailability, TreeRow, Inspector }
    internal Action<UiRefreshMetric>? ObserveUiRefresh { get; set; }

    private static readonly TimeSpan PreviewDelay = TimeSpan.FromMilliseconds(150);

    private readonly ShellViewModel _shell;
    internal DialogSizeStore DialogSizes { get; }
    private readonly Dictionary<DocumentTab, TabContext> _contexts = [];
    private readonly Dictionary<DocumentTab, IDisposable> _cacheLeases = [];
    private readonly MarkdownColorizer _colorizer = new();
    private readonly DispatcherTimer _previewTimer = new() { Interval = PreviewDelay };
    private readonly IExternalLauncher _launcher;
    private readonly DesktopDialogs? _dialogs;
    private readonly RemoteImageLoader? _remoteImages;
    private DocumentTab? _shown;
    private DocumentTab? _renderedPreviewTab;
    private long _renderedPreviewRevision = -1;
    private Tern.Markdown.MarkdownProfile _renderedPreviewProfile;
    private bool _syncingTabs;
    private bool _syncingScroll;
    private bool _switchingDocument;
    private bool _previewCopyBusy;
    private long _previewGeneration;
    private bool _windowClosed;
    private bool _exitApproved;
    private bool _checkingWindowClose;
    private bool _compactInspector;
    private readonly HashSet<object> _externalChecksRunning = new();
    private readonly HashSet<object> _externalChecksRerun = new();
    private Task _previewWork = Task.CompletedTask;
    private CancellationTokenSource? _previewCancellation;
    private long _requestedPreviewGeneration;
    private bool _focusMode;
    internal bool IsFocusMode => _focusMode;

    private void ToggleFocusMode()
    {
        _focusMode = !_focusMode;
        if (_focusMode)
        {
            _libraryMotion!.SetVisible(false);
            _inspectorMotion!.SetVisible(false);
            Body.ColumnDefinitions[0].Width = Body.ColumnDefinitions[4].Width = new GridLength(0);
        }
        UpdateResponsiveLayout();
        FocusButton.IsChecked = _focusMode;
        UpdatePanelRestoreButtons();
        if (_shell.ViewMode == ViewMode.Reading)
        {
            if (!Preview.Focus()) ReadingOptionsButton.Focus();
        }
        else Editor.TextArea.Focus();
    }

    private void OnFocusClick(object? sender, RoutedEventArgs e) => ToggleFocusMode();

    private void OnTitlePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Buttons keep their own input; every other part of the caption can move the window.
        if (e.Source is Visual visual && visual.GetSelfAndVisualAncestors().Any(v => v is Button)) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2)
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else
            BeginMoveDrag(e);
        e.Handled = true;
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseWindowClick(object? sender, RoutedEventArgs e) => Close();

    private void UpdateCaptionButtons()
    {
        var maximized = WindowState == WindowState.Maximized;
        if (MaximizeButton.Content is VectorIcon icon) icon.Kind = maximized ? "Restore" : "Maximize";
        MaximizeButton.SetValue(ToolTip.TipProperty, maximized ? "Restore down" : "Maximize");
        AutomationProperties.SetName(MaximizeButton, maximized ? "Restore down" : "Maximize");
    }

    void Tern.PreviewView.IInspectorWindowHost.RegisterInspector(Window inspector, Tern.PreviewView.InspectorKind kind) =>
        DialogGeometry.Attach(inspector, kind == Tern.PreviewView.InspectorKind.Image
            ? DialogSizeFamily.ImageInspector : DialogSizeFamily.DiagramInspector, null);

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        WindowSizing.ApplyInitial(this, _shell.Settings.UiScale, DialogSizes.InitialLayout);
        UpdateCaptionButtons();
        UpdateResponsiveLayout();
        if (Screens is { } screens) screens.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(RecoverFromDisplayChange, Avalonia.Threading.DispatcherPriority.Background);
        ScalingChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(RecoverFromDisplayChange, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void RecoverFromDisplayChange()
    {
        if (_windowClosed) return;
        if (WindowSizing.Recover(this, _shell.Settings.UiScale)) UpdateResponsiveLayout();
    }

    public MainWindow(ShellViewModel shell, DesktopDialogs? dialogs = null, RemoteImageLoader? remoteImages = null, AIWorkspaceService? aiWorkspace = null,
        IExternalLauncher? launcher = null)
    {
        _shell = shell;
        DialogSizes = new DialogSizeStore(shell.WindowPreferences, shell.LegacyWindowLayout);
        _dialogs = dialogs;
        _launcher = launcher ?? new SystemLauncher();
        _remoteImages = remoteImages;
        _imageAccess = new RemoteImageAccess(shell.Settings);
        if (_remoteImages is not null) _remoteImages.AccessAllowed = _imageAccess.Allows;
        _aiWorkspace = aiWorkspace ?? new AIWorkspaceService(shell.Paths.SettingsDirectory);
        _aiWorkspace.NetworkAllowed = () => !_shell.Settings.OfflineMode;
        if (dialogs is not null)
        {
            dialogs.Owner = this;
        }

        InitializeComponent();
        foreach (var item in ApplicationMenu.Items.OfType<MenuItem>().SelectMany(MenuDescendants))
            if (item.Tag is string id) MenuIconExtension.Apply(item, id);
        ConfigureBrowserReading();
        ConfigureSurfaceMotion();
        ConfigureGitAwareness();
        VersionLabel.Text = "v" + ProductVersion.Current;
        FindBar.AddHandler(KeyDownEvent, OnFindBarKeyDown, RoutingStrategies.Tunnel);
        TabStrip.AddHandler(PointerPressedEvent, OnTabMiddlePressed, RoutingStrategies.Tunnel);
        ContextGuidance.SetDismissAction(async () =>
        {
            _shell.Settings.ShowContextGuidance = false;
            UpdateResponsiveLayout();
            await _shell.SaveSettingsAsync();
        });
        ConfigureWelcome();
        ConfigureAuthoringToolbar();
        _shell.Activities.Changed += OnActivityChanged;
        OnActivityChanged(this, EventArgs.Empty);
        _shell.ErrorReportRequested += OnErrorReportRequested;
        _shell.SaveFragmentsReviewRequested += OnSaveFragmentsReviewRequested;
        ConfigureContextMenus();
        Closed += (_, _) => { foreach (var request in _onlineRequests.Values.ToArray()) request.Cancel(); };
        SideList.AddHandler(PointerPressedEvent, TrackLibraryPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        SideList.AddHandler(KeyDownEvent, (_, _) => _libraryRightPress = false, RoutingStrategies.Tunnel);
        SideList.AddHandler(KeyDownEvent, OnLibraryDeleteKeyDown, RoutingStrategies.Tunnel);
        SideList.AddHandler(KeyDownEvent, OnSideListActivateKeyDown, RoutingStrategies.Tunnel);
        FileTree.AddHandler(PointerPressedEvent, TrackLibraryPointer, RoutingStrategies.Tunnel, handledEventsToo: true);
        FileTree.AddHandler(KeyDownEvent, (_, _) => _libraryRightPress = false, RoutingStrategies.Tunnel);
        FileTree.AddHandler(KeyDownEvent, OnLibraryDeleteKeyDown, RoutingStrategies.Tunnel);
        FileTree.AddHandler(KeyDownEvent, OnTreeActivateKeyDown, RoutingStrategies.Tunnel);
        FileTree.AddHandler(TappedEvent, OnTreeTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        FileTree.AddHandler(DoubleTappedEvent, OnTreeTapped, RoutingStrategies.Bubble, handledEventsToo: true);
        DragDrop.SetAllowDrop(FileTree, true);
        FileTree.AddHandler(DragDrop.DragOverEvent, OnTreeBackgroundDragOver);
        FileTree.AddHandler(DragDrop.DropEvent, OnTreeBackgroundDrop);
        // A document-scoped loader is attached when its preview is built.
        ApplyTheme();
        ConfigureEditor();
        WirePreview();
        WireScrollInteraction();
        WireShell();
        _shell.Recent.Changed += OnRecentChanged;
        _shell.Recent.Renamed += OnRecentRenamed;
        ApplySettings();
        ObserveAIConnections();
        ReloadAIConnections();
        ApplyViewMode();
        ShowTab(_shell.ActiveTab);
        RefreshWorkspace();
        UpdateChrome();

        _previewTimer.Tick += (_, _) =>
        {
            _previewTimer.Stop();
            RebuildPreview();
        };
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (e.Key is Key.LeftAlt or Key.RightAlt)
                if (WritingPanel is { } prompt)
                { prompt.FocusQuestion(); e.Handled = true; }
        }, RoutingStrategies.Tunnel);
        // Avalonia drag events bubble; a tunnel-only handler never receives native drops.
        AddHandler(DragDrop.DropEvent, OnDrop, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver, RoutingStrategies.Bubble, handledEventsToo: true);
        SizeChanged += (_, _) =>
        {
            OnMotionPolicyChanged(this, EventArgs.Empty);
            UpdateResponsiveLayout();
        };
        // Placement is applied before the first paint; Opened re-applies it once the real monitor is known.
        WindowSizing.ApplyInitial(this, _shell.Settings.UiScale, DialogSizes.InitialLayout);
        Opened += OnWindowOpened;
        DialogGeometry.Attach(this, DialogSizeFamily.MainWindow, null);
        PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty) UpdateCaptionButtons(); };
        Closing += OnWindowClosing;
        Activated += async (_, _) =>
        {
            MotionPolicy.Apply(_shell.Settings.ReduceMotion);
            Preview.ReduceMotion = MotionPolicy.IsReduced;
            InvalidateLinkHealth();
            RefreshPanels();
            await CheckExternalChangesAsync();
        };
        Closed += (_, _) => Dispose();
        AIUsage.Observed += OnAIUsageObserved;
        ActualThemeVariantChanged += OnActualThemeChanged;
    }

    public void Dispose()
    {
        _endWalkthrough?.Invoke();
        if (_windowClosed) return;
        _windowClosed = true;
        _analysisReuseLifetime.Cancel();
        AIUsage.Observed -= OnAIUsageObserved;
        if (_referencePinnedTab is not null) _referencePinnedTab.PreventAutomaticUnload = false;
        _referencePinnedTab = null;
        StopGitAwareness();
        CancelSidebarSearch();
        _resultActivationCancellation?.Cancel();
        StopRecentProbes();
        StopLinkHealth();
        _commandControls?.Dispose();
        _commandControls = null;
        foreach (var directory in _observedTreeDirectories) directory.PropertyChanged -= OnTreeDirectoryChanged;
        _observedTreeDirectories.Clear();
        MotionPolicy.Changed -= OnMotionPolicyChanged;
        _libraryMotion?.Dispose();
        _inspectorMotion?.Dispose();
        _spellingCancellation?.Cancel();
        foreach (var cancellation in _headingRepairs.Values) cancellation.Cancel();
        _headingRepairs.Clear();
        _headingBaselines.Clear();
        _mentionCancellation?.Cancel();
        _taskRefreshCancellation?.Cancel();
        _activeTaskScan?.Cancel();
        ActualThemeVariantChanged -= OnActualThemeChanged;
        _shell.Activities.Changed -= OnActivityChanged;
        _shell.ErrorReportRequested -= OnErrorReportRequested;
        _shell.SaveFragmentsReviewRequested -= OnSaveFragmentsReviewRequested;
        StopObservingAIConnections();
        _writingWindow?.Close();
        _previewGeneration++;
        _previewTimer.Stop();
        _previewCancellation?.Cancel();
        ClearPreviewResources();
        foreach (var session in _remoteImageSessions.Values) session.Dispose();
        _remoteImageSessions.Clear();
        _remoteImages?.Dispose();
        _findCancellation?.Cancel();
        ClearFindSelectionColors();
        foreach (var lease in _cacheLeases.Values) lease.Dispose();
        _cacheLeases.Clear();
        foreach (var (tab, context) in _contexts)
        {
            context.Dispose();
            tab.AnalysisChanged -= OnTabAnalysisChanged;
        }
        _contexts.Clear();
        foreach (var tab in _shell.Tabs)
        {
            tab.PropertyChanged -= OnTabPropertyChanged;
            _shell.Activities.ClearDocumentNotice(tab);
        }
        _shell.Tabs.CollectionChanged -= OnTabsChanged;
        _shell.OpenWorkspaces.CollectionChanged -= OnOpenWorkspacesChanged;
        _shell.Recent.Changed -= OnRecentChanged;
        _shell.Recent.Renamed -= OnRecentRenamed;
        _shell.PropertyChanged -= OnShellPropertyChanged;
        _shell.NavigationRequested -= OnNavigationRequested;
        _colorizer.Attach(null);
        DetachHeadingFolds();
        foreach (var workspace in _observedWorkspaces) { workspace.FilesChanged -= OnWorkspaceFilesChanged; workspace.GraphChanged -= OnWorkspaceGraphChanged; workspace.ProblemReported -= OnWorkspaceProblemReported; workspace.ContentStatusChanged -= OnWorkspaceContentStatusChanged; }
        GC.SuppressFinalize(this);
    }

    public ShellViewModel Shell => _shell;

    internal TextEditor EditorControl => Editor;

    internal PreviewView.PreviewView PreviewControl => Preview;


    private void OnSaveFragmentsReviewRequested(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(async () => { if (!_windowClosed) await ShowSaveFragmentsAsync(); });

    private sealed class TabContext(AvaloniaDocumentBuffer buffer, EventHandler<BufferChangedEventArgs> changed, EventHandler longLineChanged) : IDisposable
    {
        public AvaloniaDocumentBuffer Buffer { get; } = buffer;

        public int Caret { get; set; }
        public int SelectionStart { get; set; }
        public int SelectionLength { get; set; }

        public double ScrollY { get; set; }
        public int ReadingLine { get; set; } = 1;
        public string? PendingAnchor { get; set; }
        public bool WrapLongSourceLines { get; set; }
        public bool WrapLongReferenceLines { get; set; }
        public FileChangeMonitor? Monitor { get; set; }
        public string? MonitoredPath { get; set; }

        public void Dispose()
        {
            Buffer.Changed -= changed;
            Buffer.LongLineStateChanged -= longLineChanged;
            Monitor?.Dispose();
        }
    }

    private TabContext ContextFor(DocumentTab tab)
    {
        if (tab.IsContentPending) throw new InvalidOperationException("The restored document has not loaded.");
        if (_contexts.TryGetValue(tab, out var existing))
        {
            return existing;
        }

        // The editor document becomes the session's only copy of the text.
        var buffer = new AvaloniaDocumentBuffer(tab.Session.Buffer.GetText());
        tab.Session.AttachBuffer(buffer);
        EventHandler<BufferChangedEventArgs> changed = (_, _) =>
        {
            ScheduleTaskRefresh();
            if (ReferenceEquals(tab, _shown))
            {
                _previewCancellation?.Cancel();
                _previewGeneration++;
                _previewTimer.Stop();
                _previewTimer.Start();
                InvalidateFind();
                ScheduleSpelling();
            }
        };
        EventHandler longLineChanged = (_, _) =>
        {
            if (ReferenceEquals(tab, _shown) || ReferenceEquals(tab, _referencePinnedTab))
                RefreshLongLineWrapping();
        };
        buffer.Changed += changed;
        buffer.LongLineStateChanged += longLineChanged;
        tab.AnalysisChanged += OnTabAnalysisChanged;

        var context = new TabContext(buffer, changed, longLineChanged);
        _contexts[tab] = context;
        MonitorTab(tab, context);
        return context;
    }

    private void OnTabAnalysisChanged(object? sender, EventArgs e)
    {
        if (sender is not DocumentTab tab) return;
        ScheduleHeadingRepair(tab);
        if (ReferenceEquals(tab, _shown))
        {
            RefreshPanels();
            if (_shell.ViewMode == ViewMode.Source) RefreshSourceRemoteImageConsent();
            UpdateStatus();
            ScheduleSpelling();
        }
    }

    private void ReleaseTabContext(DocumentTab tab)
    {
        tab.AnalysisChanged -= OnTabAnalysisChanged;
        if (_contexts.Remove(tab, out var context)) context.Dispose();
        _headingBaselines.Remove(tab);
        if (_headingRepairs.Remove(tab, out var headingRepair)) headingRepair.Cancel();
        if (_cacheLeases.Remove(tab, out var lease)) lease.Dispose();
        CloseRemoteImageSession(tab);
    }

    private void MonitorTab(DocumentTab tab, TabContext context)
    {
        if (context.MonitoredPath == tab.FilePath) return;
        context.Monitor?.Dispose();
        context.Monitor = null;
        context.MonitoredPath = tab.FilePath;
        if (tab.FilePath is not { } path) return;
        try
        {
            context.Monitor = new FileChangeMonitor(path);
            context.Monitor.Changed += (_, _) => Dispatcher.UIThread.Post(async () => await CheckExternalChangesAsync(tab));
            context.Monitor.MonitoringError += (_, e) => Dispatcher.UIThread.Post(() =>
            {
                if (!_windowClosed && _shell.Tabs.Contains(tab))
                    _shell.SetStatus("File monitoring reported a problem; changes are also checked on focus and save: "
                        + _shell.PlainProblem(e.GetException()), StatusSeverity.Warning);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _shell.StatusMessage = "File monitoring unavailable; changes are checked on focus and save: " + _shell.PlainProblem(ex);
        }
    }

    internal async Task CheckExternalChangesAsync(DocumentTab? only = null)
    {
        if (_windowClosed || OwnedWindows.Count > 0) return;
        var key = only ?? (object)this;
        if (!_externalChecksRunning.Add(key)) { _externalChecksRerun.Add(key); return; }
        try
        {
            do
            {
                _externalChecksRerun.Remove(key);
                if (_windowClosed || OwnedWindows.Count > 0) return;
                try { await _shell.CheckForExternalChangesAsync(only); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { _shell.StatusMessage = "Could not check disk changes: " + _shell.PlainProblem(ex); }
            }
            while (_externalChecksRerun.Contains(key));
        }
        finally { _externalChecksRunning.Remove(key); }
    }

    private void WireShell()
    {
        _shell.Tabs.CollectionChanged += OnTabsChanged;
        _shell.OpenWorkspaces.CollectionChanged += OnOpenWorkspacesChanged;
        _shell.PropertyChanged += OnShellPropertyChanged;
        _shell.NavigationRequested += OnNavigationRequested;
        TabStrip.ContainerClearing += ClearDocumentContainerContext;
        ReferenceTabs.ContainerClearing += ClearDocumentContainerContext;
        TabStrip.ItemsSource = _shell.Tabs;
        ReferenceTabs.ItemsSource = _shell.Tabs;
        foreach (var tab in _shell.Tabs)
        {
            tab.PropertyChanged += OnTabPropertyChanged;
            _treeTabPaths[tab] = tab.FilePath;
            if (!tab.IsContentPending) ContextFor(tab);
        }
    }

    private static void ClearDocumentContainerContext(object? sender, ContainerClearingEventArgs e)
    {
        if (e.Container.DataContext is DocumentTab)
            e.Container.ClearValue(StyledElement.DataContextProperty);
    }

    private bool _restoredTabRefreshScheduled;

    [Flags]
    private enum PendingUiRefresh { None = 0, Status = 1, Chrome = 2, Commands = 4 }
    private PendingUiRefresh _pendingUiRefresh;
    private bool _uiRefreshScheduled;
    private readonly Dictionary<DocumentTab, string?> _treeTabPaths = [];

    private void ScheduleUiRefresh(PendingUiRefresh refresh)
    {
        if (_windowClosed) return;
        _pendingUiRefresh |= refresh;
        if (_uiRefreshScheduled) return;
        _uiRefreshScheduled = true;
        Dispatcher.UIThread.Post(() =>
        {
            _uiRefreshScheduled = false;
            var pending = _pendingUiRefresh;
            _pendingUiRefresh = PendingUiRefresh.None;
            if (_windowClosed) return;
            if ((pending & PendingUiRefresh.Status) != 0) UpdateStatus();
            if ((pending & PendingUiRefresh.Chrome) != 0) UpdateChrome();
            else if ((pending & PendingUiRefresh.Commands) != 0) RefreshCommandAvailability();
        }, DispatcherPriority.Normal);
    }

    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _tabNameLookup = null;
        if (e.Action != NotifyCollectionChangedAction.Move) UpdateHomeVisibility();
        if (e.Action == NotifyCollectionChangedAction.Move) { UpdateChrome(); return; }
        if (e.NewItems is not null)
        {
            foreach (DocumentTab tab in e.NewItems)
            {
                tab.PropertyChanged += OnTabPropertyChanged;
                _treeTabPaths[tab] = tab.FilePath;
                if (!tab.IsContentPending) ContextFor(tab);
            }
        }

        if (e.OldItems is not null)
        {
            foreach (DocumentTab tab in e.OldItems)
            {
                tab.PropertyChanged -= OnTabPropertyChanged;
                _shell.Activities.ClearDocumentNotice(tab);
                _treeTabPaths.Remove(tab);
                ReleaseTabContext(tab);
            }
        }

        if (e.OldItems is null && e.NewItems is not null && e.NewItems.Cast<DocumentTab>().All(tab => tab.IsContentPending))
        {
            if (!_restoredTabRefreshScheduled)
            {
                _restoredTabRefreshScheduled = true;
                Dispatcher.UIThread.Post(() =>
                {
                    _restoredTabRefreshScheduled = false;
                    if (!_windowClosed) RefreshTabsAfterChange();
                }, DispatcherPriority.Background);
            }
            return;
        }
        RefreshTabsAfterChange();
    }

    private void RefreshTabsAfterChange()
    {
        InvalidateLinkHealth();
        UpdateChrome();
        RefreshTreeDirtyState();
        UpdateBadges();
        ScheduleTaskRefresh();
        if (_nav == "Broken") SideList.ItemsSource = RowsFor(_nav);
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ShellViewModel.ActiveTab):
                ShowTab(_shell.ActiveTab);
                ScheduleTaskRefresh();
                break;
            case nameof(ShellViewModel.ViewMode):
                ApplyViewMode();
                break;
            case nameof(ShellViewModel.ActiveDocumentState):
                if (ReferenceEquals(_shown, _shell.ActiveTab)) UpdateProtection(_shown);
                ScheduleUiRefresh(PendingUiRefresh.Status | PendingUiRefresh.Commands);
                break;
            case nameof(ShellViewModel.IsBusy):
            case nameof(ShellViewModel.HasWorkspace):
                ScheduleUiRefresh(PendingUiRefresh.Commands);
                break;
            case nameof(ShellViewModel.Workspace):
                _picker?.InvalidateScopeIfChanged();
                if (_pickerSearchWorkspace is not null && !ReferenceEquals(_pickerSearchWorkspace, _shell.Workspace))
                    _pickerSearchWorkspace = null;
                InvalidateSidebarSearchIfScopeChanged();
                RefreshWorkspace();
                break;
            case nameof(ShellViewModel.WorkspaceRevealPath):
                RevealOpenedWorkspacePath();
                break;
        }
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not DocumentTab tab)
        {
            return;
        }
        if (e.PropertyName == nameof(DocumentTab.IsContentPending))
        {
            if (tab.IsContentPending) ReleaseTabContext(tab);
            if (ReferenceEquals(tab, _shown)) ShowTab(tab);
            else if (!tab.IsContentPending) ContextFor(tab);
            if (!tab.IsContentPending && ReferenceEquals(ReferenceTabs.SelectedItem, tab))
            {
                RefreshLongLineWrapping();
                ReferenceEditor.Document = ContextFor(tab).Buffer.Document;
            }
            InvalidateLinkHealth();
            ScheduleTaskRefresh();
        }
        if (e.PropertyName is nameof(DocumentTab.RecoveryError) or nameof(DocumentTab.LastSaveError)
            or nameof(DocumentTab.IsChangedOnDisk) or nameof(DocumentTab.Conflict) or nameof(DocumentTab.IsInaccessible)
            or nameof(DocumentTab.ContentLoadError) or nameof(DocumentTab.IsLoadingContent) or nameof(DocumentTab.IsContentPending)
            or nameof(DocumentTab.DisplayName) or nameof(DocumentTab.IsDirty))
            UpdateDocumentNotice(tab);
        if (_contexts.TryGetValue(tab, out var context)) MonitorTab(tab, context);
        if (e.PropertyName is nameof(DocumentTab.DisplayName) or nameof(DocumentTab.FilePath)) _tabNameLookup = null;
        if (e.PropertyName is nameof(DocumentTab.FilePath) or nameof(DocumentTab.LinkedImageFiles))
        {
            InvalidateLinkHealth();
            if (!ReferenceEquals(tab, _shown))
            {
                UpdateBadges();
                if (_nav == "Broken") SideList.ItemsSource = RowsFor(_nav);
            }
        }
        if (e.PropertyName is nameof(DocumentTab.FilePath) or nameof(DocumentTab.IsDirty) or nameof(DocumentTab.Profile))
            ScheduleTaskRefresh();
        if (!ReferenceEquals(tab, _shown)
            && e.PropertyName is nameof(DocumentTab.IsDirty) or nameof(DocumentTab.FilePath) or nameof(DocumentTab.IsContentPending))
            ScheduleUiRefresh(PendingUiRefresh.Commands);

        if (e.PropertyName == nameof(DocumentTab.FilePath))
        {
            _treeTabPaths.TryGetValue(tab, out var previousPath);
            _treeTabPaths[tab] = tab.FilePath;
            RefreshTreeDirtyStateForPathChange(previousPath, tab.FilePath);
        }
        else if (e.PropertyName is nameof(DocumentTab.IsDirty) or nameof(DocumentTab.DisplayName) or nameof(DocumentTab.IsChangedOnDisk))
            RefreshTreeDirtyState(tab);

        if (e.PropertyName == nameof(DocumentTab.FilePath)) CloseRemoteImageSession(tab);
        if (ReferenceEquals(tab, _shown))
        {
            InvalidateChangedPreviewResources(tab, e.PropertyName);
            Editor.IsReadOnly = tab.IsReadOnly;
            if (e.PropertyName is nameof(DocumentTab.IsAnalysisPending) or nameof(DocumentTab.IsAnalysisDeferred) or nameof(DocumentTab.AnalysisError)
                or nameof(DocumentTab.FilePath) or nameof(DocumentTab.LinkedImageFiles))
                RefreshPanels();
            var refresh = PendingUiRefresh.Status;
            if (e.PropertyName is nameof(DocumentTab.IsDirty) or nameof(DocumentTab.DisplayName) or nameof(DocumentTab.FilePath)
                or nameof(DocumentTab.IsExternalDraft) or nameof(DocumentTab.IsContentPending))
                refresh |= PendingUiRefresh.Chrome;
            ScheduleUiRefresh(refresh);
        }
    }

    private void OnNavigationRequested(object? sender, NavigationRequest request)
    {
        if (request.Tab is not null && !ReferenceEquals(request.Tab, _shell.ActiveTab))
        {
            _shell.ActiveTab = request.Tab;
        }

        if (request.Line is { } line)
        {
            GoToLine(line, request.Column);
        }
        else if (request.Anchor is { } anchor)
        {
            GoToAnchor(anchor);
        }
    }

    private void ShowTab(DocumentTab? tab)
    {
        if (_shown is not null && _contexts.TryGetValue(_shown, out var previous))
        {
            previous.Caret = Editor.CaretOffset;
            previous.SelectionStart = Editor.SelectionStart;
            previous.SelectionLength = Editor.SelectionLength;
            previous.ScrollY = Editor.VerticalOffset;
            if (_shell.ViewMode == ViewMode.Reading) previous.ReadingLine = Math.Max(1, CurrentReadingLine);
            _shell.RememberViewState(_shown, previous.Caret, previous.ScrollY);
        }

        _switchingDocument = true;
        ResetScrollIntent();
        Tern.PreviewView.SmoothScrolling.CancelWithin(Editor);
        Tern.PreviewView.SmoothScrolling.CancelWithin(Preview);
        _previewCancellation?.Cancel();
        ++_previewGeneration;
        ClearPreviewResources();
        ClearRemoteImageConsent();
        // Selection geometry belongs to the old document, including while close awaits a safety copy.
        Editor.Select(0, 0);
        DetachHeadingFolds();
        _shown = tab;
        _documentWorkspaceRoot = tab is null ? null : WorkspaceRootFor(tab);
        InvalidateFind();
        _syncingTabs = true;
        TabStrip.SelectedItem = tab;
        _syncingTabs = false;

        if (tab is null || tab.IsContentPending)
        {
            RefreshLongLineWrapping();
            Editor.Document = new AvaloniaEdit.Document.TextDocument();
            Editor.IsReadOnly = true;
            _colorizer.Attach(null);
            Preview.Document = null;
        }
        else
        {
            var context = ContextFor(tab);
            RefreshLongLineWrapping();
            Editor.Document = context.Buffer.Document;
            _colorizer.Attach(context.Buffer.Document);
            Editor.IsReadOnly = tab.IsReadOnly;
            var state = _shell.GetViewState(tab);
            var caret = state?.CaretOffset ?? context.Caret;
            var selectionStart = Math.Clamp(context.SelectionStart, 0, context.Buffer.Document.TextLength);
            Editor.Select(selectionStart, Math.Clamp(context.SelectionLength, 0, context.Buffer.Document.TextLength - selectionStart));
            Editor.CaretOffset = Math.Clamp(caret, 0, context.Buffer.Document.TextLength);
            var scroll = state?.ScrollOffset ?? context.ScrollY;
            Dispatcher.UIThread.Post(() => { if (!_windowClosed && ReferenceEquals(_shown, tab)) SetEditorVerticalOffset(scroll); }, DispatcherPriority.Loaded);
            RebuildPreview();
        }

        _switchingDocument = false;
        ScheduleSpelling();
        UpdateResponsiveLayout();
        UpdateChrome();
        RefreshPanels();
        UpdateStatus();
        RefreshTreeDirtyState();
    }

    private static bool IsRegistryEditorCommand(System.Windows.Input.ICommand? command) =>
        ReferenceEquals(command, ApplicationCommands.Undo) || ReferenceEquals(command, ApplicationCommands.Redo)
        || ReferenceEquals(command, ApplicationCommands.Cut) || ReferenceEquals(command, ApplicationCommands.Copy)
        || ReferenceEquals(command, ApplicationCommands.Paste) || ReferenceEquals(command, ApplicationCommands.SelectAll);

    private void ConfigureEditor()
    {
        // Native key bindings run before routed key handlers. Let the registry
        // own history and clipboard shortcuts, including removed or moved bindings.
        RemoveNativeHistoryBindings(Editor.KeyBindings);
        RemoveNativeHistoryBindings(Editor.TextArea.KeyBindings);
        RemoveNativeHistoryBindings(Editor.TextArea.DefaultInputHandler);
        Editor.TextArea.TextView.LineTransformers.Add(_colorizer);
        _colorizer.RepaintStateChanges = (document, offset, length) => Dispatcher.UIThread.Post(() =>
        {
            if (_windowClosed || !ReferenceEquals(Editor.Document, document)) return;
            var start = Math.Clamp(offset, 0, document.TextLength);
            Editor.TextArea.TextView.Redraw(start, Math.Clamp(length, 0, document.TextLength - start));
        });
        _colorizer.RefreshStateRequested = document => Dispatcher.UIThread.Post(() =>
        {
            if (!_windowClosed && ReferenceEquals(Editor.Document, document)) _colorizer.RefreshState(document);
        });
        Editor.TextArea.TextView.ElementGenerators.Add(_hybridSource);
        Editor.TextArea.TextView.AddHandler(PointerPressedEvent, OnTaskMarkerPressed, RoutingStrategies.Tunnel);
        // AvaloniaEdit captures the pointer for selection, so release can arrive outside the TextView.
        Editor.AddHandler(PointerReleasedEvent, OnTaskMarkerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_findHighlight);
        Editor.TextArea.TextView.BackgroundRenderers.Add(_spelling);
        Editor.TextArea.TextView.ScrollOffsetChanged += (_, _) => ScheduleSpelling();
        Editor.TextArea.Caret.PositionChanged += (_, _) => { UpdateCaretStatus(); RefreshHybridCaret(); MarkSourceAnchor(); };
        Editor.TextArea.TextView.ScrollOffsetChanged += OnEditorScrolled;
        Editor.TextArea.SelectionChanged += (_, _) => { UpdateCaretStatus(); UpdateFindSelectionColors(); };
        Editor.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        Editor.TextArea.TextEntered += OnSourceTextEntered;
        Editor.TextArea.TextView.CurrentLineBackground = null;
        ApplyEditorColors();
        UpdatePanelRestoreButtons();
    }

    private static void RemoveNativeHistoryBindings(ICollection<KeyBinding> bindings)
    {
        foreach (var binding in bindings.Where(b => IsRegistryEditorCommand(b.Command)
                     || (b.Gesture is { Key: Key.Z or Key.Y } gesture
                         && gesture.KeyModifiers is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift))).ToArray())
            bindings.Remove(binding);
    }

    private void RemoveNativeHistoryBindings(AvaloniaEdit.Editing.TextAreaInputHandler handler)
    {
        RemoveNativeHistoryBindings(handler.KeyBindings);
        // AvaloniaEdit also dispatches a routed command's default gesture
        // directly from this collection, independently of KeyBindings.
        foreach (var binding in handler.CommandBindings.Where(b => IsRegistryEditorCommand(b.Command)).ToArray())
        {
            handler.CommandBindings.Remove(binding);
            // Preserve explicit native command execution (for example a context
            // menu) without retaining the handler's fixed keyboard gestures.
            if (!Editor.TextArea.CommandBindings.Contains(binding))
                Editor.TextArea.CommandBindings.Add(binding);
        }
        foreach (var nested in handler.NestedInputHandlers.OfType<AvaloniaEdit.Editing.TextAreaInputHandler>())
            RemoveNativeHistoryBindings(nested);
    }

    private void ApplyEditorColors()
    {
        if (Application.Current is { } app && app.TryGetResource(ThemeManager.LineHighlight, app.ActualThemeVariant, out var brush) && brush is Avalonia.Media.IBrush line)
        {
            Editor.TextArea.TextView.CurrentLineBackground = line;
        }

        Editor.TextArea.TextView.Redraw();
    }

    private void OnActualThemeChanged(object? sender, EventArgs e)
    {
        if (_windowClosed) return;
        ApplyEditorColors();
        ReferenceEditor.TextArea.TextView.Redraw();
        Preview.InvalidateVisual();
        RefreshMenuState();
    }

    internal void ApplySettings()
    {
        var s = _shell.Settings;
        if (_taskProfile is { } taskProfile && taskProfile != s.DefaultProfile) ScheduleTaskRefresh();
        MotionPolicy.Apply(s.ReduceMotion);
        if (s.KnowledgeAssistantEnabled) _knowledgeAssistant?.RefreshSettings();
        else CloseKnowledgeAssistant();
        RefreshNetworkState();
        Editor.FontFamily = new Avalonia.Media.FontFamily(s.EditorFontFamily);
        Editor.FontSize = s.EditorFontSize * s.DocumentTextScale;
        ProseBox.Configure(s.EditorFontFamily, s.EditorFontSize * s.DocumentTextScale, s.SpellCheckEnabled);
        RefreshHybridSource(force: true);
        _spellingUnavailable = false;
        ScheduleSpelling();
        Editor.ShowLineNumbers = s.ShowLineNumbers;
        Editor.Options.HighlightCurrentLine = s.HighlightCurrentLine;
        Editor.Options.IndentationSize = s.TabSize;
        Editor.Options.ConvertTabsToSpaces = s.InsertSpacesForTab;
        foreach (var source in new[] { Editor, ReferenceEditor })
        {
            source.Options.ShowSpaces = s.ShowSpaces;
            source.Options.ShowTabs = s.ShowTabs;
            source.Options.ShowEndOfLine = s.ShowEndOfLine;
            source.Options.ShowColumnRulers = s.ShowColumnRuler;
            source.Options.ColumnRulerPositions = [s.ColumnRulerPosition];
            source.Options.LineHeightFactor = s.EditorLineHeight;
            source.Options.AllowScrollBelowDocument = s.AllowScrollBelowDocument;
            source.Options.CutCopyWholeLine = s.CutCopyWholeLine;
        }
        Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false;
        ReferenceEditor.FontFamily = Editor.FontFamily;
        ReferenceEditor.FontSize = s.EditorFontSize * s.DocumentTextScale;
        RefreshLongLineWrapping();
        Preview.FontSize = s.PreviewFontSize * s.DocumentTextScale;
        // Document typography follows the Windows/browser reading stack rather
        // than inheriting the Inter font used by the application chrome.
        Preview.FontFamily = new Avalonia.Media.FontFamily(s.PreviewFontFamily);
        Preview.ReadingWidth = s.ReadingWidth;
        Preview.UseFullWidth = s.PreviewFullWidth;
        UpdateBrowserAppearance();
        if (Application.Current is { } application)
        {
            ThemeMetrics.Apply(application, s.UiScale);
        }
        Preview.ReduceMotion = MotionPolicy.IsReduced;
        SyncScrollingCheck.IsChecked = s.SyncScroll;
        FullReadingWidthCheck.IsChecked = s.PreviewFullWidth;
        ApplyFindPreferences();
        if (TaskGroupByFile.IsChecked != s.TaskGroupByFile)
        {
            TaskGroupByFile.IsChecked = s.TaskGroupByFile;
            RefreshTaskRows();
        }
        ApplyLibraryVisibility();
        SearchHint.Text = Gesture.Describe(_shell.Registry.GetGesture(CommandIds.QuickOpen));
        RefreshCommandHints();
        ApplyEditorColors();
        UpdateResponsiveLayout();
        if (OverlayLayer.IsVisible) FitOverlayToOwner(OverlayLayer.Bounds.Size);
        UpdatePanelRestoreButtons();
    }

    internal void ApplyTheme()
    {
        if (Application.Current is { } app)
        {
            ThemeManager.Apply(app, _shell.Settings.Theme);
            ApplyEditorColors();
            _colorizerRefresh();
        }
        RefreshMenuState();
    }

    private void _colorizerRefresh() => Editor.TextArea.TextView.Redraw();

    private async void OnErrorReportRequested(object? sender, Tern.App.Shell.ErrorReportEventArgs e)
    {
        try
        {
            if (e.Copy)
            {
                if (Clipboard is { } clipboard) await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, e.Report);
                _shell.SetStatus("Error report copied. Review it before sharing.", Tern.App.Shell.StatusSeverity.Success);
            }
            else _dialogs?.ShowMessage("Error details", e.Report);
        }
        catch (Exception) { /* Clipboard may be unavailable; the banner stays visible. */ }
    }

    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_exitApproved) return;
        e.Cancel = true;
        if (_checkingWindowClose)
        {
            _shell.SetStatus("Finish the open save prompt first.", StatusSeverity.Info);
            return;
        }
        _checkingWindowClose = true;
        try
        {
            if (_focusMode) ToggleFocusMode();
            if (_shown is not null) _shell.RememberViewState(_shown, Editor.CaretOffset, Editor.VerticalOffset);
            var normal = DialogGeometry.LastNormal(this);
            var layout = new WindowLayoutHint(normal?.X ?? Position.X, normal?.Y ?? Position.Y,
                normal?.Width ?? Width, normal?.Height ?? Height, normal?.Maximized ?? WindowState == WindowState.Maximized,
                Sidebar.Bounds.Width, _shell.Settings.SidebarVisible);
            var store = ExploreTaskStore.For(_shell);
            long taskVersion = 0, panelRevision = 0;
            KnowledgeAssistantPanel? panel = null;
            async Task<bool> ConfirmExploreExitAsync()
            {
                panel = _knowledgeAssistant;
                if (panel is not null && !await panel.FlushPendingAsync()) return false;
                panelRevision = panel?.CheckpointRevision ?? 0;
                var snapshot = store.ExitSnapshot();
                taskVersion = snapshot.Version;
                return snapshot.PrivateTasks == 0 || await PromptWindow.AskAsync(this, "Close private Explore tasks?",
                    "Unfinished private Explore tasks are held in memory. Closing Tern will discard them.",
                    ["Keep Tern open", "Close and discard"], 0, 0, 1) == 1;
            }
            bool ExploreStillReady()
            {
                if (store.ExitSnapshot().Version == taskVersion && panel == _knowledgeAssistant
                    && (panel is null || panel.ClosePreparedAt(panelRevision))) return true;
                _shell.SetStatus("An Explore task changed while Tern was closing. Review it and try again.", StatusSeverity.Warning);
                return false;
            }
            if (await _shell.PrepareExitAsync(layout, ConfirmExploreExitAsync, ExploreStillReady,
                () => DialogGeometry.FlushAllAsync(this)))
            {
                _exitApproved = true;
                IsEnabled = false;
                Dispatcher.UIThread.Post(Close);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _shell.ReportUnexpectedError("close Tern", ex);
            if (ex is IOException or UnauthorizedAccessException) _dialogs?.ShowMessage("Tern is still open", "Could not finish closing: " + _shell.PlainProblem(ex));
        }
        finally
        {
            _checkingWindowClose = false;
        }
    }

    private void RebuildPreview() => _ = RebuildPreviewAsync();

    internal Func<Task>? BeforePreviewBuild { get; set; }
    internal Func<string, PreviewOptions, CancellationToken, PreviewDocument>? PreviewBuildOverride { get; set; }
    internal Action? PreviewSnapshotCaptured { get; set; }
    private string? _previewFailureMessage;

    internal Task RebuildPreviewAsync()
    {
        _previewCancellation?.Cancel();
        _requestedPreviewGeneration = ++_previewGeneration;
        PreviewProblem.IsVisible = false;
        if (_shown?.IsContentPending == true)
        {
            ClearPreviewResources();
            ClearRemoteImageConsent();
            return Task.CompletedTask;
        }
        if (_shell.ViewMode == ViewMode.Source) { RefreshSourceRemoteImageConsent(); return Task.CompletedTask; }
        if (!_previewWork.IsCompleted) return _previewWork;
        _previewWork = RunPreviewAsync();
        return _previewWork;
    }

    private async Task RunPreviewAsync()
    {
        // Publish the worker before it can process a request; synchronous bursts
        // then replace the pending generation without capturing old snapshots.
        await Task.Yield();
        while (!_windowClosed && _shell.ViewMode != ViewMode.Source)
        {
            var generation = _requestedPreviewGeneration;
            if (generation != _previewGeneration) return;
            using var cancellation = new CancellationTokenSource();
            _previewCancellation = cancellation;
            try { await BuildPreviewAsync(generation, cancellation.Token); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception ex)
            { if (!_windowClosed && generation == _previewGeneration) ShowPreviewFailure(ex); }
            finally
            {
                if (ReferenceEquals(_previewCancellation, cancellation)) _previewCancellation = null;
            }
            if (_requestedPreviewGeneration == generation) return;
        }
    }

    private async Task BuildPreviewAsync(long generation, CancellationToken token)
    {
        if (_shown is null)
        {
            Preview.Document = null;
            Preview.RemoteImageLoader = null;
            ClearRemoteImageConsent();
            return;
        }

        if (_shown is { FilePath: null, ResourceDocumentPath: null, SourceUrl: { } remoteSource } online)
        {
            var cached = await MarkdownUrlCache.ReadAsync(MarkdownUrlCache.Root(_shell.Paths.StateDirectory), remoteSource, token, includeAssets: false);
            if (cached is not null && !_windowClosed && generation == _previewGeneration && ReferenceEquals(online, _shown))
            {
                online.ResourceDocumentPath = cached.CachedPath;
                online.ResourceFiles = new Dictionary<string, byte[]>();
                if (cached.CachedPath is { } cachedPath)
                {
                    if (_cacheLeases.Remove(online, out var previousLease)) previousLease.Dispose();
                    _cacheLeases[online] = MarkdownUrlCache.AcquireLease(cachedPath);
                }
            }
        }
        if (_shown is null || _windowClosed || generation != _previewGeneration) return;
        try
        {
            if (BeforePreviewBuild is { } before) await before();
            if (_shown is null || _windowClosed || generation != _previewGeneration || token.IsCancellationRequested) return;
            var tab = _shown;
            var options = new PreviewOptions
            {
                ShowEmptyAnchorNames = AnchorNamesCheck.IsChecked == true,
                PrepareBrowserLayout = BrowserLayoutEnabled && TryGetPlatformHandle()?.HandleDescriptor == "HWND",
                Profile = tab.Profile,
                DocumentPath = tab.FilePath ?? tab.ResourceDocumentPath,
                WorkspaceRoot = WorkspaceRootFor(tab),
                Resolver = new ResourceResolverOptions { AdditionalImageFiles = [.. tab.LinkedImageFiles] },
            };
            var snapshot = tab.Session.GetSnapshot();
            PreviewSnapshotCaptured?.Invoke();
            var topLine = _shell.ViewMode == ViewMode.Split ? EditorTopLine() : ContextFor(tab).ReadingLine;
            var builder = PreviewBuildOverride;
            var document = await Task.Run(() => builder is null
                ? PreviewBuilder.Build(snapshot.Text, options, null, token)
                : builder(snapshot.Text, options, token), token);
            if (_windowClosed || generation != _previewGeneration || !ReferenceEquals(tab, _shown)
                || !tab.Session.IsCurrent(snapshot.Revision)) return;
            if (!PreviewOptionsAreCurrent(tab, options))
            {
                RebuildPreview();
                return;
            }
            // A navigation request may arrive while this build is awaiting parsing.
            // Read the latest position only after the tab/revision checks, and before
            // replacing the view can emit position notifications for its old content.
            var context = ContextFor(tab);
            var restoreLine = _shell.ViewMode == ViewMode.Reading ? context.ReadingLine : topLine;
            BindRemoteImages(tab, document, options);
            Preview.Document = document;
            ShowBrowserReading(document, options);
            PreviewProblem.IsVisible = false;
            if (_previewFailureMessage is { } failure)
            {
                if (_shell.Banner?.Text == failure) _shell.DismissBanner();
                _previewFailureMessage = null;
                _shell.SetStatus("Preview updated. Your Markdown is unchanged.", StatusSeverity.Success);
            }
            _renderedPreviewTab = tab;
            _renderedPreviewRevision = snapshot.Revision;
            _renderedPreviewProfile = options.Profile;
            Preview.CanToggleTasks = !tab.IsReadOnly && options.Profile >= Tern.Markdown.MarkdownProfile.Gfm;
            RefreshPreviewFindHighlight();
            UpdateFirstNoteChecklist();
            context.ReadingLine = Math.Max(1, restoreLine);
            if (context.PendingAnchor is { } anchor)
                GoToAnchor(anchor);
            else
                ScrollPreviewTo(Math.Max(1, restoreLine));
            QueueFindReveal();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            if (generation == _previewGeneration && !_windowClosed)
                ShowPreviewFailure(ex);
        }
    }

    private void ShowPreviewFailure(Exception error)
    {
        Preview.Document = null;
        _renderedPreviewTab = null;
        PreviewProblemText.Text = "Preview could not be updated: " + _shell.PlainProblem(error) + "\nYour Markdown is unchanged.";
        _previewFailureMessage = PreviewProblemText.Text;
        PreviewProblem.IsVisible = true;
        _shell.ShowBanner(PreviewProblemText.Text, StatusSeverity.Error,
            new BannerAction("Rebuild preview", async () => { if (!_windowClosed) await RebuildPreviewAsync(); }));
    }

    private async void OnRetryPreviewClick(object? sender, RoutedEventArgs e) => await RebuildPreviewAsync();

    private int EditorTopLine()
    {
        // AvaloniaEdit detaches TextView.Document temporarily while replacing a tab.
        if (_switchingDocument || Editor.TextArea.TextView.Document is null) return 1;
        var line = Editor.TextArea.TextView.GetDocumentLineByVisualTop(Editor.TextArea.TextView.ScrollOffset.Y);
        return line?.LineNumber ?? 1;
    }

    private void ScrollPreviewTo(int line)
    {
        Preview.SuppressNotifications = true;
        Preview.ScrollToSourceLine(line);
        if (BrowserReading.IsVisible) BrowserReading.GoToLine(line);
        Dispatcher.UIThread.Post(() => Preview.SuppressNotifications = false, DispatcherPriority.Background);
    }

    private void WirePreview()
    {
        Preview.LinkActivated += async (_, e) =>
        {
            if (_renderedPreviewTab is not { } source || !ReferenceEquals(source, _shown)
                || !source.Session.IsCurrent(_renderedPreviewRevision))
            {
                _shell.StatusMessage = "The preview changed. Wait for Reading to update, then try the link again.";
                return;
            }
            var result = await _shell.ActivateLinkAsync(e.Resolution, e.OpenInNewTab ? true : null);
            if (result.Outcome == LinkOutcome.ScrolledToAnchor && result.Fragment is { } fragment)
            {
                Preview.ScrollToAnchor(fragment);
            }
            else if (result.Message is { } message)
            {
                _shell.StatusMessage = message;
            }
        };
        Preview.AnchorRequested += (_, e) =>
        {
            GoToAnchor(e.Fragment);
            e.Handled = true;
        };
        Preview.SourceLineActivated += (_, e) =>
        {
            if (ReferenceEquals(_renderedPreviewTab, _shown) && _shown?.Session.IsCurrent(_renderedPreviewRevision) == true)
            {
                if (e.EditSource && _shell.ViewMode == ViewMode.Reading) SetMode(ViewMode.Source);
                GoToLine(e.Line, 0);
                if (e.EditEquation && _shown.Profile == _renderedPreviewProfile && CanRunCommand(CommandIds.MathEquation))
                    _ = OpenRenderedEquationAsync(e.Line);
            }
            else _shell.StatusMessage = "The preview changed. Wait for Reading to update, then try again.";
        };
        Preview.SourceCopyRequested += async (_, e) =>
        {
            if (_previewCopyBusy) { _shell.StatusMessage = "A source copy is already being prepared."; return; }
            var tab = _renderedPreviewTab;
            bool Current() => !_windowClosed && !_switchingDocument && tab is not null
                && ReferenceEquals(tab, _shown) && ReferenceEquals(tab, _renderedPreviewTab)
                && ReferenceEquals(e.Document, Preview.Document) && tab.Profile == _renderedPreviewProfile
                && tab.Session.IsCurrent(_renderedPreviewRevision);
            if (!Current()) { _shell.StatusMessage = "The preview changed. Wait for Reading to update, then try copying again."; return; }
            if (e.Start < 0 || e.Length < 0 || e.Start > Editor.Document.TextLength - e.Length)
            { _shell.StatusMessage = "The source range is no longer available. Wait for Reading to update, then try again."; return; }
            if (Clipboard is not { } clipboard)
            { _shell.StatusMessage = "The clipboard is unavailable. Open Source to copy the text."; return; }

            _previewCopyBusy = true;
            try
            {
                var snapshot = Editor.Document.CreateSnapshot();
                var text = await Task.Run(() => snapshot.GetText(e.Start, e.Length));
                if (!Current()) { _shell.StatusMessage = "The note changed before copying. Wait for Reading to update, then try again."; return; }
                await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text);
                _shell.StatusMessage = "Copied complete block source.";
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or ArgumentOutOfRangeException or System.Runtime.InteropServices.ExternalException)
            {
                _shell.StatusMessage = "Could not copy the block source: " + _shell.PlainProblem(ex);
            }
            finally { _previewCopyBusy = false; }
        };
        Preview.ImageActionRequested += async (_, e) => await RepairPreviewImageAsync(e);
        Preview.TaskActivated += async (_, e) =>
        {
            if (_taskActivationBusy) return;
            var tab = _renderedPreviewTab;
            if (tab is null || !ReferenceEquals(tab, _shown) || !ReferenceEquals(e.Document, Preview.Document)
                || !tab.Session.IsCurrent(_renderedPreviewRevision) || tab.Profile != _renderedPreviewProfile
                || !CanRunCommand(CommandIds.ToggleTask))
            { _shell.StatusMessage = "The task preview changed. Wait for Reading to update, then try again."; return; }
            var snapshot = tab.Session.GetSnapshot();
            var profile = tab.Profile;
            bool Current() => !_windowClosed && _shell.Tabs.Contains(tab) && ReferenceEquals(tab, _shown)
                && tab.Session.IsCurrent(snapshot.Revision) && tab.Profile == profile && !tab.IsReadOnly
                && CanRunCommand(CommandIds.ToggleTask);
            _taskActivationBusy = true;
            try
            {
                var analysis = await AnalyzeCurrentPreviewAsync(tab, snapshot, profile, Current);
                if (analysis is null || !Current())
                {
                    if (!_windowClosed) _shell.StatusMessage = "The note changed while preparing the task. Your text was kept.";
                    return;
                }
                var matches = analysis.Tasks.Where(t => t.Line == e.Line).ToArray();
                if (matches.Length != 1) { _shell.StatusMessage = "Choose the exact task in Source to update it."; return; }
                var task = matches[0];
                if (task.Checked != e.WasChecked || task.Marker.Start < 0 || task.Marker.End > snapshot.Text.Length) return;
                var marker = snapshot.Text[task.Marker.Start..task.Marker.End];
                var replacement = marker switch { "[ ]" => "[x]", "[x]" or "[X]" => "[ ]", " " => "x", "x" or "X" => " ", _ => null };
                if (replacement is null) return;
                tab.ApplyEdits([new Tern.Domain.Text.TextEdit(task.Marker.Start, task.Marker.Length, replacement)]);
                _shell.StatusMessage = "Task updated in the note. Undo to revert; Save to update the file.";
            }
            catch (Exception ex) { if (!_windowClosed) _shell.ReportUnexpectedError("Update preview task", ex); }
            finally { _taskActivationBusy = false; }
        };
        Preview.TopSourceLineChanged += (_, e) =>
        {
            UpdateCurrentSection(e.Line);
            if (_shell.ViewMode == ViewMode.Reading && !Preview.SuppressNotifications && _shown is { } readingTab)
                ContextFor(readingTab).ReadingLine = Math.Max(1, e.Line);
            if (_scrollDragOwner == ScrollDragOwner.Source || WheelOwns(ScrollDragOwner.Source) || _switchingDocument || !ReferenceEquals(_renderedPreviewTab, _shown) || _shown?.Session.IsCurrent(_renderedPreviewRevision) != true || !_shell.Settings.SyncScroll || _shell.ViewMode != ViewMode.Split || Preview.SuppressNotifications || _syncingScroll)
            {
                return;
            }

            ScrollEditorTo(e.Line);
        };
    }

    private void OnEditorScrolled(object? sender, EventArgs e)
    {
        if (_scrollDragOwner == ScrollDragOwner.Preview || WheelOwns(ScrollDragOwner.Preview) || _switchingDocument || !ReferenceEquals(_renderedPreviewTab, _shown) || _shown?.Session.IsCurrent(_renderedPreviewRevision) != true || !_shell.Settings.SyncScroll || _shell.ViewMode != ViewMode.Split || _syncingScroll || Preview.Document is null)
        {
            return;
        }

        QueueSourceToPreviewScroll();
    }

    private void ScrollEditorTo(int line)
    {
        var document = Editor.Document;
        if (document.LineCount == 0)
        {
            return;
        }

        _syncingScroll = true;
        var target = Math.Clamp(line, 1, document.LineCount);
        SetEditorVerticalOffset(Editor.TextArea.TextView.GetVisualTopByDocumentLine(target));
        Dispatcher.UIThread.Post(() => _syncingScroll = false, DispatcherPriority.Background);
    }

    private void SetEditorVerticalOffset(double offset)
    {
        Tern.PreviewView.SmoothScrolling.CancelWithin(Editor);
        Editor.ApplyTemplate();
        // AvaloniaEdit 12's ScrollToVerticalOffset method is an unimplemented compatibility stub.
        if (Editor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } viewer)
            viewer.SetCurrentValue(ScrollViewer.OffsetProperty, new Vector(viewer.Offset.X, offset));
    }

    internal void GoToLine(int line, int column, bool focusEditor = true)
    {
        ResetScrollIntent();
        Tern.PreviewView.SmoothScrolling.CancelWithin(Editor);
        Tern.PreviewView.SmoothScrolling.CancelWithin(Preview);
        if (_shown is { } tab) ContextFor(tab).PendingAnchor = null;
        var document = Editor.Document;
        var clamped = Math.Clamp(line, 1, Math.Max(1, document.LineCount));
        var docLine = document.GetLineByNumber(clamped);
        Editor.CaretOffset = Math.Min(docLine.Offset + Math.Max(0, column - 1), docLine.EndOffset);
        Editor.ScrollTo(clamped, Math.Max(1, column));
        Editor.TextArea.Caret.BringCaretToView();
        if (_shell.ViewMode == ViewMode.Reading)
            NavigateReadingPreviewTo(clamped);
        else if (focusEditor)
        {
            Editor.Focus();
        }
    }

    private void NavigateReadingPreviewTo(int line)
    {
        if (_shown is not { } tab) return;
        var target = Math.Clamp(line, 1, Math.Max(1, Editor.Document.LineCount));
        ContextFor(tab).ReadingLine = target;
        if (ReferenceEquals(_renderedPreviewTab, tab) && tab.Session.IsCurrent(_renderedPreviewRevision))
            ScrollPreviewTo(target);
    }

    private void GoToAnchor(string anchor)
    {
        if (_shown is not { } tab) return;
        var context = ContextFor(tab);
        // Opening a linked document schedules its preview asynchronously. Keep the
        // fragment with that tab until its current model can resolve the target.
        context.PendingAnchor = anchor;
        if (!ReferenceEquals(_renderedPreviewTab, tab) || !tab.Session.IsCurrent(_renderedPreviewRevision)) return;
        context.PendingAnchor = null;
        if (BrowserReading.IsVisible)
        {
            BrowserReading.GoToAnchor(anchor);
            return;
        }
        var found = Preview.ScrollToAnchor(anchor);
        ReportFragment(Uri.UnescapeDataString(anchor.TrimStart('#')), found);
    }

    private void ApplyViewMode()
    {
        var mode = _shell.ViewMode;
        if (_shown is { } tab && _contexts.TryGetValue(tab, out var context))
        {
            if (mode == ViewMode.Reading && EditorHost.IsVisible) context.ReadingLine = EditorTopLine();
            else if (mode != ViewMode.Reading && !EditorHost.IsVisible && PreviewHost.IsVisible)
                ScrollEditorTo(Math.Max(1, CurrentReadingLine));
        }
        SourceButton.IsChecked = mode == ViewMode.Source;
        SplitButton.IsChecked = mode == ViewMode.Split;
        ReadingButton.IsChecked = mode == ViewMode.Reading;
        UpdateResponsiveLayout();
        RebuildPreview();
        Dispatcher.UIThread.Post(() =>
        {
            if (FindBar.IsVisible) FindBox.Focus();
            else FocusVisibleContent();
        }, DispatcherPriority.Loaded);
        UpdatePanelRestoreButtons();
    }

    private void FocusVisibleContent()
    {
        if (_windowClosed || _shown is null) return;
        if (_shell.ViewMode == ViewMode.Reading)
        {
            if (!Preview.Focus()) ReadingOptionsButton.Focus();
        }
        else Editor.TextArea.Focus();
    }

    private void UpdateChrome()
    {
        ObserveUiRefresh?.Invoke(UiRefreshMetric.Chrome);
        var hasSavedFile = _shown?.FilePath is not null;
        var tab = _shown;
        var hasTab = tab is not null;
        var online = tab is { IsExternalDraft: true, FilePath: null };
        LocationBadge.IsVisible = hasTab && Width >= 1180 * ThemeMetrics.LayoutScale(_shell.Settings);
        LocationBadgeText.Text = online ? tab!.IsCachedSource ? "From URL · cached copy" : "From URL" : tab?.FilePath is not null ? tab.SourceUrl is null ? "Local file" : "Saved local copy" : "Unsaved draft";
        ToolTip.SetTip(LocationBadge, online
            ? "This tab was opened from a URL. Save As creates a local file; changes are not uploaded."
            : "This tab is a local file or a new local document. Linked web images may still load from their source.");
        DocumentActions.IsVisible = hasTab;
        StatusPosition.IsVisible = StatusProtection.IsVisible = hasTab;
        SetWelcomeDetailsVisibility();
        UpdateFirstNoteChecklist();
        ContentSplitter.IsVisible = hasTab && _shell.ViewMode == ViewMode.Split && !_previewSpaceSuppressed;
        InspectorContent.IsVisible = hasTab;
        InspectorEmpty.IsVisible = !hasTab;
        EditorHost.IsVisible = hasTab && _shell.ViewMode != ViewMode.Reading;
        PreviewHost.IsVisible = hasTab && _shell.ViewMode != ViewMode.Source && !_previewSpaceSuppressed;
        Title = tab is null ? "Tern" : $"{(tab.IsDirty ? "● " : string.Empty)}{tab.DisplayName} — Tern";
        Breadcrumb.Text = BreadcrumbFor(tab);
        DocumentCaption.Text = tab is null ? "Your writing desk" : tab.DisplayName + (tab.IsDirty ? "  ·  Unsaved changes" : string.Empty);
        RefreshCommandAvailability();
        UpdatePanelRestoreButtons();
    }

    private void UpdatePanelRestoreButtons()
    {
        RefreshMenuState();
        RestoreLibraryButton.IsVisible = !Sidebar.IsVisible;
        RestoreInspectorButton.IsVisible = !RightPanel.IsVisible;
        RestoreReferenceButton.IsVisible = _shown is not null && _referenceRequested && !ReferencePane.IsVisible;
        RestoreReadingButton.IsVisible = _shown is not null && (_shell.ViewMode == ViewMode.Source || _previewSpaceSuppressed);
    }

    private string BreadcrumbFor(DocumentTab? tab)
    {
        if (tab is null)
        {
            return string.Empty;
        }

        if (tab.FilePath is not { } path)
        {
            return "/  " + tab.DisplayName;
        }

        var root = _shell.Workspace?.Root;
        var relative = root is not null && _shell.Workspace!.IsInside(path) ? Path.GetRelativePath(root, path) : path;
        return "/  " + string.Join("  /  ", relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).TakeLast(3));
    }

    private void OnTabSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_syncingTabs && TabStrip.SelectedItem is DocumentTab tab && !ReferenceEquals(tab, _shell.ActiveTab))
        {
            _shell.SelectTab(tab, TabActivationReason.User);
        }
    }

    private async void OnTabCloseClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is DocumentTab tab)
        {
            await _shell.CloseTabAsync(tab);
            e.Handled = true;
        }
    }

    private void OnNewTabClick(object? sender, RoutedEventArgs e) => CreateBlankDocument();

    private void CreateBlankDocument()
    {
        _shell.NewDocument();
        FocusNewDocument();
    }

    private void FocusNewDocument()
    {
        var tab = _shown;
        if (_shell.ViewMode == ViewMode.Reading) SetMode(ViewMode.Source);
        // The text area may still be waiting for its first layout after the home screen.
        Dispatcher.UIThread.Post(() =>
        {
            if (!_windowClosed && ReferenceEquals(tab, _shown) && !IsOverlayOpen && !FindBar.IsVisible)
                FocusVisibleContent();
        }, DispatcherPriority.Loaded);
    }

    private void OnModeClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string tag } && Enum.TryParse<ViewMode>(tag, out var mode))
        {
            var id = mode switch { ViewMode.Source => CommandIds.ViewSource, ViewMode.Reading => CommandIds.ViewReading, _ => CommandIds.ViewSplit };
            if (!CanRunCommand(id)) return;
            SetMode(mode);
        }
    }

    private void OnSearchBoxClick(object? sender, RoutedEventArgs e) => ShowQuickOpen(string.Empty);
}
