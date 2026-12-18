using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.Rendering.Resources;

namespace Tern.PreviewView;

/// <summary>
/// Shows an image that the resource policy already approved. Only existing local raster files and embedded data are
/// decoded; SVG is never executed and nothing is fetched from the network.
/// </summary>
internal sealed class ImageView : Border, IDisposable
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ImageAutomationPeer(this);

    private sealed class ImageAutomationPeer(ImageView owner) : ControlAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
        // Keep the description on the image peer; actionable inspection/source controls
        // remain in the automation tree for keyboard and screen-reader users.
        protected override IReadOnlyList<AutomationPeer>? GetChildrenCore() => owner.GetVisualDescendants().OfType<Button>()
            .Select(ControlAutomationPeer.CreatePeerForElement).OfType<AutomationPeer>().ToArray();
    }

    private const long MaxFileBytes = 16 * 1024 * 1024;
    private const long MaxPixels = 50_000_000;
    private const int MaxDecodeWidth = 2048;
    private const long MaxLivePixels = 32_000_000;
    private static readonly SemaphoreSlim DecodeSlots = new(2, 2);
    private static long _livePixels;
    private static int _activeDecodes;

    private static readonly HashSet<string> RasterExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp",
    };

    private readonly string _alt;
    private ResourceDecision? _resolution;
    internal ImageFailure Failure { get; private set; }
    private readonly object _ownership = new();
    private readonly List<Task> _loads = [];
    // Deterministic lifecycle checkpoint for tests; application callers leave this null.
    private readonly Action? _beforeDecode;
    internal Action? SvgSliceAdvanced { get; set; }
    private int _generation;
    private int _attachmentVersion;
    private bool _attached;
    private Func<CancellationToken, Task<DecodedImage?>>? _load;
    private readonly Func<string, CancellationToken, Task<byte[]?>>? _remoteImageLoader;
    private CancellationTokenSource? _loading;
    private DecodedImage? _loaded;
    private DecodedImage? _pending;
    private bool _disposed;

    internal static long LivePixels => Interlocked.Read(ref _livePixels);
    internal static int ActiveDecodes => Volatile.Read(ref _activeDecodes);

    /// <summary>Completes after started decoders have exited and relinquished canceled results.
    /// Native decoding cannot be interrupted while it is running.</summary>
    internal Task LoadingCompletion
    {
        get
        {
            lock (_ownership) return Task.WhenAll(_loads);
        }
    }

    public ImageView(ResourceDecision resolution, string alt, string? title, Action? beforeDecode = null,
        Func<string, CancellationToken, Task<byte[]?>>? remoteImageLoader = null)
    {
        _beforeDecode = beforeDecode;
        _remoteImageLoader = remoteImageLoader;
        _alt = alt;
        Alt = alt;
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        AutomationProperties.SetName(this, alt.Length > 0 ? "Image: " + alt : "Image");
        State = ImageState.Loading;
        if (title is { Length: > 0 })
        {
            ToolTip.SetTip(this, title);
        }

        Child = Describe(resolution);
    }

    public string Alt { get; }

    /// <summary>What is currently shown: loading, loaded, unavailable or svg-placeholder.</summary>
    private ImageState _state = ImageState.Loading;
    public ImageState State
    {
        get => _state;
        private set
        {
            _state = value;
            AutomationProperties.SetItemStatus(this, value.ToString());
        }
    }

    public event EventHandler? StateChanged;

    private Control Describe(ResourceDecision resolution)
    {
        _resolution = resolution;
        Failure = resolution switch
        {
            LocalFile { Exists: false } or Blocked { Reason: BlockReason.NotFound } => ImageFailure.Missing,
            Blocked { Reason: BlockReason.FileTooLarge or BlockReason.UnsupportedImageType or BlockReason.InvalidDataUri or BlockReason.DataUrl } => ImageFailure.UnsupportedOrOverBudget,
            Blocked { Reason: BlockReason.RemoteResourceBlocked } when _remoteImageLoader is not null => ImageFailure.None,
            Blocked => ImageFailure.AccessBlocked,
            _ => ImageFailure.None
        };
        if (resolution is Blocked { Reason: BlockReason.RemoteResourceBlocked } remoteImage && _remoteImageLoader is not null)
        {
            _load = async token =>
            {
                var data = await _remoteImageLoader(remoteImage.Original, token).ConfigureAwait(false);
                if (data is null || data.Length > MaxFileBytes) return null;
                token.ThrowIfCancellationRequested();
                return LooksLikeSvg(data) ? LoadSvgBytes(data, _beforeDecode, token) : LoadBytes(data, _beforeDecode);
            };
            return Message(_alt.Length > 0 ? _alt : "Loading image…", muted: true);
        }
        switch (resolution)
        {
            case LocalFile { Exists: true } file when Path.GetExtension(file.CanonicalPath).Equals(".svg", StringComparison.OrdinalIgnoreCase):
                _load = token => Task.FromResult(LoadFile(file.CanonicalPath, _beforeDecode, svg: true, token));
                return Message(_alt.Length > 0 ? _alt : "Loading image…", muted: true);
            case LocalFile { Exists: true } file when RasterExtensions.Contains(Path.GetExtension(file.CanonicalPath)):
                _load = token => Task.FromResult(LoadFile(file.CanonicalPath, _beforeDecode, cancellationToken: token));
                return Message(_alt.Length > 0 ? _alt : "Loading image…", muted: true);
            case InlineImage inline when inline.MediaType.Contains("svg", StringComparison.OrdinalIgnoreCase):
                _load = token => Task.FromResult(LoadSvgBytes(inline.Data, _beforeDecode, token));
                return Message(_alt.Length > 0 ? _alt : "Loading image…", muted: true);
            case InlineImage inline when inline.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase):
                _load = _ => Task.FromResult(LoadBytes(inline.Data, _beforeDecode));
                return Message(_alt.Length > 0 ? _alt : "Loading image…", muted: true);
            default:
                return Unavailable();
        }
    }

    private StackPanel Unavailable()
    {
        State = ImageState.Unavailable;
        if (Failure == ImageFailure.None) Failure = _resolution is Blocked { Reason: BlockReason.RemoteResourceBlocked } ? ImageFailure.DownloadFailed : ImageFailure.UnsupportedOrOverBudget;
        var panel = new StackPanel { Spacing = 6, MinHeight = 48 };
        if (_alt.Length > 0)
        {
            panel.Children.Add(Message(_alt, muted: false));
        }

        panel.Children.Add(Message(Failure switch
        {
            ImageFailure.Missing => "Image missing · the local file was not found.",
            ImageFailure.AccessBlocked => "Image access blocked · review its location in Source.",
            ImageFailure.DownloadFailed => "Image download failed or was refused. The image service did not provide usable bytes.",
            _ => "Image unavailable · unsupported, corrupt or over a rendering budget."
        }, muted: true, italic: true));
        var edit = new Button { Content = "Edit image source", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
        edit.Click += (_, _) => this.FindAncestorOfType<PreviewView>()?.RequestSourceEdit(this);
        panel.Children.Add(edit);
        var action = Failure switch { ImageFailure.Missing => ImageAction.Locate, ImageFailure.DownloadFailed => ImageAction.Retry,
            ImageFailure.AccessBlocked => ImageAction.ReviewAccess, _ => (ImageAction?)null };
        if (action is { } kind && _resolution is { } resolution)
        {
            var repair = new Button { Content = kind switch { ImageAction.Locate => "Locate image…", ImageAction.Retry => "Retry image", _ => "Review image access…" } };
            repair.Click += (_, _) => this.FindAncestorOfType<PreviewView>()?.RequestImageAction(this, _alt, resolution, kind, () =>
            {
                if (_disposed || !_attached || _loading is not null || _load is null) return;
                Failure = ImageFailure.None;
                Child = Message(_alt.Length > 0 ? _alt : "Loading image…", true);
                State = ImageState.Loading;
                StartLoad(_load);
            });
            panel.Children.Add(repair);
        }
        return panel;
    }

    private static TextBlock Message(string text, bool muted, bool italic = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontStyle = italic ? FontStyle.Italic : FontStyle.Normal };
        PreviewTheme.Bind(block, TextBlock.ForegroundProperty, muted ? PreviewKeys.Muted : PreviewKeys.Foreground);
        return block;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        _attachmentVersion++;
        if (!_disposed && _load is not null && _loaded is null && _loading is null)
        {
            StartLoad(_load);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        var version = ++_attachmentVersion;
        // InlineUIContainer can reparent its child during text layout. Releasing or replacing
        // Child during that transient detach would invalidate layout and start another decode.
        Dispatcher.UIThread.Post(() =>
        {
            if (!_attached && version == _attachmentVersion)
            {
                ReleaseResources();
                if (_load is not null)
                {
                    Child = Message(_alt.Length > 0 ? _alt : "Loading image…", muted: true);
                    State = ImageState.Loading;
                }
            }
        }, DispatcherPriority.Background);
        base.OnDetachedFromVisualTree(e);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _load = null;
        Child = null;
        ReleaseResources();
        GC.SuppressFinalize(this);
    }

    private void ReleaseResources()
    {
        lock (_ownership)
        {
            _generation++;
            _loading?.Cancel();
            _loading?.Dispose();
            _loading = null;
            _pending?.Dispose();
            _pending = null;
            _loaded?.Dispose();
            _loaded = null;
        }
    }

    private void StartLoad(Func<CancellationToken, Task<DecodedImage?>> load)
    {
        int generation;
        CancellationToken cancellationToken;
        lock (_ownership)
        {
            generation = ++_generation;
            _loading?.Cancel();
            _loading?.Dispose();
            _loading = new CancellationTokenSource();
            cancellationToken = _loading.Token;
        }
        var work = Task.Run(async () =>
        {
            DecodedImage? bitmap = null;
            var entered = false;
            var decoding = false;
            try
            {
                await DecodeSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
                entered = true;
                cancellationToken.ThrowIfCancellationRequested();
                Interlocked.Increment(ref _activeDecodes);
                decoding = true;
                try
                {
                    bitmap = await load(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
                {
                    // An unreadable or corrupt image falls back to the "unavailable" presentation.
                }

                lock (_ownership)
                {
                    if (cancellationToken.IsCancellationRequested || generation != _generation)
                    {
                        bitmap?.Dispose();
                        return;
                    }

                    _pending = bitmap;
                }

                if (bitmap?.SvgPreparation is { } svg)
                {
                    var creation = await Dispatcher.UIThread.InvokeAsync(() => SafeSvgImage.BeginCreation(svg, cancellationToken),
                        DispatcherPriority.Background, cancellationToken);
                    while (creation is { IsComplete: false })
                    {
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            creation.Advance();
                            SvgSliceAdvanced?.Invoke();
                        }, DispatcherPriority.Background, cancellationToken);
                    }
                    await Dispatcher.UIThread.InvokeAsync(() => Complete(generation, creation?.Control),
                        DispatcherPriority.Background, cancellationToken);
                }
                else Dispatcher.UIThread.Post(() => Complete(generation));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                lock (_ownership)
                {
                    if (generation == _generation && ReferenceEquals(_pending, bitmap))
                    {
                        _pending?.Dispose();
                        _pending = null;
                    }
                }
            }
            finally
            {
                if (decoding) Interlocked.Decrement(ref _activeDecodes);
                if (entered) DecodeSlots.Release();
            }
        });
        lock (_ownership)
        {
            _loads.RemoveAll(task => task.IsCompletedSuccessfully);
            _loads.Add(work);
        }
    }

    private void Complete(int generation, Control? svgControl = null)
    {
        DecodedImage? bitmap;
        lock (_ownership)
        {
            if (generation != _generation)
            {
                return;
            }

            bitmap = _pending;
            _pending = null;
            _loaded = bitmap;
        }

        if (bitmap is null)
        {
            Child = Unavailable();
        }
        else if (bitmap.IsSvg)
        {
            bitmap.ReleaseSvgPreparation();
            if (svgControl is not null)
            {
                Child = svgControl;
                State = ImageState.Loaded;
            }
            else Child = Unavailable();
        }
        else
        {
            var image = new Image { Source = bitmap.Bitmap, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            var inspect = new Button { Content = "Inspect image", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
            inspect.Click += (_, _) => InspectImage(bitmap, inspect);
            Child = new StackPanel { Spacing = 4, Children = { image, inspect } };
            State = ImageState.Loaded;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void InspectImage(DecodedImage decoded, Control returnFocus)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner || decoded.Bitmap is null) return;
        var lease = decoded.Retain();
        var preview = this.FindAncestorOfType<PreviewView>();
        var window = new Window { Title = string.IsNullOrWhiteSpace(_alt) ? "Inspect image" : _alt, Width = 900, Height = 650, MinWidth = 360, MinHeight = 280 };
        var image = new Image { Source = decoded.Bitmap, Stretch = Stretch.None };
        AutomationProperties.SetName(image, _alt.Length > 0 ? _alt : "Image preview");
        var zoom = new LayoutTransformControl { Child = image };
        var scroll = new ScrollViewer { Content = zoom, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        var factor = 1d;
        var fit = true;
        void SetZoom(double value)
        {
            factor = value;
            zoom.LayoutTransform = new ScaleTransform(factor, factor);
        }
        void FitImage()
        {
            if (!fit || decoded.Bitmap.Size.Width <= 0 || decoded.Bitmap.Size.Height <= 0) return;
            var viewport = scroll.Viewport;
            if (viewport.Width <= 0 || viewport.Height <= 0) return;
            var desired = Math.Clamp(Math.Min(viewport.Width / decoded.Bitmap.Size.Width, viewport.Height / decoded.Bitmap.Size.Height), .01, 1);
            if (Math.Abs(desired - factor) > .001) SetZoom(desired);
        }
        var actions = new WrapPanel();
        void Action(string label, System.Action action) { var button = InspectorWindowGeometry.Action(label); button.Click += (_, _) => action(); actions.Children.Add(button); }
        Action("Zoom in", () => { fit = false; SetZoom(Math.Min(4, factor * 1.25)); });
        Action("Zoom out", () => { fit = false; SetZoom(Math.Max(.01, factor / 1.25)); });
        Action("Fit image", () => { fit = true; FitImage(); });
        Action("Reset", () => { fit = false; SetZoom(1); });
        Action("Close", window.Close);
        if (_resolution is LocalFile file)
        {
            var copy = InspectorWindowGeometry.Action("Copy image location");
            copy.Click += async (_, _) =>
            {
                try { if (window.Clipboard is { } clipboard) { await clipboard.SetTextAsync(file.CanonicalPath); copy.Content = "Location copied"; } }
                catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException) { copy.Content = "Could not copy location"; }
            };
            actions.Children.Add(copy);
        }
        var layout = new Grid { Margin = new Thickness(12), RowDefinitions = new RowDefinitions("Auto,*") };
        var description = Message((_alt.Length > 0 ? _alt + " · " : "") + "Inspection uses the approved decoded image (up to 2048 pixels). No additional download.", true);
        layout.Children.Add(InspectorWindowGeometry.Header(window, actions, description));
        Grid.SetRow(scroll, 1); layout.Children.Add(scroll); window.Content = layout;
        scroll.LayoutUpdated += (_, _) => FitImage();
        _ = InspectorWindowGeometry.Attach(window);
        window.Opened += (_, _) => actions.Children.OfType<Button>().First().Focus();
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape) { window.Close(); e.Handled = true; } };
        window.Closed += (_, _) =>
        {
            lease.Dispose();
            if (returnFocus.IsAttachedToVisualTree() && returnFocus.Focus()) return;
            if (preview?.IsAttachedToVisualTree() == true) preview.Focus();
        };
        try { InspectorWindowGeometry.Show(window, owner, InspectorKind.Image); }
        catch { lease.Dispose(); throw; }
    }

    private static DecodedImage? LoadSvgBytes(byte[] data, Action? beforeDecode, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        beforeDecode?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        if (!SafeSvgPolicy.TryNormalize(data, out var normalized, out _, cancellationToken)) return null;
        var prepared = SafeSvgImage.Prepare(normalized, cancellationToken);
        return prepared is null ? null : new DecodedImage(null, 0, prepared);
    }

    private static DecodedImage? LoadFile(string path, Action? beforeDecode, bool svg = false, CancellationToken cancellationToken = default)
    {
        var info = new FileInfo(path);
        var limit = svg ? SafeSvgPolicy.MaxBytes : MaxFileBytes;
        if (!info.Exists || info.Length > limit)
        {
            return null;
        }

        byte[] data;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            if (stream.Length > limit)
            {
                return null;
            }

            data = new byte[stream.Length];
            stream.ReadExactly(data);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return svg ? LoadSvgBytes(data, beforeDecode, cancellationToken) : LoadBytes(data, beforeDecode);
    }

    private static DecodedImage? LoadBytes(byte[] data, Action? beforeDecode)
    {
        if (data.Length > MaxFileBytes)
        {
            return null;
        }

        using var stream = new MemoryStream(data, writable: false);
        return Decode(stream, beforeDecode);
    }

    private static DecodedImage? Decode(Stream stream, Action? beforeDecode)
    {
        var (width, height) = ProbeSize(stream);
        stream.Position = 0;
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels)
        {
            return null;
        }

        var scale = Math.Min(1, (double)MaxDecodeWidth / Math.Max(width, height));
        var pixels = (long)Math.Ceiling(width * scale) * (long)Math.Ceiling(height * scale);
        while (true)
        {
            var current = Interlocked.Read(ref _livePixels);
            if (current + pixels > MaxLivePixels)
            {
                return null;
            }

            if (Interlocked.CompareExchange(ref _livePixels, current + pixels, current) == current)
            {
                break;
            }
        }

        try
        {
            beforeDecode?.Invoke();
            var bitmap = scale == 1 ? new Bitmap(stream)
                : width >= height ? Bitmap.DecodeToWidth(stream, MaxDecodeWidth)
                : Bitmap.DecodeToHeight(stream, MaxDecodeWidth);
            return new DecodedImage(bitmap, pixels);
        }
        catch
        {
            Interlocked.Add(ref _livePixels, -pixels);
            throw;
        }
    }

    private static bool LooksLikeSvg(byte[] data)
    {
        if (data.Length == 0 || data.Length > 1024 * 1024) return false;
        if (data.Length >= 2 && (data[0] == 0xFF && data[1] == 0xFE || data[0] == 0xFE && data[1] == 0xFF)) return true;
        var index = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
        while (index < data.Length && data[index] is 9 or 10 or 13 or 32) index++;
        // The bounded XML parser still requires an SVG root and rejects active content.
        return index < data.Length && data[index] == '<';
    }

    private sealed class DecodedImage(Bitmap? bitmap, long pixels, SafeSvgImage.Prepared? svgPreparation = null) : IDisposable
    {
        private int _disposed;
        private int _leases;
        private bool _disposeRequested;

        public IDisposable Retain()
        {
            lock (this) { ObjectDisposedException.ThrowIf(_disposeRequested, this); _leases++; }
            return new ImageLease(this);
        }
        private sealed class ImageLease(DecodedImage owner) : IDisposable
        {
            private int _released;
            public void Dispose() { if (Interlocked.Exchange(ref _released, 1) != 0) return; lock (owner) { owner._leases--; owner.TryDispose(); } }
        }

        public Bitmap? Bitmap { get; } = bitmap;
        public bool IsSvg { get; } = svgPreparation is not null;
        public SafeSvgImage.Prepared? SvgPreparation { get; private set; } = svgPreparation;
        public void ReleaseSvgPreparation() => SvgPreparation = null;

        public void Dispose()
        {
            lock (this) { _disposeRequested = true; TryDispose(); }
        }
        private void TryDispose()
        {
            if (!_disposeRequested || _leases > 0) return;
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Bitmap?.Dispose();
            SvgPreparation = null;
            Interlocked.Add(ref _livePixels, -pixels);
        }
    }

    /// <summary>Reads raster pixel dimensions before decoding; unknown headers are refused.</summary>
    internal static (int Width, int Height) ProbeSize(Stream stream)
    {
        Span<byte> head = stackalloc byte[32];
        var read = stream.Read(head);
        if (read >= 24 && head[0] == 0x89 && head[1] == 'P' && head[2] == 'N' && head[3] == 'G')
        {
            return (ReadInt32BigEndian(head, 16), ReadInt32BigEndian(head, 20));
        }

        if (read >= 10 && head[0] == 'G' && head[1] == 'I' && head[2] == 'F')
        {
            return (head[6] | (head[7] << 8), head[8] | (head[9] << 8));
        }

        if (read >= 4 && head[0] == 0xFF && head[1] == 0xD8)
        {
            return ProbeJpeg(stream);
        }

        if (read >= 26 && head[0] == 'B' && head[1] == 'M')
        {
            var headerSize = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(head[14..]);
            if (headerSize == 12)
            {
                return (System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(head[18..]),
                    System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(head[20..]));
            }

            if (headerSize >= 40)
            {
                var width = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(head[18..]);
                var height = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(head[22..]);
                return (width, height == int.MinValue ? 0 : Math.Abs(height));
            }
        }

        if (read >= 30 && head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("WEBP"u8))
        {
            if (head[12..16].SequenceEqual("VP8X"u8))
            {
                return (1 + head[24] + (head[25] << 8) + (head[26] << 16),
                    1 + head[27] + (head[28] << 8) + (head[29] << 16));
            }

            if (head[12..16].SequenceEqual("VP8L"u8) && head[20] == 0x2F)
            {
                return (1 + head[21] + ((head[22] & 0x3F) << 8),
                    1 + (head[22] >> 6) + (head[23] << 2) + ((head[24] & 0x0F) << 10));
            }

            if (head[12..16].SequenceEqual("VP8 "u8) && head[23..26].SequenceEqual(new byte[] { 0x9D, 0x01, 0x2A }))
            {
                return ((head[26] | (head[27] << 8)) & 0x3FFF, (head[28] | (head[29] << 8)) & 0x3FFF);
            }
        }

        return (0, 0);
    }

    private static int ReadInt32BigEndian(ReadOnlySpan<byte> data, int offset) =>
        (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];

    private static (int Width, int Height) ProbeJpeg(Stream stream)
    {
        stream.Position = 2;
        var buffer = new byte[9];
        for (var guard = 0; guard < 256; guard++)
        {
            int b;
            do
            {
                b = stream.ReadByte();
            }
            while (b is not 0xFF and not -1);

            int marker;
            do
            {
                marker = stream.ReadByte();
            }
            while (marker == 0xFF);

            if (marker == -1)
            {
                return (0, 0);
            }

            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                continue;
            }

            if (stream.Read(buffer, 0, 2) < 2)
            {
                return (0, 0);
            }

            var length = (buffer[0] << 8) | buffer[1];
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                return stream.Read(buffer, 0, 5) < 5 ? (0, 0) : ((buffer[3] << 8) | buffer[4], (buffer[1] << 8) | buffer[2]);
            }

            stream.Seek(Math.Max(0, length - 2), SeekOrigin.Current);
        }

        return (0, 0);
    }
}

internal enum ImageState
{
    Loading,
    Loaded,
    Unavailable,
    SvgPlaceholder,
}

internal enum ImageFailure { None, Missing, AccessBlocked, UnsupportedOrOverBudget, DownloadFailed }
