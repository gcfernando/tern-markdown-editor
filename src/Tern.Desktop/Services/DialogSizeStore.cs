using System.Text.Json;
using System.Text.Json.Nodes;
using Tern.App.Settings;
using Tern.Workspaces;

namespace Tern.Desktop.Services;

internal enum DialogSizeFamily
{
    Settings, Shortcuts, Help, History, Comparison, Merge, Export, Print, AIReview, Explore,
    AIConnections, MCPServers, ConnectMcp, Copilot, About, AddDestination, CreateItem, GitVersion,
    InsertImage, InsertLink, InsertTable, ItemName, EditTags, MoveTo, OpenUrl, Prompt, RecoveryReview,
    RenameLinks, SaveFragments, WorkspaceReplace, StarterTemplates, WriteWithAI,
    MainWindow, GitHistory, KnowledgeAssistant, RelatedDocuments, RetainedTasks, ReportPreview,
    CodeLanguage, RecentFiles, ReportTemplates, NewReportTemplate, EditReportTemplate, Reset,
    DiagramInspector, ImageInspector, CreateFolder, CreateWorkspace, RenameFolder, RenameDocument,
    NewFileName, NewFolderName, Confirmation, DestructiveConfirmation, MathStudio
}

internal readonly record struct DialogSize(double Width, double Height, int? X = null, int? Y = null, bool Maximized = false)
{
    public bool IsValid => double.IsFinite(Width) && double.IsFinite(Height)
        && Width is >= 100 and <= 16384 && Height is >= 100 and <= 16384;

    public WindowLayoutHint Layout => new(X, Y, Width, Height, Maximized, null, true);
}

internal sealed class DialogSizeStore
{
    private readonly SettingsStore.WindowPreferences _preferences;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly Task<(JsonObject? Entries, string? Problem)> _initial;
    private JsonObject? _saved;

    internal string FilePath => _preferences.FilePath;
    internal string LegacyFilePath => Path.Combine(Path.GetDirectoryName(FilePath)!, "window-sizes.json");
    internal WindowLayoutHint? InitialLayout { get; }

    internal DialogSizeStore(string directory) : this(new SettingsStore.WindowPreferences(new SettingsStore(directory)), null) { }

    internal DialogSizeStore(SettingsStore.WindowPreferences preferences, WindowLayoutHint? legacy)
    {
        _preferences = preferences;
        var initial = preferences.Initial;
        InitialLayout = initial is null ? legacy : Read(initial, DialogSizeFamily.MainWindow)?.Layout;
        _initial = InitializeAsync(initial, legacy);
    }

    private async Task<(JsonObject?, string?)> InitializeAsync(JsonObject? initial, WindowLayoutHint? legacy)
    {
        try
        {
            var entries = initial ?? await _preferences.ReadAsync().ConfigureAwait(false);
            if (entries is not null) return (entries, null);
            var imported = await Task.Run(() => ImportLegacy(legacy)).ConfigureAwait(false);
            if (imported.Count == 0) return (imported, null);
            return (await _preferences.UpdateAsync(current => current ?? imported).ConfigureAwait(false), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or JsonException)
        {
            return (null, "Could not load window preferences. " + ex.Message);
        }
    }

    private JsonObject ImportLegacy(WindowLayoutHint? layout)
    {
        var entries = new JsonObject();
        try
        {
            var root = JsonNode.Parse(File.ReadAllBytes(LegacyFilePath));
            if (root is not JsonObject obj || obj["Version"] is not JsonValue version ||
                !version.TryGetValue<int>(out var number) || number != 1 || obj["Families"] is not JsonObject families)
                throw new IOException("Unsupported window-sizes.json format. The original was kept.");
            entries = (JsonObject)families.DeepClone();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }

        // Copy previously shared values once. Subsequent edits are independent.
        Copy(DialogSizeFamily.AIConnections, DialogSizeFamily.Copilot);
        Copy(DialogSizeFamily.Explore, DialogSizeFamily.KnowledgeAssistant);
        Copy(DialogSizeFamily.Comparison, DialogSizeFamily.GitVersion);
        Copy(DialogSizeFamily.History, DialogSizeFamily.GitHistory);
        Copy(DialogSizeFamily.AIReview, DialogSizeFamily.RelatedDocuments);
        Copy(DialogSizeFamily.CreateItem, DialogSizeFamily.CreateFolder);
        Copy(DialogSizeFamily.CreateItem, DialogSizeFamily.CreateWorkspace);
        Copy(DialogSizeFamily.ItemName, DialogSizeFamily.RenameDocument);
        Copy(DialogSizeFamily.ItemName, DialogSizeFamily.RenameFolder);
        Copy(DialogSizeFamily.ItemName, DialogSizeFamily.NewFileName);
        Copy(DialogSizeFamily.ItemName, DialogSizeFamily.NewFolderName);
        if (layout is { Width: double w, Height: double h })
        {
            var size = new DialogSize(w, h, Coordinate(layout.Left), Coordinate(layout.Top), layout.Maximized);
            if (size.IsValid) Write(entries, DialogSizeFamily.MainWindow, size);
        }
        return entries;

        static int? Coordinate(double? value) => value is >= int.MinValue and <= int.MaxValue ? (int)value.Value : null;
        void Copy(DialogSizeFamily from, DialogSizeFamily to)
        {
            if (Read(entries, to) is null && Read(entries, from) is { } size) Write(entries, to, size);
        }
    }

    private static DialogSize? Read(JsonObject? entries, DialogSizeFamily family)
    {
        if (entries?[family.ToString()] is not JsonObject size
            || size["Width"] is not JsonValue width || !width.TryGetValue<double>(out var w)
            || size["Height"] is not JsonValue height || !height.TryGetValue<double>(out var h))
            return null;
        int? x = size["X"] is JsonValue xv && xv.TryGetValue<int>(out var xi) ? xi : null;
        int? y = size["Y"] is JsonValue yv && yv.TryGetValue<int>(out var yi) ? yi : null;
        if (x is null || y is null) x = y = null;
        var maximized = size["Maximized"] is JsonValue mv && mv.TryGetValue<bool>(out var mb) && mb;
        var result = new DialogSize(w, h, x, y, maximized);
        return result.IsValid ? result : null;
    }

    public async Task<(DialogSize? Size, string? Problem)> GetAsync(DialogSizeFamily family)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var initial = await _initial.ConfigureAwait(false);
            return (Read(_saved ?? initial.Entries, family), _saved is null ? initial.Problem : null);
        }
        finally { Gate.Release(); }
    }

    private static void Write(JsonObject entries, DialogSizeFamily family, DialogSize size)
    {
        var key = family.ToString();
        if (entries[key] is not JsonObject entry) entries[key] = entry = new JsonObject();
        entry["Width"] = size.Width;
        entry["Height"] = size.Height;
        if (size.X is { } px && size.Y is { } py) { entry["X"] = px; entry["Y"] = py; }
        else { entry.Remove("X"); entry.Remove("Y"); }
        entry["Maximized"] = size.Maximized;
    }

    public Task SaveAsync(DialogSizeFamily family, DialogSize size)
    {
        if (!Enum.IsDefined(family) || !size.IsValid)
            throw new ArgumentOutOfRangeException(nameof(size), "The window size is not valid.");
        return UpdateAsync(entries => Write(entries, family, size));
    }

    public Task ResetAsync() => UpdateAsync(entries =>
    {
        // Keep the section, even when empty, so old files cannot resurrect cleared layouts.
        foreach (var family in Enum.GetValues<DialogSizeFamily>())
        {
            if (entries[family.ToString()] is not JsonObject entry) continue;
            entry.Remove("Width");
            entry.Remove("Height");
            entry.Remove("X");
            entry.Remove("Y");
            entry.Remove("Maximized");
            if (entry.Count == 0) entries.Remove(family.ToString());
        }
    });

    private async Task UpdateAsync(Action<JsonObject> update)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _initial.ConfigureAwait(false);
            _saved = await _preferences.UpdateAsync(current =>
            {
                var entries = current ?? new JsonObject();
                update(entries);
                return entries;
            }).ConfigureAwait(false);
        }
        finally { Gate.Release(); }
    }
}
