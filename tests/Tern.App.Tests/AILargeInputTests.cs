using System.Text.Json;
using System.Text.RegularExpressions;

namespace Tern.App.Tests;

public sealed class AILargeInputTests
{
    private static string Words(int count) => string.Join(' ', Enumerable.Range(0, count).Select(i => "w" + i % 10));

    private static AILargeTextJob Job(string document, AILargeTextMode mode, string request = "Summarize") => new(AIPurpose.Writing, "Write.", request, document,
        (q, d) => JsonSerializer.Serialize(new { request = q, document = d }), mode);

    private sealed class FakeProvider(Func<AIRequest, string>? reply = null)
    {
        public int Requests, Peak, Running;
        public readonly List<AIRequest> Seen = [];
        public async Task<string> SendAsync(AIRequest request, bool final, CancellationToken token)
        {
            lock (Seen) Seen.Add(request);
            Interlocked.Increment(ref Requests);
            var now = Interlocked.Increment(ref Running);
            lock (this) Peak = Math.Max(Peak, now);
            await Task.Delay(15, token);
            Interlocked.Decrement(ref Running);
            return reply?.Invoke(request) ?? "ok";
        }
    }

    [Theory]
    [InlineData("alpha beta\n\ngamma delta\nepsilon zeta eta theta", 20)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", 16)]
    [InlineData("😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀😀", 17)]
    [InlineData("line one\r\n\r\nline two\r\n\r\nline three is rather long", 22)]
    public void Splitting_never_loses_or_reorders_text_and_never_cuts_a_surrogate_pair(string text, int max)
    {
        var parts = AITextSplitter.Split(text, max);
        Assert.Equal(text, string.Concat(parts));
        Assert.All(parts, p => { Assert.True(p.Length <= max); Assert.False(char.IsHighSurrogate(p[^1])); });
    }

    [Fact]
    public void Routed_budget_fills_each_unbroken_part_before_opening_another_request()
    {
        var source = new string('x', 960);
        const int payloadCapacity = 190;
        var parts = AITextSplitter.Split(source, source.Length, fitsRequest: part => part.Length <= payloadCapacity);
        Assert.Equal(source, string.Concat(parts));
        Assert.Equal([190, 190, 190, 190, 190, 10], parts.Select(part => part.Length).ToArray());
    }

    [Fact]
    public void Routed_byte_budgets_preserve_mixed_scripts_and_supplementary_characters()
    {
        string[] units = ["A", "界", "م", "🌿", "é", "e\u0301", "\n", " ", "\"", "\\"];
        var rng = new Random(4711);
        for (int run = 0; run < 40; run++)
        {
            string source = string.Concat(Enumerable.Range(0, 900).Select(_ => units[rng.Next(units.Length)]));
            int limit = rng.Next(8, 251);
            bool Fits(string part) => System.Text.Encoding.UTF8.GetByteCount(part) <= limit;
            var parts = AITextSplitter.Split(source, source.Length, fitsRequest: Fits);
            Assert.Equal(source, string.Concat(parts));
            Assert.All(parts, part =>
            {
                Assert.True(Fits(part));
                Assert.False(char.IsLowSurrogate(part[0]) || char.IsHighSurrogate(part[^1]));
            });
        }
    }

    [Fact]
    public async Task A_shorter_retry_signal_preserves_an_active_provider_concurrency_deadline()
    {
        var id = Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var gate = AIConcurrency.For(id, 2);
        await gate.WaitAsync(stop.Token);
        AIConcurrency.Slow(id, DateTimeOffset.UtcNow.AddMinutes(1));
        gate.Throttle(AIConcurrency.MinimumParts, TimeSpan.Zero);
        var queued = gate.WaitAsync(stop.Token);
        Assert.False(queued.IsCompleted);
        gate.Release();
        await queued;
        gate.Release();
    }

    [Fact]
    public void Short_part_budgets_include_overhead_and_preserve_every_scalar()
    {
        string source = "a" + char.ConvertFromUtf32(0x1F680) + "bc";
        var batches = AIBatchPacker.Pack([("s", source)], 5, perSegmentOverhead: 3);
        Assert.Equal(source, string.Concat(batches.SelectMany(batch => batch.Segments).Select(s => s.Text)));
        Assert.All(batches, batch => Assert.True(batch.Characters + batch.Segments.Count * 3 <= 5));
        Assert.Throws<ArgumentException>(() => AIBatchPacker.Pack([("s", source)], 5, perSegmentOverhead: 5));
        Assert.Throws<ArgumentException>(() => AITextSplitter.Split(source, 1));
    }

    [Fact]
    public async Task Configured_part_count_rejects_an_oversized_job_before_any_provider_calls()
    {
        using var settings = Tern.App.AI.AIConfig.ForRequest(new Dictionary<string, int> { ["largeText.maxParts"] = 2 });
        var provider = new FakeProvider();
        using var gate = new SemaphoreSlim(1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => AILargeText.RunAsync(Job(new string('x', 50000), AILargeTextMode.JoinInOrder),
            new(8000, gate), provider.SendAsync, null, default));
        Assert.Equal(0, provider.Requests);
    }

    [Fact]
    public void Splitting_counts_json_escaping()
    {
        var text = string.Concat(Enumerable.Repeat("\"\\\n", 400));
        var parts = AITextSplitter.Split(text, 300, AITextSplitter.JsonEscapedLength);
        Assert.Equal(text, string.Concat(parts));
        Assert.All(parts, p => Assert.True(AITextSplitter.JsonEscapedLength(p) <= 300));
    }

    [Fact]
    public void Characters_and_words_are_measured_separately()
    {
        var size = AIInputSize.Measure("one two\n three");
        Assert.Equal(3, size.Words);
        Assert.Equal(14, size.Characters);
        Assert.True(AIInputSize.Measure(Words(500_000)).IsWithinTotalLimit);
        Assert.False(AIInputSize.Measure(Words(500_001)).IsWithinTotalLimit);
    }

    [Fact]
    public void Small_notes_are_packed_together_and_oversized_notes_keep_provenance()
    {
        var sources = Enumerable.Range(0, 20).Select(i => ($"n{i}", new string('x', 100))).Append(("big", new string('y', 2_500))).ToArray();
        var batches = AIBatchPacker.Pack(sources, 1_000);
        Assert.True(batches.Count < 8);
        Assert.Equal(sources.Sum(s => s.Item2.Length), batches.Sum(b => b.Characters));
        Assert.All(batches, b => Assert.True(b.Characters <= 1_000));
        Assert.True(batches[0].Segments.Count > 5);
        var big = batches.SelectMany(b => b.Segments).Where(s => s.SourceId == "big").ToArray();
        Assert.Equal(Enumerable.Range(0, big.Length), big.Select(s => s.PartIndex));
        Assert.All(big, s => Assert.Equal(big.Length, s.PartCount));
    }

    [Fact]
    public async Task Text_that_fits_is_one_request_with_no_synthesis()
    {
        var provider = new FakeProvider();
        var result = await AILargeText.RunAsync(Job("short note", AILargeTextMode.Synthesize),
            new(100_000, new SemaphoreSlim(2)), provider.SendAsync, null, default);
        Assert.Equal("ok", result);
        Assert.Equal(1, provider.Requests);
    }

    [Fact]
    public async Task Five_hundred_thousand_words_are_split_completely_and_rewrites_join_in_order()
    {
        var document = Words(500_000);
        var provider = new FakeProvider(r => "R" + r.UserInput.Length);
        var progress = new List<string>();
        var result = await AILargeText.RunAsync(Job(document, AILargeTextMode.JoinInOrder), new(256_000, new SemaphoreSlim(2), null, null),
            provider.SendAsync, new Progress<string>(progress.Add), default);
        var parts = provider.Seen.Select(r => JsonElement.Parse(r.CurrentInput).GetProperty("document").GetString()!).ToArray();
        Assert.Equal(provider.Requests, parts.Length);
        Assert.True(provider.Requests >= 2 && provider.Requests < 40);
        Assert.Equal(document.Length, parts.Sum(p => p.Length));
        Assert.True(provider.Peak <= 2);
        Assert.All(provider.Seen, r => Assert.True(r.CharacterCount <= 256_000));
        Assert.Equal(provider.Requests, Regex.Count(result, @"R\d+"));
    }

    [Fact]
    public async Task Five_hundred_thousand_characters_in_one_request_when_the_limit_allows_it()
    {
        var provider = new FakeProvider();
        await AILargeText.RunAsync(Job(new string('a', 500_000), AILargeTextMode.JoinInOrder), new(1_000_000, new SemaphoreSlim(2)), provider.SendAsync, null, default);
        Assert.Equal(1, provider.Requests);
    }

    [Fact]
    public async Task Summaries_add_exactly_one_synthesis_request_and_keep_part_order()
    {
        var document = Words(100_000);
        var provider = new FakeProvider(r => r.Instructions.Contains("Combine") ? "FINAL" : "summary of " + r.Instructions.Split("part ")[1][..2]);
        var finals = new List<bool>();
        var result = await AILargeText.RunAsync(Job(document, AILargeTextMode.Synthesize), new(64_000, new SemaphoreSlim(4)),
            (r, final, t) => { lock (finals) finals.Add(final); return provider.SendAsync(r, final, t); }, null, default);
        Assert.Equal("FINAL", result);
        Assert.Equal(1, finals.Count(f => f));
        var synthesis = provider.Seen.Single(r => r.Instructions.Contains("Combine"));
        var order = Regex.Matches(synthesis.CurrentInput, @"\[Part (\d+)\]").Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(order.OrderBy(x => x), order);
    }

    [Fact]
    public async Task Every_synthesis_group_respects_the_routed_model_budget_and_preserves_order()
    {
        var facts = Enumerable.Range(0, 60).Select(_ => Guid.NewGuid().ToString("N")).ToArray();
        string document = string.Join("\n", facts.Select(id => id + " " + new string('\u754c', 60)));
        var job = Job(document, AILargeTextMode.Synthesize);
        using var gate = new SemaphoreSlim(1);
        bool Fits(AIRequest request) => System.Text.Encoding.UTF8.GetByteCount(request.Text) <= 4600;
        int reductions = 0;
        var answer = await AILargeText.RunAsync(job, new(80_000, gate, FitsModel: Fits), (request, final, _) =>
        {
            Assert.True(Fits(request));
            string data = JsonElement.Parse(request.CurrentInput).GetProperty("document").GetString()!;
            var ids = Regex.Matches(data, "[0-9a-f]{32}").Select(m => m.Value);
            if (request.Instructions.Contains(AILargeTextJob.SynthesisNote, StringComparison.Ordinal))
            {
                if (!final) reductions++;
                return Task.FromResult(string.Join(" ", ids));
            }
            return Task.FromResult(string.Join(" ", ids.Select(id => id + new string('x', 55))));
        }, null, CancellationToken.None);
        Assert.True(reductions > 0);
        Assert.Equal(facts, answer.Split(' '));
    }

    [Fact]
    public async Task A_failed_batch_is_reported_and_no_partial_result_is_returned()
    {
        var n = 0;
        var provider = new FakeProvider(_ => Interlocked.Increment(ref n) == 2 ? throw new InvalidOperationException("boom") : "ok");
        var error = await Assert.ThrowsAsync<AIIncompleteInputException>(() => AILargeText.RunAsync(Job(Words(60_000), AILargeTextMode.JoinInOrder),
            new(32_000, new SemaphoreSlim(1)), provider.SendAsync, null, default));
        Assert.Single(error.Batches);
        Assert.Contains("incomplete", error.Message);
    }

    [Fact]
    public async Task Retry_happens_once_and_only_for_safe_failures()
    {
        var attempts = 0;
        var gate = new SemaphoreSlim(1);
        var run = await AIBatchRunner.RunAsync<int>(1, gate, (_, _) => ++attempts == 1 ? throw new TimeoutException() : Task.FromResult(7), null, ex => ex is not TimeoutException, default);
        Assert.Equal(1, attempts);
        Assert.False(run.IsComplete);
        attempts = 0;
        run = await AIBatchRunner.RunAsync<int>(1, gate, (_, _) => ++attempts <= 5 ? throw new IOException() : Task.FromResult(7), null, _ => true, default);
        Assert.Equal(2, attempts);
        Assert.False(run.IsComplete);
    }

    [Fact]
    public async Task Cancellation_stops_queued_batches()
    {
        using var cts = new CancellationTokenSource();
        var started = 0;
        var task = AIBatchRunner.RunAsync<int>(10, new SemaphoreSlim(1), async (_, t) => { Interlocked.Increment(ref started); cts.Cancel(); await Task.Delay(50, t); return 1; }, null, null, cts.Token);
        var run = await task;
        Assert.True(started <= 2);
        Assert.Equal(10, run.Outcomes.Count);
        Assert.All(run.Outcomes.Where(o => !o.Succeeded), o => Assert.True(o.Skipped));
    }

    [Fact]
    public async Task One_gate_is_shared_per_connection_and_follows_a_changed_limit()
    {
        var id = Guid.NewGuid().ToString("N");
        var gate = AIConcurrency.For(id, 2);
        Assert.Same(gate, AIConcurrency.For(id, null));
        await gate.WaitAsync(CancellationToken.None);
        await gate.WaitAsync(CancellationToken.None);
        Assert.Same(gate, AIConcurrency.For(id, 1));
        using var stop = new CancellationTokenSource();
        var cancelled = gate.WaitAsync(stop.Token);
        var queued = gate.WaitAsync(CancellationToken.None);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        gate.Release();
        Assert.False(queued.IsCompleted);
        gate.Release();
        await queued;
        var next = gate.WaitAsync(CancellationToken.None);
        Assert.False(next.IsCompleted);
        AIConcurrency.For(id, 3);
        await next;
        AIConcurrency.Slow(id);
        var throttled = gate.WaitAsync(CancellationToken.None);
        gate.Release();
        Assert.False(throttled.IsCompleted);
        gate.Release();
        await throttled;
        gate.Release();
        Assert.Equal(2, AIConcurrency.Normalize(9));
    }

    [Fact]
    public async Task Queued_work_resumes_when_throttling_expires_with_a_request_still_running()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var gate = new AIRequestGate(2);
        await gate.WaitAsync(timeout.Token);
        gate.Throttle(1, TimeSpan.FromMilliseconds(100));
        using var cancelled = new CancellationTokenSource();
        var first = gate.WaitAsync(cancelled.Token);
        var second = gate.WaitAsync(timeout.Token);
        var third = gate.WaitAsync(timeout.Token);
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await second;
        Assert.False(third.IsCompleted);
        gate.Release();
        await third;
        gate.Release();
        gate.Release();
    }

    [Fact]
    public void Learned_limits_halve_the_rejected_size_per_provider_endpoint_and_model()
    {
        var learned = new AILearnedLimits();
        var key = AILearnedLimits.Key("p", "e", "m");
        learned.Rejected(key, 100_000);
        Assert.Equal(50_000, learned.Get(key));
        Assert.Null(learned.Get(AILearnedLimits.Key("p", "e", "other")));
    }
}
