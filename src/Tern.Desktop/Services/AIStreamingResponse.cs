using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Tern.App;
using Tern.App.AI;

namespace Tern.Desktop.Services;

internal sealed class AIStreamInterruptedException()
    : InvalidOperationException(AIConfig.Message("err.streamInterrupted")) { }

/// <summary>Parses bounded provider streams without treating partial text as a completed answer.</summary>
internal static class AIStreamingResponse
{
    private static string Unreadable => AIConfig.Message("err.streamUnreadable");

    internal static bool Matches(AIProtocolPreset preset, string? contentType) =>
        preset.StreamContentTypes.Any(type => string.Equals(contentType, type, StringComparison.OrdinalIgnoreCase));

    private static AIWireKind KindOf(IAIProviderAdapter adapter) => adapter.Preset.WireKind;

    internal static async Task<string> ReadAsync(IAIProviderAdapter adapter, Stream input,
        IProgress<string> progress, int maximumBytes, CancellationToken token)
    {
        var usage = new AIUsageSink();
        var result = new StringBuilder();
        var batch = new DeltaBatch(progress);
        void Append(string text)
        {
            if (text.Length == 0) return;
            result.Append(text);
            batch.Append(text);
        }

        try
        {
            var kind = KindOf(adapter);
            var p = adapter.Preset;
            if (kind == AIWireKind.OllamaChat)
                await ReadOllamaAsync(input, adapter, maximumBytes, Append, usage, token).ConfigureAwait(false);
            else
                await ReadEventsAsync(input, p, maximumBytes, kind == AIWireKind.ChatCompletions ? new ChatState(Append, adapter, usage) : new MessagesState(Append, usage, p), token).ConfigureAwait(false);
            AIUsage.Publish(usage.Total);
            return result.ToString();
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
        {
            throw new InvalidOperationException(Unreadable);
        }
        finally { batch.Flush(); }
    }

    private static async Task ReadEventsAsync(Stream input, AIProtocolPreset preset, int maximumBytes, EventState state, CancellationToken token)
    {
        var data = new StringBuilder();
        var hasData = false;
        await foreach (var line in Lines(input, maximumBytes, token).ConfigureAwait(false))
        {
            if (line.Length == 0)
            {
                if (!hasData) continue;
                var payload = data.ToString();
                data.Clear();
                hasData = false;
                if (payload == preset.W("streamDoneMarker"))
                {
                    if (state is ChatState chat && chat.Finished) return;
                    throw new AIStreamInterruptedException();
                }
                using var json = JsonDocument.Parse(payload);
                state.Accept(json.RootElement);
                if (state is MessagesState { Finished: true }) return;
                continue;
            }
            if (line[0] == ':') continue;
            var separator = line.IndexOf(':');
            var name = separator < 0 ? line : line[..separator];
            if (name != preset.W("sseDataField")) continue;
            var value = separator < 0 ? "" : line[(separator + 1)..];
            if (value.StartsWith(' ')) value = value[1..];
            if (hasData) data.Append('\n');
            data.Append(value);
            hasData = true;
        }
        throw new AIStreamInterruptedException();
    }

    private static async Task ReadOllamaAsync(Stream input, IAIProviderAdapter adapter,
        int maximumBytes, Action<string> append, AIUsageSink usage, CancellationToken token)
    {
        var p = adapter.Preset;
        await foreach (var line in Lines(input, maximumBytes, token).ConfigureAwait(false))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            RequireObject(root);
            usage.Add(AIUsage.Read(root, p));
            if (root.TryGetProperty(p.W("errorField"), out _)) throw StreamError();
            if (root.TryGetProperty(p.W("messageField"), out var message))
            {
                RequireObject(message);
                if (message.TryGetProperty(p.W("contentField"), out var content))
                {
                    if (content.ValueKind == JsonValueKind.String) append(content.GetString() ?? "");
                    else if (content.ValueKind != JsonValueKind.Null) throw new InvalidOperationException(Unreadable);
                }
                if (message.TryGetProperty(p.W("toolCallsField"), out var tools) && tools.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                    throw StreamError();
            }
            if (!root.TryGetProperty(p.W("doneField"), out var done) || done.ValueKind == JsonValueKind.False) continue;
            if (done.ValueKind != JsonValueKind.True) throw new InvalidOperationException(Unreadable);
            if (Text(root, p.W("doneReasonField")) is { } reason && reason != p.W("stopReason"))
            {
                if (reason == p.W("lengthReason")) throw new AIReplyIncompleteException();
                throw StreamError();
            }
            return;
        }
        throw new AIStreamInterruptedException();
    }

    private abstract class EventState(Action<string> append)
    {
        protected Action<string> Append { get; } = append;
        public abstract void Accept(JsonElement root);
    }

    private sealed class ChatState(Action<string> append, IAIProviderAdapter adapter, AIUsageSink usage) : EventState(append)
    {
        public bool Finished { get; private set; }

        public override void Accept(JsonElement root)
        {
            var p = adapter.Preset;
            RequireObject(root);
            usage.Add(AIUsage.Read(root, p));
            if (root.TryGetProperty(p.W("errorField"), out _)) throw StreamError();
            if (!root.TryGetProperty(p.W("choicesField"), out var choices) || choices.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException(Unreadable);
            foreach (var choice in choices.EnumerateArray())
            {
                RequireObject(choice);
                if (choice.TryGetProperty(p.W("indexField"), out var index) && (index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out var value) || value != 0))
                    continue;
                if (Finished) throw new InvalidOperationException(Unreadable);
                if (choice.TryGetProperty(p.W("deltaField"), out var delta))
                {
                    RequireObject(delta);
                    if (delta.TryGetProperty(p.W("contentField"), out var content))
                    {
                        if (content.ValueKind == JsonValueKind.String) Append(content.GetString() ?? "");
                        else if (content.ValueKind != JsonValueKind.Null) throw new InvalidOperationException(Unreadable);
                    }
                    if (delta.TryGetProperty(p.W("toolCallsField"), out var tools) && tools.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                        || delta.TryGetProperty(p.W("functionCallField"), out var function) && function.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
                        || Text(delta, p.W("refusalField")) is { Length: > 0 }) throw StreamError();
                }
                if (choice.TryGetProperty(p.W("finishReasonField"), out var reason) && reason.ValueKind != JsonValueKind.Null)
                {
                    if (reason.ValueKind != JsonValueKind.String) throw new InvalidOperationException(Unreadable);
                    if (reason.GetString() == p.W("lengthReason")) throw new AIReplyIncompleteException();
                    if (reason.GetString() != p.W("stopReason")) throw StreamError();
                    Finished = true;
                }
            }
        }
    }

    private sealed class MessagesState(Action<string> append, AIUsageSink usage, AIProtocolPreset p) : EventState(append)
    {
        private bool _started;
        private bool _stopReason;
        private int? _block;
        private string? _blockType;
        private bool _hadTextBlock;
        public bool Finished { get; private set; }

        public override void Accept(JsonElement root)
        {
            RequireObject(root);
            var type = Text(root, p.W("typeField")) ?? throw new InvalidOperationException(Unreadable);
            if (type == p.W("pingEvent")) return;
            if (type == p.W("errorEvent")) throw StreamError();
            if (type == p.W("messageStartEvent"))
            {
                if (_started) throw new InvalidOperationException(Unreadable);
                _started = true;
                if (root.TryGetProperty(p.W("messageField"), out var started)) usage.Add(AIUsage.Read(started, p));
                return;
            }
            if (type == p.W("contentBlockStartEvent"))
            {
                if (!_started || _block is not null || _stopReason) throw new InvalidOperationException(Unreadable);
                _block = Index(root, p);
                if (!root.TryGetProperty(p.W("contentBlockField"), out var block)) throw new InvalidOperationException(Unreadable);
                RequireObject(block);
                _blockType = Text(block, p.W("typeField")) ?? throw new InvalidOperationException(Unreadable);
                if (_blockType == p.W("textType"))
                {
                    if (_hadTextBlock) Append(AIConfig.Message("stream.blockSeparator"));
                    _hadTextBlock = true;
                    if (Text(block, p.W("textField")) is { } initial) Append(initial);
                }
                else if (_blockType != p.W("thinkingType")) throw StreamError();
                return;
            }
            if (type == p.W("contentBlockDeltaEvent"))
            {
                if (_block is null || Index(root, p) != _block || !root.TryGetProperty(p.W("deltaField"), out var delta))
                    throw new InvalidOperationException(Unreadable);
                RequireObject(delta);
                var deltaType = Text(delta, p.W("typeField"));
                if (_blockType == p.W("textType") && deltaType == p.W("textDeltaType") && Text(delta, p.W("textField")) is { } text) Append(text);
                else if (_blockType != p.W("thinkingType") || deltaType is null || !p.Items("thinkingDeltaTypes").Contains(deltaType))
                    throw new InvalidOperationException(Unreadable);
                return;
            }
            if (type == p.W("contentBlockStopEvent"))
            {
                if (_block is null || Index(root, p) != _block) throw new InvalidOperationException(Unreadable);
                _block = null;
                _blockType = null;
                return;
            }
            if (type == p.W("messageDeltaEvent"))
            {
                if (!_started || _block is not null || !root.TryGetProperty(p.W("deltaField"), out var messageDelta))
                    throw new InvalidOperationException(Unreadable);
                RequireObject(messageDelta);
                usage.Add(AIUsage.Read(root, p));
                if (Text(messageDelta, p.W("stopReasonField")) is { } reason)
                {
                    if (reason == p.W("maxTokensReason")) throw new AIReplyIncompleteException();
                    if (!p.Items("endReasons").Contains(reason)) throw StreamError();
                    _stopReason = true;
                }
                return;
            }
            if (type == p.W("messageStopEvent"))
            {
                if (!_started || !_stopReason || _block is not null) throw new AIStreamInterruptedException();
                Finished = true;
                return;
            }
            throw new InvalidOperationException(Unreadable);
        }
    }

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static int Index(JsonElement element, AIProtocolPreset p) =>
        element.TryGetProperty(p.W("indexField"), out var index) && index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out var value) && value >= 0
            ? value : throw new InvalidOperationException(Unreadable);

    private static void RequireObject(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new InvalidOperationException(Unreadable);
    }

    private static InvalidOperationException StreamError() => new(AIConfig.Message("err.streamFailed"));

    private static async IAsyncEnumerable<string> Lines(Stream input, int maximumBytes, [EnumeratorCancellation] CancellationToken token)
    {
        var bytes = new byte[AIConfig.Limit("io.lineBytes")];
        var chars = new char[bytes.Length + 2];
        var decoder = new UTF8Encoding(false, true).GetDecoder();
        var line = new StringBuilder();
        var count = 0;
        var skipLf = false;
        var first = true;
        while (true)
        {
            var read = await input.ReadAsync(bytes, token).ConfigureAwait(false);
            if (read == 0) break;
            count += read;
            if (count > maximumBytes) throw new InvalidOperationException(AIConfig.Message("err.responseTooLarge", ("mib", (maximumBytes / AIConfig.Limit("responseBytes.unit")).ToString(System.Globalization.CultureInfo.CurrentCulture))));
            var decoded = decoder.GetChars(bytes, 0, read, chars, 0, false);
            for (var i = 0; i < decoded; i++)
            {
                var c = chars[i];
                if (first) { first = false; if (c == '\uFEFF') continue; }
                if (skipLf && c == '\n') { skipLf = false; continue; }
                skipLf = false;
                if (c is '\r' or '\n')
                {
                    yield return line.ToString();
                    line.Clear();
                    skipLf = c == '\r';
                }
                else line.Append(c);
            }
        }
        _ = decoder.GetChars([], 0, 0, chars, 0, true);
        if (line.Length > 0) yield return line.ToString();
    }

    private sealed class DeltaBatch(IProgress<string> progress)
    {
        private readonly StringBuilder _pending = new();
        private long _last;
        private bool _published;

        public void Append(string text)
        {
            _pending.Append(text);
            if (!_published || Stopwatch.GetElapsedTime(_last) >= TimeSpan.FromMilliseconds(AIConfig.Limit("stream.flushMilliseconds"))) Flush();
        }

        public void Flush()
        {
            if (_pending.Length == 0) return;
            var text = _pending.ToString();
            _pending.Clear();
            _last = Stopwatch.GetTimestamp();
            _published = true;
            progress.Report(text);
        }
    }
}
