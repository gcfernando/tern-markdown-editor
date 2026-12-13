using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tern.Desktop.Themes;

namespace Tern.Desktop.Views;

/// <summary>Shared look for the Git windows: a guidance tip, a coloured status bar, small chips and author avatars.</summary>
internal static class GitUi
{
    public enum Tone { Ok, Info, Warning, Error }

    public static void Paint(Control control, AvaloniaProperty property, string key) =>
        control[!property] = control.GetResourceObservable(key).ToBinding();

    public static Border Tip(string text)
    {
        var bar = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8), Child = GuideParts.Body("💡 " + text) };
        Paint(bar, Border.BackgroundProperty, ThemeManager.InfoBackground);
        Paint(bar, Border.BorderBrushProperty, ThemeManager.Border);
        return bar;
    }

    /// <summary>A status bar whose text is the supplied block, so screen readers and tests keep finding the same element.</summary>
    public static Border StatusBar(TextBlock text)
    {
        text.TextWrapping = TextWrapping.Wrap;
        var bar = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8), Child = text };
        Tint(bar, Tone.Info);
        return bar;
    }

    public static void Tint(Border bar, Tone tone)
    {
        var (background, line) = tone switch
        {
            Tone.Ok => (ThemeManager.SuccessBackground, ThemeManager.Success),
            Tone.Warning => (ThemeManager.WarningBackground, ThemeManager.Warning),
            Tone.Error => (ThemeManager.ErrorBackground, ThemeManager.Danger),
            _ => (ThemeManager.InfoBackground, ThemeManager.Info),
        };
        Paint(bar, Border.BackgroundProperty, background);
        Paint(bar, Border.BorderBrushProperty, line);
    }

    public static Border Chip(string text, string background, string foreground)
    {
        var label = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeight.SemiBold };
        Paint(label, TextBlock.ForegroundProperty, foreground);
        var chip = new Border { Child = label, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2), VerticalAlignment = VerticalAlignment.Center };
        Paint(chip, Border.BackgroundProperty, background);
        return chip;
    }

    public static Control Avatar(string author)
    {
        var words = (author ?? "").Split([' ', '.', '-', '_', '@'], StringSplitOptions.RemoveEmptyEntries);
        var initials = words.Length == 0 ? "?" : string.Concat(words.Take(2).Select(word => char.ToUpperInvariant(word[0])));
        var text = new TextBlock { Text = initials, FontSize = 10, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Paint(text, TextBlock.ForegroundProperty, ThemeManager.Text);
        var circle = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Child = text };
        Paint(circle, Border.BackgroundProperty, ThemeManager.AccentSoft);
        return circle;
    }

    public static string When(DateTimeOffset moment)
    {
        var local = moment.ToLocalTime();
        var age = DateTimeOffset.Now - local;
        if (age < TimeSpan.FromMinutes(1)) return "just now";
        if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes} min ago";
        if (age < TimeSpan.FromHours(24)) return $"{(int)age.TotalHours} hour{((int)age.TotalHours == 1 ? "" : "s")} ago";
        if (local.Date == DateTimeOffset.Now.Date.AddDays(-1)) return "Yesterday, " + local.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture);
        if (age < TimeSpan.FromDays(7)) return $"{(int)age.TotalDays} days ago";
        return local.ToString("d MMM yyyy", System.Globalization.CultureInfo.CurrentCulture);
    }

    public static Control Stats(int added, int removed)
    {
        var plus = new TextBlock { Text = "+" + added.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), FontSize = 12, FontWeight = FontWeight.SemiBold };
        var minus = new TextBlock { Text = "−" + removed.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), FontSize = 12, FontWeight = FontWeight.SemiBold };
        Paint(plus, TextBlock.ForegroundProperty, ThemeManager.GitAdded);
        Paint(minus, TextBlock.ForegroundProperty, ThemeManager.GitDeleted);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { plus, minus } };
    }
}
