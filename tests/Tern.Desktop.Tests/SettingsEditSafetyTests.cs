using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Settings;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed class SettingsEditSafetyTests
{
    [AvaloniaTheory]
    [InlineData("Folders to skip")]
    [InlineData("Workspace exclusion patterns")]
    public async Task Settings_reject_invalid_regex_and_apply_the_corrected_rule(string name)
    {
        using var fixture = new DesktopFixture();
        var live = new AppSettings();
        var window = new SettingsWindow(live, initialCategory: "Workspace");
        window.Show(fixture.Window);
        try
        {
            Find<TextBox>(window, "Find a setting").Text = name;
            Pump(window);
            var editor = Find<TextBox>(window, name);
            editor.Text = "\nregex:[";
            Pump(window);
            Click(Find<Button>(window, "Apply"));
            await Settle();
            Assert.True(window.IsVisible);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text?.Contains($"{name}, line 2", StringComparison.Ordinal) == true);
            editor.Text = "regex:^draft-[0-9]+$";
            Pump(window);
            Click(Find<Button>(window, "Apply"));
            await Settle();
            Assert.False(window.IsVisible);
            Assert.Equal(["regex:^draft-[0-9]+$"], name == "Folders to skip" ? live.SkippedFolders : live.WorkspaceExclusions);
        }
        finally { await DiscardAndClose(window); }
    }

    [AvaloniaTheory]
    [InlineData("Find a setting", "font")]
    [InlineData("Editor font", "Consolas")]
    [InlineData("Workspace exclusion patterns", "drafts/**")]
    public async Task Enter_in_settings_text_fields_never_commits_or_closes(string name, string text)
    {
        using var f = new DesktopFixture();
        var commits = 0;
        var window = new SettingsWindow(new AppSettings(), commit: () => commits++);
        window.Show(f.Window);
        try
        {
            if (name != "Find a setting") Find<TextBox>(window, "Find a setting").Text = name == "Editor font" ? "font" : name;
            Pump(window);
            var input = Find<TextBox>(window, name);
            input.Focus(); input.Text = text; input.CaretIndex = text.Length;
            window.KeyPress(Key.Enter, RawInputModifiers.None, default, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, default, null);
            Pump(window);
            Assert.True(window.IsVisible);
            Assert.Equal(0, commits);
            if (input.AcceptsReturn) Assert.Contains('\n', input.Text!);
        }
        finally { await DiscardAndClose(window); }
    }

    [AvaloniaTheory]
    [InlineData("cancel")]
    [InlineData("escape")]
    [InlineData("close")]
    public async Task Dismissing_pending_settings_requires_an_explicit_discard_and_keeps_last_applied_values(string method)
    {
        using var f = new DesktopFixture();
        var live = new AppSettings();
        var window = new SettingsWindow(live);
        window.Show(f.Window);
        try
        {
            window.WorkingSettings.WordWrap = false;
            Click(Find<Button>(window, "Apply"));
            await Task.Delay(150); Dispatcher.UIThread.RunJobs();
            Assert.False(live.WordWrap);
            Assert.False(window.IsVisible);
            window = new SettingsWindow(live);
            window.Show(f.Window);
            window.WorkingSettings.WordWrap = true;
            if (method == "cancel") Click(Find<Button>(window, "Cancel"));
            else if (method == "close") window.Close();
            else
            {
                Find<TextBox>(window, "Find a setting").Focus();
                window.KeyPress(Key.Escape, RawInputModifiers.None, default, null);
                window.KeyRelease(Key.Escape, RawInputModifiers.None, default, null);
            }
            var prompt = Assert.Single(window.OwnedWindows.OfType<PromptWindow>());
            var discard = Find<Button>(prompt, "Discard changes");
            Assert.Contains("danger", discard.Classes);
            Assert.False(discard.IsDefault);
            Assert.True(Find<Button>(prompt, "Keep editing").IsDefault);
            Click(Find<Button>(prompt, "Keep editing"));
            await Settle();
            Assert.True(window.IsVisible);
            Assert.True(window.WorkingSettings.WordWrap);
            Assert.False(live.WordWrap);
            window.Close();
            prompt = Assert.Single(window.OwnedWindows.OfType<PromptWindow>());
            Click(Find<Button>(prompt, "Discard changes"));
            await Settle();
            Assert.False(window.IsVisible);
            Assert.False(live.WordWrap);
        }
        finally { await DiscardAndClose(window); }
    }

    [AvaloniaFact]
    public async Task Saved_workspace_queries_remain_private_after_apply_and_cancel_preserves_applied_queries()
    {
        using var f = new DesktopFixture();
        var live = new AppSettings { SavedWorkspaceSearches = { [f.Docs] = ["tag:planning"] } };
        var window = new SettingsWindow(live);
        window.Show(f.Window);
        try
        {
            window.WorkingSettings.SavedWorkspaceSearches[f.Docs].Add("path:drafts");
            Assert.Single(live.SavedWorkspaceSearches[f.Docs]);
            Click(Find<Button>(window, "Apply"));
            Assert.Equal(["tag:planning", "path:drafts"], live.SavedWorkspaceSearches[f.Docs]);
            window.WorkingSettings.SavedWorkspaceSearches[f.Docs].Clear();
            await DiscardAndClose(window);
            Assert.Equal(["tag:planning", "path:drafts"], live.SavedWorkspaceSearches[f.Docs]);
        }
        finally { await DiscardAndClose(window); }
    }

    [AvaloniaFact]
    public async Task Category_reset_is_unavailable_for_cross_category_search_results()
    {
        using var f = new DesktopFixture();
        var window = new SettingsWindow(new AppSettings());
        window.Show(f.Window);
        try
        {
            var reset = Find<Button>(window, "Reset this category to defaults");
            Assert.True(reset.IsEnabled);
            Find<TextBox>(window, "Find a setting").Text = "font";
            Pump(window);
            Assert.False(reset.IsEnabled);
            Find<TextBox>(window, "Find a setting").Text = "";
            Pump(window);
            Assert.True(reset.IsEnabled);
        }
        finally { await DiscardAndClose(window); }
    }

    [AvaloniaFact]
    public async Task Locked_settings_apply_keeps_the_dispatcher_responsive_and_newer_edits_pending()
    {
        using var f = new DesktopFixture();
        Assert.True(f.Shell.SaveSettings());
        var path = Path.Combine(f.Shell.Paths.SettingsDirectory, "settings.json");
        var window = new SettingsWindow(f.Shell.Settings, f.Shell.Registry, commitTransactionAsync: async (apply, rollback) =>
        {
            if (!await f.Shell.CommitSettingsAsync(apply, rollback)) throw new IOException("Synthetic settings write failed.");
        });
        window.Show(f.Window);
        try
        {
            Find<TextBox>(window, "Find a setting").Text = "Wrap long lines";
            Pump(window);
            var wrap = Find<CheckBox>(window, "Wrap long lines");
            wrap.IsChecked = false;
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Click(Find<Button>(window, "Apply"));
                await Task.Delay(150);
                Dispatcher.UIThread.RunJobs();
                Assert.False(Find<Button>(window, "Apply").IsEnabled);
                wrap.IsChecked = true;
                window.Close();
                Assert.True(window.IsVisible);
                Assert.True(window.WorkingSettings.WordWrap);
            }
            await WaitUntil(() => Find<Button>(window, "Apply").IsEnabled);
            Assert.False(f.Shell.Settings.WordWrap);
            Assert.False(new SettingsStore(f.Shell.Paths.SettingsDirectory).Load().WordWrap);
            Assert.True(window.WorkingSettings.WordWrap);
            window.Close();
            Click(Find<Button>(Assert.Single(window.OwnedWindows.OfType<PromptWindow>()), "Discard changes"));
            await Settle();
            Assert.False(window.IsVisible);
            Assert.False(f.Shell.Settings.WordWrap);
        }
        finally { await DiscardAndClose(window); }
    }

    private static async Task DiscardAndClose(Window window)
    {
        if (!window.IsVisible) return;
        window.Close();
        foreach (var prompt in window.OwnedWindows.OfType<PromptWindow>().ToArray())
            Click(Find<Button>(prompt, "Discard changes"));
        await Settle();
    }
    private static async Task Settle() { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
    private static T Find<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>()
        .Single(control => AutomationProperties.GetName(control) == name || control is Button button && Equals(button.Content, name));
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Pump(Window window) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 250 && !condition(); attempt++)
        { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        Assert.True(condition(), "The asynchronous settings operation did not finish.");
    }
}
