namespace Dsh.Fs.Local.Tests;

using Dsh.Fs;

using System.Text;

using Dsh.TestSupport.Fixtures;

/// <summary>
/// 本地文件系统的读取原语（上游 <c>packages/fs/fs-local/src/fsio.ts</c>；
/// 判据 <c>tests/fsio.spec.ts</c> 的 <c>readWholeText</c> 6 条、<c>streamWholeText</c> 6 条、
/// <c>readTextForDiff</c> 可落的 4 条）。
/// </summary>
/// <remarks>
/// <b>⚠️ <c>readTextForDiff</c> 另有 6 条留后</b>：它们要用 <c>vi.doMock('node:fs/promises')</c>
/// 注入「描述符 stat 后文件被缩短／增长」「打开后不再是普通文件」「非 errno 故障」
/// 「逐块读的取消观察」，本仓没有该注入手段的等价物。本片**不声明它们的后果**。
/// </remarks>
public sealed class LocalFsReadTests
{
    private static LocalTarget TargetOf(FileSystemFixture fixture, string relative) =>
        new(fixture.PathOf(relative), FsTargetKey.Of(fixture.PathOf(relative)));

    // ── readWholeText（6 条）───────────────────────────────────────────────

    /// <summary>一比一 <c>:338</c>：读一个小文件。</summary>
    [Fact]
    public async Task ReadsASmallFile()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("a.txt", "one\ntwo\nthree");

        Assert.Equal(
            "one\ntwo\nthree",
            await LocalFsRead.ReadWholeTextAsync(TargetOf(fixture, "a.txt")));
    }

    /// <summary>一比一 <c>:345</c>：缺文件报 <c>FS_NOT_FOUND</c>、目录报 <c>FS_NOT_REGULAR_FILE</c>。</summary>
    /// <remarks>
    /// <b>两个码必须不同。</b> 缺失可能是竞态，目录是明确的用错——调用方对它们的处置不同。
    /// </remarks>
    [Fact]
    public async Task RejectsAMissingFileAndADirectory()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.MkDir("sub");

        var missing = await Assert.ThrowsAsync<FsError>(
            () => LocalFsRead.ReadWholeTextAsync(TargetOf(fixture, "nope")));
        Assert.Equal("FS_NOT_FOUND", missing.Code);

        var directory = await Assert.ThrowsAsync<FsError>(
            () => LocalFsRead.ReadWholeTextAsync(TargetOf(fixture, "sub")));
        Assert.Equal("FS_NOT_REGULAR_FILE", directory.Code);
    }

    /// <summary>一比一 <c>:351</c>：二进制（NUL）与非法 UTF-8 都报 <c>FS_NOT_TEXT</c>。</summary>
    [Fact]
    public async Task RejectsBinaryAndInvalidUtf8()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteBytes("bin", [0x68, 0x00, 0x69]);
        _ = fixture.WriteBytes("bad", [0x68, 0xFF, 0x69]);

        var binary = await Assert.ThrowsAsync<FsError>(
            () => LocalFsRead.ReadWholeTextAsync(TargetOf(fixture, "bin")));
        Assert.Equal("FS_NOT_TEXT", binary.Code);

        var invalid = await Assert.ThrowsAsync<FsError>(
            () => LocalFsRead.ReadWholeTextAsync(TargetOf(fixture, "bad")));
        Assert.Equal("FS_NOT_TEXT", invalid.Code);
    }

    /// <summary>一比一 <c>:359</c>：预先中止的信号被尊重（<c>FS_ABORTED</c>）。</summary>
    [Fact]
    public async Task HonorsAPreAbortedSignal()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("a.txt", "one");

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => LocalFsRead.ReadWholeTextAsync(TargetOf(fixture, "a.txt"), cts.Token));

        Assert.IsAssignableFrom<OperationCanceledException>(error);
    }

    /// <summary>一比一 <c>:365</c>：活着的（未中止）信号照常通过。</summary>
    [Fact]
    public async Task PassesALiveSignalThrough()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("a.txt", "one\ntwo");

        using var cts = new CancellationTokenSource();
        Assert.Equal(
            "one\ntwo",
            await LocalFsRead.ReadWholeTextAsync(TargetOf(fixture, "a.txt"), cts.Token));
    }

    /// <summary>
    /// 一比一 <c>:371</c>：读**中途**的中止也变成 <c>FS_ABORTED</c>。
    /// </summary>
    /// <remarks>
    /// 上游的造法是「在同步入口检查之后、<c>readFile</c> 之前中止」。
    /// 本仓的等价物：先取到 token 再取消——用一个大文件确保读取真的还在进行。
    /// </remarks>
    [Fact]
    public async Task TranslatesAMidReadAbortIntoFsAborted()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("a.txt", new string('x', 200_000));

        using var cts = new CancellationTokenSource();
        var pending = LocalFsRead.ReadWholeTextAsync(TargetOf(fixture, "a.txt"), cts.Token);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    // ── streamWholeText（6 条）─────────────────────────────────────────────

    /// <summary>一比一 <c>:645</c>：把整个文件流成解码文本。</summary>
    [Fact]
    public async Task StreamsTheWholeFileAsDecodedText()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("a.txt", "one\ntwo");

        Assert.Equal("one\ntwo", await CollectAsync(LocalFsRead.StreamWholeTextAsync(TargetOf(fixture, "a.txt"))));
    }

    /// <summary>
    /// 一比一 <c>:651</c>：大的多块文件也正确。
    /// </summary>
    /// <remarks>
    /// <b>这条钉的是跨块解码。</b> 把一个多字节字符切在块边界上，直接解码会误报
    /// <c>FS_NOT_TEXT</c>——而这正是「文件是好的、代码是坏的」那类最难查的错。
    /// </remarks>
    [Fact]
    public async Task StreamsALargeMultiChunkFileCorrectly()
    {
        using var fixture = FileSystemFixture.Create();

        // 中文每个字符 3 字节，用足够多的量跨过 64K 的块边界。
        var content = string.Concat(Enumerable.Repeat("中文内容测试", 20_000));
        _ = fixture.WriteText("big.txt", content);

        Assert.Equal(content, await CollectAsync(LocalFsRead.StreamWholeTextAsync(TargetOf(fixture, "big.txt"))));
    }

    /// <summary>一比一 <c>:658</c>：缺文件、目录、二进制、非法 UTF-8 都被拒。</summary>
    [Fact]
    public async Task RejectsMissingDirectoryBinaryAndInvalidUtf8()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.MkDir("sub");
        _ = fixture.WriteBytes("bin", [0x68, 0x00, 0x69]);
        _ = fixture.WriteBytes("bad", [0x68, 0xFF, 0x69]);

        Assert.Equal(
            "FS_NOT_FOUND",
            (await Assert.ThrowsAsync<FsError>(
                () => CollectAsync(LocalFsRead.StreamWholeTextAsync(TargetOf(fixture, "nope"))))).Code);
        Assert.Equal(
            "FS_NOT_REGULAR_FILE",
            (await Assert.ThrowsAsync<FsError>(
                () => CollectAsync(LocalFsRead.StreamWholeTextAsync(TargetOf(fixture, "sub"))))).Code);
        Assert.Equal(
            "FS_NOT_TEXT",
            (await Assert.ThrowsAsync<FsError>(
                () => CollectAsync(LocalFsRead.StreamWholeTextAsync(TargetOf(fixture, "bin"))))).Code);
        Assert.Equal(
            "FS_NOT_TEXT",
            (await Assert.ThrowsAsync<FsError>(
                () => CollectAsync(LocalFsRead.StreamWholeTextAsync(TargetOf(fixture, "bad"))))).Code);
    }

    /// <summary>一比一 <c>:667</c>：预先中止的信号被尊重。</summary>
    [Fact]
    public async Task StreamHonorsAPreAbortedSignal()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("a.txt", "one");

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CollectAsync(LocalFsRead.StreamWholeTextAsync(TargetOf(fixture, "a.txt"), cts.Token)));
    }

    /// <summary>一比一 <c>:673</c>：活着的信号照常通过。</summary>
    [Fact]
    public async Task StreamPassesALiveSignalThrough()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("a.txt", "one\ntwo");

        using var cts = new CancellationTokenSource();
        Assert.Equal(
            "one\ntwo",
            await CollectAsync(LocalFsRead.StreamWholeTextAsync(TargetOf(fixture, "a.txt"), cts.Token)));
    }

    /// <summary>一比一 <c>:679</c>：流**中途**的中止也变成 <c>FS_ABORTED</c>。</summary>
    [Fact]
    public async Task StreamTranslatesAMidStreamAbortIntoFsAborted()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteText("big.txt", new string('x', 400_000));

        using var cts = new CancellationTokenSource();
        var pending = CollectAsync(LocalFsRead.StreamWholeTextAsync(TargetOf(fixture, "big.txt"), cts.Token));
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    // ── readTextForDiff（4 条）────────────────────────────────────────────

    /// <summary>
    /// 一比一 <c>:381</c>：只有**严格低于**上限时才返回规范化文本。
    /// </summary>
    /// <remarks>
    /// <b>「严格低于」是最容易写成 `&lt;=` 的一处。</b> 上游是 `size &gt;= maxBytes` 即拒；
    /// 判据给 <c>"a\r\nb"</c>（4 字节）：上限 4 → <c>null</c>、上限 5 → <c>"a\nb"</c>。
    /// </remarks>
    [Fact]
    public void ReturnsNormalizedTextOnlyWhenStrictlyBelowTheLimit()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.WriteText("basis.txt", "a\r\nb");

        Assert.Equal("a\nb", LocalFsRead.ReadTextForDiff(file, 5));
        Assert.Null(LocalFsRead.ReadTextForDiff(file, 4));
    }

    /// <summary>
    /// 一比一 <c>:388</c>：以**打开时文件的实际大小**为准，不信调用方之前看到的路径大小。
    /// </summary>
    [Fact]
    public void BoundsTheActualOpenedFileRatherThanAnEarlierPathSize()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.WriteText("replaced.txt", "tiny");
        var earlierSize = new FileInfo(file).Length;

        _ = fixture.WriteText("replaced.txt", "123456789");

        Assert.True(earlierSize < 8);
        Assert.Null(LocalFsRead.ReadTextForDiff(file, 8));
    }

    /// <summary>一比一 <c>:461</c>：文件在打开前就没了（删除竞态）→ <c>null</c>。</summary>
    [Fact]
    public void ReturnsNullWhenTheFileVanishesBeforeTheBasisOpen()
    {
        using var fixture = FileSystemFixture.Create();

        Assert.Null(LocalFsRead.ReadTextForDiff(fixture.PathOf("deleted-after-preflight.txt"), 32));
    }

    /// <summary>一比一 <c>:519</c>：二进制与非法 UTF-8 都返回 <c>null</c>（不抛）。</summary>
    /// <remarks>
    /// <b>注意与 <see cref="ReadsASmallFile"/> 那族的区别</b>：读正文时非法 UTF-8 抛
    /// <c>FS_NOT_TEXT</c>，而读 diff 基线时**降级成 null**——基线是可选的，
    /// 不能因为它坏了就让已经提交的写入失败。
    /// </remarks>
    [Fact]
    public void ReturnsNullForBinaryAndInvalidUtf8()
    {
        using var fixture = FileSystemFixture.Create();
        _ = fixture.WriteBytes("bin", [0x68, 0x00, 0x69]);
        _ = fixture.WriteBytes("bad", [0x68, 0xFF, 0x69]);

        Assert.Null(LocalFsRead.ReadTextForDiff(fixture.PathOf("bin"), 8));
        Assert.Null(LocalFsRead.ReadTextForDiff(fixture.PathOf("bad"), 8));
    }

    /// <summary>一比一 <c>:526</c>：预先中止的信号被尊重（**这条照抛，不降级**）。</summary>
    /// <remarks>
    /// <b>与上一条正好相反：取消不是「基线坏了」而是「调用方不要了」。</b>
    /// 两者都归到 null 会让取消静默失效。
    /// </remarks>
    [Fact]
    public void DiffHonorsAPreAbortedSignal()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.WriteText("basis.txt", "text");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(
            () => LocalFsRead.ReadTextForDiff(file, 8, cts.Token));
    }

    /// <summary>
    /// 甲：**读中途**的取消也照抛（不降级成 null）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这条补的是一个真实的覆盖盲区。</b> 上游那条判据只造了「入口就取消」——
    /// 而入口检查在 `try` **之外**，所以它连 `catch` 分支都走不到。
    /// 「取消降级成 null」这个缺陷只有在**读已经开始之后**取消才暴露；
    /// 没有这条，把 `catch (FsError) { throw; }` 改成 `return null` 不会有任何判据变红
    /// （§473 的变异 M6 实测如此）。
    /// </remarks>
    [Fact]
    public async Task DiffTranslatesAMidReadAbortIntoFsAborted()
    {
        using var fixture = FileSystemFixture.Create();
        var file = fixture.WriteText("big.txt", new string('x', 400_000));

        using var cts = new CancellationTokenSource();
        var pending = Task.Run(() => LocalFsRead.ReadTextForDiff(file, 400_001, cts.Token));
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }

    /// <summary>收集一个异步流的所有块。</summary>
    /// <param name="source">流。</param>
    /// <returns>拼起来的文本。</returns>
    private static async Task<string> CollectAsync(IAsyncEnumerable<string> source)
    {
        var builder = new StringBuilder();
        await foreach (var chunk in source)
        {
            _ = builder.Append(chunk);
        }

        return builder.ToString();
    }
}
