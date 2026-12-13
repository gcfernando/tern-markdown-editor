using Avalonia.Headless.XUnit;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Tern.Desktop.Services;
using Tern.Desktop.Views;
using Xunit;

namespace Tern.Desktop.Tests;

public sealed class ConnectionRenameTests
{
    [AvaloniaFact]
    public void Rename_validates_saves_and_updates_the_toolbar_list_and_settings_at_once()
    {
        using var f = new DesktopFixture();
        const string id = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        new AIProfileStore(f.Shell.Paths.SettingsDirectory).Save([
            new(id, "First", "chat-completions", "https://example.test/v1/chat/completions", "m"),
            new("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "Second", "chat-completions", "https://example.test/v1/chat/completions", "m")]);
        f.Window.AIWorkspace.Reload();

        Assert.Equal("Another connection already uses this name.", f.Window.AIWorkspace.Rename(id, "second"));
        Assert.Equal("Enter a name.", f.Window.AIWorkspace.Rename(id, "  "));
        Assert.Null(f.Window.AIWorkspace.Rename(id, "Renamed"));

        Assert.Contains(f.Window.AIWorkspace.Connections, c => c.Id == id && c.Name == "Renamed");
        Assert.Equal("Renamed", new AIProfileStore(f.Shell.Paths.SettingsDirectory).Load().Single(p => p.Id == id).Name);
    }

    [AvaloniaFact]
    public void Settings_rename_saves_on_Enter_and_F2_edits_the_selected_connection()
    {
        using var f = new DesktopFixture();
        const string firstId = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        new AIProfileStore(f.Shell.Paths.SettingsDirectory).Save([
            new(firstId, "First", "chat-completions", "https://example.test/v1/chat/completions", "m"),
            new("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "Second", "chat-completions", "https://example.test/v1/chat/completions", "m")]);
        f.Window.AIWorkspace.Reload();
        var settings = new SettingsWindow(f.Shell.Settings, f.Shell.Registry, initialCategory: "AI connections",
            workspaceConnections: () => f.Window.AIWorkspace.Connections, renameConnection: (id, name) => f.Window.AIWorkspace.Rename(id, name));
        settings.Show(f.Window);
        try
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var first = settings.GetVisualDescendants().OfType<InlineRename>().First(r => Avalonia.Automation.AutomationProperties.GetName(r) == "Connection name First");
            settings.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F2 });
            Assert.True(first.IsEditing);
            var box = first.GetVisualDescendants().OfType<TextBox>().Single();
            box.Text = "Work";
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Assert.Contains(f.Window.AIWorkspace.Connections, c => c.Id == firstId && c.Name == "Work");
            Assert.Contains(settings.GetVisualDescendants().OfType<InlineRename>(), r => Avalonia.Automation.AutomationProperties.GetName(r) == "Connection name Work");
        }
        finally { settings.Close(); }
    }
}
