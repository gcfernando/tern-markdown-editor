using Tern.App.Commands;

namespace Tern.App.Tests;

public sealed class CompleteShortcutTests
{
    [Fact]
    public void Ai_help_and_lessons_follow_the_effective_writing_shortcut()
    {
        var registry = CommandRegistry.CreateDefault();
        Assert.True(registry.SetBinding(CommandIds.AskAI, "Ctrl+Alt+F10").Succeeded);
        var workflow = Tern.App.Help.FeatureCatalog.Search(registry, null).Single(f => f.Id == "ai.workflow");
        Assert.Contains(workflow.Steps, step => step.Contains("Ctrl+Alt+F10", StringComparison.Ordinal));
        Assert.DoesNotContain(workflow.Steps, step => step.Contains("F9", StringComparison.Ordinal));
        var lesson = Tern.App.Help.BeginnerLessons.For(registry).Single(l => l.Id == "ai");
        Assert.Contains(lesson.Steps, step => step.Action.Contains("Ctrl+Alt+F10", StringComparison.Ordinal));
        var tutorial = Tern.App.Help.FeatureCatalog.TutorialsFor(registry).Single(t => t.Name == "Rewrite or summarize selected text with AI");
        Assert.Contains("Ctrl+Alt+F10", tutorial.Steps[0], StringComparison.Ordinal);
        registry.ClearBinding(CommandIds.AskAI);
        var unbound = Tern.App.Help.FeatureCatalog.Search(registry, null).Single(f => f.Id == "ai.workflow");
        Assert.DoesNotContain(unbound.Steps,
            step => step.Contains("F9", StringComparison.Ordinal));
        Assert.Contains(unbound.Steps, step => step.Contains("No keyboard shortcut is assigned", StringComparison.Ordinal));
        Assert.DoesNotContain(unbound.Steps, step => step.Contains("Press Edit →", StringComparison.Ordinal));
        lesson = Tern.App.Help.BeginnerLessons.For(registry).Single(l => l.Id == "ai");
        Assert.Contains(lesson.Steps, step => step.Action.Contains("No keyboard shortcut is assigned", StringComparison.Ordinal));
        Assert.DoesNotContain(lesson.Steps, step => step.Action.Contains("press Edit →", StringComparison.OrdinalIgnoreCase));
        tutorial = Tern.App.Help.FeatureCatalog.TutorialsFor(registry).Single(t => t.Name == "Rewrite or summarize selected text with AI");
        Assert.Contains("No keyboard shortcut is assigned", tutorial.Steps[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Practice_lesson_uses_the_effective_paste_shortcut_or_menu()
    {
        var registry = CommandRegistry.CreateDefault();
        Assert.True(registry.SetBinding(CommandIds.Paste, "Ctrl+Alt+F9").Succeeded);
        var lesson = Tern.App.Help.BeginnerLessons.For(registry).Single(item => item.Id == "practice");
        Assert.Contains("Ctrl+Alt+F9", lesson.Steps[1].Action, StringComparison.Ordinal);
        Assert.DoesNotContain("Ctrl+V", lesson.Steps[1].Action, StringComparison.Ordinal);

        registry.ClearBinding(CommandIds.Paste);
        lesson = Tern.App.Help.BeginnerLessons.For(registry).Single(item => item.Id == "practice");
        Assert.Contains("Edit → Paste", lesson.Steps[1].Action, StringComparison.Ordinal);
        Assert.Contains("No keyboard shortcut is assigned", lesson.Steps[1].Action, StringComparison.Ordinal);
    }

    [Fact]
    public void Swapped_and_moved_bindings_survive_reload()
    {
        var original = CommandRegistry.CreateDefault();
        original.ForceBinding(CommandIds.Save, "Ctrl+O");
        original.ForceBinding(CommandIds.OpenFile, "Ctrl+S");
        original.ForceBinding(CommandIds.Bold, "Ctrl+Z");
        var reloaded = CommandRegistry.CreateDefault();
        Assert.Empty(reloaded.LoadOverrides(original.Overrides));
        Assert.Equal("Ctrl+O", reloaded.GetGesture(CommandIds.Save));
        Assert.Equal("Ctrl+S", reloaded.GetGesture(CommandIds.OpenFile));
        Assert.Equal("Ctrl+Z", reloaded.GetGesture(CommandIds.Bold));
        Assert.Null(reloaded.GetGesture(CommandIds.Undo));
    }

    [Fact]
    public void Reset_reports_conflicts_without_creating_duplicate_bindings()
    {
        var registry = CommandRegistry.CreateDefault();
        registry.ForceBinding(CommandIds.Save, "Ctrl+N");
        var result = registry.ResetBinding(CommandIds.NewFile);
        Assert.Equal(BindingProblem.Conflict, result.Problem);
        Assert.Equal(CommandIds.Save, result.ConflictingCommandId);
        Assert.Null(registry.GetGesture(CommandIds.NewFile));
        Assert.Equal(CommandIds.Save, registry.FindCommandFor(new Gesture(true, false, false, false, "N")));
        registry.ForceBinding(CommandIds.NewFile, "Ctrl+N");
        Assert.True(registry.ResetBinding(CommandIds.NewFile).Succeeded);
        Assert.Null(registry.GetGesture(CommandIds.Save));
    }

    [Fact]
    public void Duplicate_saved_bindings_are_rejected_without_duplicate_fallbacks()
    {
        var registry = CommandRegistry.CreateDefault();
        Assert.Single(registry.LoadOverrides(new Dictionary<string, string>
        {
            [CommandIds.Save] = "Ctrl+O", [CommandIds.OpenFile] = "Ctrl+O",
        }));
        var effective = registry.Commands.Select(c => registry.GetGesture(c.Id)).Where(g => g is not null).ToList();
        Assert.Equal(effective.Count, effective.Distinct().Count());
    }

    [Fact]
    public void Assigned_defaults_are_practical_unique_and_unbound_commands_remain_discoverable()
    {
        var registry = CommandRegistry.CreateDefault();
        var gestures = new HashSet<Gesture>();
        var palette = Tern.App.Palette.CommandPaletteModel.Filter(registry, null);
        foreach (var command in registry.Commands)
        {
            Assert.Contains(palette, item => item.CommandId == command.Id);
            if (command.DefaultGesture is null)
            {
                Assert.Null(registry.GetGesture(command.Id));
                continue;
            }
            Assert.True(Gesture.TryParse(command.DefaultGesture, out var gesture), command.Title);
            Assert.True(gestures.Add(gesture), $"Duplicate shortcut for {command.Title}");
            Assert.False(gesture.Meta, command.Id);
            Assert.False(gesture.Ctrl && gesture.Alt, command.Id);
            var function = gesture.Key.Length > 1 && gesture.Key[0] == 'F' && int.TryParse(gesture.Key[1..], out var number) ? number : 0;
            Assert.True(function < 13, command.Id);
            Assert.False(function > 0 && gesture.Ctrl && gesture.Shift, command.Id);
            Assert.True((gesture.Ctrl ? 1 : 0) + (gesture.Alt ? 1 : 0) + (gesture.Shift ? 1 : 0) < 3, command.Id);
            Assert.Equal(command.Id, registry.FindCommandFor(gesture));
        }
        Assert.Equal("Alt+Shift+S", registry.GetGesture(CommandIds.SaveAll));
        Assert.Equal("Ctrl+S", registry.GetGesture(CommandIds.Save));
        Assert.Equal("Ctrl+Shift+P", registry.GetGesture(CommandIds.CommandPalette));
        Assert.Equal("F1", registry.GetGesture(CommandIds.Help));
    }

    [Fact]
    public void Existing_custom_shortcut_wins_over_a_new_default_and_explicit_unbinding_is_kept()
    {
        var registry = CommandRegistry.CreateDefault();
        Assert.Empty(registry.LoadOverrides(new Dictionary<string, string>
        {
            [CommandIds.Save] = "Ctrl+Shift+E", [CommandIds.ViewSource] = "",
        }));
        Assert.Equal("Ctrl+Shift+E", registry.GetGesture(CommandIds.Save));
        Assert.Null(registry.GetGesture(CommandIds.ExportAs));
        Assert.Null(registry.GetGesture(CommandIds.ViewSource));
        Assert.True(Gesture.TryParse("Ctrl+Shift+E", out var gesture));
        Assert.Equal(CommandIds.Save, registry.FindCommandFor(gesture));
    }

    [Fact]
    public void Merging_legacy_export_commands_keeps_the_other_saved_choice_and_does_not_restore_it_after_reset()
    {
        var registry = CommandRegistry.CreateDefault();
        Assert.Equal([CommandIds.ExportHtml], registry.LoadOverrides(new Dictionary<string, string>
        {
            [CommandIds.ExportPdf] = "Ctrl+Alt+F9",
            [CommandIds.ExportHtml] = "Ctrl+Alt+F11",
        }));
        Assert.Equal("Ctrl+Alt+F9", registry.GetGesture(CommandIds.ExportAs));
        Assert.Equal("Ctrl+Alt+F11", registry.Overrides[CommandIds.ExportHtml]);
        Assert.True(registry.ResetBinding(CommandIds.ExportAs).Succeeded);
        var restored = CommandRegistry.CreateDefault();
        restored.LoadOverrides(registry.Overrides, registry.ExplicitOverrideIds);
        Assert.Equal("Ctrl+Shift+E", restored.GetGesture(CommandIds.ExportAs));
        Assert.Equal("Ctrl+Alt+F11", restored.Overrides[CommandIds.ExportHtml]);
        Assert.True(restored.RemoveUnavailableBinding(CommandIds.ExportHtml));
        Assert.DoesNotContain(CommandIds.ExportHtml, restored.Overrides.Keys);
    }
}
