using Tern.App.AI;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tern.Workspaces;

namespace Tern.App.Knowledge;

public sealed record KnowledgeCitation(KnowledgeSource Source, string Reason);
public sealed record KnowledgeAnswer(string Answer, string Interpretation, IReadOnlyList<KnowledgeCitation> Citations, bool InsufficientEvidence);
public sealed record KnowledgeTurn(string Question, KnowledgeAnswer Answer);
public sealed record KnowledgeRequest(long Revision, string WorkspaceRoot, string Question, string Operation,
    IReadOnlyList<KnowledgeSource> Sources, string Message)
{
    public AIRequest? Prompt { get; init; }
}

/// <summary>Bounded, memory-only conversation. Scope changes invalidate prepared sends; source text is never persisted here.</summary>
public sealed partial class KnowledgeConversation
{
    // Keeps accents, curly quotes and symbols as one character, so they do not use up the AI's request limit.
    private static readonly JsonSerializerOptions PromptJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };
    private static int MaximumReplyCharacters => AIConfig.Limit("knowledge.replyCharacters");
    private readonly List<KnowledgeTurn> _turns = [];
    public KnowledgeTurn? LastTurn => _turns.Count == 0 ? null : _turns[^1];
    public IReadOnlyList<KnowledgeTurn> Turns => _turns.AsReadOnly();
    public string? WorkspaceRoot { get; private set; }
    public long Revision { get; private set; }

    public void Start(string workspaceRoot)
    {
        WorkspaceRoot = WorkspacePaths.Normalize(workspaceRoot);
        _turns.Clear();
        Revision++;
    }

    public void Clear()
    {
        WorkspaceRoot = null;
        _turns.Clear();
        Revision++;
    }

    /// <summary>Restores only the current task's output for review/share. It is never sent as conversation history.</summary>
    public void RestoreCurrent(string workspaceRoot, KnowledgeTurn? latest)
    {
        Start(workspaceRoot);
        if (latest is not null) _turns.Add(latest);
    }

    public string RetrievalQuestion(string question)
    {
        if (question.Length > KnowledgeLimits.QuestionLength) throw new ArgumentException(AIConfig.Message("err.knowledgeQuestionLength", ("maximum", KnowledgeLimits.QuestionLength.ToString("N0", System.Globalization.CultureInfo.CurrentCulture))), nameof(question));
        return question;
    }

    /// <summary>Asks for better questions. Only the user's words are sent, never note text.</summary>
    private static string LimitText(string key) => AIConfig.Limit(key).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static string SuggestionPrompt(string question) => SuggestionRequest(question).Text;
    public static AIRequest SuggestionRequest(string question) => AIRequest.Create(AIPurpose.SearchSuggestions,
        AIConfig.Prompt("search.suggestions", ("suggestions", LimitText("knowledge.suggestionCount"))), JsonSerializer.Serialize(new { question }, PromptJson));

    /// <summary>Asks what else the question could be called in a note. Only the user's words are sent, never note text or file names.</summary>
    public static string MeaningPrompt(string question) => MeaningRequest(question).Text;
    public static AIRequest MeaningRequest(string question) => AIRequest.Create(AIPurpose.SearchMeaning,
        AIConfig.Prompt("search.meaning", ("terms", LimitText("knowledge.termCount")), ("suggestions", LimitText("knowledge.suggestionCount"))), JsonSerializer.Serialize(new { question }, PromptJson));

    /// <summary>Lets AI choose the notes. It sees each possible note's name and headings, never its text.</summary>
    public static string SelectionPrompt(string question, IReadOnlyList<KnowledgeShortlistNote> shortlist, int maximum, int? sendCharacters = null)
        => SelectionRequest(question, shortlist, maximum, sendCharacters).Text;

    public static AIRequest SelectionRequest(string question, IReadOnlyList<KnowledgeShortlistNote> shortlist, int maximum, int? sendCharacters = null)
    {
        sendCharacters ??= KnowledgeLimits.DefaultSendCharacters;
        var notes = shortlist.Select(note => new { id = note.Id, file = note.RelativePath, title = note.Title, headings = note.Headings }).ToList();
        AIRequest Build() => AIRequest.Create(AIPurpose.NoteSelection,
            AIConfig.Prompt("search.select", ("maximum", maximum.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("related", LimitText("passages.relatedLinks"))), JsonSerializer.Serialize(new { question, notes }, PromptJson));
        var prompt = Build();
        while (prompt.CharacterCount > sendCharacters && notes.Count > 1) { notes.RemoveAt(notes.Count - 1); prompt = Build(); }
        if (prompt.CharacterCount > sendCharacters) throw new InvalidOperationException(AIConfig.Message("err.knowledgeConversation.thisQuestionOrNoteNameIsTooLongForThe"));
        return prompt;
    }

    /// <summary>Reads AI's choice. Anything that is not one of the offered notes is ignored.</summary>
    public static (IReadOnlyList<(KnowledgeShortlistNote Note, string Why)> Chosen, IReadOnlyList<KnowledgeShortlistNote> AlsoRead) ReadSelection(
        string reply, IReadOnlyList<KnowledgeShortlistNote> shortlist, int maximum)
    {
        var start = reply.IndexOf('{'); var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) return ([], []);
        try
        {
            using var document = JsonDocument.Parse(RepairWrappedStrings(reply[start..(end + 1)]), new JsonDocumentOptions { MaxDepth = 5 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("notes", out var list) || list.ValueKind != JsonValueKind.Array) return ([], []);
            var chosen = new List<(KnowledgeShortlistNote, string)>();
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var id) || !SourceNumber(id, out var number)) continue;
                if (shortlist.FirstOrDefault(note => note.Id == number) is not { } note || chosen.Any(pick => pick.Item1.Id == number)) continue;
                var why = item.TryGetProperty("why", out var reason) && reason.ValueKind == JsonValueKind.String
                    ? string.Join(' ', reason.GetString()!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) : "";
                chosen.Add((note, why.Length <= 130 ? why : why[..130].TrimEnd() + "…"));
                if (chosen.Count == maximum) break;
            }
            var also = new List<KnowledgeShortlistNote>();
            if (root.TryGetProperty("alsoRead", out var extra) && extra.ValueKind == JsonValueKind.Array)
                foreach (var item in extra.EnumerateArray())
                    if (SourceNumber(item, out var number) && shortlist.FirstOrDefault(note => note.Id == number) is { } note
                        && chosen.All(pick => pick.Item1.Id != number) && also.All(other => other.Id != number) && also.Count < AIConfig.Limit("passages.relatedLinks")) also.Add(note);
            return (chosen, also);
        }
        catch (JsonException) { return ([], []); }
    }

    /// <summary>Asks for advice after a search or answer found nothing. Only the question and Tern's known reason are sent.</summary>
    public static string RecoveryPrompt(string question, string reason) => RecoveryRequest(question, reason).Text;
    public static AIRequest RecoveryRequest(string question, string reason) => AIRequest.Create(AIPurpose.Recovery,
        AIConfig.Prompt("search.recovery", ("suggestions", LimitText("knowledge.suggestionCount"))), JsonSerializer.Serialize(new { question, reason }, PromptJson));

    public static string? ReadAdvice(string reply)
    {
        var start = reply.IndexOf('{'); var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var document = JsonDocument.Parse(RepairWrappedStrings(reply[start..(end + 1)]), new JsonDocumentOptions { MaxDepth = 4 });
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("advice", out var advice) || advice.ValueKind != JsonValueKind.String) return null;
            var text = string.Join(' ', advice.GetString()!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return text.Length > 0 && text.Length <= AIConfig.Limit("knowledge.adviceCharacters") ? text : null;
        }
        catch (JsonException) { return null; }
    }

    public static IReadOnlyList<string> ReadMeaningTerms(string reply)
    {
        var start = reply.IndexOf('{'); var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) return [];
        try
        {
            using var document = JsonDocument.Parse(RepairWrappedStrings(reply[start..(end + 1)]), new JsonDocumentOptions { MaxDepth = 4 });
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("terms", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!.Trim())
                    .Where(item => item.Length >= AIConfig.Limit("knowledge.termMinCharacters") && item.Length <= AIConfig.Limit("knowledge.termMaxCharacters")).Distinct(StringComparer.OrdinalIgnoreCase).Take(AIConfig.Limit("knowledge.termCount")).ToArray() : [];
        }
        catch (JsonException) { return []; }
    }

    /// <summary>Optional interpreted retrieval wording. The original question remains the answer task.</summary>
    public static string? ReadMeaningQuery(string reply) => ReadMeaningText(reply, "searchQuery", AIConfig.Limit("knowledge.queryCharacters"));
    public static string? ReadMeaningClarification(string reply) => ReadMeaningText(reply, "clarification", AIConfig.Limit("knowledge.clarificationCharacters"));

    private static string? ReadMeaningText(string reply, string name, int maximum)
    {
        var start = reply.IndexOf('{'); var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var document = JsonDocument.Parse(RepairWrappedStrings(reply[start..(end + 1)]), new JsonDocumentOptions { MaxDepth = 4 });
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty(name, out var value)
                || value.ValueKind != JsonValueKind.String) return null;
            var text = string.Join(' ', value.GetString()!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return text.Length > 0 && text.Length <= maximum && !text.Any(char.IsControl) ? text : null;
        }
        catch (JsonException) { return null; }
    }

    public static IReadOnlyList<string> ReadSuggestions(string reply)
    {
        var start = reply.IndexOf('{'); var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) return [];
        try
        {
            using var document = JsonDocument.Parse(RepairWrappedStrings(reply[start..(end + 1)]), new JsonDocumentOptions { MaxDepth = 4 });
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("questions", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!.Trim())
                    .Where(item => item.Length >= AIConfig.Limit("knowledge.suggestionMinCharacters") && item.Length <= AIConfig.Limit("knowledge.suggestionMaxCharacters")).Distinct(StringComparer.OrdinalIgnoreCase).Take(AIConfig.Limit("knowledge.suggestionCount")).ToArray() : [];
        }
        catch (JsonException) { return []; }
    }

    public KnowledgeRequest Prepare(string question, string operation, IReadOnlyList<KnowledgeSource> sources, KnowledgeLimits limits)
    {
        var message = Compose(question, operation, sources, limits, source => source.Excerpt);
        if (message.CharacterCount > limits.SendCharacters)
            throw new InvalidOperationException(AIConfig.Message("err.knowledgeConversation.theReviewedRequestIsLargerThanThisAiConnectionAccepts"));
        return new(Revision, WorkspaceRoot!, question, operation, sources.ToArray(), message.Text) { Prompt = message };
    }

    /// <summary>A request for the ticked notes. Its message holds their best sections when those fit. KnowledgeReader adds full note text when it sends.</summary>
    public KnowledgeRequest PrepareReading(string question, string operation, IReadOnlyList<KnowledgeSource> sources, KnowledgeLimits limits)
    {
        var message = Compose(question, operation, sources, limits, source => source.Excerpt);
        return new(Revision, WorkspaceRoot!, question, operation, sources.ToArray(), message.CharacterCount <= limits.SendCharacters ? message.Text : "")
            { Prompt = message.CharacterCount <= limits.SendCharacters ? message : null };
    }

    /// <summary>One request holding the full text of every ticked note, or null when it does not fit.</summary>
    internal KnowledgeRequest? PrepareWhole(KnowledgeRequest request, IReadOnlyList<(KnowledgeSource Source, string Text)> notes, KnowledgeLimits limits, int sendCharacters)
    {
        var text = notes.ToDictionary(note => note.Source.Id, note => note.Text);
        var message = Compose(request.Question, request.Operation, request.Sources, limits, source => text.GetValueOrDefault(source.Id, source.Excerpt));
        return message.CharacterCount <= sendCharacters ? request with { Message = message.Text, Prompt = message } : null;
    }

    /// <summary>The final request after notes were read in parts. It carries the facts instead of the note text.</summary>
    internal KnowledgeRequest? PrepareFromFacts(KnowledgeRequest request, string facts, KnowledgeLimits limits, int sendCharacters)
    {
        var message = Compose(request.Question, request.Operation, request.Sources, limits, _ => null, facts);
        return message.CharacterCount <= sendCharacters ? request with { Message = message.Text, Prompt = message } : null;
    }

    internal int FactsRoom(KnowledgeRequest request, KnowledgeLimits limits, int sendCharacters) =>
        Math.Max(1, sendCharacters - Compose(request.Question, request.Operation, request.Sources, limits, _ => null, "").CharacterCount);

    /// <summary>A separate current-task review, with a draft and explicit evidence rather than conversation history.</summary>
    public AIRequest ReviewRequest(KnowledgeRequest request, KnowledgeAnswer draft, string material)
    {
        RequireCurrent(request);
        var instructions = AIConfig.Prompt("answer.review");
        var context = JsonSerializer.Serialize(new
        {
            question = request.Question,
            currentDraft = new
            {
                answer = draft.Answer, interpretation = draft.Interpretation, insufficientEvidence = draft.InsufficientEvidence,
                sources = draft.Citations.Select(citation => new { id = citation.Source.Id, reason = citation.Reason }),
            },
            suppliedSources = request.Sources.Select(source => new { id = source.Id, title = source.Title, relativePath = source.RelativePath }),
        }, PromptJson);
        return AIRequest.Create(AIPurpose.AnswerReview, instructions + KnowledgeReportBuilder.VersionRangeRules(request.Question),
            AIConfig.Prompt("answer.reviewInput", ("context", context), ("material", material)));
    }

    private AIRequest Compose(string question, string operation, IReadOnlyList<KnowledgeSource> sources, KnowledgeLimits limits, Func<KnowledgeSource, string?> body, string? facts = null)
    {
        limits.Validate();
        if (WorkspaceRoot is null) throw new InvalidOperationException(AIConfig.Message("err.knowledgeConversation.chooseAnAuthorizedWorkspaceFirst"));
        if (string.IsNullOrWhiteSpace(question) || question.Length > KnowledgeLimits.QuestionLength) throw new ArgumentException(AIConfig.Message("err.knowledgeQuestionLength", ("maximum", KnowledgeLimits.QuestionLength.ToString("N0", System.Globalization.CultureInfo.CurrentCulture))), nameof(question));
        if (operation.Length > KnowledgeLimits.OperationLength) throw new ArgumentException(AIConfig.Message("err.knowledgeConversation.chooseASupportedWritingOperation"), nameof(operation));
        if (sources.Count is 0 || sources.Select(source => source.Id).Distinct().Count() != sources.Count
            || sources.Any(source => source.Id < 1 || !WorkspacePaths.Comparer.Equals(source.WorkspaceRoot, WorkspaceRoot)))
            throw new InvalidOperationException(AIConfig.Message("err.knowledgeConversation.reviewABoundedSelectionOfSourcesFromThisConversationS"));
        var instruction = AIConfig.Prompt("answer.compose");
        return AIRequest.Create(AIPurpose.Answer, instruction + KnowledgeReportBuilder.VersionRangeRules(question), JsonSerializer.Serialize(new
        {
            operation, question,
            evidence = sources.Select(source => new
            {
                id = source.Id, title = source.Title, relativePath = source.RelativePath,
                heading = source.Heading, line = source.Line, documentedDate = source.DocumentedDate,
                fileLastSaved = source.FileSavedUtc?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), excerpt = body(source)
            }),
            factsFromNotes = facts,
        }, PromptJson));
    }

    public KnowledgeAnswer ReadAnswer(string reply, KnowledgeRequest request)
    {
        RequireCurrent(request);
        if (reply.Length > MaximumReplyCharacters) throw new InvalidOperationException(AIConfig.Message("err.knowledgeConversation.theModelResponseExceedsTheAssistantLimit"));
        // Models sometimes add a sentence or a code fence around the JSON.
        var start = reply.IndexOf('{'); var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) throw new InvalidOperationException(AIConfig.Message("err.knowledgeConversation.theAiReplyWasNotInTheFormatTernCan"));
        using var document = ParseReply(reply[start..(end + 1)]);
        var root = document.RootElement;
        // "Not in these notes" is a valid result and needs no answer text or note list.
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("insufficientEvidence", out var notFound) && notFound.ValueKind == JsonValueKind.True)
        {
            var gap = root.TryGetProperty("answer", out var gapText) && gapText.ValueKind == JsonValueKind.String
                ? NoteMarkersToCitations(gapText.GetString()!) : "";
            if (CitationPattern().IsMatch(gap))
                throw new InvalidOperationException(AIConfig.Message("err.knowledgeConversation.unsupportedGapCitation"));
            return new(gap, "", [], true);
        }
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("answer", out var answer) || answer.ValueKind != JsonValueKind.String
            || !root.TryGetProperty("sources", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException(AIConfig.Message("err.knowledgeConversation.theAnswerWasNotInAFormatTernCanCheck"));
        var text = NoteMarkersToCitations(answer.GetString()!);
        if (CitationPattern().Replace(text, "").Trim().Trim('-', '*', '•').Trim().Length == 0)
            throw new InvalidOperationException(AIConfig.Message("err.knowledgeConversation.theAiReturnedAnEmptyAnswerPleaseTryAgain"));
        var interpretation = root.TryGetProperty("interpretation", out var synthesis) && synthesis.ValueKind == JsonValueKind.String ? NoteMarkersToCitations(synthesis.GetString()!) : "";
        var citations = new List<KnowledgeCitation>();
        var sourcesById = new Dictionary<int, KnowledgeSource>(request.Sources.Count);
        foreach (var source in request.Sources) sourcesById.TryAdd(source.Id, source);
        var citedIds = new HashSet<int>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var id) || !SourceNumber(id, out var number)
                || !sourcesById.TryGetValue(number, out var source))
                throw new InvalidOperationException(AIConfig.Message("err.knowledgeConversation.theAnswerMentionedANoteYouDidNotSelectPlease"));
            if (!citedIds.Add(number)) continue;
            var why = item.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null;
            citations.Add(new(source, string.IsNullOrWhiteSpace(why) ? "Used in this answer" : why));
        }
        // Inline-only citations follow the explicit source list, in first-mention order.
        foreach (Match match in CitationPattern().Matches(text + "\n" + interpretation))
            foreach (var part in match.Value.Trim('[', ']').Split(','))
            {
                if (!int.TryParse(part.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number))
                    throw new InvalidOperationException(AIConfig.Message("err.knowledgeConversation.theAnswerWasNotInAFormatTernCanCheck"));
                if (!citedIds.Add(number)) continue;
                if (!sourcesById.TryGetValue(number, out var cited))
                    throw new InvalidOperationException(AIConfig.Message("err.knowledgeConversation.theAnswerMentionedANoteYouDidNotSelectPlease"));
                citations.Add(new(cited, "Used in this answer"));
            }
        if (citations.Count == 0) throw new InvalidOperationException(AIConfig.Message("err.knowledgeConversation.theAnswerDidNotSayWhichNotesItUsedPlease"));
        return new(text, interpretation, citations, false);
    }

    /// <summary>Facts read in parts carry [Note N]. In an answer it is a citation, so it gets the same check and is never shown to the reader.</summary>
    internal static string NoteMarkersToCitations(string text) => NoteMarker().Replace(text, match =>
        "[" + string.Join(", ", match.Groups[1].Captures.Select(capture => capture.Value)) + "]");

    private static Regex NoteMarker() => NoteMarkerRegex;
    private static readonly Regex NoteMarkerRegex = new(@"\[Notes?\s+(\d+)(?:\s*,\s*(?:Notes?\s+)?(?<1>\d+)(?=\s*[,\]:]))*(?:[:,][^\]\r\n]*)?\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    /// <summary>Models sometimes write a note number as text. Reading it must not fail with a technical error.</summary>
    internal static bool SourceNumber(JsonElement id, out int number)
    {
        number = 0;
        return id.ValueKind switch
        {
            JsonValueKind.Number => id.TryGetInt32(out number),
            JsonValueKind.String => int.TryParse(id.GetString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out number),
            _ => false,
        };
    }

    private static JsonDocument ParseReply(string json)
    {
        try { return JsonDocument.Parse(RepairWrappedStrings(json), new JsonDocumentOptions { MaxDepth = 8 }); }
        catch (JsonException)
        { throw new InvalidOperationException(AIConfig.Message("err.knowledgeConversation.theAiReplyWasNotInTheFormatTernCan")); }
    }

    /// <summary>Command-line AI tools can hard-wrap long lines. A raw line break is never valid inside a JSON string.</summary>
    internal static string RepairWrappedStrings(string json)
    {
        var result = new System.Text.StringBuilder(json.Length);
        var inString = false;
        for (var index = 0; index < json.Length; index++)
        {
            var current = json[index];
            if (inString && current == '\\' && index + 1 < json.Length)
            {
                result.Append(current).Append(json[++index]);
                continue;
            }
            if (current == '"') inString = !inString;
            if (inString && current is '\r' or '\n')
            {
                if (current == '\r' && index + 1 < json.Length && json[index + 1] == '\n') index++;
                if (result.Length > 0 && result[^1] != ' ') result.Append(' ');
                continue;
            }
            result.Append(current);
        }
        return result.ToString();
    }

    public void Commit(KnowledgeRequest request, KnowledgeAnswer answer, KnowledgeLimits limits)
    {
        RequireCurrent(request);
        limits.Validate();
        _turns.Clear();
        _turns.Add(new(request.Question, answer));
        Revision++;
    }

    public bool IsCurrent(KnowledgeRequest request) =>
        request.Revision == Revision && WorkspaceRoot is not null && WorkspacePaths.Comparer.Equals(request.WorkspaceRoot, WorkspaceRoot);

    private void RequireCurrent(KnowledgeRequest request)
    {
        if (!IsCurrent(request)) throw new InvalidOperationException(AIConfig.Message("err.knowledgeConversation.theConversationOrScopeChangedReviewSourcesAgain"));
    }

    // One note [1] or several [1, 2]. Other bracketed text such as [2026 plan] is ordinary wording.
    [GeneratedRegex(@"\[\d+(?:\s*,\s*\d+)*\]", RegexOptions.CultureInvariant)]
    private static partial Regex CitationPattern();
}
