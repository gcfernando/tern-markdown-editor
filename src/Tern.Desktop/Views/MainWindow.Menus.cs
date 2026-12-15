using Avalonia.Controls;
using Avalonia.Interactivity;
using Tern.App.Commands;
using Tern.App.Settings;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private void RefreshMenuState()
    {
        if (ApplicationMenu is null) return;
        foreach (var item in ApplicationMenu.Items.OfType<MenuItem>().SelectMany(MenuDescendants))
        {
            bool? state = item.Tag switch
            {
                CommandIds.ViewSource => _shell.ViewMode == ViewMode.Source,
                CommandIds.ViewSplit => _shell.ViewMode == ViewMode.Split,
                CommandIds.ViewReading => _shell.ViewMode == ViewMode.Reading,
                CommandIds.ToggleSidebar => Sidebar.IsVisible,
                CommandIds.ToggleRightPanel => RightPanel.IsVisible,
                CommandIds.ToggleReference => ReferencePane.IsVisible,
                CommandIds.ToggleFocus => _focusMode,
                "System" => _shell.Settings.Theme == ThemeChoice.System,
                "Paper" => _shell.Settings.Theme == ThemeChoice.Paper,
                "Midnight" => _shell.Settings.Theme == ThemeChoice.Midnight,
                "Graphite" => _shell.Settings.Theme == ThemeChoice.Graphite,
                "Harbor" => _shell.Settings.Theme == ThemeChoice.Harbor,
                "Linen" => _shell.Settings.Theme == ThemeChoice.Linen,
                "Mist" => _shell.Settings.Theme == ThemeChoice.Mist,
                "WindowsLight" => _shell.Settings.Theme == ThemeChoice.WindowsLight,
                "WindowsDark" => _shell.Settings.Theme == ThemeChoice.WindowsDark,
                "OfficeWhite" => _shell.Settings.Theme == ThemeChoice.OfficeWhite,
                "OfficeColorful" => _shell.Settings.Theme == ThemeChoice.OfficeColorful,
                "OfficeDarkGray" => _shell.Settings.Theme == ThemeChoice.OfficeDarkGray,
                "Sepia" => _shell.Settings.Theme == ThemeChoice.Sepia,
                "Nord" => _shell.Settings.Theme == ThemeChoice.Nord,
                _ => null
            };
            if (state is { } check) item.IsChecked = check;
        }
    }

    private static IEnumerable<MenuItem> MenuDescendants(MenuItem root)
    {
        yield return root;
        foreach (var child in root.Items.OfType<MenuItem>().SelectMany(MenuDescendants)) yield return child;
    }

    private async void OnThemeMenuClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string value } || !Enum.TryParse<ThemeChoice>(value, out var theme)) return;
        e.Handled = true;
        _shell.Settings.Theme = theme;
        ApplyTheme();
        RebuildPreview();
        await _shell.SaveSettingsAsync();
    }

    private void OnOpenRecentSubmenuOpened(object? sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(e.Source, OpenRecentMenu)) RefreshRecentMenu();
    }

    private void OnRecentMoreClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (OwnedWindows.OfType<RecentFilesWindow>().FirstOrDefault() is { } existing)
        {
            existing.Activate();
            return;
        }

        var files = _shell.Recent.Files;
        if (files.Count > 0) new RecentFilesWindow(files,
            (path, workspace, ct) => ProbeRecentReference(path, workspace, verifyReadable: true, ct),
            path => OpenDocumentPathAsync(path)).Show(this);
    }

    private void RefreshRecentMenu()
    {
        RecentMoreMenuItem.IsEnabled = _shell.Recent.HasFiles;
        DiscardedDraftsMenuItem.IsEnabled = _shell.HasRecentlyDiscarded && !_shell.IsBusy;
    }
}
