using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tern.App.AI;

namespace Tern.Desktop.Services;

internal sealed record MCPProcessSettings(
    [property: JsonPropertyName("command")] string Command,
    [property: JsonPropertyName("args")] string[]? Arguments,
    [property: JsonPropertyName("env")] Dictionary<string, string>? Environment)
{
    internal static readonly Uri Address = new UriBuilder("stdio", "local").Uri;
    internal static string Destination => Address.AbsoluteUri;
    private static readonly string[] Inherited = ["PATH", "SystemRoot", "SystemDrive", "USERPROFILE", "APPDATA",
        "LOCALAPPDATA", "HOME", "TEMP", "TMP", "ProgramFiles", "ProgramFiles(x86)"];

    internal static MCPProcessSettings Parse(string json)
    {
        if (json.Length > AIConfig.Limit("profile.fileBytes"))
            throw new ArgumentException(AIConfig.Message("err.mcpLocalConfigurationLarge"));
        MCPProcessSettings? settings;
        try { settings = JsonSerializer.Deserialize<MCPProcessSettings>(json); }
        catch (JsonException) { throw new ArgumentException(AIConfig.Message("err.mcpLocalConfigurationJson")); }
        if (settings is null || string.IsNullOrWhiteSpace(settings.Command) || settings.Command.Any(char.IsControl)
            || settings.Arguments?.Any(arg => arg is null || arg.Contains('\0')) == true
            || settings.Environment?.Any(entry => entry.Key.Length == 0 || entry.Key.IndexOfAny(['=', '\0']) >= 0
                || entry.Value is null || entry.Value.Contains('\0')) == true)
            throw new ArgumentException(AIConfig.Message("err.mcpLocalConfigurationFields"));
        return settings;
    }

    internal string ToJson() => JsonSerializer.Serialize(this);
    internal string Protect()
    {
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(ToJson()));
        if (encoded.Length > Math.Min(AIConfig.Limit("mcp.tokenLength"), AIConfig.Limit("credentialStoreBytes") / 2))
            throw new ArgumentException(AIConfig.Message("err.mcpLocalCredentialSize"));
        return encoded;
    }

    internal static MCPProcessSettings FromSecret(string secret)
    {
        try { return Parse(Encoding.UTF8.GetString(Convert.FromBase64String(secret))); }
        catch (FormatException) { throw new InvalidOperationException(AIConfig.Message("err.mcpLocalCredentialInvalid")); }
    }

    internal ProcessStartInfo StartInfo()
    {
        var isNpx = OperatingSystem.IsWindows() && Command is "npx" or "npx.cmd";
        var executable = ResolveExecutable(isNpx ? "node" : Command);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
        };
        start.Environment.Clear();
        foreach (var name in Inherited)
            if (System.Environment.GetEnvironmentVariable(name) is { } value) start.Environment[name] = value;
        if (Environment is not null)
            foreach (var entry in Environment) start.Environment[entry.Key] = entry.Value;
        if (isNpx)
        {
            var npx = Path.Combine(start.WorkingDirectory, "node_modules", "npm", "bin", "npx-cli.js");
            if (!File.Exists(npx)) throw new ArgumentException(AIConfig.Message("err.mcpLocalNpxMissing"));
            start.ArgumentList.Add(npx);
        }
        foreach (var argument in Arguments ?? []) start.ArgumentList.Add(argument);
        return start;
    }

    private static string ResolveExecutable(string command)
    {
        if (OperatingSystem.IsWindows() && !Path.HasExtension(command)) command += ".exe";
        if (OperatingSystem.IsWindows() && !Path.GetExtension(command).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(AIConfig.Message("err.mcpLocalExecutableType"));
        if (Path.IsPathFullyQualified(command) && !new Uri(command).IsUnc && File.Exists(command)) return Path.GetFullPath(command);
        if (command == Path.GetFileName(command))
        {
            foreach (var directory in (System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                var root = directory.Trim('"');
                if (!Path.IsPathFullyQualified(root) || new Uri(root).IsUnc) continue;
                var candidate = Path.Combine(root, command);
                if (File.Exists(candidate)) return candidate;
            }
        }
        throw new ArgumentException(AIConfig.Message("err.mcpLocalExecutableMissing"));
    }
}

/// <summary>One bounded newline-delimited JSON-RPC session over an explicitly configured local process.</summary>
internal sealed class MCPProcessTransport : IDisposable
{
    private readonly Process _process;
    private readonly byte[] _buffer = new byte[AIConfig.Limit("io.bufferBytes")];
    private int _position;
    private int _length;

    internal MCPProcessTransport(MCPProcessSettings settings)
    {
        var start = settings.StartInfo();
        try { _process = Process.Start(start) ?? throw new InvalidOperationException(AIConfig.Message("err.mcpLocalProcessStart")); }
        catch (Win32Exception) { throw new InvalidOperationException(AIConfig.Message("err.mcpLocalProcessLaunch")); }
        _ = DrainErrorsAsync(_process.StandardError.BaseStream);
    }

    private static async Task DrainErrorsAsync(Stream stream)
    {
        try { await stream.CopyToAsync(Stream.Null).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    internal async Task SendAsync(string message, CancellationToken token)
    {
        var input = _process.StandardInput.BaseStream;
        await input.WriteAsync(Encoding.UTF8.GetBytes(message + "\n"), token).ConfigureAwait(false);
        await input.FlushAsync(token).ConfigureAwait(false);
    }

    internal async Task<byte[]> ReceiveAsync(CancellationToken token)
    {
        var output = _process.StandardOutput.BaseStream;
        using var message = new MemoryStream();
        while (true)
        {
            if (_position == _length)
            {
                _length = await output.ReadAsync(_buffer, token).ConfigureAwait(false);
                _position = 0;
                if (_length == 0)
                    throw new InvalidOperationException(AIConfig.Message("err.mcpLocalProcessClosed"));
            }
            var newline = Array.IndexOf(_buffer, (byte)'\n', _position, _length - _position);
            var end = newline < 0 ? _length : newline;
            if (message.Length + end - _position > MCPConnectionClient.MaximumResponseBytes)
                throw new InvalidOperationException(AIConfig.Message("err.mcpLocalResponseLarge"));
            message.Write(_buffer, _position, end - _position);
            _position = newline < 0 ? end : end + 1;
            if (newline >= 0) return message.ToArray();
        }
    }

    public void Dispose()
    {
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
        finally { _process.Dispose(); }
    }
}
