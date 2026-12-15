using Tern.App;
using Tern.App.AI;

namespace Tern.Desktop.Services;

/// <summary>Text transformations and input restrictions required by a writer's transport.</summary>
internal class WriterTextPolicy
{
    internal static WriterTextPolicy Plain { get; } = new();
    internal virtual string Prepare(string text) => text;
    internal virtual string Restore(string text) => text;
    internal virtual string? Problem(string text) => null;
    internal virtual string Notice => "";
}

/// <summary>A saved API model, Copilot CLI, or manually operated MCP tool server.</summary>
public sealed record WorkspaceConnection(string Id, string Name, string Kind, string Model, string Destination, int SendCharacters = 0, int PartsAtOnce = 0)
{
    /// <summary>Characters sent at one time. Zero means the configured default.</summary>
    public int SendCharacters { get; init; } = SendCharacters > 0 ? SendCharacters : AIConnectionRules.DefaultSendCharacters;
    /// <summary>Zero means the configured default.</summary>
    public int PartsAtOnce { get; init; } = PartsAtOnce > 0 ? PartsAtOnce : ConnectionKinds.IsCopilot(Kind) ? AIConfig.Limit("copilot.parallelParts") : AIConcurrency.DefaultParts;

    /// <summary>Parts of a large text sent together by the selected writer.</summary>
    public int ParallelParts => AIConcurrency.Normalize(PartsAtOnce);
    internal WriterTextPolicy TextPolicy => ConnectionKinds.IsCopilot(Kind) ? CopilotTextClient.TextPolicy : WriterTextPolicy.Plain;
    public bool CanWrite => ConnectionKinds.IsApi(Kind) || ConnectionKinds.IsCopilot(Kind);
    public string Capabilities => AIConfig.Message(CanWrite ? "ui.capabilityText" : "ui.capabilityTools");
    public string DisplaySummary => Name + " · " + Capabilities + " · " + Summary;
    public string Endpoint => Destination;
    public string ProviderLabel => AIConfig.Message(ConnectionKinds.IsCopilot(Kind) ? "ui.providerCopilot" : ConnectionKinds.IsMcp(Kind) ? "ui.providerMcp" : "ui.providerApi");
    public bool IsLocal => Destination == MCPProcessSettings.Destination
        || !ConnectionKinds.IsCopilot(Kind) && Uri.TryCreate(Destination, UriKind.Absolute, out var uri) && uri.IsLoopback;
    public string Location => IsLocal ? AIConfig.Message("ui.locationLocal") : AIConfig.Message("ui.locationRemote");
    public string Summary => ConnectionKinds.IsCopilot(Kind) ? Location + " · " + Model + " · " + AIConfig.Message("ui.providerCopilot")
        : ConnectionKinds.IsMcp(Kind) ? Location + " · " + AIConfig.Message("ui.capabilityTools") + " · " + (Uri.TryCreate(Destination, UriKind.Absolute, out var server) ? server.Host : Destination)
        : Location + " · " + Model + " · " + (Uri.TryCreate(Destination, UriKind.Absolute, out var endpoint) ? endpoint.Host : Destination);
    public override string ToString() => Name;
}
