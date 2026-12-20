using Markdig.Parsers;
using Markdig.Syntax;
using Tern.Markdown;

namespace Tern.Export.Tests;

// The heading parser is shared by all exports using this profile.
[CollectionDefinition(nameof(InlineCancellationTests), DisableParallelization = true)]
public sealed class InlineCancellationIsolation;

[Collection(nameof(InlineCancellationTests))]
public sealed class InlineCancellationTests
{
    [Fact]
    public void Html_export_stops_between_inline_blocks_when_canceled()
    {
        var parser = MarkdownPipelines.Parse("# Heading", ExportDefaults.PreviewOptions.Profile)[0].Parser!;
        using var cancellation = new CancellationTokenSource();
        var completed = 0;
        parser.Closed += ObserveHeading;
        try
        {
            var error = Assert.ThrowsAny<OperationCanceledException>(() =>
                HtmlExporter.Export("# First\n\n# **Second**", cancellationToken: cancellation.Token));
            Assert.Equal(cancellation.Token, error.CancellationToken);
            Assert.Equal(1, completed);
        }
        finally
        {
            parser.Closed -= ObserveHeading;
        }

        void ObserveHeading(BlockProcessor processor, Block block)
        {
            block.ProcessInlinesEnd += (_, _) =>
            {
                completed++;
                cancellation.Cancel();
            };
        }
    }
}
