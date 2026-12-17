using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.Interactivity;
using Tern.Desktop.Services;
using Tern.Desktop.ViewModels;
using Avalonia.VisualTree;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed class Oct28PreviewTests
{
    [AvaloniaFact]
    public async Task Capture_url_choices_and_actual_tab_context_for_user_review()
    {
        using var fixture = new DesktopFixture();
        fixture.Shell.Settings.Theme = Tern.App.Settings.ThemeChoice.Midnight;
        fixture.Window.ApplyTheme();
        var folder = Path.Combine(Screenshots.Folder, "oct28-preview");
        Directory.CreateDirectory(folder);
        var subfolder = Directory.CreateDirectory(Path.Combine(fixture.Docs, "folder-test", "archive"));
        await File.WriteAllTextAsync(Path.Combine(subfolder.FullName, "notes.md"), "# Notes", TestContext.Current.CancellationToken);
        Assert.True(await fixture.Shell.OpenFolderAsync(subfolder.Parent!.FullName));
        await fixture.Window.ShowNavAsync("Files");
        Assert.Single(fixture.Window.FileTree.Items.OfType<TreeRow>()).IsExpanded = true;
        Settle(fixture.Window);
        var folderRow = fixture.Window.FileTree.GetVisualDescendants().OfType<Grid>()
            .Single(grid => grid.DataContext is TreeRow row && row.FullPath == subfolder.FullName && grid.ContextMenu is not null);
        folderRow.BringIntoView();
        Settle(fixture.Window);
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Settle(fixture.Window);
        RightClick(folderRow, document: false);
        Capture(TopLevel.GetTopLevel(folderRow.ContextMenu!)!, Path.Combine(folder, "folder-context-menu.png"));
        folderRow.ContextMenu!.Close();
        var url = new OpenUrlWindow();
        try
        {
            url.Show(fixture.Window);
            Settle(url);
            Capture(url, Path.Combine(folder, "url-open-or-download.png"));
        }
        finally { url.Close(); }
        var path = await fixture.WriteAsync("local-notes.md", "# Local notes\r\n\r\nA local file for review.\r\n");
        await fixture.Shell.OpenFileAsync(path);
        var tab = fixture.Shell.ActiveTab!;
        await fixture.Window.OpenUrlDocumentAsync(new MarkdownUrlDocument(new Uri("https://example.com/online-guide.md"), "online-guide.md", "# Online guide\n"));
        for (var index = 1; index <= 9; index++)
            fixture.Shell.NewDocument().Session.SetDraftName($"Draft {index:00}");
        fixture.Window.FindControl<ListBox>("TabStrip")!.SelectedItem = tab;
        Settle(fixture.Window);
        await Task.Delay(150, TestContext.Current.CancellationToken); Settle(fixture.Window);
        Capture(fixture.Window, Path.Combine(folder, "tab-navigation.png"));
        var panel = Assert.Single(fixture.Window.FindControl<ListBox>("TabStrip")!.GetVisualDescendants().OfType<StackPanel>(),
            p => ReferenceEquals(p.DataContext, tab) && p.ContextMenu is not null);
        RightClick(panel);
        Settle(fixture.Window);
        await Task.Delay(150, TestContext.Current.CancellationToken); Settle(fixture.Window);
        var popup = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(panel.ContextMenu!));
        Capture(popup, Path.Combine(folder, "tab-context-menu.png"));
        panel.ContextMenu!.Close();
        var rowPanel = Assert.Single(fixture.Window.FindControl<ListBox>("SideList")!.GetVisualDescendants().OfType<Grid>(),
            grid => grid.DataContext is SideRow row && row.Path == path && grid.ContextMenu is not null);
        RightClick(rowPanel);
        await Task.Delay(150, TestContext.Current.CancellationToken); Settle(fixture.Window);
        Capture(Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(rowPanel.ContextMenu!)), Path.Combine(folder, "library-context-menu.png"));
        rowPanel.ContextMenu!.Close();

        var onlineRow = fixture.Window.SideList.GetVisualDescendants().OfType<Grid>()
            .First(grid => grid.DataContext is SideRow { IsOnline: true } && grid.ContextMenu is not null);
        onlineRow.BringIntoView();
        Settle(fixture.Window);
        RightClick(onlineRow);
        Capture(TopLevel.GetTopLevel(onlineRow.ContextMenu!)!, Path.Combine(folder, "online-context-menu.png"));
        onlineRow.ContextMenu!.Close();

        void RightClick(Control target, bool document = true)
        {
            var point = target.TranslatePoint(document ? new Point(8, target.Bounds.Height / 2) : new Point(35, 15), fixture.Window)!.Value;
            fixture.Window.MouseMove(point);
            fixture.Window.MouseDown(point, Avalonia.Input.MouseButton.Right);
            fixture.Window.MouseUp(point, Avalonia.Input.MouseButton.Right);
            Settle(fixture.Window);
            Assert.True(target.ContextMenu!.IsOpen, $"Menu did not open at {point} for {target.DataContext}; hit {fixture.Window.InputHitTest(point)}, hit row {((fixture.Window.InputHitTest(point) as Control)?.DataContext as TreeRow)?.FullPath}, target {(target.DataContext as TreeRow)?.FullPath}");
            var actions = target.ContextMenu.Items.OfType<MenuItem>().Where(item => item.IsVisible).ToArray();
            if (document) Assert.Equal(14, actions.Length);
            Assert.All(actions, item => Assert.NotNull(item.Icon));
            var host = TopLevel.GetTopLevel(target.ContextMenu)!;
            foreach (var item in actions)
            {
                var origin = item.TranslatePoint(default, host)!.Value;
                Assert.InRange(origin.Y, -1, host.Bounds.Height - item.Bounds.Height + 1);
                Assert.InRange(origin.X, -1, host.Bounds.Width - item.Bounds.Width + 1);
            }
            Assert.DoesNotContain(target.ContextMenu.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>(), bar => bar.IsEffectivelyVisible);
        }

        var add = fixture.Window.FindControl<Button>("WorkspaceAddButton")!;
        var flyout = Assert.IsType<MenuFlyout>(add.Flyout);
        flyout.ShowAt(add);
        await Task.Delay(150, TestContext.Current.CancellationToken); Settle(fixture.Window);
        Capture(Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(flyout.Items.OfType<MenuItem>().First())), Path.Combine(folder, "create-document-menu.png"));
        flyout.Hide();
        var duplicate = new PromptWindow("Already open", "“local-notes.md” is already open. Replace that tab or open another tab?",
            ["Replace existing tab", "Open in new tab", "Cancel"], 2, 2);
        try
        {
            duplicate.Show(fixture.Window);
            await Task.Delay(150, TestContext.Current.CancellationToken); Settle(duplicate);
            Capture(duplicate, Path.Combine(folder, "duplicate-open-choices.png"));
        }
        finally { duplicate.Close(); }
        fixture.Window.FindControl<Button>("StatusLineEnding")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(fixture.Window);
        await Task.Delay(150, TestContext.Current.CancellationToken); Settle(fixture.Window);
        Capture(fixture.Window, Path.Combine(folder, "line-ending-picker.png"));
        fixture.Window.FindControl<Button>("StatusEncoding")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(fixture.Window);
        await Task.Delay(150, TestContext.Current.CancellationToken); Settle(fixture.Window);
        Capture(fixture.Window, Path.Combine(folder, "encoding-picker.png"));
        var rename = new FileNameWindow(false, "Rename local-notes.md", true, "existing.md",
            validateName: _ => "A file named existing.md already exists. Choose a different name.");
        try
        {
            rename.Show(fixture.Window); Settle(rename);
            Assert.Single(rename.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, "Rename"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(rename);
            await Task.Delay(150, TestContext.Current.CancellationToken); Settle(rename);
            Capture(rename, Path.Combine(folder, "rename-collision.png"));
        }
        finally { rename.Close(); }


    }

    private static void Settle(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }

    private static void Capture(TopLevel topLevel, string path)
    {
        using var bitmap = topLevel.CaptureRenderedFrame();
        Assert.NotNull(bitmap);
        using var stream = File.Create(path);
        bitmap.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }
}
