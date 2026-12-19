using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.LogicalTree;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tern.App.Commands;
using Tern.Desktop.Services;
using Tern.Desktop.Views;
using Tern.Domain.Text;
using Tern.Workspaces;

namespace Tern.Desktop.Tests;

public sealed class GuiRemainingFeatureTests
{
    [AvaloniaFact]
    public void Code_language_picker_searches_aliases_and_browses_human_readable_choices()
    {
        using var fixture = new DesktopFixture();
        var picker = MainWindow.CreateCodeLanguagePicker("cs");
        var window = new Window { Width = 480, Height = 300, Content = picker };
        window.Show(fixture.Window);
        try
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("C#", picker.Text);
            Assert.Contains("C#", picker.ItemsSource!.Cast<string>());
            Assert.DoesNotContain("csharp", picker.ItemsSource!.Cast<string>());
            Assert.True(picker.ItemFilter!("sharp", "C#"));
            Assert.True(picker.ItemFilter!("python3", "Python"));
            Assert.False(picker.ItemFilter!("sharp", "Python"));
            var browse = Assert.IsType<Button>(picker.InnerRightContent);
            browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(picker.IsDropDownOpen);
            picker.IsDropDownOpen = false;
            Assert.Equal("C#", picker.Text);
        }
        finally { window.Close(); }
    }

    internal static byte[] ImageBytes()
    {
        using var bitmap = new SkiaSharp.SKBitmap(64, 40); bitmap.Erase(SkiaSharp.SKColors.SteelBlue);
        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100); return data.ToArray();
    }

    [AvaloniaFact]
    public async Task Image_form_prevents_duplicate_submissions_and_retains_values_after_collision()
    {
        using var f = new DesktopFixture(); var pending = new TaskCompletionSource<string?>(); var calls = 0;
        var dialog = new InsertImageWindow(ImageBytes(), "diagram.png", Path.Combine(f.Docs, "note.md"), null,
            _ => { calls++; return pending.Task; });
        dialog.Show(f.Window); Pump(dialog);
        dialog.AltInput.Text = "A useful image description";
        dialog.NameInput.Text = "chosen.png";
        await Until(() => dialog.InsertButton.IsEnabled);
        Click(dialog.InsertButton); Click(dialog.InsertButton);
        Assert.Equal(1, calls); Assert.False(dialog.InsertButton.IsEnabled);
        pending.SetResult("That filename already exists. Choose another name.");
        await Until(() => dialog.InsertButton.IsEnabled);
        Assert.Equal("chosen.png", dialog.NameInput.Text);
        Assert.Equal("A useful image description", dialog.AltInput.Text);
        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("already exists", StringComparison.Ordinal) == true);
        Assert.Empty(Directory.EnumerateFiles(f.Docs, "*", SearchOption.AllDirectories));
        dialog.Close();
    }

    [AvaloniaFact]
    public async Task Image_form_stays_editable_during_a_delayed_name_probe_and_preserves_the_manual_name()
    {
        using var f = new DesktopFixture();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialog = new InsertImageWindow(ImageBytes(), "diagram.png", Path.Combine(f.Docs, "note.md"), null);
        dialog.BeforeNameSuggestion = _ =>
        {
            entered.TrySetResult(Dispatcher.UIThread.CheckAccess());
            release.Task.Wait(TimeSpan.FromSeconds(15), cancellationToken: TestContext.Current.CancellationToken);
        };
        dialog.Show(f.Window);
        try
        {
            Assert.False(await entered.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(dialog.InsertButton.IsEnabled);
            dialog.AltInput.Text = "Edited while checking";
            dialog.NameInput.Text = "my-choice.png";
            await Until(() => dialog.InsertButton.IsEnabled);
            release.TrySetResult();
            await dialog.NamePreparation.WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("my-choice.png", dialog.NameInput.Text);
            Assert.Equal("Edited while checking", dialog.AltInput.Text);
            Assert.Empty(Directory.EnumerateFiles(f.Docs, "*", SearchOption.AllDirectories));
        }
        finally { release.TrySetResult(); dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Image_form_suggests_an_unused_filename_without_overwriting_existing_files()
    {
        using var f = new DesktopFixture();
        var folder = Path.Combine(f.Docs, "assets");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "diagram.png"), "first");
        await File.WriteAllTextAsync(Path.Combine(folder, "diagram-2.png"), "second");
        var dialog = new InsertImageWindow(ImageBytes(), "diagram.png", Path.Combine(f.Docs, "note.md"), null);
        dialog.Show(f.Window);
        try
        {
            await Until(() => dialog.NameInput.Text == "diagram-3.png" && dialog.InsertButton.IsEnabled);
            Assert.Equal("first", await File.ReadAllTextAsync(Path.Combine(folder, "diagram.png")));
            Assert.Equal("second", await File.ReadAllTextAsync(Path.Combine(folder, "diagram-2.png")));
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Image_form_reports_invalid_data_without_allowing_insertion()
    {
        using var f = new DesktopFixture();
        var dialog = new InsertImageWindow([1, 2, 3], "bad.png", Path.Combine(f.Docs, "note.md"), null);
        dialog.Show(f.Window);
        try
        {
            await Until(() => dialog.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.Text?.Contains("Image preview unavailable", StringComparison.Ordinal) == true));
            Assert.False(dialog.InsertButton.IsEnabled);
            Assert.Empty(Directory.EnumerateFiles(f.Docs, "*", SearchOption.AllDirectories));
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Image_form_disposes_a_thumbnail_completed_after_close()
    {
        using var f = new DesktopFixture();
        var entered = new TaskCompletionSource<Bitmap>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialog = new InsertImageWindow(ImageBytes(), "diagram.png", Path.Combine(f.Docs, "note.md"), null);
        dialog.BeforeThumbnailPublish = (bitmap, _) =>
        {
            entered.TrySetResult(bitmap);
            release.Task.Wait(TimeSpan.FromSeconds(15), cancellationToken: TestContext.Current.CancellationToken);
        };
        dialog.Show(f.Window);
        try
        {
            var thumbnail = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            dialog.Close();
            release.TrySetResult();
            await dialog.ThumbnailPreparation.WaitAsync(TimeSpan.FromSeconds(5));
            using var output = new MemoryStream();
            Assert.Throws<ObjectDisposedException>(() => thumbnail.Save(output, new Avalonia.Media.Imaging.PngBitmapEncoderOptions()));
        }
        finally { release.TrySetResult(); dialog.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(1, 4096)]
    [InlineData(4096, 1)]
    [InlineData(32, 64)]
    public async Task Image_thumbnail_is_bounded_in_both_dimensions(int width, int height)
    {
        using var f = new DesktopFixture();
        using var original = new SkiaSharp.SKBitmap(width, height);
        original.Erase(SkiaSharp.SKColors.SteelBlue);
        using var image = SkiaSharp.SKImage.FromBitmap(original);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        var dialog = new InsertImageWindow(data.ToArray(), "diagram.png", Path.Combine(f.Docs, "note.md"), null);
        dialog.Show(f.Window);
        try
        {
            var preview = dialog.GetVisualDescendants().OfType<Image>().Single();
            await dialog.ThumbnailPreparation.WaitAsync(TimeSpan.FromSeconds(5));
            await Until(() => preview.Source is Bitmap || dialog.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.Text?.Contains("Image preview unavailable", StringComparison.Ordinal) == true));
            Assert.True(preview.Source is Bitmap,
                string.Join(" | ", dialog.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text)));
            var thumbnail = Assert.IsType<Bitmap>(preview.Source);
            Assert.InRange(thumbnail.PixelSize.Width, 1, 480);
            Assert.InRange(thumbnail.PixelSize.Height, 1, 480);
            if (Math.Max(width, height) <= 480)
            {
                Assert.Equal(width, thumbnail.PixelSize.Width);
                Assert.Equal(height, thumbnail.PixelSize.Height);
            }
        }
        finally { dialog.Close(); }
    }

    [AvaloniaFact]
    public async Task Reviewed_image_insertion_copies_only_after_confirmation_and_remains_undoable()
    {
        using var f = new DesktopFixture();
        var note = await f.WriteAsync("note.md", "Keep ");
        var path = await f.WriteAsync("source.png", "");
        var bytes = ImageBytes();
        await File.WriteAllBytesAsync(path, bytes);
        var tab = (await f.Shell.OpenFileAsync(note))!;
        f.Window.EditorControl.CaretOffset = tab.CurrentText.Length;
        await f.Window.Clipboard!.SetTextAsync("not an image");
        var selected = Assert.IsAssignableFrom<IStorageFile>(await f.Window.StorageProvider.TryGetFileFromPathAsync(new Uri(path)));
        f.Window.ImageFilePicker = _ => Task.FromResult<IReadOnlyList<IStorageFile>>([selected]);
        f.Window.ImageImportChoicePicker = null;
        f.Window.ImageAttachmentPicker = null;
        var command = f.Window.RunCommandAsync(CommandIds.InsertImage);
        await Until(() => f.Window.OwnedWindows.OfType<InsertImageWindow>().Any());
        var dialog = Assert.Single(f.Window.OwnedWindows.OfType<InsertImageWindow>());
        await Until(() => dialog.InsertButton.IsEnabled);
        Assert.Equal("Keep ", tab.CurrentText);
        Assert.False(File.Exists(Path.Combine(f.Docs, "assets", "source.png")));
        Click(dialog.InsertButton);
        await command.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Keep ![source](assets/source.png)", tab.CurrentText);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(f.Docs, "assets", "source.png")));
        Assert.Equal("Keep ", await File.ReadAllTextAsync(note));
        await f.Window.RunCommandAsync(CommandIds.Undo);
        Assert.Equal("Keep ", tab.CurrentText);
    }

    [AvaloniaFact]
    public async Task Image_picker_rejects_a_source_path_change_without_editing_the_note()
    {
        using var f = new DesktopFixture();
        var note = await f.WriteAsync("note.md", "Keep ");
        var path = await f.WriteAsync("source.png", "");
        await File.WriteAllBytesAsync(path, ImageBytes());
        var tab = (await f.Shell.OpenFileAsync(note))!;
        await f.Window.Clipboard!.SetTextAsync("not an image");
        var selected = Assert.IsAssignableFrom<IStorageFile>(await f.Window.StorageProvider.TryGetFileFromPathAsync(new Uri(path)));
        var picker = new TaskCompletionSource<IReadOnlyList<IStorageFile>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Window.ImageFilePicker = _ => { entered.TrySetResult(); return picker.Task; };
        var command = f.Window.RunCommandAsync(CommandIds.InsertImage);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        tab.Session.UpdateFilePath(Path.Combine(f.Docs, "moved", "note.md"));
        picker.SetResult([selected]);
        await command.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Keep ", tab.CurrentText);
        Assert.Equal("Keep ", await File.ReadAllTextAsync(note));
        Assert.Contains("document changed", f.Shell.StatusMessage);
        Assert.Empty(f.Window.OwnedWindows.OfType<InsertImageWindow>());
    }

    [AvaloniaFact]
    public async Task Locate_image_replaces_only_the_destination_and_is_undoable()
    {
        using var f = new DesktopFixture();
        const string source = "# Note\n\n![Useful description](missing.png)\n";
        var tab = (await f.Shell.OpenFileAsync(await f.WriteAsync("note.md", source)))!;
        var image = Path.Combine(f.Docs, "found image.png"); await File.WriteAllBytesAsync(image, ImageBytes());
        var selected = Assert.IsAssignableFrom<IStorageFile>(await f.Window.StorageProvider.TryGetFileFromPathAsync(new Uri(image)));
        f.Window.ImageFilePicker = _ => Task.FromResult<IReadOnlyList<IStorageFile>>([selected]);
        await f.Window.RebuildPreviewAsync(); Pump(f.Window);
        Click(f.Window.PreviewControl.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Locate image…")));
        await Until(() => tab.CurrentText.Contains("found%20image.png", StringComparison.Ordinal));
        Assert.Equal(source.Replace("missing.png", "found%20image.png", StringComparison.Ordinal), tab.CurrentText);
        Assert.Equal(source, await File.ReadAllTextAsync(tab.FilePath!));
        await f.Window.RunCommandAsync(CommandIds.Undo); Assert.Equal(source, tab.CurrentText);
    }

    [AvaloniaFact]
    public async Task Image_location_result_cannot_edit_a_note_changed_while_the_picker_is_open()
    {
        using var f = new DesktopFixture();
        var tab = (await f.Shell.OpenFileAsync(await f.WriteAsync("note.md", "![Alt](missing.png)\n")))!;
        var pending = new TaskCompletionSource<IReadOnlyList<IStorageFile>>();
        f.Window.ImageFilePicker = _ => pending.Task;
        await f.Window.RebuildPreviewAsync(); Pump(f.Window);
        Click(f.Window.PreviewControl.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Locate image…")));
        tab.ApplyEdits([Tern.Domain.Text.TextEdit.Insert(0, "New text\n")]);
        pending.SetResult([]); Pump(f.Window);
        Assert.Equal("New text\n![Alt](missing.png)\n", tab.CurrentText);
    }

    [AvaloniaFact]
    public async Task Locate_image_uses_current_analysis_when_a_new_preview_overtakes_document_analysis()
    {
        using var f = new DesktopFixture();
        const string source = "![Alt](missing.png)\n";
        var tab = (await f.Shell.OpenFileAsync(await f.WriteAsync("note.md", source)))!;
        await Until(() => tab.AnalysisRevision == tab.Session.Revision);
        var image = await f.WriteAsync("found.png", "");
        await File.WriteAllBytesAsync(image, ImageBytes());
        var selected = Assert.IsAssignableFrom<IStorageFile>(await f.Window.StorageProvider.TryGetFileFromPathAsync(new Uri(image)));
        var pickerCalls = 0;
        f.Window.ImageFilePicker = _ => { pickerCalls++; return Task.FromResult<IReadOnlyList<IStorageFile>>([selected]); };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(WorkspaceAnalysisBudget.CapacityBytes, timeout.Token);

        tab.ApplyEdits([TextEdit.Insert(0, "prefix ")]);
        await f.Window.RebuildPreviewAsync(); Pump(f.Window);
        Click(f.Window.PreviewControl.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Locate image…")));
        Assert.Equal(0, pickerCalls);
        Assert.Equal("prefix " + source, tab.CurrentText);
        reservation.Dispose();
        await Until(() => pickerCalls == 1 && tab.CurrentText.Contains("found.png", StringComparison.Ordinal));
        Assert.Equal("prefix ![Alt](found.png)\n", tab.CurrentText);
        Assert.Equal(source, await File.ReadAllTextAsync(tab.FilePath!));
    }

    [AvaloniaFact]
    public async Task Image_location_cancels_preparation_if_the_note_changes_while_waiting_for_analysis()
    {
        using var f = new DesktopFixture();
        var tab = (await f.Shell.OpenFileAsync(await f.WriteAsync("note.md", "![Alt](missing.png)\n")))!;
        await Until(() => tab.AnalysisRevision == tab.Session.Revision);
        var pickerCalls = 0;
        f.Window.ImageFilePicker = _ => { pickerCalls++; return Task.FromResult<IReadOnlyList<IStorageFile>>([]); };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var reservation = await WorkspaceAnalysisBudget.AcquireAsync(WorkspaceAnalysisBudget.CapacityBytes, timeout.Token);

        tab.ApplyEdits([TextEdit.Insert(0, "first ")]);
        await f.Window.RebuildPreviewAsync(); Pump(f.Window);
        Click(f.Window.PreviewControl.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Locate image…")));
        tab.ApplyEdits([TextEdit.Insert(0, "second ")]);
        reservation.Dispose();
        await Until(() => f.Shell.StatusMessage.Contains("changed while preparing", StringComparison.Ordinal));
        Assert.Equal(0, pickerCalls);
        Assert.Equal("second first ![Alt](missing.png)\n", tab.CurrentText);
    }

    [AvaloniaFact]
    public async Task Retrying_recovery_protects_the_current_revision_without_saving_the_file()
    {
        using var f = new DesktopFixture(); var tab = f.Shell.NewDocument("An unsaved draft");
        tab.RecoveryError = "Synthetic previous failure";
        Assert.True(await f.Shell.RetryRecoveryAsync(tab));
        Assert.Equal(tab.Session.Revision, tab.CheckpointRevision); Assert.Null(tab.RecoveryError);
        Assert.Null(tab.FilePath); Assert.True(tab.IsDirty);
    }

    [AvaloniaFact]
    public async Task Walkthrough_pauses_for_another_tab_and_cannot_resume_a_closed_practice_note()
    {
        using var f = new DesktopFixture(); var original = f.Shell.NewDocument("Keep my original note");
        await f.Window.RunCommandAsync(CommandIds.Help);
        var help = Assert.Single(f.Window.OwnedWindows.OfType<HelpWindow>()); Pump(help);
        Button GuideAction(string label) => Assert.Single(help.GetVisualDescendants().OfType<Button>(),
            button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && Equals(button.Content, label));
        Click(GuideAction("Learning courses"));
        Pump(help);
        Click(GuideAction("Walk me through"));
        Assert.Empty(f.Window.OwnedWindows);
        var practice = f.Shell.ActiveTab!; Assert.NotSame(original, practice); Assert.Null(practice.FilePath);
        var popup = f.Window.GetLogicalDescendants().OfType<Popup>().Single(p => p.IsOpen);
        var card = Assert.IsAssignableFrom<Control>(popup.Child);
        Button Action(string text) => card.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, text));
        Assert.False(Action("Next").IsEnabled);
        f.Shell.ActiveTab = original; Pump(f.Window);
        Assert.True(Action("Resume practice note").IsEffectivelyVisible);
        Click(Action("Resume practice note")); Assert.Same(practice, f.Shell.ActiveTab);
        f.Dialogs.SaveChoice = Tern.App.Shell.SaveChoice.Discard;
        Assert.True(await f.Shell.CloseTabAsync(practice));
        Click(Action("Resume practice note"));
        Assert.DoesNotContain(practice, f.Shell.Tabs);
        Assert.Contains(card.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("practice note was closed", StringComparison.Ordinal) == true);
        Assert.Equal("Keep my original note", original.CurrentText);
        Click(Action("Exit walkthrough")); Assert.False(popup.IsOpen);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Pump(Window window) { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 150 && !condition(); i++) { await Task.Delay(20, TestContext.Current.CancellationToken); Dispatcher.UIThread.RunJobs(); }
        Assert.True(condition());
    }
}
