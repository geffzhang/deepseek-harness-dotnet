namespace Dsh.Tools.Fs;

using Dsh.Sandbox;
using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// 把 L4 的升级审批通道接到工具层的审批缝上（`C394`）。
/// </summary>
/// <remarks>
/// <para>
/// <b>两边用的是同一个 <c>ApprovalOutcome</c> 词表</b>，所以这里不做"允许/拒绝"的语义翻译——
/// 四种结局（一次性放行／拒绝／取消／不可用）逐位透传，由 `EscalationRules.ApproveAsync` 决定
/// 哪种该抛、哪种该放行。多一层的映射表只会在新加一种结局时静默漏掉它。
/// </para>
/// <para>
/// <b>它只在组合里有 <c>IToolApprovalSeam</c> 时才安装。</b> 没有审批通道时
/// `ApproveAsync` 自己失败关闭——缺服务不该伪装成"没人问过、直接放行"。
/// </para>
/// </remarks>
public sealed class ToolApprovalEscalationApprover : IEscalationApprover
{
    private readonly IToolApprovalSeam _approval;

    /// <summary>用工具层的审批缝造一个升级通道。</summary>
    /// <param name="approval">审批缝。</param>
    /// <exception cref="ArgumentNullException"><paramref name="approval"/> 为空。</exception>
    public ToolApprovalEscalationApprover(IToolApprovalSeam approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        _approval = approval;
    }

    /// <inheritdoc />
    public Task<ApprovalOutcome> AskAsync(EscalationAsk ask)
    {
        ArgumentNullException.ThrowIfNull(ask);
        return _approval.RequestToolApprovalAsync(
            ask.Agent,
            ask.ToolName,
            ask.CallId,
            ask.Reason,
            ask.Signal);
    }
}
