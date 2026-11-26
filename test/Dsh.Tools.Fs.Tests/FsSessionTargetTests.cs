namespace Dsh.Tools.Fs.Tests;

using Dsh.Tools;

using Dsh.Cordis;
using Dsh.Fs;
using Dsh.Fs.Local;
using Dsh.Infra;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// 文件工具的两个底座：会话 cwd 与"读必须是常规文件"（上游 <c>session-cwd.ts</c> ＋ <c>read-target.ts</c>）。
/// </summary>
/// <remarks>
/// <b>agent 那条正向路本片没有判据，理由写在第 4 条上。</b> 它要工作目录服务真正装配好
/// （投影注册表 ＋ 会话），而那条链在 <c>Dsh.WorkingDirectory.Tests</c> 与
/// <c>Dsh.Boot.Host.Tests</c> 里各有判据（21 ＋ 若干）。这里钉的是**本层自己的决定**：
/// 无主体时不给 cwd、缺席时先记账再抛、非文件不记账、以及缺服务时响亮失败。
/// </remarks>
public sealed class FsSessionTargetTests
{
    private static async Task<(Context Ctx, FileSystem Fs)> MountAsync(FileSystemFixture fixture)
    {
        var ctx = new Context();
        await ctx.Plugin(
            LocalFileSystem.Plugin,
            new LocalFileSystemConfig(fixture.Root)).AwaitAsync();

        return (ctx, ctx.Get<FileSystem>(FileSystem.ServiceName)!);
    }

    private static ToolExecution Exec(object? agent = null) => new(
        new Dsh.Ai.ToolCallId("call-1"), new Dsh.Ai.ToolCallId("call-1"), "read", null,
        new AbortController().Signal, agent);

    [Fact]
    public async Task T2324WithoutAnAgentTheCwdComesFromTheProviderDefault()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (ctx, _) = await MountAsync(fixture);
        _ = fixture.WriteText("a.txt", "hi");

        // 相对路径按**后端配置的** cwd 解析：无主体调用不覆盖它。
        var (target, info) = await FsSessionTarget.ResolveRegularReadTargetAsync(ctx, Exec(), "a.txt");

        Assert.Equal(FsEntryType.File, info.Type);
        Assert.Equal(Path.GetFullPath(fixture.PathOf("a.txt")), target.TargetKey.Value.Replace('/', Path.DirectorySeparatorChar));
    }

    [Fact]
    public async Task T2325AnAbsentTargetIsObservedAsAbsentBeforeItThrows()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (ctx, _) = await MountAsync(fixture);

        var seen = new List<FsObservation>();
        _ = ctx.On(FsEvents.Observed, args =>
        {
            if (args is [_, FsObservation observation, ..])
            {
                seen.Add(observation);
            }

            return null;
        });

        var error = await Assert.ThrowsAsync<FsError>(
            () => FsSessionTarget.ResolveRegularReadTargetAsync(ctx, Exec(), "missing.txt"));

        Assert.Equal("FS_NOT_FOUND", error.Code);
        Assert.Contains("not found", error.Message, StringComparison.Ordinal);

        // ⚠️ 先记账再抛：这条记录让后续写入拿到 createIfAbsent（"我知道它不在"），
        //    而不是落进"从没见过"那一支（那会让写入变成盲创建并被策略拒）。
        Assert.IsType<FsObservation.Absent>(Assert.Single(seen));
    }

    [Fact]
    public async Task T2326ANonRegularTargetIsRejectedWithoutAnObservation()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (ctx, _) = await MountAsync(fixture);
        _ = Directory.CreateDirectory(fixture.PathOf("dir"));

        var seen = 0;
        _ = ctx.On(FsEvents.Observed, _ =>
        {
            seen++;
            return null;
        });

        var error = await Assert.ThrowsAsync<FsError>(
            () => FsSessionTarget.ResolveRegularReadTargetAsync(ctx, Exec(), "dir"));

        Assert.Equal("FS_NOT_REGULAR_FILE", error.Code);

        // ⚠️ **看见目录不等于"这个路径上有个可写的目标"**：不记观测。
        Assert.Equal(0, seen);
    }

    [Fact]
    public async Task T2327AnAgentCallWithoutTheSessionBridgeFailsLoudly()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (ctx, _) = await MountAsync(fixture);
        _ = fixture.WriteText("a.txt", "hi");

        // 有主体、但 agentSession／workingDirectory 都没装：**响亮失败**，
        // 不退回"没有 cwd"——那会让这次调用静默地按进程目录解析，读到另一个文件。
        _ = await Assert.ThrowsAsync<InvalidOperationException>(
            () => FsSessionTarget.ResolveRegularReadTargetAsync(ctx, Exec(new object()), "a.txt"));
    }
}
