using Tern.App.Commands;
using Tern.Markdown;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private bool _editingEquation;

    private async Task OpenRenderedEquationAsync(int line)
    {
        try
        {
            var sourceLine = Editor.Document.GetLineByNumber(line);
            var marker = Editor.Document.GetText(sourceLine).IndexOf("$$", StringComparison.Ordinal);
            if (marker < 0) return;
            Editor.Select(sourceLine.Offset + marker, 0);
            await EditEquationAsync(existingOnly: true);
        }
        catch (Exception ex) { if (!_windowClosed) _shell.ReportUnexpectedError("Edit equation", ex); }
    }

    private async Task EditEquationAsync(bool existingOnly = false, bool typedMarker = false)
    {
        if (_editingEquation || _shown is not { Profile: MarkdownProfile.Extended } tab
            || !CanRunCommand(CommandIds.MathEquation)) return;
        _editingEquation = true;
        var savePreferences = false;
        try
        {
            var snapshot = tab.Session.GetSnapshot();
            var start = Editor.SelectionStart;
            var length = Editor.SelectionLength;
            var newline = tab.Session.Format.NewLineText;
            bool Current() => !_windowClosed && ReferenceEquals(tab, _shown) && tab.Session.IsCurrent(snapshot.Revision)
                && tab.Profile == MarkdownProfile.Extended && CanRunCommand(CommandIds.MathEquation)
                && Editor.SelectionStart == start && Editor.SelectionLength == length;
            using var work = new CancellationTokenSource();
            var token = work.Token;
            var target = await Task.Run(() => typedMarker ? EquationEdit.TypedMarker(snapshot.Text, start, token)
                : EquationEdit.Locate(snapshot.Text, start, length, token), token);
            if (target == null || !Current() || existingOnly && !target.Existing) return;
            if (target.Input.Length > Rendering.Mathematics.MathText.MaxLength)
            {
                _shell.StatusMessage = "Select a shorter equation. Math Studio supports up to 10,000 characters.";
                return;
            }
            var preferences = _shell.Settings.GetMathStudioPreferences();
            if (!target.Existing)
                target = target with { Display = typedMarker || preferences.Display, Alignment = preferences.Alignment };
            var studio = new MathStudioWindow(tab.DisplayName, target, preferences, (latex, display, alignment) =>
                Task.Run(() => (target with { Alignment = alignment }).Replace(snapshot.Text, latex, display, newline, token), token));
            studio.Closed += (_, _) => work.Cancel();
            var result = await studio.ShowDialog<EditResult?>(this);
            if (_windowClosed) return;
            if (result != null && !Current())
            {
                _shell.StatusMessage = "The note, style or selection changed. Reopen Math Studio to try again.";
            }
            else if (result != null)
            {
                ApplyEdit(result);
                Editor.Focus();
                _shell.StatusMessage = target.Existing ? "Equation updated." : "Equation inserted.";
            }
            if (preferences != studio.Preferences)
            {
                _shell.Settings.RememberMathStudio(studio.Preferences);
                savePreferences = true;
            }
        }
        finally { _editingEquation = false; }
        if (savePreferences) await _shell.SaveSettingsAsync();
    }
}
