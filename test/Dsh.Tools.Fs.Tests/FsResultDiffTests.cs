namespace Dsh.Tools.Fs.Tests;

using Dsh.Tools;

using Xunit;

/// <summary>
/// <c>fs/tool-fs/tests/diff.spec.ts</c> 的 <c>computeHunkDiffs</c> 与 <c>diffsFromMeta</c> 一族（12 条）。
/// </summary>
/// <remarks>
/// 这些判据钉的是**呈现给模型的最终形状**——上下文 3 行、一 hunk 一张卡片、
/// <c>oldText</c> 为 <see langword="null"/> 表示没有可比对的旧内容。任何一处偏差都会
/// 让 UI 画错块或让模型读到多余的上下文。
/// </remarks>
public sealed class FsResultDiffTests
{
    private static string Lines(int count)
        => string.Join("\n", Enumerable.Range(1, count).Select(index => $"line{index}")) + "\n";

    /// <summary>一比一 <c>:20</c>：单行改动的两侧各带 3 行上下文。</summary>
    [Fact]
    public void ASingleLineChangeYieldsOneHunkWithContextOnBothSides()
    {
        var before = Lines(8);
        var after = before.Replace("line4", "CHANGED", StringComparison.Ordinal);

        var diffs = FsResultDiff.ComputeHunkDiffs("f.txt", before, after);

        var only = Assert.Single(diffs);
        Assert.Equal("f.txt", only.Path);
        Assert.Equal("line1\nline2\nline3\nline4\nline5\nline6\nline7", only.OldText);
        Assert.Equal("line1\nline2\nline3\nCHANGED\nline5\nline6\nline7", only.NewText);
    }

    /// <summary>一比一 <c>:32</c>：散落的多处替换 → 一处改动一张卡片。</summary>
    [Fact]
    public void AScatteredReplaceAllYieldsOneDiffPerHunk()
    {
        var before = Lines(20);
        var after = before
            .Replace("line3", "A", StringComparison.Ordinal)
            .Replace("line16", "B", StringComparison.Ordinal);

        var diffs = FsResultDiff.ComputeHunkDiffs("f.txt", before, after);

        Assert.Equal(2, diffs.Count);
        Assert.Equal("f.txt", diffs[0].Path);
        Assert.Contains("line3", diffs[0].OldText, StringComparison.Ordinal);
        Assert.Contains("A", diffs[0].NewText, StringComparison.Ordinal);
        Assert.Contains("line16", diffs[1].OldText, StringComparison.Ordinal);
        Assert.Contains("B", diffs[1].NewText, StringComparison.Ordinal);

        // 两处是**不同的块**，不是合成一个。
        Assert.DoesNotContain("B", diffs[0].NewText, StringComparison.Ordinal);
        Assert.DoesNotContain("A", diffs[1].NewText, StringComparison.Ordinal);
    }

    /// <summary>一比一 <c>:51</c>：前后相同（空操作）不产出 hunk。</summary>
    [Fact]
    public void IdenticalTextYieldsNoHunks()
        => Assert.Empty(FsResultDiff.ComputeHunkDiffs("f.txt", "same\n", "same\n"));

    /// <summary>一比一 <c>:56</c>：往空内容里插入 → <c>oldText</c> 为 null。</summary>
    [Fact]
    public void APureInsertionIntoEmptyContentReportsNullOldText()
    {
        var diffs = FsResultDiff.ComputeHunkDiffs("f.txt", string.Empty, "brand new\n");

        var only = Assert.Single(diffs);
        Assert.Equal("f.txt", only.Path);
        Assert.Null(only.OldText);
        Assert.Equal("brand new", only.NewText);
    }

    /// <summary>一比一 <c>:62</c>：整份删除 → <c>newText</c> 为空串。</summary>
    [Fact]
    public void APureDeletionOfTheWholeFileReportsEmptyNewText()
    {
        var diffs = FsResultDiff.ComputeHunkDiffs("f.txt", "gone\n", string.Empty);

        var only = Assert.Single(diffs);
        Assert.Equal("f.txt", only.Path);
        Assert.Equal("gone", only.OldText);
        Assert.Equal(string.Empty, only.NewText);
    }

    /// <summary>一比一 <c>:69</c>：没有结尾换行时不能漏出 <c>\ No newline</c> 标记。</summary>
    [Fact]
    public void DropsTheNoNewlineMarkerFromANoTrailingNewlineChange()
    {
        var diffs = FsResultDiff.ComputeHunkDiffs("f.txt", "x", "y");

        var only = Assert.Single(diffs);
        Assert.Equal("f.txt", only.Path);
        Assert.Equal("x", only.OldText);
        Assert.Equal("y", only.NewText);
        // 标记行（以 \ 开头）绝不能渗进 diff 块。
        Assert.DoesNotContain('\\', only.OldText ?? string.Empty);
        Assert.DoesNotContain('\\', only.NewText);
    }

    /// <summary>一比一 <c>:79</c>：上下文是 3 行，20 行文件取第 7–13 行。</summary>
    [Fact]
    public void UsesThreeSurroundingContextLines()
    {
        Assert.Equal(3, FsResultDiff.DiffContext);

        var before = Lines(20);
        var after = before.Replace("line10", "CHANGED", StringComparison.Ordinal);
        var only = Assert.Single(FsResultDiff.ComputeHunkDiffs("f.txt", before, after));

        // 上面 3 行（7,8,9）＋ 改动 ＋ 下面 3 行（11,12,13）＝ 每侧 7 行。
        Assert.Equal(7, only.OldText!.Split('\n').Length);
        Assert.Equal(7, only.NewText.Split('\n').Length);
        Assert.Equal("line7", only.OldText.Split('\n')[0]);
    }

    /// <summary>一比一 <c>:93</c>：收窄一个形状良好的 <c>{ diffs }</c> 载荷。</summary>
    [Fact]
    public void NarrowsAWellFormedDiffsPayload()
    {
        var meta = Meta(("diffs", DiffList(("path", "f.txt"), ("oldText", "a"), ("newText", "b"))));

        var diffs = FsResultDiff.DiffsFromMeta(meta);

        var only = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<FileDiff>>(diffs));
        Assert.Equal("f.txt", only.Path);
        Assert.Equal("a", only.OldText);
        Assert.Equal("b", only.NewText);
    }

    /// <summary>一比一 <c>:98</c>：接受 <c>oldText: null</c>（新建式的 hunk）。</summary>
    [Fact]
    public void AcceptsADiffWhoseOldTextIsNull()
    {
        var meta = Meta(("diffs", DiffList(("path", "f.txt"), ("oldText", null), ("newText", "x"))));

        var diffs = FsResultDiff.DiffsFromMeta(meta);

        var only = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<FileDiff>>(diffs));
        Assert.Null(only.OldText);
        Assert.Equal("x", only.NewText);
    }

    /// <summary>一比一 <c>:103</c>：拒绝 undefined／非对象／数组。</summary>
    [Fact]
    public void RejectsUndefinedNonObjectAndArrayMeta()
    {
        Assert.Null(FsResultDiff.DiffsFromMeta(null));
        Assert.Null(FsResultDiff.DiffsFromMeta("nope"));
        Assert.Null(FsResultDiff.DiffsFromMeta(new List<object?>()));
    }

    /// <summary>一比一 <c>:110</c>：拒绝缺失／空／非数组的 <c>diffs</c>。</summary>
    [Fact]
    public void RejectsMissingEmptyAndNonArrayDiffs()
    {
        Assert.Null(FsResultDiff.DiffsFromMeta(Meta()));
        Assert.Null(FsResultDiff.DiffsFromMeta(Meta(("diffs", new List<object?>()))));
        Assert.Null(FsResultDiff.DiffsFromMeta(Meta(("diffs", "x"))));
    }

    /// <summary>一比一 <c>:117</c>：任一畸形条目就让整份被拒。</summary>
    [Fact]
    public void RejectsADiffsArrayContainingAMalformedEntry()
    {
        // 缺 newText。
        Assert.Null(FsResultDiff.DiffsFromMeta(Meta(("diffs", DiffList(("path", "f.txt"), ("oldText", "a"))))));
        // path 不是字符串。
        Assert.Null(FsResultDiff.DiffsFromMeta(Meta(("diffs", DiffList(("path", 1), ("oldText", "a"), ("newText", "b"))))));
        // oldText 既不是 null 也不是字符串。
        Assert.Null(FsResultDiff.DiffsFromMeta(Meta(("diffs", DiffList(("path", "f"), ("oldText", 5), ("newText", "b"))))));
        // newText 不是字符串。
        Assert.Null(FsResultDiff.DiffsFromMeta(Meta(("diffs", DiffList(("path", "f"), ("oldText", "a"), ("newText", 7))))));
        // 条目是 null／字符串／数组。
        Assert.Null(FsResultDiff.DiffsFromMeta(Meta(("diffs", new List<object?> { null }))));
        Assert.Null(FsResultDiff.DiffsFromMeta(Meta(("diffs", new List<object?> { "x" }))));
        Assert.Null(FsResultDiff.DiffsFromMeta(Meta(("diffs", new List<object?> { new List<object?>() }))));
    }

    private static Dictionary<string, object?> Meta(params (string Key, object? Value)[] entries)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            map[key] = value;
        }

        return map;
    }

    private static List<object?> DiffList(params (string Key, object? Value)[] entries)
        => [Meta(entries)];
}
