namespace Tern.Domain.Merging;

/// <summary>One run of differing lines; start lines are where each side's changed run begins (both are valid line indexes or the insertion point).</summary>
public sealed record DiffBlock(int LeftStart, int LeftCount, int RightStart, int RightCount);

/// <summary>A one-pane view of a comparison: the text plus the kind of every line and where each change block sits in it.</summary>
public sealed record InlineDiff(string Text, byte[] Kinds, int[] BlockStarts, int[] BlockLengths);

/// <summary>Line-level comparison of two texts for side-by-side display: which lines differ and where each change block starts.</summary>
public sealed class DiffMap
{
    private DiffMap(string[] left, string[] right, bool[] leftChanged, bool[] rightChanged, IReadOnlyList<DiffBlock> blocks, bool analyzed)
    {
        LeftLines = left; RightLines = right; LeftChanged = leftChanged; RightChanged = rightChanged; Blocks = blocks; Analyzed = analyzed;
    }

    /// <summary>Beyond this many lines per side highlighting is skipped and the panes stay plain text.</summary>
    public const int MaxLines = 5000;

    /// <summary>The whole new file in one text, with each removed line placed before the lines that replaced it. Line kinds: 0 unchanged, 1 removed, 2 added, 3 edited (new text of a rewritten line).</summary>
    public InlineDiff BuildInline(CancellationToken cancellationToken = default)
    {
        if (!Analyzed) throw new InvalidOperationException("These texts were too large to compare line by line.");
        var text = new System.Text.StringBuilder();
        var kinds = new List<byte>(RightLines.Length + LeftChanged.Length);
        var starts = new List<int>(Blocks.Count);
        var lengths = new List<int>(Blocks.Count);
        var open = false;

        void Add(string line, byte kind)
        {
            if (open) text.Append("\r\n");
            text.Append(line);
            kinds.Add(kind);
            open = line.Length == 0 || line[^1] is not ('\n' or '\r');
        }

        var j = 0;
        foreach (var block in Blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (; j < block.RightStart; j++) Add(RightLines[j], 0);
            starts.Add(kinds.Count);
            for (var k = 0; k < block.LeftCount; k++) Add(LeftLines[block.LeftStart + k], 1);
            var paired = Math.Min(block.LeftCount, block.RightCount);
            for (var k = 0; k < block.RightCount; k++) Add(RightLines[block.RightStart + k], k < paired ? (byte)3 : (byte)2);
            lengths.Add(block.LeftCount + block.RightCount);
            j = block.RightStart + block.RightCount;
        }
        for (; j < RightLines.Length; j++) Add(RightLines[j], 0);
        return new InlineDiff(text.ToString(), kinds.ToArray(), starts.ToArray(), lengths.ToArray());
    }

    public string[] LeftLines { get; }
    public string[] RightLines { get; }
    public bool[] LeftChanged { get; }
    public bool[] RightChanged { get; }
    public IReadOnlyList<DiffBlock> Blocks { get; }

    /// <summary>False when the texts were too large to compare; there are then no highlights and no blocks.</summary>
    public bool Analyzed { get; }

    public int LeftChangedCount => LeftChanged.Count(c => c);
    public int RightChangedCount => RightChanged.Count(c => c);

    public static DiffMap Compute(string left, string right) => Compute(left, right, CancellationToken.None);

    public static DiffMap Compute(string left, string right, CancellationToken cancellationToken)
    {
        var a = LineSplitter.Split(left, cancellationToken);
        var b = LineSplitter.Split(right, cancellationToken);
        if (a.Length > MaxLines || b.Length > MaxLines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new DiffMap(a, b, new bool[a.Length], new bool[b.Length], [], analyzed: false);
        }

        var matches = LineDiff.MatchLines(LineSplitter.Keys(a, cancellationToken), LineSplitter.Keys(b, cancellationToken), cancellationToken);
        var leftChanged = new bool[a.Length];
        var rightChanged = Enumerable.Repeat(true, b.Length).ToArray();
        for (var i = 0; i < a.Length; i++)
        {
            if ((i & 255) == 0) cancellationToken.ThrowIfCancellationRequested();
            leftChanged[i] = matches[i] < 0;
            if (matches[i] >= 0) rightChanged[matches[i]] = false;
        }

        var blocks = new List<DiffBlock>();
        int i0 = 0, j0 = 0;
        while (i0 < a.Length || j0 < b.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (i0 < a.Length && matches[i0] >= 0 && matches[i0] == j0) { i0++; j0++; continue; }
            var i1 = i0;
            while (i1 < a.Length && matches[i1] < 0) i1++;
            var j1 = Math.Max(i1 < a.Length ? matches[i1] : b.Length, j0);
            blocks.Add(new DiffBlock(i0, i1 - i0, j0, j1 - j0));
            i0 = i1; j0 = j1;
        }

        return new DiffMap(a, b, leftChanged, rightChanged, blocks, analyzed: true);
    }

    /// <summary>Maps a zero-based document line to the corresponding right-hand line.</summary>
    public int MapLeftLine(int line) => MapLine(line, leftToRight: true);

    /// <summary>Maps a zero-based document line to the corresponding left-hand line.</summary>
    public int MapRightLine(int line) => MapLine(line, leftToRight: false);

    private int MapLine(int line, bool leftToRight)
    {
        var source = leftToRight ? LeftLines : RightLines;
        var target = leftToRight ? RightLines : LeftLines;
        line = Math.Clamp(line, 0, LastLineIndex(source));
        var lastTarget = LastLineIndex(target);
        if (!Analyzed || Blocks.Count == 0) return Math.Clamp(line, 0, lastTarget);

        var low = 0;
        var high = Blocks.Count - 1;
        var preceding = -1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            var block = Blocks[middle];
            var start = leftToRight ? block.LeftStart : block.RightStart;
            if (start <= line) { preceding = middle; low = middle + 1; }
            else high = middle - 1;
        }

        if (preceding < 0) return Math.Clamp(line, 0, lastTarget);
        var change = Blocks[preceding];
        var sourceStart = leftToRight ? change.LeftStart : change.RightStart;
        var sourceCount = leftToRight ? change.LeftCount : change.RightCount;
        var targetStart = leftToRight ? change.RightStart : change.LeftStart;
        var targetCount = leftToRight ? change.RightCount : change.LeftCount;
        var mapped = line < sourceStart + sourceCount
            ? targetStart + Math.Min(line - sourceStart, Math.Max(0, targetCount - 1))
            : line + targetStart + targetCount - sourceStart - sourceCount;
        return Math.Clamp(mapped, 0, lastTarget);
    }

    private static int LastLineIndex(string[] lines)
    {
        if (lines.Length == 0) return 0;
        var last = lines[^1];
        return last.Length > 0 && last[^1] is '\r' or '\n' ? lines.Length : lines.Length - 1;
    }
}
