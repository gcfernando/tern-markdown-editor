using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Controls.Primitives;
using Tern.Desktop.Themes;
using Avalonia.Threading;
using Tern.App.Editing;
using Tern.PreviewView;
using Tern.Rendering.Mathematics;

namespace Tern.Desktop.Views;

internal sealed partial class MathStudioWindow
{
    private sealed record Field(MathNode Node, int Start, int Length)
    {
        public int End => Start + Length;
        public bool Contains(int at) => at >= Start && at < End;
    }

    private StackPanel _inspector = new();
    private string? _fieldError;
    private Field? _active;
    private TextBox? _activeBox;
    private readonly Dictionary<TextBox, Field> _boxes = new();
    private readonly Dictionary<string, string> _plain = new();
    private int _focusAt = -1;
    private static readonly (string Name, string Sample, string Pattern)[] Tools =
    [
        ("Fraction", @"\frac{a}{b}", @"\frac{□}{□}"),
        ("Root", @"\sqrt{x}", @"\sqrt{□}"),
        ("Power", "x^{n}", "{□}^{□}"),
        ("Subscript", "x_{i}", "{□}_{□}"),
        ("Brackets", "(x)", @"\left({□}\right)"),
        ("Sum", @"\sum", @"\sum_{□}^{□}{□}"),
        ("Integral", @"\int", @"\int_{□}^{□}{□}\,d{□}"),
        ("Matrix", @"\begin{bmatrix}a&b\\c&d\end{bmatrix}", @"\begin{bmatrix}{□}&{□}\\{□}&{□}\end{bmatrix}")
    ];

    private void BuildVisual()
    {
        _boxes.Clear();
        _active = null;
        _activeBox = null;
        _inspector = GuideParts.Vertical();
        var guided = _draft.Template != null;
        var start = _draft.Source.Length == 0;
        var left = PreviewCard("Live preview");
        var leftBody = (StackPanel)left.Child!;
        _body.Children.Add(Split(GuideParts.Card(_inspector), left, "*,*"));
        if (guided)
        {
            TemplateFields(_draft.Template!);
            var editParts = ButtonFor("Edit individual parts", () =>
            {
                Change(new(Latex, true));
                Switch(Page.Build);
            });
            _tools.Add(editParts);
            leftBody.Children.Add(Row(editParts, ButtonFor("Back to formulas", () => Switch(Page.Library))));
            return;
        }
        var descriptions = new[] { "Divide two values", "Square root", "Raise to a power", "Add a small index",
            "Group terms", "Add a series", "Set limits", "Enter a grid" };
        var tools = new UniformGrid { Columns = 4 };
        tools.SizeChanged += (_, e) => tools.Columns = e.NewSize.Width < GuideParts.Scaled(420) ? 2
            : e.NewSize.Width < GuideParts.Scaled(860) ? 4 : start ? 4 : 8;
        int n = 0;
        foreach (var (name, sample, pattern) in Tools)
        {
            var tool = ButtonFor(name, () => AddPart(pattern));
            var graphic = new MathControl { MathFontSize = GuideParts.Scaled(18), Result = MathText.Render(sample),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var icon = new Border { Child = graphic, MinHeight = GuideParts.Scaled(50), MinWidth = GuideParts.Scaled(56),
                CornerRadius = new CornerRadius(8),
                [!Border.BackgroundProperty] = this.GetResourceObservable(ThemeManager.AccentSoft).ToBinding() };
            tool.Content = start ? new WrapPanel { ItemSpacing = 10, Children = { icon, new StackPanel
                { VerticalAlignment = VerticalAlignment.Center, Children = { Strong(name), GuideParts.Caption(descriptions[n]) } } } }
                : new StackPanel { Spacing = 3, Children = { icon, GuideParts.Body(name) } };
            tool.HorizontalContentAlignment = start ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            tool.HorizontalAlignment = HorizontalAlignment.Stretch;
            tool.VerticalAlignment = VerticalAlignment.Stretch;
            tool.Margin = new Thickness(4);
            tool.Padding = new Thickness(8);
            tool.CornerRadius = new CornerRadius(12);
            tool[!Button.BorderBrushProperty] = this.GetResourceObservable(ThemeManager.Border).ToBinding();
            tool[!Button.BackgroundProperty] = this.GetResourceObservable(ThemeManager.Surface).ToBinding();
            AutomationProperties.SetName(tool, name);
            ToolTip.SetTip(tool, descriptions[n++]);
            _tools.Add(tool);
            tools.Children.Add(tool);
        }
        _body.Children.Add(Strong(start ? "Or choose a shape and fill in the boxes" : "Add to the selected part"));
        _body.Children.Add(tools);
        if (!start) leftBody.Children.Add(GuideParts.Caption("Click a part of the preview to change it."));
        var additions = Row(ButtonFor("New matrix…", MatrixSize));
        if (!start) additions.Children.Insert(0, ButtonFor("Add to end", () => Inspect(-1)));
        var more = new ComboBox { PlaceholderText = "More symbols", MinWidth = 160 };
        AutomationProperties.SetName(more, "Add symbol or structure");
        var symbols = new Dictionary<string, string>
        {
            ["Plus or minus   ±"] = @"\pm ", ["Multiply   ×"] = @"\times ", ["Divide   ÷"] = @"\div ",
            ["Less or equal   ≤"] = @"\leq ", ["Greater or equal   ≥"] = @"\geq ", ["Not equal   ≠"] = @"\neq ",
            ["Pi   π"] = @"\pi ", ["Infinity   ∞"] = @"\infty ", ["Alpha   α"] = @"\alpha ", ["Beta   β"] = @"\beta ",
            ["Theta   θ"] = @"\theta ", ["Sigma   σ"] = @"\sigma ", ["Product   ∏"] = @"\prod_{□}^{□}{□}",
            ["Cube root"] = @"\sqrt[3]{□}", ["Absolute value"] = @"\left|{□}\right|",
            ["Sine"] = @"\sin({□})", ["Cosine"] = @"\cos({□})", ["Tangent"] = @"\tan({□})",
            ["Vector"] = @"\vec{□}", ["Average bar"] = @"\bar{□}", ["Hat"] = @"\hat{□}"
        };
        more.ItemsSource = symbols.Keys;
        more.SelectionChanged += (_, _) => { if (more.SelectedItem is string key) AddPart(symbols[key]); };
        additions.Children.Add(more);
        _tools.Add(more);
        leftBody.Children.Add(additions);
        _tools.AddRange(additions.Children.OfType<Button>());
        var at = _focusAt >= 0 ? _focusAt : Latex.IndexOf('□');
        _focusAt = -1;
        Inspect(at < 0 && _fields.Count > 0 ? _fields.Min(f => f.Start) : at);
    }

    private void MatrixSize()
    {
        if (_fieldError != null) return;
        _inspector.Children.Clear();
        _sizing = true;
        Review();
        _inspector.Children.Add(Strong("Matrix size"));
        NumericUpDown Dimension(string label, int value)
        {
            var input = new NumericUpDown { Minimum = 1, Maximum = 10, Value = value, Increment = 1, FormatString = "0" };
            AutomationProperties.SetName(input, label);
            _inspector.Children.Add(GuideParts.Body(label));
            _inspector.Children.Add(input);
            return input;
        }
        var rows = Dimension("Rows", Preferences.Rows);
        var columns = Dimension("Columns", Preferences.Columns);
        _inspector.Children.Add(ButtonFor("Create matrix", () =>
        {
            if (columns.Value is not decimal c || rows.Value is not decimal r || c % 1 != 0 || r % 1 != 0
                || c is < 1 or > 10 || r is < 1 or > 10)
            { _message.Text = "Choose whole numbers from 1 to 10."; return; }
            Preferences = Preferences with { Rows = (int)r, Columns = (int)c };
            var line = string.Join("&", Enumerable.Repeat("{□}", (int)c));
            AddPart(@"\begin{bmatrix}" + string.Join(@"\\", Enumerable.Repeat(line, (int)r)) + @"\end{bmatrix}");
        }));
        _inspector.Children.Add(ButtonFor("Back", () => Switch(Page.Build)));
    }

    private void AddPart(string pattern)
    {
        if (_fieldError != null) return;
        var source = Latex;
        var start = _active?.Start ?? source.Length;
        var length = _active?.Length ?? 0;
        if (_active == null && Entry != null)
        {
            // The whole-formula box can contain calculator notation before it has a complete preview.
            var raw = Entry.Text ?? "";
            start = Math.Min(Entry.SelectionStart, Entry.SelectionEnd);
            length = Math.Abs(Entry.SelectionEnd - Entry.SelectionStart);
            if (_draft.Latex && raw == source) source = raw;
            else if (raw != source || !_draft.Latex)
            {
                if (!Compose(raw, start, length, pattern, out var combined)) return;
                ApplyPart(combined, 0);
                return;
            }
        }
        var selected = source.Substring(start, length);
        if (_active != null && _activeBox != null && selected != EquationInput.Empty && _activeBox.Text == selected)
        {
            var offset = Math.Min(_activeBox.SelectionStart, _activeBox.SelectionEnd);
            start += offset;
            length = Math.Abs(_activeBox.SelectionEnd - _activeBox.SelectionStart);
            selected = source.Substring(start, length);
        }
        else if (_activeBox?.Text is { } input && _active != null && selected != EquationInput.Empty)
        {
            if (!Compose(input, Math.Min(_activeBox.SelectionStart, _activeBox.SelectionEnd),
                Math.Abs(_activeBox.SelectionEnd - _activeBox.SelectionStart), pattern, out var part)) return;
            ApplyPart(source.Remove(start, length).Insert(start, part), start);
            return;
        }
        var first = pattern.IndexOf('□');
        if (first >= 0 && selected.Length > 0 && selected != EquationInput.Empty)
            pattern = pattern.Remove(first, 1).Insert(first, selected);
        ApplyPart(source.Remove(start, length).Insert(start, pattern), start);
    }

    private bool Compose(string raw, int start, int length, string pattern, out string combined)
    {
        combined = "";
        var selected = length == 0 ? null : EquationInput.Read(raw.Substring(start, length));
        var surrounding = EquationInput.Read(raw.Remove(start, length).Insert(start, EquationInput.Empty));
        var marker = surrounding.Latex.IndexOf('□');
        if (selected?.Problem != null || marker < 0 || surrounding.Latex.LastIndexOf('□') != marker)
        {
            _message.Text = "Select a complete expression, or place the cursor after an operator like + or =.";
            return false;
        }
        var first = pattern.IndexOf('□');
        if (selected != null && first >= 0) pattern = pattern.Remove(first, 1).Insert(first, selected.Latex);
        combined = surrounding.Latex.Remove(marker, 1).Insert(marker, pattern);
        return true;
    }

    private void ApplyPart(string updated, int start)
    {
        if (updated.Length > MathText.MaxLength || MathText.Render(updated).IsError)
        { _message.Text = "Choose a complete part of the formula before adding this tool."; return; }
        Change(new(updated, true));
        _focusAt = updated.IndexOf('□', start);
        if (_focusAt < 0) _focusAt = start;
        Switch(Page.Build);
    }

    private void Inspect(int at)
    {
        if (_fieldError != null || _sizing || _draft.Template != null) return;
        _tools.RemoveAll(c => c is Button b && b.Content is "Edit inside" or "Whole equation");
        _notes.Clear();
        _inspector.Children.Clear();
        _boxes.Clear();
        _active = null;
        _activeBox = null;
        Entry = null;
        var selected = _fields.Where(f => f.Contains(at)).MinBy(f => f.Length);
        if (selected == null)
        {
            _preview.SelectedGroup = null;
            _preview.InvalidateVisual();
            var initial = _plain.GetValueOrDefault(Latex, _draft.Source);
            _inspector.Children.Add(Strong(_draft.Latex ? "Equation source" : "Write your own formula"));
            _inspector.Children.Add(GuideParts.Body(initial.Contains('\\') ? "Edit the source or click a part in the preview." : "Use / for fractions and ^ for powers."));
            var generation = _generation;
            Entry = Input("Equation", initial, value =>
            {
                if (generation == _generation && Entry != null) Change(new(value, value.Contains('\\') || value.Contains('{')));
            });
            Entry.PlaceholderText = "For example, x = 25/100";
            Entry.FontSize = GuideParts.Scaled(19);
            Entry.CaretIndex = initial.Length;
            _inspector.Children.Add(Entry);
            Dispatcher.UIThread.Post(() => { if (_generation == generation) Entry?.Focus(); }, DispatcherPriority.Loaded);
            if (_draft.Source.Length == 0) _inspector.Children.Add(Row(Chip("Try 3/4", () => Entry.Text = "3/4"), Chip("Try x² + 1", () => Entry.Text = "x² + 1"), Chip("Browse formulas", () => Switch(Page.Library))));
            else _inspector.Children.Add(ButtonFor("Edit parts", () =>
            {
                if (_fields.Count > 0) Inspect(_fields.Min(f => f.Start));
                else _message.Text = "Choose a structure such as Fraction to create editable boxes.";
            }));
            return;
        }

        var parent = _fields.Where(f => f.Start < selected.Start && f.End >= selected.End).MinBy(f => f.Length);
        var siblings = new List<Field>();
        foreach (var range in _fields.OrderBy(f => f.Start))
        {
            if (parent != null && (range.Start <= parent.Start || range.End > parent.End)) continue;
            if (siblings.Count == 0 || range.Start >= siblings[^1].End) siblings.Add(range);
        }
        var index = siblings.IndexOf(selected);
        if (index < 0) return;
        var first = siblings[0];
        var before = Latex[..(first.Start - 1)];
        var matrix = before.EndsWith("matrix}", StringComparison.Ordinal);
        var columns = matrix ? Latex[first.Start..].Split(@"\\", 2)[0].Count(c => c == '&') + 1 : 0;
        string[] labels = before.EndsWith(@"\frac", StringComparison.Ordinal) ? ["Top number", "Bottom number"]
            : before.EndsWith(@"\int_", StringComparison.Ordinal) ? ["From", "To", "Expression", "Variable"]
            : before.EndsWith(@"\sum_", StringComparison.Ordinal) || before.EndsWith(@"\prod_", StringComparison.Ordinal)
                ? ["From", "To", "Expression"]
            : before.EndsWith(@"\sqrt", StringComparison.Ordinal) ? ["Inside the root"]
            : siblings.Count == 2 && Latex.AsSpan(first.End).StartsWith("}^{") ? ["Base", "Power"]
            : siblings.Count == 2 && Latex.AsSpan(first.End).StartsWith("}_{") ? ["Base", "Subscript"] : [];
        var heading = matrix ? "Matrix" : labels.FirstOrDefault() switch
        {
            "Top number" => "Fraction", "Inside the root" => "Square root", "From" => labels.Length == 4 ? "Integral" : "Limits",
            "Base" => labels[1], _ => "Edit parts"
        };
        _inspector.Children.Add(Strong(heading));
        _inspector.Children.Add(GuideParts.Caption(heading switch
        {
            "Fraction" => "For three quarters, enter 3 above and 4 below.",
            "Integral" => "Enter both limits, the expression and the letter to integrate with.",
            "Limits" => "Start with an index like i=1. Use i in your expression.",
            "Matrix" => "Enter a value for each cell, one row at a time.",
            "Power" => "For 5 squared, enter 5 as the base and 2 as the power.",
            _ => "Type a number or a formula. Press Tab for the next box."
        }));
        if (parent != null)
            _inspector.Children.Add(ButtonFor("Back to enclosing part", () => Inspect(parent.Start)));
        var boxes = GuideParts.Vertical();
        _inspector.Children.Add(new ScrollViewer { Content = boxes, MaxHeight = GuideParts.Scaled(355) });
        // Avoid allocating thousands of text controls for long pasted formulas.
        const int pageSize = 20;
        var pageStart = index / pageSize * pageSize;
        for (int i = pageStart; i < Math.Min(siblings.Count, pageStart + pageSize); i++)
        {
            var field = siblings[i];
            var label = matrix ? $"Row {i / columns + 1}, column {i % columns + 1}"
                : i < labels.Length ? labels[i] : $"Part {i + 1}";
            var text = Latex[field.Start..field.End];
            TextBox box = null!;
            box = Input(label, text == EquationInput.Empty ? "" : _plain.GetValueOrDefault(text, text), value => UpdateField(box, value, label));
            _boxes.Add(box, field);
            box.PlaceholderText = "Enter a value";
            box.GotFocus += (_, _) => SelectBox(box);
            AddInput(boxes, label, box, label switch
            {
                "Top number" => "Example  3", "Bottom number" => "Example  4",
                "From" => heading == "Limits" ? "Example  i=1" : "Example  0", "To" => "Example  1",
                "Expression" => heading == "Limits" ? "Example  i²" : "Example  x²", "Variable" => "Example  x",
                _ => "Enter a number or expression"
            });
            if (field == selected)
            {
                SelectBox(box);
                Dispatcher.UIThread.Post(() =>
                {
                    if (box.IsEffectivelyVisible && _activeBox == box) { box.Focus(); box.SelectAll(); }
                }, DispatcherPriority.Loaded);
            }
        }
        if (siblings.Count > pageSize)
        {
            var pages = Row();
            if (pageStart > 0) pages.Children.Add(ButtonFor("Previous parts", () => Inspect(siblings[pageStart - 1].Start)));
            if (pageStart + pageSize < siblings.Count) pages.Children.Add(ButtonFor("Next parts", () => Inspect(siblings[pageStart + pageSize].Start)));
            _inspector.Children.Add(pages);
        }
        var navigation = Row(ButtonFor("Edit inside", () =>
        {
            if (_active != null && _fields.FirstOrDefault(f => f.Start > _active.Start && f.End <= _active.End) is { } child)
                Inspect(child.Start);
            else _message.Text = "Select a tool above to add a nested part.";
        }), ButtonFor("Whole equation", () => Inspect(-1)));
        _tools.AddRange(navigation.Children.OfType<Button>());
        _inspector.Children.Add(navigation);
    }

    private void AddInput(StackPanel panel, string label, TextBox input, string hint)
    {
        input.PlaceholderText = hint;
        var note = GuideParts.Caption("");
        note[!TextBlock.ForegroundProperty] = this.GetResourceObservable(ThemeManager.Warning).ToBinding();
        note.IsVisible = false;
        _notes[input] = note;
        panel.Children.Add(GuideParts.Body(label));
        panel.Children.Add(input);
        panel.Children.Add(note);
    }

    private void Error(TextBox box, string? problem)
    {
        if (!_notes.TryGetValue(box, out var note)) return;
        if (problem != null)
            box[!TextBox.BorderBrushProperty] = this.GetResourceObservable(ThemeManager.Warning).ToBinding();
        else box.ClearValue(TextBox.BorderBrushProperty);
        note.Text = problem;
        note.IsVisible = problem != null;
        if (problem == null) _errors.Remove(box);
        else _errors[box] = problem;
        _fieldError = _errors.Count == 0 ? null : "Check " + AutomationProperties.GetName(_errors.Keys.First()) + " before inserting.";
    }

    private void TemplateFields(EquationTemplate template)
    {
        _inspector.Children.Add(GuideParts.Title(template.Name));
        _inspector.Children.Add(GuideParts.Body(template.Description));
        _inspector.Children.Add(GuideParts.Caption("Type your values or leave a box blank to keep its symbol."));
        var fields = GuideParts.Vertical();
        _inspector.Children.Add(new ScrollViewer { Content = fields, MaxHeight = GuideParts.Scaled(295) });
        var inputs = new List<TextBox>();
        var generation = _generation;
        void Refresh()
        {
            if (_generation != generation) return;
            var entries = inputs.Select(b => b.Text ?? "").ToArray();
            var values = new Dictionary<string, string>();
            for (int i = 0; i < entries.Length; i++)
            {
                var value = entries[i].Trim();
                var result = value.Length == 0 ? null : EquationInput.Read(value, value.Contains('\\'));
                var problem = result?.Choices is { } choices ? "Use parentheses to choose " + string.Join(" or ", choices) + "."
                    : result?.Problem ?? template.FieldProblem(i, entries);
                Error(inputs[i], problem);
                if (result != null) values[template.Fields[i].Symbol] = result.Latex;
            }
            if (_fieldError != null) { Review(); return; }
            var latex = template.Fill(values);
            Change(new(latex, true, template, entries));
        }
        foreach (var (symbol, label) in template.Fields)
        {
            var shown = MathText.Render(symbol).ToPlainUnicode();
            var input = Input(label, _draft.Values?[inputs.Count] ?? "", _ => Refresh());
            inputs.Add(input);
            AddInput(fields, label + "   ·   " + shown, input, "Keep " + shown);
        }
    }

    private void SelectBox(TextBox box)
    {
        if (!_boxes.TryGetValue(box, out var field)) return;
        _activeBox = box;
        _active = field;
        _preview.SelectionBrush = this.FindResource(ActualThemeVariant, ThemeManager.Accent) as Avalonia.Media.IBrush;
        _preview.SelectedGroup = _fields.FirstOrDefault(f => f.Start == field.Start)?.Node;
        _preview.InvalidateVisual();
    }

    private void UpdateField(TextBox box, string value, string label)
    {
        if (!_boxes.TryGetValue(box, out var field)) return;
        var part = string.IsNullOrWhiteSpace(value) ? new EquationInput(EquationInput.Empty)
            : EquationInput.Read(value, value.Contains('\\') || value.Contains('{'));
        var issue = part.Problem != null && !part.Latex.Contains('□') ? part.Problem : null;
        if (label == "Bottom number" && System.Text.RegularExpressions.Regex.IsMatch(value.Trim(), @"^[+−-]?(?:0+\.?0*|\.0+)$",
            System.Text.RegularExpressions.RegexOptions.NonBacktracking))
            issue = "The bottom number cannot be zero.";
        if (label == "Variable" && value.Trim().Length > 0 && value.Trim().All(char.IsDigit))
            issue = "Enter a variable such as x or t.";
        if (label == "Top number" && value.TrimEnd().EndsWith('/'))
            issue = "Remove the final / and enter the bottom number in the box below.";
        if (part.Choices != null) issue = "Use parentheses to choose " + string.Join(" or ", part.Choices) + ".";
        Error(box, issue);
        if (_errors.ContainsKey(box)) { Review(); return; }
        if (part.Latex != EquationInput.Empty && value != part.Latex && _plain.Count < 150)
            _plain[part.Latex] = value;
        var updated = Latex.Remove(field.Start, field.Length).Insert(field.Start, part.Latex);
        if (updated.Length > MathText.MaxLength || MathText.Render(updated).IsError)
        { Error(box, "This part cannot fit here. Use a smaller expression."); Review(); return; }
        Change(new(updated, true));
        foreach (var (key, old) in _boxes.ToArray())
        {
            var position = old.Start > field.Start ? old.Start + part.Latex.Length - field.Length : old.Start;
            if (_fields.FirstOrDefault(f => f.Start == position) is { } next) _boxes[key] = next;
        }
        SelectBox(_boxes.Keys.FirstOrDefault(b => b.IsFocused) ?? box);
        if (_fieldError == null && part.Latex == EquationInput.Empty) _message.Text = "Enter a value for " + label.ToLowerInvariant() + ".";
    }
}
