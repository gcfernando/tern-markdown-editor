using Tern.App.Commands;
using Tern.App.Editing;
using Tern.App.Help;
using Tern.App.Palette;

namespace Tern.App.Tests;

public class FeatureHelpTests
{
    [Theory]
    [InlineData("Why is my image missing from this note?", "problem.missingImage", "Locate image")]
    [InlineData("What should I do when my file says changed on disk?", "problem.diskConflict", "Compare")]
    [InlineData("Help, I lost my unsaved edits", "problem.lostDraft", "Recently Discarded Drafts")]
    [InlineData("Why am I getting strange characters?", "problem.encoding", "Reopen with Encoding")]
    [InlineData("My workspace search has no results", "problem.noResults", "Rebuild")]
    [InlineData("Why is my preview truncated?", "problem.previewLimit", "Source")]
    [InlineData("My restored tab is unavailable", "problem.unavailableTab", "Load document")]
    public void Symptom_search_returns_the_recovery_steps_first(string question, string id, string action)
    {
        var result = FeatureCatalog.Search(CommandRegistry.CreateDefault(), question)[0];
        Assert.Equal(id, result.Id);
        Assert.Contains(result.Steps, step => step.Contains(action, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("paste an image", "images")]
    [InlineData("print", "print")]
    [InlineData("recover work", "recover")]
    [InlineData("practice", "practice")]
    public void Everyday_questions_route_to_matching_beginner_lessons(string question, string lesson)
    {
        Assert.Equal(lesson, GuideQuery.Lesson(question));
        Assert.Contains(BeginnerLessons.For(CommandRegistry.CreateDefault()), l => l.Id == lesson);
    }

    [Fact]
    public void Ai_privacy_question_keeps_its_specific_words_for_retrieval()
    {
        var words = GuideQuery.Words("How do I use AI without sharing my private notes?");
        Assert.Contains("ai", words);
        Assert.Contains("private", words);
        Assert.Contains("sharing", words);
    }

    [Fact]
    public async Task Long_guide_search_can_be_canceled_while_processing()
    {
        var question = string.Join(' ', Enumerable.Range(0, 100_000).Select(index => $"token{index:D6}"));
        using var cancel = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var search = Task.Run(() =>
        {
            started.TrySetResult();
            return FeatureCatalog.Search(CommandRegistry.CreateDefault(), question, cancel.Token);
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(20);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => search.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Ai_privacy_guide_distinguishes_instruction_only_explore_and_offline_mode()
    {
        var feature = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null).Single(item => item.Id == "ai.privacy");
        var guide = feature.Description + " " + string.Join(" ", feature.Steps);
        Assert.Contains("Instruction only", guide, StringComparison.Ordinal);
        Assert.Contains("anything you type or paste into the instruction is still sent", guide, StringComparison.Ordinal);
        Assert.Contains("Offline mode blocks AI requests, including local AI", guide, StringComparison.Ordinal);
    }

    [Fact]
    public void Image_output_and_format_reference_match_the_implemented_workflow()
    {
        var help = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        Assert.Equal("Format → Paragraph style → Heading 1 (Title)", help.Single(f => f.Id == CommandIds.Heading1).MenuPath);
        Assert.Equal("Format → Insert Code Block", help.Single(f => f.Id == CommandIds.InsertCodeBlock).MenuPath);
        Assert.Equal("Format → Checklist", help.Single(f => f.Id == CommandIds.ToggleTask).MenuPath);
        var imagePrerequisite = help.Single(f => f.Id == CommandIds.InsertImage).Prerequisite;
        Assert.Contains("writable note", imagePrerequisite, StringComparison.Ordinal);
        Assert.Contains("a new note asks where to save before adding pictures", imagePrerequisite, StringComparison.Ordinal);
        Assert.All(new[] { CommandIds.Print, CommandIds.ExportAs }, id =>
            Assert.Contains("Opened files count without edits", help.Single(f => f.Id == id).Prerequisite, StringComparison.Ordinal));
        Assert.Contains("copied picture stays on disk", help.Single(f => f.Id == CommandIds.PasteImage).Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_guidance_distinguishes_empty_drafts_clean_files_and_protected_read_only_copies()
    {
        var features = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        var save = features.Single(feature => feature.Id == CommandIds.Save);
        var saveAs = features.Single(feature => feature.Id == CommandIds.SaveAs);
        var saveAll = features.Single(feature => feature.Id == CommandIds.SaveAll);
        Assert.Contains("even an empty one", save.Prerequisite, StringComparison.Ordinal);
        Assert.Contains("clean saved document does not need Save", save.Prerequisite, StringComparison.Ordinal);
        Assert.Contains("Read-only documents can be saved", saveAs.Prerequisite, StringComparison.Ordinal);
        Assert.Contains("separate UTF-8 copy", saveAs.Description, StringComparison.Ordinal);
        Assert.Contains("original bytes are protected", saveAs.Description, StringComparison.Ordinal);
        Assert.Contains("empty new notes", saveAll.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Comparison_guides_explain_non_color_markers_and_actual_git_refresh_behavior()
    {
        var features = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        foreach (var id in new[] { CommandIds.GitDiff })
        {
            var description = features.Single(feature => feature.Id == id).Description;
            Assert.Contains("- marker", description, StringComparison.Ordinal);
            Assert.Contains("+ marker", description, StringComparison.Ordinal);
        }
        var git = features.Single(feature => feature.Id == CommandIds.GitDiff).Description;
        Assert.Contains("less often when inactive", git, StringComparison.Ordinal);
        Assert.Contains("pause while minimized", git, StringComparison.Ordinal);
    }

    [Fact]
    public void All_files_guide_explains_plain_folders_as_well_as_workspaces()
    {
        var feature = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null)
            .Single(item => item.Id == CommandIds.LibraryFiles);

        Assert.Contains("folder", feature.Prerequisite, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("workspace is not required", feature.Prerequisite, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(feature.Steps, step => step.Contains("expand", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(feature.Steps, step => step.Contains("select", StringComparison.OrdinalIgnoreCase)
            && step.Contains("file", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Common_command_guides_give_ordered_actions_and_safe_choices()
    {
        var features = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        var find = features.Single(feature => feature.Id == CommandIds.Find).Steps;
        var enterSearch = find.ToList().FindIndex(step => step.Contains("Find in current document", StringComparison.Ordinal));
        var nextMatch = find.ToList().FindIndex(step => step.Contains("Next match", StringComparison.Ordinal));
        Assert.True(enterSearch >= 0 && nextMatch > enterSearch);

        var saveAs = features.Single(feature => feature.Id == CommandIds.SaveAs).Steps;
        Assert.Contains(saveAs, step => step.Contains("Cancel", StringComparison.Ordinal)
            && step.Contains("original", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(saveAs, step => step.Contains("replace", StringComparison.OrdinalIgnoreCase));

        var export = features.Single(feature => feature.Id == CommandIds.ExportAs).Steps;
        var chooseFormat = export.ToList().FindIndex(step => step.Contains("PDF", StringComparison.Ordinal));
        var chooseExport = export.ToList().FindIndex(step => step.Contains("choose Export", StringComparison.OrdinalIgnoreCase));
        var inspectOutput = export.ToList().FindIndex(step => step.Contains("Open file", StringComparison.Ordinal));
        Assert.True(chooseFormat >= 0 && chooseExport > chooseFormat && inspectOutput > chooseExport);

        var print = features.Single(feature => feature.Id == CommandIds.Print).Steps;
        Assert.Contains(print, step => step.Contains("Current page", StringComparison.Ordinal)
            && step.Contains("Pages", StringComparison.Ordinal));
        Assert.Contains(print, step => step.Contains("Print…", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(CommandIds.LibraryRecent, "Recent", "online")]
    [InlineData(CommandIds.LibrarySearch, "Find in Workspace", "results")]
    [InlineData(CommandIds.LibraryBacklinks, "link", "source")]
    [InlineData(CommandIds.LibraryBrokenLinks, "link", "source")]
    [InlineData(CommandIds.LibraryTasks, "checkbox", "Undo")]
    [InlineData(CommandIds.LibraryTags, "tag", "search")]
    [InlineData(CommandIds.LibraryMentions, "mention", "note")]
    [InlineData(CommandIds.LibraryGraph, "note", "link")]
    public void Library_guides_explain_how_to_use_each_view(string id, string action, string outcome)
    {
        var feature = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null).Single(item => item.Id == id);
        var steps = string.Join(" ", feature.Steps);
        Assert.Contains(action, steps, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(outcome, steps + " " + feature.ExpectedResult, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(feature.ExpectedResult));
        Assert.False(string.IsNullOrWhiteSpace(feature.Troubleshooting));
    }

    [Fact]
    public void Open_recent_search_prioritizes_the_files_window()
    {
        var feature = FeatureCatalog.Search(CommandRegistry.CreateDefault(), "How do I open recent files?")[0];
        Assert.Equal(CommandIds.LibraryRecent, feature.Id);
        Assert.Contains("Open Recent → More…", feature.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Heading_navigation_guide_matches_its_workspace_wide_search_scope()
    {
        var feature = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null)
            .Single(item => item.Id == CommandIds.GoToHeading);
        var guide = feature.Description + " " + string.Join(" ", feature.Steps);
        Assert.Contains("workspace", guide, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("open saved", guide, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("#", guide, StringComparison.Ordinal);
    }

    [Fact]
    public void Workspace_replace_guide_explains_review_disk_writes_and_cancel()
    {
        var feature = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null)
            .Single(item => item.Id == CommandIds.ReplaceInWorkspace);
        var guide = string.Join(" ", feature.Steps);
        Assert.Contains("Preview replacements", guide, StringComparison.Ordinal);
        Assert.Contains("Apply reviewed changes", guide, StringComparison.Ordinal);
        Assert.Contains("Keep notes unchanged", guide, StringComparison.Ordinal);
        Assert.Contains("closed", guide, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("saved", guide, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(CommandIds.Bold, "**important**")]
    [InlineData(CommandIds.Italic, "*important*")]
    [InlineData(CommandIds.InlineCode, "`name`")]
    [InlineData(CommandIds.Strikethrough, "~~old~~")]
    [InlineData(CommandIds.Heading1, "level 1")]
    [InlineData(CommandIds.Heading2, "level 2")]
    [InlineData(CommandIds.Heading3, "level 3")]
    [InlineData(CommandIds.HeadingUp, "larger")]
    [InlineData(CommandIds.HeadingDown, "smaller")]
    [InlineData(CommandIds.ToggleQuote, "> quoted words")]
    [InlineData(CommandIds.ToggleBullet, "- first item")]
    [InlineData(CommandIds.ToggleNumbered, "1. first item")]
    [InlineData(CommandIds.ToggleTask, "- [ ] first task")]
    [InlineData(CommandIds.Indent, "added")]
    [InlineData(CommandIds.Outdent, "removed")]
    [InlineData(CommandIds.InsertCodeBlock, "fenced code block")]
    [InlineData(CommandIds.InsertRule, "horizontal rule")]
    [InlineData(CommandIds.ToggleTaskAtCaret, "checked [x]")]
    public void Authoring_guides_explain_each_edit_and_how_to_reverse_it(string id, string result)
    {
        var feature = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null).Single(item => item.Id == id);
        Assert.Contains(result, feature.ExpectedResult, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(feature.Steps, step => step.Contains("Undo", StringComparison.OrdinalIgnoreCase)
            || id == CommandIds.ToggleTaskAtCaret && step.Contains("again", StringComparison.OrdinalIgnoreCase));
        Assert.False(string.IsNullOrWhiteSpace(feature.Troubleshooting));
    }

    [Fact]
    public void History_and_privacy_guides_warn_before_permanent_changes()
    {
        var features = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        foreach (var id in new[] { CommandIds.ClearFileHistory, CommandIds.ClearWorkspaceHistory, CommandIds.WorkspacePrivacy })
        {
            var feature = features.Single(item => item.Id == id);
            var steps = feature.Steps.ToList();
            var warning = steps.FindIndex(step => step.Contains("permanent", StringComparison.OrdinalIgnoreCase)
                || step.Contains("removes its existing", StringComparison.OrdinalIgnoreCase));
            var action = steps.FindIndex(step => step.Contains(feature.MenuPath!, StringComparison.Ordinal));
            Assert.True(warning >= 0 && action > warning);
            Assert.Contains(steps, step => step.Contains("Cancel", StringComparison.Ordinal));
        }
        Assert.Contains("does not encrypt", string.Join(" ", features.Single(item => item.Id == CommandIds.WorkspacePrivacy).Steps), StringComparison.Ordinal);
    }

    [Fact]
    public void Table_guides_explain_each_change_and_warn_before_removing_cells()
    {
        var features = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        foreach (var id in TableEditingService.Commands)
        {
            var feature = features.Single(item => item.Id == id);
            Assert.Contains(feature.Steps, step => step.Contains("table cell", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(feature.Steps, step => step.Contains("Undo", StringComparison.Ordinal));
            Assert.False(string.IsNullOrWhiteSpace(feature.ExpectedResult));
            Assert.False(string.IsNullOrWhiteSpace(feature.Troubleshooting));
        }
        var deleteColumn = features.Single(item => item.Id == CommandIds.TableDeleteColumn);
        var warning = deleteColumn.Steps.ToList().FindIndex(step => step.Contains("cells will be removed", StringComparison.Ordinal));
        var action = deleteColumn.Steps.ToList().FindIndex(step => step.Contains(deleteColumn.MenuPath!, StringComparison.Ordinal));
        Assert.True(warning >= 0 && action > warning);
        Assert.Contains("at least one column", deleteColumn.ExpectedResult, StringComparison.Ordinal);
    }

    [Fact]
    public void Ai_writing_guidance_names_the_actual_review_actions()
    {
        var feature = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null)
            .Single(item => item.Id == CommandIds.AskAI);
        var text = feature.Description + " " + string.Join(" ", feature.Steps);
        Assert.Contains("Apply changes", text, StringComparison.Ordinal);
        Assert.Contains("Insert result", text, StringComparison.Ordinal);
        Assert.Contains("Close", text, StringComparison.Ordinal);
        Assert.Contains("Undo", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Settings_and_shortcut_guides_explain_close_choices_and_separately_saved_items()
    {
        var features = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        var settingsFeature = features.Single(feature => feature.Id == CommandIds.Settings);
        var settings = string.Join(" ", settingsFeature.Steps);
        Assert.Contains("Discard changes", settings, StringComparison.Ordinal);
        Assert.Contains("Keep editing", settings, StringComparison.Ordinal);
        Assert.Contains("connections", settings, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("immediately", settings, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Cancel asks", settingsFeature.Description, StringComparison.Ordinal);
        Assert.Contains("save immediately", settingsFeature.Description, StringComparison.Ordinal);

        var shortcutFeature = features.Single(feature => feature.Id == CommandIds.Shortcuts);
        var shortcuts = string.Join(" ", shortcutFeature.Steps);
        Assert.Contains("Apply changes", shortcuts, StringComparison.Ordinal);
        Assert.Contains("Discard changes", shortcuts, StringComparison.Ordinal);
        Assert.Contains("Keep editing", shortcuts, StringComparison.Ordinal);
        Assert.Contains("confirm Discard changes", shortcutFeature.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Beginner_find_guide_distinguishes_workspace_search_from_a_plain_folder()
    {
        var lesson = BeginnerLessons.For(CommandRegistry.CreateDefault()).Single(item => item.Id == "find");
        Assert.Contains("named workspace", lesson.Troubleshooting, StringComparison.Ordinal);
        Assert.Contains("not a plain folder", lesson.Troubleshooting, StringComparison.Ordinal);
    }

    [Fact]
    public void Installer_tutor_and_ai_guides_describe_current_actions_and_capabilities()
    {
        var features = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        var installer = features.Single(feature => feature.Name == "Install Tern and open Markdown from Explorer");
        Assert.Contains("Tern MSI installer", installer.Steps[0], StringComparison.Ordinal);
        Assert.DoesNotContain("Tern-1.0.5.msi", string.Join(' ', installer.Steps), StringComparison.Ordinal);

        var tutor = features.Single(feature => feature.Name == "Ask about Tern and recover from connection errors");
        var tutorSteps = string.Join(' ', tutor.Steps);
        Assert.Contains("Send question", tutorSteps, StringComparison.Ordinal);
        Assert.Contains("Find guide steps", tutorSteps, StringComparison.Ordinal);
        Assert.Contains("without sending", tutorSteps, StringComparison.Ordinal);

        var compatible = features.Single(feature => feature.Id == "ai.openaiCompatible");
        Assert.Contains("streaming", compatible.Description, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("non-streaming", compatible.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("service", compatible.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Shortcut_command_guide_includes_recording_and_committing_the_change()
    {
        var feature = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null).Single(item => item.Id == CommandIds.Shortcuts);
        Assert.Contains("Record keys", feature.Description, StringComparison.Ordinal);
        Assert.Contains("Assign", feature.Description, StringComparison.Ordinal);
        Assert.Contains("Apply or Done", feature.Description, StringComparison.Ordinal);
        Assert.Contains("Cancel keeps the last applied assignments", feature.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_registered_command_has_help_and_effective_shortcut()
    {
        var registry = CommandRegistry.CreateDefault();
        registry.SetBinding(CommandIds.Save, "Ctrl+Alt+F12");
        var help = FeatureCatalog.Search(registry, null);
        Assert.Equal(registry.Commands.Count + FeatureCatalog.Subfeatures.Count + FeatureCatalog.TutorialFeatures.Count
            + FeatureCatalog.BeginnerFeatures(registry).Count, help.Count);
        Assert.Equal(help.Count, help.Select(f => f.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(registry.Commands, c => Assert.Contains(help, f => f.Id == c.Id && f.LaunchCommandId == c.Id && f.Name == c.Title));
        var settingIds = FeatureCatalog.SettingsFeatures.Select(setting => setting.Id).ToHashSet(StringComparer.Ordinal);
        Assert.All(help, f =>
        {
            Assert.NotEmpty(f.Description);
            Assert.NotEmpty(f.Prerequisite);
            if (settingIds.Contains(f.Id)) Assert.Single(f.Steps);
            else Assert.True(f.Steps.Count >= 3, f.Id);
        });
        Assert.Equal("Ctrl+Alt+F12", help.Single(f => f.Id == CommandIds.Save).Shortcut);
    }

    [Fact]
    public void Registered_commands_have_specific_explanations_instead_of_generic_menu_repetition()
    {
        var registry = CommandRegistry.CreateDefault();
        var features = FeatureCatalog.Search(registry, null);
        foreach (var command in registry.Commands)
        {
            var feature = features.Single(item => item.Id == command.Id);
            Assert.NotEqual($"Choose {command.Category} → {command.Title} from the menu or command palette. Use the listed shortcut when assigned.",
                feature.Description);
        }
    }

    [Fact]
    public void Every_registered_command_has_explicit_steps_result_and_troubleshooting()
    {
        var registry = CommandRegistry.CreateDefault();
        var features = FeatureCatalog.Search(registry, null);
        foreach (var command in registry.Commands)
        {
            var feature = features.Single(item => item.Id == command.Id);
            Assert.True(feature.TutorialSteps is { Count: >= 3 }, $"{command.Id} has no task-specific steps.");
            Assert.Contains(feature.Steps, step => step.Contains(command.Title, StringComparison.Ordinal));
            Assert.False(string.IsNullOrWhiteSpace(feature.ExpectedResult), $"{command.Id} has no expected result.");
            Assert.False(string.IsNullOrWhiteSpace(feature.Troubleshooting), $"{command.Id} has no troubleshooting.");
        }
    }

    [Fact]
    public void File_management_guides_explain_copy_contents_and_completed_moves()
    {
        var features = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        var duplicate = features.Single(item => item.Id == CommandIds.DuplicateDocument);
        Assert.Contains(duplicate.Steps, step => step.Contains("file on disk", StringComparison.Ordinal));
        Assert.Contains("History", duplicate.ExpectedResult!, StringComparison.Ordinal);

        foreach (var id in new[] { CommandIds.Rename, CommandIds.MoveDocument })
        {
            var steps = string.Join(" ", features.Single(item => item.Id == id).Steps);
            Assert.Contains("Keep links unchanged", steps, StringComparison.Ordinal);
            Assert.Contains("does not undo", steps, StringComparison.Ordinal);
        }

        var url = features.Single(item => item.Id == CommandIds.OpenUrl);
        Assert.Contains(url.Steps, step => step.Contains("No request starts while you type", StringComparison.Ordinal));
        Assert.Contains("does not change the source website", url.ExpectedResult!, StringComparison.Ordinal);
    }

    [Fact]
    public void Clipboard_guides_distinguish_cut_plain_text_and_table_failures()
    {
        var features = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        var cut = features.Single(item => item.Id == CommandIds.Cut);
        Assert.Contains("copied, then removed", cut.ExpectedResult!, StringComparison.Ordinal);
        Assert.Contains("changed target", cut.Troubleshooting!, StringComparison.Ordinal);

        var plain = features.Single(item => item.Id == CommandIds.PastePlain);
        Assert.Contains("without HTML conversion", plain.ExpectedResult!, StringComparison.Ordinal);

        var table = features.Single(item => item.Id == CommandIds.PasteTable);
        Assert.Contains("nothing is pasted", table.Troubleshooting!, StringComparison.Ordinal);
        Assert.Contains(table.Steps, step => step.Contains("Undo", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(CommandIds.ZoomIn)]
    [InlineData(CommandIds.ZoomOut)]
    public void Zoom_guide_matches_the_editor_size_range(string id)
    {
        var feature = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null)
            .Single(item => item.Id == id);
        Assert.Contains("8 to 48", feature.Description, StringComparison.Ordinal);
        Assert.Contains("8 to 48", feature.Troubleshooting!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Tern Quick Start and starter templates")]
    [InlineData("Line endings and character encoding")]
    public void New_document_tutorials_explain_configurable_line_endings(string name)
    {
        var registry = CommandRegistry.CreateDefault();
        var tutorial = FeatureCatalog.TutorialsFor(registry).Single(item => item.Name == name);
        var searchable = FeatureCatalog.Search(registry, null).Single(item => item.Name == name);
        foreach (var steps in new[] { tutorial.Steps, searchable.Steps })
        {
            var text = string.Join(" ", steps);
            Assert.Contains("Settings → Files and saving", text, StringComparison.Ordinal);
            Assert.Contains("CRLF by default", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Shortcut_tutorial_explains_recording_and_saving_changes()
    {
        var tutorial = FeatureCatalog.TutorialsFor(CommandRegistry.CreateDefault())
            .Single(item => item.Name == "Find features and customize keys");
        var text = string.Join(" ", tutorial.Steps);
        Assert.Contains("Record keys", text, StringComparison.Ordinal);
        Assert.Contains("Apply", text, StringComparison.Ordinal);
        Assert.Contains("Done", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Shortcut_guides_distinguish_pending_changes_and_settings_persistence()
    {
        var features = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        var help = string.Join(" ", features.Single(item => item.Id == "help.shortcuts").Steps);
        Assert.Contains("Closing with pending changes asks", help, StringComparison.Ordinal);
        Assert.Contains("discard", help, StringComparison.Ordinal);
        var settings = string.Join(" ", features.Single(item => item.Name == "Keyboard shortcut bindings").Steps);
        Assert.Contains("shortcut editor choose Apply or Done", settings, StringComparison.Ordinal);
        Assert.Contains("choose Apply in Settings", settings, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CommandIds.TableInsertRowAbove, "old header becomes the first data row")]
    [InlineData(CommandIds.TableDeleteRow, "promotes the first data row to header")]
    [InlineData(CommandIds.TableDeleteColumn, "at least one column")]
    [InlineData(CommandIds.TableSortAscending, "Numeric columns sort as numbers")]
    [InlineData(CommandIds.OpenTodaysNote, "A new journal file is created immediately")]
    [InlineData(CommandIds.NewFromTemplate, "separate unsaved note")]
    [InlineData(CommandIds.Cut, "copies the text before removing it")]
    [InlineData(CommandIds.ResetLayout, "Notes, fonts, shortcuts and connections stay unchanged")]
    [InlineData(CommandIds.ZoomIn, "Reading has a separate font-size setting")]
    public void Guides_describe_the_actual_result_and_important_safety_details(string id, string expected)
    {
        var feature = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null).Single(item => item.Id == id);
        Assert.Contains(expected, feature.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_named_feature_is_findable_by_its_own_name()
    {
        var registry = CommandRegistry.CreateDefault();
        var features = FeatureCatalog.Search(registry, null);
        var missing = features
            .Where(feature => !FeatureCatalog.Search(registry, feature.Name).Any(result => result.Id == feature.Id))
            .Select(feature => $"{feature.Id}: {feature.Name}")
            .ToArray();

        Assert.True(missing.Length == 0, string.Join(Environment.NewLine, missing));
    }

    [Theory]
    [InlineData("Open an MD document using AI", "Markdown")]
    [InlineData("AI benefits of saving notes", "save")]
    public void Search_preserves_normalized_words_in_the_indexed_guide(string guide, string query)
        => Assert.True(GuideQuery.Matches(guide, GuideQuery.Words(query)));

    [Theory]
    [InlineData("CRLF", CommandIds.ChangeLineEnding)]
    [InlineData("synchronized scrolling", CommandIds.ViewSplit)]
    [InlineData("encoding characters", CommandIds.ChangeEncoding)]
    [InlineData("drop files and pictures", "editor.drop")]
    [InlineData("recovered save fragments", CommandIds.ReviewSaveFragments)]
    [InlineData("insert pikchure", CommandIds.InsertImage)]
    [InlineData("imgae", CommandIds.InsertImage)]
    [InlineData("workspce", "workspace.purpose")]
    [InlineData("pay bill", "help.checklist")]
    public void Search_includes_subfeatures_and_meanings(string query, string expected)
        => Assert.Contains(FeatureCatalog.Search(CommandRegistry.CreateDefault(), query), f => f.Id == expected);

    [Fact]
    public void Palette_finds_line_endings_by_subfeature_name()
        => Assert.Contains(CommandPaletteModel.Filter(CommandRegistry.CreateDefault(), "CRLF"), f => f.CommandId == CommandIds.ChangeLineEnding);

    [Theory]
    [InlineData("BOM", "editor.encoding", CommandIds.ChangeEncoding)]
    [InlineData("tags", "inspector.tags", CommandIds.ToggleRightPanel)]
    public void Individual_subfeatures_have_help_lessons_and_launch_their_parent(string query, string id, string command)
    {
        var registry = CommandRegistry.CreateDefault();
        var feature = Assert.Single(FeatureCatalog.Search(registry, query), f => f.Id == id);
        Assert.Equal(command, feature.LaunchCommandId);
        Assert.True(feature.Steps.Count >= 3);
        Assert.Contains(CommandPaletteModel.Filter(registry, query), f => f.CommandId == command);
    }

    [Fact]
    public void Every_exposed_setting_has_valid_property_individual_explanation_and_safe_steps()
    {
        var configurable = typeof(Tern.App.Settings.AppSettings).GetProperties()
            .Where(p => p.CanWrite && p.Name is not (nameof(Tern.App.Settings.AppSettings.Version)
                or nameof(Tern.App.Settings.AppSettings.DefaultCodeLanguage)))
            .Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(configurable, FeatureCatalog.SettingsFeatures.Select(f => f.Property).Order(StringComparer.Ordinal).ToArray());
        Assert.All(FeatureCatalog.SettingsFeatures, setting =>
        {
            Assert.NotNull(typeof(Tern.App.Settings.AppSettings).GetProperty(setting.Property));
            Assert.NotEmpty(setting.Description);
            Assert.NotEmpty(setting.How);
            Assert.Equal(setting.How, Assert.Single(setting.Help.Steps));
            Assert.Equal(CommandIds.Settings, setting.Help.LaunchCommandId);
            if (setting.Property == nameof(Tern.App.Settings.AppSettings.ReportTemplates))
                Assert.Contains("immediately", setting.Help.ExpectedResult, StringComparison.Ordinal);
            else Assert.Contains("Apply", setting.Help.ExpectedResult, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Reading_width_help_explains_the_full_width_setting_and_apply()
    {
        var registry = CommandRegistry.CreateDefault();
        var help = Assert.Single(FeatureCatalog.Search(registry, "reading width"), item => item.Id == "settings.ReadingWidth");
        Assert.Equal(CommandIds.Settings, help.LaunchCommandId);
        Assert.Contains("Reading and views", help.Prerequisite, StringComparison.Ordinal);
        Assert.Contains("Turn off Use full preview width", Assert.Single(help.Steps), StringComparison.Ordinal);
        Assert.Contains("Apply", help.ExpectedResult, StringComparison.Ordinal);
        Assert.Contains(CommandPaletteModel.Filter(registry, "reading width"), item => item.CommandId == CommandIds.Settings);
    }

    [Fact]
    public void Lessons_follow_effective_bindings_and_describe_unbound_commands_without_old_shortcuts()
    {
        var registry = CommandRegistry.CreateDefault();
        Assert.True(registry.SetBinding(CommandIds.CommandPalette, "Ctrl+Alt+F11").Succeeded);
        Assert.True(registry.SetBinding(CommandIds.NewFile, "Ctrl+Alt+F10").Succeeded);
        registry.ClearBinding(CommandIds.Save);
        var feature = FeatureCatalog.Search(registry, null).Single(f => f.Id == CommandIds.Find);
        Assert.Contains("Ctrl+Alt+F11", feature.Steps[1], StringComparison.Ordinal);
        Assert.DoesNotContain("Ctrl+Shift+P", string.Join(' ', feature.Steps), StringComparison.Ordinal);
        var lessons = FeatureCatalog.TutorialsFor(registry);
        Assert.Contains("Ctrl+Alt+F10", lessons[0].Steps[1], StringComparison.Ordinal);
        Assert.Contains("no keyboard shortcut", lessons[0].Steps[3], StringComparison.Ordinal);
        Assert.DoesNotContain("Ctrl+S", string.Join(' ', lessons[0].Steps), StringComparison.Ordinal);
    }

    [Fact]
    public void Paste_guidance_does_not_claim_default_shortcuts_after_rebinding()
    {
        var registry = CommandRegistry.CreateDefault();
        Assert.True(registry.SetBinding(CommandIds.Paste, "Ctrl+Alt+F9").Succeeded);
        registry.ClearBinding(CommandIds.PastePlain);

        var features = FeatureCatalog.Search(registry, null);
        var paste = features.Single(feature => feature.Id == CommandIds.Paste);
        Assert.Equal("Ctrl+Alt+F9", paste.Shortcut);
        Assert.Contains("Edit → Paste Plain Text", paste.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("Ctrl+Shift+V", paste.Description, StringComparison.Ordinal);

        var image = features.Single(feature => feature.Id == CommandIds.InsertImage);
        var drop = features.Single(feature => feature.Id == "editor.drop");
        var lesson = BeginnerLessons.For(registry).Single(item => item.Id == "images");
        var guidance = image.Description + " " + string.Join(" ", drop.Steps) + " "
            + lesson.Troubleshooting + " " + string.Join(" ", lesson.Steps.Select(step => step.Action));
        Assert.Contains("Edit → Paste", guidance, StringComparison.Ordinal);
        Assert.DoesNotContain("Ctrl+V", guidance, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("All Files", "library.files", "nav.libraryFiles")]
    [InlineData("Recent", "library.recent", "nav.libraryRecent")]
    [InlineData("Search", "library.search", "nav.librarySearch")]
    [InlineData("Backlinks", "library.backlinks", "nav.libraryBacklinks")]
    [InlineData("Broken Links", "library.brokenLinks", "nav.libraryBrokenLinks")]
    [InlineData("Tasks", "library.tasks", "nav.libraryTasks")]
    public void Every_library_surface_is_individually_discoverable_and_routes_to_navigation(string query, string id, string command)
    {
        var registry = CommandRegistry.CreateDefault();
        var help = Assert.Single(FeatureCatalog.Search(registry, query), f => f.Id == id);
        Assert.True(registry.TryGet(command, out _));
        Assert.Equal(command, help.LaunchCommandId);
        Assert.True(help.Steps.Count >= 3);
        Assert.NotEmpty(help.Prerequisite);
        Assert.Contains(CommandPaletteModel.Filter(registry, query), f => f.CommandId == command);
    }

    [Fact]
    public void Tutorials_have_steps_and_preserve_documents_by_design()
    {
        Assert.True(FeatureCatalog.Tutorials.Count >= 4);
        Assert.All(FeatureCatalog.Tutorials, t => Assert.True(t.Steps.Count >= 4));
        Assert.Contains("never change", FeatureCatalog.Tutorials[0].Steps[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CommandIds.Save)]
    [InlineData(CommandIds.ClearRecent)]
    [InlineData(CommandIds.Rename)]
    [InlineData(CommandIds.CloseDocuments)]
    public void Tutorial_launch_never_executes_data_changing_commands(string command) => Assert.False(FeatureCatalog.CanLaunchFromGuide(command));

    [Fact]
    public void Purposeful_lessons_cover_workspace_choices_and_real_ai_connection_steps()
    {
        Assert.Contains(FeatureCatalog.Tutorials, t => t.Name == "Why use a workspace?" && t.Steps.Any(s => s.Contains("optional", StringComparison.Ordinal)));
        Assert.Contains(FeatureCatalog.Tutorials, t => t.Name == "Open and switch multiple workspaces" && t.Steps.Count >= 5);
        Assert.Contains(FeatureCatalog.Tutorials, t => t.Name == "Connect a local Ollama model" && t.Steps.Any(s => s.Contains("/api/chat", StringComparison.Ordinal)));
        Assert.Contains(FeatureCatalog.Tutorials, t => t.Name == "Connect a compatible cloud model" && t.Steps.Any(s => s.Contains("API access", StringComparison.Ordinal)));
    }

    [Fact]
    public void Connection_help_distinguishes_live_validation_from_saving_and_manual_tool_calls()
    {
        var help = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        var setup = Assert.Single(help, f => f.Id == "ai.guidedSetup");
        Assert.Contains("Review and save", setup.Description, StringComparison.Ordinal);
        Assert.Contains("saving make no network request", setup.Description, StringComparison.Ordinal);
        Assert.Contains(setup.Steps, s => s.Contains("fixed test message", StringComparison.Ordinal));
        var copilot = Assert.Single(help, f => f.Id == "ai.copilot");
        Assert.Contains(copilot.Steps, s => s.Contains("Windows Credential Manager", StringComparison.Ordinal));
        Assert.Contains(copilot.Steps, s => s.Contains("Copilot Chat permission is not required", StringComparison.Ordinal));
        var mcp = Assert.Single(help, f => f.Id == "ai.mcp");
        Assert.Contains(mcp.Steps, s => s.Contains("does not run one", StringComparison.Ordinal));
        Assert.Contains(FeatureCatalog.Tutorials, t => t.Name == "Save a GitHub Copilot connection");
        Assert.Contains(FeatureCatalog.Tutorials, t => t.Name == "Save an MCP tool server");
    }

    [Fact]
    public void Copilot_and_MCP_have_individual_truthful_protocol_and_authorization_lessons()
    {
        var registry = CommandRegistry.CreateDefault();
        var copilot = Assert.Single(FeatureCatalog.Search(registry, "Copilot"), f => f.Id == "ai.copilot");
        Assert.Equal(CommandIds.AIConnections, copilot.LaunchCommandId);
        Assert.Equal(6, copilot.Steps.Count);
        Assert.Contains(copilot.Steps, s => s.Contains("copilot.exe", StringComparison.Ordinal));
        Assert.Contains(copilot.Steps, s => s.Contains("Copilot Requests", StringComparison.Ordinal));
        Assert.Contains(copilot.Steps, s => s.Contains("unverified", StringComparison.Ordinal));
        var mcp = Assert.Single(FeatureCatalog.Search(registry, "MCP"), f => f.Id == "ai.mcp");
        Assert.Contains("2025-11-25", mcp.Description, StringComparison.Ordinal);
        Assert.Contains(mcp.Steps, s => s.Contains("OAuth", StringComparison.Ordinal) && s.Contains("stdio", StringComparison.Ordinal));
        Assert.Contains(mcp.Steps, s => s.Contains("username and password", StringComparison.Ordinal));
    }
    [Fact]
    public void Unified_connection_help_explains_toolbar_modes_and_Copilot_note_sharing()
    {
        var help = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        var workflow = Assert.Single(help, f => f.Id == "ai.workflow");
        Assert.Contains(workflow.Steps, s => s.Contains("All saved API and GitHub Copilot", StringComparison.Ordinal)
            && s.Contains("Connect with MCP", StringComparison.Ordinal));
        var setup = Assert.Single(help, f => f.Id == "ai.guidedSetup");
        Assert.Contains(setup.Steps, s => s.Contains("Add a new connection", StringComparison.Ordinal)
            && s.Contains("Manage a saved connection", StringComparison.Ordinal));
        var copilot = Assert.Single(help, f => f.Id == "ai.copilot");
        Assert.Contains(copilot.Steps, s => !s.Contains("Characters to send at one time", StringComparison.Ordinal)
            && s.Contains("active note", StringComparison.Ordinal) && s.Contains("Undo", StringComparison.Ordinal));
        var mcp = Assert.Single(help, f => f.Id == "ai.mcp");
        Assert.Contains(mcp.Steps, s => s.Contains("Connect with MCP", StringComparison.Ordinal)
            && s.Contains("loads its eligible methods", StringComparison.Ordinal));
        Assert.Contains(mcp.Steps, s => s.Contains("Approve each call to an unclassified method separately", StringComparison.Ordinal)
            && s.Contains("excludes methods marked writable or destructive", StringComparison.Ordinal));
                Assert.DoesNotContain(help.SelectMany(f => f.Steps), s => s.Contains("AI entry", StringComparison.Ordinal)
                    || s.Contains("Open MCP tools", StringComparison.Ordinal) || s.Contains("main toolbar", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Latest_connection_help_and_tutorials_explain_explicit_navigation_and_official_guides()
    {
        var help = FeatureCatalog.Search(CommandRegistry.CreateDefault(), null);
        foreach (var id in new[] { "ai.guidedSetup", "ai.profiles", "ai.copilot", "ai.mcp" })
        {
            var feature = Assert.Single(help, f => f.Id == id);
            Assert.Contains(feature.Steps, s => s.Contains("Manage a saved connection", StringComparison.Ordinal)
                || s.Contains("Add a new connection", StringComparison.Ordinal));
            Assert.DoesNotContain(feature.Steps, s => s.Contains("Configure connection", StringComparison.Ordinal));
        }
        foreach (var name in new[] { "Save a GitHub Copilot connection", "Save an MCP tool server", "Manage saved AI and tool connections" })
        {
            var tutorial = Assert.Single(FeatureCatalog.Tutorials, t => t.Name == name);
            Assert.Contains(tutorial.Steps, s => s.Contains("Setup guide", StringComparison.Ordinal) && s.Contains("official", StringComparison.Ordinal));
        }
        Assert.Contains(Assert.Single(help, f => f.Id == "ai.copilot").Steps,
            s => s.Contains("personal account", StringComparison.Ordinal) && s.Contains("Copilot Requests", StringComparison.Ordinal));
        Assert.Contains(Assert.Single(help, f => f.Id == "ai.mcp").Steps,
            s => s.Contains("official", StringComparison.Ordinal) && s.Contains("2025-11-25 Streamable HTTP", StringComparison.Ordinal));
    }

}
