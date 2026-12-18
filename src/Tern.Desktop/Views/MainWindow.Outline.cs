using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaloniaEdit.Folding;
using Tern.App.Commands;
using Tern.App.Documents;
using Tern.Desktop.ViewModels;
using Tern.Markdown;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private FoldingManager? _headingFolds;
    private MarkdownAnalysis? _foldAnalysis;
    private long _outlineCommandGeneration;
    private readonly CancellationTokenSource _analysisReuseLifetime = new();
    internal Func<Task>? BeforeOutlineAnalysis { get; set; }

    /// <summary>Returns the tab's finished analysis for this exact snapshot; null means nothing is ready yet.</summary>
    private static MarkdownAnalysis? TryReuseAnalysis(DocumentTab tab, Tern.Domain.Documents.DocumentSnapshot snapshot, MarkdownProfile profile)
    {
        if (tab.AnalysisRevision == snapshot.Revision && tab.Analysis is { } cached && cached.Profile == profile) return cached;
        return tab.Session.IsCurrent(snapshot.Revision) ? tab.CaptureAnalysisSnapshot(profile)?.TryGetCompleted(profile, snapshot.Text.Length) : null;
    }

    /// <summary>Awaits the tab's in-flight analysis of this exact snapshot instead of parsing again; null on a miss, cancellation or failure so the caller can parse.</summary>
    private async Task<MarkdownAnalysis?> AwaitSharedAnalysisAsync(DocumentTab tab, Tern.Domain.Documents.DocumentSnapshot snapshot, MarkdownProfile profile)
    {
        if (!tab.Session.IsCurrent(snapshot.Revision) || tab.CaptureAnalysisSnapshot(profile) is not { } shared) return null;
        try { return await shared.GetAsync(profile, snapshot.Text.Length, _analysisReuseLifetime.Token); }
        catch (Exception ex) when (ex is OperationCanceledException or ArgumentException or InvalidOperationException or AggregateException) { return null; }
    }

    private async Task<MarkdownAnalysis?> ReuseAnalysisAsync(DocumentTab tab, Tern.Domain.Documents.DocumentSnapshot snapshot, MarkdownProfile profile) =>
        TryReuseAnalysis(tab, snapshot, profile) ?? await AwaitSharedAnalysisAsync(tab, snapshot, profile);
    internal FoldingManager? HeadingFolds => _headingFolds;

    private void DetachHeadingFolds()
    {
        if (_headingFolds is not { } manager) return;
        FoldingManager.Uninstall(manager);
        _headingFolds = null;
        _foldAnalysis = null;
    }

    private void RefreshHeadingFolds()
    {
        if (_shown is not { } tab || CurrentDocumentAnalysis(tab) is not { } analysis) return;
        if (ReferenceEquals(_foldAnalysis, analysis)) return;
        RefreshHeadingFolds(tab, tab.CurrentText, analysis);
    }

    private void RefreshHeadingFolds(DocumentTab tab, string text, MarkdownAnalysis analysis)
    {
        _headingFolds ??= FoldingManager.Install(Editor.TextArea);
        var foldings = analysis.Headings.Select((heading, index) =>
        {
            var start = analysis.Lines.LineEnd(text, heading.Line);
            return new NewFolding(start, OutlineEdits.End(analysis, index, Editor.Document.TextLength)) { Name = "…" };
        }).Where(folding => folding.EndOffset > folding.StartOffset).OrderBy(folding => folding.StartOffset);
        _headingFolds.UpdateFoldings(foldings, -1);
        _foldAnalysis = analysis;
    }

    private async Task ApplyOutlineCommandAsync(string id, int? headingLine = null)
    {
        if (!CanRunCommand(id) || _shown is not { } tab) return;
        var generation = ++_outlineCommandGeneration;
        var caretLine = Editor.TextArea.Caret.Line;
        var snapshot = tab.Session.GetSnapshot();
        var profile = tab.Profile;
        var analysis = TryReuseAnalysis(tab, snapshot, profile);
        if (analysis is null)
        {
            _shell.SetStatus("Preparing the current outline…", Tern.App.Shell.StatusSeverity.Info);
            try
            {
                if (BeforeOutlineAnalysis is { } before) await before();
                analysis = await AwaitSharedAnalysisAsync(tab, snapshot, profile)
                    ?? await Task.Run(() => MarkdownAnalyzer.Analyze(snapshot.Text, profile));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                if (!_windowClosed) _shell.SetStatus("The outline could not be prepared: " + _shell.PlainProblem(ex), Tern.App.Shell.StatusSeverity.Warning);
                return;
            }
            if (generation != _outlineCommandGeneration) return;
            if (_windowClosed || !ReferenceEquals(_shown, tab) || !tab.Session.IsCurrent(snapshot.Revision) || tab.Profile != profile)
            {
                if (!_windowClosed) _shell.SetStatus("The note changed while its outline was being prepared. Run the command again.", Tern.App.Shell.StatusSeverity.Warning);
                return;
            }
        }
        if (generation != _outlineCommandGeneration) return;
        ApplyOutlineCommand(id, headingLine, caretLine, tab, snapshot, analysis);
    }

    private void ApplyOutlineCommand(string id, int? headingLine, int caretLine, DocumentTab tab, Tern.Domain.Documents.DocumentSnapshot snapshot, MarkdownAnalysis analysis)
    {
        if (!CanRunCommand(id) || !ReferenceEquals(_shown, tab) || !tab.Session.IsCurrent(snapshot.Revision) || tab.Profile != analysis.Profile) return;
        var heading = headingLine is { } selected ? analysis.Headings.FirstOrDefault(item => item.Line == selected)
            : analysis.Headings.LastOrDefault(item => item.Line <= caretLine);
        if (heading is null) { _shell.SetStatus("Select a heading in Outline first.", Tern.App.Shell.StatusSeverity.Info); return; }
        if (id == CommandIds.FoldSection)
        {
            RefreshHeadingFolds(tab, snapshot.Text, analysis);
            var start = analysis.Lines.LineEnd(snapshot.Text, heading.Line);
            var folding = _headingFolds?.AllFoldings.FirstOrDefault(item => item.StartOffset == start);
            if (folding is null) { _shell.SetStatus("This heading has no body to fold.", Tern.App.Shell.StatusSeverity.Info); return; }
            Editor.CaretOffset = analysis.Lines.LineStart(heading.Line);
            folding.IsFolded = !folding.IsFolded;
            return;
        }
        var change = id is CommandIds.MoveSectionUp or CommandIds.MoveSectionDown
            ? OutlineEdits.Move(snapshot.Text, analysis, heading.Line, id == CommandIds.MoveSectionDown, tab.Session.Format.NewLineText)
            : OutlineEdits.Shift(snapshot.Text, analysis, heading.Line, id == CommandIds.PromoteSection ? -1 : 1);
        if (change.Refusal is { } reason) { _shell.SetStatus(reason, Tern.App.Shell.StatusSeverity.Info); return; }
        if (!tab.Session.IsCurrent(snapshot.Revision) || !ReferenceEquals(_shown, tab) || tab.IsReadOnly)
        { _shell.SetStatus("The section changed. Select it again before editing.", Tern.App.Shell.StatusSeverity.Warning); return; }
        ContextFor(tab).Buffer.Apply(change.Edits);
        Editor.CaretOffset = Math.Clamp(change.Caret, 0, Editor.Document.TextLength);
    }

    private void OnOutlineContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var row = (e.Source as Control)?.GetSelfAndVisualAncestors().OfType<Control>()
            .Select(control => control.DataContext).OfType<OutlineRow>().FirstOrDefault() ?? OutlineList.SelectedItem as OutlineRow;
        if (row is null || _shown is not { } tab) return;
        OutlineList.SelectedItem = row;
        var revision = tab.Session.Revision;
        var menu = new ContextMenu();
        foreach (var id in new[] { CommandIds.FoldSection, CommandIds.MoveSectionUp, CommandIds.MoveSectionDown, CommandIds.PromoteSection, CommandIds.DemoteSection })
        {
            var item = new MenuItem { Header = _shell.Registry.Commands.Single(command => command.Id == id).Title, IsEnabled = CanRunCommand(id) };
            MenuIconExtension.Apply(item, id);
            item.Click += async (_, _) =>
            {
                if (!ReferenceEquals(tab, _shown) || !tab.Session.IsCurrent(revision))
                { _shell.SetStatus("The section changed. Open its menu again.", Tern.App.Shell.StatusSeverity.Warning); return; }
                await ApplyOutlineCommandAsync(id, row.Line);
            };
            menu.Items.Add(item);
        }
        OutlineList.ContextMenu = menu;
        menu.Open(OutlineList);
        e.Handled = true;
    }
}
