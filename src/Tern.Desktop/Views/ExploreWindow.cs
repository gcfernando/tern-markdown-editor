using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Tern.App;
using Tern.App.AI;
using Tern.App.Explore;
using Tern.App.Shell;
using Tern.Desktop.Services;
using Tern.Desktop.Themes;

namespace Tern.Desktop.Views;

/// <summary>What the Explore wizard needs from the main window, so the wizard never reaches into it.</summary>
internal sealed record ExploreHost(IReadOnlyList<WorkspaceSession> Open, WorkspaceSession Workspace, string HereFolder, string HereLabel,
    AIWorkspaceService Ai, Func<string, int, Task> OpenFile, Func<WorkspaceSession, Task> TurnOffPrivate, bool OfflineMode);

/// <summary>One result row. The modified time is read once, in the background, so filtering never touches the disk.</summary>
internal sealed record ExploreRow(ExploreResult Result, DateTime ModifiedUtc)
{
    public string Path => Result.Candidate.Path;
    public string Kind => ExploreWindow.KindOf(Result.Candidate.Path);
}

/// <summary>
/// Four-step wizard: Question, Scope and AI, Review, Results. Tern's index answers first; the AI only expands terms
/// and re-ranks the top candidates, so results are on screen before any AI call returns.
/// </summary>
internal sealed class ExploreWindow : Window
{
    private const int MaxOpen = 50;
    private readonly ConcurrentDictionary<string, ExploreAnswer> _rankings = new();
    private static readonly string[] Steps = ["Question", "Scope and AI", "Review", "Results"];
    private static readonly string[] Kinds = ["All types", "Markdown", "Text", "Code"];
    private static readonly string[] Ages = ["Any time", "Last 24 hours", "Last 7 days", "Last 30 days"];

    private readonly ExploreHost _host;
    private readonly ContentControl _steps = new();
    private readonly Button _back = new() { Content = "Back" };
    private readonly Button _startOver = new() { Content = "Start over", IsVisible = false };
    private readonly Button _next = new() { Content = "Next", Classes = { "accent" } };
    private readonly Button _cancel = new() { Content = "Cancel", IsCancel = true };
    private readonly DialogActions _actions;
    private int _questionLimit;
    private readonly ProseBox _question = new()
    {
        MinHeight = 160, VerticalAlignment = VerticalAlignment.Stretch,
        PlaceholderText = "For example: What did we decide about the Q3 launch budget, and who approved it?",
    };
    private readonly TextBlock _questionCount = GuideParts.Caption("");
    private readonly Button _clearSelection = new() { Content = "Clear all", IsEnabled = false };
    private readonly ComboBox _connections = new()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "No AI connection saved",
        ItemTemplate = new FuncDataTemplate<WorkspaceConnection>((c, _) => new TextBlock { Text = c is null ? "" : c.Name + " · " + c.Capabilities, TextTrimming = TextTrimming.CharacterEllipsis }),
    };
    private readonly TextBlock _stepUnderstand = GuideParts.Body("");
    private readonly TextBlock _stepSearch = GuideParts.Body("");
    private readonly TextBlock _stepRank = GuideParts.Body("");
    private readonly TextBlock _stepAnswer = GuideParts.Body("");
    private readonly StackPanel _stepList = new() { Spacing = 4 };
    private readonly TextBlock _sendDetail = GuideParts.Body("");
    private readonly MessageBar _questionNote = new(followText: false);
    private readonly RadioButton _whole = new() { GroupName = "scope", IsChecked = true };
    private readonly RadioButton _here = new() { GroupName = "scope" };
    private readonly RadioButton _picked = new() { GroupName = "scope" };
    private readonly TextBox _folder = new() { IsReadOnly = true, PlaceholderText = "Choose a folder with the … button", MinHeight = 40 };
    private readonly Button _browse = new() { Content = "…", MinWidth = 44, MinHeight = 40 };
    private readonly MessageBar _scopeNote = new();
    private readonly MessageBar _aiNote = new();
    private readonly Button _turnOff = new() { Content = "Turn off Private…", IsVisible = false };
    private readonly TextBlock _aiCaption = GuideParts.Body("");
    private readonly TextBlock _indexCaption = GuideParts.Caption("");
    private readonly CheckBox _consent = new();
    private readonly MessageBar _consentNote = new();
    private readonly TextBlock _summary = GuideParts.Body("");
    private readonly MessageBar _banner = new();
    private readonly TextBlock _status = GuideParts.Body("");
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, IsVisible = false };
    private readonly SelectableTextBlock _answer = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _answerCard;
    private readonly ComboBox _kind = new() { ItemsSource = Kinds, SelectedIndex = 0, MinWidth = 140 };
    private readonly ComboBox _age = new() { ItemsSource = Ages, SelectedIndex = 0, MinWidth = 150 };
    private readonly TextBox _folderFilter = new() { PlaceholderText = "Folder or file name contains…", MinWidth = 220 };
    private readonly Button _selectAll = new() { Content = "Select all" };
    private readonly Button _openSelected = new() { Content = "Open selected (0)", IsEnabled = false };
    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple | SelectionMode.Toggle };
    private readonly TextBlock _empty = GuideParts.Body("");
    private readonly StackPanel _noResults = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 560, IsVisible = false, Spacing = 10 };
    private readonly TextBlock _noTerms = GuideParts.Caption("");
    private bool _searchDone;
    private readonly TextBlock _tip = GuideParts.Caption("");
    private readonly Control[] _pages;
    private readonly Grid _results = new() { RowDefinitions = new("Auto,Auto,Auto,Auto,Auto,*") };
    private readonly Button _clear = new() { Content = "Reset filters", IsEnabled = false };
    private readonly TextBlock _shownCount = GuideParts.Caption("");
    private readonly ScrollViewer _pageScroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

    private int _page;
    private ExploreTarget[] _targets = [];
    private CancellationTokenSource? _run;
    private ExploreRow[] _rows = [];
    private Dictionary<string, DateTime> _modified = new(StringComparer.OrdinalIgnoreCase);
    private bool _closed;

    public ExploreWindow(ExploreHost host)
    {
        _host = host;
        DialogParts.Setup(this, "Explore your notes", 940, 1100, DialogGuidance.Explore, stableViewport: true, sizeFamily: DialogSizeFamily.Explore);
        CanMaximize = true; CanMinimize = false;
        Classes.Add("ai-connection-wizard");
        this[!FontSizeProperty] = GuideParts.Font("Body").ToBinding(); MinWidth = 640; MinHeight = 520;
        AutomationProperties.SetName(_question, "Your question");
        AutomationProperties.SetName(_connections, "AI connection");
        var writable = _host.Ai.Connections.Where(c => c.CanWrite).ToArray();
        _connections.ItemsSource = writable;
        _connections.SelectedItem = _host.Ai.SelectedConnection is { CanWrite: true } current && writable.Contains(current) ? current : null;
        _connections.IsEnabled = writable.Length > 0;
        UpdateQuestionLimit();
        _stepList.Children.Add(_stepUnderstand); _stepList.Children.Add(_stepSearch); _stepList.Children.Add(_stepRank); _stepList.Children.Add(_stepAnswer);
        AutomationProperties.SetName(_folder, "Selected folder");
        AutomationProperties.SetName(_browse, "Choose folder");
        AutomationProperties.SetName(_list, "Ranked results");
        _whole.Content = "Everything in this workspace, including nested folders and workspaces";
        _here.Content = "Only the folder I am in";
        _picked.Content = "A folder I choose";
        _consent.IsChecked = true;
        AutomationProperties.SetName(_startOver, "Start over from the first screen");
        _actions = GuideParts.Actions(_next, _cancel, _back, _startOver);
        _actions.Leading = [_back, _startOver]; _actions.Refresh();

        _answerCard = Section("Short answer", new ScrollViewer { Content = _answer, MaxHeight = 140, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }, true);
        _answerCard.IsVisible = false;
        _list.ItemTemplate = new FuncDataTemplate<ExploreRow>((row, _) => RowView(row), true);
        _list.SelectionChanged += (_, _) => UpdateOpenButtons();
        _empty.IsVisible = false;

        _pages = [QuestionPage(), ScopePage(), ReviewPage(), ResultsPage()];
        var pageStack = new StackPanel();
        for (var i = 1; i < 3; i++) pageStack.Children.Add(_pages[i]);
        _pageScroll.Content = pageStack;
        var body = new Grid();
        body.Children.Add(_pages[0]); body.Children.Add(_pageScroll); body.Children.Add(_pages[3]);
        Content = GuideParts.Frame(GuideParts.Vertical(GuideParts.Title("Explore your notes"), _steps), body, _actions);
        _question.TextChanged += (_, _) =>
        {
            _questionNote.Clear();
            UpdateQuestionLimit();
            Refresh();
        };
        _connections.SelectionChanged += (_, _) => { UpdateQuestionLimit(); ScopeChanged(); if (_page == 2) ReviewChanged(); };
        _whole.IsCheckedChanged += (_, _) => ScopeChanged();
        _here.IsCheckedChanged += (_, _) => ScopeChanged();
        _picked.IsCheckedChanged += (_, _) => ScopeChanged();
        _consent.IsCheckedChanged += (_, _) => ReviewChanged();
        _browse.Click += async (_, _) => await BrowseAsync();
        _turnOff.Click += async (_, _) =>
        {
            if (CurrentTargets().FirstOrDefault(t => t.Session.IsPrivate)?.Session is { } session)
            { Close(); await _host.TurnOffPrivate(session); }
        };
        _next.Click += async (_, _) => await NextAsync();
        _back.Click += (_, _) => { StopRun(); Show(_page - 1); };
        _startOver.Click += (_, _) => { StopRun(); Show(0); };
        _cancel.Click += (_, _) => Close();
        _kind.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.SelectingItemsControl.SelectedIndexProperty) ApplyFilters(); };
        _age.PropertyChanged += (_, e) => { if (e.Property == Avalonia.Controls.Primitives.SelectingItemsControl.SelectedIndexProperty) ApplyFilters(); };
        _folderFilter.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) ApplyFilters(); };
        _clear.Click += (_, _) => { _kind.SelectedIndex = _age.SelectedIndex = 0; _folderFilter.Text = ""; ApplyFilters(); };
        _clearSelection.Click += (_, _) => _list.SelectedItems?.Clear();
        _selectAll.Click += (_, _) =>
        {
            _list.SelectedItems?.Clear();
            foreach (var row in _list.ItemsSource?.Cast<ExploreRow>().Take(MaxOpen) ?? []) _list.SelectedItems?.Add(row);
        };
        _openSelected.Click += async (_, _) => await OpenManyAsync(_list.SelectedItems?.OfType<ExploreRow>().Take(MaxOpen).ToArray() ?? []);
        host.Ai.Reloaded += ConnectionsChanged;
        Closed += (_, _) => { host.Ai.Reloaded -= ConnectionsChanged; _closed = true; StopRun(); };
        ScopeChanged();
        Show(0);
    }

    internal static string KindOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".md" or ".markdown" or ".mdx" => "Markdown",
        ".txt" or ".text" or ".log" or ".rst" => "Text",
        _ => "Code",
    };

    private static void Cancel<T>(IObservable<T> source, Action action) =>
        source.Subscribe(new Avalonia.Reactive.AnonymousObserver<T>(_ => action()));

    // ---- pages -------------------------------------------------------------------------------------------------

    /// <summary>A card whose body can be folded away. Only the cards a person needs right now start open.</summary>
    private static Border Section(string title, Control content, bool expanded)
    {
        var details = GuideParts.Details(title, content);
        details.IsExpanded = expanded; details.HeaderTemplate = null;
        details.Header = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        return GuideParts.Card(details);
    }

    private ScrollViewer QuestionPage()
    {
        var editor = _question;
        var intro = GuideParts.Body("Ask in your own words, the way you would ask a colleague. Tern searches first, so you see files straight away.");
        var footer = GuideParts.Vertical(_questionCount, _questionNote);
        var inner = new Grid { RowDefinitions = new("Auto,Auto,*,Auto") };
        inner[!Grid.RowSpacingProperty] = GuideParts.Space(8).ToBinding();
        var heading = new TextBlock { Text = "What do you want to find?", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        Grid.SetRow(intro, 1); Grid.SetRow(editor, 2); Grid.SetRow(footer, 3);
        inner.Children.Add(heading); inner.Children.Add(intro); inner.Children.Add(editor); inner.Children.Add(footer);
        var first = GuideParts.Card(inner);
        first.VerticalAlignment = VerticalAlignment.Stretch;
        var how = Section("How Explore your notes works", GuideParts.Vertical(
            GuideParts.Body("1  Tern searches its local index of your Markdown, text and code files."),
            GuideParts.Body("2  Your AI connection ranks the best matches and writes a short cited answer.")), false);
        var tips = Section("Tips for better results", GuideParts.Vertical(
            GuideParts.Body("• Name the thing you remember: a person, a project, a date, a decision."),
            GuideParts.Body("• Short and specific beats long: “pricing decision Q3” works well."),
            GuideParts.Body("• You can ask a question: “Where did we agree the launch date?”"),
            GuideParts.Caption("Next: choose where to look and which AI to use. Nothing is sent anywhere yet.")), false);
        var page = new Grid { RowDefinitions = new("*,Auto,Auto") };
        page[!Grid.RowSpacingProperty] = GuideParts.Space(8).ToBinding();
        Grid.SetRow(how, 1); Grid.SetRow(tips, 2);
        page.Children.Add(first); page.Children.Add(how); page.Children.Add(tips);
        var scroll = new ScrollViewer { Content = page, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        // The page fills the visible area (so the question box grows) and scrolls only when the window is too short.
        scroll.SizeChanged += (_, e) => page.MinHeight = e.NewSize.Height;
        return scroll;
    }

    private StackPanel ScopePage()
    {
        var pick = new Grid { ColumnDefinitions = new("*,Auto") };
        pick[!Grid.ColumnSpacingProperty] = GuideParts.Space(8).ToBinding();
        Grid.SetColumn(_browse, 1);
        pick.Children.Add(_folder); pick.Children.Add(_browse);
        var here = Section("You are here", GuideParts.Vertical(GuideParts.Body(_host.HereLabel),
            GuideParts.Caption("Workspace: " + _host.Workspace.Root)), true);
        var scope = Section("Where should Tern look?", GuideParts.Vertical(_whole, _here, _picked, pick, _scopeNote,
            GuideParts.Caption("A workspace can hold folders, and folders can hold other workspaces. The first option covers all of them."), _indexCaption), true);
        var ai = Section("Which AI will help?", GuideParts.Vertical(
            GuideParts.Caption("AI connection"), _connections, _aiCaption, _aiNote, _turnOff,
            GuideParts.Caption("Explore can request extra search terms, rank files and answer from excerpts. Review model assignments in Edit → Settings → AI connections.")), true);
        return GuideParts.Vertical(here, scope, ai);
    }

    private StackPanel ReviewPage() => GuideParts.Vertical(
        Section("Review before searching", _summary, true),
        Section("What Tern will send", GuideParts.Vertical(_sendDetail, _consent, _consentNote), true),
        GuideParts.Caption("Choose Next to search. Local results appear immediately; the AI ranking joins them a moment later."));

    private Grid ResultsPage()
    {
        var filters = new WrapPanel { Orientation = Orientation.Horizontal, [!WrapPanel.ItemSpacingProperty] = GuideParts.Space(8).ToBinding(), [!WrapPanel.LineSpacingProperty] = GuideParts.Space(8).ToBinding() };
        filters.Children.Add(_kind); filters.Children.Add(_age); filters.Children.Add(_folderFilter); filters.Children.Add(_clear);
        AutomationProperties.SetName(_kind, "Filter by type"); AutomationProperties.SetName(_age, "Filter by modified time"); AutomationProperties.SetName(_folderFilter, "Filter by folder");
        var actions = new Grid { ColumnDefinitions = new("*,Auto,Auto,Auto") };
        actions[!Grid.ColumnSpacingProperty] = GuideParts.Space(8).ToBinding();
        _shownCount.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_selectAll, 1); Grid.SetColumn(_clearSelection, 2); Grid.SetColumn(_openSelected, 3);
        actions.Children.Add(_shownCount); actions.Children.Add(_selectAll); actions.Children.Add(_clearSelection); actions.Children.Add(_openSelected);
        var head = GuideParts.Vertical(_status, _stepList, _progress, _banner);
        var tipHost = GuideParts.Details("How to select and open files", _tip);
        Grid.SetRow(head, 0);
        Grid.SetRow(_answerCard, 1);
        Grid.SetRow(filters, 2);
        Grid.SetRow(actions, 3);
        Grid.SetRow(tipHost, 4);
        var listHost = new Grid();
        listHost.Children.Add(_list); listHost.Children.Add(_empty); listHost.Children.Add(BuildNoResults());
        _empty.HorizontalAlignment = HorizontalAlignment.Center; _empty.VerticalAlignment = VerticalAlignment.Center; _empty.TextAlignment = TextAlignment.Center;
        Grid.SetRow(listHost, 5);
        _results[!Grid.RowSpacingProperty] = GuideParts.Space(8).ToBinding();
        _results.Children.Add(head); _results.Children.Add(_answerCard); _results.Children.Add(filters); _results.Children.Add(actions); _results.Children.Add(tipHost); _results.Children.Add(listHost);
        _tip.Text = "Click a row to select it, Ctrl-click to select several, then Open selected. Each file opens in its own tab (up to 50 at once). Use Open on a row to open just that file.";
        return _results;
    }

    private StackPanel BuildNoResults()
    {
        var change = new Button { Content = "Change my question", Classes = { "accent" } };
        var scope = new Button { Content = "Change where to look" };
        change.Click += (_, _) => Show(0);
        scope.Click += (_, _) => Show(1);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(change); buttons.Children.Add(scope);
        var title = new TextBlock { Text = "No notes matched your question", FontSize = 18, FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var tips = GuideParts.Body("Nothing is wrong. Tern looked through the files you chose and none contained your words.\n\n• Use fewer or simpler words, such as a name or a topic.\n• Check the spelling (red underlines show possible mistakes).\n• Choose a wider scope, for example your whole workspace.\n• If the index is still building, wait a moment and search again.");
        tips.TextWrapping = TextWrapping.Wrap;
        _noTerms.TextWrapping = TextWrapping.Wrap; _noTerms.TextAlignment = TextAlignment.Center;
        _noResults.Children.Add(title); _noResults.Children.Add(_noTerms); _noResults.Children.Add(tips); _noResults.Children.Add(buttons);
        return _noResults;
    }

    private void UpdateEmpty()
    {
        var idle = !_progress.IsVisible;
        _noResults.IsVisible = _rows.Length == 0 && _searchDone && idle;
        _empty.IsVisible = _rows.Length > 0 && _list.ItemsSource is Array { Length: 0 } && idle;
        if (_noResults.IsVisible) _noTerms.Text = _terms.Count == 0 ? "" : "Words searched: " + string.Join(", ", _terms);
    }

    private IReadOnlyList<string> _terms = [];

    /// <summary>Shows the excerpt with the words that matched in bold accent colour, so every result carries its own proof.</summary>
    private void Highlight(TextBlock block, string text, IReadOnlyList<string> terms)
    {
        var accent = this.TryFindResource(ThemeManager.Accent, ActualThemeVariant, out var found) && found is IBrush brush ? brush : null;
        var valid = terms.Where(t => t.Length > 0).Select(System.Text.RegularExpressions.Regex.Escape).ToArray();
        if (valid.Length == 0) { block.Text = text; return; }
        var pattern = new System.Text.RegularExpressions.Regex(@"(?<![\p{L}\p{N}])(?:" + string.Join('|', valid) + @")\p{L}*", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        var last = 0;
        try
        {
            foreach (System.Text.RegularExpressions.Match m in pattern.Matches(text))
            {
                if (m.Index > last) block.Inlines!.Add(new Avalonia.Controls.Documents.Run(text[last..m.Index]));
                var run = new Avalonia.Controls.Documents.Run(m.Value) { FontWeight = FontWeight.Bold };
                if (accent is not null) run.Foreground = accent;
                block.Inlines!.Add(run);
                last = m.Index + m.Length;
            }
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { block.Inlines!.Clear(); block.Text = text; return; }
        if (last < text.Length) block.Inlines!.Add(new Avalonia.Controls.Documents.Run(text[last..]));
    }

    private static string Ago(DateTime utc)
    {
        if (utc <= DateTime.MinValue.AddDays(1)) return "";
        var span = DateTime.UtcNow - utc;
        return span.TotalMinutes < 1 ? "edited just now" : span.TotalHours < 1 ? $"edited {(int)span.TotalMinutes} min ago" : span.TotalDays < 1 ? $"edited {(int)span.TotalHours} h ago"
            : span.TotalDays < 60 ? $"edited {(int)span.TotalDays} days ago" : $"edited {(int)(span.TotalDays / 30)} months ago";
    }

    /// <summary>One result row on a fixed grid: badge, text, Open. Fixed outer columns keep every Open button on the same vertical line.</summary>
    private Border RowView(ExploreRow? row)
    {
        if (row is null) return new Border();
        var c = row.Result.Candidate;
        var ai = row.Result.Score is not null;
        var tone = ai ? ThemeManager.Accent : ThemeManager.Muted;
        var score = new TextBlock { Text = ai ? row.Result.Score!.Value.ToString(System.Globalization.CultureInfo.CurrentCulture) : c.TermsAsked > 0 ? c.Coverage + "%" : "#" + c.KeywordRank, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, FontSize = 18 };
        score[!TextBlock.ForegroundProperty] = score.GetResourceObservable(tone).ToBinding();
        var label = GuideParts.Caption(ai ? "AI score" : "Keyword");
        label.HorizontalAlignment = HorizontalAlignment.Center; label.TextWrapping = TextWrapping.NoWrap;
        label[!TextBlock.ForegroundProperty] = label.GetResourceObservable(tone).ToBinding();
        var badge = new Border { Child = GuideParts.Vertical(score, label), Padding = new Thickness(6, 8), CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Top, BorderThickness = new Thickness(1) };
        badge[!Border.BackgroundProperty] = badge.GetResourceObservable(ai ? ThemeManager.AccentSoft : ThemeManager.Hover).ToBinding();
        badge[!Border.BorderBrushProperty] = badge.GetResourceObservable(tone).ToBinding();
        var title = new TextBlock { Text = string.IsNullOrWhiteSpace(c.Title) ? System.IO.Path.GetFileName(c.Path) : c.Title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var sourceLabel = row.Result.SourceId is { } sourceId ? $"[{sourceId}] " : "";
        var meta = GuideParts.Caption(sourceLabel + c.RelativePath + (Ago(row.ModifiedUtc) is { Length: > 0 } ago ? "  ·  " + ago : ""));
        meta.TextTrimming = TextTrimming.CharacterEllipsis; meta.MaxLines = 1;
        var snippetText = string.Join(' ', c.Snippet.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var snippet = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis };
        Highlight(snippet, snippetText, _terms);
        var found = c.Words ?? [];
        var proof = GuideParts.Caption("Proof · " + (c.TermsAsked > 0 ? $"{Math.Min(c.Covered, c.TermsAsked)} of {c.TermsAsked} question words found" : "keyword match")
            + (found.Count > 0 ? ": " + string.Join(", ", found) : "") + (c.InTitle ? " · in the title or file name" : "") + (c.Line > 0 ? $" · line {c.Line}" : ""));
        proof.TextTrimming = TextTrimming.CharacterEllipsis; proof.MaxLines = 1;
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(title); text.Children.Add(meta); text.Children.Add(snippet); text.Children.Add(proof);
        if (row.Result.Reason.Length > 0)
        {
            var why = GuideParts.Caption("Why: " + row.Result.Reason);
            why[!TextBlock.ForegroundProperty] = why.GetResourceObservable(ThemeManager.Accent).ToBinding();
            text.Children.Add(why);
        }
        var open = new Button { Content = "Open", MinHeight = 36, MinWidth = 88, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(open, "Open " + c.RelativePath);
        open.Click += async (_, e) => { e.Handled = true; await OpenManyAsync([row]); };
        var grid = new Grid { ColumnDefinitions = new("Auto,84,*,96"), Margin = new Thickness(4, 8) };
        var pick = new CheckBox { VerticalAlignment = VerticalAlignment.Top, MinWidth = 0, Margin = new Thickness(0, 8, 0, 0) };
        pick.Bind(Avalonia.Controls.Primitives.ToggleButton.IsCheckedProperty, new Avalonia.Data.Binding("IsSelected")
        { RelativeSource = new Avalonia.Data.RelativeSource(Avalonia.Data.RelativeSourceMode.FindAncestor) { AncestorType = typeof(ListBoxItem) }, Mode = Avalonia.Data.BindingMode.TwoWay });
        AutomationProperties.SetName(pick, "Select " + c.RelativePath);
        grid[!Grid.ColumnSpacingProperty] = GuideParts.Space(12).ToBinding();
        Grid.SetColumn(badge, 1); Grid.SetColumn(text, 2); Grid.SetColumn(open, 3);
        grid.Children.Add(pick); grid.Children.Add(badge); grid.Children.Add(text); grid.Children.Add(open);
        var frame = new Border { Child = grid, BorderThickness = new Thickness(0, 0, 0, 1) };
        frame[!Border.BorderBrushProperty] = frame.GetResourceObservable(ThemeManager.Border).ToBinding();
        return frame;
    }

    // ---- scope and AI ------------------------------------------------------------------------------------------

    private IReadOnlyList<ExploreTarget> CurrentTargets()
    {
        if (_whole.IsChecked == true) return ExploreScope.WholeWorkspace(_host.Open, _host.Workspace);
        var folder = _here.IsChecked == true ? _host.HereFolder : _folder.Text ?? "";
        return ExploreScope.Resolve(_host.Open, folder) is { } target ? [target] : [];
    }

    private (string Smart, string Fast, string Effort, string Name, ExploreAIPlan Plan, string? Id) Connection()
    {
        var connection = _connections.SelectedItem as WorkspaceConnection;
        if (connection is null) return ("", "", "Automatic", "", new ExploreAIPlan(false, false), null);
        var profile = _host.Ai.Profiles.FirstOrDefault(p => p.Id == connection.Id);
        var smart = profile is null ? connection.Model : profile.Model;
        var fast = profile?.FastModel ?? "";
        var plan = ExploreAIPlan.From(purpose => profile is null ? connection.CanWrite : profile.RouteFor(purpose).Problem is null);
        string effort = profile?.EffortFor(AIPurpose.ExploreRanking) is { Length: > 0 } selected ? selected : "Provider default";
        return (smart, fast, effort, connection.Name, plan, connection.Id);
    }

    private void ScopeChanged()
    {
        _folder.IsEnabled = _browse.IsEnabled = _picked.IsChecked == true;
        var here = ExploreScope.Resolve(_host.Open, _host.HereFolder);
        _here.IsEnabled = here is not null;
        var targets = CurrentTargets();
        if (_picked.IsChecked == true && string.IsNullOrWhiteSpace(_folder.Text)) _scopeNote.Show(MessageTone.Info, "Choose a folder with the … button. It must be inside an open workspace.");
        else if (targets.Count == 0) _scopeNote.Show(MessageTone.Error, "That folder is not inside any open workspace, so Tern cannot search it. Choose a folder inside a workspace you have open.");
        else _scopeNote.Clear();

        var connection = Connection();
        if (_question.Text?.Length > _questionLimit)
            _scopeNote.Show(MessageTone.Info, $"This connection allows {_questionLimit:N0} question characters. Go back to shorten the question or select another connection.");
        _aiCaption.Text = connection.Id is null
            ? "No AI connection is selected. Tern will use local keyword search only."
            : $"Connection: {connection.Name}\nFast model: {(connection.Fast.Length > 0 ? connection.Fast : "not set")} · Smart model: {(connection.Smart.Length > 0 ? connection.Smart : "not set")}\nRanking reasoning: {connection.Effort}";
        var anyPrivate = targets.Any(t => t.Session.IsPrivate);
        _turnOff.IsVisible = anyPrivate && targets.First(t => t.Session.IsPrivate).Session.IsNamedWorkspace;
        if (_host.OfflineMode) _aiNote.Show(MessageTone.Warning, "Offline mode is on, so AI is off. You will get local keyword results.");
        else if (anyPrivate) _aiNote.Show(MessageTone.Warning, "This workspace is Private, so notes are never sent to AI. You can still search with keywords. Turn Private off to use AI.");
        else if (connection.Id is not null && !connection.Plan.CanRank) _aiNote.Show(MessageTone.Warning, "AI ranking is unavailable for this connection. Results are shown in keyword order.");
        else _aiNote.Clear();
        var busy = targets.Where(t => t.Session.ContentReadiness is WorkspaceContentReadiness.Preparing or WorkspaceContentReadiness.Partial).ToArray();
        _indexCaption.Text = (targets.Count > 1 ? $"{targets.Count} workspaces are included (the open one and its nested workspaces). " : "") + (busy.Length == 0 ? "Search index is ready." : "The search index is still building. You can search now; results may be incomplete until it finishes.");
        Refresh();
    }

    private async Task BrowseAsync()
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose a folder to search", AllowMultiple = false });
        if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { Length: > 0 } path) return;
        _folder.Text = path;
        ScopeChanged();
    }

    // ---- navigation --------------------------------------------------------------------------------------------

    private void Show(int page)
    {
        _page = Math.Clamp(page, 0, 3);
        _steps.Content = GuideParts.ConnectionSteps(_page, Steps);
        for (var i = 0; i < 3; i++) _pages[i].IsVisible = i == _page;
        _pageScroll.IsVisible = _page is 1 or 2;
        _results.IsVisible = _page == 3;
        _back.IsVisible = _page > 0;
        _startOver.IsVisible = _page == 3;
        _cancel.IsVisible = _page < 3;
        _next.Content = _page == 3 ? "Close" : "Next";
        if (_page == 2) ReviewChanged();
        Refresh();
        _pageScroll.Offset = default;
        if (IsActive)
        {
            // Programmatic focus must not draw the keyboard focus box around a card's first control.
            Control? target = _page switch { 0 => _question.FocusTarget, 1 => _whole, _ => _next };
            Dispatcher.UIThread.Post(() => target.Focus(_page == 0 ? Avalonia.Input.NavigationMethod.Tab : Avalonia.Input.NavigationMethod.Unspecified), DispatcherPriority.Loaded);
        }
    }

    private void ConnectionsChanged(object? sender, EventArgs args)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => ConnectionsChanged(sender, args)); return; }
        if (_closed) return;
        var before = _connections.SelectedItem as WorkspaceConnection;
        var available = _host.Ai.Connections.Where(c => c.CanWrite).ToArray();
        GuideParts.RefreshConnectionPicker(_connections, available);
        _connections.IsEnabled = available.Length > 0;
        if (before == _connections.SelectedItem as WorkspaceConnection) return;
        StopRun();
        _consent.IsChecked = false;
        Show(Math.Min(_page, 2));
    }

    private void UpdateQuestionLimit()
    {
        using var settings = _host.Ai.RequestSettings((_connections.SelectedItem as WorkspaceConnection)?.Id);
        _questionLimit = AIConfig.Limit("explore.maxQuestion");
        var length = _question.Text?.Length ?? 0;
        // Switching to a smaller limit must preserve the question already typed.
        _question.MaxLength = Math.Max(_questionLimit, length);
        _questionCount.Text = $"{length:N0} / {_questionLimit:N0}";
    }

    private void Refresh()
    {
        _next.IsEnabled = _page switch
        {
            0 => ExploreEngine.ExtractTerms(_question.Text).Count > 0,
            1 => CurrentTargets().Count > 0 && (_question.Text?.Length ?? 0) <= _questionLimit,
            _ => true,
        };
        if (_page == 0 && !_next.IsEnabled && !string.IsNullOrWhiteSpace(_question.Text))
            _questionNote.Show(MessageTone.Info, "Add at least one specific word, such as a name, topic or date.");
    }

    private void ReviewChanged()
    {
        using var settings = _host.Ai.RequestSettings((_connections.SelectedItem as WorkspaceConnection)?.Id);
        var connection = Connection();
        var targets = CurrentTargets();
        var aiPossible = connection.Id is not null && !_host.OfflineMode && !targets.Any(t => t.Session.IsPrivate);
        _consent.IsEnabled = aiPossible && connection.Plan.CanRank;
        if (!_consent.IsEnabled) _consent.IsChecked = false;
        _consent.Content = connection.Id is null ? "Send this to my AI connection" : $"I allow Tern to send this to {connection.Name}";
        var length = (_question.Text ?? "").Trim().Length;
        _sendDetail.Text = $"• Your question ({length:N0} characters)\n• File names, titles and short excerpts (about {AIConfig.Limit("explore.snippetLength"):N0} characters each) of the top {ExploreEngine.RankCandidates} matches\n• No whole files, no Private workspaces, no ignored files";
        var scope = _whole.IsChecked == true ? "Everything in " + _host.Workspace.Root : _here.IsChecked == true ? "The folder you are in: " + _host.HereFolder : "Folder: " + _folder.Text;
        _summary.Text = $"Question: {(_question.Text ?? "").Trim()}\nWhere: {scope}\nAI: {(connection.Id is null ? "none (keyword search only)" : connection.Name)}";
        if (!aiPossible) _consentNote.Show(MessageTone.Info, "AI is not available here, so Tern will run a local keyword search only. Nothing leaves this computer.");
        else if (!connection.Plan.CanRank) _consentNote.Show(MessageTone.Warning, "AI ranking is unavailable for this connection. Tern will search locally and show results in keyword order.");
        else if (_consent.IsChecked == true) _consentNote.Show(MessageTone.Info, $"Tern searches locally first, then your AI ranks up to {ExploreEngine.RankCandidates} matches and writes a short answer.");
        else _consentNote.Show(MessageTone.Info, "Nothing will be sent. Tern will run a local keyword search only and show results in keyword order.");
    }

    private async Task NextAsync()
    {
        if (_page == 3) { Close(); return; }
        if (_page < 2) { Show(_page + 1); return; }
        Show(3);
        await SearchAsync();
    }

    // ---- search ------------------------------------------------------------------------------------------------

    private void StopRun()
    {
        var run = _run; _run = null;
        try { run?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void SetStage(int stage, bool ai, int candidates, int workspaces)
    {
        static string Mark(int stage, int mine) => stage > mine ? "✓  " : stage == mine ? "●  " : "○  ";
        _stepList.IsVisible = stage < 4;
        _stepUnderstand.Text = Mark(stage, 0) + (ai ? "Understanding your question" : "Reading your question");
        _stepSearch.Text = Mark(stage, 1) + (workspaces > 1 ? $"Searching your notes in {workspaces} workspaces" : "Searching your notes") + (candidates > 0 ? $"  ·  {candidates} candidates" : "");
        _stepRank.IsVisible = _stepAnswer.IsVisible = ai;
        _stepRank.Text = Mark(stage, 2) + $"Ranking the best matches with AI (top {ExploreEngine.RankCandidates})";
        _stepAnswer.Text = Mark(stage, 3) + "Writing a short cited answer";
    }

    private async Task SearchAsync()
    {
        StopRun();
        var question = (_question.Text ?? "").Trim();
        var targets = CurrentTargets().ToArray();
        var connection = Connection();
        using var requestSettings = _host.Ai.RequestSettings(connection.Id);
        _terms = ExploreEngine.ExtractTerms(question);
        _targets = targets;
        var useAi = _consent.IsChecked == true && connection.Id is not null && connection.Plan.CanRank && !_host.OfflineMode && !targets.Any(t => t.Session.IsPrivate);
        using var run = new CancellationTokenSource();
        _run = run;
        var token = run.Token;
        _rows = []; _list.ItemsSource = null; _answerCard.IsVisible = false; _empty.IsVisible = false; _noResults.IsVisible = false; _searchDone = false; _banner.Clear();
        _kind.SelectedIndex = _age.SelectedIndex = 0; _folderFilter.Text = "";
        _status.Text = "Searching your notes…"; _progress.IsVisible = true;
        SetStage(1, useAi, 0, targets.Length);
        UpdateOpenButtons();
        try
        {
            var expand = useAi && connection.Plan.CanExpand ? ExpandAsync(connection.Id!, question, token) : Task.FromResult<IReadOnlyList<string>>([]);
            var local = await Task.Run(() => ExploreEngine.KeywordSearch(targets, question, null, ExploreEngine.MaxResults, token), token);
            token.ThrowIfCancellationRequested();
            _terms = local.Terms;
            await ShowResultsAsync(ExploreEngine.Unranked(local.Candidates), local, "Local results ready.");
            SetStage(useAi ? 2 : 4, useAi, local.Candidates.Count, targets.Length);
            if (!useAi) { Finish(local, connection, targets, false); return; }

            var extra = await expand;
            token.ThrowIfCancellationRequested();
            if (extra.Except(local.Terms, StringComparer.OrdinalIgnoreCase).Any())
            {
                local = await Task.Run(() => ExploreEngine.KeywordSearch(targets, question, extra, ExploreEngine.MaxResults, token), token);
                token.ThrowIfCancellationRequested();
                _terms = local.Terms;
                await ShowResultsAsync(ExploreEngine.Unranked(local.Candidates), local, "Local results ready.");
            }
            if (local.Candidates.Count == 0) { Finish(local, connection, targets, true); return; }
            _status.Text = $"{local.Candidates.Count} files found. Asking your AI to rank the top {Math.Min(local.Candidates.Count, ExploreEngine.RankCandidates)}…";
            var top = local.Candidates.Take(ExploreEngine.RankCandidates).ToArray();
            var rankRequest = ExploreEngine.BuildRankRequest(question, top);
            var key = connection.Id + "\n" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(rankRequest.Text + "\n" + string.Join('\n', top.Select(candidate => candidate.Path)))));
            if (!_rankings.TryGetValue(key, out var answer))
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(TimeSpan.FromSeconds(AIConfig.Limit("explore.rankSeconds")));
                try
                {
                    var reply = await _host.Ai.SendAsync(connection.Id!, rankRequest, limit.Token);
                    answer = ExploreEngine.ParseRanking(reply, top);
                    if (_rankings.Count >= AIConfig.Limit("explore.cacheEntries")) _rankings.Clear();
                    _rankings[key] = answer;
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                { throw new TimeoutException(AIConfig.Message("err.mcpTooSlow")); }
            }
            token.ThrowIfCancellationRequested();
            var ranked = answer.Ranked.Concat(ExploreEngine.Unranked(local.Candidates.Skip(top.Length))).ToArray();
            await ShowResultsAsync(ranked, local, "");
            if (!string.IsNullOrWhiteSpace(answer.Answer)) { _answer.Text = answer.Answer; _answerCard.IsVisible = true; }
            Finish(local, connection, targets, true);
        }
        catch (OperationCanceledException) { if (!_closed && ReferenceEquals(_run, run)) { _progress.IsVisible = false; _stepList.IsVisible = false; _status.Text = "Search canceled."; } }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or System.Text.Json.JsonException or UnauthorizedAccessException or AIServiceException)
        {
            if (_closed) return;
            _progress.IsVisible = false; _stepList.IsVisible = false;
            _status.Text = _rows.Length == 0 ? "The search could not finish." : $"{_rows.Length} files found, in keyword order.";
            _banner.Show(MessageTone.Error, "The AI could not rank these results. " + (ex is System.Text.Json.JsonException ? "Its answer was not in the expected format." : UserProblem.Plain(ex)) + " Showing keyword results instead. Choose Back, then Next to try again.");
        }
        finally { if (ReferenceEquals(_run, run)) _run = null; }
    }

    private async Task<IReadOnlyList<string>> ExpandAsync(string profileId, string question, CancellationToken token)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(TimeSpan.FromSeconds(AIConfig.Limit("explore.expandSeconds")));
            return ExploreEngine.ParseTerms(await _host.Ai.SendAsync(profileId, ExploreEngine.BuildExpandRequest(question), limit.Token));
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or System.Text.Json.JsonException or AIServiceException) { token.ThrowIfCancellationRequested(); return []; }
    }

    private async Task ShowResultsAsync(IReadOnlyList<ExploreResult> results, ExploreSearch local, string status)
    {
        var known = _modified;
        var rows = await Task.Run(() =>
        {
            foreach (var r in results)
                if (!known.ContainsKey(r.Candidate.Path))
                {
                    try { known[r.Candidate.Path] = File.GetLastWriteTimeUtc(r.Candidate.Path); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { known[r.Candidate.Path] = DateTime.MinValue; }
                }
            return results.Select(r => new ExploreRow(r, known[r.Candidate.Path])).ToArray();
        });
        if (_closed) return;
        _rows = rows;
        ApplyFilters();
        if (status.Length > 0) _status.Text = rows.Length == 0 ? status : $"{rows.Length} files found. {status}";
    }

    private void Finish(ExploreSearch local, (string Smart, string Fast, string Effort, string Name, ExploreAIPlan Plan, string? Id) connection, ExploreTarget[] targets, bool ranked)
    {
        _progress.IsVisible = false; _stepList.IsVisible = false;
        var count = _rows.Length;
        var scored = _rows.Any(r => r.Result.Score is not null);
        _status.Text = count == 0 ? "No files matched." : ranked && scored ? $"{count} files found, most relevant first." : $"{count} files found, in keyword order.";
        var building = targets.Any(t => t.Session.ContentReadiness is WorkspaceContentReadiness.Preparing or WorkspaceContentReadiness.Partial);
        var skipped = targets.Sum(t => t.Session.IncompleteDocumentCount);
        if (targets.Any(t => t.Session.IsPrivate) && connection.Id is not null)
            _banner.Show(MessageTone.Warning, "This workspace is Private, so AI was not used. Results are in keyword order.");
        else if (_host.OfflineMode)
            _banner.Show(MessageTone.Warning, "Offline mode is on, so AI was not used. Results are in keyword order.");
        else if (connection.Id is null)
            _banner.Show(MessageTone.Warning, "No AI connection is saved, so results are in keyword order. Add one in Edit → Settings → AI connections.");
        else if (!connection.Plan.CanRank)
            _banner.Show(MessageTone.Warning, "AI ranking is unavailable for this connection. Results are in keyword order. Review model compatibility in Edit → Settings → AI connections to rank them.");
        else if (!ranked)
            _banner.Show(MessageTone.Info, "Local keyword search only. Nothing was sent to AI, so results are in keyword order.");
        else if (ranked && count > 0 && !scored)
            _banner.Show(MessageTone.Info, "The AI could not score any of these files for your question, so they are shown in keyword order. Try rewording the question with names, dates or terms that appear in your notes.");
        else if (building)
            _banner.Show(MessageTone.Info, "The search index is still building, so some files may be missing. Search again in a moment for a fuller list.");
        else if (skipped > 0 || local.Warnings.Count > 0)
            _banner.Show(MessageTone.Warning, skipped > 0 ? $"{skipped} files could not be read and were skipped. The rest are shown." : "Some folders could not be searched: " + string.Join(" ", local.Warnings));
        else _banner.Clear();
        if (building && !_banner.IsVisible) _banner.Show(MessageTone.Info, "The search index is still building, so some files may be missing.");
        _searchDone = true; UpdateEmpty();
    }

    // ---- results -----------------------------------------------------------------------------------------------

    private void ApplyFilters()
    {
        var kind = _kind.SelectedIndex > 0 ? Kinds[_kind.SelectedIndex] : null;
        var since = _age.SelectedIndex switch { 1 => DateTime.UtcNow.AddDays(-1), 2 => DateTime.UtcNow.AddDays(-7), 3 => DateTime.UtcNow.AddDays(-30), _ => (DateTime?)null };
        var folder = (_folderFilter.Text ?? "").Trim();
        var view = _rows.Where(r => (kind is null || r.Kind == kind) && (since is null || r.ModifiedUtc >= since)
            && (folder.Length == 0 || r.Result.Candidate.RelativePath.Contains(folder, StringComparison.OrdinalIgnoreCase))).ToArray();
        _list.ItemsSource = view;
        if (_rows.Length > 0 && view.Length == 0) _empty.Text = "No results match these filters.\nClear a filter to see them again.";
        _selectAll.IsEnabled = view.Length > 0;
        var filtered = kind is not null || since is not null || folder.Length > 0;
        _clear.IsEnabled = filtered;
        _shownCount.Text = _rows.Length == 0 ? "" : filtered ? $"Showing {view.Length} of {_rows.Length} files (filters on)" : $"Showing all {_rows.Length} files";
        UpdateOpenButtons();
    }

    private void UpdateOpenButtons()
    {
        var count = _list.SelectedItems?.Count ?? 0;
        _openSelected.Content = count > MaxOpen ? $"Open first {MaxOpen} selected" : $"Open selected ({count})";
        _openSelected.IsEnabled = count > 0;
        _clearSelection.IsEnabled = count > 0;
        UpdateEmpty();
    }

    private async Task OpenManyAsync(ExploreRow[] rows)
    {
        if (rows.Length == 0) return;
        var opened = 0; var missing = 0;
        foreach (var row in rows)
        {
            if (!File.Exists(row.Path)) { missing++; continue; }
            try { await _host.OpenFile(row.Path, row.Result.Candidate.Line); opened++; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { missing++; }
        }
        _status.Text = (opened == 1 ? "Opened 1 file in its own tab." : $"Opened {opened} files, each in its own tab.")
            + (missing > 0 ? $" {missing} could not be opened because they moved or were removed." : "") + " Close this window to read them.";
    }
}
