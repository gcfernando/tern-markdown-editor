using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Settings;
using Tern.App.Shell;
using Tern.Desktop.Services;
using Tern.Desktop.Views;
using Tern.Domain.Merging;
using Tern.Markdown;
using Tern.Recovery;

namespace Tern.Desktop.Tests;

public sealed class DialogGeometryTests
{
    [AvaloniaTheory]
    [InlineData("Settings")]
    [InlineData("Shortcuts")]
    [InlineData("Help")]
    [InlineData("History")]
    [InlineData("Comparison")]
    [InlineData("Merge")]
    [InlineData("Export")]
    [InlineData("Print")]
    [InlineData("AIReview")]
    [InlineData("Explore")]
    public async Task Working_window_restores_its_last_normal_size_after_reopening(string familyName)
    {
        var family = Enum.Parse<DialogSizeFamily>(familyName);
        using var fixture = new DesktopFixture();
        await fixture.Window.DialogSizes.GetAsync(family);
        if (family == DialogSizeFamily.Explore) Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        var first = Create(fixture, family);
        first.Show(fixture.Window);
        await Settle(first);
        first.Width = Math.Max(first.MinWidth, first.Width - 100);
        first.Height = Math.Max(first.MinHeight, first.Height - 80);
        await Settle(first);
        var expected = new DialogSize(first.Width, first.Height);
        first.WindowState = WindowState.Maximized;
        await Settle(first);
        first.Close();
        await Until(() => !first.IsVisible);

        var freshStore = new DialogSizeStore(fixture.Shell.Paths.SettingsDirectory);
        var (persisted, problem) = await freshStore.GetAsync(family);
        Assert.Null(problem);
        Assert.NotNull(persisted);
        Assert.InRange(persisted.Value.Width, expected.Width - 2, expected.Width + 2);
        Assert.InRange(persisted.Value.Height, expected.Height - 2, expected.Height + 2);

        var reopened = Create(fixture, family);
        reopened.Show(fixture.Window);
        await Settle(reopened);
        Assert.InRange(reopened.Width, expected.Width - 2, expected.Width + 2);
        Assert.InRange(reopened.Height, expected.Height - 2, expected.Height + 2);
        Assert.True(reopened.Width <= reopened.MaxWidth && reopened.Height <= reopened.MaxHeight);
        reopened.Close();
        await Until(() => !reopened.IsVisible);
    }

    [AvaloniaFact]
    public async Task A_window_reopened_maximized_keeps_its_normal_size_and_saves_the_state_when_restored()
    {
        using var fixture = new DesktopFixture();
        var family = DialogSizeFamily.Settings;
        await fixture.Window.DialogSizes.GetAsync(family);
        var first = Create(fixture, family);
        first.Show(fixture.Window);
        await Settle(first);
        first.Width = Math.Max(first.MinWidth, first.Width - 100);
        await Settle(first);
        var expected = first.Width;
        first.WindowState = WindowState.Maximized;
        await Settle(first);
        first.Close();
        await Until(() => !first.IsVisible);

        var second = Create(fixture, family);
        second.Show(fixture.Window);
        await Settle(second);
        Assert.Equal(WindowState.Maximized, second.WindowState);
        second.WindowState = WindowState.Normal;
        await Settle(second);
        second.Close();
        await Until(() => !second.IsVisible);

        var (saved, _) = await new DialogSizeStore(fixture.Shell.Paths.SettingsDirectory).GetAsync(family);
        Assert.NotNull(saved);
        Assert.False(saved.Value.Maximized);
        Assert.InRange(saved.Value.Width, expected - 2, expected + 2);
    }

    [AvaloniaFact]
    public async Task Position_and_maximized_state_round_trip_and_reset_and_legacy_entries_still_load()
    {
        using var fixture = new DesktopFixture();
        var path = fixture.Window.DialogSizes.FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, """{"Version":1,"Families":{"Settings":{"Width":800,"Height":600}}}""");
        var store = new DialogSizeStore(fixture.Shell.Paths.SettingsDirectory);
        Assert.Equal(new DialogSize(800, 600), (await store.GetAsync(DialogSizeFamily.Settings)).Size);

        await store.SaveAsync(DialogSizeFamily.ConnectMcp, new DialogSize(900, 700, -1200, 40, true));
        var reopened = new DialogSizeStore(fixture.Shell.Paths.SettingsDirectory);
        Assert.Equal(new DialogSize(900, 700, -1200, 40, true), (await reopened.GetAsync(DialogSizeFamily.ConnectMcp)).Size);

        await reopened.ResetAsync();
        Assert.Null((await new DialogSizeStore(fixture.Shell.Paths.SettingsDirectory).GetAsync(DialogSizeFamily.ConnectMcp)).Size);
    }

    [AvaloniaFact]
    public async Task Corrupt_values_fall_back_without_discarding_other_preferences_or_unknown_fields()
    {
        using var fixture = new DesktopFixture();
        var path = fixture.Window.DialogSizes.FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, """
            {"Version":1,"Extra":"kept","Families":{
              "Settings":{"Width":"NaN","Height":600,"Extra":"kept"},
              "Shortcuts":{"Width":1e500,"Height":600},
              "Help":{"Width":700,"Height":-1}}}
            """);
        var store = new DialogSizeStore(fixture.Shell.Paths.SettingsDirectory);
        Assert.Null((await store.GetAsync(DialogSizeFamily.Settings)).Size);
        Assert.Null((await store.GetAsync(DialogSizeFamily.Shortcuts)).Size);
        Assert.Null((await store.GetAsync(DialogSizeFamily.Help)).Size);
        await store.SaveAsync(DialogSizeFamily.Merge, new DialogSize(800, 600));
        var root = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        Assert.Equal("kept", root["Extra"]!.GetValue<string>());
        Assert.Equal("NaN", root["Families"]!["Settings"]!["Width"]!.GetValue<string>());
        Assert.Equal("kept", root["Families"]!["Settings"]!["Extra"]!.GetValue<string>());
        Assert.Equal(new DialogSize(800, 600), (await store.GetAsync(DialogSizeFamily.Merge)).Size);
    }

    [AvaloniaFact]
    public async Task Invalid_file_is_preserved_and_can_be_repaired_before_retry()
    {
        using var fixture = new DesktopFixture();
        var path = fixture.Window.DialogSizes.FilePath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string corrupt = "{ not valid json";
        await File.WriteAllTextAsync(path, corrupt);
        var store = new DialogSizeStore(fixture.Shell.Paths.SettingsDirectory);
        Assert.NotNull((await store.GetAsync(DialogSizeFamily.Settings)).Problem);
        await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(DialogSizeFamily.Settings, new DialogSize(800, 600)));
        Assert.Equal(corrupt, await File.ReadAllTextAsync(path));
        await File.WriteAllTextAsync(path, """{"Version":1,"Families":{}}""");
        await store.SaveAsync(DialogSizeFamily.Settings, new DialogSize(800, 600));
        Assert.Equal(new DialogSize(800, 600), (await store.GetAsync(DialogSizeFamily.Settings)).Size);
    }

    [AvaloniaFact]
    public async Task Separate_stores_do_not_overwrite_other_window_families()
    {
        using var fixture = new DesktopFixture();
        var first = new DialogSizeStore(fixture.Shell.Paths.SettingsDirectory);
        var second = new DialogSizeStore(fixture.Shell.Paths.SettingsDirectory);
        await Task.WhenAll(
            first.SaveAsync(DialogSizeFamily.Settings, new DialogSize(800, 600)),
            second.SaveAsync(DialogSizeFamily.Help, new DialogSize(900, 700)));
        var reopened = new DialogSizeStore(fixture.Shell.Paths.SettingsDirectory);
        Assert.Equal(new DialogSize(800, 600), (await reopened.GetAsync(DialogSizeFamily.Settings)).Size);
        Assert.Equal(new DialogSize(900, 700), (await reopened.GetAsync(DialogSizeFamily.Help)).Size);
    }

    [AvaloniaFact]
    public async Task Saved_size_larger_than_the_current_screen_is_clamped_before_use()
    {
        using var fixture = new DesktopFixture();
        await fixture.Window.DialogSizes.SaveAsync(DialogSizeFamily.Settings, new DialogSize(16000, 16000));
        var window = new SettingsWindow(new AppSettings(), fixture.Shell.Registry);
        window.Show(fixture.Window);
        await Settle(window);
        Assert.True(window.Width <= window.MaxWidth && window.Height <= window.MaxHeight);
        Assert.True(window.Width < 16000 && window.Height < 16000);
        var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        Assert.NotNull(screen);
        Assert.InRange(window.Position.X, screen.WorkingArea.X, screen.WorkingArea.Right);
        Assert.InRange(window.Position.Y, screen.WorkingArea.Y, screen.WorkingArea.Bottom);
        window.Close();
        await Until(() => !window.IsVisible);
    }

    [AvaloniaFact]
    public async Task Reset_window_sizes_preserves_unselected_preferences_and_unknown_fields()
    {
        using var fixture = new DesktopFixture();
        var store = fixture.Window.DialogSizes;
        await store.SaveAsync(DialogSizeFamily.Settings, new DialogSize(800, 600));
        await store.SaveAsync(DialogSizeFamily.Help, new DialogSize(900, 700));
        var json = JsonNode.Parse(await File.ReadAllTextAsync(store.FilePath))!;
        json["Extra"] = "kept";
        json["Families"]!["Settings"]!["Extra"] = "kept";
        await File.WriteAllTextAsync(store.FilePath, json.ToJsonString());
        var window = new ResetWindow(fixture.Shell);
        window.Show(fixture.Window);
        await Settle(window);
        Find<CheckBox>(window, "Recent history (including pinned references)").IsChecked = false;
        Find<CheckBox>(window, "Remembered window sizes").IsChecked = true;
        Click(Find<Button>(window, "Reset selected application data"));
        await Until(() => !window.IsVisible);
        Assert.Null((await store.GetAsync(DialogSizeFamily.Settings)).Size);
        Assert.Null((await store.GetAsync(DialogSizeFamily.Help)).Size);
        Assert.True(fixture.Shell.Settings.WordWrap);
        var root = JsonNode.Parse(await File.ReadAllTextAsync(store.FilePath))!;
        Assert.Equal("kept", root["Extra"]!.GetValue<string>());
        Assert.Equal("kept", root["Families"]!["Settings"]!["Extra"]!.GetValue<string>());
    }

    [AvaloniaFact]
    public async Task Reset_window_size_failure_remains_open_and_can_be_retried()
    {
        using var fixture = new DesktopFixture();
        var store = fixture.Window.DialogSizes;
        await store.SaveAsync(DialogSizeFamily.Help, new DialogSize(900, 700));
        var window = new ResetWindow(fixture.Shell);
        window.Show(fixture.Window);
        await Settle(window);
        Find<CheckBox>(window, "Recent history (including pinned references)").IsChecked = false;
        Find<CheckBox>(window, "Remembered window sizes").IsChecked = true;
        using (var locked = new FileStream(store.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Click(Find<Button>(window, "Reset selected application data"));
            await Until(() => Find<TextBlock>(window, "Reset selection status").Text!.Contains("could not be reset"));
            Assert.True(window.IsVisible);
            Assert.True(window.IsEnabled);
            Assert.Equal(new DialogSize(900, 700), (await store.GetAsync(DialogSizeFamily.Help)).Size);
        }
        Click(Find<Button>(window, "Reset selected application data"));
        await Until(() => !window.IsVisible);
        Assert.Null((await store.GetAsync(DialogSizeFamily.Help)).Size);
    }

    [AvaloniaFact]
    public async Task Reset_window_sizes_requires_other_working_windows_to_close()
    {
        using var fixture = new DesktopFixture();
        var help = new HelpWindow(fixture.Shell.Registry);
        help.Show(fixture.Window);
        await Settle(help);
        var window = new ResetWindow(fixture.Shell);
        window.Show(fixture.Window);
        await Settle(window);
        Find<CheckBox>(window, "Recent history (including pinned references)").IsChecked = false;
        Find<CheckBox>(window, "Remembered window sizes").IsChecked = true;
        Assert.False(Find<Button>(window, "Reset selected application data").IsEnabled);
        Assert.Contains("Close other working windows", Find<TextBlock>(window, "Reset selection status").Text);
        help.Close();
        await Until(() => !help.IsVisible);
        Find<CheckBox>(window, "Remembered window sizes").IsChecked = false;
        Find<CheckBox>(window, "Remembered window sizes").IsChecked = true;
        Assert.True(Find<Button>(window, "Reset selected application data").IsEnabled);
        Click(Find<Button>(window, "Reset selected application data"));
        await Until(() => !window.IsVisible);
    }

    [AvaloniaFact]
    public async Task Failed_size_save_keeps_settings_and_pending_edits_open_for_retry()
    {
        using var fixture = new DesktopFixture();
        var store = fixture.Window.DialogSizes;
        await store.SaveAsync(DialogSizeFamily.Settings, new DialogSize(900, 700));
        var window = new SettingsWindow(fixture.Shell.Settings, fixture.Shell.Registry);
        window.Show(fixture.Window);
        await Settle(window);
        window.WorkingSettings.WordWrap = false;
        window.Width -= 80;
        await Settle(window);
        using (var locked = new FileStream(store.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            window.Close();
            await Until(() => window.OwnedWindows.OfType<PromptWindow>().Any(prompt => prompt.Title == "Window size not saved"));
            Assert.True(window.IsVisible);
            Assert.False(window.WorkingSettings.WordWrap);
            Assert.True(fixture.Shell.Settings.WordWrap);
            Click(Find<Button>(window.OwnedWindows.OfType<PromptWindow>().Single(), "Keep editing"));
            await Settle(window);
        }

        window.Close();
        await Until(() => window.OwnedWindows.OfType<PromptWindow>().Any(prompt => prompt.Title == "Discard unapplied changes?"));
        Click(Find<Button>(window.OwnedWindows.OfType<PromptWindow>().Single(), "Keep editing"));
        await Settle(window);
        Assert.True(window.IsVisible);
        Assert.False(window.WorkingSettings.WordWrap);
        Assert.True(fixture.Shell.Settings.WordWrap);
        window.Close();
        await Until(() => window.OwnedWindows.OfType<PromptWindow>().Any(prompt => prompt.Title == "Discard unapplied changes?"));
        Click(Find<Button>(window.OwnedWindows.OfType<PromptWindow>().Single(), "Discard changes"));
        await Until(() => !window.IsVisible);
        Assert.True(fixture.Shell.Settings.WordWrap);
    }

    [AvaloniaFact]
    public async Task Failed_size_save_preserves_manual_merge_and_clears_the_abandoned_result()
    {
        using var fixture = new DesktopFixture();
        var store = fixture.Window.DialogSizes;
        await store.SaveAsync(DialogSizeFamily.Merge, new DialogSize(900, 600));
        var merge = new MergeWindow("note.md", ThreeWayMerger.Merge("base", "same", "same"));
        var result = merge.ShowDialog<string?>(fixture.Window);
        await Settle(merge);
        merge.Width -= 80;
        await Settle(merge);
        var text = Find<TextBox>(merge, "Merged result");
        text.Text = "manual resolution";
        using (var locked = new FileStream(store.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Click(Find<Button>(merge, "Accept merged text"));
            await Until(() => merge.OwnedWindows.OfType<PromptWindow>().Any());
            Assert.True(merge.IsVisible);
            Assert.False(result.IsCompleted);
            Assert.Equal("manual resolution", text.Text);
            Click(Find<Button>(merge.OwnedWindows.OfType<PromptWindow>().Single(), "Keep editing"));
            await Settle(merge);
        }
        merge.Close();
        Assert.Null(await result.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    private static Window Create(DesktopFixture fixture, DialogSizeFamily family) => family switch
    {
        DialogSizeFamily.Settings => new SettingsWindow(new AppSettings(), fixture.Shell.Registry),
        DialogSizeFamily.Shortcuts => new ShortcutsWindow(fixture.Shell.Registry),
        DialogSizeFamily.Help => new HelpWindow(fixture.Shell.Registry),
        DialogSizeFamily.History => new GitHistoryWindow(Path.Combine(fixture.Docs, "note.md"), "current", "Current snapshot"),
        DialogSizeFamily.Comparison => new GitVersionWindow("note.md", "Git 1a2b3c4d", "old"),
        DialogSizeFamily.Merge => new MergeWindow("note.md", ThreeWayMerger.Merge("base", "mine", "disk")),
        DialogSizeFamily.Export => new ExportWindow("note.md", null, "current", MarkdownProfile.Extended, null, ExportFormat.Html),
        DialogSizeFamily.Print => new PrintPreviewWindow("note.md", "current", Tern.Export.ExportDefaults.PreviewOptions),
        DialogSizeFamily.AIReview => CreateReview(),
        DialogSizeFamily.Explore => CreateExplore(fixture),
        _ => throw new ArgumentOutOfRangeException(nameof(family))
    };

    private sealed class EmptyVault : IAICredentialStore
    {
        public string? Read(string id) => null;
        public void Save(string id, string secret) { }
        public void Remove(string id) { }
    }

    private static ExploreWindow CreateExplore(DesktopFixture fixture)
    {
        var workspace = fixture.Shell.Workspace!;
        var ai = new AIWorkspaceService(Path.Combine(fixture.AppData, "explore-ai"), new EmptyVault());
        ai.Reload();
        return new ExploreWindow(new ExploreHost(fixture.Shell.OpenWorkspaces.ToArray(), workspace, workspace.Root, "test", ai, (_, _) => Task.CompletedTask, _ => Task.CompletedTask, false));
    }

    private static Window CreateReview()
    {
        var window = new Window();
        DialogParts.Setup(window, "Ask your workspace", 860, 660, DialogGuidance.AIReview, sizeFamily: DialogSizeFamily.AIReview);
        return window;
    }

    private static T Find<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => AutomationProperties.GetName(control) == name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task Settle(Window window)
    {
        for (var i = 0; i < 5; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            Dispatcher.UIThread.RunJobs();
            if (elapsed.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("The window did not reach the expected state.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }
}
