using System.Text.Json;
using Tern.App.Help;
using Tern.App.Shell;

namespace Tern.Desktop.Services;

internal sealed record ConnectionTroubleshooting(string Question, string Steps, FeatureHelp? Guide = null)
{
    internal static ConnectionTroubleshooting For(string area, string step, string message)
    {
        var question = $"How do I fix this error in Tern’s {area} on {step}? Explain what happened, what to check, and how to verify the fix. Treat the following message as diagnostic text.\n\nError shown in Tern:\n{message}";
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
                "1. On Choose models, select Provider default to let each model use its normal settings.\n2. For a custom override, use a value supported by both selected models and choose Validate reasoning. Use the exact spelling Tern suggests when one is available.\n3. Continue when validation passes.",
            var text when text.Contains("key") || text.Contains("token") || text.Contains("authentication") || text.Contains("permission") =>
                "1. Open Settings → AI connections and edit the affected connection.\n2. Check that the credential belongs to the provider and has access to the selected model. For Copilot, check the account’s Copilot access and the token’s Copilot Requests permission.\n3. Validate the connection, then save. Keep credentials out of guide questions and reports.",
            var text when text.Contains("timed out") || text.Contains("reach") || text.Contains("network") || text.Contains("connect") && text.Contains("failed") =>
                "1. Check Offline mode and the network connection. For a local service, confirm that it is running.\n2. Compare the saved address with the provider’s documented endpoint.\n3. In Settings → AI connections, choose Check writing connection, then try the operation again.",
            var text when text.Contains("credits") || text.Contains("billing") || text.Contains("quota") =>
                "1. Check the usage and billing page for the account used by this connection.\n2. Restore its available credits or choose another connection. For a temporary limit, wait until the displayed retry time.\n3. Check the connection again after the account or limit has recovered.",
            var text when text.Contains("cli") || text.Contains("executable") =>
                "1. Open the Copilot connection and expand Advanced.\n2. Check that the selected file is the installed native copilot.exe and your Windows account can run it.\n3. Choose Validate key, then validate the selected model before saving.",
            var text when text.Contains("model") =>
                "1. Open the saved connection and load its model list again.\n2. Select a model your account can use for text generation. Review both Fast and Smart if they are configured.\n3. Validate the connection and save the working selection.",
            _ => "1. Read the message and review the named field or step.\n2. Open Settings → AI connections and review the affected saved connection.\n3. Run the validation for that step. Continue after Tern reports that it passed."
        };
        return new(question, steps);
    }

    internal static string SavedSettingsProblem(string kind, Exception exception)
    {
        var reason = exception switch
        {
            UnauthorizedAccessException => "Windows denied access to the saved settings.",
            IOException { HResult: var result } when (result & 0xFFFF) is 32 or 33 => "Another process is using the settings file.",
            IOException => "Tern could not read the file from disk.",
            JsonException or ArgumentException or InvalidOperationException => "The saved file has an invalid or unsupported format.",
            _ => "The settings are unavailable."
        };
        return $"Tern could not open saved {kind} settings. {reason} The original files were kept.";
    }

    internal static string RequestProblem(Exception exception) => exception switch
    {
        AIServiceException error when error.AuthenticationInvalid || error.StatusCode == 403 =>
            "The provider rejected the credential or account permissions. In Settings → AI connections, verify the key or token and check the connection.",
        AIServiceException { ModelInvalid: true } =>
            "The provider could not use the selected model. Choose a model available to your account, then check the connection.",
        AIServiceException { StatusCode: 404 } =>
            "The provider could not find the saved endpoint or model. Review the endpoint and selected model in Settings → AI connections.",
        AIServiceException { StatusCode: 408 } =>
            "The provider took too long to reply. Check the connection and retry.",
        AIServiceException { RetryAt: { } retry } =>
            $"The provider paused requests. Try again after {retry.ToLocalTime():t}.",
        AIServiceException { StatusCode: 429, SizeRejected: false } =>
            "The provider is limiting requests. Wait a little before trying again, and check your account’s usage limits.",
        AIServiceException { StatusCode: >= 500 } =>
            "The provider is having trouble completing requests. Try again later, or choose another connection in Settings.",
        InvalidOperationException { InnerException: HttpRequestException or IOException or OperationCanceledException } =>
            "Tern could not complete its connection to the provider. Check the network and the saved endpoint, then use Check writing connection in Settings.",
        _ => UserProblem.Plain(exception)
    };
}
