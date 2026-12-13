using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Tern.App.Shell;
using Tern.App.AI;
using Tern.Markdown;
using Tern.Search;
using Tern.Workspaces;

namespace Tern.App.Knowledge;

/// <summary>SendCharacters always comes from the selected AI connection. Notes are limited by the per-question total, not by a note count.</summary>
public sealed record KnowledgeLimits
{
    public KnowledgeLimits(int? Sources = null, int? ExcerptCharacters = null, int? SendCharacters = null,
        int? ConversationTurns = null, int? SourceCharacters = null)
    {
        this.Sources = Sources ?? Math.Clamp(AIConfig.Limit("knowledge.sources"), 1, MaximumListedNotes);
        this.ExcerptCharacters = ExcerptCharacters ?? AIConfig.Limit("knowledge.excerptCharacters");
        this.SendCharacters = SendCharacters ?? DefaultSendCharacters;
        this.ConversationTurns = ConversationTurns ?? AIConfig.Limit("knowledge.conversationTurns");
        this.SourceCharacters = SourceCharacters ?? AIConfig.Limit("knowledge.sourceCharacters");
    }

    public int Sources { get; init; }
    public int ExcerptCharacters { get; init; }
    public int SendCharacters { get; init; }
    public int ConversationTurns { get; init; }
    public int SourceCharacters { get; init; }

    /// <summary>How many notes start ticked from local search. People can tick more; only what they keep ticked is ever sent.</summary>
    public static int SuggestedNotes => AIConfig.Limit("knowledge.suggestedNotes");
    public const int MaximumListedNotes = 40;
    public static int DefaultSendCharacters => AIConfig.Limit("sendCharacters.default");
    public static int MinimumSendCharacters => AIConfig.Limit("sendCharacters.min");
    public static int MaximumSendCharacters => AIConfig.Limit("sendCharacters.max");
    // These are also bounds of the persisted Explore checkpoint format.
    public const int StoredQuestionLength = 1500, StoredOperationLength = 120;
    public static int QuestionLength => Math.Min(StoredQuestionLength, AIConfig.Limit("knowledge.questionLength"));
    public static int OperationLength => Math.Min(StoredOperationLength, AIConfig.Limit("knowledge.operationLength"));
    public const int MaximumQuestionCharacters = 1_000_000;

    public void Validate()
    {
        if (Sources is < 1 or > MaximumListedNotes || ExcerptCharacters < 1 || SendCharacters < MinimumSendCharacters || SendCharacters > MaximumSendCharacters
            || ConversationTurns < 1 || SourceCharacters < 1)
            throw new ArgumentOutOfRangeException(nameof(KnowledgeLimits), "Assistant limits are outside their supported bounds.");
    }
}

public sealed record KnowledgeSource(int Id, string WorkspaceRoot, string Path, string RelativePath, string Title,
    string? Heading, int Line, string Excerpt, string ContentDigest, IReadOnlyList<string> Tags)
{
    /// <summary>Tern thinks this note fits the question, so it starts ticked.</summary>
    public bool Recommended { get; init; } = true;
    /// <summary>A release date written in the note. This is never the file's saved date.</summary>
    public string? DocumentedDate { get; init; }
    /// <summary>When the file was last saved on this computer. Only set for questions about recent changes.</summary>
    public DateTime? FileSavedUtc { get; init; }
    /// <summary>AI's short reason for choosing this note.</summary>
    public string? WhyChosen { get; init; }
}

/// <summary>A possible note as AI sees it when choosing: its name and headings, never its text.</summary>
public sealed record KnowledgeShortlistNote(int Id, string Path, string RelativePath, string Title, IReadOnlyList<string> Headings);

public sealed record KnowledgeRelatedNote(string Path, string RelativePath, string Title, string Relationship);

public sealed record KnowledgeSearchResult(IReadOnlyList<KnowledgeSource> Sources,
    IReadOnlyList<KnowledgeRelatedNote> Related, IReadOnlyList<string> Notices)
{
    public KnowledgeCoverage Coverage { get; init; } = KnowledgeCoverage.Unknown;
    /// <summary>Possible notes for AI to choose from, including ones local search was unsure about.</summary>
    public IReadOnlyList<KnowledgeShortlistNote> Shortlist { get; init; } = [];
}

/// <summary>Local retrieval only. Indexed hits are candidates; every excerpt is read from the current authorized source.</summary>
public sealed class KnowledgeRetrieval
{
    internal static bool IsQuestionStopWord(string word) => StopWords.Contains(word);

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "and", "or", "is", "are", "was", "were", "be", "been", "being", "to", "of", "for", "in", "on",
        "at", "by", "with", "from", "about", "what", "which", "who", "where", "when", "why", "how", "do", "does", "did",
        "can", "could", "would", "should", "please", "tell", "me", "my", "our", "your", "notes", "note", "this", "that",
        "these", "those", "it", "its", "they", "their", "we", "you", "i", "summarize", "explain", "compare"
    };

    /// <param name="meaningTerms">Other words for the question's meaning, suggested by AI from the question alone.</param>
    public Task<KnowledgeSearchResult> SearchAsync(WorkspaceSession workspace, string question, KnowledgeLimits limits,
        CancellationToken token = default, IProgress<string>? progress = null, IReadOnlyList<string>? meaningTerms = null, string? meaningQuery = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        limits.Validate();
        var questionLimit = AIConfig.Limit("knowledge.searchQuestionCharacters");
        if (string.IsNullOrWhiteSpace(question) || question.Length > questionLimit)
            throw new ArgumentException(AIConfig.Message("err.knowledgeRetrieval.enterAQuestionContaining13000Characters", ("max", questionLimit.ToString("N0", System.Globalization.CultureInfo.CurrentCulture))), nameof(question));
        if (meaningQuery?.Length > questionLimit) throw new ArgumentException(AIConfig.Message("err.knowledgeRetrieval.theInterpretedQuestionIsTooLong"), nameof(meaningQuery));
        if (!workspace.HasContentIndex)
            throw new InvalidOperationException(AIConfig.Message("err.knowledgeRetrieval.makeThisFolderAWorkspaceBeforeSearchingItsContents"));
        return Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            progress?.Report("Searching");
            var original = QueryParser.Parse(question);
            var structured = IsAdvancedQuery(question, original);
            var retrievalQuestion = !structured && !string.IsNullOrWhiteSpace(meaningQuery) ? meaningQuery : question;
            var parsed = QueryParser.Parse(retrievalQuestion);
            var terms = (structured ? Enumerable.Empty<string>() : KnowledgeRanking.NumericIdentifiers(question))
                .Concat(parsed.Positive.SelectMany(clause => clause.Words))
                .Concat(structured ? Enumerable.Empty<string>() : parsed.Negative.SelectMany(clause => clause.Words))
                .Where(word => word.Length >= 2 && !StopWords.Contains(word)).Distinct(StringComparer.OrdinalIgnoreCase).Take(AIConfig.Limit("knowledge.searchTerms")).ToArray();
            // A word used in ordinary requests can still name a rare subject in this workspace.
            var concepts = structured ? [] : KnowledgeRanking.Plan(retrievalQuestion, terms, meaningTerms);
            var asksForChanges = !structured && KnowledgeRanking.AsksForChanges(retrievalQuestion);
            var allStems = concepts.SelectMany(concept => concept.Stems).Distinct(StringComparer.Ordinal).ToArray();
            var snapshot = workspace.Snapshot;
            var fileCount = Math.Max(1, snapshot.Files.Count);
            var notices = new List<string>();
            var indexComplete = workspace.IsContentReady && !workspace.IsPreparingContent;
            if (!indexComplete) notices.Add("Workspace indexing is incomplete. Results may omit notes; rescan to finish indexing.");

            var candidates = new Dictionary<string, Candidate>(WorkspacePaths.Comparer);
            var documentFrequency = new Dictionary<string, int>(StringComparer.Ordinal);
            int Query(string query)
            {
                token.ThrowIfCancellationRequested();
                var page = workspace.Search(query, limit: CandidatesPerWord, cancellationToken: token, snippetLength: 40);
                if (page.Error is { } error) throw new InvalidOperationException(error);
                foreach (var hit in page.Hits)
                {
                    if (!candidates.TryGetValue(hit.Path, out var candidate)) candidates[hit.Path] = candidate = new(hit.Path, hit.RelativePath);
                    candidate.Hit = candidate.Hit is null || hit.Score > candidate.Hit.Score ? hit : candidate.Hit;
                }
                return page.HasMore ? Math.Max(fileCount, page.Hits.Count) : page.Hits.Count;
            }
            if (structured) Query(question);
            foreach (var stem in allStems) documentFrequency[stem] = Query(stem + "*");
            double Rarity(string stem)
            {
                var notes = documentFrequency.GetValueOrDefault(stem);
                return notes == 0 ? 0 : Math.Log(1d + (fileCount - Math.Min(notes, fileCount) + 0.5d) / (notes + 0.5d));
            }
            // Notes holding every topic word must be considered even when a common word has many matches.
            var found = concepts.Where(concept => concept.Stems.Any(stem => documentFrequency.GetValueOrDefault(stem) > 0)).ToArray();
            if (found.Length >= 2) Query(string.Join(' ', found.Select(concept => concept.Stems.Where(stem => documentFrequency.GetValueOrDefault(stem) > 0).MinBy(stem => documentFrequency[stem]) + "*")));
            // A file's name is a strong signal, so matching names are always considered.
            foreach (var file in snapshot.Files)
                if (allStems.Any(stem => KnowledgeRanking.HasWordStart(Path.GetFileNameWithoutExtension(file.RelativePath), stem)))
                {
                    if (!candidates.ContainsKey(file.FullPath)) candidates.Add(file.FullPath, new(file.FullPath, file.RelativePath));
                }

            var missing = concepts.FirstOrDefault(concept => concept.Named && concept.Stems.All(stem => documentFrequency.GetValueOrDefault(stem) == 0));
            var wantsLegalText = AsksForLegal.IsMatch(string.Join(' ', original.Positive.SelectMany(clause => clause.Words)));
            var wantsSamples = AsksForSamples.IsMatch(question);
            bool Allowed(Candidate c) => (wantsLegalText || !IsBoilerplate(c.RelativePath))
                && (structured || wantsSamples || (!IsSampleFile(c.RelativePath) && !IsTestOrSample(c.RelativePath)));
            var hiddenMatches = candidates.Values.Count(c => !Allowed(c));
            var allowed = candidates.Values.Where(Allowed).ToArray();
            if (structured)
            {
                var ordered = allowed.OrderBy(c => IsTestOrSample(c.RelativePath)).ThenByDescending(c => c.Hit?.Score ?? 0).ThenBy(c => c.RelativePath, WorkspacePaths.Comparer).ToArray();
                allowed = ordered;
            }
            else
                allowed = allowed.OrderByDescending(c => Prior(c, concepts, Rarity))
                    .ThenByDescending(c => c.Hit?.Score)
                    .ThenBy(c => c.RelativePath, WorkspacePaths.Comparer).Take(NotesReadPerQuestion).ToArray();

            progress?.Report("Retrieving");
            var scored = new List<ScoredNote>();
            var unreadable = new List<string>();
            if (missing is null)
                foreach (var candidate in structured ? allowed.Take(Math.Min(limits.Sources * 3, NotesReadPerQuestion)) : allowed)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var text = await workspace.ReadKnowledgeTextAsync(candidate.Path, limits.SourceCharacters, token).ConfigureAwait(false);
                        var analysis = MarkdownAnalyzer.Analyze(text, workspace.Profile);
                        var title = analysis.Headings.Count > 0 ? analysis.Headings[0].Text : Path.GetFileNameWithoutExtension(candidate.Path);
                        var (score, fit) = structured ? (candidate.Hit?.Score ?? 0, 1d)
                            : KnowledgeRanking.Score(candidate.RelativePath, title, analysis.Headings, text, concepts, Rarity);
                        if (structured || score > 0) scored.Add(new(candidate, text, analysis, title, score, fit));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        unreadable.Add(Path.GetFileName(candidate.RelativePath));
                        notices.Add($"{candidate.RelativePath}: {ex.Message}");
                    }
                }

            // Compare a candidate with the coverage expected from the indexed workspace.
            // Synonyms represent one concept; a common term alone should not outweigh the question.
            var backgroundCoverage = concepts.Where(concept => concept.Label != KnowledgeRanking.MeaningLabel)
                .Select(concept => concept.Stems.Max(stem => documentFrequency.GetValueOrDefault(stem)))
                .Where(frequency => frequency > 0)
                .Select(frequency => Math.Min(frequency, fileCount) / (double)fileCount).DefaultIfEmpty().Average();
            // In a small matching set the user can review all matches. Applying the large-set
            // noise filter here discards complementary evidence before the selection step.
            var relevant = (structured ? scored.AsEnumerable() : scored.Where(note => scored.Count <= FewMatches || note.Coverage >= backgroundCoverage)
                .OrderByDescending(note => note.Score).ThenBy(note => note.Candidate.RelativePath, WorkspacePaths.Comparer)).ToArray();
            var typicalScore = relevant.Length == 0 ? 0 : relevant.Average(note => note.Score);
            var typicalCoverage = relevant.Length == 0 ? 0 : relevant.Average(note => note.Coverage);
            var sources = new List<KnowledgeSource>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var searchWords = allStems.Length > 0 ? allStems : terms.Select(Stem).ToArray();
            // The person's own words decide the passage. AI's broader words only help when those words are not there.
            var ownWords = concepts.Where(concept => concept.Label != KnowledgeRanking.MeaningLabel).SelectMany(concept => concept.Stems).ToHashSet(StringComparer.Ordinal);
            foreach (var note in relevant)
            {
                token.ThrowIfCancellationRequested();
                var candidate = note.Candidate;
                var lines = note.Text.ReplaceLineEndings("\n").Split('\n');
                var release = asksForChanges ? KnowledgeRanking.NewestRelease(note.Analysis.Headings) : null;
                int first;
                string? headingText;
                string excerpt;
                if (release is { } newest && KnowledgeRanking.ReleaseHeadings(note.Analysis.Headings).Count >= 1)
                {
                    var heading = note.Analysis.Headings[newest.HeadingIndex];
                    first = heading.Line - 1;
                    headingText = heading.Text;
                    excerpt = KnowledgeRanking.ReleaseDigest(lines, note.Analysis.Headings, newest.HeadingIndex, limits.ExcerptCharacters);
                }
                else
                {
                    // The sections that best cover the question, not just the first line containing a word.
                    (first, headingText, excerpt) = KnowledgeRanking.BestPassages(lines, note.Analysis.Headings, searchWords,
                        Rarity, limits.ExcerptCharacters, Math.Clamp((candidate.Hit?.Line ?? 1) - 1, 0, lines.Length - 1), ownWords);
                }
                if (excerpt.Length > 0 && char.IsHighSurrogate(excerpt[^1])) excerpt = excerpt[..^1];
                if (string.IsNullOrWhiteSpace(excerpt)) continue;
                // The same text copied into several files is one result.
                if (!seen.Add(string.Join(' ', excerpt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant())) continue;
                sources.Add(new(sources.Count + 1, workspace.Root, candidate.Path, WorkspacePaths.GetRelative(workspace.Root, candidate.Path),
                    note.Title, headingText, first + 1, excerpt, Digest(note.Text), candidate.Hit?.Tags ?? [])
                {
                    // For change questions a note must actually record a release or date, not merely mention the word "change".
                    Recommended = sources.Count < KnowledgeLimits.SuggestedNotes && (structured || sources.Count == 0 || ((relevant.Length <= FewMatches || (note.Coverage >= typicalCoverage && note.Score >= typicalScore)) && (!asksForChanges || release is not null))),
                    DocumentedDate = release?.DocumentedDate,
                    FileSavedUtc = asksForChanges ? snapshot.Files.FirstOrDefault(file => WorkspacePaths.PathsEqual(file.FullPath, candidate.Path))?.LastWriteUtc : null,
                });
                if (sources.Count == limits.Sources) break;
            }
            var related = Related(workspace, sources, token);
            var outOfScope = sources.Count == 0 && !structured ? KnowledgeRanking.FindOutOfScope(workspace, allStems, token) : (Excluded: 0, Unsupported: (IReadOnlyList<string>)[]);
            var coverage = new KnowledgeCoverage
            {
                FilesInFolder = snapshot.Files.Count, IndexComplete = indexComplete,
                MissingSubject = sources.Count == 0 ? missing?.Label is { } name ? char.ToUpperInvariant(name[0]) + name[1..] : null : null,
                HiddenMatches = sources.Count == 0 ? hiddenMatches : 0, OnlineOnlyNotes = snapshot.Files.Count(file => file.IsOnlineOnly),
                ExcludedMatches = outOfScope.Excluded, UnsupportedMatches = outOfScope.Unsupported, UnreadableNotes = unreadable,
                WeakMatch = !structured && missing is null && (sources.Count == 0 || !relevant.Any(note => note.Coverage >= 1)),
            };
            var shortlist = structured || missing is not null ? [] : scored.OrderByDescending(note => note.Score).ThenBy(note => note.Candidate.RelativePath, WorkspacePaths.Comparer)
                .Take(ShortlistSize).Select((note, index) => new KnowledgeShortlistNote(index + 1, note.Candidate.Path, WorkspacePaths.GetRelative(workspace.Root, note.Candidate.Path), note.Title,
                    note.Analysis.Headings.Skip(1).Take(AIConfig.Limit("knowledge.shortlistHeadings")).Select(heading => heading.Text[..Math.Min(AIConfig.Limit("knowledge.shortlistHeadingLength"), heading.Text.Length)]).ToArray())).ToArray();
            return new KnowledgeSearchResult(sources, related, notices) { Coverage = coverage, Shortlist = shortlist };
        }, token);
    }

    // With only a few matching notes, ticking them all costs little and avoids missing a source.
    private static int CandidatesPerWord => AIConfig.Limit("knowledge.candidatesPerWord");
    private static int NotesReadPerQuestion => AIConfig.Limit("knowledge.notesReadPerQuestion");
    private static int FewMatches => AIConfig.Limit("knowledge.fewMatches");
    private static int ShortlistSize => AIConfig.Limit("knowledge.shortlistSize");

    /// <summary>Only explicit search syntax selects exact/filtered search. Tokenizer punctuation is not syntax.</summary>
    public static bool IsAdvancedQuery(string question) => IsAdvancedQuery(question, QueryParser.Parse(question));

    private static bool IsAdvancedQuery(string question, ParsedQuery parsed) => parsed.Negative.Count > 0
        || parsed.Positive.Any(clause => clause.Field != QueryField.Any || clause.Prefix)
        || QuotedSearch.IsMatch(question);

    private static readonly System.Text.RegularExpressions.Regex QuotedSearch = new("\"[^\"\\r\\n]+\"",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private sealed class Candidate(string path, string relativePath)
    {
        public string Path { get; } = path;
        public string RelativePath { get; } = relativePath;
        public SearchHit? Hit { get; set; }
    }

    private sealed record ScoredNote(Candidate Candidate, string Text, MarkdownAnalysis Analysis, string Title, double Score, double Coverage);

    /// <summary>A cheap first ranking that decides which notes are worth reading in full.</summary>
    private static double Prior(Candidate candidate, IReadOnlyList<SearchConcept> concepts, Func<string, double> rarity)
    {
        var title = candidate.Hit?.Title ?? "";
        var name = System.IO.Path.GetFileNameWithoutExtension(candidate.RelativePath);
        var value = 0d;
        foreach (var concept in concepts)
        {
            double strongestMatch = 0;
            foreach (var stem in concept.Stems)
                if (KnowledgeRanking.HasWordStart(name, stem) || KnowledgeRanking.HasWordStart(title, stem) || KnowledgeRanking.HasWordStart(candidate.Hit?.Snippet ?? "", stem))
                    strongestMatch = Math.Max(strongestMatch, rarity(stem));
            value += strongestMatch;
        }
        return value;
    }

    /// <summary>Builds a source for a note the person added themselves. It is read fresh and follows the same access rules.</summary>
    public async Task<KnowledgeSource> ReadChosenNoteAsync(WorkspaceSession workspace, string path, string question, int id, KnowledgeLimits limits, CancellationToken token = default)
    {
        limits.Validate();
        var text = await workspace.ReadKnowledgeTextAsync(path, limits.SourceCharacters, token).ConfigureAwait(false);
        var analysis = await Task.Run(() => MarkdownAnalyzer.Analyze(text, workspace.Profile), token).ConfigureAwait(false);
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var parsed = QueryParser.Parse(question);
        var words = parsed.Positive.SelectMany(clause => clause.Words).Where(word => word.Length >= 2 && !StopWords.Contains(word)).Select(Stem).ToArray();
        var (first, headingText, excerpt) = KnowledgeRanking.BestPassages(lines, analysis.Headings, words, _ => 1, limits.ExcerptCharacters, 0);
        if (excerpt.Length > 0 && char.IsHighSurrogate(excerpt[^1])) excerpt = excerpt[..^1];
        if (string.IsNullOrWhiteSpace(excerpt)) throw new InvalidOperationException(AIConfig.Message("err.knowledgeRetrieval.thisNoteIsEmptySoAiHasNothingToRead"));
        var full = WorkspacePaths.Normalize(path);
        return new(id, workspace.Root, full, WorkspacePaths.GetRelative(workspace.Root, full),
            analysis.Headings.Count > 0 ? analysis.Headings[0].Text : System.IO.Path.GetFileNameWithoutExtension(full), headingText, first + 1, excerpt, Digest(text), []);
    }

    private static readonly HashSet<string> GenericWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "main", "project", "projects", "summary", "summarise", "key", "important", "list", "find", "show", "give", "need", "needs", "work",
        "thing", "things", "help", "make", "write", "draft", "choose", "pick", "get", "use", "using", "update", "next", "step", "steps", "still", "before", "after", "any", "all",
        "some", "there", "have", "has", "had", "will", "more", "most", "many", "much", "details", "information", "info", "please", "want"
    };
    private static readonly HashSet<string> TestFolders = new(StringComparer.OrdinalIgnoreCase)
    { "test", "tests", "__tests__", "testing", "fixture", "fixtures", "sample", "samples", "example", "examples", "testdata", "bin", "obj", "dist", "build" };

    internal static bool IsTestOrSample(string relativePath) => relativePath.Split('/', '\\')[..^1].Any(TestFolders.Contains);

    private const System.Text.RegularExpressions.RegexOptions WordOptions = System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant;
    private static readonly System.Text.RegularExpressions.Regex SampleFileName = new(@"(?:^|[-_. ])(?:tests?|specs?|samples?|examples?|fixtures?|dummy)(?:[-_. ]|$)", WordOptions, TimeSpan.FromMilliseconds(100));
    private static readonly System.Text.RegularExpressions.Regex AsksForSamples = new(@"\b(?:tests?|testing|specs?|samples?|examples?|fixtures?|dummy)\b", WordOptions, TimeSpan.FromMilliseconds(100));
    private static readonly System.Text.RegularExpressions.Regex AsksForLegal = new(@"\b(?:licen[sc](?:es?|ed|ing)|copyrights?|notices?|third[- ]party|attributions?)\b", WordOptions, TimeSpan.FromMilliseconds(100));

    internal static bool IsSampleFile(string relativePath) => SampleFileName.IsMatch(System.IO.Path.GetFileNameWithoutExtension(relativePath));

    /// <summary>License, test and sample files stay out of results unless the question asks for them.</summary>
    public static bool IsHiddenResult(string relativePath, string question) =>
        (IsBoilerplate(relativePath) && !AsksForLegal.IsMatch(question))
        || ((IsTestOrSample(relativePath) || IsSampleFile(relativePath)) && !AsksForSamples.IsMatch(question));

    /// <summary>True when a question has no specific topic, so a clearer question will give a better result.</summary>
    public static bool IsVague(string question)
    {
        var words = System.Text.RegularExpressions.Regex.Matches(question, @"[\p{L}\p{N}][\p{L}\p{N}'-]*", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(100))
            .Select(match => match.Value).ToArray();
        return !words.Any(word => word.Length >= 2 && !StopWords.Contains(word) && !GenericWords.Contains(word));
    }

    private static readonly HashSet<string> BoilerplateFolders = new(StringComparer.OrdinalIgnoreCase)
    { "licenses", "licences", "license", "third-party", "third_party", "thirdparty", "vendor", "vendors", "node_modules", "packages" };

    /// <summary>License and dependency files mention common words but rarely answer a question about the user's work.</summary>
    internal static bool IsBoilerplate(string relativePath)
    {
        var parts = relativePath.Split('/', '\\');
        if (parts[..^1].Any(BoilerplateFolders.Contains)) return true;
        var name = System.IO.Path.GetFileNameWithoutExtension(parts[^1]).Replace('_', '-');
        return name.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase) || name.StartsWith("LICENCE", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("COPYING", StringComparison.OrdinalIgnoreCase) || name.Equals("NOTICE", StringComparison.OrdinalIgnoreCase)
            || name.Contains("THIRD-PARTY", StringComparison.OrdinalIgnoreCase);
    }

    public static string StemForDisplay(string word) => Stem(word);

    internal static string Stem(string word)
    {
        var lower = word.ToLowerInvariant();
        foreach (var ending in new[] { "ing", "ied", "ies", "ed" })
            if (lower.EndsWith(ending, StringComparison.Ordinal) && lower.Length - ending.Length >= 4) return lower[..^ending.Length];
        // "matches" loses "es", but "themes" only loses "s", so it never becomes the unrelated word "them".
        if (lower.Length >= 6 && (lower.EndsWith("ches", StringComparison.Ordinal) || lower.EndsWith("shes", StringComparison.Ordinal)
            || lower.EndsWith("sses", StringComparison.Ordinal) || lower.EndsWith("xes", StringComparison.Ordinal))) return lower[..^2];
        if (lower.EndsWith('s') && !lower.EndsWith("ss", StringComparison.Ordinal) && lower.Length >= 5) lower = lower[..^1];
        return lower.EndsWith('e') && lower.Length >= 6 ? lower[..^1] : lower;
    }

    /// <summary>The line covering the most question words. Body text beats a heading, so an excerpt carries the actual content.</summary>
    private static int BestLine(string[] lines, string[] terms)
    {
        var best = -1;
        var bestScore = 0;
        for (var index = 0; index < lines.Length; index++)
        {
            var matched = terms.Count(term => KnowledgeRanking.HasWordStart(lines[index], term));
            if (matched == 0) continue;
            var score = matched * 2 - (lines[index].TrimStart().StartsWith('#') ? 1 : 0);
            if (score > bestScore) { best = index; bestScore = score; }
        }
        return best;
    }

    public Task ValidateAsync(WorkspaceSession workspace, IEnumerable<KnowledgeSource> sources, KnowledgeLimits limits,
        CancellationToken token = default)
    {
        limits.Validate();
        var selected = sources.ToArray();
        return Task.Run(async () =>
        {
            foreach (var source in selected)
                _ = await ReadValidatedSourceAsync(workspace, source, limits, token).ConfigureAwait(false);
        }, token);
    }

    /// <summary>Reads the selected notes in full for a report, after confirming they have not changed.</summary>
    public Task<IReadOnlyList<(KnowledgeSource Source, string Text)>> ReadForReportAsync(WorkspaceSession workspace, IReadOnlyList<KnowledgeSource> sources,
        KnowledgeLimits limits, CancellationToken token = default)
    {
        limits.Validate();
        var selected = sources.ToArray();
        return Task.Run<IReadOnlyList<(KnowledgeSource Source, string Text)>>(async () =>
        {
            var notes = new List<(KnowledgeSource, string)>(selected.Length);
            foreach (var source in selected)
                notes.Add((source, await ReadValidatedSourceAsync(workspace, source, limits, token).ConfigureAwait(false)));
            return notes;
        }, token);
    }

    private static async Task<string> ReadValidatedSourceAsync(WorkspaceSession workspace, KnowledgeSource source,
        KnowledgeLimits limits, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!WorkspacePaths.Comparer.Equals(source.WorkspaceRoot, workspace.Root))
            throw new InvalidOperationException(AIConfig.Message("err.knowledgeRetrieval.thisSourceBelongsToADifferentConversationScope"));
        var text = await workspace.ReadKnowledgeTextAsync(source.Path, limits.SourceCharacters, token).ConfigureAwait(false);
        if (!string.Equals(source.ContentDigest, Digest(text), StringComparison.Ordinal))
            throw new InvalidOperationException($"The note {System.IO.Path.GetFileNameWithoutExtension(source.RelativePath)} changed. Please ask your question again.");
        return text;
    }

    public Task ValidateRelatedAsync(WorkspaceSession workspace, KnowledgeRelatedNote note, KnowledgeLimits limits, CancellationToken token = default)
    {
        limits.Validate();
        return Task.Run(async () => { _ = await workspace.ReadKnowledgeTextAsync(note.Path, limits.SourceCharacters, token).ConfigureAwait(false); }, token);
    }

    private static KnowledgeRelatedNote[] Related(WorkspaceSession workspace, IReadOnlyList<KnowledgeSource> sources, CancellationToken token)
    {
        var support = sources.Select(source => source.Path).ToHashSet(WorkspacePaths.Comparer);
        var candidates = new Dictionary<string, string>(WorkspacePaths.Comparer);
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            foreach (var link in workspace.Graph.GetOutgoing(source.Path).Where(link => link.Status == LinkStatus.Ok && link.TargetPath is not null).Take(AIConfig.Limit("knowledge.relatedLinksPerDirection")))
                candidates.TryAdd(link.TargetPath!, "Linked from a retrieved note");
            foreach (var link in workspace.Graph.GetBacklinks(source.Path).Take(AIConfig.Limit("knowledge.relatedLinksPerDirection")))
                candidates.TryAdd(link.SourcePath, "Links to a retrieved note");
            foreach (var tag in source.Tags.Take(AIConfig.Limit("knowledge.relatedTags")))
            {
                var page = workspace.Search("tag:\"" + tag.Replace("\"", "", StringComparison.Ordinal) + "\"", limit: AIConfig.Limit("knowledge.relatedNotesPerTag"), cancellationToken: token);
                if (page.Error is { } error) throw new InvalidOperationException(error);
                foreach (var hit in page.Hits) candidates.TryAdd(hit.Path, "Shares a tag with a retrieved note");
            }
        }
        var filter = new WorkspaceFilter(workspace.Root, workspace.Options, requireReadableIgnoreFile: true);
        return candidates.Where(pair => !support.Contains(pair.Key) && filter.IsDocument(pair.Key) && filter.IsRelevantChange(pair.Key)
                && workspace.IsKnownFile(pair.Key)
                && File.Exists(pair.Key) && !Tern.Filesystem.CloudFiles.IsOnlineOnly(pair.Key)
                && WorkspacePaths.IsPhysicallyContained(workspace.Root, pair.Key)).Take(AIConfig.Limit("knowledge.relatedResults"))
            .Select(pair => new KnowledgeRelatedNote(pair.Key, WorkspacePaths.GetRelative(workspace.Root, pair.Key),
                workspace.Graph.GetDocument(pair.Key)?.Title ?? System.IO.Path.GetFileNameWithoutExtension(pair.Key), pair.Value)).ToArray();
    }

    private static string Digest(string text) => Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));
}
