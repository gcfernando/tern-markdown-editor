using Tern.App.AI;
using System.Text;
using Markdig.Syntax;
using Tern.Export;
using Tern.Markdown;

namespace Tern.App.Knowledge;

public enum ReportTemplateKind { Email, Pdf, Note }

public sealed record ReportTemplate(Guid Id, string Name, ReportTemplateKind Kind, string Body);

public sealed record ReportTemplateProblem(int Line, int Column, string Message);

/// <summary>Validates and expands user-authored layouts around one checked report.</summary>
public static class ReportTemplates
{
    public const int MaximumTemplates = 100;
    public const int MaximumNameLength = 100;
    public const int MaximumBodyLength = 32_768;
    public const int MaximumOutputLength = 4_000_000;

    private static readonly string[] Scalars = ["title", "question", "date", "prepared_by", "headline", "recommendation"];
    private sealed record Token(int Start, int Length, string Name, int Line, int Column);

    public static string NewBody(ReportTemplateKind kind) => kind == ReportTemplateKind.Email
        ? "Subject: {{title}}\n\nHello,\n\n{{summary}}\n\nKind regards,\n{{prepared_by}}"
        : "{{report}}";

    public static IReadOnlyList<ReportTemplateProblem> Validate(ReportTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var problems = new List<ReportTemplateProblem>();
        if (template.Id == Guid.Empty) problems.Add(new(1, 1, "The template needs an identity."));
        if (string.IsNullOrWhiteSpace(template.Name) || template.Name.Length > MaximumNameLength || template.Name.Any(char.IsControl))
            problems.Add(new(1, 1, $"Name must be 1-{MaximumNameLength} characters on one line."));
        if (!Enum.IsDefined(template.Kind)) problems.Add(new(1, 1, "Choose Email, PDF or Note."));
        if (template.Body is null || template.Body.Length > MaximumBodyLength)
        {
            problems.Add(new(1, 1, $"Template text must be at most {MaximumBodyLength:N0} characters."));
            return problems;
        }

        var tokens = Scan(template.Body, problems);
        var sectionNames = ManagementReportMarkdown.SectionNames.Select(name => "report_" + name).ToArray();
        var allowed = Scalars.Concat(template.Kind == ReportTemplateKind.Email ? ["summary"] : ["report", .. sectionNames])
            .ToHashSet(StringComparer.Ordinal);
        foreach (var token in tokens.Where(token => !allowed.Contains(token.Name)))
            problems.Add(new(token.Line, token.Column, $"Unknown placeholder {{{{{token.Name}}}}}."));

        void RequireExactlyOnce(string name)
        {
            var matches = tokens.Where(token => token.Name == name).ToArray();
            if (matches.Length == 0) problems.Add(new(1, 1, $"Add {{{{{name}}}}} once."));
            foreach (var duplicate in matches.Skip(1))
                problems.Add(new(duplicate.Line, duplicate.Column, $"Use {{{{{name}}}}} only once."));
        }
        if (template.Kind == ReportTemplateKind.Email) RequireExactlyOnce("summary");
        else if (Enum.IsDefined(template.Kind))
        {
            var full = tokens.Where(token => token.Name == "report").ToArray();
            if (full.Length > 0)
            {
                RequireExactlyOnce("report");
                foreach (var token in tokens.Where(token => sectionNames.Contains(token.Name, StringComparer.Ordinal)))
                    problems.Add(new(token.Line, token.Column, "Use either {{report}} or all separate report sections, not both."));
            }
            else foreach (var name in sectionNames) RequireExactlyOnce(name);
            ValidateMarkdownPlacement(template.Body, tokens.Where(token =>
                token.Name == "report" || sectionNames.Contains(token.Name, StringComparer.Ordinal)), problems);
        }
        return problems.OrderBy(problem => problem.Line).ThenBy(problem => problem.Column).ToArray();
    }

    public static string Render(ReportTemplate template, KnowledgeCheckedContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var problems = Validate(template);
        if (problems.Count > 0)
            throw new InvalidOperationException(AIConfig.Message("err.reportTemplates.theSelectedReportTemplateIsInvalidManageTemplatesAndCorrect"));
        var report = content.Report;
        static string Line(string value) => string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        string Scalar(string value) => template.Kind == ReportTemplateKind.Email ? Line(value) : ReportText.Literal(Line(value));
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["title"] = Scalar(report.Title), ["question"] = Scalar(report.Question), ["date"] = Scalar(report.Date),
            ["prepared_by"] = Scalar(report.PreparedBy), ["headline"] = Scalar(report.Headline),
            ["recommendation"] = Scalar(report.Recommendation),
        };
        if (template.Kind == ReportTemplateKind.Email) values["summary"] = KnowledgeReportEmail.Summary(report);
        else
        {
            values["report"] = content.Markdown;
            if (!template.Body.Contains("{{report}}", StringComparison.Ordinal))
                foreach (var section in ManagementReportMarkdown.Sections(report)) values["report_" + section.Name] = section.Markdown;
        }

        var result = new StringBuilder();
        var offset = 0;
        foreach (var token in Scan(template.Body, []))
        {
            Append(template.Body.AsSpan(offset, token.Start - offset));
            Append(values[token.Name].AsSpan());
            offset = token.Start + token.Length;
        }
        Append(template.Body.AsSpan(offset));
        return result.ToString();

        void Append(ReadOnlySpan<char> text)
        {
            if (text.Length > MaximumOutputLength - result.Length)
                throw new InvalidOperationException(AIConfig.Message("err.reportTemplates.theSelectedReportTemplateWouldProduceAnOutputLargerThan"));
            result.Append(text);
        }
    }

    private static void ValidateMarkdownPlacement(string body, IEnumerable<Token> tokens, List<ReportTemplateProblem> problems)
    {
        MarkdownDocument document;
        try { document = MarkdownPipelines.Parse(body, MarkdownProfile.Extended); }
        catch (ArgumentException)
        {
            problems.Add(new(1, 1, "The Markdown layout could not be parsed safely."));
            return;
        }
        foreach (var token in tokens)
        {
            var start = token.Start;
            while (start > 0 && body[start - 1] is not ('\r' or '\n')) start--;
            var end = token.Start + token.Length;
            while (end < body.Length && body[end] is not ('\r' or '\n')) end++;
            var before = body.AsSpan(start, token.Start - start);
            var after = body.AsSpan(token.Start + token.Length, end - token.Start - token.Length);
            var standalone = before.Length <= 3 && before.Trim(' ').IsEmpty && after.Trim(" \t".AsSpan()).IsEmpty;
            var block = document.FirstOrDefault(item => item.Span.Start <= token.Start && item.Span.End >= token.Start + token.Length - 1);
            if (!standalone || block is not ParagraphBlock)
                problems.Add(new(token.Line, token.Column, "Put this report placeholder on its own top-level Markdown line, outside code, lists, quotes and HTML."));
        }
    }

    private static List<Token> Scan(string body, List<ReportTemplateProblem> problems)
    {
        var tokens = new List<Token>();
        var open = -1;
        var openLine = 0;
        var openColumn = 0;
        var line = 1;
        var column = 1;
        for (var index = 0; index < body.Length;)
        {
            if (index + 1 < body.Length && body[index] == '{' && body[index + 1] == '{')
            {
                if (open >= 0) problems.Add(new(openLine, openColumn, "Placeholder is missing its closing }}."));
                open = index; openLine = line; openColumn = column;
                index += 2; column += 2;
            }
            else if (index + 1 < body.Length && body[index] == '}' && body[index + 1] == '}')
            {
                if (open < 0) problems.Add(new(line, column, "Closing }} has no opening {{."));
                else
                {
                    tokens.Add(new(open, index + 2 - open, body[(open + 2)..index], openLine, openColumn));
                    open = -1;
                }
                index += 2; column += 2;
            }
            else if (body[index] is '\r' or '\n')
            {
                if (body[index] == '\r' && index + 1 < body.Length && body[index + 1] == '\n') index++;
                index++; line++; column = 1;
            }
            else { index++; column++; }
        }
        if (open >= 0) problems.Add(new(openLine, openColumn, "Placeholder is missing its closing }}."));
        return tokens;
    }
}
