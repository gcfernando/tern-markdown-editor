using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Tern.Desktop.Editing;
using Tern.Desktop.Themes;
using Tern.Domain.Merging;

namespace Tern.Desktop.Views;

/// <summary>Read-only, line-mapped comparisons with virtualized source display.</summary>
internal sealed class DiffView : Grid
{
    private static readonly SemaphoreSlim PreparationSlots = new(2, 2);
    private readonly AccessibleMarkdownEditor _left = Pane();
    private readonly AccessibleMarkdownEditor _right = Pane();
    private readonly DiffLineRenderer _leftChanges;
    private readonly DiffLineRenderer _rightChanges;
    private readonly DiffMarkerMargin _leftMarkers;
    private readonly DiffMarkerMargin _rightMarkers;
    private readonly TextBlock _leftLabel = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _rightLabel = new() { FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _copyStatus = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button _previous = new() { Content = "Previous change", IsEnabled = false };
    private readonly Button _next = new() { Content = "Next change", IsEnabled = false };
    private readonly Button _copyLeft = new() { Content = "Copy all", IsEnabled = false };
    private readonly Button _copyRight = new() { Content = "Copy all", IsEnabled = false };
    private readonly CheckBox _synchronize = new() { Content = "Synchronize scrolling", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly CheckBox _wholeFile = new() { Content = "View whole file (one pane)", VerticalAlignment = VerticalAlignment.Center, IsEnabled = false };
    private readonly AccessibleMarkdownEditor _inline = Pane();
    private readonly DiffLineRenderer _removedLines = new(ThemeManager.DiffDeletedBackground);
    private readonly DiffLineRenderer _addedLines = new(ThemeManager.DiffAddedBackground);
    private readonly DiffMarkerMargin _removedMarkers;
    private readonly DiffMarkerMargin _addedMarkers;
    private readonly Grid _sideBySide = new() { ColumnDefinitions = new ColumnDefinitions("*,12,*") };
    private readonly Grid _wholeFileHost = new() { RowDefinitions = new RowDefinitions("Auto,*"), IsVisible = false, [!RowSpacingProperty] = GuideParts.Space(4).ToBinding() };
    private InlineDiff? _inlineView;
    private int _inlineGeneration;
    private readonly object _preparationLock = new();
    private CancellationTokenSource? _preparation;
    private DiffMap? _map;
    private string _leftInput = string.Empty;
    private string? _leftOverride;
    private int _generation;
    private int _current = -1;
    private bool _changingScroll;
    private TextEditor? _mirrorTarget;
    private int _scrollGeneration;
    private bool _reloadOnAttach;

    public DiffView(string leftLabel, string rightLabel, bool leftIsRemoval = true)
    {
        RowDefinitions = new RowDefinitions("Auto,*");
        this[!RowSpacingProperty] = GuideParts.Space(8).ToBinding();
        _leftLabel.Text = leftLabel;
        _rightLabel.Text = rightLabel;
        _leftChanges = new DiffLineRenderer(leftIsRemoval ? ThemeManager.DiffDeletedBackground : ThemeManager.DiffAddedBackground);
        _rightChanges = new DiffLineRenderer(ThemeManager.DiffAddedBackground);
        _left.TextArea.TextView.BackgroundRenderers.Add(_leftChanges);
        _right.TextArea.TextView.BackgroundRenderers.Add(_rightChanges);
        _leftMarkers = new DiffMarkerMargin(_left, _leftChanges, leftIsRemoval ? "-" : "+",
            leftIsRemoval ? ThemeManager.GitDeleted : ThemeManager.GitAdded);
        _rightMarkers = new DiffMarkerMargin(_right, _rightChanges, "+", ThemeManager.GitAdded);
        _left.TextArea.LeftMargins.Insert(0, _leftMarkers);
        _right.TextArea.LeftMargins.Insert(0, _rightMarkers);
        _inline.TextArea.TextView.BackgroundRenderers.Add(_removedLines);
        _inline.TextArea.TextView.BackgroundRenderers.Add(_addedLines);
        _removedMarkers = new DiffMarkerMargin(_inline, _removedLines, "-", ThemeManager.GitDeleted);
        _addedMarkers = new DiffMarkerMargin(_inline, _addedLines, "+", ThemeManager.GitAdded);
        _inline.TextArea.LeftMargins.Insert(0, _removedMarkers);
        _inline.TextArea.LeftMargins.Insert(1, _addedMarkers);
        AutomationProperties.SetName(_inline, "Whole file with changes marked");
        AutomationProperties.SetHelpText(_inline, "Read-only. The whole file in one pane. Red lines (-) were removed, green lines (+) were added and blue lines (~) were edited.");
        AutomationProperties.SetHelpText(_wholeFile, "Show the entire file in one pane with removed, added and edited lines marked in place. Turn off to compare side by side.");
        BindSelectionCopy(_inline);
        _wholeFile.IsCheckedChanged += (_, _) => UpdateLayoutMode();
        AutomationProperties.SetHelpText(_left, $"Read-only comparison. Lines marked {_leftMarkers.Marker} appear only on this side.");
        AutomationProperties.SetHelpText(_right, "Read-only comparison. Lines marked + appear only on this side.");
        BindSelectionCopy(_left);
        BindSelectionCopy(_right);
        NamePanes();
        AutomationProperties.SetName(_previous, "Go to previous change");
        AutomationProperties.SetName(_next, "Go to next change");
        AutomationProperties.SetHelpText(_synchronize, "Turn off to scroll the versions independently.");
        AutomationProperties.SetLiveSetting(_summary, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_copyStatus, AutomationLiveSetting.Polite);
        _previous.Click += (_, _) => Step(-1);
        _next.Click += (_, _) => Step(1);
        _copyLeft.Click += async (_, _) => await CopyAsync(left: true);
        _copyRight.Click += async (_, _) => await CopyAsync(left: false);
        _synchronize.IsCheckedChanged += (_, _) =>
        {
            if (_synchronize.IsChecked == true) Mirror(_left, _right, leftToRight: true);
        };

        var actions = new WrapPanel
        {
            [!WrapPanel.ItemSpacingProperty] = GuideParts.Space(8).ToBinding(),
            [!WrapPanel.LineSpacingProperty] = GuideParts.Space(4).ToBinding(),
            Children = { _previous, _next, _synchronize, _wholeFile },
        };
        var header = new StackPanel
        {
            [!StackPanel.SpacingProperty] = GuideParts.Space(4).ToBinding(),
            Children = { _summary, actions, _copyStatus },
        };
        Children.Add(header);

        _sideBySide.Children.Add(Labeled(_leftLabel, _copyLeft, _left, 0));
        _sideBySide.Children.Add(Labeled(_rightLabel, _copyRight, _right, 2));
        var paneSplitter = new GridSplitter { Name = "DiffPaneSplitter", ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.SizeWestEast), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(paneSplitter, "Resize the two file versions");
        ToolTip.SetTip(paneSplitter, "Drag to resize the two file versions");
        SetColumn(paneSplitter, 1);
        _sideBySide.Children.Add(paneSplitter);
        _sideBySide.ColumnDefinitions[0].MinWidth = _sideBySide.ColumnDefinitions[2].MinWidth = 160;
        SetRow(_sideBySide, 1);
        Children.Add(_sideBySide);
        var wholeHeading = new TextBlock { Text = "Whole file · red - removed · green + added · blue ~ edited", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        _wholeFileHost.Children.Add(wholeHeading);
        var wholeFrame = new Border { BorderThickness = new Thickness(1), [!Border.CornerRadiusProperty] = GuideParts.Radius("Control").ToBinding(), Child = _inline };
        wholeFrame.Bind(Border.BorderBrushProperty, _inline.GetResourceObservable(ThemeManager.ControlBorder));
        SetRow(wholeFrame, 1);
        _wholeFileHost.Children.Add(wholeFrame);
        SetRow(_wholeFileHost, 1);
        Children.Add(_wholeFileHost);
        _left.TextArea.TextView.ScrollOffsetChanged += (_, _) => Mirror(_left, _right, leftToRight: true);
        _right.TextArea.TextView.ScrollOffsetChanged += (_, _) => Mirror(_right, _left, leftToRight: false);
    }

    public string LeftLabel
    {
        get => _leftLabel.Text ?? string.Empty;
        set { _leftLabel.Text = value; NamePanes(); }
    }

    public string RightLabel
    {
        get => _rightLabel.Text ?? string.Empty;
        set { _rightLabel.Text = value; NamePanes(); }
    }

    public string LeftSource { get; private set; } = string.Empty;
    public string RightSource { get; private set; } = string.Empty;
    public int ChangeCount => _map?.Blocks.Count ?? 0;
    public string SummaryText => _summary.Text ?? string.Empty;
    public bool CanStep => ChangeCount > 0;
    internal Task ComparisonWork { get; private set; } = Task.CompletedTask;
    internal TextEditor LeftPane => _left;
    internal TextEditor RightPane => _right;
    internal CheckBox SynchronizeScrolling => _synchronize;
    internal Action<CancellationToken>? BeforeComparison { get; set; }

    /// <summary>Replaces both sides; an override explains why the left side cannot be compared.</summary>
    public void Show(string? left, string right, string? leftOverride = null)
    {
        CancelPreparation();
        var generation = ++_generation;
        _current = -1;
        _leftInput = left ?? string.Empty;
        _leftOverride = leftOverride;
        LeftSource = leftOverride ?? _leftInput;
        RightSource = right;
        _copyLeft.IsEnabled = leftOverride is null;
        _copyRight.IsEnabled = true;
        _copyStatus.IsVisible = false;
        ClearDocuments();
        _summary.Text = "Preparing comparison…";
        var cancellation = new CancellationTokenSource();
        lock (_preparationLock) _preparation = cancellation;
        ComparisonWork = PrepareAsync(_leftInput, right, leftOverride, generation, cancellation, BeforeComparison);
    }

    private async Task PrepareAsync(string left, string right, string? leftOverride, int generation, CancellationTokenSource cancellation, Action<CancellationToken>? beforeComparison)
    {
        var token = cancellation.Token;
        try
        {
            await PreparationSlots.WaitAsync(token).ConfigureAwait(false);
            Prepared prepared;
            try
            {
                prepared = await Task.Run(() =>
                {
                    beforeComparison?.Invoke(token);
                    return Build(left, right, leftOverride, token);
                }, token).ConfigureAwait(false);
            }
            finally { PreparationSlots.Release(); }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested || generation != _generation) return;
                prepared.Left.SetOwnerThread(Thread.CurrentThread);
                prepared.Right.SetOwnerThread(Thread.CurrentThread);
                _left.Document = prepared.Left;
                _right.Document = prepared.Right;
                _map = prepared.Map;
                _leftChanges.Changed = _map?.LeftChanged ?? [];
                _rightChanges.Changed = _map?.RightChanged ?? [];
                (_leftChanges.Edited, _rightChanges.Edited) = EditedLines(_map);
                _leftMarkers.InvalidateVisual();
                _rightMarkers.InvalidateVisual();
                _left.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
                _right.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
                _previous.IsEnabled = _next.IsEnabled = CanStep;
                _wholeFile.IsEnabled = _map is { Analyzed: true } && leftOverride is null;
                UpdateLayoutMode();
                _summary.Text = leftOverride is not null ? string.Empty
                    : _map is not { Analyzed: true }
                        ? "These files are too large to compare line by line. Both full texts remain available; synchronized scrolling follows line numbers."
                        : _map.Blocks.Count == 0 ? "The two versions are identical."
                        : $"{_map.Blocks.Count} change{(_map.Blocks.Count == 1 ? string.Empty : "s")}: {Describe(_map)}.";
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested || generation != _generation) return;
                ClearDocuments();
                _summary.Text = "Could not prepare the comparison: " + Tern.App.Shell.UserProblem.Plain(error)
                    + ". The source texts are unchanged and can still be copied.";
            });
        }
        finally
        {
            lock (_preparationLock)
            {
                if (ReferenceEquals(_preparation, cancellation)) _preparation = null;
            }
            cancellation.Dispose();
        }
    }

    private static Prepared Build(string left, string right, string? leftOverride, CancellationToken token)
    {
        var map = leftOverride is null ? DiffMap.Compute(left, right, token) : null;
        token.ThrowIfCancellationRequested();
        var leftDocument = new TextDocument(leftOverride ?? left);
        token.ThrowIfCancellationRequested();
        var rightDocument = new TextDocument(right);
        token.ThrowIfCancellationRequested();
        leftDocument.SetOwnerThread(null);
        rightDocument.SetOwnerThread(null);
        return new Prepared(leftDocument, rightDocument, map);
    }

    /// <summary>Lines that were rewritten in place (present on both sides of one block) are edits; surplus lines are pure additions or removals.</summary>
    private static (bool[] Left, bool[] Right) EditedLines(DiffMap? map)
    {
        if (map is not { Analyzed: true }) return ([], []);
        var left = new bool[map.LeftChanged.Length];
        var right = new bool[map.RightChanged.Length];
        foreach (var block in map.Blocks)
        {
            var paired = Math.Min(block.LeftCount, block.RightCount);
            for (var i = 0; i < paired; i++)
            {
                if (block.LeftStart + i < left.Length) left[block.LeftStart + i] = true;
                if (block.RightStart + i < right.Length) right[block.RightStart + i] = true;
            }
        }
        return (left, right);
    }

    private static string Describe(DiffMap map)
    {
        int added = 0, edited = 0, removed = 0;
        foreach (var block in map.Blocks)
        {
            var paired = Math.Min(block.LeftCount, block.RightCount);
            edited += paired;
            added += block.RightCount - paired;
            removed += block.LeftCount - paired;
        }
        return $"{added:N0} added (+) · {edited:N0} edited (~) · {removed:N0} removed (-)";
    }

    internal bool ShowingWholeFile => _wholeFile.IsChecked == true && _map is { Analyzed: true };
    internal CheckBox WholeFileToggle => _wholeFile;
    internal TextEditor WholeFilePane => _inline;
    internal Task WholeFileWork { get; private set; } = Task.CompletedTask;

    private void UpdateLayoutMode()
    {
        var whole = ShowingWholeFile;
        _wholeFileHost.IsVisible = whole;
        _sideBySide.IsVisible = !whole;
        if (!whole || _map is not { } map) return;
        if (_inlineView is not null) return;
        var generation = ++_inlineGeneration;
        WholeFileWork = BuildInlineAsync(map, generation);
    }

    private async Task BuildInlineAsync(DiffMap map, int generation)
    {
        try
        {
            var (view, document) = await Task.Run(() =>
            {
                var built = map.BuildInline();
                var doc = new TextDocument(built.Text);
                doc.SetOwnerThread(null);
                return (built, doc);
            }).ConfigureAwait(true);
            if (generation != _inlineGeneration) return;
            document.SetOwnerThread(Thread.CurrentThread);
            _inlineView = view;
            _inline.Document = document;
            _removedLines.Changed = view.Kinds.Select(kind => kind == 1).ToArray();
            _addedLines.Changed = view.Kinds.Select(kind => kind is 2 or 3).ToArray();
            _addedLines.Edited = view.Kinds.Select(kind => kind == 3).ToArray();
            _removedMarkers.InvalidateVisual();
            _addedMarkers.InvalidateVisual();
            _inline.TextArea.TextView.InvalidateLayer(KnownLayer.Background);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            if (generation != _inlineGeneration) return;
            _wholeFile.IsChecked = false;
            _summary.Text = "Could not show the whole file: " + Tern.App.Shell.UserProblem.Plain(error) + ". The side-by-side view is still available.";
        }
    }

    public void Step(int direction)
    {
        if (_map is not { Blocks.Count: > 0 } map) return;
        _current = _current < 0 ? (direction < 0 ? map.Blocks.Count - 1 : 0)
            : (_current + (direction < 0 ? -1 : 1) + map.Blocks.Count) % map.Blocks.Count;
        var block = map.Blocks[_current];
        _summary.Text = $"Change {_current + 1} of {map.Blocks.Count} · {Describe(map)}.";
        SuppressScrollEvents();
        if (ShowingWholeFile)
        {
            if (_inlineView is { } view && _current < view.BlockStarts.Length) ScrollTo(_inline, view.BlockStarts[_current], view.BlockLengths[_current]);
            return;
        }
        ScrollTo(_left, block.LeftStart, block.LeftCount);
        ScrollTo(_right, block.RightStart, block.RightCount);
    }

    private void Mirror(TextEditor from, TextEditor to, bool leftToRight)
    {
        if (_changingScroll || ReferenceEquals(_mirrorTarget, from) || _synchronize.IsChecked != true
            || _map is not { } map || from.Document is not { } source || to.Document is not { } target) return;
        var sourceView = from.TextArea.TextView;
        var targetView = to.TextArea.TextView;
        if (sourceView.Document is null || targetView.Document is null) return;
        var sourceY = sourceView.ScrollOffset.Y;
        var sourceLine = sourceView.GetDocumentLineByVisualTop(sourceY).LineNumber;
        sourceLine = Math.Clamp(sourceLine, 1, source.LineCount);
        var targetLine = Math.Clamp((leftToRight ? map.MapLeftLine(sourceLine - 1) : map.MapRightLine(sourceLine - 1)) + 1, 1, target.LineCount);
        var withinLine = Math.Max(0, sourceY - sourceView.GetVisualTopByDocumentLine(sourceLine));
        var targetTop = targetView.GetVisualTopByDocumentLine(targetLine);
        var targetHeight = targetLine < target.LineCount
            ? targetView.GetVisualTopByDocumentLine(targetLine + 1) - targetTop : targetView.DefaultLineHeight;
        var offset = targetTop + Math.Min(withinLine, Math.Max(0, targetHeight - 0.01));
        _mirrorTarget = to;
        var generation = ++_scrollGeneration;
        SetOffset(to, offset);
        Dispatcher.UIThread.Post(() => { if (generation == _scrollGeneration) _mirrorTarget = null; }, DispatcherPriority.Background);
    }

    private void SuppressScrollEvents()
    {
        _changingScroll = true;
        var generation = ++_scrollGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (generation != _scrollGeneration) return;
            _changingScroll = false;
            _mirrorTarget = null;
        }, DispatcherPriority.Background);
    }

    private static void ScrollTo(TextEditor editor, int zeroBasedLine, int changedLines)
    {
        if (editor.Document is not { } document || editor.TextArea.TextView.Document is null) return;
        var line = Math.Clamp(zeroBasedLine + 1, 1, document.LineCount);
        var start = document.GetLineByNumber(line).Offset;
        var after = zeroBasedLine + changedLines + 1;
        var end = changedLines == 0 ? start
            : after <= document.LineCount ? document.GetLineByNumber(after).Offset : document.TextLength;
        editor.Select(start, Math.Max(0, end - start));
        editor.CaretOffset = start;
        SetOffset(editor, editor.TextArea.TextView.GetVisualTopByDocumentLine(line));
    }

    private static void SetOffset(TextEditor editor, double offset)
    {
        editor.ApplyTemplate();
        if (editor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } viewer)
            viewer.SetCurrentValue(ScrollViewer.OffsetProperty, new Vector(viewer.Offset.X, offset));
    }

    private Task CopyAsync(bool left) => CopyTextAsync(left ? LeftSource : RightSource,
        "Copied the complete text, including its original line endings.");

    private void BindSelectionCopy(TextEditor editor)
    {
        editor.TextArea.CommandBindings.Insert(0, new RoutedCommandBinding(ApplicationCommands.Copy,
            async (_, _) =>
            {
                if (editor.Document is not { } document) return;
                var text = editor.TextArea.Selection.GetText();
                if (text.Length == 0 && editor.Options.CutCopyWholeLine)
                {
                    var line = document.GetLineByOffset(editor.CaretOffset);
                    text = document.GetText(line.Offset, line.TotalLength);
                }
                if (text.Length > 0) await CopyTextAsync(text, "Copied the selected text with its original line endings.");
            },
            (_, args) => args.CanExecute = editor.Document is not null
                && (!editor.TextArea.Selection.IsEmpty || editor.Options.CutCopyWholeLine)));
    }

    private async Task CopyTextAsync(string source, string success)
    {
        var generation = _generation;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
                ?? throw new InvalidOperationException("The clipboard is not available.");
            await clipboard.SetTextAsync(source);
            if (generation != _generation) return;
            _copyStatus.Text = success;
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
        {
            if (generation != _generation) return;
            _copyStatus.Text = "Could not copy the text: " + Tern.App.Shell.UserProblem.Plain(error);
        }
        _copyStatus.IsVisible = true;
    }

    private void CancelPreparation()
    {
        lock (_preparationLock)
        {
            var previous = _preparation;
            _preparation = null;
            previous?.Cancel();
        }
    }

    private void ClearDocuments()
    {
        _map = null;
        _leftChanges.Changed = [];
        _rightChanges.Changed = [];
        _leftChanges.Edited = _rightChanges.Edited = [];
        _leftMarkers.InvalidateVisual();
        _rightMarkers.InvalidateVisual();
        _previous.IsEnabled = _next.IsEnabled = false;
        _wholeFile.IsEnabled = false;
        ++_inlineGeneration;
        _inlineView = null;
        _removedLines.Changed = _addedLines.Changed = _addedLines.Edited = [];
        _inline.SetCurrentValue(TextEditor.DocumentProperty, null);
        _sideBySide.IsVisible = true;
        _wholeFileHost.IsVisible = false;
        _left.SetCurrentValue(TextEditor.DocumentProperty, null);
        _right.SetCurrentValue(TextEditor.DocumentProperty, null);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ++_generation;
        CancelPreparation();
        ClearDocuments();
        _reloadOnAttach = true;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_reloadOnAttach) return;
        _reloadOnAttach = false;
        Show(_leftInput, RightSource, _leftOverride);
    }

    private void NamePanes()
    {
        AutomationProperties.SetName(_left, _leftLabel.Text ?? "Left version");
        AutomationProperties.SetName(_right, _rightLabel.Text ?? "Right version");
        AutomationProperties.SetName(_copyLeft, "Copy all " + (_leftLabel.Text ?? "left version") + " text");
        AutomationProperties.SetName(_copyRight, "Copy all " + (_rightLabel.Text ?? "right version") + " text");
    }

    private static AccessibleMarkdownEditor Pane()
    {
        var editor = new AccessibleMarkdownEditor
        {
            IsReadOnly = true,
            WordWrap = false,
            ShowLineNumbers = true,
            FontFamily = new FontFamily("Cascadia Code, Consolas, monospace"),
        };
        editor.Options.EnableHyperlinks = false;
        editor.Options.EnableEmailHyperlinks = false;
        editor.TextArea.TextView.CurrentLineBackground = null;
        return editor;
    }

    private static Grid Labeled(TextBlock label, Button copy, Control editor, int column)
    {
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), [!Grid.RowSpacingProperty] = GuideParts.Space(4).ToBinding() };
        var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), [!Grid.ColumnSpacingProperty] = GuideParts.Space(4).ToBinding() };
        heading.Children.Add(label);
        Grid.SetColumn(copy, 1);
        heading.Children.Add(copy);
        grid.Children.Add(heading);
        var frame = new Border { BorderThickness = new Thickness(1), [!Border.CornerRadiusProperty] = GuideParts.Radius("Control").ToBinding(), Child = editor };
        frame.Bind(Border.BorderBrushProperty, editor.GetResourceObservable(ThemeManager.ControlBorder));
        SetRow(frame, 1);
        grid.Children.Add(frame);
        SetColumn(grid, column);
        return grid;
    }

    private sealed record Prepared(TextDocument Left, TextDocument Right, DiffMap? Map);

    private sealed class DiffMarkerMargin : TemplatedControl
    {
        private readonly TextEditor _editor;
        private readonly DiffLineRenderer _changes;

        public DiffMarkerMargin(TextEditor editor, DiffLineRenderer changes, string marker, string resourceKey)
        {
            _editor = editor;
            _changes = changes;
            Marker = marker;
            IsHitTestVisible = false;
            ClipToBounds = true;
            FontWeight = FontWeight.Bold;
            this[!FontFamilyProperty] = editor.GetObservable(TextEditor.FontFamilyProperty).ToBinding();
            this[!FontSizeProperty] = editor.GetObservable(TextEditor.FontSizeProperty).ToBinding();
            this[!ForegroundProperty] = editor.GetResourceObservable(resourceKey).ToBinding();
            AutomationProperties.SetName(this, "Changed line markers");
        }

        public string Marker { get; }

        protected override Size MeasureOverride(Size availableSize) =>
            new(Math.Max(18, FontSize * 1.5), 0);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == FontSizeProperty) InvalidateMeasure();
            if (change.Property == FontSizeProperty || change.Property == FontFamilyProperty
                || change.Property == ForegroundProperty) InvalidateVisual();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            _editor.TextArea.TextView.VisualLinesChanged += OnViewChanged;
            _editor.TextArea.TextView.ScrollOffsetChanged += OnViewChanged;
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            _editor.TextArea.TextView.VisualLinesChanged -= OnViewChanged;
            _editor.TextArea.TextView.ScrollOffsetChanged -= OnViewChanged;
            base.OnDetachedFromVisualTree(e);
        }

        private void OnViewChanged(object? sender, EventArgs e) => InvalidateVisual();

        public override void Render(DrawingContext context)
        {
            var view = _editor.TextArea.TextView;
            if (!view.VisualLinesValid || Foreground is not { } foreground) return;
            var text = new FormattedText(Marker, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily, FontStyle.Normal, FontWeight.Bold), FontSize, foreground);
            IBrush? blue = null;
            if (Application.Current is { } app && app.TryGetResource(ThemeManager.GitModified, app.ActualThemeVariant, out var found)) blue = found as IBrush;
            var edit = new FormattedText("~", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily, FontStyle.Normal, FontWeight.Bold), FontSize, blue ?? foreground);
            foreach (var visual in view.VisualLines)
            {
                var line = visual.FirstDocumentLine.LineNumber - 1;
                if (line >= _changes.Changed.Length || !_changes.Changed[line]) continue;
                if (line < _changes.Edited.Length && _changes.Edited[line])
                {
                    context.DrawText(edit, new Point(Math.Max(0, (Bounds.Width - edit.Width) / 2),
                        visual.VisualTop - view.ScrollOffset.Y + Math.Max(0, (visual.Height - edit.Height) / 2)));
                    continue;
                }
                var top = visual.VisualTop - view.ScrollOffset.Y;
                context.DrawText(text, new Point(Math.Max(0, (Bounds.Width - text.Width) / 2),
                    top + Math.Max(0, (visual.Height - text.Height) / 2)));
            }
        }
    }

    internal sealed class DiffLineRenderer(string resourceKey) : IBackgroundRenderer
    {
        public bool[] Changed { get; set; } = [];
        public bool[] Edited { get; set; } = [];
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (!textView.VisualLinesValid || Application.Current is not { } app
                || !app.TryGetResource(resourceKey, app.ActualThemeVariant, out var value) || value is not IBrush brush) return;
            app.TryGetResource(ThemeManager.DiffChangedBackground, app.ActualThemeVariant, out var changedValue);
            var changedBrush = changedValue as IBrush;
            app.TryGetResource(ThemeManager.GitModified, app.ActualThemeVariant, out var barValue);
            var changedBar = barValue as IBrush;
            app.TryGetResource(resourceKey == ThemeManager.DiffDeletedBackground ? ThemeManager.GitDeleted : ThemeManager.GitAdded, app.ActualThemeVariant, out var accentValue);
            var accent = accentValue as IBrush;
            foreach (var visual in textView.VisualLines)
            {
                var line = visual.FirstDocumentLine.LineNumber - 1;
                if (line >= Changed.Length || !Changed[line]) continue;
                var top = visual.VisualTop - textView.ScrollOffset.Y;
                var edited = line < Edited.Length && Edited[line];
                drawingContext.FillRectangle(edited ? changedBrush ?? brush : brush, new Rect(0, top, textView.Bounds.Width, visual.Height));
                var stripe = edited ? changedBar : accent;
                if (stripe is not null) drawingContext.FillRectangle(stripe, new Rect(0, top, 4, visual.Height));
            }
        }
    }
}
