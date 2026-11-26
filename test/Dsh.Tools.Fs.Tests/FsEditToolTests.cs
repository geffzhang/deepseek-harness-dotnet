namespace Dsh.Tools.Fs.Tests;

using Dsh.Tools;

using Dsh.Cordis;
using Dsh.Fs;
using Dsh.Fs.Local;
using Dsh.Fs.ObservationPolicy;
using Dsh.Infra;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// `edit` 工具的约束与执行路径（上游 <c>tool-fs/src/edit.ts</c>）。
/// </summary>
/// <remarks>
/// <b>三条 schema 表达不了的约束都在参数校验里</b>，其中"两个字符串相等"最要紧：
/// 那是必然的空操作，放过去会让模型以为改成功了。
/// </remarks>
public sealed class FsEditToolTests
{
    private static ToolExecution Exec() => new(
        new Dsh.Ai.ToolCallId("call-2"), new Dsh.Ai.ToolCallId("call-2"), "edit", null,
        new AbortController().Signal, agentSession: new object());

    private static async Task<(Context Ctx, FsSandboxController Sandbox)> MountAsync(FileSystemFixture fixture)
    {
        var ctx = new Context();
        await ctx.Plugin(LocalFileSystem.Plugin, new LocalFileSystemConfig(fixture.Root)).AwaitAsync();
        await ctx.Plugin(FsObservationPolicy.Plugin).AwaitAsync();
        return (ctx, new FsSandboxController(ctx));
    }

    [Fact]
    public void T2339TheThreeValueConstraintsAreRejectedAndReplaceAllDefaultsToFalse()
    {
        _ = Assert.Throws<ArgumentException>(() => FsEditTool.Parse("  ", "a", "b"));
        _ = Assert.Throws<ArgumentException>(() => FsEditTool.Parse("a.txt", string.Empty, "b"));

        // ⚠️ 相等对是**必然的空操作**：放过去模型会以为改成功了，而文件一个字节都没动。
        var same = Assert.Throws<ArgumentException>(() => FsEditTool.Parse("a.txt", "x", "x"));
        Assert.Contains("must differ", same.Message, StringComparison.Ordinal);

        var parsed = FsEditTool.Parse("a.txt", "x", "y");
        Assert.False(parsed.ReplaceAll);

        // 路径不修剪（与 write 同一条：POSIX 上带空格是另一个文件）。
        Assert.Equal(" a.txt ", FsEditTool.Parse(" a.txt ", "x", "y").FilePath);
    }

    [Fact]
    public void T2340TheEnvelopeSelectsTheAllOccurrencesWording()
    {
        Assert.Equal(
            "The file /ws/a.txt has been updated successfully.",
            FsEditTool.FormatOutput("/ws/a.txt", replaceAll: false));
        Assert.Equal(
            "The file /ws/a.txt has been updated. All occurrences were successfully replaced.",
            FsEditTool.FormatOutput("/ws/a.txt", replaceAll: true));
    }

    [Fact]
    public async Task T2341AnEditAfterAWriteIsGuardedByTheObservedVersion()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (ctx, sandbox) = await MountAsync(fixture);
        var exec = Exec();

        // 先写一次（记下观测），再编辑：守卫来自那次观测，不需要二次读。
        _ = await FsWriteTool.ExecuteAsync(ctx, sandbox, exec, "a.txt", "hello world");
        var edited = await FsEditTool.ExecuteAsync(ctx, sandbox, exec, "a.txt", "world", "there");

        Assert.Equal("hello world", edited.Before);
        Assert.Equal("hello there", edited.After);
        Assert.Equal("hello there", File.ReadAllText(fixture.PathOf("a.txt")));
        Assert.True(Path.IsPathFullyQualified(edited.Path), edited.Path);
    }

    [Fact]
    public async Task T2342AnAmbiguousMatchKeepsItsOwnCode()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (ctx, sandbox) = await MountAsync(fixture);
        var exec = Exec();

        _ = await FsWriteTool.ExecuteAsync(ctx, sandbox, exec, "a.txt", "x x x");

        var ambiguous = await Assert.ThrowsAsync<FsError>(
            () => FsEditTool.ExecuteAsync(ctx, sandbox, exec, "a.txt", "x", "y"));

        // ⚠️ 这一支**不**被升级成沙箱标记或"未读过"的诊断：它是字面量问题，模型该做的
        //    是把 old_string 写得更具体（或 replace_all），而不是重读文件。
        Assert.Equal("FS_AMBIGUOUS_EDIT", ambiguous.Code);
        Assert.Equal("x x x", File.ReadAllText(fixture.PathOf("a.txt")));
    }
}
