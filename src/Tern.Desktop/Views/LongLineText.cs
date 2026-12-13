using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Tern.Desktop.Editing;

namespace Tern.Desktop.Views;

internal static class LongLineText
{
    private static bool HasLongLine(string? value)
    {
        var text = (value ?? string.Empty).AsSpan();
        while (text.Length > AvaloniaDocumentBuffer.MaximumWrappedLineLength)
        {
            var newline = text[..(AvaloniaDocumentBuffer.MaximumWrappedLineLength + 1)].IndexOfAny('\r', '\n');
            if (newline < 0) return true;
            text = text[(newline + 1)..];
        }
        return false;
    }

    public static bool Configure(ProseBox box)
    {
        var longLine = HasLongLine(box.Text);
        box.Editor.WordWrap = !longLine;
        box.Editor.HorizontalScrollBarVisibility = longLine ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        return longLine;
    }

    public static bool Configure(TextBox box)
    {
        var longLine = HasLongLine(box.Text);
        box.TextWrapping = longLine ? TextWrapping.NoWrap : TextWrapping.Wrap;
        ScrollViewer.SetHorizontalScrollBarVisibility(box, longLine ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
        return longLine;
    }
}
