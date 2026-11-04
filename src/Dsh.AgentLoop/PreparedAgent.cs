namespace Dsh.AgentLoop;

using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;
using Dsh.Session.Persistence;

/// <summary>一个已存储会话的写句柄 ＋ 已经落盘的那一段长度（上游 <c>StoredSession</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它是可变的，而且必须是。</b> 上游在 <c>appendUnstoredSuffix</c> 里原地推进
/// <c>stored.storedCount</c>：同一个载体在一次发布里可能被补两次（先补构造期播种的标记、
/// 再补第一次直播事件前的窗口事件），而第二次要接着第一次的位置走。做成不可变记录
/// 就只能让调用方接住返回值——而它在 <c>setupAndPublish</c> 的闭包里，接不住就等于
/// 每次都从零补，于是整段历史被重复追加一遍。
/// </para>
/// <para>
/// <b><see cref="StoredCount"/> 与 <c>session.Seq</c> 不是一回事，别拿它俩互相赋值。</b>
/// 上游注释点了这一条：发布之后的直播事件是**边走边**进句柄的，而
/// <c>appendUnstoredSuffix</c> 只补"上一次落盘之后又长出来的那一段"。
/// 把 <see cref="StoredCount"/> 直接写成语义序号会让"等待期间又追加了一条"那件事
/// 被记成"已经存过了"，于是那条事件从耐久日志里消失——而进程内一切看起来都对。
/// </para>
/// </remarks>
/// <param name="handle">工厂**独占**的写句柄。</param>
/// <param name="storedCount">已经通过这个句柄落盘的事件条数。</param>
public sealed class StoredSession(ISessionHandle handle, long storedCount = 0)
{
    /// <summary>工厂**独占**的写句柄。</summary>
    public ISessionHandle Handle { get; } = handle;

    /// <summary>已经通过这个句柄落盘的事件条数（按<b>实际补了多少</b>推进，不按语义序号）。</summary>
    public long StoredCount { get; set; } = storedCount;
}

/// <summary>
/// 未发布的装配在<b>发布提交点</b>上要用的一次同步校验（上游 <c>AgentSetupCommit</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它为什么必须是同步的。</b> 上游把它写成 <c>commit(): void</c>，并在
/// "所有 setup 的等待都落定之后、注册表发布之前"调用它<b>一次</b>。异步的话，
/// 提交点就变成了又一个"等在飞"的窗口，而它存在的理由正是"把校验钉死在那一刻"。
/// </para>
/// <para>
/// <b>抛就是回滚。</b> 这里没有"返回值表示失败"这一说——上游那句话是
/// <c>@throws when publication must roll the unpublished Agent back</c>。
/// </para>
/// </remarks>
public interface IAgentSetupCommit
{
    /// <summary>在发布之前校验并提交；抛表示这次发布必须回滚。</summary>
    void Commit();
}

/// <summary>
/// 装配一个未发布代理的作用域（上游 <c>AgentSetup</c>）。
/// </summary>
/// <param name="agentCtx">未发布的代理作用域。</param>
/// <param name="agent">正在被装配的那个未发布代理。</param>
/// <returns>可选的一次同步提交；没有就返回 <see langword="null"/>。</returns>
/// <remarks>
/// <para>
/// <b>它是"装配"，不是"驱动"。</b> 上游把这句话写进契约：回调收到完整的代理作用域，
/// 于是它<b>能</b>驱动那个代理——但约定是不许。真正的原因在时序上：setup 跑在
/// <c>session/created</c> 与 <c>agent/created</c> 之前，而这个阶段发出去的回合
/// 没有订阅者、也没有注册表条目可查。
/// </para>
/// <para>
/// <b>本仓用 <see cref="Task{TResult}"/> 一种形状（<c>C258</c>）。</b> 上游是
/// <c>AgentSetupCommit | Promise&lt;AgentSetupCommit | void&gt; | void</c> 三种返回形态的联合；
/// C# 里"返回 void"与"返回一个已完成的任务"在等待侧没有可观测差别（都不产出提交），
/// 于是同一种形状就够——不需要为它造一个三臂联合。同步装配写
/// <see cref="AgentSetups.Sync"/>，那是个便利方法，不是另一条语义。
/// </para>
/// </remarks>
public delegate Task<IAgentSetupCommit?> AgentSetup(Context agentCtx, IAgent agent);

/// <summary>装配回调的两种常见写法（上游没有这一格，见 <see cref="AgentSetup"/>）。</summary>
public static class AgentSetups
{
    /// <summary>把一段同步注册包成装配回调。</summary>
    /// <param name="compose">同步注册动作。</param>
    /// <param name="commit">可选的发布提交。</param>
    /// <returns>装配回调。</returns>
    public static AgentSetup Sync(Action<Context, IAgent> compose, IAgentSetupCommit? commit = null)
    {
        ArgumentNullException.ThrowIfNull(compose);

        return (agentCtx, agent) =>
        {
            compose(agentCtx, agent);
            return Task.FromResult(commit);
        };
    }

    /// <summary>把一个同步动作包成发布提交。</summary>
    /// <param name="commit">发布前要跑的那一段。</param>
    /// <returns>提交。</returns>
    public static IAgentSetupCommit Commit(Action commit) => new CallbackCommit(commit);

    /// <summary>一个只是调用回调的提交。</summary>
    private sealed class CallbackCommit(Action commit) : IAgentSetupCommit
    {
        /// <inheritdoc />
        public void Commit() => commit();
    }
}

/// <summary>
/// 已装配但<b>还没发布</b>的一条代理生命周期（上游 <c>PreparedAgent</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它把四件事绑在一起：驱动器、取消信号、发布动作、拆除动作。</b> 上游注释说明「发布之前
/// 就已经登记在工厂与 owner fiber 上」——所以中途卸载能把这一切回滚；而 <see cref="Signal"/>
/// 是"调用方取消 ＋ 生命周期拆除"融合后的那一个，setup 期间的等待都等它。
/// </para>
/// <para>
/// <b><see cref="Publish"/> 返回的句柄与 <see cref="Dispose"/> 是<b>同一个</b>拆除动作。</b>
/// 上游是 <c>{ agent, dispose }</c>：拿着句柄的消费者与工厂拆的是同一条边界，
/// 先到的那一次与后到的那一次等的是同一个静默点。
/// </para>
/// </remarks>
public sealed class PreparedAgent
{
    /// <summary>已构造、未发布的驱动器。</summary>
    public required IAgent Agent { get; init; }

    /// <summary>调用方取消、owner 卸载与工厂拆解融合之后的信号。</summary>
    public required AbortSignal Signal { get; init; }

    /// <summary>把两个 id 依次放进注册表并公告；失败即回滚。</summary>
    public required Func<SessionStartSource, Task<AgentHandle>> Publish { get; init; }

    /// <summary>记忆化的反向拆除。</summary>
    public required Func<Task> Dispose { get; init; }
}
