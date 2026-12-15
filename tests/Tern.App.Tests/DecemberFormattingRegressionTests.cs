using Tern.App.Commands;
using Tern.App.Editing;
using Tern.Markdown;

namespace Tern.App.Tests;

public sealed class DecemberFormattingRegressionTests
{
    [Fact]
    public void Formatting_a_table_keeps_extra_user_text_and_escaped_pipes()
    {
        const string input = "intro\r\n\r\n|X|Y|\r\n|---|---|\r\n|left\\|right|content|extra text|\r\n\r\nend";
        var analysis = MarkdownAnalyzer.Analyze(input, MarkdownProfile.Gfm);
        var caret = input.IndexOf("content", StringComparison.Ordinal) + 2;
        var result = TableEditingService.Execute(CommandIds.TableFormat, input, caret, analysis, "\r\n");
        Assert.NotNull(result);
        var formatted = result.ApplyTo(input);
        Assert.Contains("left\\|right", formatted, StringComparison.Ordinal);
        Assert.Contains("| extra text |", formatted, StringComparison.Ordinal);
        Assert.EndsWith("\r\n\r\nend", formatted, StringComparison.Ordinal);
        Assert.Equal("ntent", formatted.Substring(result.SelectionStart, 5));
        Assert.Empty(TableEditingService.Execute(CommandIds.TableFormat, formatted, result.SelectionStart,
            MarkdownAnalyzer.Analyze(formatted, MarkdownProfile.Gfm), "\r\n")!.Edits);
    }

    [Fact]
    public void A_language_fence_uses_a_longer_delimiter_when_selected_text_contains_backticks()
    {
        const string body = "const char* value = \"```FOO\";";
        var edit = FormattingService.InsertCodeFence(body, 0, body.Length, "\r\n", "c");
        Assert.StartsWith("````c\r\n" + body + "\r\n````", edit.ApplyTo(body), StringComparison.Ordinal);
        Assert.Equal(body, edit.ApplyTo(body).Substring(edit.SelectionStart, edit.SelectionLength));
    }

    [Fact]
    public void An_indented_code_fence_preserves_its_markdown_indentation()
    {
        const string input = "  ```json\n  {\"item\":4}\n  ```\n\nText";
        var target = CodeBlockFormatting.At(input, input.IndexOf("item", StringComparison.Ordinal),
            MarkdownAnalyzer.Analyze(input, MarkdownProfile.Gfm));
        Assert.NotNull(target);
        var body = input[target.Body.Start..target.Body.End];
        var formatted = CodeBlockFormatting.Local(target.Language, target.Unindent(body, "\n"), "  ", "\n");
        Assert.NotNull(formatted);
        Assert.Equal("  {\n    \"item\": 4\n  }", target.Reindent(formatted, "\n"));
    }
}
