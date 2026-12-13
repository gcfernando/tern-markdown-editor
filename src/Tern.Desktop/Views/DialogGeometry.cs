using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Tern.App.Shell;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

/// <summary>Restores and saves a working window's last normal size without touching its pending edits.</summary>
internal sealed class DialogGeometry
{
    private static readonly ConditionalWeakTable<Window, DialogGeometry> Attached = new();

    private readonly Window _window;
    private readonly DialogSizeFamily _family;
    private readonly DialogParts.DialogScreenPolicy _screenPolicy;
    private MainWindow? _main;
    private DialogSize? _baseline;
    private DialogSize? _lastNormal;
    private bool _tracking;
    private bool _applying;
    private bool _dirty;
    private bool _saving;
    private bool _allowClose;
    private bool _clearingResult;
    private bool _maximized;
    private bool _closed;

    private DialogGeometry(Window window, DialogSizeFamily family, DialogParts.DialogScreenPolicy screenPolicy)
    {
        _window = window;
        _family = family;
        _screenPolicy = screenPolicy;
        window.Opened += OnOpened;
        window.SizeChanged += OnSizeChanged;
        window.PositionChanged += OnPositionChanged;
        window.PropertyChanged += OnStateChanged;
        window.Closing += OnClosing;
        window.Closed += (_, _) => _closed = true;
    }

    public static void Attach(Window window, DialogSizeFamily family, DialogParts.DialogScreenPolicy screenPolicy) =>
        Attached.Add(window, new DialogGeometry(window, family, screenPolicy));

    public static bool IsAttached(Window window) => Attached.TryGetValue(window, out _);

    /// <summary>Closes only after the size is durable; callers that launch another task can await the outcome.</summary>
    public static async Task<bool> CloseAsync(Window window)
    {
        if (Attached.TryGetValue(window, out var geometry))
            return await geometry.CloseAfterSaveAsync();
        window.Close();
        return !window.IsVisible;
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        if (_main is not null) return;
        for (var owner = _window.Owner; owner is not null; owner = owner.Owner)
        {
            if (owner is not MainWindow main) continue;
            _main = main;
            break;
        }
        if (_main is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed || !_window.IsVisible) return;
            _baseline = _lastNormal = CurrentSize();
            _tracking = true;
            _ = RestoreAsync();
        }, DispatcherPriority.Loaded);
    }

    private async Task RestoreAsync()
    {
        var (size, problem) = await _main!.DialogSizes.GetAsync(_family);
        if (_closed || !_window.IsVisible) return;
        if (problem is not null)
            _main.Shell.SetStatus(problem, StatusSeverity.Warning);
        if (size is not { } saved || _dirty || _window.WindowState != WindowState.Normal) return;
        _applying = true;
        try
        {
            _window.Width = Math.Clamp(saved.Width, _window.MinWidth, _window.MaxWidth);
            _window.Height = Math.Clamp(saved.Height, _window.MinHeight, _window.MaxHeight);
            if (saved.X is { } x && saved.Y is { } y) _window.Position = new PixelPoint(x, y);
            // A saved spot on a disconnected or resized screen is pulled back into view.
            DialogParts.KeepInWorkingArea(_window);
            var normal = CurrentSize();
            if (saved.Maximized && _window.CanMaximize)
            {
                _window.WindowState = WindowState.Maximized;
                _maximized = true;
                // Keep the pre-maximize bounds; a maximized window reports screen-sized values.
                normal = normal is { } n ? n with { Maximized = true } : null;
            }
            _baseline = _lastNormal = normal;
            _dirty = false;
        }
        finally { _applying = false; }
    }

    private void OnPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (!_tracking || _applying || _screenPolicy.IsApplying || _closed
            || _window.WindowState != WindowState.Normal) return;
        if (CurrentSize() is not { } size) return;
        _lastNormal = size;
        _dirty = _baseline is not { } baseline || Different(size, baseline);
    }

    private void OnStateChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != Window.WindowStateProperty || !_tracking || _applying || _closed) return;
        _maximized = _window.WindowState == WindowState.Maximized;
        if (_lastNormal is { } last) _lastNormal = last with { Maximized = _maximized };
        _dirty = _lastNormal is { } now && (_baseline is not { } baseline || Different(now, baseline));
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (!_tracking || _applying || _screenPolicy.IsApplying || _closed
            || _window.WindowState != WindowState.Normal) return;
        if (CurrentSize() is not { } size) return;
        _lastNormal = size;
        _dirty = _baseline is not { } baseline || Different(size, baseline);
    }

    private DialogSize? CurrentSize()
    {
        var size = new DialogSize(_window.Width, _window.Height, _window.Position.X, _window.Position.Y, _maximized);
        return size.IsValid ? size : null;
    }

    private static bool Different(DialogSize a, DialogSize b) =>
        Math.Abs(a.Width - b.Width) > 2 || Math.Abs(a.Height - b.Height) > 2
        || a.Maximized != b.Maximized || a.X != b.X || a.Y != b.Y;

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_clearingResult) { e.Cancel = true; return; }
        if (e.Cancel || _allowClose || _closed || !_dirty || _main is null) return;
        e.Cancel = true;
        if (_saving) return;
        await CloseAfterSaveAsync();
    }

    private async Task<bool> CloseAfterSaveAsync()
    {
        if (_closed) return true;
        if (_saving) return false;
        if (_dirty && _main is not null && _lastNormal is { } size)
        {
            _saving = true;
            var enabled = _window.IsEnabled;
            _window.IsEnabled = false;
            string? failure = null;
            try
            {
                await _main.DialogSizes.SaveAsync(_family, size);
                _baseline = size;
                _dirty = _lastNormal is { } latest && Different(size, latest);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                or NotSupportedException or ArgumentException or InvalidOperationException)
            {
                if (!_closed)
                {
                    // Avalonia retains a canceled Close(result). Clear it so a later
                    // title-bar close cannot accidentally apply an abandoned choice.
                    if (_window is MergeWindow)
                    {
                        _clearingResult = true;
                        try { _window.Close(null); }
                        finally { _clearingResult = false; }
                    }
                    failure = "The window size could not be saved. The window and its pending work remain open. "
                        + UserProblem.Plain(ex);
                }
            }
            finally
            {
                _saving = false;
                if (!_closed) _window.IsEnabled = enabled;
            }
            if (failure is not null)
            {
                _main.Shell.SetStatus(failure, StatusSeverity.Warning);
                _ = PromptWindow.AskAsync(_window, "Window size not saved", failure, ["Keep editing"], 0, 0);
                return false;
            }
            if (_dirty || _closed) return _closed;
        }

        _allowClose = true;
        try { _window.Close(); }
        finally { _allowClose = false; }
        return _closed || !_window.IsVisible;
    }
}
