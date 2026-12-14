using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Web.WebView2.Core;
using Tern.Export;
using Tern.Rendering.Preview;
using Tern.Rendering.Resources;

namespace Tern.Desktop.Views;

/// <summary>A private Windows browser controller. Only the current in-memory document and mediated images are served.</summary>
public sealed class BrowserReadingView : NativeControlHost
{
    private const string Policy = "default-src 'none'; script-src 'none'; style-src 'unsafe-inline'; img-src 'self'; " +
        "frame-src 'none'; object-src 'none'; form-action 'none'; base-uri 'none'; sandbox allow-same-origin";
    private CoreWebView2Controller? _controller;
    private CoreWebView2Environment? _environment;
    private nint _handle;
    private Page? _page;
    private bool _ready;
    private bool _initializing;
    private int _line = 1;
    private string? _anchor;
    private readonly DispatcherTimer _markerTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    public BrowserReadingView()
    {
        _markerTimer.Tick += (_, _) => { _markerTimer.Stop(); Run("window.__ternClearMark?.()"); };
    }

    private ulong _navigation;
    private string? _appearance;

    private sealed class Page : IDisposable
    {
        public readonly string Origin = "https://" + Guid.NewGuid().ToString("N") + ".invalid";
        public readonly string Markup;
        public readonly bool ShowEmptyAnchorNames;
        public readonly SafeResourceResolver Resolver;
        public readonly CancellationTokenSource Cancellation = new();
        public readonly ImageEmbedder Images;
        public Page(string markup, PreviewOptions options, Func<string, CancellationToken, Task<byte[]?>>? remote)
        {
            Markup = markup;
            ShowEmptyAnchorNames = options.ShowEmptyAnchorNames;
            Resolver = PreviewBuilder.CreateResolver(options);
            var token = Cancellation.Token;
            Images = new(options.Resolver.MaxImageBytes, new HtmlExportOptions().MaxTotalImageBytes, [],
                remote is null ? null : url => remote(url, token).GetAwaiter().GetResult(), token);
        }
        public string[] Sources = [];
        public void Dispose() { Cancellation.Cancel(); Cancellation.Dispose(); }
    }

    internal string? ProfileDirectory { get; set; }
    internal event Action<string>? Unavailable;
    internal event Action<ResourceDecision>? LinkRequested;
    internal event Action<int>? ReadingLineChanged;
    internal event Action<string, bool>? FragmentVisited;
    internal int ReadingLine { get; private set; } = 1;
    internal bool IsReady => _ready;
    internal CoreWebView2? ReadyBrowser => _ready ? _controller?.CoreWebView2 : null;

    internal void Present(string? markup, PreviewOptions options, Func<string, CancellationToken, Task<byte[]?>>? remote)
    {
        _markerTimer.Stop();
        _page?.Dispose();
        _page = markup is null ? null : new Page(markup, options, remote);
        _ready = false;
        _line = ReadingLine = 1;
        _anchor = null;
        if (_controller is { } controller)
        {
            controller.IsVisible = false;
            if (_page is { } page) controller.CoreWebView2.Navigate(page.Origin + "/");
        }
        else if (_page is not null && _handle != 0 && !_initializing) InitializeAsync(_handle);
    }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var handle = base.CreateNativeControlCore(parent);
        _handle = handle.Handle;
        if (handle.HandleDescriptor == "HWND" && _page is not null) InitializeAsync(_handle);
        return handle;
    }

    private async void InitializeAsync(nint handle)
    {
        _initializing = true;
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, ProfileDirectory);
            if (handle != _handle) return;
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = true;
            var controller = await environment.CreateCoreWebView2ControllerAsync(handle, options);
            if (handle != _handle) { controller.Close(); return; }
            _environment = environment;
            _controller = controller;
            controller.IsVisible = false;
            controller.AllowExternalDrop = false;
            var web = controller.CoreWebView2;
            var settings = web.Settings;
            settings.IsScriptEnabled = false;
            settings.AreHostObjectsAllowed = false;
            settings.AreDevToolsEnabled = false;
            settings.AreBrowserAcceleratorKeysEnabled = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDefaultScriptDialogsEnabled = false;
            settings.IsGeneralAutofillEnabled = false;
            settings.IsPasswordAutosaveEnabled = false;
            settings.IsStatusBarEnabled = false;
            web.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.SavesInProfile = false; };
            web.NewWindowRequested += (_, e) => e.Handled = true;
            web.DownloadStarting += (_, e) => e.Cancel = true;
            web.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
            web.FrameNavigationStarting += (_, e) => e.Cancel = true;
            web.NavigationStarting += NavigationStarting;
            web.WebResourceRequested += ResourceRequested;
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
            web.NavigationCompleted += NavigationCompleted;
            web.WebMessageReceived += (_, e) =>
            {
                if (!_ready || _page is not { } page || e.Source.Split('#')[0] != page.Origin + "/") return;
                if (e.WebMessageAsJson.StartsWith('"'))
                {
                    var value = e.TryGetWebMessageAsString();
                    if (value == "marker") { _markerTimer.Stop(); _markerTimer.Start(); }
                    else if (value.StartsWith("found:", StringComparison.Ordinal)) FragmentVisited?.Invoke(value[6..], true);
                    else if (value.StartsWith("missing:", StringComparison.Ordinal)) FragmentVisited?.Invoke(value[8..], false);
                    return;
                }
                if (int.TryParse(e.WebMessageAsJson, out var line) && line > 0 && ReadingLine != line)
                { ReadingLine = line; ReadingLineChanged?.Invoke(line); }
            };
            web.ProcessFailed += (_, _) => Fail("The browser process stopped.");
            ResizeController();
            if (_page is { } current) web.Navigate(current.Origin + "/");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { if (handle == _handle) Fail(ex.Message); }
        finally { if (handle == _handle) _initializing = false; }
    }

    private void NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (_page is { } page)
        {
            if (e.Uri == page.Origin + "/" && !_ready && !e.IsRedirected) { _navigation = e.NavigationId; return; }
            if (e.Uri.StartsWith(page.Origin + "/#", StringComparison.Ordinal)) return;
            var fragmentPrefix = page.Origin + "/fragment?";
            if (_ready && e.Uri.StartsWith(fragmentPrefix, StringComparison.Ordinal))
            {
                e.Cancel = true;
                var encoded = Uri.UnescapeDataString(e.Uri[fragmentPrefix.Length..]);
                Dispatcher.UIThread.Post(() =>
                {
                    if (_page != page) return;
                    if (encoded.Length == 0) GoToLine(1); else GoToAnchor(encoded);
                });
                return;
            }
            var prefix = page.Origin + "/link?";
            if (_ready && e.IsUserInitiated && e.Uri.StartsWith(prefix, StringComparison.Ordinal))
            {
                var decision = page.Resolver.ResolveLink(Uri.UnescapeDataString(e.Uri[prefix.Length..]));
                Dispatcher.UIThread.Post(() => { if (_page == page) LinkRequested?.Invoke(decision); });
            }
        }
        e.Cancel = true;
    }

    private async void ResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_environment is not { } env) return;
        e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "Cache-Control: no-store");
        if (_page is not { } page || e.Request.Method != "GET") return;
        var uri = e.Request.Uri;
        if (uri == page.Origin + "/" && e.ResourceContext == CoreWebView2WebResourceContext.Document)
        {
            const string shell = "<!doctype html><html><head><meta charset=utf-8></head><body></body></html>";
            e.Response = env.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(shell)), 200, "OK",
                "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nX-DNS-Prefetch-Control: off\r\nContent-Security-Policy: " + Policy);
            return;
        }
        var prefix = page.Origin + "/image/";
        if (e.ResourceContext != CoreWebView2WebResourceContext.Image || !uri.StartsWith(prefix, StringComparison.Ordinal)
            || !int.TryParse(uri.AsSpan(prefix.Length), out var index) || (uint)index >= (uint)page.Sources.Length) return;
        var source = page.Sources[index];
        using var deferral = e.GetDeferral();
        var token = page.Cancellation.Token;
        try
        {
            var image = await Task.Run(() =>
            {
                lock (page.Images)
                {
                    token.ThrowIfCancellationRequested();
                    return page.Images.TryEmbed(page.Resolver.ResolveImage(source), "preview image");
                }
            }, token);
            if (_page == page && image is not null)
                e.Response = env.CreateWebResourceResponse(new MemoryStream(image.Data, false), 200, "OK",
                    "Content-Type: " + image.MediaType + "\r\nX-Content-Type-Options: nosniff\r\nCache-Control: no-store");
        }
        catch (Exception ex) when (ex is OperationCanceledException or COMException or InvalidOperationException) { }
    }

    private async void NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (sender is not CoreWebView2 web || _controller?.CoreWebView2 != web || _page is not { } page
            || e.NavigationId != _navigation || web.Source != page.Origin + "/") return;
        if (!e.IsSuccess) { Fail(e.WebErrorStatus.ToString()); return; }
        try
        {
            var response = await web.ExecuteScriptAsync(BrowserReadingPage.Prepare(page.Markup, page.ShowEmptyAnchorNames));
            if (_page != page || web.Source != page.Origin + "/") return;
            page.Sources = JsonSerializer.Deserialize<string[]>(response) ?? throw new InvalidOperationException("The browser could not prepare the document.");
            if (await web.ExecuteScriptAsync("window.__ternShow()") != "true")
                throw new InvalidOperationException("The browser could not display the document.");
            if (_page != page || _controller is null) return;
            _ready = true;
            if (_appearance is not null) Run(_appearance);
            UpdateControllerVisibility();
            if (_anchor is { } anchor) GoToAnchor(anchor); else GoToLine(_line);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { if (_page == page) Fail(ex.Message); }
    }

    internal void GoToAnchor(string fragment)
    {
        _anchor = fragment;
        var id = JsonSerializer.Serialize(Uri.UnescapeDataString(fragment.TrimStart('#')));
        Run($"window.__ternJump({id})");
    }

    internal void MarkAnchor(string id) => Run($"window.__ternMark({JsonSerializer.Serialize(id)})");

    internal void GoToLine(int line)
    {
        _anchor = null;
        _line = Math.Max(1, line);
        Run($"window.__ternLine({_line})");
    }

    internal void PageBy(int direction) => Run($"window.scrollBy(0,innerHeight*{Math.Sign(direction)})");

    internal void SetAppearance(double size, string family, double? width, bool dark)
    {
        var values = JsonSerializer.Serialize(new { size, family, width, dark });
        _appearance = $$"""
            (() => {
              const v = {{values}};
              const sheet = document.getElementById('tern-reading-defaults')?.sheet;
              if (!sheet) return;
              const root = sheet.cssRules[0].style, body = sheet.cssRules[1].style;
              root.colorScheme = v.dark ? 'dark' : 'light';
              body.fontSize = v.size + 'px'; body.fontFamily = v.family;
              body.maxWidth = v.width == null ? 'none' : v.width + 'px';
              body.marginInline = v.width == null ? '1.5rem' : 'auto';
            })()
            """;
        Run(_appearance);
    }

    private async void Run(string script)
    {
        if (!_ready || _controller is null) return;
        try { await _controller.CoreWebView2.ExecuteScriptAsync(script); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    private void Fail(string reason)
    {
        _ready = false;
        if (_controller is not null) _controller.IsVisible = false;
        Unavailable?.Invoke(reason);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var result = base.ArrangeOverride(finalSize);
        Dispatcher.UIThread.Post(ResizeController, DispatcherPriority.Render);
        return result;
    }

    private bool _covered;
    internal void SetOverlayVisible(bool visible)
    {
        _covered = visible;
        UpdateControllerVisibility();
    }

    private void UpdateControllerVisibility()
    {
        if (_controller is not null) _controller.IsVisible = _ready && !_covered;
    }

    private void ResizeController()
    {
        if (_controller is not null && _handle != 0 && GetClientRect(_handle, out var bounds))
            _controller.Bounds = System.Drawing.Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    private static extern bool GetClientRect(nint handle, out NativeRect bounds);

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        _markerTimer.Stop();
        _handle = 0;
        _initializing = false;
        _ready = false;
        _controller?.Close();
        _controller = null;
        _environment = null;
        base.DestroyNativeControlCore(control);
    }
}
