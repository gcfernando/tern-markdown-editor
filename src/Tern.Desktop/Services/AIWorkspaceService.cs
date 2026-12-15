using Tern.App.AI;
using System.Text.Json;
using Tern.App;

namespace Tern.Desktop.Services;

/// <summary>Reusable saved connections for writing and questions. No request is made until SendAsync.</summary>
public sealed class AIWorkspaceService
{
    public Func<bool>? NetworkAllowed { get; set; }
    public Func<bool>? NetworkAvailable { get; set; }
    private void EnsureNetworkAllowed()
    { if (NetworkAllowed?.Invoke() == false) throw new InvalidOperationException(AIConfig.Message("err.offlineWorkspace")); }
    private readonly AIProfileStore _profiles;
    private readonly IntegrationProfileStore _integrations;
    private readonly Func<CopilotTextClient> _createCopilot;
    private readonly IAICredentialStore _credentials;
    private readonly Func<AIConnectionClient> _createClient;
    private readonly string _selectionPath;
    private readonly AIConfig.SettingsSource _settingsSource;
    private Dictionary<string, IReadOnlyDictionary<string, int>?> _integrationLimits = [];
    private bool _selectionCleared;
    public string? HelpSelectedId => SelectedConnection is { CanWrite: true } ? SelectedId : null;
    public WorkspaceConnection? HelpSelectedConnection => Connections.FirstOrDefault(c => c.Id == HelpSelectedId && c.CanWrite);
    public event EventHandler? Reloaded;
    public event EventHandler? SelectionChanged;
    public event EventHandler? WritingAvailabilityChanged;
    public string? LoadProblem { get; private set; }
    public WorkspaceConnection? ActiveWriter => SelectedConnection is { CanWrite: true } selected
        ? selected : Connections.FirstOrDefault(connection => connection.CanWrite);
    public bool HasMcpConnection => Connections.Any(connection => ConnectionKinds.IsMcp(connection.Kind));

    public string? WritingUnavailableReason
    {
        get
        {
            if (NetworkAllowed?.Invoke() == false) return AIConfig.Message("err.offlineWorkspace");
            if (ActiveWriter is not { } writer) return "Add a writing connection in Settings → AI connections.";
            return WritingConnectionProblem(writer);
        }
    }

    internal string? WritingConnectionProblem(WorkspaceConnection writer)
    {
        if (NetworkAllowed?.Invoke() == false) return AIConfig.Message("err.offlineWorkspace");
        if (NetworkAvailable?.Invoke() == false && (!ConnectionKinds.IsApi(writer.Kind)
            || !Uri.TryCreate(writer.Destination, UriKind.Absolute, out var endpoint) || !endpoint.IsLoopback))
            return "A network connection is required to reach this writing provider.";
        if (IsWaitingToRetry(writer.Id)) return "The provider requested a pause. Try again after its retry deadline.";
        if (_writingConfigurationChecks.GetValueOrDefault(writer.Id) is { IsValueCreated: true } check
            && check.Value.IsCompletedSuccessfully && check.Value.Result is { } problem) return problem;
        return CheckFor(writer)?.Outcome is { Unavailable: true }
            ? "This writing connection failed its last request. Check it in Settings → AI connections." : null;
    }

    internal DateTimeOffset? WritingRetryDeadline => ActiveWriter is { } writer ? ProviderDeadline(new RetryTarget(writer.Id)) : null;

    private Dictionary<string, Lazy<Task<string?>>> _writingConfigurationChecks = new(StringComparer.Ordinal);

    internal Task<string?> CheckWritingConfigurationAsync(string writerId, CancellationToken token = default) =>
        _writingConfigurationChecks.TryGetValue(writerId, out var check) ? check.Value.WaitAsync(token)
            : Task.FromResult<string?>("Choose an available writing connection.");

    private Lazy<Task<string?>> ConfigurationCheck(WorkspaceConnection writer) => new(() => Task.Run(() =>
    {
        try
        {
            return WritingValidationError(writer.Id,
                AIRequest.Create(AIPurpose.Writing, AIConfig.Prompt("connectionTest.instructions"), AIConnectionClient.ValidationMessage),
                allowSplit: true, checkOperationalState: false);
        }
        catch (Exception ex) when (IsConnectionStoreProblem(ex))
        {
            return AIConfig.Message("err.connectionAttention") + Tern.App.Shell.UserProblem.Plain(ex);
        }
    }));

    internal void NotifyWritingAvailabilityChanged() => WritingAvailabilityChanged?.Invoke(this, EventArgs.Empty);

    public async Task CheckActiveWriterAsync(CancellationToken token)
    {
        if (ActiveWriter is not { } writer)
            throw new InvalidOperationException("Add a writing connection in Settings → AI connections.");
        var checks = _writingConfigurationChecks;
        var check = ConfigurationCheck(writer);
        var refreshed = new Dictionary<string, Lazy<Task<string?>>>(checks, StringComparer.Ordinal) { [writer.Id] = check };
        Interlocked.CompareExchange(ref _writingConfigurationChecks, refreshed, checks);
        if (await check.Value.WaitAsync(token).ConfigureAwait(false) is { } problem)
        {
            NotifyWritingAvailabilityChanged();
            throw new InvalidOperationException(problem);
        }
        // This is the same fixed probe used by the setup wizard. No note or workspace content is included.
        var request = AIRequest.Create(AIPurpose.Writing, AIConfig.Prompt("connectionTest.instructions"), AIConnectionClient.ValidationMessage);
        await SendWritingAsync(writer.Id, request, () => ActiveWriter == writer, token).ConfigureAwait(false);
    }

    private void FinishCheck(RequestCheck check, string messageKey, bool unavailable = false)
    {
        check.Finish(messageKey, unavailable);
        NotifyWritingAvailabilityChanged();
    }

    public ConnectionSummary Summary(WorkspaceConnection connection)
    {
        var check = CheckFor(connection);
        var outcome = check?.Outcome;
        return new(connection.Id, connection.Name, connection.Capabilities, connection.Destination, connection.Model,
            CheckStatus(check, outcome), outcome?.Time);
    }

    // Windows and background operations can use different service instances for the same saved connection.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Scope, RetryTarget Target), DateTimeOffset> RetryDeadlines = new();
    private readonly string _connectionScope;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, RequestCheck> _checks = new(StringComparer.Ordinal);
    private sealed record CheckOutcome(string MessageKey, DateTimeOffset Time, bool Unavailable);
    private readonly record struct RetryTarget(string? Profile, Uri? Endpoint = null, string? Workspace = null, string? Account = null, string? Model = null)
    {
        public static RetryTarget ForModel(AIConnectionProfile profile, string model, string credential) =>
            new(null, new Uri(profile.Endpoint), profile.WorkspaceId ?? "", Convert.ToHexString(AIWireOptions.AccountScope(credential)), model);
    }

    private sealed class RequestCheck(WorkspaceConnection connection, object configuration, string credentialDigest, CheckOutcome? previous)
    {
        public WorkspaceConnection Connection { get; } = connection;
        public object Configuration { get; } = configuration;
        public string CredentialDigest { get; } = credentialDigest;
        public volatile CheckOutcome? Outcome = previous;
        public void Finish(string messageKey, bool unavailable)
        {
            if (messageKey == "status.requestFailed" && !unavailable && Outcome is { Unavailable: true }) return;
            Outcome = new(messageKey, DateTimeOffset.UtcNow, unavailable);
        }
    }

    private RequestCheck? CheckFor(WorkspaceConnection connection) =>
        _checks.TryGetValue(connection.Id, out var check) && check.Connection == connection ? check : null;

    private static string CheckStatus(RequestCheck? check, CheckOutcome? outcome) =>
        AIConfig.Message(outcome?.MessageKey ?? (check is null ? "ui.notChecked" : "status.validationStarted"));

    private RequestCheck BeginCheck(WorkspaceConnection connection, object configuration, string credential)
    {
        var digest = CredentialDigest(credential);
        return _checks.AddOrUpdate(connection.Id,
            _ => new RequestCheck(connection, configuration, digest, null),
            (_, previous) => new RequestCheck(connection, configuration, digest,
                Equals(previous.Configuration, configuration) && previous.CredentialDigest == digest ? previous.Outcome : null));
    }

    private static string CredentialDigest(string value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));

    public AIWorkspaceService(string settingsDirectory, IAICredentialStore? credentials = null, Func<AIConnectionClient>? createClient = null, Func<CopilotTextClient>? createCopilotClient = null)
    {
        _settingsSource = AIConfig.SelectSettingsSource(settingsDirectory);
        _profiles = new AIProfileStore(settingsDirectory);
        _credentials = credentials ?? new WindowsAICredentialStore();
        _integrations = new IntegrationProfileStore(settingsDirectory, _credentials);
        _createCopilot = createCopilotClient ?? (() => new CopilotTextClient());
        _createClient = createClient ?? (() => new AIConnectionClient());
        _selectionPath = Path.Combine(settingsDirectory, "active-ai-connection.json");
        var fullPath = Path.GetFullPath(_selectionPath);
        _connectionScope = OperatingSystem.IsWindows() ? fullPath.ToUpperInvariant() : fullPath;
    }

    private CopilotTextClient CreateCopilot()
    { var client = _createCopilot(); client.NetworkAllowed = NetworkAllowed; return client; }

    public IReadOnlyList<AIConnectionProfile> Profiles { get; private set; } = [];
    public AIConnectionProfile? Selected => Profiles.FirstOrDefault(p => p.Id == SelectedId);
    public IReadOnlyList<WorkspaceConnection> Connections { get; private set; } = [];
    public WorkspaceConnection? SelectedConnection => Connections.FirstOrDefault(p => p.Id == SelectedId);
    public string? SelectedId { get; private set; }
    public string ValidationStatus(WorkspaceConnection connection)
    {
        var check = CheckFor(connection);
        return CheckStatus(check, check?.Outcome);
    }

    public void Reload()
    {
        using var configuration = _settingsSource.ForRequest(null);
        var problems = new List<string>();
        var profiles = ReadProfiles(_profiles.Load, "AI provider");
        if (SelectedId is null && !_selectionCleared && File.Exists(_selectionPath))
        {
            try { SelectedId = JsonSerializer.Deserialize<string>(File.ReadAllText(_selectionPath)); _selectionCleared = SelectedId is null; }
            catch (Exception ex) when (IsConnectionStoreProblem(ex)) { problems.Add(ConnectionTroubleshooting.SavedSettingsProblem("active connection selection", ex)); }
        }
        var integrations = ReadProfiles(_integrations.Load, "MCP and Copilot");
        LoadProblem = problems.Count == 0 ? null : string.Join(" ", problems);
        _integrationLimits = integrations.ToDictionary(p => p.Id, p => IntegrationProfile.ReadLimits(p.LimitsJson));
        Profiles = profiles;
        Connections = profiles.Select(p =>
        {
            using var settings = AIConfig.ForRequest(p.Protocol.Limits);
            return new WorkspaceConnection(p.Id, p.Name, ConnectionKinds.Api, p.ModelSummary, p.Endpoint,
                AIConnectionRules.NormalizeSendCharacters(p.SendCharacters), AIConcurrency.Normalize(p.PartsAtOnce));
        }).Concat(integrations.Select(p =>
        {
            using var settings = AIConfig.ForRequest(_integrationLimits[p.Id]);
            return new WorkspaceConnection(p.Id, p.Name, p.Kind, ConnectionKinds.IsCopilot(p.Kind) ? p.ModelSummary : p.Model, p.Destination, AIConnectionRules.NormalizeSendCharacters(p.SendCharacters));
        })).ToArray();
        _writingConfigurationChecks = Connections.Where(connection => connection.CanWrite)
            .ToDictionary(writer => writer.Id, ConfigurationCheck, StringComparer.Ordinal);
        foreach (var (id, previous) in _checks)
        {
            var same = false;
            try
            {
                if (profiles.FirstOrDefault(p => p.Id == id) is { } api)
                {
                    var input = Inputs(api);
                    same = Equals(previous.Configuration, api with { Settings = api.Protocol }) && previous.CredentialDigest == CredentialDigest(input.Credential);
                }
                else if (integrations.FirstOrDefault(p => p.Id == id) is { } integration)
                    same = Equals(previous.Configuration, integration) && previous.CredentialDigest == CredentialDigest(_integrations.ReadSecret(integration));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or PlatformNotSupportedException or InvalidOperationException) { same = false; }
            if (same) continue;
            _checks.TryRemove(new KeyValuePair<string, RequestCheck>(id, previous));
        }
        // Preserve the saved selection if one store cannot be read. The other store remains usable.
        if (LoadProblem is null && SelectedId is not null && !Connections.Any(p => p.Id == SelectedId))
        {
            Select(null);
            return;
        }
        ApplySelectedSettings();
        Reloaded?.Invoke(this, EventArgs.Empty);

        IReadOnlyList<T> ReadProfiles<T>(Func<IReadOnlyList<T>> read, string kind)
        {
            try { return read(); }
            catch (Exception ex) when (IsConnectionStoreProblem(ex))
            {
                problems.Add(ConnectionTroubleshooting.SavedSettingsProblem(kind, ex));
                return [];
            }
        }
    }

    private static bool IsConnectionStoreProblem(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException
            or System.ComponentModel.Win32Exception or PlatformNotSupportedException;

    /// <summary>The selected connection's limits apply while preparing work for that connection.</summary>
    private void ApplySelectedSettings()
    {
        AIConfig.UseLimits(LimitsFor(SelectedId));
    }

    private AIRequest CurrentTextFor(string profileId, string text)
    {
        using var settings = RequestSettings(profileId);
        return AIRequest.CurrentText(text);
    }

    private IReadOnlyDictionary<string, int>? LimitsFor(string? profileId) => profileId is null ? null
        : Profiles.FirstOrDefault(p => p.Id == profileId)?.Protocol.Limits ?? _integrationLimits.GetValueOrDefault(profileId);

    private string GateKey(string profileId) => _connectionScope + "\n" + profileId;

    internal AIRequestGate RequestGate(string profileId)
    {
        using var settings = RequestSettings(profileId);
        var writer = Connections.FirstOrDefault(c => c.Id == profileId && c.CanWrite)
            ?? throw new InvalidOperationException(AIConfig.Message("err.chooseAvailable"));
        return AIConcurrency.For(GateKey(profileId), writer.ParallelParts);
    }

    internal IDisposable RequestSettings(string? profileId)
    {
        IReadOnlyDictionary<string, int>? limits;
        using (_settingsSource.ForRequest(null)) limits = LimitsFor(profileId);
        return _settingsSource.ForRequest(limits);
    }

    /// <summary>Renames a saved connection without touching its credential. Returns a plain-language problem, or null on success.</summary>
    public string? Rename(string id, string name)
    {
        using var settings = RequestSettings(id);
        name = (name ?? "").Trim();
        if (name.Length == 0) return AIConfig.Message("err.renameEnter");
        if (name.Length > AIConfig.Limit("profile.renameLength")) return AIConfig.Message("err.renameLong", ("max", AIConfig.Limit("profile.renameLength").ToString(System.Globalization.CultureInfo.CurrentCulture)));
        if (Connections.Any(c => c.Id != id && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))) return AIConfig.Message("err.renameTaken");
        try
        {
            if (Profiles.FirstOrDefault(p => p.Id == id) is { } api)
                new AIConnectionManager(_profiles, _credentials).Save(api with { Name = name }, null, Profiles, allowCredentialReuse: true);
            else if (_integrations.Load().FirstOrDefault(p => p.Id == id) is { } integration)
                _integrations.Save(integration with { Name = name }, _integrations.ReadSecret(integration), integration);
            else return AIConfig.Message("err.renameGone");
            Reload();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        { return AIConfig.Message("err.renameFailed") + Tern.App.Shell.UserProblem.Plain(ex); }
    }

    public string? Delete(string id)
    {
        using var settings = RequestSettings(id);
        try
        {
            var profiles = _profiles.Load();
            if (profiles.Any(p => p.Id == id))
                new AIConnectionManager(_profiles, _credentials).Remove(id, profiles);
            else if (_integrations.Load().Any(p => p.Id == id))
                _integrations.Remove(id);
            Reload();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        { return AIConfig.Message("err.deleteFailed") + Tern.App.Shell.UserProblem.Plain(ex); }
    }

    public void SelectHelp(string? id)
    {
        if (id is not null && !Connections.Any(p => p.Id == id && p.CanWrite)) throw new ArgumentException(AIConfig.Message("err.chooseTextConnection"), nameof(id));
        Select(id);
    }

    public void Select(string? id)
    {
        if (id is not null && !Connections.Any(p => p.Id == id)) throw new ArgumentException(AIConfig.Message("err.chooseAvailable"), nameof(id));
        var changed = SelectedId != id;
        SelectedId = id;
        ApplySelectedSettings();
        _selectionCleared = id is null;
        Directory.CreateDirectory(Path.GetDirectoryName(_selectionPath)!);
        var temporary = _selectionPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(id));
            File.Move(temporary, _selectionPath, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        if (changed) { SelectionChanged?.Invoke(this, EventArgs.Empty); Reloaded?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>The saved "Characters to send at one time" value of this connection. Every AI feature sizes its requests from this.</summary>
    public int SendCharactersFor(string profileId) =>
        Connections.FirstOrDefault(connection => connection.Id == profileId)?.SendCharacters
        ?? throw new InvalidOperationException(AIConfig.Message("err.chooseAvailable"));

    public static string TooMuchText(int characters, string connectionName, int limit) =>
        AIConfig.Message("err.workspaceTooMuch", ("characters", AIConnectionRules.FormatSendCharacters(characters)), ("name", connectionName), ("limit", AIConnectionRules.FormatSendCharacters(limit)));

    public static bool IsSizeRejection(Exception exception) => exception is AIModelBudgetException or AIServiceException { SizeRejected: true };

    private static string? SizeProblem(string connectionName, int? saved, AIRequest message)
    {
        var limit = AIConnectionRules.NormalizeSendCharacters(saved);
        return message.CharacterCount > limit ? TooMuchText(message.CharacterCount, connectionName, limit) : null;
    }

    /// <summary>The saved endpoint and credential of one MCP server, read only when the person runs Connect with MCP.</summary>
    public MCPTarget? ReadMcp(string id)
    {
        var saved = _integrations.Load().FirstOrDefault(p => p.Id == id && ConnectionKinds.IsMcp(p.Kind));
        if (saved is null) return null;
        var secret = _integrations.ReadSecret(saved);
        if (saved.Destination == MCPProcessSettings.Destination)
            return new MCPTarget(saved.Name, MCPProcessSettings.Address, "", "", "")
            { LimitsJson = saved.LimitsJson, LocalConfiguration = secret };
        var (key, user, password) = MCPCredentials.Unpack(secret);
        return new MCPTarget(saved.Name, new Uri(saved.Destination), key, user, password) { LimitsJson = saved.LimitsJson };
    }

    public Task<string> SendAsync(string profileId, string message, CancellationToken cancellationToken) =>
        SendAsync(profileId, CurrentTextFor(profileId, message), cancellationToken);

    public async Task<string> SendAsync(string profileId, AIRequest message, CancellationToken cancellationToken, IProgress<string>? partial = null)
    {
        using var settings = RequestSettings(profileId);
        EnsureNetworkAllowed();
        if (Connections.FirstOrDefault(p => p.Id == profileId) is { } target && SizeProblem(target.Name, target.SendCharacters, message) is { } tooLarge)
            throw new InvalidOperationException(tooLarge);
        if (Connections.FirstOrDefault(p => p.Id == profileId) is { } integration && !ConnectionKinds.IsApi(integration.Kind))
        {
            if (!integration.CanWrite) throw new InvalidOperationException(AIConfig.Message("err.mcpNotWriter"));
            var saved = _integrations.Load().FirstOrDefault(p => p.Id == profileId && ConnectionKinds.IsCopilot(p.Kind))
                ?? throw new InvalidOperationException(AIConfig.Message("err.copilotRemoved"));
            if (saved.ModelSummary != integration.Model || saved.Destination != integration.Destination) throw new InvalidOperationException(AIConfig.Message("err.connectionChanged"));
            using var savedSettings = AIConfig.ForRequest(IntegrationProfile.ReadLimits(saved.LimitsJson));
            if (SizeProblem(saved.Name, saved.SendCharacters, message) is { } savedProblem) throw new InvalidOperationException(savedProblem);
            var answer = await CreateCopilot().SendAsync(saved.Destination, saved.ModelFor(message.Purpose), _integrations.ReadSecret(saved), saved.Bind(message), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(answer)) throw new InvalidOperationException(AIConfig.Message("err.copilotEmpty"));
            return answer;
        }
        var profile = _profiles.Load().FirstOrDefault(p => p.Id == profileId)
            ?? throw new InvalidOperationException(AIConfig.Message("err.addConnection"));
        using var profileSettings = AIConfig.ForRequest(profile.Protocol.Limits);
        AIProfileStore.Validate(profile);
        if (SizeProblem(profile.Name, profile.SendCharacters, message) is { } profileProblem) throw new InvalidOperationException(profileProblem);
        CheckProviderWait(profileId);
        using var client = _createClient();
        client.NetworkAllowed = NetworkAllowed;
        var credential = _credentials.Read(profile.Id) ?? "";
        var errors = AIConnectionRules.Errors(new AIConnectionInputs(AIServices.ServiceFor(profile), profile.Provider,
            profile.Endpoint, profile.ModelFor(message.Purpose), credential, profile.DiscoveryEndpoint ?? "", profile.WorkspaceId ?? "", profile.TimeoutSeconds, Settings: profile.Protocol));
        if (errors.Count > 0) throw new InvalidOperationException(AIConfig.Message("err.connectionNeedsAttention") + string.Join(" ", errors.Values));
        var retryTarget = RetryTarget.ForModel(profile, profile.ModelFor(message.Purpose), credential);
        string response;
        try
        {
            response = await SendOnceAsync().ConfigureAwait(false);
            for (var attempt = 1; attempt < AIConfig.Limit("structuredReply.attempts") && message.Schema is not null && !LooksLikeJson(response); attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                response = await SendOnceAsync().ConfigureAwait(false);
            }
        }
        catch (AIServiceException ex) when (ex.RetryAt.HasValue || ex.StatusCode == 429)
        { RecordProviderWait(profileId, retryTarget, ex); throw; }
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(response)) throw new InvalidOperationException(AIConfig.Message("err.serviceEmpty"));
        return response;

        Task<string> SendOnceAsync()
        {
            CheckProviderWait(profileId, retryTarget);
            var endpoint = new Uri(profile.Endpoint);
            var model = profile.ModelFor(message.Purpose);
            var request = profile.Bind(message);
            var provider = AIProviders.For(profile);
            return partial is null
                ? client.SendAsync(endpoint, model, credential, request, provider, cancellationToken, profile.WorkspaceId, profile.TimeoutSeconds)
                : client.SendStreamingAsync(endpoint, model, credential, request, provider, partial, cancellationToken, profile.WorkspaceId, profile.TimeoutSeconds);
        }
    }

    /// <summary>True when the reply holds one parseable JSON object or array, ignoring text or a code fence around it.</summary>
    internal static bool LooksLikeJson(string reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return false;
        var start = reply.IndexOfAny(['{', '[']);
        var end = reply.LastIndexOfAny(['}', ']']);
        if (start < 0 || end <= start) return false;
        try { using var _ = JsonDocument.Parse(reply[start..(end + 1)]); return true; }
        catch (JsonException) { return false; }
    }

    public string? WritingValidationError(string profileId, string message) => WritingValidationError(profileId, CurrentTextFor(profileId, message));

    public string? WritingValidationError(string profileId, AIRequest message, bool allowSplit = false) =>
        WritingValidationError(profileId, message, allowSplit, checkOperationalState: true);

    private string? WritingValidationError(string profileId, AIRequest message, bool allowSplit, bool checkOperationalState)
    {
        using var settings = RequestSettings(profileId);
        if (checkOperationalState && NetworkAllowed?.Invoke() == false) return AIConfig.Message("err.offlineWorkspace");
        if (!message.HasUserContent) return AIConfig.Message("err.enterText");
        try
        {
            var connection = Connections.FirstOrDefault(p => p.Id == profileId);
            if (connection is not null && !ConnectionKinds.IsApi(connection.Kind))
            {
                var integration = _integrations.Load().FirstOrDefault(p => p.Id == profileId);
                if (integration is null) return AIConfig.Message("err.chooseAvailable");
                if (ConnectionKinds.IsMcp(integration.Kind)) return AIConfig.Message("err.mcpIsTools");
                if (!allowSplit && SizeProblem(integration.Name, integration.SendCharacters, message) is { } copilotTooLarge) return copilotTooLarge;
                CopilotTextClient.ValidateInputs(integration.Destination, integration.ModelFor(message.Purpose), _integrations.ReadSecret(integration), integration.Bind(message));
                return null;
            }
            var profile = _profiles.Load().FirstOrDefault(p => p.Id == profileId);
            if (profile is null) return AIConfig.Message("err.chooseAvailable");
            var route = profile.RouteFor(message.Purpose);
            if (route.Problem is not null) return route.Problem;
            var inputs = Inputs(profile) with { Model = route.Model };
            var errors = AIConnectionRules.Errors(inputs);
            if (errors.Count > 0) return string.Join(" ", errors.Values);
            if (string.IsNullOrWhiteSpace(message.UserInput)) return AIConfig.Message("err.enterText");
            if (!allowSplit && SizeProblem(profile.Name, profile.SendCharacters, message) is { } tooLarge) return tooLarge;
            if (allowSplit && !AIInputSize.Measure(message.CurrentInput).IsWithinTotalLimit)
                return AIConfig.Message("err.totalTooLarge", ("size", AIInputSize.Measure(message.CurrentInput).Describe()), ("words", AIInputSize.MaximumWords.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)), ("characters", AIInputSize.MaximumCharacters.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)));
            if (checkOperationalState && ProviderDeadline(new(profileId), RetryTarget.ForModel(profile, route.Model, inputs.Credential)) is { } retryAt)
                return AIConfig.Message("err.waitUntil", ("time", retryAt.ToLocalTime().ToString(AIConfig.Message("ui.timeFormat"), System.Globalization.CultureInfo.CurrentCulture)));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or JsonException or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            var reason = ex is ArgumentException { ParamName: { } name } ? ex.Message.Replace($" (Parameter '{name}')", "", StringComparison.Ordinal) : ex.Message;
            return AIConfig.Message("err.connectionAttention") + reason;
        }
    }

    internal WriterTextPolicy TextPolicyFor(string profileId) => Connections.FirstOrDefault(p => p.Id == profileId)?.TextPolicy ?? WriterTextPolicy.Plain;

    public string PrepareNoteText(string profileId, string message) => TextPolicyFor(profileId).Prepare(message);

    public AIRequest PrepareNoteText(string profileId, AIRequest request) =>
        request.WithUserInput(PrepareNoteText(profileId, request.CurrentInput));

    private void CheckProviderWait(string profileId, RetryTarget? target = null)
    {
        if (ProviderDeadline(new(profileId), target) is { } until)
            throw new InvalidOperationException(AIConfig.Message("err.waitRetryAfter", ("time", until.ToLocalTime().ToString(AIConfig.Message("ui.timeFormat"), System.Globalization.CultureInfo.CurrentCulture))));
    }

    private DateTimeOffset? ProviderDeadline(RetryTarget profile, RetryTarget? model)
    {
        var local = ProviderDeadline(profile);
        if (model is null) return local;
        var shared = ProviderDeadline(model.Value);
        return local is null || shared > local ? shared : local;
    }

    private DateTimeOffset? ProviderDeadline(RetryTarget target)
    {
        var key = (_connectionScope, target);
        while (RetryDeadlines.TryGetValue(key, out var until))
        {
            if (DateTimeOffset.UtcNow < until) return until;
            if (RetryDeadlines.TryRemove(new KeyValuePair<(string, RetryTarget), DateTimeOffset>(key, until))) break;
        }
        return null;
    }

    private void RecordProviderWait(string profileId, RetryTarget target, AIServiceException error)
    {
        if (error.RetryAt is { } until)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var entry in RetryDeadlines)
                if (entry.Value <= now) RetryDeadlines.TryRemove(entry);
            if (until > now)
            {
                Remember(new(profileId));
                Remember(target);
            }
            void Remember(RetryTarget key) =>
                RetryDeadlines.AddOrUpdate((_connectionScope, key), until, (_, previous) => previous > until ? previous : until);
        }
        if (error.StatusCode == 429) AIConcurrency.Slow(GateKey(profileId), error.RetryAt);
    }

    /// <summary>True while the provider has asked Tern to wait before sending again.</summary>
    public bool IsWaitingToRetry(string profileId) => ProviderDeadline(new RetryTarget(profileId)).HasValue;


    private AIConnectionInputs Inputs(AIConnectionProfile profile) => new(AIServices.ServiceFor(profile), profile.Provider,
        profile.Endpoint, profile.SmartEffective, _credentials.Read(profile.Id) ?? "", profile.DiscoveryEndpoint ?? "", profile.WorkspaceId ?? "", profile.TimeoutSeconds, Settings: profile.Protocol);

    public Task<string> SendWritingAsync(string profileId, string message, Func<bool> targetIsCurrent, CancellationToken token,
        IProgress<string>? progress = null, bool skipCopilotCheck = false, IProgress<string>? partial = null) =>
        SendWritingAsync(profileId, CurrentTextFor(profileId, message), targetIsCurrent, token, progress, skipCopilotCheck, partial);

    public async Task<string> SendWritingAsync(string profileId, AIRequest message, Func<bool> targetIsCurrent, CancellationToken token,
        IProgress<string>? progress = null, bool skipCopilotCheck = false, IProgress<string>? partial = null)
    {
        using var settings = RequestSettings(profileId);
        EnsureNetworkAllowed();
        token.ThrowIfCancellationRequested();
        if (!targetIsCurrent()) throw new InvalidOperationException(AIConfig.Message("err.returnToNote"));
        if (WritingValidationError(profileId, message) is { } error) throw new InvalidOperationException(error);
        var reviewed = Connections.FirstOrDefault(p => p.Id == profileId)
            ?? throw new InvalidOperationException(AIConfig.Message("err.chooseAvailable"));
        if (!ConnectionKinds.IsApi(reviewed.Kind))
        {
            var integration = _integrations.Load().FirstOrDefault(p => p.Id == profileId)
                ?? throw new InvalidOperationException(AIConfig.Message("err.chooseAvailable"));
            using var integrationSettings = AIConfig.ForRequest(IntegrationProfile.ReadLimits(integration.LimitsJson));
            if (!ConnectionKinds.IsCopilot(integration.Kind)) throw new InvalidOperationException(AIConfig.Message("err.useMcpWindow"));
            if (reviewed.Kind != integration.Kind || reviewed.Model != integration.ModelSummary || reviewed.Destination != integration.Destination)
                throw new InvalidOperationException(AIConfig.Message("err.connectionChanged"));
            if (SizeProblem(integration.Name, integration.SendCharacters, message) is { } integrationProblem)
                throw new InvalidOperationException(integrationProblem);
            var credential = _integrations.ReadSecret(integration);
            var copilotClient = CreateCopilot();
            token.ThrowIfCancellationRequested();
            if (_integrations.Load().FirstOrDefault(p => p.Id == profileId) != integration || _integrations.ReadSecret(integration) != credential)
                throw new InvalidOperationException(AIConfig.Message("err.copilotChanged"));
            if (!targetIsCurrent()) throw new InvalidOperationException(AIConfig.Message("err.noteChanged"));
            progress?.Report(AIConfig.Message("status.contacting"));
            var check = BeginCheck(reviewed, integration, credential);
            try
            {
                token.ThrowIfCancellationRequested();
                EnsureNetworkAllowed();
                if (!targetIsCurrent()) throw new InvalidOperationException(AIConfig.Message("err.noteChanged"));
                var latest = _integrations.Load().FirstOrDefault(p => p.Id == profileId);
                if (latest is not null && SizeProblem(latest.Name, latest.SendCharacters, message) is { } latestProblem)
                    throw new InvalidOperationException(latestProblem);
                if (latest != integration || _integrations.ReadSecret(integration) != credential)
                    throw new InvalidOperationException(AIConfig.Message("err.copilotChanged"));
                var answer = await copilotClient.SendAsync(integration.Destination, integration.ModelFor(message.Purpose), credential, integration.Bind(message), token);
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(answer)) throw new InvalidOperationException(AIConfig.Message("err.copilotEmpty"));
                FinishCheck(check, "check.modelGenerated");
                return answer;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            { if (check.Outcome is null) _checks.TryRemove(new KeyValuePair<string, RequestCheck>(profileId, check)); throw; }
            catch (Exception ex)
            {
                FinishCheck(check, "status.requestFailed", ex is InvalidOperationException and not AIServiceException || IsWriterFailure(ex));
                throw;
            }
        }
        var profile = _profiles.Load().FirstOrDefault(p => p.Id == profileId);
        if (profile is null || !ConnectionKinds.IsApi(reviewed.Kind) || reviewed.Model != profile.ModelSummary || reviewed.Destination != profile.Endpoint)
            throw new InvalidOperationException(AIConfig.Message("err.connectionChanged"));
        if (SizeProblem(profile.Name, profile.SendCharacters, message) is { } profileProblem)
            throw new InvalidOperationException(profileProblem);
        var inputs = Inputs(profile);
        using var client = _createClient();
        client.NetworkAllowed = NetworkAllowed;
        // Recheck the exact connection and target before generation. Normal requests do not list or test models first;
        // a model the service rejects is reported by the request itself.
        var current = _profiles.Load().FirstOrDefault(p => p.Id == profileId);
        if (!profile.Matches(current) || Inputs(profile) != inputs)
            throw new InvalidOperationException(AIConfig.Message("err.connectionChangedValidation"));
        if (!targetIsCurrent()) throw new InvalidOperationException(AIConfig.Message("err.noteChanged"));
        token.ThrowIfCancellationRequested();
        EnsureNetworkAllowed();
        var retryTarget = RetryTarget.ForModel(profile, profile.ModelFor(message.Purpose), inputs.Credential);
        var apiCheck = BeginCheck(reviewed, profile with { Settings = profile.Protocol }, inputs.Credential);
        try
        {
            progress?.Report(AIConfig.Message("status.contacting"));
            token.ThrowIfCancellationRequested();
            EnsureNetworkAllowed();
            if (!targetIsCurrent()) throw new InvalidOperationException(AIConfig.Message("err.noteChanged"));
            var latest = _profiles.Load().FirstOrDefault(p => p.Id == profileId);
            if (latest is not null && SizeProblem(latest.Name, latest.SendCharacters, message) is { } latestProblem)
                throw new InvalidOperationException(latestProblem);
            if (!profile.Matches(latest) || Inputs(profile) != inputs)
                throw new InvalidOperationException(AIConfig.Message("err.connectionChangedValidation"));
            var endpoint = new Uri(profile.Endpoint);
            var provider = AIProviders.For(profile);
            CheckProviderWait(profileId, retryTarget);
            var response = partial is null
                ? await client.SendAsync(endpoint, profile.ModelFor(message.Purpose), inputs.Credential, profile.Bind(message), provider, token, profile.WorkspaceId, profile.TimeoutSeconds)
                : await client.SendStreamingAsync(endpoint, profile.ModelFor(message.Purpose), inputs.Credential, profile.Bind(message), provider, partial, token, profile.WorkspaceId, profile.TimeoutSeconds);
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(response)) throw new InvalidOperationException(AIConfig.Message("err.serviceEmpty"));
            FinishCheck(apiCheck, "check.modelGenerated");
            return response;
        }
        catch (AIServiceException ex) when (ex.RetryAt.HasValue || ex.StatusCode == 429)
        { RecordProviderWait(profileId, retryTarget, ex); FinishCheck(apiCheck, "status.requestFailed", IsWriterFailure(ex)); throw; }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { if (apiCheck.Outcome is null) _checks.TryRemove(new KeyValuePair<string, RequestCheck>(profileId, apiCheck)); throw; }
        catch (Exception ex) { FinishCheck(apiCheck, "status.requestFailed", IsWriterFailure(ex)); throw; }
    }

    private static bool IsWriterFailure(Exception ex) => ex.InnerException is HttpRequestException or IOException or OperationCanceledException || ex is
        AIServiceException { AuthenticationInvalid: true } or AIServiceException { ModelInvalid: true }
        or AIServiceException { StatusCode: 402 or 403 or 404 or 408 or 410 or >= 500 };

    internal Func<AIRequest, bool>? RequestBudget(string profileId, bool streaming)
    {
        var savedProfile = Profiles.FirstOrDefault(profile => profile.Id == profileId);
        if (savedProfile is null || savedProfile.FastCapabilities?.Capacity is null && savedProfile.SmartCapabilities?.Capacity is null) return null;
        var adapter = AIProviders.For(savedProfile);
        var endpoint = new Uri(savedProfile.Endpoint);
        var account = AIWireOptions.AccountScope(_credentials.Read(profileId) ?? "");
        return FitsModel;

        bool FitsModel(AIRequest candidate)
        {
            var bound = savedProfile.Bind(candidate);
            if (bound.Capacity is null) return true;
            var model = savedProfile.ModelFor(bound.Purpose);
            var wire = AIWireOptions.ForAccount(bound, endpoint, model, adapter, account, savedProfile.WorkspaceId);
            return AIConnectionClient.FitsInputBudget(adapter, model, wire, streaming);
        }
    }

    /// <summary>
    /// Runs a writing request over text of any allowed size. Text that fits is sent once; larger text is split on the
    /// connection's per-request limit and sent a few parts at a time, with progress and cancellation.
    /// </summary>
    public async Task<string> SendLargeWritingAsync(string profileId, string question, string document, bool standalone, bool synthesize,
        Func<bool> targetIsCurrent, CancellationToken token, IProgress<string>? progress = null, IProgress<string>? partial = null)
    {
        using var settings = RequestSettings(profileId);
        var size = AIInputSize.Measure(document);
        if (!size.IsWithinTotalLimit)
            throw new InvalidOperationException(AIConfig.Message("err.totalTooLargeNothingSent", ("size", size.Describe()), ("words", AIInputSize.MaximumWords.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)), ("characters", AIInputSize.MaximumCharacters.ToString("N0", System.Globalization.CultureInfo.CurrentCulture))));
        var limit = SendCharactersFor(profileId);
        var job = new AILargeTextJob(AIPurpose.Writing, WritingInstructions(standalone), question, document,
            (q, d) => JsonSerializer.Serialize(new Dictionary<string, string> { [AIConfig.Message("payload.request")] = q, [AIConfig.Message("payload.document")] = d }, PromptJson),
            synthesize ? AILargeTextMode.Synthesize : AILargeTextMode.JoinInOrder);
        var options = new AILargeTextOptions(limit, RequestGate(profileId),
            error => !IsWaitingToRetry(profileId) && (error is AIServiceException { StatusCode: 429 or >= 500 } || error is TimeoutException), PartPreview: partial, MeasureDocument: value => JsonEncodedText.Encode(value, PromptJson.Encoder).Value.Length,
            FitsModel: RequestBudget(profileId, partial is not null));
        return await AILargeText.RunAsync(job, options,
            (request, whole, ct) => SendWritingAsync(profileId, request, targetIsCurrent, ct, partial: whole ? partial : null),
            progress, token).ConfigureAwait(false);
    }

    /// <summary>Keeps accents and other scripts as one character each, so they do not use up the connection's value.</summary>
    internal static readonly JsonSerializerOptions PromptJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string WritingMessage(string question, string markdown, bool standalone = false) =>
        WritingRequest(question, markdown, standalone).Text;

    internal static string WritingInstructions(bool standalone) =>
        AIConfig.Prompt(standalone ? "writing.standaloneLead" : "writing.editLead") + AIConfig.Prompt("writing.tail");

    public static AIRequest WritingRequest(string question, string markdown, bool standalone = false) => AIRequest.Create(AIPurpose.Writing,
        WritingInstructions(standalone), JsonSerializer.Serialize(new Dictionary<string, string> { [AIConfig.Message("payload.request")] = question, [AIConfig.Message("payload.document")] = markdown }, PromptJson));

    public static string MarkdownResponse(string response)
    {
        var trimmed = response.Trim();
        var newline = trimmed.IndexOf('\n');
        if (newline >= 0 && trimmed.EndsWith("\n```", StringComparison.Ordinal)
            && trimmed[..newline].TrimEnd('\r') is "```markdown" or "```md" or "```")
            return trimmed[(newline + 1)..^4].TrimEnd('\r');
        return response;
    }
}
