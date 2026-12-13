using Tern.App.AI;

namespace Tern.Desktop.Services;

/// <summary>The connection-kind tags saved in profiles. The values come from the AI configuration text.</summary>
public static class ConnectionKinds
{
    public static string Api => AIConfig.Message("kind.api");
    public static string Mcp => AIConfig.Message("kind.mcp");
    public static string Copilot => AIConfig.Message("kind.copilot");
    public static bool IsApi(string kind) => string.Equals(kind, Api, StringComparison.Ordinal);
    public static bool IsMcp(string kind) => string.Equals(kind, Mcp, StringComparison.Ordinal);
    public static bool IsCopilot(string kind) => string.Equals(kind, Copilot, StringComparison.Ordinal);
}
