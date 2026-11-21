namespace Dsh.Tools.Tests;

/// <summary>
/// 有界输出环判据（上游 <c>jobs/jobs-local/tests/ring.spec.ts</c>，5 条全落）。
/// </summary>
/// <remarks>
/// <b>⚠️ 偏移是 UTF-8 字节、绝对的。</b> `'héllo'` 是 6 字节、`'wörld'` 从偏移 6 起；
/// 用 UTF-16 码元算会把第二块的 at 写成 5，后面全错。
/// </remarks>
public sealed class OutputRingTests
{
    // record 对 IReadOnlyList 成员是引用相等；这里按序列/标量分别断言。
    private static void AssertRead(
        OutputRead actual,
        IEnumerable<OutputChunk> expectedChunks,
        long expectedNext,
        bool expectedLossy)
    {
        Assert.Equal(expectedChunks, actual.Chunks);
        Assert.Equal(expectedNext, actual.Next);
        Assert.Equal(expectedLossy, actual.Lossy);
    }

    [Fact]
    public void AssignsAbsoluteOffsetsByUtf8ByteLengthAndDropsEmptyChunks()
    {
        var ring = new OutputRing();
        Assert.False(ring.Append("", null, 1024));
        Assert.True(ring.Append("héllo", new JobAppendOptions(Channel: "stdout"), 1024));
        Assert.True(ring.Append("wörld", new JobAppendOptions(Channel: "stderr", GapBefore: true), 1024));

        Assert.Equal(12, ring.Total);
        Assert.Equal(0, ring.Earliest);
        Assert.Equal(12, ring.RetainedBytes);
        AssertRead(
            ring.ReadFrom(0),
            [
                new OutputChunk(0, "héllo", "stdout"),
                new OutputChunk(6, "wörld", "stderr", true),
            ],
            12,
            false);
    }

    [Fact]
    public void ReadsFromAForeignOffsetByReturningTheWholeOverlappingChunk()
    {
        var ring = new OutputRing();
        ring.Append("abc", null, 1024);
        ring.Append("def", null, 1024);

        Assert.Equal([new OutputChunk(3, "def")], ring.ReadFrom(4).Chunks); // 从块中间读仍给整块
        AssertRead(ring.ReadFrom(6), [], 6, false); // 读到尾：空、非 lossy
    }

    [Fact]
    public void TrimsWholeHeadChunksPastTheCapAndReportsTheEvictedSpanAsLossy()
    {
        var ring = new OutputRing();
        ring.Append("aaaa", null, 8);
        ring.Append("bbbb", null, 8);
        ring.Append("cc", null, 8);
        // 10 字节 > cap 8 ⇒ 最老整块（4 字节）被淘汰。
        Assert.Equal(4, ring.Earliest);
        Assert.Equal(6, ring.RetainedBytes);
        AssertRead(
            ring.ReadFrom(0),
            [new OutputChunk(4, "bbbb"), new OutputChunk(8, "cc")],
            10,
            true);
        Assert.False(ring.ReadFrom(4).Lossy); // 从 earliest 读不丢
    }

    [Fact]
    public void KeepsALoneOversizedChunkAsAUtf8SafeTailMarkedGapBefore()
    {
        var ring = new OutputRing();
        // 3 个两字节码点 = 6 字节；3 字节 cap 不能从码点中间切。
        ring.Append("ééé", null, 3);

        Assert.Equal(2, ring.RetainedBytes);
        Assert.Equal(4, ring.Earliest);
        AssertRead(
            ring.ReadFrom(0),
            [new OutputChunk(4, "é", null, true)],
            6,
            true);
    }

    [Fact]
    public void ReTrimsToASmallerCapOnDemandAndLeavesTotalUntouched()
    {
        var ring = new OutputRing();
        ring.Append("12345678", null, 64);
        ring.Append("abcdefgh", null, 64);
        ring.Trim(8);

        Assert.Equal(16, ring.Total);
        Assert.Equal(8, ring.Earliest);
        AssertRead(ring.ReadFrom(8), [new OutputChunk(8, "abcdefgh")], 16, false);

        var empty = new OutputRing();
        empty.Trim(1); // 空环 trim 是 no-op，earliest 留在 total（0）
        Assert.Equal(0, empty.Earliest);
    }
}
