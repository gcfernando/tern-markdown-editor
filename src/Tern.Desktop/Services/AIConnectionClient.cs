using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Tern.App;
using Tern.App.AI;

namespace Tern.Desktop.Services;

/// <summary>Explicit text requests with bounded replies. No persistence or logging.</summary>
public sealed class AIConnectionClient : IDisposable
{
    internal static bool IsTransportFailure(Exception? error) => error is HttpRequestException or IOException or OperationCanceledException;

    private sealed record TransportOptions(int MaximumConnections, int LifetimeMinutes, int IdleMinutes, int ConnectSeconds);
    private sealed class TransportPool(TransportOptions options) : IDisposable
    {
        internal readonly SocketsHttpHandler Handler = new()
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = true, Credentials = null,
            MaxConnectionsPerServer = options.MaximumConnections,
            PooledConnectionLifetime = TimeSpan.FromMinutes(options.LifetimeMinutes),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(options.IdleMinutes),
            ConnectTimeout = TimeSpan.FromSeconds(options.ConnectSeconds),
        };
        internal int Clients;
        internal long LastRelease;
        public void Dispose() => Handler.Dispose();
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<(Uri Endpoint, string? Connection, TransportOptions Options), TransportPool> Pools = [];

    internal static HttpClient OpenTransport(Uri endpoint, string? connection = null)
    {
        var options = new TransportOptions(AIConfig.Limit("http.maxConnections"), AIConfig.Limit("http.lifetimeMinutes"),
            AIConfig.Limit("http.idleMinutes"), AIConfig.Limit("http.connectSeconds"));
        lock (Gate)
        {
            var now = Environment.TickCount64;
            foreach (var item in Pools.Where(item => item.Value.Clients == 0 &&
                now - item.Value.LastRelease >= TimeSpan.FromMinutes(item.Key.Options.IdleMinutes).TotalMilliseconds).ToArray())
            {
                Pools.Remove(item.Key);
                item.Value.Dispose();
            }
            var key = (endpoint, connection, options);
            if (!Pools.TryGetValue(key, out var pool)) Pools[key] = pool = new TransportPool(options);
            pool.Clients++;
            return new TransportLease(pool) { Timeout = Timeout.InfiniteTimeSpan };
        }
    }

    private sealed class TransportLease(TransportPool pool) : HttpClient(pool.Handler, disposeHandler: false)
    {
        private int _closed;
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing || Interlocked.Exchange(ref _closed, 1) != 0) return;
            lock (Gate)
                if (--pool.Clients == 0) pool.LastRelease = Environment.TickCount64;
        }
    }

    public Func<bool>? NetworkAllowed { get; set; }
    private void EnsureNetworkAllowed()
    { if (NetworkAllowed?.Invoke() == false) throw new InvalidOperationException(AIConfig.Message("err.offlineAI")); }
    private readonly HttpClient? _injectedHttp;
    private readonly HttpClient? _injectedGuideHttp;
    private bool _disposed;
    private static int MaximumResponseBytes => AIConfig.Limit("responseBytes");

    public AIConnectionClient() { }
    internal AIConnectionClient(HttpMessageHandler handler, HttpMessageHandler? modelGuideHandler = null)
    {
        _injectedHttp = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        if (modelGuideHandler is not null) _injectedGuideHttp = new HttpClient(modelGuideHandler);
    }

    public static bool IsAllowedEndpoint(Uri endpoint) => endpoint.IsAbsoluteUri && string.IsNullOrEmpty(endpoint.UserInfo)
        && string.IsNullOrEmpty(endpoint.Query) && string.IsNullOrEmpty(endpoint.Fragment)
        && (endpoint.Scheme == Uri.UriSchemeHttps || endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback);

    public Task<string> SendAsync(Uri endpoint, string model, string apiKey, string reviewedMessage, CancellationToken cancellationToken) =>
        SendAsync(endpoint, model, apiKey, reviewedMessage, null, cancellationToken);

    public async Task<string> SendAsync(Uri endpoint, string model, string apiKey, string reviewedMessage, IAIProviderAdapter? provider, CancellationToken cancellationToken, string? workspaceId = null, int? timeoutSeconds = null)
    {
        if (string.IsNullOrWhiteSpace(reviewedMessage)) throw new ArgumentException(AIConfig.Message("err.enterMessage"), nameof(reviewedMessage));
        return await SendAsync(endpoint, model, apiKey, AIRequest.ConnectionTest(reviewedMessage), provider, cancellationToken, workspaceId, timeoutSeconds).ConfigureAwait(false);
    }

    public Task<string> SendAsync(Uri endpoint, string model, string apiKey, AIRequest request, CancellationToken cancellationToken) =>
        SendAsync(endpoint, model, apiKey, request, null, cancellationToken);

    public async Task<string> SendAsync(Uri endpoint, string model, string apiKey, AIRequest request, IAIProviderAdapter? provider, CancellationToken cancellationToken, string? workspaceId = null, int? timeoutSeconds = null)
        => await SendGuardedAsync(endpoint, model, apiKey, request, provider, null, workspaceId, timeoutSeconds, cancellationToken).ConfigureAwait(false);

    /// <summary>Reports incomplete text as ordered deltas; only the returned value is a completed reply.</summary>
    public Task<string> SendStreamingAsync(Uri endpoint, string model, string apiKey, AIRequest request, IAIProviderAdapter? provider,
        IProgress<string> partial, CancellationToken cancellationToken, string? workspaceId = null, int? timeoutSeconds = null)
    {
        ArgumentNullException.ThrowIfNull(partial);
        return SendGuardedAsync(endpoint, model, apiKey, request, provider, partial, workspaceId, timeoutSeconds, cancellationToken);
    }

    private async Task<string> SendGuardedAsync(Uri endpoint, string model, string apiKey, AIRequest request, IAIProviderAdapter? provider,
        IProgress<string>? partial, string? workspaceId, int? timeoutSeconds, CancellationToken cancellationToken)
    {
        try
        {
            return await SendCoreAsync(endpoint, model, apiKey, request, provider, partial, workspaceId, timeoutSeconds, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        { throw new InvalidOperationException(AIConfig.Message("err.timedOut"), ex); }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException(AIConfig.Message("err.connectionFailed"), ex);
        }
        catch (IOException ex)
        {
            throw new InvalidOperationException(AIConfig.Message("err.responseUnreadable"), ex);
        }
    }

    private async Task<string> SendCoreAsync(Uri endpoint, string model, string apiKey, AIRequest request, IAIProviderAdapter? provider,
        IProgress<string>? partial, string? workspaceId, int? timeoutSeconds, CancellationToken cancellationToken)
    {
        if (!IsAllowedEndpoint(endpoint)) throw new ArgumentException(AIConfig.Message("err.endpointNotAllowed"), nameof(endpoint));
        if (string.IsNullOrWhiteSpace(model) || model.Length > AIConfig.Limit("modelLength")) throw new ArgumentException(AIConfig.Message("err.modelName", ("max", AIConfig.Limit("modelLength").ToString(System.Globalization.CultureInfo.CurrentCulture))), nameof(model));
        if (apiKey.Length > AIConfig.Limit("credentialLength") || apiKey.Any(c => c < 33 || c > 126)) throw new ArgumentException(AIConfig.Message("err.apiKey", ("max", AIConnectionRules.FormatSendCharacters(AIConfig.Limit("credentialLength")))), nameof(apiKey));
        ArgumentNullException.ThrowIfNull(request);
        if (!request.HasUserContent) throw new ArgumentException(AIConfig.Message("err.enterMessage"), nameof(request));
        if (request.CharacterCount > AIConnectionRules.MaximumSendCharacters) throw new ArgumentException(AIConfig.Message("err.requestTooLong", ("max", AIConnectionRules.FormatSendCharacters(AIConnectionRules.MaximumSendCharacters))), nameof(request));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(RequestTimeout(endpoint, timeoutSeconds));
        cancellationToken = deadline.Token;
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var leasedHttp = _injectedHttp is null ? OpenTransport(endpoint, request.ConnectionId) : null;
        var http = _injectedHttp ?? leasedHttp!;
        var adapter = provider ?? AIProviders.Get(AIConfig.Current.DefaultProtocol);
        var preset = adapter.Preset;
        var token = deadline.Token;
        async Task<string> PostAsync(string body, bool streaming, int? outputTokens)
        {
            if (request.Capacity?.InputCeiling(outputTokens) is { } budget
                && Encoding.UTF8.GetByteCount(body) > budget)
                throw new AIModelBudgetException(budget);
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint);
            AddAuthentication(httpRequest, preset, apiKey, workspaceId);
            if (streaming)
            {
                httpRequest.Headers.Accept.Clear();
                httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(preset.StreamAccept));
                httpRequest.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(preset.W("jsonMediaType"), double.Parse(preset.W("streamFallbackQuality"), System.Globalization.CultureInfo.InvariantCulture)));
            }
            httpRequest.Content = new StringContent(body, Encoding.UTF8, preset.W("jsonMediaType"));
            EnsureNetworkAllowed();
            using var response = await http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (streaming && response.IsSuccessStatusCode && AIStreamingResponse.Matches(preset, ResponseMediaType(response)))
            {
                if (response.Content.Headers.ContentLength > MaximumResponseBytes)
                    throw new InvalidOperationException(ResponseTooLargeMessage);
                using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                return await AIStreamingResponse.ReadAsync(adapter, input, partial!, MaximumResponseBytes, token).ConfigureAwait(false);
            }
            using var json = await ReadJsonAsync(response, apiKey, preset, token).ConfigureAwait(false);
            if (json.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidOperationException(AIConfig.Message("err.unreadableReply"));
            AIUsage.Publish(AIUsage.Read(json.RootElement, preset));
            return adapter.ReadResponse(json.RootElement);
        }
        var capped = adapter is IReplyTokenLimitAdapter && preset.ReplyTokenCap > 0;
        var wire = AIWireOptions.For(request, endpoint, model, adapter, apiKey, workspaceId);
        var modelKey = wire.Key;
        var streaming = partial is not null && wire.Profile.Stream && adapter.SupportsStreaming && wire.CanStream;
        var replyLimit = KnownReplyLimit(adapter, wire);
        var capRetried = false;
        var maximumAttempts = AIConfig.Limit("http.compatibilityAttempts");
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var body = SerializeRequest(adapter, model, wire, streaming, replyLimit);
                return await PostAsync(body, streaming, replyLimit ?? adapter.RequestedOutputTokens(request)).ConfigureAwait(false);
            }
            catch (AIServiceException error) when (attempt < maximumAttempts && capped && !capRetried && error.ReplyTokenLimit >= preset.MinimumReportedReplyCap)
            {
                capRetried = true;
                replyLimit = Math.Min(error.ReplyTokenLimit!.Value, preset.ReplyTokenCap);
                ReplyLimits.Remember(modelKey, replyLimit.Value);
            }
            catch (AIServiceException error) when (attempt < maximumAttempts && !capped && wire.TryDrop(error))
            {
                // The service does not support one optional setting; it is remembered and left out from now on.
            }
            catch (AIServiceException error) when (attempt < maximumAttempts && streaming && error.StreamingRejected)
            {
                // Only a specific pre-generation parameter rejection permits replay.
                wire.RememberStreamingRejection();
                streaming = false;
            }
        }
    }

    private static readonly ReplyLimitCache ReplyLimits = new();

    internal static int? KnownReplyLimit(IAIProviderAdapter adapter, AIWireOptions wire) =>
        adapter is IReplyTokenLimitAdapter && adapter.Preset.ReplyTokenCap > 0 && ReplyLimits.TryGetValue(wire.Key, out var known)
            ? Math.Min(known, adapter.Preset.ReplyTokenCap) : null;

    internal static string SerializeRequest(IAIProviderAdapter adapter, string model, AIWireOptions wire, bool streaming, int? replyLimit)
    {
        if (adapter is IReplyTokenLimitAdapter capped && replyLimit is { } cap)
            return capped.CreateCappedRequest(model, wire.Request, cap, streaming);
        var role = adapter.Preset.W("systemRole");
        return streaming ? adapter.CreateStreamingRequest(model, wire.Request, role, wire) : adapter.CreateRequest(model, wire.Request, role, wire);
    }

    private static string? ResponseMediaType(HttpResponseMessage response) => response.Content.Headers.ContentType?.MediaType;

    private static string ResponseTooLargeMessage => AIConfig.Message("err.responseTooLarge", ("mib", (MaximumResponseBytes / AIConfig.Limit("responseBytes.unit")).ToString(System.Globalization.CultureInfo.CurrentCulture)));

    internal static TimeSpan RequestTimeout(Uri endpoint, int? seconds)
    {
        if (seconds < AIConfig.Limit("timeout.min") || seconds > AIConfig.Limit("timeout.max")) throw new ArgumentOutOfRangeException(nameof(seconds));
        // A long reply can take minutes on any service, so remote and local connections wait the same time.
        return TimeSpan.FromSeconds(seconds ?? AIConfig.Limit("requestSeconds"));
    }

    public static string ValidationMessage => AIConfig.Prompt("connectionTest.message");
    internal static string StructuredValidationMessage => AIConfig.Prompt("connectionTest.structured");

    internal static AIRequest ValidationRequest(AIConnectionInputs input) =>
        AIRequest.ConnectionTest(input.CheckStructuredReply ? StructuredValidationMessage : ValidationMessage) with
        { ReasoningEffort = input.ReasoningEffort, ReasoningToggle = input.ReasoningToggle, ReasoningTogglePath = input.ReasoningTogglePath, ReasoningToggleValue = input.ReasoningToggleValue,
            Capacity = input.Capacity, ConnectionId = input.ConnectionId };

    internal static bool FitsInputBudget(IAIProviderAdapter adapter, string model, AIWireOptions wire, bool streaming)
    {
        var replyLimit = KnownReplyLimit(adapter, wire);
        if (wire.Request.Capacity?.InputCeiling(replyLimit ?? adapter.RequestedOutputTokens(wire.Request)) is not { } available) return true;
        var useStream = streaming && adapter.SupportsStreaming && wire.Profile.Stream && wire.CanStream;
        return Encoding.UTF8.GetByteCount(SerializeRequest(adapter, model, wire, useStream, replyLimit)) <= available;
    }

    /// <summary>Explicit live generation probe. Never includes the user's message or document.</summary>
    public async Task<AIConnectionCheck> ValidateAsync(AIConnectionInputs input, CancellationToken cancellationToken)
    {
        using var settings = AIConfig.ForRequest(input.Preset.Limits);
        var errors = AIConnectionRules.Errors(input);
        if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors.Values), nameof(input));
        var answer = await SendAsync(new Uri(input.Endpoint), input.Model, input.Credential, ValidationRequest(input),
            AIProviders.Create(input.Preset), cancellationToken, input.WorkspaceId, input.TimeoutSeconds).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(answer)) throw new InvalidOperationException(AIConfig.Message("err.emptyTest"));
        return new AIConnectionCheck(DateTimeOffset.Now, AIConfig.Message("check.generationResponded"), input.Credential.Length == 0
            ? AIConfig.Message("check.noCredential") : AIConfig.Message("check.credentialAccepted"),
            AIConfig.Message("check.modelGenerated"), AIConfig.Message("check.passed"), [])
        {
            ValidatedModel = new(input.Model, true, input.CheckStructuredReply ? AnsweredStructuredProbe(answer) : null)
        };
    }

    private static bool AnsweredStructuredProbe(string answer)
    {
        try
        {
            var root = JsonElement.Parse(answer);
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("reply", out var value)
                && value.ValueKind == JsonValueKind.String && value.ValueEquals("OK");
        }
        catch (JsonException) { return false; }
    }

    internal async Task<AIModelCapabilities> ReadOllamaModelAsync(AIConnectionInputs input, CancellationToken cancellationToken)
    {
        using var settings = AIConfig.ForRequest(input.Preset.Limits);
        var errors = AIConnectionRules.Errors(input);
        if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors.Values), nameof(input));
        ObjectDisposedException.ThrowIf(_disposed, this);
        var endpoint = OllamaModelDetails.Endpoint(input.Preset, input.Endpoint)
            ?? throw new InvalidOperationException(AIConfig.Message("err.modelDetailsEndpoint"));
        using var leased = _injectedHttp is null ? OpenTransport(endpoint, input.ConnectionId) : null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout(endpoint, input.TimeoutSeconds));
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { model = input.Model }), Encoding.UTF8, "application/json")
        };
        AddAuthentication(request, input.Preset, input.Credential, input.WorkspaceId);
        EnsureNetworkAllowed();
        try
        {
            using var response = await (_injectedHttp ?? leased!).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            using var document = await ReadJsonAsync(response, input.Credential, input.Preset, timeout.Token).ConfigureAwait(false);
            var details = OllamaModelDetails.Read(input.Model, document.RootElement, AIProviders.Create(input.Preset), new Uri(input.Endpoint));
            // An already-loaded model can have a smaller allocation than its published maximum.
            using var running = new HttpRequestMessage(HttpMethod.Get, new UriBuilder(endpoint) { Path = endpoint.AbsolutePath[..^4] + "ps" }.Uri);
            AddAuthentication(running, input.Preset, input.Credential, input.WorkspaceId);
            EnsureNetworkAllowed();
            try
            {
                using var live = await (_injectedHttp ?? leased!).SendAsync(running, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (!live.IsSuccessStatusCode) return details;
                using var state = await ReadJsonAsync(live, input.Credential, input.Preset, timeout.Token).ConfigureAwait(false);
                if (state.RootElement.ValueKind == JsonValueKind.Object && state.RootElement.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array)
                    foreach (var active in models.EnumerateArray())
                        if (active.ValueKind == JsonValueKind.Object && active.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String && name.ValueEquals(input.Model)
                            && active.TryGetProperty("context_length", out var length) && length.ValueKind == JsonValueKind.Number && length.TryGetInt32(out var allocated) && allocated > 0)
                            return details with { Capacity = new AIModelCapacity(null, Math.Min(details.Capacity?.ContextTokens ?? allocated, allocated)) };
            }
            catch (HttpRequestException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return details;
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is (IOException or JsonException or InvalidOperationException or OperationCanceledException))
            {
                // Older servers and proxies may only support model inspection.
            }
            cancellationToken.ThrowIfCancellationRequested();
            return details;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new InvalidOperationException(AIConfig.Message("err.checkTimedOut")); }
        catch (HttpRequestException) { throw new InvalidOperationException(AIConfig.Message("err.cannotReach")); }
    }

    internal async Task<AIConnectionCheck> CheckWizardModelsAsync(AIConnectionInputs input, CancellationToken cancellationToken)
    {
        var catalog = await CheckAsync(input, cancellationToken).ConfigureAwait(false);
        var provider = AIConfig.Current.FindProvider(input.ServiceId);
        if (catalog.Models.Count == 0 || provider?.PublicModelGuide is null ||
            input.Protocol != provider.Protocol || input.Endpoint != provider.Endpoint ||
            AIConnectionRules.ModelListEndpoint(input) != provider.ModelsEndpoint ||
            !Uri.TryCreate(provider.PublicModelGuide, UriKind.Absolute, out var guide) || guide.Scheme != Uri.UriSchemeHttps ||
            !IsAllowedEndpoint(guide) || (_injectedHttp is not null && _injectedGuideHttp is null)) return catalog;

        using var settings = AIConfig.ForRequest(input.Preset.Limits);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(AIConfig.Limit("modelGuide.timeoutSeconds")));
        // The public reference receives no API key, account model IDs, workspace headers or document content.
        using var transport = _injectedGuideHttp is null ? OpenTransport(guide) : null;
        try
        {
            EnsureNetworkAllowed();
            using var response = await (_injectedGuideHttp ?? transport!).GetAsync(guide,
                HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return catalog;
            var payload = await ReadPayloadAsync(response, timeout.Token).ConfigureAwait(false);
            var html = Encoding.UTF8.GetString(payload.Span);
            return PublicModelGuide.Apply(catalog, html);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return catalog; }
        catch (HttpRequestException) { return catalog; }
        catch (IOException) { return catalog; }
        catch (InvalidOperationException ex) when (ex.Message == ResponseTooLargeMessage) { return catalog; }
    }

    public async Task<AIConnectionCheck> CheckAsync(AIConnectionInputs input, CancellationToken cancellationToken)
    {
        using var settings = AIConfig.ForRequest(input.Preset.Limits);
        var errors = AIConnectionRules.Errors(input, requireModel: false);
        if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors.Values), nameof(input));
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var leasedHttp = _injectedHttp is null ? OpenTransport(new Uri(input.Endpoint)) : null;
        var http = _injectedHttp ?? leasedHttp!;
        var service = AIServices.Get(input.ServiceId);
        var modelsEndpoint = AIConnectionRules.ModelListEndpoint(input);
        if (modelsEndpoint is null)
            return new AIConnectionCheck(DateTimeOffset.Now, AIConfig.Message("check.noModelsUrl"), AIConfig.Message("check.notTested"),
                AIConfig.Message("check.modelNotVerifiedManual"), AIConfig.Message("check.noGeneration"), []);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(RequestTimeout(new Uri(input.Endpoint), input.TimeoutSeconds));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, modelsEndpoint);
            AddAuthentication(request, input.Preset, input.Credential, input.WorkspaceId);
            EnsureNetworkAllowed();
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            using var json = await ReadJsonAsync(response, input.Credential, input.Preset, deadline.Token).ConfigureAwait(false);
            var root = json.RootElement;
            JsonElement rows = default;
            var native = input.Preset.Opt("modelsNativeField") is { Length: > 0 } nativeField && root.TryGetProperty(nativeField, out rows);
            if (!native && !root.TryGetProperty(input.Preset.W("modelListField"), out rows) || rows.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException(AIConfig.Message("err.modelListFormat"));
            var contexts = new Dictionary<string, int>(StringComparer.Ordinal);
            var capacities = new Dictionary<string, AIModelCapacity>(StringComparer.Ordinal);
            var support = new Dictionary<string, bool?>(StringComparer.Ordinal);
            var efforts = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            var defaults = new Dictionary<string, string?>(StringComparer.Ordinal);
            var adapter = AIProviders.Create(input.Preset);
            var generationEndpoint = new Uri(input.Endpoint);
            var labels = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
            var toggles = new Dictionary<string, AIReasoningToggles>(StringComparer.Ordinal);
            var described = new HashSet<string>(StringComparer.Ordinal);
            var models = rows.EnumerateArray().Select(item =>
            {
                if (item.ValueKind != JsonValueKind.Object) return null;
                var id = item.TryGetProperty(native ? input.Preset.W("modelNameField") : input.Preset.W("modelIdField"), out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
                if (!string.IsNullOrWhiteSpace(id))
                {
                    var reported = adapter.ReadCapacity(item);
                    if (capacities.TryGetValue(id, out var earlier))
                        reported = new AIModelCapacity(
                            SmallerKnownLimit(earlier.MaximumInputTokens, reported.MaximumInputTokens),
                            SmallerKnownLimit(earlier.ContextTokens, reported.ContextTokens))
                            { MaximumOutputTokens = SmallerKnownLimit(earlier.MaximumOutputTokens, reported.MaximumOutputTokens) };
                    if (reported.ContextTokens is { } window) contexts[id] = window;
                    if (reported.MaximumInputTokens is not null || reported.ContextTokens is not null || reported.MaximumOutputTokens is not null) capacities[id] = reported;
                    var observed = adapter.SupportsTextGeneration(item, generationEndpoint);
                    support[id] = support.TryGetValue(id, out var previous) && previous != observed ? null : observed;
                    if (item.TryGetProperty("reasoning", out _) || item.TryGetProperty("request_schema", out _) || item.TryGetProperty("capabilities", out _)) described.Add(id);
                    var choices = adapter.ReasoningChoices(item);
                    var titles = adapter.ReasoningLabels(item);
                    var toggle = adapter.ReasoningToggleControls(item);
                    if (efforts.ContainsKey(id))
                    {
                        titles = titles.Where(pair => labels[id].GetValueOrDefault(pair.Key) == pair.Value)
                            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                        if (!Equals(toggle, toggles.GetValueOrDefault(id)))
                        {
                            // Conflicting wire types across duplicate entries cannot be sent reliably.
                            var previousToggle = toggles.GetValueOrDefault(id);
                            choices = choices.Where(value => toggle?.For(value) is null && toggle?.StringFor(value) is null &&
                                previousToggle?.For(value) is null && previousToggle?.StringFor(value) is null).ToArray();
                            toggle = null;
                        }
                    }
                    labels[id] = titles;
                    if (toggle is not null) toggles[id] = toggle;
                    else toggles.Remove(id);
                    var requirement = adapter.ReasoningRequirement(item, choices);
                    if (requirement.Required)
                        defaults[id] = defaults.TryGetValue(id, out var existingDefault) && existingDefault != requirement.Default ? null : requirement.Default;
                    efforts[id] = efforts.TryGetValue(id, out var existing)
                        ? existing.Intersect(choices, StringComparer.Ordinal).ToArray() : choices;
                }
                return id;
            }).Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name!).Distinct(StringComparer.Ordinal).ToArray();
            var listed = models.Contains(input.Model, StringComparer.Ordinal)
                || (service.ModelTagSuffix is { Length: > 0 } suffix && !input.Model.Contains(':', StringComparison.Ordinal) && models.Contains(input.Model + suffix, StringComparer.Ordinal));
            var localMissing = input.Model.Length > 0 && service.InstalledModelsOnly && native && !listed;
            return new AIConnectionCheck(DateTimeOffset.Now, AIConfig.Message("check.modelsResponded"),
                input.Credential.Length == 0 ? AIConfig.Message("check.noCredentialSent") : AIConfig.Message("check.listingSucceeded"),
                listed ? AIConfig.Message("check.modelListed") : localMissing ? AIConfig.Message("check.modelNotInstalled") : AIConfig.Message("check.modelNotInList"),
                AIConfig.Message("check.listingNotGeneration"), models, localMissing) { ModelsWithCapabilityMetadata = described, ContextTokens = contexts, TextGeneration = support, ReasoningChoices = efforts, ReasoningLabels = labels, ReasoningToggles = toggles, RequiredReasoningDefaults = defaults, Capacities = capacities };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new InvalidOperationException(AIConfig.Message("err.checkTimedOut")); }
        catch (HttpRequestException) { throw new InvalidOperationException(AIConfig.Message("err.cannotReach")); }
        catch (IOException) { throw new InvalidOperationException(AIConfig.Message("err.modelListUnreadable")); }
    }

    private static int? SmallerKnownLimit(int? first, int? second) =>
        first is int a && second is int b ? Math.Min(a, b) : first ?? second;

    private static void AddAuthentication(HttpRequestMessage request, AIProtocolPreset preset, string apiKey, string? workspaceId)
    {
        foreach (var (name, value) in preset.StaticHeaders) request.Headers.Add(name, value);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            if (preset.Auth.Scheme.Length == 0) request.Headers.Add(preset.Auth.Header, apiKey);
            else if (string.Equals(preset.Auth.Header, "Authorization", StringComparison.OrdinalIgnoreCase)) request.Headers.Authorization = new AuthenticationHeaderValue(preset.Auth.Scheme, apiKey);
            else request.Headers.Add(preset.Auth.Header, preset.Auth.Scheme + " " + apiKey);
        }
        if (preset.WorkspaceHeader is { Length: > 0 } workspaceHeader && !string.IsNullOrWhiteSpace(workspaceId)) request.Headers.Add(workspaceHeader, workspaceId);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(preset.W("jsonMediaType")));
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, string apiKey, AIProtocolPreset preset, CancellationToken cancellationToken)
    {
        var payload = await ReadPayloadAsync(response, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw ServiceError(response, Encoding.UTF8.GetString(payload.Span), apiKey, preset);
        try { return JsonDocument.Parse(payload); }
        catch (JsonException) { throw new InvalidOperationException(AIConfig.Message("err.unreadableReply")); }
    }

    private static async Task<ReadOnlyMemory<byte>> ReadPayloadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var byteLimit = MaximumResponseBytes;
        if (response.Content.Headers.ContentLength > byteLimit) throw new InvalidOperationException(ResponseTooLargeMessage);
        using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var bytes = new MemoryStream();
        var buffer = new byte[AIConfig.Limit("io.bufferBytes")];
        while (true)
        {
            var count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (count == 0) break;
            if (bytes.Length + count > byteLimit) throw new InvalidOperationException(ResponseTooLargeMessage);
            bytes.Write(buffer, 0, count);
        }
        return bytes.GetBuffer().AsMemory(0, checked((int)bytes.Length));
    }

    internal static AIServiceException ServiceError(HttpResponseMessage response, string body, string secret, AIProtocolPreset? preset = null)
    {
        var requestId = (preset?.RequestIdHeaders ?? AIConfig.Current.Protocols.Values.SelectMany(p => p.RequestIdHeaders)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => response.Headers.TryGetValues(name, out var values) ? values.FirstOrDefault() : null)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        var retry = response.Headers.RetryAfter;
        var retryAt = retry?.Date ?? (retry?.Delta is { } delay ? DateTimeOffset.UtcNow + delay : (DateTimeOffset?)null);
        return AIServiceException.From((int)response.StatusCode, body, secret, requestId, retryAt, preset);
    }

    public void Dispose() { _disposed = true; _injectedHttp?.Dispose(); _injectedGuideHttp?.Dispose(); }
}
