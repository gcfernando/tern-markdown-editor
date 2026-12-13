using Tern.App.AI;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tern.Export;

namespace Tern.App.Knowledge;

/// <summary>A fresh correction request for the current report, with complete sources and specific check feedback.</summary>
public static class KnowledgeReportRevision
{
    private static readonly string[] EvidenceAnchorFields = ["id", "sourceId", "quoteStart", "quoteEnd"];
    private static readonly string[] FindingFields = ["title", "kind", "detail", "evidenceIds"];

    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private static readonly JsonSerializerOptions Camel = new(Json) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static AIRequest Request(DecisionReport report, IReadOnlyList<string> issues,
        IReadOnlyList<(KnowledgeSource Source, string Text)> notes)
    {
        ValidateInput(report, issues, notes);
        return AIRequest.Create(AIPurpose.ReportRevision, Instructions(report.Question),
            JsonSerializer.Serialize(new
            {
                question = report.Question,
                currentReport = report,
                checkIssues = issues,
                notes = notes.Select(note => new
                {
                    sourceId = note.Source.Id,
                    label = $"[Note {note.Source.Id}: {note.Source.Title}]",
                    title = note.Source.Title,
                    relativePath = note.Source.RelativePath,
                    text = note.Text,
                }),
            }, Json));
    }

    /// <summary>Fits one current-report correction using original source selections; the caller still parses and checks the complete candidate.</summary>
    public static async Task<(string Reply, string Material)> WriteAsync(DecisionReport report, IReadOnlyList<string> issues,
        IReadOnlyList<(KnowledgeSource Source, string Text)> admittednotes, KnowledgeReader reader, CancellationToken token)
    {
        ValidateInput(report, issues, admittednotes);
        ArgumentNullException.ThrowIfNull(reader);
        token.ThrowIfCancellationRequested();
        var originals = admittednotes.ToArray();
        var corrections = issues.ToArray();
        // An omitted quotation must already be proven against these exact current
        // originals. Neither a stale fingerprint nor a model's verification flag is enough.
        KnowledgeReportBuilder.ValidateEvidence(report, originals);
        KnowledgeReportBuilder.ValidateManagementContent(report);
        if (originals.Sum(note => (long)note.Text.Length) > KnowledgeLimits.MaximumQuestionCharacters)
            throw new InvalidOperationException(AIConfig.Message("err.knowledgeReportRevision.theCompleteSourceNotesExceedThisTaskSReadingAllowance"));
        var compact = JsonSerializer.SerializeToNode(report, Json)!.AsObject();
        foreach (var item in compact["Evidence"]!.AsArray())
        {
            var evidence = item!.AsObject();
            evidence.Remove("Quote");
            evidence["literalQuoteVerifiedAndOmittedByApp"] = true;
        }
        AIRequest Build(string material) => MaterialRequest(report.Question, compact, corrections, material);
        int Room() => reader.Limit - Build("").CharacterCount;
        if (Room() < 1)
            throw new InvalidOperationException(AIConfig.Message("err.knowledgeReportRevision.theCurrentReportAndItsIssuesDoNotFitThis"));
        var focus = report.Question + "\nCurrent report issues to verify against the original notes:\n" + string.Join('\n', corrections);
        var read = await reader.ReadAllAsync(focus, originals, Room, token).ConfigureAwait(true);
        token.ThrowIfCancellationRequested();
        var written = await reader.WriteRequestAsync(focus, Build, read.Material, Room, token).ConfigureAwait(true);
        token.ThrowIfCancellationRequested();
        return (ApplyPatch(written.Reply, report, originals), written.Material);
    }

    private static AIRequest MaterialRequest(string question, JsonObject report, IReadOnlyList<string> issues, string material) =>
        AIRequest.Create(AIPurpose.ReportRevision, PatchInstructions + KnowledgeReportBuilder.VersionRangeRules(question),
            JsonSerializer.Serialize(new { question, currentReport = report, checkIssues = issues, sourceMaterial = material }, Json));

    private static string PatchInstructions => AIConfig.Prompt("report.patch");

    internal static string ApplyPatch(string reply, DecisionReport original, IReadOnlyList<(KnowledgeSource Source, string Text)> notes)
    {
        JsonDocument parsed;
        try
        {
            var first = reply.IndexOf('{'); var last = reply.LastIndexOf('}');
            if (first < 0 || last <= first) return reply; // Legacy replies still face the caller's normal report gates.
            parsed = JsonDocument.Parse(reply[first..(last + 1)], new JsonDocumentOptions { MaxDepth = 20 });
        }
        catch (JsonException) { return reply; }
        using (parsed)
        {
            if (parsed.RootElement.ValueKind != JsonValueKind.Object || !parsed.RootElement.TryGetProperty("edits", out _)) return reply;
            UniqueNames(parsed.RootElement);
            var patch = JsonNode.Parse(parsed.RootElement.GetRawText())!.AsObject();
            if (patch.Any(property => property.Key is not ("edits" or "addEvidence" or "addFindings" or "removeEvidenceIds"))) throw PatchFailure();
            foreach (var property in patch) if (property.Value is not JsonArray) throw PatchFailure();
            var current = JsonSerializer.SerializeToNode(original, Camel)!.AsObject();
            var paths = new List<string>();
            foreach (var edit in Array(patch["edits"]))
            {
                var operation = edit as JsonObject ?? throw PatchFailure();
                if (operation.Count != 2 || !operation.ContainsKey("path") || !operation.ContainsKey("value")) throw PatchFailure();
                var path = String(operation["path"]);
                if (paths.Any(existing => path == existing || path.StartsWith(existing + "/", StringComparison.Ordinal) || existing.StartsWith(path + "/", StringComparison.Ordinal))) throw PatchFailure();
                paths.Add(path);
                ReplaceLeaf(current, path, operation["value"]);
            }
            var evidence = current["evidence"]!.AsArray();
            var identities = evidence.Select(item => Positive(item!["id"])).ToHashSet();
            var supplied = notes.ToDictionary(note => note.Source.Id);
            foreach (var added in Array(patch["addEvidence"]))
            {
                var item = added as JsonObject ?? throw PatchFailure();
                if (item.Count != 4 || EvidenceAnchorFields.Any(name => !item.ContainsKey(name))) throw PatchFailure();
                var id = Positive(item["id"]); var sourceId = Positive(item["sourceId"]);
                if (!identities.Add(id) || !supplied.TryGetValue(sourceId, out var source)) throw PatchFailure();
                KnowledgeReportBuilder.ResolveEvidenceAnchors(source.Text, String(item["quoteStart"]), String(item["quoteEnd"]));
                evidence.Add(item.DeepClone());
            }
            var findings = current["findings"]!.AsArray();
            foreach (var added in Array(patch["addFindings"]))
            {
                var finding = added as JsonObject ?? throw PatchFailure();
                if (finding.Any(property => property.Key is not ("title" or "kind" or "detail" or "keywords" or "evidenceIds" or "derivation" or "limitations"))
                    || FindingFields.Any(name => !finding.ContainsKey(name))) throw PatchFailure();
                foreach (var name in new[] { "title", "kind", "detail" }) if (String(finding[name]).Length == 0) throw PatchFailure();
                foreach (var name in new[] { "derivation", "limitations" }) if (finding.ContainsKey(name)) _ = String(finding[name]);
                if (finding["keywords"] is { } keywords) CheckStringArray(keywords);
                CheckIds(finding["evidenceIds"]);
                findings.Add(finding.DeepClone());
            }
            var removed = new HashSet<int>();
            foreach (var value in Array(patch["removeEvidenceIds"]))
            {
                var id = Positive(value);
                if (!removed.Add(id) || !identities.Contains(id) || findings.Any(finding => Array(finding!["evidenceIds"]).Any(reference => Positive(reference) == id))) throw PatchFailure();
                var match = evidence.Single(item => Positive(item!["id"]) == id);
                evidence.Remove(match);
            }
            // Captions originally supplied by the app follow their existing finding's title.
            foreach (var item in evidence.OfType<JsonObject>())
            {
                var id = Positive(item["id"]);
                var prior = original.Evidence.FirstOrDefault(entry => entry.Id == id);
                if (prior is null) continue;
                var oldTitle = original.Findings.FirstOrDefault(finding => finding.EvidenceIds.Contains(id))?.Title;
                if (prior.Fact == oldTitle)
                    item["fact"] = findings.FirstOrDefault(finding => Array(finding!["evidenceIds"]).Any(reference => Positive(reference) == id))?["title"]?.DeepClone() ?? JsonValue.Create("");
            }
            var result = current.ToJsonString(Camel);
            var checkedDraft = KnowledgeReportBuilder.Read(result, original.Question, notes, original.PreparedBy, DateTimeOffset.UtcNow);
            KnowledgeReportBuilder.ValidateEvidence(checkedDraft.Report, notes);
            KnowledgeReportBuilder.ValidateManagementContent(checkedDraft.Report);
            return result;
        }
    }

    private static void ReplaceLeaf(JsonObject current, string path, JsonNode? replacement)
    {
        if (!path.StartsWith('/') || path.Contains('~')) throw PatchFailure();
        var parts = path[1..].Split('/');
        var scalar = parts[0] is "title" or "hasDecision" or "headline" or "decisionBy" or "status" or "recommendation" or "recommendationWhy" or "background" or "summaryNextAction" or "finalAssessment";
        var collection = parts[0] is "metrics" or "reasons" or "summaryConditions" or "summaryRisks" or "onTrack" or "needsAttention" or "timeline" or "findings" or "options" or "risks" or "costs" or "actions" or "missing";
        if (scalar ? parts.Length != 1 : !collection || parts.Length is < 2 or > 3) throw PatchFailure();
        JsonNode parent = current;
        for (var index = 0; index < parts.Length - 1; index++) parent = Child(parent, parts[index]) ?? throw PatchFailure();
        var name = parts[^1]; var existing = Child(parent, name) ?? throw PatchFailure();
        if (existing is JsonObject) throw PatchFailure();
        if (existing is JsonArray)
        {
            if (parts.Length != 3 || parts[0] != "findings" || name is not ("evidenceIds" or "keywords")) throw PatchFailure();
            if (name == "evidenceIds") CheckIds(replacement); else CheckStringArray(replacement);
        }
        else
        {
            var oldValue = existing as JsonValue ?? throw PatchFailure();
            var newValue = replacement as JsonValue ?? throw PatchFailure();
            if (oldValue.TryGetValue<string>(out _)) _ = String(newValue);
            else if (!oldValue.TryGetValue<bool>(out _) || !newValue.TryGetValue<bool>(out _)) throw PatchFailure();
        }
        if (parent is JsonObject obj) obj[name] = replacement!.DeepClone();
        else ((JsonArray)parent)[Index(name, ((JsonArray)parent).Count)] = replacement!.DeepClone();
    }

    private static JsonNode? Child(JsonNode parent, string name) => parent switch
    {
        JsonObject obj => obj.TryGetPropertyValue(name, out var value) ? value : throw PatchFailure(),
        JsonArray array => array[Index(name, array.Count)],
        _ => throw PatchFailure(),
    };
    private static int Index(string text, int count) => text.Length > 0 && (text == "0" || text[0] != '0') && text.All(char.IsAsciiDigit)
        && int.TryParse(text, out var index) && index < count ? index : throw PatchFailure();
    private static JsonArray Array(JsonNode? value) => value is null ? [] : value is JsonArray array ? array : throw PatchFailure();
    private static string String(JsonNode? value) => value is JsonValue item && item.TryGetValue<string>(out var text) ? text : throw PatchFailure();
    private static int Positive(JsonNode? value) => value is JsonValue item && item.TryGetValue<int>(out var number) && number > 0 && item.ToJsonString().All(char.IsAsciiDigit) ? number : throw PatchFailure();
    private static void CheckStringArray(JsonNode? value) { if (value is not JsonArray array) throw PatchFailure(); foreach (var item in array) _ = String(item); }
    private static void CheckIds(JsonNode? value) { if (value is not JsonArray array) throw PatchFailure(); var seen = new HashSet<int>(); foreach (var item in array) if (!seen.Add(Positive(item))) throw PatchFailure(); }
    private static void UniqueNames(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        { var seen = new HashSet<string>(StringComparer.Ordinal); foreach (var property in value.EnumerateObject()) { if (!seen.Add(property.Name)) throw PatchFailure(); UniqueNames(property.Value); } }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) UniqueNames(item);
    }
    private static InvalidOperationException PatchFailure() => new("AI could not apply a safe correction to this report. Your current report and edits are kept.");

    private static void ValidateInput(DecisionReport report, IReadOnlyList<string> issues, IReadOnlyList<(KnowledgeSource Source, string Text)> notes)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(issues);
        ArgumentNullException.ThrowIfNull(notes);
        if (issues.Count == 0 || issues.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException(AIConfig.Message("err.knowledgeReportRevision.chooseTheReportIssuesToCorrect"), nameof(issues));
        if (notes.Count == 0) throw new ArgumentException(AIConfig.Message("err.knowledgeReportRevision.supplyTheCurrentSourceNotes"), nameof(notes));
    }

    private static string Instructions(string question, string sourceDescription = "complete original notes") =>
            AIConfig.Prompt("report.revise", ("sourceDescription", sourceDescription)) +
            KnowledgeReportBuilder.ReportInstructions(question);
}
