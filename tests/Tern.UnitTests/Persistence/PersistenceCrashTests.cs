using System.ComponentModel;
using System.Diagnostics;
using Tern.Recovery;
using Tern.UnitTests.Filesystem;

namespace Tern.UnitTests.Persistence;

/// <summary>Process termination at acknowledged real persistence boundaries, not a power-loss simulation.</summary>
public sealed class PersistenceCrashTests
{
    [Theory]
    [InlineData("temp-written-before-flush")]
    [InlineData("flushed-before-replace")]
    [InlineData("replaced-before-verify")]
    public async Task Terminating_a_save_process_never_leaves_a_partial_backing_file(string phase)
    {
        using var directory = new TempDirectory();
        var path = directory.File("source.md");
        await File.WriteAllTextAsync(path, "previous saved revision\r\n");

        await TerminateAtPhaseAsync("save", phase, directory.Path, Guid.NewGuid());

        if (phase == "replaced-before-verify")
        {
            Assert.Equal("new saved revision\n", await File.ReadAllTextAsync(path));
            var backup = Assert.Single(Directory.GetFiles(directory.Path, "*.tern-save-backup"));
            Assert.Equal("previous saved revision\r\n", await File.ReadAllTextAsync(backup));
        }
        else
        {
            Assert.Equal("previous saved revision\r\n", await File.ReadAllTextAsync(path));
            Assert.Empty(Directory.GetFiles(directory.Path, "*.tern-save-backup"));
        }
    }

    [Theory]
    [InlineData("payload-written-before-flush")]
    [InlineData("flushed-before-publish")]
    [InlineData("published-before-prune")]
    public async Task Terminating_a_checkpoint_process_preserves_a_valid_confirmed_generation(string phase)
    {
        using var directory = new TempDirectory();
        var id = Guid.NewGuid();
        var store = new RecoveryStore(directory.Path);
        await store.WriteCheckpointAsync(PersistenceFailureTests.Checkpoint(id, "older checkpoint", 1));
        await store.WriteCheckpointAsync(PersistenceFailureTests.Checkpoint(id, "previous confirmed checkpoint", 2));

        await TerminateAtPhaseAsync("recovery", phase, directory.Path, id);

        var scan = store.Scan();
        Assert.Empty(scan.Corrupt);
        var recovered = Assert.Single(scan.Entries);
        Assert.Equal(phase == "published-before-prune" ? "new durable checkpoint" : "previous confirmed checkpoint", recovered.Record.Text);
        Assert.Equal(phase == "published-before-prune" ? 3 : 2, recovered.Record.Revision);
        // Pruning was not reached. Neither previously confirmed generation may disappear.
        Assert.True(File.Exists(Path.Combine(directory.Path, $"{id:N}.00000001.tern-recovery")));
        Assert.True(File.Exists(Path.Combine(directory.Path, $"{id:N}.00000002.tern-recovery")));
    }

    [Fact]
    public async Task A_fixture_setup_failure_exits_with_diagnostics_instead_of_crashing()
    {
        using var directory = new TempDirectory();
        var start = Tern.UnitTests.Recovery.CrashHostProcess.StartInfo(directory.Path, "save", "replaced-before-verify", Guid.NewGuid().ToString());
        using var process = Process.Start(start);
        Assert.NotNull(process);
        try
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, process.ExitCode);
            Assert.DoesNotContain("TERN-PERSISTENCE-PHASE:", await output, StringComparison.Ordinal);
            var diagnosis = await errors;
            Assert.Contains("source.md", diagnosis, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Unhandled exception", diagnosis, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }

    private static async Task TerminateAtPhaseAsync(string mode, string phase, string root, Guid sessionId)
    {
        var start = Tern.UnitTests.Recovery.CrashHostProcess.StartInfo(root, mode, phase, sessionId.ToString());
        using var process = new Process { StartInfo = start };
        var started = false;
        try
        {
            try
            {
                started = process.Start();
                Assert.True(started);
            }
            catch (Win32Exception ex)
            {
                throw new Xunit.Sdk.XunitException("UNMET prerequisite: The .NET host is required for the isolated process-crash fixture. " + ex.Message);
            }
            var errors = process.StandardError.ReadToEndAsync();
            var reached = false;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            while (await process.StandardOutput.ReadLineAsync(deadline.Token) is { } line)
            {
                if (line != "TERN-PERSISTENCE-PHASE:" + phase) continue;
                reached = true;
                break;
            }
            if (!reached)
            {
                await process.WaitForExitAsync(deadline.Token);
                Assert.Fail("The child did not acknowledge the actual persistence boundary. " + await errors);
            }
            // Terminate only the Process instance created above after its acknowledged boundary.
            process.Kill();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(process.HasExited);
        }
        finally
        {
            if (started && !process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
        }
    }
}
