using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.Themes.Fluent;
using Tern.App.Settings;
using Tern.PreviewView;

namespace Tern.Desktop.Themes;

/// <summary>Builds the Midnight and Paper resource dictionaries (app chrome, syntax colours and the preview keys) and applies the chosen one.</summary>
public static class ThemeManager
{
    public const string Bg = "Tern.Bg";
    public const string Panel = "Tern.Panel";
    public const string Surface = "Tern.Surface";
    public const string Border = "Tern.Border";
    public const string ControlBorder = "Tern.ControlBorder";
    public const string Success = "Tern.Success";
    public const string Info = "Tern.Info";
    public const string InfoBackground = "Tern.InfoBackground";
    public const string ErrorBackground = "Tern.ErrorBackground";
    public const string WarningBackground = "Tern.WarningBackground";
    public const string SuccessBackground = "Tern.SuccessBackground";
    public const string Text = "Tern.Text";
    public const string Muted = "Tern.Muted";
    public const string Accent = "Tern.Accent";
    public const string AccentSoft = "Tern.AccentSoft";
    public const string OnAccent = "Tern.OnAccent";
    public const string Hover = "Tern.Hover";
    public const string Danger = "Tern.Danger";
    public const string OnDanger = "Tern.OnDanger";
    public const string Warning = "Tern.Warning";
    public const string Selection = "Tern.Selection";
    public const string Focus = "Tern.Focus";
    public const string TextDisabled = "Tern.TextDisabled";
    public const string Pressed = "Tern.Pressed";
    public const string LineHighlight = "Tern.LineHighlight";
    public const string Scrim = "Tern.Scrim";
    public const string Shadow = "Tern.Shadow";
    public const string CanvasBackground = "Tern.CanvasBackground";
    public const string FindMatch = PreviewKeys.FindMatch;
    public const string FindMatchOther = PreviewKeys.FindMatchOther;
    public const string FindMatchOutline = PreviewKeys.FindMatchOutline;
    public const string FindMatchOtherOutline = PreviewKeys.FindMatchOtherOutline;
    public const string FindMatchForeground = PreviewKeys.FindMatchForeground;
    public const string GitAdded = "Tern.GitAdded";
    public const string GitModified = "Tern.GitModified";
    public const string GitDeleted = "Tern.GitDeleted";
    public const string DiffAddedBackground = "Tern.DiffAddedBackground";
    public const string DiffDeletedBackground = "Tern.DiffDeletedBackground";
    public const string DiffChangedBackground = "Tern.DiffChangedBackground";
    public const string SyntaxHeading = "Tern.Syntax.Heading";
    public const string SyntaxEmphasis = "Tern.Syntax.Emphasis";
    public const string SyntaxCode = "Tern.Syntax.Code";
    public const string SyntaxLink = "Tern.Syntax.Link";
    public const string SyntaxQuote = "Tern.Syntax.Quote";
    public const string SyntaxMarker = "Tern.Syntax.Marker";
    public const string SyntaxMeta = "Tern.Syntax.Meta";

    private static ResourceDictionary? _applied;
    private static Application? _application;
    private static IPlatformSettings? _platform;
    private static ThemeChoice _choice;
    internal static Func<Application, SystemContrastPalette?> ContrastPaletteProvider { get; set; } = application =>
        OperatingSystem.IsWindows() && application.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High
            ? WindowsContrastColors.Read() : null;

    /// <summary>The variant a theme setting resolves to; System defers to the operating system.</summary>
    public static ThemeVariant VariantFor(ThemeChoice theme) => theme switch
    {
        ThemeChoice.Midnight or ThemeChoice.Graphite or ThemeChoice.Harbor or ThemeChoice.WindowsDark
            or ThemeChoice.OfficeDarkGray or ThemeChoice.Nord => ThemeVariant.Dark,
        ThemeChoice.Paper or ThemeChoice.Linen or ThemeChoice.Mist or ThemeChoice.WindowsLight or ThemeChoice.OfficeWhite
            or ThemeChoice.OfficeColorful or ThemeChoice.Sepia => ThemeVariant.Light,
        _ => ThemeVariant.Default,
    };

    private static ResourceDictionary LightPalette(ThemeChoice theme) => theme switch
    {
        ThemeChoice.Linen => Linen(),
        ThemeChoice.Mist => Mist(),
        ThemeChoice.WindowsLight => WindowsLight(),
        ThemeChoice.OfficeWhite => OfficeWhite(),
        ThemeChoice.OfficeColorful => OfficeColorful(),
        ThemeChoice.Sepia => Sepia(),
        ThemeChoice.System => WindowsLight(SystemAccent()),
        _ => Paper(),
    };

    private static ResourceDictionary DarkPalette(ThemeChoice theme) => theme switch
    {
        ThemeChoice.Graphite => Graphite(),
        ThemeChoice.Harbor => Harbor(),
        ThemeChoice.WindowsDark => WindowsDark(),
        ThemeChoice.OfficeDarkGray => OfficeDarkGray(),
        ThemeChoice.Nord => Nord(),
        ThemeChoice.System => WindowsDark(SystemAccent()),
        _ => Midnight(),
    };

    /// <summary>The resolved token dictionary one theme uses for a Light or Dark variant.</summary>
    internal static ResourceDictionary PaletteFor(ThemeChoice theme, bool dark) => dark ? DarkPalette(theme) : LightPalette(theme);

    private static Color? SystemAccent() => _application?.PlatformSettings?.GetColorValues().AccentColor1 is { A: 255 } accent
        && accent != Colors.Black ? accent : null;

    public static void Apply(Application application, ThemeChoice theme)
    {
        _application = application;
        _choice = theme;
        if (!ReferenceEquals(_platform, application.PlatformSettings))
        {
            if (_platform is not null) _platform.ColorValuesChanged -= OnSystemColorsChanged;
            _platform = application.PlatformSettings;
            if (_platform is not null) _platform.ColorValuesChanged += OnSystemColorsChanged;
        }
        var contrast = ContrastPaletteProvider(application);
        application.RequestedThemeVariant = contrast is null ? VariantFor(theme)
            : contrast.Background.R * .2126 + contrast.Background.G * .7152 + contrast.Background.B * .0722 < 128
                ? ThemeVariant.Dark : ThemeVariant.Light;
        var light = contrast is null ? LightPalette(theme) : HighContrast(contrast);
        var dark = contrast is null ? DarkPalette(theme) : HighContrast(contrast);
        var dictionary = new ResourceDictionary();
        dictionary.ThemeDictionaries[ThemeVariant.Light] = light;
        dictionary.ThemeDictionaries[ThemeVariant.Dark] = dark;
        // Fluent's own base colors (SystemBase*, SystemChrome*, SystemList*) come from its palette, so each variant gets this theme's.
        if (application.Styles.OfType<FluentTheme>().FirstOrDefault() is { } fluent)
        {
            fluent.Palettes[ThemeVariant.Light] = FluentPalette(light);
            fluent.Palettes[ThemeVariant.Dark] = FluentPalette(dark);
        }

        if (_applied is not null)
        {
            application.Resources.MergedDictionaries.Remove(_applied);
        }

        application.Resources.MergedDictionaries.Add(dictionary);
        _applied = dictionary;
    }

    private static void OnSystemColorsChanged(object? sender, PlatformColorValues values) =>
        Dispatcher.UIThread.Post(() => { if (_application is { } application) Apply(application, _choice); });

    internal static ResourceDictionary HighContrast(SystemContrastPalette palette)
    {
        var resources = Paper();
        foreach (var key in resources.Keys.ToArray())
            if (resources[key] is IBrush) resources[key] = new SolidColorBrush(palette.Text);
        void Set(Color color, params string[] keys)
        {
            foreach (var key in keys) resources[key] = new SolidColorBrush(color);
        }
        Set(palette.Background, Bg, Panel, Surface, Hover, CanvasBackground, AccentSoft, LineHighlight, "ComboBoxBackgroundUnfocused",
            ErrorBackground, WarningBackground, SuccessBackground, InfoBackground, DiffAddedBackground, DiffDeletedBackground, DiffChangedBackground,
            PreviewKeys.Background, PreviewKeys.CodeBackground,
            PreviewKeys.TableHeaderBackground, PreviewKeys.Mark);
        Set(palette.Border, Border, ControlBorder, PreviewKeys.Border, PreviewKeys.QuoteBar);
        Set(palette.Highlight, Accent, PreviewKeys.Accent, PreviewKeys.FocusBackground, PreviewKeys.Selection,
            FindMatch, FindMatchOther, FindMatchOutline);
        Set(palette.Text, FindMatchOtherOutline);
        Set(palette.HighlightText, OnAccent, PreviewKeys.FocusForeground, FindMatchForeground);
        Set(palette.Background, OnDanger, PreviewKeys.WarningForeground, Scrim);
        Set(palette.Link, SyntaxLink, PreviewKeys.Link, PreviewKeys.MarkLink);
        Set(palette.Background, "SystemControlFocusVisualSecondaryBrush", "ToolTipBackground", Pressed);
        Set(palette.Highlight, "SystemControlFocusVisualPrimaryBrush", Selection, Focus, "TextAreaSelectionBrush");
        resources["TextControlSelectionHighlightColor"] = palette.Highlight;
        Set(palette.Border, "ToolTipBorderBrush");
        resources[Shadow] = new BoxShadows();
        resources["SystemAccentColor"] = palette.Highlight;
        for (var step = 1; step <= 3; step++)
        {
            resources["SystemAccentColorDark" + step] = palette.Highlight;
            resources["SystemAccentColorLight" + step] = palette.Highlight;
        }
        return resources;
    }

    public static ResourceDictionary Midnight() => Build(
        PreviewTheme.Midnight(), dark: true,
        tones: new("#8CC4F5", "#1B2E40", "#7DD99A", "#1D3527", "#382C1B", "#3A2024"),
        bg: "#131719", panel: "#191F23", surface: "#1C2226", border: "#30393F", text: "#E9EDF0", muted: "#A3ADB5",
        accent: "#6BC8B8", accentSoft: "#243C3A", onAccent: "#102A28", hover: "#283137", danger: "#FF9C94", warning: "#FBBF24",
        line: "#1A2B35", heading: "#5EEAD4", emphasis: "#F0ABFC", code: "#FCA5A5", link: "#60A5FA", quote: "#94A3B8", marker: "#94A3B8", meta: "#A78BFA");

    public static ResourceDictionary Paper() => Build(
        PreviewTheme.Paper(), dark: false,
        tones: new("#175A9E", "#E3EFFB", "#1B6B37", "#DDF1E3", "#FEF3C7", "#FEE2E2"),
        bg: "#F4F5F7", panel: "#EDEFF2", surface: "#FFFFFF", border: "#DCE0E6", text: "#21252B", muted: "#5D6670",
        accent: "#156E66", accentSoft: "#DCEBE7", onAccent: "#FFFFFF", hover: "#E2E6EB", danger: "#B91C1C", warning: "#7F4F00",
        line: "#F1F5F9", heading: "#0F6E66", emphasis: "#862CD6", code: "#B91C1C", link: "#1D4ED8", quote: "#475569", marker: "#475569", meta: "#6D28D9");

    public static ResourceDictionary Graphite() => Build(
        Reading(PreviewTheme.Midnight(), "#1A1B1E", "#ECECEE", "#B0B3B8", "#9CC2FA", "#8AB4F8", "#232427", "#3A3C41", "#8AB4F8"), dark: true,
        tones: new("#9CC8F7", "#232F3D", "#8BD9A5", "#22332A", "#362E1D", "#3B2628"),
        bg: "#18191B", panel: "#1E1F22", surface: "#232427", border: "#3A3C41", text: "#ECECEE", muted: "#B0B3B8",
        accent: "#8AB4F8", accentSoft: "#2B3648", onAccent: "#10203A", hover: "#303236", danger: "#FF9B94", warning: "#F5C451",
        line: "#26282C", heading: "#9CC2FA", emphasis: "#E5B3F5", code: "#F5A9A0", link: "#8AB4F8", quote: "#B0B3B8", marker: "#B0B3B8", meta: "#C4B5FD");

    public static ResourceDictionary Harbor() => Build(
        Reading(PreviewTheme.Midnight(), "#101D31", "#E8EEF7", "#B3C0D2", "#7FDCEF", "#93C5FD", "#182A44", "#2F4667", "#6FD3E8"), dark: true,
        tones: new("#9CCFFD", "#1A3352", "#86E3B4", "#163A38", "#3A3426", "#432A36"),
        bg: "#0F1B2D", panel: "#14233A", surface: "#182A44", border: "#2F4667", text: "#E8EEF7", muted: "#B3C0D2",
        accent: "#6FD3E8", accentSoft: "#1F4254", onAccent: "#0B2530", hover: "#233A5A", danger: "#FFA7A0", warning: "#FBCB5C",
        line: "#1A3050", heading: "#7FDCEF", emphasis: "#F2B8E6", code: "#FFB4A2", link: "#93C5FD", quote: "#B3C0D2", marker: "#B3C0D2", meta: "#C7B8FF");

    public static ResourceDictionary Linen() => Build(
        Reading(PreviewTheme.Paper(), "#FFFCF6", "#2B2620", "#5F5648", "#7A3F0E", "#1F4F9C", "#FBF7EE", "#DDD4C3", "#8A4B14"), dark: false,
        tones: new("#1F4F8F", "#E6EBF2", "#35652A", "#E5EED8", "#F7E7C6", "#F8E1DA"),
        bg: "#F8F4EC", panel: "#F3EEE4", surface: "#FFFCF6", border: "#DDD4C3", text: "#2B2620", muted: "#5F5648",
        accent: "#8A4B14", accentSoft: "#F0E2D0", onAccent: "#FFFFFF", hover: "#E9E2D5", danger: "#A61B1B", warning: "#7A4A00",
        line: "#F6F0E4", heading: "#7A3F0E", emphasis: "#7B2D8B", code: "#A32A1E", link: "#1F4F9C", quote: "#5A5245", marker: "#5A5245", meta: "#5E3A9E");

    public static ResourceDictionary Mist() => Build(
        Reading(PreviewTheme.Paper(), "#FFFFFF", "#1C2733", "#4C5B6B", "#1A5496", "#1A4FBF", "#F5F8FB", "#CFD9E3", "#1F5FA8"), dark: false,
        tones: new("#1A5496", "#DCE9F7", "#14693F", "#DAF0E4", "#FBEFD2", "#FBE3E5"),
        bg: "#F2F6FA", panel: "#E9EFF5", surface: "#FFFFFF", border: "#CFD9E3", text: "#1C2733", muted: "#4C5B6B",
        accent: "#1F5FA8", accentSoft: "#D9E7F5", onAccent: "#FFFFFF", hover: "#DCE5EE", danger: "#A81C1C", warning: "#7C4700",
        line: "#EEF3F8", heading: "#1A5496", emphasis: "#7A2BBF", code: "#A8261C", link: "#1A4FBF", quote: "#475666", marker: "#475666", meta: "#5B34B5");

    public static ResourceDictionary WindowsLight(Color? system = null)
    {
        var accent = system is { } s ? Hex(EnsureContrast(s, 4.5, true, C("#F3F3F3"), C("#F9F9F9"), C("#FFFFFF"), C("#E8E8E8"))) : "#005FB8";
        return Build(
            Reading(PreviewTheme.Paper(), "#FFFFFF", "#1A1A1A", "#5D5D5D", "#005A9E", "#0F5CC0", "#F5F5F5", "#E0E0E0", accent), dark: false,
            tones: new("#005FB8", "#E5F1FB", "#0F6B2C", "#DFF6DD", "#FFF4CE", "#FDE7E9"),
            bg: "#F3F3F3", panel: "#F9F9F9", surface: "#FFFFFF", border: "#E0E0E0", text: "#1A1A1A", muted: "#5D5D5D",
            accent: accent, accentSoft: Hex(Mix(C(accent), C("#FFFFFF"), .85)), onAccent: "#FFFFFF", hover: "#E8E8E8", danger: "#B52517", warning: "#7A4F00",
            line: "#F0F6FC", heading: "#005A9E", emphasis: "#7A2CB5", code: "#B42318", link: "#0F5CC0", quote: "#4F4F4F", marker: "#4F4F4F", meta: "#6B2FA0");
    }

    public static ResourceDictionary WindowsDark(Color? system = null)
    {
        var accent = system is { } s ? Hex(EnsureContrast(s, 4.5, false, C("#202020"), C("#272727"), C("#2B2B2B"), C("#333333"))) : "#60CDFF";
        var onAccent = Contrast(C(accent), Colors.White) >= Contrast(C(accent), C("#0B0B0B")) ? "#FFFFFF" : "#0B0B0B";
        return Build(
            Reading(PreviewTheme.Midnight(), "#202020", "#F2F2F2", "#C5C5C5", "#60CDFF", "#7CC4FF", "#2B2B2B", "#3D3D3D", accent), dark: true,
            tones: new("#8DD3FF", "#1D3446", "#80DA74", "#1E3A24", "#433519", "#442726"),
            bg: "#202020", panel: "#272727", surface: "#2B2B2B", border: "#3D3D3D", text: "#FFFFFF", muted: "#C5C5C5",
            accent: accent, accentSoft: Hex(Mix(C(accent), C("#202020"), .72)), onAccent: onAccent, hover: "#353535", danger: "#FFB1B9", warning: "#FFC83D",
            line: "#2A2E33", heading: "#60CDFF", emphasis: "#E0A8FF", code: "#FF9A8F", link: "#7CC4FF", quote: "#C5C5C5", marker: "#C5C5C5", meta: "#C3A9FF");
    }

    public static ResourceDictionary OfficeWhite() => Build(
        Reading(PreviewTheme.Paper(), "#FFFFFF", "#262626", "#595959", "#0B5CAD", "#0F5CC0", "#F5F5F5", "#E1E1E1", "#0F6CBD"), dark: false,
        tones: new("#0F5CA8", "#E6F0FA", "#0D6E39", "#E1F3E8", "#FFF4CE", "#FCE8E6"),
        bg: "#FFFFFF", panel: "#F7F7F7", surface: "#FFFFFF", border: "#E1E1E1", text: "#262626", muted: "#595959",
        accent: "#0F6CBD", accentSoft: "#DCEBF8", onAccent: "#FFFFFF", hover: "#EDEDED", danger: "#A4262C", warning: "#7A4F00",
        line: "#F3F8FD", heading: "#0B5CAD", emphasis: "#7A2CB5", code: "#A4262C", link: "#0F5CC0", quote: "#4F4F4F", marker: "#4F4F4F", meta: "#6B2FA0");

    public static ResourceDictionary OfficeColorful() => Build(
        Reading(PreviewTheme.Paper(), "#FFFFFF", "#1B2A41", "#3F5470", "#2B579A", "#1F55B5", "#F2F6FC", "#B9CCE4", "#2B579A"), dark: false,
        tones: new("#2B579A", "#DCE8F7", "#1E6B3A", "#DDF1E4", "#FFF1C9", "#FBE3E1"),
        bg: "#E9F0FA", panel: "#DCE8F7", surface: "#FFFFFF", border: "#B9CCE4", text: "#1B2A41", muted: "#3F5470",
        accent: "#2B579A", accentSoft: "#CFE0F5", onAccent: "#FFFFFF", hover: "#CBDDF2", danger: "#A4262C", warning: "#7A4A00",
        line: "#EEF4FC", heading: "#2B579A", emphasis: "#7A2CB5", code: "#A4262C", link: "#1F55B5", quote: "#3F5470", marker: "#3F5470", meta: "#6B2FA0");

    public static ResourceDictionary OfficeDarkGray() => Build(
        Reading(PreviewTheme.Midnight(), "#2B2B2B", "#F2F2F2", "#D0D0D0", "#8DC4F7", "#8DC4F7", "#333333", "#5A5A5A", "#7DB9F5"), dark: true,
        tones: new("#8DC4F7", "#2A3B4D", "#8AD99A", "#2A4030", "#4A3F22", "#4D2D2D"),
        bg: "#3A3A3A", panel: "#333333", surface: "#2B2B2B", border: "#555555", text: "#F2F2F2", muted: "#D0D0D0",
        accent: "#8CC4FA", accentSoft: "#34465A", onAccent: "#0A2540", hover: "#4A4A4A", danger: "#FFA39B", warning: "#F5C858",
        line: "#32363B", heading: "#8DC4F7", emphasis: "#E3B5F5", code: "#FFA8A0", link: "#8DC4F7", quote: "#D0D0D0", marker: "#D0D0D0", meta: "#C8B5F5");

    public static ResourceDictionary Sepia() => Build(
        Reading(PreviewTheme.Paper(), "#F7EEDA", "#3B2F1E", "#5E4E36", "#6B4410", "#1F4F8F", "#EFE4CB", "#CDBE9F", "#4F6B1F"), dark: false,
        tones: new("#1F4F8F", "#E3E8EC", "#315E1E", "#E4EBCF", "#F3E1B0", "#F3DAD0"),
        bg: "#EFE4CB", panel: "#E8DBBE", surface: "#F7EEDA", border: "#CDBE9F", text: "#3B2F1E", muted: "#5E4E36",
        accent: "#46601B", accentSoft: "#DCE3C0", onAccent: "#FFFFFF", hover: "#DFD1B1", danger: "#A32A1E", warning: "#7A4A00",
        line: "#F1E6CE", heading: "#6B4410", emphasis: "#7B2D8B", code: "#A32A1E", link: "#1F4F8F", quote: "#5E4E36", marker: "#5E4E36", meta: "#5E3A9E");

    public static ResourceDictionary Nord() => Build(
        Reading(PreviewTheme.Midnight(), "#2E3440", "#ECEFF4", "#B8C2D2", "#88C0D0", "#8FBCFF", "#3B4252", "#4C566A", "#88C0D0"), dark: true,
        tones: new("#9ACEDD", "#2F4350", "#A3D6A0", "#33463A", "#4A4332", "#4D3239"),
        bg: "#2E3440", panel: "#2B303B", surface: "#3B4252", border: "#4C566A", text: "#ECEFF4", muted: "#B8C2D2",
        accent: "#97CBDA", accentSoft: "#3E5663", onAccent: "#1C2530", hover: "#434C5E", danger: "#FFB1B9", warning: "#EBCB8B",
        line: "#434C5E", heading: "#88C0D0", emphasis: "#D6B0D1", code: "#F0A9A0", link: "#8FBCFF", quote: "#B8C2D2", marker: "#B8C2D2", meta: "#C9A7D4");

    private static Color C(string hex) => Color.Parse(hex);

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    internal static double Contrast(Color a, Color b)
    {
        static double Linear(byte v) => v / 255.0 <= .04045 ? v / 255.0 / 12.92 : Math.Pow((v / 255.0 + .055) / 1.055, 2.4);
        static double Luminance(Color c) => .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
        var (hi, lo) = (Luminance(a), Luminance(b));
        if (hi < lo) (hi, lo) = (lo, hi);
        return (hi + .05) / (lo + .05);
    }

    /// <summary>Moves a color toward black or white until it reaches the contrast ratio against every background.</summary>
    private static Color EnsureContrast(Color color, double minimum, bool towardBlack, params Color[] backgrounds)
    {
        var target = towardBlack ? Colors.Black : Colors.White;
        for (var step = 0; step <= 50; step++)
        {
            var candidate = Mix(color, target, step * .02);
            if (backgrounds.All(background => Contrast(candidate, background) >= minimum)) return candidate;
        }
        return target;
    }

    private static Color TokenColor(ResourceDictionary tokens, string key) => ((ISolidColorBrush)tokens[key]!).Color;

    /// <summary>Maps one theme's semantic tokens onto Fluent's base color palette so templates that read SystemBase*, SystemChrome* and SystemList* match.</summary>
    private static ColorPaletteResources FluentPalette(ResourceDictionary tokens)
    {
        Color T(string key) => TokenColor(tokens, key);
        var (bg, panel, surface, border, text, muted, hover) = (T(Bg), T(Panel), T(Surface), T(Border), T(Text), T(Muted), T(Hover));
        var strong = T(ControlBorder);
        Color Alpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
        return new ColorPaletteResources
        {
            Accent = T(Accent),
            RegionColor = bg,
            AltHigh = surface, AltMediumHigh = Alpha(surface, 0xCC), AltMedium = Alpha(surface, 0x99), AltMediumLow = Alpha(surface, 0x66), AltLow = Alpha(surface, 0x33),
            BaseHigh = text, BaseMediumHigh = Mix(text, bg, .12), BaseMedium = muted, BaseMediumLow = Mix(muted, bg, .35), BaseLow = border,
            ChromeLow = bg, ChromeMedium = panel, ChromeMediumLow = surface, ChromeHigh = strong, ChromeAltLow = Mix(text, bg, .2),
            ChromeDisabledHigh = border, ChromeDisabledLow = Mix(muted, bg, .4), ChromeGray = muted,
            ChromeWhite = Colors.White,
            ListLow = hover, ListMedium = Mix(hover, text, .12),
            ErrorText = T(Danger),
        };
    }

    /// <summary>Applies a theme's reading surface over a base palette whose code colors suit the same light or dark range.</summary>
    private static ResourceDictionary Reading(ResourceDictionary preview, string background, string foreground, string muted,
        string heading, string link, string codeBackground, string border, string accent)
    {
        void Set(string hex, params string[] keys)
        {
            foreach (var key in keys) preview[key] = new SolidColorBrush(Color.Parse(hex));
        }
        Set(background, PreviewKeys.Background);
        Set(foreground, PreviewKeys.Foreground);
        Set(muted, PreviewKeys.Muted);
        Set(heading, PreviewKeys.Heading);
        Set(link, PreviewKeys.Link);
        Set(codeBackground, PreviewKeys.CodeBackground, PreviewKeys.TableHeaderBackground);
        Set(border, PreviewKeys.Border, PreviewKeys.QuoteBar);
        Set(accent, PreviewKeys.Accent, PreviewKeys.FocusBackground);
        return preview;
    }

    /// <summary>Message colors chosen for one theme. Warning and error text colors are the theme's warning and danger values.</summary>
    private sealed record ToneColors(string Info, string InfoBackground, string Success, string SuccessBackground, string WarningBackground, string ErrorBackground);

    private static ResourceDictionary Build(ResourceDictionary preview, bool dark, ToneColors tones, string bg, string panel, string surface, string border, string text,
        string muted, string accent, string accentSoft, string onAccent, string hover, string danger, string warning, string line,
        string heading, string emphasis, string code, string link, string quote, string marker, string meta)
    {
        var dictionary = new ResourceDictionary();
        foreach (var pair in preview)
        {
            dictionary[pair.Key] = pair.Value;
        }
        // Fluent's native thumb keeps its hover/pressed routing; it stays quiet at rest and darkens or brightens on interaction.
        var bgColor = Color.Parse(bg);
        var surfaceColor = Color.Parse(surface);
        var panelColor = Color.Parse(panel);
        var strong = EnsureContrast(Color.Parse(dark ? "#7C8997" : "#707B87"), 3.2, !dark, bgColor, panelColor, surfaceColor, Color.Parse(hover));
        dictionary["ScrollBarThumbBackgroundColor"] = new SolidColorBrush(strong);
        dictionary["ScrollBarPanningThumbBackground"] = new SolidColorBrush(strong);
        dictionary["ScrollBarThumbFillPointerOver"] = preview[PreviewKeys.Muted];
        dictionary["ScrollBarThumbFillPressed"] = preview[PreviewKeys.Foreground];

        void Brush(string key, string hex) => dictionary[key] = new SolidColorBrush(Color.Parse(hex));
        Brush(Bg, bg);
        Brush(Panel, panel);
        Brush(Surface, surface);
        Brush(Border, border);
        dictionary[ControlBorder] = new SolidColorBrush(strong);
        // Selection keeps syntax colors legible: a tint of the accent over the editor surface, never Windows blue.
        var selection = Mix(Color.Parse(accent), surfaceColor, dark ? .68 : .76);
        dictionary[Selection] = new SolidColorBrush(selection);
        dictionary[Focus] = new SolidColorBrush(EnsureContrast(Color.Parse(accent), 3, !dark, bgColor, panelColor, surfaceColor));
        dictionary[TextDisabled] = new SolidColorBrush(Mix(Color.Parse(muted), bgColor, .45));
        dictionary[Pressed] = new SolidColorBrush(Mix(Color.Parse(hover), Color.Parse(text), .12));
        dictionary["TextAreaSelectionBrush"] = dictionary[Selection];
        var accentTint = Color.Parse(accent);
        dictionary[PreviewKeys.Selection] = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x70 : (byte)0x55, accentTint.R, accentTint.G, accentTint.B));
        dictionary["TextControlSelectionHighlightColor"] = selection;
        dictionary["ToolTipBackground"] = dictionary[Surface];
        dictionary["ToolTipForeground"] = new SolidColorBrush(Color.Parse(text));
        dictionary["ToolTipBorderBrush"] = dictionary[ControlBorder];
        Brush(Scrim, dark ? "#99000000" : "#66000000");
        Brush(CanvasBackground, dark ? "#131719" : "#E2E6EB");
        dictionary[Shadow] = new BoxShadows(new BoxShadow
        {
            Blur = 38, OffsetY = 12, Color = Color.Parse(dark ? "#80000000" : "#40000000")
        });
        Brush(Success, tones.Success);
        Brush(GitAdded, dark ? "#32BD42" : "#16832A");
        Brush(GitModified, dark ? "#3DB2FF" : "#006BC2");
        Brush(GitDeleted, dark ? "#FF7C85" : "#C82031");
        Brush(DiffAddedBackground, dark ? "#1D4728" : "#DCF3DE");
        Brush(DiffDeletedBackground, dark ? "#4A222C" : "#FDE3E5");
        Brush(DiffChangedBackground, dark ? "#12304F" : "#D6E9FB");
        Brush(ErrorBackground, tones.ErrorBackground);
        Brush(WarningBackground, tones.WarningBackground);
        Brush(SuccessBackground, tones.SuccessBackground);
        Brush(Info, tones.Info);
        Brush(InfoBackground, tones.InfoBackground);
        Brush(Text, text);
        Brush(Muted, muted);
        Brush(Accent, accent);
        Brush(AccentSoft, accentSoft);
        // Fluent fills a keyboard-focused dropdown with Windows blue in light themes. Each theme supplies its own color.
        Brush("ComboBoxBackgroundUnfocused", accentSoft);
        Brush("ComboBoxBackgroundBorderBrushUnfocused", accent);
        Brush(OnAccent, onAccent);
        Brush(Hover, hover);
        Brush(Danger, danger);
        Brush(OnDanger, dark ? "#191F23" : "#FFFFFF");
        Brush(Warning, warning);
        Brush(LineHighlight, line);
        Brush(SyntaxHeading, heading);
        Brush(SyntaxEmphasis, emphasis);
        Brush(SyntaxCode, code);
        Brush(SyntaxLink, link);
        Brush(SyntaxQuote, quote);
        Brush(SyntaxMarker, marker);
        Brush(SyntaxMeta, meta);
        var accentColor = Color.Parse(accent);
        dictionary["SystemAccentColor"] = accentColor;
        for (var step = 1; step <= 3; step++)
        {
            dictionary["SystemAccentColorDark" + step] = Mix(accentColor, Colors.Black, step * .12);
            dictionary["SystemAccentColorLight" + step] = Mix(accentColor, Colors.White, step * .12);
        }
        return dictionary;
    }

    private static Color Mix(Color from, Color to, double amount) => Color.FromRgb(
        (byte)Math.Round(from.R + (to.R - from.R) * amount),
        (byte)Math.Round(from.G + (to.G - from.G) * amount),
        (byte)Math.Round(from.B + (to.B - from.B) * amount));
}
