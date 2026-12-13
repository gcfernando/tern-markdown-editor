using Tern.App.AI;

namespace Tern.App;

public enum AILargeTextMode
{
    /// <summary>Each part's reply replaces that part, so replies are joined in order (rewrite, fix).</summary>
    JoinInOrder,
    /// <summary>Part replies are summaries or explanations, so a final request combines them into one result.</summary>
    Synthesize,
}

/// <summary>Everything needed to run one writing-style operation over text of any size.</summary>
public sealed record AILargeTextJob(AIPurpose Purpose, string Instructions, string Request, string Document,
    Func<string, string, string> Payload, AILargeTextMode Mode)
{
    public static string PartNote(int part, int total) => AIConfig.Prompt("largeText.part", ("part", part.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ("total", total.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    public static string SynthesisNote => AIConfig.Prompt("largeText.synthesis");
    internal static string PartLabel(int number) => AIConfig.Prompt("largeText.partLabel", ("number", number.ToString(System.Globalization.CultureInfo.InvariantCulture)));
}

public sealed record AILargeTextOptions(int MaxRequestCharacters, AIRequestGate Gate, Func<Exception, bool>? CanRetry = null,
    Func<string, string>? CleanReply = null, IProgress<string>? PartPreview = null, Func<string, int>? MeasureDocument = null,
    Func<AIRequest, bool>? FitsModel = null);

public static class AILargeText
{
    public static int MaximumSynthesisLevels => AIConfig.Limit("synthesis.levels");

    public static AIRequest BuildRequest(AILargeTextJob job, string request, string document, string note = "") =>
        AIRequest.Create(job.Purpose, job.Instructions + note, job.Payload(request, document));

    public static async Task<string> RunAsync(AILargeTextJob job, AILargeTextOptions options,
        Func<AIRequest, bool, CancellationToken, Task<string>> send, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        var limit = options.MaxRequestCharacters;
        var whole = BuildRequest(job, job.Request, job.Document);
        if (whole.CharacterCount <= limit && (options.FitsModel?.Invoke(whole) ?? true))
            return await send(whole, true, cancellationToken).ConfigureAwait(false);

        var request = job.Request;
        var text = job.Document;
        if (string.IsNullOrEmpty(text)) { text = request; request = ""; }
        var maximumParts = AIConfig.Limit("largeText.maxParts");
        var labelBound = Math.Min(text.Length, maximumParts);
        var partNote = AILargeTextJob.PartNote(labelBound, labelBound);
        var overhead = BuildRequest(job, request, "", partNote).CharacterCount;
        var budget = limit - overhead;
        if (budget < AIConfig.Limit("synthesis.minimumBudget"))
            throw new ArgumentException(AIConfig.Message("err.instructionTooLong"));

        var parts = AITextSplitter.Split(text, budget, options.MeasureDocument ?? AITextSplitter.JsonEscapedLength,
            value =>
            {
                var part = BuildRequest(job, request, value, partNote);
                return part.CharacterCount <= limit && (options.FitsModel?.Invoke(part) ?? true);
            });
        if (parts.Count > maximumParts)
            throw new InvalidOperationException(AIConfig.Message("err.partCountLimit", ("maximum", maximumParts.ToString(System.Globalization.CultureInfo.CurrentCulture))));
        var clean = options.CleanReply ?? (s => s);
        // Concurrent parts can finish out of order. Publish only a contiguous prefix.
        var preview = options.PartPreview is null ? null : new string?[parts.Count];
        var nextPreview = 0;
        var result = await AIBatchRunner.RunAsync(parts.Count, options.Gate, async (index, token) =>
        {
            var note = AILargeTextJob.PartNote(index + 1, parts.Count);
            var reply = await send(BuildRequest(job, request, parts[index], note), false, token).ConfigureAwait(false);
            var completed = clean(reply);
            if (preview is not null)
            {
                lock (preview)
                {
                    preview[index] = completed;
                    while (nextPreview < preview.Length && preview[nextPreview] is { } ready)
                    {
                        options.PartPreview!.Report((nextPreview == 0 ? "" : "\n\n") + ready);
                        preview[nextPreview++] = null;
                    }
                }
            }
            return completed;
        }, progress is null ? null : new Progress<AIBatchProgress>(p => progress.Report(p.Describe())), options.CanRetry, cancellationToken).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        if (!result.IsComplete)
        {
            var first = result.Outcomes.FirstOrDefault(o => o.Error is not null)?.Error;
            var which = string.Join(", ", result.FailedOrUnread);
            throw new AIIncompleteInputException(AIConfig.Message("err.batchIncomplete", ("which", which), ("count", parts.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                + (first is null ? "" : first.Message), result.FailedOrUnread, first);
        }

        var replies = result.OrderedValues.ToArray();
        if (job.Mode == AILargeTextMode.JoinInOrder)
        {
            var joined = new System.Text.StringBuilder();
            for (var i = 0; i < replies.Length; i++)
                joined.Append(replies[i].TrimEnd()).Append(parts[i][parts[i].TrimEnd().Length..]);
            return joined.ToString();
        }
        return await SynthesizeAsync(job, options, replies, send, progress, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> SynthesizeAsync(AILargeTextJob job, AILargeTextOptions options, string[] partials,
        Func<AIRequest, bool, CancellationToken, Task<string>> send, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        for (var level = 0; ; level++)
        {
            var data = string.Join("\n\n", partials.Select((p, i) => $"{AILargeTextJob.PartLabel(i + 1)}\n{p}"));
            var request = BuildRequest(job, job.Request, data, AILargeTextJob.SynthesisNote);
            if (request.CharacterCount <= options.MaxRequestCharacters && (options.FitsModel?.Invoke(request) ?? true))
            {
                progress?.Report(AIConfig.Message("status.combining"));
                return await send(request, true, cancellationToken).ConfigureAwait(false);
            }
            if (level >= MaximumSynthesisLevels)
                throw new AIIncompleteInputException(AIConfig.Message("err.partialsTooLarge"), [], null);
            // Preserve each original part label even when a single model reply must be split again.
            var pieces = new List<string>();
            for (int i = 0; i < partials.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string label = AILargeTextJob.PartLabel(i + 1) + "\n";
                string value = partials[i];
                if (Fits(label + value)) pieces.Add(label + value);
                else
                {
                    foreach (var piece in AITextSplitter.Split(value, options.MaxRequestCharacters,
                        fitsRequest: part => Fits(label + part)))
                        pieces.Add(label + piece);
                }
            }

            var groups = new List<AIRequest>();
            for (int start = 0; start < pieces.Count;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int remaining = pieces.Count - start;
                int count = 1;
                // Find a fitting contiguous group without serializing every successively longer prefix.
                while (count < remaining)
                {
                    int next = count > remaining / 2 ? remaining : count * 2;
                    if (!Fits(Group(start, next)))
                    {
                        int high = next;
                        while (high - count > 1)
                        {
                            int mid = count + (high - count) / 2;
                            if (Fits(Group(start, mid))) count = mid;
                            else high = mid;
                        }
                        break;
                    }
                    count = next;
                }
                groups.Add(BuildRequest(job, job.Request, Group(start, count), AILargeTextJob.SynthesisNote));
                start += count;
            }

            string Group(int start, int count) => string.Join("\n\n", pieces.GetRange(start, count));
            bool Fits(string content)
            {
                var candidate = BuildRequest(job, job.Request, content, AILargeTextJob.SynthesisNote);
                return candidate.CharacterCount <= options.MaxRequestCharacters && (options.FitsModel?.Invoke(candidate) ?? true);
            }
            var reduced = await AIBatchRunner.RunAsync(groups.Count, options.Gate, (index, token) =>
                send(groups[index], false, token), progress is null ? null : new Progress<AIBatchProgress>(p =>
                    progress.Report(AIConfig.Message("status.combiningResults") + p.Describe())), options.CanRetry, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (!reduced.IsComplete)
                throw new AIIncompleteInputException($"Combining group {string.Join(", ", reduced.FailedOrUnread)} did not finish, so the result is incomplete.", reduced.FailedOrUnread,
                    reduced.Outcomes.FirstOrDefault(o => o.Error is not null)?.Error);
            var nextPartials = reduced.OrderedValues.ToArray();
            if (nextPartials.Length >= partials.Length && nextPartials.Sum(p => (long)p.Length) >= partials.Sum(p => (long)p.Length))
                throw new AIIncompleteInputException(AIConfig.Message("err.partialsCannotCombine"), [], null);
            partials = nextPartials;
        }
    }
}
