namespace Dsh.Fs.ObservationPolicy;

using System.Runtime.CompilerServices;

using Dsh.Cordis;

/// <summary>
/// 派生"观测归属"所需的最小执行上下文视图（上游 <c>FsObservationActor</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它存在的原因只有一个：插件要拿到 <c>agent.session</c>，但不许因此认识工具层。</b>
/// 上游用**结构化类型**表达这件事——`dsh-tools` 的 <c>ToolExecution</c> 天生满足
/// <c>{ agent?: { session?: object } }</c>，于是工具把 <c>exec</c> 原样当不透明的
/// <c>object</c> actor 传进 <c>fs/*</c> 事件，策略插件把它窄化成 <see cref="FsObservationActor"/>
/// 却**不 import dsh-tools／dsh-agent／dsh-session**（上游 types.ts 明写）。
/// </para>
/// <para>
/// <b>C# 没有结构化类型，所以做成一格接口，生产者显式实现它。</b> 形状差一处：上游是
/// 两层可选链（<c>actor?.agent?.session</c>），本仓压成一层
/// <see cref="AgentSession"/>——中间那一层 <c>agent</c> 在 TS 里只是"exec 的字段名"，
/// 而这条接缝唯一读到的东西就是那个 session 身份。<b>行为等价</b>：
/// "没有 actor" 与 "actor 的 <see cref="AgentSession"/> 为 <see langword="null"/>"
/// 都得到"没有 owner"，两格各自有判据（T2268／T2270 一族）。记 `C388`。
/// </para>
/// <para>
/// <b>owner 是一个不透明的对象身份，插件从不读它的字段。</b> 它只被当作表的键
/// （上游是 <c>WeakMap</c> key）。所以这里用 <see cref="object"/> 而不是某个具体类型——
/// 一个具体类型会让"谁来当 owner"变成这个词表包的决定，而它该由会话层决定。
/// </para>
/// </remarks>
public interface IFsObservationActor
{
    /// <summary>这次调用所属的会话（只当不透明键用；没有 agent 的调用为 <see langword="null"/>）。</summary>
    object? AgentSession { get; }
}

/// <summary>
/// 一个上下文里的观测状态，以及建立在这份状态上的三个 <c>fs/*</c> 决定
/// （上游 <c>ObservedStateGate</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>每次 <see cref="FsObservationPolicy.Apply"/> 造一个实例</b>，于是卸载（HMR）能一次丢掉
/// 全部状态；弱表本身会被回收，但**换掉它能让"释放"这件事对判据立即可观察**（上游注释）。
/// </para>
/// <para>
/// <b>⚠️ 与上游的一处真实差异：这里加了一把锁。</b> 上游这张表是 JS 的
/// <c>WeakMap&lt;object, Map&gt;</c>，在单线程事件循环里天然串行；本仓的监听器会被并发的
/// 工具调用同时进入，而内层 <c>Dictionary</c> 并发写会撕内部结构（§658 在
/// <c>MessageSourceCodecs</c> 上踩过一模一样的坑：症状是一句
/// "Operations that change non-concurrent collections…"，把方向指向集合实现）。
/// 外层 <see cref="ConditionalWeakTable{TKey,TValue}"/> 自己是并发安全的，**内层不是**。
/// </para>
/// </remarks>
internal sealed class ObservedStateGate
{
    /// <summary>串行化"取内层表 ＋ 写一格"，以及 <see cref="Clear"/> 换表。</summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 观测状态：先按 owner 对象弱持有（会话被回收则它的状态一起走），再按
    /// <see cref="FsTarget.TargetKey"/>。**条目在场本身就是"有过一次先验观测"的记录**，
    /// 而记录里的判别式让"确认缺席"与"从没见过"区分开。
    /// </summary>
    private ConditionalWeakTable<object, Dictionary<string, FsObservation>> _observed = new();

    /// <summary>从事件的不透明 actor 里派生观测归属。</summary>
    /// <param name="actor">事件携带的 actor（通常是工具执行上下文）。</param>
    /// <returns>归属对象；派生不出时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>派生不出 owner 的调用可以照常读，但满足不了写/编辑的"先观测"前提。</b>
    /// 上游原话：*"such calls read freely but cannot satisfy the write/edit prior-observation
    /// policy"* —— 一条没有 agent 的直接调用没有一个"谁看过这个文件"的身份，
    /// 给它编一个全局身份会让整个策略失效。
    /// </remarks>
    private static object? Owner(object? actor) =>
        (actor as IFsObservationActor)?.AgentSession;

    /// <summary>读一个 owner 对某个目标的先验观测。</summary>
    /// <param name="owner">归属对象。</param>
    /// <param name="targetKey">目标键。</param>
    /// <returns>先验观测；从没见过时为 <see langword="null"/>。</returns>
    private FsObservation? Get(object owner, string targetKey)
    {
        lock (_gate)
        {
            return _observed.TryGetValue(owner, out var byTarget)
                && byTarget.TryGetValue(targetKey, out var observation)
                    ? observation
                    : null;
        }
    }

    /// <summary>记一条先验观测。</summary>
    /// <param name="owner">归属对象。</param>
    /// <param name="targetKey">目标键。</param>
    /// <param name="observation">观测。</param>
    private void Set(object owner, string targetKey, FsObservation observation)
    {
        lock (_gate)
        {
            _observed.GetValue(owner, static _ => new Dictionary<string, FsObservation>(StringComparer.Ordinal))[targetKey] = observation;
        }
    }

    /// <summary>丢掉全部记录的状态（HMR 安全／卸载）。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _observed = new ConditionalWeakTable<object, Dictionary<string, FsObservation>>();
        }
    }

    /// <summary>
    /// 决定这次写入的意图：从没见过或确认缺席 ⇒ <c>CreateIfAbsent</c>；
    /// 确认在场 ⇒ 按观测到的版本做 <c>ReplaceIfVersion</c>。
    /// </summary>
    /// <param name="target">要写的目标。</param>
    /// <param name="actor">事件携带的 actor。</param>
    /// <returns>写入意图（永不为 <see langword="null"/>：无条件写入**不是**这里的一支）。</returns>
    public FsWriteIntent WriteIntent(FsTarget target, object? actor)
    {
        ArgumentNullException.ThrowIfNull(target);

        var owner = Owner(actor);
        var prior = owner is null ? null : Get(owner, target.TargetKey.Value);
        return prior is FsObservation.Present present
            ? new FsWriteIntent.ReplaceIfVersion(present.Version)
            : FsWriteIntent.CreateIfAbsent.Instance;
    }

    /// <summary>
    /// 决定这次编辑的版本守卫：从没见过 ⇒ <c>FS_NOT_OBSERVED</c>；确认缺席 ⇒
    /// <c>FS_NOT_FOUND</c>；确认在场 ⇒ 用观测到的版本当 CAS 基准。
    /// </summary>
    /// <param name="target">要编辑的目标。</param>
    /// <param name="actor">事件携带的 actor。</param>
    /// <returns>版本守卫。</returns>
    /// <exception cref="FsError">没有先验观测（<c>FS_NOT_OBSERVED</c>）或目标确认缺席（<c>FS_NOT_FOUND</c>）。</exception>
    /// <remarks>
    /// <b>两个码不同是刻意的。</b> "你还没读过它"与"它确认不在"是两种不同的补救：
    /// 前者让人去读一次，后者让人去创建。把它们并成一个码，调用方就只能靠消息文本分支。
    /// </remarks>
    public FsVersionGuard EditIntent(FsTarget target, object? actor)
    {
        ArgumentNullException.ThrowIfNull(target);

        var owner = Owner(actor);
        var prior = owner is null ? null : Get(owner, target.TargetKey.Value);
        if (owner is null || prior is null)
        {
            throw new FsError(
                $"edit requires reading \"{target.DisplayPath}\" first",
                FsErrorCodes.NotObserved);
        }

        return prior is FsObservation.Absent
            ? throw new FsError(
                $"cannot edit \"{target.DisplayPath}\": not found",
                FsErrorCodes.NotFound)
            : new FsVersionGuard(((FsObservation.Present)prior).Version);
    }

    /// <summary>记下这个 owner 对这个目标的一条权威在场／缺席观测。</summary>
    /// <param name="target">被观测的目标。</param>
    /// <param name="observation">在场（带版本）或确认缺席。</param>
    /// <param name="actor">事件携带的 actor。</param>
    public void Observe(FsTarget target, FsObservation observation, object? actor)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(observation);

        var owner = Owner(actor);

        // 没有 owner 的观测**什么都不记**（上游同一分支）：没有身份就没有"谁看过"。
        if (owner is not null)
        {
            Set(owner, target.TargetKey.Value, observation);
        }
    }
}

/// <summary>
/// 文件系统观测策略插件（上游 <c>export const name = 'fs-observation-policy'</c> ＋ <c>apply</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它不注册服务，也没有 <c>inject</c>。</b> 上游明写：*"No `inject` — this plugin reads no
/// services; it operates only on its own `WeakMap`"*。所以它在**一个空上下文里也能立刻装载**，
/// 这一条有判据（T2265）——它反过来说明了"插件不该为了能装而声明依赖"。
/// </para>
/// <para>
/// <b>⚠️ 监听器同步返回决定，不合成 <c>Task</c>。</b> 上游用
/// <c>Promise.resolve().then(() =&gt; …)</c> 把抛出延迟成 rejection，理由是"throw 不该同步穿出
/// 瀑布"。本仓的 <see cref="Context.Waterfall"/> 是**同步**的（返回 <c>object?</c>），那句理由
/// 在这里没有对应物：一个同步 throw 由调用方同一处 <c>try</c> 接住，与"await 一个失败的
/// Task"在调用点不可区分。反过来合成 Task 会让失败**可被忽略**（拿到 Task 不 await 就丢了），
/// 那是更糟的一格。所以：值同步返回、错同步抛出；分发方按
/// <c>AgentEvents.SettleAsync</c> 结算时两种形状都吃。
/// </para>
/// <para>
/// <b>参数形状不对就抛，不静默回落。</b> 这三个事件是本仓自己的协议；一次形状不对的分发是
/// 编程错误。静默返回 <see langword="null"/> 在 <c>fs/write-intent</c> 上等于"没有决定"
/// ⇒ 退回无条件写入——那是**安全相关的静默降级**，比抛出去糟得多。
/// </para>
/// </remarks>
public static class FsObservationPolicy
{
    /// <summary>插件名（上游 <c>export const name</c>）。</summary>
    public const string PluginName = "fs-observation-policy";

    /// <summary>插件的声明（上游 <c>apply</c> 的导出形态）。</summary>
    public static readonly Plugin Plugin = new(Apply, PluginName);

    /// <summary>挂上三条 <c>fs/*</c> 监听器，并登记一次卸载清理。</summary>
    /// <param name="ctx">插件上下文；监听器与清理都挂在这个 fiber 上。</param>
    /// <param name="config">上游没有配置项；传什么都不看。</param>
    /// <returns>空 effect（三条监听器的生命周期由插件作用域承载）。</returns>
    /// <remarks>
    /// <b>清理换掉整张弱表。</b> 弱表本来会被回收，但"何时回收"由 GC 决定；换表让
    /// 卸载**立刻**可观察（上游同一句，判据 T2275 依赖这一点）。
    /// </remarks>
    public static Effect Apply(Context ctx, object? config)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ = config;

        var gate = new ObservedStateGate();

        _ = ctx.Effect(
            () => new Effect.Disposer(() =>
            {
                gate.Clear();
                return ValueTask.CompletedTask;
            }),
            "fs-observation-policy observed-state teardown");

        _ = ctx.On(FsEvents.WriteIntent, args =>
            args is [FsTarget target, var actor, ..]
                ? gate.WriteIntent(target, actor)
                : throw Malformed(FsEvents.WriteIntent));

        _ = ctx.On(FsEvents.EditIntent, args =>
            args is [FsTarget target, var actor, ..]
                ? gate.EditIntent(target, actor)
                : throw Malformed(FsEvents.EditIntent));

        _ = ctx.On(FsEvents.Observed, args =>
        {
            if (args is not [FsTarget target, FsObservation observation, var actor, ..])
            {
                throw Malformed(FsEvents.Observed);
            }

            gate.Observe(target, observation, actor);
            return null;
        });

        return Effect.None.Instance;
    }

    /// <summary>一次形状不对的分发。</summary>
    /// <param name="eventName">事件名。</param>
    /// <returns>要抛出去的那个异常。</returns>
    private static InvalidOperationException Malformed(string eventName) =>
        new($"{eventName} was dispatched with unexpected arguments; "
            + "the fs/* protocol is (target, actor[, next]) for the intents and "
            + "(target, observation, actor) for fs/observed");
}
