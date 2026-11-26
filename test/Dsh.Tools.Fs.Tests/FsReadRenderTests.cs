namespace Dsh.Tools.Fs.Tests;

using Dsh.Fs;
using Dsh.Tools.Fs;

/// <summary>
/// 读窗口与信封（上游 <c>tool-fs/src/read-render.ts</c>）。
/// </summary>
/// <remarks>
/// <b>三个上限叠加，优先级不能换</b>：行数 → 字节（撞上就停）→ 单行（先截断再算字节）。
/// 顺序一换，同样的输入就会给出不同的 <c>truncatedByBytes</c> 与不同的续读提示。
/// </remarks>
public sealed class FsReadRenderTests
{
    private static async IAsyncEnumerable<string> Chunks(params string[] chunks)
    {
        foreach (var chunk in chunks)
        {
            yield return chunk;
            await Task.Yield();
        }
    }

    private static ReadWindow Window(
        long offset = 1, long limit = 2000, int maxLineLength = 2000, int maxBytes = 50 * 1024) =>
        new(offset, limit, maxLineLength, maxBytes);

    [Fact]
    public async Task T2353LinesAreOneBasedNumberedAndCarriageReturnsAreStripped()
    {
        var window = await FsReadRender.BuildWindowAsync(
            Chunks("one\r\ntwo\nthree"), Window(offset: 2, limit: 2), "a.txt");

        // 行号是**文件自己的**（从 offset 起也不重数）。
        Assert.Equal([2L, 3L], window.Lines.Select(line => line.Number));
        Assert.Equal(["two", "three"], window.Lines.Select(line => line.Text));
        Assert.Equal(3, window.TotalLines);
        Assert.False(window.TruncatedByBytes);
    }

    [Fact]
    public async Task T2354ALineLongerThanTheCapIsTruncatedWithASuffix()
    {
        var window = await FsReadRender.BuildWindowAsync(
            Chunks(new string('x', 50)), Window(maxLineLength: 10), "a.txt");

        // ⚠️ 后缀是给模型看的"这一行被截了"——没有它，模型会以为文件里就是这 10 个字符。
        Assert.Equal(
            new string('x', 10) + "... (line truncated to 10 chars)",
            Assert.Single(window.Lines).Text);
    }

    [Fact]
    public async Task T2355TheByteCapStopsTheScanAndMarksIt()
    {
        // 每行 4 字符 ＋ 换行 ≈ 5 字节；上限 12 ⇒ 只装得下两行多，第三行撞上就停。
        var window = await FsReadRender.BuildWindowAsync(
            Chunks("aaaa\nbbbb\ncccc\ndddd\n"), Window(maxBytes: 12), "a.txt");

        Assert.True(window.TruncatedByBytes);
        Assert.Equal(2, window.Lines.Count);

        // 撞字节上限之后**不再往下扫**：总数停在被截断的位置，而不是文件的真实总行数。
        // （上游同一条：扫描是为了给"续读"定位，而不是为了报总数。）
        Assert.True(window.TotalLines <= 4);
    }

    [Fact]
    public async Task T2356AnOffsetPastEndOfFileIsNotFoundButAnEmptyFileAtOneIsFine()
    {
        var past = await Assert.ThrowsAsync<FsError>(
            () => FsReadRender.BuildWindowAsync(Chunks("one\ntwo\n"), Window(offset: 9), "a.txt"));
        Assert.Equal("FS_NOT_FOUND", past.Code);
        Assert.Contains("out of range", past.Message, StringComparison.Ordinal);

        // 空文件从第 1 行读是合法的（它就是没有行）。
        var empty = await FsReadRender.BuildWindowAsync(Chunks(), Window(), "a.txt");
        Assert.Empty(empty.Lines);
        Assert.Equal(0, empty.TotalLines);
    }

    [Fact]
    public void T2357TheFooterDependsOnWhyTheWindowEnded()
    {
        var lines = new[] { new FileTextLine(1, "a"), new FileTextLine(2, "b") };

        // 到头。
        Assert.Contains(
            "(End of file - total 2 lines)",
            FsReadRender.FormatReadOutput("/ws/a.txt", new FileReadOutcome(1, lines, 2)),
            StringComparison.Ordinal);

        // 还有更多 ⇒ 给续读起点。
        Assert.Contains(
            "(Showing lines 1-2 of 9. Use offset=3 to continue.)",
            FsReadRender.FormatReadOutput("/ws/a.txt", new FileReadOutcome(1, lines, 9)),
            StringComparison.Ordinal);

        // 撞字节上限 ⇒ **不报总行数**（可能还没扫完，报出来会让人以为那就是全部）。
        var capped = FsReadRender.FormatReadOutput("/ws/a.txt", new FileReadOutcome(1, lines, 9, TruncatedByBytes: true));
        Assert.Contains("(Output capped. Showing lines 1-2. Use offset=3 to continue.)", capped, StringComparison.Ordinal);
        Assert.DoesNotContain("of 9", capped, StringComparison.Ordinal);
    }

    [Fact]
    public void T2358MetaNarrowingRejectsOutOfOrderOrOutOfRangeLines()
    {
        Dictionary<string, object?> Meta(params object?[] numbers) => new(StringComparer.Ordinal)
        {
            ["path"] = "/ws/a.txt",
            ["offset"] = 2,
            ["totalLines"] = 5,
            ["lines"] = numbers.Select(n => (object?)new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["number"] = n,
                ["text"] = "x",
            }).ToList(),
        };

        Assert.NotNull(FsReadRender.ReadMetaFromMeta(Meta(2, 3)));

        // 行号小于 offset、乱序、越过总数、行号为 0 —— 四种都退回通用卡片（null），而不是抛。
        Assert.Null(FsReadRender.ReadMetaFromMeta(Meta(1, 3)));
        Assert.Null(FsReadRender.ReadMetaFromMeta(Meta(3, 2)));
        Assert.Null(FsReadRender.ReadMetaFromMeta(Meta(2, 9)));
        Assert.Null(FsReadRender.ReadMetaFromMeta(Meta(0)));

        // 形状不对也是 null。
        Assert.Null(FsReadRender.ReadMetaFromMeta("not a map"));
        Assert.Null(FsReadRender.ReadMetaFromMeta(null));
    }
}
