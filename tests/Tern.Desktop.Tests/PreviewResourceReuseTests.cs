using System.Net;
using System.Net.Http;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Settings;
using Tern.Desktop.Services;
using Tern.Domain.Text;
using Tern.Rendering.Preview;
using Tern.Rendering.Resources;

namespace Tern.Desktop.Tests;

public sealed class PreviewResourceReuseTests
{
    [AvaloniaFact]
    public async Task Returning_to_a_virtualized_permitted_image_reuses_fresh_session_bytes()
    {
        var requests = 0;
        using var loader = Loader(CreatePng(), () => Interlocked.Increment(ref requests), cacheable: true);
        using var fixture = new DesktopFixture(remoteImages: loader);
        fixture.Shell.Settings.RemoteImages = RemoteImagePolicy.Always;
        var text = "# Start\n\n![remote pixel](https://images.example/pixel.png)\n\n"
            + string.Join("\n\n", Enumerable.Range(0, 500).Select(index => "Paragraph " + index));
        fixture.Shell.NewDocument(text);
        await fixture.Window.RunCommandAsync(CommandIds.ViewReading);
        await fixture.Window.RebuildPreviewAsync();
        await LoadedImage(fixture, "remote pixel");
        var before = Volatile.Read(ref requests);

        fixture.Window.PreviewControl.ScrollToSourceLine(900);
        for (var attempt = 0; attempt < 100; attempt++)
        {
            Pump(fixture);
            if (fixture.Window.PreviewControl.TopSourceLine > 500
                && !fixture.Window.PreviewControl.GetVisualDescendants().OfType<Control>()
                    .Any(control => AutomationProperties.GetName(control) == "Image: remote pixel")) break;
            await Task.Delay(20);
        }
        Assert.True(fixture.Window.PreviewControl.TopSourceLine > 500);
        Assert.DoesNotContain(fixture.Window.PreviewControl.GetVisualDescendants().OfType<Control>(),
            control => AutomationProperties.GetName(control) == "Image: remote pixel");
        fixture.Window.PreviewControl.ScrollToSourceLine(1);
        await LoadedImage(fixture, "remote pixel");
        Assert.Equal(before, Volatile.Read(ref requests));
    }

    [AvaloniaFact]
    public async Task Offline_save_as_and_tab_close_retire_the_actual_preview_session()
    {
        var requests = 0;
        using var loader = Loader(CreatePng(), () => Interlocked.Increment(ref requests), cacheable: true);
        using var fixture = new DesktopFixture(remoteImages: loader);
        fixture.Shell.Settings.RemoteImages = RemoteImagePolicy.Always;
        var tab = fixture.Shell.NewDocument("# Note\n\n![remote pixel](https://images.example/pixel.png)");
        await fixture.Window.RunCommandAsync(CommandIds.ViewReading);
        await fixture.Window.RebuildPreviewAsync();
        await LoadedImage(fixture, "remote pixel");
        var old = fixture.Window.PreviewControl.RemoteImageLoader!;
        Assert.True(loader.CachedByteCount > 0);
        fixture.Shell.Settings.OfflineMode = true;
        fixture.Window.ApplySettings();
        Assert.Equal(0, loader.CachedByteCount);
        Assert.Null(await old("https://images.example/pixel.png", CancellationToken.None));

        fixture.Shell.Settings.OfflineMode = false;
        fixture.Window.ApplySettings();
        await fixture.Window.RebuildPreviewAsync();
        await LoadedImage(fixture, "remote pixel");
        var beforeSave = fixture.Window.PreviewControl.RemoteImageLoader!;
        var beforeRequests = Volatile.Read(ref requests);
        fixture.Dialogs.SavePath = Path.Combine(fixture.Docs, "saved.md");
        Assert.True(await fixture.Shell.SaveTabAsAsync(tab));
        Assert.Null(await beforeSave("https://images.example/pixel.png", CancellationToken.None));
        await fixture.Window.RebuildPreviewAsync();
        await LoadedImage(fixture, "remote pixel");
        Assert.True(Volatile.Read(ref requests) > beforeRequests);

        var beforeClose = fixture.Window.PreviewControl.RemoteImageLoader!;
        Assert.True(await fixture.Shell.CloseTabAsync(tab));
        Assert.Null(await beforeClose("https://images.example/pixel.png", CancellationToken.None));
        Assert.Equal(0, loader.CachedByteCount);
    }

    [AvaloniaFact]
    public async Task Editing_a_paragraph_reuses_unchanged_blocks_and_local_and_remote_images()
    {
        var requests = 0;
        var png = CreatePng();
        using var loader = Loader(png, () => Interlocked.Increment(ref requests));
        using var fixture = new DesktopFixture(remoteImages: loader);
        fixture.Shell.Settings.RemoteImages = RemoteImagePolicy.Always;
        await File.WriteAllBytesAsync(Path.Combine(fixture.Docs, "local.png"), png);
        var file = await fixture.WriteAsync("reuse.md",
            "# Title\n\nOriginal paragraph.\n\n![remote pixel](https://images.example/pixel.png)\n\n![local pixel](local.png)\n");
        var tab = (await fixture.Shell.OpenFileAsync(file))!;
        await fixture.Window.RunCommandAsync(CommandIds.ViewSplit);
        await fixture.Window.RebuildPreviewAsync();
        await Task.Delay(250);
        await fixture.Window.RebuildPreviewAsync();
        var remote = await LoadedImage(fixture, "remote pixel");
        var local = await LoadedImage(fixture, "local pixel");
        var remoteBitmap = remote.Source;
        var localBitmap = local.Source;
        var originalLoader = fixture.Window.PreviewControl.RemoteImageLoader;
        var beforeRequests = Volatile.Read(ref requests);
        Assert.True(beforeRequests > 0);

        var offset = tab.CurrentText.IndexOf("Original paragraph.", StringComparison.Ordinal);
        tab.ApplyEdits([new TextEdit(offset, "Original".Length, "Changed")]);
        await fixture.Window.RebuildPreviewAsync();
        await Task.Delay(250);
        Pump(fixture);

        Assert.Same(originalLoader, fixture.Window.PreviewControl.RemoteImageLoader);
        Assert.Same(remote, await LoadedImage(fixture, "remote pixel"));
        Assert.Same(local, await LoadedImage(fixture, "local pixel"));
        Assert.Same(remoteBitmap, remote.Source);
        Assert.Same(localBitmap, local.Source);
        Assert.Equal(beforeRequests, Volatile.Read(ref requests));
    }

    [AvaloniaFact]
    public async Task Offline_revocation_and_switching_documents_do_not_reuse_prior_remote_access()
    {
        var requests = 0;
        using var loader = Loader(CreatePng(), () => Interlocked.Increment(ref requests));
        using var fixture = new DesktopFixture(remoteImages: loader);
        fixture.Shell.Settings.RemoteImages = RemoteImagePolicy.Always;
        var first = fixture.Shell.NewDocument("# First\n\n![remote pixel](https://images.example/pixel.png)");
        await fixture.Window.RunCommandAsync(CommandIds.ViewSplit);
        await fixture.Window.RebuildPreviewAsync();
        var image = await LoadedImage(fixture, "remote pixel");
        var previousLoader = fixture.Window.PreviewControl.RemoteImageLoader;
        var beforeRequests = Volatile.Read(ref requests);
        Assert.True(beforeRequests > 0);

        fixture.Shell.Settings.OfflineMode = true;
        fixture.Window.ApplySettings();
        await fixture.Window.RebuildPreviewAsync();
        Pump(fixture);
        Assert.NotSame(previousLoader, fixture.Window.PreviewControl.RemoteImageLoader);
        Assert.DoesNotContain(fixture.Window.PreviewControl.GetVisualDescendants(), visual => ReferenceEquals(visual, image));
        Assert.Equal(beforeRequests, Volatile.Read(ref requests));

        fixture.Shell.Settings.OfflineMode = false;
        fixture.Shell.Settings.RemoteImages = RemoteImagePolicy.Ask;
        var second = fixture.Shell.NewDocument("# Second\n\n![remote pixel](https://images.example/pixel.png)");
        await fixture.Window.RebuildPreviewAsync();
        await Task.Delay(250);
        Pump(fixture);
        Assert.NotSame(first, second);
        Assert.Equal(beforeRequests, Volatile.Read(ref requests));
        Assert.True(fixture.Window.FindControl<Border>("RemoteImagesBanner")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task Editing_text_without_images_keeps_an_unchanged_visible_block()
    {
        using var loader = Loader(CreatePng(), () => throw new InvalidOperationException("No image requests are expected."));
        using var fixture = new DesktopFixture(remoteImages: loader);
        var tab = fixture.Shell.NewDocument("# Stable heading\n\nOriginal paragraph.");
        await fixture.Window.RunCommandAsync(CommandIds.ViewSplit);
        await fixture.Window.RebuildPreviewAsync();
        await Task.Delay(250);
        await fixture.Window.RebuildPreviewAsync();
        Pump(fixture);
        var heading = fixture.Window.PreviewControl.GetVisualDescendants().First(visual => visual.GetType().Name == "BlockHost");
        var originalLoader = fixture.Window.PreviewControl.RemoteImageLoader;
        var offset = tab.CurrentText.IndexOf("Original", StringComparison.Ordinal);
        tab.ApplyEdits([new TextEdit(offset, "Original".Length, "Changed")]);
        await fixture.Window.RebuildPreviewAsync();
        Pump(fixture);
        Assert.Same(originalLoader, fixture.Window.PreviewControl.RemoteImageLoader);
        Assert.Contains(fixture.Window.PreviewControl.GetVisualDescendants(), visual => ReferenceEquals(visual, heading));
    }

    [AvaloniaFact]
    public async Task Revoking_an_explicit_local_image_grant_clears_the_old_view_and_reclassifies_the_image()
    {
        using var fixture = new DesktopFixture();
        var imageFile = Path.Combine(fixture.Docs, "outside.png");
        await File.WriteAllBytesAsync(imageFile, CreatePng());
        var note = await fixture.WriteAsync("sub\\note.md", "# Note\n\n![selected image](../outside.png)");
        var tab = (await fixture.Shell.OpenFileAsync(note))!;
        tab.LinkedImageFiles = [imageFile];
        await fixture.Window.RunCommandAsync(CommandIds.ViewSplit);
        await fixture.Window.RebuildPreviewAsync();
        var image = await LoadedImage(fixture, "selected image");
        tab.LinkedImageFiles = [];
        Assert.Null(fixture.Window.PreviewControl.Document);
        Assert.DoesNotContain(fixture.Window.PreviewControl.GetVisualDescendants(), visual => ReferenceEquals(visual, image));
        await fixture.Window.RebuildPreviewAsync();
        var paragraph = fixture.Window.PreviewControl.Document!.Blocks.OfType<ParagraphNode>().Single();
        Assert.IsType<Blocked>(Assert.Single(paragraph.Inlines.OfType<ImageNode>()).Resolution);
    }

    [AvaloniaFact]
    public async Task A_grant_revoked_during_the_first_build_cannot_publish_the_old_resource_decision()
    {
        using var fixture = new DesktopFixture();
        await fixture.Window.RunCommandAsync(CommandIds.ViewSource);
        var imageFile = Path.Combine(fixture.Docs, "outside.png");
        await File.WriteAllBytesAsync(imageFile, CreatePng());
        var note = await fixture.WriteAsync("sub\\pending.md", "# Note\n\n![selected image](../outside.png)");
        var tab = (await fixture.Shell.OpenFileAsync(note))!;
        tab.LinkedImageFiles = [imageFile];
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var builds = 0;
        fixture.Window.PreviewBuildOverride = (text, options, token) =>
        {
            if (Interlocked.Increment(ref builds) == 1)
            {
                started.TrySetResult();
                if (!release.Wait(TimeSpan.FromSeconds(15), cancellationToken: TestContext.Current.CancellationToken)) throw new TimeoutException("The test did not release the preview build.");
            }
            return PreviewBuilder.Build(text, options, null, CancellationToken.None);
        };
        try
        {
            await fixture.Window.RunCommandAsync(CommandIds.ViewSplit);
            var pending = fixture.Window.RebuildPreviewAsync();
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            tab.LinkedImageFiles = [];
            release.Set();
            await pending.WaitAsync(TimeSpan.FromSeconds(15));
            var paragraph = fixture.Window.PreviewControl.Document!.Blocks.OfType<ParagraphNode>().Single();
            Assert.IsType<Blocked>(Assert.Single(paragraph.Inlines.OfType<ImageNode>()).Resolution);
            Assert.True(builds >= 2);
            Assert.Equal("# Note\n\n![selected image](../outside.png)", tab.CurrentText);
        }
        finally
        {
            release.Set();
            fixture.Window.PreviewBuildOverride = null;
        }
    }

    private static byte[] CreatePng()
    {
        using var bitmap = new WriteableBitmap(new PixelSize(4, 4), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var stream = new MemoryStream();
        bitmap.Save(stream, new PngBitmapEncoderOptions());
        return stream.ToArray();
    }

    private static RemoteImageLoader Loader(byte[] png, Action request, bool cacheable = false) => new(new Handler(png, request, cacheable),
        (_, _) => Task.FromResult(new[] { IPAddress.Parse("93.184.216.34") }));

    private static async Task<Image> LoadedImage(DesktopFixture fixture, string name)
    {
        for (var attempt = 0; attempt < 150; attempt++)
        {
            Pump(fixture);
            var container = fixture.Window.PreviewControl.GetVisualDescendants().OfType<Control>()
                .FirstOrDefault(control => AutomationProperties.GetName(control) == "Image: " + name);
            var image = container?.GetVisualDescendants().OfType<Image>().FirstOrDefault(control => control.Source is not null);
            if (image is not null) return image;
            await Task.Delay(20);
        }
        var details = fixture.Window.PreviewControl.GetVisualDescendants().OfType<Control>()
            .Select(control => $"{control.GetType().Name}:{AutomationProperties.GetName(control)}:{(control as TextBlock)?.Text}")
            .Take(80);
        throw new Xunit.Sdk.XunitException("The image did not finish loading: " + name + "; " + string.Join(" | ", details));
    }

    private static void Pump(DesktopFixture fixture)
    {
        fixture.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class Handler(byte[] png, Action request, bool cacheable) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
        {
            request();
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) };
            if (cacheable) response.Headers.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { MaxAge = TimeSpan.FromMinutes(5) };
            return Task.FromResult(response);
        }
    }
}
