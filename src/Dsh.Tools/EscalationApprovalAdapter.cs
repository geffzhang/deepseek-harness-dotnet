namespace Dsh.Tools;

using Dsh.Sandbox;
using Dsh.Session;

/// <summary>
/// 把注册表的审批接缝（<see cref="IToolApprovalSeam"/>）适配成沙箱升级面要的形状
/// （<see cref="IEscalationApprover"/>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么适配器住在这里。</b> 两头的接口分属两个工程：<see cref="IToolApprovalSeam"/> 在
/// <c>Dsh.Tools</c>（L5），<see cref="IEscalationApprover"/> 在 <c>Dsh.Sandbox.Escalation</c>
/// （L4）。只有一个**同时看得见两者**的地方能写这条边，而那里正是消费者。
/// 升级面自己的注释已经把这件事写死了："接口住在这里，适配器住在消费者"——上游也是这么分的：
/// 工具层闭包住 <c>ctx.approval.request(...)</c> 再递给 <c>approveEscalation</c>，
/// 于是沙箱包既不认识审批包、也不认识代理包。
/// </para>
/// <para>
/// <b>这一格是 <c>displayReason</c> 的丢弃点（<c>C319</c>）。</b>
/// <see cref="EscalationAsk.DisplayReason"/>（en／zh 两句给用户看的本地化理由）在这里**没有去处**：
/// 本仓的审批请求对象（<c>Dsh.Approval</c> 的 <c>ApprovalRequest</c>）没有那一格（<c>C296</c>：
/// 没有 UI 消费者）。五个字段里有四个原样递下去，只有它被丢——判据因此要能分开
/// "递下去的是审计理由"与"没递的是本地化理由"，否则删掉 <c>DisplayReason</c> 那一侧的类型
/// 一条都不会红。
/// </para>
/// <para>
/// <b>为什么不缓存实例。</b> 上游 <c>peekApprover()</c> 每次现读 <c>ctx.get('approval')</c>：
/// 审批服务可能在这个部署里根本没装、也可能中途被换掉。这里每次 <see cref="Peek"/> 都包一层新的
/// 薄壳（一个分配），换来的是"读到谁就递谁"，与上游同义。薄壳本身无状态，所以不存在生命周期问题。
/// </para>
/// </remarks>
internal sealed class SeamEscalationApprover(IToolApprovalSeam seam) : IEscalationApprover
{
    /// <summary>把一次升级提问原样转成一次工具审批提问。</summary>
    /// <param name="ask">升级面组好的载荷。</param>
    /// <returns>人的决定。</returns>
    /// <remarks>
    /// <b>调用 id 与信号都要原样过。</b> 少了 <c>callId</c>，审批记录与这次工具调用就接不上；
    /// 少了信号，取消到达不了这次提问（上游注释：审批等待也是计入 <c>timeoutMs</c> 的）。
    /// </remarks>
    public Task<ApprovalOutcome> AskAsync(EscalationAsk ask) =>
        seam.RequestToolApprovalAsync(ask.Agent, ask.ToolName, ask.CallId, ask.Reason, ask.Signal);

    /// <summary>读一次审批通道；没装就是 <see langword="null"/>（机会式消费）。</summary>
    /// <param name="ctx">注册表所在的上下文。</param>
    /// <returns>适配好的通道；没有时 <see langword="null"/>。</returns>
    /// <remarks>
    /// 与 <see cref="ToolRuntime.ApprovalServiceName"/> 那一处**同一个查找**：注册表的审批提问
    /// 与升级提问走的是同一条通道，两者不该在"装没装"上给出不同答案。
    /// </remarks>
    internal static IEscalationApprover? Peek(Cordis.Context ctx) =>
        ctx.Get<IToolApprovalSeam>(ToolRuntime.ApprovalServiceName, strict: false) is { } seam
            ? new SeamEscalationApprover(seam)
            : null;
}
