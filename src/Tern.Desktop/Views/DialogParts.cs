using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Tern.Desktop.Services;
using Tern.Desktop.Themes;

namespace Tern.Desktop.Views;

/// <summary>Shared construction helpers for the code-built dialog windows.</summary>
internal static class DialogParts
{
    /// <summary>One themed, vertically scrollable panel shell shared by compact popup surfaces.</summary>
    public static Flyout PanelFlyout(Control? content = null)
    {
        var flyout = new Flyout { Content = content };
        flyout.FlyoutPresenterClasses.Add("tern-popup");
        return flyout;
    }

    private static int _fitContentHeightCount;
    private static int _normalizeActionsCount;
    internal static int FitContentHeightCount => Volatile.Read(ref _fitContentHeightCount);
    internal static int NormalizeActionsCount => Volatile.Read(ref _normalizeActionsCount);

    /// <summary>Keep setup steps in one stable viewport, sized like the settings window that opened them.</summary>
    public static void SetupWizard(Window window, string title, DialogGuidance guidanceKey, DialogSizeFamily? sizeFamily = null)
    {
        window.Classes.Add("ai-connection-wizard");
        Setup(window, title, 940, 760, guidanceKey, stableViewport: true, sizeFamily: sizeFamily);
    }

    public static void Setup(Window window, string title, double width, double height, DialogGuidance guidanceKey,
        bool stableViewport = false, bool guidance = true, bool fitContentOnFirstOpen = false,
        DialogSizeFamily? sizeFamily = null, NavigationMethod initialFocus = NavigationMethod.Tab)
    {
        window.Title = title;
        var textScale = Math.Max(1, GuideParts.Scaled(14) / 14);
        window.Width = width * textScale;
        window.Height = height * textScale;
        window.CanResize = true;
        window.CanMaximize = true;
        window.CanMinimize = false;
        window.MinWidth = Math.Min(width, 360) * Math.Min(textScale, 1.6);
        window.MinHeight = Math.Min(height, 240) * textScale;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        window.Icon = DialogStyle.AppIcon();
        window[!Window.BackgroundProperty] = window.GetResourceObservable(ThemeManager.Panel).ToBinding();
        AutomationProperties.SetName(window, title);
        window.Classes.Add("tern-dialog");
        KeyboardNavigation.SetTabNavigation(window, KeyboardNavigationMode.Cycle);
        var closed = false;
        var screenPolicy = new DialogScreenPolicy(window);
        void NormalizeActions()
        {
            Interlocked.Increment(ref _normalizeActionsCount);
            if (window.Content is not Control content) return;
            var controls = content.GetVisualDescendants().OfType<Control>().Prepend(content).ToArray();
            var primary = controls.OfType<DialogActions>().LastOrDefault()?.Primary;
            foreach (var button in controls.OfType<Button>())
            {
                if (button.Classes.Contains("danger")) button.IsDefault = false;
                if (primary is not null && !ReferenceEquals(button, primary))
                {
                    button.Classes.Remove("accent");
                    button.IsDefault = false;
                }
            }
        }
        window.Opened += (_, _) =>
        {
            window.CanMaximize = window.CanResize;
            window.CanMinimize = false;
            var strip = guidance ? GuidanceStrip.Install(window, guidanceKey) : null;
            if (stableViewport && window.Owner is Window owner &&
                (owner is SettingsWindow || owner.Classes.Contains("ai-connection-wizard")))
            {
                window.Width = owner.Width;
                window.Height = owner.Height;
                window.Position = owner.Position;
            }
            screenPolicy.Start();
            if (window.Content is Control animatedContent) Tern.Desktop.Services.MotionPolicy.Enter(animatedContent);
            Dispatcher.UIThread.Post(() =>
            {
                if (closed) return;
                NormalizeActions();
                if (fitContentOnFirstOpen)
                {
                    FitContentHeight(window, height * textScale, strip);
                    KeepInWorkingArea(window);
                }
                if (!closed && (window.FocusManager?.GetFocusedElement() is not Control focused || ReferenceEquals(focused, window))
                    && window.Content is Control content)
                    FocusFirst(content, initialFocus);
            }, DispatcherPriority.Loaded);
        };
        window.SizeChanged += (_, _) =>
        {
            if (window.IsVisible && !closed && !screenPolicy.IsApplying && window.WindowState == WindowState.Normal)
                KeepInWorkingArea(window);
        };
        window.Closed += (_, _) => { closed = true; screenPolicy.Dispose(); };
        if (sizeFamily is { } family) DialogGeometry.Attach(window, family, screenPolicy);
    }

    internal static void FocusPage(Control page, Control? fallback = null) => Dispatcher.UIThread.Post(() =>
    {
        if (page.IsEffectivelyVisible && TopLevel.GetTopLevel(page) is Window { IsActive: true }
            && !FocusFirst(page))
            fallback?.Focus(NavigationMethod.Tab);
    }, DispatcherPriority.Loaded);

    private static bool FocusFirst(Control content, NavigationMethod navigation = NavigationMethod.Tab)
    {
        var first = content.GetVisualDescendants().OfType<Control>().Prepend(content)
            .Where(control => control is { Focusable: true, IsTabStop: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true })
            .OrderBy(control => control.TabIndex).FirstOrDefault();
        return first?.Focus(navigation) == true;
    }

    /// <summary>Fit short forms to their content while keeping long views in a bounded scrollable viewport.</summary>
    internal static void FitContentHeight(Window window, double preferredHeight, GuidanceStrip? strip = null)
    {
        Interlocked.Increment(ref _fitContentHeightCount);
        if (window.Content is not Control content) return;
        var width = window.ClientSize.Width > 0 ? window.ClientSize.Width : window.Width;
        // Measure without scrollbar gutters. A bar left visible by the previous size
        // narrows the text, inflates this height and can keep itself visible.
        var autoViewers = content.GetVisualDescendants().OfType<ScrollViewer>()
            .Where(viewer => viewer.VerticalScrollBarVisibility == ScrollBarVisibility.Auto
                && !viewer.GetVisualAncestors().OfType<TextBox>().Any()).ToArray();
        // TextBox templates have their own ScrollViewer; they do not make the
        // containing form scrollable or protect its action buttons from clipping.
        var scrollable = content is ScrollViewer || content.GetVisualDescendants().OfType<ScrollViewer>()
            .Any(viewer => !viewer.GetVisualAncestors().OfType<TextBox>().Any());
        var ceiling = scrollable ? Math.Min(preferredHeight, window.MaxHeight) : window.MaxHeight;
        double MeasureHeight()
        {
            foreach (var viewer in autoViewers) viewer.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            try
            {
                content.Measure(new Size(width, double.PositiveInfinity));
                return Math.Ceiling(content.DesiredSize.Height);
            }
            finally
            {
                foreach (var viewer in autoViewers) viewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                content.InvalidateMeasure();
            }
        }

        var naturalHeight = MeasureHeight();
        if (!double.IsFinite(naturalHeight) || naturalHeight <= 0) return;
        var height = Math.Min(naturalHeight, ceiling);
        if (strip is not null)
        {
            // Choose the guidance layout before requesting the only native resize.
            strip.UpdateCompact(new Size(width, height));
            window.UpdateLayout();
            naturalHeight = MeasureHeight();
            if (!double.IsFinite(naturalHeight) || naturalHeight <= 0) return;
            height = Math.Min(naturalHeight, ceiling);
        }
        // Large editors and long lists still keep a bounded, scrollable viewport.
        // A small form must not inherit a minimum intended for a larger dialog.
        window.MinHeight = scrollable ? Math.Min(window.MinHeight, height) : height;
        window.Height = height;
    }

    internal static void KeepInWorkingArea(Window window, DialogScreen? destination = null)
    {
        if (destination is null)
        {
            var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
            if (screen is null) return;
            destination = new DialogScreen(screen.Bounds, screen.WorkingArea, screen.Scaling);
        }
        // Height is client size. Include the native title/borders when deciding
        // whether growth would push the actions below the taskbar or screen.
        var decoration = window.FrameSize is { } frame
            ? new Size(Math.Max(0, frame.Width - window.ClientSize.Width), Math.Max(0, frame.Height - window.ClientSize.Height))
            : new Size(0, 32);
        var frameSize = new Size(window.Width + decoration.Width, window.Height + decoration.Height);
        var position = FitPosition(window.Position, destination.Value.WorkArea, frameSize, destination.Value.Scale);
        if (position != window.Position) window.Position = position;
    }

    internal readonly record struct DialogLimits(double MinWidth, double MinHeight, double MaxWidth, double MaxHeight);
    internal readonly record struct DialogScreen(PixelRect Bounds, PixelRect WorkArea, double Scale);

    internal static DialogLimits FitLimits(DialogLimits intrinsic, PixelRect workArea, double scale, Size decoration)
    {
        var width = Math.Max(1, workArea.Width / scale - Math.Max(32, decoration.Width + 16));
        var height = Math.Max(1, workArea.Height / scale - Math.Max(48, decoration.Height + 16));
        var maxWidth = Math.Min(intrinsic.MaxWidth, width);
        var maxHeight = Math.Min(intrinsic.MaxHeight, height);
        return new DialogLimits(Math.Min(intrinsic.MinWidth, maxWidth), Math.Min(intrinsic.MinHeight, maxHeight),
            maxWidth, maxHeight);
    }

    internal static PixelPoint FitPosition(PixelPoint position, PixelRect workArea, Size frame, double scale)
    {
        var width = (int)Math.Ceiling(frame.Width * scale);
        var height = (int)Math.Ceiling(frame.Height * scale);
        var left = Math.Clamp(position.X, workArea.X + 8, Math.Max(workArea.X + 8, workArea.Right - width - 8));
        var top = Math.Clamp(position.Y, workArea.Y + 8, Math.Max(workArea.Y + 8, workArea.Bottom - height - 8));
        return new PixelPoint(left, top);
    }

    internal sealed class DialogScreenPolicy(Window window, Func<DialogScreen?>? screenProvider = null) : IDisposable
    {
        private Screens? _screens;
        private DialogScreen? _lastScreen;
        private DialogLimits _intrinsic;
        private DialogLimits _applied;
        private bool _queued;
        private bool _force;
        private bool _disposed;
        public bool IsApplying { get; private set; }

        public void Start()
        {
            if (_screens is null)
            {
                _intrinsic = _applied = CurrentLimits();
                _screens = window.Screens;
                _screens.Changed += ScreensChanged;
                window.PositionChanged += PositionChanged;
                window.ScalingChanged += ScalingChanged;
                window.PropertyChanged += WindowPropertyChanged;
            }
            Update(force: true);
        }

        private DialogLimits CurrentLimits() => new(window.MinWidth, window.MinHeight, window.MaxWidth, window.MaxHeight);

        private void Update(bool force)
        {
            if (_disposed || IsApplying || !window.IsVisible || window.WindowState != WindowState.Normal || _screens is null) return;
            DialogScreen? state;
            if (screenProvider is not null) state = screenProvider();
            else
            {
                var screen = _screens.ScreenFromWindow(window) ?? _screens.Primary;
                state = screen is null ? null : new DialogScreen(screen.Bounds, screen.WorkingArea, screen.Scaling);
            }
            if (state is not { } currentScreen || !double.IsFinite(currentScreen.Scale) || currentScreen.Scale <= 0) return;
            if (!force && state == _lastScreen) return;

            var current = CurrentLimits();
            _intrinsic = new DialogLimits(
                current.MinWidth != _applied.MinWidth ? current.MinWidth : _intrinsic.MinWidth,
                current.MinHeight != _applied.MinHeight ? current.MinHeight : _intrinsic.MinHeight,
                current.MaxWidth != _applied.MaxWidth ? current.MaxWidth : _intrinsic.MaxWidth,
                current.MaxHeight != _applied.MaxHeight ? current.MaxHeight : _intrinsic.MaxHeight);
            var decoration = window.FrameSize is { } frame
                ? new Size(Math.Max(0, frame.Width - window.ClientSize.Width), Math.Max(0, frame.Height - window.ClientSize.Height))
                : new Size(0, 32);
            var limits = FitLimits(_intrinsic, currentScreen.WorkArea, currentScreen.Scale, decoration);
            IsApplying = true;
            try
            {
                if (limits.MinWidth < window.MinWidth) window.MinWidth = limits.MinWidth;
                if (limits.MinHeight < window.MinHeight) window.MinHeight = limits.MinHeight;
                if (limits.MaxWidth > window.MaxWidth) window.MaxWidth = limits.MaxWidth;
                if (limits.MaxHeight > window.MaxHeight) window.MaxHeight = limits.MaxHeight;
                if (limits.MaxWidth < window.MaxWidth) window.MaxWidth = limits.MaxWidth;
                if (limits.MaxHeight < window.MaxHeight) window.MaxHeight = limits.MaxHeight;
                if (limits.MinWidth > window.MinWidth) window.MinWidth = limits.MinWidth;
                if (limits.MinHeight > window.MinHeight) window.MinHeight = limits.MinHeight;
                window.Width = Math.Clamp(window.Width, limits.MinWidth, limits.MaxWidth);
                window.Height = Math.Clamp(window.Height, limits.MinHeight, limits.MaxHeight);
                _applied = limits;
                _lastScreen = state;
                KeepInWorkingArea(window, currentScreen);
            }
            finally { IsApplying = false; }
        }

        private void Queue(bool force)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => Queue(force), DispatcherPriority.Background);
                return;
            }
            if (_disposed) return;
            _force |= force;
            if (_queued) return;
            _queued = true;
            Dispatcher.UIThread.Post(() =>
            {
                _queued = false;
                var update = _force;
                _force = false;
                Update(update);
            }, DispatcherPriority.Background);
        }

        private void PositionChanged(object? sender, PixelPointEventArgs e) => Queue(force: false);
        private void ScalingChanged(object? sender, EventArgs e) => Queue(force: true);
        private void ScreensChanged(object? sender, EventArgs e) => Queue(force: true);
        private void WindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Window.WindowStateProperty && window.WindowState == WindowState.Normal)
                Queue(force: true);
        }

        public void Dispose()
        {
            _disposed = true;
            if (_screens is not null) _screens.Changed -= ScreensChanged;
            window.PositionChanged -= PositionChanged;
            window.ScalingChanged -= ScalingChanged;
            window.PropertyChanged -= WindowPropertyChanged;
        }
    }

    private static string LabelColumn() => Math.Ceiling(GuideParts.Scaled(200)).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static Control Labeled(string label, Control control)
    {
        AutomationProperties.SetName(control, label);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions($"{LabelColumn()},*"), Margin = new Thickness(0, 3) };
        var text = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(text);
        grid.Children.Add(control);
        Grid.SetColumn(control, 1);
        control.HorizontalAlignment = HorizontalAlignment.Left;
        grid.SizeChanged += (_, _) =>
        {
            var stacked = grid.Bounds.Width < GuideParts.Scaled(480);
            grid.ColumnDefinitions = new ColumnDefinitions(stacked ? "*" : $"{LabelColumn()},*");
            grid.RowDefinitions = new RowDefinitions(stacked ? "Auto,Auto" : "Auto");
            Grid.SetColumn(control, stacked ? 0 : 1); Grid.SetRow(control, stacked ? 1 : 0);
            control.HorizontalAlignment = HorizontalAlignment.Stretch;
        };
        return grid;
    }

    public static CheckBox Check(string label, bool value, Action<bool> set)
    {
        var box = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 3) };
        AutomationProperties.SetName(box, label);
        box.IsCheckedChanged += (_, _) => set(box.IsChecked == true);
        return box;
    }

    public static NumericUpDown Number(double value, double min, double max, double step, Action<double> set)
    {
        var box = new NumericUpDown { Value = (decimal)value, Minimum = min == 0 ? 0 : (decimal)min, Maximum = (decimal)max, Increment = (decimal)step, Width = GuideParts.Scaled(120), FormatString = "0.##" };
        box.ValueChanged += (_, e) =>
        {
            if (e.NewValue is { } v)
            {
                set(Math.Clamp((double)v, min, max));
            }
        };
        return box;
    }
}
