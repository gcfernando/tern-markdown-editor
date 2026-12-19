using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.App.Documents;
using Tern.App.Shell;
using Tern.Desktop.Editing;
using Tern.Markdown;
using Tern.PreviewView;
using Tern.Rendering.Resources;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private readonly HybridSourceGenerator _hybridSource = new();
    private MarkdownAnalysis? _hybridAnalysis;
    private (IPointer Pointer, DocumentTab Tab, long Revision, int Start)? _pressedTask;

    private int? TaskMarkerAt(PointerEventArgs e)
    {
        var view = Editor.TextArea.TextView;
        if (e.KeyModifiers != KeyModifiers.None || !view.VisualLinesValid ||
            e.Source is Avalonia.Visual visual && visual.GetSelfAndVisualAncestors().Any(v => v is CheckBox))
            return null;
        var point = e.GetPosition(view);
        if (!new Avalonia.Rect(view.Bounds.Size).Contains(point) ||
            view.GetPositionFloor(point + view.ScrollOffset) is not { } position) return null;

        // Only inspect the three characters under the pointer. The parser verifies the task on release.
        var document = Editor.Document;
        var offset = document.GetOffset(position.Location);
        for (var start = offset; start >= 0 && start >= offset - 2; start--)
        {
            if (start + 3 <= document.TextLength && document.GetCharAt(start) == '[' &&
                document.GetCharAt(start + 1) is ' ' or 'x' or 'X' && document.GetCharAt(start + 2) == ']')
                return start;
        }
        return null;
    }

    private void OnTaskMarkerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressedTask = null;
        if (e.ClickCount == 1 && e.GetCurrentPoint(Editor).Properties.IsLeftButtonPressed &&
            _shown is { IsReadOnly: false } tab && TaskMarkerAt(e) is int start &&
            CanRunCommand(CommandIds.ToggleTaskAtCaret))
            _pressedTask = (e.Pointer, tab, tab.Session.Revision, start);
    }

    private async void OnTaskMarkerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var press = _pressedTask;
        _pressedTask = null;
        if (press is not { } hit || e.InitialPressMouseButton != MouseButton.Left || hit.Pointer != e.Pointer ||
            hit.Tab != _shown || !hit.Tab.Session.IsCurrent(hit.Revision) || Editor.SelectionLength != 0 ||
            TaskMarkerAt(e) != hit.Start || !CanRunCommand(CommandIds.ToggleTaskAtCaret)) return;
        try { await ToggleTaskAtCaretAsync(hit.Start); }
        catch (Exception ex) { if (!_windowClosed) _shell.ReportUnexpectedError("Toggle task", ex); }
    }

    private void RefreshHybridSource(bool force = false)
    {
        var tab = _shown;
        var analysis = tab is null ? null : CurrentDocumentAnalysis(tab);
        var enabled = _shell.Settings.HybridSourceEnabled;
        _colorizer.HybridEnabled = enabled;
        if (_colorizer.UseGfm != (tab?.Profile >= MarkdownProfile.Gfm))
        {
            _colorizer.UseGfm = tab?.Profile >= MarkdownProfile.Gfm;
            force = true;
        }
        if (!force && ReferenceEquals(_hybridAnalysis, analysis)) return;
        _hybridAnalysis = analysis;
        var items = new List<SourceDecoration>();
        if (enabled && analysis is not null && tab is not null)
        {
            var revision = tab.Session.Revision;
            var resolver = new SafeResourceResolver(new ResourceResolverOptions
            {
                DocumentDirectory = Path.GetDirectoryName(tab.FilePath ?? tab.ResourceDocumentPath),
                WorkspaceRoot = WorkspaceRootFor(tab),
                AdditionalImageFiles = tab.LinkedImageFiles,
                MaxImageBytes = 16 * 1024 * 1024,
            });
            foreach (var task in analysis.Tasks)
            {
                items.Add(new(task.Marker.Start, task.Marker.Length, task.Line, () =>
                {
                    var view = Editor.TextArea.TextView;
                    // The run sits on the baseline and takes the width of the three Markdown characters.
                    // A fresh analysis or a caret move can replace this run with ordinary text.
                    var box = new CheckBox
                    {
                        IsChecked = task.Checked, IsEnabled = !tab.IsReadOnly,
                        MinHeight = 0, MinWidth = 0, Height = view.DefaultBaseline,
                        Width = view.WideSpaceWidth * task.Marker.Length, Classes = { "source-task" }
                    };
                    TextBlock.SetBaselineOffset(box, box.Height);
                    AutomationProperties.SetName(box, "Source task: " + task.Text);
                    box.Click += (_, _) =>
                    {
                        if (!_shell.Tabs.Contains(tab) || !ReferenceEquals(_shown, tab) || !tab.Session.IsCurrent(revision)
                            || tab.Profile != analysis.Profile || !CanRunCommand(CommandIds.ToggleTaskAtCaret))
                        {
                            box.IsChecked = task.Checked;
                            _shell.SetStatus("This task changed. Wait a moment, then try again.", StatusSeverity.Warning);
                            return;
                        }
                        ContextFor(tab).Buffer.Apply([TaskEdits.Toggle(tab.CurrentText, task)]);
                    };
                    return box;
                }));
            }
            foreach (var image in analysis.Images.Where(image => image.Range.Length > 0
                && analysis.Lines.LineOf(image.Range.End - 1) == image.Line))
                items.Add(new(image.Range.Start, image.Range.Length, image.Line,
                    () => new SourceImageThumbnail(resolver, image.Destination, image.Alt)));
            _hybridSource.SetContent(items, () => !_windowClosed && _shell.Settings.HybridSourceEnabled
                && ReferenceEquals(tab, _shown) && tab.Session.IsCurrent(revision) && tab.Profile == analysis.Profile);
        }
        else _hybridSource.SetContent([], () => false);
        RefreshHybridCaret();
        Editor.TextArea.TextView.Redraw();
    }

    private void RefreshHybridCaret()
    {
        var previous = _hybridSource.CaretLine;
        var line = Editor.TextArea.Caret.Line;
        _hybridSource.CaretLine = _colorizer.CaretLine = line;
        if (!_shell.Settings.HybridSourceEnabled || previous == line) return;
        foreach (var number in new[] { previous, line }.Where(number => number > 0 && number <= Editor.Document.LineCount))
        {
            var documentLine = Editor.Document.GetLineByNumber(number);
            Editor.TextArea.TextView.Redraw(documentLine.Offset, documentLine.Length);
        }
    }
}
