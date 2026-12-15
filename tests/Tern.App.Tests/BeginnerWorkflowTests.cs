using Tern.App.Commands;
using Tern.App.Editing;
using Tern.App.Shell;
using Tern.Domain.Documents;
using Tern.Domain.Text;

namespace Tern.App.Tests;

public sealed class BeginnerWorkflowTests
{
    [Theory]
    [InlineData("C#", "csharp", "C#")]
    [InlineData("cs", "csharp", "C#")]
    [InlineData("PYTHON3", "python", "Python")]
    [InlineData("C++/CLI", "cpp", "C++")]
    [InlineData("Plain text", "text", "Plain text")]
    public void Fence_labels_and_existing_aliases_resolve_to_the_same_source_value(string input, string source, string label)
    {
        Assert.Equal(source, Tern.Markdown.FenceLanguages.SourceLanguage(input));
        Assert.Equal(label, Tern.Markdown.FenceLanguages.DisplayLanguage(input));
        Assert.Contains("```" + source, FormattingService.InsertCodeFence("", 0, 0, "\n", source).Edits.Single().NewText);
    }

    [Fact]
    public void Every_catalog_label_can_target_a_code_block_without_selecting_the_rest_of_the_note()
    {
        foreach (var label in Tern.Markdown.FenceLanguages.Labels)
        {
            var source = "Before\r\n\r\n~~~" + label + "\r\nexample\r\n~~~\r\n\r\nAfter";
            var analysis = Tern.Markdown.MarkdownAnalyzer.Analyze(source, Tern.Markdown.MarkdownProfile.Gfm);
            var block = CodeBlockFormatting.At(source, source.IndexOf("example", StringComparison.Ordinal), analysis);
            Assert.NotNull(block);
            Assert.Equal(label, block.Language);
            Assert.Equal("example", source.Substring(block.Body.Start, block.Body.Length));
        }
    }
    [Theory]
    [InlineData("C#")]
    [InlineData("C++/CLI")]
    [InlineData("JavaScript")]
    [InlineData("Dart")]
    [InlineData("Rust")]
    public void Complete_brace_statements_indent_locally_and_keep_literal_braces(string language)
    {
        const string input = "if (ready) {\nprint(\"}\");\n} else {\nreturn;\n}";
        Assert.Equal("if (ready) {\n  print(\"}\");\n} else {\n  return;\n}", CodeBlockFormatting.Local(language, input, "  ", "\n"));
        Assert.Null(CodeBlockFormatting.Local(language, "if (ready) { print(); }", "  ", "\n"));
        Assert.Null(CodeBlockFormatting.Local(language, "if (ready) {\n/* comment\ncontinued */\n}", "  ", "\n"));
    }
    [Fact]
    public void Formatting_the_reported_php_page_changes_only_the_fenced_body()
    {
        const string page = "<!DOCTYPE html>\n<html>\n<body>\n\n<?php\necho 'My first PHP script!';\n?>\n\n</body>\n</html>";
        const string source = "Before\n\n```php\n" + page + "\n```\n\nAfter";
        var analysis = Tern.Markdown.MarkdownAnalyzer.Analyze(source, Tern.Markdown.MarkdownProfile.Gfm);
        var target = CodeBlockFormatting.At(source, source.IndexOf("echo", StringComparison.Ordinal), analysis)!;
        Assert.Equal(page, source.Substring(target.Body.Start, target.Body.Length));
        var formatted = CodeBlockFormatting.Local(target.Language, page, "  ", "\n");
        Assert.Equal("<!DOCTYPE html>\n<html>\n  <body>\n\n    <?php\n      echo 'My first PHP script!';\n    ?>\n\n  </body>\n</html>", formatted);
        Assert.Equal(formatted, CodeBlockFormatting.Local("php", formatted!, "  ", "\n"));
        Assert.Null(CodeBlockFormatting.Local("php", "<pre>\n  preserve me\n</pre>", "  ", "\n"));
    }

    [Fact]
    public void Json_layout_preserves_raw_strings_duplicate_keys_and_number_spelling()
    {
        const string compact = """{"x":"a\u0020b","x":[1e+02,{}]}""";
        var formatted = CodeBlockFormatting.Local("json", compact, "\t", "\r\n");
        Assert.Equal("{\r\n\t\"x\": \"a\\u0020b\",\r\n\t\"x\": [\r\n\t\t1e+02,\r\n\t\t{}\r\n\t]\r\n}", formatted);
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => CodeBlockFormatting.Local("json", "{oops", "  ", "\n"));
    }
    [Theory]
    [InlineData(CommandIds.Bold, "**one two three**", 6, "**one** two **three**")]
    [InlineData(CommandIds.Italic, "_one two three_", 5, "_one_ two _three_")]
    [InlineData(CommandIds.Strikethrough, "~~one two three~~", 6, "~~one~~ two ~~three~~")]
    public void Toggling_style_inside_a_phrase_preserves_neighbouring_words(string command, string source, int start, string expected)
    {
        var result = FormattingService.Execute(command, source, start, 3, null)!;
        Assert.Equal(expected, result.ApplyTo(source));
        Assert.Equal("two", expected.Substring(result.SelectionStart, result.SelectionLength));
    }

    [Fact]
    public void Extending_a_checklist_preserves_completion_and_indentation()
    {
        const string source = "  - [x] Done\r\n  Next";
        var result = FormattingService.Execute(CommandIds.ToggleTask, source, 0, source.Length, null)!;
        Assert.Equal("  - [x] Done\r\n  - [ ] Next", result.ApplyTo(source));
    }

    [Fact]
    public void Turning_off_bold_inside_a_phrase_places_the_caret_between_styled_runs()
    {
        const string text = "**one two**";
        var result = FormattingService.Execute(CommandIds.Bold, text, 5, 0, null)!;
        var typed = result.ApplyTo(text).Insert(result.SelectionStart, " more");
        Assert.Equal("**one** more **two**", typed);
    }
    [Theory]
    [InlineData(CommandIds.ExportHtml)]
    [InlineData(CommandIds.ExportPdf)]
    [InlineData(CommandIds.Print)]
    public void Output_readiness_distinguishes_opened_files_from_empty_drafts(string id)
    {
        foreach (var text in new[] { "", " \r\n\t" })
        {
            var draft = new DocumentSession(null, text, TextFileFormat.NewFileDefault, null);
            Assert.False(DocumentCommandPolicy.CanExecute(id, new(draft)));
            Assert.Contains("write something", DocumentCommandPolicy.DisabledReason(id, new(draft)));
            var opened = new DocumentSession("opened.md", text, TextFileFormat.NewFileDefault, null);
            Assert.True(DocumentCommandPolicy.CanExecute(id, new(opened)));
        }
        var meaningful = new DocumentSession(null, "A note", TextFileFormat.NewFileDefault, null);
        Assert.True(DocumentCommandPolicy.CanExecute(id, new(meaningful)));
        Assert.False(DocumentCommandPolicy.CanExecute(id, new(meaningful, IsBusy: true)));
    }

    [Fact]
    public async Task Initial_placeholder_is_replaced_but_deliberate_blank_tabs_are_kept()
    {
        using var f = new ShellFixture();
        var initial = f.Shell.NewStartupDocument();
        var deliberate = f.Shell.NewDocument();
        f.Shell.ActiveTab = initial;
        var opened = await f.Shell.OpenFileAsync(await f.WriteAsync("opened.md", "# Opened"));
        Assert.NotNull(opened);
        Assert.DoesNotContain(initial, f.Shell.Tabs);
        Assert.Contains(deliberate, f.Shell.Tabs);
        Assert.Equal(2, f.Shell.Tabs.Count);
        Assert.Equal(0, f.Dialogs.SavePrompts);
    }

    [Fact]
    public async Task Opening_another_file_preserves_the_edited_startup_note()
    {
        using var f = new ShellFixture();
        var initial = f.Shell.NewStartupDocument();
        initial.ApplyEdits([TextEdit.Insert(0, "My work")]);
        var opened = await f.Shell.OpenFileAsync(await f.WriteAsync("opened.md", "New file"));
        Assert.NotNull(opened);
        Assert.Same(opened, f.Shell.ActiveTab);
        Assert.Contains(initial, f.Shell.Tabs);
        Assert.True(initial.IsDirty);
        Assert.Equal("My work", initial.CurrentText);
        Assert.Equal(0, f.Dialogs.SavePrompts);
    }

    [Fact]
    public async Task Failed_open_keeps_the_startup_note_even_after_discard_approval()
    {
        using var f = new ShellFixture();
        var initial = f.Shell.NewStartupDocument();
        initial.ApplyEdits([TextEdit.Insert(0, "Keep me")]);
        f.Dialogs.SaveChoice = SaveChoice.Discard;
        Assert.Null(await f.Shell.OpenFileAsync(Path.Combine(f.Docs, "missing.md")));
        Assert.Same(initial, Assert.Single(f.Shell.Tabs));
        Assert.Equal("Keep me", initial.CurrentText);
        Assert.Contains("Check", Assert.Single(f.Dialogs.Messages));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void Code_block_fences_preserve_selected_text_and_newline(string newline)
    {
        var text = "value ``` quoted";
        var result = FormattingService.Execute(CommandIds.InsertCodeBlock, text, 0, text.Length, null, newline)!;
        var formatted = result.ApplyTo(text);
        Assert.StartsWith("````" + newline, formatted);
        Assert.Equal(text, formatted.Substring(result.SelectionStart, result.SelectionLength));
        Assert.EndsWith("````" + newline + newline, formatted);
    }

    [Theory]
    [InlineData(CommandIds.ToggleBullet)]
    [InlineData(CommandIds.ToggleNumbered)]
    [InlineData(CommandIds.ToggleTask)]
    [InlineData(CommandIds.ToggleQuote)]
    public void Repeated_line_formatting_keeps_all_selected_lines(string id)
    {
        const string text = "first\nsecond";
        var first = FormattingService.Execute(id, text, 0, text.Length, null)!;
        var formatted = first.ApplyTo(text);
        var second = FormattingService.Execute(id, formatted, first.SelectionStart, first.SelectionLength, null)!;
        Assert.Equal(text, second.ApplyTo(formatted));
        var empty = FormattingService.Execute(id, "", 0, 0, null)!;
        Assert.Equal(0, empty.SelectionLength);
        Assert.Equal(empty.ApplyTo("").Length, empty.SelectionStart);
    }

    [Theory]
    [InlineData("some `code` here")]
    [InlineData("`edge`")]
    [InlineData("ordinary")]
    public void Inline_code_uses_safe_delimiters_and_repeated_command_removes_them(string text)
    {
        var first = FormattingService.Execute(CommandIds.InlineCode, text, 0, text.Length, null)!;
        var formatted = first.ApplyTo(text);
        var second = FormattingService.Execute(CommandIds.InlineCode, formatted, first.SelectionStart, first.SelectionLength, null)!;
        Assert.Equal(text, second.ApplyTo(formatted));
        var html = Markdig.Markdown.ToHtml(formatted);
        Assert.Contains("<code>", html);
        Assert.DoesNotContain("<em>", html);
    }

    [Fact]
    public void Paragraph_styles_apply_to_each_selected_paragraph_and_normal_restores_the_text()
    {
        const string text = "first\r\n\r\n  second\r\nthird";
        var heading = FormattingService.Execute(CommandIds.Heading2, text, 1, text.IndexOf("third", StringComparison.Ordinal) - 1, null)!;
        var styled = heading.ApplyTo(text);
        Assert.Equal("## first\r\n\r\n  ## second\r\nthird", styled);
        var normal = FormattingService.Execute(CommandIds.Paragraph, styled, heading.SelectionStart, heading.SelectionLength, null)!;
        Assert.Equal(text, normal.ApplyTo(styled));
    }

    [Fact]
    public void Heading_shift_commands_move_one_level_and_respect_boundaries()
    {
        var first = FormattingService.Execute(CommandIds.HeadingDown, "Title", 0, 0, null)!;
        Assert.Equal("# Title", first.ApplyTo("Title"));
        var second = FormattingService.Execute(CommandIds.HeadingDown, "# Title", 2, 0, null)!;
        Assert.Equal("## Title", second.ApplyTo("# Title"));
        Assert.Equal("# Title", FormattingService.Execute(CommandIds.HeadingUp, "## Title", 3, 0, null)!.ApplyTo("## Title"));
        Assert.Equal("Title", FormattingService.Execute(CommandIds.HeadingUp, "# Title", 2, 0, null)!.ApplyTo("# Title"));
    }
}
