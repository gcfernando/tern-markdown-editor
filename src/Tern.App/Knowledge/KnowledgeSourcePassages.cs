using Tern.App.AI;
using System.Text;
using System.Text.Json;
using Tern.Markdown;

namespace Tern.App.Knowledge;

/// <summary>Selection references are model output; forwarded evidence is always copied by Tern from admitted source text.</summary>
internal static class KnowledgeSourcePassages
{
    internal sealed record Span(KnowledgeSource Source, string Original, int Start, int Length)
    {
        private readonly Lazy<MarkdownAnalysis> _analysis = new(() => MarkdownAnalyzer.Analyze(Original, MarkdownProfile.Extended));
        internal string Text => Original.Substring(Start, Length);
        internal MarkdownAnalysis Analysis => _analysis.Value;
    }

    private static string Failure => AIConfig.Message("err.knowledgeSourcePassagesFailure");
    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    internal static AIRequest Request(string question, Span source, AIPurpose purpose)
    {
        var text = source.Text;
        var lines = new LineIndex(text);
        return AIRequest.Create(purpose, Instructions + KnowledgeReportBuilder.VersionRangeRules(question) +
            AIConfig.Prompt("source.format"),
            JsonSerializer.Serialize(new
            {
                question,
                sourcePart = new
                {
                    sourceId = source.Source.Id, title = source.Source.Title, relativePath = source.Source.RelativePath,
                    headingContext = Headings(source),
                    lines = Enumerable.Range(1, lines.LineCount).Select(number => new
                    {
                        line = number,
                        text = text[lines.LineStart(number)..(number < lines.LineCount ? lines.LineStart(number + 1) : text.Length)],
                    }),
                },
            }, Json));
    }

    internal static string Instructions => AIConfig.Prompt("source.select");

    internal static IReadOnlyList<Span> Read(string reply, Span supplied)
    {
        try
        {
            using var document = JsonDocument.Parse(reply.Trim(), new JsonDocumentOptions { MaxDepth = 6 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1
                || !root.TryGetProperty("passages", out var choices) || choices.ValueKind != JsonValueKind.Array) throw Invalid();
            var text = supplied.Text;
            var lines = new LineIndex(text);
            var selected = new List<Span>();
            foreach (var item in choices.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || item.EnumerateObject().Count() != 3
                    || !Integer(item, "sourceId", out var id) || id != supplied.Source.Id
                    || !Integer(item, "startLine", out var first) || !Integer(item, "endLine", out var last)
                    || first < 1 || last < first || last > lines.LineCount) throw Invalid();
                var start = lines.LineStart(first);
                var end = last < lines.LineCount ? lines.LineStart(last + 1) : text.Length;
                if (string.IsNullOrWhiteSpace(text[start..end])) throw Invalid();
                selected.Add(supplied with { Start = supplied.Start + start, Length = end - start });
            }
            var ordered = selected.OrderBy(span => span.Start).ToArray();
            for (var index = 1; index < ordered.Length; index++)
                if (ordered[index].Start < ordered[index - 1].Start + ordered[index - 1].Length) throw Invalid();
            return ordered;
        }
        catch (JsonException) { throw Invalid(); }
    }

    private static bool Integer(JsonElement item, string name, out int number)
    {
        number = 0;
        return item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out number) && value.GetRawText().All(char.IsDigit);
    }

    internal static string Render(IReadOnlyList<Span> passages)
    {
        var result = new StringBuilder();
        foreach (var span in passages)
        {
            result.Append("[Note ").Append(span.Source.Id).Append(": ").Append(span.Source.Title).Append("]\n");
            foreach (var heading in Headings(span)) result.Append(heading).Append('\n');
            result.Append(span.Text);
            if (!span.Text.EndsWith('\n')) result.Append('\n');
        }
        return result.ToString();
    }

    private static string[] Headings(Span source)
    {
        var stack = new List<(int Level, string Text)>();
        foreach (var heading in source.Analysis.Headings)
        {
            var start = source.Analysis.Lines.LineStart(heading.Line);
            if (start >= source.Start) break;
            stack.RemoveAll(item => item.Level >= heading.Level);
            stack.Add((heading.Level, source.Original[start..source.Analysis.Lines.LineEnd(source.Original, heading.Line)]));
        }
        return stack.Select(item => item.Text).ToArray();
    }

    private static InvalidOperationException Invalid() => new(Failure);

}
