namespace Dsh.Tools.Fs.Tests;

using Dsh.Tools;

using Dsh.Cordis;
using Dsh.Fs;
using Dsh.Fs.Local;
using Dsh.Fs.ObservationPolicy;
using Dsh.TestSupport.Fixtures;

/// <summary>
/// 写后观测与规范路径（上游 <c>tool-fs/src/mutation-result.ts</c>）。
/// </summary>
/// <remarks>
/// <b>第三条是这一片真正的目的：让 §662 的观测策略第一次经由工具层的代码被触发。</b>
/// 它的 24 条判据此前全是直接 <c>ctx.Emit</c>／<c>ctx.Waterfall</c>，**没有一条经过工具层**——
/// 也就是说"工具改完文件之后，策略真的知道吗"这个问题一直没人问过。
/// </remarks>
public sealed class FsMutationResultTests
{
    /// <summary>一个带会话身份的 actor（观测策略按它分账）。</summary>
    private sealed class OwnerExec(object session) : IFsObservationActor
    {
        public object? AgentSession { get; } = session;
    }

    /// <summary>起一个挂在临时目录上的本地后端。</summary>
    private static async Task<(Context Ctx, FileSystem Fs)> MountAsync(FileSystemFixture fixture)
    {
        var ctx = new Context();
        await ctx.Plugin(
            LocalFileSystem.Plugin,
            new LocalFileSystemConfig(fixture.Root)).AwaitAsync();

        return (ctx, ctx.Get<FileSystem>(FileSystem.ServiceName)!);
    }

    private static ToolExecution Exec(object? agent) => new(
        new Dsh.Ai.ToolCallId("call-1"), new Dsh.Ai.ToolCallId("call-1"), "write", null,
        new Dsh.Infra.AbortController().Signal, agent);

    [Fact]
    public async Task T2321EmitsAPresentObservationWithThePostWriteVersion()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (ctx, fs) = await MountAsync(fixture);
        _ = fixture.WriteText("a.txt", "one");
        var target = await fs.ResolveAsync("a.txt");

        var seen = new List<(FsTarget Target, FsObservation Observation)>();
        _ = ctx.On(FsEvents.Observed, args =>
        {
            if (args is [FsTarget observed, FsObservation observation, ..])
            {
                seen.Add((observed, observation));
            }

            return null;
        });

        var outcome = await fs.WriteTextAsync(target, "two");
        var path = FsMutationResult.ObserveAndPath(ctx, target, outcome.Version, Exec(agent: null));

        // ⚠️ 带的是**写完之后**的版本：带写之前的会让"创建后紧跟编辑"在编辑那一步被判过期，
        //    而用户看到的是"我刚写的文件不让改"。
        var single = Assert.Single(seen);
        Assert.Equal(target, single.Target);
        Assert.Equal(new FsObservation.Present(outcome.Version), single.Observation);
        Assert.Equal(fs.ProcessPath(target), path);
    }

    [Fact]
    public async Task T2322ReturnsTheCanonicalProcessPathNotTheDisplayPath()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (ctx, fs) = await MountAsync(fixture);
        _ = fixture.WriteText("sub/a.txt", "x");
        var target = await fs.ResolveAsync("sub/a.txt", new FsResolveOptions(fixture.Root));

        var path = FsMutationResult.ObserveAndPath(ctx, target, FsVersion.Of("v"), Exec(null));

        Assert.Equal(fs.ProcessPath(target), path);
        Assert.True(Path.IsPathFullyQualified(path), path);

        // ⚠️ 本地后端里"展示路径"与"规范路径"在**绝对解析**下恰好同串（display 就是 realpath）：
        //    两者真正分开的场合是别名与符号链接（同一个文件的两种拼写），本片不造那个夹具。
        //    所以这里只钉"规范路径是绝对且等于 processPath"，不写一个假的分叉。
    }

    [Fact]
    public async Task T2323TheEmittedObservationActuallyFeedsTheObservationPolicy()
    {
        using var fixture = FileSystemFixture.Create("tool-fs");
        var (ctx, fs) = await MountAsync(fixture);
        await ctx.Plugin(FsObservationPolicy.Plugin).AwaitAsync();

        _ = fixture.WriteText("a.txt", "one");
        var target = await fs.ResolveAsync("a.txt");
        // ⚠️ 记账与查询必须用**同一个** actor 对象：策略按 owner 身份分账，
        //    两个包装实例即使装着同一个会话，也是两个 owner（实测：先报"没读过"）。
        var actor = new OwnerExec(new object());
        var exec = Exec(actor.AgentSession);

        // 写一次，然后按上游的方式记一笔观测。
        var outcome = await fs.WriteTextAsync(target, "two");
        // ⚠️ **必须显式给 actor。** 上游 `exec` 靠结构化类型直接满足策略插件的
        //    `{ agent?: { session?: object } }`；本仓是名义类型，`ToolExecution` 没实现
        //    `IFsObservationActor`，直接传 exec 会被判"没有 owner"⇒ 编辑永远要求先读（实测）。
        //    agent→session 的桥属于 `C309` 的"工具层不解释 agent"，本片只把它记成 `C393`。
        _ = FsMutationResult.ObserveAndPath(ctx, target, outcome.Version, exec, actor);

        // ⚠️ 这一条是端到端的：**只有观测真的进了策略的表**，编辑意图才会给出那个版本。
        //    直接 emit 也能过，但这里走的是工具层的那一句——§662 的 24 条判据此前没有一条经过它。
        var raw = ctx.Waterfall(
            FsEvents.EditIntent,
            [target, actor],
            static () => Task.FromResult<object?>(null));

        var guard = Assert.IsType<FsVersionGuard>(raw);
        Assert.Equal(outcome.Version, guard.Version);
    }
}
