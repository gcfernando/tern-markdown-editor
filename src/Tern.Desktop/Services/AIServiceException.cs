using System.Text.Json;
using System.Text.RegularExpressions;
using Tern.App.AI;

namespace Tern.Desktop.Services;

public sealed class AIServiceException(string message, string details, int statusCode,
    bool modelInvalid = false, bool authenticationInvalid = false, DateTimeOffset? retryAt = null, bool sizeRejected = false, int? replyTokenLimit = null,
    bool streamingRejected = false) : InvalidOperationException(message)
{
    public string Details { get; } = details;
    public int StatusCode { get; } = statusCode;
    public bool ModelInvalid { get; } = modelInvalid;
    public bool AuthenticationInvalid { get; } = authenticationInvalid;
    public DateTimeOffset? RetryAt { get; } = retryAt;
    /// <summary>The service refused this request because it holds too much text.</summary>
    public bool SizeRejected { get; } = sizeRejected;
    /// <summary>The largest reply this model allows, when the service refused the requested reply size.</summary>
    public int? ReplyTokenLimit { get; } = replyTokenLimit;
    /// <summary>The provider explicitly rejected the stream parameter before generation.</summary>
    public bool StreamingRejected { get; } = streamingRejected;
    /// <summary>The request field the service named in a 400 error, for dropping an unsupported optional setting. Never shown.</summary>
    internal string Parameter { get; private init; } = "";
    internal string ProviderMessage { get; private init; } = "";
    public static string TooMuchTextMessage => AIConfig.Message("err.tooMuchText");

    public static AIServiceException From(int statusCode, string body, string secret, string? requestId = null, DateTimeOffset? retryAt = null, AIProtocolPreset? preset = null)
    {
        preset ??= AIConfig.Current.DefaultProtocolPreset;
        bool Matches(string key, string text) => preset.Pattern(key) is { } pattern && pattern.IsMatch(text);
        string code = "", type = "", parameter = "", providerMessage = "";
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty(preset.W("errorField"), out var error))
            {
                if (error.ValueKind == JsonValueKind.String) providerMessage = error.GetString() ?? "";
                else if (error.ValueKind == JsonValueKind.Object)
                {
                    code = String(error, preset.W("errorCodeField")); type = String(error, preset.W("errorTypeField")); parameter = String(error, preset.W("errorParamField")); providerMessage = String(error, preset.W("errorMessageField"));
                }
            }
        }
        catch (JsonException) { /* HTML and non-JSON errors still have an actionable HTTP category. */ }
        var identity = (code + " " + type).ToLowerInvariant();
        var messageText = providerMessage.ToLowerInvariant();
        var streamingRejected = statusCode == 400 && parameter.Equals(preset.W("streamField"), StringComparison.OrdinalIgnoreCase)
            && Matches("patternStreamIdentity", identity) && Matches("patternStreamMessage", messageText);
        var invalidModel = Matches("patternModelIdentity", identity) || (statusCode == 404 && Matches("patternModelMessage", messageText));
        var invalidAuth = statusCode == 401 || Matches("patternAuthIdentity", identity);
        var billing = statusCode == 402 || Matches("patternBillingMessage", messageText) || Matches("patternBillingIdentity", identity);
        var replyCap = preset.Pattern("patternReplyCap")?.Match(providerMessage) ?? Match.Empty;
        int? replyTokenLimit = statusCode == 400 && replyCap.Success && int.TryParse(replyCap.Groups[1].Success ? replyCap.Groups[1].Value : replyCap.Groups[2].Value, out var cap) ? cap : null;
        var sizeWords = identity + " " + messageText;
        var sizeRejected = replyTokenLimit is null && !invalidAuth && !invalidModel && !billing && (statusCode == 413
            || statusCode is 400 or 422 && Matches("patternSizeWords", sizeWords)
            || statusCode == 429 && Matches("patternSizeWords429", sizeWords));
        if (sizeRejected) retryAt = null;
        string message;
        if (sizeRejected) message = TooMuchTextMessage;
        else if (invalidAuth) message = AIConfig.Message("err.keyRejected");
        else if (invalidModel) message = AIConfig.Message("err.modelUnavailable");
        else if (Matches("patternSpendIdentity", identity)) message = AIConfig.Message("err.spendCap");
        else if (Matches("patternUsageIdentity", identity)) message = AIConfig.Message("err.usageLimit");
        else if (billing) message = AIConfig.Message("err.billing");
        else message = statusCode switch
        {
            403 => AIConfig.Message("err.http403"),
            404 => AIConfig.Message("err.http404"),
            429 => AIConfig.Message("err.http429"),
            400 or 422 => AIConfig.Message("err.http400"),
            408 or 504 => AIConfig.Message("err.http408"),
            301 or 302 or 307 or 308 => AIConfig.Message("err.redirect"),
            _ when statusCode >= 500 => AIConfig.Message("err.http5xx"),
            _ => AIConfig.Message("err.httpOther", ("status", statusCode.ToString(System.Globalization.CultureInfo.InvariantCulture))),
        };
        if (billing) retryAt = null;
        if (retryAt is not null) message += AIConfig.Message("err.retryAfter", ("time", retryAt.Value.ToLocalTime().ToString(AIConfig.Message("ui.timeFormat"), System.Globalization.CultureInfo.CurrentCulture)));
        string Safe(string value)
        {
            if (!string.IsNullOrEmpty(secret)) value = value.Replace(secret, AIConfig.Message("err.hidden"), StringComparison.Ordinal);
            value = Regex.Replace(value, @"[^a-zA-Z0-9_.:\-\[\] ]", "", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(AIConfig.Limit("regexMilliseconds")));
            return value[..Math.Min(value.Length, AIConfig.Limit("providerDetailLength"))];
        }
        var notSupplied = AIConfig.Message("err.notSupplied");
        var details = AIConfig.Message("err.details", ("status", statusCode.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("code", Safe(code.Length == 0 ? notSupplied : code)), ("type", Safe(type.Length == 0 ? notSupplied : type)), ("requestId", Safe(requestId ?? notSupplied)));
        return new AIServiceException(message, details, statusCode, invalidModel, invalidAuth, retryAt, sizeRejected, replyTokenLimit, streamingRejected)
        { Parameter = parameter, ProviderMessage = providerMessage };
    }

    private static string String(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
