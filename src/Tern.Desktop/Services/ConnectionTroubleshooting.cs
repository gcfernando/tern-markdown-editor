using System.Text.Json;
using Tern.App.AI;
using Tern.App.Help;
using Tern.App.Shell;

namespace Tern.Desktop.Services;

internal sealed record ConnectionTroubleshooting(string Question, string Steps, FeatureHelp? Guide = null)
{
    internal static ConnectionTroubleshooting For(string area, string step, string message)
    {
        var question = AIConfig.Message("troubleshoot.question", ("area", area), ("step", step), ("message", message));
        var diagnostic = message.ToLowerInvariant();
        if (diagnostic.Contains("saved") && (diagnostic.Contains("could not read")
            || diagnostic.Contains("could not be loaded") || diagnostic.Contains("could not open")))
        {
            var guide = FeatureCatalog.SavedConnectionRecovery;
            return new(question, GuideQuestionPrompt.Format([guide]), guide);
        }

        string steps = diagnostic switch
        {
            var text when text.Contains("reasoning") =>
                AIConfig.Message("troubleshoot.reasoning"),
            var text when text.Contains("key") || text.Contains("token") || text.Contains("authentication") || text.Contains("permission") =>
                AIConfig.Message("troubleshoot.credential"),
            var text when text.Contains("timed out") || text.Contains("reach") || text.Contains("network") || text.Contains("connect") && text.Contains("failed") =>
                AIConfig.Message("troubleshoot.connection"),
            var text when text.Contains("credits") || text.Contains("billing") || text.Contains("quota") =>
                AIConfig.Message("troubleshoot.billing"),
            var text when text.Contains("cli") || text.Contains("executable") =>
                AIConfig.Message("troubleshoot.cli"),
            var text when text.Contains("model") =>
                AIConfig.Message("troubleshoot.model"),
            _ => AIConfig.Message("troubleshoot.general")
        };
        return new(question, steps);
    }

    internal static string SavedSettingsProblem(string kind, Exception exception)
    {
        var reason = exception switch
        {
            UnauthorizedAccessException => AIConfig.Message("troubleshoot.access"),
            IOException { HResult: var result } when (result & 0xFFFF) is 32 or 33 => AIConfig.Message("troubleshoot.locked"),
            IOException => AIConfig.Message("troubleshoot.disk"),
            JsonException or ArgumentException or InvalidOperationException => AIConfig.Message("troubleshoot.format"),
            _ => AIConfig.Message("troubleshoot.unavailable")
        };
        return AIConfig.Message("troubleshoot.saved", ("kind", kind), ("reason", reason));
    }

    internal static string RequestProblem(Exception exception) => exception switch
    {
        AIServiceException error when error.AuthenticationInvalid || error.StatusCode == 403 =>
            AIConfig.Message("troubleshoot.credentialRejected"),
        AIServiceException { ModelInvalid: true } =>
            AIConfig.Message("troubleshoot.modelRejected"),
        AIServiceException { StatusCode: 404 } =>
            AIConfig.Message("troubleshoot.endpointMissing"),
        AIServiceException { StatusCode: 408 } =>
            AIConfig.Message("troubleshoot.timedOut"),
        AIServiceException { RetryAt: { } retry } =>
            AIConfig.Message("troubleshoot.retryAfter", ("time", retry.ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture))),
        AIServiceException { StatusCode: 429, SizeRejected: false } =>
            AIConfig.Message("troubleshoot.rateLimited"),
        AIServiceException { StatusCode: >= 500 } =>
            AIConfig.Message("troubleshoot.providerUnavailable"),
        InvalidOperationException error when AIConnectionClient.IsTransportFailure(error.InnerException) =>
            AIConfig.Message("troubleshoot.connectionFailed"),
        _ => UserProblem.Plain(exception)
    };
}
