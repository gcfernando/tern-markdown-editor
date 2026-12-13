namespace Tern.App.Shell;

/// <summary>Shared explanation of saved-text history after recycling a file or folder.</summary>
public static class RecycleMessages
{
    public const string HistoryNotice = "If saved History exists, Tern attempts to retain it separately for 30 days. "
        + "It can return only when the same path reappears within 30 days with text matching the newest saved History version. "
        + "Private workspaces do not create History or recovery copies.";

    /// <summary>Open edits leave their tab, but the recovery checkpoint of a non-private workspace is deliberately kept.</summary>
    public const string RecoveryNotice = "Unless the workspace is Private, a crash-recovery copy may remain and be offered by Review recovered work.";

    public static string UnsavedEdits(int tabCount) =>
        $"{tabCount} open tab(s) have unsaved edits. Those edits will be discarded from Tern. " + RecoveryNotice;
}
