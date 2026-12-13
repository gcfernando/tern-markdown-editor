using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Tern.Desktop.Tests;

public sealed class CheckBoxAlignmentTests
{
    [AvaloniaTheory]
    [InlineData("Synchronize scrolling")]
    [InlineData("A much longer check box label that has to stay level with its box")]
    public void Check_box_and_its_label_share_one_vertical_centre(string label)
    {
        using var fixture = new DesktopFixture();
        var box = new CheckBox { Content = label, IsChecked = true };
        var window = new Window { Width = 900, Height = 200, Content = new StackPanel { Children = { box } } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        try
        {
            var square = Assert.Single(box.GetVisualDescendants().OfType<Border>(), b => b.Name == "NormalRectangle");
            var text = Assert.Single(box.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == label);
            var squareCentre = Avalonia.VisualExtensions.TranslatePoint(square, new Avalonia.Point(0, square.Bounds.Height / 2), box)!.Value.Y;
            var textCentre = Avalonia.VisualExtensions.TranslatePoint(text, new Avalonia.Point(0, text.Bounds.Height / 2), box)!.Value.Y;
            Assert.True(Math.Abs(squareCentre - textCentre) <= 1.5, $"box centre {squareCentre:F1} vs text centre {textCentre:F1}");
        }
        finally { window.Close(); }
    }
}
