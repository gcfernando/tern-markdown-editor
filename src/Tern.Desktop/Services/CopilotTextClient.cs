using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Tern.App;
using Tern.App.AI;

namespace Tern.Desktop.Services;

internal sealed record CopilotProcessResult(int ExitCode, string Output, string Error = "", bool OutputIsReply = false, bool EventError = false, AIUsage Usage = default);

/// <summary>Opt-in native Copilot CLI text mode, using an isolated configuration and no workspace context.</summary>
public sealed class CopilotTextClient
{
    // The prompt (which may contain note text) is written to the process's standard input, never to its command line,
    // because command lines are visible to other processes and are often recorded by security logging (R-07).
    private readonly Func<ProcessStartInfo, string, CancellationToken, Task<CopilotProcessResult>> _run;
    public Func<bool>? NetworkAllowed { get; set; }
    private void EnsureNetworkAllowed()
    { if (NetworkAllowed?.Invoke() == false) throw new InvalidOperationException(AIConfig.Message("err.copilotOffline")); }
    /// <summary>How long one request may run before the person is told it took too long.</summary>
    internal TimeSpan? ReplyLimit { get; set; }
    private readonly Func<ProcessStartInfo, CancellationToken, Task<string>> _discover;
    public CopilotTextClient() : this((start, prompt, token) => RunProcessAsync(start, prompt, token)) { }
    internal CopilotTextClient(Func<ProcessStartInfo, CancellationToken, Task<CopilotProcessResult>> run) : this((start, _, token) => run(start, token)) { }
    internal CopilotTextClient(Func<ProcessStartInfo, string, CancellationToken, Task<CopilotProcessResult>> run,
        Func<ProcessStartInfo, CancellationToken, Task<string>>? discover = null)
    { _run = run; _discover = discover ?? CopilotModelCatalog.ReadProcessAsync; }

    internal static WriterTextPolicy TextPolicy { get; } = new CliTextPolicy();

    private sealed class CliTextPolicy : WriterTextPolicy
    {
        private const char Escape = '\u2063';
        private const char FullWidthAt = '\uFF20';
        internal override string Notice => AIConfig.Message("ui.copilotInputNotice");
        internal override string? Problem(string text) => UserTextProblem(text);

        internal override string Prepare(string text) => text
            .Replace("\u2063", "\u2063\u2063", StringComparison.Ordinal)
            .Replace("\uFF20", "\u2063\uFF20", StringComparison.Ordinal).Replace('@', FullWidthAt);

        internal override string Restore(string text)
        {
            if (!text.Contains(Escape)) return text.Replace(FullWidthAt, '@');
            var result = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == Escape && i + 1 < text.Length && text[i + 1] is Escape or FullWidthAt)
                    result.Append(text[++i]);
                else result.Append(text[i] == FullWidthAt ? '@' : text[i]);
            }
            return result.ToString();
        }
    }

    public static string DefaultExecutable => Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        .. AIConfig.Current.Copilot.DefaultPath, AIConfig.Current.Copilot.ExecutableName]);

    public async Task<AIConnectionCheck> DiscoverModelsAsync(string executable, string token, CancellationToken cancellationToken)
    {
        EnsureNetworkAllowed();
        ValidateInputs(executable, "", token, AIRequest.ConnectionTest(AIConfig.Prompt("connectionTest.instructions")));
        var parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), AIConfig.Current.Copilot.W("tempFolder")));
        var root = Path.Combine(parent, Guid.NewGuid().ToString("N"));
        var working = Path.Combine(root, AIConfig.Current.Copilot.W("workFolder"));
        var configuration = Path.Combine(root, AIConfig.Current.Copilot.W("configFolder"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(ReplyLimit ?? TimeSpan.FromSeconds(AIConfig.Limit("requestSeconds")));
        try
        {
            Directory.CreateDirectory(working); Directory.CreateDirectory(configuration);
            await File.WriteAllTextAsync(Path.Combine(configuration, AIConfig.Current.Copilot.W("settingsFile")),
                AIConfig.Current.Copilot.W("settingsJson"), deadline.Token).ConfigureAwait(false);
            var start = CreateStartInfo(executable, "", token, working, configuration);
            start.ArgumentList.Add("--headless"); start.ArgumentList.Add("--stdio");
            start.ArgumentList.Add("--no-auto-login");
            start.ArgumentList.Add("--auth-token-env=" + AIConfig.Current.Copilot.W("tokenVariable"));
            EnsureNetworkAllowed();
            var json = await _discover(start, deadline.Token).ConfigureAwait(false);
            return CopilotModelCatalog.Read(json);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new InvalidOperationException(AIConfig.Message("err.copilotTimeout")); }
        catch (Exception ex) when (ex is Win32Exception or System.Text.Json.JsonException or EndOfStreamException)
        { throw new InvalidOperationException(AIConfig.Message("err.copilotCatalog"), ex); }
        finally { RemoveWorkingCopy(root, parent); }
    }

    public Task<string> SendAsync(string executable, string model, string token, string reviewedPrompt, CancellationToken cancellationToken) =>
        SendAsync(executable, model, token, AIRequest.ConnectionTest(reviewedPrompt), cancellationToken);

    public async Task<string> SendAsync(string executable, string model, string token, AIRequest request, CancellationToken cancellationToken)
    {
        EnsureNetworkAllowed();
        if (!request.HasUserContent) throw new ArgumentException(AIConfig.Message("err.copilotMessageRequired"), nameof(request));
        var reviewedPrompt = request.Text;
        ValidateInputs(executable, model, token, request);
        var baseDirectory = Path.GetFullPath(Path.Combine(Path.GetTempPath(), AIConfig.Current.Copilot.W("tempFolder")));
        Directory.CreateDirectory(baseDirectory);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(ReplyLimit ?? TimeSpan.FromSeconds(AIConfig.Limit("copilot.replySeconds")));
        async Task<CopilotProcessResult> RunFreshAttempt()
        {
            var root = Path.Combine(baseDirectory, Guid.NewGuid().ToString("N"));
            var working = Path.Combine(root, AIConfig.Current.Copilot.W("workFolder")); var configuration = Path.Combine(root, AIConfig.Current.Copilot.W("configFolder"));
            try
            {
                Directory.CreateDirectory(working); Directory.CreateDirectory(configuration);
                // No CLI session files, hooks or workspace context can carry into this attempt.
                await File.WriteAllTextAsync(Path.Combine(configuration, AIConfig.Current.Copilot.W("settingsFile")),
                    AIConfig.Current.Copilot.W("settingsJson"), deadline.Token).ConfigureAwait(false);
                var start = CreateStartInfo(executable, model, token, working, configuration);
                if (!string.IsNullOrEmpty(request.ReasoningEffort)) start.ArgumentList.Add("--reasoning-effort=" + request.ReasoningEffort);
                EnsureNetworkAllowed();
                return await _run(start, reviewedPrompt, deadline.Token).ConfigureAwait(false);
            }
            finally { RemoveWorkingCopy(root, baseDirectory); }
        }
        try
        {
            var result = await RunFreshAttempt().ConfigureAwait(false);
            // Only a recognized transient failure permits a fresh attempt.
            for (var attempt = 1; attempt < AIConfig.Limit("copilot.transportAttempts") && result.ExitCode != 0 && IsTransient(Diagnostics(result)); attempt++)
            {
                await Task.Delay(AIConfig.Limit("copilot.retryMilliseconds"), deadline.Token).ConfigureAwait(false);
                EnsureNetworkAllowed();
                result = await RunFreshAttempt().ConfigureAwait(false);
            }
            var reply = result.OutputIsReply ? result.Output : ExtractReply(result.Output);
            // A run can end normally yet report its failure only as an event in the output.
            if (result.ExitCode != 0 || result.EventError || string.IsNullOrWhiteSpace(reply) && ErrorEvents(result.Output).Length > 0)
            {
                if (IsTooMuchText(Diagnostics(result)))
                    throw new AIServiceException(AIServiceException.TooMuchTextMessage, AIConfig.Message("err.copilotTooLarge"), AIConfig.Limit("copilot.sizeRejectedStatus"), sizeRejected: true);
                throw new InvalidOperationException(FailureMessage(result.ExitCode, Diagnostics(result)));
            }
            return reply.Replace(token, AIConfig.Current.Copilot.W("redacted"), StringComparison.Ordinal).Trim();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new InvalidOperationException(AIConfig.Message("err.copilotTimeout")); }
        catch (Win32Exception) { throw new InvalidOperationException(AIConfig.Message("err.copilotStart")); }
    }

    /// <summary>
    /// Reads the final assistant message from the CLI's JSON event stream. Its text output is hard-wrapped to a terminal
    /// width, which corrupts generated Markdown and structured answers. Plain output from an older CLI is returned as is.
    /// </summary>
    internal static string ExtractReply(string output)
    {
        string? reply = null;
        var isEventStream = false;
        foreach (var line in output.Split((char)10, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith('{')) continue;
            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(line);
                var root = document.RootElement;
                if (EventType(root) is { } name && (name == AIConfig.Current.Copilot.W("resultEvent") || name.Contains('.', StringComparison.Ordinal))) isEventStream = true;
                if (root.ValueKind == System.Text.Json.JsonValueKind.Object
                    && root.TryGetProperty(AIConfig.Current.Copilot.W("typeField"), out var type) && type.ValueKind == System.Text.Json.JsonValueKind.String && type.GetString() == AIConfig.Current.Copilot.W("assistantEvent")
                    && root.TryGetProperty(AIConfig.Current.Copilot.W("dataField"), out var data) && data.ValueKind == System.Text.Json.JsonValueKind.Object
                    && data.TryGetProperty(AIConfig.Current.Copilot.W("contentField"), out var content) && content.ValueKind == System.Text.Json.JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(content.GetString()))
                    reply = content.GetString();
            }
            catch (System.Text.Json.JsonException) { }
        }
        // Internal events are never an answer. Without a message the caller reports an empty reply.
        return reply ?? (isEventStream ? "" : output);
    }

    private static string? EventType(System.Text.Json.JsonElement root) =>
        root.ValueKind == System.Text.Json.JsonValueKind.Object && root.TryGetProperty(AIConfig.Current.Copilot.W("typeField"), out var type)
        && type.ValueKind == System.Text.Json.JsonValueKind.String ? type.GetString() : null;

    /// <summary>Error events only, so words in the person's note can never be mistaken for a failure reason.</summary>
    private static string ErrorEvents(string output)
    {
        var errors = new StringBuilder();
        foreach (var line in output.Split((char)10, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith('{')) continue;
            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(line);
                if (EventType(document.RootElement)?.Contains(AIConfig.Current.Copilot.W("errorWord"), StringComparison.OrdinalIgnoreCase) == true) errors.AppendLine(line);
            }
            catch (System.Text.Json.JsonException) { }
        }
        return errors.ToString();
    }

    private static string Diagnostics(CopilotProcessResult result) => result.Error + "\n" + (result.OutputIsReply ? "" : ErrorEvents(result.Output));

    /// <summary>Plain reason and next step. Raw CLI diagnostics are classified here and never displayed.</summary>
    internal static string FailureMessage(int exitCode, string diagnostics)
    {
        const System.Text.RegularExpressions.RegexOptions Options = System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant;
        bool Has(string key) => System.Text.RegularExpressions.Regex.IsMatch(diagnostics, AIConfig.Current.Copilot.W(key), Options, TimeSpan.FromMilliseconds(AIConfig.Limit("copilot.regexMilliseconds")));
        if (IsAccountLimit(diagnostics))
            return AIConfig.Message("err.copilotAccount");
        if (Has("patternAuth"))
            return AIConfig.Message("err.copilotSignIn");
        if (Has("patternRate"))
            return AIConfig.Message("err.copilotRate");
        if (Has("patternNetwork"))
            return AIConfig.Message("err.copilotNetwork");
        if (Has("patternServer"))
            return AIConfig.Message("err.copilotServer");
        return AIConfig.Message("err.copilotExit", ("code", exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    /// <summary>The CLI said the request holds too much text. Raw diagnostics are never displayed.</summary>
    internal static bool IsTooMuchText(string diagnostics) => System.Text.RegularExpressions.Regex.IsMatch(diagnostics,
        AIConfig.Current.Copilot.W("patternTooMuch"),
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(AIConfig.Limit("copilot.regexMilliseconds")));

    /// <summary>Classifies CLI diagnostics without ever displaying their raw text.</summary>
    internal static bool IsAccountLimit(string diagnostics) => System.Text.RegularExpressions.Regex.IsMatch(diagnostics,
        AIConfig.Current.Copilot.W("patternAccount"),
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal static void ValidateInputs(string executable, string model, string token, string prompt)
    {
        if (!Path.IsPathFullyQualified(executable) || executable.StartsWith("\\\\", StringComparison.Ordinal)
            || !string.Equals(Path.GetFileName(executable), AIConfig.Current.Copilot.ExecutableName, StringComparison.OrdinalIgnoreCase) || !File.Exists(executable))
            throw new ArgumentException(AIConfig.Message("err.copilotExecutable", ("name", AIConfig.Current.Copilot.ExecutableName)), nameof(executable));
        if (model is null || model.Length > AIConfig.Limit("copilot.modelLength") || model.Any(c => c < 33 || c > 126))
            throw new ArgumentException(AIConfig.Message("err.copilotModel", ("max", AIConfig.Limit("copilot.modelLength").ToString(System.Globalization.CultureInfo.InvariantCulture))), nameof(model));
        if (string.IsNullOrWhiteSpace(token) || token.Length > AIConfig.Limit("credentialLength") || token.Any(c => c < 33 || c > 126))
            throw new ArgumentException(AIConfig.Message("err.copilotToken"), nameof(token));
        if (string.IsNullOrWhiteSpace(prompt) || prompt.Length > AIConnectionRules.MaximumSendCharacters || prompt.Contains('\0'))
            throw new ArgumentException(AIConfig.Message("err.copilotTextLength", ("max", AIConnectionRules.FormatSendCharacters(AIConnectionRules.MaximumSendCharacters))), nameof(prompt));
        ValidateUserText(prompt);
    }

    internal static void ValidateInputs(string executable, string model, string token, AIRequest request)
    {
        ValidateInputs(executable, model, token, request.Text);
        if (!string.IsNullOrEmpty(request.ReasoningEffort) && !AIWireOptions.IsValidEffort(request.ReasoningEffort))
            throw new ArgumentException(AIConfig.Message("err.copilotReasoningUnavailable"), nameof(request));
        ValidateUserText(request.CurrentInput);
    }

    internal static string? UserTextProblem(string prompt)
    {
        var trimmed = prompt.AsSpan().Trim();
        return prompt.Contains('@') || trimmed.StartsWith("/") || trimmed.StartsWith("!") || trimmed.SequenceEqual("$")
            ? AIConfig.Message("err.copilotUserText")
            : null;
    }

    private static void ValidateUserText(string prompt)
    {
        if (UserTextProblem(prompt) is { } problem) throw new ArgumentException(problem, nameof(prompt));
    }

    internal static ProcessStartInfo CreateStartInfo(string executable, string model, string token, string working, string configuration)
    {
        var start = new ProcessStartInfo(executable)
        { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = working, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false) };
        foreach (var flag in AIConfig.Current.Copilot.Arguments)
        {
            if (model.Length == 0 && flag.Contains("{model}", StringComparison.Ordinal)) continue;
            start.ArgumentList.Add(flag.Replace("{model}", model, StringComparison.Ordinal));
        }
        // No --prompt argument: with piped standard input the CLI runs the piped text as one non-interactive prompt
        // (verified with Copilot CLI 1.0.90: stdin alone starts prompt mode). Prompt text can never become a CLI switch.
        // Do not inherit tokens, custom provider key commands, hooks, plugin locations or optional instrumentation.
        start.Environment.Clear();
        foreach (var variable in AIConfig.Current.Copilot.InheritedEnvironment)
            if (Environment.GetEnvironmentVariable(variable) is { } value) start.Environment[variable] = value;
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        start.Environment[AIConfig.Current.Copilot.W("pathVariable")] = Path.Combine(windows, AIConfig.Current.Copilot.W("systemFolder")) + Path.PathSeparator + Path.GetDirectoryName(executable);
        foreach (var (name, value) in AIConfig.Current.Copilot.Environment)
            start.Environment[name] = value.Replace("{home}", configuration, StringComparison.Ordinal).Replace("{token}", token, StringComparison.Ordinal);
        return start;
    }

    internal static async Task<CopilotProcessResult> RunProcessAsync(ProcessStartInfo start, string prompt, CancellationToken cancellationToken, Action<Process>? started = null)
    {
        using var process = new Process { StartInfo = start };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        start.Environment.TryGetValue(AIConfig.Current.Copilot.W("tokenVariable"), out var credential);
        await using var capture = new CopilotOutputCapture(credential);
        if (!process.Start()) throw new InvalidOperationException(AIConfig.Message("err.copilotNotStarted"));
        started?.Invoke(process);
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<string> ReadAsync(StreamReader reader, bool captureOutput)
        {
            var result = new StringBuilder(); var buffer = new char[AIConfig.Limit("io.copilotBufferBytes")];
            try
            {
                while (true)
                {
                    var count = await reader.ReadAsync(buffer, stop.Token).ConfigureAwait(false); if (count == 0) return result.ToString();
                    if (captureOutput)
                    {
                        await capture.AppendAsync(buffer.AsMemory(0, count), stop.Token).ConfigureAwait(false);
                        if (capture.CompletionObserved) answered.TrySetResult();
                    }
                    else
                    {
                        result.Append(buffer, 0, count);
                        if (result.Length > AIConfig.Limit("copilot.replyChunkBytes")) result.Remove(0, result.Length - AIConfig.Limit("copilot.replyChunkBytes"));
                    }
                }
            }
            catch { stop.Cancel(); throw; }
        }
        // Read before writing. A long prompt could otherwise deadlock if the CLI fills an output pipe first.
        var output = ReadAsync(process.StandardOutput, captureOutput: true);
        var errors = ReadAsync(process.StandardError, captureOutput: false);
        try
        {
            // Inside the cleanup block: cancelling while the prompt is written must also stop the process.
            try
            {
                await process.StandardInput.WriteAsync(prompt.AsMemory(), stop.Token).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(stop.Token).ConfigureAwait(false);
            }
            catch (IOException) { /* The CLI exited before reading its input; its exit code and diagnostics are reported below. */ }
            finally { try { process.StandardInput.Close(); } catch (IOException) { } }
            var running = Task.WhenAll(process.WaitForExitAsync(stop.Token), output, errors);
            await Task.WhenAny(running, answered.Task).ConfigureAwait(false);
            // The answer is complete. Do not make the user wait for the CLI to shut down.
            var complete = answered.Task.IsCompleted;
            if (complete && !process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
            }
            await running.ConfigureAwait(false);
            var collected = await capture.CompleteAsync(stop.Token).ConfigureAwait(false);
            AIUsage.Publish(collected.Usage);
            return new CopilotProcessResult(complete ? 0 : process.ExitCode, collected.Output,
                await errors.ConfigureAwait(false) + "\n" + collected.Error, collected.OutputIsReply, collected.EventError);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
            }
            // The readers use this process's pipes, so they must finish before it is disposed.
            try { await Task.WhenAll(output, errors).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException or ObjectDisposedException) { }
        }
    }

    private static bool IsTransient(string error) => AIConfig.Current.Copilot.TransientTerms
        .Any(value => error.Contains(value, StringComparison.OrdinalIgnoreCase));

    internal static void RemoveWorkingCopy(string path, string allowedParent)
    {
        var full = Path.GetFullPath(path); var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(allowedParent)) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(AIConfig.Message("err.copilotCleanup"));
        if (!Directory.Exists(full)) return;
        if (File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint)) { Directory.Delete(full, recursive: false); return; }
        // The directory was created exclusively for this run. Never follow links created by a child process.
        foreach (var entry in Directory.EnumerateFileSystemEntries(full))
        {
            var attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.Directory))
            {
                if (attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(entry, recursive: false);
                else RemoveWorkingCopy(entry, allowedParent);
            }
            else File.Delete(entry);
        }
        Directory.Delete(full, recursive: false);
    }
}
