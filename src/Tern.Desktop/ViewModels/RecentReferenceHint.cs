namespace Tern.Desktop.ViewModels;

internal enum RecentReferenceAvailability
{
    Available,
    Missing,
    Unreachable,
    OnlineOnly
}

internal sealed record RecentReferenceProbeResult(
    RecentReferenceAvailability Availability,
    DateTimeOffset CheckedUtc,
    string? WorkspaceName = null,
    string? Problem = null);

internal sealed class RecentReferenceHint
{
    internal RecentReferenceProbeResult? Result { get; set; }
    internal bool IsQueued { get; set; }
    internal bool IsRunning { get; set; }
    internal bool Invalidated { get; set; }
    internal DateTime LastOpenedUtc { get; set; }
    internal bool IsChecking => IsQueued || IsRunning;
    internal bool CanOperate => !IsChecking && !Invalidated && Result?.Availability == RecentReferenceAvailability.Available;

    internal string Title(string fallback, bool workspace)
    {
        var name = workspace ? Result?.WorkspaceName ?? fallback : fallback;
        return Result?.Availability switch
        {
            RecentReferenceAvailability.Missing => "⚠ Missing · " + name,
            RecentReferenceAvailability.Unreachable => "⚠ Unavailable · " + name,
            RecentReferenceAvailability.OnlineOnly => "☁ Online-only · " + name,
            _ => name
        };
    }

    internal string Detail(string fallback, string? path)
    {
        if (Result is not { } result)
            return (path ?? fallback) + (IsChecking ? " · Checking availability…" : " · Availability not checked");
        var state = result.Availability switch
        {
            RecentReferenceAvailability.Available => "Available",
            RecentReferenceAvailability.Missing => "Missing; open to retry, or remove reference",
            RecentReferenceAvailability.Unreachable => "Unavailable; check storage or permissions, then retry",
            RecentReferenceAvailability.OnlineOnly => "Online-only; opening may require a download",
            _ => throw new InvalidOperationException("Unknown recent reference availability.")
        };
        var location = result.Availability == RecentReferenceAvailability.Available ? fallback : path ?? fallback;
        var problem = string.IsNullOrWhiteSpace(result.Problem) ? string.Empty : " · " + result.Problem;
        var checking = IsChecking || Invalidated ? " · Checking again…" : string.Empty;
        return $"{location} · {state}{problem} · Checked {result.CheckedUtc.ToLocalTime():g}{checking}";
    }
}
