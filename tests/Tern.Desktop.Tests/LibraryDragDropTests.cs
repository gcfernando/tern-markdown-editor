using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Shell;
using Tern.Desktop.ViewModels;

namespace Tern.Desktop.Tests;

public sealed class LibraryDragDropTests
{
    [AvaloniaFact]
    public async Task Selected_library_row_is_highlighted_and_unselected_rows_are_not()
    {
        using var f = new DesktopFixture();
        var first = await f.WriteAsync("first.md", "# First\n");
        await f.WriteAsync("second.md", "# Second\n");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        await f.Window.ShowNavAsync("Files");
        Pump(f);
        var section = Assert.Single(f.Window.FileTree.Items.OfType<TreeRow>());
        section.IsExpanded = true;
        Pump(f);
        var picked = Assert.Single(section.Children, item => item.FullPath == first);

        var point = RowGrid(f, picked).TranslatePoint(new Avalonia.Point(35, 15), f.Window)!.Value;
        f.Window.MouseMove(point);
        f.Window.MouseDown(point, Avalonia.Input.MouseButton.Left);
        f.Window.MouseUp(point, Avalonia.Input.MouseButton.Left);
        for (var attempt = 0; attempt < 100 && !ReferenceEquals(f.Window.FileTree.SelectedItem, picked); attempt++)
        { await Task.Delay(10, TestContext.Current.CancellationToken); Pump(f); }
        Pump(f);

        Assert.True(f.Window.TryFindResource("Tern.AccentSoft", f.Window.ActualThemeVariant, out var resource));
        var accent = Assert.IsAssignableFrom<ISolidColorBrush>(resource);
        foreach (var row in section.Children)
        {
            var grid = RowGrid(f, row);
            var selected = ReferenceEquals(row, picked);
            var owner = grid.FindAncestorOfType<TreeViewItem>()!;
            Assert.True(selected == owner.IsSelected, $"row={row.FullPath} owner.IsSelected={owner.IsSelected} tree.Selected={(f.Window.FileTree.SelectedItem as TreeRow)?.FullPath} ownerData={(owner.DataContext as TreeRow)?.FullPath}");
            Assert.True(selected == grid.Classes.Contains("picked"), $"classes [{string.Join(",", grid.Classes)}] selected={owner.IsSelected} item={row.FullPath}");
            var actual = grid.Background as ISolidColorBrush;
            Assert.True(selected == (actual is not null && actual.Color == accent.Color), $"selected={selected} bg={actual?.Color} accent={accent.Color} hover={grid.IsPointerOver}");
        }
    }

    [AvaloniaFact]
    public async Task Dropping_a_large_folder_returns_to_the_ui_immediately_and_moves_everything()
    {
        using var f = new DesktopFixture();
        for (var i = 0; i < 300; i++) await f.WriteAsync($"big\\n{i:D3}.md", $"# Note {i}\n");
        Directory.CreateDirectory(Path.Combine(f.Docs, "dest"));
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        await f.Window.ShowNavAsync("Files");
        Pump(f);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var drop = f.Window.DropLibraryItemAsync(Path.Combine(f.Docs, "big"), Path.Combine(f.Docs, "dest"), LibraryDropEffect.Move);
        var blocked = watch.ElapsedMilliseconds;

        Assert.True(blocked < 250, $"The drop handler held the UI thread for {blocked} ms.");
        for (var attempt = 0; attempt < 600 && !drop.IsCompleted; attempt++) { await Task.Delay(20, TestContext.Current.CancellationToken); Dispatcher.UIThread.RunJobs(); }
        Assert.True(drop.IsCompleted);
        Assert.True(await drop);
        Assert.Equal(300, Directory.GetFiles(Path.Combine(f.Docs, "dest", "big")).Length);
    }

    private static Grid RowGrid(DesktopFixture f, TreeRow row)
    {
        var container = Assert.Single(f.Window.FileTree.GetVisualDescendants().OfType<TreeViewItem>(), item => ReferenceEquals(item.DataContext, row));
        return Assert.Single(container.GetVisualDescendants().OfType<Grid>(), item => item.ContextMenu is not null && item.FindAncestorOfType<TreeViewItem>() == container);
    }

    private static void Pump(DesktopFixture f)
    { Dispatcher.UIThread.RunJobs(); f.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
}
