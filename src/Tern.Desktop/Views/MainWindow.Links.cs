using Tern.App.Commands;
using Tern.App.Panels;
using Tern.App.Shell;
using Tern.Domain.Text;
using Tern.Markdown;
using Tern.Workspaces;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    internal Func<string, Task<LinkInput?>>? LinkInputPicker { get; set; }

    private async Task InsertLinkAsync()
    {
        if (_shown is not { IsReadOnly: false } tab) return;
        var snapshot = tab.Session.GetSnapshot();
        var revision = snapshot.Revision;
        var profile = tab.Profile;
        var start = Editor.SelectionStart; var length = Editor.SelectionLength;
        var selectedText = Editor.SelectedText;
        WorkspaceSession? linkWorkspace = null;
        LinkGraph? graph = null;
        long graphRevision = -1;
        IReadOnlyList<WikiLinkCandidate> workspaceNotes = [];
        IReadOnlyList<HeadingInfo> headings = [];
        var sourcePath = tab.FilePath;
        bool SourceMatches() => WorkspacePaths.Comparer.Equals(sourcePath, tab.FilePath);
        bool DocumentMatches() => !_windowClosed && ReferenceEquals(tab, _shown)
            && tab.Session.IsCurrent(revision) && tab.Profile == profile && SourceMatches();
        if (sourcePath is not null && _shell.WorkspaceForPath(sourcePath) is { } currentWorkspace)
        {
            linkWorkspace = currentWorkspace;
            graph = currentWorkspace.Graph;
            graphRevision = graph.Revision;
        }
        if (LinkInputPicker is null)
        {
            var cached = tab.AnalysisRevision == revision && tab.Analysis?.Profile == profile ? tab.Analysis : null;
            if (cached is not null && graph is null)
            {
                headings = cached.Headings;
            }
            else
            {
                var preparationSource = sourcePath;
                var candidateGraph = graph;
                using var preparation = new CancellationTokenSource();
                EventHandler closed = (_, _) => preparation.Cancel();
                Closed += closed;
                try
                {
                    var prepared = await Task.Run(() =>
                    {
                        preparation.Token.ThrowIfCancellationRequested();
                        var currentHeadings = cached?.Headings ?? MarkdownAnalyzer.Analyze(snapshot.Text, profile).Headings;
                        preparation.Token.ThrowIfCancellationRequested();
                        var notes = preparationSource is not null && candidateGraph is not null
                            ? KnowledgeNavigation.WikiLinks(candidateGraph, preparationSource, preparation.Token)
                            : [];
                        return (Headings: currentHeadings, Notes: notes);
                    }, preparation.Token);
                    headings = prepared.Headings;
                    workspaceNotes = prepared.Notes;
                }
                catch (OperationCanceledException) when (preparation.IsCancellationRequested) { return; }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    if (!_windowClosed) _shell.StatusMessage = "Link choices could not be prepared: " + _shell.PlainProblem(ex);
                    return;
                }
                finally { Closed -= closed; }
            }
            if (!DocumentMatches() || Editor.SelectionStart != start || Editor.SelectionLength != length
                || sourcePath is not null && (!ReferenceEquals(_shell.WorkspaceForPath(sourcePath), linkWorkspace)
                    || graph is not null && graph.Revision != graphRevision))
            {
                if (!_windowClosed) _shell.StatusMessage = "The document, selection, or workspace changed while preparing link choices. Insert the link again.";
                return;
            }
        }

        var input = LinkInputPicker is { } picker ? await picker(selectedText)
            : await new InsertLinkWindow(selectedText, sourcePath, headings, async () =>
            {
                if (!DocumentMatches() || sourcePath is not null) return null;
                if (!await _shell.SaveTabAsync(tab) || _windowClosed || !ReferenceEquals(tab, _shown)
                    || !tab.Session.IsCurrent(revision) || tab.Profile != profile || tab.FilePath is null) return null;
                sourcePath = tab.FilePath;
                return sourcePath;
            }, workspaceNotes).ShowDialog<LinkInput?>(this);
        if (input is null) return;
        if (!DocumentMatches() || !CanRunCommand(CommandIds.InsertLink))
        { _shell.StatusMessage = "The document changed while choosing the link. Insert the link again."; return; }
        if (input.IsWiki)
        {
            if (sourcePath is not { } source || linkWorkspace is null || graph is null
                || !ReferenceEquals(_shell.WorkspaceForPath(source), linkWorkspace) || graph.Revision != graphRevision
                || input.Label.Any(c => c is '[' or ']' or '|' || char.IsControl(c))
                || graph.Resolve(source, new LinkInfo(LinkKind.WikiLink, input.Destination, default, 1, input.Destination))
                    is not { Status: LinkStatus.Ok, TargetPath: not null }
                || graph.Revision != graphRevision)
            { _shell.StatusMessage = "The workspace target or link text is no longer valid. Choose the note again."; return; }
            var wiki = "[[" + input.Destination + (input.Label == input.Destination ? "" : "|" + input.Label) + "]]";
            ApplyEdit(new EditResult([new TextEdit(start, length, wiki)], start + wiki.Length, 0));
            return;
        }
        var label = input.Label.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("[", "\\[", StringComparison.Ordinal).Replace("]", "\\]", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
        var destination = input.Destination.Replace(" ", "%20", StringComparison.Ordinal).Replace("(", "%28", StringComparison.Ordinal).Replace(")", "%29", StringComparison.Ordinal).Replace("<", "%3C", StringComparison.Ordinal).Replace(">", "%3E", StringComparison.Ordinal);
        if (destination.Any(char.IsControl) || destination.Length == 0) { _shell.StatusMessage = "Enter a valid link destination."; return; }
        var markdown = $"[{label}]({destination})";
        ApplyEdit(new EditResult([new TextEdit(start, length, markdown)], start + markdown.Length, 0));
    }
}
