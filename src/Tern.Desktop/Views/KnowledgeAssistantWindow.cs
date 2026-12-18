using Avalonia.Controls;
using Avalonia.Threading;
using Tern.App.Knowledge;
using Tern.App.Shell;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

internal sealed class KnowledgeAssistantWindow : Window
{
    internal KnowledgeAssistantPanel Assistant { get; }
    private bool _closeApproved;
    private bool _closePending;
    private bool _closed;
    private long _approvedRevision;

    internal KnowledgeAssistantWindow(ShellViewModel shell, AIWorkspaceService ai, Func<string, int, Task> open,
        Action<KnowledgeAnswer, string?, Func<bool>, Func<CancellationToken, Task>> review, Func<Task> configure, Func<Task>? openFolder = null, Func<Task>? openSettings = null)
    {
        DialogParts.Setup(this, "Explore your notes", 1120, 1040, DialogGuidance.Connections,
            stableViewport: true, guidance: false, sizeFamily: DialogSizeFamily.KnowledgeAssistant);
        MinHeight = Math.Min(MinHeight, 240);
        CanMaximize = true;
        Assistant = new KnowledgeAssistantPanel(shell, ai, open, review, configure, openFolder, openSettings);
        Content = Assistant;
        Closing += async (_, e) =>
        {
            if (e.Cancel) { _closeApproved = false; return; }
            if (_closeApproved && Assistant.ClosePreparedAt(_approvedRevision)) { _closeApproved = false; return; }
            _closeApproved = false;
            e.Cancel = true;
            if (_closePending) return;
            _closePending = true;
            var scheduled = false;
            try
            {
                if (!await Assistant.FlushPendingAsync() || _closed) return;
                var revision = Assistant.CheckpointRevision;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_closed) return;
                    _closePending = false;
                    if (Assistant.ClosePreparedAt(revision)) { _closeApproved = true; _approvedRevision = revision; }
                    Close();
                });
                scheduled = true;
            }
            catch (Exception ex) { if (!_closed) shell.ReportUnexpectedError("save Explore before closing", ex); }
            finally { if (!scheduled) _closePending = false; }
        };
        Closed += (_, _) => { _closed = true; Assistant.Dispose(); };
    }
}
