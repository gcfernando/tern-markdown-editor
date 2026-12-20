using Markdig;
using Markdig.Extensions.EmphasisExtras;
using System.Diagnostics.Metrics;

namespace Tern.Markdown;

/// <summary>How much syntax beyond CommonMark is recognised. The profile is part of the document's identity, so rendering never silently varies.</summary>
public enum MarkdownProfile
{
    /// <summary>CommonMark only, no extensions.</summary>
    CommonMark,

    /// <summary>CommonMark plus GitHub Flavored Markdown tables, task lists, strikethrough, autolinks.</summary>
    Gfm,

    /// <summary>GFM plus footnotes, definition lists, math, alerts and YAML front matter.</summary>
    Extended,
}

public static class MarkdownPipelines
{
    private static readonly object CancellationContextKey = new();
    private static readonly Meter ParseMeter = new("Tern.Markdown");
    private static readonly Counter<long> ParseCounter = ParseMeter.CreateCounter<long>("tern.markdown.parse");
    private static readonly Lazy<MarkdownPipeline> CommonMark = new(() => Build(MarkdownProfile.CommonMark));
    private static readonly Lazy<MarkdownPipeline> Gfm = new(() => Build(MarkdownProfile.Gfm));
    private static readonly Lazy<MarkdownPipeline> Extended = new(() => Build(MarkdownProfile.Extended));

    public static MarkdownPipeline For(MarkdownProfile profile) => profile switch
    {
        MarkdownProfile.CommonMark => CommonMark.Value,
        MarkdownProfile.Gfm => Gfm.Value,
        MarkdownProfile.Extended => Extended.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(profile)),
    };

    public static Markdig.Syntax.MarkdownDocument Parse(string text, MarkdownProfile profile, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var pipeline = For(profile);
        ParseCounter.Add(1);
        if (!cancellationToken.CanBeCanceled) return Markdig.Markdown.Parse(text, pipeline);
        var context = new MarkdownParserContext();
        context.Properties[CancellationContextKey] = cancellationToken;
        return Markdig.Markdown.Parse(text, pipeline, context);
    }

    private static CancellationToken GetCancellationToken(MarkdownParserContext? context)
    {
        return context?.Properties.TryGetValue(CancellationContextKey, out var value) == true && value is CancellationToken token
            ? token : default;
    }

    private static MarkdownPipeline Build(MarkdownProfile profile)
    {
        // Precise source locations are what make editor <-> preview sync and structured edits possible.
        var builder = new MarkdownPipelineBuilder().UsePreciseSourceLocation();
        if (profile >= MarkdownProfile.Gfm)
        {
            builder.UsePipeTables()
                .UseTaskLists()
                .UseAutoLinks()
                .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
                .UseYamlFrontMatter();
        }

        if (profile >= MarkdownProfile.Extended)
        {
            builder.UseFootnotes()
                .UseDefinitionLists()
                .UseMathematics()
                .UseAlertBlocks();
        }

        var pipeline = builder.Build();
        foreach (var parser in builder.BlockParsers)
        {
            parser.Closed += static (processor, block) =>
            {
                var token = GetCancellationToken(processor.Context);
                token.ThrowIfCancellationRequested();
                // Markdig processes inline content in a separate pass after closing the blocks.
                if (token.CanBeCanceled && block is Markdig.Syntax.LeafBlock { ProcessInlines: true })
                    block.ProcessInlinesBegin += static (inline, _) => GetCancellationToken(inline.Context).ThrowIfCancellationRequested();
            };
        }
        return pipeline;
    }
}
