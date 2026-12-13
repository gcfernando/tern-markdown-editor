using Tern.App.AI;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;
using Tern.Export;

namespace Tern.App.Knowledge;

/// <summary>One management email from the person's current reviewed report, without chat history.</summary>
public static partial class KnowledgeReportEmail
{
    private static string Failure => AIConfig.Message("err.knowledgeReportEmailFailure");
    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Formats the already checked executive content locally; no factual paraphrasing or AI round trip.</summary>
    public static string Format(DecisionReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var title = Line(report.Title);
        if (title.Length == 0) title = Line(report.Headline);
        var text = new StringBuilder().Append("Subject: ").Append(title.Length > 0 ? title : "Report")
            .Append("\n\nDear leadership team,\n\n").Append(Summary(report))
            .Append("\n\nKind regards,");
        if (!string.IsNullOrWhiteSpace(report.PreparedBy)) text.Append('\n').Append(Line(report.PreparedBy));
        return text.ToString();
    }

    /// <summary>The checked executive material without a greeting, subject or sign-off.</summary>
    public static string Summary(DecisionReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (string.IsNullOrWhiteSpace(report.Recommendation))
            throw new InvalidOperationException(AIConfig.Message("err.knowledgeReportEmail.prepareAndCheckTheReportBeforeCopyingItsEmail"));
        var text = new StringBuilder().Append(Line(report.Recommendation));
        void Paragraph(string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) text.Append("\n\n").Append(Line(value));
        }
        void List(string heading, IEnumerable<string> values)
        {
            var lines = values.Where(value => !string.IsNullOrWhiteSpace(value)).Select(Line).ToArray();
            if (lines.Length == 0) return;
            text.Append("\n\n").Append(heading).Append(':');
            foreach (var line in lines) text.Append("\n- ").Append(line);
        }
        Paragraph(report.RecommendationWhy);
        if (!string.IsNullOrWhiteSpace(report.DecisionBy)) Paragraph("Decision date: " + report.DecisionBy);
        List("Key findings", report.Reasons.Where(reason => Line(reason) != Line(report.Recommendation) && Line(reason) != Line(report.RecommendationWhy)));
        List("Key figures", report.Metrics.Select(metric => metric.Label + ": " + metric.Value
            + (string.IsNullOrWhiteSpace(metric.Note) ? "" : " — " + metric.Note)));
        var executive = Line(report.Recommendation + " " + report.RecommendationWhy + " " + string.Join(' ', report.Reasons)
            + " " + string.Join(' ', report.Metrics.Select(metric => metric.Label + " " + metric.Value + " " + metric.Note))
            + " " + string.Join(' ', report.SummaryConditions) + " " + string.Join(' ', report.SummaryRisks));
        List("Resources", report.Costs.Where(cost => !executive.Contains(Line(cost.Amount), StringComparison.Ordinal)
                || !string.IsNullOrWhiteSpace(cost.Note) && !executive.Contains(Line(cost.Note), StringComparison.Ordinal))
            .Select(cost => cost.Item + ": " + cost.Amount + (string.IsNullOrWhiteSpace(cost.Note) ? "" : " — " + cost.Note)));
        List("Conditions", report.SummaryConditions);
        List("Risks", report.SummaryRisks);
        if (!string.IsNullOrWhiteSpace(report.SummaryNextAction)) Paragraph("Next action: " + report.SummaryNextAction);
        return text.ToString();
    }

    private static string Line(string value) => string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static string ExecutiveMaterial(DecisionReport report) => JsonSerializer.Serialize(new
    {
        report.Title, report.Question, report.PreparedBy, report.Date, report.HasDecision, report.Headline,
        report.Recommendation, report.RecommendationWhy, report.DecisionBy,
        report.Metrics, report.Reasons, report.NeedsAttention, report.Risks,
        report.SummaryConditions, report.SummaryRisks, report.SummaryNextAction,
        report.Costs, report.Actions, report.Missing,
    }, Json);

    public static AIRequest Request(DecisionReport report) => Request(ExecutiveMaterial(report));

    public static AIRequest Request(string executiveMaterial) => AIRequest.Create(AIPurpose.Email,
        AIConfig.Prompt("report.email"),
        AIConfig.Prompt("report.emailInput", ("report", executiveMaterial)));

    public static AIRequest CheckRequest(string reviewedMaterial, string email) => AIRequest.Create(AIPurpose.ReportCheck,
        AIConfig.Prompt("report.emailCheck"),
        JsonSerializer.Serialize(new { currentReviewedReport = reviewedMaterial, proposedEmail = email }, Json));

    /// <summary>Checks format and numeric additions. The sharing flow also checks all claims and source freshness.</summary>
    public static string Read(string reply, DecisionReport report)
    {
        if (reply.Length > AIConfig.Limit("knowledge.emailReplyCharacters")) throw new InvalidOperationException(Failure);
        var start = reply.IndexOf('{');
        var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) throw new InvalidOperationException(Failure);
        try
        {
            using var document = JsonDocument.Parse(KnowledgeConversation.RepairWrappedStrings(reply[start..(end + 1)]), new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("subject", out var subjectNode) || subjectNode.ValueKind != JsonValueKind.String
                || !root.TryGetProperty("body", out var bodyNode) || bodyNode.ValueKind != JsonValueKind.String)
                throw new InvalidOperationException(Failure);
            var subject = subjectNode.GetString()!.Trim();
            var body = bodyNode.GetString()!.Trim();
            if (subject.Length is 0 or > 180 || subject.Any(char.IsControl)
                || body.Length is 0 or > 6_000 || body.Contains('\0')
                || body.Contains("```", StringComparison.Ordinal) || HtmlTag().IsMatch(body)
                || SubjectHeader().IsMatch(subject) || EmailFraming().IsMatch(body)
                || MarkdownLayout().IsMatch(body) || SourceMarker().IsMatch(body)
                || AttachedClaim().IsMatch(subject + "\n" + body))
                throw new InvalidOperationException(Failure);
            var known = Numbers().Matches(JsonSerializer.Serialize(report, Json)).Select(match => NormalizeNumber(match.Value)).ToHashSet(StringComparer.Ordinal);
            if (Numbers().Matches(subject + "\n" + body).Any(match => !known.Contains(NormalizeNumber(match.Value))))
                throw new InvalidOperationException(Failure);
            var author = string.Join(' ', report.PreparedBy.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return $"Subject: {subject}\n\nDear leadership team,\n\n{body}\n\nKind regards,\n{(author.Length > 0 ? author : "[Your name]")}";
        }
        catch (JsonException) { throw new InvalidOperationException(Failure); }
    }

    private static string NormalizeNumber(string value) => value.Replace(",", "", StringComparison.Ordinal);

    [GeneratedRegex(@"\d+(?:[.,]\d+)*", RegexOptions.CultureInvariant, 200)]
    private static partial Regex Numbers();

    [GeneratedRegex(@"\b(?:attached|enclosed|attachments?|enclosures?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex AttachedClaim();

    [GeneratedRegex(@"</?[a-z][^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"^subject\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex SubjectHeader();

    [GeneratedRegex(@"\A(?:dear\s|hi\b|hello\b)|^[ \t]*(?:kind regards|best regards|regards|sincerely|yours sincerely|best wishes|thanks|thank you)[,!]?[ \t]*$", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex EmailFraming();

    [GeneratedRegex(@"^[ \t]{0,3}#{1,6}\s|^[^\r\n]*\|[^\r\n]*\|", RegexOptions.Multiline | RegexOptions.CultureInvariant, 200)]
    private static partial Regex MarkdownLayout();

    [GeneratedRegex(@"\[(?:(?:S|E|Note\s*)?\d+)(?:[\s,;–-]+(?:[SEP]\s*)?\d+)*\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex SourceMarker();
}
