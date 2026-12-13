using System.Diagnostics;
using System.Diagnostics.Metrics;
using Avalonia.Threading;

namespace Tern.Desktop.Services;

internal static class SvgExportRasterizer
{
    internal static readonly SemaphoreSlim RenderAdmission = new(1, 1);
    private static readonly Meter ExportMeter = new("Tern.Desktop.SvgExport");
    private static readonly Histogram<double> UiDuration = ExportMeter.CreateHistogram<double>("tern.svg.ui_duration", "ms");
    private static readonly Histogram<long> RasterPixels = ExportMeter.CreateHistogram<long>("tern.svg.raster_pixels", "{pixels}");

    internal static byte[]? Render(byte[] data) => Render(data, CancellationToken.None);

    internal static byte[]? Render(byte[] data, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Dispatcher.UIThread.CheckAccess()) return Tern.PreviewView.SvgRasterizer.RenderPng(data, cancellationToken);
            RenderAdmission.Wait(cancellationToken);
            try
            {
                var prepared = Tern.PreviewView.SvgRasterizer.Prepare(data, cancellationToken);
                if (prepared is null) return null;
                var creation = Dispatcher.UIThread.InvokeAsync(() => MeasureUi("prepare", () => Tern.PreviewView.SvgRasterizer.BeginCreateControl(prepared, cancellationToken)),
                    DispatcherPriority.Background, cancellationToken).GetAwaiter().GetResult();
                if (creation is null) return null;
                while (!creation.IsComplete)
                    Dispatcher.UIThread.InvokeAsync(() => MeasureUi("prepare", () =>
                    {
                        Tern.PreviewView.SvgRasterizer.AdvanceCreateControl(creation);
                        return true;
                    }), DispatcherPriority.Background, cancellationToken).GetAwaiter().GetResult();
                var control = creation.Control;
                if (control is null) return null;
                using var raster = Dispatcher.UIThread.InvokeAsync(() => MeasureUi("render", () => Tern.PreviewView.SvgRasterizer.RenderControl(control, cancellationToken)),
                    DispatcherPriority.Background, cancellationToken).GetAwaiter().GetResult();
                if (raster is null) return null;
                var size = raster.Bitmap.PixelSize;
                RasterPixels.Record((long)size.Width * size.Height);
                return Tern.PreviewView.SvgRasterizer.Finish(raster, cancellationToken);
            }
            finally { RenderAdmission.Release(); }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException or IOException) { return null; }
    }

    private static T MeasureUi<T>(string phase, Func<T> action)
    {
        if (!UiDuration.Enabled) return action();
        var started = Stopwatch.GetTimestamp();
        try { return action(); }
        finally { UiDuration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, new KeyValuePair<string, object?>("phase", phase)); }
    }
}
