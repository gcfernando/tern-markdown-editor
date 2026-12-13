using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Settings;
using Tern.Desktop.Services;
using Tern.Desktop.Themes;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed class AIWritingWorkbenchTests
{
    [AvaloniaFact]
    public async Task Prompt_typing_does_not_run_connection_validation_until_send()
    {
        using var fixture = new DesktopFixture();
        new AIProfileStore(fixture.AppData).Save([
            new(Guid.NewGuid().ToString("N"), "Writing", "chat-completions",
                "https://example.test/v1/chat/completions", "model",
                DiscoveryEndpoint: "https://example.test/v1/models")
        ]);
        var workspace = new AIWorkspaceService(fixture.AppData, new Vault());
        workspace.Reload();
        workspace.Select(workspace.Connections.Single().Id);
        var validations = 0;
        var generated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var panel = new AIPromptPanel("Project plan", workspace, (_, _, _) =>
        {
            generated.TrySetResult();
            return Task.FromResult("Suggestion");
        }, () => { }, () => Task.CompletedTask, _ => { },
            validate: (_, _, _) => { validations++; return Task.FromResult<string?>(null); });
        var window = new Window { Width = 900, Height = 700, Content = panel };
        window.Show(fixture.Window);
        try
        {
            Pump(window);
            Find<ProseBox>(panel, "AI writing question").Text = "A new instruction";
            Pump(window);
            Assert.Equal(0, validations);

            await Until(() => Find<Button>(panel, "Generate AI suggestion").IsEnabled);
            Find<Button>(panel, "Generate AI suggestion").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await generated.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, validations);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task Slow_connection_check_does_not_read_the_vault_while_typing_or_send_before_validation()
    {
        using var fixture = new DesktopFixture();
        var id = Guid.NewGuid().ToString("N");
        new AIProfileStore(fixture.AppData).Save([
            new(id, "Writing", "chat-completions", "https://api.openai.com/v1/chat/completions", "model", ServiceId: "openai")
        ]);
        using var vault = new SlowVault(id);
        var workspace = new AIWorkspaceService(fixture.AppData, vault); workspace.Reload();
        workspace.Select(id);
        var generated = 0;
        var panel = new AIPromptPanel("Project plan", workspace, (_, _, _) =>
        {
            generated++;
            return Task.FromResult("Suggestion");
        }, () => { }, () => Task.CompletedTask, _ => { }, validate: (_, _, _) => Task.FromResult<string?>(null));
        var window = new Window { Width = 900, Height = 700, Content = panel };
        window.Show(fixture.Window);
        try
        {
            await vault.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var question = Find<ProseBox>(panel, "AI writing question");
            var send = Find<Button>(panel, "Generate AI suggestion");
            for (var i = 0; i < 20; i++) { question.Text += "x"; Pump(window); }
            Assert.Equal(1, vault.Reads);
            Assert.False(send.IsEnabled);
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, generated);

            vault.Release.Set();
            await Until(() => send.IsEnabled);
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => generated == 1);
        }
        finally
        {
            vault.Release.Set();
            window.Close();
            if (vault.Started.Task.IsCompleted) await vault.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [AvaloniaFact]
    public async Task A_late_check_for_an_old_connection_cannot_disable_the_new_connection()
    {
        using var fixture = new DesktopFixture();
        var first = Guid.NewGuid().ToString("N");
        var second = Guid.NewGuid().ToString("N");
        new AIProfileStore(fixture.AppData).Save([
            new(first, "First", "chat-completions", "https://api.openai.com/v1/chat/completions", "model", ServiceId: "openai"),
            new(second, "Second", "chat-completions", "https://api.openai.com/v1/chat/completions", "model", ServiceId: "openai")
        ]);
        using var vault = new SlowVault(first, missing: true);
        var workspace = new AIWorkspaceService(fixture.AppData, vault); workspace.Reload();
        workspace.Select(first);
        var panel = new AIPromptPanel("Project plan", workspace, (_, _, _) => Task.FromResult("Suggestion"),
            () => { }, () => Task.CompletedTask, workspace.Select);
        var window = new Window { Width = 900, Height = 700, Content = panel };
        window.Show(fixture.Window);
        try
        {
            await vault.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Find<ProseBox>(panel, "AI writing question").Text = "Rewrite";
            Find<ComboBox>(panel, "Writing AI connection").SelectedItem = workspace.Connections.Single(c => c.Id == second);
            var send = Find<Button>(panel, "Generate AI suggestion");
            await Until(() => send.IsEnabled);
            vault.Release.Set();
            await vault.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Pump(window);
            Assert.True(send.IsEnabled);
            Assert.Equal(second, workspace.SelectedId);
        }
        finally
        {
            vault.Release.Set();
            window.Close();
            if (vault.Started.Task.IsCompleted) await vault.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [AvaloniaTheory]
    [InlineData(false, 1240, 850)]
    [InlineData(true, 1240, 850)]
    [InlineData(false, 640, 500)]
    [InlineData(true, 640, 500)]
    public void Compact_composer_keeps_setup_visible_and_omits_raw_requests(bool light, int width, int height)
    {
        using var fixture = new DesktopFixture();
        ThemeManager.Apply(Application.Current!, light ? ThemeChoice.Paper : ThemeChoice.Midnight);
        var workspace = new AIWorkspaceService(fixture.AppData, new Vault()); workspace.Reload();
        var scope = new ComboBox { ItemsSource = new[] { "Entire document" }, SelectedIndex = 0 };
        var panel = new AIPromptPanel("Project plan", workspace, (_, _, _) => throw new InvalidOperationException("Unexpected generation"),
            () => { }, () => Task.CompletedTask, _ => { }, scope: scope, isEmptyDraft: true);
        var window = new Window { Width = width, Height = height, Content = panel };
        window.Show(fixture.Window);
        try
        {
            Pump(window);
            Assert.InRange(panel.Bounds.Width, width - 40, width + 1);
            Assert.InRange(Find<ProseBox>(panel, "AI writing question").Bounds.Height, 260, 380);
            Assert.Contains("Describe what you want to create", Find<TextBlock>(panel, "How to write an AI instruction").Text);
            Assert.Contains("This note is empty", Find<TextBlock>(panel, "What the selected text scope shares").Text);
            Assert.Contains(panel.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && Equals(b.Content, "Set up connection"));
            foreach (var button in panel.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
            {
                button.BringIntoView(); Pump(window);
                var point = button.TranslatePoint(default, window)!.Value;
                Assert.InRange(point.X, 0, width); Assert.InRange(point.Y, 0, height);
                Assert.True(point.X + button.Bounds.Width <= width + 1);
                Assert.True(point.Y + button.Bounds.Height <= height + 1);
            }
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tern.slnx"))) root = root.Parent;
            Assert.NotNull(root);
            var folder = Tern.Tests.Shared.TestOutput.Folder("screenshots", "writing-workbench"); Directory.CreateDirectory(folder);
            using var image = window.CaptureRenderedFrame(); Assert.NotNull(image);
            image.Save(Path.Combine(folder, $"writing-{light}-{width}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task MCP_selection_disables_writing_and_opens_only_the_selected_tool_workspace()
    {
        using var fixture = new DesktopFixture(); var vault = new Vault();
        var store = new IntegrationProfileStore(fixture.AppData, vault);
        var id = Guid.NewGuid().ToString("N"); store.Save(new(id, "mcp", "Research tools", "https://tools.example/mcp"), "");
        var workspace = new AIWorkspaceService(fixture.AppData, vault); workspace.Reload();
        workspace.Select(id);
        var generated = 0; string? opened = null; var closed = false;
        var panel = new AIPromptPanel("Private draft", workspace, (_, _, _) => { generated++; return Task.FromResult("Never"); },
            () => closed = true, () => Task.CompletedTask, _ => { }, openTools: profile => { opened = profile; return Task.CompletedTask; });
        var window = new Window { Width = 1100, Height = 800, Content = panel }; window.Show(fixture.Window);
        try
        {
            Pump(window);
            Assert.False(Find<ProseBox>(panel, "AI writing question").IsEnabled);
            var generate = Find<Button>(panel, "Generate AI suggestion"); Assert.False(generate.IsEnabled);
            generate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, generated);
            var tools = Find<Button>(panel, "Open selected MCP tools"); Assert.True(tools.IsEffectivelyVisible); Assert.True(tools.IsEnabled);
            tools.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await Task.Yield();
            Assert.Equal(id, opened); Assert.True(closed); Assert.Equal(0, generated);
        }
        finally { window.Close(); }
    }

    private static T Find<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetName(c) == name);
    private static void Pump(Window window) { for (var i = 0; i < 4; i++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); } }
    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 250 && !condition(); i++) { await Task.Delay(20); Dispatcher.UIThread.RunJobs(); }
        Assert.True(condition());
    }
    private sealed class SlowVault(string delayedId, bool missing = false) : IAICredentialStore, IDisposable
    {
        private int _reads;
        public int Reads => Volatile.Read(ref _reads);
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Release { get; } = new();
        public string? Read(string id)
        {
            Interlocked.Increment(ref _reads);
            if (id != delayedId) return "synthetic-key";
            Started.TrySetResult();
            Release.Wait();
            Completed.TrySetResult();
            return missing ? null : "synthetic-key";
        }
        public void Save(string id, string secret) => throw new NotSupportedException();
        public void Remove(string id) => throw new NotSupportedException();
        public void Dispose() => Release.Dispose();
    }
    private sealed class Vault : IAICredentialStore
    {
        private readonly Dictionary<string, string> _values = [];
        public string? Read(string id) => _values.GetValueOrDefault(id);
        public void Save(string id, string secret) => _values[id] = secret;
        public void Remove(string id) => _values.Remove(id);
    }
}
