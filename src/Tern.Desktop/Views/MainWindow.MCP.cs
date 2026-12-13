using Tern.App.Commands;
using Tern.App.Shell;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private async Task ShowConnectMcpAsync()
    {
        ReloadAIConnections();
        if (ConnectMcpUnavailableReason() is { } reason) { _shell.SetStatus(reason, StatusSeverity.Info); return; }
        var tab = _shown!;
        var snapshot = tab.Session.GetSnapshot();
        var caret = Math.Clamp(Editor.CaretOffset, 0, snapshot.Text.Length);
        var selectionStart = Math.Clamp(Editor.SelectionStart, 0, snapshot.Text.Length);
        var selectionLength = Editor.IsEffectivelyVisible ? Math.Clamp(Editor.SelectionLength, 0, snapshot.Text.Length - selectionStart) : 0;
        var line = Editor.Document.GetLineByOffset(Math.Min(caret, Editor.Document.TextLength)).LineNumber;
        var isPrivate = tab.FilePath is { Length: > 0 } path && _shell.WorkspaceForPath(path)?.IsPrivate == true;
        var servers = _aiWorkspace.Connections.Where(c => ConnectionKinds.IsMcp(c.Kind)).ToArray();
        var preferred = _aiWorkspace.SelectedConnection is { } selected && ConnectionKinds.IsMcp(selected.Kind) ? selected.Id : null;

        bool Apply(MCPAnswer answer, string question, MCPInsertMode mode)
        {
            if (_windowClosed || !_shell.Tabs.Contains(tab) || tab.IsReadOnly) return false;
            var current = tab.Session.GetSnapshot();
            // If the note changed while the wizard ran, the answer is added at the saved position and never replaces text.
            var unchanged = tab.Session.IsCurrent(snapshot.Revision);
            if (!unchanged && mode == MCPInsertMode.ReplaceSelection) mode = MCPInsertMode.Cursor;
            var edit = MCPAnswerEngine.BuildEdit(current.Text, answer.Markdown, mode, caret, selectionStart, selectionLength,
                tab.Session.Format.NewLineText, answer.Server, answer.Tool, DateOnly.FromDateTime(DateTime.Now), question);
            ContextFor(tab).Buffer.Apply([edit]);
            _shell.SetStatus("Answer from " + answer.Server + " added. Undo removes it.", StatusSeverity.Success);
            return true;
        }

        using var runner = new MCPAnswerRunner(_aiWorkspace);
        var host = new MCPConnectHost(_aiWorkspace, servers, preferred, tab.DisplayName, line, selectionLength > 0, isPrivate, _shell.Settings.OfflineMode, Apply,
            (id, token) => Task.Run(() => runner.ListToolsAsync(id, token, prepareForRun: true), token), runner);
        await new MCPConnectWindow(host).ShowDialog(this);
    }
}
