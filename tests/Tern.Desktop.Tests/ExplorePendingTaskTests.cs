using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Tern.App.Knowledge;
using Tern.App.Shell;
using Tern.Desktop.Services;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed partial class AIWritingWorkflowTests
{
    [AvaloniaFact]
    public async Task Explore_close_rechecks_a_question_edited_after_flush_before_the_posted_close()
    {
        using var f = Fixture((_, _) => Task.FromResult(Reply("Never sent")));
        f.Window.ShowKnowledgeAssistant();
        var window = Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>());
        var question = Find<TextBox>(window.Assistant, "Your question");
        try
        {
            window.Close();
            question.Text = "Keep this last-moment question";
            Pump(f.Window);
            Assert.Same(window, Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>()));
            Assert.Equal("Keep this last-moment question", question.Text);
            Assert.Contains("Open a folder", Find<TextBlock>(window.Assistant, "Explore task status").Text);
        }
        finally
        {
            question.Text = "";
            window.Close();
            await Until(() => !f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>().Any());
        }
    }

    [AvaloniaFact]
    public async Task Explore_close_saves_edits_made_after_a_successful_checkpoint()
    {
        using var f = Fixture((_, _) => Task.FromResult(Reply("Never sent")));
        var path = await f.WriteAsync("close-checkpoint/note.md", "# Notes");
        Assert.True(await f.Shell.PromoteFolderAsync(Path.GetDirectoryName(path)!));
        f.Window.ShowKnowledgeAssistant();
        var window = Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>());
        var question = Find<TextBox>(window.Assistant, "Your question");
        await Until(() => question.IsEnabled);
        question.Text = "Before closing";
        Assert.True(await window.Assistant.FlushPendingAsync());
        window.Close();
        question.Text = "The final question";
        await Until(() => !f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>().Any());
        var stored = await new ExploreTaskStore(f.Shell.Paths.SettingsDirectory)
            .LoadAsync(f.Shell.Workspace!.Root, privateWorkspace: false);
        Assert.Equal("The final question", stored?.Question);
    }

    [AvaloniaFact]
    public async Task Repeated_explore_close_requests_keep_edits_made_while_checkpointing()
    {
        using var f = Fixture((_, _) => Task.FromResult(Reply("Never sent")));
        var path = await f.WriteAsync("close-concurrent/note.md", "# Notes");
        Assert.True(await f.Shell.PromoteFolderAsync(Path.GetDirectoryName(path)!));
        f.Window.ShowKnowledgeAssistant();
        var window = Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>());
        var question = Find<TextBox>(window.Assistant, "Your question");
        await Until(() => question.IsEnabled);
        var store = ExploreTaskStore.For(f.Shell);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var blocked = 0;
        store.CheckpointPhase = phase =>
        {
            if (phase != "published-before-prune" || Interlocked.Exchange(ref blocked, 1) != 0) return;
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test did not release checkpoint writing.");
        };
        try
        {
            question.Text = "First question";
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            window.Close();
            window.Close();
            question.Text = "Changed while closing";
            release.Set();
            await Until(() => !f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>().Any());
            Assert.Equal("Changed while closing",
                (await new ExploreTaskStore(f.Shell.Paths.SettingsDirectory).LoadAsync(f.Shell.Workspace!.Root, false))?.Question);
        }
        finally { release.Set(); store.CheckpointPhase = null; }
    }

    [AvaloniaFact]
    public async Task Explore_reopens_typed_work_without_sending_and_Done_starts_clean()
    {
        var calls = 0;
        using var f = Fixture((_, _) => { calls++; return Task.FromResult(Reply("Never sent")); });
        var path = await f.WriteAsync("pending/note.md", "# Pending\nA useful note.");
        Assert.True(await f.Shell.PromoteFolderAsync(Path.GetDirectoryName(path)!));
        f.Window.ShowKnowledgeAssistant();
        var window = Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>());
        var question = Find<TextBox>(window.Assistant, "Your question");
        await Until(() => question.IsEnabled);
        question.Text = "What is the current project decision?";
        window.Close();
        await Until(() => !f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>().Any());
        f.Window.ShowKnowledgeAssistant();
        var reopened = Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>());
        Assert.NotSame(window, reopened);
        await Until(() => Find<TextBox>(reopened.Assistant, "Your question").Text == "What is the current project decision?");
        Assert.Equal("What is the current project decision?", Find<TextBox>(reopened.Assistant, "Your question").Text);
        Assert.True(Find<Button>(reopened.Assistant, "Find my notes").IsVisible);
        Assert.Equal(0, calls);
        Click(Find<Button>(reopened.Assistant, "Done with this task"));
        reopened.Close();
        await Until(() => !f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>().Any());
        f.Window.ShowKnowledgeAssistant();
        var clean = Assert.Single(KnowledgePanels(f.Window));
        await Until(() => Find<TextBox>(clean, "Your question").IsEnabled);
        Assert.Empty(Find<TextBox>(clean, "Your question").Text ?? "");
        Assert.Equal(0, calls);
    }

    [AvaloniaFact]
    public async Task Report_edits_survive_Back_share_and_window_reopening_with_a_full_preview()
    {
        var (f, panel) = await OpenTwoNotes();
        using (f)
        {
            await GetAnswer(panel);
            await PrepareReport(panel, "Save as PDF");
            Find<TextBox>(panel, "Report recommendation").Text = "Keep the reviewed wording.";
            ExpandReportDetails(panel);
            Find<TextBox>(panel, "Report conditions").Text = "QA must sign off first.";
            Find<TextBox>(panel, "Report next action").Text = "Ask QA to confirm readiness.";
            Find<TextBox>(panel, "Report key findings").Text = string.Join('\n', Enumerable.Range(1, 10).Select(index => "Reviewed finding " + index));
            Assert.Contains("Reviewed finding 10", panel.CurrentReportMarkdown);
            Assert.Contains("Keep the reviewed wording.", panel.CurrentReportMarkdown);
            Find<CheckBox>(panel, "Report reviewed").IsChecked = true;
            Find<TextBox>(panel, "Report final assessment").Text = "Readiness remains conditional.";
            Assert.False(Find<CheckBox>(panel, "Report reviewed").IsChecked);
            Click(Find<Button>(panel, "Back"));
            await PrepareReport(panel, "Save as PDF");
            Assert.Equal("Keep the reviewed wording.", Find<TextBox>(panel, "Report recommendation").Text);
            Assert.Equal("QA must sign off first.", Find<TextBox>(panel, "Report conditions").Text);
            Assert.Contains("Reviewed finding 10", Find<TextBox>(panel, "Report key findings").Text);

            var oldWindow = Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>());
            oldWindow.Close();
            await Until(() => !f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>().Any());
            f.Window.ShowKnowledgeAssistant();
            var restored = Assert.Single(KnowledgePanels(f.Window));
            Assert.NotSame(panel, restored);
            await Until(() => Find<Button>(restored, "Finish report").IsVisible);
            Assert.True(Find<Button>(restored, "Finish report").IsVisible);
            Assert.Equal("Keep the reviewed wording.", Find<TextBox>(restored, "Report recommendation").Text);
            ExpandReportDetails(restored);
            Assert.Equal("Ask QA to confirm readiness.", Find<TextBox>(restored, "Report next action").Text);
            Assert.Contains("Readiness remains conditional.", restored.CurrentReportMarkdown);
            Assert.False(Find<CheckBox>(restored, "Report reviewed").IsChecked);
        }
    }

    [AvaloniaFact]
    public async Task Closing_an_inflight_answer_restores_interrupted_choices_without_accepting_a_late_reply()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var f = Fixture(async (request, token) =>
        {
            calls++;
            var text = SentText(await request.Content!.ReadAsStringAsync(token));
            if (HasPurpose(text, Tern.App.AIPurpose.Report)) { requested.TrySetResult(); return await pending.Task; }
            return Reply("""{"terms":[],"questions":[],"notes":[]}""");
        });
        var path = await f.WriteAsync("interrupted/launch.md", "# Launch\nThe project launch is in April.");
        Assert.True(await f.Shell.PromoteFolderAsync(Path.GetDirectoryName(path)!));
        f.Shell.Settings.KnowledgeAllowRemote = true;
        f.Window.ShowKnowledgeAssistant();
        var first = Assert.Single(KnowledgePanels(f.Window));
        Find<TextBox>(first, "Your question").Text = "When is the project launch?";
        Click(Find<Button>(first, "Find my notes"));
        await Until(() => Find<Button>(first, "Get my answer").IsVisible && !Find<Button>(first, "Cancel").IsEnabled);
        Click(Find<Button>(first, "Get my answer"));
        await requested.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>()).Close();
        var before = calls;
        await Until(() => !f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>().Any());
        f.Window.ShowKnowledgeAssistant();
        var restored = Assert.Single(KnowledgePanels(f.Window));
        Assert.NotSame(first, restored);
        await Until(() => Find<Button>(restored, "Retry interrupted step").IsVisible);
        Assert.True(Find<Button>(restored, "Get my answer").IsVisible);
        Assert.True(Find<Button>(restored, "Retry interrupted step").IsVisible);
        Assert.Equal(before, calls);
        pending.SetResult(Reply("""{"title":"Launch report","hasDecision":false,"headline":"When is the launch?","recommendation":"The documented project launch is in April.","findings":[{"title":"Launch date","kind":"Fact","detail":"The project launch is in April.","evidenceIds":[1]}],"evidence":[{"id":1,"sourceId":1,"fact":"The project launch is in April.","quote":"The project launch is in April."}]}"""));
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Pump(f.Window);
        Assert.False(Find<Button>(restored, "Share this answer").IsVisible);
        Assert.Equal(before, calls);
    }

    [AvaloniaFact]
    public async Task Workspace_switches_restore_only_their_own_question_without_AI()
    {
        var calls = 0;
        using var f = Fixture((_, _) => { calls++; return Task.FromResult(Reply("Never sent")); });
        var first = Path.GetDirectoryName(await f.WriteAsync("scope-a/note.md", "# A"))!;
        var second = Path.GetDirectoryName(await f.WriteAsync("scope-b/note.md", "# B"))!;
        Assert.True(await f.Shell.PromoteFolderAsync(first));
        Assert.True(await f.Shell.PromoteFolderAsync(second));
        f.Window.ShowKnowledgeAssistant();
        var panel = Assert.Single(KnowledgePanels(f.Window));
        var scope = Find<ComboBox>(panel, "Search in");
        scope.SelectedItem = f.Shell.OpenWorkspaces.Single(root => root.Root == first);
        await Until(() => ReferenceEquals(scope.SelectedItem, f.Shell.OpenWorkspaces.Single(root => root.Root == first))
            && Find<TextBox>(panel, "Your question").IsEnabled);
        Find<TextBox>(panel, "Your question").Text = "Question for workspace A";
        scope.SelectedItem = f.Shell.OpenWorkspaces.Single(root => root.Root == second);
        await Until(() => ReferenceEquals(scope.SelectedItem, f.Shell.OpenWorkspaces.Single(root => root.Root == second))
            && Find<TextBox>(panel, "Your question").IsEnabled);
        Assert.Empty(Find<TextBox>(panel, "Your question").Text ?? "");
        Find<TextBox>(panel, "Your question").Text = "Question for workspace B";
        scope.SelectedItem = f.Shell.OpenWorkspaces.Single(root => root.Root == first);
        await Until(() => ReferenceEquals(scope.SelectedItem, f.Shell.OpenWorkspaces.Single(root => root.Root == first))
            && Find<TextBox>(panel, "Your question").Text == "Question for workspace A");
        Assert.Equal("Question for workspace A", Find<TextBox>(panel, "Your question").Text);
        scope.SelectedItem = f.Shell.OpenWorkspaces.Single(root => root.Root == second);
        await Until(() => ReferenceEquals(scope.SelectedItem, f.Shell.OpenWorkspaces.Single(root => root.Root == second))
            && Find<TextBox>(panel, "Your question").Text == "Question for workspace B");
        Assert.Equal("Question for workspace B", Find<TextBox>(panel, "Your question").Text);
        Assert.Equal(0, calls);
    }

    [AvaloniaFact]
    public async Task Switching_while_a_saved_task_is_loading_does_not_remove_that_task()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = Fixture((_, _) => Task.FromResult(Reply("Never sent")));
        var firstPath = Path.GetDirectoryName(await f.WriteAsync("loading-a/note.md", "# A"))!;
        var secondPath = Path.GetDirectoryName(await f.WriteAsync("loading-b/note.md", "# B"))!;
        Assert.True(await f.Shell.PromoteFolderAsync(firstPath));
        Assert.True(await f.Shell.PromoteFolderAsync(secondPath));
        var first = f.Shell.OpenWorkspaces.Single(root => root.Root == firstPath);
        var second = f.Shell.OpenWorkspaces.Single(root => root.Root == secondPath);
        Assert.True(f.Shell.SelectWorkspace(first));
        var store = ExploreTaskStore.For(f.Shell);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = first.Root, Question = "Existing task in A" }, false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        store.CheckpointPhase = phase =>
        {
            if (phase != "loaded") return;
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test did not release checkpoint loading.");
        };
        try
        {
            f.Window.ShowKnowledgeAssistant();
            var panel = Assert.Single(KnowledgePanels(f.Window));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(Find<TextBox>(panel, "Your question").IsEnabled);
            Find<ComboBox>(panel, "Search in").SelectedItem = second;
            release.Set();
            await Until(() => ReferenceEquals(Find<ComboBox>(panel, "Search in").SelectedItem, second)
                && Find<TextBox>(panel, "Your question").IsEnabled);
            Assert.True(await store.FlushPendingAsync());
            Assert.Equal("Existing task in A", (await new ExploreTaskStore(f.Shell.Paths.SettingsDirectory)
                .LoadAsync(first.Root, false, TestContext.Current.CancellationToken))?.Question);
        }
        finally { release.Set(); store.CheckpointPhase = null; }
    }

    [AvaloniaFact]
    public async Task An_unscoped_question_is_kept_when_a_folder_is_opened()
    {
        var calls = 0;
        using var f = Fixture((_, _) => { calls++; return Task.FromResult(Reply("Never sent")); });
        await f.WriteAsync("note.md", "# Notes");
        f.Window.ShowKnowledgeAssistant();
        var window = Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>());
        var question = Find<TextBox>(window.Assistant, "Your question");
        question.Text = "Keep this question when I choose a folder";
        Assert.False(await window.Assistant.FlushPendingAsync());
        Assert.Equal("Keep this question when I choose a folder", question.Text);
        Assert.Contains("Open a folder", Find<TextBlock>(window.Assistant, "Explore task status").Text);

        Assert.True(await f.Shell.OpenFolderAsync(f.Docs));
        await Until(() => question.IsEnabled && ReferenceEquals(Find<ComboBox>(window.Assistant, "Search in").SelectedItem, f.Shell.Workspace));
        Assert.Equal("Keep this question when I choose a folder", question.Text);
        Assert.True(await window.Assistant.FlushPendingAsync());
        var stored = await ExploreTaskStore.For(f.Shell).LoadAsync(f.Docs, false, TestContext.Current.CancellationToken);
        Assert.Equal(question.Text, stored?.Question);
        Assert.Equal(0, calls);
    }

    [AvaloniaFact]
    public async Task Unreadable_saved_task_requires_a_choice_and_setting_it_aside_keeps_its_bytes()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = Fixture((_, _) => Task.FromResult(Reply("Never sent")));
        await f.WriteAsync("note.md", "# Notes");
        Assert.True(await f.Shell.PromoteFolderAsync(f.Docs));
        var store = ExploreTaskStore.For(f.Shell);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = f.Docs, Question = "Earlier question" }, false);
        var file = store.FileFor(f.Docs);
        var corrupted = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);
        corrupted[^1] ^= 1;
        await File.WriteAllBytesAsync(file, corrupted, TestContext.Current.CancellationToken);

        f.Window.ShowKnowledgeAssistant();
        var window = Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>());
        var panel = window.Assistant;
        var resolve = Find<Button>(panel, "Resolve unreadable Explore task");
        await Until(() => resolve.IsVisible && resolve.IsEnabled);
        var question = Find<TextBox>(panel, "Your question");
        question.Text = "Keep my new question";
        Assert.False(await panel.FlushPendingAsync());
        Assert.Equal(corrupted, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));

        Click(resolve);
        await Until(() => window.OwnedWindows.OfType<PromptWindow>().Any());
        var prompt = Assert.Single(window.OwnedWindows.OfType<PromptWindow>());
        Assert.True(Find<Button>(prompt, "Keep older copy").IsDefault);
        Click(Find<Button>(prompt, "Keep older copy"));
        await Until(() => !window.OwnedWindows.OfType<PromptWindow>().Any());
        Assert.Equal("Keep my new question", question.Text);
        Assert.Equal(corrupted, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));

        Click(resolve);
        await Until(() => window.OwnedWindows.OfType<PromptWindow>().Any());
        Click(Find<Button>(Assert.Single(window.OwnedWindows.OfType<PromptWindow>()), "Set aside older copy"));
        await Until(() => !resolve.IsVisible);
        Assert.True(await panel.FlushPendingAsync());
        var backup = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + ".unreadable-*.bin"));
        Assert.Equal(corrupted, await File.ReadAllBytesAsync(backup, TestContext.Current.CancellationToken));
        Assert.Equal("Keep my new question", (await new ExploreTaskStore(f.Shell.Paths.SettingsDirectory)
            .LoadAsync(f.Docs, false, TestContext.Current.CancellationToken))?.Question);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Retrying_a_repaired_saved_task_requires_a_choice_before_replacing_current_work(bool keepCurrent)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = Fixture((_, _) => Task.FromResult(Reply("Never sent")));
        await f.WriteAsync("note.md", "# Notes");
        Assert.True(await f.Shell.PromoteFolderAsync(f.Docs));
        var store = ExploreTaskStore.For(f.Shell);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = f.Docs, Question = "Earlier question" }, false);
        var file = store.FileFor(f.Docs);
        var original = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);
        var damaged = original.ToArray();
        damaged[^1] ^= 1;
        await File.WriteAllBytesAsync(file, damaged, TestContext.Current.CancellationToken);
        f.Window.ShowKnowledgeAssistant();
        var window = Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>());
        var panel = window.Assistant;
        var resolve = Find<Button>(panel, "Resolve unreadable Explore task");
        await Until(() => resolve.IsVisible && resolve.IsEnabled);
        var question = Find<TextBox>(panel, "Your question");
        question.Text = "Current question";
        Assert.False(await panel.FlushPendingAsync());
        await File.WriteAllBytesAsync(file, original, TestContext.Current.CancellationToken);

        Click(resolve);
        await Until(() => window.OwnedWindows.OfType<PromptWindow>().Any());
        Click(Find<Button>(Assert.Single(window.OwnedWindows.OfType<PromptWindow>()), "Retry opening"));
        await Until(() => window.OwnedWindows.OfType<PromptWindow>().Any(prompt => prompt.Title == "Choose an Explore task"));
        Assert.Equal("Current question", question.Text);
        Assert.Equal(original, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        var prompt = Assert.Single(window.OwnedWindows.OfType<PromptWindow>());
        Assert.True(Find<Button>(prompt, "Decide later").IsDefault);
        Click(Find<Button>(prompt, keepCurrent ? "Keep current question" : "Open saved task"));
        var expected = keepCurrent ? "Current question" : "Earlier question";
        await Until(() => !window.OwnedWindows.OfType<PromptWindow>().Any()
            && !Find<Button>(panel, "Choose which Explore task to keep").IsVisible && question.Text == expected);
        Assert.True(await panel.FlushPendingAsync());
        Assert.Equal(expected, (await new ExploreTaskStore(f.Shell.Paths.SettingsDirectory)
            .LoadAsync(f.Docs, false, TestContext.Current.CancellationToken))?.Question);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Choosing_a_folder_with_a_saved_task_requires_an_explicit_choice(bool keepCurrent)
    {
        if (!OperatingSystem.IsWindows()) return;
        var calls = 0;
        using var f = Fixture((_, _) => { calls++; return Task.FromResult(Reply("Never sent")); });
        await f.WriteAsync("note.md", "# Notes");
        var store = ExploreTaskStore.For(f.Shell);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = f.Docs, Question = "Earlier saved question" }, false);
        f.Window.ShowKnowledgeAssistant();
        var window = Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>());
        var question = Find<TextBox>(window.Assistant, "Your question");
        question.Text = "New unscoped question";

        Assert.True(await f.Shell.OpenFolderAsync(f.Docs));
        await Until(() => window.OwnedWindows.OfType<PromptWindow>().Any());
        var prompt = Assert.Single(window.OwnedWindows.OfType<PromptWindow>());
        Assert.True(Find<Button>(prompt, "Decide later").IsDefault);
        Click(Find<Button>(prompt, "Decide later"));
        await Until(() => !window.OwnedWindows.OfType<PromptWindow>().Any()
            && Find<Button>(window.Assistant, "Choose which Explore task to keep").IsEnabled);
        Assert.Equal("New unscoped question", question.Text);
        Assert.Equal("Earlier saved question", (await new ExploreTaskStore(f.Shell.Paths.SettingsDirectory)
            .LoadAsync(f.Docs, false, TestContext.Current.CancellationToken))?.Question);
        Assert.False(await window.Assistant.FlushPendingAsync());
        Assert.False(await f.Shell.CloseWorkspaceAsync(f.Shell.Workspace));

        Click(Find<Button>(window.Assistant, "Choose which Explore task to keep"));
        await Until(() => window.OwnedWindows.OfType<PromptWindow>().Any());
        prompt = Assert.Single(window.OwnedWindows.OfType<PromptWindow>());
        Click(Find<Button>(prompt, keepCurrent ? "Keep current question" : "Open saved task"));
        var expected = keepCurrent ? "New unscoped question" : "Earlier saved question";
        await Until(() => !window.OwnedWindows.OfType<PromptWindow>().Any()
            && !Find<Button>(window.Assistant, "Choose which Explore task to keep").IsVisible && question.Text == expected);
        Assert.Equal(expected, question.Text);
        Assert.True(await window.Assistant.FlushPendingAsync());
        Assert.Equal(expected, (await new ExploreTaskStore(f.Shell.Paths.SettingsDirectory)
            .LoadAsync(f.Docs, false, TestContext.Current.CancellationToken))?.Question);
        Assert.Equal(0, calls);
    }

    [AvaloniaFact]
    public async Task A_programmatic_edit_during_loading_does_not_overwrite_the_saved_task_without_a_choice()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = Fixture((_, _) => Task.FromResult(Reply("Never sent")));
        await f.WriteAsync("note.md", "# Notes");
        Assert.True(await f.Shell.PromoteFolderAsync(f.Docs));
        var store = ExploreTaskStore.For(f.Shell);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = f.Docs, Question = "Saved task" }, false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        store.CheckpointPhase = phase =>
        {
            if (phase != "loaded") return;
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test did not release checkpoint loading.");
        };
        try
        {
            f.Window.ShowKnowledgeAssistant();
            var window = Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>());
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var question = Find<TextBox>(window.Assistant, "Your question");
            Assert.False(question.IsEnabled);
            question.Text = "Question changed while loading";
            release.Set();
            await Until(() => window.OwnedWindows.OfType<PromptWindow>().Any());
            Assert.Equal("Question changed while loading", question.Text);
            Assert.Equal("Saved task", (await new ExploreTaskStore(f.Shell.Paths.SettingsDirectory)
                .LoadAsync(f.Docs, false, TestContext.Current.CancellationToken))?.Question);
            Click(Find<Button>(Assert.Single(window.OwnedWindows.OfType<PromptWindow>()), "Open saved task"));
            await Until(() => !window.OwnedWindows.OfType<PromptWindow>().Any() && question.Text == "Saved task"
                && !Find<Button>(window.Assistant, "Choose which Explore task to keep").IsVisible);
            Assert.Equal("Saved task", question.Text);
            Assert.True(await window.Assistant.FlushPendingAsync());
        }
        finally { release.Set(); store.CheckpointPhase = null; }
    }

    [AvaloniaFact]
    public async Task Closing_Tern_requires_explicit_discard_of_private_tasks_even_after_their_windows_and_workspaces_close()
    {
        var calls = 0;
        using var f = Fixture((_, _) => { calls++; return Task.FromResult(Reply("Never sent")); });
        await f.WriteAsync("private/note.md", "# Notes");
        var root = Path.Combine(f.Docs, "private");
        Assert.True(await f.Shell.PromoteFolderAsync(root));
        Assert.True(await f.Shell.SetWorkspacePrivateAsync(f.Shell.Workspace!, true));
        f.Window.ShowKnowledgeAssistant();
        var window = Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>());
        var question = Find<TextBox>(window.Assistant, "Your question");
        await Until(() => question.IsEnabled);
        question.Text = "Private work must not disappear without a choice";
        Assert.True(await window.Assistant.FlushPendingAsync());
        var store = ExploreTaskStore.For(f.Shell);
        Assert.Equal(1, store.ExitSnapshot().PrivateTasks);
        Assert.False(File.Exists(store.FileFor(root)));
        window.Close();
        await Until(() => !f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>().Any());
        Assert.True(await f.Shell.CloseWorkspaceAsync(f.Shell.Workspace));

        f.Window.Close();
        await Until(() => f.Window.OwnedWindows.OfType<PromptWindow>().Any(prompt => prompt.Title == "Close private Explore tasks?"));
        var prompt = Assert.Single(f.Window.OwnedWindows.OfType<PromptWindow>());
        Assert.True(Find<Button>(prompt, "Keep Tern open").IsDefault);
        Click(Find<Button>(prompt, "Keep Tern open"));
        await Until(() => !f.Window.OwnedWindows.OfType<PromptWindow>().Any());
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();
        Assert.True(f.Window.IsVisible);
        Assert.Equal("Private work must not disappear without a choice",
            (await store.LoadAsync(root, true, TestContext.Current.CancellationToken))?.Question);
        Assert.False(File.Exists(store.FileFor(root)));

        f.Window.Close();
        await Until(() => f.Window.OwnedWindows.OfType<PromptWindow>().Any(prompt => prompt.Title == "Close private Explore tasks?"));
        Click(Find<Button>(Assert.Single(f.Window.OwnedWindows.OfType<PromptWindow>()), "Close and discard"));
        await Until(() => !f.Window.IsVisible);
        Assert.False(File.Exists(store.FileFor(root)));
        Assert.Equal(0, calls);
    }

    [AvaloniaFact]
    public async Task A_private_task_changed_during_the_exit_prompt_keeps_Tern_open()
    {
        using var f = Fixture((_, _) => Task.FromResult(Reply("Never sent")));
        var root = Path.Combine(f.Docs, "private");
        Directory.CreateDirectory(root);
        var store = ExploreTaskStore.For(f.Shell);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Earlier private task" }, true);

        f.Window.Close();
        await Until(() => f.Window.OwnedWindows.OfType<PromptWindow>().Any(prompt => prompt.Title == "Close private Explore tasks?"));
        var prompt = Assert.Single(f.Window.OwnedWindows.OfType<PromptWindow>());
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Changed while confirming" }, true);
        Click(Find<Button>(prompt, "Close and discard"));
        await Until(() => f.Window.IsVisible && f.Shell.StatusMessage.Contains("changed while Tern was closing", StringComparison.Ordinal));
        Assert.Equal("Changed while confirming", (await store.LoadAsync(root, true, TestContext.Current.CancellationToken))?.Question);
        Assert.False(File.Exists(store.FileFor(root)));
    }

    [AvaloniaFact]
    public async Task Disposing_the_shell_releases_private_tasks_and_fails_queued_checkpoint_work()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = Fixture((_, _) => Task.FromResult(Reply("Never sent")));
        f.Window.Close();
        await Until(() => !f.Window.IsVisible);
        var store = ExploreTaskStore.For(f.Shell);
        var publicRoot = Path.Combine(f.Docs, "public");
        var privateRoot = Path.Combine(f.Docs, "private");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        store.CheckpointPhase = phase =>
        {
            if (phase != "published-before-prune") return;
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test did not release checkpoint publication.");
        };
        var active = store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = publicRoot, Question = "Publishing" }, false);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var queued = store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = privateRoot, Question = "Private work" }, true);
            Assert.Equal(1, store.ExitSnapshot().PrivateTasks);
            f.Shell.Dispose();
            await Assert.ThrowsAsync<ObjectDisposedException>(() => queued);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => active);
            Assert.Equal(0, store.ResidentTaskCount);
            Assert.Equal(0, store.ExitSnapshot().PrivateTasks);
            Assert.False(File.Exists(store.FileFor(privateRoot)));
            Assert.Throws<ObjectDisposedException>(() => store.Load(privateRoot, true));
        }
        finally { release.Set(); store.CheckpointPhase = null; }
        await Until(() => store.ResidentEstimatedBytes == 0);
    }

    [AvaloniaFact]
    public async Task Oversized_report_remains_visible_when_switching_or_closing_its_workspace()
    {
        var (f, panel) = await OpenTwoNotes();
        using (f)
        {
            await GetAnswer(panel);
            await PrepareReport(panel, "Save as PDF");
            var first = f.Shell.Workspace!;
            var secondPath = Path.GetDirectoryName(await f.WriteAsync("other-scope/note.md", "# Other"))!;
            Assert.True(await f.Shell.PromoteFolderAsync(secondPath));
            var second = f.Shell.Workspace!;
            var conditions = string.Join('\n', Enumerable.Range(1, 257).Select(index => "Condition " + index));
            ExpandReportDetails(panel);
            var field = Find<TextBox>(panel, "Report conditions");
            field.Text = conditions;
            var scope = Find<ComboBox>(panel, "Search in");

            scope.SelectedItem = second;
            await Until(() => ReferenceEquals(scope.SelectedItem, first));
            Assert.Equal(conditions, field.Text);
            Assert.False(await f.Shell.CloseWorkspaceAsync(first));
            Assert.Contains(first, f.Shell.OpenWorkspaces);
            Assert.Equal(conditions, field.Text);

            // Explicit Done discards the unfinished Explore task so the workspace can close.
            Click(Find<Button>(panel, "Done with this task"));
            Assert.True(await f.Shell.CloseWorkspaceAsync(first));
        }
    }

    [AvaloniaFact]
    public async Task An_edit_during_the_full_report_check_prevents_saving_the_older_report()
    {
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var complete = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var checks = 0;
        using var f = Fixture(async (request, token) =>
        {
            var text = SentText(await request.Content!.ReadAsStringAsync(token));
            if (HasPurpose(text, Tern.App.AIPurpose.ReportCheck))
            {
                if (++checks == 1) return Reply("""{"unsupported":[]}""");
                checking.TrySetResult(); return await complete.Task;
            }
            return await AnswerOrReport(request, TwoSourceAnswer, token);
        });
        var path = await f.WriteAsync("editing/launch-plan.md", "# Launch plan\n\nWe decided the project launch is on 14 April.");
        await f.WriteAsync("editing/qa.md", "# QA\n\nThe project launch needs QA sign-off first.");
        Assert.True(await f.Shell.PromoteFolderAsync(Path.GetDirectoryName(path)!));
        f.Shell.Settings.KnowledgeAllowRemote = true;
        f.Window.ShowKnowledgeAssistant();
        var panel = Assert.Single(KnowledgePanels(f.Window));
        Find<TextBox>(panel, "Your question").Text = "What did we decide about the project launch?";
        Click(Find<Button>(panel, "Find my notes"));
        await Until(() => Find<Button>(panel, "Get my answer").IsVisible && !Find<Button>(panel, "Cancel").IsEnabled);
        await GetAnswer(panel);
        await PrepareReport(panel, "Save as PDF");
        var output = Path.Combine(f.AppData, "must-not-save.pdf");
        panel.PickPdfPath = _ => Task.FromResult<string?>(output);
        Find<TextBox>(panel, "Report recommendation").Text = "Review the documented launch date before proceeding.";
        Find<CheckBox>(panel, "Report reviewed").IsChecked = true;
        Click(Find<Button>(panel, "Finish report"));
        await checking.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var recommendation = Find<TextBox>(panel, "Report recommendation");
        Assert.False(recommendation.IsEnabled);
        // Programmatic edits must invalidate the captured report too; disabling the control alone is not a guard.
        recommendation.Text = "My newer reviewed wording must survive.";
        complete.SetResult(Reply("""{"unsupported":[]}"""));
        await Until(() => !Find<Button>(panel, "Cancel").IsEnabled);
        Assert.False(File.Exists(output));
        Assert.Equal("My newer reviewed wording must survive.", recommendation.Text);
        Assert.Contains("My newer reviewed wording must survive.", panel.CurrentReportMarkdown);
        Assert.False(Find<CheckBox>(panel, "Report reviewed").IsChecked);
        Assert.Equal(2, checks);
    }

    [Fact]
    public void Checkpoint_authentication_rejects_wrong_scope_outside_sources_and_invalid_identity_or_stage()
    {
        using var folder = new ReviewFolder();
        var task = new ExploreTaskCheckpoint { WorkspaceRoot = folder.Path, Question = "Keep my current question" };
        Assert.True(task.ValidFor(folder.Path));
        Assert.False((task with { TaskId = Guid.Empty }).ValidFor(folder.Path));
        Assert.False((task with { Stage = 99 }).ValidFor(folder.Path));
        Assert.False((task with { Choices = null! }).ValidFor(folder.Path));
        Assert.False((task with { Question = null! }).ValidFor(folder.Path));
        Assert.False((task with { Choices = [null!] }).ValidFor(folder.Path));
        Assert.False((task with { ReportIssues = null! }).ValidFor(folder.Path));
        var report = new Tern.Export.DecisionReport { Title = "T", Question = "Q", Date = "D", Headline = "H", Recommendation = "R" };
        Assert.True((task with { Draft = new(report, []) }).ValidFor(folder.Path));
        Assert.True((task with { Draft = new(report, []), ReportIssues = ["A specific check issue"], ReportIssuesKey = ExploreTaskCheckpoint.ReportKey(report) }).ValidFor(folder.Path));
        Assert.False((task with { Draft = new(report, []), ReportIssues = ["A specific check issue"], ReportIssuesKey = "invalid" }).ValidFor(folder.Path));
        Assert.False((task with { Draft = new(null!, []) }).ValidFor(folder.Path));
        Assert.False((task with { Draft = new(report with { Findings = null! }, []) }).ValidFor(folder.Path));
        Assert.False((task with { Draft = new(report with { Reasons = [null!] }, []) }).ValidFor(folder.Path));
        Assert.False((task with { Draft = new(report, null!) }).ValidFor(folder.Path));
        Assert.False((task with { WorkspaceRoot = Path.GetDirectoryName(folder.Path)! }).ValidFor(folder.Path));
        var source = new KnowledgeSource(1, folder.Path, Path.Combine(Path.GetDirectoryName(folder.Path)!, "outside.md"), "../outside.md", "Outside", null, 1, "", "digest", []);
        Assert.False((task with { Choices = [new(source, true)] }).ValidFor(folder.Path));
    }

    [Fact]
    public void Checkpoint_source_policy_revision_is_optional_but_validated_and_counted()
    {
        using var folder = new ReviewFolder();
        var path = Path.Combine(folder.Path, "note.md");
        var state = new KnowledgeSourceState(path, null, 0, Guid.NewGuid());
        var task = new ExploreTaskCheckpoint
        {
            WorkspaceRoot = folder.Path,
            Question = "Keep this question",
            SourceStates = new() { [path] = state },
        };
        Assert.True(task.ValidFor(folder.Path));
        Assert.True(task.TryEstimateRetainedBytes(out var legacyBytes));

        var current = task with { SourceStates = new() { [path] = state with { PolicyRevision = new string('A', 64) } } };
        Assert.True(current.ValidFor(folder.Path));
        Assert.True(current.TryEstimateRetainedBytes(out var currentBytes));
        Assert.True(currentBytes > legacyBytes);

        var invalid = task with { SourceStates = new() { [path] = state with { PolicyRevision = new string('Z', 64) } } };
        Assert.False(invalid.ValidFor(folder.Path));
        var oversized = task with { SourceStates = new() { [path] = state with { PolicyRevision = new string('A', 1_500_001) } } };
        Assert.False(oversized.WithinCheckpointBounds());
        Assert.False(oversized.ValidFor(folder.Path));
    }

    [Fact]
    public async Task Checkpoint_accepts_a_source_without_a_heading_and_keeps_its_choice()
    {
        using var folder = new ReviewFolder();
        var source = new KnowledgeSource(1, folder.Path, Path.Combine(folder.Path, "plain.md"),
            "plain.md", "Plain note", null, 1, "An excerpt", "digest", []);
        var task = new ExploreTaskCheckpoint
        {
            WorkspaceRoot = folder.Path,
            Question = "What does this note say?",
            Stage = 1,
            Choices = [new(source, true)],
        };
        Assert.True(task.ValidFor(folder.Path));
        var store = new ExploreTaskStore(folder.Path);
        await store.SaveAsync(task, privateWorkspace: true);

        var restored = Assert.IsType<ExploreTaskCheckpoint>(await store.LoadAsync(folder.Path, privateWorkspace: true, TestContext.Current.CancellationToken));
        var choice = Assert.Single(restored.Choices);
        Assert.True(choice.Included);
        Assert.Null(choice.Source.Heading);
        Assert.Equal(source.Path, choice.Source.Path);
    }

    [Fact]
    public async Task Oversized_optional_source_metadata_is_rejected_before_freezing()
    {
        using var folder = new ReviewFolder();
        var source = new KnowledgeSource(1, folder.Path, Path.Combine(folder.Path, "plain.md"),
            "plain.md", "Plain note", "Heading", 1, "An excerpt", "digest", [])
        {
            WhyChosen = new string('x', 1_500_001),
        };
        var task = new ExploreTaskCheckpoint
        {
            WorkspaceRoot = folder.Path,
            Question = "What does this note say?",
            Stage = 1,
            Choices = [new(source, true)],
        };
        var store = new ExploreTaskStore(folder.Path);
        await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(task, privateWorkspace: true));

        Assert.Equal(0, store.SnapshotCount);
        Assert.Null(await store.LoadAsync(folder.Path, privateWorkspace: true, TestContext.Current.CancellationToken));
        Assert.Contains("larger than Tern can safely checkpoint", store.Problem);
        Assert.False(await store.FlushPendingAsync());
    }

    [Fact]
    public async Task Private_checkpoints_stay_in_memory_and_normal_checkpoints_never_fall_back_to_plaintext()
    {
        using var folder = new ReviewFolder();
        var privateStore = new ExploreTaskStore(folder.Path);
        var task = new ExploreTaskCheckpoint { WorkspaceRoot = folder.Path, Question = "Sensitive current task canary" };
        privateStore.Save(task, privateWorkspace: true);
        Assert.Equal(task.Question, privateStore.Load(folder.Path, true)?.Question);
        Assert.False(File.Exists(privateStore.FileFor(folder.Path)));
        Assert.Null(new ExploreTaskStore(folder.Path).Load(folder.Path, true));

        var normal = new ExploreTaskStore(folder.Path);
        normal.Save(task, privateWorkspace: false);
        if (!OperatingSystem.IsWindows())
        {
            Assert.False(File.Exists(normal.FileFor(folder.Path)));
            Assert.Equal(task.Question, normal.Load(folder.Path, false)?.Question);
            Assert.Contains("protect", normal.Problem);
            return;
        }
        var bytes = File.ReadAllBytes(normal.FileFor(folder.Path));
        Assert.True(bytes.AsSpan().StartsWith("TERNDP01"u8));
        Assert.DoesNotContain(task.Question, Encoding.UTF8.GetString(bytes));
        Assert.Equal(task.Question, new ExploreTaskStore(folder.Path).Load(folder.Path, false)?.Question);
        var corrupted = bytes.ToArray(); corrupted[^1] ^= 1;
        File.WriteAllBytes(normal.FileFor(folder.Path), corrupted);
        Assert.Null(new ExploreTaskStore(folder.Path).Load(folder.Path, false));
        File.WriteAllText(normal.FileFor(folder.Path), JsonSerializer.Serialize(task));
        Assert.Null(new ExploreTaskStore(folder.Path).Load(folder.Path, false));
        var unreadable = File.ReadAllBytes(normal.FileFor(folder.Path));
        normal.Save(task, false);
        Assert.True(normal.HasUnreadableCheckpoint(folder.Path));
        Assert.Equal(unreadable, File.ReadAllBytes(normal.FileFor(folder.Path)));
        var stamp = await normal.UnreadableStampAsync(folder.Path);
        var backup = await normal.ResolveUnreadableAsync(folder.Path, false, stamp);
        Assert.NotNull(backup);
        Assert.Equal(unreadable, File.ReadAllBytes(backup));
        normal.Save(task, false);
        Assert.True(File.Exists(normal.FileFor(folder.Path)));
        Assert.Equal(task.Question, normal.Load(folder.Path, true)?.Question);
        Assert.False(File.Exists(normal.FileFor(folder.Path)));
    }

    [Fact]
    public async Task Unreadable_checkpoints_are_not_overwritten_or_deleted_without_an_explicit_choice()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "scope");
        var original = new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Earlier task" };
        var store = new ExploreTaskStore(folder.Path);
        await store.SaveAsync(original, false);
        var file = store.FileFor(root);
        var corrupted = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);
        corrupted[^1] ^= 1;
        await File.WriteAllBytesAsync(file, corrupted, TestContext.Current.CancellationToken);

        Assert.Null(await store.LoadAsync(root, false, TestContext.Current.CancellationToken));
        Assert.True(store.HasUnreadableCheckpoint(root));
        await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(original with { Question = "Current task" }, false));
        Assert.Equal(corrupted, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        Assert.Equal("Current task", (await store.LoadAsync(root, false, TestContext.Current.CancellationToken))?.Question);
        Assert.False(await store.FlushPendingAsync());

        var stamp = await store.UnreadableStampAsync(root);
        var backup = await store.ResolveUnreadableAsync(root, false, stamp);
        Assert.NotNull(backup);
        Assert.Equal(corrupted, await File.ReadAllBytesAsync(backup, TestContext.Current.CancellationToken));
        await store.SaveAsync(original with { Question = "Current task" }, false);
        Assert.True(await store.FlushPendingAsync());
        Assert.Equal("Current task", (await new ExploreTaskStore(folder.Path).LoadAsync(root, false, TestContext.Current.CancellationToken))?.Question);
    }

    [Fact]
    public async Task Private_cleanup_preserves_an_unreadable_copy_until_confirmed_and_refuses_a_changed_copy()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "scope");
        var task = new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Current private question" };
        var store = new ExploreTaskStore(folder.Path);
        await store.SaveAsync(task with { Question = "Earlier task" }, false);
        var file = store.FileFor(root);
        var corrupted = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);
        corrupted[^1] ^= 1;
        await File.WriteAllBytesAsync(file, corrupted, TestContext.Current.CancellationToken);

        Assert.Null(await store.LoadAsync(root, true, TestContext.Current.CancellationToken));
        Assert.True(store.HasUnreadableCheckpoint(root));
        await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(task, true));
        Assert.Equal(task.Question, (await store.LoadAsync(root, true, TestContext.Current.CancellationToken))?.Question);
        Assert.Equal(corrupted, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        var previousStamp = await store.UnreadableStampAsync(root);
        await Assert.ThrowsAsync<IOException>(() => store.ResolveUnreadableAsync(root, false, previousStamp));
        Assert.True(File.Exists(file));
        await File.AppendAllTextAsync(file, "changed", TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<IOException>(() => store.ResolveUnreadableAsync(root, true, previousStamp));
        Assert.True(File.Exists(file));

        var currentStamp = await store.UnreadableStampAsync(root);
        Assert.Null(await store.ResolveUnreadableAsync(root, true, currentStamp));
        await store.SaveAsync(task, true);
        Assert.True(await store.FlushPendingAsync());
        Assert.False(File.Exists(file));
        Assert.Equal(task.Question, (await store.LoadAsync(root, true, TestContext.Current.CancellationToken))?.Question);
    }

    [Fact]
    public async Task A_newer_external_checkpoint_is_not_replaced_by_a_stale_store()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "scope");
        var first = new ExploreTaskStore(folder.Path);
        var task = new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Original" };
        await first.SaveAsync(task, false);
        var second = new ExploreTaskStore(folder.Path);
        await second.SaveAsync(task with { Question = "External update" }, false);
        var file = first.FileFor(root);
        var external = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<IOException>(() => first.SaveAsync(task with { Question = "Stale update" }, false));
        Assert.True(first.HasUnreadableCheckpoint(root));
        Assert.Equal(external, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        Assert.Equal("Stale update", (await first.LoadAsync(root, false, TestContext.Current.CancellationToken))?.Question);
        Assert.Equal("External update", (await new ExploreTaskStore(folder.Path)
            .LoadAsync(root, false, TestContext.Current.CancellationToken))?.Question);
    }

    [Fact]
    public async Task Checkpoints_without_a_journal_stamp_allow_updates_but_preserve_external_changes()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "scope");
        var task = new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Original" };
        var first = new ExploreTaskStore(folder.Path) { ContentStamp = _ => null };
        await first.SaveAsync(task, false);
        await first.SaveAsync(task with { Question = "Second version" }, false);
        var externalStore = new ExploreTaskStore(folder.Path) { ContentStamp = _ => null };
        Assert.Equal("Second version", (await externalStore.LoadAsync(root, false, cancellationToken: TestContext.Current.CancellationToken))?.Question);
        await externalStore.SaveAsync(task with { Question = "External version" }, false);
        var file = first.FileFor(root);
        var externalBytes = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<IOException>(() => first.SaveAsync(task with { Question = "Stale version" }, false));

        Assert.True(first.HasUnreadableCheckpoint(root));
        Assert.Equal(externalBytes, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        Assert.Equal("External version", (await new ExploreTaskStore(folder.Path) { ContentStamp = _ => null }
            .LoadAsync(root, false, cancellationToken: TestContext.Current.CancellationToken))?.Question);
    }

    [Fact]
    public async Task Unreadable_checkpoint_without_a_journal_stamp_refuses_a_same_length_replacement()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "scope");
        var task = new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Earlier task" };
        var seed = new ExploreTaskStore(folder.Path) { ContentStamp = _ => null };
        await seed.SaveAsync(task, false);
        var file = seed.FileFor(root);
        var corrupt = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);
        corrupt[^1] ^= 1;
        await File.WriteAllBytesAsync(file, corrupt, TestContext.Current.CancellationToken);
        var store = new ExploreTaskStore(folder.Path) { ContentStamp = _ => null };
        Assert.Null(await store.LoadAsync(root, false, cancellationToken: TestContext.Current.CancellationToken));
        Assert.True(store.HasUnreadableCheckpoint(root));
        var stamp = await store.UnreadableStampAsync(root);
        Assert.NotNull(stamp);
        var written = File.GetLastWriteTimeUtc(file);
        corrupt[^2] ^= 1;
        await File.WriteAllBytesAsync(file, corrupt, TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(file, written);

        await Assert.ThrowsAsync<IOException>(() => store.ResolveUnreadableAsync(root, false, stamp));

        Assert.Equal(corrupt, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        Assert.True(store.HasUnreadableCheckpoint(root));
    }

    [Fact]
    public async Task A_checkpoint_without_a_journal_stamp_waits_for_an_active_writer_to_close()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "scope");
        var task = new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Earlier task" };
        var store = new ExploreTaskStore(folder.Path) { ContentStamp = _ => null };
        await store.SaveAsync(task, false);
        var file = store.FileFor(root);
        var original = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);
        using (var writer = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(task with { Question = "New task" }, false));
            Assert.Equal(original.Length, new FileInfo(file).Length);
        }

        Assert.Equal(original, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        await store.SaveAsync(task with { Question = "New task" }, false);
        Assert.Equal("New task", (await new ExploreTaskStore(folder.Path) { ContentStamp = _ => null }
            .LoadAsync(root, false, cancellationToken: TestContext.Current.CancellationToken))?.Question);
    }

    [Fact]
    public async Task A_checkpoint_remains_updatable_when_a_journal_stamp_becomes_available()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "scope");
        var task = new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Earlier task" };
        var store = new ExploreTaskStore(folder.Path) { ContentStamp = _ => null };
        await store.SaveAsync(task, false);
        store.ContentStamp = Tern.Filesystem.FileIdentity.TryGetContentStamp;

        await store.SaveAsync(task with { Question = "New task" }, false);

        Assert.Equal("New task", (await new ExploreTaskStore(folder.Path).LoadAsync(root, false, cancellationToken: TestContext.Current.CancellationToken))?.Question);
    }

    [Fact]
    public async Task Slow_checkpoint_fingerprinting_does_not_hold_the_store_state_lock()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "scope");
        var task = new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Earlier task" };
        var store = new ExploreTaskStore(folder.Path) { ContentStamp = _ => null };
        await store.SaveAsync(task, false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        store.BeforeCheckpointDigest = _ =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("The fingerprint was not released.");
        };
        var pending = store.SaveAsync(task with { Question = "New task" }, false);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await Task.Run(store.ExitSnapshot).WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);
            Assert.False(pending.IsCompleted);
        }
        finally
        {
            release.Set();
            await pending.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task A_checkpoint_created_during_publication_is_not_overwritten()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "scope");
        var first = new ExploreTaskStore(folder.Path);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        first.CheckpointPhase = phase =>
        {
            if (phase != "before-publish") return;
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test did not release checkpoint publication.");
        };
        var pending = first.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "First task" }, false);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var other = new ExploreTaskStore(folder.Path);
            await other.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "External task" }, false);
            release.Set();
            await Assert.ThrowsAsync<IOException>(() => pending);
            Assert.True(first.HasUnreadableCheckpoint(root));
            Assert.Equal("First task", (await first.LoadAsync(root, false, TestContext.Current.CancellationToken))?.Question);
            Assert.Equal("External task", (await other.LoadAsync(root, false, TestContext.Current.CancellationToken))?.Question);
        }
        finally { release.Set(); first.CheckpointPhase = null; }
    }

    [AvaloniaFact]
    public async Task Async_checkpoint_writes_run_off_caller_and_ordered_removal_cannot_resurrect_a_task()
    {
        using var folder = new ReviewFolder();
        using var store = new ExploreTaskStore(folder.Path);
        Dispatcher.UIThread.VerifyAccess();
        var enteredPublish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePublish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callerThread = Environment.CurrentManagedThreadId;
        var writerThread = callerThread;
        store.CheckpointPhase = asyncPhase =>
        {
            if (asyncPhase == "published-before-prune")
            {
                writerThread = Environment.CurrentManagedThreadId;
                enteredPublish.TrySetResult();
                releasePublish.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            }
        };
        var task = new ExploreTaskCheckpoint { WorkspaceRoot = folder.Path, Question = "A pending question" };
        var save = store.SaveAsync(task, privateWorkspace: false);
        var remove = Task.CompletedTask;
        try
        {
            await enteredPublish.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken: TestContext.Current.CancellationToken);
            remove = store.RemoveAsync(folder.Path);
            Assert.Null(store.Load(folder.Path, privateWorkspace: false));
        }
        finally
        {
            releasePublish.TrySetResult();
            await Task.WhenAll(save, remove);
        }

        Assert.NotEqual(callerThread, writerThread);
        Assert.False(File.Exists(store.FileFor(folder.Path)));
        using var reopened = new ExploreTaskStore(folder.Path);
        Assert.Null(reopened.Load(folder.Path, privateWorkspace: false));
    }

    [Fact]
    public async Task Slow_checkpoint_writer_coalesces_revisions_for_the_same_root()
    {
        using var folder = new ReviewFolder();
        var store = new ExploreTaskStore(folder.Path);
        var enteredPublish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePublish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = 0;
        store.CheckpointPhase = phase =>
        {
            if (phase == "published-before-prune" && Interlocked.Exchange(ref blocked, 1) == 0)
            {
                enteredPublish.TrySetResult();
                releasePublish.Task.GetAwaiter().GetResult();
            }
        };
        var writes = store.FileWriteCount;
        var snapshots = store.SnapshotCount;
        var first = store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = folder.Path, Question = "Initial question" }, false);
        var queued = new List<Task>();
        try
        {
            await enteredPublish.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken: TestContext.Current.CancellationToken);
            for (var revision = 0; revision < 20; revision++)
                queued.Add(store.SaveAsync(new ExploreTaskCheckpoint
                {
                    WorkspaceRoot = folder.Path,
                    Question = "Question revision " + revision,
                }, false));
            Assert.Equal(1, store.QueuedWriteRootCount);
        }
        finally
        {
            releasePublish.TrySetResult();
        }
        await Task.WhenAll(queued.Append(first));

        Assert.Equal(21, store.SnapshotCount - snapshots);
        Assert.Equal(2, store.FileWriteCount - writes);
        Assert.Equal("Question revision 19", store.Load(folder.Path, false)?.Question);
    }

    [Fact]
    public async Task Slow_checkpoint_writer_bounds_distinct_root_backlog_and_reports_unqueued_work()
    {
        using var folder = new ReviewFolder();
        var store = new ExploreTaskStore(folder.Path);
        var enteredPublish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePublish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = 0;
        store.CheckpointPhase = phase =>
        {
            if (phase == "published-before-prune" && Interlocked.Exchange(ref blocked, 1) == 0)
            {
                enteredPublish.TrySetResult();
                releasePublish.Task.GetAwaiter().GetResult();
            }
        };
        var first = store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = folder.Path, Question = "Active write" }, false);
        var queued = new List<Task>();
        var overflowRoot = Path.Combine(folder.Path, "workspace-overflow");
        try
        {
            await enteredPublish.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken: TestContext.Current.CancellationToken);
            for (var index = 0; index < 8; index++)
                queued.Add(store.SaveAsync(new ExploreTaskCheckpoint
                {
                    WorkspaceRoot = Path.Combine(folder.Path, "workspace-" + index),
                    Question = "Pending question",
                }, false));
            Assert.Equal(8, store.QueuedWriteRootCount);
            await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(new ExploreTaskCheckpoint
            {
                WorkspaceRoot = overflowRoot,
                Question = "Must remain in memory until retried",
            }, false));
        }
        finally
        {
            releasePublish.TrySetResult();
        }
        await Task.WhenAll(queued.Append(first));
        Assert.False(await store.FlushPendingAsync());

        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = overflowRoot, Question = "Retry after backlog" }, false);
        Assert.True(await store.FlushPendingAsync());
    }

    [Fact]
    public async Task Async_checkpoint_load_runs_off_caller_and_canceled_load_cannot_publish_after_removal()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var store = new ExploreTaskStore(folder.Path);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = folder.Path, Question = "A pending question" }, privateWorkspace: false);
        var loader = new ExploreTaskStore(folder.Path);
        var enteredLoad = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLoad = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        var callerThread = Environment.CurrentManagedThreadId;
        var loaderThread = callerThread;
        loader.CheckpointPhase = phase =>
        {
            if (phase == "loaded")
            {
                loaderThread = Environment.CurrentManagedThreadId;
                enteredLoad.TrySetResult();
                releaseLoad.Task.GetAwaiter().GetResult();
            }
        };
        Task<ExploreTaskCheckpoint?>? loading = null;
        var caller = new Thread(() =>
        {
            callerThread = Environment.CurrentManagedThreadId;
            loading = loader.LoadAsync(folder.Path, privateWorkspace: false, cancellation.Token);
        });
        caller.Start();
        caller.Join();
        try
        {
            await enteredLoad.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken: TestContext.Current.CancellationToken);
            cancellation.Cancel();
        }
        finally
        {
            releaseLoad.TrySetResult();
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading!);
        await loader.RemoveAsync(folder.Path);

        Assert.NotEqual(callerThread, loaderThread);
        Assert.Null(await new ExploreTaskStore(folder.Path).LoadAsync(folder.Path, privateWorkspace: false, cancellationToken: TestContext.Current.CancellationToken));
    }

    [AvaloniaFact]
    public async Task Typing_burst_coalesces_checkpoint_snapshots_and_file_writes()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = Fixture((_, _) => Task.FromResult(Reply("Never sent")));
        var path = await f.WriteAsync("checkpoint-burst/note.md", "# Checkpoint\nA useful note.");
        Assert.True(await f.Shell.PromoteFolderAsync(Path.GetDirectoryName(path)!));
        f.Window.ShowKnowledgeAssistant();
        var panel = Assert.Single(KnowledgePanels(f.Window));
        var store = ExploreTaskStore.For(f.Shell);
        var snapshots = store.SnapshotCount;
        var writes = store.FileWriteCount;
        var question = Find<TextBox>(panel, "Your question");
        for (var length = 1; length <= 120; length++) question.Text = new string('q', length);

        await Until(() => store.SnapshotCount > snapshots);
        Assert.True(await store.FlushPendingAsync());
        Assert.Equal(1, store.SnapshotCount - snapshots);
        Assert.Equal(1, store.FileWriteCount - writes);
        Assert.True(store.SerializedBytes > 0);
    }

    [AvaloniaFact]
    public async Task Explore_remains_editable_while_a_checkpoint_write_is_blocked()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = Fixture((_, _) => Task.FromResult(Reply("Never sent")));
        var path = await f.WriteAsync("checkpoint-responsive/note.md", "# Checkpoint\nA useful note.");
        Assert.True(await f.Shell.PromoteFolderAsync(Path.GetDirectoryName(path)!));
        f.Window.ShowKnowledgeAssistant();
        var window = Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>());
        var panel = window.Assistant;
        var store = ExploreTaskStore.For(f.Shell);
        var enteredPublish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePublish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.CheckpointPhase = phase =>
        {
            if (phase == "published-before-prune")
            {
                enteredPublish.TrySetResult();
                releasePublish.Task.GetAwaiter().GetResult();
            }
        };
        try
        {
            Find<TextBox>(panel, "Your question").Text = "Initial question";
            await enteredPublish.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var question = Find<TextBox>(panel, "Your question");
            question.Text = "Latest question while the disk write is blocked";
            Assert.Equal("Latest question while the disk write is blocked", question.Text);

            var flush = panel.FlushPendingAsync();
            Assert.False(flush.IsCompleted);
            releasePublish.TrySetResult();
            Assert.True(await flush);
            Assert.Equal("Latest question while the disk write is blocked",
                (await store.LoadAsync(f.Shell.Workspace!.Root, privateWorkspace: false))?.Question);
        }
        finally
        {
            releasePublish.TrySetResult();
            store.CheckpointPhase = null;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Edits_during_and_after_a_flush_are_kept_before_closing()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = Fixture((_, _) => Task.FromResult(Reply("Never sent")));
        var path = await f.WriteAsync("checkpoint-flush/note.md", "# Checkpoint");
        Assert.True(await f.Shell.PromoteFolderAsync(Path.GetDirectoryName(path)!));
        f.Window.ShowKnowledgeAssistant();
        var panel = Assert.Single(KnowledgePanels(f.Window));
        var question = Find<TextBox>(panel, "Your question");
        await Until(() => question.IsEnabled);
        var store = ExploreTaskStore.For(f.Shell);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var blocked = 0;
        store.CheckpointPhase = phase =>
        {
            if (phase != "published-before-prune" || Interlocked.Exchange(ref blocked, 1) != 0) return;
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test did not release checkpoint writing.");
        };
        try
        {
            question.Text = "Before flushing";
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var flush = panel.FlushPendingAsync();
            question.Text = "Edited while flushing";
            release.Set();
            Assert.True(await flush.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            Assert.Equal("Edited while flushing", (await store.LoadAsync(f.Shell.Workspace!.Root, false, TestContext.Current.CancellationToken))?.Question);

            question.Text = "Edited after the earlier flush";
            Assert.True(await panel.FlushPendingAsync());
            Assert.Equal("Edited after the earlier flush", (await store.LoadAsync(f.Shell.Workspace.Root, false, TestContext.Current.CancellationToken))?.Question);
        }
        finally { release.Set(); store.CheckpointPhase = null; }
    }

    [Fact]
    public async Task Oversized_checkpoint_is_rejected_before_freezing_or_serializing()
    {
        using var folder = new ReviewFolder();
        var store = new ExploreTaskStore(folder.Path);
        await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(new ExploreTaskCheckpoint
        {
            WorkspaceRoot = folder.Path,
            Question = "A task with too many retained paths",
            AddedNotes = Enumerable.Repeat(Path.Combine(folder.Path, "note.md"), KnowledgeLimits.MaximumListedNotes + 1).ToArray(),
        }, privateWorkspace: false));

        Assert.Equal(0, store.SnapshotCount);
        Assert.Equal(0, store.SerializedBytes);
        Assert.Equal(0, store.FileWriteCount);
        Assert.Contains("larger than Tern can safely checkpoint", store.Problem);
    }

    [Fact]
    public async Task Persisted_nonprivate_tasks_are_evicted_and_reopened_without_accumulating_payloads()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var store = new ExploreTaskStore(folder.Path);
        var payload = new string('x', 750_000);
        var roots = Enumerable.Range(0, 16).Select(index => Path.Combine(folder.Path, "workspace-" + index)).ToArray();
        var savedReferences = new List<WeakReference<ExploreTaskCheckpoint>>();
        string? writingRoot = null;
        store.CheckpointPhase = phase =>
        {
            if (phase == "published-before-prune")
                savedReferences.Add(new WeakReference<ExploreTaskCheckpoint>(Assert.IsType<ExploreTaskCheckpoint>(store.Load(writingRoot!, false))));
        };
        foreach (var root in roots)
        {
            Directory.CreateDirectory(root);
            writingRoot = root;
            await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Pending " + root, ReportMaterial = payload }, false);
            Assert.Null(store.Problem);
            Assert.Equal(0, store.ResidentTaskCount);
        }
        store.CheckpointPhase = null;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.Equal(16, savedReferences.Count);
        Assert.DoesNotContain(savedReferences, reference => reference.TryGetTarget(out _));

        foreach (var root in roots)
        {
            var loaded = Assert.IsType<ExploreTaskCheckpoint>(await store.LoadAsync(root, false, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal("Pending " + root, loaded.Question);
            Assert.Equal(payload, loaded.ReportMaterial);
            Assert.Equal(0, store.ResidentTaskCount);
        }
    }

    [Fact]
    public async Task Completed_public_tasks_release_cleared_root_metadata()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var store = new ExploreTaskStore(folder.Path);
        for (var index = 0; index < 64; index++)
        {
            var root = Path.Combine(folder.Path, "completed-" + index);
            Directory.CreateDirectory(root);
            await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Pending " + index }, false);
            if (index % 2 == 0) await store.RemoveAsync(root);
            else store.Remove(root);
            Assert.False(File.Exists(store.FileFor(root)));
        }

        Assert.Equal((0, 0), store.RootMetadataCounts);
    }

    [Fact]
    public async Task Read_only_absent_roots_do_not_accumulate_generation_metadata()
    {
        using var folder = new ReviewFolder();
        var store = new ExploreTaskStore(folder.Path);
        for (var index = 0; index < 64; index++)
        {
            var root = Path.Combine(folder.Path, "absent-" + index);
            Assert.Null(await store.LoadAsync(root, false, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Null(store.Load(root, false));
        }

        Assert.Equal((0, 0), store.RootMetadataCounts);
    }

    [Fact]
    public async Task Concurrent_loads_of_one_checkpoint_remain_valid_when_one_finishes_first()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "scope");
        Directory.CreateDirectory(root);
        var writer = new ExploreTaskStore(folder.Path);
        await writer.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Existing task" }, false);
        var store = new ExploreTaskStore(folder.Path);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseFirst = new ManualResetEventSlim();
        using var releaseSecond = new ManualResetEventSlim();
        var calls = 0;
        store.CheckpointPhase = phase =>
        {
            if (phase != "loaded") return;
            var current = Interlocked.Increment(ref calls);
            if (current == 2) entered.TrySetResult();
            var release = current == 1 ? releaseFirst : releaseSecond;
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test did not release checkpoint loading.");
        };
        var first = store.LoadAsync(root, false, cancellationToken: TestContext.Current.CancellationToken);
        var second = store.LoadAsync(root, false, cancellationToken: TestContext.Current.CancellationToken);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            releaseFirst.Set();
            var completed = await Task.WhenAny(first, second).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal("Existing task", (await completed)?.Question);
            releaseSecond.Set();
            Assert.Equal("Existing task", (await Task.WhenAll(first, second)).Last()?.Question);
        }
        finally { releaseFirst.Set(); releaseSecond.Set(); }
    }

    [Fact]
    public async Task Retiring_a_cleared_root_does_not_publish_an_earlier_inflight_load()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "scope");
        Directory.CreateDirectory(root);
        var writer = new ExploreTaskStore(folder.Path);
        await writer.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Older task" }, false);
        var store = new ExploreTaskStore(folder.Path);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        store.CheckpointPhase = phase =>
        {
            if (phase != "loaded") return;
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test did not release checkpoint loading.");
        };
        var loading = store.LoadAsync(root, false, cancellationToken: TestContext.Current.CancellationToken);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await store.RemoveAsync(root);
            Assert.Equal((0, 0), store.RootMetadataCounts);
        }
        finally { release.Set(); }

        Assert.Null(await loading.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.False(File.Exists(store.FileFor(root)));
    }

    [Fact]
    public async Task A_synchronous_memory_load_does_not_return_a_task_removed_while_validating()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "scope");
        Directory.CreateDirectory(root);
        var store = new ExploreTaskStore(folder.Path);
        var publishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releasePublish = new ManualResetEventSlim();
        using var releaseLoad = new ManualResetEventSlim();
        store.CheckpointPhase = phase =>
        {
            if (phase == "published-before-prune")
            {
                publishing.TrySetResult();
                if (!releasePublish.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test did not release checkpoint writing.");
            }
            if (phase == "memory-before-publish")
            {
                loading.TrySetResult();
                if (!releaseLoad.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test did not release checkpoint loading.");
            }
        };
        var save = store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Earlier task" }, false);
        var remove = Task.CompletedTask;
        try
        {
            await publishing.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            var read = Task.Run(() => store.Load(root, false));
            await loading.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            remove = store.RemoveAsync(root);
            releaseLoad.Set();
            Assert.Null(await read.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        }
        finally
        {
            releaseLoad.Set();
            releasePublish.Set();
            await Task.WhenAll(save, remove).WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
            store.CheckpointPhase = null;
        }
    }

    [Fact]
    public async Task Retired_root_does_not_retain_a_stale_inflight_disk_stamp()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "scope");
        Directory.CreateDirectory(root);
        var writer = new ExploreTaskStore(folder.Path);
        await writer.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Older task" }, false);
        var store = new ExploreTaskStore(folder.Path);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var blocked = 0;
        store.CheckpointPhase = phase =>
        {
            if (phase != "read-before-publish" || Interlocked.Exchange(ref blocked, 1) != 0) return;
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test did not release checkpoint loading.");
        };
        var loading = store.LoadAsync(root, false, cancellationToken: TestContext.Current.CancellationToken);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await store.RemoveAsync(root);
            Assert.Equal(0, store.VerifiedCheckpointCount);
        }
        finally { release.Set(); }

        Assert.Null(await loading.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.Equal(0, store.VerifiedCheckpointCount);
        Assert.False(File.Exists(store.FileFor(root)));
    }

    [Fact]
    public async Task Failed_async_removal_keeps_its_guard_and_an_external_checkpoint()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "scope");
        var first = new ExploreTaskStore(folder.Path);
        var task = new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Original" };
        await first.SaveAsync(task, false);
        var second = new ExploreTaskStore(folder.Path);
        await second.SaveAsync(task with { Question = "External update" }, false);
        var external = await File.ReadAllBytesAsync(first.FileFor(root), TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<IOException>(() => first.RemoveAsync(root));
        Assert.Equal(1, first.RootMetadataCounts.Cleared);
        Assert.Null(await first.LoadAsync(root, false, cancellationToken: TestContext.Current.CancellationToken));
        Assert.True(first.HasUnreadableCheckpoint(root));
        Assert.Equal(external, await File.ReadAllBytesAsync(first.FileFor(root), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Completing_a_private_task_keeps_its_privacy_guard_for_stale_callers()
    {
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "private");
        var store = new ExploreTaskStore(folder.Path);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Private task" }, true);
        await store.RemoveAsync(root);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Still private" }, false);

        Assert.True(store.IsPrivateRoot(root, false));
        Assert.False(File.Exists(store.FileFor(root)));
        Assert.Equal("Still private", (await store.LoadAsync(root, true, cancellationToken: TestContext.Current.CancellationToken))?.Question);
    }

    [Fact]
    public async Task Private_task_residency_is_byte_bounded_and_never_evicts_earlier_work()
    {
        using var folder = new ReviewFolder();
        const long budget = 220_000;
        var store = new ExploreTaskStore(folder.Path, budget);
        var firstRoot = Path.Combine(folder.Path, "private-a");
        var secondRoot = Path.Combine(folder.Path, "private-b");
        var first = new ExploreTaskCheckpoint { WorkspaceRoot = firstRoot, Question = "First private task", ReportMaterial = new string('a', 70_000) };
        var second = new ExploreTaskCheckpoint { WorkspaceRoot = secondRoot, Question = "Second private task", ReportMaterial = new string('b', 70_000) };

        await store.SaveAsync(first, true);
        Assert.True(await store.FlushPendingAsync());
        Assert.InRange(store.ResidentEstimatedBytes, 1, budget);
        var rejected = await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(second, true));
        Assert.Contains("in-memory task limit", rejected.Message);
        Assert.InRange(store.ResidentEstimatedBytes, 1, budget);
        Assert.Equal(first.ReportMaterial, (await store.LoadAsync(firstRoot, true, TestContext.Current.CancellationToken))?.ReportMaterial);
        Assert.Null(await store.LoadAsync(secondRoot, true, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(store.FileFor(firstRoot)));
        Assert.False(File.Exists(store.FileFor(secondRoot)));

        await store.RemoveAsync(firstRoot);
        await store.SaveAsync(second, true);
        Assert.True(await store.FlushPendingAsync());
        Assert.InRange(store.ResidentEstimatedBytes, 1, budget);
        Assert.Equal(second.ReportMaterial, (await store.LoadAsync(secondRoot, true, TestContext.Current.CancellationToken))?.ReportMaterial);
        Assert.False(File.Exists(store.FileFor(secondRoot)));
    }

    [Fact]
    public async Task Managing_retained_tasks_rejects_stale_choices_without_discarding_newer_work()
    {
        using var folder = new ReviewFolder();
        var store = new ExploreTaskStore(folder.Path);
        var earlierRoot = Path.Combine(folder.Path, "earlier");
        var currentRoot = Path.Combine(folder.Path, "current");
        var earlier = new ExploreTaskCheckpoint { WorkspaceRoot = earlierRoot, Question = "Earlier private question" };
        await store.SaveAsync(earlier, true);
        var listed = Assert.Single(store.OtherRetainedTasks(currentRoot));
        Assert.True(listed.IsPrivate);
        Assert.False(listed.CanRetry);
        Assert.Empty(store.OtherRetainedTasks(earlierRoot));

        await store.SaveAsync(earlier with { Question = "Updated private question" }, true);
        Assert.Throws<InvalidOperationException>(() => { _ = store.DiscardRetainedAsync(listed); });
        Assert.Equal("Updated private question", (await store.LoadAsync(earlierRoot, true, TestContext.Current.CancellationToken))?.Question);
        var updated = Assert.Single(store.OtherRetainedTasks(currentRoot));
        await store.DiscardRetainedAsync(updated);
        Assert.Null(await store.LoadAsync(earlierRoot, true, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(store.FileFor(earlierRoot)));
    }

    [AvaloniaFact]
    public async Task Full_private_task_budget_can_be_managed_without_losing_the_current_question()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = Fixture((_, _) => Task.FromResult(Reply("No AI request expected")));
        var currentRoot = Path.GetDirectoryName(await f.WriteAsync("manage-current/note.md", "# Current note"))!;
        var earlierRoot = Path.GetDirectoryName(await f.WriteAsync("manage-earlier/note.md", "# Earlier note"))!;
        Assert.True(await f.Shell.PromoteFolderAsync(currentRoot));
        var earlier = new ExploreTaskCheckpoint { WorkspaceRoot = earlierRoot, Question = "Earlier private work", ReportMaterial = new string('p', 70_000) };
        Assert.True(earlier.TryEstimateRetainedBytes(out var bytes));
        var store = new ExploreTaskStore(f.Shell.Paths.SettingsDirectory, bytes + 5_000);
        await store.SaveAsync(earlier, true);
        using var panel = new KnowledgeAssistantPanel(f.Shell, f.Window.AIWorkspace, (_, _) => Task.CompletedTask,
            (_, _, _, _) => { }, () => Task.CompletedTask, taskStore: store);
        var host = new Window { Content = panel }; host.Show(f.Window); Pump(host);
        try
        {
            var question = Find<TextBox>(panel, "Your question");
            await Until(() => question.IsEnabled && Find<ComboBox>(panel, "Search in").SelectedItem is not null);
            question.Text = "Keep my current question";
            var manage = Find<Button>(panel, "Manage kept Explore tasks");
            await Until(() => manage.IsVisible);
            Assert.Equal("Keep my current question", question.Text);

            Click(manage);
            await Until(() => host.OwnedWindows.OfType<ExploreRetainedTasksWindow>().Any());
            var manager = Assert.Single(host.OwnedWindows.OfType<ExploreRetainedTasksWindow>());
            var list = Find<ListBox>(manager, "Earlier Explore tasks kept in memory");
            var retained = Assert.Single(list.Items.OfType<ExploreRetainedTask>());
            Assert.Equal(earlierRoot, retained.Root);
            list.SelectedItem = retained;
            var discard = Find<Button>(manager, "Discard earlier Explore task");
            Assert.True(discard.IsEnabled);
            Assert.False(Find<Button>(manager, "Retry saving earlier Explore task").IsEnabled);
            Click(discard);
            await Until(() => manager.OwnedWindows.OfType<PromptWindow>().Any());
            var prompt = Assert.Single(manager.OwnedWindows.OfType<PromptWindow>());
            Assert.True(Find<Button>(prompt, "Keep task").IsDefault);
            Click(Find<Button>(prompt, "Keep task"));
            await Until(() => !manager.OwnedWindows.OfType<PromptWindow>().Any() && discard.IsEnabled);
            Assert.Equal("Earlier private work", Assert.Single(store.OtherRetainedTasks(currentRoot)).Question);

            Click(discard);
            await Until(() => manager.OwnedWindows.OfType<PromptWindow>().Any());
            Click(Find<Button>(Assert.Single(manager.OwnedWindows.OfType<PromptWindow>()), "Discard task"));
            await Until(() => manager.Changed && list.Items.Count == 0
                && Find<TextBlock>(manager, "Kept Explore task status").Text?.Contains("discarded", StringComparison.OrdinalIgnoreCase) == true);
            manager.Close();
            await Until(() => File.Exists(store.FileFor(currentRoot)) && !manage.IsVisible);
            Assert.Equal("Keep my current question", question.Text);
            Assert.Equal("Keep my current question", (await new ExploreTaskStore(f.Shell.Paths.SettingsDirectory)
                .LoadAsync(currentRoot, false, TestContext.Current.CancellationToken))?.Question);
            Assert.Null(await store.LoadAsync(earlierRoot, true, TestContext.Current.CancellationToken));
            Assert.Equal("# Earlier note", await File.ReadAllTextAsync(Path.Combine(earlierRoot, "note.md"), TestContext.Current.CancellationToken));
            Assert.True(await panel.FlushPendingAsync());
        }
        finally { host.Close(); }
    }

    [Fact]
    public async Task Active_checkpoint_writes_reserve_bytes_until_publication_finishes()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        const long budget = 220_000;
        var store = new ExploreTaskStore(folder.Path, budget);
        var publicRoot = Path.Combine(folder.Path, "publishing");
        var privateRoot = Path.Combine(folder.Path, "private");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        store.CheckpointPhase = phase =>
        {
            if (phase != "published-before-prune") return;
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test did not release checkpoint publication.");
        };
        var first = store.SaveAsync(new ExploreTaskCheckpoint
        {
            WorkspaceRoot = publicRoot, Question = "Publishing task", ReportMaterial = new string('a', 70_000),
        }, false);
        var second = new ExploreTaskCheckpoint
        {
            WorkspaceRoot = privateRoot, Question = "Private task", ReportMaterial = new string('b', 70_000),
        };
        Task<ExploreTaskCheckpoint?>? load = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.InRange(store.ResidentEstimatedBytes, 1, budget);
            await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(second, true));
            Assert.InRange(store.ResidentEstimatedBytes, 1, budget);
            load = store.LoadAsync(privateRoot, false, TestContext.Current.CancellationToken);
            Assert.False(load.IsCompleted);
            Assert.False(File.Exists(store.FileFor(privateRoot)));
        }
        finally { release.Set(); store.CheckpointPhase = null; }
        await first;
        Assert.NotNull(load);
        Assert.Null(await load);
        await store.SaveAsync(second, true);
        Assert.True(await store.FlushPendingAsync());
        Assert.Equal(second.ReportMaterial, (await store.LoadAsync(privateRoot, true, TestContext.Current.CancellationToken))?.ReportMaterial);
        Assert.InRange(store.ResidentEstimatedBytes, 1, budget);
    }

    [Fact]
    public async Task Failed_public_checkpoint_keeps_current_and_older_protected_work_within_the_residency_budget()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        const long budget = 220_000;
        var store = new ExploreTaskStore(folder.Path, budget);
        var publicRoot = Path.Combine(folder.Path, "public");
        var privateRoot = Path.Combine(folder.Path, "private");
        var previous = new ExploreTaskCheckpoint { WorkspaceRoot = publicRoot, Question = "Earlier protected task" };
        await store.SaveAsync(previous, false);
        var current = previous with { Question = "Latest task", ReportMaterial = new string('x', 70_000) };
        var other = new ExploreTaskCheckpoint { WorkspaceRoot = privateRoot, Question = "Private task", ReportMaterial = new string('y', 70_000) };
        using (var locked = new FileStream(store.FileFor(publicRoot), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(current, false));
            Assert.False(store.HasUnreadableCheckpoint(publicRoot));
            var retained = Assert.IsType<ExploreTaskCheckpoint>(await store.LoadAsync(publicRoot, false, TestContext.Current.CancellationToken));
            Assert.Equal(current.ReportMaterial, retained.ReportMaterial);
            Assert.Equal(previous.Question, (await new ExploreTaskStore(folder.Path)
                .LoadAsync(publicRoot, false, TestContext.Current.CancellationToken))?.Question);
            await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(retained, false));
            await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(other, true));
            Assert.InRange(store.ResidentEstimatedBytes, 1, budget);
        }
        var listed = Assert.Single(store.OtherRetainedTasks(privateRoot));
        Assert.True(listed.CanRetry);
        Assert.False(listed.IsPrivate);
        var retry = store.RetryRetained(listed);
        var generation = await retry.Validated;
        await retry.Completion;
        Assert.NotNull(generation);
        Assert.True(store.IsPublishedAndReleased(publicRoot, generation.Value));
        await store.SaveAsync(other, true);
        Assert.True(await store.FlushPendingAsync());
        Assert.Equal(current.ReportMaterial, (await new ExploreTaskStore(folder.Path)
            .LoadAsync(publicRoot, false, TestContext.Current.CancellationToken))?.ReportMaterial);
        Assert.Equal(other.ReportMaterial, (await store.LoadAsync(privateRoot, true, TestContext.Current.CancellationToken))?.ReportMaterial);
        Assert.False(File.Exists(store.FileFor(privateRoot)));
        Assert.InRange(store.ResidentEstimatedBytes, 1, budget);
    }

    [AvaloniaFact]
    public async Task Managing_a_failed_public_task_retries_protection_without_discarding_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = Fixture((_, _) => Task.FromResult(Reply("No AI request expected")));
        var root = Path.GetDirectoryName(await f.WriteAsync("manage-public/note.md", "# Public"))!;
        var store = new ExploreTaskStore(f.Shell.Paths.SettingsDirectory);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Earlier protected" }, false);
        using (var locked = new FileStream(store.FileFor(root), FileMode.Open, FileAccess.Read, FileShare.Read))
            await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Latest unsaved" }, false));
        var manager = new ExploreRetainedTasksWindow(store, Path.Combine(f.Docs, "current"), () => true);
        manager.Show(f.Window); Pump(manager);
        try
        {
            var list = Find<ListBox>(manager, "Earlier Explore tasks kept in memory");
            list.SelectedItem = Assert.Single(list.Items.OfType<ExploreRetainedTask>());
            var retry = Find<Button>(manager, "Retry saving earlier Explore task");
            Assert.True(retry.IsEnabled);
            Click(retry);
            await Until(() => manager.Changed && list.Items.Count == 0
                && Find<TextBlock>(manager, "Kept Explore task status").Text?.Contains("safely saved", StringComparison.OrdinalIgnoreCase) == true);
            Assert.Equal("Latest unsaved", (await new ExploreTaskStore(f.Shell.Paths.SettingsDirectory)
                .LoadAsync(root, false, TestContext.Current.CancellationToken))?.Question);
        }
        finally { manager.Close(); }
    }

    [Fact]
    public async Task Full_private_residency_keeps_the_protected_predecessor_until_space_is_available()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        const long budget = 220_000;
        var store = new ExploreTaskStore(folder.Path, budget);
        var privateRoot = Path.Combine(folder.Path, "already-private");
        var convertingRoot = Path.Combine(folder.Path, "converting");
        var protectedTask = new ExploreTaskCheckpoint { WorkspaceRoot = convertingRoot, Question = "Convert safely", ReportMaterial = new string('p', 70_000) };
        await store.SaveAsync(protectedTask, false);
        var file = store.FileFor(convertingRoot);
        var before = await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken);
        await store.SaveAsync(new ExploreTaskCheckpoint
        {
            WorkspaceRoot = privateRoot, Question = "Existing private task", ReportMaterial = new string('q', 70_000),
        }, true);

        Assert.Null(await store.LoadAsync(convertingRoot, true, TestContext.Current.CancellationToken));
        Assert.Equal(before, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        Assert.Contains("private cleanup is incomplete", store.Problem);
        Assert.InRange(store.ResidentEstimatedBytes, 1, budget);
        Assert.False(await store.FlushPendingAsync());

        await store.RemoveAsync(privateRoot);
        var restored = await store.LoadAsync(convertingRoot, true, TestContext.Current.CancellationToken);
        Assert.Equal(protectedTask.ReportMaterial, restored?.ReportMaterial);
        Assert.False(File.Exists(file));
        Assert.True(await store.FlushPendingAsync());
        Assert.InRange(store.ResidentEstimatedBytes, 1, budget);
    }

    [Fact]
    public void Failed_new_checkpoint_keeps_the_older_protected_copy_and_current_memory()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var store = new ExploreTaskStore(folder.Path);
        var old = new ExploreTaskCheckpoint { WorkspaceRoot = folder.Path, Question = "Earlier task" };
        store.Save(old, false);
        var path = store.FileFor(folder.Path);
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            store.Save(old with { Question = "Current task" }, false);
            Assert.Equal("Current task", store.Load(folder.Path, false)?.Question);
            Assert.Contains("earlier protected copy may reopen", store.Problem);
        }
        Assert.Equal("Earlier task", new ExploreTaskStore(folder.Path).Load(folder.Path, false)?.Question);
        Assert.Equal("Current task", store.Load(folder.Path, false)?.Question);
    }

    [Fact]
    public async Task Private_transition_preserves_an_evicted_task_even_if_the_waiter_cancels()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var store = new ExploreTaskStore(folder.Path);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = folder.Path, Question = "Keep privately" }, false);
        Assert.Equal(0, store.ResidentTaskCount);
        var file = store.FileFor(folder.Path);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        store.CheckpointPhase = phase =>
        {
            if (phase != "private-loaded") return;
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test did not release privacy transition.");
        };
        try
        {
            var load = store.LoadAsync(folder.Path, true, cancellation.Token);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5), cancellationToken: TestContext.Current.CancellationToken));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load);
            var flush = store.FlushPendingAsync();
            Assert.False(flush.IsCompleted);
            release.Set();
            Assert.True(await flush.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken: TestContext.Current.CancellationToken));
            Assert.False(File.Exists(file));
            Assert.Equal("Keep privately", (await store.LoadAsync(folder.Path, true, cancellationToken: TestContext.Current.CancellationToken))?.Question);
        }
        finally { release.Set(); store.CheckpointPhase = null; }
    }

    [Fact]
    public async Task Private_transition_keeps_the_previous_task_when_a_racing_update_is_invalid()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var store = new ExploreTaskStore(folder.Path);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = folder.Path, Question = "Earlier valid task" }, false);
        var checkpointPath = store.FileFor(folder.Path);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        store.CheckpointPhase = phase =>
        {
            if (phase != "private-loaded") return;
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test did not release privacy transition.");
        };
        try
        {
            var transition = store.LoadAsync(folder.Path, true, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5), cancellationToken: TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(new ExploreTaskCheckpoint
            {
                WorkspaceRoot = folder.Path,
                Question = "Invalid update",
                Output = "invalid",
            }, true));
            Assert.Contains("could not save", store.Problem);
            release.Set();
            Assert.Equal("Earlier valid task", (await transition)?.Question);
            Assert.False(File.Exists(checkpointPath));
            Assert.False(await store.FlushPendingAsync());
            Assert.Contains("could not save", store.Problem);
        }
        finally { release.Set(); store.CheckpointPhase = null; }
    }

    [Fact]
    public async Task Private_transition_does_not_discard_an_unvalidated_queued_update_or_its_protected_predecessor()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var root = Path.Combine(folder.Path, "workspace");
        var blockerRoot = Path.Combine(folder.Path, "blocker");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(blockerRoot);
        var store = new ExploreTaskStore(folder.Path);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Earlier valid task" }, false);
        var checkpointPath = store.FileFor(root);
        var previousBytes = await File.ReadAllBytesAsync(checkpointPath, cancellationToken: TestContext.Current.CancellationToken);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        store.CheckpointPhase = phase =>
        {
            if (phase != "published-before-prune") return;
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test did not release checkpoint worker.");
        };
        try
        {
            var blocker = store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = blockerRoot, Question = "Block worker" }, false);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5), cancellationToken: TestContext.Current.CancellationToken));
            var update = store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Invalid update", Output = "invalid" }, false);
            var transition = store.LoadAsync(root, true, cancellationToken: TestContext.Current.CancellationToken);
            release.Set();
            await blocker;
            await Assert.ThrowsAsync<InvalidDataException>(() => update);
            Assert.Null(await transition);
            Assert.Equal(previousBytes, await File.ReadAllBytesAsync(checkpointPath, cancellationToken: TestContext.Current.CancellationToken));
            Assert.False(await store.FlushPendingAsync());
            Assert.Contains("could not save", store.Problem);
        }
        finally { release.Set(); store.CheckpointPhase = null; }
    }

    [Fact]
    public async Task Canceling_a_load_while_another_checkpoint_is_writing_propagates_cancellation()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var store = new ExploreTaskStore(folder.Path);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        store.CheckpointPhase = phase =>
        {
            if (phase != "published-before-prune") return;
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test did not release checkpoint worker.");
        };
        try
        {
            var write = store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = folder.Path, Question = "Pending" }, false);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5), cancellationToken: TestContext.Current.CancellationToken));
            var load = store.LoadAsync(Path.Combine(folder.Path, "different-workspace"), false, cancellation.Token);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load);
            release.Set();
            await write;
        }
        finally { release.Set(); store.CheckpointPhase = null; }
    }

    [Fact]
    public async Task Unreadable_private_transition_keeps_the_protected_copy_and_reports_incomplete_cleanup()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var store = new ExploreTaskStore(folder.Path);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = folder.Path, Question = "Keep this copy" }, false);
        var file = store.FileFor(folder.Path);
        var corrupted = await File.ReadAllBytesAsync(file, cancellationToken: TestContext.Current.CancellationToken);
        corrupted[^1] ^= 1;
        await File.WriteAllBytesAsync(file, corrupted, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Null(await store.LoadAsync(folder.Path, true, cancellationToken: TestContext.Current.CancellationToken));
        Assert.True(File.Exists(file));
        Assert.Contains("private cleanup is incomplete", store.Problem);
        Assert.False(await store.FlushPendingAsync());
    }

    [Fact]
    public void A_failed_Done_cleanup_warns_and_does_not_resurrect_the_task_in_this_session()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new ReviewFolder();
        var store = new ExploreTaskStore(folder.Path);
        var task = new ExploreTaskCheckpoint { WorkspaceRoot = folder.Path, Question = "Keep this task" };
        store.Save(task, false);
        using var locked = new FileStream(store.FileFor(folder.Path), FileMode.Open, FileAccess.Read, FileShare.Read);
        store.Remove(folder.Path);
        Assert.Null(store.Load(folder.Path, false));
        Assert.Equal(1, store.RootMetadataCounts.Cleared);
        Assert.Contains("may reappear after restarting", store.Problem);
    }

    [AvaloniaFact]
    public async Task Making_a_workspace_private_purges_its_checkpoint_even_when_Explore_is_closed()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = new DesktopFixture();
        var path = await f.WriteAsync("privacy/note.md", "# Private conversion\nSynthetic note.");
        Assert.True(await f.Shell.PromoteFolderAsync(Path.GetDirectoryName(path)!));
        var workspace = f.Shell.Workspace!;
        var store = ExploreTaskStore.For(f.Shell);
        var task = new ExploreTaskCheckpoint { WorkspaceRoot = workspace.Root, Question = "Keep this unfinished question in memory" };
        store.Save(task, false);
        var savedPath = store.FileFor(workspace.Root);
        Assert.True(File.Exists(savedPath));
        Assert.Empty(KnowledgePanels(f.Window));

        var enteredPublish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePublish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.CheckpointPhase = phase =>
        {
            if (phase == "published-before-prune")
            {
                enteredPublish.TrySetResult();
                releasePublish.Task.GetAwaiter().GetResult();
            }
        };
        var pendingWrite = store.SaveAsync(task with { Question = "A write racing privacy conversion" }, privateWorkspace: false);
        var privatePublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Shell.OpenWorkspaces.CollectionChanged += (_, change) =>
        {
            if (change.NewItems?.OfType<WorkspaceSession>().Any(item => item.IsPrivate && item.Root == workspace.Root) == true)
                privatePublished.TrySetResult();
        };
        Task<bool>? privacyChange = null;
        try
        {
            await enteredPublish.Task.WaitAsync(TimeSpan.FromSeconds(5));
            privacyChange = f.Shell.SetWorkspacePrivateAsync(workspace, true);
            await privatePublished.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(privacyChange.IsCompleted);
        }
        finally
        {
            releasePublish.TrySetResult();
        }
        Assert.True(await privacyChange!);
        await pendingWrite;

        Assert.True(f.Shell.Workspace!.IsPrivate);
        // Check immediately after conversion, before opening Explore or calling private Load.
        Assert.False(File.Exists(savedPath));
        Assert.Equal("A write racing privacy conversion", store.Load(workspace.Root, true)?.Question);
        Assert.Empty(KnowledgePanels(f.Window));
    }

    [AvaloniaFact]
    public async Task Private_conversion_waits_for_worker_cleanup_without_blocking_the_dispatcher()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = new DesktopFixture();
        var path = await f.WriteAsync("private-worker/note.md", "# Private");
        Assert.True(await f.Shell.PromoteFolderAsync(Path.GetDirectoryName(path)!));
        var workspace = f.Shell.Workspace!;
        var store = ExploreTaskStore.For(f.Shell);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = workspace.Root, Question = "Keep on conversion" }, false);
        Assert.Equal(0, store.ResidentTaskCount);
        var checkpointPath = store.FileFor(workspace.Root);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        store.CheckpointPhase = phase =>
        {
            if (phase != "private-loaded") return;
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test did not release privacy cleanup.");
        };
        try
        {
            var change = f.Shell.SetWorkspacePrivateAsync(workspace, true);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var heartbeat = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.UIThread.Post(() => heartbeat.TrySetResult());
            await heartbeat.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(change.IsCompleted);
            Assert.True(File.Exists(checkpointPath));
            release.Set();
            Assert.True(await change.WaitAsync(TimeSpan.FromSeconds(15)));
            Assert.False(File.Exists(checkpointPath));
            Assert.Equal("Keep on conversion", (await store.LoadAsync(workspace.Root, true))?.Question);
        }
        finally { release.Set(); store.CheckpointPhase = null; }
    }

    [AvaloniaFact]
    public async Task Private_conversion_reports_failure_when_an_old_checkpoint_cannot_be_read()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = new DesktopFixture();
        var path = await f.WriteAsync("private-unreadable/note.md", "# Private");
        Assert.True(await f.Shell.PromoteFolderAsync(Path.GetDirectoryName(path)!));
        var workspace = f.Shell.Workspace!;
        var store = ExploreTaskStore.For(f.Shell);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = workspace.Root, Question = "Recover this task" }, false);
        var checkpointPath = store.FileFor(workspace.Root);
        var original = await File.ReadAllBytesAsync(checkpointPath);
        var damaged = original.ToArray();
        damaged[^1] ^= 1;
        await File.WriteAllBytesAsync(checkpointPath, damaged);

        Assert.False(await f.Shell.SetWorkspacePrivateAsync(workspace, true));
        Assert.True(f.Shell.Workspace!.IsPrivate);
        Assert.Equal(damaged, await File.ReadAllBytesAsync(checkpointPath));
        Assert.Contains("private cleanup is incomplete", store.Problem);

        await File.WriteAllBytesAsync(checkpointPath, original);
        Assert.Equal("Recover this task", (await store.LoadAsync(workspace.Root, true))?.Question);
        Assert.False(File.Exists(checkpointPath));
        Assert.True(await store.FlushPendingAsync());
    }

    [AvaloniaFact]
    public async Task Obsolete_private_cleanup_cannot_delete_a_new_public_checkpoint()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var f = new DesktopFixture();
        var path = await f.WriteAsync("privacy-race/note.md", "# Privacy");
        var root = Path.GetDirectoryName(path)!;
        var store = ExploreTaskStore.For(f.Shell);
        await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "Earlier task" }, false);
        using var privateWorkspace = await WorkspaceSession.OpenAsync(root, f.Shell.Paths.IndexDirectory, indexContent: false, privateWorkspace: true);
        using var publicWorkspace = await WorkspaceSession.OpenAsync(root, f.Shell.Paths.IndexDirectory, indexContent: false, privateWorkspace: false);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        store.CheckpointPhase = phase =>
        {
            if (phase != "private-loaded") return;
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Test did not release privacy cleanup.");
        };
        try
        {
            f.Shell.OpenWorkspaces.Add(privateWorkspace);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            f.Shell.OpenWorkspaces.Remove(privateWorkspace);
            f.Shell.OpenWorkspaces.Add(publicWorkspace);
            await store.SaveAsync(new ExploreTaskCheckpoint { WorkspaceRoot = root, Question = "New public task" }, false);
            release.Set();
            Assert.True(await store.FlushPendingAsync());
            Assert.True(File.Exists(store.FileFor(root)));
            Assert.Equal("New public task", (await store.LoadAsync(root, false))?.Question);
        }
        finally
        {
            release.Set();
            store.CheckpointPhase = null;
            f.Shell.OpenWorkspaces.Remove(privateWorkspace);
            f.Shell.OpenWorkspaces.Remove(publicWorkspace);
        }
    }

    [Fact]
    public void A_linked_checkpoint_is_not_followed_or_deleted()
    {
        using var folder = new ReviewFolder();
        var store = new ExploreTaskStore(folder.Path);
        var file = store.FileFor(folder.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var target = Path.Combine(folder.Path, "unrelated.bin");
        File.WriteAllText(target, "Keep unrelated data");
        try { File.CreateSymbolicLink(file, target); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        { Assert.Skip("Creating a synthetic symbolic link is unavailable on this test host."); return; }
        Assert.Null(store.Load(folder.Path, false));
        store.Save(new() { WorkspaceRoot = folder.Path, Question = "A pending question" }, false);
        store.Remove(folder.Path);
        Assert.Equal("Keep unrelated data", File.ReadAllText(target));
        Assert.True((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0);
    }
}
