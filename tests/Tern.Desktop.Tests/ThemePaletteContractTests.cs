using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Tern.App.Settings;
using Tern.Desktop.Themes;
using Xunit;

namespace Tern.Desktop.Tests;

/// <summary>Every theme, both variants it can resolve to, must define the full token set with WCAG 2.2 contrast.</summary>
public sealed class ThemePaletteContractTests
{
    public static TheoryData<ThemeChoice, bool> Palettes()
    {
        var data = new TheoryData<ThemeChoice, bool>();
        foreach (var theme in Enum.GetValues<ThemeChoice>())
        {
            var variant = ThemeManager.VariantFor(theme);
            if (variant != ThemeVariant.Dark) data.Add(theme, false);
            if (variant != ThemeVariant.Light) data.Add(theme, true);
        }
        return data;
    }

    private static readonly string[] TextKeys =
    [
        ThemeManager.Text, ThemeManager.Muted, ThemeManager.Accent, ThemeManager.Success, ThemeManager.Danger,
        ThemeManager.Warning, ThemeManager.Info, ThemeManager.SyntaxHeading, ThemeManager.SyntaxEmphasis, ThemeManager.SyntaxCode,
        ThemeManager.SyntaxLink, ThemeManager.SyntaxQuote, ThemeManager.SyntaxMarker, ThemeManager.SyntaxMeta,
    ];

    private static readonly string[] RequiredKeys =
    [
        ThemeManager.Bg, ThemeManager.Panel, ThemeManager.Surface, ThemeManager.Border, ThemeManager.ControlBorder,
        ThemeManager.Text, ThemeManager.Muted, ThemeManager.TextDisabled, ThemeManager.Accent, ThemeManager.AccentSoft,
        ThemeManager.OnAccent, ThemeManager.Hover, ThemeManager.Pressed, ThemeManager.Selection, ThemeManager.Focus,
        ThemeManager.Danger, ThemeManager.OnDanger, ThemeManager.Warning, ThemeManager.Success, ThemeManager.Info,
        ThemeManager.InfoBackground, ThemeManager.ErrorBackground, ThemeManager.WarningBackground, ThemeManager.SuccessBackground,
        ThemeManager.LineHighlight, ThemeManager.Scrim, ThemeManager.CanvasBackground, ThemeManager.GitAdded,
        ThemeManager.GitModified, ThemeManager.GitDeleted, ThemeManager.DiffAddedBackground, ThemeManager.DiffDeletedBackground,
        ThemeManager.DiffChangedBackground, ThemeManager.SyntaxHeading, ThemeManager.SyntaxEmphasis, ThemeManager.SyntaxCode,
        ThemeManager.SyntaxLink, ThemeManager.SyntaxQuote, ThemeManager.SyntaxMarker, ThemeManager.SyntaxMeta,
        ThemeManager.FindMatch, ThemeManager.FindMatchForeground,
        "TextAreaSelectionBrush", "ToolTipBackground", "ToolTipForeground", "ToolTipBorderBrush",
        "TextControlSelectionHighlightColor", "SystemAccentColor",
    ];

    private static Color ColorOf(ResourceDictionary palette, string key)
    {
        Assert.True(palette.TryGetValue(key, out var value), $"Token {key} is not defined.");
        return value switch
        {
            ISolidColorBrush brush => brush.Color,
            Color color => color,
            _ => throw new Xunit.Sdk.XunitException($"Token {key} is {value?.GetType().Name ?? "null"}, expected a colour or solid brush."),
        };
    }

    [AvaloniaTheory]
    [MemberData(nameof(Palettes))]
    public void Every_required_token_is_defined(ThemeChoice theme, bool dark)
    {
        var palette = ThemeManager.PaletteFor(theme, dark);
        foreach (var key in RequiredKeys) _ = ColorOf(palette, key);
    }

    [AvaloniaTheory]
    [MemberData(nameof(Palettes))]
    public void Text_tokens_reach_4_5_on_every_surface(ThemeChoice theme, bool dark)
    {
        var palette = ThemeManager.PaletteFor(theme, dark);
        var failures = new List<string>();
        foreach (var key in TextKeys)
        {
            foreach (var surface in new[] { ThemeManager.Bg, ThemeManager.Panel, ThemeManager.Surface })
            {
                var ratio = ThemeManager.Contrast(ColorOf(palette, key), ColorOf(palette, surface));
                if (ratio < 4.5) failures.Add($"{key} on {surface} = {ratio:0.00}");
            }
        }
        foreach (var key in new[] { ThemeManager.Text, ThemeManager.Muted, ThemeManager.Accent })
        {
            var ratio = ThemeManager.Contrast(ColorOf(palette, key), ColorOf(palette, ThemeManager.Hover));
            if (ratio < 4.5) failures.Add($"{key} on hover = {ratio:0.00}");
        }
        Assert.True(failures.Count == 0, $"{theme}/{(dark ? "dark" : "light")}: " + string.Join("; ", failures));
    }

    [AvaloniaTheory]
    [MemberData(nameof(Palettes))]
    public void Paired_foregrounds_and_selection_stay_readable(ThemeChoice theme, bool dark)
    {
        var palette = ThemeManager.PaletteFor(theme, dark);
        var failures = new List<string>();
        void Check(string fore, string back, double min)
        {
            var ratio = ThemeManager.Contrast(ColorOf(palette, fore), ColorOf(palette, back));
            if (ratio < min) failures.Add($"{fore} on {back} = {ratio:0.00} (< {min})");
        }
        Check(ThemeManager.OnAccent, ThemeManager.Accent, 4.5);
        Check(ThemeManager.OnDanger, ThemeManager.Danger, 4.5);
        Check(ThemeManager.Text, ThemeManager.Selection, 4.5);
        Check(ThemeManager.Text, ThemeManager.AccentSoft, 4.5);
        Check(ThemeManager.Text, ThemeManager.Pressed, 4.5);
        Check("ToolTipForeground", "ToolTipBackground", 4.5);
        Check(ThemeManager.FindMatchForeground, ThemeManager.FindMatch, 4.5);
        Check(ThemeManager.TextDisabled, ThemeManager.Surface, 2.0);
        foreach (var surface in new[] { ThemeManager.Bg, ThemeManager.Panel, ThemeManager.Surface, ThemeManager.Hover })
        {
            Check(ThemeManager.ControlBorder, surface, 3.0);
            Check(ThemeManager.Focus, surface == ThemeManager.Hover ? ThemeManager.Bg : surface, 3.0);
        }
        Assert.True(failures.Count == 0, $"{theme}/{(dark ? "dark" : "light")}: " + string.Join("; ", failures));
    }

    [AvaloniaTheory]
    [MemberData(nameof(Palettes))]
    public void Hover_and_pressed_states_differ_from_the_resting_surface(ThemeChoice theme, bool dark)
    {
        var palette = ThemeManager.PaletteFor(theme, dark);
        var hover = ColorOf(palette, ThemeManager.Hover);
        foreach (var surface in new[] { ThemeManager.Bg, ThemeManager.Panel, ThemeManager.Surface })
            Assert.NotEqual(ColorOf(palette, surface), hover);
        Assert.NotEqual(hover, ColorOf(palette, ThemeManager.Pressed));
        Assert.NotEqual(ColorOf(palette, ThemeManager.Surface), ColorOf(palette, ThemeManager.Selection));
    }

    [AvaloniaFact]
    public void Light_and_dark_themes_have_the_matching_background_luminance()
    {
        foreach (var theme in Enum.GetValues<ThemeChoice>())
        {
            var variant = ThemeManager.VariantFor(theme);
            if (variant == ThemeVariant.Default) continue;
            var bg = ColorOf(ThemeManager.PaletteFor(theme, variant == ThemeVariant.Dark), ThemeManager.Bg);
            var luminance = bg.R * .2126 + bg.G * .7152 + bg.B * .0722;
            Assert.True(variant == ThemeVariant.Dark ? luminance < 110 : luminance > 150, $"{theme} background {bg} does not match {variant}.");
        }
    }
}
