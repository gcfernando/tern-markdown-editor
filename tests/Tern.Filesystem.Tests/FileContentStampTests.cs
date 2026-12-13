using System.IO.MemoryMappedFiles;

namespace Tern.Filesystem.Tests;

public sealed class FileContentStampTests
{
    [Fact]
    public void Verified_stamp_detects_same_length_edits_with_restored_last_write_time()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new StampFolder();
        var path = Path.Combine(folder.Path, "source.md");
        File.WriteAllText(path, "before");
        var written = File.GetLastWriteTimeUtc(path);
        var before = FileIdentity.TryGetContentStamp(path);
        Assert.NotNull(before);
        File.WriteAllText(path, "after!");
        File.SetLastWriteTimeUtc(path, written);
        var after = FileIdentity.TryGetContentStamp(path);
        Assert.NotNull(after);
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        Assert.Equal(before.FileId, after.FileId);
        Assert.Equal(before.Length, after.Length);
        Assert.NotEqual(before, after);
    }

    [Fact]
    public void File_identity_detects_atomic_replacement_even_when_length_and_last_write_time_match()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new StampFolder();
        var path = Path.Combine(folder.Path, "source.md");
        var replacement = Path.Combine(folder.Path, "replacement.md");
        File.WriteAllText(path, "before");
        var written = File.GetLastWriteTimeUtc(path);
        var before = FileIdentity.TryGetContentStamp(path);
        Assert.NotNull(before);
        File.WriteAllText(replacement, "after!");
        File.SetLastWriteTimeUtc(replacement, written);
        File.Move(replacement, path, overwrite: true);
        var after = FileIdentity.TryGetContentStamp(path);
        Assert.NotNull(after);
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        Assert.Equal(before.Length, after.Length);
        Assert.NotEqual(before.FileId, after.FileId);
    }

    [Fact]
    public void A_file_with_an_active_writer_has_no_reusable_content_stamp()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new StampFolder();
        var path = Path.Combine(folder.Path, "source.md");
        File.WriteAllText(path, "before");
        var before = Assert.IsType<FileContentStamp>(FileIdentity.TryGetContentStamp(path));
        using (var writer = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            Assert.Null(FileIdentity.TryGetContentStamp(path));
            writer.Write("after!"u8);
            writer.Flush(flushToDisk: true);
            Assert.Null(FileIdentity.TryGetContentStamp(path));
        }

        var after = Assert.IsType<FileContentStamp>(FileIdentity.TryGetContentStamp(path));
        Assert.NotEqual(before, after);
    }

    [Fact]
    public void A_writable_mapping_does_not_allow_a_reusable_stamp_while_it_can_change_content()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new StampFolder();
        var path = Path.Combine(folder.Path, "mapped.md");
        File.WriteAllText(path, "before");
        var before = Assert.IsType<FileContentStamp>(FileIdentity.TryGetContentStamp(path));
        using (var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        using (var mapping = MemoryMappedFile.CreateFromFile(file, null, 0, MemoryMappedFileAccess.ReadWrite,
                   HandleInheritability.None, leaveOpen: true))
        using (var view = mapping.CreateViewAccessor())
        {
            file.Dispose();
            Assert.Null(FileIdentity.TryGetContentStamp(path));
            view.WriteArray(0, "after!"u8.ToArray(), 0, 6);
            view.Flush();
            Assert.Null(FileIdentity.TryGetContentStamp(path));
        }

        var after = Assert.IsType<FileContentStamp>(FileIdentity.TryGetContentStamp(path));
        Assert.NotEqual(before, after);
    }

    [Fact]
    public void Entry_identity_detects_a_replaced_empty_directory()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new StampFolder();
        var path = Path.Combine(folder.Path, "empty");
        Directory.CreateDirectory(path);
        var before = Assert.IsType<FileContentStamp>(FileIdentity.TryGetEntryStamp(path));
        Directory.Move(path, Path.Combine(folder.Path, "old"));
        Directory.CreateDirectory(path);
        var after = Assert.IsType<FileContentStamp>(FileIdentity.TryGetEntryStamp(path));

        Assert.NotEqual(before.FileId, after.FileId);
    }

    [Fact]
    public void Entry_identity_reads_a_symbolic_link_without_following_its_target()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var folder = new StampFolder();
        var target = Path.Combine(folder.Path, "target.md");
        var link = Path.Combine(folder.Path, "link.md");
        File.WriteAllText(target, "before");
        File.CreateSymbolicLink(link, target);
        var linkStamp = Assert.IsType<FileContentStamp>(FileIdentity.TryGetEntryStamp(link));
        var targetStamp = Assert.IsType<FileContentStamp>(FileIdentity.TryGetEntryStamp(target));

        Assert.NotEqual(targetStamp.FileId, linkStamp.FileId);
        File.WriteAllText(target, "after");
        Assert.Equal(linkStamp, FileIdentity.TryGetEntryStamp(link));
    }

    private sealed class StampFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tern-stamp-" + Guid.NewGuid().ToString("N"));
        public StampFolder() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
