using Tern.Domain.Merging;

namespace Tern.UnitTests;

public sealed class DiffMapTests
{
    [Fact]
    public void Identical_texts_have_no_blocks_even_when_only_line_endings_differ()
    {
        var map = DiffMap.Compute("a\r\nb\r\n", "a\nb\n");
        Assert.True(map.Analyzed);
        Assert.Empty(map.Blocks);
        Assert.Equal(0, map.LeftChangedCount + map.RightChangedCount);
    }

    [Fact]
    public void Changed_inserted_and_removed_lines_form_separate_navigable_blocks()
    {
        var map = DiffMap.Compute("one\ntwo\nthree\nfour\nfive\n", "one\nTWO\nthree\nfour\nfive\nsix\n");
        Assert.Equal([new DiffBlock(1, 1, 1, 1), new DiffBlock(5, 0, 5, 1)], map.Blocks);
        Assert.Equal([false, true, false, false, false], map.LeftChanged);
        Assert.Equal([false, true, false, false, false, true], map.RightChanged);
        Assert.Equal(1, map.LeftChangedCount);
        Assert.Equal(2, map.RightChangedCount);
    }

    [Fact]
    public void Deleting_a_line_reports_a_left_only_block_at_the_right_insertion_point()
    {
        var map = DiffMap.Compute("a\nb\nc\n", "a\nc\n");
        Assert.Equal([new DiffBlock(1, 1, 1, 0)], map.Blocks);
    }

    [Fact]
    public void Whole_file_view_keeps_every_line_and_marks_removed_edited_and_added_lines_in_place()
    {
        var inline = DiffMap.Compute("one\ntwo\nthree\nfour\n", "one\nTWO\nthree\nfour\nfive\n").BuildInline();
        Assert.Equal("one\ntwo\nTWO\nthree\nfour\nfive\n", inline.Text);
        Assert.Equal([0, 1, 3, 0, 0, 2], inline.Kinds);
        Assert.Equal([1, 5], inline.BlockStarts);
        Assert.Equal([2, 1], inline.BlockLengths);
    }

    [Fact]
    public void Whole_file_view_separates_a_final_line_without_a_line_ending_from_what_follows()
    {
        var inline = DiffMap.Compute("keep\nold", "keep\nnew").BuildInline();
        Assert.Equal("keep\nold\r\nnew", inline.Text);
        Assert.Equal([0, 1, 3], inline.Kinds);
    }

    [Fact]
    public void Whole_file_view_refuses_texts_that_were_too_large_to_compare()
    {
        var big = string.Concat(Enumerable.Repeat("x\n", DiffMap.MaxLines + 1));
        Assert.Throws<InvalidOperationException>(() => DiffMap.Compute(big, "y\n").BuildInline());
    }

    [Fact]
    public void Texts_beyond_the_highlight_limit_stay_unanalyzed()
    {
        var big = string.Concat(Enumerable.Repeat("x\n", DiffMap.MaxLines + 1));
        var map = DiffMap.Compute(big, "y\n");
        Assert.False(map.Analyzed);
        Assert.Empty(map.Blocks);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(1000)]
    public void Corresponding_lines_map_across_insertions_and_deletions(int inserted)
    {
        var lines = Enumerable.Range(0, 1200).Select(i => $"line {i}\n").ToArray();
        var added = Enumerable.Range(0, inserted).Select(i => $"inserted {i}\n");
        var left = string.Concat(lines);
        var right = string.Concat(lines.Take(200).Concat(added).Concat(lines.Skip(200)));
        var map = DiffMap.Compute(left, right);

        Assert.True(map.Analyzed);
        foreach (var line in new[] { 0, 199, 200, 201, 700, 1199, 1200 })
        {
            var other = line < 200 ? line : line + inserted;
            Assert.Equal(other, map.MapLeftLine(line));
            Assert.Equal(line, map.MapRightLine(other));
        }
        Assert.Equal(200, map.MapRightLine(200));
        Assert.Equal(200, map.MapRightLine(199 + inserted));
    }

    [Fact]
    public void Mapping_handles_changed_runs_empty_text_and_final_line_terminators()
    {
        var changed = DiffMap.Compute("first\nold one\nold two\nlast", "first\nnew\nlast");
        Assert.Equal(1, changed.MapLeftLine(1));
        Assert.Equal(1, changed.MapLeftLine(2));
        Assert.Equal(2, changed.MapLeftLine(3));
        Assert.Equal(3, changed.MapRightLine(2));

        var empty = DiffMap.Compute("", "added\n");
        Assert.Equal(1, empty.MapLeftLine(0));
        Assert.Equal(0, empty.MapRightLine(0));
        Assert.Equal(0, empty.MapRightLine(1));

        var final = DiffMap.Compute("same\nlast", "same\nlast\n");
        Assert.Equal(1, final.MapLeftLine(1));
        Assert.Equal(1, final.MapRightLine(2));
    }

    [Fact]
    public void Diff_preparation_observes_cancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => DiffMap.Compute("a\n", "b\n", cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => LineSplitter.Split("a\n", cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => LineDiff.MatchLines(["a"], ["b"], cancellation.Token));
    }
}
