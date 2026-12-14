using Avalonia;
using Avalonia.Controls;
using Tern.Workspaces;

namespace Tern.Desktop.Services;

/// <summary>Result of fitting the main window to a screen's working area (all values in device-independent pixels).</summary>
public readonly record struct WindowFit(double Width, double Height, double MinWidth, double MinHeight, bool Maximize);

internal enum ResponsivePane { None, Library, Inspector, Reference, Reading }
internal readonly record struct ResponsivePaneFit(bool Library, bool Inspector, bool Reference, bool Reading,
    double LibraryWidth, double InspectorWidth, double MinimumDocumentWidth);
internal readonly record struct MainWindowScreen(PixelRect Bounds, PixelRect WorkingArea, double Scaling);
internal readonly record struct InitialWindowFit(WindowFit Size, PixelPoint? Position, int ScreenIndex);

/// <summary>Keeps the main window usable on small or high-DPI screens (S-UX-03, U-22).</summary>
public static class WindowSizing
{
    public const double DefaultWidth = 1440;
    public const double DefaultHeight = 880;
    public const double BaseMinWidth = 720;
    public const double BaseMinHeight = 420;
    private const double HorizontalMargin = 32;
    private const double VerticalMargin = 48;

    /// <summary>Below this effective width the Library collapses; below this height the chrome condenses.</summary>
    public const double LibraryCollapseWidth = 1000;
    public const double ShortHeight = 600;

    /// <summary>Scale the minimums by the UI scale but never beyond what the working area can show.</summary>
    public static (double MinWidth, double MinHeight) Minimums(double workWidth, double workHeight, double uiScale)
    {
        var scale = Math.Clamp(double.IsFinite(uiScale) ? uiScale : 1, 1, 2.5);
        return (Math.Min(BaseMinWidth * scale, Math.Max(1, workWidth)), Math.Min(BaseMinHeight * scale, Math.Max(1, workHeight)));
    }

    /// <summary>Clamps a requested size to the working area; <c>Maximize</c> is set when the request does not fit.</summary>
    public static WindowFit Fit(double workWidth, double workHeight, double uiScale, double desiredWidth, double desiredHeight)
    {
        var (minWidth, minHeight) = Minimums(workWidth, workHeight, uiScale);
        var maxWidth = Math.Max(minWidth, workWidth - HorizontalMargin);
        var maxHeight = Math.Max(minHeight, workHeight - VerticalMargin);
        var fits = desiredWidth <= maxWidth && desiredHeight <= maxHeight;
        return new WindowFit(
            Math.Clamp(desiredWidth, minWidth, maxWidth),
            Math.Clamp(desiredHeight, minHeight, maxHeight),
            minWidth, minHeight, !fits);
    }

    public static bool IsCompactWidth(double width, double uiScale) => width / Math.Max(1, uiScale) < LibraryCollapseWidth;

    public static bool IsShortHeight(double height, double uiScale = 1) => height / Math.Max(1, uiScale) < ShortHeight;

    internal static ResponsivePaneFit FitPanes(double width, double uiScale, double libraryWidth, double inspectorWidth, double frameInset,
        bool library, bool inspector, bool reference, bool reading, ResponsivePane preferred)
    {
        var minimum = Math.Min(210 * Math.Max(1, uiScale), Math.Max(180, width * .6));
        var maximumPreferredWidth = Math.Max(0, width - minimum - frameInset - 2);
        if (preferred == ResponsivePane.Library) libraryWidth = Math.Min(libraryWidth, maximumPreferredWidth);
        if (preferred == ResponsivePane.Inspector) inspectorWidth = Math.Min(inspectorWidth, maximumPreferredWidth);
        if (libraryWidth <= 0) library = false;
        if (inspectorWidth <= 0) inspector = false;
        double Required() => minimum * (1 + (reference ? 1 : 0) + (reading ? 1 : 0))
            + (library ? libraryWidth : 0) + (inspector ? inspectorWidth : 0) + frameInset + 2
            + (reference ? 4 : 0) + (reading ? 1 : 0);
        ResponsivePane[] order = [ResponsivePane.Inspector, ResponsivePane.Library, ResponsivePane.Reference, ResponsivePane.Reading];
        foreach (var pane in order.Where(pane => pane != preferred).Append(preferred))
        {
            if (Required() <= width) break;
            switch (pane)
            {
                case ResponsivePane.Library: library = false; break;
                case ResponsivePane.Inspector: inspector = false; break;
                case ResponsivePane.Reference: reference = false; break;
                case ResponsivePane.Reading: reading = false; break;
            }
        }
        return new(library, inspector, reference, reading, libraryWidth, inspectorWidth, minimum);
    }

    internal static bool HasSavedGeometry(WindowLayoutHint? layout) => layout is not null
        && (layout.Maximized || IsSize(layout.Width) && IsSize(layout.Height) || SavedPosition(layout) is not null);

    private static bool IsSize(double? value) => value is > 0 && double.IsFinite(value.Value);

    private static PixelPoint? SavedPosition(WindowLayoutHint layout)
    {
        if (layout.Left is not { } x || layout.Top is not { } y || !double.IsFinite(x) || !double.IsFinite(y)
            || x < int.MinValue || x > int.MaxValue || y < int.MinValue || y > int.MaxValue) return null;
        return new PixelPoint((int)x, (int)y);
    }

    internal static InitialWindowFit PlanInitial(IReadOnlyList<MainWindowScreen> screens, int fallbackIndex,
        double uiScale, WindowLayoutHint? layout)
    {
        if (screens.Count == 0) throw new ArgumentException("At least one screen is required.", nameof(screens));
        if (fallbackIndex < 0 || fallbackIndex >= screens.Count) throw new ArgumentOutOfRangeException(nameof(fallbackIndex));
        var saved = HasSavedGeometry(layout);
        var position = saved ? SavedPosition(layout!) : null;
        var target = fallbackIndex;
        var found = false;
        if (position is { } point)
        {
            for (var index = 0; index < screens.Count; index++)
            {
                if (!screens[index].Bounds.Contains(point)) continue;
                target = index;
                found = true;
                break;
            }
        }
        var screen = screens[target];
        var desiredWidth = saved && IsSize(layout!.Width) ? layout.Width!.Value : DefaultWidth;
        var desiredHeight = saved && IsSize(layout!.Height) ? layout.Height!.Value : DefaultHeight;
        var fit = Fit(screen.WorkingArea.Width / screen.Scaling, screen.WorkingArea.Height / screen.Scaling,
            uiScale, desiredWidth, desiredHeight);
        if (!saved) return new(fit, null, target);

        var frameWidth = Math.Min(screen.WorkingArea.Width, (int)Math.Ceiling(fit.Width * screen.Scaling));
        var frameHeight = Math.Min(screen.WorkingArea.Height, (int)Math.Ceiling(fit.Height * screen.Scaling));
        var maxX = screen.WorkingArea.Right - frameWidth;
        var maxY = screen.WorkingArea.Bottom - frameHeight;
        var x = found ? Math.Clamp(position!.Value.X, screen.WorkingArea.X, maxX)
            : screen.WorkingArea.X + (screen.WorkingArea.Width - frameWidth) / 2;
        var y = found ? Math.Clamp(position!.Value.Y, screen.WorkingArea.Y, maxY)
            : screen.WorkingArea.Y + (screen.WorkingArea.Height - frameHeight) / 2;
        return new(fit with { Maximize = layout!.Maximized }, new PixelPoint(x, y), target);
    }

    /// <summary>True when a normal-state frame lies fully inside one screen's working area.</summary>
    internal static bool FrameFits(IReadOnlyList<MainWindowScreen> screens, PixelRect frame) =>
        screens.Any(screen => screen.WorkingArea.Contains(frame.TopLeft) && screen.WorkingArea.Contains(new PixelPoint(frame.Right - 1, frame.Bottom - 1)));

    /// <summary>Pulls a normal-state window back into view after a monitor, DPI or work-area change; it never moves a window that already fits.</summary>
    internal static bool Recover(Window window, double uiScale)
    {
        if (window.WindowState != WindowState.Normal || !window.IsVisible) return false;
        var screens = window.Screens.All.Where(screen => screen.Scaling > 0 && double.IsFinite(screen.Scaling)
            && screen.WorkingArea.Width > 0 && screen.WorkingArea.Height > 0).Select(screen => new MainWindowScreen(screen.Bounds, screen.WorkingArea, screen.Scaling)).ToArray();
        if (screens.Length == 0) return false;
        var scaling = window.Screens.ScreenFromWindow(window)?.Scaling ?? window.Screens.Primary?.Scaling ?? 1;
        var frame = new PixelRect(window.Position, new PixelSize((int)Math.Ceiling(window.Bounds.Width * scaling) + 1, (int)Math.Ceiling(window.Bounds.Height * scaling) + 1));
        if (FrameFits(screens, frame)) return false;
        var hint = new WindowLayoutHint(window.Position.X, window.Position.Y, window.Width, window.Height, false, null, true);
        var plan = PlanInitial(screens, 0, uiScale, hint);
        window.MinWidth = plan.Size.MinWidth;
        window.MinHeight = plan.Size.MinHeight;
        window.Width = plan.Size.Width;
        window.Height = plan.Size.Height;
        if (plan.Position is { } position && position != window.Position) window.Position = position;
        return true;
    }

    /// <summary>Applies the saved placement before session documents and workspaces are reopened.</summary>
    internal static void ApplyInitial(Window window, double uiScale, WindowLayoutHint? layout)
    {
        var screens = window.Screens.All.Where(screen => screen.Scaling > 0 && double.IsFinite(screen.Scaling)
            && screen.WorkingArea.Width > 0 && screen.WorkingArea.Height > 0).ToArray();
        if (screens.Length == 0) return;
        var current = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        var fallback = Array.FindIndex(screens, screen => ReferenceEquals(screen, current)
            || current is not null && screen.Bounds == current.Bounds);
        if (fallback < 0) fallback = 0;
        var plan = PlanInitial(screens.Select(screen => new MainWindowScreen(screen.Bounds, screen.WorkingArea, screen.Scaling)).ToArray(),
            fallback, uiScale, layout);
        window.MinWidth = plan.Size.MinWidth;
        window.MinHeight = plan.Size.MinHeight;
        // Opened runs again after Windows has sized the maximized client. Reassigning
        // the saved normal dimensions here constrains measure to the smaller window
        // even though arrange and the native surface use the full client area.
        if (plan.Size.Maximize && window.WindowState == WindowState.Maximized) return;
        if (plan.Position is { } position) window.Position = position;
        window.Width = plan.Size.Width;
        window.Height = plan.Size.Height;
        window.WindowState = plan.Size.Maximize ? WindowState.Maximized : WindowState.Normal;
    }
}
