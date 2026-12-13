using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace Tern.Desktop.Themes;

// The Fluent check box template pins its box to the top of the row, so the label sits lower than the box.
internal static class CheckBoxLabelAlignment
{
    private static bool registered;

    public static void Register()
    {
        if (registered) return;
        registered = true;
        TemplatedControl.TemplateAppliedEvent.AddClassHandler<CheckBox>((box, e) =>
        {
            if (e.NameScope.Find<Border>("NormalRectangle")?.Parent is Grid markHost)
            {
                markHost.VerticalAlignment = VerticalAlignment.Center;
                markHost.Height = double.NaN;
            }
        });
    }
}
