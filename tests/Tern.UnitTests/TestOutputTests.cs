using Tern.Tests.Shared;

namespace Tern.UnitTests;

public sealed class TestOutputTests
{
    [Fact]
    public void Temporary_output_preserves_older_siblings_and_uses_unique_owned_roots()
    {
        var temporary = Path.Combine(Path.GetTempPath(), "tern-output-test-" + Guid.NewGuid().ToString("N"));
        var sibling = Path.Combine(temporary, "tern-test-output", "older-output");
        Directory.CreateDirectory(sibling);
        var sentinel = Path.Combine(sibling, "keep.txt");
        File.WriteAllText(sentinel, "keep");
        Directory.SetLastWriteTimeUtc(sibling, DateTime.UtcNow.AddDays(-3));
        try
        {
            var first = TestOutput.Resolve(null, temporary);
            var second = TestOutput.Resolve(null, temporary);

            Assert.NotEqual(first, second);
            Assert.Equal(Path.GetDirectoryName(sibling), Path.GetDirectoryName(first));
            Assert.True(File.Exists(sentinel));
            Assert.Equal("keep", File.ReadAllText(sentinel));
        }
        finally { Directory.Delete(temporary, recursive: true); }
    }
}
