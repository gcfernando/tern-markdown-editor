using Avalonia.Interactivity;
using Tern.App.Documents;
using Tern.App.Settings;
using Tern.App.Shell;
using Tern.Desktop.Services;
using Tern.Rendering.Preview;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private readonly RemoteImageAccess _imageAccess;
    private readonly Dictionary<DocumentTab, RemoteImageLoader.RemoteImageSession> _remoteImageSessions = [];
    private DocumentTab? _remoteConsentTab;
    private PreviewResourceContext? _previewResourceContext;

    private sealed record PreviewResourceContext(DocumentTab Tab, string DocumentKey, string? DocumentPath,
        string? WorkspaceRoot, string[] LinkedImageFiles, RemoteImagePolicy Policy, bool Offline, bool Allowed);

    private static string ImageKey(DocumentTab tab) => RemoteImageAccess.DocumentKey(tab.FilePath, tab.Session.Id);
    private Func<string, byte[]?>? ExportImageLoader(DocumentTab tab)
    {
        var key = ImageKey(tab);
        return _remoteImages is null ? null : destination => _remoteImages.FetchForDocument(key, destination);
    }

    private RemoteImageLoader.RemoteImageSession? RemoteImageSessionFor(DocumentTab tab, string key)
    {
        if (_remoteImages is null) return null;
        if (_remoteImageSessions.TryGetValue(tab, out var current))
        {
            if (!current.IsClosed && current.DocumentKey == key) return current;
            current.Dispose();
        }
        var session = _remoteImages.OpenSession(key);
        _remoteImageSessions[tab] = session;
        return session;
    }

    private void CloseRemoteImageSession(DocumentTab tab)
    {
        if (_remoteImageSessions.Remove(tab, out var session)) session.Dispose();
    }

    private void BindRemoteImages(DocumentTab tab, PreviewDocument document, PreviewOptions options)
    {
        var key = ImageKey(tab);
        var current = _previewResourceContext;
        var policy = _shell.Settings.RemoteImages;
        var offline = _shell.Settings.OfflineMode;
        var allowed = _imageAccess.Allows(key);
        if (current is null || !ReferenceEquals(current.Tab, tab) || current.DocumentKey != key
            || current.DocumentPath != options.DocumentPath || current.WorkspaceRoot != options.WorkspaceRoot
            || !current.LinkedImageFiles.SequenceEqual(options.Resolver.AdditionalImageFiles, StringComparer.Ordinal)
            || current.Policy != policy || current.Offline != offline || current.Allowed != allowed)
        {
            // Do not install a new permission context on an old document: doing
            // so could request an image that the newer revision has removed.
            ClearPreviewResources();
            _previewResourceContext = new PreviewResourceContext(tab, key, options.DocumentPath, options.WorkspaceRoot,
                [.. options.Resolver.AdditionalImageFiles], policy, offline, allowed);
            var session = RemoteImageSessionFor(tab, key);
            Preview.RemoteImageLoader = session is null ? null : session.LoadAsync;
        }
        RefreshRemoteImageBanner(tab, RemoteImageCount.Count(document));
    }

    private bool PreviewOptionsAreCurrent(DocumentTab tab, PreviewOptions options) =>
        options.Profile == tab.Profile
        && options.DocumentPath == (tab.FilePath ?? tab.ResourceDocumentPath)
        && options.WorkspaceRoot == WorkspaceRootFor(tab)
        && options.Resolver.AdditionalImageFiles.SequenceEqual(tab.LinkedImageFiles, StringComparer.Ordinal);

    private void ClearPreviewResources()
    {
        _previewResourceContext = null;
        _renderedPreviewTab = null;
        _renderedPreviewRevision = -1;
        Preview.Document = null;
        Preview.RemoteImageLoader = null;
    }

    private void InvalidateChangedPreviewResources(DocumentTab tab, string? propertyName)
    {
        if (_previewResourceContext is not { } context || !ReferenceEquals(context.Tab, tab)) return;
        if (propertyName == nameof(DocumentTab.FilePath)
            || propertyName == nameof(DocumentTab.LinkedImageFiles)
                && !context.LinkedImageFiles.SequenceEqual(tab.LinkedImageFiles, StringComparer.Ordinal))
        {
            ClearPreviewResources();
            RebuildPreview();
        }
    }

    private void RefreshSourceRemoteImageConsent()
    {
        if (_shown is not { } tab) { ClearRemoteImageConsent(); return; }
        var count = tab.Analysis?.RemoteImageCount ?? 0;
        RefreshRemoteImageBanner(tab, count);
    }

    private void ClearRemoteImageConsent()
    {
        _remoteConsentTab = null;
        RemoteImagesBanner.IsVisible = false;
    }

    private void RefreshRemoteImageBanner(DocumentTab tab, int count)
    {
        if (count == 0) { ClearRemoteImageConsent(); return; }
        var key = ImageKey(tab);
        var blocked = count > 0 && !_imageAccess.Allows(key);
        _remoteConsentTab = blocked ? tab : null;
        RemoteImagesBanner.IsVisible = blocked;
        var ask = !_shell.Settings.OfflineMode && _shell.Settings.RemoteImages == RemoteImagePolicy.Ask;
        RemoteImagesText.Text = _shell.Settings.OfflineMode ? "Offline mode: remote images are blocked."
            : _shell.Settings.RemoteImages == RemoteImagePolicy.Never ? "Remote images are blocked in Settings."
            : $"This document loads {count} remote images. Loading them contacts their hosts.";
        LoadRemoteImagesOnce.IsVisible = ask;
        AlwaysLoadRemoteImages.IsVisible = ask && tab.FilePath is not null;
    }

    private async void OnLoadRemoteImagesOnce(object? sender, RoutedEventArgs e) => await ApproveRemoteImagesAsync(false);
    private async void OnAlwaysLoadRemoteImages(object? sender, RoutedEventArgs e) => await ApproveRemoteImagesAsync(true);
    private async Task ApproveRemoteImagesAsync(bool always)
    {
        if (_shown is not { } tab || !ReferenceEquals(tab, _remoteConsentTab) || _shell.Settings.OfflineMode || _shell.Settings.RemoteImages != RemoteImagePolicy.Ask) return;
        if (always && tab.FilePath is not null) _imageAccess.AllowAlways(ImageKey(tab));
        else _imageAccess.AllowOnce(ImageKey(tab));
        RebuildPreview();
        if (always && tab.FilePath is not null) await _shell.SaveSettingsAsync();
    }

    private bool RequireNetwork()
    {
        if (!_shell.Settings.OfflineMode) return true;
        _shell.SetStatus("Offline mode blocks URL import, AI, MCP and Copilot. Turn Offline off to connect.", StatusSeverity.Warning);
        return false;
    }

    private async void OnOfflineToggle(object? sender, RoutedEventArgs e)
    {
        var offline = _shell.Settings.OfflineMode = OfflineToggle.IsChecked == true;
        RefreshNetworkState();
        RebuildPreview();
        if (await _shell.SaveSettingsAsync() && _shell.Settings.OfflineMode == offline)
            _shell.SetStatus(offline ? "Offline mode on. Tern will not use the internet." : "Offline mode off. Tern still asks before loading online pictures, unless you changed that setting.", StatusSeverity.Info);
    }

    private void RefreshNetworkState()
    {
        OfflineToggle.IsChecked = _shell.Settings.OfflineMode;
        _remoteImages?.RevokeDisallowed();
        if (_previewResourceContext is { } context
            && (context.Policy != _shell.Settings.RemoteImages || context.Offline != _shell.Settings.OfflineMode
                || context.Allowed != _imageAccess.Allows(context.DocumentKey)))
            ClearPreviewResources();
        RefreshAICommandState();
        WritingPanel?.RefreshAvailability();
        if (_shell.Settings.OfflineMode) foreach (var request in _onlineRequests.Values.ToArray()) request.Cancel();
        if (_shown is null) ClearRemoteImageConsent();
    }

    private MarkdownUrlLoader CreateOnlineLoader()
    {
        var loader = OnlineLoaderFactory();
        loader.NetworkAllowed = () => !_shell.Settings.OfflineMode;
        return loader;
    }
}
