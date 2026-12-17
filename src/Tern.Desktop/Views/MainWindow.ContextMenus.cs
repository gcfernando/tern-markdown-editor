using Avalonia;
using Avalonia.Input.Platform;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Tern.App.Documents;
using Tern.Desktop.ViewModels;
using Tern.Filesystem;
using Tern.Workspaces;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private int _documentContextGeneration;

    private async Task<Tern.App.Documents.DocumentTab?> FindContextTabAsync(object? context)
    {
        try
        {
            return context switch
            {
                Tern.App.Documents.DocumentTab tab => _shell.Tabs.Contains(tab) ? tab : null,
                Tern.Desktop.ViewModels.SideRow { OpenTab: { } open } when _shell.Tabs.Contains(open) => open,
                SideRow { Path: { } path } row => await _shell.FindOpenSourceAsync(path, row.IsOnline),
                Tern.Desktop.ViewModels.TreeRow { IsDirectory: false } row => await _shell.FindOpenTabAsync(row.FullPath),
                _ => null
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            if (!_windowClosed) _shell.SetStatus("Tern could not check the open document. Save your work, then try again: " + _shell.PlainProblem(ex), Tern.App.Shell.StatusSeverity.Error);
            return null;
        }
    }

    private void ConfigureContextMenus()
    {
        this.FindControl<Grid>("LibraryContent")!.ContextMenu = CreateBackgroundMenu();
        SideList.ContextMenu = CreateBackgroundMenu();
        FileTree.ContextMenu = CreateBackgroundMenu();
        TabStrip.ContextMenu = CreateBackgroundMenu();
        SideList.AddHandler(ContextRequestedEvent, OnDocumentContainerContext, RoutingStrategies.Tunnel);
        FileTree.AddHandler(ContextRequestedEvent, OnDocumentContainerContext, RoutingStrategies.Tunnel);
        TabStrip.AddHandler(ContextRequestedEvent, OnDocumentContainerContext, RoutingStrategies.Tunnel);
    }

    private ContextMenu CreateBackgroundMenu()
    {
        var menu = new ContextMenu();
        foreach (var command in new[] { "file.new", "file.open", "file.openUrl", "tab.closeAll" })
        {
            var item = new MenuItem { Tag = command };
            RefreshMenuCommand(item);
            item.Click += OnMenuCommandClick;
            menu.Items.Add(item);
        }
        return menu;
    }

    private void OnDocumentContainerContext(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is not Control source) return;
        Control? container = source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>();
        container ??= source as TreeViewItem ?? source.FindAncestorOfType<TreeViewItem>();
        if (container is null) return;
        // Expanded TreeViewItems also contain their children's templates. Only the
        // clicked item's visible header may supply its context menu, including when
        // the click lands in that item's surrounding padding.
        var content = container.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(control => control.ContextMenu is not null
                && control.IsEffectivelyVisible
                && ReferenceEquals(control.GetVisualAncestors()
                    .FirstOrDefault(ancestor => ancestor is ListBoxItem or TreeViewItem), container));
        if (content?.ContextMenu is not { } menu) return;
        EnsureLibraryEntryMenu(menu);
        PrepareFileMenu(menu, container.DataContext);
        menu.Open(content);
        e.Handled = true;
    }

    private void OnFileMenuOpening(object? sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu && !menu.Classes.Contains("document-actions"))
            PrepareFileMenu(menu, menu.PlacementTarget?.DataContext ?? menu.DataContext);
    }

    private async void PrepareFileMenu(ContextMenu menu, object? context)
    {
        if (context is TreeRow { IsDirectory: true })
        {
            EnsureLibraryEntryMenu(menu);
            menu.Classes.Set("document-actions", true);
            foreach (var item in menu.Items.OfType<MenuItem>())
                if (item.Icon is null) item.Icon = MenuIcon(item, FolderActionIcon(item.Header as string));
            menu.Closed += RestoreFolderStyle;
            return;
        }
        if (context is not (DocumentTab or TreeRow { IsDirectory: false } or SideRow { IsWorkspace: false, IsGroup: false })
            || context is SideRow && _nav is not ("Files" or "Recent")) return;
        var generation = ++_documentContextGeneration;
        var tab = context as DocumentTab ?? (context as SideRow)?.OpenTab;
        var path = LibraryPathOf(context);
        var local = path is not null && File.Exists(path) && context is not TreeRow { IsOnlineOnly: true }
            && context is not SideRow { CanReviewGit: false };
        var online = context is SideRow { IsOnline: true } || tab?.SourceUrl is not null && path is null;
        // Measure the full menu against the monitor in logical pixels before the popup lays out.
        var screen = Screens.ScreenFromVisual(menu.PlacementTarget ?? (Avalonia.Visual)this);
        var availableHeight = (screen is null ? Bounds.Height : screen.WorkingArea.Height / screen.Scaling) - 16;
        menu.Classes.Add("document-actions");
        menu.ItemsPanel = new FuncTemplate<Panel?>(() => availableHeight >= 14 * 28 + 4 * 5 + 14 ? new StackPanel() : new WrapPanel
        {
            Orientation = Avalonia.Layout.Orientation.Vertical,
            MaxHeight = Math.Max(1, availableHeight - 10)
        });
        var originalItems = menu.Items.Cast<object>().ToArray();
        menu.Items.Clear();
        void Restore(object? _, RoutedEventArgs args)
        {
            menu.Closed -= Restore;
            menu.Classes.Remove("document-actions");
            menu.ClearValue(ItemsControl.ItemsPanelProperty);
            menu.Items.Clear();
            foreach (var original in originalItems) menu.Items.Add(original);
        }
        menu.Closed += Restore;
        MenuItem Add(string label, string tag, string glyph, bool enabled, EventHandler<RoutedEventArgs> click)
        {
            var item = new MenuItem { Header = label, Tag = tag, DataContext = context, IsEnabled = enabled };
            item.Icon = MenuIcon(item, glyph);
            if (_shell.Registry.TryGet(tag, out _)) item.InputGesture = DesktopGesture(_shell.Registry.GetGesture(tag));
            item.Click += click;
            menu.Items.Add(item);
            return item;
        }
        Add("Open", "open", "\uE8E5", true, async (_, _) =>
        {
            if (await FindContextTabAsync(context) is { } open) _shell.SelectTab(open, Tern.App.Shell.TabActivationReason.User);
            else if (online && context is SideRow { Path: { } url }) await OpenStoredUrlAsync(url);
            else if (path is not null) await OpenDocumentPathAsync(path);
        });
        Add("Rename…", "tab.rename", "\uE8AC", !online && (local || tab?.CanRename == true), async (sender, args) =>
        {
            if (await FindContextTabAsync(context) is { } open) await RenameDocumentFromContextAsync(open);
            else OnLibraryRenameClick(sender, args);
        });
        Add("Move to…", "move", "\uE8DE", local, OnLibraryMoveClick);
        Add("Duplicate", "duplicate", "\uE8C8", local, OnLibraryDuplicateClick);
        Add("Save Portable Copy…", "download", "\uE896", online, (sender,args) =>
        {
            if (context is DocumentTab { SourceUrl: { } url }) OnLibraryDownloadClick(new MenuItem { DataContext = new SideRow("", "", url, 0, IsOnline: true) }, args);
            else OnLibraryDownloadClick(sender,args);
        });
        menu.Items.Add(new Separator());
        Add("Copy Path", "tab.copyPath", "\uE71B", path is not null, async (_, _) =>
        { if (path is not null && Clipboard is { } clipboard) await clipboard.SetTextAsync(path); });
        Add("Reveal in File Explorer", "tab.reveal", "\uE838", local, OnLibraryRevealClick);
        menu.Items.Add(new Separator());
        var git = Add("Git History and Changes…", "git", "\uE81C", false, OnLibraryGitHistoryClick);
        menu.Items.Add(new Separator());
        var close = Add("Close Tab", "tab.close", "\uE8BB", false, OnDocumentContextClick);
        var right = Add("Close Tabs to the Right", "tab.closeRight", "\uE72A", false, OnDocumentContextClick);
        var others = Add("Close Other Tabs", "tab.closeOthers", "\uE8A9", false, OnDocumentContextClick);
        Add("Close All Documents", "tab.closeAll", "\uE8B1", _shell.Tabs.Count > 0, OnDocumentContextClick);
        menu.Items.Add(new Separator());
        Add("Close and Forget", "forget", "\uE894",
            (online || path is not null && _shell.WorkspaceForPath(path) is null), async (_, _) =>
            { if ((path ?? (context as SideRow)?.Path ?? tab?.SourceUrl) is { } reference) await _shell.CloseLibraryReferenceAsync(reference, online); });
        var recycle = Add("Move to Recycle Bin…", "recycle", "\uE74D", local, OnLibraryDeleteClick);
        recycle[!MenuItem.ForegroundProperty] = this.GetResourceObservable("Tern.Danger").ToBinding();
        var found = tab ?? await FindContextTabAsync(context);
        if (generation != _documentContextGeneration || _windowClosed) return;
        int index = found is null ? -1 : _shell.Tabs.IndexOf(found);
        close.IsEnabled = index >= 0;
        right.IsEnabled = index >= 0 && index < _shell.Tabs.Count - 1;
        others.IsEnabled = index >= 0 && _shell.Tabs.Count > 1;
        var state = await GitMenuStateAsync(context);
        if (generation != _documentContextGeneration || _windowClosed) return;
        git.IsEnabled = state.Enabled;
        ToolTip.SetShowOnDisabled(git, true);
        ToolTip.SetTip(git, state.Tip);
    }

    private static void RestoreFolderStyle(object? sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        menu.Closed -= RestoreFolderStyle;
        menu.Classes.Remove("document-actions");
    }

    private static TextBlock MenuIcon(MenuItem item, string glyph)
    {
        var icon = new TextBlock
        {
            FontFamily = new Avalonia.Media.FontFamily("Segoe MDL2 Assets"),
            FontSize = 14, Text = glyph, Width = 18, TextAlignment = Avalonia.Media.TextAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        icon[!TextBlock.ForegroundProperty] = item.GetObservable(MenuItem.ForegroundProperty).ToBinding();
        return icon;
    }

    private static string FolderActionIcon(string? label) => label switch
    {
        "Create File…" => "\uE8A5",
        "Create Workspace…" or "Make Folder a Workspace…" => "\uE80A",
        "Create Folder…" => "\uE8F4",
        "Rename Folder…" => "\uE8AC",
        "Move Folder to…" => "\uE8DE",
        "Duplicate Folder" => "\uE8C8",
        "Close Folder Documents" or "Close Workspace" => "\uE8BB",
        "Collapse Folder" => "\uE70E",
        _ => "\uE838"
    };

    internal async Task<(bool Enabled, string Tip)> GitMenuStateAsync(object? context)
    {
        if (context is SideRow { IsOnline: true } or TreeRow { IsOnlineOnly: true } or DocumentTab { FilePath: null, SourceUrl: not null })
            return (false, "This file is online-only. Make it available locally first.");
        if (context is SideRow { IsMissing: true }) return (false, "This file is missing from disk.");
        if (LibraryPathOf(context) is not { } path || Path.GetDirectoryName(path) is not { } directory)
            return (false, "Save this file first. Git history needs a saved file.");
        if (context is SideRow { CanReviewGit: false }) return (false, "This file is unavailable.");
        return await GitAwareness.IsRepositoryFolderAsync(directory, _gitCancellation.Token)
            ? (true, "View changes and earlier versions of this file.")
            : (false, "Git could not find a repository for this file.");
    }

    private void EnsureLibraryEntryMenu(ContextMenu menu)
    {
        if (!Equals(menu.Tag, "library-entry") || menu.Items.Count > 0) return;
        if (FileTree.Resources["LibraryEntryMenuTemplate"] is not IDataTemplate template
            || template.Build(menu.DataContext) is not ContextMenu source)
            throw new InvalidOperationException("The Library entry menu template is missing.");
        var items = source.Items.Cast<object>().ToArray();
        source.Items.Clear();
        foreach (var item in items) menu.Items.Add(item);
    }

    private void OnTreeRowCloseClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: Tern.Desktop.ViewModels.TreeRow row }) return;
        if (row.IsWorkspace) OnTreeWorkspaceCloseClick(sender, e);
        else if (row.IsDirectory) OnFolderCloseClick(sender, e);
        else OnTreeCloseClick(sender, e);
    }
}
