using Tern.App.AI;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tern.Export;

namespace Tern.App.Knowledge;

/// <summary>Checks every report field without clipping a field to fit the selected connection.</summary>
public static class KnowledgeReportChecks
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static IReadOnlyList<Func<string, AIRequest>> Plan(DecisionReport report, int sendCharacters)
    {
        var reserve = Math.Min(1000, sendCharacters / 8);
        object Evidence(ReportEvidence e) => new { e.Id, e.SourceId, e.Fact, e.Note, e.Section, e.Line, e.RelativePath, e.DocumentedDate, e.SourceDigest, literalQuoteCheckedByApp = e.QuoteVerified };
        object Finding(ReportFinding finding) => new
        {
            finding.Title, finding.Kind,
            Detail = report.Evidence.Any(e => e.QuoteVerified && finding.EvidenceIds.Contains(e.Id) && e.Quote.Contains(finding.Detail, StringComparison.Ordinal))
                ? "[Literal source passage checked by Tern]" : finding.Detail,
            finding.EvidenceIds, finding.Derivation, finding.Limitations,
        };
        var semantic = JsonSerializer.SerializeToNode(report, Json)!.AsObject();
        semantic["Evidence"] = JsonSerializer.SerializeToNode(report.Evidence.Select(Evidence).ToArray(), Json);
        semantic["Findings"] = JsonSerializer.SerializeToNode(report.Findings.Select(Finding).ToArray(), Json);
        var literalPolicy = AIConfig.Prompt("report.literalPolicy");
        AIRequest Whole(string material) => AIRequest.Create(AIPurpose.ReportCheck, KnowledgeReportBuilder.CheckInstructions() + literalPolicy,
            JsonSerializer.Serialize(new { report = semantic, notes = material }, Json));
        if (Whole("").CharacterCount <= sendCharacters - reserve) return [Whole];
        var context = JsonSerializer.SerializeToElement(new { report.Question }, Json);
        var units = new List<JsonElement>();
        foreach (var property in JsonSerializer.SerializeToElement(report, Json).EnumerateObject())
        {
            if (property.Name is "Question" or "PreparedBy" or "Date" or "Coverage" or "Findings" or "Evidence") continue;
            if (property.Value.ValueKind == JsonValueKind.Array)
                foreach (var item in property.Value.EnumerateArray()) units.Add(JsonSerializer.SerializeToElement(new { field = property.Name, value = item }, Json));
            else if (property.Value.ValueKind != JsonValueKind.String || property.Value.GetString()!.Length > 0)
                units.Add(JsonSerializer.SerializeToElement(new { field = property.Name, value = property.Value }, Json));
        }
        foreach (var finding in report.Findings)
            units.Add(JsonSerializer.SerializeToElement(new { field = "Findings", value = Finding(finding), linkedEvidence = report.Evidence.Where(e => finding.EvidenceIds.Contains(e.Id)).Select(Evidence).ToArray() }, Json));
        foreach (var evidence in report.Evidence)
            units.Add(JsonSerializer.SerializeToElement(new { field = "Evidence", value = Evidence(evidence) }, Json));
        AIRequest Part(IReadOnlyList<JsonElement> values, string material) => AIRequest.Create(AIPurpose.ReportCheck,
            KnowledgeReportBuilder.CheckInstructions() + literalPolicy + AIConfig.Prompt("report.checkPart"),
            JsonSerializer.Serialize(new { reportContext = context, assignedFields = values, notes = material }, Json));
        var batches = new List<Func<string, AIRequest>>();
        var pending = new List<JsonElement>();
        foreach (var unit in units.SelectMany(unit => SplitLongUnit(unit, values => Part(values, "").CharacterCount, sendCharacters - reserve)))
        {
            if (Part(pending.Append(unit).ToArray(), "").CharacterCount > sendCharacters - reserve)
            {
                if (pending.Count == 0) throw new InvalidOperationException(AIConfig.Message("err.knowledgeReportChecks.aReportDetailDoesNotFitThisAiConnectionRaise"));
                var captured = pending.ToArray(); batches.Add(material => Part(captured, material)); pending.Clear();
                if (Part([unit], "").CharacterCount > sendCharacters - reserve)
                    throw new InvalidOperationException(AIConfig.Message("err.knowledgeReportChecks.aReportDetailDoesNotFitThisAiConnectionRaise"));
            }
            pending.Add(unit);
        }
        if (pending.Count > 0) { var captured = pending.ToArray(); batches.Add(material => Part(captured, material)); }
        // A separate compact coverage pass can detect question-relevant omissions across the assigned parts.
        var coverage = JsonSerializer.SerializeToElement(new { report.Title, report.Question, report.Recommendation, findings = report.Findings.Select(f => new { f.Title, f.Kind, f.EvidenceIds }) }, Json);
        AIRequest Coverage(string material) => AIRequest.Create(AIPurpose.ReportCheck,
            AIConfig.Prompt("report.coverage"),
            JsonSerializer.Serialize(new { reportedTopics = coverage, notes = material }, Json));
        if (Coverage("").CharacterCount > sendCharacters - reserve) throw new InvalidOperationException(AIConfig.Message("err.knowledgeReportChecks.theReportSTopicListDoesNotFitThisAi"));
        batches.Add(Coverage);
        return batches;
    }

    private static List<JsonElement> SplitLongUnit(JsonElement unit, Func<IReadOnlyList<JsonElement>, int> size, int capacity)
    {
        if (size([unit]) <= capacity) return [unit];
        var template = JsonNode.Parse(unit.GetRawText())!;
        var fields = new List<(string Path, string Text, Action<JsonNode?> Set)>();
        void Visit(JsonNode? node, string path, Action<JsonNode?> replace)
        {
            if (node is JsonValue value && value.TryGetValue<string>(out var text)) fields.Add((path, text, replace));
            else if (node is JsonObject obj)
                foreach (var property in obj.ToArray()) { var key = property.Key; Visit(property.Value, path + "." + key, value => obj[key] = value); }
            else if (node is JsonArray array)
                for (var index = 0; index < array.Count; index++) { var item = index; Visit(array[item], path + "[" + item + "]", value => array[item] = value); }
        }
        Visit(template, "field", value => template = value!);
        var split = new List<(string Path, string Text)>();
        var emptySize = size(Array.Empty<JsonElement>());
        var ownerTarget = emptySize + Math.Max(128, (capacity - emptySize) / 3);
        foreach (var field in fields.OrderByDescending(field => field.Text.Length))
        {
            if (size([JsonSerializer.SerializeToElement(template, Json)]) <= ownerTarget) break;
            field.Set(JsonValue.Create("[Text supplied in numbered parts]")); split.Add((field.Path, field.Text));
        }
        var owner = JsonSerializer.SerializeToElement(template, Json);
        var fragments = new List<JsonElement>();
        foreach (var field in split)
        {
            for (var offset = 0; offset < field.Text.Length;)
            {
                JsonElement Fragment(int length) => JsonSerializer.SerializeToElement(new { ownerContext = owner, textField = field.Path, part = fragments.Count + 1, text = field.Text.Substring(offset, length) }, Json);
                var low = 0; var high = Math.Min(field.Text.Length - offset, capacity);
                while (low < high) { var mid = low + (high - low + 1) / 2; if (size([Fragment(mid)]) <= capacity) low = mid; else high = mid - 1; }
                if (low == 0) throw new InvalidOperationException(AIConfig.Message("err.knowledgeReportChecks.theReportContextDoesNotFitThisAiConnectionRaise"));
                if (offset + low < field.Text.Length)
                {
                    // Keep factual clauses and their qualifications together.
                    var boundary = 0;
                    for (var index = 1; index <= low; index++)
                    {
                        var previous = field.Text[offset + index - 1];
                        var next = field.Text[offset + index];
                        if (previous == '\n' || previous is '.' or '!' or '?' && char.IsWhiteSpace(next)) boundary = index;
                    }
                    if (boundary == 0) throw new InvalidOperationException(AIConfig.Message("err.knowledgeReportChecks.aCompleteReportStatementDoesNotFitThisAiConnection"));
                    low = boundary;
                }
                fragments.Add(Fragment(low)); offset += low;
            }
        }
        if (fragments.Count == 0) throw new InvalidOperationException(AIConfig.Message("err.knowledgeReportChecks.theReportContextDoesNotFitThisAiConnectionRaise"));
        return fragments;
    }
}
