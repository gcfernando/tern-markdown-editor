using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using System.Text;
using Tern.Rendering.Resources;

namespace Tern.PreviewView.Tests;

public sealed class RemoteImageViewTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Svg_preview_prepares_off_the_ui_thread_and_disposal_prevents_late_publication(bool dispose)
    {
        var svg = "<svg width='100' height='100'>" +
            string.Concat(Enumerable.Repeat("<rect width='1' height='1'/>", 1_000)) + "</svg>";
        var started = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var image = new ImageView(new InlineImage("image/svg+xml", Encoding.UTF8.GetBytes(svg)), "Synthetic image", null,
            beforeDecode: () =>
            {
                started.TrySetResult(Environment.CurrentManagedThreadId);
                release.Wait(TimeSpan.FromSeconds(5));
            });
        var window = new Window { Content = image, Width = 400, Height = 300 };
        try
        {
            var owner = Environment.CurrentManagedThreadId;
            window.Show();
            Harness.Pump(window);
            var worker = await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.NotEqual(owner, worker);
            Assert.Equal(ImageState.Loading, image.State);
            var inputProcessed = false;
            Dispatcher.UIThread.Post(() => inputProcessed = true, DispatcherPriority.Input);
            for (var i = 0; i < 100 && !inputProcessed; i++) await Task.Delay(10);
            Assert.True(inputProcessed);
            if (dispose) image.Dispose();
            release.Set();
            await image.LoadingCompletion.WaitAsync(TimeSpan.FromSeconds(5));
            for (var i = 0; i < 200 && !dispose && image.State == ImageState.Loading; i++) await Task.Delay(10);
            if (dispose) Assert.Null(image.Child);
            else Assert.Equal(ImageState.Loaded, image.State);
        }
        finally { release.Set(); window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Svg_preview_yields_between_scene_slices_and_releases_canceled_work(bool dispose)
    {
        var svg = "<svg width='100' height='100'>" +
            string.Concat(Enumerable.Repeat("<rect width='1' height='1'/>", 1_000)) + "</svg>";
        using var image = new ImageView(new InlineImage("image/svg+xml", Encoding.UTF8.GetBytes(svg)), "Synthetic image", null);
        var window = new Window { Content = image, Width = 400, Height = 300 };
        var slices = 0;
        var inputProcessed = false;
        var inputBeforeCompletion = false;
        image.SvgSliceAdvanced = () =>
        {
            if (++slices == 1)
            {
                if (dispose) image.Dispose();
                else Dispatcher.UIThread.Post(() => inputProcessed = true, DispatcherPriority.Input);
            }
            if (inputProcessed) inputBeforeCompletion = true;
        };
        try
        {
            window.Show();
            Harness.Pump(window);
            await image.LoadingCompletion.WaitAsync(TimeSpan.FromSeconds(10));
            if (dispose)
            {
                Assert.Equal(1, slices);
                Assert.Null(image.Child);
                using var next = new ImageView(new InlineImage("image/svg+xml", Encoding.UTF8.GetBytes("<svg width='10' height='10'/>")), "Next", null);
                window.Content = next;
                Harness.Pump(window);
                await next.LoadingCompletion.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(ImageState.Loaded, next.State);
            }
            else
            {
                Assert.True(slices > 1);
                Assert.True(inputBeforeCompletion);
                Assert.Equal(ImageState.Loaded, image.State);
            }
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Host_image_bytes_are_displayed_and_released_without_modifying_the_destination()
    {
        using var source = new WriteableBitmap(new PixelSize(64, 32), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var encoded = new MemoryStream();
        source.Save(encoded, new PngBitmapEncoderOptions());
        const string destination = "https://example.com/actual-image.png?version=2";
        var calls = 0;
        var image = new ImageView(new Blocked(BlockReason.RemoteResourceBlocked, destination, "Host retrieval required"), "Actual image", null,
            remoteImageLoader: (url, token) =>
            {
                Assert.Equal(destination, url);
                Assert.False(token.IsCancellationRequested);
                calls++;
                return Task.FromResult<byte[]?>(encoded.ToArray());
            });
        var window = new Window { Content = image, Width = 400, Height = 300 };
        try
        {
            window.Show();
            Harness.Pump(window);
            for (var i = 0; i < 200 && image.State == ImageState.Loading; i++) await Task.Delay(10);
            Assert.Equal(ImageState.Loaded, image.State);
            Assert.Equal(1, calls);
            Assert.Equal(new PixelSize(64, 32), Assert.IsType<Bitmap>(Assert.Single(Harness.All<Image>(image)).Source).PixelSize);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
            await image.LoadingCompletion.WaitAsync(TimeSpan.FromSeconds(2));
        }
        Assert.Equal(0, ImageView.LivePixels);
    }

    [AvaloniaFact]
    public async Task Removing_a_remote_image_cancels_its_host_request()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var image = new ImageView(new Blocked(BlockReason.RemoteResourceBlocked, "https://example.com/image.png", "Host retrieval required"), "Image", null,
            remoteImageLoader: async (_, token) =>
            {
                entered.TrySetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                catch (OperationCanceledException) { canceled.TrySetResult(); throw; }
                return null;
            });
        var window = new Window { Content = image, Width = 400, Height = 300 };
        try
        {
            window.Show();
            Harness.Pump(window);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            image.Dispose();
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(2));
            await image.LoadingCompletion.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(0, ImageView.LivePixels);
        }
        finally { window.Close(); }
    }
}
