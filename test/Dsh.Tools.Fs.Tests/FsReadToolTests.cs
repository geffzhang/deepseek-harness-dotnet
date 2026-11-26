namespace Dsh.Tools.Fs.Tests;

using Dsh.Cordis;
using Dsh.Fs;
using Dsh.Fs.Local;
using Dsh.Fs.ObservationPolicy;
using Dsh.Infra;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// `read` 的执行路径（上游 <c>read.ts</c> 的 <c>execute</c>）。
/// </summary>
/// <remarks>
/// <b>本片是"接线"而不是"算法"</b>：窗口与信封在 §678 已有 6 条判据。这里钉的是三件只有这一层
/// 才会错的事——行号是文件自己的、流式与整份读给出同一份结果、以及读完之后**记了观测**
/// （那条记录是后续 `edit` 能拿到版本的前提）。
/// </remarks>
public sealed class FsReadToolTests
{
    private static ToolExecution Exec() => new(
        new Dsh.Ai.ToolCallId("call-3"), new Dsh.Ai.ToolCallId("call-3"), "read", null,
        new AbortController().Signal, agentSession: new object());

    private static readonly ReadToolCaps Caps = new(
        Limit: FsReadToolArgs.DefaultLimit,
        MaxLineLength: FsReadRender.DefaultMaxLineLength,
        MaxBytes: FsReadRender.DefaultMaxBytes,
        StreamMinSize: FsReadToolArgs.DefaultStreamMinSize);

    private static async Task<Context> MountAsync(FileSystemFixture fixture, bool withPolicy = false)
    {
        var ctx = new Context();
        await ctx.Plugin(LocalFileSystem.Plugin, new LocalFileSystemConfig(fixture.Root)).AwaitAsync();
        if (withPolicy)
        {
            await ctx.Plugin(FsObservationPolicy.Plugin).AwaitAsync();
        }

        return ctx;
    }

    [Fact]
    public async Task T2359AWholeFileReadKeepsTheFilesOwnLineNumbersAndHonoursTheWindow()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var ctx = await MountAsync(fixture);
        _ = fixture.WriteText("a.txt", "one\ntwo\nthree\nfour\n");

        var result = await FsReadTool.ExecuteAsync(ctx, Caps, Exec(), "a.txt", offset: 2, limit: 2);

        // 行号是**文件自己的**（从 offset 起不重数）；总数是精确的。
        Assert.Equal([2L, 3L], result.Lines.Select(line => line.Number));
        Assert.Equal(["two", "three"], result.Lines.Select(line => line.Text));
        Assert.Equal(4, result.TotalLines);
        Assert.Equal(2, result.Offset);
        Assert.True(Path.IsPathFullyQualified(result.Path), result.Path);
    }

    [Fact]
    public async Task T2360TheStreamingPathGivesTheSameWindowAsTheWholeFilePath()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var ctx = await MountAsync(fixture);
        _ = fixture.WriteText("a.txt", "one\ntwo\nthree\n");

        var whole = await FsReadTool.ExecuteAsync(ctx, Caps, Exec(), "a.txt");

        // 阈值压到 1 字节 ⇒ 同一个文件走**流式**那条路。
        var streamed = await FsReadTool.ExecuteAsync(ctx, Caps with { StreamMinSize = 1 }, Exec(), "a.txt");

        Assert.Equal(whole.Lines.Select(line => (line.Number, line.Text)),
            streamed.Lines.Select(line => (line.Number, line.Text)));
        Assert.Equal(whole.TotalLines, streamed.TotalLines);
    }

    [Fact]
    public async Task T2361AReadRecordsThePresentObservationSoTheNextEditHasAVersion()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var ctx = await MountAsync(fixture, withPolicy: true);
        var exec = Exec();
        _ = fixture.WriteText("a.txt", "hello world");

        _ = await FsReadTool.ExecuteAsync(ctx, Caps, exec, "a.txt");

        // ⚠️ 这一条是端到端的：**只有读完真的记了观测**，编辑意图才给得出那个版本——
        //    否则模型"读了再改"这条最常规的路径会被判"没读过"。
        var target = await ctx.Get<FileSystem>(FileSystem.ServiceName)!.ResolveAsync("a.txt");
        var raw = ctx.Waterfall(
            FsEvents.EditIntent,
            [target, exec],
            static () => Task.FromResult<object?>(null));

        Assert.NotNull(Assert.IsType<FsVersionGuard>(raw));
    }

    [Fact]
    public async Task T2362AnOffsetPastEndOfFileIsReportedAsNotFound()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var ctx = await MountAsync(fixture);
        _ = fixture.WriteText("a.txt", "one\n");

        var error = await Assert.ThrowsAsync<FsError>(
            () => FsReadTool.ExecuteAsync(ctx, Caps, Exec(), "a.txt", offset: 5));

        Assert.Equal("FS_NOT_FOUND", error.Code);
        Assert.Contains("out of range", error.Message, StringComparison.Ordinal);
    }
}
