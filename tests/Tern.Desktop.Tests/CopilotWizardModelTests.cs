using Avalonia;
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.Desktop.Services;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed class CopilotWizardModelTests
{
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Models_reasoning_recommendation_and_saved_preferences_work_through_the_wizard(bool reportedReasoning)
    {
        using var fixture = new DesktopFixture();
        var directory = fixture.Shell.Paths.SettingsDirectory;
        var executable = Path.Combine(directory, "copilot.exe");
        File.WriteAllText(executable, "A test boundary supplied to an injected process runner.");
        var calls = new List<string[]>();
        var effort = Guid.NewGuid().ToString("N");
        var fast = Guid.NewGuid().ToString("N");
        var smart = Guid.NewGuid().ToString("N");
        var rows = new object[]
        {
            new { id = fast,
                capabilities = new { limits = new { max_context_window_tokens = 64000 } } },
            new { id = smart, supportedReasoningEfforts = reportedReasoning ? new[] { effort } : [],
                capabilities = new { limits = new { max_context_window_tokens = 128000 } } }
        };
        var client = new CopilotTextClient((start, _, _) =>
        {
            calls.Add(start.ArgumentList.ToArray());
            return Task.FromResult(new CopilotProcessResult(0, "OK"));
        }, (_, _) => Task.FromResult(JsonSerializer.Serialize(new { models = rows })));
        var vault = new Vault();
        var window = new CopilotConnectionWindow(client, directory, vault);
        window.Show(fixture.Window);
        try
        {
            window.GetVisualDescendants().OfType<Expander>().Single(control =>
                Equals(control.Header, "Advanced: installed CLI and safety limits")).IsExpanded = true;
            Pump(window);
            Find<TextBox>(window, "Installed native copilot.exe").Text = executable;
            Find<TextBox>(window, "GitHub token with Copilot Requests permission").Text = "synthetic-token";
            Find<TextBox>(window, "Integration connection name").Text = "Writing";
            Click(window, "Validate key");
            await Until(() => Button(window, "Next").IsEnabled);
            Click(window, "Next");
            var fastPick = Find<AutoCompleteBox>(window, "Fast model choice");
            var smartPick = Find<AutoCompleteBox>(window, "Smart model choice");
            Assert.Equal(fast, fastPick.Text);
            Assert.Equal(smart, smartPick.Text);
            Assert.Equal(2, fastPick.ItemsSource!.Cast<string>().Count());
            var reasoning = Find<ComboBox>(window, "Reasoning effort");
            Assert.True(reasoning.IsEnabled);
            Assert.Equal("Provider default", Assert.IsType<ComboBoxItem>(reasoning.SelectedItem).Content);
            smartPick.Text = fast;
            Pump(window);
            Click(window, "Use recommended pair");
            Assert.Equal(smart, smartPick.Text);
            Assert.Equal("Provider default", Assert.IsType<ComboBoxItem>(reasoning.SelectedItem).Content);
            if (reportedReasoning)
            {
                reasoning.SelectedItem = reasoning.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Content, "Custom"));
                Find<TextBox>(window, "Provider reasoning value").Text = effort.Insert(1, effort[..1]).ToUpperInvariant();
                Assert.False(Button(window, "Next").IsEnabled);
                Assert.True(Button(window, "Validate reasoning").IsEnabled);
                Click(window, "Validate reasoning");
                Assert.Contains($"Enter '{effort}'", Find<TextBlock>(window, "Copilot connection status").Text);
                var errorHelp = Button(window, "Help with this error");
                Assert.True(errorHelp.IsEffectivelyVisible);
                var message = Find<TextBlock>(window, "Copilot connection status");
                Pump(window);
                var helpOrigin = errorHelp.TranslatePoint(default, window)!.Value;
                var errorOrigin = message.TranslatePoint(default, window)!.Value;
                Assert.InRange(Math.Abs(helpOrigin.X - errorOrigin.X), 0, 1);
                Assert.True(errorOrigin.Y >= helpOrigin.Y + errorHelp.Bounds.Height);
                Click(window, "Help with this error");
                var help = Assert.Single(window.OwnedWindows.OfType<HelpWindow>());
                var tutor = Assert.Single(help.GetVisualDescendants().OfType<HelpTutorView>());
                Assert.Contains("Choose models", tutor.Question.Text, StringComparison.Ordinal);
                Assert.Contains(message.Text!, tutor.Question.Text, StringComparison.Ordinal);
                help.Close();
                Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text =>
                    text.IsEffectivelyVisible && text.Text?.Contains("is not a reported reasoning level", StringComparison.Ordinal) == true);
                Assert.Single(calls);
            }
            reasoning.SelectedItem = reasoning.Items.OfType<ComboBoxItem>().Single(item =>
                reportedReasoning ? Equals(item.Tag, effort) : Equals(item.Content, "Custom"));
            if (!reportedReasoning)
            {
                Find<TextBox>(window, "Provider reasoning value").Text = effort;
                Pump(window);
                Assert.False(Button(window, "Next").IsEnabled);
                Click(window, "Validate reasoning");
                await Until(() => Button(window, "Next").IsEnabled);
            }
            else
            {
                Assert.True(Button(window, "Next").IsEnabled);
                Assert.False(Find<TextBox>(window, "Provider reasoning value").IsEffectivelyVisible);
                Assert.False(Button(window, "Validate reasoning").IsEffectivelyVisible);
                Assert.Single(calls);
            }
            Click(window, "Next"); Click(window, "Next");
            Click(window, "Validate connection");
            await Until(() => Button(window, "Save connection").IsEnabled);
            Assert.Equal(reportedReasoning ? 3 : 5, calls.Count);
            Assert.All(calls.Skip(1), arguments => Assert.Contains("--reasoning-effort=" + effort, arguments));
            Assert.Contains(calls.Skip(1), arguments => arguments.Contains("--model=" + fast));
            Assert.Contains(calls.Skip(1), arguments => arguments.Contains("--model=" + smart));
            Click(window, "Save connection");
            await Until(() => !window.IsVisible);
            var saved = Assert.Single(new IntegrationProfileStore(directory, vault).Load());
            Assert.Equal(fast, saved.FastModel);
            Assert.Equal(smart, saved.Model);
            Assert.Equal(effort, saved.ReasoningEffort);
            var reopened = new CopilotConnectionWindow(client, directory, vault, saved.Id);
            reopened.Show(fixture.Window);
            try
            {
                Assert.Equal(fast, Find<AutoCompleteBox>(reopened, "Fast model choice").Text);
                Assert.Equal(smart, Find<AutoCompleteBox>(reopened, "Smart model choice").Text);
                var selection = Assert.IsType<ComboBoxItem>(Find<ComboBox>(reopened, "Reasoning effort").SelectedItem);
                if (reportedReasoning) Assert.Equal(effort, selection.Tag);
                else Assert.Equal(effort, Find<TextBox>(reopened, "Provider reasoning value").Text);
                Assert.Equal(reportedReasoning ? 3 : 5, calls.Count);
            }
            finally { reopened.Close(); }
        }
        finally { window.Close(); }
    }

    private static T Find<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => AutomationProperties.GetName(control) == name);
    private static Button Button(Window window, string content) =>
        window.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, content));
    private static void Click(Window window, string content)
    {
        Button(window, content).RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Pump(window);
    }
    private static void Pump(Window window) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    private static async Task Until(Func<bool> done)
    {
        for (int pass = 0; pass < 200 && !done(); pass++)
        { Dispatcher.UIThread.RunJobs(); await Task.Delay(10, TestContext.Current.CancellationToken); }
        Assert.True(done());
    }
    private sealed class Vault : IAICredentialStore
    {
        private readonly Dictionary<string, string> _values = [];
        public string? Read(string id) => _values.GetValueOrDefault(id);
        public void Save(string id, string secret) => _values[id] = secret;
        public void Remove(string id) => _values.Remove(id);
    }
}
