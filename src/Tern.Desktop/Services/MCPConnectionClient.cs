using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Tern.App.AI;

namespace Tern.Desktop.Services;

public sealed record MCPServerInfo(string Name, string Version, string ProtocolVersion, bool HasTools);
public sealed record MCPTool(string Name, string Description, string InputSchema)
{
    /// <summary>True only when the server declares annotations.readOnlyHint = true (and not destructive). Missing means unknown, so false.</summary>
    public bool ReadOnly { get; init; }
    public bool RequiresManualReview { get; init; }
    public override string ToString() => Name;
}

/// <summary>Username/password for servers that use HTTP Basic. Saved in the single secure-vault secret as a prefixed, encoded value.</summary>
public static class MCPCredentials
{
    private static string BasicPrefix => AIConfig.Current.Mcp.W("basicPrefix");
    private static int MaximumBytes => AIConfig.Current.Mcp.Limit("mcp.credentialBytes");

    public static string? Problem(string key, string username, string password)
    {
        if (username.Length == 0 && password.Length == 0) return null;
        if (key.Length > 0) return AIConfig.Message("err.mcpEitherCredential");
        if (username.Length == 0) return AIConfig.Message("err.mcpUsernameMissing");
        if (username.Contains(':')) return AIConfig.Message("err.mcpUsernameColon");
        if (username.Any(char.IsControl) || password.Any(char.IsControl)) return AIConfig.Message("err.mcpControlChars");
        if (Encoding.UTF8.GetByteCount(username) + 1 + Encoding.UTF8.GetByteCount(password) > MaximumBytes) return AIConfig.Message("err.mcpCredentialLong");
        return null;
    }

    public static string BasicHeader(string username, string password) => Convert.ToBase64String(Encoding.UTF8.GetBytes(username + ":" + password));

    /// <summary>The value stored in the credential vault: the bearer token, or the encoded username and password.</summary>
    public static string Pack(string key, string username, string password) => username.Length > 0 ? BasicPrefix + BasicHeader(username, password) : key;

    public static (string Key, string Username, string Password) Unpack(string secret)
    {
        if (!secret.StartsWith(BasicPrefix, StringComparison.Ordinal)) return (secret, "", "");
        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(secret[BasicPrefix.Length..]));
            var split = text.IndexOf(':');
            return split < 0 ? (secret, "", "") : ("", text[..split], text[(split + 1)..]);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException) { return (secret, "", ""); }
    }
}

/// <summary>Explicit MCP Streamable HTTP client. Wire names, protocol version and limits come from the MCP settings. No automatic tool calls, document access, or logging.</summary>
public sealed class MCPConnectionClient : IDisposable
{
    public static string SupportedProtocol => AIConfig.Current.Mcp.W("protocolVersion");
    public static int MaximumResponseBytes => AIConfig.Limit("responseBytes");
    private int MaximumArgumentCharacters => _m.Limit("mcp.callArgumentCharacters");
    private readonly AIMcpPreset _m;
    internal IReadOnlyDictionary<string, int>? ConnectionLimits { get; set; } = AIConfig.ConnectionLimits;
    internal string? ConnectionId { get; set; }
    private string Version => _m.W("protocolVersion");
    public Func<bool>? NetworkAllowed { get; set; }
    private HttpClient? _http;
    private MCPProcessTransport? _process;
    private readonly bool _injectedHttp;
    private bool _disposed;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Uri? _endpoint;
    private string _key = "";
    private string _basic = "";
    private string? _session;
    private int _nextId;
    private bool _initialized;
    private bool _hasTools;
    private readonly Dictionary<string, MCPTool> _knownTools = new(StringComparer.Ordinal);
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    public MCPConnectionClient(AIMcpPreset? settings = null) => _m = settings ?? AIConfig.Current.Mcp;

    internal MCPConnectionClient(HttpMessageHandler handler, AIMcpPreset? settings = null) : this(settings)
    {
        _injectedHttp = true;
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public Task<MCPServerInfo> InitializeAsync(Uri endpoint, string key, CancellationToken cancellationToken = default)
        => InitializeAsync(endpoint, key, "", "", cancellationToken);

    /// <summary>Connects with either a bearer token or an HTTP Basic username and password (RFC 7617), never both.</summary>
    public Task<MCPServerInfo> InitializeAsync(Uri endpoint, string key, string username, string password, CancellationToken cancellationToken = default)
        => InitializeAsync(endpoint, key, username, password, null, cancellationToken);

    internal Task<MCPServerInfo> InitializeAsync(MCPProcessSettings process, CancellationToken cancellationToken = default)
        => InitializeAsync(MCPProcessSettings.Address, "", "", "", process, cancellationToken);

    private async Task<MCPServerInfo> InitializeAsync(Uri endpoint, string key, string username, string password,
        MCPProcessSettings? process, CancellationToken cancellationToken)
    {
        using var settings = AIConfig.ForRequest(ConnectionLimits);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (process is null && !AIConnectionClient.IsAllowedEndpoint(endpoint)) throw new ArgumentException(AIConfig.Message("err.endpointNotAllowed"), nameof(endpoint));
        if (key.Length > _m.Limit("mcp.keyLength") || key.Any(c => c < 33 || c > 126)) throw new ArgumentException(AIConfig.Message("err.mcpKey", ("max", AIConnectionRules.FormatSendCharacters(_m.Limit("mcp.keyLength")))), nameof(key));
        if (MCPCredentials.Problem(key, username, password) is { } problem) throw new ArgumentException(problem);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CloseProcess();
            if (process is not null)
            {
                if (NetworkAllowed?.Invoke() == false) throw new InvalidOperationException(AIConfig.Message("err.mcpOffline"));
                _process = new MCPProcessTransport(process);
            }
            else if (!_injectedHttp) { _http?.Dispose(); _http = AIConnectionClient.OpenTransport(endpoint, ConnectionId); }
            _endpoint = endpoint; _key = key; _basic = username.Length > 0 ? MCPCredentials.BasicHeader(username, password) : "";
            _session = null; _initialized = false; _knownTools.Clear();
            using var deadline = Deadline(cancellationToken);
            var result = await RequestAsync(_m.W("initializeMethod"), new Dictionary<string, object>
            {
                [_m.W("protocolVersionField")] = Version, [_m.W("capabilitiesField")] = new Dictionary<string, object>(),
                [_m.W("clientInfoField")] = new Dictionary<string, object> { [_m.W("nameField")] = _m.W("clientName"), [_m.W("versionField")] = ProductVersion.Current },
            }, deadline.Token, initializing: true).ConfigureAwait(false);
            if (String(result, _m.W("protocolVersionField"), _m.Limit("mcp.versionLength")) != Version)
                throw new InvalidOperationException(AIConfig.Message("err.mcpVersion", ("version", Version)));
            if (!result.TryGetProperty(_m.W("serverInfoField"), out var info) || info.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException(AIConfig.Message("err.mcpNoServerInfo"));
            _hasTools = result.TryGetProperty(_m.W("capabilitiesField"), out var capabilities) && capabilities.ValueKind == JsonValueKind.Object
                && capabilities.TryGetProperty(_m.W("toolsField"), out var toolCapability) && toolCapability.ValueKind == JsonValueKind.Object;
            await NotifyAsync(_m.W("initializedNotification"), new Dictionary<string, object>(), deadline.Token).ConfigureAwait(false);
            _initialized = true;
            return new MCPServerInfo(String(info, _m.W("nameField"), _m.Limit("mcp.nameLength")), String(info, _m.W("versionField"), _m.Limit("mcp.nameLength")), Version, _hasTools);
        }
        catch { CloseProcess(); _initialized = false; _key = ""; _basic = ""; _session = null; throw; }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<MCPTool>> ListToolsAsync(CancellationToken cancellationToken = default)
    {
        using var settings = AIConfig.ForRequest(ConnectionLimits);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureInitialized();
            _knownTools.Clear();
            if (!_hasTools) return [];
            using var deadline = Deadline(cancellationToken);
            var tools = new List<MCPTool>(); var cursors = new HashSet<string>(StringComparer.Ordinal);
            string? cursor = null;
            for (var page = 0; page < _m.Limit("mcp.pages"); page++)
            {
                var result = await RequestAsync(_m.W("toolsListMethod"), cursor is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [_m.W("cursorField")] = cursor }, deadline.Token).ConfigureAwait(false);
                if (!result.TryGetProperty(_m.W("toolsField"), out var array) || array.ValueKind != JsonValueKind.Array)
                    throw new InvalidOperationException(AIConfig.Message("err.mcpToolsInvalid"));
                foreach (var tool in array.EnumerateArray())
                {
                    var name = String(tool, _m.W("nameField"), _m.Limit("mcp.toolNameLength"));
                    if (name.Length == 0 || tools.Any(t => t.Name == name)) throw new InvalidOperationException(AIConfig.Message("err.mcpToolName"));
                    if (!tool.TryGetProperty(_m.W("inputSchemaField"), out var schema) || schema.ValueKind != JsonValueKind.Object)
                        throw new InvalidOperationException(AIConfig.Message("err.mcpNoSchema"));
                    var readOnly = tool.TryGetProperty(_m.W("annotationsField"), out var notes) && notes.ValueKind == JsonValueKind.Object
                        && notes.TryGetProperty(_m.W("readOnlyHintField"), out var hint) && hint.ValueKind == JsonValueKind.True
                        && (!notes.TryGetProperty(_m.W("destructiveHintField"), out var destructive) || destructive.ValueKind == JsonValueKind.False);
                    tools.Add(new MCPTool(name, OptionalString(tool, _m.W("descriptionField"), _m.Limit("mcp.descriptionLength")), schema.GetRawText()) { ReadOnly = readOnly, RequiresManualReview = notes.ValueKind == JsonValueKind.Undefined ||
                        notes.ValueKind == JsonValueKind.Object && !notes.TryGetProperty(_m.W("readOnlyHintField"), out _)
                            && (!notes.TryGetProperty(_m.W("destructiveHintField"), out var effect) || effect.ValueKind == JsonValueKind.False) });
                    if (tools.Count > _m.Limit("mcp.discoveryTools")) throw new InvalidOperationException(AIConfig.Message("err.mcpTooManyTools", ("max", _m.Limit("mcp.discoveryTools").ToString(System.Globalization.CultureInfo.CurrentCulture))));
                }
                cursor = result.TryGetProperty(_m.W("nextCursorField"), out var next) && next.ValueKind == JsonValueKind.Null
                    ? "" : OptionalString(result, _m.W("nextCursorField"), _m.Limit("mcp.cursorLength"));
                if (cursor.Length == 0)
                {
                    _knownTools.Clear(); foreach (var tool in tools) _knownTools[tool.Name] = tool;
                    return tools;
                }
                if (!cursors.Add(cursor)) throw new InvalidOperationException(AIConfig.Message("err.mcpCursorRepeat"));
            }
            throw new InvalidOperationException(AIConfig.Message("err.mcpPages", ("max", _m.Limit("mcp.pages").ToString(System.Globalization.CultureInfo.CurrentCulture))));
        }
        finally { _gate.Release(); }
    }

    /// <summary>The UI must review the exact tool name, endpoint, and arguments before calling this method.</summary>
    public async Task<string> CallToolAsync(MCPTool tool, string reviewedArgumentsJson, CancellationToken cancellationToken = default)
    {
        using var settings = AIConfig.ForRequest(ConnectionLimits);
        ArgumentNullException.ThrowIfNull(tool);
        if (reviewedArgumentsJson.Length > MaximumArgumentCharacters) throw new ArgumentException(AIConfig.Message("err.mcpArgsLong", ("max", AIConnectionRules.FormatSendCharacters(MaximumArgumentCharacters))), nameof(reviewedArgumentsJson));
        using var arguments = JsonDocument.Parse(reviewedArgumentsJson);
        if (arguments.RootElement.ValueKind != JsonValueKind.Object) throw new ArgumentException(AIConfig.Message("err.mcpArgsObject"), nameof(reviewedArgumentsJson));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureInitialized();
            if (!_knownTools.TryGetValue(tool.Name, out var advertised)) throw new InvalidOperationException(AIConfig.Message("err.mcpSelectTool"));
            if (MCPAnswerEngine.InvalidArgument(JsonNode.Parse(advertised.InputSchema), arguments.RootElement.Deserialize<JsonNode>()) is { } invalid)
                throw new ArgumentException(AIConfig.Message("err.mcpWrongKind", ("key", invalid), ("tool", tool.Name)), nameof(reviewedArgumentsJson));
            using var deadline = Deadline(cancellationToken);
            var result = await RequestAsync(_m.W("toolsCallMethod"), new Dictionary<string, object> { [_m.W("nameField")] = tool.Name, [_m.W("argumentsField")] = arguments.RootElement }, deadline.Token).ConfigureAwait(false);
            return result.GetRawText();
        }
        finally { _gate.Release(); }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        using var settings = AIConfig.ForRequest(ConnectionLimits);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_endpoint is not null && _initialized && _session is not null)
            {
                using var deadline = Deadline(cancellationToken);
                using var request = NewRequest(HttpMethod.Delete);
                using var response = await _http!.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
                // A server may decline explicit session termination with 405; local secrets are cleared regardless.
            }
        }
        catch (HttpRequestException) { throw new InvalidOperationException(AIConfig.Message("err.mcpCloseUnconfirmed")); }
        catch (IOException) { throw new InvalidOperationException(AIConfig.Message("err.mcpCloseUnreadable")); }
        finally { CloseProcess(); _initialized = false; _knownTools.Clear(); _key = ""; _basic = ""; _session = null; _endpoint = null; _gate.Release(); }
    }

    private void EnsureInitialized()
    { if (!_initialized) throw new InvalidOperationException(AIConfig.Message("err.mcpNotInitialized")); }
    private CancellationTokenSource Deadline(CancellationToken token)
    { var source = CancellationTokenSource.CreateLinkedTokenSource(token); source.CancelAfter(TimeSpan.FromSeconds(_m.Limit("mcp.deadlineSeconds"))); return source; }

    private HttpRequestMessage NewRequest(HttpMethod method)
    {
        var request = new HttpRequestMessage(method, _endpoint);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(_m.W("jsonMediaType")));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(_m.W("streamMediaType")));
        if (_basic.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue(_m.W("basicScheme"), _basic);
        else if (_key.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue(_m.W("bearerScheme"), _key);
        if (_session is not null) request.Headers.Add(_m.W("sessionHeader"), _session);
        request.Headers.Add(_m.W("protocolHeader"), Version);
        return request;
    }

    private async Task NotifyAsync(string method, object parameters, CancellationToken ct)
    {
        var message = new Dictionary<string, object> { [_m.W("jsonRpcField")] = _m.W("jsonRpcVersion"), [_m.W("methodField")] = method, [_m.W("paramsField")] = parameters };
        if (_process is { } process)
        {
            await process.SendAsync(JsonSerializer.Serialize(message), ct).ConfigureAwait(false);
            return;
        }
        using var request = NewRequest(HttpMethod.Post);
        request.Content = JsonContent(message);
        using var response = await SendAsync(request, ct).ConfigureAwait(false);
        if ((int)response.StatusCode != _m.Limit("mcp.ackStatus")) throw new InvalidOperationException(AIConfig.Message("err.mcpNoAck", ("status", _m.Limit("mcp.ackStatus").ToString(System.Globalization.CultureInfo.CurrentCulture))));
    }

    private async Task<JsonElement> RequestAsync(string method, object parameters, CancellationToken ct, bool initializing = false)
    {
        var id = ++_nextId;
        try
        {
            var message = new Dictionary<string, object> { [_m.W("jsonRpcField")] = _m.W("jsonRpcVersion"), [_m.W("idField")] = id, [_m.W("methodField")] = method, [_m.W("paramsField")] = parameters };
            if (_process is { } process)
            {
                if (NetworkAllowed?.Invoke() == false) throw new InvalidOperationException(AIConfig.Message("err.mcpOffline"));
                await process.SendAsync(JsonSerializer.Serialize(message), ct).ConfigureAwait(false);
                while (true)
                {
                    var bytes = await process.ReceiveAsync(ct).ConfigureAwait(false);
                    if (ParseResponse(bytes, id) is { } result) return result;
                }
            }
            using var request = NewRequest(HttpMethod.Post);
            request.Content = JsonContent(message);
            using var response = await SendAsync(request, ct).ConfigureAwait(false);
            if (initializing && response.Headers.TryGetValues(_m.W("sessionHeader"), out var sessions))
            {
                var session = sessions.Single();
                if (session.Length == 0 || session.Length > _m.Limit("mcp.sessionIdLength") || session.Any(c => c < 33 || c > 126)) throw new InvalidOperationException(AIConfig.Message("err.mcpSessionInvalid"));
                _session = session;
            }
            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (mediaType != _m.W("jsonMediaType") && mediaType != _m.W("streamMediaType")) throw new InvalidOperationException(AIConfig.Message("err.mcpMediaType"));
            using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            return mediaType == _m.W("streamMediaType")
                ? await ReadEventResponseAsync(input, id, ct).ConfigureAwait(false)
                : ParseResponse(await ReadBoundedAsync(input, ct).ConfigureAwait(false), id) ?? throw new InvalidOperationException(AIConfig.Message("err.mcpOtherResponse"));
        }
        catch (HttpRequestException) { throw new InvalidOperationException(AIConfig.Message("err.mcpConnectionFailed")); }
        catch (IOException) { throw new InvalidOperationException(AIConfig.Message("err.mcpUnreadable")); }
        catch (OperationCanceledException)
        {
            // The compatibility protocol uses an explicit cancellation notification.
            // Its acknowledgement cannot guarantee that a remote effect was stopped.
            if (_process is not null)
            {
                CloseProcess();
                _initialized = false;
            }
            else if (_initialized && method != _m.W("initializeMethod"))
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(_m.Limit("mcp.cancelSeconds")));
                try { await NotifyAsync(_m.W("cancelledNotification"), new Dictionary<string, object> { [_m.W("requestIdField")] = id, [_m.W("reasonField")] = AIConfig.Message("err.mcpCancelReason") }, stop.Token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or OperationCanceledException) { }
            }
            throw;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (NetworkAllowed?.Invoke() == false) throw new InvalidOperationException(AIConfig.Message("err.mcpOffline"));
        var response = await _http!.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode; response.Dispose();
            if (status == _m.Limit("mcp.expiredStatus")) { _initialized = false; _knownTools.Clear(); throw new InvalidOperationException(AIConfig.Message("err.mcpExpired")); }
            throw new InvalidOperationException(AIConfig.Message("err.mcpHttp", ("status", status.ToString(System.Globalization.CultureInfo.CurrentCulture))));
        }
        if (response.Content.Headers.ContentLength > MaximumResponseBytes) { response.Dispose(); throw new InvalidOperationException(AIConfig.Message("err.mcpTooLarge")); }
        return response;
    }

    private StringContent JsonContent(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, _m.W("jsonMediaType"));
    private static string String(JsonElement value, string property, int limit)
    {
        var result = OptionalString(value, property, limit);
        return result.Length == 0 ? throw new InvalidOperationException(AIConfig.Message("err.mcpMissingInfo")) : result;
    }
    private static string OptionalString(JsonElement value, string property, int limit)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(property, out var field)) return "";
        if (field.ValueKind != JsonValueKind.String) throw new InvalidOperationException(AIConfig.Message("err.mcpTextField"));
        var text = field.GetString() ?? "";
        if (text.Length > limit) throw new InvalidOperationException(AIConfig.Message("err.mcpFieldLimit"));
        return text;
    }
    private JsonElement? ParseResponse(byte[] bytes, int id)
    {
        using var message = JsonDocument.Parse(bytes);
        var root = message.RootElement;
        if (root.ValueKind != JsonValueKind.Object || OptionalString(root, _m.W("jsonRpcField"), _m.Limit("mcp.versionLength")) != _m.W("jsonRpcVersion")) throw new InvalidOperationException(AIConfig.Message("err.mcpNotJsonRpc"));
        if (root.TryGetProperty(_m.W("methodField"), out _))
        {
            if (root.TryGetProperty(_m.W("idField"), out _)) throw new InvalidOperationException(AIConfig.Message("err.mcpServerRequest"));
            return null; // Untrusted server notifications never trigger actions.
        }
        if (!root.TryGetProperty(_m.W("idField"), out var responseId) || responseId.ValueKind != JsonValueKind.Number || !responseId.TryGetInt32(out var number) || number != id) return null;
        if (root.TryGetProperty(_m.W("errorField"), out _)) throw new InvalidOperationException(AIConfig.Message("err.mcpRejected"));
        if (!root.TryGetProperty(_m.W("resultField"), out var result) || result.ValueKind != JsonValueKind.Object) throw new InvalidOperationException(AIConfig.Message("err.mcpNoResult"));
        return result.Clone();
    }
    private static async Task<byte[]> ReadBoundedAsync(Stream input, CancellationToken ct)
    {
        using var output = new MemoryStream(); var buffer = new byte[AIConfig.Limit("io.bufferBytes")];
        while (true)
        {
            var count = await input.ReadAsync(buffer, ct).ConfigureAwait(false); if (count == 0) return output.ToArray();
            if (output.Length + count > MaximumResponseBytes) throw new InvalidOperationException(AIConfig.Message("err.mcpTooLarge"));
            output.Write(buffer, 0, count);
        }
    }
    private async Task<JsonElement> ReadEventResponseAsync(Stream input, int id, CancellationToken ct)
    {
        var buffer = new byte[AIConfig.Limit("io.bufferBytes")]; var total = 0; var afterCarriageReturn = false;
        var dataPrefix = _m.W("sseDataPrefix");
        using var line = new MemoryStream(); using var data = new MemoryStream();
        while (true)
        {
            var count = await input.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (count == 0) throw new InvalidOperationException(AIConfig.Message("err.mcpStreamEnded"));
            total += count;
            if (total > MaximumResponseBytes) throw new InvalidOperationException(AIConfig.Message("err.mcpStreamTooLarge"));
            for (var i = 0; i < count; i++)
            {
                if (afterCarriageReturn && buffer[i] == 10) { afterCarriageReturn = false; continue; }
                afterCarriageReturn = buffer[i] == 13;
                if (buffer[i] is not (10 or 13)) { line.WriteByte(buffer[i]); continue; }
                var text = StrictUtf8.GetString(line.ToArray()); line.SetLength(0);
                if (text.Length > 0 && text[0] == '\uFEFF') text = text[1..];
                if (text.Length == 0)
                {
                    if (data.Length == 0) continue;
                    var result = ParseResponse(data.ToArray(), id); data.SetLength(0);
                    if (result is { } found) return found;
                }
                else if (text.StartsWith(dataPrefix, StringComparison.Ordinal))
                {
                    var value = text.AsSpan(dataPrefix.Length); if (value.Length > 0 && value[0] == ' ') value = value[1..];
                    if (value.Length == 0) continue;
                    if (data.Length > 0) data.WriteByte(10);
                    var encoded = Encoding.UTF8.GetBytes(value.ToString()); data.Write(encoded);
                }
            }
        }
    }
    private void CloseProcess() { _process?.Dispose(); _process = null; }

    public void Dispose() { CloseProcess(); _key = ""; _basic = ""; _session = null; _initialized = false; _disposed = true; _http?.Dispose(); }
}
