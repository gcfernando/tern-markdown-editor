using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Tern.App.Documents;
using Tern.App.Settings;
using Tern.App.Shell;
using Tern.Rendering.Preview;

namespace Tern.Desktop.Views;

public sealed partial class MainWindow
{
    internal bool BrowserLayoutEnabled => BrowserLayoutCheck.IsChecked == true && !BrowserReading.HasFailed;

    private void ConfigureBrowserReading()
    {
        OverlayLayer.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            // Hide the native child HWND as well as WebView2 while Avalonia draws an in-window modal.
            BrowserReading.SetOverlayVisible(IsOverlayOpen);
            BrowserReadingLayer.IsVisible = !IsOverlayOpen;
            RefreshReadingRenderer();
        };
        BrowserReading.ProfileDirectory = Path.Combine(_shell.Paths.StateDirectory, "browser-reading");
        ActualThemeVariantChanged += (_, _) => UpdateBrowserAppearance();
        BrowserReading.ReadinessChanged += RefreshReadingRenderer;
        BrowserReading.Unavailable += reason =>
        {
            var returnFocus = PreviewHost.IsKeyboardFocusWithin;
            HideBrowserReading();
            RetryBrowserLayout.IsVisible = BrowserLayoutCheck.IsChecked == true;
            if (returnFocus) Preview.Focus();
            _shell.SetStatus("Browser layout is unavailable. Showing native Reading preview. " + reason, StatusSeverity.Warning);
        };
        BrowserReading.LinkRequested += async decision =>
        {
            if (ReferenceEquals(_renderedPreviewTab, _shown) && _shown?.Session.IsCurrent(_renderedPreviewRevision) == true)
                await _shell.ActivateLinkAsync(decision, null);
        };
        BrowserReading.FragmentVisited += ReportFragment;
        BrowserReading.FocusExitRequested += backward =>
        {
            if (backward) ReadingOptionsButton.Focus();
            else FocusNextRegion(false, PreviewHost);
        };
        BrowserReading.ReadingLineChanged += line =>
        {
            if (!BrowserReading.IsVisible || _shown is not { } tab || !ReferenceEquals(_renderedPreviewTab, tab)
                || !tab.Session.IsCurrent(_renderedPreviewRevision)) return;
            ContextFor(tab).ReadingLine = line;
            UpdateCurrentSection(line);
            if (_shell.Settings.SyncScroll && _shell.ViewMode == ViewMode.Split && !_syncingScroll)
                ScrollEditorTo(line);
        };
        Preview.PropertyChanged += (_, e) =>
        {
            if (e.Property == Tern.PreviewView.PreviewView.DocumentProperty && Preview.Document is null) HideBrowserReading();
        };
    }

    private void ReportFragment(string id, bool found)
    {
        if (_shown is not { } tab || !ReferenceEquals(_renderedPreviewTab, tab) || !tab.Session.IsCurrent(_renderedPreviewRevision)) return;
        if (!found)
        {
            _shell.StatusMessage = $"Couldn't find '{id}' in {tab.DisplayName}.";
            return;
        }
        var document = Preview.Document;
        int? line = document is not null && document.Anchors.TryGetValue(id, out var source) ? source.StartLine : document?.Outline.FirstOrDefault(
            heading => string.Equals(heading.Anchor, id, StringComparison.OrdinalIgnoreCase))?.Line;
        if (line is null) return;
        ContextFor(tab).ReadingLine = line.Value;
        if (_shell.Settings.SyncScroll && _shell.ViewMode == ViewMode.Split) ScrollEditorTo(line.Value);
    }

    private void MarkSourceAnchor()
    {
        if (_switchingDocument || _shell.ViewMode != ViewMode.Split || _shown is not { } tab ||
            !ReferenceEquals(_renderedPreviewTab, tab) || !tab.Session.IsCurrent(_renderedPreviewRevision) || Preview.Document is not { } document) return;
        var line = Editor.Document.GetLineByOffset(Editor.CaretOffset);
        if (line.Length > 8192) return;
        var text = Editor.Document.GetText(line.Offset, line.Length);
        if (!text.Contains("</a>", StringComparison.OrdinalIgnoreCase)) return;
        var pieces = Tern.Rendering.Html.HtmlSanitizer.Default.Parse(text);
        for (var i = 0; i + 1 < pieces.Count; i++)
        {
            var a = pieces[i];
            if (a.Tag != "a" || a.Kind != Tern.Rendering.Html.HtmlPieceKind.Open || a.GetAttribute("href") is not null ||
                pieces[i + 1] is not { Tag: "a", Kind: Tern.Rendering.Html.HtmlPieceKind.Close } ||
                (a.GetAttribute("id") ?? a.GetAttribute("name")) is not { } id ||
                !document.Anchors.TryGetValue(id, out var source) || source.StartLine != line.LineNumber) continue;
            // Standalone targets occupy the whole source line. Inline targets share a line with prose or other anchors.
            var close = text.IndexOf("</a>", Math.Clamp(source.EndOffset - line.Offset, 0, text.Length), StringComparison.OrdinalIgnoreCase);
            if (close >= 0 && (text.AsSpan(0, Math.Clamp(source.StartOffset - line.Offset, 0, text.Length)).Trim().Length > 0 ||
                text.AsSpan(close + 4).Trim().Length > 0) && (Editor.CaretOffset < source.StartOffset || Editor.CaretOffset > line.Offset + close + 4)) continue;
            if (BrowserReading.IsVisible) BrowserReading.MarkAnchor(id);
            else Preview.MarkAnchor(id);
            return;
        }
    }

    private void HideBrowserReading()
    {
        BrowserReading.Present(null, new PreviewOptions(), null);
        BrowserReading.IsVisible = false;
        Preview.IsVisible = true;
    }

    private int CurrentReadingLine => BrowserReading.IsVisible ? BrowserReading.ReadingLine : Preview.TopSourceLine;

    private void UpdateBrowserAppearance() => BrowserReading.SetAppearance(Preview.FontSize, _shell.Settings.PreviewFontFamily,
        Preview.UseFullWidth ? null : Preview.ReadingWidth, ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark);

    private void ShowBrowserReading(PreviewDocument document, PreviewOptions options)
    {
        if (document.BrowserMarkup is not { } markup) { HideBrowserReading(); return; }
        if (!BrowserReading.Present(markup, options, Preview.RemoteImageLoader)) { HideBrowserReading(); return; }
        BrowserReading.IsVisible = true;
        RefreshReadingRenderer();
    }

    private void RefreshReadingRenderer() =>
        Preview.IsVisible = IsOverlayOpen || !BrowserReading.IsVisible || !BrowserReading.IsReady;

    private void OnBrowserLayoutClick(object? sender, RoutedEventArgs e)
    {
        RetryBrowserLayout.IsVisible = BrowserReading.HasFailed && BrowserLayoutCheck.IsChecked == true;
        RebuildPreview();
    }

    private void OnRetryBrowserLayoutClick(object? sender, RoutedEventArgs e)
    {
        BrowserReading.Retry();
        RetryBrowserLayout.IsVisible = false;
        ReadingOptionsButton.Focus();
        RebuildPreview();
    }
}
