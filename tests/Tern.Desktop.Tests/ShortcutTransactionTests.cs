using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed class ShortcutTransactionTests
{
    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Menu_and_Settings_shortcut_edits_are_private_until_applied_and_Cancel_keeps_last_apply(bool fromSettings, bool apply)
    {
        using var f = new DesktopFixture();
        var before = f.Shell.Registry.GetGesture(CommandIds.ViewReading);
        var opening = f.Window.RunCommandAsync(fromSettings ? CommandIds.Settings : CommandIds.Shortcuts);
        SettingsWindow? settings = null;
        if (fromSettings)
        {
            settings = Assert.Single(f.Window.OwnedWindows.OfType<SettingsWindow>());
            Find<TextBox>(settings, "Find a setting").Text = "keyboard";
            Pump(settings);
            Click(Find<Button>(settings, "Edit keyboard shortcuts"));
        }
        var owner = (Window?)settings ?? f.Window;
        var window = Assert.Single(owner.OwnedWindows.OfType<ShortcutsWindow>());
        try
        {
            Assert.True(await window.TryAssignAsync(CommandIds.ViewReading, "Ctrl+Alt+F9"));
            Assert.Equal(before, f.Shell.Registry.GetGesture(CommandIds.ViewReading));
            if (apply)
            {
                Click(Find<Button>(window, "Apply"));
                await WaitUntil(() => window.Message == "Shortcuts applied.");
                Assert.True(await window.TryAssignAsync(CommandIds.ViewReading, "Ctrl+Alt+F10"));
            }
            Click(Find<Button>(window, "Cancel"));
            Click(Find<Button>(Assert.Single(window.OwnedWindows.OfType<PromptWindow>()), "Discard changes"));
            await Settle();
            if (settings is not null) Click(Find<Button>(settings, "Apply"));
            await opening.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(apply ? "Ctrl+Alt+F9" : before, f.Shell.Registry.GetGesture(CommandIds.ViewReading));
            Assert.Equal(apply ? "Ctrl+Alt+F9" : null,
                f.Shell.Settings.KeyBindings.GetValueOrDefault(CommandIds.ViewReading));
        }
        finally
        {
            await DiscardAndClose(window);
            if (settings?.IsVisible == true)
            {
                settings.Close();
                foreach (var prompt in settings.OwnedWindows.OfType<PromptWindow>().ToArray())
                    Click(Find<Button>(prompt, "Discard changes"));
                await Settle();
            }
        }
    }

    [AvaloniaFact]
    public async Task Changes_made_during_apply_from_close_remain_pending()
    {
        using var f = new DesktopFixture();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new ShortcutsWindow(f.Shell.Registry, commitAsync: async () =>
        {
            started.TrySetResult();
            await release.Task;
        });
        window.Show(f.Window);
        try
        {
            Assert.True(await window.TryAssignAsync(CommandIds.ViewReading, "Ctrl+Alt+F9"));
            window.Close();
            Click(Find<Button>(Assert.Single(window.OwnedWindows.OfType<PromptWindow>()), "Apply changes"));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(await window.TryAssignAsync(CommandIds.ViewReading, "Ctrl+Alt+F10"));
            release.TrySetResult();
            await WaitUntil(() => window.Message.Contains("Newer edits", StringComparison.Ordinal));
            Assert.True(window.IsVisible);
            Assert.Equal("Ctrl+Alt+F9", f.Shell.Registry.GetGesture(CommandIds.ViewReading));
            Assert.Equal("Ctrl+Alt+F10", window.WorkingRegistry.GetGesture(CommandIds.ViewReading));
            window.Close();
            Click(Find<Button>(Assert.Single(window.OwnedWindows.OfType<PromptWindow>()), "Discard changes"));
            await Settle();
            Assert.False(window.IsVisible);
            Assert.Equal("Ctrl+Alt+F9", f.Shell.Registry.GetGesture(CommandIds.ViewReading));
        }
        finally { release.TrySetResult(); await DiscardAndClose(window); }
    }

    [AvaloniaFact]
    public async Task Failed_shortcut_Apply_preserves_live_assignments_and_pending_edits_for_retry()
    {
        using var f = new DesktopFixture();
        var before = f.Shell.Registry.GetGesture(CommandIds.ViewReading);
        var fail = true;
        var window = new ShortcutsWindow(f.Shell.Registry, commit: () => { if (fail) throw new IOException("Synthetic sharing failure."); });
        window.Show(f.Window);
        try
        {
            await window.TryAssignAsync(CommandIds.ViewReading, "Ctrl+Alt+F9");
            Click(Find<Button>(window, "Apply"));
            Assert.True(window.IsVisible);
            Assert.Equal(before, f.Shell.Registry.GetGesture(CommandIds.ViewReading));
            Assert.Contains("could not", window.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Ctrl+Alt+F9", window.WorkingRegistry.GetGesture(CommandIds.ViewReading));
            fail = false;
            Click(Find<Button>(window, "Apply"));
            Assert.True(window.IsVisible);
            Assert.Equal("Ctrl+Alt+F9", f.Shell.Registry.GetGesture(CommandIds.ViewReading));
            Click(Find<Button>(window, "Close shortcuts"));
            Assert.False(window.IsVisible);
        }
        finally { await DiscardAndClose(window); }
    }

    [AvaloniaFact]
    public async Task Reset_all_requires_danger_confirmation_and_can_be_undone()
    {
        using var f = new DesktopFixture();
        f.Shell.Registry.ForceBinding(CommandIds.ViewReading, "Ctrl+Alt+F9");
        var window = new ShortcutsWindow(f.Shell.Registry);
        window.Show(f.Window);
        try
        {
            void Restore()
            {
                var more = Find<Button>(window, "More options");
                var flyout = Assert.IsType<Flyout>(more.Flyout);
                flyout.ShowAt(more);
                Pump(window);
                Click(Find<Button>(Assert.IsType<StackPanel>(flyout.Content), "Restore all defaults"));
            }
            Restore();
            var prompt = Assert.Single(window.OwnedWindows.OfType<PromptWindow>());
            var reset = Find<Button>(prompt, "Restore defaults");
            Assert.Contains("danger", reset.Classes);
            Assert.False(reset.IsDefault);
            Click(Find<Button>(prompt, "Cancel"));
            await Settle();
            Assert.Equal("Ctrl+Alt+F9", window.WorkingRegistry.GetGesture(CommandIds.ViewReading));
            Restore();
            prompt = Assert.Single(window.OwnedWindows.OfType<PromptWindow>());
            Click(Find<Button>(prompt, "Restore defaults"));
            await Settle();
            var standard = CommandRegistry.CreateDefault().GetGesture(CommandIds.ViewReading);
            Assert.Equal(standard, window.WorkingRegistry.GetGesture(CommandIds.ViewReading));
            Assert.Equal(standard, f.Shell.Registry.GetGesture(CommandIds.ViewReading));
            Click(Find<Button>(window, "Undo"));
            await Settle();
            Assert.Equal("Ctrl+Alt+F9", f.Shell.Registry.GetGesture(CommandIds.ViewReading));
        }
        finally { await DiscardAndClose(window); }
    }

    [AvaloniaTheory]
    [InlineData("cancel")]
    [InlineData("escape")]
    [InlineData("close")]
    public async Task Pending_shortcuts_offer_apply_discard_or_keep_editing_once(string method)
    {
        using var f = new DesktopFixture();
        var original = f.Shell.Registry.GetGesture(CommandIds.ViewReading);
        var window = new ShortcutsWindow(f.Shell.Registry);
        window.Show(f.Window);
        try
        {
            Assert.True(await window.TryAssignAsync(CommandIds.ViewReading, "Ctrl+Alt+F9"));
            if (method == "cancel") Click(Find<Button>(window, "Cancel"));
            else if (method == "close") window.Close();
            else
            {
                Find<TextBox>(window, "Search keyboard shortcuts").Focus();
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            }
            var prompt = Assert.Single(window.OwnedWindows.OfType<PromptWindow>());
            window.Close();
            Assert.Single(window.OwnedWindows.OfType<PromptWindow>());
            Assert.True(Find<Button>(prompt, "Keep editing").IsDefault);
            Assert.Contains("danger", Find<Button>(prompt, "Discard changes").Classes);
            Click(Find<Button>(prompt, "Keep editing"));
            await Settle();
            Assert.True(window.IsVisible);
            Assert.Equal(original, f.Shell.Registry.GetGesture(CommandIds.ViewReading));
            Assert.Equal("Ctrl+Alt+F9", window.WorkingRegistry.GetGesture(CommandIds.ViewReading));
            window.Close();
            Click(Find<Button>(Assert.Single(window.OwnedWindows.OfType<PromptWindow>()), "Apply changes"));
            await Settle();
            Assert.False(window.IsVisible);
            Assert.Equal("Ctrl+Alt+F9", f.Shell.Registry.GetGesture(CommandIds.ViewReading));
        }
        finally { await DiscardAndClose(window); }
    }

    [AvaloniaFact]
    public async Task Escape_cancels_recording_before_asking_about_pending_changes()
    {
        using var f = new DesktopFixture();
        var window = new ShortcutsWindow(f.Shell.Registry);
        window.Show(f.Window);
        try
        {
            Assert.True(await window.TryAssignAsync(CommandIds.ViewReading, "Ctrl+Alt+F9"));
            Click(Find<Button>(window, "Change · Save"));
            var capture = Find<TextBox>(window, "New shortcut");
            capture.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBox>(), c => AutomationProperties.GetName(c) == "New shortcut");
            Assert.Empty(window.OwnedWindows.OfType<PromptWindow>());
            Assert.True(window.IsVisible);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            var prompt = Assert.Single(window.OwnedWindows.OfType<PromptWindow>());
            Click(Find<Button>(prompt, "Discard changes"));
            await Settle();
            Assert.False(window.IsVisible);
        }
        finally { await DiscardAndClose(window); }
    }

    [AvaloniaFact]
    public async Task Failed_apply_from_close_keeps_pending_work_and_can_be_retried()
    {
        using var f = new DesktopFixture();
        var before = f.Shell.Registry.GetGesture(CommandIds.ViewReading);
        var fail = true;
        var window = new ShortcutsWindow(f.Shell.Registry, commit: () => { if (fail) throw new IOException("Synthetic failure."); });
        window.Show(f.Window);
        try
        {
            Assert.True(await window.TryAssignAsync(CommandIds.ViewReading, "Ctrl+Alt+F9"));
            window.Close();
            Click(Find<Button>(Assert.Single(window.OwnedWindows.OfType<PromptWindow>()), "Apply changes"));
            await Settle();
            Assert.True(window.IsVisible);
            Assert.Equal(before, f.Shell.Registry.GetGesture(CommandIds.ViewReading));
            Assert.Equal("Ctrl+Alt+F9", window.WorkingRegistry.GetGesture(CommandIds.ViewReading));
            Assert.Contains("could not", window.Message, StringComparison.OrdinalIgnoreCase);
            fail = false;
            window.Close();
            Click(Find<Button>(Assert.Single(window.OwnedWindows.OfType<PromptWindow>()), "Apply changes"));
            await Settle();
            Assert.False(window.IsVisible);
            Assert.Equal("Ctrl+Alt+F9", f.Shell.Registry.GetGesture(CommandIds.ViewReading));
        }
        finally { await DiscardAndClose(window); }
    }

    [AvaloniaFact]
    public async Task Closing_without_pending_changes_does_not_prompt()
    {
        using var f = new DesktopFixture();
        var window = new ShortcutsWindow(f.Shell.Registry);
        window.Show(f.Window);
        window.Close();
        await Settle();
        Assert.False(window.IsVisible);
        Assert.Empty(window.OwnedWindows.OfType<PromptWindow>());
    }

    [AvaloniaFact]
    public async Task Unavailable_saved_commands_can_be_reviewed_and_removed_without_implicit_data_loss()
    {
        using var f = new DesktopFixture();
        f.Shell.Registry.LoadOverrides(new Dictionary<string, string> { ["future.command"] = "Ctrl+F9" });
        var window = new ShortcutsWindow(f.Shell.Registry);
        window.Show(f.Window);
        try
        {
            Find<TextBox>(window, "Search keyboard shortcuts").Text = "future.command";
            Pump(window);
            var row = Assert.Single(window.Commands.Items.OfType<ShortcutsWindow.ShortcutRow>());
            window.Commands.SelectedItem = row;
            Click(Find<Button>(window, "Review · future.command"));
            Assert.Contains("inactive", Find<TextBlock>(window, "Selected command details").Text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Ctrl+F9", Find<TextBlock>(window, "Current and default shortcut").Text);
            Assert.Contains("future.command", f.Shell.Registry.Overrides.Keys);
            Click(Find<Button>(window, "Remove shortcut"));
            Assert.DoesNotContain("future.command", f.Shell.Registry.Overrides.Keys);
            window.Close();
            await Settle();
            Assert.False(window.IsVisible);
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

    private static T Find<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>()
        .Single(control => AutomationProperties.GetName(control) == name || control is Button button && Equals(button.Content, name));
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Pump(Window window) { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
    private static async Task Settle() { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 250 && !condition(); attempt++)
        { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        Assert.True(condition(), "The asynchronous shortcut operation did not finish.");
    }
}
