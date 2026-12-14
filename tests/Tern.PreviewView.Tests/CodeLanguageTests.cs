using Avalonia.Headless.XUnit;
using Avalonia;
using Avalonia.Media;
using Avalonia.Controls.Documents;
using Avalonia.Input.Platform;

namespace Tern.PreviewView.Tests;

public sealed class CodeLanguageTests
{
    [Theory]
    [InlineData("  echo 'a b';", true)]
    [InlineData("echo 'ab';", false)]
    [InlineData("echo 'a  b';", false)]
    [InlineData("echo 'a c';", false)]
    public void Reviewed_formatting_preserves_literal_contents(string candidate, bool accepted) =>
        Assert.Equal(accepted, CodeSyntaxHighlighter.PreservesCode("echo 'a b';", candidate, "php"));
    [Theory]
    [InlineData("zig", "allowzero", "Keyword")]
    [InlineData("zig", "comptime_int", "Type")]
    [InlineData("ruby", "ensure", "Keyword")]
    [InlineData("ada", "overriding", "Keyword")]
    public void Dialect_vocabulary_has_matching_editor_and_preview_colours(string language, string word, string expected)
    {
        var kind = Enum.Parse<CodeTokenKind>(expected);
        Assert.Equal(kind, Assert.Single(CodeSyntaxHighlighter.Tokenize(word, language)).Kind);
        Assert.Equal(kind, Assert.Single(CodeSyntaxHighlighter.TokenizeLine(word, language, default, out _)).Kind);
    }
    [Theory]
    [InlineData("A#|A+|ABAP|ABC|ActionScript|Ada|Agda|ALGOL|Alice|Apex|APL|AppleScript|Arc|Arduino|AspectJ|Assembly|AutoHotkey|AutoIt|AWK|B|Ballerina|Bash|BASIC|Batch|BCPL|BeanShell|Boo|Bourne Shell|Brainfuck|C|C#|C++|C++/CLI|C Shell|Carbon|Ceylon|Chapel|ChucK|Clarion|Clean|CLIPS|Clojure|CMake|COBOL|CoffeeScript|ColdFusion Markup Language (CFML)|Common Lisp|Crystal|CUDA C++|Curry")]
    [InlineData("D|Dart|Delphi|Dhall|Dylan|Eiffel|Elixir|Elm|Emacs Lisp|Erlang|Euphoria|F#|Factor|Fantom|Fish|Forth|Fortran|FoxPro|FreeBASIC|GDScript|Genie|Gleam|GLSL|Go|Golo|Gosu|Groovy|Hack|Harbour|Haskell|Haxe|HCL|HLSL|HolyC|Hy|Icon|IDL|Idris|Inform|Io|J|J#|Janet|Java|JavaScript|JScript|Julia|Jython|K|KornShell|Kotlin|LabVIEW|Ladder Logic|Lasso|Lean|Lisp|LiveCode|LiveScript|Logo|Lua|Luau")]
    [InlineData("M|M4|Maple|Mathematica|MATLAB|MaxScript|Mercury|ML|Modula-2|Modula-3|Mojo|MQL4|MQL5|MUMPS|Nemerle|Nim|Nix|NSIS|Nu|Nushell|Oberon|Object Pascal|Objective-C|Objective-C++|OCaml|Octave|Odin|OpenCL C|OpenEdge ABL|OpenSCAD|Oz|Pascal|Perl|PHP|Pike|PL/I|PL/pgSQL|PL/SQL|Pony|PostScript|PowerBuilder|PowerShell|Processing|Prolog|PureBasic|PureScript|Python|Q|Q#|QBasic|QML|R|Racket|Raku|ReasonML|Rebol|Red|ReScript|Rexx|Ring|RPG|Ruby|Rust")]
    [InlineData("S|S-Lang|SAS|Scala|Scheme|Scilab|Scratch|sed|Simula|Smalltalk|Solidity|SPARK|SQL|Squirrel|Standard ML|Stata|Structured Text|SuperCollider|Swift|SystemVerilog|Tcl|tcsh|T-SQL|Turing|TypeScript|V|Vala|VBA|VBScript|Verilog|VHDL|Visual Basic|Visual Basic .NET|Visual FoxPro|Vyper|WebAssembly|WGSL|Wolfram Language|X++|XBase|Xojo|XQuery|XSLT|Xtend|Yorick|Zig|Zsh")]
    [InlineData("JSON|JSON5|JSONC|JSONL|JSON-LD|NDJSON|YAML / YML|XML|BSON|CSV|TSV|TOML|MessagePack|Protocol Buffers (Protobuf)|Apache Avro|Apache Thrift|CBOR|EDN|Ion|HJSON|JSONnet")]
    [InlineData("HTML|XHTML|XML|SGML|Markdown|MDX|AsciiDoc|reStructuredText|LaTeX|TeX|MathML|SVG|XAML|WML|KML|GML|RSS|Atom|RDF|DocBook|DITA|CSS|SCSS|Sass|Less|Stylus|PostCSS")]
    [InlineData("INI|ENV|Properties|HCL|HOCON|CUE|Dhall|Nix|INF|Kconfig|plist|EditorConfig|Dockerfile|Makefile|CMake|Bicep|Puppet DSL|Starlark")]
    [InlineData("SQL|GraphQL|SPARQL|XPath|XQuery|XSLT|JSONPath|JMESPath|jq|Cypher|Gremlin|KQL|PromQL|LogQL|DAX|MDX-query|OData|Flux|SOQL|SOSL")]
    [InlineData("JSON Schema|XML Schema (XSD)|DTD|RELAX NG|Schematron|OpenAPI|AsyncAPI|RAML|WSDL|IDL|WebIDL|ASN.1|CDDL|GraphQL SDL|Smithy|TypeSpec")]
    [InlineData("Jinja2|Handlebars|Mustache|Razor|Liquid|Twig|EJS|Pug|Haml|FreeMarker|Velocity|Thymeleaf|Blade|ERB|Go Templates|Tera|Smarty")]
    [InlineData("UML|SysML|BPMN|DMN|Mermaid|PlantUML|Graphviz DOT|D2|C4-PlantUML|ArchiMate|Modelica|YANG")]
    [InlineData("Regex|BNF|EBNF|ABNF|ANTLR|Gherkin|Rego|CEL|JEXL|SpEL|OGNL|VTL|GLSL|HLSL|WGSL|Verilog|SystemVerilog|VHDL|G-code|OpenSCAD|PostScript|WebAssembly Text (WAT)")]
    public void Requested_labels_resolve_in_source_and_renderers(string labels)
    {
        const string example = "<item id=\"1\"> { # 32 + }";
        foreach (var label in labels.Split('|'))
        {
            Assert.True(CodeSyntaxHighlighter.IsKnownLanguage(label), label);
            var whole = CodeSyntaxHighlighter.Tokenize(example, label);
            Assert.Contains(whole, token => token.Kind != CodeTokenKind.Plain);
            var line = CodeSyntaxHighlighter.TokenizeLine(example, label, default, out _);
            Assert.Equal(example, string.Concat(line.Select(token => example.Substring(token.Start, token.Length))));
        }
    }

    [Fact]
    public void Php_document_colours_host_tags_and_embedded_php_across_lines()
    {
        const string source = "<!DOCTYPE html>\n<html>\n<body>\n\n<?php\necho 'My first PHP script! ?>';\n?>\n\n</body>\n</html>";
        var all = CodeSyntaxHighlighter.Tokenize(source, "php");
        Assert.Equal(source, string.Concat(all.Select(t => source.Substring(t.Start, t.Length))));
        var state = default(CodeLexicalState);
        var offset = 0;
        foreach (var row in source.Split('\n'))
        {
            var local = CodeSyntaxHighlighter.TokenizeLine(row, "php", state, out state);
            for (var i = 0; i < row.Length; i++)
                Assert.Equal(all.Single(t => t.Start <= offset + i && offset + i < t.Start + t.Length).Kind,
                    local.Single(t => t.Start <= i && i < t.Start + t.Length).Kind);
            offset += row.Length + 1;
        }
        Assert.Contains(all, t => t.Kind == CodeTokenKind.Type && source.Substring(t.Start, t.Length) == "body");
        Assert.Contains(all, t => t.Kind == CodeTokenKind.Keyword && source.Substring(t.Start, t.Length) == "echo");
        Assert.Contains(all, t => t.Kind == CodeTokenKind.String && source.Substring(t.Start, t.Length) == "'My first PHP script! ?>'");
    }
    [Theory]
    [InlineData("csharp", "SELECT function Return", false)]
    [InlineData("javascript", "namespace sealed Class", false)]
    [InlineData("c", "var namespace function", false)]
    [InlineData("json", "public return # comment", false)]
    [InlineData("toml", "class return", false)]
    [InlineData("kql", "project extend summarize", true)]
    [InlineData("sql", "SELECT from WHERE", true)]
    public void Declared_language_uses_its_own_keyword_and_case_rules(string language, string source, bool keywords)
    {
        var tokens = CodeSyntaxHighlighter.Tokenize(source, language);
        Assert.Equal(source, string.Concat(tokens.Select(token => source.Substring(token.Start, token.Length))));
        if (keywords) Assert.Contains(tokens, token => token.Kind == CodeTokenKind.Keyword);
        else Assert.DoesNotContain(tokens, token => token.Kind == CodeTokenKind.Keyword);
    }

    public static IEnumerable<object[]> SupportedAliases()
    {
        foreach (var group in new[]
        {
            ("html,xhtml,xml,svg", "<node key=\"value\" />", "node", CodeTokenKind.Type),
            ("python,py,python3", "def sample(): return True", "def", CodeTokenKind.Keyword),
            ("sql,tsql,postgresql,mysql", "SELECT 'value';", "SELECT", CodeTokenKind.Keyword),
            ("bash,sh,shell,zsh", "if true; then echo 'value'; fi", "if", CodeTokenKind.Keyword),
            ("powershell,ps1,pwsh", "IF ($true) { \"value\" }", "IF", CodeTokenKind.Keyword),
            ("dockerfile", "FROM base", "FROM", CodeTokenKind.Keyword),
            ("csharp,cs,c#", "var x = 35;", "var", CodeTokenKind.Keyword),
            ("javascript,js", "const x = 35;", "const", CodeTokenKind.Keyword),
            ("typescript,ts", "interface Example { value: string; }", "interface", CodeTokenKind.Keyword),
            ("java", "public class Example {}", "public", CodeTokenKind.Keyword),
            ("c", "int x = 35;", "int", CodeTokenKind.Keyword),
            ("cpp,c++", "namespace example { int x = 35; }", "namespace", CodeTokenKind.Keyword),
            ("php", "function example() { return 35; }", "function", CodeTokenKind.Keyword),
            ("go,golang", "func example() { return }", "func", CodeTokenKind.Keyword),
            ("rust,rs", "fn example() { let x = 35; }", "fn", CodeTokenKind.Keyword),
            ("kotlin,kt,kts", "fun example() = \"value\"", "fun", CodeTokenKind.Keyword),
            ("swift", "func example() { return }", "func", CodeTokenKind.Keyword),
            ("css", ".example { color: red; }", "color", CodeTokenKind.Keyword),
            ("json,jsonc", "{\"value\": true}", "true", CodeTokenKind.Constant),
            ("yaml,yml", "value: true # note", "true", CodeTokenKind.Constant),
            ("toml", "value = true # note", "true", CodeTokenKind.Constant),
            ("ini", "value=\"example\"", "\"example\"", CodeTokenKind.String),
            ("kusto,kql", "T | project value", "project", CodeTokenKind.Keyword),
        })
            foreach (var alias in group.Item1.Split(',')) yield return [alias, group.Item2, group.Item3, group.Item4.ToString()];
    }

    [Theory]
    [MemberData(nameof(SupportedAliases))]
    public void Every_supported_alias_classifies_its_own_example_and_preserves_utf16_offsets(string alias, string source, string word, string expectedKind)
    {
        var kind = Enum.Parse<CodeTokenKind>(expectedKind);
        Assert.True(CodeSyntaxHighlighter.IsKnownLanguage(alias.ToUpperInvariant() + "\t title=example"));
        var tokens = CodeSyntaxHighlighter.Tokenize(source, alias);
        Assert.Equal(source, string.Concat(tokens.Select(token => source.Substring(token.Start, token.Length))));
        Assert.Contains(tokens, token => token.Kind == kind && source.Substring(token.Start, token.Length) == word);
        Assert.All(tokens, token => Assert.InRange(token.Start + token.Length, 1, source.Length));
    }

    [Theory]
    [InlineData("json", "# no\n// no\n/* no */", false)]
    [InlineData("jsonc", "// yes\n/* yes */", true)]
    [InlineData("toml", "# yes\nvalue = true", true)]
    [InlineData("ini", "url=http://example.test/path#fragment", false)]
    [InlineData("yaml", "path: 'C:\\' # note", true)]
    [InlineData("powershell", "\"say `\"hello`\" # still a string\"", false)]
    public void Comment_and_escape_rules_follow_the_declared_profile(string language, string source, bool comments)
    {
        var tokens = CodeSyntaxHighlighter.Tokenize(source, language);
        Assert.Equal(source, string.Concat(tokens.Select(token => source.Substring(token.Start, token.Length))));
        Assert.Equal(comments, tokens.Any(token => token.Kind == CodeTokenKind.Comment));
        if (language == "yaml") Assert.Contains(tokens, token => token.Kind == CodeTokenKind.Comment && source.Substring(token.Start, token.Length) == "# note");
    }

    [Theory]
    [InlineData("csharp", "nil", false)]
    [InlineData("go", "null", false)]
    [InlineData("rust", "null", false)]
    [InlineData("swift", "null", false)]
    [InlineData("sql", "NULL", true)]
    [InlineData("toml", "true", true)]
    public void Literal_names_stay_within_the_declared_profile(string language, string source, bool literal)
    {
        Assert.Equal(literal, CodeSyntaxHighlighter.Tokenize(source, language).Any(token => token.Kind == CodeTokenKind.Constant));
    }

    [Theory]
    [InlineData("csharp", "var text = @\"first", "second\"; return text;")]
    [InlineData("python", "text = '''first", "second'''; return text")]
    [InlineData("javascript", "const text = `first", "second`; return text;")]
    [InlineData("sql", "SELECT 'first", "second'; SELECT 1;")]
    [InlineData("bash", "text='first", "second'; return")]
    [InlineData("powershell", "$text=\"first", "second\"; RETURN $text")]
    [InlineData("php", "$text=\"first", "second\"; return $text;")]
    [InlineData("yaml", "text: \"first", "second\" # comment")]
    public void Incremental_lines_continue_multiline_literals_and_resume_after_the_close(string language, string first, string second)
    {
        CodeSyntaxHighlighter.TokenizeLine(first, language, default, out var continuation);
        Assert.NotNull(continuation.End);
        var tokens = CodeSyntaxHighlighter.TokenizeLine(second, language, continuation, out var after);
        Assert.Equal(second, string.Concat(tokens.Select(token => second.Substring(token.Start, token.Length))));
        Assert.Equal(CodeTokenKind.String, tokens[0].Kind);
        Assert.Null(after.End);
        var whole = first + "\n" + second;
        var full = CodeSyntaxHighlighter.Tokenize(whole, language);
        Assert.Contains(full, token => token.Kind == CodeTokenKind.String && whole.Substring(token.Start, token.Length).Contains("first\nsecond", StringComparison.Ordinal));
    }

    [Fact]
    public void Markup_line_state_preserves_comments_attributes_and_embedded_script_without_execution()
    {
        var state = default(CodeLexicalState);
        var lines = new[] { "<!-- comment", "still comment -->", "<script", "type=\"text/javascript\">const text = `first", "second`; // comment", "</script>" };
        var kinds = new List<CodeTokenKind>();
        foreach (var line in lines)
        {
            var tokens = CodeSyntaxHighlighter.TokenizeLine(line, "html", state, out state);
            Assert.Equal(line, string.Concat(tokens.Select(token => line.Substring(token.Start, token.Length))));
            kinds.AddRange(tokens.Select(token => token.Kind));
        }
        Assert.Null(state.Embedded); Assert.Null(state.End); Assert.False(state.InTag);
        Assert.Contains(CodeTokenKind.Comment, kinds); Assert.Contains(CodeTokenKind.Keyword, kinds); Assert.Contains(CodeTokenKind.String, kinds);
    }

    [AvaloniaFact]
    public async Task Tab_stops_are_display_only_copy_is_exact_and_find_maps_repeated_text_after_tabs()
    {
        const string source = "```csharp\r\nvar\tx = 35; // 😀\r\nx\t= x;\r\n```";
        var (window, view) = Harness.Show(Harness.Build(source));
        try
        {
            var code = Assert.Single(Harness.All<CodeBlockView>(view));
            Assert.Contains('\t', code.Code);
            var displayed = Harness.PlainText(code.CodeText);
            Assert.DoesNotContain('\t', displayed);
            Assert.Contains("var x = 35;", displayed);
            await code.CopyAsync();
            Assert.Equal(code.Code, await window.Clipboard!.TryGetTextAsync());
            var offset = source.LastIndexOf("x;", StringComparison.Ordinal);
            view.HighlightSearchMatch(offset, 1, source); Harness.Pump(window);
            var ranges = ((RichTextBlock)code.CodeText).SearchRanges();
            Assert.True(ranges.Count == 1, $"Code={System.Text.Json.JsonSerializer.Serialize(code.Code)}; Display={System.Text.Json.JsonSerializer.Serialize(displayed)}; sourceOffset={offset}");
            var projected = Assert.Single(ranges);
            Assert.Equal(displayed.LastIndexOf("x;", StringComparison.Ordinal), projected.Start);
            Assert.Equal(1, projected.Length);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Declared_code_examples_are_readable_in_both_themes_with_scrollable_long_lines(bool dark)
    {
        var resources = Application.Current!.Resources.MergedDictionaries.ToArray();
        Application.Current.Resources.MergedDictionaries.Clear();
        Application.Current.Resources.MergedDictionaries.Add(dark ? PreviewTheme.Midnight() : PreviewTheme.Paper());
        const string code = "# Code language examples\n\n```csharp\nvar x = 35;\nvar text = @\"first\nsecond\";\n```\n\n```python\nclass Note:\n\tdef title(self):\n\t\treturn f\"{self.name}\"\n```\n\n```sql\nSELECT name FROM notes WHERE active = true;\n```\n\n```json\n{\"ready\": true, \"value\": 35}\n```\n\n```html\n<div class=\"card\">Example, never executed</div>\n```\n\n```unknown\nplain text stays plain\n```\n\n```javascript\nconst veryLongLine = \"abcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyzabcdefghijklmnopqrstuvwxyz\";\n```";
        var (window, view) = Harness.Show(Harness.Build(code), width: dark ? 620 : 980, height: dark ? 650 : 1000);
        try
        {
            CapturePreview(window, dark ? "preview-Midnight-top" : "preview-Paper-top");
            view.ScrollToSourceLine(31); Harness.Pump(window);
            var unknown = Assert.Single(Harness.All<CodeBlockView>(view), block => block.Language == "unknown");
            Assert.Equal("Plain text", unknown.LanguageLabel.Text);
            var wide = Assert.Single(Harness.All<CodeBlockView>(view), block => block.Language == "javascript");
            Assert.True(wide.CodeText.TextLayout.WidthIncludingTrailingWhitespace > view.Bounds.Width);
            Assert.Equal("Cascadia Mono", wide.CodeText.FontFamily.Name);
            CapturePreview(window, dark ? "preview-Midnight-lower" : "preview-Paper-lower");
        }
        finally
        {
            window.Close(); Application.Current.Resources.MergedDictionaries.Clear();
            foreach (var resource in resources) Application.Current.Resources.MergedDictionaries.Add(resource);
        }
    }

    private static void CapturePreview(Avalonia.Controls.Window window, string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Tern.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var folder = Tern.Tests.Shared.TestOutput.Folder("screenshots", "reported-code-formatting");
        Directory.CreateDirectory(folder);
        using var frame = Harness.Capture(window); Assert.NotNull(frame);
        using var output = File.Create(Path.Combine(folder, name + ".png"));
        frame.Save(output, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }
}
