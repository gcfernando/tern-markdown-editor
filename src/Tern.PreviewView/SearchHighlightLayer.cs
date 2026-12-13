using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Tern.PreviewView;

/// <summary>Draws find results without changing selectable text, links, or syntax-coloured runs.</summary>
internal sealed class SearchHighlightLayer(PreviewView owner) : Control
{
    public override void Render(DrawingContext context)
    {
        if (owner.SearchMatches.Count == 0) return;
        var fill = PreviewTheme.Resolve(this, PreviewKeys.FindMatch);
        var otherFill = PreviewTheme.Resolve(this, PreviewKeys.FindMatchOther);
        var outline = new Pen(PreviewTheme.Resolve(this, PreviewKeys.FindMatchOutline), 2);
        var otherOutline = new Pen(PreviewTheme.Resolve(this, PreviewKeys.FindMatchOtherOutline), 2);
        foreach (var text in owner.GetVisualDescendants().OfType<RichTextBlock>())
        {
            if (!text.IsEffectivelyVisible || text.TranslatePoint(default, this) is not { } origin) continue;
            var clip = new Rect(Bounds.Size);
            foreach (var scroller in text.GetVisualAncestors().OfType<ScrollViewer>())
                if (scroller.TranslatePoint(default, this) is { } position)
                    clip = clip.Intersect(new Rect(position, scroller.Viewport));
            using (context.PushClip(clip))
            {
                var activeRanges = text.SearchRanges(activeOnly: true).ToHashSet();
                foreach (var range in text.SearchRanges().Where(range => !activeRanges.Contains(range)))
                    foreach (var rect in text.TextLayout.HitTestTextRange(range.Start, range.Length))
                    {
                        var target = rect.Translate(new Vector(origin.X + text.Padding.Left, origin.Y + text.Padding.Top));
                        using (context.PushOpacity(.25)) context.DrawRectangle(otherFill, null, target, 2, 2);
                        context.DrawRectangle(null, otherOutline, target, 2, 2);
                    }
                foreach (var range in activeRanges)
                    foreach (var rect in text.TextLayout.HitTestTextRange(range.Start, range.Length))
                    {
                        var target = rect.Translate(new Vector(origin.X + text.Padding.Left, origin.Y + text.Padding.Top));
                        using (context.PushOpacity(.4)) context.DrawRectangle(fill, null, target, 2, 2);
                        context.DrawRectangle(null, outline, target, 2, 2);
                    }
            }
        }
    }
}
