using Avalonia;
using Avalonia.Automation;
using Tern.Desktop.Views;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Settings;
using Tern.Desktop.Services;

namespace Tern.Desktop.Tests;

public sealed class AIPopupLayoutTests
{
    private static readonly double[] DisplayScales = [1d, 1.5, 2d];

    public static IEnumerable<object[]> Layouts => from size in new[] { (900, 560), (1280, 800) }
        from scale in DisplayScales
        from theme in new[] { ThemeChoice.Midnight, ThemeChoice.Paper }
        select new object[] { size.Item1, size.Item2, scale, theme };

    [AvaloniaTheory]
    [MemberData(nameof(Layouts))]
    public async Task Writing_dialog_handles_long_connections_without_horizontal_scrolling(int width, int height, double scale, ThemeChoice theme)
    {
        var path = "http://localhost:11434/" + string.Join('/', Enumerable.Repeat("long-endpoint-segment", 10)) + "/api/chat";
        using var f = new DesktopFixture(directory =>
        {
            new AIProfileStore(directory).Save([
                new(Guid.NewGuid().ToString("N"), "Local model " + new string('X', 65), "ollama-chat", path, "test-model")
            ]);
            return new AIWorkspaceService(directory, new Vault(), createClient: () => throw new InvalidOperationException("Opening a popup must not contact AI."));
        });
        f.Window.AIWorkspace.Reload();
        f.Window.AIWorkspace.Select(f.Window.AIWorkspace.Connections.Single().Id);
        f.Window.Width = width; f.Window.Height = height;
        f.Shell.Settings.Theme = theme; f.Shell.Settings.UiScale = scale;
        f.Window.ApplyTheme(); f.Window.ApplySettings();
        f.Shell.NewDocument("Draft");
        f.Window.ShowAIWritingPrompt();
        Pump(f);
        var dialog = Assert.Single(f.Window.OwnedWindows.OfType<WriteWithAIWindow>());
        dialog.Width = width;
        dialog.Height = height;
        dialog.UpdateLayout();
        CheckWidth(dialog.Panel);
        var connection = Assert.Single(dialog.Panel.GetVisualDescendants().OfType<ComboBox>(),
            combo => combo.SelectedItem is WorkspaceConnection);
        Assert.Equal(path, Assert.IsType<WorkspaceConnection>(connection.SelectedItem).Destination);
        Capture(dialog, $"{theme}-{width}-{height}-{scale}-writing");
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Closed += (_, _) => closed.TrySetResult();
        dialog.Close();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(f.Window.WritingPanel);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void No_writer_blocks_writing_while_saved_mcp_remains_available(bool tools)
    {
        using var f = new DesktopFixture(directory =>
        {
            var vault = new Vault();
            if (tools) new IntegrationProfileStore(directory, vault).Save(new IntegrationProfile(Guid.NewGuid().ToString("N"), "mcp", "Research tools", "https://tools.example/mcp"), "");
            return new AIWorkspaceService(directory, vault);
        });
        f.Shell.NewDocument("Draft");
        f.Window.ShowAIWritingPrompt();
        Pump(f);
        Assert.Empty(f.Window.OwnedWindows.OfType<WriteWithAIWindow>());
        Assert.False(f.Window.CanRunCommand(Tern.App.Commands.CommandIds.AskAI));
        Assert.Equal(tools, f.Window.CanRunCommand(Tern.App.Commands.CommandIds.ConnectWithMcp));
    }

    [AvaloniaFact]
    public async Task Compact_search_options_reuse_the_same_popup_shell()
    {
        using var f = new DesktopFixture();
        f.Window.Width = 900;
        f.Shell.NewDocument("Find this note");
        f.Window.ShowFindBar(false);
        await f.Window.SearchAsync("note");
        f.Window.FindOptionsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(f);
        var presenter = Assert.Single(f.Window.FindOptionsPanel.GetVisualAncestors().OfType<FlyoutPresenter>());
        Assert.Contains("tern-popup", presenter.Classes);
        Assert.True(f.Window.CaseToggle.IsEffectivelyVisible);
        Assert.True(f.Window.WordToggle.IsEffectivelyVisible);
        Assert.True(f.Window.RegexToggle.IsEffectivelyVisible);
        CheckWidth(presenter);
    }

    private static void CheckWidth(Visual root)
    {
        Assert.DoesNotContain(root.GetVisualDescendants().OfType<ScrollBar>(), b => b.Orientation == Orientation.Horizontal && b.IsEffectivelyVisible);
        foreach (var scroll in root.GetVisualDescendants().OfType<ScrollViewer>().Where(s => s.IsEffectivelyVisible))
        {
            Assert.True(scroll.Extent.Width <= scroll.Viewport.Width + 1,
                $"Horizontal overflow: {scroll.Name} extent={scroll.Extent.Width}, viewport={scroll.Viewport.Width}");
            Assert.Equal(0, scroll.Offset.X);
        }
    }

    private static void Pump(DesktopFixture f)
    {
        for (var i = 0; i < 6; i++) { f.Window.UpdateLayout(); foreach (var dialog in f.Window.OwnedWindows) dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void Capture(TopLevel root, string name)
    {
        var folder = Path.Combine(Screenshots.Folder, "ai-popup-fix");
        Directory.CreateDirectory(folder);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(3);
        using var frame = root.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(folder, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private sealed class Vault : IAICredentialStore
    {
        public string? Read(string id) => null;
        public void Save(string id, string secret) { }
        public void Remove(string id) { }
    }
}
