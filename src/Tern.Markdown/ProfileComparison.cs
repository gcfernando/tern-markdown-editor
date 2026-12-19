using Markdig.Extensions.Alerts;
using Markdig.Extensions.DefinitionLists;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Extensions.Yaml;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Tern.Markdown;

public sealed record ProfileFeature(string Name, MarkdownProfile Minimum, int Count, int? FirstLine)
{
    public override string ToString() => Count == 0 ? Name : $"{Name} ({Count})";
}

public static class ProfileComparison
{
    // Use the richest parser even when the current profile treats a table or formula as plain text.
    public static IReadOnlyList<ProfileFeature> Inspect(string source, CancellationToken token = default)
    {
        var found = new Dictionary<string, (int Count, int Line)>();
        foreach (var node in MarkdownPipelines.Parse(source, MarkdownProfile.Extended, token).Descendants())
        {
            token.ThrowIfCancellationRequested();
            string? name = node switch
            {
                HeadingBlock => "Headings",
                EmphasisInline { DelimiterChar: '~' } => "Strikethrough",
                EmphasisInline => "Bold and italic",
                ListBlock => "Lists",
                LinkInline { IsImage: true } => "Images",
                LinkInline { IsAutoLink: true } => "Automatic links",
                LinkInline or AutolinkInline => "Links",
                Table => "Tables",
                TaskList => "Task lists",
                YamlFrontMatterBlock => "Front matter",
                Footnote => "Footnotes",
                DefinitionList => "Definition lists",
                MathBlock or MathInline => "Mathematics",
                AlertBlock => "Alerts",
                CodeBlock or CodeInline => "Code",
                _ => null
            };
            if (name is null) continue;
            var line = node.Line + 1;
            found[name] = found.TryGetValue(name, out var previous)
                ? (previous.Count + 1, Math.Min(previous.Line, line)) : (1, line);
        }
        var result = new List<ProfileFeature>();
        void Add(MarkdownProfile profile, params string[] names)
        {
            foreach (var name in names)
            {
                var (count, line) = found.GetValueOrDefault(name);
                result.Add(new(name, profile, count, count == 0 ? null : line));
            }
        }
        Add(MarkdownProfile.CommonMark, "Headings", "Bold and italic", "Lists", "Images", "Links", "Code");
        Add(MarkdownProfile.Gfm, "Tables", "Task lists", "Strikethrough", "Automatic links", "Front matter");
        Add(MarkdownProfile.Extended, "Footnotes", "Definition lists", "Mathematics", "Alerts");
        return result;
    }
}
