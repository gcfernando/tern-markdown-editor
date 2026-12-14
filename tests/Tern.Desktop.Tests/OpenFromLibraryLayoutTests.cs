using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Tern.App.Shell;

namespace Tern.Desktop.Tests;

public sealed class OpenFromLibraryLayoutTests
{
    private static string RepoFile(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, name))) return Path.Combine(dir.FullName, name);
        throw new FileNotFoundException(name);
    }

    [AvaloniaFact]
    public void Wrapped_source_uses_the_widened_viewport()
    {
        using var fixture = new DesktopFixture();
        fixture.Shell.NewDocument(string.Join(" ", Enumerable.Repeat("word", 250)));
        var editor = fixture.Window.Editor;
        editor.WordWrap = true;
        fixture.Window.Width = 2100;
        fixture.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        var splitWidth = editor.Bounds.Width;
        var expand = fixture.Window.SourceWidthButton;
        expand.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        fixture.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        Assert.True(editor.Bounds.Width > splitWidth);
        Assert.Equal("Show split", expand.Content);
        var view = editor.TextArea.TextView;
        view.EnsureVisualLines();
        Assert.InRange(view.Bounds.Width, editor.Bounds.Width - 140, editor.Bounds.Width);
        Assert.InRange(view.Bounds.Height, editor.Bounds.Height - 80, editor.Bounds.Height);
        var line = view.VisualLines[0].TextLines[0];
        Assert.InRange(line.Width, view.Bounds.Width * .9, view.Bounds.Width + 1);
    }

    [AvaloniaTheory]
    [InlineData("CHANGELOG.md", "none")]
    [InlineData("CHANGELOG.md", "collection")]
    [InlineData("CHANGELOG.md", "active")]
    [InlineData("README.md", "collection")]
    [InlineData("README.md", "active")]
    public async Task Opening_a_real_document_over_the_startup_note_with_library_and_inspector_open_lays_out_cleanly(string name, string layoutAt)
    {
        using var f = new DesktopFixture();
        await f.WriteAsync(name, await File.ReadAllTextAsync(RepoFile(name), TestContext.Current.CancellationToken));
        await f.WriteAsync("other.md", "# Other\n\n[x](CHANGELOG.md)");
        Assert.True(await f.Shell.OpenWorkspaceAsync(f.Docs));
        f.Shell.NewStartupDocument();
        await f.Window.ShowNavAsync("Files");
        void Settle() { f.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); f.Window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        Settle();
        f.Window.InspectorContent.SelectedIndex = 1;
        Settle();

        if (layoutAt == "collection") f.Shell.Tabs.CollectionChanged += (_, _) => Settle();
        if (layoutAt == "active") f.Shell.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ShellViewModel.ActiveTab)) Settle(); };
        var tab = await f.Shell.OpenFileAsync(Path.Combine(f.Docs, name));
        Assert.NotNull(tab);
        for (var i = 0; i < 20; i++) { Settle(); await Task.Delay(20, TestContext.Current.CancellationToken); }
        Assert.Single(f.Shell.Tabs);
        Assert.Equal(1, f.Window.FindControl<ListBox>("TabStrip")!.ItemCount);
    }
}
