namespace Dsh.Tools;

/// <summary>
/// 把"主体销毁时回收它保留的运行环境"接到代理作用域上的接缝（§230，`C338`）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游这一格是属性，不是服务。</b> <c>ptc.ts:711</c> 写的是
/// <c>agent.ctx.effect(() =&gt; () =&gt; runtime.release(agent), 'PTC retained environment')</c>：
/// 它读得到代理身上的 <c>ctx</c>，于是"这次运行保留的内存环境"有了一个**确定的寿命**——
/// 代理作用域销毁时回收。本仓的代理是**不可解释的作用域键**（<c>object?</c>，`C309`／`C323`），
/// 工具层不认代理类型（<c>IAgent</c> 在 <c>Dsh.AgentLoop</c>，在本工程之上），
/// 于是"往它的作用域上挂一个清理"只能按名字交给实现。
/// </para>
/// <para>
/// <b>为什么必须有个清理，而不是让环境自己烂在那儿。</b> <c>stateOwner</c> 让同一个代理的
/// 连续两次 <c>run_code</c> 看见**同一份**环境（上游判据 2500：「一次运行里 <c>let value = 1</c>，
/// 下一次 <c>value</c> 读得到」）。那份环境活在运行时进程里，模型看不见也删不掉它——
/// 只有代理走了才该消失。少这一格，症状不是报错，是**内存随会话数单调增长**。
/// </para>
/// <para>
/// <b>缺这个服务时不登记（而不是响亮失败）。</b> 与 <see cref="IAgentSessionSeam"/> 那一族
/// 不同：会话是**这次调用必须要写**的东西（写不进去就不是"这次不必写"），而环境回收是
/// **将来才发生**的事。缺席时退化成"环境跟着运行时进程走"，语义上仍是正确的程序行为，
/// 只是少了一次回收——而本仓今天还没有代理循环的生产实现（B3），把这一格做成硬依赖
/// 会让每一条既有判据都得先装一个假实现。差异记在 `C338`。
/// </para>
/// </remarks>
public interface IPtcStateOwnerSeam
{
    /// <summary>在这个主体的作用域销毁时跑一次 <paramref name="release"/>。</summary>
    /// <param name="agent">工具调用主体（作用域键）。</param>
    /// <param name="release">回收该主体保留的环境；重复调用必须无害（运行时那一侧保证）。</param>
    /// <remarks>
    /// <b>去重不在这里做。</b> 上游用的是 <c>WeakMap&lt;Agent, WeakSet&lt;PtcRuntime&gt;&gt;</c>，
    /// 按"主体 × 提供者"只登记一次；那张表住在工具层（它是 <c>run_code</c> 定义的一份闭包状态），
    /// 于是同一个主体装了两个运行时的时候会各登记一次、各回收各的。
    /// </remarks>
    void Retain(object agent, Func<Task> release);
}
