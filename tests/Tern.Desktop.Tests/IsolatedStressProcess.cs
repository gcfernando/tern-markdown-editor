using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace Tern.Desktop.Tests;

/// <summary>Measure process-wide memory and input latency without allocations left by unrelated tests.</summary>
internal static class IsolatedStressProcess
{
    private const string WorkerVariable = "TERN_ISOLATED_STRESS_TEST";

    internal static async Task RunAsync(Type testClass, Func<Task> workload, [CallerMemberName] string method = "")
    {
        var testName = $"{testClass.FullName}.{method}";
        if (Environment.GetEnvironmentVariable(WorkerVariable) == testName)
        {
            await workload();
            return;
        }

        var assembly = testClass.Assembly.Location;
        var report = Path.Combine(Path.GetTempPath(), $"tern-stress-{Guid.NewGuid():N}.xml");
        var start = new ProcessStartInfo(Path.ChangeExtension(assembly, ".exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "-method", testName, "-failSkips", "-xml", report }
        };
        start.Environment[WorkerVariable] = testName;
        using var worker = Process.Start(start) ?? throw new InvalidOperationException("Could not start the stress test worker.");
        var stdout = worker.StandardOutput.ReadToEndAsync();
        var stderr = worker.StandardError.ReadToEndAsync();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            await worker.WaitForExitAsync(deadline.Token);
            var diagnostics = await stdout + Environment.NewLine + await stderr;
            Assert.True(worker.ExitCode == 0, diagnostics);
            var test = Assert.Single(XDocument.Load(report).Descendants("test"));
            Assert.Equal(testClass.FullName, (string?)test.Attribute("type"));
            Assert.Equal(method, (string?)test.Attribute("method"));
            Assert.Equal("Pass", (string?)test.Attribute("result"));
            if (test.Element("output") is { } output)
                TestContext.Current.TestOutputHelper!.WriteLine(output.Value);
        }
        finally
        {
            if (!worker.HasExited)
            {
                worker.Kill(entireProcessTree: true);
                await worker.WaitForExitAsync(CancellationToken.None);
            }
            File.Delete(report);
        }
    }
}
