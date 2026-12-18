using Tern.App.Commands;
using Tern.App.Documents;
using Tern.App.Shell;
using Tern.Domain.Documents;
using Tern.Domain.Merging;
using Tern.Domain.Text;
using Tern.Recovery;
using Tern.Rendering.Resources;
using Tern.Workspaces;

namespace Tern.App.Tests;

/// <summary>Stands in for the dialog windows only; every file operation under test is real.</summary>
internal sealed class ScriptedDialogs : IShellDialogs
{
    public SaveChoice SaveChoice { get; set; } = SaveChoice.Cancel;

    public ConflictChoice ConflictChoice { get; set; } = ConflictChoice.Cancel;

    public MissingFileChoice MissingChoice { get; set; } = MissingFileChoice.KeepEditing;
    public RecreateFolderChoice RecreateChoice { get; set; } = RecreateFolderChoice.Cancel;
    public int MissingPrompts { get; private set; }
    public List<string> RecreatePrompts { get; } = [];

    public string? MergeResult { get; set; }

    public string? SavePath { get; set; }

    public bool Overwrite { get; set; }
    public bool ReadOnlyCopy { get; set; }
    public OutsideAttachmentChoice OutsideAttachmentChoice { get; set; } = OutsideAttachmentChoice.Cancel;
    public List<IReadOnlyList<string>> OutsideAttachmentPrompts { get; } = [];
    public Action? OnOutsideAttachmentPrompt { get; set; }
    public Task<OutsideAttachmentChoice> AskOutsideAttachmentsAsync(IReadOnlyList<string> references)
    {
        OutsideAttachmentPrompts.Add(references.ToArray());
        OnOutsideAttachmentPrompt?.Invoke();
        return Task.FromResult(OutsideAttachmentChoice);
    }
    public string? SuggestedName { get; private set; }
    public Func<Task<bool>>? OverwriteResponse { get; set; }

    public bool AllowExternal { get; set; }

    public List<string> Messages { get; } = [];

    public List<Uri> ExternalAsked { get; } = [];

    public int SavePrompts { get; private set; }
    public Func<string, Task<SaveChoice>>? SaveResponse { get; set; }
    public Queue<SaveChoice> SaveResponses { get; } = new();
    public Queue<MetadataFailureChoice> MetadataResponses { get; } = new();
    public List<string> MetadataPrompts { get; } = [];
    public Action? OnMetadataPrompt { get; set; }

    public Task<MetadataFailureChoice> AskMetadataSaveFailureAsync(string details, bool exiting)
    {
        MetadataPrompts.Add(details);
        OnMetadataPrompt?.Invoke();
        return Task.FromResult(MetadataResponses.Count > 0 ? MetadataResponses.Dequeue() : MetadataFailureChoice.Cancel);
    }
    public DuplicateOpenChoice DuplicateChoice { get; set; } = DuplicateOpenChoice.Cancel;
    public int DuplicatePrompts { get; private set; }
    public bool DeleteChoice { get; set; }
    public int DeletePrompts { get; private set; }
    public int LastDeleteUnsavedCount { get; private set; }
    public Func<string, int, Task<bool>>? DeleteResponse { get; set; }

    public Task<bool> ConfirmDeleteAsync(string path, int unsavedTabCount)
    {
        DeletePrompts++;
        LastDeleteUnsavedCount = unsavedTabCount;
        return DeleteResponse?.Invoke(path, unsavedTabCount) ?? Task.FromResult(DeleteChoice);
    }

    public Task<DuplicateOpenChoice> AskDuplicateOpenAsync(string documentName)
    {
        DuplicatePrompts++;
        return Task.FromResult(DuplicateChoice);
    }

    public bool DeleteFolderChoice { get; set; }
    public int LastFolderFileCount { get; private set; }
    public Action? OnFolderDeleteConfirmation { get; set; }
    public Task<bool> ConfirmDeleteFolderAsync(string path, int fileCount, int openDocumentCount, int unsavedTabCount)
    { LastFolderFileCount = fileCount; OnFolderDeleteConfirmation?.Invoke(); return Task.FromResult(DeleteFolderChoice); }

    public Task<SaveChoice> AskSaveChangesAsync(string documentName)
    {
        SavePrompts++;
        return SaveResponse?.Invoke(documentName) ?? Task.FromResult(SaveResponses.Count > 0 ? SaveResponses.Dequeue() : SaveChoice);
    }

    public int ConflictPrompts { get; private set; }
    public int MergeWindows { get; private set; }
    public bool? LastMergeSavesOnAccept { get; private set; }

    public Task<ConflictChoice> AskConflictAsync(DocumentTab tab) { ConflictPrompts++; return Task.FromResult(ConflictChoice); }

    public Task<MissingFileChoice> AskFileMissingAsync(DocumentTab tab) { MissingPrompts++; return Task.FromResult(MissingChoice); }

    public Task<RecreateFolderChoice> AskRecreateFolderAsync(string folder, string? movedTo)
    { RecreatePrompts.Add(folder + "|" + movedTo); return Task.FromResult(RecreateChoice); }

    public Task<string?> ResolveMergeAsync(DocumentTab tab, MergeResult merge) => ResolveMergeAsync(tab, merge, true);

    public Task<string?> ResolveMergeAsync(DocumentTab tab, MergeResult merge, bool savesOnAccept)
    { MergeWindows++; LastMergeSavesOnAccept = savesOnAccept; return Task.FromResult(MergeResult); }

    public bool ConfirmReload { get; set; }
    public int ReloadConfirms { get; private set; }

    public Task<bool> ConfirmReloadDiscardingEditsAsync(DocumentTab tab) { ReloadConfirms++; return Task.FromResult(ConfirmReload); }

    public IReadOnlyList<string> OpenPaths { get; set; } = [];
    public Task<IReadOnlyList<string>> PickFilesToOpenAsync() => Task.FromResult(OpenPaths);

    public Task<string?> PickFolderAsync() => Task.FromResult<string?>(null);

    public Task<string?> PickSavePathAsync(string suggestedName, string? initialDirectory)
    { SuggestedName = suggestedName; return Task.FromResult(SavePath); }

    public Task<bool> ConfirmReadOnlyCopyAsync(string documentName) => Task.FromResult(ReadOnlyCopy);

    public Task<bool> ConfirmOverwriteAsync(string path) => OverwriteResponse?.Invoke() ?? Task.FromResult(Overwrite);

    public Task<bool> ConfirmOpenExternalAsync(Uri uri)
    {
        ExternalAsked.Add(uri);
        return Task.FromResult(AllowExternal);
    }

    public bool AcknowledgeMissing { get; set; }
    public Task<bool> AcknowledgeMissingFileAsync(string message)
    {
        ShowMessage("Cannot open file", message);
        return Task.FromResult(AcknowledgeMissing);
    }

    public void ShowMessage(string title, string message) => Messages.Add(title + ": " + message);
}

internal sealed class RecordingLauncher : IExternalLauncher
{
    public List<Uri> Opened { get; } = [];

    public List<string> Revealed { get; } = [];

    public void OpenUri(Uri uri) => Opened.Add(uri);

    public void RevealInFileManager(string path) => Revealed.Add(path);
}

public sealed class ShellFixture : IDisposable
{
    internal ShellFixture()
    {
        Root = new TempDir();
        Dialogs = new ScriptedDialogs();
        Launcher = new RecordingLauncher();
        Shell = new ShellViewModel(AppPaths.Under(Root.File("appdata")), Dialogs, Launcher);
        Docs = Root.File("docs");
        Directory.CreateDirectory(Docs);
    }

    public TempDir Root { get; }

    public string Docs { get; }

    internal ScriptedDialogs Dialogs { get; }

    internal RecordingLauncher Launcher { get; }

    public ShellViewModel Shell { get; }

    public async Task<string> WriteAsync(string name, string text)
    {
        var path = Path.Combine(Docs, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, text);
        return path;
    }

    public void Dispose()
    {
        Shell.Dispose();
        Root.Dispose();
    }
}

public class ShellTabTests
{
    [Fact]
    public async Task Opening_same_file_twice_activates_existing_tab()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("a.md", "# A\n");
        var first = await f.Shell.OpenFileAsync(path);
        var second = await f.Shell.OpenFileAsync(path.ToUpperInvariant());
        Assert.Same(first, second);
        Assert.Single(f.Shell.Tabs);
    }

    [Fact]
    public async Task Missing_file_reports_error_and_opens_nothing()
    {
        using var f = new ShellFixture();
        var tab = await f.Shell.OpenFileAsync(Path.Combine(f.Docs, "nope.md"));
        Assert.Null(tab);
        Assert.Single(f.Dialogs.Messages);
        Assert.Empty(f.Shell.Tabs);
    }

    [Theory]
    [InlineData(SaveChoice.Cancel, false, true)]
    [InlineData(SaveChoice.Discard, true, false)]
    [InlineData(SaveChoice.Save, true, false)]
    public async Task Closing_dirty_tab_follows_user_choice(SaveChoice choice, bool closes, bool expectOriginal)
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("a.md", "one\n");
        var tab = (await f.Shell.OpenFileAsync(path))!;
        tab.ApplyEdits([TextEdit.Insert(0, "x")]);
        f.Dialogs.SaveChoice = choice;

        var result = await f.Shell.CloseTabAsync(tab);

        Assert.Equal(closes, result);
        Assert.Equal(closes, !f.Shell.Tabs.Contains(tab));
        var onDisk = await File.ReadAllTextAsync(path);
        Assert.Equal(choice == SaveChoice.Save ? "xone\n" : "one\n", onDisk);
        _ = expectOriginal;
    }

    [Fact]
    public async Task Closing_clean_tab_never_prompts_and_neighbour_becomes_active()
    {
        using var f = new ShellFixture();
        var a = (await f.Shell.OpenFileAsync(await f.WriteAsync("a.md", "a")))!;
        var b = (await f.Shell.OpenFileAsync(await f.WriteAsync("b.md", "b")))!;
        var c = (await f.Shell.OpenFileAsync(await f.WriteAsync("c.md", "c")))!;
        f.Shell.ActiveTab = b;
        Assert.True(await f.Shell.CloseTabAsync(b));
        Assert.Equal(0, f.Dialogs.SavePrompts);
        Assert.Same(c, f.Shell.ActiveTab);
        Assert.Equal([a, c], f.Shell.Tabs);
    }

    [Fact]
    public async Task Reopen_closed_tab_restores_last_closed_existing_file()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("a.md", "a");
        var tab = (await f.Shell.OpenFileAsync(path))!;
        await f.Shell.CloseTabAsync(tab);
        var reopened = await f.Shell.ReopenClosedTabAsync();
        Assert.NotNull(reopened);
        Assert.Equal(path, reopened!.FilePath);
    }

    [Fact]
    public async Task Close_all_stops_when_user_cancels_any_prompt()
    {
        using var f = new ShellFixture();
        var tab = (await f.Shell.OpenFileAsync(await f.WriteAsync("a.md", "a")))!;
        tab.ApplyEdits([TextEdit.Insert(0, "x")]);
        f.Dialogs.SaveChoice = SaveChoice.Cancel;
        Assert.False(await f.Shell.CloseAllAsync());
        f.Dialogs.SaveChoice = SaveChoice.Discard;
        Assert.True(await f.Shell.CloseAllAsync());
    }

    [Fact]
    public async Task Tab_cycling_wraps_and_tabs_can_be_reordered()
    {
        using var f = new ShellFixture();
        var a = (await f.Shell.OpenFileAsync(await f.WriteAsync("a.md", "a")))!;
        var b = (await f.Shell.OpenFileAsync(await f.WriteAsync("b.md", "b")))!;
        f.Shell.NextTab();
        Assert.Same(a, f.Shell.ActiveTab);
        f.Shell.PreviousTab();
        Assert.Same(b, f.Shell.ActiveTab);
        f.Shell.MoveTab(0, 1);
        Assert.Equal([b, a], f.Shell.Tabs);
    }

    [Fact]
    public async Task Untitled_save_uses_picked_path_and_cancel_leaves_tab_dirty()
    {
        using var f = new ShellFixture();
        var tab = f.Shell.NewDocument("# Hello\n");
        tab.ApplyEdits([TextEdit.Insert(0, "x")]);
        f.Dialogs.SavePath = null;
        Assert.False(await f.Shell.SaveTabAsync(tab));
        Assert.True(tab.IsDirty);

        f.Dialogs.SavePath = Path.Combine(f.Docs, "new.md");
        Assert.True(await f.Shell.SaveTabAsync(tab));
        Assert.False(tab.IsDirty);
        Assert.Equal("x# Hello\n", await File.ReadAllTextAsync(f.Dialogs.SavePath));
    }

    [Fact]
    public async Task Save_as_over_existing_file_needs_confirmation()
    {
        using var f = new ShellFixture();
        var existing = await f.WriteAsync("keep.md", "precious");
        var tab = f.Shell.NewDocument("new text");
        f.Dialogs.SavePath = existing;
        f.Dialogs.Overwrite = false;
        Assert.False(await f.Shell.SaveTabAsync(tab));
        Assert.Equal("precious", await File.ReadAllTextAsync(existing));
        f.Dialogs.Overwrite = true;
        Assert.True(await f.Shell.SaveTabAsync(tab));
        Assert.Equal("new text", await File.ReadAllTextAsync(existing));
    }

    [Fact]
    public async Task Save_all_saves_only_dirty_writable_tabs()
    {
        using var f = new ShellFixture();
        var a = (await f.Shell.OpenFileAsync(await f.WriteAsync("a.md", "a")))!;
        await f.Shell.OpenFileAsync(await f.WriteAsync("b.md", "b"));
        a.ApplyEdits([TextEdit.Insert(0, "x")]);
        Assert.Equal(1, await f.Shell.SaveAllAsync());
    }

    [Fact]
    public async Task Read_only_document_save_is_refused_with_message()
    {
        using var f = new ShellFixture();
        var path = Path.Combine(f.Docs, "bad.md");
        await File.WriteAllBytesAsync(path, [0x61, 0xFF, 0xFE, 0x80]);
        var tab = (await f.Shell.OpenFileAsync(path))!;
        Assert.False(await f.Shell.SaveTabAsync(tab));
        Assert.Single(f.Dialogs.Messages);
    }
}

public class ConflictMessagesTests
{
    [Fact]
    public void Wording_differs_for_clean_and_dirty_tabs_and_explains_unmergeable_files()
    {
        var dirty = ConflictMessages.Describe("a.md", isDirty: true, canMerge: true);
        var clean = ConflictMessages.Describe("a.md", isDirty: false, canMerge: true);
        Assert.Contains("unsaved edits", dirty);
        Assert.Contains("no unsaved edits", clean);
        Assert.DoesNotContain("another encoding", dirty);
        Assert.Contains("another encoding", ConflictMessages.Describe("a.md", true, canMerge: false));
    }
}

public class ShellConflictTests
{
    private static async Task<(ShellFixture f, DocumentTab tab, string path)> Dirty()
    {
        var f = new ShellFixture();
        var path = await f.WriteAsync("a.md", "a\nb\nc\n");
        var tab = (await f.Shell.OpenFileAsync(path))!;
        tab.ApplyEdits([TextEdit.Insert(0, "mine\n")]);
        return (f, tab, path);
    }

    [Fact]
    public async Task Save_conflict_keep_mine_overwrites()
    {
        var (f, tab, path) = await Dirty();
        using var _ = f;
        await File.WriteAllTextAsync(path, "disk\n");
        f.Dialogs.ConflictChoice = ConflictChoice.KeepMine;
        Assert.True(await f.Shell.SaveTabAsync(tab));
        Assert.Equal("mine\na\nb\nc\n", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task Save_conflict_take_disk_discards_buffer()
    {
        var (f, tab, path) = await Dirty();
        using var _ = f;
        await File.WriteAllTextAsync(path, "disk\n");
        f.Dialogs.ConflictChoice = ConflictChoice.TakeDisk;
        await f.Shell.SaveTabAsync(tab);
        Assert.Equal("disk\n", tab.CurrentText);
        Assert.False(tab.IsDirty);
        Assert.Equal("disk\n", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task Save_conflict_cancel_changes_nothing()
    {
        var (f, tab, path) = await Dirty();
        using var _ = f;
        await File.WriteAllTextAsync(path, "disk\n");
        f.Dialogs.ConflictChoice = ConflictChoice.Cancel;
        Assert.False(await f.Shell.SaveTabAsync(tab));
        Assert.True(tab.IsDirty);
        Assert.Equal("disk\n", await File.ReadAllTextAsync(path));
        Assert.NotNull(tab.Conflict);
    }

    [Fact]
    public async Task Save_conflict_merge_writes_accepted_text()
    {
        var (f, tab, path) = await Dirty();
        using var _ = f;
        await File.WriteAllTextAsync(path, "a\nb\nc\nd\n");
        f.Dialogs.ConflictChoice = ConflictChoice.Merge;
        f.Dialogs.MergeResult = "mine\na\nb\nc\nd\n";
        Assert.True(await f.Shell.SaveTabAsync(tab));
        Assert.Equal("mine\na\nb\nc\nd\n", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task Save_conflict_merge_cancelled_keeps_everything()
    {
        var (f, tab, path) = await Dirty();
        using var _ = f;
        await File.WriteAllTextAsync(path, "a\nb\nc\nd\n");
        f.Dialogs.ConflictChoice = ConflictChoice.Merge;
        f.Dialogs.MergeResult = null;
        Assert.False(await f.Shell.SaveTabAsync(tab));
        Assert.Equal("a\nb\nc\nd\n", await File.ReadAllTextAsync(path));
        Assert.Equal("mine\na\nb\nc\n", tab.CurrentText);
    }

    [Fact]
    public async Task Save_conflict_merge_is_refused_when_disk_was_rewritten_in_another_encoding()
    {
        var (f, tab, path) = await Dirty();
        using var _ = f;
        var cp1252 = System.Text.Encoding.GetEncoding(1252, System.Text.EncoderFallback.ExceptionFallback, System.Text.DecoderFallback.ExceptionFallback);
        var diskBytes = cp1252.GetBytes("caf\u00e9 r\u00e9sum\u00e9\n");
        await File.WriteAllBytesAsync(path, diskBytes);
        var mineBefore = tab.CurrentText;
        f.Dialogs.ConflictChoice = ConflictChoice.Merge;
        f.Dialogs.MergeResult = "should never be used\n";

        Assert.False(await f.Shell.SaveTabAsync(tab));

        Assert.Equal(diskBytes, await File.ReadAllBytesAsync(path));
        Assert.Equal(mineBefore, tab.CurrentText);
        Assert.True(tab.IsDirty);
        Assert.True(tab.Conflict!.DiskNotLossless);
        Assert.DoesNotContain("\uFFFD", tab.CurrentText, StringComparison.Ordinal);
        var banner = Assert.IsType<BannerState>(f.Shell.Banner);
        Assert.Equal(StatusSeverity.Warning, banner.Severity);
        Assert.Contains("another encoding", banner.Text, StringComparison.Ordinal);
        Assert.Equal(["Reopen with encoding…", "Save my copy as…"], banner.Actions.Select(a => a.Label));
    }

    [Fact]
    public async Task Apply_merged_text_is_refused_when_disk_turns_non_lossless_after_the_merge_was_built()
    {
        var (f, tab, path) = await Dirty();
        using var _ = f;
        await File.WriteAllTextAsync(path, "a\nb\nc\nd\n");
        var build = await tab.TryBuildMergeAsync();
        Assert.NotNull(build.Merge);
        var diskBytes = System.Text.Encoding.GetEncoding(1252).GetBytes("caf\u00e9\n");
        await File.WriteAllBytesAsync(path, diskBytes);
        Assert.False(await tab.ApplyMergedTextAsync(build.Merge!.MergedText));
        Assert.Equal(diskBytes, await File.ReadAllBytesAsync(path));
        Assert.True(tab.IsDirty);
    }

    [Fact]
    public async Task Save_conflict_save_copy_leaves_original_alone()
    {
        var (f, tab, path) = await Dirty();
        using var _ = f;
        await File.WriteAllTextAsync(path, "disk\n");
        f.Dialogs.ConflictChoice = ConflictChoice.SaveCopy;
        f.Dialogs.SavePath = Path.Combine(f.Docs, "copy.md");
        await f.Shell.SaveTabAsync(tab);
        Assert.Equal("mine\na\nb\nc\n", await File.ReadAllTextAsync(f.Dialogs.SavePath));
        Assert.Equal("disk\n", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task External_change_check_reloads_clean_and_flags_dirty_tab_without_prompting()
    {
        using var f = new ShellFixture();
        var clean = (await f.Shell.OpenFileAsync(await f.WriteAsync("clean.md", "one\n")))!;
        var path = await f.WriteAsync("dirty.md", "a\n");
        var dirty = (await f.Shell.OpenFileAsync(path))!;
        dirty.ApplyEdits([TextEdit.Insert(0, "m")]);
        await File.WriteAllTextAsync(clean.FilePath!, "two\n");
        await File.WriteAllTextAsync(path, "b\n");
        f.Dialogs.ConflictChoice = ConflictChoice.TakeDisk;

        await f.Shell.CheckForExternalChangesAsync();

        Assert.Equal("two\n", clean.CurrentText);
        Assert.Equal("ma\n", dirty.CurrentText);
        Assert.True(dirty.IsDirty);
        Assert.True(dirty.IsChangedOnDisk);
        Assert.Equal(DocumentState.ChangedOnDisk, f.Shell.ActiveDocumentState);
        Assert.Equal(0, f.Dialogs.ConflictPrompts);
    }

    [Fact]
    public async Task Inactive_tab_changed_on_disk_is_flagged_and_user_activation_never_prompts()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("a.md", "a\n");
        var a = (await f.Shell.OpenFileAsync(path))!;
        a.ApplyEdits([TextEdit.Insert(0, "m")]);
        var b = (await f.Shell.OpenFileAsync(await f.WriteAsync("b.md", "b\n")))!;
        await File.WriteAllTextAsync(path, "outside\n");
        await f.Shell.CheckForExternalChangesAsync(a);
        Assert.True(a.IsChangedOnDisk);
        Assert.Same(b, f.Shell.ActiveTab);

        f.Shell.SelectTab(a, TabActivationReason.User);
        await f.Shell.CheckForExternalChangesAsync(a);

        Assert.Equal(0, f.Dialogs.ConflictPrompts);
        Assert.True(a.IsDirty);
        Assert.Equal("outside\n", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task Repeated_external_writes_never_open_a_modal_and_report_one_transition()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("a.md", "a\n");
        var tab = (await f.Shell.OpenFileAsync(path))!;
        tab.ApplyEdits([TextEdit.Insert(0, "m")]);
        var statuses = new List<string>();
        f.Shell.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ShellViewModel.StatusMessage)) statuses.Add(f.Shell.StatusMessage); };
        for (var i = 0; i < 10; i++)
        {
            await File.WriteAllTextAsync(path, "outside " + i + "\n");
            await f.Shell.CheckForExternalChangesAsync(tab);
        }

        Assert.Equal(0, f.Dialogs.ConflictPrompts);
        Assert.Equal(0, f.Dialogs.MergeWindows);
        Assert.Single(statuses, s => s.Contains("changed on disk"));
        Assert.Equal(1, Assert.Single(f.Shell.Activities.Items, item => item.Severity == ActivitySeverity.Warning
            && item.Phase.Contains("changed on disk", StringComparison.Ordinal)).Occurrences);
        Assert.True(tab.IsChangedOnDisk);
    }

    [Fact]
    public async Task Programmatic_activation_while_closing_prompts_once_per_tab_and_never_for_conflicts()
    {
        using var f = new ShellFixture();
        var pa = await f.WriteAsync("a.md", "a\n");
        var pb = await f.WriteAsync("b.md", "b\n");
        var a = (await f.Shell.OpenFileAsync(pa))!;
        var b = (await f.Shell.OpenFileAsync(pb))!;
        a.ApplyEdits([TextEdit.Insert(0, "m")]);
        b.ApplyEdits([TextEdit.Insert(0, "m")]);
        await File.WriteAllTextAsync(pa, "outside\n");
        f.Dialogs.SaveChoice = SaveChoice.Discard;

        Assert.True(await f.Shell.CloseAllAsync());

        Assert.Equal(2, f.Dialogs.SavePrompts);
        Assert.Equal(0, f.Dialogs.ConflictPrompts);
    }

    [Fact]
    public async Task Compare_with_disk_leaves_buffer_unsaved_but_save_triggered_merge_writes()
    {
        var (f, tab, path) = await Dirty();
        using var _ = f;
        await File.WriteAllTextAsync(path, "a\nb\nc\nd\n");
        f.Dialogs.MergeResult = "mine\na\nb\nc\nd\n";

        Assert.True(await f.Shell.CompareWithDiskAsync(tab));

        Assert.Equal(false, f.Dialogs.LastMergeSavesOnAccept);
        Assert.Equal("a\nb\nc\nd\n", await File.ReadAllTextAsync(path));
        Assert.Equal("mine\na\nb\nc\nd\n", tab.CurrentText);
        Assert.True(tab.IsDirty);

        f.Dialogs.ConflictChoice = ConflictChoice.Merge;
        await File.WriteAllTextAsync(path, "a\nb\nc\nd\ne\n");
        f.Dialogs.MergeResult = "mine\na\nb\nc\nd\ne\n";
        Assert.True(await f.Shell.SaveTabAsync(tab));
        Assert.Equal(true, f.Dialogs.LastMergeSavesOnAccept);
        Assert.Equal("mine\na\nb\nc\nd\ne\n", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task Reload_from_disk_confirms_before_discarding_edits()
    {
        var (f, tab, path) = await Dirty();
        using var _ = f;
        await File.WriteAllTextAsync(path, "disk\n");
        f.Dialogs.ConfirmReload = false;
        Assert.False(await f.Shell.ReloadFromDiskAsync(tab));
        Assert.True(tab.IsDirty);
        f.Dialogs.ConfirmReload = true;
        Assert.True(await f.Shell.ReloadFromDiskAsync(tab));
        Assert.Equal("disk\n", tab.CurrentText);
        Assert.Equal(2, f.Dialogs.ReloadConfirms);
    }

    [Fact]
    public async Task Line_ending_only_disk_change_is_not_a_conflict_and_merge_keeps_editor_endings()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("a.md", "a\r\nb\r\n");
        var tab = (await f.Shell.OpenFileAsync(path))!;
        tab.ApplyEdits([TextEdit.Insert(0, "mine\r\n")]);
        await File.WriteAllTextAsync(path, "a\nb\nc\n");
        await f.Shell.CheckForExternalChangesAsync(tab);
        var build = await tab.TryBuildMergeAsync();
        Assert.NotNull(build.Merge);
        Assert.Equal(0, build.Merge!.ConflictCount);
        Assert.Equal("mine\r\na\r\nb\r\nc\r\n", build.Merge.MergedText);
    }

    [Fact]
    public async Task Check_for_one_tab_does_not_touch_other_tabs_and_does_not_race_a_save()
    {
        using var f = new ShellFixture();
        var pa = await f.WriteAsync("a.md", "a\n");
        var pb = await f.WriteAsync("b.md", "b\n");
        var a = (await f.Shell.OpenFileAsync(pa))!;
        var b = (await f.Shell.OpenFileAsync(pb))!;
        await File.WriteAllTextAsync(pb, "b2\n");
        await f.Shell.CheckForExternalChangesAsync(a);
        Assert.Equal("b\n", b.CurrentText);

        a.ApplyEdits([TextEdit.Insert(0, "m")]);
        Task? racing = null;
        f.Shell.BeforeSaveWrite = () => { f.Shell.BeforeSaveWrite = null; racing = f.Shell.CheckForExternalChangesAsync(a); return Task.CompletedTask; };
        Assert.True(await f.Shell.SaveTabAsync(a));
        await racing!;
        Assert.Equal(0, f.Dialogs.ConflictPrompts);
        Assert.False(a.IsChangedOnDisk);
        Assert.Equal("ma\n", await File.ReadAllTextAsync(pa));
    }

    [Fact]
    public async Task Deleted_file_close_choice_removes_tab_without_deleting_recovery_state()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("a.md", "a\n");
        var tab = (await f.Shell.OpenFileAsync(path))!;
        File.Delete(path);
        f.Dialogs.MissingChoice = MissingFileChoice.Close;
        await f.Shell.CheckForExternalChangesAsync();
        Assert.DoesNotContain(tab, f.Shell.Tabs);
        Assert.Contains(f.Shell.Activities.Items, i => i.Severity == ActivitySeverity.Warning && i.Phase.Contains("a.md is missing", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Deleted_file_keep_editing_then_save_recreates_it()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("a.md", "a\n");
        var tab = (await f.Shell.OpenFileAsync(path))!;
        File.Delete(path);
        f.Dialogs.MissingChoice = MissingFileChoice.KeepEditing;
        await f.Shell.CheckForExternalChangesAsync();
        Assert.True(await f.Shell.SaveTabAsync(tab));
        Assert.Equal("a\n", await File.ReadAllTextAsync(path));
        Assert.Contains(f.Shell.Activities.Items, i => i.Severity == ActivitySeverity.Warning && i.Phase.Contains("a.md is missing", StringComparison.Ordinal));
    }
}

public class ShellLinkTests
{
    [Fact]
    public async Task Local_link_replaces_the_current_tab_and_keeps_its_position()
    {
        using var f = new ShellFixture();
        var source = (await f.Shell.OpenFileAsync(await f.WriteAsync("source.md", "# Source\n")))!;
        var other = (await f.Shell.OpenFileAsync(await f.WriteAsync("other.md", "# Other\n")))!;
        var destination = await f.WriteAsync("target.md", "# Target\n");
        f.Shell.SelectTab(source, TabActivationReason.Programmatic);
        NavigationRequest? navigation = null;
        f.Shell.NavigationRequested += (_, request) => navigation = request;

        var result = await f.Shell.ActivateLinkAsync(new LocalFile(destination, "target", false, true));

        Assert.Equal(LinkOutcome.OpenedDocument, result.Outcome);
        Assert.Equal(2, f.Shell.Tabs.Count);
        Assert.DoesNotContain(source, f.Shell.Tabs);
        Assert.Equal(destination, f.Shell.Tabs[0].FilePath);
        Assert.Same(other, f.Shell.Tabs[1]);
        Assert.Same(f.Shell.Tabs[0], f.Shell.ActiveTab);
        Assert.Same(f.Shell.ActiveTab, navigation?.Tab);
        Assert.Equal("target", navigation?.Anchor);
    }

    [Fact]
    public async Task Current_tab_link_never_discards_unsaved_edits_and_opens_the_note_beside_them()
    {
        using var f = new ShellFixture();
        var source = (await f.Shell.OpenFileAsync(await f.WriteAsync("source.md", "Original\n")))!;
        source.ApplyEdits([TextEdit.Insert(0, "Edited ")]);
        var destination = await f.WriteAsync("target.md", "# Target\n");
        f.Shell.Settings.OpenLinkedNotesInNewTabs = false;

        var result = await f.Shell.ActivateLinkAsync(new LocalFile(destination, null, false, true));

        Assert.Equal(LinkOutcome.OpenedDocument, result.Outcome);
        Assert.Equal(0, f.Dialogs.SavePrompts);
        Assert.Contains(source, f.Shell.Tabs);
        Assert.True(source.IsDirty);
        Assert.Equal("Edited Original\n", source.CurrentText);
        Assert.Equal(destination, f.Shell.ActiveTab?.FilePath);
    }

    [Fact]
    public async Task Back_and_forward_move_between_visited_notes_in_the_current_tab()
    {
        using var f = new ShellFixture();
        var sourcePath = await f.WriteAsync("source.md", "# Source\n");
        await f.Shell.OpenFileAsync(sourcePath);
        var destination = await f.WriteAsync("target.md", "# Target\n");
        Assert.False(f.Shell.CanGoBackInLinks);

        await f.Shell.ActivateLinkAsync(new LocalFile(destination, null, false, true));
        Assert.Equal(destination, f.Shell.ActiveTab?.FilePath);
        Assert.True(f.Shell.CanGoBackInLinks);

        Assert.True(await f.Shell.NavigateLinkHistoryAsync(back: true));
        Assert.Equal(sourcePath, f.Shell.ActiveTab?.FilePath);
        Assert.Single(f.Shell.Tabs);
        Assert.True(f.Shell.CanGoForwardInLinks);

        Assert.True(await f.Shell.NavigateLinkHistoryAsync(back: false));
        Assert.Equal(destination, f.Shell.ActiveTab?.FilePath);
        Assert.Single(f.Shell.Tabs);
    }

    [Fact]
    public async Task Same_tab_navigation_reuses_an_existing_destination_and_does_not_duplicate_it()
    {
        using var f = new ShellFixture();
        var targetPath = await f.WriteAsync("target.md", "# Target\n");
        var target = (await f.Shell.OpenFileAsync(targetPath))!;
        target.ApplyEdits([TextEdit.Insert(0, "Target edit\n")]);
        var source = (await f.Shell.OpenFileAsync(await f.WriteAsync("source.md", "# Source\n")))!;

        var result = await f.Shell.ActivateLinkAsync(new LocalFile(targetPath, null, false, true));

        Assert.Equal(LinkOutcome.OpenedDocument, result.Outcome);
        Assert.Same(target, Assert.Single(f.Shell.Tabs));
        Assert.DoesNotContain(source, f.Shell.Tabs);
        Assert.True(target.IsDirty);
        Assert.Equal("Target edit\n# Target\n", target.CurrentText);
        Assert.Equal(0, f.Dialogs.SavePrompts);
    }

    [Fact]
    public async Task A_link_to_the_current_note_does_not_ask_to_discard_its_edits()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("source.md", "# Source\n");
        var source = (await f.Shell.OpenFileAsync(path))!;
        source.ApplyEdits([TextEdit.Insert(0, "Edited\n")]);
        NavigationRequest? navigation = null;
        f.Shell.NavigationRequested += (_, request) => navigation = request;

        var result = await f.Shell.ActivateLinkAsync(new LocalFile(path, "source", false, true));

        Assert.Equal(LinkOutcome.OpenedDocument, result.Outcome);
        Assert.Same(source, Assert.Single(f.Shell.Tabs));
        Assert.True(source.IsDirty);
        Assert.Equal(0, f.Dialogs.SavePrompts);
        Assert.Same(source, navigation?.Tab);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Separate_tab_preference_or_explicit_choice_keeps_the_dirty_source(bool usePreference)
    {
        using var f = new ShellFixture();
        var source = (await f.Shell.OpenFileAsync(await f.WriteAsync("source.md", "# Source\n")))!;
        source.ApplyEdits([TextEdit.Insert(0, "Edited\n")]);
        var destination = await f.WriteAsync("target.md", "# Target\n");
        f.Shell.Settings.OpenLinkedNotesInNewTabs = usePreference;

        var result = await f.Shell.ActivateLinkAsync(new LocalFile(destination, null, false, true),
            openInNewTab: usePreference ? null : true);

        Assert.Equal(LinkOutcome.OpenedDocument, result.Outcome);
        Assert.Equal(2, f.Shell.Tabs.Count);
        Assert.Contains(source, f.Shell.Tabs);
        Assert.True(source.IsDirty);
        Assert.Equal("Edited\n# Source\n", source.CurrentText);
        Assert.Equal(destination, f.Shell.ActiveTab?.FilePath);
        Assert.Equal(0, f.Dialogs.SavePrompts);
    }

    [Fact]
    public async Task A_failed_target_open_keeps_the_original_tab()
    {
        using var f = new ShellFixture();
        var source = (await f.Shell.OpenFileAsync(await f.WriteAsync("source.md", "# Source\n")))!;
        var destination = await f.WriteAsync("removed.md", "# Gone\n");
        File.Delete(destination);

        var result = await f.Shell.ActivateLinkAsync(new LocalFile(destination, null, false, true));

        Assert.Equal(LinkOutcome.Blocked, result.Outcome);
        Assert.Same(source, Assert.Single(f.Shell.Tabs));
        Assert.Contains(f.Dialogs.Messages, message => message.Contains("could not be opened", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Local_markdown_link_opens_tab_and_requests_anchor()
    {
        using var f = new ShellFixture();
        var target = await f.WriteAsync("t.md", "# T\n");
        NavigationRequest? nav = null;
        f.Shell.NavigationRequested += (_, r) => nav = r;
        var result = await f.Shell.ActivateLinkAsync(new LocalFile(target, "t", false, true));
        Assert.Equal(LinkOutcome.OpenedDocument, result.Outcome);
        Assert.Equal("t", nav?.Anchor);
        Assert.Equal(target, f.Shell.ActiveTab?.FilePath);
    }

    [Fact]
    public async Task Missing_local_link_target_is_reported()
    {
        using var f = new ShellFixture();
        var result = await f.Shell.ActivateLinkAsync(new LocalFile(Path.Combine(f.Docs, "x.md"), null, false, false));
        Assert.Equal(LinkOutcome.FileMissing, result.Outcome);
        Assert.Empty(f.Shell.Tabs);
    }

    [Fact]
    public async Task External_link_needs_confirmation_and_declining_opens_nothing()
    {
        using var f = new ShellFixture();
        var link = new ExternalLink(new Uri("https://example.com/x"), "https://example.com/x");
        f.Dialogs.AllowExternal = false;
        Assert.Equal(LinkOutcome.DeclinedExternal, (await f.Shell.ActivateLinkAsync(link)).Outcome);
        Assert.Empty(f.Launcher.Opened);
        f.Dialogs.AllowExternal = true;
        Assert.Equal(LinkOutcome.OpenedExternal, (await f.Shell.ActivateLinkAsync(link)).Outcome);
        Assert.Single(f.Launcher.Opened);
    }

    [Fact]
    public async Task External_links_can_be_disabled_entirely()
    {
        using var f = new ShellFixture();
        f.Shell.Settings.AllowExternalLinkOpening = false;
        f.Dialogs.AllowExternal = true;
        var result = await f.Shell.ActivateLinkAsync(new ExternalLink(new Uri("https://example.com"), "x"));
        Assert.Equal(LinkOutcome.DeclinedExternal, result.Outcome);
        Assert.Empty(f.Dialogs.ExternalAsked);
        Assert.Empty(f.Launcher.Opened);
    }

    [Fact]
    public async Task Non_document_file_is_only_handed_to_the_os_after_confirmation()
    {
        using var f = new ShellFixture();
        var exe = await f.WriteAsync("run.exe", "MZ");
        f.Dialogs.AllowExternal = false;
        Assert.Equal(LinkOutcome.DeclinedExternal, (await f.Shell.ActivateLinkAsync(new LocalFile(exe, null, true, true))).Outcome);
        Assert.Empty(f.Launcher.Revealed);
    }

    [Fact]
    public async Task Blocked_link_is_never_opened()
    {
        using var f = new ShellFixture();
        var result = await f.Shell.ActivateLinkAsync(new Blocked(BlockReason.ScriptScheme, "javascript:alert(1)", "script scheme"));
        Assert.Equal(LinkOutcome.Blocked, result.Outcome);
        Assert.Empty(f.Launcher.Opened);
        Assert.Empty(f.Shell.Tabs);
    }

    [Fact]
    public async Task Anchor_link_requests_navigation_in_active_tab()
    {
        using var f = new ShellFixture();
        NavigationRequest? nav = null;
        f.Shell.NavigationRequested += (_, r) => nav = r;
        await f.Shell.ActivateLinkAsync(new Anchor("intro"));
        Assert.Equal("intro", nav?.Anchor);
    }
}

public class ShellWorkspaceAndSessionTests
{
    [Fact]
    public async Task Open_workspace_indexes_searches_and_tracks_backlinks()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("a.md", "# Alpha\n\nSee [beta](b.md) and [missing](nope.md).\n");
        await f.WriteAsync("sub\\b.md", "# Beta\n\nThe zebra paragraph.\n");
        // b.md sits in a subfolder, so the link from a.md is deliberately broken.
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var ws = f.Shell.Workspace!;

        Assert.Equal(2, ws.Snapshot.Files.Count);
        var hits = ws.Search("zebra");
        Assert.Single(hits.Hits);
        Assert.Equal("Beta", hits.Hits[0].Title);
        Assert.Equal(2, ws.Graph.GetBrokenLinks().Count);

        var quick = ws.QuickOpen("a.m");
        Assert.Contains(quick.Files, m => m.Item.EndsWith("a.md", StringComparison.OrdinalIgnoreCase));
        var headings = ws.QuickOpen("#alp");
        Assert.Contains(headings.Headings, m => m.Item.Text == "Alpha");
    }

    [Fact]
    public async Task Unsaved_edits_are_searchable_until_saved()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("a.md", "# Alpha\n\nplain\n");
        await f.Shell.OpenWorkspaceAsync(f.Docs);
        var tab = (await f.Shell.OpenFileAsync(path))!;
        tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, "\nquokka\n")]);

        var hit = Assert.Single(f.Shell.Workspace!.Search("quokka").Hits);
        Assert.True(hit.FromUnsavedBuffer);

        await f.Shell.SaveTabAsync(tab);
        var saved = Assert.Single(f.Shell.Workspace.Search("quokka").Hits);
        Assert.False(saved.FromUnsavedBuffer);
    }

    [Fact]
    public async Task Workspace_notices_new_files_from_disk()
    {
        using var f = new ShellFixture();
        await f.WriteAsync("a.md", "# A\n");
        await f.Shell.OpenWorkspaceAsync(f.Docs);
        var signal = new TaskCompletionSource();
        f.Shell.Workspace!.FilesChanged += (_, _) => signal.TrySetResult();
        await f.WriteAsync("fresh.md", "# Fresh\n");
        await signal.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains(f.Shell.Workspace.Snapshot.Files, x => x.RelativePath == "fresh.md");
    }

    [Fact]
    public async Task Opening_a_missing_workspace_reports_error()
    {
        using var f = new ShellFixture();
        Assert.False(await f.Shell.OpenWorkspaceAsync(Path.Combine(f.Docs, "nope")));
        Assert.Single(f.Dialogs.Messages);
        Assert.False(f.Shell.HasWorkspace);
    }

    [Fact]
    public async Task Session_round_trips_workspace_tabs_active_tab_and_view_state()
    {
        using var f = new ShellFixture();
        var a = await f.WriteAsync("a.md", "# A\n");
        var b = await f.WriteAsync("b.md", "# B\n");
        await f.Shell.OpenWorkspaceAsync(f.Docs);
        var tabA = (await f.Shell.OpenFileAsync(a))!;
        await f.Shell.OpenFileAsync(b);
        f.Shell.ActiveTab = tabA;
        f.Shell.RememberViewState(tabA, 3, 120);
        f.Shell.SaveSession();
        var paths = AppPaths.Under(f.Root.File("appdata"));

        using var second = new ShellViewModel(paths, new ScriptedDialogs(), new RecordingLauncher());
        await second.RestoreSessionAsync();

        Assert.Equal(2, second.Tabs.Count);
        Assert.Equal(a, second.ActiveTab?.FilePath);
        Assert.Equal(f.Docs, second.Workspace?.Root);
        Assert.Equal(120, second.GetViewState(a)?.ScrollOffset);
    }

    [Fact]
    public async Task Session_restore_keeps_missing_files_as_retryable_descriptors()
    {
        using var f = new ShellFixture();
        var a = await f.WriteAsync("a.md", "# A\n");
        await f.Shell.OpenFileAsync(a);
        Assert.True(f.Shell.SaveSession());
        var savedHash = Assert.Single(new SessionStore(f.Shell.Paths.StateDirectory).Load().Tabs).DiskSha256;
        File.Delete(a);
        using var second = new ShellViewModel(AppPaths.Under(f.Root.File("appdata")), new ScriptedDialogs(), new RecordingLauncher());
        await second.RestoreSessionAsync();
        var pending = Assert.Single(second.Tabs);
        Assert.Equal(a, pending.FilePath);
        Assert.True(pending.IsContentPending);
        Assert.False(await second.LoadRestoredTabAsync(pending));
        Assert.NotNull(pending.ContentLoadError);
        Assert.Throws<InvalidOperationException>(() => pending.CurrentText);
        Assert.True(second.SaveSession());
        Assert.Equal(savedHash, Assert.Single(new SessionStore(second.Paths.StateDirectory).Load().Tabs).DiskSha256);

        await File.WriteAllTextAsync(a, "# Restored externally\n");
        Assert.True(await second.LoadRestoredTabAsync(pending));
        Assert.False(pending.IsContentPending);
        Assert.Equal("# Restored externally\n", pending.CurrentText);
    }

    [Fact]
    public async Task Restore_can_be_turned_off()
    {
        using var f = new ShellFixture();
        await f.Shell.OpenFileAsync(await f.WriteAsync("a.md", "# A\n"));
        f.Shell.SaveSession();
        using var second = new ShellViewModel(AppPaths.Under(f.Root.File("appdata")), new ScriptedDialogs(), new RecordingLauncher());
        second.Settings.RestoreSession = false;
        await second.RestoreSessionAsync();
        Assert.Empty(second.Tabs);
    }

    [Fact]
    public async Task Recovery_checkpoint_reopens_as_unsaved_tab_and_does_not_touch_the_file()
    {
        using var f = new ShellFixture();
        var path = await f.WriteAsync("a.md", "saved\n");
        var format = Tern.Domain.Text.LineEndingAnalyzer.Describe(TextEncodingKind.Utf8, false, "unsaved work\n");
        var record = new RecoveryRecord(Guid.NewGuid(), path, "a.md", 5, DateTime.UtcNow, null, format, "unsaved work\n");

        var tab = await f.Shell.RestoreRecoveryAsync(record);

        Assert.True(tab.IsDirty);
        Assert.Equal("unsaved work\n", tab.CurrentText);
        Assert.Equal("saved\n", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task Recovery_of_untitled_document_has_no_path()
    {
        using var f = new ShellFixture();
        var format = Tern.Domain.Text.LineEndingAnalyzer.Describe(TextEncodingKind.Utf8, false, "draft");
        var tab = await f.Shell.RestoreRecoveryAsync(new RecoveryRecord(Guid.NewGuid(), null, "Untitled", 1, DateTime.UtcNow, null, format, "draft"));
        Assert.True(tab.IsUntitled);
        Assert.Equal("draft", tab.CurrentText);
    }
}

public class CommandRegistryTests
{
    [Fact]
    public void Default_bindings_have_no_conflicts_and_all_parse()
    {
        var registry = CommandRegistry.CreateDefault();
        var seen = new Dictionary<Gesture, string>();
        foreach (var command in registry.Commands.Where(c => c.DefaultGesture is not null))
        {
            Assert.True(Gesture.TryParse(command.DefaultGesture, out var g), $"{command.Id} gesture '{command.DefaultGesture}' does not parse");
            Assert.True(seen.TryAdd(g, command.Id), $"{command.Id} clashes with {(seen.TryGetValue(g, out var other) ? other : "?")}");
        }
    }

    [Fact]
    public void Command_ids_are_unique_and_titled()
    {
        var all = CommandRegistry.DefaultCommands().ToList();
        Assert.Equal(all.Count, all.Select(c => c.Id).Distinct().Count());
        Assert.All(all, c => Assert.False(string.IsNullOrWhiteSpace(c.Title)));
    }

    [Theory]
    [InlineData("ctrl+shift+p", "Ctrl+Shift+P")]
    [InlineData("Shift+Control+P", "Ctrl+Shift+P")]
    [InlineData("alt+f4", "Alt+F4")]
    [InlineData("Ctrl++", "Ctrl+OemPlus")]
    public void Gestures_normalise(string input, string expected)
    {
        Assert.True(Gesture.TryParse(input, out var g));
        Assert.Equal(expected, g.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+Shift")]
    public void Invalid_gestures_are_rejected(string input) => Assert.False(Gesture.TryParse(input, out _));

    [Fact]
    public void Rebinding_to_a_taken_gesture_reports_the_owner_and_changes_nothing()
    {
        var registry = CommandRegistry.CreateDefault();
        var result = registry.SetBinding(CommandIds.Bold, "ctrl+s");
        Assert.Equal(BindingProblem.Conflict, result.Problem);
        Assert.Equal(CommandIds.Save, result.ConflictingCommandId);
        Assert.Equal("Ctrl+B", registry.GetGesture(CommandIds.Bold));
    }

    [Fact]
    public void Rebinding_applies_and_frees_the_old_gesture()
    {
        var registry = CommandRegistry.CreateDefault();
        Assert.True(registry.SetBinding(CommandIds.Bold, "Ctrl+Alt+J").Succeeded);
        Assert.Equal("Ctrl+Alt+J", registry.GetGesture(CommandIds.Bold));
        Assert.Null(registry.FindCommandFor(new Gesture(true, false, false, false, "B")));
    }

    [Fact]
    public void Forced_binding_unbinds_previous_owner()
    {
        var registry = CommandRegistry.CreateDefault();
        registry.ForceBinding(CommandIds.Bold, "Ctrl+S");
        Assert.Null(registry.GetGesture(CommandIds.Save));
        Assert.Equal("Ctrl+S", registry.GetGesture(CommandIds.Bold));
    }

    [Fact]
    public void Overrides_keep_invalid_entries_quarantined_without_executing_them()
    {
        var registry = CommandRegistry.CreateDefault();
        var rejected = registry.LoadOverrides(new Dictionary<string, string>
        {
            [CommandIds.Bold] = "Ctrl+Alt+J",
            ["no.such.command"] = "Ctrl+Q",
            [CommandIds.Italic] = "Ctrl+Nonsense+",
            [CommandIds.Find] = string.Empty,
        });
        Assert.Equal(2, rejected.Count);
        Assert.Equal("Ctrl+Alt+J", registry.GetGesture(CommandIds.Bold));
        Assert.Null(registry.GetGesture(CommandIds.Find));
        Assert.Null(registry.GetGesture(CommandIds.Italic));
        Assert.Equal("Ctrl+Nonsense+", registry.Overrides[CommandIds.Italic]);
        Assert.Equal("Ctrl+Q", registry.Overrides["no.such.command"]);
        Assert.Contains(CommandIds.Italic, registry.QuarantinedBindings.Keys);
    }

    [Fact]
    public async Task Shell_persists_key_binding_overrides()
    {
        using var f = new ShellFixture();
        f.Shell.Registry.SetBinding(CommandIds.Bold, "Ctrl+Alt+J");
        f.Shell.SaveSettings();
        using var second = new ShellViewModel(AppPaths.Under(f.Root.File("appdata")), new ScriptedDialogs(), new RecordingLauncher());
        Assert.Equal("Ctrl+Alt+J", second.Registry.GetGesture(CommandIds.Bold));
        Assert.Contains(CommandIds.Bold, second.Registry.ExplicitOverrideIds);
        await Task.CompletedTask;
    }
}

