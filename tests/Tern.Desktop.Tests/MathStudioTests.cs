using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Editing;
using Tern.App.Settings;
using Tern.Desktop.Services;
using Tern.Desktop.Views;
using Tern.Markdown;
using Tern.Rendering.Mathematics;

namespace Tern.Desktop.Tests;

public sealed class MathStudioTests
{
    [Theory]
    [InlineData("√9", @"\sqrt{9}")]
    [InlineData("x² + y³", "x^{2}+y^{3}")]
    [InlineData("2**3", "2^{3}")]
    [InlineData(@"$$\frac{3}{4}$$", @"\frac{3}{4}")]
    [InlineData(@"$x^2$", "x^2")]
    [InlineData("x = 25/100", @"x=\frac{25}{100}")]
    [InlineData("x = (-b ± sqrt(b^2 - 4ac)) / (2a)", @"x=\frac{-b\pm \sqrt{b^{2}-4ac}}{2a}")]
    [InlineData("sqrt(x^2+y^2)/(a+b)", @"\frac{\sqrt{x^{2}+y^{2}}}{a+b}")]
    [InlineData("integral(0,1,x^2/sqrt(1+x^2),x)", @"\int_{0}^{1}{\frac{x^{2}}{\sqrt{1+x^{2}}}}\,d{x}")]
    [InlineData("sum(i=1,n,i^2)", @"\sum_{i=1}^{n}{i^{2}}")]
    [InlineData("root(3,x)", @"\sqrt[3]{x}")]
    [InlineData("1/(2x)", @"\frac{1}{2x}")]
    [InlineData("x^(n+1)", "x^{n+1}")]
    public void Calculator_converts_without_evaluating(string input, string expected)
    {
        var result = EquationInput.Read(input);
        Assert.Null(result.Problem);
        Assert.Equal(expected, result.Latex);
        Assert.False(MathText.Render(result.Latex).IsError);
    }

    [Fact]
    public void Rejects_incomplete_ambiguous_and_over_budget_input()
    {
        foreach (var value in new[] { "", "x+", "sqrt(", "x^", "a/", "integral(1,x)", "1..2", "1/2x", "x$y",
                     new string('(', 80) + "x" + new string(')', 80), new string('x', 10001) })
            Assert.NotNull(EquationInput.Read(value).Problem);
        Assert.NotNull(EquationInput.Read(@"\frac{}{x}", true).Problem);
        Assert.NotNull(EquationInput.Read(@"\unknown{x}", true).Problem);
        Assert.NotNull(EquationInput.Read(@"\begin{matrix}1&2\\3\end{matrix}", true).Problem);
        Assert.Null(EquationInput.Read("integral(0,∞,x,x)").Problem);
        Assert.NotNull(EquationInput.Read("x =", true).Problem);
        Assert.NotNull(EquationInput.Read("2^3^4").Problem);
        var choices = EquationInput.Read("1/2x").Choices!;
        Assert.Equal(2, choices.Length);
        Assert.All(choices, x => Assert.Null(EquationInput.Read(x).Problem));
        Assert.NotEqual(EquationInput.Read(choices[0]).Latex, EquationInput.Read(choices[1]).Latex);
    }

    [Fact]
    public void Library_formulas_render_and_round_trip_as_display_math()
    {
        Assert.True(EquationLibrary.All.Count >= 100);
        Assert.Equal(EquationLibrary.All.Count, EquationLibrary.All.Select(x => x.Name).Distinct().Count());
        foreach (var formula in EquationLibrary.All)
        {
            var result = EquationInput.Read(formula.Latex, true);
            Assert.True(result.Problem == null, formula.Name + " " + result.Problem);
            var target = new EquationEdit(0, 0, "", true, false);
            var edit = target.Replace("", result.Latex, true, "\r\n", TestContext.Current.CancellationToken);
            Assert.True(edit != null, formula.Name);
            Assert.Equal("$$\r\n" + result.Latex + "\r\n$$", edit.ApplyTo(""));
        }
    }

    [Fact]
    public void Invalid_values_are_rejected_in_nested_expressions_and_named_inputs()
    {
        foreach (var value in new[] { "3/0", "1/(-0.00)", "sqrt(3/0)", "root(0,x)", "x/(0)" })
            Assert.NotNull(EquationInput.Read(value).Problem);
        foreach (var value in new[] { @"\frac{3}{0}", @"\frac{1+}{2}", @"\sqrt{\frac{1}{0}}" })
            Assert.NotNull(EquationInput.Read(value, true).Problem);
        Assert.Null(EquationInput.Read("0/2").Problem);
        Assert.Null(EquationInput.Read("1/(x+1)").Problem);
        foreach (var (name, index, entries) in new (string, int, string[])[]
        {
            ("Percentage", 1, ["3", "0"]), ("Quadratic formula", 0, ["0", "1", "2"]),
            ("Slope", 2, ["7", "3", "7", "1"]), ("Combinations", 1, ["4", "5"]),
            ("Sample variance", 0, ["1"]), ("Area of a circle", 0, ["-3"]),
            ("Change of logarithm base", 0, ["1", "3"])
        })
            Assert.NotNull(EquationLibrary.All.Single(t => t.Name == name).FieldProblem(index, entries));
    }

    [Fact]
    public void Typed_math_marker_ignores_closing_delimiters_and_code()
    {
        foreach (var source in new[] { "$$\nx\n$$", "    $$", "~~~\n$$", "\\$$", "$$$" })
            Assert.Null(EquationEdit.TypedMarker(source, source.Length));
        Assert.Null(EquationEdit.TypedMarker("a " + (char)96 + "$$" + (char)96, 5));
        Assert.NotNull(EquationEdit.TypedMarker("Text $$", 7));
        Assert.NotNull(EquationEdit.TypedMarker("$$", 2));
        Assert.Equal(5, EquationEdit.TypedMarker("$$\n$$", 2)!.Length);
    }

    [AvaloniaFact]
    public async Task Typing_two_dollars_opens_only_for_extended_and_preserves_alignment()
    {
        using var f = new DesktopFixture();
        f.Shell.Settings.Theme = ThemeChoice.Midnight;
        f.Window.ApplyTheme();
        var tab = f.Shell.NewDocument();
        tab.SetProfile(MarkdownProfile.Gfm);
        var editor = f.Window.Editor;
        editor.Focus();
        f.Window.KeyTextInput("$$");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("$$", editor.Text);
        Assert.Empty(f.Window.OwnedWindows);
        editor.SelectAll();
        editor.SelectedText = "";
        tab.SetProfile(MarkdownProfile.Extended);
        editor.Focus();
        f.Window.KeyTextInput("$");
        Assert.Empty(f.Window.OwnedWindows);
        f.Window.KeyTextInput("$");
        Assert.Equal("$$", editor.Text);
        Assert.Equal(2, editor.CaretOffset);
        Assert.Equal(2, editor.SelectionStart);
        Assert.Equal("$$", tab.Session.GetSnapshot().Text);
        Assert.True(f.Window.CanRunCommand(CommandIds.MathEquation));
        await Until(() => f.Window.OwnedWindows.OfType<MathStudioWindow>().Any());
        var studio = Assert.Single(f.Window.OwnedWindows.OfType<MathStudioWindow>());
        try
        {
            Click(studio, "Fraction");
            foreach (var box in studio.GetVisualDescendants().OfType<TextBox>())
                box.Text = AutomationProperties.GetName(box) == "Top number" ? "5" : "3";
            Capture(studio, "highlight");
            Click(studio, "Type or paste");
            Capture(studio, "fraction-typed");
            studio.Entry!.Text = "5/0";
            Assert.False(studio.Insert.IsEnabled);
            studio.Entry.Text = "5/3";
            Assert.True(studio.Insert.IsEnabled);
            Assert.Equal(@"\frac{5}{3}", studio.Latex);
            Click(studio, "Formula library");
            var library = Assert.Single(studio.GetVisualDescendants().OfType<ListBox>(),
                b => AutomationProperties.GetName(b) == "Formula library");
            library.SelectedItem = EquationLibrary.All.Single(t => t.Name == "Percentage");
            Capture(studio, "percentage");
            Click(studio, "Build visually");
            studio.AlignmentPicker.SelectedItem = EquationAlignment.Right;
            Capture(studio, "right");
            var preview = Assert.Single(studio.GetVisualDescendants().OfType<Tern.PreviewView.MathControl>(), m => m.TrackGroups);
            Assert.True(preview.TranslatePoint(default, studio)!.Value.X > studio.Bounds.Width * 0.8);
            Click(studio, "Insert equation");
            await Until(() => !studio.IsVisible && tab.CurrentText.Contains("tern-align"));
            Assert.Equal("$$\n% tern-align: right\n\\frac{5}{3}\n$$", tab.CurrentText.ReplaceLineEndings("\n"));
            editor.Select(0, 0);
            var edit = f.Window.RunCommandAsync(CommandIds.MathEquation);
            await Until(() => f.Window.OwnedWindows.OfType<MathStudioWindow>().Any());
            studio = Assert.Single(f.Window.OwnedWindows.OfType<MathStudioWindow>());
            Assert.Equal(EquationAlignment.Right, studio.AlignmentPicker.SelectedItem);
            Assert.Equal(@"\frac{5}{3}", studio.Latex);
            studio.AlignmentPicker.SelectedItem = EquationAlignment.Left;
            Capture(studio, "left");
            Click(studio, "Update equation");
            await Until(() => edit.IsCompleted);
            await edit;
            Assert.Contains("% tern-align: left", tab.CurrentText);
            editor.CaretOffset = editor.Text.Length;
            editor.Focus();
            f.Window.KeyTextInput("\n\n");
            f.Window.KeyTextInput("$$");
            await Until(() => f.Window.OwnedWindows.OfType<MathStudioWindow>().Any());
            studio = Assert.Single(f.Window.OwnedWindows.OfType<MathStudioWindow>());
            var before = editor.Text;
            Click(studio, "Cancel");
            Assert.Equal(before, editor.Text);
        }
        finally { if (studio.IsVisible) studio.Close(); }
    }

    [Fact]
    public void Locates_real_math_and_preserves_surrounding_source()
    {
        const string text = "Before $a^2$ after.\r\n\r\n$$\r\nx+y\r\n$$\r\n\r\nEnd";
        var token = TestContext.Current.CancellationToken;
        var inline = EquationEdit.Locate(text, 9, 0, token);
        Assert.True(inline.Existing);
        Assert.False(inline.Display);
        Assert.Equal("a^2", inline.Input);
        Assert.Equal(text.Replace("$a^2$", "$b$"), inline.Replace(text, "b", false, "\r\n", token)!.ApplyTo(text));
        var display = EquationEdit.Locate(text, text.IndexOf("x+y", StringComparison.Ordinal), 0, token);
        Assert.True(display.Existing);
        Assert.True(display.Display);
        Assert.Equal(text.Replace("x+y", "a+b"), display.Replace(text, "a+b", true, "\r\n", token)!.ApplyTo(text));
        var code = EquationEdit.Locate("`$x$`", 2, 0, token);
        Assert.False(code.Existing);
        Assert.Null(code.Replace("`$x$`", "y", false, "\n", token));
    }

    [Fact]
    public void Every_template_input_changes_the_equation_and_round_trips()
    {
        foreach (var template in EquationLibrary.All)
        {
            Assert.NotEmpty(template.Fields);
            var values = new Dictionary<string, string>();
            foreach (var (symbol, label) in template.Fields)
            {
                var before = template.Fill(values);
                values.Add(symbol, "3+2");
                var filled = template.Fill(values);
                Assert.True(filled != before, template.Name + " " + label);
                var result = EquationInput.Read(filled, true);
                Assert.True(result.Problem == null, template.Name + " " + label + " " + result.Problem);
                var target = new EquationEdit(0, 0, "", true, false);
                Assert.NotNull(target.Replace("", filled, true, "\n", TestContext.Current.CancellationToken));
            }
        }
        var quadratic = EquationLibrary.All.Single(t => t.Name == "Quadratic formula");
        var equation = quadratic.Fill(new Dictionary<string, string> { ["a"] = "b", ["b"] = "5" });
        Assert.Equal(2, equation.Split('5').Length - 1);
        Assert.Equal(2, equation.Split('b').Length - 1);
    }

    private static void Click(Window window, string name)
    {
        window.UpdateLayout();
        var button = Assert.Single(window.GetVisualDescendants().OfType<Button>(), b =>
            Equals(b.Content, name) || AutomationProperties.GetName(b) == name);
        Assert.True(button.IsEnabled, name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static async Task Until(Func<bool> ready)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!ready() && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(ready());
    }

    private static void Capture(Window window, string name)
    {
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(Screenshots.Folder, "math-" + name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    [AvaloniaFact]
    public async Task Menu_is_extended_only_and_typed_insertion_is_one_undo()
    {
        using var f = new DesktopFixture();
        var window = f.Window;
        var tab = f.Shell.NewDocument("Example");
        var menu = CommandSurfaceTests.Entries(window.ApplicationMenu).Single(i => Equals(i.Tag, CommandIds.MathEquation));
        foreach (var profile in new[] { MarkdownProfile.Gfm, MarkdownProfile.CommonMark, MarkdownProfile.Extended })
        {
            tab.SetProfile(profile);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(profile == MarkdownProfile.Extended, window.CanRunCommand(CommandIds.MathEquation));
            await Until(() => menu.IsEnabled == (profile == MarkdownProfile.Extended));
            if (profile == MarkdownProfile.Extended) break;
            Assert.Contains("Extended", ToolTip.GetTip(menu)?.ToString());
            await window.RunCommandAsync(CommandIds.MathEquation);
            Assert.Empty(window.OwnedWindows);
        }
        window.Editor.CaretOffset = 7;
        var run = window.RunCommandAsync(CommandIds.MathEquation);
        await Until(() => window.OwnedWindows.OfType<MathStudioWindow>().Any() || run.IsCompleted);
        var studio = Assert.Single(window.OwnedWindows.OfType<MathStudioWindow>());
        try
        {
            Assert.False(studio.Insert.IsEnabled);
            Click(studio, "Type or paste");
            studio.Entry!.Text = "1/2x";
            Assert.False(studio.Insert.IsEnabled);
            Capture(studio, "choice");
            Click(studio, "1/(2x)");
            Assert.Equal(@"\frac{1}{2x}", studio.Latex);
            Assert.True(studio.Insert.IsEnabled);
            studio.Entry.Text = "x = (-b ± sqrt(b^2 - 4ac)) / (2a)";
            Assert.True(studio.Insert.IsEnabled);
            var latex = studio.Latex;
            Capture(studio, "typed");
            Click(studio, "LaTeX");
            Assert.Equal(latex, studio.Entry!.Text);
            Click(studio, "Build visually");
            Assert.Equal(latex, studio.Latex);
            Click(studio, "Insert equation");
            await Until(() => run.IsCompleted);
            await run;
            Assert.Contains(latex, tab.CurrentText);
            await window.RunCommandAsync(CommandIds.Undo);
            Assert.Equal("Example", tab.CurrentText);
        }
        finally { if (studio.IsVisible) studio.Close(); }
    }

    [AvaloniaFact]
    public async Task Selected_calculator_input_can_be_wrapped_and_pasted_examples_are_editable()
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument();
        tab.SetProfile(MarkdownProfile.Extended);
        var run = f.Window.RunCommandAsync(CommandIds.MathEquation);
        await Until(() => f.Window.OwnedWindows.OfType<MathStudioWindow>().Any());
        var studio = Assert.Single(f.Window.OwnedWindows.OfType<MathStudioWindow>());
        try
        {
            studio.Entry!.Focus();
            studio.KeyTextInput("x = 25/100");
            Assert.Equal("x = 25/100", studio.Entry.Text);
            studio.Entry.SelectionStart = 4;
            studio.Entry.SelectionEnd = 10;
            Click(studio, "Root");
            Assert.Equal(@"x=\sqrt{\frac{25}{100}}", studio.Latex);
            Click(studio, "Undo");
            Assert.Equal("x = 25/100", studio.Entry!.Text);
            Click(studio, "Integral example");
            Assert.True(studio.Insert.IsEnabled);
            Click(studio, "Clear");
            Assert.False(studio.Insert.IsEnabled);
            studio.Entry!.Text = @"$$\sqrt{x}$$";
            Click(studio, "Insert equation");
            await Until(() => run.IsCompleted);
            await run;
            Assert.Equal("$$\n\\sqrt{x}\n$$", tab.CurrentText.ReplaceLineEndings("\n"));
        }
        finally { if (studio.IsVisible) studio.Close(); }
    }

    [AvaloniaFact]
    public async Task Studio_restores_geometry_and_choices_without_saving_formula_content()
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument();
        tab.SetProfile(MarkdownProfile.Extended);
        var run = f.Window.RunCommandAsync(CommandIds.MathEquation);
        await Until(() => f.Window.OwnedWindows.OfType<MathStudioWindow>().Any());
        var studio = Assert.Single(f.Window.OwnedWindows.OfType<MathStudioWindow>());
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(DialogGeometry.IsAttached(studio));
            studio.Width = 930;
            studio.Height = 720;
            studio.AlignmentPicker.SelectedItem = EquationAlignment.Left;
            Click(studio, "LaTeX");
            studio.Entry!.Text = @"\frac{23}{9876}";
            Capture(studio, "compact-input");
            Assert.InRange(studio.Entry.Bounds.Height, 25, 55);
            Click(studio, "Cancel");
            await Until(() => run.IsCompleted);
            await run;
            Assert.Empty(tab.CurrentText);
            var store = new SettingsStore(f.Shell.Paths.SettingsDirectory);
            var saved = store.Load().GetMathStudioPreferences();
            Assert.Equal(EquationAlignment.Left, saved.Alignment);
            Assert.Equal("Latex", saved.View);
            Assert.DoesNotContain("9876", await File.ReadAllTextAsync(store.FilePath, TestContext.Current.CancellationToken));
            var size = await new DialogSizeStore(f.Shell.Paths.SettingsDirectory).GetAsync(DialogSizeFamily.MathStudio);
            Assert.NotNull(size.Size);
            Assert.InRange(size.Size.Value.Width, 928, 932);
            run = f.Window.RunCommandAsync(CommandIds.MathEquation);
            await Until(() => f.Window.OwnedWindows.OfType<MathStudioWindow>().Any());
            studio = Assert.Single(f.Window.OwnedWindows.OfType<MathStudioWindow>());
            await Until(() => Math.Abs(studio.Width - 930) < 3);
            Assert.Equal("LaTeX", AutomationProperties.GetName(studio.Entry!));
            Assert.Equal(EquationAlignment.Left, studio.AlignmentPicker.SelectedItem);
            Assert.Empty(studio.Latex);
            studio.Entry!.Text = @"\frac{5}{3}";
            studio.Width = 945;
            Click(studio, "Insert equation");
            await Until(() => run.IsCompleted);
            await run;
            Assert.Contains("% tern-align: left", tab.CurrentText);
        }
        finally { if (studio.IsVisible) studio.Close(); }
    }

    [AvaloniaFact]
    public async Task All_library_forms_can_be_opened_and_edited_in_the_window()
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument();
        tab.SetProfile(MarkdownProfile.Extended);
        var run = f.Window.RunCommandAsync(CommandIds.MathEquation);
        await Until(() => f.Window.OwnedWindows.OfType<MathStudioWindow>().Any());
        var studio = Assert.Single(f.Window.OwnedWindows.OfType<MathStudioWindow>());
        try
        {
            foreach (var template in EquationLibrary.All)
            {
                Click(studio, "Formula library");
                var list = Assert.Single(studio.GetVisualDescendants().OfType<ListBox>(),
                    b => AutomationProperties.GetName(b) == "Formula library");
                list.SelectedItem = template;
                Assert.Equal(template.Latex, studio.Latex);
                Click(studio, "Customize formula");
                var boxes = studio.GetVisualDescendants().OfType<TextBox>().ToList();
                foreach (var field in template.Fields)
                {
                    var box = Assert.Single(boxes, b => AutomationProperties.GetName(b) == field.Label);
                    var previous = studio.Latex;
                    box.Text = "3/";
                    Assert.False(studio.Insert.IsEnabled, template.Name + " " + field.Label);
                    box.Text = "7";
                    if (template.Name == "Slope" && field.Symbol == "x_{2}")
                    {
                        Assert.False(studio.Insert.IsEnabled);
                        box.Text = "8";
                    }
                    Assert.NotEqual(previous, studio.Latex);
                    Assert.True(studio.Insert.IsEnabled, template.Name + " " + field.Label);
                }
                if (template.Name == "Quadratic formula") Capture(studio, "quadratic");
            }
            var expected = studio.Latex;
            Click(studio, "Insert equation");
            await Until(() => run.IsCompleted);
            await run;
            Assert.Contains(expected, tab.CurrentText);
        }
        finally { if (studio.IsVisible) studio.Close(); }
    }

    [AvaloniaFact]
    public async Task Midnight_at_larger_text_size_keeps_insert_accessible()
    {
        using var f = new DesktopFixture();
        f.Shell.Settings.UiScale = 1.5;
        f.Shell.Settings.Theme = ThemeChoice.Midnight;
        f.Window.ApplyTheme();
        f.Window.ApplySettings();
        var tab = f.Shell.NewDocument();
        tab.SetProfile(MarkdownProfile.Extended);
        var run = f.Window.RunCommandAsync(CommandIds.MathEquation);
        await Until(() => f.Window.OwnedWindows.OfType<MathStudioWindow>().Any());
        var studio = Assert.Single(f.Window.OwnedWindows.OfType<MathStudioWindow>());
        try
        {
            studio.Width = 1000;
            studio.Height = 740;
            Click(studio, "Type or paste");
            studio.Entry!.Text = "x=25/100";
            Capture(studio, "midnight");
            Assert.Equal(Avalonia.Styling.ThemeVariant.Dark, studio.ActualThemeVariant);
            var origin = studio.Insert.TranslatePoint(default, studio)!.Value;
            Assert.True(origin.Y + studio.Insert.Bounds.Height <= studio.Bounds.Height);
            Assert.True(studio.Insert.IsEnabled);
            Click(studio, "Cancel");
            await run;
            Assert.Empty(tab.CurrentText);
        }
        finally { if (studio.IsVisible) studio.Close(); }
    }

    [AvaloniaFact]
    public async Task Visual_fields_support_nesting_history_library_and_cancel()
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument("");
        tab.SetProfile(MarkdownProfile.Extended);
        var run = f.Window.RunCommandAsync(CommandIds.MathEquation);
        await Until(() => f.Window.OwnedWindows.OfType<MathStudioWindow>().Any());
        var studio = Assert.Single(f.Window.OwnedWindows.OfType<MathStudioWindow>());
        TextBox Field(string label) => studio.GetVisualDescendants().OfType<TextBox>().Single(b => AutomationProperties.GetName(b) == label);
        try
        {
            Capture(studio, "start");
            Click(studio, "Fraction");
            Assert.False(studio.Insert.IsEnabled);
            Field("Top number").Text = "3/";
            Assert.True(Field("Bottom number").IsEnabled);
            Field("Bottom number").Text = "4";
            Assert.False(studio.Insert.IsEnabled);
            Capture(studio, "fix");
            Field("Bottom number").Text = "";
            Field("Top number").Text = "25";
            Capture(studio, "validation");
            Field("Bottom number").Text = "0";
            Assert.False(studio.Insert.IsEnabled);
            Capture(studio, "invalid-denominator");
            Field("Bottom number").Text = "100";
            Assert.Equal(@"\frac{25}{100}", studio.Latex);
            Assert.True(studio.Insert.IsEnabled);
            Capture(studio, "fraction");
            Field("Top number").Focus();
            Field("Top number").SelectAll();
            Click(studio, "Root");
            Assert.Equal(@"\frac{\sqrt{25}}{100}", studio.Latex);
            Click(studio, "Undo");
            Assert.Equal(@"\frac{25}{100}", studio.Latex);
            Click(studio, "Redo");
            Assert.Equal(@"\frac{\sqrt{25}}{100}", studio.Latex);
            Click(studio, "Formula library");
            Capture(studio, "library");
            Click(studio, "Build visually");
            Assert.Equal(@"\frac{\sqrt{25}}{100}", studio.Latex);
            Click(studio, "Formula library");
            Click(studio, "Customize formula");
            Assert.True(studio.Insert.IsEnabled);
            Field("Radius").Text = "12";
            Assert.Contains("12", studio.Latex);
            Capture(studio, "custom");
            Field("Radius").Text = "12+";
            Assert.False(studio.Insert.IsEnabled);
            Field("Radius").Text = "12";
            Assert.True(studio.Insert.IsEnabled);
            studio.Width = 560;
            studio.Height = 520;
            Capture(studio, "compact");
            Click(studio, "Cancel");
            await run;
            Assert.Empty(tab.CurrentText);
        }
        finally { if (studio.IsVisible) studio.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Edit_inline_formula_or_reject_stale_style(bool changeStyle)
    {
        using var f = new DesktopFixture();
        const string text = "Before $a^2$ after";
        var tab = f.Shell.NewDocument(text);
        tab.SetProfile(MarkdownProfile.Extended);
        f.Window.Editor.Select(9, 0);
        var run = f.Window.RunCommandAsync(CommandIds.MathEquation);
        await Until(() => f.Window.OwnedWindows.OfType<MathStudioWindow>().Any());
        var studio = Assert.Single(f.Window.OwnedWindows.OfType<MathStudioWindow>());
        try
        {
            Click(studio, "LaTeX");
            Assert.Equal("a^2", studio.Entry!.Text);
            studio.Entry.Text = @"\sqrt{x}";
            if (changeStyle) tab.SetProfile(MarkdownProfile.Gfm);
            Click(studio, "Update equation");
            await Until(() => run.IsCompleted);
            await run;
            Assert.Equal(changeStyle ? text : @"Before $\sqrt{x}$ after", tab.CurrentText);
        }
        finally { if (studio.IsVisible) studio.Close(); }
    }

    [AvaloniaFact]
    public async Task Visual_integral_and_matrix_are_editable_and_validate_all_parts()
    {
        using var f = new DesktopFixture();
        var tab = f.Shell.NewDocument();
        tab.SetProfile(MarkdownProfile.Extended);
        var run = f.Window.RunCommandAsync(CommandIds.MathEquation);
        await Until(() => f.Window.OwnedWindows.OfType<MathStudioWindow>().Any());
        var studio = Assert.Single(f.Window.OwnedWindows.OfType<MathStudioWindow>());
        void Set(string label, string value)
        {
            var input = studio.GetVisualDescendants().OfType<TextBox>().Single(b => AutomationProperties.GetName(b) == label);
            input.Focus();
            input.Text = value;
        }
        try
        {
            Click(studio, "Integral");
            Set("From", "0");
            Set("To", "1");
            Set("Variable", "x");
            Set("Expression", "x^2/sqrt(1+x^2)");
            Assert.True(studio.Insert.IsEnabled);
            Assert.Equal(EquationInput.Read("integral(0,1,x^2/sqrt(1+x^2),x)").Latex, studio.Latex);
            Capture(studio, "calculus");
            Click(studio, "Clear");
            Click(studio, "Matrix");
            Set("Row 1, column 1", "1");
            Set("Row 1, column 2", "2");
            Set("Row 2, column 1", "3");
            Assert.False(studio.Insert.IsEnabled);
            Set("Row 2, column 2", "4");
            Assert.True(studio.Insert.IsEnabled);
            Click(studio, "Insert equation");
            await Until(() => run.IsCompleted);
            await run;
            Assert.Contains(@"\begin{bmatrix}{1}&{2}\\{3}&{4}\end{bmatrix}", tab.CurrentText);
        }
        finally { if (studio.IsVisible) studio.Close(); }
    }
}
