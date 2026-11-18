namespace Dsh.Tools.Tests;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Tools;
using Xunit;

/// <summary>
/// <c>packages/jobs/jobs/tests/archive-admission.spec.ts</c> 的 <c>job</c> 族归档准入（3 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一族与 <c>turn</c> 族（§既有片的 <c>ArchiveAdmission</c>）不是同一件事。</b>
/// <c>turn</c> 只答「有没有代理在跑」、不带条目；<c>job</c> 要答「是哪几个作业」——
/// 归档确认对话框要把标签列给用户看。两族共用同一对事件，但过滤条件、载荷、
/// 以及「生产方拒绝取消怎么办」的处置都不同。
/// </para>
/// <para>
/// 判据通过抽象的 <see cref="JobRegistry.List"/> 与 <see cref="JobRegistry.Kill"/> 驱动，
/// 因此**不需要真的作业注册表**——这也是上游把归档准入做成接缝构造器副作用的用意。
/// </para>
/// </remarks>
public sealed class JobArchiveAdmissionTests
{
    private static readonly SessionId Owner = new("owner");
    private static readonly SessionId Other = new("other");

    /// <summary>
    /// 一比一 <c>:115</c>：只报本会话拥有的、还在跑或正在停的作业；
    /// 无主的、别人的、已结算的都不报。
    /// </summary>
    [Fact]
    public async Task ReportsOnlyTheRunningOrStoppingJobsTheSessionOwns()
    {
        var ctx = new Context();
        var jobs = new ScriptedRegistry(ctx);
        jobs.Rows.AddRange(
        [
            new Row("bash-1", "pnpm run build", Owner, JobStatus.Running),
            new Row("bash-2", "pnpm test", Owner, JobStatus.Stopping),
            new Row("bash-3", "done", Owner, JobStatus.Completed),
            new Row("bash-4", "theirs", Other, JobStatus.Running),
            new Row("bash-5", "unowned", null, JobStatus.Running),
        ]);

        // 后面还有一个提供方，验证「自己的条目在前、别人的在后」。
        ctx.On(WorkspaceEventNames.SessionActivity, _ =>
            Task.FromResult<object?>(new List<SessionActivity> { new() { Kind = SessionActivityKinds.Turn } }));

        var mine = await Ask(ctx, Owner);
        Assert.Equal(2, mine.Count);
        Assert.Equal(SessionActivityKinds.Job, mine[0].Kind);
        Assert.Equal(["bash-1", "bash-2"], mine[0].Items!.Select(item => item.Id));
        Assert.Equal(["pnpm run build", "pnpm test"], mine[0].Items!.Select(item => item.Label));
        Assert.Equal(SessionActivityKinds.Turn, mine[1].Kind);

        // 一个什么都不拥有的会话：只剩内层那条 turn。
        var nobody = await Ask(ctx, new SessionId("nobody"));
        var only = Assert.Single(nobody);
        Assert.Equal(SessionActivityKinds.Turn, only.Kind);

        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>
    /// 一比一 <c>:137</c>：逐个杀掉本会话的活作业、带归档理由；
    /// 某个生产方拒绝取消时**继续杀其余的**，并且那条拒绝要记一条 warn。
    /// </summary>
    [Fact]
    public async Task KillsEachOwnedLiveJobAndKeepsGoingWhenOneProducerRefuses()
    {
        var ctx = new Context();
        var jobs = new ScriptedRegistry(ctx);
        jobs.Rows.AddRange(
        [
            new Row("bash-1", "stubborn", Owner, JobStatus.Running),
            new Row("bash-2", "quiet", Owner, JobStatus.Running),
            new Row("bash-3", "theirs", Other, JobStatus.Running),
        ]);
        jobs.Refusing = "bash-1";

        await Stop(ctx, Owner);

        // bash-1 拒绝（异常被吞、记 warn），bash-2 照杀，别人的 bash-3 不动。
        var kill = Assert.Single(jobs.Kills);
        Assert.Equal(("bash-2", (SessionId?)Owner, "session archived"), kill);
        Assert.Contains(
            ctx.Logger.Errors,
            entry => entry.Message.Contains("killing \"bash-1\"", StringComparison.Ordinal));
        Assert.Equal(JobStatus.Running, jobs.StatusOf("bash-3"));

        // 第二次 stop：幸存者已在 stopping，仍然再问一次，拒绝也再记一条。
        await Stop(ctx, Owner);
        Assert.Equal(2, jobs.Kills.Count);

        await ctx.Fiber.DisposeAsync();
    }

    /// <summary>一比一 <c>:155</c>：注册表 fiber 被释放后，两条监听器都不再应答。</summary>
    [Fact]
    public async Task StopsAnsweringOnceTheRegistryFiberIsDisposed()
    {
        var ctx = new Context();
        var jobs = new ScriptedRegistry(ctx);
        jobs.Rows.Add(new Row("bash-1", "pnpm run build", Owner, JobStatus.Running));

        var before = await Ask(ctx, Owner);
        var announced = Assert.Single(before);
        Assert.Equal(SessionActivityKinds.Job, announced.Kind);

        await ctx.Fiber.DisposeAsync();

        // ⚠️ 释放之后 Fiber 的 fiber 已拆 ⇒ 两条监听器都不在。用一个新的子上下文问，
        // 才能区分「监听器没了」与「整棵树都问不了」。
        Assert.Empty(await Ask(ctx, Owner));
        await Stop(ctx, Owner);
        Assert.Empty(jobs.Kills);
    }

    private static async Task<IReadOnlyList<SessionActivity>> Ask(Context ctx, SessionId sessionId)
    {
        object? raw = ctx.Waterfall(
            WorkspaceEventNames.SessionActivity,
            [new SessionActivityRequest(sessionId)],
            static () => Task.FromResult<IReadOnlyList<SessionActivity>>([]));

        // ⚠️ 三种形状都要认（与 JobArchiveAdmission.SettleAsync 同一族理由）：
        // 真的异步提供方给 Task<T>、直接返回值的给清单、被别的监听器包过的给 Task<object>。
        return raw switch
        {
            Task<IReadOnlyList<SessionActivity>> typed => await typed,
            Task<object> boxed => (IReadOnlyList<SessionActivity>)(await boxed),
            IReadOnlyList<SessionActivity> direct => direct,
            _ => throw new InvalidOperationException($"unexpected waterfall shape: {raw?.GetType().Name ?? "null"}"),
        };
    }

    private static Task Stop(Context ctx, SessionId sessionId)
        => ctx.ParallelAsync(WorkspaceEventNames.SessionStop, new SessionActivityRequest(sessionId));

    private sealed record Row(string Id, string Label, SessionId? Owner, JobStatus Status);

    /// <summary>
    /// 一个「列表由用例脚本化」的注册表：归档准入的监听器**只通过抽象
    /// <see cref="List"/> 与 <see cref="Kill"/>** 被驱动。
    /// </summary>
    private sealed class ScriptedRegistry : JobRegistry
    {
        public ScriptedRegistry(Context ctx)
        {
            Rows = [];
            Kills = [];
            _ = Mount(ctx);
        }

        public List<Row> Rows { get; }

        public List<(string Id, SessionId? Caller, string? Reason)> Kills { get; }

        public string? Refusing { get; set; }

        public override IReadOnlyList<JobView> List(SessionId? caller = null)
            => Rows
                .Where(row => row.Owner is null || row.Owner == caller)
                .Select(row => new JobView(row.Id, "bash", row.Label, row.Owner, row.Status, 0))
                .ToList();

        public override bool Kill(string id, SessionId? caller = null, string? reason = null)
        {
            if (id == Refusing)
            {
                throw new InvalidOperationException("producer refuses cancel");
            }

            Kills.Add((id, caller, reason));
            var index = Rows.FindIndex(row => row.Id == id);
            if (index >= 0)
            {
                Rows[index] = Rows[index] with { Status = JobStatus.Stopping };
            }

            return true;
        }

        public JobStatus StatusOf(string id) => Rows.First(row => row.Id == id).Status;
    }
}
