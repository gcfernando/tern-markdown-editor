using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Threading;

namespace Tern.PreviewView;

public enum InspectorKind { Image, Diagram }

public interface IInspectorWindowHost
{
    void RegisterInspector(Window inspector, InspectorKind kind);
}

internal sealed class InspectorWindowGeometry : IDisposable
{
    private readonly Window _window;
    private readonly double _minWidth;
    private readonly double _minHeight;
    private Screens? _screens;
    private InspectorScreen? _lastScreen;
    private bool _applying;
    private bool _queued;
    private bool _force;
    private bool _disposed;

    private InspectorWindowGeometry(Window window)
    {
        _window = window;
        _minWidth = window.MinWidth;
        _minHeight = window.MinHeight;
        window.CanResize = true;
        window.CanMaximize = true;
        window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        window.Opened += OnOpened;
        window.Closed += OnClosed;
    }

    internal readonly record struct InspectorScreen(PixelRect Bounds, PixelRect WorkArea, double Scale);
    internal readonly record struct InspectorLimits(double MinWidth, double MinHeight, double MaxWidth, double MaxHeight);

    internal static void Show(Window window, Window owner, InspectorKind kind)
    {
        for (var parent = owner; parent is not null; parent = parent.Owner as Window)
        {
            if (parent is not IInspectorWindowHost host) continue;
            host.RegisterInspector(window, kind);
            break;
        }
        window.Show(owner);
    }

    internal static InspectorWindowGeometry Attach(Window window) => new(window);

    internal static InspectorLimits FitLimits(double minWidth, double minHeight, PixelRect workArea, double scale, Size decoration)
    {
        var maxWidth = Math.Max(1, workArea.Width / scale - Math.Max(32, decoration.Width + 16));
        var maxHeight = Math.Max(1, workArea.Height / scale - Math.Max(48, decoration.Height + 16));
        return new(Math.Min(minWidth, maxWidth), Math.Min(minHeight, maxHeight), maxWidth, maxHeight);
    }

    internal static ScrollViewer Header(Window window, Control toolbar, Control description)
    {
        toolbar.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width <= 0 || toolbar is not Panel panel) return;
            foreach (var button in panel.Children.OfType<Button>())
                button.MaxWidth = Math.Max(0, e.NewSize.Width - button.Margin.Left - button.Margin.Right);
        };
        var panel = new StackPanel { Children = { toolbar, description } };
        var scroll = new ScrollViewer
        {
            Content = panel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        AutomationProperties.SetName(scroll, "Inspector controls");
        void SizeHeader()
        {
            var height = window.ClientSize.Height > 0 ? window.ClientSize.Height : window.Height;
            scroll.MaxHeight = Math.Max(32, Math.Min(240, height * .45));
        }
        window.SizeChanged += (_, _) => SizeHeader();
        window.Opened += (_, _) => SizeHeader();
        SizeHeader();
        return scroll;
    }

    internal static Button Action(string label) => new()
    {
        Content = label,
        Margin = new Thickness(4),
        ContentTemplate = new FuncDataTemplate<string>((text, _) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap })
    };

    private void OnOpened(object? sender, EventArgs e)
    {
        _screens = _window.Screens;
        _screens.Changed += OnScreensChanged;
        _window.PositionChanged += OnPositionChanged;
        _window.ScalingChanged += OnScalingChanged;
        _window.PropertyChanged += OnWindowPropertyChanged;
        Update(force: true);
    }

    private void Update(bool force)
    {
        if (_disposed || _applying || !_window.IsVisible || _window.WindowState != WindowState.Normal || _screens is null) return;
        var screen = (_lastScreen is null && _window.Owner is { } owner ? _screens.ScreenFromWindow(owner) : null)
            ?? _screens.ScreenFromWindow(_window) ?? _screens.Primary;
        if (screen is null || !double.IsFinite(screen.Scaling) || screen.Scaling <= 0
            || screen.WorkingArea.Width <= 0 || screen.WorkingArea.Height <= 0) return;
        var current = new InspectorScreen(screen.Bounds, screen.WorkingArea, screen.Scaling);
        if (!force && current == _lastScreen) return;
        var decoration = _window.FrameSize is { } frame
            ? new Size(Math.Max(0, frame.Width - _window.ClientSize.Width), Math.Max(0, frame.Height - _window.ClientSize.Height))
            : new Size(0, 32);
        var limits = FitLimits(_minWidth, _minHeight, current.WorkArea, current.Scale, decoration);
        _applying = true;
        try
        {
            if (limits.MinWidth < _window.MinWidth) _window.MinWidth = limits.MinWidth;
            if (limits.MinHeight < _window.MinHeight) _window.MinHeight = limits.MinHeight;
            _window.MaxWidth = limits.MaxWidth;
            _window.MaxHeight = limits.MaxHeight;
            _window.MinWidth = limits.MinWidth;
            _window.MinHeight = limits.MinHeight;
            _window.Width = Math.Clamp(_window.Width, limits.MinWidth, limits.MaxWidth);
            _window.Height = Math.Clamp(_window.Height, limits.MinHeight, limits.MaxHeight);

            var width = Math.Min(current.WorkArea.Width, (int)Math.Ceiling((_window.Width + decoration.Width) * current.Scale));
            var height = Math.Min(current.WorkArea.Height, (int)Math.Ceiling((_window.Height + decoration.Height) * current.Scale));
            var position = new PixelPoint(
                Math.Clamp(_window.Position.X, current.WorkArea.X, current.WorkArea.Right - width),
                Math.Clamp(_window.Position.Y, current.WorkArea.Y, current.WorkArea.Bottom - height));
            if (_window.Position != position) _window.Position = position;
            _lastScreen = current;
        }
        finally { _applying = false; }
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
            var forceUpdate = _force;
            _force = false;
            Update(forceUpdate);
        }, DispatcherPriority.Background);
    }

    private void OnPositionChanged(object? sender, PixelPointEventArgs e) => Queue(force: false);
    private void OnScalingChanged(object? sender, EventArgs e) => Queue(force: true);
    private void OnScreensChanged(object? sender, EventArgs e) => Queue(force: true);
    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty && _window.WindowState == WindowState.Normal) Queue(force: true);
    }
    private void OnClosed(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_screens is not null) _screens.Changed -= OnScreensChanged;
        _window.Opened -= OnOpened;
        _window.Closed -= OnClosed;
        _window.PositionChanged -= OnPositionChanged;
        _window.ScalingChanged -= OnScalingChanged;
        _window.PropertyChanged -= OnWindowPropertyChanged;
    }
}
