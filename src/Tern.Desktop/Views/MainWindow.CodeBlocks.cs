using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Tern.App.Commands;
using Tern.App.Documents;
using Tern.App.Editing;
using Tern.Markdown;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    internal Func<Task<string?>>? CodeLanguagePicker { get; set; }
    private bool _choosingCodeLanguage;

    private async Task ToggleTaskAtCaretAsync(int? markerStart = null)
    {
        if (_shown is not { IsReadOnly: false } tab) return;
        var snapshot = tab.Session.GetSnapshot();
        var caret = Editor.CaretOffset;
        var profile = tab.Profile;
        var analysis = CurrentDocumentAnalysis(tab);
        if (analysis is null && snapshot.Text.Length <= DocumentTab.AutomaticAnalysisCharacterLimit)
            analysis = await Task.Run(() => MarkdownAnalyzer.Analyze(snapshot.Text, profile));
        if (_windowClosed || !ReferenceEquals(_shown, tab) || !tab.Session.IsCurrent(snapshot.Revision)
            || tab.IsReadOnly || tab.Profile != profile || caret != Editor.CaretOffset ||
            !CanRunCommand(CommandIds.ToggleTaskAtCaret)) return;
        if (analysis is null)
        {
            _shell.StatusMessage = "Run full analysis for this large note, then toggle the task again.";
            return;
        }
        if (markerStart is int start)
        {
            var task = analysis.Tasks.FirstOrDefault(t => t.Marker.Start == start);
            if (task is null || Editor.SelectionLength != 0) return;
            ContextFor(tab).Buffer.Apply([TaskEdits.Toggle(snapshot.Text, task)]);
            return;
        }
        var result = FormattingService.Execute(CommandIds.ToggleTaskAtCaret, snapshot.Text, caret, 0, analysis);
        if (result is null)
        {
            _shell.StatusMessage = "Place the cursor on a Markdown task line.";
            return;
        }
        ApplyEdit(result);
        Editor.Focus();
        _shell.StatusMessage = "Task toggled.";
    }

    private async void OnSourceTextEntered(object? sender, TextInputEventArgs e)
    {
        if (e.Text is "$" or "$$")
        {
            if (_shown is not { Profile: MarkdownProfile.Extended, IsReadOnly: false } note) return;
            var document = Editor.Document;
            var version = document.Version;
            // TextEntered can run before the editor finishes the caret and selection update.
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => { }, Avalonia.Threading.DispatcherPriority.Background);
            if (_windowClosed || !ReferenceEquals(_shown, note) || !ReferenceEquals(Editor.Document, document)
                || !ReferenceEquals(version, document.Version) || Editor.SelectionLength != 0) return;
            var offset = Editor.CaretOffset;
            if (offset >= 2 && document.GetText(offset - 2, 2) == "$$")
            {
                try { await EditEquationAsync(typedMarker: true); }
                catch (Exception ex) { if (!_windowClosed) _shell.ReportUnexpectedError("Insert equation", ex); }
            }
            return;
        }
        if (e.Text == "[") { TryShowWikiCompletion(); return; }
        if (!_shell.Settings.PromptForTypedCodeFence || e.Text is not ("`" or "```") || _shown is not { IsReadOnly: false } tab || _choosingCodeLanguage) return;
        var caret = Editor.CaretOffset;
        var line = Editor.Document.GetLineByOffset(caret);
        if (caret != line.EndOffset || caret - line.Offset is < 3 or > 6) return;
        var start = caret - 3;
        if (Editor.Document.GetText(start, 3) != "```" ||
            Editor.Document.GetText(line.Offset, start - line.Offset).Any(c => c != ' ')) return;
        var snapshot = tab.Session.GetSnapshot();
        if (snapshot.Text.Length > DocumentTab.AutomaticAnalysisCharacterLimit) return;
        var profile = tab.Profile;
        try
        {
            var analysis = await Task.Run(() => MarkdownAnalyzer.Analyze(snapshot.Text, profile));
            if (ReferenceEquals(_shown, tab) && tab.Session.IsCurrent(snapshot.Revision) && tab.Profile == profile
                && Editor.CaretOffset == caret && analysis.CodeBlocks.Any(block => block.IsFenced && block.Line == line.LineNumber))
                await InsertCodeBlockAsync(start);
        }
        catch (Exception ex) { _shell.ReportUnexpectedError("choose a code language", ex); }
    }

    private async Task InsertCodeBlockAsync(int? typedFence = null)
    {
        if (_choosingCodeLanguage || _windowClosed || _shown is not { IsReadOnly: false } tab) return;
        var snapshot = tab.Session.GetSnapshot();
        var start = typedFence ?? Editor.SelectionStart;
        var length = typedFence.HasValue ? 3 : Editor.SelectionLength;
        var caret = Editor.CaretOffset;
        var selectionStart = Editor.SelectionStart;
        var selectionLength = Editor.SelectionLength;
        var profile = tab.Profile;
        _choosingCodeLanguage = true;
        try
        {
            var language = CodeLanguagePicker is { } picker ? await picker() : await ChooseCodeLanguageAsync();
            if (language is null || _windowClosed || !ReferenceEquals(_shown, tab) || !tab.Session.IsCurrent(snapshot.Revision)
                || tab.Profile != profile || tab.IsReadOnly || caret != Editor.CaretOffset
                || selectionStart != Editor.SelectionStart || selectionLength != Editor.SelectionLength) return;
            ApplyEdit(FormattingService.InsertCodeFence(snapshot.Text, start, length, tab.Session.Format.NewLineText,
                language, typedFence.HasValue));
            Editor.Focus();
        }
        finally { _choosingCodeLanguage = false; }
    }

    internal static AutoCompleteBox CreateCodeLanguagePicker(string source)
    {
        var languages = SearchablePicker.Create("Search or browse languages");
        languages.ItemsSource = FenceLanguages.Labels.Select(label => FenceLanguages.Find(label)!.Name)
            .Append("text").Distinct(StringComparer.Ordinal).Select(FenceLanguages.DisplayLanguage)
            .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        languages.ItemFilter = (query, item) => item is string label &&
            FenceLanguages.SourceLanguage(label) is { } name && FenceLanguages.PickerMatches(name, query?.Trim() ?? "");
        languages.Text = FenceLanguages.DisplayLanguage(source);
        return languages;
    }

    private Task<string?> ChooseCodeLanguageAsync()
    {
        var dialog = new Window();
        DialogParts.Setup(dialog, "Code block language", 460, 300, DialogGuidance.Table, guidance: false, sizeFamily: DialogSizeFamily.CodeLanguage);
        var languages = CreateCodeLanguagePicker("text");
        AutomationProperties.SetName(languages, "Code language");
        var insert = new Button { Content = "Insert code block", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        void Refresh() => insert.IsEnabled = FenceLanguages.SourceLanguage(languages.Text) is not null;
        languages.TextChanged += (_, _) => Refresh();
        Refresh();
        insert.Click += (_, _) =>
        {
            if (FenceLanguages.SourceLanguage(languages.Text) is { } source) dialog.Close(source);
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Opened += (_, _) => languages.Focus();
        dialog.Content = GuideParts.Frame(GuideParts.Title("Code block language"),
            GuideParts.Vertical(GuideParts.Caption("Choose a language for highlighting, or choose text for plain text."), languages),
            GuideParts.Actions(insert, cancel));
        return dialog.ShowDialog<string?>(this);
    }
}
