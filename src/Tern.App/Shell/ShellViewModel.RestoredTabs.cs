using Tern.App.Documents;
using Tern.Filesystem;
using Tern.Workspaces;

namespace Tern.App.Shell;

public sealed partial class ShellViewModel
{
    internal const int EagerRestoredTabLimit = 8;
    internal const long EagerRestoredFileBytes = 8L * 1024 * 1024;
    internal const int ResidentRestoredTabLimit = 16;
    internal const long ResidentRestoredEstimateBytes = 128L * 1024 * 1024;

    private readonly SemaphoreSlim _restoredTabAdmission = new(1, 1);
    private readonly object _restoredLoadsGate = new();
    private readonly Dictionary<DocumentTab, RestoredLoad> _restoredLoads = [];
    internal Func<string, bool>? RestoredOnlineOnlyOverride { get; set; }

    private sealed class RestoredLoad(bool allowOnlineOnly, string? workspaceRoot, CancellationToken lifetime)
    {
        public bool AllowOnlineOnly { get; } = allowOnlineOnly;
        public string? WorkspaceRoot { get; } = workspaceRoot;
        public CancellationTokenSource Cancellation { get; } = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly record struct RestoredFileProbe(long Length, bool OnlineOnly);

    private RestoredFileProbe ProbeRestoredFile(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.Directory) != 0) throw new IOException("The saved path is a folder, not a document.");
        return new RestoredFileProbe(new FileInfo(path).Length,
            RestoredOnlineOnlyOverride?.Invoke(path) ?? CloudFiles.IsOnlineOnly(attributes));
    }

    private bool IsRestoredOnlineOnly(string path) =>
        RestoredOnlineOnlyOverride?.Invoke(path) ?? CloudFiles.IsOnlineOnly(path);

    private Task<DocumentTab?> OpenRestoredFileAsync(string path, bool activate) =>
        SerializeIdentityAsync(() => OpenFileCoreAsync(path, null, activate, recordRecent: false,
            openNewCopy: true, avoidAutomaticHydration: true), DocumentOperation.Loading);

    private static long RestoredEstimate(long fileBytes, long characters = -1)
    {
        var source = Math.Max(0, fileBytes);
        var text = characters < 0 ? source : Math.Max(0, characters);
        if (source > long.MaxValue / 2 || text > (long.MaxValue - source * 2) / 8) return long.MaxValue;
        return Math.Max(1024 * 1024, source * 2 + text * 8);
    }

    /// <summary>Loads a restored descriptor on demand. Online-only files require an explicit retry.</summary>
    public Task<bool> LoadRestoredTabAsync(DocumentTab tab, bool allowOnlineOnly = false)
    {
        if (_disposed || !Tabs.Contains(tab)) return Task.FromResult(false);
        if (!tab.IsContentPending) return Task.FromResult(true);
        lock (_restoredLoadsGate)
        {
            if (_restoredLoads.TryGetValue(tab, out var existing))
                return (allowOnlineOnly && !existing.AllowOnlineOnly)
                    || !string.Equals(existing.WorkspaceRoot, tab.RestoredWorkspaceRoot, WorkspacePaths.Comparison)
                    ? RetryAfterPendingLoadAsync(tab, existing.Completion.Task, allowOnlineOnly)
                    : existing.Completion.Task;
            var load = new RestoredLoad(allowOnlineOnly, tab.RestoredWorkspaceRoot, _linkedImageCancellation);
            _restoredLoads.Add(tab, load);
            _ = CompleteRestoredLoadAsync(tab, load);
            return load.Completion.Task;
        }
    }

    private async Task<bool> RetryAfterPendingLoadAsync(DocumentTab tab, Task<bool> pending, bool allowOnlineOnly)
    {
        if (await pending.ConfigureAwait(true)) return true;
        return await LoadRestoredTabAsync(tab, allowOnlineOnly).ConfigureAwait(true);
    }

    private async Task CompleteRestoredLoadAsync(DocumentTab tab, RestoredLoad load)
    {
        await Task.Yield();
        var succeeded = false;
        try
        {
            succeeded = await LoadRestoredTabCoreAsync(tab, load).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (load.Cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_disposed && Tabs.Contains(tab) && tab.IsContentPending)
            {
                tab.ContentLoadError = "The document could not be loaded. Its saved tab and original file are unchanged. " + PlainProblem(ex);
                ReportUnexpectedError("load the restored document", ex);
            }
        }
        finally
        {
            if (!_disposed && Tabs.Contains(tab))
            {
                if (!succeeded && !load.Cancellation.IsCancellationRequested && tab.IsContentPending && tab.ContentLoadError is null)
                    tab.ContentLoadError = "The saved path changed while loading. The tab was kept; retry to read its current location.";
                tab.IsLoadingContent = false;
            }
            lock (_restoredLoadsGate)
            {
                if (_restoredLoads.TryGetValue(tab, out var current) && ReferenceEquals(current, load))
                    _restoredLoads.Remove(tab);
            }
            load.Cancellation.Dispose();
            load.Completion.TrySetResult(succeeded);
        }
    }

    private async Task<bool> LoadRestoredTabCoreAsync(DocumentTab tab, RestoredLoad load)
    {
        if (_disposed || !Tabs.Contains(tab) || !tab.IsContentPending || tab.FilePath is not { } path) return false;
        tab.IsLoadingContent = true;
        tab.ContentLoadError = null;
        var token = load.Cancellation.Token;
        await _restoredTabAdmission.WaitAsync(token).ConfigureAwait(true);
        try
        {
            if (load.WorkspaceRoot is { } workspaceRoot)
            {
                var contained = await Task.Run(() => WorkspacePaths.IsPhysicallyContained(workspaceRoot, path), token).ConfigureAwait(true);
                if (!CanCommitRestoredLoad(tab, path, load)) return false;
                if (!contained)
                {
                    tab.ContentLoadError = "This saved workspace path now points outside the workspace or cannot be verified. The tab was kept and no file was opened.";
                    return false;
                }
            }
            var probe = await Task.Run(() => ProbeRestoredFile(path), token).ConfigureAwait(true);
            if (!CanCommitRestoredLoad(tab, path, load)) return false;
            if (!load.AllowOnlineOnly && probe.OnlineOnly)
            {
                tab.ContentLoadError = "This file is online-only. Choose Load document to download it; restoring the session did not download it.";
                return false;
            }
            if (!MakeRoomForRestoredTab(tab, RestoredEstimate(probe.Length))) return false;
            var loaded = await SerializeIdentityAsync(async () =>
            {
                token.ThrowIfCancellationRequested();
                if (!load.AllowOnlineOnly && IsRestoredOnlineOnly(path))
                    throw new IOException("The file became online-only before it was read. Choose Load document to download it.");
                return await _files.LoadAsync(path, cancellationToken: token).ConfigureAwait(true);
            }, quiet: true, cancellationToken: token).ConfigureAwait(true);
            if (!CanCommitRestoredLoad(tab, path, load)) return false;
            if (!MakeRoomForRestoredTab(tab, RestoredEstimate(loaded.Baseline.Length, loaded.Text.Length))) return false;

            while (true)
            {
                var images = await LookupLinkedImagesAsync(path).WaitAsync(token).ConfigureAwait(true);
                if (!CanCommitRestoredLoad(tab, path, load)) return false;
                if (ApplyLinkedImagesIfCurrent(tab, path, images)) break;
            }
            var currentDisk = await _files.ReadBaselineAsync(path, token).ConfigureAwait(true);
            if (!CanCommitRestoredLoad(tab, path, load)) return false;
            if (currentDisk is null || !currentDisk.SameContentAs(loaded.Baseline))
            {
                tab.ContentLoadError = "The file changed or became unavailable while loading. Its saved tab and file are unchanged; retry to read the current version.";
                return false;
            }
            if (load.WorkspaceRoot is { } root)
            {
                var contained = await Task.Run(() => WorkspacePaths.IsPhysicallyContained(root, path), token).ConfigureAwait(true);
                if (!CanCommitRestoredLoad(tab, path, load)) return false;
                if (!contained)
                {
                    tab.ContentLoadError = "This saved workspace path changed or now points outside the workspace. The tab was kept and no content was published.";
                    return false;
                }
            }
            if (!CanCommitRestoredLoad(tab, path, load)) return false;
            var previousHash = tab.SessionDiskSha256;
            TrackRecovery(tab);
            tab.MaterializePending(loaded);
            QueueSessionSave();
            if (previousHash is not null && !string.Equals(previousHash, loaded.Baseline.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                var message = tab.DisplayName + " changed on disk since it was last loaded. The current disk version is open.";
                var review = new BannerAction("Review", () =>
                {
                    if (!_disposed && Tabs.Contains(tab)) SelectTab(tab, TabActivationReason.User);
                });
                if (Banner?.Severity is StatusSeverity.Error or StatusSeverity.Warning)
                    Activities.Post(message, ActivitySeverity.Neutral, [review], path);
                else ShowBanner(message, StatusSeverity.Info, path, review);
            }
            if (ReferenceEquals(ActiveTab, tab) && !_confirmingClose) _ = CheckActivatedTabAsync(tab);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or System.ComponentModel.Win32Exception)
        {
            if (CanCommitRestoredLoad(tab, path, load))
                tab.ContentLoadError = "The file could not be loaded. Its saved tab is kept; check the drive or permissions and retry. " + PlainProblem(ex);
            return false;
        }
        finally { _restoredTabAdmission.Release(); }
    }

    private bool CanCommitRestoredLoad(DocumentTab tab, string path, RestoredLoad load) =>
        !load.Cancellation.IsCancellationRequested && !_disposed && !_sessionExitCommitted && Tabs.Contains(tab) && tab.IsContentPending
        && string.Equals(tab.FilePath, path, StringComparison.Ordinal)
        && string.Equals(tab.RestoredWorkspaceRoot, load.WorkspaceRoot, WorkspacePaths.Comparison);

    private bool MakeRoomForRestoredTab(DocumentTab target, long needed)
    {
        var budget = Math.Max(ResidentRestoredEstimateBytes, needed);
        while (true)
        {
            var residents = Tabs.Where(tab => tab.IsRestoredTab && !tab.IsContentPending && !ReferenceEquals(tab, target)).ToArray();
            long total = 0;
            foreach (var resident in residents)
            {
                var estimate = RestoredEstimate(resident.Session.Baseline?.Length ?? 0, resident.Session.Buffer.Length);
                total = total > long.MaxValue - estimate ? long.MaxValue : total + estimate;
            }
            if (residents.Length < ResidentRestoredTabLimit && total <= budget - needed) return true;
            var releasable = residents.FirstOrDefault(tab => !ReferenceEquals(tab, ActiveTab) && !tab.PreventAutomaticUnload
                && !tab.IsDirty && tab.Session.Revision == 0 && tab.Session.Baseline is not null && tab.Conflict is null);
            if (releasable is null)
            {
                target.ContentLoadError = "The restored-document memory limit is full. Save or close another open document, then retry. Unsaved documents are never unloaded.";
                return false;
            }
            _recovery.Untrack(releasable.Session, retire: false);
            releasable.DeferUneditedContent();
        }
    }

    private void CancelRestoredLoad(DocumentTab tab)
    {
        lock (_restoredLoadsGate)
            if (_restoredLoads.TryGetValue(tab, out var load)) load.Cancellation.Cancel();
    }
}
