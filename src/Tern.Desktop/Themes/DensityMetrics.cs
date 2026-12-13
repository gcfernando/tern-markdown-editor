namespace Tern.Desktop.Themes;

/// <summary>
/// The one set of control sizes and spacing , in pixels at 100% scale on a 4 px grid.
/// <see cref="ThemeMetrics"/> multiplies every value by the interface scale and publishes it as Tern.Size.*,
/// Tern.Pad.* and Tern.Gap.* resources. Text sizes and line heights are not part of density.
/// </summary>
internal sealed record DensityMetrics(
    double Button, double ButtonMinWidth, double ButtonSidePadding, double IconButton, double Input, double CheckRow,
    double Row, double Row2, double TreeIndent, double MenuItem, double Tab, double Toolbar, double StatusBar, double TitleBar,
    double PanelPadding, double DialogPadding, double CardPadding, double PopupOuter, double PopupItem,
    double ControlGap, double SectionGap, double SplitterDrag, double MinTarget)
{
    public const double SplitterLine = 1;
    public const double FocusWidth = 2;
    public const double FocusOffset = 2;
    public const double TooltipMaxWidth = 320;
    public const double FormWidth = 640;
    public const double WizardWidth = 720;
    public const double SettingsPageWidth = 760;

    public static readonly DensityMetrics Cozy = new(40, 104, 20, 40, 40, 40, 36, 60, 20, 40, 44, 52, 36, 44, 16, 28, 16, 6, 14, 14, 24, 12, 36);

    /// <summary>Extra width that wide layouts need before they switch to their narrow form, so the roomy controls never clip.</summary>
    public const double BreakpointFactor = 1.1;
}
