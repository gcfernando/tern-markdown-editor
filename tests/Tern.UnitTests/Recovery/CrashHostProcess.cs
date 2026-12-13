using System.Diagnostics;

namespace Tern.UnitTests.Recovery;

internal static class CrashHostProcess
{
    internal static ProcessStartInfo StartInfo(string root, params string[] arguments)
    {
        var start = new ProcessStartInfo
        {
            FileName = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = root,
        };
        start.Environment["TEMP"] = root;
        start.Environment["TMP"] = root;
        foreach (var argument in new[]
        {
            "exec",
            "--runtimeconfig", Path.Combine(AppContext.BaseDirectory, "Tern.UnitTests.runtimeconfig.json"),
            "--depsfile", Path.Combine(AppContext.BaseDirectory, "Tern.UnitTests.deps.json"),
            Path.Combine(AppContext.BaseDirectory, "Tern.RecoveryCrashHost.dll"), root,
        }.Concat(arguments)) start.ArgumentList.Add(argument);
        return start;
    }
}
