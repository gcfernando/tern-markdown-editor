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

public sealed class ShortcutManagerTests
{
    private static void Pump(Window w) { Dispatcher.UIThread.RunJobs(); w.UpdateLayout(); }
    private static Button Action(Window w, string label) => w.GetVisualDescendants().OfType<Button>()
        .Single(b => b.IsEffectivelyVisible && (AutomationProperties.GetName(b) == label || Equals(b.Content, label)));
    private static void Click(Window w, string label)
    {
        Pump(w);
        var button = Action(w, label);
        Assert.True(button.IsEffectivelyEnabled, label);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(w);
    }

    private static void Press(Window window, PhysicalKey key, RawInputModifiers modifiers)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        Pump(window);
    }

    private static void Capture(Window window, string name)
    {
        Pump(window);
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(Screenshots.Folder, "guided-" + name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    [AvaloniaFact]
    public void Search_by_alias_and_keys_and_preview_a_conflict_without_executing_commands()
    {
        using var f = new DesktopFixture();
        var w = new ShortcutsWindow(f.Shell.Registry);
        w.Show(f.Window);
        Pump(w);
        Assert.InRange(w.Commands.ItemCount, 10, 15);
        Capture(w, "shortcuts");
        var search = w.GetVisualDescendants().OfType<TextBox>().Single(c => AutomationProperties.GetName(c) == "Search keyboard shortcuts");
        foreach (var (query, expected) in new[] { ("make pdf", CommandIds.ExportAs), ("tick task", CommandIds.ToggleTaskAtCaret),
                     ("checkbox", CommandIds.ToggleTask), ("Ctrl+S", CommandIds.Save) })
        {
            search.Text = query;
            Pump(w);
            Assert.Equal(expected, Assert.IsType<ShortcutsWindow.ShortcutRow>(w.Commands.SelectedItem).Id);
        }
        search.Focus();
        Press(w, PhysicalKey.Enter, RawInputModifiers.None);
        Assert.True(Action(w, "Save").IsDefault);
        Press(w, PhysicalKey.Escape, RawInputModifiers.None);
        Assert.True(Action(w, "Close shortcuts").IsCancel);
        Click(w, "Find by keys");
        Press(w, PhysicalKey.S, RawInputModifiers.Control);
        Assert.Empty(f.Shell.Tabs);
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("File → Save", StringComparison.Ordinal) == true);
        Click(w, "Change shortcut");
        Press(w, PhysicalKey.S, RawInputModifiers.Control);
        Assert.False(Action(w, "Save").IsEnabled);
        Press(w, PhysicalKey.F4, RawInputModifiers.Alt);
        Assert.False(Action(w, "Save").IsEnabled);
        Press(w, PhysicalKey.P, RawInputModifiers.Control);
        Capture(w, "shortcut-conflict");
        Click(w, "Review move");
        var prompt = Assert.Single(w.OwnedWindows.OfType<PromptWindow>());
        Click(prompt, "Cancel");
        Pump(w);
        Assert.Equal("Ctrl+P", f.Shell.Registry.GetGesture(CommandIds.Print));
        Assert.Equal("Ctrl+S", f.Shell.Registry.GetGesture(CommandIds.Save));
        Click(w, "Cancel");
        w.Close();
    }

    [AvaloniaFact]
    public async Task Moving_then_undoing_a_shortcut_restores_both_commands()
    {
        using var f = new DesktopFixture();
        var w = new ShortcutsWindow(f.Shell.Registry);
        w.Show(f.Window);
        Click(w, "Change · Save");
        Press(w, PhysicalKey.P, RawInputModifiers.Control);
        Click(w, "Review move");
        Click(Assert.Single(w.OwnedWindows.OfType<PromptWindow>()), "Move shortcut");
        await Until(() => w.Commands.IsEffectivelyVisible);
        Assert.Null(f.Shell.Registry.GetGesture(CommandIds.Print));
        Assert.Equal("Ctrl+P", f.Shell.Registry.GetGesture(CommandIds.Save));
        Click(w, "Undo");
        Assert.Equal("Ctrl+S", f.Shell.Registry.GetGesture(CommandIds.Save));
        Assert.Equal("Ctrl+P", f.Shell.Registry.GetGesture(CommandIds.Print));
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Settings_owns_changes_until_the_user_applies_or_discards_them(bool apply)
    {
        using var f = new DesktopFixture();
        var opening = f.Window.RunCommandAsync(CommandIds.Settings);
        var settings = Assert.Single(f.Window.OwnedWindows.OfType<SettingsWindow>());
        settings.GetVisualDescendants().OfType<TextBox>().Single(c => AutomationProperties.GetName(c) == "Find a setting").Text = "keyboard";
        Click(settings, "Edit keyboard shortcuts");
        var w = Assert.Single(settings.OwnedWindows.OfType<ShortcutsWindow>());
        Click(w, "Change · Save");
        Press(w, PhysicalKey.F12, RawInputModifiers.Control | RawInputModifiers.Alt);
        Click(w, "Save");
        Assert.Contains("Apply in Settings", w.Message);
        Click(w, "Close shortcuts");
        Assert.Equal("Ctrl+S", f.Shell.Registry.GetGesture(CommandIds.Save));
        if (apply) Click(settings, "Apply");
        else
        {
            settings.Close();
            Click(Assert.Single(settings.OwnedWindows.OfType<PromptWindow>()), "Discard changes");
        }
        await opening.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(apply ? "Ctrl+Alt+F12" : "Ctrl+S", f.Shell.Registry.GetGesture(CommandIds.Save));
    }

    [AvaloniaFact]
    public void Add_remove_and_restore_default_preserve_other_bindings()
    {
        using var f = new DesktopFixture();
        var w = new ShortcutsWindow(f.Shell.Registry);
        w.Show(f.Window);
        Click(w, "Change · Save");
        Click(w, "Remove shortcut");
        Assert.Null(f.Shell.Registry.GetGesture(CommandIds.Save));
        Click(w, "Unassigned");
        var search = w.GetVisualDescendants().OfType<TextBox>().Single(c => AutomationProperties.GetName(c) == "Search keyboard shortcuts");
        search.Text = "Save";
        Click(w, "Add shortcut · Save");
        Press(w, PhysicalKey.F12, RawInputModifiers.Control | RawInputModifiers.Alt);
        Click(w, "Save");
        Assert.Equal("Ctrl+Alt+F12", f.Shell.Registry.GetGesture(CommandIds.Save));
        Click(w, "Customized");
        Click(w, "Change · Save");
        Click(w, "Restore default");
        Assert.Equal("Ctrl+S", f.Shell.Registry.GetGesture(CommandIds.Save));
        Assert.Equal("Ctrl+P", f.Shell.Registry.GetGesture(CommandIds.Print));
        w.Close();
    }

    [AvaloniaFact]
    public async Task Change_from_help_saves_immediately_and_undo_restores_the_menu_and_disk()
    {
        using var f = new DesktopFixture();
        var opening = f.Window.RunCommandAsync(CommandIds.Shortcuts);
        var w = Assert.Single(f.Window.OwnedWindows.OfType<ShortcutsWindow>());
        Click(w, "Change · Save");
        Press(w, PhysicalKey.F12, RawInputModifiers.Control | RawInputModifiers.Alt);
        Click(w, "Save");
        await f.WaitForSettingsAsync(s => s.KeyBindings.GetValueOrDefault(CommandIds.Save) == "Ctrl+Alt+F12");
        await Until(() => w.Commands.IsEffectivelyVisible);
        var menu = CommandSurfaceTests.Entries(f.Window.ApplicationMenu).Single(i => Equals(i.Tag, CommandIds.Save));
        Assert.Equal(Key.F12, menu.InputGesture!.Key);
        Click(w, "Customized");
        Assert.Contains(w.Commands.Items.OfType<ShortcutsWindow.ShortcutRow>(), r => r.Id == CommandIds.Save);
        Click(w, "Undo");
        await Until(() => f.Shell.Registry.GetGesture(CommandIds.Save) == "Ctrl+S" && menu.InputGesture?.Key == Key.S);
        await f.WaitForSettingsAsync(s => !s.KeyBindings.ContainsKey(CommandIds.Save));
        Click(w, "Close shortcuts");
        await opening.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 250 && !done(); i++)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(done());
    }
}
