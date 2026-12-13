using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Tern.App.Shell;
using Tern.Desktop.Services;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed class ExploreWindowTests
{
    private sealed class EmptyVault : IAICredentialStore
    {
        public string? Read(string id) => null;
        public void Save(string id, string secret) { }
        public void Remove(string id) { }
    }

    private static Button Find(Window window, string text) =>
        window.GetVisualDescendants().OfType<Button>().First(b => b.IsVisible && b.Content as string == text);

    [AvaloniaFact]
    public async Task Wizard_runs_a_local_keyword_search_when_no_AI_is_saved_and_cannot_go_on_with_an_invalid_folder()
    {
        using var f = new DesktopFixture();
        File.WriteAllText(Path.Combine(f.Docs, "launch.md"), "# Launch\nThe launch date decision was made in March.");
        File.WriteAllText(Path.Combine(f.Docs, "plain.txt"), "The launch date decision was also written down here.");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        var workspace = f.Shell.Workspace!;
        for (var i = 0; i < 100 && workspace.ContentReadiness == WorkspaceContentReadiness.Preparing; i++) await Task.Delay(50);
        var ai = new AIWorkspaceService(Path.Combine(f.AppData, "explore-ai"), new EmptyVault());
        ai.Reload();
        var window = new ExploreWindow(new ExploreHost(f.Shell.OpenWorkspaces.ToArray(), workspace, workspace.Root, "test", ai, (_, _) => Task.CompletedTask, _ => Task.CompletedTask, false));
        window.Show();
        try
        {
            Assert.False(Find(window, "Next").IsEnabled);
            window.Height = 1000;
            await Task.Delay(150);
            var editor = window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().First();
            Assert.True(editor.Bounds.Height > 200, $"The question box should use the free space. Height {editor.Bounds.Height}, window {window.Bounds.Height}.");
            editor.Text = "launch date";
            Assert.True(Find(window, "Next").IsEnabled);
            Find(window, "Next").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            await Task.Delay(100);
            var outside = window.GetVisualDescendants().OfType<RadioButton>().Last();
            outside.IsChecked = true;
            Assert.False(Find(window, "Next").IsEnabled);
            window.GetVisualDescendants().OfType<RadioButton>().First().IsChecked = true;
            Assert.True(Find(window, "Next").IsEnabled);
            Find(window, "Next").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Find(window, "Next").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            var list = window.GetVisualDescendants().OfType<ListBox>().Single();
            for (var i = 0; i < 100 && (list.ItemsSource as Array)?.Length is null or 0; i++) await Task.Delay(50);
            Assert.Equal(2, (list.ItemsSource as Array)?.Length);
            var combos = window.GetVisualDescendants().OfType<ComboBox>().Where(c => c.ItemsSource is string[]).ToArray();
            var kind = combos.First(c => ((string[])c.ItemsSource!)[1] == "Markdown");
            kind.SelectedIndex = 2;
            Assert.Equal(1, (list.ItemsSource as Array)?.Length);
            kind.SelectedIndex = 0;
            var folderBox = window.GetVisualDescendants().OfType<TextBox>().First(t => t.PlaceholderText?.StartsWith("Folder or file", StringComparison.Ordinal) == true);
            folderBox.Text = "zzz-none";
            Assert.Equal(0, (list.ItemsSource as Array)?.Length);
            Find(window, "Reset filters").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, (list.ItemsSource as Array)?.Length);
            Find(window, "Select all").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, list.SelectedItems?.Count);
            Find(window, "Clear all").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, list.SelectedItems?.Count);
            Assert.Equal("Close", Find(window, "Close").Content);
            Assert.True(Find(window, "Start over").IsVisible);
            Find(window, "Start over").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(100);
            Assert.False(Find(window, "Next").Content as string == "Close");
            Assert.True(window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().First().IsVisible);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(), b => b.IsVisible && b.Content as string == "Start over");
        }
        finally { window.Close(); }
    }
}
