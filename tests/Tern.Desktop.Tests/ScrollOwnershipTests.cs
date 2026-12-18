using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Tern.Desktop.Tests;

public sealed class ScrollOwnershipTests
{
    [AvaloniaFact]
    public void Quick_picker_results_are_one_virtualized_vertical_scroll_owner_inside_fixed_chrome()
    {
        using var f = new DesktopFixture();
        f.Window.ShowPalette();
        Pump(f);
        var picker = f.Window.Picker!;
        Assert.Single(picker.GetVisualDescendants().OfType<ComboBox>()).SelectedItem = "All commands";
        Pump(f);
        var results = picker.Results;

        Assert.Empty(results.GetVisualAncestors().TakeWhile(ancestor => !ReferenceEquals(ancestor, picker)).OfType<ScrollViewer>());
        var owner = Assert.Single(results.GetVisualDescendants().OfType<ScrollViewer>());
        Assert.NotEqual(ScrollBarVisibility.Disabled, owner.VerticalScrollBarVisibility);
        Assert.True(results.Items.Count > 50);
        Assert.InRange(results.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, results.Items.Count - 1);
        Assert.True(picker.Input.IsVisible && picker.Input.Bounds.Height > 0);
    }

    [AvaloniaTheory]
    [InlineData(900, false)]
    [InlineData(520, true)]
    public void Library_tree_keeps_a_single_bounded_vertical_owner_and_the_sidebar_scrolls_only_chrome_on_short_windows(double height, bool short_)
    {
        using var f = new DesktopFixture();
        f.Window.MinHeight = 0;
        f.Window.Height = height;
        Pump(f);
        Assert.Equal(short_, f.Window.IsShortScreen);
        var sidebar = f.Window.FindControl<ScrollViewer>("SidebarScroll")!;
        var content = f.Window.FindControl<Control>("LibraryContent")!;
        Assert.Equal(short_ ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled, sidebar.VerticalScrollBarVisibility);
        Assert.Equal(short_, double.IsFinite(content.MaxHeight));
        var tree = f.Window.FindControl<TreeView>("FileTree")!;
        tree.ApplyTemplate();
        Assert.Single(tree.GetVisualDescendants().OfType<ScrollViewer>());
        Assert.Single(tree.GetVisualAncestors().TakeWhile(ancestor => !ReferenceEquals(ancestor, f.Window.Sidebar)).OfType<ScrollViewer>());
    }

    private static void Pump(DesktopFixture f)
    {
        for (var i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); f.Window.UpdateLayout(); }
    }
}
