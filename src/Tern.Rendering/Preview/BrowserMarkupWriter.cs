using Markdig;
using Markdig.Renderers;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Tern.Markdown;

namespace Tern.Rendering.Preview;

internal static class BrowserMarkupWriter
{
    public static string? Write(string source, MarkdownDocument document, MarkdownProfile profile,
        IReadOnlyList<OutlineEntry> outline, CancellationToken token)
    {
        if (!document.Descendants().Any(n => n is HtmlBlock or HtmlInline)) return null;
        var start = source.AsSpan().TrimStart();
        if (start.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
            || (start.StartsWith("<html", StringComparison.OrdinalIgnoreCase) && start.Length > 5
                && (start[5] == '>' || char.IsWhiteSpace(start[5])))) return source;
        var headings = outline.ToLookup(h => h.Line);
        foreach (var heading in document.Descendants<HeadingBlock>())
            if (headings[heading.Line + 1].FirstOrDefault() is { } entry) heading.GetAttributes().Id = entry.Anchor;

        using var writer = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var renderer = new HtmlRenderer(writer);
        MarkdownPipelines.For(profile).Setup(renderer);
        foreach (var block in document)
        {
            token.ThrowIfCancellationRequested();
            writer.Write($"<!--tern-source:{block.Line + 1}-->");
            if (block is Markdig.Extensions.Yaml.YamlFrontMatterBlock yaml)
                writer.Write("<pre>" + System.Net.WebUtility.HtmlEncode(yaml.Lines.ToString()) + "</pre>");
            else renderer.Render(block);
        }
        return writer.ToString();
    }
}
