using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Shell;
using Tern.Desktop.Services;
using Tern.Desktop.Views;

namespace Tern.Desktop.Tests;

public sealed class RecycleWordingTests
{
    [Fact]
    public void Library_recycle_tooltips_state_the_same_conditional_retention_as_the_confirmations()
    {
        var xaml = File.ReadAllText(Path.Combine(Screenshots.RepositoryRoot, "src", "Tern.Desktop", "Views", "MainWindow.axaml"));
        var tips = System.Text.RegularExpressions.Regex.Matches(xaml, "Header=\"Move (?:Folder )?to Recycle Bin…\"[^>]*ToolTip.Tip=\"([^\"]*)\"")
            .Select(match => match.Groups[1].Value).ToArray();
        Assert.Equal(2, tips.Length);
        Assert.All(tips, tip =>
        {
            Assert.Contains("Saved History may be kept separately for 30 days unless the workspace is Private", tip);
            Assert.Contains("unsaved edits are discarded", tip);
        });
        Assert.Contains("30 days", RecycleMessages.HistoryNotice);
        Assert.Contains("Private", RecycleMessages.HistoryNotice);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Recycle_confirmation_describes_conditional_history_and_discarded_edits(bool folder)
    {
        using var fixture = new DesktopFixture();
        var dialogs = new DesktopDialogs { Owner = fixture.Window };
        var path = Path.Combine(fixture.Docs, folder ? "notes" : "notes.md");
        var answer = folder
            ? dialogs.ConfirmDeleteFolderAsync(path, 3, 2, 1)
            : dialogs.ConfirmDeleteAsync(path, 1);
        Dispatcher.UIThread.RunJobs();
        var prompt = Assert.Single(fixture.Window.OwnedWindows.OfType<PromptWindow>());
        var message = Assert.Single(prompt.GetVisualDescendants().OfType<SelectableTextBlock>()).Text!;
        Assert.Contains(RecycleMessages.HistoryNotice, message);
        Assert.Contains(RecycleMessages.UnsavedEdits(1), message);
        Assert.Contains("discarded", message);
        Assert.Contains("Private", message);
        if (!folder) Assert.Contains(path, message);
        var cancel = Assert.Single(prompt.GetVisualDescendants().OfType<Button>(),
            button => AutomationProperties.GetName(button) == "Cancel");
        cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.False(await answer.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }
}
