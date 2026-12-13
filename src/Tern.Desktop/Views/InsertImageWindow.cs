using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

internal sealed record ImageInsertion(bool Copy, string Alt, string Folder, string Name);

internal sealed class InsertImageWindow : Window, IDisposable
{
    private const int ThumbnailDimension = 480;
    private static readonly SemaphoreSlim ThumbnailSlots = new(2, 2);
    private readonly CancellationTokenSource _preparation = new();
    private readonly object _thumbnailGate = new();
    private readonly Image _preview = new() { Height = 150, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly TextBlock _previewStatus = GuideParts.Caption("Preparing image preview…");
    private readonly TextBlock _nameStatus = GuideParts.Caption("Checking for an available filename…");
    private Bitmap? _thumbnail;
    private bool _closed;
    private bool _imageValid;
    private bool _namePending = true;
    private bool _nameEdited;
    private bool _settingSuggestion;
    internal TextBox AltInput { get; } = new();
    internal TextBox NameInput { get; } = new();
    internal TextBox FolderInput { get; } = new();
    internal CheckBox CopyChoice { get; } = new() { Content = "Copy into document assets (portable)", IsChecked = true };
    internal Button InsertButton { get; } = new() { Content = "Insert image", IsDefault = true };
    private readonly TextBlock _destination = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = MessageTones.Follow(new() { TextWrapping = TextWrapping.Wrap });
    private bool _submitting;
    internal Task ThumbnailPreparation { get; private set; } = Task.CompletedTask;
    internal Task NamePreparation { get; private set; } = Task.CompletedTask;
    internal Action<Bitmap, CancellationToken>? BeforeThumbnailPublish { get; set; }
    internal Action<CancellationToken>? BeforeNameSuggestion { get; set; }

    public InsertImageWindow(byte[] bytes, string name, string note, string? original, Func<ImageInsertion, Task<string?>>? submit = null, Control? operationFeedback = null)
    {
        DialogParts.Setup(this, "Insert image", 620, 630, DialogGuidance.Image, sizeFamily: DialogSizeFamily.InsertImage);
        AltInput.Text = Path.GetFileNameWithoutExtension(name);
        FolderInput.Text = Path.Combine(Path.GetDirectoryName(note)!, "assets");
        NameInput.Text = name;
        CopyChoice.IsEnabled = original is not null;
        var browse = new Button { Content = "Choose copy folder…" };
        browse.Click += async (_, _) =>
        {
            if (!StorageProvider.CanPickFolder) return;
            try
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Image destination", AllowMultiple = false });
                if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path) FolderInput.Text = path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
            { _error.Text = "Could not open the folder picker. Type the folder path instead. " + Tern.App.Shell.UserProblem.Plain(ex); }
        };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var destinationHost = new ContentControl { Content = _destination };
        cancel.Click += (_, _) => Close(null);
        InsertButton.Click += async (_, _) =>
        {
            if (_submitting || !InsertButton.IsEnabled) return;
            var choice = new ImageInsertion(CopyChoice.IsChecked == true, AltInput.Text ?? "", FolderInput.Text!, NameInput.Text!);
            if (submit is null) { Close(choice); return; }
            _submitting = true;
            InsertButton.IsEnabled = cancel.IsEnabled = AltInput.IsEnabled = NameInput.IsEnabled = FolderInput.IsEnabled = CopyChoice.IsEnabled = browse.IsEnabled = false;
            try
            {
                if (operationFeedback is not null) destinationHost.Content = operationFeedback;
                var error = await submit(choice);
                if (error is null) { _submitting = false; Close(choice); return; }
                _error.Text = error;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            { _error.Text = "The image could not be inserted. " + Tern.App.Shell.UserProblem.Plain(ex); }
            finally
            {
                destinationHost.Content = _destination;
                _submitting = false; cancel.IsEnabled = AltInput.IsEnabled = true; CopyChoice.IsEnabled = original is not null;
                Update();
            }
        };
        Closing += (_, e) => { if (_submitting) e.Cancel = true; };
        AutomationProperties.SetName(_preview, "Selected image thumbnail");
        AutomationProperties.SetName(_previewStatus, "Image preview status");
        AutomationProperties.SetLiveSetting(_previewStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(_nameStatus, "Filename suggestion status");
        _previewStatus.HorizontalAlignment = HorizontalAlignment.Center;
        _previewStatus.VerticalAlignment = VerticalAlignment.Center;
        var previewHost = new Grid { Height = 150, Children = { _preview, _previewStatus } };
        var form = new StackPanel { [!StackPanel.SpacingProperty] = GuideParts.Space(8).ToBinding(), Children =
        {
            previewHost, DialogParts.Labeled("Description (alt text)", AltInput), CopyChoice,
            new TextBlock { Text = original is null ? "Clipboard image: a copy is required." : "Uncheck to link the original. Moving that original will break the link.", TextWrapping = TextWrapping.Wrap },
            DialogParts.Labeled("Filename", NameInput), _nameStatus, DialogParts.Labeled("Copy destination", FolderInput), browse, destinationHost, _error,
            new TextBlock { Text = "Undo removes the Markdown link. A copied image may remain on disk.", TextWrapping = TextWrapping.Wrap },
        } };
        Content = GuideParts.FrameWithReachableFooter(this, GuideParts.Title("Insert image"),
            new ScrollViewer { Content = form, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
            GuideParts.Actions(InsertButton, cancel));
        void Update()
        {
            if (_submitting) return;
            var copy = CopyChoice.IsChecked == true;
            NameInput.IsEnabled = FolderInput.IsEnabled = browse.IsEnabled = copy;
            var folder = FolderInput.Text ?? "";
            var filename = NameInput.Text ?? "";
            InsertButton.IsEnabled = _imageValid && (!copy || !_namePending
                && Path.IsPathFullyQualified(folder) && Workspaces.FileNameValidator.Validate(filename).IsValid);
            try { _destination.Text = copy ? "Copy to: " + Path.Combine(folder, filename) : "Link original: " + original; }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                InsertButton.IsEnabled = false;
                _destination.Text = "Choose a valid copy destination. " + Tern.App.Shell.UserProblem.Plain(ex);
            }
        }
        foreach (var input in new[] { FolderInput, NameInput }) input.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            if (!_settingSuggestion)
            {
                _nameEdited = true;
                _namePending = false;
                _nameStatus.IsVisible = false;
            }
            Update();
        };
        CopyChoice.IsCheckedChanged += (_, _) => Update();
        Opened += (_, _) =>
        {
            var token = _preparation.Token;
            ThumbnailPreparation = PrepareThumbnailAsync(bytes, name, Update, token);
            if (!_nameEdited) NamePreparation = PrepareNameAsync(FolderInput.Text!, name, Update, token);
        };
        Closed += (_, _) => Dispose();
        Update();
    }

    private Task PrepareThumbnailAsync(byte[] bytes, string name, Action update, CancellationToken token) => Task.Run(async () =>
    {
        Bitmap? bitmap = null;
        var entered = false;
        try
        {
            await ThumbnailSlots.WaitAsync(token).ConfigureAwait(false);
            entered = true;
            token.ThrowIfCancellationRequested();
            var (width, height) = ImageAttachmentImporter.ValidateImage(bytes, name);
            token.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(bytes, writable: false);
            var longest = Math.Max(width, height);
            try
            {
                if (longest <= ThumbnailDimension) bitmap = new Bitmap(stream);
                else if ((long)Math.Min(width, height) * ThumbnailDimension < longest)
                {
                    using var original = new Bitmap(stream);
                    var scaledWidth = Math.Max(1, (int)Math.Round((double)width * ThumbnailDimension / longest));
                    var scaledHeight = Math.Max(1, (int)Math.Round((double)height * ThumbnailDimension / longest));
                    bitmap = original.CreateScaledBitmap(new PixelSize(scaledWidth, scaledHeight));
                }
                else bitmap = width >= height ? Bitmap.DecodeToWidth(stream, ThumbnailDimension)
                    : Bitmap.DecodeToHeight(stream, ThumbnailDimension);
            }
            catch (NullReferenceException ex)
            {
                throw new IOException("The image decoder could not create a thumbnail.", ex);
            }
            BeforeThumbnailPublish?.Invoke(bitmap, token);
            token.ThrowIfCancellationRequested();
            lock (_thumbnailGate)
            {
                if (_closed) return;
                _thumbnail = bitmap;
                bitmap = null;
            }
            Dispatcher.UIThread.Post(() =>
            {
                lock (_thumbnailGate)
                {
                    if (_closed) return;
                    _preview.Source = _thumbnail;
                }
                _imageValid = true;
                _previewStatus.IsVisible = false;
                update();
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
        {
            var message = "Image preview unavailable. " + Tern.App.Shell.UserProblem.Plain(ex);
            Dispatcher.UIThread.Post(() =>
            {
                lock (_thumbnailGate) { if (_closed) return; }
                _previewStatus.Text = message;
                _error.Text = message;
                update();
            });
        }
        finally
        {
            bitmap?.Dispose();
            if (entered) ThumbnailSlots.Release();
        }
    }, CancellationToken.None);

    private Task PrepareNameAsync(string folder, string name, Action update, CancellationToken token) => Task.Run(() =>
    {
        try
        {
            BeforeNameSuggestion?.Invoke(token);
            var suggestion = ImageAttachmentImporter.SuggestUniqueName(folder, name, token);
            token.ThrowIfCancellationRequested();
            Dispatcher.UIThread.Post(() =>
            {
                lock (_thumbnailGate) { if (_closed) return; }
                if (_nameEdited) return;
                _namePending = false;
                _settingSuggestion = true;
                try { NameInput.Text = suggestion; }
                finally { _settingSuggestion = false; }
                _nameStatus.IsVisible = false;
                update();
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            var message = "Could not suggest a filename. Choose one manually. " + Tern.App.Shell.UserProblem.Plain(ex);
            Dispatcher.UIThread.Post(() =>
            {
                lock (_thumbnailGate) { if (_closed) return; }
                if (_nameEdited) return;
                _namePending = false;
                _nameStatus.Text = message;
                update();
            });
        }
    }, CancellationToken.None);

    public void Dispose()
    {
        Bitmap? bitmap;
        lock (_thumbnailGate)
        {
            if (_closed) return;
            _closed = true;
            bitmap = _thumbnail;
            _thumbnail = null;
        }
        _preparation.Cancel();
        _preview.Source = null;
        bitmap?.Dispose();
        _preparation.Dispose();
    }
}
