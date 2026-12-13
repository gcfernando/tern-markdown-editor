using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Knowledge;
using Tern.App.Settings;
using Tern.Desktop.Services;
using Tern.Desktop.Views;
using Tern.Export.Tests;

namespace Tern.Desktop.Tests;

public sealed partial class AIWritingWorkflowTests
{
    [AvaloniaFact]
    public async Task Settings_manages_templates_without_an_Explore_task_and_keeps_them_when_settings_are_cancelled()
    {
        using var f = Fixture((_, _) => throw new InvalidOperationException("No AI request is expected."));
        var opening = f.Window.RunCommandAsync(CommandIds.Settings);
        await Until(() => f.Window.OwnedWindows.OfType<SettingsWindow>().Any());
        var settings = Assert.Single(f.Window.OwnedWindows.OfType<SettingsWindow>());
        settings.WorkingSettings.WordWrap = false;
        Find<ListBox>(settings, "Settings categories").SelectedItem = "Workspace";
        Pump(settings);
        Click(Find<Button>(settings, "Manage report templates"));
        await Until(() => settings.OwnedWindows.OfType<ReportTemplatesWindow>().Any());
        var manager = Assert.Single(settings.OwnedWindows.OfType<ReportTemplatesWindow>());
        Click(Find<Button>(manager, "New report template"));
        await Until(() => manager.OwnedWindows.OfType<ReportTemplateEditorWindow>().Any());
        var editor = Assert.Single(manager.OwnedWindows.OfType<ReportTemplateEditorWindow>());
        Find<TextBox>(editor, "Report template name").Text = "Settings email";
        Click(Find<Button>(editor, "Save report template"));
        await Until(() => !editor.IsVisible && f.Shell.Settings.ReportTemplates.Count == 1);
        manager.Close();
        await Until(() => !manager.IsVisible);
        Click(settings.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Cancel")));
        var prompt = Assert.Single(settings.OwnedWindows.OfType<PromptWindow>());
        Click(prompt.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Discard changes")));
        await opening.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal("Settings email", Assert.Single(new SettingsStore(f.Shell.Paths.SettingsDirectory).Load().ReportTemplates).Name);
        Assert.True(f.Shell.Settings.WordWrap);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Applying_settings_or_resetting_the_category_does_not_replace_separately_saved_templates(bool reset)
    {
        using var f = Fixture((_, _) => throw new InvalidOperationException("No AI request is expected."));
        var opening = f.Window.RunCommandAsync(CommandIds.Settings);
        await Until(() => f.Window.OwnedWindows.OfType<SettingsWindow>().Any());
        var settings = Assert.Single(f.Window.OwnedWindows.OfType<SettingsWindow>());
        Find<ListBox>(settings, "Settings categories").SelectedItem = "Workspace";
        Pump(settings);
        Click(Find<Button>(settings, "Manage report templates"));
        await Until(() => settings.OwnedWindows.OfType<ReportTemplatesWindow>().Any());
        var manager = Assert.Single(settings.OwnedWindows.OfType<ReportTemplatesWindow>());
        Click(Find<Button>(manager, "New report template"));
        await Until(() => manager.OwnedWindows.OfType<ReportTemplateEditorWindow>().Any());
        var editor = Assert.Single(manager.OwnedWindows.OfType<ReportTemplateEditorWindow>());
        Find<TextBox>(editor, "Report template name").Text = "Preserved email";
        Click(Find<Button>(editor, "Save report template"));
        await Until(() => !editor.IsVisible && f.Shell.Settings.ReportTemplates.Count == 1);
        manager.Close();
        await Until(() => !manager.IsVisible);

        if (reset) Click(Find<Button>(settings, "Reset this category to defaults"));
        Click(Find<Button>(settings, "Apply settings and close"));
        await opening.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal("Preserved email", Assert.Single(f.Shell.Settings.ReportTemplates).Name);
        Assert.Equal("Preserved email", Assert.Single(new SettingsStore(f.Shell.Paths.SettingsDirectory).Load().ReportTemplates).Name);
    }

    [AvaloniaFact]
    public async Task Report_template_manager_reports_all_errors_and_persists_only_valid_edits()
    {
        var (f, panel) = await OpenTwoNotes();
        using (f)
        {
            await GetAnswer(panel);
            var explore = Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>());
            Click(Find<Button>(panel, "Manage templates for answer"));
            await Until(() => explore.OwnedWindows.OfType<ReportTemplatesWindow>().Any());
            var manager = Assert.Single(explore.OwnedWindows.OfType<ReportTemplatesWindow>());
            Click(Find<Button>(manager, "New report template"));
            await Until(() => manager.OwnedWindows.OfType<ReportTemplateEditorWindow>().Any());
            var editor = Assert.Single(manager.OwnedWindows.OfType<ReportTemplateEditorWindow>());
            Pump(editor);
            Find<TextBox>(editor, "Report template name").Text = "Team email";
            Find<TextBox>(editor, "Report template text").Text = "{{wrong}}\n{{also_wrong}}";
            Click(Find<Button>(editor, "Validate report template"));
            var issues = Find<TextBox>(editor, "All report template validation issues").Text!;
            Assert.Contains("Line 1, column 1: Unknown placeholder {{wrong}}", issues);
            Assert.Contains("Line 2, column 1: Unknown placeholder {{also_wrong}}", issues);
            Assert.Contains("{{summary}}", issues);
            Click(Find<Button>(editor, "Save report template"));
            Assert.Empty(f.Shell.Settings.ReportTemplates);
            Assert.True(editor.IsVisible);

            Find<TextBox>(editor, "Report template text").Text = "Subject: {{title}}\n\n{{summary}}\n\nRegards";
            Click(Find<Button>(editor, "Save report template"));
            await Until(() => !editor.IsVisible && f.Shell.Settings.ReportTemplates.Count == 1);
            var saved = Assert.Single(f.Shell.Settings.ReportTemplates);
            Assert.Equal(ReportTemplateKind.Email, saved.Kind);
            Assert.Equal(saved, Assert.Single(new SettingsStore(f.Shell.Paths.SettingsDirectory).Load().ReportTemplates));
            manager.Close();
        }
    }

    [AvaloniaFact]
    public async Task Custom_report_templates_are_selected_reviewed_and_applied_to_email_pdf_and_note()
    {
        var (f, panel) = await OpenTwoNotes();
        using (f)
        {
            var emailTemplate = new ReportTemplate(Guid.NewGuid(), "Team mail", ReportTemplateKind.Email,
                "Subject: Team {{title}}\n\nHello team,\n\n{{summary}}\n\nCustom sign-off");
            var pdfTemplate = new ReportTemplate(Guid.NewGuid(), "Branded PDF", ReportTemplateKind.Pdf,
                "# Custom cover\n\n{{report}}\n\nCustom end");
            var noteTemplate = new ReportTemplate(Guid.NewGuid(), "Meeting note", ReportTemplateKind.Note,
                "# Custom note wrapper\n\n{{report}}\n\nCustom note end");
            f.Shell.Settings.ReportTemplates.AddRange([emailTemplate, pdfTemplate, noteTemplate]);
            panel.RefreshSettings();
            var target = f.Shell.NewDocument("Original target");
            var path = Path.Combine(f.AppData, "custom-report.pdf");
            string? email = null;
            panel.CopyText = value => { email = value; return Task.CompletedTask; };
            panel.PickPdfPath = _ => Task.FromResult<string?>(path);
            await GetAnswer(panel);
            Find<ComboBox>(panel, "Answer output template").SelectedIndex = 1;
            await PrepareReport(panel, "Copy for email");
            Assert.Equal(1, Find<ComboBox>(panel, "Report template").SelectedIndex);
            var reviewed = Find<CheckBox>(panel, "Report reviewed");
            Assert.False(reviewed.IsChecked);
            reviewed.IsChecked = true;
            Click(Find<Button>(panel, "Finish report"));
            await Until(() => email is not null && !Find<Button>(panel, "Cancel").IsEnabled);
            Assert.StartsWith("Subject: Team Launch report", email);
            Assert.Contains("QA signs off first", email);
            Assert.EndsWith("Custom sign-off", email);

            Find<RadioButton>(panel, "Add to my note").IsChecked = true;
            Find<ComboBox>(panel, "Report template").SelectedIndex = 1;
            Assert.False(reviewed.IsChecked);
            reviewed.IsChecked = true;
            Click(Find<Button>(panel, "Finish report"));
            var review = await WaitForReview(f);
            Assert.Equal("Original target", target.CurrentText);
            Assert.Contains("Custom note wrapper", Find<TextBox>(review, "Proposed Markdown").Text);
            Assert.Contains("Evidence you can check", Find<TextBox>(review, "Proposed Markdown").Text);
            Click(review.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Close")));

            Find<RadioButton>(panel, "Save as PDF").IsChecked = true;
            Find<ComboBox>(panel, "Report template").SelectedIndex = 1;
            Assert.False(reviewed.IsChecked);
            reviewed.IsChecked = true;
            Click(Find<Button>(panel, "Finish report"));
            await Until(() => (File.Exists(path) || !Find<Button>(panel, "Cancel").IsEnabled) && !Find<Button>(panel, "Cancel").IsEnabled);
            Assert.True(File.Exists(path), Find<TextBlock>(panel, "Explore status").Text);
            var pdf = File.ReadAllBytes(path);
            Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
            var pdfText = PdfText.AllText(pdf);
            Assert.Contains("Custom cover", pdfText);
            Assert.Contains("QA signs off first", pdfText);
            Assert.Contains("Evidence you can check", pdfText);
            Assert.Contains("Review and decision", pdfText);
            Assert.Contains("Custom end", pdfText);
            Assert.Equal("Original target", target.CurrentText);
        }
    }

    [AvaloniaFact]
    public async Task Changing_a_selected_template_during_the_save_picker_rejects_stale_output()
    {
        var (f, panel) = await OpenTwoNotes();
        using (f)
        {
            var template = new ReportTemplate(Guid.NewGuid(), "PDF", ReportTemplateKind.Pdf, "# Earlier\n\n{{report}}");
            f.Shell.Settings.ReportTemplates.Add(template);
            panel.RefreshSettings();
            await GetAnswer(panel);
            await PrepareReport(panel, "Save as PDF");
            Find<ComboBox>(panel, "Report template").SelectedIndex = 1;
            Find<CheckBox>(panel, "Report reviewed").IsChecked = true;
            var destination = Path.Combine(f.AppData, "stale-template.pdf");
            var picked = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            panel.PickPdfPath = _ => { opened.TrySetResult(); return picked.Task; };
            Click(Find<Button>(panel, "Finish report"));
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            f.Shell.Settings.ReportTemplates[0] = template with { Body = "# Changed\n\n{{report}}" };
            picked.SetResult(destination);
            await Until(() => !Find<Button>(panel, "Cancel").IsEnabled);
            Assert.False(File.Exists(destination));
            Assert.Contains("changed", Find<TextBlock>(panel, "Explore status").Text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [AvaloniaFact]
    public async Task Missing_selected_template_blocks_sharing_until_the_user_chooses_another()
    {
        var (f, panel) = await OpenTwoNotes();
        using (f)
        {
            var template = new ReportTemplate(Guid.NewGuid(), "PDF", ReportTemplateKind.Pdf, "# Cover\n\n{{report}}");
            f.Shell.Settings.ReportTemplates.Add(template);
            panel.RefreshSettings();
            await GetAnswer(panel);
            await PrepareReport(panel, "Save as PDF");
            var picker = Find<ComboBox>(panel, "Report template");
            picker.SelectedIndex = 1;
            var reviewed = Find<CheckBox>(panel, "Report reviewed");
            reviewed.IsChecked = true;
            f.Shell.Settings.ReportTemplates.Clear();
            panel.RefreshSettings();
            Assert.False(reviewed.IsChecked);
            Assert.False(Find<Button>(panel, "Finish report").IsEnabled);
            Assert.Contains("missing", Find<TextBlock>(panel, "Report template guidance").Text, StringComparison.OrdinalIgnoreCase);
            picker.SelectedIndex = 0;
            reviewed.IsChecked = true;
            Assert.True(Find<Button>(panel, "Finish report").IsEnabled);
        }
    }

    [AvaloniaFact]
    public async Task Selected_templates_survive_checkpoint_restore_and_still_require_review()
    {
        var (f, panel) = await OpenTwoNotes();
        using (f)
        {
            var template = new ReportTemplate(Guid.NewGuid(), "PDF", ReportTemplateKind.Pdf, "# Cover\n\n{{report}}");
            f.Shell.Settings.ReportTemplates.Add(template);
            panel.RefreshSettings();
            await GetAnswer(panel);
            await PrepareReport(panel, "Save as PDF");
            Find<ComboBox>(panel, "Report template").SelectedIndex = 1;
            Find<CheckBox>(panel, "Report reviewed").IsChecked = true;
            var root = f.Shell.OpenWorkspaces.Single();
            Assert.Single(f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>()).Close();
            await Until(() => !f.Window.OwnedWindows.OfType<KnowledgeAssistantWindow>().Any());
            var saved = Assert.IsType<ExploreTaskCheckpoint>(ExploreTaskStore.For(f.Shell).Load(root.Root, root.IsPrivate));
            Assert.Equal(template.Id, saved.PdfTemplateId);
            f.Window.ShowKnowledgeAssistant();
            var restored = Assert.Single(KnowledgePanels(f.Window));
            await Until(() => Find<Button>(restored, "Finish report").IsVisible && !Find<Button>(restored, "Cancel").IsEnabled);
            Assert.Equal(1, Find<ComboBox>(restored, "Report template").SelectedIndex);
            Assert.False(Find<CheckBox>(restored, "Report reviewed").IsChecked);
        }
    }

    [AvaloniaFact]
    public async Task Failed_template_save_keeps_edits_and_retries_without_replacing_saved_settings()
    {
        using var f = Fixture((_, _) => throw new InvalidOperationException("No AI request is expected."));
        Assert.True(f.Shell.SaveSettings());
        var path = Path.Combine(f.Shell.Paths.SettingsDirectory, "settings.json.bak");
        var manager = new ReportTemplatesWindow(f.Shell, ReportTemplateKind.Note);
        manager.Show(f.Window);
        Click(Find<Button>(manager, "New report template"));
        await Until(() => manager.OwnedWindows.OfType<ReportTemplateEditorWindow>().Any());
        var editor = Assert.Single(manager.OwnedWindows.OfType<ReportTemplateEditorWindow>());
        Find<TextBox>(editor, "Report template name").Text = "Retry note";
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Click(Find<Button>(editor, "Save report template"));
            await Until(() => Find<TextBlock>(editor, "Report template editor status").Text?.Contains("could not be saved", StringComparison.OrdinalIgnoreCase) == true);
            Assert.True(editor.IsVisible);
            Assert.Empty(f.Shell.Settings.ReportTemplates);
            Assert.Equal("Retry note", Find<TextBox>(editor, "Report template name").Text);
        }
        Click(Find<Button>(editor, "Save report template"));
        await Until(() => !editor.IsVisible && f.Shell.Settings.ReportTemplates.Count == 1);
        Assert.Equal("Retry note", Assert.Single(new SettingsStore(f.Shell.Paths.SettingsDirectory).Load().ReportTemplates).Name);
        manager.Close();
    }
}
