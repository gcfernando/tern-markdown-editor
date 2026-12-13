using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Settings;
using Tern.Desktop.Services;
using Tern.Desktop.Themes;
using Tern.Desktop.ViewModels;
using Tern.Desktop.Views;
using Tern.Domain.Text;
using Tern.Workspaces;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;

namespace Tern.Desktop.Tests;

public sealed class GitWorkflowTests
{
    [AvaloniaFact]
    public async Task Library_distinguishes_added_and_modified_git_files_with_reference_colors()
    {
        using var f = new DesktopFixture();
        f.Shell.Settings.Theme = ThemeChoice.Midnight;
        f.Window.ApplyTheme();
        f.Window.WindowState = WindowState.Minimized;
        var added = await f.WriteAsync("added.md", "added");
        var modified = await f.WriteAsync("modified.md", "modified");
        var staged = await f.WriteAsync("staged.md", "staged");
        var deleted = await f.WriteAsync("deleted.md", "deleted");
        Assert.True(await f.Shell.OpenFolderAsync(f.Docs));
        f.Window.GitStatusReader = (scope, _) => Task.FromResult(new GitSnapshot(scope,
            new Dictionary<string, GitFileState>(WorkspacePaths.Comparer)
            {
                [added] = GitFileState.Untracked,
                [modified] = GitFileState.Modified,
                [staged] = GitFileState.Added,
                [deleted] = GitFileState.Deleted,
            }));
        f.Window.WindowState = WindowState.Normal;
        await f.Window.GitRefreshWork.WaitAsync(TimeSpan.FromSeconds(10));
        var tree = f.Window.FindControl<TreeView>("FileTree")!;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            f.Window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            if (tree.GetVisualDescendants().OfType<Ellipse>().Count(marker =>
                    AutomationProperties.GetName(marker) is "Untracked in Git" or "Changed since last commit"
                        or "Added to Git" or "Deleted from Git") >= 4) break;
            await Task.Delay(20);
        }
        var addedMarker = Assert.Single(tree.GetVisualDescendants().OfType<Ellipse>(),
            marker => AutomationProperties.GetName(marker) == "Untracked in Git");
        var modifiedMarker = Assert.Single(tree.GetVisualDescendants().OfType<Ellipse>(),
            marker => AutomationProperties.GetName(marker) == "Changed since last commit");
        var stagedMarker = Assert.Single(tree.GetVisualDescendants().OfType<Ellipse>(),
            marker => AutomationProperties.GetName(marker) == "Added to Git");
        var deletedMarker = Assert.Single(tree.GetVisualDescendants().OfType<Ellipse>(),
            marker => AutomationProperties.GetName(marker) == "Deleted from Git");
        Color ThemeColor(string key)
        {
            Assert.True(f.Window.TryFindResource(key, f.Window.ActualThemeVariant, out var resource));
            return Assert.IsAssignableFrom<ISolidColorBrush>(resource).Color;
        }
        Assert.Equal(3, new[] { ThemeColor(ThemeManager.GitAdded), ThemeColor(ThemeManager.GitModified), ThemeColor(ThemeManager.GitDeleted) }.Distinct().Count());
        Assert.Equal(ThemeColor(ThemeManager.GitAdded), Assert.IsAssignableFrom<ISolidColorBrush>(addedMarker.Fill).Color);
        Assert.Equal(ThemeColor(ThemeManager.GitModified), Assert.IsAssignableFrom<ISolidColorBrush>(modifiedMarker.Fill).Color);
        Assert.Equal(ThemeColor(ThemeManager.GitAdded), Assert.IsAssignableFrom<ISolidColorBrush>(stagedMarker.Fill).Color);
        Assert.Equal(ThemeColor(ThemeManager.GitDeleted), Assert.IsAssignableFrom<ISolidColorBrush>(deletedMarker.Fill).Color);
        using var frame = f.Window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(Screenshots.Folder, "git-reference-markers.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    [AvaloniaFact]
    public void Git_polling_pauses_while_minimized_and_resumes_when_restored()
    {
        using var f = new DesktopFixture();
        Assert.True(f.Window.GitPollingEnabled);
        f.Window.WindowState = WindowState.Minimized;
        Assert.False(f.Window.GitPollingEnabled);
        f.Window.WindowState = WindowState.Normal;
        Assert.True(f.Window.GitPollingEnabled);
    }

    [AvaloniaFact]
    public void Poll_plan_shares_only_nested_scopes_without_a_repository_boundary()
    {
        using var f = new DesktopFixture();
        var parent = Path.Combine(f.Docs, "parent");
        var nested = Path.Combine(parent, "nested");
        var repository = Path.Combine(parent, "repo");
        var worktree = Path.Combine(parent, "worktree");
        var sibling = Path.Combine(f.Docs, "parent-other");
        Directory.CreateDirectory(nested);
        Directory.CreateDirectory(Path.Combine(repository, ".git"));
        Directory.CreateDirectory(worktree);
        File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: elsewhere");
        Directory.CreateDirectory(sibling);

        var plan = GitPollPlan.Create([nested, repository, worktree, sibling, parent], CancellationToken.None);
        Assert.Equal(parent, plan[parent]);
        Assert.Equal(parent, plan[nested]);
        Assert.Equal(repository, plan[repository]);
        Assert.Equal(worktree, plan[worktree]);
        Assert.Equal(sibling, plan[sibling]);
    }

    [AvaloniaTheory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task Nested_folder_markers_share_a_query_only_with_the_same_repository(bool nestedRepository, int expectedQueries)
    {
        using var f = new DesktopFixture();
        f.Window.WindowState = WindowState.Minimized;
        var parentFile = await f.WriteAsync("parent.md", "parent");
        var childFile = Path.GetFullPath(await f.WriteAsync("nested/child.md", "child"));
        var nested = Path.GetDirectoryName(childFile)!;
        if (nestedRepository) Directory.CreateDirectory(Path.Combine(nested, ".git"));
        Assert.True(await f.Shell.OpenFolderAsync(f.Docs));
        Assert.True(await f.Shell.OpenFolderAsync(nested));
        Assert.Equal(2, f.Shell.OpenWorkspaces.Count);
        var queries = new List<string>();
        f.Window.GitStatusReader = (scope, _) =>
        {
            queries.Add(scope);
            var files = new Dictionary<string, GitFileState>(WorkspacePaths.Comparer);
            if (WorkspacePaths.PathsEqual(scope, f.Docs))
            {
                files[parentFile] = GitFileState.Modified;
                if (!nestedRepository) files[childFile] = GitFileState.Untracked;
            }
            else files[childFile] = GitFileState.Modified;
            return Task.FromResult(new GitSnapshot(scope, files));
        };

        f.Window.WindowState = WindowState.Normal;
        await f.Window.GitRefreshWork.WaitAsync(TimeSpan.FromSeconds(10));
        var tree = f.Window.FindControl<TreeView>("FileTree")!;
        var rows = tree.ItemsSource!.Cast<TreeRow>().SelectMany(root => root.Flatten()).ToArray();
        Assert.Equal(expectedQueries, queries.Count);
        Assert.Equal("Changed since last commit", rows.Single(row => row.FullPath == parentFile).GitState);
        Assert.Equal(nestedRepository ? "Changed since last commit" : "Untracked in Git",
            rows.Single(row => row.FullPath == childFile).GitState);
    }

    [AvaloniaTheory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task Actual_git_marks_nested_folder_files_without_losing_repository_boundaries(bool nestedRepository, int expectedQueries)
    {
        using var f = new DesktopFixture();
        using var parentGit = new GitFixtureFiles(f.Docs);
        f.Window.WindowState = WindowState.Minimized;
        var parentFile = await f.WriteAsync("parent.md", "parent");
        var childFile = Path.GetFullPath(await f.WriteAsync("nested/child.md", "child"));
        var nested = Path.GetDirectoryName(childFile)!;
        using var childGit = new GitFixtureFiles(nested);
        await Git(f.Docs, "init", "--quiet");
        if (nestedRepository) await Git(nested, "init", "--quiet");
        Assert.True(await f.Shell.OpenFolderAsync(f.Docs));
        Assert.True(await f.Shell.OpenFolderAsync(nested));
        var queries = new List<string>();
        f.Window.GitStatusReader = (scope, token) =>
        {
            queries.Add(scope);
            return GitAwareness.ReadAsync(scope, token);
        };
        f.Window.WindowState = WindowState.Normal;
        await f.Window.GitRefreshWork.WaitAsync(TimeSpan.FromSeconds(15));
        var tree = f.Window.FindControl<TreeView>("FileTree")!;
        var rows = tree.ItemsSource!.Cast<TreeRow>().SelectMany(root => root.Flatten()).ToArray();
        Assert.Equal(expectedQueries, queries.Count);
        Assert.Equal("Untracked in Git", rows.Single(row => row.FullPath == parentFile).GitState);
        Assert.Equal("Untracked in Git", rows.Single(row => row.FullPath == childFile).GitState);
        Assert.False(File.Exists(Path.Combine(f.Docs, ".git", "index")));
        if (nestedRepository) Assert.False(File.Exists(Path.Combine(nested, ".git", "index")));
    }

    [AvaloniaFact]
    public async Task Unchanged_git_status_skips_the_tree_walk_backs_off_polling_and_a_save_resets_it()
    {
        using var f = new DesktopFixture();
        f.Window.WindowState = WindowState.Minimized;
        var path = await f.WriteAsync("note.md", "note");
        Assert.True(await f.Shell.OpenFolderAsync(f.Docs));
        var reads = 0;
        var modified = false;
        f.Window.GitStatusReader = (scope, _) =>
        {
            reads++;
            var files = new Dictionary<string, GitFileState>(WorkspacePaths.Comparer);
            if (modified) files[path] = GitFileState.Modified;
            return Task.FromResult(new GitSnapshot(scope, files));
        };
        async Task RefreshAsync()
        {
            f.Window.RequestGitRefresh();
            await f.Window.GitRefreshWork.WaitAsync(TimeSpan.FromSeconds(10));
            Dispatcher.UIThread.RunJobs();
        }

        f.Window.WindowState = WindowState.Normal;
        await f.Window.GitRefreshWork.WaitAsync(TimeSpan.FromSeconds(10));
        var baseInterval = f.Window.GitPollInterval;
        var walks = f.Window.GitTreeWalks;
        Assert.True(walks >= 1);

        for (var poll = 0; poll < 8; poll++) await RefreshAsync();
        Assert.Equal(walks, f.Window.GitTreeWalks);
        Assert.True(reads >= 9);
        Assert.True(f.Window.GitPollInterval > baseInterval);
        Assert.True(f.Window.GitPollInterval <= TimeSpan.FromSeconds(60));

        modified = true;
        await RefreshAsync();
        Assert.Equal(walks + 1, f.Window.GitTreeWalks);
        Assert.Equal(baseInterval, f.Window.GitPollInterval);

        for (var poll = 0; poll < 4; poll++) await RefreshAsync();
        Assert.True(f.Window.GitPollInterval > baseInterval);
        var readsBeforeSave = reads;
        var tab = (await f.Shell.OpenFileAsync(path))!;
        tab.ApplyEdits([new Tern.Domain.Text.TextEdit(0, 0, "x")]);
        Assert.True(await f.Shell.SaveTabAsync(tab));
        f.Window.FlushGitSaveRefresh();
        await f.Window.GitRefreshWork.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(reads > readsBeforeSave);
        Assert.Equal(baseInterval, f.Window.GitPollInterval);
    }

    [AvaloniaFact]
    public async Task Restore_during_an_inflight_read_replays_the_refresh_hint()
    {
        using var f = new DesktopFixture();
        f.Window.WindowState = WindowState.Minimized;
        var path = await f.WriteAsync("note.md", "note");
        Assert.True(await f.Shell.OpenFolderAsync(f.Docs));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new TaskCompletionSource<GitSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        f.Window.GitStatusReader = (scope, _) =>
        {
            calls++;
            if (calls == 1) { started.TrySetResult(); return first.Task; }
            return Task.FromResult(new GitSnapshot(scope, new Dictionary<string, GitFileState>(WorkspacePaths.Comparer)
            {
                [path] = GitFileState.Modified
            }));
        };
        try
        {
            f.Window.WindowState = WindowState.Normal;
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            f.Window.WindowState = WindowState.Minimized;
            f.Window.WindowState = WindowState.Normal;
            first.SetResult(new GitSnapshot(f.Docs, new Dictionary<string, GitFileState>()));
            var tree = f.Window.FindControl<TreeView>("FileTree")!;
            var deadline = DateTime.UtcNow.AddSeconds(10);
            TreeRow Row() => tree.ItemsSource!.Cast<TreeRow>().SelectMany(root => root.Flatten()).Single(row => row.FullPath == path);
            while ((calls < 2 || !Row().HasGitChange) && DateTime.UtcNow < deadline)
            { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
            Assert.True(calls >= 2);
            Assert.Equal("Changed since last commit", Row().GitState);
        }
        finally { first.TrySetResult(new GitSnapshot(f.Docs, new Dictionary<string, GitFileState>())); }
    }

    [AvaloniaFact]
    public async Task Git_failure_replaces_stale_change_markers_and_recovery_clears_the_unavailable_state()
    {
        using var f = new DesktopFixture();
        f.Window.WindowState = WindowState.Minimized;
        var path = await f.WriteAsync("note.md", "note");
        Assert.True(await f.Shell.OpenFolderAsync(f.Docs));
        var fail = false;
        var changed = true;
        var warnings = 0;
        f.Shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(f.Shell.StatusMessage)
                && f.Shell.StatusMessage.StartsWith("Git markers unavailable:", StringComparison.Ordinal)) warnings++;
        };
        f.Window.GitStatusReader = (scope, _) =>
        {
            if (fail) throw new IOException("Synthetic Git failure");
            var files = new Dictionary<string, GitFileState>(WorkspacePaths.Comparer);
            if (changed) files[path] = GitFileState.Modified;
            return Task.FromResult(new GitSnapshot(scope, files));
        };

        f.Window.WindowState = WindowState.Normal;
        await f.Window.GitRefreshWork.WaitAsync(TimeSpan.FromSeconds(10));
        var tree = f.Window.FindControl<TreeView>("FileTree")!;
        TreeRow Row() => tree.ItemsSource!.Cast<TreeRow>().SelectMany(root => root.Flatten()).Single(row => row.FullPath == path);
        Assert.Equal("Changed since last commit", Row().GitState);

        fail = true;
        f.Window.RequestGitRefresh();
        await f.Window.GitRefreshWork.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TreeRow.GitUnavailable, Row().GitState);
        Assert.True(Row().IsGitStatusUnavailable);
        Assert.False(Row().HasGitChange);
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();
        Assert.Contains(tree.GetVisualDescendants().OfType<Control>(), control =>
            AutomationProperties.GetName(control) == TreeRow.GitUnavailable && control.IsEffectivelyVisible);
        Assert.Equal(1, warnings);
        f.Window.RequestGitRefresh();
        await f.Window.GitRefreshWork.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1, warnings);

        fail = false;
        changed = false;
        f.Window.RequestGitRefresh();
        await f.Window.GitRefreshWork.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("", Row().GitState);
        Assert.False(Row().IsGitStatusUnavailable);
        Assert.False(Row().HasGitChange);
    }

    [AvaloniaFact]
    public async Task Disposing_the_window_stops_polling_and_cancels_an_inflight_read()
    {
        using var f = new DesktopFixture();
        f.Window.WindowState = WindowState.Minimized;
        await f.WriteAsync("note.md", "note");
        Assert.True(await f.Shell.OpenFolderAsync(f.Docs));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Window.GitStatusReader = async (_, token) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("The read should have been cancelled.");
        };
        f.Window.WindowState = WindowState.Normal;
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        f.Window.Dispose();
        await f.Window.GitRefreshWork.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(f.Window.GitPollingEnabled);
    }

    [AvaloniaFact]
    public async Task Actual_library_markers_and_compare_command_show_committed_disk_and_unsaved_differences_without_writing_git()
    {
        using var f = new DesktopFixture();
        using var gitFiles = new GitFixtureFiles(f.Docs);
        await Git(f.Docs, "init", "--quiet");
        var path = await f.WriteAsync("note.md", "# Committed\n");
        await Git(f.Docs, "add", "note.md");
        await Git(f.Docs, "-c", "user.name=Tern fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgSign=false", "-c", "core.hooksPath=" + Path.Combine(f.Docs, "no-hooks"), "commit", "--quiet", "-m", "Synthetic baseline");
        var indexPath = Path.Combine(f.Docs, ".git", "index");
        var index = await File.ReadAllBytesAsync(indexPath);
        await File.WriteAllTextAsync(path, "# Changed on disk\n");
        var untracked = await f.WriteAsync("new.md", "untracked");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var tree = f.Window.FindControl<TreeView>("FileTree")!;
        IEnumerable<TreeRow> Rows() => tree.ItemsSource!.Cast<TreeRow>().SelectMany(root => root.Flatten());
        var deadline = DateTime.UtcNow.AddSeconds(12);
        while (!Rows().Any(row => row.FullPath == path && row.HasGitChange) && DateTime.UtcNow < deadline)
        { await Task.Delay(25); Dispatcher.UIThread.RunJobs(); f.Window.UpdateLayout(); }
        Assert.Equal("Changed since last commit", Rows().Single(row => row.FullPath == path).GitState);
        Assert.Equal("Untracked in Git", Rows().Single(row => row.FullPath == untracked).GitState);
        Assert.Contains(tree.GetVisualDescendants().OfType<Control>(), control => AutomationProperties.GetName(control) == "Changed since last commit" && control.IsVisible);
        var tab = (await f.Shell.OpenFileAsync(path))!;
        tab.ApplyEdits([TextEdit.Insert(tab.CurrentText.Length, "unsaved addition")]);
        var command = f.Window.RunCommandAsync(CommandIds.GitDiff);
        deadline = DateTime.UtcNow.AddSeconds(10);
        while (!f.Window.OwnedWindows.OfType<GitHistoryWindow>().Any() && DateTime.UtcNow < deadline)
        { await Task.Delay(25); Dispatcher.UIThread.RunJobs(); }
        var dialog = Assert.Single(f.Window.OwnedWindows.OfType<GitHistoryWindow>());
        try
        {
            await dialog.HistoryWork.WaitAsync(TimeSpan.FromSeconds(15));
            await dialog.RevisionWork.WaitAsync(TimeSpan.FromSeconds(15));
            Pump(f);
            dialog.UpdateLayout();
            var diff = Assert.Single(dialog.GetVisualDescendants().OfType<DiffView>());
            Assert.Equal("# Committed\n", diff.LeftSource);
            Assert.Equal("# Changed on disk\nunsaved addition", diff.RightSource);
            await diff.ComparisonWork.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(diff.CanStep);
            Assert.True(dialog.CanMaximize && !dialog.CanMinimize);
            var ownerSize = f.Window.ClientSize;
            var normalWidth = dialog.Width;
            var normalHeight = dialog.Height;
            dialog.WindowState = WindowState.Maximized;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(WindowState.Normal, f.Window.WindowState);
            Assert.Equal(ownerSize, f.Window.ClientSize);
            dialog.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs();
            Assert.InRange(dialog.Width, normalWidth - 2, normalWidth + 2);
            Assert.InRange(dialog.Height, normalHeight - 2, normalHeight + 2);
            Assert.Equal("# Changed on disk\nunsaved addition", diff.RightSource);
        }
        finally { dialog.Close(); await command; }
        Assert.Equal("# Changed on disk\n", await File.ReadAllTextAsync(path));
        Assert.Equal(index, await File.ReadAllBytesAsync(indexPath));
        Assert.True(tab.IsDirty);
    }

    [AvaloniaFact]
    public async Task Library_git_actions_target_the_clicked_file_and_preserve_open_edits_and_disk_files()
    {
        using var f = new DesktopFixture();
        using var gitFiles = new GitFixtureFiles(f.Docs);
        await Git(f.Docs, "init", "--quiet");
        var target = await f.WriteAsync("target.md", "# First\n");
        var other = await f.WriteAsync("other.md", "# Other\n");
        var closed = await f.WriteAsync("closed.md", "# Closed committed\n");
        await Git(f.Docs, "add", "--all");
        await Commit(f.Docs, "First commit");
        await File.WriteAllTextAsync(target, "# Second\n");
        await Git(f.Docs, "add", "target.md");
        await Commit(f.Docs, "Second commit");
        await File.WriteAllTextAsync(closed, "# Closed changed on disk\n");
        var index = await File.ReadAllBytesAsync(Path.Combine(f.Docs, ".git", "index"));
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var targetTab = (await f.Shell.OpenFileAsync(target))!;
        targetTab.ApplyEdits([TextEdit.Insert(targetTab.CurrentText.Length, "Unsaved target\n")]);
        var otherTab = (await f.Shell.OpenFileAsync(other))!;
        await f.Window.ShowNavAsync("Files");
        Pump(f);
        Assert.Single(f.Window.FileTree.Items.OfType<TreeRow>()).IsExpanded = true;
        Pump(f);

        var menu = TreeMenu(f, target);
        ClickMenu(menu, "Git history and changes…");
        await Until(f, () => f.Window.OwnedWindows.OfType<GitHistoryWindow>().Any());
        var history = Assert.Single(f.Window.OwnedWindows.OfType<GitHistoryWindow>());
        try
        {
            await history.HistoryWork.WaitAsync(TimeSpan.FromSeconds(15));
            await history.RevisionWork.WaitAsync(TimeSpan.FromSeconds(15));
            Pump(f);
            var list = Assert.Single(history.GetVisualDescendants().OfType<ListBox>(),
                control => AutomationProperties.GetName(control) == "Git commits");
            Assert.Equal(["Your changes now", "Second commit", "First commit"], list.Items.OfType<GitHistoryEntry>().Select(entry => entry.Subject));
            var historyDiff = Assert.Single(history.GetVisualDescendants().OfType<DiffView>());
            Assert.Equal("# Second\n", historyDiff.LeftSource);
            Assert.Equal("# Second\nUnsaved target\n", historyDiff.RightSource);
            Assert.Same(otherTab, f.Shell.ActiveTab);
            list.SelectedIndex = 2;
            await history.RevisionWork.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal("# First\n", historyDiff.RightSource);
            var compare = Assert.Single(history.GetVisualDescendants().OfType<Button>(), control => control.Name == "GitModeCurrent");
            compare.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(f);
            Assert.Equal("# First\n", historyDiff.LeftSource);
            Assert.Equal("# Second\nUnsaved target\n", historyDiff.RightSource);
            Assert.Same(otherTab, f.Shell.ActiveTab);
        }
        finally { history.Close(); }
        await Until(f, () => !f.Window.OwnedWindows.OfType<GitHistoryWindow>().Any());

        menu = TreeMenu(f, closed);
        ClickMenu(menu, "Git history and changes…");
        await Until(f, () => f.Window.OwnedWindows.OfType<GitHistoryWindow>().Any());
        var changes = Assert.Single(f.Window.OwnedWindows.OfType<GitHistoryWindow>());
        await changes.HistoryWork.WaitAsync(TimeSpan.FromSeconds(15));
        await changes.RevisionWork.WaitAsync(TimeSpan.FromSeconds(15));
        Pump(f);
        var diff = Assert.Single(changes.GetVisualDescendants().OfType<DiffView>());
        Assert.Equal("# Closed committed\n", diff.LeftSource);
        Assert.Equal("# Closed changed on disk\n", diff.RightSource);
        Assert.Equal("File on disk when comparison opened", AutomationProperties.GetName(diff.RightPane));
        changes.Close();
        await Until(f, () => !f.Window.OwnedWindows.OfType<GitHistoryWindow>().Any());
        Assert.Equal(2, f.Shell.Tabs.Count);
        Assert.True(targetTab.IsDirty);
        Assert.Equal("# Second\n", await File.ReadAllTextAsync(target));
        Assert.Equal("# Closed changed on disk\n", await File.ReadAllTextAsync(closed));
        Assert.Equal(index, await File.ReadAllBytesAsync(Path.Combine(f.Docs, ".git", "index")));
    }

    [AvaloniaFact]
    public async Task History_selection_ignores_stale_reads_and_survives_compact_resizing()
    {
        using var f = new DesktopFixture();
        var first = new GitHistoryEntry(new string('a', 40), DateTimeOffset.UtcNow, "Author", "First", "note.md", "Changed", true);
        var second = new GitHistoryEntry(new string('b', 40), DateTimeOffset.UtcNow.AddDays(-1), "Author", "Second", "note.md", "Changed", true);
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new GitHistoryWindow(Path.Combine(f.Docs, "note.md"), "Current", "Current snapshot")
        {
            HistoryReader = (_, _, _) => Task.FromResult(new GitHistoryPage(f.Docs, [first, second], null)),
            RevisionReader = (_, entry, _) => entry == first ? pending.Task : Task.FromResult("Second version")
        };
        try
        {
            window.Show(f.Window);
            await window.HistoryWork.WaitAsync(TimeSpan.FromSeconds(10));
            Pump(f);
            var list = Assert.Single(window.GetVisualDescendants().OfType<ListBox>(), control => AutomationProperties.GetName(control) == "Git commits");
            var compact = Assert.Single(window.GetVisualDescendants().OfType<ComboBox>(), control => AutomationProperties.GetName(control) == "Git commits");
            list.SelectedItem = first;
            list.SelectedItem = second;
            await window.RevisionWork.WaitAsync(TimeSpan.FromSeconds(10));
            var diff = Assert.Single(window.GetVisualDescendants().OfType<DiffView>());
            Assert.Equal("Second version", diff.RightSource);
            pending.SetResult("Stale first version");
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Pump(f);
            Assert.Equal("Second version", diff.RightSource);

            window.Width = 500;
            Pump(f);
            Assert.True(compact.IsVisible);
            Assert.Equal(second, compact.SelectedItem);
            window.Width = 1000;
            Pump(f);
            Assert.True(list.IsVisible);
            var splitter = Assert.Single(window.GetVisualDescendants().OfType<GridSplitter>(), control => control.Name == "PaneSplitter");
            Assert.True(splitter.IsVisible);
            Assert.Equal(second, list.SelectedItem);
        }
        finally { pending.TrySetResult("Stale"); window.Close(); }
    }

    [AvaloniaFact]
    public async Task History_search_and_author_filter_narrow_commits_and_compare_two_versions_is_read_only()
    {
        using var f = new DesktopFixture();
        var a = new GitHistoryEntry(new string('a', 40), DateTimeOffset.UtcNow, "Ana", "Fix heading", "note.md", "Changed", true);
        var b = new GitHistoryEntry(new string('b', 40), DateTimeOffset.UtcNow.AddDays(-1), "Ben", "Add table", "note.md", "Changed", true);
        var window = new GitHistoryWindow(Path.Combine(f.Docs, "note.md"), "Current", "Current snapshot")
        {
            HistoryReader = (_, _, _) => Task.FromResult(new GitHistoryPage(f.Docs, [a, b], null)),
            RevisionReader = (_, entry, _) => Task.FromResult(entry == a ? "Version A" : "Version B")
        };
        try
        {
            window.Show(f.Window);
            await window.HistoryWork.WaitAsync(TimeSpan.FromSeconds(10));
            Pump(f);
            var list = Assert.Single(window.GetVisualDescendants().OfType<ListBox>(), control => AutomationProperties.GetName(control) == "Git commits");
            var search = window.GetVisualDescendants().OfType<TextBox>().First(control => control.PlaceholderText?.StartsWith("Search", StringComparison.Ordinal) == true);
            search.Text = "table";
            Pump(f);
            Assert.Equal([b], list.ItemsSource!.Cast<GitHistoryEntry>());
            search.Text = "";
            Pump(f);
            Assert.Equal(3, list.ItemsSource!.Cast<GitHistoryEntry>().Count());
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), control => Equals(control.Content, "Compare with…") || Equals(control.Content, "Copy commit ID"));

            list.SelectedItem = a;
            await window.RevisionWork.WaitAsync(TimeSpan.FromSeconds(10));
            var diff = Assert.Single(window.GetVisualDescendants().OfType<DiffView>());
            Assert.Equal("Version B", diff.LeftSource);
            Assert.Equal("Version A", diff.RightSource);
        }
        finally { window.Close(); }
    }
    [AvaloniaFact]
    public async Task History_marks_latest_and_created_shows_line_counts_and_opens_the_version_read_only()
    {
        using var f = new DesktopFixture();
        var latest = new GitHistoryEntry(new string('a', 40), DateTimeOffset.UtcNow, "Ana", "Edit", "note.md", "Changed", true);
        var created = new GitHistoryEntry(new string('b', 40), DateTimeOffset.UtcNow.AddDays(-1), "Ben", "Start", "note.md", "Added", true);
        var window = new GitHistoryWindow(Path.Combine(f.Docs, "note.md"), "Current", "Current snapshot")
        {
            HistoryReader = (_, _, _) => Task.FromResult(new GitHistoryPage(f.Docs, [latest, created], null)),
            RevisionReader = (_, entry, _) => Task.FromResult(entry == latest ? "one\ntwo\nthree\n" : "one\n")
        };
        try
        {
            window.Show(f.Window);
            await window.HistoryWork.WaitAsync(TimeSpan.FromSeconds(10));
            Pump(f);
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
            Assert.Contains(texts, text => text == "Latest");
            Assert.Contains(texts, text => text == "Created");
            Assert.Contains(texts, text => text == "✎ Your changes now");
            var open = Assert.Single(window.GetVisualDescendants().OfType<Button>(), control => Equals(control.Content, "Open read-only"));
            var cards = Assert.Single(window.GetVisualDescendants().OfType<ListBox>(), control => AutomationProperties.GetName(control) == "Git commits");
            cards.SelectedIndex = 1;
            await window.RevisionWork.WaitAsync(TimeSpan.FromSeconds(10));
            for (var i = 0; i < 50 && !open.IsEnabled; i++) { await Task.Delay(50); Pump(f); }
            Assert.True(open.IsEnabled);
            var status = window.GetVisualDescendants().OfType<TextBlock>().First(block => AutomationProperties.GetName(block) == "Git history status");
            for (var i = 0; i < 50 && !(status.Text ?? "").Contains('+'); i++) { await Task.Delay(50); Pump(f); }
            Assert.Contains("+2", status.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Closing_history_cancels_the_inflight_git_read()
    {
        using var f = new DesktopFixture();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new GitHistoryWindow(Path.Combine(f.Docs, "note.md"), "Current", "Current snapshot")
        {
            HistoryReader = async (_, _, token) =>
            {
                started.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { cancelled.TrySetResult(); throw; }
                throw new InvalidOperationException("The read should have been canceled.");
            }
        };
        window.Show(f.Window);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        window.Close();
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await window.HistoryWork.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static ContextMenu TreeMenu(DesktopFixture f, string path)
    {
        var container = Assert.Single(f.Window.FileTree.GetVisualDescendants().OfType<TreeViewItem>(),
            item => item.DataContext is TreeRow row && WorkspacePaths.PathsEqual(row.FullPath, path));
        container.BringIntoView();
        Pump(f);
        var host = Assert.Single(container.GetVisualDescendants().OfType<Grid>(), control =>
            control.ContextMenu is not null && control.IsEffectivelyVisible
            && control.FindAncestorOfType<TreeViewItem>() == container);
        var point = host.TranslatePoint(new Point(35, 15), f.Window)!.Value;
        f.Window.MouseDown(point, MouseButton.Right);
        f.Window.MouseUp(point, MouseButton.Right);
        Pump(f);
        Assert.True(host.ContextMenu!.IsOpen,
            $"The file menu did not open at {point}; row {container.Bounds}, host {host.Bounds}, tree {f.Window.FileTree.Bounds}.");
        return host.ContextMenu;
    }

    private static void ClickMenu(ContextMenu menu, string title)
    {
        var git = Assert.Single(menu.Items.OfType<MenuItem>(), candidate => Equals(candidate.Header, "Git"));
        Assert.True(git.IsEnabled);
        var item = Assert.Single(git.Items.OfType<MenuItem>(), candidate => Equals(candidate.Header, title));
        Assert.True(item.IsEnabled);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
    }

    private static async Task Until(DesktopFixture f, Func<bool> ready)
    {
        for (var attempt = 0; attempt < 300 && !ready(); attempt++)
        { await Task.Delay(20, TestContext.Current.CancellationToken); Pump(f); }
        Assert.True(ready(), f.Shell.StatusMessage);
    }

    private static void Pump(DesktopFixture f)
    { f.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); f.Window.UpdateLayout(); }

    private static async Task Git(string root, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("-C"); start.ArgumentList.Add(root);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await Task.WhenAll(output, error, process.WaitForExitAsync(timeout.Token));
        Assert.True(process.ExitCode == 0, await error);
    }

    private static Task Commit(string root, string subject) =>
        Git(root, "-c", "user.name=Tern fixture", "-c", "user.email=fixture@example.invalid",
            "-c", "commit.gpgSign=false", "-c", "core.hooksPath=" + Path.Combine(root, "no-hooks"),
            "commit", "--quiet", "-m", subject);

    private sealed class GitFixtureFiles(string root) : IDisposable
    {
        public void Dispose()
        {
            var git = Path.Combine(root, ".git");
            if (!Directory.Exists(git)) return;
            foreach (var file in Directory.EnumerateFiles(git, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, File.GetAttributes(file) & ~FileAttributes.ReadOnly);
        }
    }
}
