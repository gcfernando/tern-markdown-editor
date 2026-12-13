using Tern.Filesystem;
using Tern.Workspaces;

namespace Tern.App.Shell;

public sealed record KnowledgeSourceState(string PhysicalPath, FileContentStamp? Disk, long OverlayRevision, Guid SessionId)
{
    public string? PolicyRevision { get; init; }
}

public sealed partial class WorkspaceSession
{
    internal Func<string, CancellationToken, Task>? KnowledgeReadCompletedHook { get; set; }

    internal async Task<string> ReadKnowledgeTextAsync(string path, int maximumCharacters, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var full = WorkspacePaths.Normalize(path);
        var state = CaptureKnowledgeState(full);
        var bytes = (long)maximumCharacters * 4;
        if (new FileInfo(full).Length > bytes) throw new IOException("The source exceeds the assistant's bounded reading limit.");
        var text = await _overlayText.ReadTextAsync(full, new DiskDocumentTextProvider(bytes), token).ConfigureAwait(false)
            ?? throw new IOException("The source could not be read. Check permissions and find sources again.");
        token.ThrowIfCancellationRequested();
        if (text.Length > maximumCharacters) throw new IOException("The source exceeds the assistant's bounded reading limit.");
        if (KnowledgeReadCompletedHook is { } completed) await completed(full, token).ConfigureAwait(false);
        if (CaptureKnowledgeState(full) != state) throw new InvalidOperationException("The source changed while being read. Find sources again.");
        return text;
    }

    private readonly Guid _knowledgeStateSession = Guid.NewGuid();
    /// <summary>Fresh authorization and file/overlay identity, without reading content. Null Disk requires a digest check.</summary>
    public KnowledgeSourceState CaptureKnowledgeState(string path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var blocked = PolicyBlockReason;
        var full = WorkspacePaths.Normalize(path);
        WorkspaceFilter filter;
        try { filter = new WorkspaceFilter(Root, Options, requireReadableIgnoreFile: true); }
        catch (WorkspacePolicyException ex)
        {
            PauseForUnavailablePolicy(ex);
            throw;
        }
        if ((blocked ?? PolicyBlockReason) is { } pending) throw new InvalidOperationException(pending);
        if (filter.Revision != Snapshot.Policy?.Revision)
        {
            RequestRescan();
            throw new InvalidOperationException("Workspace exclusions changed. Wait for the rescan, then find sources again.");
        }
        if (!WorkspacePaths.IsUnder(Root, full) || !filter.IsDocument(full) || !filter.IsRelevantChange(full) || !IsKnownFile(full)
            || !WorkspacePaths.IsPhysicallyContained(Root, full)) throw new InvalidOperationException("The source is no longer authorized in this workspace. Refresh your notes.");
        if (!File.Exists(full) || CloudFiles.IsOnlineOnly(full)) throw new IOException("A source note is missing or unavailable. Refresh your notes.");
        for (var directory = Path.GetDirectoryName(full); directory is not null && WorkspacePaths.IsUnder(Root, directory); directory = Path.GetDirectoryName(directory))
            if (filter.IsDirectoryExcluded(Path.GetFileName(directory), WorkspacePaths.GetRelative(Root, directory), File.GetAttributes(directory)))
                throw new InvalidOperationException("A source note is now excluded. Refresh your notes.");
        var state = new KnowledgeSourceState(FileIdentity.ResolvePhysicalPath(full), FileIdentity.TryGetContentStamp(full),
            _textVersions.GetValueOrDefault(full), _knowledgeStateSession) { PolicyRevision = filter.Revision };
        if (PolicyBlockReason is { } changed) throw new InvalidOperationException(changed);
        if (filter.Revision != Snapshot.Policy?.Revision || !IsKnownFile(full))
            throw new InvalidOperationException("Workspace exclusions changed. Find sources again.");
        return state;
    }
}
