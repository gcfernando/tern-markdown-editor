using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Tern.Desktop.Services;

namespace Tern.Desktop.Views;

/// <summary>Shows one committed version of a file for reading. It never writes to the file, the index or the repository.</summary>
public sealed class GitVersionWindow : Window
{
    public GitVersionWindow(string name, string versionLabel, string text)
    {
        DialogParts.Setup(this, "Git version — " + name, 820, 600,         DialogGuidance.History,
            sizeFamily: DialogSizeFamily.GitVersion);
        CanMaximize = true; CanMinimize = false;
        var body = new TextBox
        {
            Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"),
        };
        AutomationProperties.SetName(body, "Read-only text of " + versionLabel);
        var close = new Button { Content = "Close", IsCancel = true, IsDefault = true };
        close.Click += (_, _) => Close();
        var lines = text.Count(c => c == '\n') + (text.Length > 0 && !text.EndsWith('\n') ? 1 : 0);
        var status = GitUi.StatusBar(GuideParts.Body($"✓ Read-only copy · {lines:N0} line{(lines == 1 ? "" : "s")}. Your file and the repository were not changed."));
        GitUi.Tint(status, GitUi.Tone.Ok);
        Content = GuideParts.Frame(
            GuideParts.Vertical(GuideParts.Title(name), GuideParts.Caption(versionLabel),
                GitUi.Tip("This is a copy of the committed text. Select text and press Ctrl+C to copy it. Use Close to go back to the history.")),
            body, GuideParts.Vertical(GuideParts.Actions(close), status));
    }
}
