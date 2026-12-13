using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Tern.App.Settings;
using Tern.Desktop.Views;
using Tern.Markdown;

namespace Tern.Desktop.Tests;

/// <summary>Renders the main window and dialogs in every theme for visual review. It only runs when TERN_THEME_GALLERY names an output folder.</summary>
public sealed class ThemeGalleryTests
{
    public static TheoryData<ThemeChoice> Themes() => new(Enum.GetValues<ThemeChoice>());

    [AvaloniaTheory]
    [MemberData(nameof(Themes))]
    public void Render_every_theme_for_review(ThemeChoice theme)
    {
        var output = Environment.GetEnvironmentVariable("TERN_THEME_GALLERY");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        using var f = new DesktopFixture();
        f.Window.Width = 1500; f.Window.Height = 940;
        f.Shell.Settings.Theme = theme; f.Window.ApplyTheme(); f.Window.ApplySettings();
        f.Shell.NewDocument(Sample);
        f.Shell.ViewMode = ViewMode.Split;
        Capture(f.Window, output, theme, "1-split");
        f.Shell.ViewMode = ViewMode.Source;
        f.Window.Editor.SelectAll();
        Capture(f.Window, output, theme, "2-source-selected");
        f.Window.Editor.Select(0, 0);
        f.Shell.ViewMode = ViewMode.Reading;
        Capture(f.Window, output, theme, "3-reading");
        f.Shell.ViewMode = ViewMode.Split;
        Window[] dialogs =
        [
            new SettingsWindow(f.Shell.Settings, f.Shell.Registry),
            new SettingsWindow(f.Shell.Settings, f.Shell.Registry, initialCategory: "Writing and editing"),
            new ShortcutsWindow(f.Shell.Registry),
            new HelpWindow(f.Shell.Registry),
            new AboutWindow(),
            new ExportWindow("note.md", null, Sample, MarkdownProfile.Extended, null, ExportFormat.Html),
            new PromptWindow("Unsaved changes", "Save the document before closing?", ["Save", "Don't save", "Cancel"], 0, 2),
        ];
        var names = new[] { "4-settings", "5-settings-writing", "6-shortcuts", "7-learn", "8-about", "9-export", "10-prompt" };
        for (var i = 0; i < dialogs.Length; i++)
        {
            dialogs[i].Show(f.Window);
            Capture(dialogs[i], output, theme, names[i]);
            dialogs[i].Close();
        }
    }

    private static void Capture(Window window, string output, ThemeChoice theme, string name)
    {
        for (var i = 0; i < 4; i++) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(Path.Combine(output, $"{theme}-{name}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private const string Sample = """
        # Theme check

        A paragraph with **bold**, *italic*, `inline code`, ~~strike~~ and a [link](https://example.com). Select this text.

        > A quote block to compare the quote bar colour.

        ## Lists

        - Bullet one
        - Bullet two
        1. First
        2. Second

        - [x] Done task
        - [ ] Open task

        ```csharp
        public int Add(int a, int b) => a + b; // comment
        ```

        | Name | Value |
        |------|-------|
        | One  | 1     |
        | Two  | 2     |

        ---

        ### Heading three

        Some more text so the editor shows line highlight.
        """;
}
