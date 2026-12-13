using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Tern.App.Commands;
using Tern.Domain.Text;
using Tern.Filesystem;

namespace Tern.Desktop.Tests;

public sealed class SaveEncodingResponsivenessTests
{
    [AvaloniaFact]
    public async Task Large_save_encoding_does_not_block_typing_in_another_tab()
    {
        using var fixture = new DesktopFixture();
        var original = new string('a', 4_000_100);
        var path = await fixture.WriteAsync("large.md", original);
        var savedTab = (await fixture.Shell.OpenFileAsync(path))!;
        savedTab.ApplyEdits([TextEdit.Insert(0, "saved ")]);
        var otherTab = fixture.Shell.NewDocument("draft");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        fixture.Shell.FileService.EncodeForTest = (text, format) =>
        {
            entered.TrySetResult();
            release.Wait();
            return TextFileCodec.Encode(text, format);
        };
        try
        {
            var save = fixture.Shell.SaveTabAsync(savedTab);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            Assert.False(save.IsCompleted);
            Assert.Same(otherTab, fixture.Shell.ActiveTab);
            Assert.True(fixture.Window.EditorControl.TextArea.Focus());
            fixture.Window.EditorControl.CaretOffset = otherTab.CurrentText.Length;
            fixture.Window.KeyTextInput(" edited");
            Assert.Equal("draft edited", otherTab.CurrentText);
            release.Set();
            Assert.True(await save);
            Assert.Equal("saved " + original, await File.ReadAllTextAsync(path));
            Assert.False(savedTab.IsDirty);
            Assert.True(otherTab.IsDirty);
        }
        finally { release.Set(); fixture.Shell.FileService.EncodeForTest = null; }
    }

    [AvaloniaFact]
    public async Task Save_as_resource_preparation_keeps_typing_responsive_and_uses_the_captured_resources()
    {
        using var fixture = new DesktopFixture();
        var relative = "assets/" + new string('a', 64) + ".png";
        var savedTab = fixture.Shell.OpenOnlineDocument("https://example.com/note.md", "note.md", $"![image]({relative})");
        savedTab.ResourceFiles = new Dictionary<string, byte[]> { [relative] = [1, 2, 3] };
        var otherTab = fixture.Shell.NewDocument("draft");
        await fixture.Window.RunCommandAsync(CommandIds.ViewSource);
        fixture.Window.UpdateLayout();
        var destination = Path.Combine(fixture.Docs, "copy", "note.md");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        savedTab.BeforeResourceCopyForTest = () =>
        {
            entered.TrySetResult();
            release.Wait();
        };
        try
        {
            var save = savedTab.SaveAsAsync(destination, false);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            Assert.False(save.IsCompleted);
            savedTab.ResourceFiles = new Dictionary<string, byte[]> { [relative] = [9] };
            Assert.Same(otherTab, fixture.Shell.ActiveTab);
            Assert.True(fixture.Window.EditorControl.TextArea.Focus());
            fixture.Window.EditorControl.CaretOffset = otherTab.CurrentText.Length;
            fixture.Window.KeyTextInput(" edited");
            Assert.Equal("draft edited", otherTab.CurrentText);
            release.Set();
            Assert.IsType<SaveSucceeded>(await save);
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(Path.Combine(fixture.Docs, "copy", relative)));
            Assert.True(otherTab.IsDirty);
        }
        finally { release.Set(); savedTab.BeforeResourceCopyForTest = null; }
    }
}
