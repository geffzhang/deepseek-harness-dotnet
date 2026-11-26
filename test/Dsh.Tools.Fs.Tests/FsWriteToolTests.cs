namespace Dsh.Tools.Fs.Tests;

using Dsh.Tools;

using Dsh.Cordis;
using Dsh.Fs;
using Dsh.Fs.Local;
using Dsh.Fs.ObservationPolicy;
using Dsh.Infra;
using Dsh.Sandbox;
using Dsh.TestSupport.Fixtures;

using Mode = Dsh.Session.SandboxMode;

/// <summary>
/// `write` 的执行路径（上游 <c>write.ts</c> 的 <c>execute</c>）。
/// </summary>
/// <remarks>
/// <b>这三条是整条链第一次以"工具调用"的形状跑通：</b>解析 → <c>fs/write-intent</c> 决策 →
/// 原子写 → 记观测 → 回执。§662 的观测策略此前全是手工派发事件的判据，这里是它第一次
/// 出现在一条真实路径上。
/// </remarks>
public sealed class FsWriteToolTests
{
    private sealed class OwnerExec(object session) : IFsObservationActor
    {
        public object? AgentSession { get; } = session;
    }

    /// <summary>一次 `write` 执行；带会话键，观测才记得到正确的 owner 名下（`C393`）。</summary>
    private static ToolExecution Exec() => new(
        new Dsh.Ai.ToolCallId("call-1"), new Dsh.Ai.ToolCallId("call-1"), "write", null,
        new AbortController().Signal, agentSession: new object());

    /// <summary>裸本地后端 ＋ 观测策略（就是生产里那套组合）。</summary>
    private static async Task<(Context Ctx, FsSandboxController Sandbox)> MountAsync(FileSystemFixture fixture)
    {
        var ctx = new Context();
        await ctx.Plugin(
            LocalFileSystem.Plugin,
            new LocalFileSystemConfig(fixture.Root)).AwaitAsync();
        await ctx.Plugin(FsObservationPolicy.Plugin).AwaitAsync();

        return (ctx, new FsSandboxController(ctx));
    }

    [Fact]
    public async Task T2336TheFirstWriteCreatesAndReportsNoBeforeBasis()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (ctx, sandbox) = await MountAsync(fixture);

        var result = await FsWriteTool.ExecuteAsync(ctx, sandbox, Exec(), "a.txt", "one");

        Assert.Equal(FsWriteOperation.Create, result.Operation);
        Assert.Null(result.Before);
        Assert.Equal("one", result.After);
        Assert.Equal("one", File.ReadAllText(fixture.PathOf("a.txt")));
        Assert.True(Path.IsPathFullyQualified(result.Path), result.Path);
    }

    [Fact]
    public async Task T2337TheSecondWriteIsGuardedByTheObservationAndReportsTheOldText()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (ctx, sandbox) = await MountAsync(fixture);
        var exec = Exec();

        _ = await FsWriteTool.ExecuteAsync(ctx, sandbox, exec, "a.txt", "one");
        var second = await FsWriteTool.ExecuteAsync(ctx, sandbox, exec, "a.txt", "two");

        // ⚠️ 第二次写入的守卫来自**上一次的观测**（策略层记的版本），不是工具层的 stat：
        //    所以它落在 update 且带得回旧文本。
        Assert.Equal(FsWriteOperation.Update, second.Operation);
        Assert.Equal("one", second.Before);
        Assert.Equal("two", second.After);
        Assert.Equal("two", File.ReadAllText(fixture.PathOf("a.txt")));
    }

    [Fact]
    public async Task T2338ADenialArrivesAsTheSharedMarkerWithItsCodePreserved()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var readOnly = new SandboxExecutionPolicy(Mode.ReadOnly, fixture.Root);

        // 围栏的后端 ＋ 同一个对象充当策略解析面与逐次策略接缝（生产里是 SandboxPolicyService）。
        var ctx = new Context();
        _ = ctx.Provide("sandboxPolicy", new ReadOnlyPolicy(readOnly));
        await ctx.Plugin(Dsh.Fs.Sandbox.SandboxedFileSystem.Plugin, new LocalFileSystemConfig(fixture.Root))
            .AwaitAsync();

        var error = await Assert.ThrowsAsync<FsError>(
            () => FsWriteTool.ExecuteAsync(ctx, new FsSandboxController(ctx), Exec(), "a.txt", "nope"));

        // ⚠️ 码保留（重试与观察者按它分支），文案换成与 bash 逐字相同的标记。
        Assert.Equal("FS_SANDBOX_DENIED", error.Code);
        Assert.Contains("[sandbox:", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(fixture.PathOf("a.txt")));
    }

    /// <summary>既是 L4 的解析面、又是工具层的逐次策略接缝（生产里是同一个服务）。</summary>
    private sealed class ReadOnlyPolicy(SandboxExecutionPolicy policy)
        : ISandboxPolicyResolver, ISandboxPolicySeam
    {
        public Mode DefaultMode => policy.Mode;

        public SandboxExecutionPolicy Resolve() => policy;

        public SandboxExecutionPolicy Resolve(object? agent) => policy;
    }
}
