namespace Dsh.Approval;

using Dsh.Ai;
using Dsh.AgentLoop;
using Dsh.Infra;

/// <summary>一次只读的、同进程内的审批提问（上游 <c>ApprovalRequest</c>）。</summary>
/// <remarks>
/// <para>
/// <b>上游有两个类型（<c>ApprovalRequestEvent</c> 与 <c>ApprovalRequest</c>），本仓只有一个。</b>
/// 上游的差别是"给浏览器那一份不含 <c>Agent</c> 的运行时对象"：<c>ApprovalRequestEvent</c> 声明的是
/// 可以过线的字段面，<c>ApprovalRequest</c> 在它上面再补 <c>agent</c> 与 <c>toolName</c>。
/// 本仓没有跨进程的审批面（客户端还没移植），所以切成两层只会让"派发时传哪个"多一个选择，
/// 而那正是这条接缝要避免的：**同一个对象既派发又记账**（上游有一条判据专门判它）。这条合并
/// 登记为 `C296`。
/// </para>
/// <para>
/// <b><see cref="CallId"/> 不复制参数。</b> 它指向一条**已经呈现过的**工具调用，
/// 于是"这次批准的是哪一次调用"由 id 回答，参数不在这里再抄一遍——抄一遍就会有两份
/// 可能漂移的真相，而漂移的那一份是给人看的。
/// </para>
/// <para>
/// <b>上游的 <c>displayReason</c>（本地化文案表）本仓没有。</b> 它不落盘、只给 UI 用，
/// 而本仓今天没有 UI 消费者；等真有客户端时它跟着客户端那一片一起进，理由是那时的判据才知道
/// "取不到某个 locale 该回落成什么"（同一条 `C296`）。
/// </para>
/// </remarks>
public sealed record ApprovalRequest
{
    /// <summary>这次提问是为谁提的：它决定路由（哪个应答者有权回答）与审计落到哪份日志。</summary>
    public required IAgent Agent { get; init; }

    /// <summary>提问针对的工具（呈现与审计都用它）。</summary>
    public required string ToolName { get; init; }

    /// <summary>提问方手上有这次工具调用时，那个调用的标识。</summary>
    public ToolCallId? CallId { get; init; }

    /// <summary>提问方给的人读原因（例如某条 hook 判"要问"的理由）。</summary>
    public string? Reason { get; init; }

    /// <summary>
    /// 这次提问的生命周期。<b>取消等于撤回提问</b>：请求立刻结算成
    /// <see cref="Session.ApprovalOutcome.Cancelled"/>，而那个还在挂着的应答者之后给出的答案被丢弃。
    /// </summary>
    public AbortSignal? Signal { get; init; }
}
