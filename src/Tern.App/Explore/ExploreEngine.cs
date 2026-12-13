using System.Text.Json;
using Tern.App.AI;
using Tern.App.Shell;
using Tern.Search;
using Tern.Workspaces;

namespace Tern.App.Explore;

/// <summary>One searchable root: an open workspace and an optional folder inside it ("" means the whole workspace).</summary>
public sealed record ExploreTarget(WorkspaceSession Session, string Prefix);

public sealed record ExploreCandidate(string Path, string RelativePath, string Title, string Snippet, int Line, int KeywordRank, int MatchedTerms,
    IReadOnlyList<string>? Words = null, int TermsAsked = 0, bool InTitle = false, int Covered = 0)
{
    /// <summary>Share of the question's own words found in this file, 0-100. This is evidence from Tern's index, not a guess.</summary>
    public int Coverage => TermsAsked <= 0 ? 0 : (int)Math.Round(100.0 * Math.Min(TermsAsked, Covered) / TermsAsked);
}

/// <param name="Score">0-100 from the AI, or null when the file is shown in Tern's keyword order.</param>
public sealed record ExploreResult(ExploreCandidate Candidate, int? Score, string Reason)
{
    public int? SourceId { get; init; }
}

/// <param name="Warnings">Plain-language problems met while searching, such as an unreadable index. Results are still returned.</param>
public sealed record ExploreSearch(IReadOnlyList<ExploreCandidate> Candidates, IReadOnlyList<string> Warnings)
{
    /// <summary>The words that were really searched, after words that match most files were set aside.</summary>
    public IReadOnlyList<string> Terms { get; init; } = [];
}

public sealed record ExploreAnswer(string Answer, IReadOnlyList<ExploreResult> Ranked);

/// <summary>Operations available through the selected writer for this search.</summary>
public sealed record ExploreAIPlan(bool CanRank, bool CanExpand)
{
    public static ExploreAIPlan From(Func<AIPurpose, bool> available)
    {
        bool canRank = available(AIPurpose.ExploreRanking);
        return new(canRank, canRank && available(AIPurpose.SearchMeaning));
    }
}

/// <summary>
/// Hybrid retrieval: Tern's own index finds candidates in milliseconds, and the AI only sees a short list.
/// Every method here is local except the request builders, which only describe what would be sent.
/// </summary>
public static partial class ExploreEngine
{
    public static int MaxTerms => AIConfig.Limit("explore.maxTerms");
    public static int RankCandidates => AIConfig.Limit("explore.rankCandidates");
    public static int MaxResults => AIConfig.Limit("explore.maxResults");
    private static int PerTermLimit => AIConfig.Limit("explore.perTermLimit");
    private static int SnippetLength => AIConfig.Limit("explore.snippetLength");
    private static double Rrf => AIConfig.Limit("explore.rrf");
    private static int MaxQueryWords => AIConfig.Limit("explore.maxQueryWords");
    private static int CommonFloor => AIConfig.Limit("explore.commonFloor");
    private static double CommonShare => AIConfig.Limit("explore.commonSharePercent") / 100.0;

    private static readonly JsonSerializerOptions Compact = new() { WriteIndented = false };

    public static IReadOnlyList<string> ExtractTerms(string? text, int? max = null)
    {
        // A version such as 1.0.3 is one search word, not the loose digits 1, 0 and 3.
        var words = QueryParser.Parse(text).Positive.SelectMany(clause =>
            clause.Words.Count > 1 && clause.Words.All(w => w.All(char.IsDigit)) ? [string.Join('.', clause.Words)] : clause.Words);
        return [.. words.Where(w => w.Length >= 2).Distinct(StringComparer.Ordinal).OrderByDescending(w => w.Length).Take(max ?? MaxTerms)];
    }

    /// <summary>
    /// Keyword search across the targets. Every question word is searched on its own first. A word that matches most files (or more than one page of them)
    /// carries no signal in this folder, so it is dropped whenever a rarer word remains. This uses document frequency in addition to filtering ordinary question words.
    /// Reciprocal-rank fusion rewards files supported by multiple result lists.
    /// </summary>
    public static ExploreSearch KeywordSearch(IReadOnlyList<ExploreTarget> targets, string question,
        IReadOnlyCollection<string>? extraTerms = null, int? limit = null, CancellationToken cancellationToken = default)
    {
        var asked = ExtractTerms(question, MaxQueryWords).Where(word => !Knowledge.KnowledgeRetrieval.IsQuestionStopWord(word)).ToArray();
        var questionPhrase = " " + string.Join(' ', Tokenizer.Words(question)) + " ";
        var warnings = new List<string>();
        var singles = new Dictionary<string, List<SearchHit>>(StringComparer.OrdinalIgnoreCase);
        var more = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<SearchHit> Run(string query)
        {
            var hits = new List<SearchHit>();
            foreach (var target in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = target.Session.Search(query, PerTermLimit, 0, cancellationToken, SnippetLength, target.Prefix);
                if (page.Error is { } problem && !warnings.Contains(problem)) warnings.Add(problem);
                hits.AddRange(page.Hits);
                if (page.HasMore) more.Add(query);
            }
            return hits;
        }
        foreach (var word in asked) singles[word] = Run(word);

        var universe = targets.All(t => string.IsNullOrEmpty(t.Prefix))
            ? targets.Select(t => t.Session).Distinct().Sum(session => session.Graph.DocumentCount)
            : singles.Values.SelectMany(h => h.Select(x => x.Path)).Distinct(WorkspacePaths.Comparer).Count();
        bool Common(string word) => more.Contains(word) || (universe >= CommonFloor && singles[word].Count >= CommonShare * universe);
        // A missing subject is still part of the question. Removing it here makes
        // a document containing only the remaining word look like a full match.
        var informative = asked.Where(word => !Common(word)).ToArray();
        var terms = (informative.Length > 0 ? informative : asked).Take(MaxTerms).ToList();
        var extra = extraTerms is null ? [] : ExtractTerms(string.Join(' ', extraTerms), MaxTerms).Where(t => !terms.Contains(t, StringComparer.OrdinalIgnoreCase)).ToArray();
        foreach (var word in extra) singles[word] = Run(word);

        var queries = new List<(string Query, string? Word)>();
        if (terms.Count > 1) queries.Add((string.Join(' ', terms), null));
        queries.AddRange(terms.Concat(extra).Select(word => (word, (string?)word)));

        var fused = new Dictionary<string, Fused>(WorkspacePaths.Comparer);
        var rankOffset = Rrf;
        foreach (var (query, word) in queries)
        {
            var hits = word is not null && singles.TryGetValue(word, out var known) ? known : Run(query);
            for (var rank = 0; rank < hits.Count; rank++)
            {
                var hit = hits[rank];
                if (!fused.TryGetValue(hit.Path, out var entry)) fused[hit.Path] = entry = new Fused(hit);
                entry.Score += 1.0 / (rankOffset + rank);
                entry.Terms++;
                if (word is not null) entry.Words.Add(word);
                if (hit.Score > entry.Hit.Score) entry.Hit = hit;
            }
        }

        int MatchingHeadingLength(SearchHit hit)
        {
            var length = 0;
            foreach (var target in targets)
            {
                if (target.Session.Graph.GetDocument(hit.Path) is not { } document) continue;
                foreach (var heading in document.Headings)
                {
                    if (heading.Text.Length > question.Length + 8) continue;
                    var words = Tokenizer.Words(heading.Text);
                    if (words.Count >= 2 && words.Any(word => !Knowledge.KnowledgeRetrieval.IsQuestionStopWord(word)) &&
                        questionPhrase.Contains(" " + string.Join(' ', words) + " ", StringComparison.Ordinal))
                        length = Math.Max(length, words.Count);
                }
            }
            return length;
        }

        // Common words can form a distinctive heading together. Search the heading index when
        // a broad body query drops a term or exhausts its page, retaining only exact heading evidence.
        var commonWords = asked.Where(word => more.Contains(word) || !terms.Contains(word) && Common(word)).ToArray();
        foreach (var word in commonWords)
        {
            foreach (var hit in Run("heading:" + word))
            {
                if (fused.ContainsKey(hit.Path)) continue;
                cancellationToken.ThrowIfCancellationRequested();
                var length = MatchingHeadingLength(hit);
                if (length > 0) fused.Add(hit.Path, new Fused(hit) { HeadingPhraseLength = length });
            }
        }

        // Evidence check: a word also counts when it really appears (whole word or its ending, such as "feature" in "features")
        // in the title, path or excerpt.
        foreach (var f in fused.Values)
        {
            var title = Tokenizer.Words(f.Hit.Title).ToHashSet(StringComparer.Ordinal);
            var file = Tokenizer.Words(System.IO.Path.GetFileNameWithoutExtension(f.Hit.RelativePath)).ToHashSet(StringComparer.Ordinal);
            var path = Tokenizer.Words(f.Hit.RelativePath).ToHashSet(StringComparer.Ordinal);
            foreach (var word in terms.Concat(extra))
            {
                if (title.Contains(word) || file.Contains(word)) f.TitleWords.Add(word);
                if (f.TitleWords.Contains(word) || path.Contains(word) || Contains(f.Hit.Snippet, word)) f.Words.Add(word);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (f.HeadingPhraseLength == 0) f.HeadingPhraseLength = MatchingHeadingLength(f.Hit);
            f.InTitle = terms.Any(f.TitleWords.Contains);
            f.Covered = terms.Count(f.Words.Contains);
        }

        // A match in a title and a match anywhere in a hit each contribute the information
        // content of that event in this candidate set. Neither field has a fixed multiplier.
        var bodyFrequency = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var titleFrequency = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var hit in fused.Values)
        {
            foreach (var word in hit.Words) bodyFrequency[word] = bodyFrequency.GetValueOrDefault(word) + 1;
            foreach (var word in hit.TitleWords) titleFrequency[word] = titleFrequency.GetValueOrDefault(word) + 1;
        }
        double Information(int frequency) => frequency == 0 ? 0 : Math.Log(1 + (double)fused.Count / frequency);
        var weights = terms.Select(term => (Term: term, Body: Information(bodyFrequency.GetValueOrDefault(term)),
            Title: Information(titleFrequency.GetValueOrDefault(term)))).ToArray();
        foreach (var hit in fused.Values)
        {
            foreach (var (term, body, title) in weights)
            {
                if (hit.Words.Contains(term)) hit.Evidence += body;
                if (hit.TitleWords.Contains(term)) hit.Evidence += title;
            }
        }

        // A copy (a build folder, a backup, a vendored duplicate) repeats the same text under a deeper path. The shallowest file keeps its rank; its copies are demoted, never hidden.
        foreach (var group in fused.Values.GroupBy(f => (File: System.IO.Path.GetFileName(f.Hit.RelativePath).ToUpperInvariant(), Excerpt: Fingerprint(f.Hit))).Where(g => g.Count() > 1))
        {
            var original = group.OrderBy(f => Depth(f.Hit.RelativePath)).ThenBy(f => f.Hit.RelativePath.Length).ThenBy(f => f.Hit.RelativePath, WorkspacePaths.Comparer).First();
            foreach (var copy in group.Where(f => !ReferenceEquals(f, original)))
            {
                copy.IsCopy = true;
                copy.Evidence = Math.Min(copy.Evidence, original.Evidence);
            }
        }
        var candidates = fused.Values.OrderByDescending(f => f.HeadingPhraseLength).ThenByDescending(f => f.Evidence).ThenBy(f => f.IsCopy).ThenByDescending(f => f.Covered).ThenByDescending(f => f.Score).ThenBy(f => f.Hit.RelativePath, WorkspacePaths.Comparer).Take(Math.Clamp(limit ?? MaxResults, 1, MaxResults))
            .Select((f, i) => new ExploreCandidate(f.Hit.Path, f.Hit.RelativePath, f.Hit.Title, f.Hit.Snippet, f.Hit.Line, i + 1, f.Terms,
                [.. terms.Concat(extra).Where(f.Words.Contains)], terms.Count, f.InTitle, f.Covered)).ToArray();
        return new ExploreSearch(candidates, warnings) { Terms = [.. terms, .. extra] };
    }

    private static int Depth(string path) => path.Count(c => c is '/' or '\\');

    private static string Fingerprint(SearchHit hit) =>
        string.Join(' ', (hit.Title + " " + hit.Snippet).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    /// <summary>Keyword order shown as-is, used before AI arrives or whenever AI ranking is not available.</summary>
    public static IReadOnlyList<ExploreResult> Unranked(IEnumerable<ExploreCandidate> candidates) =>
        [.. candidates.Select(c => new ExploreResult(c, null, ""))];

    public static AIRequest BuildExpandRequest(string question) => AIRequest.Create(AIPurpose.SearchMeaning,
        AIConfig.Prompt("explore.expand", ("maxTerms", MaxTerms.ToString(System.Globalization.CultureInfo.InvariantCulture))),
        question);

    public static AIRequest BuildRankRequest(string question, IReadOnlyList<ExploreCandidate> candidates) => AIRequest.Create(AIPurpose.ExploreRanking,
        AIConfig.Prompt("explore.rank", ("maxScore", AIConfig.Limit("explore.maxScore").ToString(System.Globalization.CultureInfo.InvariantCulture))),
        JsonSerializer.Serialize(new
        {
            question,
            files = candidates.Take(RankCandidates).Select((c, i) => new { id = i + 1, file = c.RelativePath, title = c.Title, matchedWords = c.Words ?? [], excerpt = c.Snippet }),
        }, Compact));

    public static IReadOnlyList<string> ParseTerms(string reply)
    {
        using var document = JsonDocument.Parse(StripFence(reply));
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("terms", out var terms) || terms.ValueKind != JsonValueKind.Array)
            return [];
        var words = terms.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString());
        return ExtractTerms(string.Join(' ', words), MaxTerms);
    }

    /// <summary>Applies the AI ranking to the candidates it saw. Unknown ids are ignored; unranked files keep keyword order after the ranked ones.</summary>
    public static ExploreAnswer ParseRanking(string reply, IReadOnlyList<ExploreCandidate> candidates)
    {
        using var document = JsonDocument.Parse(StripFence(reply));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidOperationException(AIConfig.Message("err.aiUnexpected"));
        var seen = new HashSet<int>();
        var ranked = new List<ExploreResult>();
        var supportedIds = new HashSet<int>();
        if (root.TryGetProperty("ranking", out var ranking) && ranking.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in ranking.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number
                    || !id.TryGetInt32(out var number) || number < 1 || number > Math.Min(candidates.Count, RankCandidates) || !seen.Add(number)) continue;
                var score = entry.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetDouble(out var d) ? (int)Math.Clamp(Math.Round(d), 0, AIConfig.Limit("explore.maxScore")) : 0;
                var reason = entry.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? Trim(r.GetString(), AIConfig.Limit("explore.reasonCut")) : "";
                var candidate = candidates[number - 1];
                ranked.Add(new ExploreResult(candidate, score, reason) { SourceId = number });
                if (score > 0 && entry.TryGetProperty("quote", out var quote) && quote.ValueKind == JsonValueKind.String
                    && quote.GetString()?.Trim() is { Length: > 0 } passage
                    && (candidate.Snippet.Contains(passage, StringComparison.Ordinal) || candidate.Title.Contains(passage, StringComparison.Ordinal)))
                    supportedIds.Add(number);
            }
        }

        var ordered = ranked.OrderByDescending(r => r.Score).ThenBy(r => r.Candidate.KeywordRank).ToList();
        ordered.AddRange(candidates.Where((c, i) => !seen.Contains(i + 1)).Select(c => new ExploreResult(c, null, "")));
        if (root.TryGetProperty("insufficientEvidence", out var insufficient) && insufficient.ValueKind == JsonValueKind.True)
            return new ExploreAnswer(AIConfig.Message("err.exploreInsufficientEvidence"), ordered);
        var answer = root.TryGetProperty("answer", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString()?.Trim() ?? "" : "";
        if (answer.Length > AIConfig.Limit("explore.answerCut"))
            return new ExploreAnswer(AIConfig.Message("err.exploreUnsupportedCitation"), ordered);
        var citations = NumericCitations().Matches(answer);
        if (answer.Length > 0 && citations.Count == 0)
            return new ExploreAnswer(AIConfig.Message("err.exploreUnsupportedCitation"), ordered);
        foreach (System.Text.RegularExpressions.Match citation in citations)
        {
            foreach (System.Text.RegularExpressions.Capture id in citation.Groups["id"].Captures)
                if (!int.TryParse(id.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) || !supportedIds.Contains(number))
                    return new ExploreAnswer(AIConfig.Message("err.exploreUnsupportedCitation"), ordered);
        }
        return new ExploreAnswer(answer, ordered);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\[\s*(?<id>[0-9]+)(?:\s*,\s*(?<id>[0-9]+))*\s*\]", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex NumericCitations();

    private static string Trim(string? text, int max)
    {
        var value = (text ?? "").Trim();
        return value.Length <= max ? value : value[..max].TrimEnd() + "…";
    }

    private static string StripFence(string reply)
    {
        var json = reply.Trim();
        if (json.StartsWith("```", StringComparison.Ordinal) && json.EndsWith("```", StringComparison.Ordinal) && json.IndexOf('\n') is var newline && newline >= 0)
            json = json[(newline + 1)..^3];
        return json;
    }

    /// <summary>True when the word appears as a whole word or as the start of one (so "feature" finds "features", but "in" never finds "beginner").</summary>
    public static bool Contains(string? text, string word)
    {
        if (string.IsNullOrEmpty(text) || word.Length == 0) return false;
        for (var at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
            if ((at == 0 || !char.IsLetterOrDigit(text[at - 1])) && !(char.IsDigit(word[^1]) && at + word.Length < text.Length && char.IsDigit(text[at + word.Length]))) return true;
        return false;
    }

    private sealed class Fused(SearchHit hit)
    {
        public SearchHit Hit = hit;
        public double Score;
        public int Terms;
        public int HeadingPhraseLength;
        public int Covered;
        public bool InTitle;
        public bool IsCopy;
        public double Evidence;
        public HashSet<string> TitleWords = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Words = new(StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>Resolves the folder a user picked to the open workspace that contains it.</summary>
public static class ExploreScope
{
    /// <summary>Null when the folder is not inside any open workspace. The deepest (nested) workspace wins.</summary>
    public static ExploreTarget? Resolve(IEnumerable<WorkspaceSession> open, string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        var full = WorkspacePaths.Normalize(folder);
        var owner = open.Where(s => IsInside(s.Root, full)).OrderByDescending(s => s.Root.Length).FirstOrDefault();
        if (owner is null) return null;
        var relative = Path.GetRelativePath(owner.Root, full).Replace('\\', '/');
        return new ExploreTarget(owner, relative == "." ? "" : relative);
    }

    /// <summary>The whole workspace plus any other open workspace that sits inside its folder.</summary>
    public static IReadOnlyList<ExploreTarget> WholeWorkspace(IEnumerable<WorkspaceSession> open, WorkspaceSession workspace) =>
        [.. open.Where(s => ReferenceEquals(s, workspace) || IsInside(workspace.Root, s.Root)).Select(s => new ExploreTarget(s, ""))];

    public static bool IsInside(string root, string path)
    {
        var r = WorkspacePaths.Normalize(root).TrimEnd('\\', '/');
        var p = WorkspacePaths.Normalize(path).TrimEnd('\\', '/');
        return WorkspacePaths.Comparer.Equals(r, p)
            || p.StartsWith(r + Path.DirectorySeparatorChar, WorkspacePaths.IsCaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }
}
