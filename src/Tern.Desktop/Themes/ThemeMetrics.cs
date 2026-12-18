using Avalonia;
using Avalonia.Controls;
using Tern.App.Settings;

namespace Tern.Desktop.Themes;

internal static class ThemeMetrics
{
    public static void Apply(Application application, double requestedScale)
    {
        var scale = Math.Clamp(double.IsFinite(requestedScale) ? requestedScale : 1, AppSettings.MinimumUiScale, 2.5);
        var resources = application.Resources;
        foreach (var (name, size) in new[] { ("Caption", 12), ("Body", 14), ("Lead", 16), ("Section", 18), ("Title", 22) })
            resources["Tern.FontSize." + name] = size * scale;
        resources["Tern.LineHeight.Caption"] = 18 * scale;
        resources["Tern.LineHeight.Body"] = 21 * scale;
        resources["Tern.LineHeight.Lead"] = 24 * scale;
        foreach (var (name, radius) in new[] { ("Control", 6), ("Card", 8), ("Popup", 12) })
            resources["Tern.Radius." + name] = new CornerRadius(radius);
        resources["Tern.Radius.Tab"] = new CornerRadius(6, 6, 0, 0);
        resources["Tern.Inset.TabGap"] = new Thickness(0, 0, 4, 0);
        foreach (var space in new[] { 0, 4, 8, 12, 16, 24 })
        {
            resources["Tern.Space." + space] = (double)space;
            resources["Tern.Inset." + space] = new Thickness(space);
        }
        resources["Tern.UiFontSize"] = resources["Tern.FontSize.Body"];
        resources["Tern.SmallFontSize"] = resources["Tern.FontSize.Caption"];
        resources["Tern.TitleFontSize"] = resources["Tern.FontSize.Title"];
        resources["Tern.SectionFontSize"] = resources["Tern.FontSize.Section"];
        ApplyDensity(resources, scale);
    }

    /// <summary>Scale for width breakpoints: the interface scale (at least 1) widened so Cozy never clips content.</summary>
    internal static double LayoutScale(AppSettings settings) => Math.Max(1, settings.UiScale) * DensityMetrics.BreakpointFactor;

    /// <summary>Whole pixels at the given interface scale.</summary>
    internal static double Px(double value, double scale) => Math.Round(value * scale, MidpointRounding.AwayFromZero);

    private static void ApplyDensity(IResourceDictionary resources, double scale)
    {
        var d = DensityMetrics.Cozy;
        double P(double v) => Px(v, scale);
        void Size(string name, double value) => resources["Tern.Size." + name] = P(value);
        Size("Button", d.Button);
        Size("ButtonMinWidth", d.ButtonMinWidth);
        Size("IconButton", d.IconButton);
        Size("Input", d.Input);
        Size("CheckRow", d.CheckRow);
        Size("Row", d.Row);
        Size("Row2", d.Row2);
        Size("TreeIndent", d.TreeIndent);
        Size("MenuItem", d.MenuItem);
        Size("MenuIcon", 16);
        Size("Tab", d.Tab);
        Size("Toolbar", d.Toolbar);
        Size("StatusBar", d.StatusBar);
        Size("TitleBar", d.TitleBar);
        Size("MinTarget", d.MinTarget);
        Size("SplitterLine", DensityMetrics.SplitterLine);
        Size("SplitterDrag", d.SplitterDrag);
        Size("FocusWidth", DensityMetrics.FocusWidth);
        Size("FocusOffset", DensityMetrics.FocusOffset);
        Size("TooltipMaxWidth", DensityMetrics.TooltipMaxWidth);
        Size("FormWidth", DensityMetrics.FormWidth);
        Size("WizardWidth", DensityMetrics.WizardWidth);
        Size("SettingsPageWidth", DensityMetrics.SettingsPageWidth);
        // Menu rows follow the body line height: 36 at 100%.
        const int menuLine = 24;
        resources["Tern.MenuItemHeight"] = menuLine * scale + 12;

        resources["Tern.Pad.Button"] = new Thickness(P(d.ButtonSidePadding), P(5));
        resources["Tern.Pad.Panel"] = new Thickness(P(d.PanelPadding));
        resources["Tern.Pad.Dialog"] = new Thickness(P(d.DialogPadding));
        resources["Tern.Pad.Card"] = new Thickness(P(d.CardPadding));
        resources["Tern.Pad.PopupOuter"] = new Thickness(P(d.PopupOuter));
        resources["Tern.Pad.Item"] = new Thickness(P(d.PopupItem), P(6));
        resources["Tern.Pad.Tab"] = new Thickness(P(16), P(5));
        resources["Tern.Pad.Tooltip"] = new Thickness(P(8), P(6));
        resources["Tern.Gap.Control"] = P(d.ControlGap);
        resources["Tern.Gap.Section"] = P(d.SectionGap);
        resources["Tern.Gap.ControlRight"] = new Thickness(0, 0, P(d.ControlGap), 0);
        resources["Tern.Gap.ControlBottom"] = new Thickness(0, 0, 0, P(d.ControlGap));
        resources["Tern.Gap.SectionBottom"] = new Thickness(0, 0, 0, P(d.SectionGap));

        // Fluent's own sizing resources, so standard controls match.
        resources["ButtonPadding"] = resources["Tern.Pad.Button"];
        var inputPad = P((d.Input - 20) / 2);
        resources["TextControlThemePadding"] = new Thickness(P(12), inputPad, P(12), inputPad);
        resources["TextControlThemeMinHeight"] = P(d.Input);
        resources["ListBoxItemPadding"] = resources["Tern.Pad.Item"];
        resources["MenuFlyoutItemThemePadding"] = resources["Tern.Pad.Item"];
        // Appendix C: 8 DIP dropdown corners, 4 DIP inset and a thin border for menus and flyouts.
        resources["OverlayCornerRadius"] = resources["Tern.Radius.Card"];
        resources["MenuFlyoutPresenterThemePadding"] = new Thickness(4);
        resources["MenuFlyoutPresenterBorderThickness"] = new Thickness(1);
        resources["TreeViewItemIndent"] = P(d.TreeIndent);
        resources["TreeViewItemMinHeight"] = P(d.Row);
        resources["TabItemMinHeight"] = P(d.Tab);
    }
}
