using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;
using Tern.App.Editing;
using Tern.Desktop.Services;
using Tern.Desktop.Themes;

namespace Tern.Desktop.Views;

/// <summary>
/// The one multi-line writing box used everywhere a person types a sentence or question. It is the main editor's text
/// control with the same font, font size and Windows spell checking, so every typing area looks and behaves alike.
/// Single-line fields (names, paths, keys, filters) stay plain text boxes.
/// </summary>
internal sealed class ProseBox : Border
{
    private static FontFamily? _family;
    private static double _size;
    private static bool _spellCheck = true;
    private static bool _spellUnavailable;
    private static event Action? TypographyChanged;

    /// <summary>Called by the main window whenever settings are applied, so every open box follows the editor typography.</summary>
    internal static void Configure(string fontFamily, double fontSize, bool spellCheck)
    {
        try { _family = new FontFamily(fontFamily); } catch (ArgumentException) { _family = null; }
        _size = fontSize;
        _spellCheck = spellCheck;
        _spellUnavailable = false;
        TypographyChanged?.Invoke();
    }

    private readonly SpellingRenderer _spelling = new();
    private readonly TextBlock _hint = new()
    {
        IsHitTestVisible = false, Margin = new Thickness(13, 8, 8, 0), TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Top, Opacity = 0.55,
    };
    private CancellationTokenSource? _spellRun;
    private bool _truncating;

    public ProseBox()
    {
        Editor = new TextEditor
        {
            WordWrap = true, ShowLineNumbers = false, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8), Background = Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Stretch, FocusAdorner = null,
        };
        Editor.TextArea.FocusAdorner = null;
        Editor.TextArea.TextView.BackgroundRenderers.Add(_spelling);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(6);
        MinHeight = 120;
        Child = new Grid { Children = { Editor, _hint } };
        this[!BorderBrushProperty] = this.GetResourceObservable(ThemeManager.Border).ToBinding();
        this[!BackgroundProperty] = this.GetResourceObservable(ThemeManager.Panel).ToBinding();
        _hint[!TextBlock.ForegroundProperty] = _hint.GetResourceObservable(ThemeManager.Muted).ToBinding();
        ApplyTypography();
        Editor.TextChanged += OnEditorTextChanged;
        BuildMenu();
    }

    public TextEditor Editor { get; }
    public int MaxLength { get; set; }
    public event EventHandler? TextChanged;

    public string? Text
    {
        get => Editor.Text;
        set { if (!string.Equals(Editor.Text ?? "", value ?? "", StringComparison.Ordinal)) Editor.Text = value ?? ""; }
    }

    public string? PlaceholderText { get => _hint.Text; set => _hint.Text = value; }
    public bool IsReadOnly { get => Editor.IsReadOnly; set => Editor.IsReadOnly = value; }
    public int CaretIndex { get => Editor.CaretOffset; set => Editor.CaretOffset = Math.Clamp(value, 0, Editor.Document.TextLength); }
    public IReadOnlyList<SpellingIssue> SpellingIssues => _spelling.Issues;
    public void SelectAll() => Editor.SelectAll();
    public void SetAutomationName(string name) { AutomationProperties.SetName(this, name); AutomationProperties.SetName(Editor.TextArea, name); }

    /// <summary>Moves keyboard focus into the text.</summary>
    public bool Focus() => Editor.TextArea.Focus();

    /// <summary>The control that actually receives keyboard focus, for callers that choose a focus target.</summary>
    public Control FocusTarget => Editor.TextArea;

    /// <summary>Lets callers disable the spell check wavy lines for tests or a language the person does not use.</summary>
    internal Func<string, CancellationToken, IReadOnlyList<SpellingIssue>> SpellCheck { get; set; } = (text, token) => WindowsSpellChecker.Check(text, token);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        TypographyChanged += ApplyTypographyAndSpelling;
        ApplyTypography();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        TypographyChanged -= ApplyTypographyAndSpelling;
        _spellRun?.Cancel();
        base.OnDetachedFromVisualTree(e);
    }

    private void ApplyTypographyAndSpelling() { ApplyTypography(); CheckSpelling(); }

    private void ApplyTypography()
    {
        if (_family is not null) Editor.FontFamily = _family;
        if (_size > 0) Editor.FontSize = _size;
    }

    private void OnEditorTextChanged(object? sender, EventArgs e)
    {
        if (_truncating) return;
        var length = Editor.Document.TextLength;
        _hint.IsVisible = length == 0;
        if (MaxLength > 0 && length > MaxLength)
        {
            _truncating = true;
            try { Editor.Document.Remove(MaxLength, length - MaxLength); }
            finally { _truncating = false; }
        }
        TextChanged?.Invoke(this, EventArgs.Empty);
        CheckSpelling();
    }

    private async void CheckSpelling()
    {
        _spellRun?.Cancel();
        var text = Editor.Text ?? "";
        if (!_spellCheck || _spellUnavailable || !OperatingSystem.IsWindows() || text.Trim().Length == 0 || IsReadOnly) { SetSquiggles([]); return; }
        using var run = new CancellationTokenSource();
        _spellRun = run;
        try
        {
            await Task.Delay(120, run.Token);
            var issues = await Task.Run(() => SpellCheck(text, run.Token), run.Token);
            if (run.IsCancellationRequested) return;
            SetSquiggles(issues);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is PlatformNotSupportedException or NotSupportedException or System.Runtime.InteropServices.COMException or InvalidCastException or TypeLoadException or FileNotFoundException)
        { if (!run.IsCancellationRequested) { _spellUnavailable = true; SetSquiggles([]); } }
        finally { if (ReferenceEquals(_spellRun, run)) _spellRun = null; }
    }

    private void SetSquiggles(IReadOnlyList<SpellingIssue> issues)
    {
        _spelling.Issues = issues;
        Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    /// <summary>Right-click: spelling suggestions for the word under the pointer, then the usual edit commands.</summary>
    private void BuildMenu()
    {
        var menu = new ContextMenu();
        Editor.TextArea.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(Editor.TextArea).Properties.IsRightButtonPressed) return;
            if (Editor.GetPositionFromPoint(e.GetPosition(Editor)) is { } position && Editor.SelectionLength == 0)
                Editor.CaretOffset = Editor.Document.GetOffset(position.Location);
        };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var caret = Editor.CaretOffset;
            var issue = _spelling.Issues.FirstOrDefault(i => caret >= i.Start && caret <= i.Start + i.Length && i.Start + i.Length <= Editor.Document.TextLength);
            if (issue is not null)
            {
                if (issue.Suggestions.Count == 0) menu.Items.Add(new MenuItem { Icon = MenuIconExtension.Create("text_proofing_tools"), Header = "No Suggestions for " + issue.Word, IsEnabled = false });
                foreach (var suggestion in issue.Suggestions)
                {
                    var item = new MenuItem { Icon = MenuIconExtension.Create("text_proofing_tools"), Header = suggestion.Length == 0 ? "Remove Repeated Word" : suggestion };
                    item.Click += (_, _) => Editor.Document.Replace(issue.Start, issue.Length, suggestion);
                    menu.Items.Add(item);
                }
                menu.Items.Add(new Separator());
            }
            var hasSelection = Editor.SelectionLength > 0;
            var cut = new MenuItem { Icon = MenuIconExtension.Create("cut"), Header = "Cut", InputGesture = new KeyGesture(Key.X, KeyModifiers.Control), IsEnabled = hasSelection && !IsReadOnly }; cut.Click += (_, _) => Editor.Cut();
            var copy = new MenuItem { Icon = MenuIconExtension.Create("copy"), Header = "Copy", InputGesture = new KeyGesture(Key.C, KeyModifiers.Control), IsEnabled = hasSelection }; copy.Click += (_, _) => Editor.Copy();
            var paste = new MenuItem { Icon = MenuIconExtension.Create("clipboard_paste"), Header = "Paste", InputGesture = new KeyGesture(Key.V, KeyModifiers.Control), IsEnabled = !IsReadOnly }; paste.Click += (_, _) => Editor.Paste();
            var all = new MenuItem { Icon = MenuIconExtension.Create("select_all_on"), Header = "Select All", InputGesture = new KeyGesture(Key.A, KeyModifiers.Control) }; all.Click += (_, _) => Editor.SelectAll();
            menu.Items.Add(cut); menu.Items.Add(copy); menu.Items.Add(paste); menu.Items.Add(new Separator()); menu.Items.Add(all);
        };
        Editor.ContextMenu = menu;
    }
}
