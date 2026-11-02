namespace Dsh.Tools;

using Dsh.Session;

/// <summary>
/// 从一次工具调用的主体（代理）拿到它会话的接缝（`C323`）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游这一格是属性，不是服务。</b> <c>ptc.ts</c> 直接读 <c>exec.agent.session</c>：那个
/// <c>Agent</c> 接口声明了 <c>session</c>，于是桥拿得到会话 id（给 <see cref="PtcCalls"/>）与
/// <see cref="Session"/>（写 <c>tool/ptc-dispatch</c> 事件）。本仓的代理是**作用域键**
/// （<c>object?</c>，见 `C309`）：工具层不认识代理类型，写死 <c>IAgent</c> 就成了一条反向边
/// （<c>IAgent</c> 在 <c>Dsh.AgentLoop</c>，它在 <c>Dsh.Tools</c> 之上）。
/// </para>
/// <para>
/// <b>为什么是一个接缝而不是两格。</b> 桥需要的是"这个主体的会话"，而 id 是会话自己的一格
/// （<see cref="Session.Id"/>）。把 id 单列一格会让"两个都来自同一个会话"变成一个约定而不是
/// 事实——而违反它的症状是**日志写进另一个会话**。
/// </para>
/// <para>
/// <b>缺席时响亮失败，不退回"没有会话"。</b> 与工作目录那条同一族（§215）：一次有代理的
/// <c>run_code</c> 必然要落两条 <c>tool/ptc-dispatch*</c> 记录，写不进去就**不是**"这次不必写"，
/// 而是部署少装了一件东西。上游没有这一句，因为它的类型保证 <c>agent.session</c> 一定在。
/// </para>
/// </remarks>
public interface IAgentSessionSeam
{
    /// <summary>取这个主体驱动的活会话。</summary>
    /// <param name="agent">工具调用主体（作用域键）。</param>
    /// <returns>它的会话；日志的耐久真源。</returns>
    Session SessionOf(object agent);
}
