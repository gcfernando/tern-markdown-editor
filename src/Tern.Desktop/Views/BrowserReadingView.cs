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
    private CoreWebView2? _browser;
    private int _hostGeneration;
    private nint _handle;
    private readonly WindowSubclass _windowSubclass;
    private bool _subclassed;
    private bool _resizeQueued;
    private Page? _page;
    private bool _ready;
    private bool _initializing;
    private int _line = 1;
    private string? _anchor;
    private readonly DispatcherTimer _markerTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    public BrowserReadingView()
    {
        _windowSubclass = NativeWindowChanged;
        Focusable = true;
        GotFocus += (_, e) =>
        {
            if (!_ready || _covered || _controller is not { } controller) return;
            try
            {
                controller.MoveFocus(e.NavigationMethod == Avalonia.Input.NavigationMethod.Tab
                    ? CoreWebView2MoveFocusReason.Next : CoreWebView2MoveFocusReason.Programmatic);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            { Fail("The browser stopped responding to keyboard focus."); }
        };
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
    internal event Action? ReadinessChanged;
    internal event Action<ResourceDecision>? LinkRequested;
    internal event Action<int>? ReadingLineChanged;
    internal event Action<bool>? FocusExitRequested;
    internal event Action<string, bool>? FragmentVisited;
    internal int ReadingLine { get; private set; } = 1;
    internal bool IsReady => _ready;
    internal CoreWebView2? ReadyBrowser => _ready ? _browser : null;
    internal bool HasFailed { get; private set; }

    internal void Retry() => HasFailed = false;

    internal bool Present(string? markup, PreviewOptions options, Func<string, CancellationToken, Task<byte[]?>>? remote)
    {
        if (markup is not null && HasFailed) return false;
        _markerTimer.Stop();
        _page?.Dispose();
        _page = markup is null ? null : new Page(markup, options, remote);
        SetReady(false);
        _line = ReadingLine = 1;
        _anchor = null;
        if (_controller is { } controller)
        {
            try
            {
                controller.IsVisible = false;
                if (_page is { } page) controller.CoreWebView2.Navigate(page.Origin + "/");
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                if (_page is not null) Fail("The browser session could not display the document.");
                return false;
            }
        }
        else if (_page is not null && _handle != 0 && !_initializing) InitializeAsync(_handle);
        return true;
    }

    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        var handle = base.CreateNativeControlCore(parent);
        if (handle.HandleDescriptor == "HWND")
        {
            _handle = handle.Handle;
            _subclassed = SetWindowSubclass(_handle, _windowSubclass, 1, 0);
            if (_page is not null && !HasFailed && !_initializing) InitializeAsync(_handle);
        }
        return handle;
    }

    private async void InitializeAsync(nint handle)
    {
        _initializing = true;
        var generation = _hostGeneration;
        bool IsCurrent() => handle == _handle && generation == _hostGeneration;
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, ProfileDirectory);
            if (!IsCurrent() || _page is null || HasFailed) return;
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled = true;
            var controller = await environment.CreateCoreWebView2ControllerAsync(handle, options);
            if (!IsCurrent() || _page is null || HasFailed) { CloseController(controller); return; }
            _environment = environment;
            _controller = controller;
            controller.IsVisible = false;
            controller.BoundsMode = CoreWebView2BoundsMode.UseRawPixels;
            controller.AllowExternalDrop = false;
            controller.MoveFocusRequested += (_, e) =>
            {
                if (FocusExitRequested is not { } exit) return;
                e.Handled = true;
                var backward = e.Reason == CoreWebView2MoveFocusReason.Previous;
                Dispatcher.UIThread.Post(() => exit(backward));
            };
            var web = _browser = controller.CoreWebView2;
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
            web.ProcessFailed += (_, args) =>
            {
                var kind = args.ProcessFailedKind;
                var reason = args.Reason;
                // Close and recreate WebView2 outside its callback. Ignore notifications from a retired controller.
                Dispatcher.UIThread.Post(() =>
                {
                    if (ReferenceEquals(_browser, web)) ReportProcessFailure(kind, reason);
                });
            };
            ResizeController();
            if (_page is { } current) web.Navigate(current.Origin + "/");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { if (IsCurrent()) Fail(ex.Message); }
        finally { if (IsCurrent()) _initializing = false; }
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
        if (sender is not CoreWebView2 web || !ReferenceEquals(_browser, web) || _page is not { } page
            || e.NavigationId != _navigation) return;
        try
        {
            if (web.Source != page.Origin + "/") return;
            if (!e.IsSuccess) { Fail(e.WebErrorStatus.ToString()); return; }
            var response = await web.ExecuteScriptAsync(BrowserReadingPage.Prepare(page.Markup, page.ShowEmptyAnchorNames));
            if (_page != page || web.Source != page.Origin + "/") return;
            page.Sources = JsonSerializer.Deserialize<string[]>(response) ?? throw new InvalidOperationException("The browser could not prepare the document.");
            if (await web.ExecuteScriptAsync("window.__ternShow()") != "true")
                throw new InvalidOperationException("The browser could not display the document.");
            if (_page != page || _controller is null) return;
            SetReady(true);
            if (_appearance is not null) Run(_appearance);
            ResizeController();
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
        if (!_ready || _browser is not { } browser || _page is not { } page) return;
        try { await browser.ExecuteScriptAsync(script); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            if (_ready && ReferenceEquals(_browser, browser) && ReferenceEquals(_page, page))
                Fail("The browser stopped responding to Reading commands.");
        }
    }

    internal void ReportProcessFailure(CoreWebView2ProcessFailedKind kind, CoreWebView2ProcessFailedReason reason)
    {
        if (kind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited
            or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
            Fail($"WebView2 reported {kind} ({reason}).");
    }

    private void SetReady(bool ready)
    {
        if (_ready == ready) return;
        _ready = ready;
        ReadinessChanged?.Invoke();
    }

    private void Fail(string reason)
    {
        if (HasFailed) return;
        HasFailed = true;
        SetReady(false);
        _markerTimer.Stop();
        _page?.Dispose();
        _page = null;
        ReleaseController();
        Unavailable?.Invoke(reason);
    }

    private void ReleaseController()
    {
        var controller = _controller;
        _controller = null;
        _browser = null;
        _environment = null;
        if (controller is not null) CloseController(controller);
    }

    private static void CloseController(CoreWebView2Controller controller)
    {
        try { controller.Close(); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        { System.Diagnostics.Trace.TraceWarning("WebView2 controller was no longer available to close: {0}", ex.HResult); }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var result = base.ArrangeOverride(finalSize);
        QueueResize();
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
        if (_controller is not { } controller) return;
        try { controller.IsVisible = _ready && !_covered; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        { Fail("The browser viewport is no longer available."); }
    }

    private void QueueResize()
    {
        if (_resizeQueued) return;
        _resizeQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _resizeQueued = false;
            ResizeController();
        }, DispatcherPriority.Render);
    }

    private nint NativeWindowChanged(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        const uint windowPositionChanged = 0x0047;
        if (message == windowPositionChanged) QueueResize();
        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private void ResizeController()
    {
        if (_controller is not { } controller || _handle == 0 || !GetClientRect(_handle, out var bounds)) return;
        var viewport = System.Drawing.Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        try
        {
            if (controller.Bounds != viewport) controller.Bounds = viewport;
            controller.NotifyParentWindowPositionChanged();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        { Fail("The browser viewport could not be resized."); }
    }

    private delegate nint WindowSubclass(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint data);
    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint hwnd, WindowSubclass callback, nuint id, nuint data);
    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint hwnd, WindowSubclass callback, nuint id);
    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    private static extern bool GetClientRect(nint handle, out NativeRect bounds);

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        _markerTimer.Stop();
        if (_subclassed) RemoveWindowSubclass(_handle, _windowSubclass, 1);
        _subclassed = false;
        _handle = 0;
        _hostGeneration++;
        _initializing = false;
        SetReady(false);
        ReleaseController();
        base.DestroyNativeControlCore(control);
    }
}
