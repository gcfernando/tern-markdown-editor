using System.Runtime.InteropServices;
using Tern.Domain.Documents;
using Tern.Domain.Text;
using Tern.Recovery;
using Tern.Search;
using Tern.Workspaces;

if (args.Length == 2 && args[1] is "owner" or "worker")
{
    // These two test modes intentionally terminate through an unhandled exception.
    if (OperatingSystem.IsWindows()) CrashDialog.SuppressForThisProcess();
    var owner = new Thread(() => Crash(args[0], args[1]));
    owner.Start();
    owner.Join();
    Console.Error.WriteLine("The synthetic fatal exception did not terminate the host.");
    Environment.ExitCode = 1;
    return;
}

try
{
    if (args.Length == 4 && args[1] is "save" or "recovery")
    {
        await HoldPersistencePhaseAsync(args);
        return;
    }
    if (args.Length == 2 && args[1] == "index-rebuild")
    {
        await HoldRebuildAsync(args[0]);
        return;
    }
    if (args.Length == 3 && args[1] == "gate")
    {
        await HoldRecoveryGateAsync(args[0], Guid.ParseExact(args[2], "N"));
        return;
    }
    throw new ArgumentException("Expected a synthetic fixture directory and a supported fixture mode.");
}
catch (Exception error)
{
    // Fixture errors go to the parent test process. They must not block unattended runs in Windows Error Reporting.
    Console.Error.WriteLine(error);
    Environment.ExitCode = 1;
}

static async Task HoldPersistencePhaseAsync(string[] args)
{
    void Reached(string phase)
    {
        if (phase != args[2]) return;
        Console.WriteLine("TERN-PERSISTENCE-PHASE:" + phase);
        Console.Out.Flush();
        Thread.Sleep(Timeout.Infinite);
    }

    if (args[1] == "save")
    {
        var path = Path.Combine(args[0], "source.md");
        var files = new Tern.Filesystem.DocumentFileService { SavePhase = Reached };
        var loaded = await files.LoadAsync(path);
        var outcome = await files.SaveAsync(path, "new saved revision\n", loaded.Format, loaded.Baseline, overwriteExisting: false);
        if (outcome is Tern.Filesystem.SaveFailed failure)
            throw new InvalidOperationException($"The test save stopped before phase '{args[2]}'. {failure.Reason}");
    }
    else
    {
        var store = new RecoveryStore(args[0]) { CheckpointPhase = Reached };
        await store.WriteCheckpointAsync(new RecoveryRecord(Guid.Parse(args[3]), null, "crash-fixture.md", 3, DateTime.UtcNow, null,
            TextFileFormat.NewFileDefault, "new durable checkpoint"));
    }
    throw new InvalidOperationException($"The selected persistence phase '{args[2]}' was not reached.");
}

static async Task HoldRebuildAsync(string root)
{
    var workspace = Path.Combine(root, "docs");
    using var index = SearchIndex.Open(Path.Combine(root, "index.db"), workspace);
    using var indexer = new WorkspaceIndexer(workspace, index);
    var snapshot = await new WorkspaceScanner().ScanAsync(workspace);
    await indexer.RebuildAsync(snapshot, new RebuildProgress(root));
    throw new InvalidOperationException("The synthetic rebuild did not reach its progress gate.");
}

static async Task HoldRecoveryGateAsync(string root, Guid sessionId)
{
    var store = new RecoveryStore(root);
    store.CheckpointPhase = phase =>
    {
        if (phase != "flushed-before-publish") return;
        File.WriteAllText(Path.Combine(root, "gate-ready.txt"), "ready");
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!File.Exists(Path.Combine(root, "gate-release.txt")) && DateTime.UtcNow < deadline)
            Thread.Sleep(25);
        if (!File.Exists(Path.Combine(root, "gate-release.txt"))) throw new IOException("Synthetic gate release timed out.");
    };
    var record = new RecoveryRecord(sessionId, null, "gate.md", 2, DateTime.UtcNow, null,
        TextFileFormat.NewFileDefault, "newer from separate process");
    await store.WriteCheckpointAsync(record);
}

static void Crash(string root, string mode)
{
    SynchronizationContext.SetSynchronizationContext(new FailedContext());
    var store = new RecoveryStore(root);
    var session = new DocumentSession(null, "before", TextFileFormat.NewFileDefault, null);
    var scheduler = new RecoveryScheduler(store, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
    scheduler.Track(session);
    session.ApplyEdits([TextEdit.Insert(6, " unsaved")]);
    File.WriteAllText(Path.Combine(root, "ready.txt"), session.Id.ToString("N"));
    File.WriteAllText(Path.Combine(root, "runtime.txt"), RuntimeInformation.FrameworkDescription);
    AppDomain.CurrentDomain.UnhandledException += (_, _) =>
    {
        var saved = scheduler.TryFlushCapturedForCrash(TimeSpan.FromSeconds(3));
        File.WriteAllText(Path.Combine(root, "result.txt"), saved ? "saved" : "unavailable");
    };
    if (mode == "owner") throw new InvalidOperationException("Synthetic owner-thread crash.");
    var worker = new Thread(() => throw new InvalidOperationException("Synthetic worker-thread crash."));
    worker.Start();
    worker.Join();
}

internal sealed class FailedContext : SynchronizationContext
{
    public override void Post(SendOrPostCallback d, object? state) =>
        throw new InvalidOperationException("The synthetic dispatcher is unavailable.");
}

internal sealed class RebuildProgress(string root) : IProgress<IndexProgress>
{
    public void Report(IndexProgress value)
    {
        if (value.Processed == 0) return;
        File.WriteAllText(Path.Combine(root, "index-ready.txt"), "ready");
        Thread.Sleep(Timeout.Infinite);
    }
}

internal static class CrashDialog
{
    internal static void SuppressForThisProcess()
    {
        const uint noGeneralProtectionFaultDialog = 0x0002;
        _ = SetErrorMode(GetErrorMode() | noGeneralProtectionFaultDialog);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll")]
    private static extern uint GetErrorMode();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);
}
