using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Help;
using Tern.Desktop.Services;
using Tern.Desktop.Views;
using Tern.Markdown;

namespace Tern.Desktop.Tests;

public sealed class HelpCenterTests
{
    private static void Pump(Window w) { Dispatcher.UIThread.RunJobs(); w.UpdateLayout(); }
    private static void Click(Window w, string label)
    {
        Pump(w);
        var button = Assert.Single(w.GetVisualDescendants().OfType<Button>(), b =>
            b.IsEffectivelyVisible && (AutomationProperties.GetName(b) == label || Equals(b.Content, label)));
        Assert.True(button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(w);
    }

    private static void Capture(Window w, string name)
    {
        Pump(w);
        using var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(Screenshots.Folder, "guided-help-" + name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    [AvaloniaFact]
    public void Popular_equation_question_opens_the_installed_math_guide()
    {
        using var f = new DesktopFixture();
        var window = f.Window.CreateHelpWindow();
        try
        {
            window.Show(f.Window);
            Click(window, "Write an equation with Math Studio");
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                t => t.IsEffectivelyVisible && t.Text?.Contains("Build visually", StringComparison.Ordinal) == true);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    public void Home_search_and_document_context_show_every_step_without_changing_the_note(double scale)
    {
        using var f = new DesktopFixture();
        f.Shell.Settings.UiScale = scale;
        f.Shell.Settings.DefaultProfile = MarkdownProfile.CommonMark;
        f.Window.ApplySettings();
        var note = f.Shell.NewDocument("Keep this note");
        Pump(f.Window);
        var w = f.Window.CreateHelpWindow();
        w.Width = scale == 1 ? 1080 : 780;
        w.Height = scale == 1 ? 820 : 640;
        try
        {
            w.Show(f.Window);
            Pump(w);
            var home = Assert.Single(w.GetVisualDescendants().OfType<HelpCenterHome>());
            if (scale == 1) Capture(w, "home");
            home.Query.Text = "How do I tick a box?";
            Click(w, "Search");
            var texts = w.GetVisualDescendants().OfType<TextBlock>().ToArray();
            Assert.Contains(texts, t => t.Text?.Contains("Unavailable in Basic", StringComparison.Ordinal) == true);
            var step = Assert.Single(texts, t => AutomationProperties.GetName(t) == "Tutorial step");
            Assert.Contains("Click [ ]", step.Text, StringComparison.Ordinal);
            Assert.Contains("File → Save", step.Text, StringComparison.Ordinal);
            var viewport = Assert.Single(w.GetVisualDescendants().OfType<ScrollViewer>(),
                t => AutomationProperties.GetName(t) == "Lesson instructions");
            Assert.True(viewport.Bounds.Height > 48, viewport.Bounds.ToString());
            if (scale == 1 || scale == 2) Capture(w, scale == 1 ? "checklist" : "compact");
            Click(w, "One step at a time");
            Assert.DoesNotContain("File → Save", step.Text, StringComparison.Ordinal);
            Click(w, "Show all steps");
            var feedback = Assert.Single(w.GetVisualDescendants().OfType<Expander>(), e => Equals(e.Header, "I still need help"));
            feedback.IsExpanded = true;
            Pump(w);
            var issue = Assert.Single(feedback.GetVisualDescendants().OfType<ComboBox>());
            issue.SelectedIndex = 1;
            Pump(w);
            Assert.Contains(feedback.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("Unavailable in Basic", StringComparison.Ordinal) == true);
            Click(w, "Home");
            Click(w, "Session activity");
            Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("Information (including", StringComparison.Ordinal) == true);
            Assert.Single(f.Shell.Tabs);
            Assert.Equal("Keep this note", note.CurrentText);
        }
        finally { w.Close(); f.Shell.Settings.UiScale = 1; f.Window.ApplySettings(); }
    }

    [AvaloniaFact]
    public void Show_me_where_reveals_a_menu_without_invoking_a_command()
    {
        using var f = new DesktopFixture();
        var w = f.Window.CreateHelpWindow(CommandIds.NewFile);
        w.Show(f.Window);
        try
        {
            Pump(w);
            Click(w, "Show me where");
            Pump(f.Window);
            var menu = f.Window.FindControl<Menu>("ApplicationMenu")!;
            Assert.Contains(menu.Items.OfType<MenuItem>(), item => item.IsSubMenuOpen);
            Assert.Empty(f.Shell.Tabs);
        }
        finally { w.Close(); }
    }

    [AvaloniaFact]
    public async Task Lesson_completion_survives_reloading_settings()
    {
        using var f = new DesktopFixture();
        var w = f.Window.CreateHelpWindow();
        w.Show(f.Window);
        try
        {
            Click(w, "Write and save my first note");
            Click(w, "Mark completed");
            await f.WaitForSettingsAsync(s => s.LessonStep("write") == -1);
            Assert.Empty(f.Shell.Tabs);
        }
        finally { w.Close(); }
    }

    [Theory]
    [InlineData("What is the first step?")]
    [InlineData("Explain that more simply")]
    [InlineData("It doesn't work")]
    [InlineData("Give me an example")]
    public void Follow_up_buttons_use_the_local_topic(string question)
    {
        var token = TestContext.Current.CancellationToken;
        Assert.True(GuideQuestionPrompt.IsFollowUp(question, token));
        if (question.Contains("first", StringComparison.Ordinal)) Assert.True(GuideQuestionPrompt.WantsFirstStep(question, token));
    }

    [Theory]
    [InlineData("Where do I find Use UTF-8?", "controls.utf8")]
    [InlineData("How do I change [ ] to [x]?", "help.checklist")]
    [InlineData("What is shared?", "controls.destinationhelp")]
    [InlineData("Forget saved image approvals", "controls.clear")]
    [InlineData("How do I restore all defaults?", "controls.shortcuts")]
    [InlineData("How do I copy a path?", "controls.tabmenu")]
    [InlineData("Can I filter by author?", "controls.gitfilter")]
    [InlineData("How do I view the whole file (one pane)?", "controls.compare")]
    [InlineData("How do I retry a recovery checkpoint?", "controls.retry")]
    [InlineData("What does preview report do?", "controls.report")]
    [InlineData("How do I clear recent commands?", "controls.clear")]
    [InlineData("Can I use a custom endpoint?", "controls.credentials")]
    [InlineData("How do I select none?", "controls.notes")]
    [InlineData("Where are my warnings and error logs?", "controls.activity")]
    [InlineData("How can I clear notifications?", "controls.dismiss")]
    [InlineData("My document was deleted outside Tern", "controls.missing")]
    [InlineData("I want to mark this task done", "help.checklist")]
    [InlineData("How do I create a to-do list?", "help.checklist")]
    [InlineData("How do I group tasks by file?", "controls.tasks")]
    [InlineData("Sync scrolling", "controls.reading")]
    [InlineData("Where are empty HTML anchors?", "controls.browser")]
    [InlineData("Can I wrap long lines?", "controls.wrap")]
    [InlineData("Why is insert table disabled?", CommandIds.InsertTable)]
    [InlineData("How do I compare features?", "controls.styles")]
    [InlineData("Can I list my tabs?", "controls.tabs")]
    public void Search_and_question_answers_agree_on_small_controls(string question, string expected)
    {
        var registry = CommandRegistry.CreateDefault();
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(expected, FeatureCatalog.Search(registry, question, token)[0].Id);
        Assert.True(GuideQuestionPrompt.CanAnswer(registry, question, token));
        Assert.Equal(expected, GuideQuestionPrompt.Relevant(registry, question, token)[0].Id);
    }
}
