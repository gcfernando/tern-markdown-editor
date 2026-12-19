using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Tern.Markdown;
using Tern.Workspaces;
using Tern.Domain.Text;

namespace Tern.App.Settings;

public sealed record MathStudioPreferences(string View = "Build", bool Display = true,
    EquationAlignment Alignment = EquationAlignment.Center, string Topic = "All topics",
    int Rows = 2, int Columns = 2);

public enum ThemeChoice
{
    Midnight,
    Paper,
    System,
    Graphite,
    Harbor,
    Linen,
    Mist,
    WindowsLight,
    WindowsDark,
    OfficeWhite,
    OfficeColorful,
    OfficeDarkGray,
    Sepia,
    Nord,
}

public enum ViewMode
{
    Source,
    Split,
    Reading,
}

public enum RemoteImagePolicy { Ask, Always, Never }


/// <summary>User preferences. Every property has a safe default so a missing or partial file never breaks startup.</summary>
public sealed class AppSettings
{
    public const double MinimumUiScale = 11.0 / 12;
    public const int CurrentVersion = 2;
    public int Version { get; set; } = CurrentVersion;

    public bool KnowledgeAssistantEnabled { get; set; } = true;
    public bool KnowledgeAllowRemote { get; set; }
    public List<Tern.App.Knowledge.ReportTemplate> ReportTemplates { get; set; } = [];

    public ThemeChoice Theme { get; set; } = ThemeChoice.System;

    public TextEncodingKind DefaultEncoding { get; set; } = TextEncodingKind.Utf8;
    public bool DefaultEncodingHasBom { get; set; }
    public LineEnding DefaultLineEnding { get; set; } = LineEnding.CrLf;

    /// <summary>Only for newly created files; loaded and restored documents retain their own format.</summary>
    [JsonIgnore]
    public TextFileFormat NewFileFormat => TextFileFormat.NewFileDefault with
    {
        Encoding = TextEncodingIds.IsSupported(DefaultEncoding) ? DefaultEncoding : TextEncodingKind.Utf8,
        HasBom = DefaultEncoding is TextEncodingKind.Utf16LittleEndian or TextEncodingKind.Utf16BigEndian
            or TextEncodingKind.Utf32LittleEndian or TextEncodingKind.Utf32BigEndian
            || (DefaultEncoding == TextEncodingKind.Utf8 && DefaultEncodingHasBom),
        DominantLineEnding = DefaultLineEnding is LineEnding.Lf or LineEnding.CrLf or LineEnding.Cr ? DefaultLineEnding : LineEnding.CrLf,
    };

    public string EditorFontFamily { get; set; } = "Cascadia Code, Consolas, Menlo, monospace";

    public double EditorFontSize { get; set; } = 14;

    public double PreviewFontSize { get; set; } = 16;
    public string PreviewFontFamily { get; set; } = "Segoe UI, Noto Sans, Helvetica, Arial, sans-serif";

    public double ReadingWidth { get; set; } = 760;

    public bool PreviewFullWidth { get; set; } = true;

    public bool WordWrap { get; set; } = true;

    public bool ShowLineNumbers { get; set; } = true;

    public bool HighlightCurrentLine { get; set; } = true;
    public bool ShowSpaces { get; set; }
    public bool ShowTabs { get; set; }
    public bool ShowEndOfLine { get; set; }
    public bool ShowColumnRuler { get; set; }
    public int ColumnRulerPosition { get; set; } = 80;
    public double EditorLineHeight { get; set; } = 1.16;
    public bool AllowScrollBelowDocument { get; set; } = true;
    public bool CutCopyWholeLine { get; set; } = true;
    public bool SpellCheckEnabled { get; set; } = true;
    public bool HybridSourceEnabled { get; set; }
    public bool AutoSaveEnabled { get; set; }
    public int AutoSaveIdleSeconds { get; set; } = 30;
    public ExportPreferences ExportPreferences { get; set; } = new();

    public bool PromptForTypedCodeFence { get; set; } = true;

    [JsonInclude]
    internal MathStudioPreferences MathStudio { get; set; } = new();

    public MathStudioPreferences GetMathStudioPreferences() => MathStudio;
    public void RememberMathStudio(MathStudioPreferences preferences) => MathStudio = preferences;
    // Retain the saved value for compatibility with versions that expose this preference.
    public string DefaultCodeLanguage { get; set; } = "text";
    public int WorkspaceSearchPageSize { get; set; } = 40;
    public int LibrarySearchPageSize { get; set; } = 50;

    public int TabSize { get; set; } = 4;

    /// <summary>Whether the Tab key inserts spaces (true) or a tab character.</summary>
    public bool InsertSpacesForTab { get; set; } = true;

    public MarkdownProfile DefaultProfile { get; set; } = MarkdownProfile.Extended;

    public ViewMode DefaultViewMode { get; set; } = ViewMode.Split;

    public bool RestoreSession { get; set; } = true;
    public bool OnboardingDismissed { get; set; }
    // Installed lesson IDs only. Negative values mark completed lessons.
    [JsonInclude]
    internal Dictionary<string, int> LessonProgress { get; set; } = [];

    public int LessonStep(string id) => LessonProgress?.GetValueOrDefault(id) ?? 0;
    public void RememberLesson(string id, int step) => (LessonProgress ??= [])[id] = step;
    public bool ShowContextGuidance { get; set; } = true;

    /// <summary>Reload an unmodified document automatically when it changes on disk; modified ones always ask.</summary>
    public bool AutoReloadCleanDocuments { get; set; } = true;

    public bool EnsureFinalNewlineOnSave { get; set; }

    public bool TrimTrailingWhitespaceOnSave { get; set; }

    public bool SyncScroll { get; set; } = true;

    public bool ReduceMotion { get; set; }

    public double UiScale { get; set; } = 1.0;

    /// <summary>Control sizes and spacing. Interface and document text sizes are not affected.</summary>

    /// <summary>Also multiply the editor and preview text sizes by <see cref="UiScale"/>.</summary>
    public bool ScaleDocumentText { get; set; }

    /// <summary>Multiplier applied to editor and preview font sizes.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double DocumentTextScale => ScaleDocumentText ? Bounded(UiScale, MinimumUiScale, 2.5, 1.0) : 1.0;

    public double SidebarWidth { get; set; } = 280;

    public bool SidebarVisible { get; set; } = true;
    public bool InspectorVisible { get; set; } = true;
    public double InspectorWidth { get; set; } = 260;
    public double SourceShare { get; set; } = .5;

    /// <summary>Overrides of the default key bindings: command id to gesture text such as "Ctrl+Shift+P".</summary>
    public Dictionary<string, string> KeyBindings { get; set; } = [];

    [JsonInclude]
    internal JsonNode? ShortcutBindingMetadata { get; set; }

    public List<string> WorkspaceExclusions { get; set; } = [];
    public List<string> FavoriteCommands { get; set; } = [];
    public List<string> RecentCommands { get; set; } = [];
    public List<string> RecentEncodings { get; set; } = [];
    /// <summary>Folder names every Library scan and search index skips, at any depth. Editable in Settings.</summary>
    public List<string> SkippedFolders { get; set; } = [.. DefaultSkippedFolders];
    public static readonly IReadOnlyList<string> DefaultSkippedFolders = [".git", "node_modules", "__pycache__", "bin", "obj", ".obsidian"];
    public Dictionary<string, List<string>> SavedWorkspaceSearches { get; set; } = [];
    public bool FindMatchCase { get; set; }
    public bool FindWholeWord { get; set; }
    public bool FindUseRegex { get; set; }
    public bool TaskGroupByFile { get; set; } = true;

    public bool AllowExternalLinkOpening { get; set; } = true;

    public bool OpenLinkedNotesInNewTabs { get; set; }

    public RemoteImagePolicy RemoteImages { get; set; } = RemoteImagePolicy.Ask;
    public bool OfflineMode { get; set; }
    /// <summary>Document identity keys approved explicitly by the user; never image URLs.</summary>
    public List<string> RemoteImageTrustedFiles { get; set; } = [];

    /// <summary>Clamps values that a hand-edited file could push to unusable extremes.</summary>
    public void Normalize()
    {
        MathStudio ??= new();
        MathStudio = MathStudio with
        {
            Alignment = Enum.IsDefined(MathStudio.Alignment) ? MathStudio.Alignment : EquationAlignment.Center,
            Rows = Math.Clamp(MathStudio.Rows, 1, 10),
            Columns = Math.Clamp(MathStudio.Columns, 1, 10)
        };
        FavoriteCommands ??= [];
        RecentCommands ??= [];
        RecentEncodings ??= [];
        EditorFontSize = Bounded(EditorFontSize, 8, 48, 14);
        PreviewFontSize = Bounded(PreviewFontSize, 8, 48, 16);
        EditorLineHeight = Bounded(EditorLineHeight, 1, 2, 1.16);
        ColumnRulerPosition = Math.Clamp(ColumnRulerPosition, 40, 240);
        ReadingWidth = Bounded(ReadingWidth, 360, 1600, 760);
        DefaultCodeLanguage = FenceLanguages.SourceLanguage(DefaultCodeLanguage) ?? "text";
        WorkspaceSearchPageSize = Math.Clamp(WorkspaceSearchPageSize, 10, 100);
        LibrarySearchPageSize = Math.Clamp(LibrarySearchPageSize, 10, 100);
        TabSize = Math.Clamp(TabSize, 1, 16);
        AutoSaveIdleSeconds = Math.Clamp(AutoSaveIdleSeconds, 30, 3600);
        ExportPreferences ??= new();
        ExportPreferences.Normalize();
        UiScale = Bounded(UiScale, MinimumUiScale, 2.5, 1.0);
        SidebarWidth = Bounded(SidebarWidth, 180, 800, 280);
        InspectorWidth = Bounded(InspectorWidth, 180, 800, 260);
        SourceShare = Bounded(SourceShare, .15, .85, .5);
        if (string.IsNullOrWhiteSpace(EditorFontFamily))
        {
            EditorFontFamily = new AppSettings().EditorFontFamily;
        }
        if (string.IsNullOrWhiteSpace(PreviewFontFamily)) PreviewFontFamily = new AppSettings().PreviewFontFamily;

        KeyBindings ??= [];
        WorkspaceExclusions = WorkspaceExclusions is null ? [] : [.. WorkspaceExclusions.Where(pattern => !string.IsNullOrWhiteSpace(pattern))];
        SkippedFolders = SkippedFolders is null ? [.. DefaultSkippedFolders]
            : [.. SkippedFolders.Where(name => name is not null).Select(name => name.Trim())
                .Select(name => IgnoreRules.IsExpression(name) ? name : name.Trim('/', '\\'))
                .Where(name => name.Length > 0 && (IgnoreRules.IsExpression(name) || name.IndexOfAny(['/', '\\', '*', '?']) < 0))
                .Distinct(StringComparer.Ordinal)];
        RemoteImageTrustedFiles ??= [];
        if (!Enum.IsDefined(Theme)) Theme = ThemeChoice.System;
        if (!TextEncodingIds.IsSupported(DefaultEncoding)) DefaultEncoding = TextEncodingKind.Utf8;
        DefaultEncodingHasBom = NewFileFormat.HasBom;
        if (DefaultLineEnding is not (LineEnding.Lf or LineEnding.CrLf or LineEnding.Cr)) DefaultLineEnding = LineEnding.CrLf;
        if (!Enum.IsDefined(DefaultProfile)) DefaultProfile = MarkdownProfile.Extended;
        if (!Enum.IsDefined(DefaultViewMode)) DefaultViewMode = ViewMode.Split;
        if (!Enum.IsDefined(RemoteImages)) RemoteImages = RemoteImagePolicy.Ask;
    }

    internal bool TryGetExplicitShortcutIds(out IReadOnlyCollection<string> ids)
    {
        ids = [];
        if (ShortcutBindingMetadata is not JsonObject metadata
            || metadata[nameof(Version)] is not JsonValue version
            || !version.TryGetValue<int>(out var number) || number != 1)
            return false;
        if (!metadata.TryGetPropertyValue("ExplicitIds", out var value)) return true;
        if (value is not JsonArray entries) return false;
        var parsed = new List<string>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry is not JsonValue item || !item.TryGetValue<string>(out var id) || string.IsNullOrEmpty(id))
                return false;
            parsed.Add(id);
        }
        ids = parsed;
        return true;
    }

    internal void UpdateShortcutBindingMetadata(IReadOnlyCollection<string> ids)
    {
        if (ShortcutBindingMetadata is not null && !TryGetExplicitShortcutIds(out _)) return;
        var metadata = ShortcutBindingMetadata?.DeepClone().AsObject() ?? new JsonObject();
        metadata[nameof(Version)] = 1;
        var entries = new JsonArray();
        foreach (var id in ids.Order(StringComparer.Ordinal)) entries.Add(id);
        metadata["ExplicitIds"] = entries;
        ShortcutBindingMetadata = metadata;
    }

    internal AppSettings Snapshot()
    {
        var copy = (AppSettings)MemberwiseClone();
        copy.LessonProgress = LessonProgress?.ToDictionary() ?? [];
        copy.ReportTemplates = ReportTemplates is null ? [] : [.. ReportTemplates];
        copy.KeyBindings = KeyBindings is null ? [] : new Dictionary<string, string>(KeyBindings);
        copy.ShortcutBindingMetadata = ShortcutBindingMetadata?.DeepClone();
        copy.WorkspaceExclusions = WorkspaceExclusions is null ? [] : [.. WorkspaceExclusions];
        copy.FavoriteCommands = [.. FavoriteCommands ?? []];
        copy.RecentCommands = [.. RecentCommands ?? []];
        copy.RecentEncodings = [.. RecentEncodings ?? []];
        copy.SkippedFolders = SkippedFolders is null ? [.. DefaultSkippedFolders] : [.. SkippedFolders];
        copy.SavedWorkspaceSearches = SavedWorkspaceSearches is null ? []
            : SavedWorkspaceSearches.ToDictionary(pair => pair.Key, pair => new List<string>(pair.Value ?? []));
        copy.RemoteImageTrustedFiles = RemoteImageTrustedFiles is null ? [] : [.. RemoteImageTrustedFiles];
        copy.ExportPreferences = ExportPreferences?.Clone() ?? new ExportPreferences();
        return copy;
    }

    // Math.Clamp passes NaN straight through, so a non-finite value falls back to the default instead.
    private static double Bounded(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

/// <summary>Loads and saves <see cref="AppSettings"/> as JSON, atomically, tolerating corrupt or missing files.</summary>
public sealed partial class SettingsStore(string directory)
{
    private static readonly SemaphoreSlim SaveGate = new(1, 1);
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public string FilePath { get; } = Path.Combine(directory, "settings.json");
    private string BackupPath => FilePath + ".bak";
    private bool _saveBlocked;

    /// <summary>Load recovery or invalid-property details for the startup warning.</summary>
    public string? LastLoadProblem { get; private set; }

    public AppSettings Load()
    {
        SaveGate.Wait();
        try
        {
            LastLoadProblem = null;
            _initialGeometries = null;
            _saveBlocked = false;
            try
            {
                var settings = Deserialize(ReadWithRetry(FilePath), out var invalid, out _initialGeometries);
                if (invalid.Count > 0)
                    LastLoadProblem = $"Unrecognized settings values were reset to defaults: {string.Join(", ", invalid)}. Other preferences and shortcuts were kept.";
                return settings;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return LoadBackupOrDefaults(null);
            }
            catch (JsonException ex)
            {
                var problem = "The settings file is invalid: " + ex.Message;
                try
                {
                    var preserved = $"{FilePath}.{DateTime.UtcNow:yyyyMMdd-HHmmssfff}.{Guid.NewGuid():N}.corrupt";
                    File.Move(FilePath, preserved);
                    problem += $" Its original bytes are preserved at '{preserved}'.";
                }
                catch (Exception preserveError) when (preserveError is IOException or UnauthorizedAccessException)
                {
                    _saveBlocked = true;
                    problem += " The original could not be preserved; automatic settings saves are blocked: " + preserveError.Message;
                }
                return LoadBackupOrDefaults(problem);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _saveBlocked = true;
                return LoadBackupOrDefaults("Settings could not be read after retry. The original was not renamed; automatic settings saves are blocked until a successful reload. " + ex.Message);
            }
        }
        finally { SaveGate.Release(); }
    }

    private AppSettings LoadBackupOrDefaults(string? problem)
    {
        try
        {
            var bytes = ReadWithRetry(BackupPath);
            var settings = Deserialize(bytes, out var invalid, out _initialGeometries);
            LastLoadProblem = "Settings were restored from backup. " + (problem ?? "The primary settings file was missing.");
            if (invalid.Count > 0)
                LastLoadProblem += $" Unrecognized backup values were defaulted: {string.Join(", ", invalid)}.";
            if (!_saveBlocked)
            {
                try { AtomicFile.WriteAllBytes(FilePath, bytes); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _saveBlocked = true;
                    LastLoadProblem += " The restored preferences are in use, but the primary file could not be repaired: " + ex.Message;
                }
            }
            return settings;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            if (problem is not null) LastLoadProblem = "Settings were restored to defaults. " + problem + " No backup was available.";
            return new AppSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _saveBlocked = true;
            LastLoadProblem = "Settings were restored to defaults. " + problem + " The backup could not be read; automatic settings saves are blocked: " + ex.Message;
            return new AppSettings();
        }
    }

    /// <summary>Blocking save kept for startup/tooling and test seeding; the running application persists through <see cref="SaveAsync"/>.</summary>
    public void Save(AppSettings settings)
    {
        SaveGate.Wait();
        try
        {
            if (_saveBlocked)
                throw new IOException("Automatic settings saves are blocked because the original preferences could not be read or preserved. Reload settings or restart Tern after resolving the reported problem.");
            Migrate(settings);
            settings.Normalize();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(settings, Options);
            if (File.Exists(FilePath))
            {
                var previous = ReadWithRetry(FilePath);
                try { bytes = PreserveGeometries(previous, bytes); }
                catch (JsonException ex) { throw new IOException("The existing settings file is invalid. Reload settings before replacing it so its original bytes can be preserved.", ex); }
                AtomicFile.WriteAllBytes(BackupPath, previous);
            }
            else if (!File.Exists(BackupPath))
                AtomicFile.WriteAllBytes(BackupPath, bytes);
            AtomicFile.WriteAllBytes(FilePath, bytes);
        }
        finally { SaveGate.Release(); }
    }

    /// <summary>
    /// Captures the supplied settings before returning and persists that snapshot off the caller's thread.
    /// Cancellation is observed before the atomic backup and primary-file commit begins.
    /// </summary>
    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var snapshot = settings.Snapshot();
        return Task.Run(() => SaveSnapshotAsync(snapshot, cancellationToken), cancellationToken);
    }

    private async Task SaveSnapshotAsync(AppSettings snapshot, CancellationToken cancellationToken)
    {
        await SaveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_saveBlocked)
                throw new IOException("Automatic settings saves are blocked because the original preferences could not be read or preserved. Reload settings or restart Tern after resolving the reported problem.");
            Migrate(snapshot);
            snapshot.Normalize();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, Options);
            byte[]? previous = null;
            var createBackup = false;
            if (File.Exists(FilePath))
            {
                previous = await ReadWithRetryAsync(FilePath, cancellationToken).ConfigureAwait(false);
                try { bytes = PreserveGeometries(previous, bytes); }
                catch (JsonException ex) { throw new IOException("The existing settings file is invalid. Reload settings before replacing it so its original bytes can be preserved.", ex); }
            }
            else createBackup = !File.Exists(BackupPath);

            cancellationToken.ThrowIfCancellationRequested();
            if (previous is not null) await AtomicFile.WriteAllBytesAsync(BackupPath, previous, cancellationToken).ConfigureAwait(false);
            else if (createBackup) await AtomicFile.WriteAllBytesAsync(BackupPath, bytes, cancellationToken).ConfigureAwait(false);
            await AtomicFile.WriteAllBytesAsync(FilePath, bytes, cancellationToken).ConfigureAwait(false);
        }
        finally { SaveGate.Release(); }
    }

    private static byte[] ReadWithRetry(string path)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { return File.ReadAllBytes(path); }
            catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException
                && elapsed.Elapsed < TimeSpan.FromSeconds(3))
            { Thread.Sleep(100); }
        }
    }

    private static async Task<byte[]> ReadWithRetryAsync(string path, CancellationToken cancellationToken)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { return await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false); }
            catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException
                && elapsed.Elapsed < TimeSpan.FromSeconds(3))
            { await Task.Delay(100, cancellationToken).ConfigureAwait(false); }
        }
    }

    private static JsonObject ParseRoot(byte[] bytes)
    {
        var payload = bytes.AsSpan();
        if (payload.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) payload = payload[3..];
        return JsonNode.Parse(payload, documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) as JsonObject ?? throw new JsonException("Settings must be a JSON object.");
    }

    private static AppSettings Deserialize(byte[] bytes, out List<string> invalid, out JsonObject? geometries)
    {
        var root = ParseRoot(bytes);
        geometries = root[GeometryKey] as JsonObject;
        root.Remove(GeometryKey);
        invalid = [];
        ValidateEnum<ThemeChoice>(root, nameof(AppSettings.Theme), invalid);
        ValidateEnum<LineEnding>(root, nameof(AppSettings.DefaultLineEnding), invalid);
        if (root.TryGetPropertyValue(nameof(AppSettings.DefaultLineEnding), out var ending)
            && Enum.TryParse<LineEnding>(ending?.ToString(), true, out var parsedEnding) && parsedEnding == LineEnding.None)
        { root.Remove(nameof(AppSettings.DefaultLineEnding)); invalid.Add(nameof(AppSettings.DefaultLineEnding)); }
        if (root.TryGetPropertyValue(nameof(AppSettings.DefaultEncoding), out var encoding))
        {
            var text = encoding?.ToString();
            if (!Enum.TryParse<TextEncodingKind>(text, true, out var parsed) || !TextEncodingIds.IsSupported(parsed))
            { root.Remove(nameof(AppSettings.DefaultEncoding)); invalid.Add(nameof(AppSettings.DefaultEncoding)); }
        }
        ValidateEnum<MarkdownProfile>(root, nameof(AppSettings.DefaultProfile), invalid);
        ValidateEnum<ViewMode>(root, nameof(AppSettings.DefaultViewMode), invalid);
        ValidateEnum<RemoteImagePolicy>(root, nameof(AppSettings.RemoteImages), invalid);
        if (root.TryGetPropertyValue(nameof(AppSettings.LessonProgress), out var progress)
            && (progress is not JsonObject entries || entries.Any(pair => pair.Value is not JsonValue value ||
                !value.TryGetValue<int>(out var step) || step < -1)))
        {
            root.Remove(nameof(AppSettings.LessonProgress));
            invalid.Add(nameof(AppSettings.LessonProgress));
        }
        if (!root.ContainsKey(nameof(AppSettings.Version))) root[nameof(AppSettings.Version)] = 1;
        var settings = root.Deserialize<AppSettings>(Options) ?? throw new JsonException("Settings are empty.");
        Migrate(settings);
        settings.Normalize();
        return settings;
    }

    private static void ValidateEnum<T>(JsonObject root, string property, List<string> invalid) where T : struct, Enum
    {
        if (!root.TryGetPropertyValue(property, out var node)) return;
        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var text) && Enum.TryParse<T>(text, true, out var parsed) && Enum.IsDefined(parsed)) return;
            if (value.TryGetValue<int>(out var number) && Enum.IsDefined(typeof(T), number)) return;
        }
        root.Remove(property);
        invalid.Add(property);
    }

    private static void Migrate(AppSettings settings)
    {
        switch (settings.Version)
        {
            case 0:
            case 1:
                settings.KeyBindings ??= [];
                settings.WorkspaceExclusions ??= [];
                settings.SkippedFolders ??= [.. AppSettings.DefaultSkippedFolders];
                settings.RemoteImageTrustedFiles ??= [];
                settings.Version = AppSettings.CurrentVersion;
                break;
            case < 0:
                throw new JsonException("The settings version cannot be negative.");
        }
    }
}
