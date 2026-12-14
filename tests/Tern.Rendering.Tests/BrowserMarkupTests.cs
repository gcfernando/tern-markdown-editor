using Tern.Rendering.Preview;

namespace Tern.Rendering.Tests;

public sealed class BrowserMarkupTests
{
    private static readonly PreviewOptions Browser = new() { PrepareBrowserLayout = true };

    [Theory]
    [InlineData("# Native Markdown")]
    [InlineData("Inline code: `<details>`")]
    [InlineData("```html\n<details></details>\n```")]
    [InlineData("<https://example.com/>")]
    public void Literal_tags_and_autolinks_keep_native_layout(string markdown)
    {
        Assert.Null(PreviewBuilder.Build(markdown, Browser).BrowserMarkup);
    }

    [Fact]
    public void Actual_html_preserves_markdown_and_author_attributes()
    {
        var markup = PreviewBuilder.Build("# Heading\n\nText **bold** <abbr title=\"Example\">Ex</abbr>.", Browser).BrowserMarkup;
        Assert.Contains("<h1 id=\"heading\">Heading</h1>", markup);
        Assert.Contains("<strong>bold</strong>", markup);
        Assert.Contains("<abbr title=\"Example\">Ex</abbr>", markup);
    }

    [Fact]
    public void Full_html_documents_reach_the_browser_parser_intact()
    {
        const string html = "<!doctype html>\n<html lang=\"sv\"><head><title>Title</title></head><body>Hej</body></html>";
        Assert.Equal(html, PreviewBuilder.Build(html, Browser).BrowserMarkup);
        Assert.Null(PreviewBuilder.Build(html, Browser with { MaxSourceLength = 30 }).BrowserMarkup);
    }
}
