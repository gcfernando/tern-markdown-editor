using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using System.Threading;

namespace Tern.PreviewView;

/// <summary>Rasterizes the same bounded, inert SVG subset displayed in Reading. Requires the UI renderer.</summary>
public static class SvgRasterizer
{
    private const int MaxRasterPixels = 16_000_000;

    public static byte[]? RenderPng(byte[] bytes, CancellationToken cancellationToken = default)
    {
        Dispatcher.UIThread.VerifyAccess();
        cancellationToken.ThrowIfCancellationRequested();
        if (!SafeSvgImage.TryCreate(bytes, cancellationToken, out var control) || control is null) return null;
        using var raster = RenderControl(control, cancellationToken);
        return raster is null ? null : Finish(raster, cancellationToken);
    }

    internal static SafeSvgImage.Prepared? Prepare(byte[] bytes, CancellationToken cancellationToken)
        => SafeSvgImage.Prepare(bytes, cancellationToken);

    internal static byte[]? RenderPng(SafeSvgImage.Prepared prepared, CancellationToken cancellationToken)
    {
        using var raster = Render(prepared, cancellationToken);
        return raster is null ? null : Finish(raster, cancellationToken);
    }

    internal sealed record RenderedPng(RenderTargetBitmap Bitmap, double Dpi) : IDisposable
    {
        public void Dispose() => Bitmap.Dispose();
    }

    internal static RenderedPng? Render(SafeSvgImage.Prepared prepared, CancellationToken cancellationToken)
    {
        var control = CreateControl(prepared, cancellationToken);
        return control is null ? null : RenderControl(control, cancellationToken);
    }

    internal static Control? CreateControl(SafeSvgImage.Prepared prepared, CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess();
        cancellationToken.ThrowIfCancellationRequested();
        return SafeSvgImage.TryCreate(prepared, cancellationToken, out var control) ? control : null;
    }

    internal static SafeSvgImage.IncrementalCreation? BeginCreateControl(SafeSvgImage.Prepared prepared, CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess();
        return SafeSvgImage.BeginCreation(prepared, cancellationToken);
    }

    internal static void AdvanceCreateControl(SafeSvgImage.IncrementalCreation creation)
    {
        Dispatcher.UIThread.VerifyAccess();
        creation.Advance();
    }

    internal static RenderedPng? RenderControl(Control control, CancellationToken cancellationToken)
    {
        Dispatcher.UIThread.VerifyAccess();
        cancellationToken.ThrowIfCancellationRequested();
        control.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = control.DesiredSize;
        if (size.Width <= 0 || size.Height <= 0) return null;
        var scale = Math.Min(2, Math.Sqrt(MaxRasterPixels / (size.Width * size.Height)));
        var pixels = new PixelSize(Math.Max(1, (int)Math.Ceiling(size.Width * scale)), Math.Max(1, (int)Math.Ceiling(size.Height * scale)));
        // Rounding both dimensions up can exceed the continuous-area budget.
        while ((long)pixels.Width * pixels.Height > MaxRasterPixels)
        {
            scale = Math.BitDecrement(Math.Min(scale, Math.Min((pixels.Width - 1) / size.Width, (pixels.Height - 1) / size.Height)));
            pixels = new PixelSize(Math.Max(1, (int)Math.Ceiling(size.Width * scale)), Math.Max(1, (int)Math.Ceiling(size.Height * scale)));
        }
        control.Arrange(new Rect(size));
        var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * scale, 96 * scale));
        try
        {
            bitmap.Render(control);
            cancellationToken.ThrowIfCancellationRequested();
            return new RenderedPng(bitmap, 96 * scale);
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    internal static byte[] Finish(RenderedPng raster, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var output = new MemoryStream();
        raster.Bitmap.Save(output, new PngBitmapEncoderOptions());
        cancellationToken.ThrowIfCancellationRequested();
        // Avalonia's PNG encoder omits pixel density. Preserve the SVG's CSS-pixel
        // dimensions when a physical-page consumer reads the higher-resolution raster.
        var result = WithDensity(output.ToArray(), raster.Dpi);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    private static byte[] WithDensity(byte[] png, double dpi)
    {
        using var output = new MemoryStream(png.Length + 21);
        output.Write(png.AsSpan(0, 33)); // PNG signature and fixed-size IHDR chunk.
        Span<byte> chunk = stackalloc byte[21];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(chunk, 9);
        "pHYs"u8.CopyTo(chunk[4..]);
        var pixelsPerMetre = (uint)Math.Round(dpi / .0254);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(chunk[8..], pixelsPerMetre);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(chunk[12..], pixelsPerMetre);
        chunk[16] = 1;
        uint crc = uint.MaxValue;
        foreach (var value in chunk[4..17])
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
        }
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(chunk[17..], ~crc);
        output.Write(chunk);
        // Replace an encoder-supplied density chunk if a future encoder adds one.
        var offset = 33;
        while (offset < png.Length)
        {
            var length = checked((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset)) + 12);
            if (!png.AsSpan(offset + 4, 4).SequenceEqual("pHYs"u8)) output.Write(png.AsSpan(offset, length));
            offset += length;
        }
        return output.ToArray();
    }
}
