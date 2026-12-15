using Microsoft.Web.WebView2.Core;
using System.Net;
using System.Net.Http;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Shell;
using Tern.Desktop.Services;
using Tern.Desktop.Views;
using Tern.Workspaces;

namespace Tern.Desktop.Tests;

public sealed class DecemberIssueTests
{
    [AvaloniaFact]
    public async Task Fatal_WebView_failure_keeps_native_reading_available_until_explicit_retry()
    {
        using var fixture = new DesktopFixture();
        var window = fixture.Window;
        var tab = fixture.Shell.NewDocument("# Heading\n\n<a id=\"target\"></a>");
        await window.RunCommandAsync(CommandIds.ViewReading);
        await window.RebuildPreviewAsync();
        var browser = window.FindControl<BrowserReadingView>("BrowserReading")!;
        var retry = window.FindControl<Button>("RetryBrowserLayout")!;
        var browserLayout = window.FindControl<CheckBox>("BrowserLayoutCheck")!;
        Assert.False(browserLayout.IsChecked);
        Assert.False(window.BrowserLayoutEnabled);
        Assert.False(browser.IsVisible);
        Assert.Null(window.PreviewControl.Document!.BrowserMarkup);
        Assert.True(window.PreviewControl.IsVisible);

        browserLayout.IsChecked = true;
        browserLayout.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await window.RebuildPreviewAsync();
        Assert.True(window.BrowserLayoutEnabled);
        browser.ReportProcessFailure(CoreWebView2ProcessFailedKind.UtilityProcessExited, CoreWebView2ProcessFailedReason.Crashed);
        Assert.False(browser.HasFailed);
        browser.ReportProcessFailure(CoreWebView2ProcessFailedKind.BrowserProcessExited, CoreWebView2ProcessFailedReason.Crashed);
        Assert.True(browser.HasFailed);
        Assert.False(window.BrowserLayoutEnabled);
        Assert.True(window.PreviewControl.IsVisible);
        Assert.True(retry.IsVisible);
        Assert.Contains("BrowserProcessExited", fixture.Shell.StatusMessage, StringComparison.Ordinal);

        await window.RunCommandAsync(CommandIds.ViewSplit);
        await window.RebuildPreviewAsync();
        Assert.True(browser.HasFailed);
        Assert.True(window.PreviewControl.IsVisible);
        Assert.Equal("# Heading\n\n<a id=\"target\"></a>", tab.CurrentText);

        retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(browser.HasFailed);
        Assert.True(window.BrowserLayoutEnabled);
        Assert.False(retry.IsVisible);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Menu_and_typed_fences_use_the_same_language_choice(bool typed)
    {
        using var fixture = new DesktopFixture();
        var window = fixture.Window;
        var tab = fixture.Shell.NewDocument("");
        window.EditorControl.Focus();
        window.CodeLanguagePicker = () => Task.FromResult<string?>("json");
        if (typed)
        {
            for (var i = 0; i < 3; i++) window.KeyTextInput("`");
            await WaitForAsync(window, () => tab.CurrentText.StartsWith("```json", StringComparison.Ordinal));
        }
        else await window.RunCommandAsync(CommandIds.InsertCodeBlock);
        Assert.StartsWith("```json\n\n```", tab.CurrentText.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Equal(2, window.EditorControl.TextArea.Caret.Line);

        window.KeyTextInput("{\"n\":[1,2]}");
        await window.RunCommandAsync(CommandIds.FormatCodeBlock);
        Assert.Contains("\"n\": [", tab.CurrentText, StringComparison.Ordinal);
        await window.RunCommandAsync(CommandIds.Undo);
        Assert.Contains("{\"n\":[1,2]}", tab.CurrentText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Task_shortcut_targets_the_active_caret_and_keeps_source_lines_stable()
    {
        using var fixture = new DesktopFixture();
        fixture.Shell.Settings.HybridSourceEnabled = true;
        fixture.Window.ApplySettings();
        var tab = fixture.Shell.NewDocument("- [ ] One\n- [ ] Two\n\nParagraph");
        var editor = fixture.Window.EditorControl;
        editor.Focus();
        editor.CaretOffset = tab.CurrentText.IndexOf("Two", StringComparison.Ordinal);
        fixture.Window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
        await WaitForAsync(fixture.Window, () => tab.CurrentText.Contains("[x] Two", StringComparison.Ordinal));
        Assert.StartsWith("- [ ] One\n- [x] Two", tab.CurrentText, StringComparison.Ordinal);
        await WaitForAsync(fixture.Window, () => tab.AnalysisRevision == tab.Session.Revision);
        fixture.Window.UpdateLayout();
        var view = editor.TextArea.TextView;
        view.EnsureVisualLines();
        var before = view.VisualLines.Take(2).Select(line => line.Height).ToArray();
        Assert.Equal(2, before.Length);
        editor.CaretOffset = tab.CurrentText.Length;
        fixture.Window.KeyTextInput("!");
        await WaitForAsync(fixture.Window, () => tab.AnalysisRevision == tab.Session.Revision);
        fixture.Window.UpdateLayout();
        view.EnsureVisualLines();
        Assert.Equal(before, view.VisualLines.Take(2).Select(line => line.Height));
    }

    [AvaloniaFact]
    public async Task Format_table_uses_the_current_buffer_and_preserves_surrounding_text()
    {
        using var fixture = new DesktopFixture();
        var tab = fixture.Shell.NewDocument("before\n\n|A|B|\n|:---:|---:|\n|long name|2|\n\nafter");
        fixture.Window.EditorControl.CaretOffset = tab.CurrentText.IndexOf("long", StringComparison.Ordinal);
        await fixture.Window.RunCommandAsync(CommandIds.TableFormat);
        Assert.Contains("| :-------: | --: |", tab.CurrentText, StringComparison.Ordinal);
        Assert.EndsWith("\n\nafter", tab.CurrentText, StringComparison.Ordinal);
        Assert.Equal("long name", tab.CurrentText.Substring(fixture.Window.EditorControl.CaretOffset, 9));
    }

    [AvaloniaTheory]
    [InlineData(CommandIds.ViewReading, false)]
    [InlineData(CommandIds.ViewReading, true)]
    [InlineData(CommandIds.ViewSplit, false)]
    public async Task Reading_and_split_use_their_allocated_viewports(string mode, bool focus)
    {
        using var fixture = new DesktopFixture();
        var window = fixture.Window;
        window.Width = 1540;
        fixture.Shell.NewDocument("# Heading\n\n[link](https://example.com)\n\n<span>inline HTML</span>");
        await window.RunCommandAsync(mode);
        if (focus) await window.RunCommandAsync(CommandIds.ToggleFocus);
        Pump(window);
        var host = window.FindControl<Border>("PreviewHost")!;
        var grid = window.FindControl<Grid>("ContentGrid")!;
        var editor = window.FindControl<Border>("EditorHost")!;
        Assert.True(host.IsVisible);
        Assert.Equal(mode == CommandIds.ViewSplit, editor.IsVisible);
        Assert.InRange(host.Bounds.Width + (editor.IsVisible ? editor.Bounds.Width : 0), grid.Bounds.Width - 2, grid.Bounds.Width + 1);
        Assert.Equal(host.Bounds.Width, window.PreviewControl.Bounds.Width, 1);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Online_library_button_opens_in_one_action_even_when_cache_cannot_be_written(bool brokenCache)
    {
        using var fixture = new DesktopFixture();
        var address = "http://localhost:8000/readme.md";
        if (brokenCache)
        {
            var state = AppPaths.Under(fixture.AppData).StateDirectory;
            Directory.CreateDirectory(state);
            await File.WriteAllTextAsync(MarkdownUrlCache.Root(state), "cache path is a file", TestContext.Current.CancellationToken);
        }
        var handler = new DocumentHandler();
        fixture.Window.OnlineLoaderFactory = () => new MarkdownUrlLoader(handler, (_, _) => Task.FromResult(new[] { IPAddress.Loopback }));
        fixture.Shell.Recent.AddUrl(address);
        await fixture.Window.ShowNavAsync("Files");
        Pump(fixture.Window);
        var open = Assert.Single(fixture.Window.GetVisualDescendants().OfType<Button>(), b =>
            b.IsEffectivelyVisible && AutomationProperties.GetName(b) == "readme.md");
        open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitForAsync(fixture.Window, () => fixture.Shell.ActiveTab?.SourceUrl == address);
        Assert.Equal("# Online\n", fixture.Shell.ActiveTab!.CurrentText);
        Assert.Equal(1, handler.Calls);
    }

    [AvaloniaFact]
    public void Removed_controls_are_absent_from_desktop_menus()
    {
        using var fixture = new DesktopFixture();
        var menus = fixture.Window.GetVisualDescendants().OfType<Menu>().SelectMany(menu => Descendants(menu.Items.OfType<MenuItem>())).ToArray();
        Assert.NotEmpty(menus);
        Assert.DoesNotContain(menus, item => item.Tag is CommandIds.HeadingUp or CommandIds.HeadingDown or CommandIds.ToggleReference);
        Assert.Null(fixture.Window.FindControl<MenuItem>("StyledSource"));
        static IEnumerable<MenuItem> Descendants(IEnumerable<MenuItem> items) =>
            items.SelectMany(item => new[] { item }.Concat(Descendants(item.Items.OfType<MenuItem>())));
    }

    [AvaloniaFact]
    public async Task Inspector_document_links_take_the_remaining_height_when_backlinks_are_empty()
    {
        using var fixture = new DesktopFixture();
        var window = fixture.Window;
        window.Width = 1540;
        window.Height = 800;
        var tab = fixture.Shell.NewDocument(string.Join("\n\n", Enumerable.Range(1, 25).Select(n => $"[Mark {n}](https://example.com/{n})")));
        await WaitForAsync(window, () => tab.AnalysisRevision == tab.Session.Revision);
        window.InspectorContent.SelectedIndex = 1;
        Pump(window);
        var links = window.FindControl<ListBox>("LinkList")!;
        Assert.True(links.IsEffectivelyVisible);
        Assert.False(window.FindControl<ListBox>("InspectorBacklinks")!.IsEffectivelyVisible);
        var grid = Assert.IsType<Grid>(links.Parent);
        var backlinks = window.FindControl<ListBox>("InspectorBacklinks")!;
        Assert.Equal(GridUnitType.Star, grid.RowDefinitions[Grid.GetRow(links)].Height.GridUnitType);
        Assert.Equal(GridUnitType.Auto, grid.RowDefinitions[Grid.GetRow(backlinks)].Height.GridUnitType);
        Assert.True(links.Bounds.Height > 100, $"The list only has {links.Bounds.Height:F0} pixels.");
    }

    [AvaloniaTheory]
    [InlineData(650, 540)]
    [InlineData(1050, 750)]
    public void AI_setup_guide_stays_above_status_and_below_the_service_chooser(int width, int height)
    {
        using var fixture = new DesktopFixture();
        using var wizard = new AIConnectionsWindow(fixture.Shell.Paths.SettingsDirectory, new MemoryVault());
        wizard.Show(fixture.Window);
        try
        {
            wizard.Width = width;
            wizard.Height = height;
            Pump(wizard);
            Find<Button>(wizard, "Next step").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(wizard);
            var guide = Find<Button>(wizard, "AI service setup guide");
            var status = Find<TextBlock>(wizard, "AI connection status");
            Assert.True(guide.IsEffectivelyVisible);
            Assert.DoesNotContain(guide.GetVisualAncestors(), control => control is ScrollViewer);
            Assert.True(guide.TranslatePoint(default, wizard)!.Value.Y + guide.Bounds.Height <= status.TranslatePoint(default, wizard)!.Value.Y);
        }
        finally { wizard.Close(); }
    }

    [AvaloniaFact]
    public void Activity_keeps_operation_details_available_and_close_focused()
    {
        using var fixture = new DesktopFixture();
        using var operation = fixture.Shell.Activities.Begin("Import", "readme.md");
        operation.Fail("Detailed synthetic failure");
        fixture.Window.ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(fixture.Window);
        Assert.True(Find<Button>(fixture.Window, "Close activity").IsFocused);
        var details = Assert.Single(fixture.Window.GetVisualDescendants().OfType<Expander>(), item => item.IsEffectivelyVisible && Equals(item.Header, "Details"));
        Assert.False(details.IsExpanded);
        details.IsExpanded = true;
        Pump(fixture.Window);
        Assert.Contains(details.GetVisualDescendants().OfType<TextBox>(), textbox => textbox.Text == "Detailed synthetic failure");
    }

    [AvaloniaFact]
    public async Task Link_dialog_can_be_completed_from_the_keyboard()
    {
        using var fixture = new DesktopFixture();
        var dialog = new InsertLinkWindow("Readme", null, []);
        var result = dialog.ShowDialog<LinkInput?>(fixture.Window);
        Pump(dialog);
        Assert.IsType<RadioButton>(dialog.FocusManager!.GetFocusedElement());
        dialog.DestinationInput.Focus();
        dialog.KeyTextInput("https://example.com/readme.md");
        Pump(dialog);
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        var link = await result.WaitAsync(TimeSpan.FromSeconds(4), TestContext.Current.CancellationToken);
        Assert.Equal(new LinkInput("Readme", "https://example.com/readme.md"), link);
    }

    [AvaloniaFact]
    public void Guide_emphasizes_the_next_step_then_replay()
    {
        using var fixture = new DesktopFixture();
        var guide = new HelpWindow(fixture.Shell.Registry);
        guide.Show(fixture.Window);
        try
        {
            Pump(guide);
            var actions = Assert.Single(guide.GetVisualDescendants().OfType<DialogActions>());
            Assert.Equal("Next", actions.Primary.Content);
            Assert.True(actions.Primary.IsDefault);
            Assert.False(guide.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Replay")).IsVisible);
            guide.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Skip tutorial"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(guide);
            Assert.Equal("Replay", actions.Primary.Content);
            Assert.Contains("accent", actions.Primary.Classes);
        }
        finally { guide.Close(); }
    }

    [AvaloniaFact]
    public void Azure_template_fills_a_local_command_without_running_it()
    {
        using var fixture = new DesktopFixture();
        var wizard = new MCPConnectionsWindow(fixture.Shell.Paths.SettingsDirectory, new MemoryVault());
        wizard.Show(fixture.Window);
        try
        {
            Pump(wizard);
            Find<ComboBox>(wizard, "MCP transport").SelectedIndex = 1;
            var details = Assert.Single(wizard.GetVisualDescendants().OfType<Expander>(), item => Equals(item.Header, "Azure DevOps setup"));
            details.IsExpanded = true;
            Pump(wizard);
            Find<TextBox>(wizard, "Azure DevOps organization").Text = "example-team";
            Assert.Single(wizard.GetVisualDescendants().OfType<Button>(), item => Equals(item.Content, "Use Azure DevOps template"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var settings = MCPProcessSettings.Parse(Find<TextBox>(wizard, "Local MCP configuration").Text!);
            Assert.Equal("npx", settings.Command);
            Assert.NotNull(settings.Arguments);
            Assert.Collection(settings.Arguments,
                argument => Assert.Equal("-y", argument),
                argument => Assert.Equal("@azure-devops/mcp", argument),
                argument => Assert.Equal("example-team", argument));
            Assert.Empty(new IntegrationProfileStore(fixture.Shell.Paths.SettingsDirectory, new MemoryVault()).Load());
        }
        finally { wizard.Close(); }
    }

    private static T Find<T>(Window window, string name) where T : Control =>
        Assert.Single(window.GetVisualDescendants().OfType<T>(), item => AutomationProperties.GetName(item) == name);

    private sealed class MemoryVault : IAICredentialStore
    {
        private readonly Dictionary<string, string> _values = new();
        public string? Read(string id) => _values.GetValueOrDefault(id);
        public void Save(string id, string value) => _values[id] = value;
        public void Remove(string id) => _values.Remove(id);
    }

    private static async Task WaitForAsync(Window window, Func<bool> ready)
    {
        for (var attempt = 0; attempt < 100 && !ready(); attempt++)
        {
            Pump(window);
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
        Assert.True(ready());
    }

    [AvaloniaTheory]
    [InlineData(650)]
    [InlineData(1100)]
    public void Status_bar_counts_dismissible_activity_without_displaying_long_errors(int width)
    {
        using var fixture = new DesktopFixture();
        var window = fixture.Window;
        window.Width = width;
        Pump(window);
        foreach (var item in fixture.Shell.Activities.Items)
            fixture.Shell.Activities.Dismiss(item.Id);
        Pump(window);
        Assert.Equal("0", window.ActivityErrors.Text);
        Assert.Equal("0", window.ActivityWarnings.Text);
        Assert.Equal("0", window.ActivityInfo.Text);

        var longError = "Could not read the file. " + new string('x', 350);
        fixture.Shell.SetStatus(longError, Tern.App.Shell.StatusSeverity.Error);
        fixture.Shell.SetStatus("Check the setting", Tern.App.Shell.StatusSeverity.Warning);
        fixture.Shell.SetStatus("Saved successfully", Tern.App.Shell.StatusSeverity.Success);
        using var work = fixture.Shell.Activities.Begin("An active operation");
        Pump(window);
        Assert.Equal("1", window.ActivityErrors.Text);
        Assert.Equal("1", window.ActivityWarnings.Text);
        Assert.Equal("1", window.ActivityInfo.Text);
        Assert.Equal("Working (1)", window.ActivityLabel.Text);
        Assert.DoesNotContain(window.ActivityButton.GetVisualDescendants().OfType<TextBlock>(),
            block => block.Text?.Contains(longError, StringComparison.Ordinal) == true);
        Assert.Contains(longError, fixture.Shell.Activities.Items.Select(item => item.Phase));
        Assert.DoesNotContain(longError, ToolTip.GetTip(window.ActivityButton)?.ToString());

        window.ActivityButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(window);
        var presenter = Assert.Single(window.GetVisualDescendants().OfType<ActivityPresenter>());
        var dismiss = presenter.GetVisualDescendants().OfType<Button>()
            .Where(button => Equals(button.Content, "Dismiss")).ToArray();
        Assert.Equal(3, dismiss.Length);
        dismiss[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(window);
        Assert.Equal("1", window.ActivityErrors.Text);
        Assert.Equal("1", window.ActivityWarnings.Text);
        Assert.Equal("0", window.ActivityInfo.Text);
        dismiss[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(window);
        Assert.Equal("1", window.ActivityErrors.Text);
        Assert.Equal("0", window.ActivityWarnings.Text);
        dismiss[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(window);
        Assert.Equal("0", window.ActivityErrors.Text);
        Assert.Equal("Working (1)", window.ActivityLabel.Text);
    }

    private static void Pump(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private sealed class DocumentHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("# Online\n", Encoding.UTF8, "text/markdown") });
        }
    }
}
