using Tern.App.Documents;
using Tern.App.Settings;
using Tern.App.Shell;
using Tern.Desktop.Services;
using Tern.Desktop.ViewModels;
using Tern.Desktop.Views;
using Tern.Domain.Merging;
using Tern.Workspaces;

namespace Tern.Desktop.Tests;

/// <summary>Answers the prompts a test expects; file operations stay real.</summary>
internal sealed class ScriptedDialogs : IShellDialogs
{
    public DuplicateOpenChoice DuplicateChoice { get; set; } = DuplicateOpenChoice.Cancel;
    public int DuplicatePrompts { get; private set; }
    public string? SavePath { get; set; }
    public bool Overwrite { get; set; }
    public bool ConfirmReload { get; set; }
    public int ReloadPrompts { get; private set; }
    public Task<bool> ConfirmReloadDiscardingEditsAsync(DocumentTab tab)
    { ReloadPrompts++; return Task.FromResult(ConfirmReload); }
    public bool ConfirmDelete { get; set; }
    public Func<string, int, Task<bool>>? DeleteResponse { get; set; }
    public int DeletePrompts { get; private set; }
    public Task<bool> ConfirmDeleteAsync(string path, int unsavedCount)
    { DeletePrompts++; return DeleteResponse?.Invoke(path, unsavedCount) ?? Task.FromResult(ConfirmDelete); }
    public bool ConfirmPromote { get; set; } = true;
    public List<string> PromotePrompts { get; } = [];
    public Task<bool> ConfirmPromoteFolderAsync(string folderPath)
    { PromotePrompts.Add(folderPath); return Task.FromResult(ConfirmPromote); }
    public Task<DuplicateOpenChoice> AskDuplicateOpenAsync(string documentName)
    { DuplicatePrompts++; return Task.FromResult(DuplicateChoice); }
    public SaveChoice SaveChoice { get; set; } = SaveChoice.Cancel;
    public Func<Task<SaveChoice>>? SaveResponse { get; set; }

    public int SavePrompts { get; private set; }

    public Task<SaveChoice> AskSaveChangesAsync(string documentName)
    {
        SavePrompts++;
        return SaveResponse?.Invoke() ?? Task.FromResult(SaveChoice);
    }

    public Task<ConflictChoice> AskConflictAsync(DocumentTab tab) => Task.FromResult(ConflictChoice.Cancel);

    public Task<MissingFileChoice> AskFileMissingAsync(DocumentTab tab) => Task.FromResult(MissingFileChoice.KeepEditing);

    public Task<string?> ResolveMergeAsync(DocumentTab tab, MergeResult merge) => Task.FromResult<string?>(null);

    public Task<IReadOnlyList<string>> PickFilesToOpenAsync() => Task.FromResult<IReadOnlyList<string>>([]);

    public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);

    public Task<string?> PickSavePathAsync(string suggestedName, string? initialDirectory) => Task.FromResult(SavePath);

    public Task<bool> ConfirmOverwriteAsync(string path) => Task.FromResult(Overwrite);

    public bool AllowExternal { get; set; }
    public List<Uri> ExternalAsked { get; } = [];
    public Task<bool> ConfirmOpenExternalAsync(Uri uri)
    {
        ExternalAsked.Add(uri);
        return Task.FromResult(AllowExternal);
    }

    public void ShowMessage(string title, string message)
    {
    }
}

internal sealed class NullLauncher : IExternalLauncher
{
    public List<Uri> Opened { get; } = [];
    public List<string> Revealed { get; } = [];
    public void OpenUri(Uri uri)
    {
        Opened.Add(uri);
    }

    public void RevealInFileManager(string path)
    {
        Revealed.Add(path);
    }
}

/// <summary>A real shell over a throw-away app-data folder and workspace, shown in a real (headless) window.</summary>
internal sealed class DesktopFixture : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tern-desktop-tests", Guid.NewGuid().ToString("N"));

    public DesktopFixture(Func<string, Tern.Desktop.Services.AIWorkspaceService>? createAI = null, RemoteImageLoader? remoteImages = null)
    {
        Docs = Path.Combine(_root, "docs");
        Directory.CreateDirectory(Docs);
        Dialogs = new ScriptedDialogs();
        Launcher = new NullLauncher();
        Shell = new ShellViewModel(AppPaths.Under(Path.Combine(_root, "appdata")), Dialogs, Launcher);
        // Most workflow fixtures must not depend on host dictionaries or asynchronous native spelling.
        // Spelling-specific cases enable it explicitly and the native provider has its own check.
        Shell.Settings.SpellCheckEnabled = false;
        Window = new MainWindow(Shell, remoteImages: remoteImages, aiWorkspace: createAI?.Invoke(Shell.Paths.SettingsDirectory), launcher: Launcher)
        {
            TableDimensionsPicker = () => Task.FromResult<TableDimensions?>(new(3, 3)),
            LinkInputPicker = label => Task.FromResult<LinkInput?>(new(label.Length == 0 ? "link text" : label, "https://example.com")),
            ImageImportChoicePicker = _ => Task.FromResult(ImageImportChoice.Link),
        };
        Window.Width = 1440;
        Window.Height = 900;
        Window.Show();
    }

    internal static Tern.Desktop.Services.AIWorkspaceService WithLocalWriter(string directory)
    {
        new Tern.Desktop.Services.AIProfileStore(directory).Save([
            new(Guid.NewGuid().ToString("N"), "Local writer", "ollama-chat", "http://localhost:11434/api/chat", "test-model")
        ]);
        return new Tern.Desktop.Services.AIWorkspaceService(directory, new EmptyCredentialStore(),
            createClient: () => throw new InvalidOperationException("Opening Write with AI should not send a request."));
    }

    private sealed class EmptyCredentialStore : Tern.Desktop.Services.IAICredentialStore
    {
        public string? Read(string id) => null;
        public void Save(string id, string secret) { }
        public void Remove(string id) { }
    }

    public string Docs { get; }

    public string AppData => Path.Combine(_root, "appdata");

    public ScriptedDialogs Dialogs { get; }

    public NullLauncher Launcher { get; }

    public ShellViewModel Shell { get; }

    public MainWindow Window { get; }

    public async Task<string> WriteAsync(string name, string text)
    {
        var path = Path.Combine(Docs, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, text);
        return path;
    }

    public async Task<SideRow> WaitForReferenceAsync(string path)
    {
        for (var attempt = 0; attempt < 300; attempt++)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Window.UpdateLayout();
            var row = Window.SideList.Items.OfType<SideRow>().FirstOrDefault(item =>
                item.Path is { } candidate && !item.IsOnline && WorkspacePaths.PathsEqual(candidate, path));
            if (row?.ReferenceHint is { IsChecking: false, Invalidated: false, Result: not null }) return row;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        throw new TimeoutException("The recent reference availability check did not settle: " + path);
    }

    public async Task<AppSettings> WaitForSettingsAsync(Func<AppSettings, bool> condition)
    {
        var store = new SettingsStore(Shell.Paths.SettingsDirectory);
        for (var attempt = 0; attempt < 500; attempt++)
        {
            if (File.Exists(store.FilePath))
            {
                var saved = store.Load();
                if (condition(saved)) return saved;
            }
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        throw new TimeoutException("The expected settings were not persisted: " + store.FilePath);
    }

    public void Dispose()
    {
        Dialogs.SaveChoice = SaveChoice.Discard;
        Window.Close();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var closeDeadline = System.Diagnostics.Stopwatch.StartNew();
        while (Window.IsVisible && closeDeadline.Elapsed < TimeSpan.FromSeconds(2))
        {
            Thread.Sleep(5);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }
        Shell.Dispose();
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }
}
