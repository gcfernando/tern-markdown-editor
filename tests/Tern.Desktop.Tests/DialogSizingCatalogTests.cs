using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Settings;
using Tern.Desktop.Services;
using Tern.Desktop.Views;
using Tern.Domain.Documents;
using Tern.Domain.Merging;
using Tern.Domain.Text;
using Tern.Markdown;
using Tern.Recovery;
using Tern.Workspaces;

namespace Tern.Desktop.Tests;

/// <summary>Actual rendered catalog of every custom dialog family; no network, provider or printer request is made.</summary>
public sealed class DialogSizingCatalogTests
{
    private static readonly string[] ExpectedConflictActions = ["Keep mine", "Take disk", "Both", "Original"];

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private sealed record CatalogEntry(string Id, Func<Window> Create, params string[] Actions);
    private sealed record DialogMeasurement(string Dialog, double Scale, string State, double Width, double Height, double ClientWidth, double ClientHeight);

    [AvaloniaTheory]
    [InlineData(1.0, ThemeChoice.Paper)]
    [InlineData(1.5, ThemeChoice.Paper)]
    [InlineData(2.0, ThemeChoice.Paper)]
    [InlineData(2.5, ThemeChoice.Paper)]
    [InlineData(1.0, ThemeChoice.Midnight)]
    [InlineData(1.5, ThemeChoice.Midnight)]
    [InlineData(2.0, ThemeChoice.Midnight)]
    [InlineData(2.5, ThemeChoice.Midnight)]
    public async Task Every_custom_dialog_uses_its_content_specific_default_and_keeps_primary_actions_inside_the_screen(double scale, ThemeChoice theme)
    {
        using var fixture = new DesktopFixture();
        SetScale(fixture, scale);
        fixture.Shell.Settings.Theme = theme; fixture.Window.ApplyTheme();
        Assert.Equal(theme == ThemeChoice.Paper ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark,
            Avalonia.Application.Current!.ActualThemeVariant);
        var catalog = await CatalogAsync(fixture);
        var measurements = new List<DialogMeasurement>();
        var covered = new HashSet<Type>();
        try
        {
            foreach (var entry in catalog)
            {
                var dialog = entry.Create();
                try
                {
                    covered.Add(dialog.GetType());
                    dialog.Show(fixture.Window);
                    await Settle(dialog);
                    Assert.True(dialog.CanMaximize, $"{entry.Id}: maximize policy");
                    Assert.False(dialog.CanMinimize, $"{entry.Id}: minimize policy");
                    AssertBounded(dialog, entry.Id);
                    ScrollbarClearanceAssertions.AssertTracks(dialog);
                    var buttons = dialog.GetVisualDescendants().OfType<Button>().ToArray();
                    var accent = buttons.Where(button => button.Classes.Contains("accent")).ToArray();
                    Assert.True(accent.Length <= 1, $"{entry.Id}: more than one accent action.");
                    Assert.All(accent, button => Assert.True(button.IsDefault, $"{entry.Id}: accent must be the default action."));
                    Assert.All(buttons.Where(button => button.Classes.Contains("danger")),
                        button => Assert.False(button.IsDefault, $"{entry.Id}: destructive action is the default."));
                    foreach (var label in entry.Actions) AssertActionInside(dialog, label);
                    if (dialog is OpenUrlWindow)
                    {
                        AssertInsideViewport(Named<TextBox>(dialog, "Markdown URL"));
                        AssertInsideViewport(Named<Expander>(dialog, "Markdown URL details"));
                    }
                    else if (dialog is AboutWindow) AssertInsideViewport(Named<Expander>(dialog, "Third-party details"));
                    Capture(dialog, entry.Id, scale, "default");
                    Capture(dialog, entry.Id, scale, "default-" + theme);
                    measurements.Add(Measure(dialog, entry.Id, scale, "default"));
                }
                finally { dialog.Close(); Dispatcher.UIThread.RunJobs(); }
            }

            var expected = typeof(MainWindow).Assembly.GetTypes()
                .Where(type => type.Namespace == typeof(MainWindow).Namespace && type.IsSubclassOf(typeof(Window)) && type != typeof(MainWindow))
                .ToHashSet();
            Assert.True(expected.SetEquals(covered),
                "Dialog catalog coverage differs. Missing: " + string.Join(", ", expected.Except(covered).Select(type => type.Name)));
            Assert.True(measurements.Select(item => Math.Round(item.Width)).Distinct().Count() >= 8,
                "The dialog families must retain distinct content-appropriate widths rather than a shared uniform size.");
            var table = measurements.Single(item => item.Dialog == "insert-table");
            var url = measurements.Single(item => item.Dialog == "open-url");
            Assert.True(table.Width < url.Width, "The small table form and URL form need different horizontal space.");
            await File.WriteAllTextAsync(Path.Combine(OutputDirectory, $"catalog-{(int)(scale * 100)}.json"),
                JsonSerializer.Serialize(measurements, JsonOptions));
        }
        finally { SetScale(fixture, 1); }
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    [InlineData(2.5)]
    public async Task Url_details_preserve_the_resized_window_and_keep_content_and_actions_reachable(double scale)
    {
        using var fixture = new DesktopFixture();
        SetScale(fixture, scale);
        var dialog = new OpenUrlWindow();
        var measurements = new List<DialogMeasurement>();
        try
        {
            dialog.Show(fixture.Window);
            await Settle(dialog);
            dialog.Width = Math.Min(dialog.MaxWidth, dialog.Width + 80);
            dialog.Height = Math.Min(dialog.MaxHeight, dialog.Height + 80);
            await Settle(dialog);
            var resizedWidth = dialog.ClientSize.Width;
            var resizedHeight = dialog.ClientSize.Height;
            var emptyStatus = Named<TextBlock>(dialog, "Markdown URL status").Text;
            measurements.Add(Measure(dialog, "open-url", scale, "empty"));
            Capture(dialog, "open-url", scale, "empty");
            var url = Named<TextBox>(dialog, "Markdown URL");
            url.Text = "not a URL";
            await Settle(dialog);
            Assert.NotEqual(emptyStatus, Named<TextBlock>(dialog, "Markdown URL status").Text);
            AssertBounded(dialog, "invalid URL");
            AssertActionInside(dialog, "Close");
            measurements.Add(Measure(dialog, "open-url", scale, "invalid"));
            Capture(dialog, "open-url", scale, "invalid");
            url.Text = "https://example.com/guide.md";
            await Settle(dialog);
            var details = Named<Expander>(dialog, "Markdown URL details");
            Assert.False(details.IsExpanded);
            AssertInsideViewport(url);
            AssertInsideViewport(details);
            Capture(dialog, "open-url", scale, "details-collapsed");
            for (var cycle = 0; cycle < 2; cycle++)
            {
                details.IsExpanded = true;
                await Settle(dialog, expansion: true);
                Assert.InRange(Math.Abs(dialog.ClientSize.Width - resizedWidth), 0, 2);
                Assert.InRange(Math.Abs(dialog.ClientSize.Height - resizedHeight), 0, 2);
                AssertBounded(dialog, "expanded URL");
                AssertActionInside(dialog, "Save portable copy…");
                AssertActionInside(dialog, "Close");
                var limits = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.Text?.StartsWith("Markdown: 10 MB.", StringComparison.Ordinal) == true);
                limits.BringIntoView();
                await Settle(dialog);
                AssertInsideViewport(limits);
                measurements.Add(Measure(dialog, "open-url", scale, "expanded-" + cycle));
                Capture(dialog, "open-url", scale, "details-expanded");
                details.IsExpanded = false;
                await Settle(dialog, expansion: true);
                Assert.InRange(Math.Abs(dialog.ClientSize.Width - resizedWidth), 0, 2);
                Assert.InRange(Math.Abs(dialog.ClientSize.Height - resizedHeight), 0, 2);
                AssertActionInside(dialog, "Close");
                url.BringIntoView();
                await Settle(dialog);
                AssertInsideViewport(url);
                AssertInsideViewport(details);
            }
            Capture(dialog, "open-url", scale, "details-recollapsed");
            url.Text = string.Empty;
            await Settle(dialog);
            Assert.InRange(Math.Abs(dialog.ClientSize.Width - resizedWidth), 0, 2);
            Assert.InRange(Math.Abs(dialog.ClientSize.Height - resizedHeight), 0, 2);
            Capture(dialog, "open-url", scale, "empty-restored");
            measurements.Add(Measure(dialog, "open-url", scale, "empty-restored"));
            await File.WriteAllTextAsync(Path.Combine(OutputDirectory, $"url-transitions-{(int)(scale * 100)}.json"),
                JsonSerializer.Serialize(measurements, JsonOptions));
        }
        finally { dialog.Close(); SetScale(fixture, 1); }
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    [InlineData(2.5)]
    public async Task About_details_and_table_validation_preserve_deliberate_window_size(double scale)
    {
        using var fixture = new DesktopFixture();
        SetScale(fixture, scale);
        var about = new AboutWindow();
        var table = new InsertTableWindow();
        try
        {
            about.Show(fixture.Window);
            await Settle(about);
            about.Width = Math.Min(about.MaxWidth, about.Width + 80);
            about.Height = Math.Min(about.MaxHeight, about.Height + 80);
            await Settle(about);
            var aboutWidth = about.ClientSize.Width;
            var aboutHeight = about.ClientSize.Height;
            var details = Named<Expander>(about, "Third-party details");
            details.IsExpanded = true;
            await Settle(about, expansion: true);
            Assert.InRange(Math.Abs(about.ClientSize.Width - aboutWidth), 0, 2);
            Assert.InRange(Math.Abs(about.ClientSize.Height - aboutHeight), 0, 2);
            AssertBounded(about, "expanded About");
            AssertActionInside(about, "Close about");
            var licences = Named<StackPanel>(about, "Third-party licences");
            var lastLicence = Assert.IsType<TextBlock>(licences.Children.Last());
            lastLicence.BringIntoView();
            await Settle(about);
            AssertInsideViewport(lastLicence);
            Capture(about, "about", scale, "details-expanded");
            details.IsExpanded = false;
            await Settle(about, expansion: true);
            Assert.InRange(Math.Abs(about.ClientSize.Width - aboutWidth), 0, 2);
            Assert.InRange(Math.Abs(about.ClientSize.Height - aboutHeight), 0, 2);
            Capture(about, "about", scale, "details-recollapsed");
            about.Close();

            table.Show(fixture.Window);
            await Settle(table);
            table.Width = Math.Min(table.MaxWidth, table.Width + 80);
            table.Height = Math.Min(table.MaxHeight, table.Height + 80);
            await Settle(table);
            var tableWidth = table.ClientSize.Width;
            var tableHeight = table.ClientSize.Height;
            table.RowsInput.Text = "0";
            await Settle(table);
            Assert.False(table.InsertButton.IsEnabled);
            Assert.InRange(Math.Abs(table.ClientSize.Width - tableWidth), 0, 2);
            Assert.InRange(Math.Abs(table.ClientSize.Height - tableHeight), 0, 2);
            AssertActionInside(table, "Insert table");
            Capture(table, "insert-table", scale, "validation");
            table.RowsInput.Text = "3";
            await Settle(table);
            Assert.True(table.InsertButton.IsEnabled);
            Assert.InRange(Math.Abs(table.ClientSize.Width - tableWidth), 0, 2);
            Assert.InRange(Math.Abs(table.ClientSize.Height - tableHeight), 0, 2);
            Capture(table, "insert-table", scale, "validation-cleared");
        }
        finally { about.Close(); table.Close(); SetScale(fixture, 1); }
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    [InlineData(2.5)]
    public async Task Every_dialog_at_minimum_size_keeps_actions_reachable_and_labels_every_control(double scale)
    {
        using var fixture = new DesktopFixture();
        SetScale(fixture, scale);
        var problems = new List<string>();
        try
        {
            foreach (var entry in await CatalogAsync(fixture))
            {
                var dialog = entry.Create();
                try
                {
                    dialog.Show(fixture.Window);
                    await Settle(dialog);
                    if (dialog.MinWidth > 0) dialog.Width = dialog.MinWidth;
                    if (dialog.MinHeight > 0) dialog.Height = dialog.MinHeight;
                    await Settle(dialog);
                    foreach (var control in dialog.GetVisualDescendants().OfType<Control>()
                                 .Where(item => item.TemplatedParent is null && item.IsEffectivelyVisible
                                     && item is Button or CheckBox or RadioButton or ComboBox or TextBox or Slider))
                    {
                        var labelled = !string.IsNullOrWhiteSpace(AutomationProperties.GetName(control)) || AutomationProperties.GetLabeledBy(control) is not null
                            || control is ContentControl { Content: string { Length: > 0 } } || control is TextBox { PlaceholderText.Length: > 0 }
                            || control is ContentControl { Content: Visual content } && content.GetSelfAndVisualDescendants().OfType<TextBlock>().Any(text => !string.IsNullOrWhiteSpace(text.Text));
                        if (!labelled) problems.Add($"{entry.Id}@{scale}: unlabelled {control.GetType().Name}");
                        if (control.IsEffectivelyEnabled && !control.Focusable) problems.Add($"{entry.Id}@{scale}: {control.GetType().Name} cannot take keyboard focus");
                    }
                    foreach (var label in entry.Actions)
                    {
                        // A long form may scroll, so the action only has to be reachable once it is brought into view.
                        dialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => AutomationProperties.GetName(button) == label || Equals(button.Content, label))?.BringIntoView();
                        await Settle(dialog);
                        try { AssertActionInside(dialog, label); }
                        catch (Exception ex) when (ex is Xunit.Sdk.XunitException or InvalidOperationException) { problems.Add($"{entry.Id}@{scale}: {dialog.MinWidth}x{dialog.MinHeight} client {dialog.ClientSize}: {ex.Message.ReplaceLineEndings(" ")}"); }
                    }
                }
                finally { dialog.Close(); Dispatcher.UIThread.RunJobs(); }
            }
        }
        finally { SetScale(fixture, 1); }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct()));
    }

    [AvaloniaTheory]
    [InlineData(1024, 600, 1.0)]
    [InlineData(1024, 600, 2.0)]
    [InlineData(800, 500, 1.5)]
    [InlineData(800, 500, 2.0)]
    [InlineData(800, 500, 2.5)]
    public async Task Every_dialog_on_a_small_viewport_keeps_primary_and_cancel_actions_inside_the_window(double width, double height, double scale)
    {
        using var fixture = new DesktopFixture();
        SetScale(fixture, scale);
        var problems = new List<string>();
        try
        {
            foreach (var entry in await CatalogAsync(fixture))
            {
                var dialog = entry.Create();
                try
                {
                    dialog.Show(fixture.Window);
                    await Settle(dialog);
                    dialog.MinWidth = Math.Min(dialog.MinWidth, width);
                    dialog.MinHeight = Math.Min(dialog.MinHeight, height);
                    dialog.MaxWidth = width;
                    dialog.MaxHeight = height;
                    dialog.Width = width;
                    dialog.Height = height;
                    await Settle(dialog);
                    foreach (var label in entry.Actions)
                    {
                        dialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => AutomationProperties.GetName(button) == label || Equals(button.Content, label))?.BringIntoView();
                        await Settle(dialog);
                        try { AssertActionInside(dialog, label); }
                        catch (Exception ex) when (ex is Xunit.Sdk.XunitException or InvalidOperationException) { problems.Add($"{entry.Id}@{width}x{height}/{scale}: client {dialog.ClientSize}: {ex.Message.ReplaceLineEndings(" ")}"); }
                    }
                }
                finally { dialog.Close(); Dispatcher.UIThread.RunJobs(); }
            }
        }
        finally { SetScale(fixture, 1); }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Distinct()));
    }
    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    [InlineData(2.5)]
    public async Task Label_columns_and_number_fields_grow_with_the_text_scale_without_overlap(double scale)
    {
        using var fixture = new DesktopFixture();
        SetScale(fixture, scale);
        var number = DialogParts.Number(12345.67, 0, 99999, 1, _ => { });
        var row = DialogParts.Labeled("Maximum number of characters sent", number);
        var table = new InsertTableWindow();
        var window = new Window { Width = 1500, Height = 400, Content = new StackPanel { Children = { row } } };
        try
        {
            window.Show(fixture.Window);
            await Settle(window);
            var label = row.GetVisualDescendants().OfType<TextBlock>().First(text => text.Text == "Maximum number of characters sent");
            Assert.Equal(Math.Ceiling(GuideParts.Scaled(200)), ((Grid)row).ColumnDefinitions[0].Width.Value);
            Assert.Equal(GuideParts.Scaled(120), number.Width, 3);
            var labelBox = label.TranslatePoint(default, window)!.Value;
            var numberBox = number.TranslatePoint(default, window)!.Value;
            Assert.True(labelBox.X + label.Bounds.Width <= numberBox.X + 1 || labelBox.Y + label.Bounds.Height <= numberBox.Y + 1,
                $"Label {label.Bounds} overlaps its field {number.Bounds} at scale {scale}.");
            Assert.True(number.Bounds.Width >= GuideParts.Scaled(120) - 1);
            Assert.Equal(GuideParts.Scaled(120), table.RowsInput.Width, 3);
        }
        finally { window.Close(); table.Close(); SetScale(fixture, 1); }
    }
    private static async Task<CatalogEntry[]> CatalogAsync(DesktopFixture fixture)
    {
        if (fixture.Shell.Workspace is null) Assert.True(await fixture.Shell.OpenWorkspaceAsync(fixture.Docs));
        return Catalog(fixture);
    }

    private sealed class ExploreVault : IAICredentialStore
    {
        public string? Read(string id) => null;
        public void Save(string id, string secret) { }
        public void Remove(string id) { }
    }

    private static CatalogEntry[] Catalog(DesktopFixture fixture)
    {
        const string current = "# Meeting notes\n\nCurrent saved document.\n";
        var record = new RecoveryRecord(Guid.NewGuid(), Path.Combine(fixture.Docs, "meeting.md"), "meeting.md", 4,
            DateTime.UtcNow, null, TextFileFormat.NewFileDefault, current + "Unsaved local edit.\n");
        var repair = new RepairPlan([new FileRepair(Path.Combine(fixture.Docs, "index.md"), null, "[Meeting](old.md)",
            [new TextEdit(10, 6, "meeting.md")], [new LinkEditPreview(1, "[Meeting](old.md)", "[Meeting](meeting.md)", 1)])], []);
        return
        [
            new("about", () => new AboutWindow(), "Close about"),
            new("write-with-ai", () =>
            {
                var ai = new AIWorkspaceService(Path.Combine(fixture.AppData, "catalog-write-ai"), new ExploreVault());
                ai.Reload();
                return new WriteWithAIWindow(new AIPromptPanel("meeting.md", ai, (_, _, _) => Task.FromResult(""), () => { }, () => Task.CompletedTask, _ => { }));
            }, "Close"),
            new("explore", () =>
            {
                var workspace = fixture.Shell.Workspace!;
                var ai = new AIWorkspaceService(Path.Combine(fixture.AppData, "catalog-explore-ai"), new ExploreVault());
                ai.Reload();
                return new ExploreWindow(new ExploreHost(fixture.Shell.OpenWorkspaces.ToArray(), workspace, workspace.Root, "test", ai, (_, _) => Task.CompletedTask, _ => Task.CompletedTask, false));
            }, "Next", "Cancel"),
            new("connect-mcp", () =>
            {
                var ai = new AIWorkspaceService(Path.Combine(fixture.AppData, "catalog-mcp-ai"), new ExploreVault());
                ai.Reload();
                return new MCPConnectWindow(new MCPConnectHost(ai, [new WorkspaceConnection("mcp1", "Orders", "mcp", "", "https://tools.example/mcp")], null,
                    "meeting.md", 3, false, false, false, (_, _, _) => true));
            }, "Next", "Cancel"),
            new("add-destination", () => new AddDestinationWindow("Meeting notes", fixture.Docs, isWorkspace: true),
                "Use selected location", "Outside all workspaces", "Cancel destination choice"),
            new("ai-connections", () => new AIConnectionsWindow(Path.Combine(fixture.AppData, "catalog-ai"), new EmptyCredentials()), "Next step", "Cancel and close"),
            new("copilot", () => new CopilotConnectionWindow(), "Next", "Cancel and close"),
            new("create-item", () => new CreateItemWindow(CreateItemKind.Workspace, fixture.Docs, true), "Create", "Cancel creation"),
            new("export", () => new ExportWindow("meeting.md", null, current, MarkdownProfile.Extended, null, ExportFormat.Html), "Export document", "Close export"),
            new("print-preview", () => new PrintPreviewWindow("meeting.md", current, Tern.Export.ExportDefaults.PreviewOptions), "Print…", "Open selected PDF…", "Close"),
            new("starter-templates", () => new StarterTemplatesWindow(warnings: ["A template was skipped."],
                userTemplateDirectory: fixture.Shell.UserTemplatesDirectory), "Use template", "Cancel"),
            new("insert-table", () => new InsertTableWindow(), "Insert table", "Cancel"),
            new("markdown-style-explorer", () => new MarkdownStyleExplorer("meeting.md", current,
                ProfileComparison.Inspect(current), MarkdownProfile.CommonMark, MarkdownProfile.Extended, null),
                "Apply Extended", "Back to chooser", "Cancel"),
            new("math-studio", () => new MathStudioWindow("meeting.md", new EquationEdit(0, 0, "x^2", true, false),
                fixture.Shell.Settings.GetMathStudioPreferences(), (_, _, _) => Task.FromResult<EditResult?>(null)),
                "Insert equation", "Help", "Cancel"),
            new("workspace-replace", () => new WorkspaceReplaceWindow(fixture.Docs), "Preview replacements", "Cancel"),
            new("insert-link", () => new InsertLinkWindow("Useful reference", Path.Combine(fixture.Docs, "meeting.md"), []), "Insert link", "Cancel"),
            new("insert-image", () => new InsertImageWindow(SyntheticImage(), "diagram.png", Path.Combine(fixture.Docs, "meeting.md"), null), "Insert image", "Cancel"),
            new("knowledge-assistant", fixture.Window.CreateKnowledgeAssistantWindow),
            new("retained-tasks", () => new ExploreRetainedTasksWindow(ExploreTaskStore.For(fixture.Shell), fixture.Docs, () => true), "Close"),
            new("git-diff", () => new GitDiffWindow("meeting.md", "Prior version", current), "Close"),
            new("document-history", () => new HistoryWindow("meeting.md", [new DocumentVersion(DateTime.UtcNow, "Prior version", "catalog")], current), "Close"),
            new("report-templates", () => new ReportTemplatesWindow(fixture.Shell, Tern.App.Knowledge.ReportTemplateKind.Pdf), "Close"),
            new("report-template-editor", () => new ReportTemplateEditorWindow(fixture.Shell, null, null, Tern.App.Knowledge.ReportTemplateKind.Pdf), "Cancel"),
            new("git-version", () => new GitVersionWindow("meeting.md", "Git 1a2b3c4d", "# Committed\noriginal"), "Close"),
            new("git-history", () => new GitHistoryWindow(Path.Combine(fixture.Docs, "meeting.md"), current, "Current snapshot"), "Close"),
            new("feature-guide", () => new HelpWindow(fixture.Shell.Registry), "Exit guide", "Next"),
            new("filename", () => new FileNameWindow(false, fixture.Docs, true, "meeting.md"), "Rename", "Cancel"),
            new("move-to", () => new MoveToWindow("meeting.md", fixture.Docs, [fixture.Docs, Path.Combine(fixture.Docs, "Archive")]), "Move", "Cancel"),
            new("mcp", () => new MCPConnectionsWindow(), "Next", "Cancel and close"),
            new("merge", () => new MergeWindow("meeting.md", ThreeWayMerger.Merge("one\ntwo\n", "one\nmy change\n", "one\ndisk change\n")), "Accept merged text", "Cancel"),
            new("recent-files", () => new RecentFilesWindow([], (_, _, _) => throw new InvalidOperationException(), _ => Task.CompletedTask), "Open", "Close"),
            new("open-url", () => new OpenUrlWindow(), "Save portable copy…", "Close"),
            new("prompt", () => new PromptWindow("Close document", "Save changes to meeting.md before closing?", ["Save", "Don't save", "Cancel"], 0, 2), "Save", "Cancel"),
            new("rename-links", () => new RenameLinksWindow(repair), "Apply reviewed link updates", "Keep links unchanged"),
            new("recovery", () => new RecoveryReviewWindow(record, current), "Restore as unsaved copy", "Ask later"),
            new("save-fragments", () => new SaveFragmentsWindow([new Tern.Workspaces.SaveFragment(Path.Combine(fixture.Docs, ".meeting.md.0123456789abcdef0123456789abcdef.tern-save-backup"), Tern.Workspaces.SaveFragmentKind.SaveBackup, Path.Combine(fixture.Docs, "meeting.md"), DateTime.UtcNow.AddDays(-2), 20)], _ => Task.FromResult(false)), "Open as copy", "Close"),
            new("reset", () => new ResetWindow(fixture.Shell), "Reset selected application data", "Cancel"),
            new("settings", () => new SettingsWindow(new AppSettings { UiScale = fixture.Shell.Settings.UiScale }, fixture.Shell.Registry), "Apply settings and close"),
            new("shortcuts", () => new ShortcutsWindow(fixture.Shell.Registry), "Close shortcuts"),
        ];
    }

    private static byte[] SyntheticImage()
    {
        using var bitmap = new SkiaSharp.SKBitmap(32, 20); bitmap.Erase(SkiaSharp.SKColors.SteelBlue);
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    [InlineData(2.5)]
    public async Task Merge_summary_comparison_choices_and_editable_result_never_overlap(double scale)
    {
        using var fixture = new DesktopFixture();
        SetScale(fixture, scale);
        var dialog = new MergeWindow("meeting.md", ThreeWayMerger.Merge("one\ntwo\n", "one\nmy change\n", "one\ndisk change\n"));
        try
        {
            dialog.Show(fixture.Window);
            await Settle(dialog);
            var summary = Named<TextBlock>(dialog, "Merge review progress");
            var choices = ExpectedConflictActions.Select(name => Named<Button>(dialog, name)).ToArray();
            var resultLabel = Assert.Single(dialog.GetVisualDescendants().OfType<TextBlock>(), label => label.Text == "Merged result (editable)");
            var result = Named<TextBox>(dialog, "Merged result");
            var paneNames = new[] { "Common ancestor", "My version", "Version on disk" };
            var tabs = dialog.GetVisualDescendants().OfType<TabControl>()
                .SingleOrDefault(control => AutomationProperties.GetName(control) == "Merge comparison views");
            for (var index = 0; index < paneNames.Length; index++)
            {
                if (tabs is not null)
                {
                    tabs.SelectedIndex = index;
                    await Settle(dialog);
                }
                var pane = Named<TextBox>(dialog, paneNames[index]);
                AssertBefore(summary, pane, dialog);
                foreach (var choice in choices) AssertBefore(pane, choice, dialog);
            }
            foreach (var choice in choices) AssertBefore(choice, resultLabel, dialog);
            AssertBefore(resultLabel, result, dialog);
            AssertBefore(result, Named<Button>(dialog, "Accept merged text"), dialog);
            AssertActionInside(dialog, "Accept merged text");
            Capture(dialog, "merge", scale, "row-geometry");
        }
        finally { dialog.Close(); SetScale(fixture, 1); }
    }

    private static void AssertBefore(Control upper, Control lower, Window dialog)
    {
        var upperOrigin = upper.TranslatePoint(default, dialog)!.Value;
        var lowerOrigin = lower.TranslatePoint(default, dialog)!.Value;
        Assert.True(upperOrigin.Y + upper.Bounds.Height <= lowerOrigin.Y + 1,
            $"{AutomationProperties.GetName(upper)} overlaps {AutomationProperties.GetName(lower)} in {dialog.Title}.");
    }

    private static void AssertBounded(Window dialog, string name)
    {
        Assert.True(dialog.ClientSize.Width > 0 && dialog.ClientSize.Height > 0, name + " did not receive a usable viewport.");
        Assert.True(dialog.Width <= dialog.MaxWidth + 1 && dialog.Height <= dialog.MaxHeight + 1, name + " exceeds its screen bounds.");
        if (dialog.Screens.ScreenFromWindow(dialog) is { } screen)
        {
            Assert.True(dialog.Width <= screen.WorkingArea.Width / screen.Scaling + 1, name + " exceeds the screen width.");
            Assert.True(dialog.Height <= screen.WorkingArea.Height / screen.Scaling + 1, name + " exceeds the screen height.");
            var frame = dialog.FrameSize ?? dialog.ClientSize;
            Assert.True(dialog.Position.X >= screen.WorkingArea.X && dialog.Position.Y >= screen.WorkingArea.Y,
                name + " is positioned above or left of the usable screen.");
            Assert.True(dialog.Position.X + frame.Width * screen.Scaling <= screen.WorkingArea.Right + 1
                && dialog.Position.Y + frame.Height * screen.Scaling <= screen.WorkingArea.Bottom + 1,
                name + " extends below or right of the usable screen after resizing.");
        }
    }

    private static void AssertActionInside(Window dialog, string name)
    {
        var action = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(),
            button => AutomationProperties.GetName(button) == name || Equals(button.Content, name));
        Assert.True(action.IsEffectivelyVisible, $"{dialog.Title}: {name} is hidden.");
        var point = action.TranslatePoint(default, dialog)!.Value;
        Assert.True(action.Bounds.Width > 0 && action.Bounds.Height > 0, $"{dialog.Title}: {name} has no clickable area.");
        Assert.True(point.X >= -1 && point.Y >= -1
            && point.X + action.Bounds.Width <= dialog.ClientSize.Width + 1
            && point.Y + action.Bounds.Height <= dialog.ClientSize.Height + 1,
            $"{dialog.Title}: {name} is outside the client area ({point}, {action.Bounds}, client {dialog.ClientSize}).");
    }

    private static T Named<T>(Window dialog, string name) where T : Control =>
        Assert.Single(dialog.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetName(control) == name);

    private static void AssertInsideViewport(Control control)
    {
        var viewport = control.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault();
        if (viewport is null) return;
        var point = control.TranslatePoint(default, viewport)!.Value;
        Assert.True(point.Y >= -1 && point.Y + control.Bounds.Height <= viewport.Bounds.Height + 1,
            $"{AutomationProperties.GetName(control)} should fit the default compact form, rather than being scrolled out of view.");
    }

    private static void SetScale(DesktopFixture fixture, double scale)
    {
        fixture.Shell.Settings.UiScale = scale;
        fixture.Shell.Settings.Theme = ThemeChoice.Midnight;
        fixture.Window.ApplySettings();
        fixture.Window.ApplyTheme();
    }

    private static async Task Settle(Window dialog, bool expansion = false)
    {
        await Task.Delay(expansion ? 250 : 40);
        for (var i = 0; i < 6; i++) { dialog.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private static DialogMeasurement Measure(Window dialog, string id, double scale, string state) =>
        new(id, scale, state, dialog.Width, dialog.Height, dialog.ClientSize.Width, dialog.ClientSize.Height);

    private static string OutputDirectory
    {
        get
        {
            var directory = Path.Combine(Screenshots.Folder, "dialog-sizing-catalog");
            Directory.CreateDirectory(directory);
            return directory;
        }
    }

    private static void Capture(Window dialog, string id, double scale, string state)
    {
        using var frame = dialog.CaptureRenderedFrame();
        Assert.NotNull(frame);
        using var output = File.Create(Path.Combine(OutputDirectory, $"{id}-{(int)(scale * 100)}-{state}.png"));
        frame.Save(output, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private sealed class EmptyCredentials : IAICredentialStore
    {
        public void Save(string profileId, string secret) => throw new InvalidOperationException("Catalog never saves credentials.");
        public string? Read(string profileId) => null;
        public void Remove(string profileId) => throw new InvalidOperationException("Catalog never removes credentials.");
    }
}
