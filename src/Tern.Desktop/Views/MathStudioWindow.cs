using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tern.App.Editing;
using Tern.App.Settings;
using Tern.Desktop.Services;
using Tern.Desktop.Themes;
using Tern.Markdown;
using Tern.PreviewView;
using Tern.Rendering.Mathematics;

namespace Tern.Desktop.Views;

internal sealed partial class MathStudioWindow : Window
{
    private enum Page { Build, Type, Library, Latex }
    private sealed record Draft(string Source, bool Latex, EquationTemplate? Template = null, string[]? Values = null);
    private readonly LinkedList<Draft> _undo = new(), _redo = new();
    private readonly Button[] _tabs = new Button[4];
    private readonly StackPanel _body = GuideParts.Vertical();
    private StackPanel _choices = GuideParts.Vertical();
    private readonly TextBlock _message = GuideParts.Body("");
    private readonly MathControl _preview = new() { MathFontSize = GuideParts.Scaled(34), TrackGroups = true,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly RadioButton _display = new() { Content = "On its own line", GroupName = "placement" };
    private readonly Button _insert;
    private readonly Button _back, _forward;
    private readonly Func<string, bool, EquationAlignment, Task<EditResult?>> _prepare;
    internal ComboBox AlignmentPicker { get; } = new() { ItemsSource = Enum.GetValues<EquationAlignment>(), MinWidth = 110 };
    private EquationAlignment AlignmentChoice => AlignmentPicker.SelectedItem is EquationAlignment choice ? choice : EquationAlignment.Center;
    private readonly List<Field> _fields = [];
    private readonly TextBlock _help = GuideParts.Body("");
    private Draft _draft;
    private Draft? _typed;
    private EquationInput _parsed = new("");
    private Page _page;
    private bool _saving;
    private bool _closed;
    private bool _changing;
    private int _generation;
    private EquationTemplate? _template;
    internal string Latex => _parsed.Latex;
    internal Button Insert => _insert;
    internal TextBox? Entry { get; private set; }

    internal MathStudioPreferences Preferences { get; private set; }

    internal MathStudioWindow(string name, EquationEdit target, MathStudioPreferences preferences,
        Func<string, bool, EquationAlignment, Task<EditResult?>> prepare)
    {
        DialogParts.Setup(this, "Math Studio · " + name, 1100, 825, default, guidance: false, sizeFamily: DialogSizeFamily.MathStudio);
        Preferences = preferences;
        _prepare = prepare;
        if (target.Existing) _template = EquationLibrary.All.FirstOrDefault(t => t.Latex == target.Input);
        _draft = new(target.Input, target.Existing || target.Input.Contains('\\') || target.Input.Contains('{'));
        _display.IsChecked = target.Display;
        if (_template != null) _draft = _draft with { Template = _template };
        var inline = new RadioButton { Content = "Within a sentence", GroupName = "placement", IsChecked = !target.Display };
        inline.IsCheckedChanged += (_, _) => Review();
        _display.IsCheckedChanged += (_, _) =>
        {
            Preferences = Preferences with { Display = _display.IsChecked == true };
            Review();
        };
        _insert = ButtonFor(target.Existing ? "Update equation" : "Insert equation", async () => await CommitAsync());
        var cancel = ButtonFor("Cancel", () => Close());
        var help = ButtonFor("Help", () => _help.IsVisible = !_help.IsVisible);
        _help.IsVisible = false;
        _back = ButtonFor("Undo", () => History(_undo, _redo));
        _forward = ButtonFor("Redo", () => History(_redo, _undo));
        var nav = Row();
        string[] labels = ["Build visually", "Type or paste", "Formula library", "LaTeX"];
        foreach (var page in Enum.GetValues<Page>())
        {
            var tab = ButtonFor(labels[(int)page], () =>
            {
                Switch(page);
                if (_page == page) Preferences = Preferences with { View = page.ToString() };
            });
            _tabs[(int)page] = tab;
            nav.Children.Add(tab);
        }
        var badge = GuideParts.Caption("Extended Markdown");
        badge.VerticalAlignment = VerticalAlignment.Center;
        badge.Margin = new Thickness(12, 0, 0, 0);
        
        _preview.PointerPressed += (_, e) =>
        {
            if (_page != Page.Build || _preview.GroupAt(e.GetPosition(_preview)) is not { } node) return;
            if (_fields.FirstOrDefault(x => ReferenceEquals(x.Node, node)) is { } field) Inspect(field.Start);
        };
        AutomationProperties.SetName(AlignmentPicker, "Equation alignment");
        AlignmentPicker.SelectedItem = target.Alignment;
        AlignmentPicker.SelectionChanged += (_, _) =>
        {
            Preferences = Preferences with { Alignment = AlignmentChoice };
            Review();
        };
        var placement = Row(Strong("Placement"), inline, _display, Row(Strong("Align"), AlignmentPicker));
        var actions = new DialogActions(_insert, cancel, help);
        // Placement can wrap to several rows at high text scales. Keep the actions visible.
        _viewport.Content = GuideParts.Vertical(_body, placement);
        var heading = Row(GuideParts.Title(target.Existing ? "Edit equation" : "Create an equation"), badge);
        Content = GuideParts.FrameWithReachableFooter(this, GuideParts.Vertical(heading, nav, _help), _viewport,
            GuideParts.Vertical(_message, actions), 175);
        Closed += (_, _) => _closed = true;
        KeyDown += (_, e) =>
        {
            if (_page == Page.Library || e.KeyModifiers != KeyModifiers.Control || e.Key is not (Key.Z or Key.Y) || _saving) return;
            if (e.Key == Key.Z) History(_undo, _redo);
            else History(_redo, _undo);
            e.Handled = true;
        };
        var initial = Enum.TryParse<Page>(preferences.View, out var saved) && Enum.IsDefined(saved) ? saved : Page.Build;
        Switch(target.Existing ? Page.Build : target.Input.Length > 0 ? (_draft.Latex ? Page.Latex : Page.Type) : initial);
    }

    private static Button ButtonFor(string title, Action run)
    {
        var button = new Button { Content = title, CornerRadius = new CornerRadius(8) };
        button.Click += (_, _) => run();
        return button;
    }

    private static TextBlock Strong(string label) => new() { Text = label, FontWeight = FontWeight.SemiBold,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = GuideParts.Scaled(16) };

    private static WrapPanel Row(params Control[] controls)
    {
        var row = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        foreach (var item in controls) row.Children.Add(item);
        return row;
    }

    private static TextBox Input(string label, string value, Action<string> change)
    {
        var box = new TextBox
        {
            Text = value, TextWrapping = TextWrapping.Wrap, IsUndoEnabled = false,
            VerticalAlignment = VerticalAlignment.Top, VerticalContentAlignment = VerticalAlignment.Center,
            MaxHeight = GuideParts.Scaled(142)
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(box, label);
        box.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) change(box.Text ?? "");
        };
        return box;
    }

    private static Grid Split(Control left, Control right, string columns)
    {
        var grid = new Grid { ColumnDefinitions = new(columns), ColumnSpacing = 14, RowSpacing = 10 };
        grid.Children.Add(left);
        grid.Children.Add(right);
        grid.SizeChanged += (_, e) =>
        {
            bool small = e.NewSize.Width < GuideParts.Scaled(720);
            if ((grid.ColumnDefinitions.Count == 1) == small) return;
            grid.ColumnDefinitions = new(small ? "*" : columns);
            grid.RowDefinitions = new(small ? "Auto,Auto" : "Auto");
            Grid.SetRow(right, small ? 1 : 0);
            Grid.SetColumn(right, small ? 0 : 1);
        };
        Grid.SetColumn(right, 1);
        return grid;
    }

    private static void Remember(LinkedList<Draft> history, Draft draft)
    {
        history.AddLast(draft);
        if (history.Count > 100) history.RemoveFirst();
    }

    private void History(LinkedList<Draft> from, LinkedList<Draft> to)
    {
        if (_fieldError != null) { _fieldError = null; Switch(Page.Build); return; }
        if (from.Last == null) return;
        var previous = from.Last.Value;
        from.RemoveLast();
        Remember(to, _draft);
        _draft = previous;
        Switch(previous.Latex ? (_page == Page.Latex ? Page.Latex : Page.Build) : Page.Type);
    }

    private void Change(Draft draft)
    {
        if (_changing) return;
        if (_draft == draft) { Review(); return; }
        Remember(_undo, _draft);
        _redo.Clear();
        _draft = draft;
        Review();
    }

    private void Switch(Page page)
    {
        if (_saving) return;
        if (_page == Page.Build && _fieldError != null)
        {
            _message.Text = _fieldError + " Fix the field or undo the change before switching views.";
            return;
        }
        if (_page == Page.Library && _beforeLibrary != null)
        {
            _draft = _beforeLibrary;
            _beforeLibrary = null;
            _parsed = EquationInput.Read(_draft.Source, _draft.Latex);
        }
        if (page == Page.Library) _beforeLibrary = _draft;
        if (page == Page.Latex && !_draft.Latex && _draft.Source.Length > 0)
        {
            if (_parsed.Latex.Length == 0) { _message.Text = "Complete the expression or choose its meaning first."; return; }
            _typed = _draft;
            _draft = new(_parsed.Latex, true);
        }
        else if (page == Page.Type && _draft.Latex && _typed != null && EquationInput.Read(_typed.Source).Latex == _draft.Source)
            _draft = _typed;
        else if (page == Page.Type && _draft.Latex && _plain.TryGetValue(_draft.Source, out var plain))
            _draft = new(plain, false);
        _sizing = false;
        _errors.Clear();
        _notes.Clear();
        _tools.Clear();
        _viewport.Offset = default;
        _page = page;
        _help.Text = page switch
        {
            Page.Build when _draft.Template != null => "Enter a number or expression to update every matching symbol. Leave a field blank to keep its symbol. Choose Edit individual parts to change just one occurrence.",
            Page.Build => "Choose Fraction, enter 3, press Tab and enter 4. Click a part in the preview to change it. Select On its own line to align the equation left, center or right.",
            Page.Type => "Try sqrt(x^2+1)/(x+2). Use parentheses to group terms. If two previews appear, choose the one you mean. Tern formats the expression without calculating it.",
            Page.Library => "Search for radius, choose Area of a circle and select Customize formula. Enter a value once to replace every matching symbol. Leave a field blank to keep the symbol.",
            _ => @"Try \frac{3}{4} or paste one equation with its dollar signs. Check the braces and preview before inserting."
        };
        _generation++;
        _boxes.Clear();
        _active = null;
        _activeBox = null;
        _stage = null;
        _historyRow = null;
        _fieldError = null;
        _changing = true;
        _body.Children.Clear();
        Entry = null;
        _previewHost.Content = null;
        _previewHost = new ScrollViewer { Content = _preview, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = GuideParts.Scaled(132), MaxHeight = GuideParts.Scaled(310) };
        if (_back.Parent is Panel old) old.Children.Clear();
        for (int i = 0; i < _tabs.Length; i++)
        {
            var tab = _tabs[i];
            tab[!Button.BackgroundProperty] = this.GetResourceObservable(i == (int)page ? ThemeManager.AccentSoft : ThemeManager.Surface).ToBinding();
            tab.FontWeight = i == (int)page ? FontWeight.SemiBold : FontWeight.Normal;
            tab.BorderThickness = new Thickness(i == (int)page ? 1 : 0);
            tab[!Button.BorderBrushProperty] = this.GetResourceObservable(ThemeManager.Accent).ToBinding();
        }
        _changing = false;
        Review();
        switch (page)
        {
            case Page.Build: BuildVisual(); break;
            case Page.Library: BuildLibrary(); break;
            default: BuildText(); break;
        }
        Review();
    }

    private ScrollViewer _previewHost = new();
    private TextBlock _placeholder = GuideParts.Caption("");
    private readonly ScrollViewer _viewport = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Dictionary<TextBox, string> _errors = [];
    private readonly Dictionary<TextBox, TextBlock> _notes = [];
    private readonly List<Control> _tools = [];
    private bool _sizing;
    private Border PreviewCard(string title)
    {
        var clear = ButtonFor("Clear", () =>
        {
            _fieldError = null;
            Change(new("", false));
            Switch(_page == Page.Latex ? Page.Latex : _page == Page.Type ? Page.Type : Page.Build);
        });
        var controls = Row(_back, _forward, clear);
        _choices = GuideParts.Vertical();
        _historyRow = controls;
        return GuideParts.Card(GuideParts.Vertical(Strong(title), PreviewStage(), _choices, controls));
    }

    private Border PreviewStage()
    {
        _placeholder = GuideParts.Body("Your equation will appear here.");
        _placeholder.HorizontalAlignment = HorizontalAlignment.Center;
        _placeholder.VerticalAlignment = VerticalAlignment.Center;
        _placeholder.TextAlignment = TextAlignment.Center;
        _placeholder.Margin = new Thickness(12);
        var stage = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(8),
            [!Border.BackgroundProperty] = this.GetResourceObservable(ThemeManager.AccentSoft).ToBinding(),
            Child = new Grid { Children = { _previewHost, _placeholder } }
        };
        _stage = stage;
        return stage;
    }

    private static Button Chip(string label, Action action)
    {
        var button = ButtonFor(label, action);
        button.CornerRadius = new CornerRadius(9);
        button.BorderThickness = new Thickness(0);
        button[!Button.BackgroundProperty] = button.GetResourceObservable(ThemeManager.AccentSoft).ToBinding();
        return button;
    }

    private void BuildText()
    {
        var raw = _page == Page.Latex;
        var generation = _generation;
        var entry = Entry = Input(raw ? "LaTeX" : "Your formula", _draft.Source, text =>
        {
            if (_generation == generation) Change(new(text, raw || text.Contains('\\') || text.Contains('{')));
        });
        entry.AcceptsReturn = raw;
        entry.FontSize = GuideParts.Scaled(19);
        entry.FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace");
        entry.PlaceholderText = raw ? @"\frac{a}{b}" : "Try 25/100 or x² + 2x = 3";
        entry.CaretIndex = _draft.Source.Length;
        var box = GuideParts.Vertical(Strong(raw ? "Edit LaTeX" : "Type your equation"), entry);
        box.Children.Add(GuideParts.Caption(raw ? "Paste a formula with or without its dollar signs."
            : "Use / to divide, ^ for powers and parentheses to group terms."));
        if (!raw)
        {
            var keys = new UniformGrid { Columns = 7 };
            foreach (var item in new[] { "²", "√", "π", "×", "÷", "±", "≤", "≥", "≠", "∞", "θ", "α", "β", "σ" })
            {
                var key = Chip(item, () =>
                {
                    var start = Math.Min(entry.SelectionStart, entry.SelectionEnd);
                    var selected = entry.SelectedText ?? "";
                    entry.SelectedText = item == "√" ? "sqrt(" + selected + ")" : item == "²" && selected.Length > 0 ? "(" + selected + ")²" : item;
                    if (item == "√" && selected.Length == 0) entry.CaretIndex = start + 5;
                    entry.Focus();
                });
                key.HorizontalAlignment = HorizontalAlignment.Stretch;
                key.Margin = new Thickness(3);
                key.FontSize = GuideParts.Scaled(17);
                keys.Children.Add(key);
            }
            box.Children.Add(keys);
        }
        var preview = PreviewCard("Live preview");
        var visual = ButtonFor("Edit visually", () => Switch(Page.Build));
        _tools.Add(visual);
        ((StackPanel)preview.Child!).Children.Add(visual);

        _body.Children.Add(Split(GuideParts.Card(box), preview, "*,*"));
        if (!raw) Examples();
        entry.Focus();
    }

    private void Examples()
    {
        var strip = new UniformGrid { Columns = 3 };
        strip.SizeChanged += (_, e) => strip.Columns = e.NewSize.Width < GuideParts.Scaled(710) ? 1 : 3;
        foreach (var (name, example) in new[] { ("Fraction", "25/100"), ("Powers", "a² + b² = c²"),
            ("Square root", "sqrt(x² + 1)"), ("Quadratic", "x = (-b ± sqrt(b^2 - 4ac)) / (2a)"),
            ("Sum", "sum(i=1,n,i^2)"), ("Integral", "integral(0,1,x^2/sqrt(1+x^2),x)") })
        {
            var button = Chip(name + " example", () =>
            {
                Change(new(example, false));
                Switch(Page.Type);
            });
            AutomationProperties.SetName(button, name + " example");
            button.Content = new StackPanel { Children = { Strong(name), GuideParts.Caption(example) } };
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.Padding = new Thickness(12, 6);
            button.Margin = new Thickness(4);
            ToolTip.SetTip(button, example);
            strip.Children.Add(button);
        }
        _body.Children.Add(Strong("Load an example to edit"));
        _body.Children.Add(strip);
    }
    private Border? _stage;
    private WrapPanel? _historyRow;
    private Draft? _beforeLibrary;
    private void Review()
    {
        if (_changing || _closed) return;
        AlignmentPicker.IsEnabled = !_saving && _display.IsChecked == true;
        _preview.HorizontalAlignment = (_display.IsChecked == true ? AlignmentChoice : EquationAlignment.Center) switch
        {
            EquationAlignment.Left => HorizontalAlignment.Left,
            EquationAlignment.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center
        };
        _parsed = EquationInput.Read(_draft.Source, _draft.Latex);
        if (!_draft.Latex && _parsed.Problem == null && _parsed.Latex != _draft.Source && _plain.Count < 150)
            _plain[_parsed.Latex] = _draft.Source;
        _fields.Clear();
        _preview.Result = MathText.Render(_parsed.Latex, (node, start, length) => _fields.Add(new(node, start, length)));
        _preview.SelectedGroup = _active == null ? null : _fields.FirstOrDefault(f => f.Start == _active.Start)?.Node;
        AutomationProperties.SetName(_preview, "Equation preview " + _preview.Result.ToPlainUnicode());
        _choices.Children.Clear();
        if (_parsed.Choices is { } choices)
        {
            _choices.Children.Add(Strong("Which formula did you mean?"));
            var alternatives = new List<Button>();
            foreach (var choice in choices)
            {
                var button = ButtonFor(choice, () => { Change(new(choice, false)); Switch(_page); });
                var result = EquationInput.Read(choice);
                var description = alternatives.Count == 0 ? "Divide first, then multiply" : "Divide by the whole product";
                button.Content = GuideParts.Vertical(new MathControl { MathFontSize = GuideParts.Scaled(30),
                    HorizontalAlignment = HorizontalAlignment.Center, Result = MathText.Render(result.Latex) },
                    Strong(description), GuideParts.Body(choice));
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.HorizontalContentAlignment = HorizontalAlignment.Center;
                button.Padding = new Thickness(6, 8);
                AutomationProperties.SetName(button, choice);
                alternatives.Add(button);
            }
            _choices.Children.Add(alternatives[0]);
            _choices.Children.Add(alternatives[1]);
        }
        _choices.IsVisible = _choices.Children.Count > 0;
        if (_stage != null) _stage.IsVisible = !_choices.IsVisible;
        if (_historyRow != null) _historyRow.IsVisible = _draft.Source.Length > 0 || _undo.Count > 0 || _redo.Count > 0;
        _preview.IsVisible = (_parsed.Problem == null || Latex.Contains('□')) && _fieldError == null && _parsed.Latex.Length > 0 && !_preview.Result.IsError;
        _placeholder.IsVisible = !_preview.IsVisible;
        _placeholder.Text = _fieldError != null ? "Correct the highlighted fields to see your equation."
            : _draft.Source.Length == 0 ? "Your formatted equation will appear here."
            : _parsed.Problem ?? "Finish your expression to see the preview.";
        foreach (var tool in _tools) tool.IsEnabled = !_sizing && _fieldError == null
            && (_page == Page.Build || _parsed.Problem == null);
        _back.IsEnabled = _undo.Count > 0 || _fieldError != null;
        _forward.IsEnabled = _redo.Count > 0;
        var issue = _fieldError ?? _parsed.Problem;
        if (_page == Page.Library && _template == null)
        {
            issue = "Select a formula to continue.";
            _preview.IsVisible = false;
            if (_stage != null) _stage.IsVisible = false;
        }
        if (_sizing) issue = "Choose a size, then create the matrix.";
        if (_display.IsChecked != true && Latex.AsSpan().IndexOfAny('\n', '\r') >= 0)
            issue = "Choose On its own line for a multiline equation.";
        _insert.IsEnabled = !_saving && issue == null;
        var empty = _draft.Source.Length == 0 && _fieldError == null && !_sizing;
        var count = Latex.Count(c => c == '□');
        _message.Text = _choices.IsVisible ? "Choose which version to use." : empty ? "Type a formula or pick an example to get started."
            : count > 0 && _fieldError == null && !_sizing ? count == 1 ? "One more box to fill in." : $"Fill in the {count} remaining boxes."
            : issue ?? "✓  Ready to insert";
        _message[!TextBlock.ForegroundProperty] = this.GetResourceObservable(empty ? ThemeManager.Muted : issue == null ? ThemeManager.Success : ThemeManager.Warning).ToBinding();
    }

    private async Task CommitAsync()
    {
        if (_saving || !_insert.IsEnabled || _fieldError != null || _sizing || _parsed.Problem != null) return;
        _saving = true;
        _insert.IsEnabled = _body.IsEnabled = _display.IsEnabled = false;
        var latex = Latex;
        var display = _display.IsChecked == true;
        try
        {
            var alignment = AlignmentChoice;
            AlignmentPicker.IsEnabled = false;
            var edit = await _prepare(latex, display, alignment);
            if (_closed) return;
            if (edit != null && latex == Latex && alignment == AlignmentChoice && display == (_display.IsChecked == true)) Close(edit);
            else _message.Text = "Cannot place the equation here. Check the document and placement, or move outside code and try again.";
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!_closed) _message.Text = "Could not prepare this equation. Your document is unchanged."; }
        finally
        {
            _saving = false;
            if (!_closed) { _body.IsEnabled = _display.IsEnabled = true; var message = _message.Text; Review(); _message.Text = message; }
        }
    }
}
