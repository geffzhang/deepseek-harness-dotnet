namespace Dsh.Tools;

using Dsh.Cordis;
using Dsh.Session;

/// <summary>作业的生命周期状态（上游 <c>JobStatus</c>）。</summary>
public enum JobStatus
{
    /// <summary>正在跑。</summary>
    Running,

    /// <summary>已请求停止，尚未结算。</summary>
    Stopping,

    /// <summary>已正常结束。</summary>
    Completed,

    /// <summary>已失败。</summary>
    Failed,

    /// <summary>已被杀死。</summary>
    Killed,
}

/// <summary>一个作业的对外视图（上游 <c>JobView</c>）。</summary>
/// <param name="Id">作业 id。</param>
/// <param name="Kind">生产方类别，也是 id 前缀。</param>
/// <param name="Label">给模型看的一行标签（命令、委派描述）。</param>
/// <param name="Owner">拥有它的会话；<see langword="null"/> 表示无主（任何调用方都可见）。</param>
/// <param name="Status">当前状态。</param>
/// <param name="StartedAt">开始时间（毫秒）。</param>
/// <remarks>
/// <b><see cref="Kind"/> 是开放字符串，不是封闭枚举。</b> 上游的 <c>JobKindMap</c> 是每个程序
/// 各自合并的空接口：浏览器包或生成的 Remote 编解码只看到自己那份程序里合并过的类别，
/// 做成字面量联合会拒掉别的包注册的 <c>pwsh</c>／<c>pty-send</c>——这与
/// <see cref="SessionActivity.Kind"/> 同一个理由。
/// </remarks>
public sealed record JobView(
    string Id,
    string Kind,
    string Label,
    SessionId? Owner,
    JobStatus Status,
    long StartedAt);

/// <summary>
/// 作业注册表的服务接缝（上游 <c>dsh-jobs</c> 的 <c>JobRegistry</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>本片只落归档准入用到的那一面：<see cref="List"/> 与 <see cref="Kill"/>。</b>
/// 上游的接缝还有 <c>start</c>／<c>get</c>／<c>read</c>／<c>readAt</c>／<c>wait</c>／
/// <c>remove</c>／<c>attachController</c>／事件流，它们的前置是作业环形缓冲、输出分道、
/// 事件订阅与 <c>dsh-session</c> 的持久化记录——**都不在本仓**。硬落那一整面会让这一片
/// 变成「先造一堆空壳」，而不是「把一条真语义立住」。
/// </para>
/// <para>
/// <b>所以这是一个「部分接缝」，且注明它是部分的。</b> 后续片补 <c>start</c>／<c>read</c>
/// 时不必推翻它——它们都是加法。
/// </para>
/// </remarks>
public abstract class JobRegistry
{
    /// <summary>注册到上下文时用的服务名（上游 <c>super(ctx, 'jobs')</c>）。</summary>
    public const string ServiceName = "jobs";

    /// <summary>
    /// 装载一个**具体**注册表：注册服务，并装上 <c>job</c> 族的归档准入。
    /// </summary>
    /// <param name="ctx">注册上下文；监听器活得和它的 fiber 一样久。</param>
    /// <returns>注册句柄。</returns>
    /// <remarks>
    /// <b>归档准入装在构造路径上，不是调用方各自装。</b> 上游原话：由每个注册表实现
    /// 「通过接缝的构造器」安装，于是它对**所有**实现都成立，且只依赖抽象的
    /// <see cref="List"/> 与 <see cref="Kill"/>。
    /// </remarks>
    protected IEffectHandle Mount(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var handle = ctx.Provide(ServiceName, this);
        JobArchiveAdmission.Install(ctx, this);
        return handle;
    }

    /// <summary>列出调用方可见的作业。</summary>
    /// <param name="caller">调用方会话；<see langword="null"/> 表示"只看无主作业"。</param>
    /// <returns>按注册表自己的顺序排列的视图。</returns>
    public abstract IReadOnlyList<JobView> List(SessionId? caller = null);

    /// <summary>请求终止一个作业。</summary>
    /// <param name="id">作业 id。</param>
    /// <param name="caller">调用方会话。</param>
    /// <param name="reason">原样转给生产方的理由。</param>
    /// <returns>是否真的发出了请求（已结算时为 <see langword="false"/>）。</returns>
    /// <exception cref="InvalidOperationException">
    /// 生产方拒绝取消时抛出——**这条异常必须能冒出来**，归档准入靠它区分
    /// 「停不掉」与「已经停了」。
    /// </exception>
    public abstract bool Kill(string id, SessionId? caller = null, string? reason = null);
}

/// <summary>
/// Workspace 归档准入的 <c>job</c> 一族（上游 <c>archive-admission.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它回答两件事，方向相反。</b> <c>workspace/session-activity</c> 问「还能不能归档」，
/// 答「有没结算的作业就报一条 <c>job</c>」，且这条**逐条带 id 与 label**——
/// 归档确认要把标签列给用户看；<c>workspace/session-stop</c> 是调用方已决定「连活一起停」，
/// 于是替它把每个作业杀掉。
/// </para>
/// <para>
/// <b>与 <c>turn</c> 族的关键差别：这一族要跳过「生产方拒绝取消」的那个作业、继续杀其余的。</b>
/// 会话一旦归档，某个生产方不配合不能拖着别人的作业继续跑。
/// </para>
/// <para>
/// <b>只报「自己的、还没结算的」。</b> <c>list</c> 会同时返回无主作业与别人的作业
/// （无主作业对任何调用方可见），所以这里必须**同时**按 <c>Owner</c> 与状态过滤；
/// 只按状态过滤会让「归档 A 会话」把 B 会话的作业也列进去。
/// </para>
/// </remarks>
public static class JobArchiveAdmission
{
    /// <summary>把 <c>job</c> 族的两个监听器挂到 <paramref name="ctx"/> 的 fiber 上。</summary>
    /// <param name="ctx">注册上下文；两个监听器活得和它的 fiber 一样久。</param>
    /// <param name="registry">回答 <see cref="JobRegistry.List"/> 与 <see cref="JobRegistry.Kill"/> 的注册表。</param>
    public static void Install(Context ctx, JobRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(registry);

        ctx.On(WorkspaceEventNames.SessionActivity, args => AnswerAsync(registry, args));

        ctx.On(
            WorkspaceEventNames.SessionStop,
            args =>
            {
                var request = (SessionActivityRequest)args[0]!;
                foreach (var job in RunningJobs(registry, request.SessionId))
                {
                    try
                    {
                        _ = registry.Kill(job.Id, request.SessionId, "session archived");
                    }
                    catch (Exception error)
                    {
                        // ⚠️ 一个生产方拒绝取消，不能把同一会话的其它作业一起拖着跑。
                        ctx.Logger.Log(LogLevel.Warning, $"jobs: killing \"{job.Id}\" for an archived Session failed: {error.Message}");
                    }
                }

                return null;
            });
    }

    /// <summary>
    /// 这个会话拥有的、还没结算的作业。
    /// </summary>
    /// <remarks>
    /// <b>无主的作业「不属于任何人」</b>——它们出现在 <c>list</c> 里是因为对任何调用方可见，
    /// 不是因为它们归这个会话。
    /// </remarks>
    private static List<JobView> RunningJobs(JobRegistry registry, SessionId owner)
        => registry.List(owner)
            .Where(job => job.Owner == owner && job.Status is JobStatus.Running or JobStatus.Stopping)
            .ToList();

    /// <summary>
    /// 答一次「还能不能归档」，把自己的 <c>job</c> 条目前置到后面那些条目之前。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 状态快照在读 <c>next()</c> 之前。</b> 内层提供方跑起来之后状态可能已经变了，
    /// 而这次答复讲的是「问到这一刻还有什么在跑」。把查询挪到 <c>next()</c> 之后，
    /// 答案会随内层实现漂移——不报错，只是偶尔少报一条。
    /// </para>
    /// <para>
    /// <b>没有作业也要 <c>await next()</c>。</b> 早返回会让内层提供方的条目整批消失，
    /// 于是「这个会话没有作业在跑」被读成「这个会话什么在跑都没有」。
    /// </para>
    /// </remarks>
    private static object? AnswerAsync(JobRegistry registry, object?[] args)
    {
        var request = (SessionActivityRequest)args[0]!;
        var next = (Func<object?>)args[^1]!;

        var jobs = RunningJobs(registry, request.SessionId);

        return AnswerAsync(jobs, next);
    }

    /// <summary>
    /// 摊平内层瀑布的返回值：真的异步提供方给 <c>Task&lt;T&gt;</c>、直接返回值的给清单本身，
    /// 被别的监听器包过的给 <c>Task&lt;object&gt;</c>。
    /// </summary>
    /// <remarks>
    /// <b>三种形状都要认。</b> 只写一种会在「这条瀑布上恰好有一个异步监听器」时炸掉。
    /// 与 <c>AgentEvents.SettleAsync</c>／<c>ToolRuntime.SettleAsync</c> 同族理由，
    /// 但**本层不能引 <c>Dsh.AgentLoop</c>**（那是 L5，本层是 L4）⇒ 自带一份，
    /// 而不是把依赖方向反过来。
    /// </remarks>
    private static async Task<T> SettleAsync<T>(object? value)
    {
        switch (value)
        {
            case Task<T> typed:
                return await typed.ConfigureAwait(false);
            case Task<object> boxed:
                return (T)(await boxed.ConfigureAwait(false))!;
            case T direct:
                return direct;
            case Task other:
                await other.ConfigureAwait(false);
                throw new InvalidOperationException(
                    $"a workspace/ listener for {typeof(T).Name} returned a task without a value");
            default:
                throw new InvalidOperationException(
                    $"a workspace/ listener for {typeof(T).Name} returned {value?.GetType().Name ?? "null"}");
        }
    }

    private static async Task<object?> AnswerAsync(List<JobView> jobs, Func<object?> next)
    {
        var rest = await SettleAsync<IReadOnlyList<SessionActivity>>(next()).ConfigureAwait(false);

        if (jobs.Count == 0)
        {
            return rest;
        }

        var own = new SessionActivity
        {
            Kind = SessionActivityKinds.Job,
            Items = jobs.Select(job => new SessionActivityItem(job.Id) { Label = job.Label }).ToList(),
        };

        var composed = new List<SessionActivity>(rest.Count + 1) { own };
        composed.AddRange(rest);
        return composed;
    }
}
