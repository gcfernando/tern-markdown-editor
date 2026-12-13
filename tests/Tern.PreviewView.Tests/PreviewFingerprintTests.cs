using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Tern.Rendering.Preview;

namespace Tern.PreviewView.Tests;

public sealed class PreviewFingerprintTests
{
    [AvaloniaFact]
    public void Shifted_duplicate_task_blocks_reuse_their_controls_and_activate_the_current_lines()
    {
        const string text = "- [ ] repeat\n\nA [link](https://example.com)\n\n- [ ] repeat\n";
        var first = Harness.Build(text);
        var next = Harness.Build("# Added\n\n" + text);
        Assert.Equal(first.BlockFingerprints[0], first.BlockFingerprints[2]);
        Assert.Equal(first.BlockFingerprints[0], next.BlockFingerprints[1]);
        Assert.Equal(first.BlockFingerprints[2], next.BlockFingerprints[3]);

        var (window, view) = Harness.Show(first);
        view.CanToggleTasks = true;
        Harness.Pump(window);
        var original = view.Panel.Slots.ToArray();
        var activations = new List<TaskActivatedEventArgs>();
        view.TaskActivated += (_, args) => activations.Add(args);
        view.Document = next;
        Harness.Pump(window);
        Assert.Same(original[0], view.Panel.Slots[1]);
        Assert.Same(original[2], view.Panel.Slots[3]);
        var markers = Harness.All<CheckBox>(view);
        Assert.Equal(2, markers.Count);
        foreach (var marker in markers) marker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal([3, 7], activations.Select(item => item.Line));
        Assert.All(activations, item => Assert.Same(next, item.Document));
        window.Close();
    }

    [AvaloniaFact]
    public void Equivalent_visible_link_with_different_source_geometry_does_not_reuse_the_old_control()
    {
        var first = Harness.Build("[label](https://example.com)");
        var second = Harness.Build("[label][ref]\n\n[ref]: https://example.com");
        Assert.NotEqual(first.BlockFingerprints[0], second.BlockFingerprints[0]);
        var (window, view) = Harness.Show(first);
        var original = view.Panel.Slots[0];
        view.Document = second;
        Harness.Pump(window);
        Assert.NotSame(original, view.Panel.Slots[0]);
        var link = Assert.Single(Harness.All<RichTextBlock>(view), item => item.Links.Count == 1);
        Assert.Equal("https://example.com", link.Links[0].Target.Destination);
        window.Close();
    }

    [Fact]
    public void Different_resource_resolutions_produce_different_fingerprints()
    {
        var root = Path.Combine(Path.GetTempPath(), "tern-preview-roots", Guid.NewGuid().ToString("N"));
        var first = Harness.Build("[note](target.md)", new PreviewOptions
        {
            WorkspaceRoot = root,
            DocumentPath = Path.Combine(root, "first", "note.md"),
        });
        var second = Harness.Build("[note](target.md)", new PreviewOptions
        {
            WorkspaceRoot = root,
            DocumentPath = Path.Combine(root, "second", "note.md"),
        });
        Assert.NotEqual(first.BlockFingerprints[0], second.BlockFingerprints[0]);
    }
}
