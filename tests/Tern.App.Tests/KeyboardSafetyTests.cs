using Tern.App.Commands;

namespace Tern.App.Tests;

public sealed class KeyboardSafetyTests
{
    [Fact]
    public void No_default_gesture_collides_with_AltGr_or_the_Windows_system_menu()
    {
        var defaults = CommandRegistry.DefaultCommands().Where(c => c.DefaultGesture is not null).ToList();
        foreach (var command in defaults)
        {
            Assert.True(Gesture.TryParse(command.DefaultGesture, out var gesture), command.Id);
            Assert.False(gesture.CollidesWithAltGr, $"{command.Id} default {command.DefaultGesture} is Ctrl+Alt(+Shift)+printable");
        }
        Assert.Equal("F9", CommandRegistry.CreateDefault().GetGesture(CommandIds.AskAI));
        Assert.DoesNotContain(defaults, c => c.DefaultGesture == "Alt+Space");
        Assert.Equal(defaults.Count, defaults.Select(c => Gesture.TryParse(c.DefaultGesture, out var g) ? g : default).Distinct().Count());
    }

    [Theory]
    [InlineData("Ctrl+Alt+S", true)]
    [InlineData("Ctrl+Alt+Shift+H", true)]
    [InlineData("Ctrl+Alt+2", true)]
    [InlineData("Ctrl+Alt+Space", true)]
    [InlineData("Ctrl+Alt+OemComma", true)]
    [InlineData("Ctrl+Alt+F10", false)]
    [InlineData("Ctrl+Alt+Up", false)]
    [InlineData("Ctrl+Alt+Shift+Back", false)]
    [InlineData("Ctrl+Shift+S", false)]
    [InlineData("Alt+S", false)]
    public void Ctrl_Alt_printable_gestures_are_flagged(string text, bool collides)
    {
        Assert.True(Gesture.TryParse(text, out var gesture));
        Assert.Equal(collides, gesture.CollidesWithAltGr);
    }

    [Fact]
    public void Saved_former_defaults_and_custom_bindings_are_kept_when_their_origin_is_unknown()
    {
        var registry = CommandRegistry.CreateDefault();
        var rejected = registry.LoadOverrides(new Dictionary<string, string>
        {
            [CommandIds.SaveAll] = "Ctrl+Alt+S",
            [CommandIds.AskAI] = "Alt+Space",
            [CommandIds.ClearRecent] = "Ctrl+Alt+Shift+H",
            [CommandIds.PasteImage] = "Ctrl+Alt+F9",
        });
        Assert.Equal([CommandIds.AskAI], rejected);
        Assert.Equal("Ctrl+Alt+S", registry.GetGesture(CommandIds.SaveAll));
        Assert.Null(registry.GetGesture(CommandIds.AskAI));
        Assert.Equal("Alt+Space", registry.Overrides[CommandIds.AskAI]);
        Assert.Contains("Windows", registry.QuarantinedBindings[CommandIds.AskAI]);
        Assert.Equal("Ctrl+Alt+Shift+H", registry.GetGesture(CommandIds.ClearRecent));
        Assert.Equal("Ctrl+Alt+F9", registry.GetGesture(CommandIds.PasteImage));
        Assert.Equal(4, registry.UnknownProvenanceIds.Count);
    }

    [Fact]
    public void A_new_default_never_displaces_a_gesture_the_user_already_assigned()
    {
        var registry = CommandRegistry.CreateDefault();
        registry.LoadOverrides(new Dictionary<string, string> { [CommandIds.Bold] = "Ctrl+Shift+E" });
        Assert.Equal("Ctrl+Shift+E", registry.GetGesture(CommandIds.Bold));
        Assert.Null(registry.GetGesture(CommandIds.ExportAs));
    }

    [Fact]
    public void A_deliberately_cleared_binding_stays_cleared()
    {
        var registry = CommandRegistry.CreateDefault();
        registry.LoadOverrides(new Dictionary<string, string> { [CommandIds.SaveAll] = string.Empty });
        Assert.Null(registry.GetGesture(CommandIds.SaveAll));
    }

    [Theory]
    [InlineData("A")]
    [InlineData("F")]
    [InlineData("Shift+A")]
    [InlineData("Space")]
    [InlineData("NumPad1")]
    [InlineData("Enter")]
    [InlineData("Shift+Tab")]
    [InlineData("Left")]
    [InlineData("F6")]
    [InlineData("Shift+F10")]
    [InlineData("Alt+Space")]
    [InlineData("Alt+Tab")]
    [InlineData("Alt+F4")]
    [InlineData("Ctrl+Escape")]
    [InlineData("Ctrl+Shift+Escape")]
    [InlineData("Ctrl+Alt+Delete")]
    [InlineData("Win+D")]
    public void Unsafe_global_shortcuts_are_rejected_without_changing_the_previous_binding(string text)
    {
        var registry = CommandRegistry.CreateDefault();
        var result = registry.SetBinding(CommandIds.Bold, text);
        Assert.Equal(BindingProblem.Unsafe, result.Problem);
        Assert.False(string.IsNullOrWhiteSpace(result.Detail));
        Assert.Equal("Ctrl+B", registry.GetGesture(CommandIds.Bold));
        Assert.Equal(BindingProblem.Unsafe, registry.ForceBinding(CommandIds.Bold, text).Problem);
        Assert.Equal("Ctrl+B", registry.GetGesture(CommandIds.Bold));
    }

    [Theory]
    [InlineData("Ctrl+OemMadeUp")]
    [InlineData("Ctrl+Oem999")]
    public void Unknown_Oem_key_names_are_invalid(string text)
    {
        Assert.False(Gesture.TryParse(text, out _));
        Assert.Equal(BindingProblem.Invalid, CommandRegistry.CreateDefault().SetBinding(CommandIds.Bold, text).Problem);
    }

    [Theory]
    [InlineData("Oem1", "OemSemicolon")]
    [InlineData("Oem2", "OemQuestion")]
    [InlineData("Oem3", "OemTilde")]
    [InlineData("Oem4", "OemOpenBrackets")]
    [InlineData("Oem5", "OemPipe")]
    [InlineData("Oem6", "OemCloseBrackets")]
    [InlineData("Oem7", "OemQuotes")]
    [InlineData("Oem102", "OemBackslash")]
    [InlineData("Return", "Enter")]
    [InlineData("Prior", "PageUp")]
    [InlineData("Next", "PageDown")]
    public void Equivalent_key_names_cannot_create_duplicate_assignments(string alias, string canonical)
    {
        var registry = CommandRegistry.CreateDefault();
        Assert.True(registry.SetBinding(CommandIds.Bold, "Ctrl+Alt+" + alias).Succeeded);
        Assert.Equal("Ctrl+Alt+" + canonical, registry.GetGesture(CommandIds.Bold));
        var conflict = registry.SetBinding(CommandIds.Italic, "Ctrl+Alt+" + canonical);
        Assert.Equal(BindingProblem.Conflict, conflict.Problem);
        Assert.Equal(CommandIds.Bold, conflict.ConflictingCommandId);

        var restored = CommandRegistry.CreateDefault();
        Assert.Single(restored.LoadOverrides(new Dictionary<string, string>
        {
            [CommandIds.Bold] = "Ctrl+Alt+" + alias,
            [CommandIds.Italic] = "Ctrl+Alt+" + canonical,
        }));
        Assert.Null(restored.GetGesture(CommandIds.Italic));
        Assert.Equal("Ctrl+Alt+" + canonical, restored.Overrides[CommandIds.Italic]);
    }

    [Fact]
    public void Advanced_function_keys_and_explicit_unbinding_survive_reload()
    {
        var original = CommandRegistry.CreateDefault();
        Assert.True(original.SetBinding(CommandIds.Bold, "Ctrl+Shift+F9").Succeeded);
        original.ClearBinding(CommandIds.Save);
        var restored = CommandRegistry.CreateDefault();
        Assert.Empty(restored.LoadOverrides(original.Overrides, original.ExplicitOverrideIds));
        Assert.Equal("Ctrl+Shift+F9", restored.GetGesture(CommandIds.Bold));
        Assert.Null(restored.GetGesture(CommandIds.Save));
        Assert.Contains(CommandIds.Bold, restored.ExplicitOverrideIds);
        Assert.Contains(CommandIds.Save, restored.ExplicitOverrideIds);
        Assert.Empty(restored.UnknownProvenanceIds);
    }

    [Fact]
    public void Conflicting_or_unsafe_saved_values_are_kept_inactive_until_explicitly_resolved()
    {
        var registry = CommandRegistry.CreateDefault();
        var values = new Dictionary<string, string>
        {
            [CommandIds.Bold] = "A",
            [CommandIds.Save] = "Ctrl+O",
            [CommandIds.OpenFile] = "Ctrl+O",
            ["future.command"] = "Ctrl+F9",
        };
        Assert.Equal(3, registry.LoadOverrides(values).Count);
        Assert.Null(registry.GetGesture(CommandIds.Bold));
        Assert.Null(registry.GetGesture(CommandIds.Save));
        Assert.Equal("Ctrl+O", registry.GetGesture(CommandIds.OpenFile));
        Assert.Equal(values.OrderBy(pair => pair.Key), registry.Overrides.OrderBy(pair => pair.Key));
        Assert.True(registry.ForceBinding(CommandIds.Save, "Ctrl+O").Succeeded);
        Assert.Equal("Ctrl+O", registry.GetGesture(CommandIds.Save));
        Assert.Null(registry.GetGesture(CommandIds.OpenFile));
        var restored = CommandRegistry.CreateDefault();
        restored.LoadOverrides(registry.Overrides, registry.ExplicitOverrideIds);
        Assert.Equal("Ctrl+O", restored.GetGesture(CommandIds.Save));
        Assert.Null(restored.GetGesture(CommandIds.OpenFile));
        Assert.Equal("A", restored.Overrides[CommandIds.Bold]);
        Assert.Equal("Ctrl+F9", restored.Overrides["future.command"]);
    }
    [Theory]
    [InlineData("   ")]
    [InlineData("+")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Shift")]
    [InlineData("Ctrl+B+C")]
    [InlineData("F13")]
    [InlineData("Ctrl+F24")]
    [InlineData("Ctrl+\0")]
    [InlineData("Ctrl+Alt+Shift+Meta+Win+Q+Q")]
    [InlineData("Shift+Space")]
    [InlineData("Shift+Enter")]
    [InlineData("Shift+Down")]
    [InlineData("Shift+Home")]
    [InlineData("Win+Ctrl+Left")]
    public void Malformed_or_unsafe_persisted_values_are_quarantined_with_a_reason_and_survive_unrelated_saves(string text)
    {
        var registry = CommandRegistry.CreateDefault();
        var values = new Dictionary<string, string> { [CommandIds.Bold] = text, [CommandIds.Italic] = "Ctrl+Alt+F9" };
        Assert.Equal([CommandIds.Bold], registry.LoadOverrides(values));
        Assert.Equal("Ctrl+Alt+F9", registry.GetGesture(CommandIds.Italic));
        Assert.Null(registry.GetGesture(CommandIds.Bold));
        Assert.False(string.IsNullOrWhiteSpace(registry.QuarantinedBindings[CommandIds.Bold]));
        Assert.Equal(text, registry.Overrides[CommandIds.Bold]);
    }
}
