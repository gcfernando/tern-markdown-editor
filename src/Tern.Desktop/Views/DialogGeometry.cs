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
    private readonly DialogParts.DialogScreenPolicy? _screenPolicy;
    // Use the same quiet period as session persistence to coalesce native drag events.
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private Task? _write;
    private bool _resetting;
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

    private DialogGeometry(Window window, DialogSizeFamily family, DialogParts.DialogScreenPolicy? screenPolicy)
    {
        _window = window;
        _family = family;
        _screenPolicy = screenPolicy;
        _timer.Tick += SaveWhenIdle;
        window.Opened += OnOpened;
        window.SizeChanged += OnSizeChanged;
        window.PositionChanged += OnPositionChanged;
        window.PropertyChanged += OnStateChanged;
        if (window is not MainWindow) window.Closing += OnClosing;
        window.Closed += (_, _) => { _closed = true; _timer.Stop(); };
    }

    public static void Attach(Window window, DialogSizeFamily family, DialogParts.DialogScreenPolicy? screenPolicy) =>
        Attached.Add(window, new DialogGeometry(window, family, screenPolicy));

    public static async Task FlushAllAsync(Window window)
    {
        foreach (var child in window.OwnedWindows.ToArray()) await FlushAllAsync(child);
        if (Attached.TryGetValue(window, out var geometry)) await geometry.FlushAsync();
    }

    public static async Task ResetAsync(MainWindow main, ResetWindow reset)
    {
        var active = new List<DialogGeometry>();
        if (Attached.TryGetValue(main, out var mainTracker)) active.Add(mainTracker);
        if (Attached.TryGetValue(reset, out var resetTracker)) active.Add(resetTracker);
        foreach (var tracker in active) { tracker._resetting = true; tracker._timer.Stop(); }
        try
        {
            foreach (var tracker in active)
                if (tracker._write is { } pending) await pending;
            await main.DialogSizes.ResetAsync();
            foreach (var tracker in active)
            {
                tracker._baseline = tracker._lastNormal;
                tracker._dirty = false;
            }
        }
        finally
        {
            foreach (var tracker in active)
            {
                tracker._resetting = false;
                if (tracker._dirty) tracker._timer.Start();
            }
        }
    }

    public static bool IsAttached(Window window) => Attached.TryGetValue(window, out _);

    public static DialogSize? LastNormal(Window window) =>
        Attached.TryGetValue(window, out var tracker) ? tracker._lastNormal : null;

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
        if (_window is MainWindow root)
        {
            _main = root;
            _maximized = root.WindowState == WindowState.Maximized;
            _baseline = _lastNormal = CurrentSize();
            _tracking = true;
            return;
        }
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
            PixelPoint? target = null;
            if (saved.X is { } x && saved.Y is { } y)
            {
                var point = new PixelPoint(x, y);
                if (_window.Screens.All.Any(screen => screen.Bounds.Contains(point)))
                {
                    target = point;
                    _window.Position = point;
                    _screenPolicy?.Start();
                }
            }
            _window.Width = Math.Clamp(saved.Width, _window.MinWidth, _window.MaxWidth);
            _window.Height = Math.Clamp(saved.Height, _window.MinHeight, _window.MaxHeight);
            // Screen fitting may have moved the larger default frame before the saved size was applied.
            if (target is { } position) _window.Position = position;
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

    private void OnPositionChanged(object? sender, PixelPointEventArgs e) => TrackNormal();
    private void OnSizeChanged(object? sender, SizeChangedEventArgs e) => TrackNormal();

    private void TrackNormal()
    {
        if (!_tracking || _applying || _screenPolicy?.IsApplying == true || _closed
            || _window.WindowState != WindowState.Normal) return;
        if (CurrentSize() is { } size) Track(size);
    }

    private void OnStateChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WidthProperty || e.Property == Window.HeightProperty)
        {
            TrackNormal();
            return;
        }
        if (e.Property != Window.WindowStateProperty || !_tracking || _applying || _closed
            || _window.WindowState == WindowState.Minimized) return;
        _maximized = _window.WindowState == WindowState.Maximized;
        if (_lastNormal is { } last) Track(last with { Maximized = _maximized });
    }

    private void Track(DialogSize size)
    {
        _lastNormal = size;
        _dirty = _baseline != size;
        _timer.Stop();
        if (!_resetting && !_saving && (_dirty || _write is not null)) _timer.Start();
    }

    private async void SaveWhenIdle(object? sender, EventArgs args)
    {
        _timer.Stop();
        if (_closed || _resetting || _saving || _main is null) return;
        try { await FlushAsync(); }
        catch (Exception ex) when (IsStorageError(ex))
        {
            if (!_closed) _main.Shell.SetStatus("Could not save window placement. " + UserProblem.Plain(ex), StatusSeverity.Warning);
        }
    }

    private static bool IsStorageError(Exception ex) => ex is IOException or UnauthorizedAccessException
        or System.Security.SecurityException or NotSupportedException or ArgumentException or InvalidOperationException;

    private async Task FlushAsync()
    {
        _timer.Stop();
        while (!_resetting && _main is not null && _lastNormal is { } size && (_dirty || _write is not null))
        {
            var pending = _write ??= SaveAsync(_main.DialogSizes, size);
            try { await pending; }
            finally { if (ReferenceEquals(_write, pending)) _write = null; }
        }
    }

    private async Task SaveAsync(DialogSizeStore store, DialogSize size)
    {
        await store.SaveAsync(_family, size);
        _baseline = size;
        _dirty = _lastNormal != size;
    }

    private DialogSize? CurrentSize()
    {
        var size = new DialogSize(_window.Width, _window.Height, _window.Position.X, _window.Position.Y, _maximized);
        return size.IsValid ? size : null;
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_clearingResult) { e.Cancel = true; return; }
        if (e.Cancel || _allowClose || _closed || (!_dirty && _write is null) || _main is null) return;
        e.Cancel = true;
        if (_saving) return;
        await CloseAfterSaveAsync();
    }

    private async Task<bool> CloseAfterSaveAsync()
    {
        if (_closed) return true;
        if (_saving) return false;
        if ((_dirty || _write is not null) && _main is not null)
        {
            _saving = true;
            var enabled = _window.IsEnabled;
            _window.IsEnabled = false;
            string? failure = null;
            try
            {
                await FlushAsync();
            }
            catch (Exception ex) when (IsStorageError(ex))
            {
                if (!_closed)
                {
                    // Avalonia retains a canceled Close(result). Clear it so a later
                    // title-bar close cannot accidentally apply an abandoned choice.
                    if (_window is MergeWindow or MathStudioWindow)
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
                // A failed preference write must never trap the user in its own error prompt.
                if (_window is PromptWindow) { _allowClose = true; _window.Close(); return true; }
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
