using Avalonia.Headless.XUnit;
using Avalonia;
using Avalonia.Headless;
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
    public void Settings_card_deletes_only_after_confirmation()
    {
        using var fixture = new DesktopFixture();
        var rows = new List<WorkspaceConnection> { new("test-id", "Research", ConnectionKinds.Mcp, "", "https://example.test/mcp") };
        var settings = new SettingsWindow(fixture.Shell.Settings, initialCategory: "AI connections",
            workspaceConnections: () => rows, deleteConnection: id => { rows.RemoveAll(row => row.Id == id); return null; });
        settings.Show(fixture.Window);
        try
        {
            void Click(Window root, string caption)
            {
                root.UpdateLayout();
                var button = root.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, caption));
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), root)!.Value;
                root.MouseMove(point);
                root.MouseDown(point, MouseButton.Left);
                root.MouseUp(point, MouseButton.Left);
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            }
            settings.UpdateLayout();
            Click(settings, "Delete");
            var prompt = Assert.IsType<PromptWindow>(Assert.Single(settings.OwnedWindows));
            Assert.Single(rows);
            Assert.Contains("Research", Assert.Single(prompt.GetVisualDescendants().OfType<SelectableTextBlock>()).Text);
            var confirm = prompt.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Yes, delete"));
            Assert.Contains("danger", confirm.Classes);
            Assert.False(confirm.IsDefault);
            Click(prompt, "Cancel");
            Assert.Single(rows);
            Click(settings, "Delete");
            Click(Assert.Single(settings.OwnedWindows), "Yes, delete");
            Assert.Empty(rows);
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, "Delete"));
        }
        finally { settings.Close(); }
    }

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
