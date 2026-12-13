using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Tern.Desktop.Tests;

public sealed class FindOptionsPopupTests
{
    [AvaloniaFact]
    public async Task Compact_search_options_use_a_popup_without_horizontal_scrolling()
    {
        using var f = new DesktopFixture();
        f.Window.Width = 900;
        f.Shell.NewDocument("Find this note");
        f.Window.ShowFindBar(false);
        await f.Window.SearchAsync("note");
        f.Window.FindOptionsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 6; i++) { f.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        var presenter = Assert.Single(f.Window.FindOptionsPanel.GetVisualAncestors().OfType<FlyoutPresenter>());
        Assert.Contains("tern-popup", presenter.Classes);
        Assert.True(f.Window.CaseToggle.IsEffectivelyVisible);
        Assert.True(f.Window.WordToggle.IsEffectivelyVisible);
        Assert.True(f.Window.RegexToggle.IsEffectivelyVisible);
        Assert.DoesNotContain(presenter.GetVisualDescendants().OfType<ScrollBar>(), b => b.Orientation == Orientation.Horizontal && b.IsEffectivelyVisible);
        foreach (var scroll in presenter.GetVisualDescendants().OfType<ScrollViewer>().Where(s => s.IsEffectivelyVisible))
            Assert.True(scroll.Extent.Width <= scroll.Viewport.Width + 1, $"Horizontal overflow: {scroll.Name}");
    }
}
