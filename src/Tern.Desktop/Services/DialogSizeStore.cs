using System.Text.Json;
using System.Text.Json.Nodes;
using Tern.Workspaces;

namespace Tern.Desktop.Services;

internal enum DialogSizeFamily
{
    Settings, Shortcuts, Help, History, Comparison, Merge, Export, Print, AIReview, Explore,
        AIConnections, MCPServers, ConnectMcp, Copilot,
        About, AddDestination, CreateItem, GitVersion, InsertImage, InsertLink, InsertTable, ItemName, EditTags,
        MoveTo, OpenUrl, Prompt, RecoveryReview, RenameLinks, SaveFragments, WorkspaceReplace, StarterTemplates,
        WriteWithAI,
}

    /// <summary>A window's last normal bounds. Position and maximized state are optional so older files still load.</summary>
    internal readonly record struct DialogSize(double Width, double Height, int? X = null, int? Y = null, bool Maximized = false)
{
    public bool IsValid => double.IsFinite(Width) && double.IsFinite(Height)
        && Width is >= 100 and <= 16384 && Height is >= 100 and <= 16384;
}

/// <summary>Persists only named window-family sizes, independently of transactional settings edits.</summary>
internal sealed class DialogSizeStore
{
    private static readonly System.Text.Json.JsonSerializerOptions IndentedReportJson = new() { WriteIndented = true };

    private sealed record ReadResult(JsonObject? Root, string? Problem);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly Task<ReadResult> _initial;
    private ReadResult? _cached;

    public DialogSizeStore(string directory)
    {
        FilePath = Path.Combine(directory, "window-sizes.json");
        _initial = Task.Run(Read);
    }

    internal string FilePath { get; }

    public async Task<(DialogSize? Size, string? Problem)> GetAsync(DialogSizeFamily family)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var read = _cached ??= await _initial.ConfigureAwait(false);
            if (read.Root?["Families"] is not JsonObject families
                || families[family.ToString()] is not JsonObject size
                || size["Width"] is not JsonValue width || !width.TryGetValue<double>(out var w)
                || size["Height"] is not JsonValue height || !height.TryGetValue<double>(out var h))
                return (null, read.Problem);
            int? x = size["X"] is JsonValue xv && xv.TryGetValue<int>(out var xi) ? xi : null;
            int? y = size["Y"] is JsonValue yv && yv.TryGetValue<int>(out var yi) ? yi : null;
            if (x is null || y is null) x = y = null;
            var maximized = size["Maximized"] is JsonValue mv && mv.TryGetValue<bool>(out var mb) && mb;
            var result = new DialogSize(w, h, x, y, maximized);
            return (result.IsValid ? result : null, read.Problem);
        }
        finally { Gate.Release(); }
    }

    public async Task SaveAsync(DialogSizeFamily family, DialogSize size)
    {
        if (!Enum.IsDefined(family) || !size.IsValid)
            throw new ArgumentOutOfRangeException(nameof(size), "The window size is not valid.");
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Read again before each write so another Tern window's saved families
            // and unknown fields are retained instead of replacing a stale snapshot.
            var read = await Task.Run(Read).ConfigureAwait(false);
            if (read.Root is null)
                throw new IOException(read.Problem ?? "The window-size preferences could not be read.");
            var root = read.Root;
            var families = (JsonObject)root["Families"]!;
            var key = family.ToString();
            if (families[key] is not JsonObject entry)
                families[key] = entry = new JsonObject();
            entry["Width"] = size.Width;
            entry["Height"] = size.Height;
            if (size.X is { } px && size.Y is { } py) { entry["X"] = px; entry["Y"] = py; }
            else { entry.Remove("X"); entry.Remove("Y"); }
            entry["Maximized"] = size.Maximized;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(root, IndentedReportJson);
            await Task.Run(() => AtomicFile.WriteAllBytes(FilePath, bytes)).ConfigureAwait(false);
            _cached = new ReadResult(root, null);
        }
        finally { Gate.Release(); }
    }

    public async Task ResetAsync()
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var read = await Task.Run(Read).ConfigureAwait(false);
            if (read.Root is null)
                throw new IOException(read.Problem ?? "The window-size preferences could not be read.");
            var root = read.Root;
            var families = (JsonObject)root["Families"]!;
            var changed = false;
            foreach (var family in Enum.GetValues<DialogSizeFamily>())
            {
                if (families[family.ToString()] is not JsonObject entry) continue;
                changed |= entry.Remove("Width");
                changed |= entry.Remove("Height");
                changed |= entry.Remove("X");
                changed |= entry.Remove("Y");
                changed |= entry.Remove("Maximized");
            }
            if (changed)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(root, IndentedReportJson);
                await Task.Run(() => AtomicFile.WriteAllBytes(FilePath, bytes)).ConfigureAwait(false);
            }
            _cached = new ReadResult(root, null);
        }
        finally { Gate.Release(); }
    }

    private ReadResult Read()
    {
        try
        {
            var bytes = File.ReadAllBytes(FilePath);
            var root = JsonNode.Parse(bytes) as JsonObject;
            if (root is null || root["Version"] is not JsonValue version
                || !version.TryGetValue<int>(out var number) || number != 1
                || root["Families"] is not JsonObject)
                return new(null, $"Window-size preferences at '{FilePath}' have an unsupported or invalid format. The original was kept; repair or rename it before saving sizes.");
            return new(root, null);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(new JsonObject { ["Version"] = 1, ["Families"] = new JsonObject() }, null);
        }
        catch (JsonException ex)
        {
            return new(null, $"Window-size preferences at '{FilePath}' are invalid. The original was kept; repair or rename it before saving sizes. {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new(null, $"Window-size preferences at '{FilePath}' could not be read. The original was kept. {ex.Message}");
        }
    }
}
