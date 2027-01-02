namespace Dsh.Desktop.Host;

using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// 一轮对话交给视图层的事件（`C399` / P2.2b）。
/// </summary>
/// <remarks>
/// <para>
/// <b>封闭并集，一支一种卡片。</b> 上游的会话事件是可扩展的 `object`，视图层对着它写
/// `if (某字段 == "tool/result")` 会不断长出"这一支忘了处理"的洞。这里把界面真正看得见的那几支
/// 收成一个封闭集合：加上一支事例就要改这个声明，而编译器会指出所有没处理它的地方。
/// </para>
/// <para>
/// <b>实时与回放走同一条渲染路径。</b> 这五支都从同一个 `DesktopTurnRunner` 出来——
/// 实时订阅 `agent/assistant-stream` 与 `session/event`，回放时喂同一组事件即可。
/// 与 `22-octopus-reference.md` 的 `IsReplay` 是同一条判断，只是这一片还没有回放入口。
/// </para>
/// </remarks>
public union DesktopTurnEvent(
    DesktopTurnEvent.UserText,
    DesktopTurnEvent.StreamStarted,
    DesktopTurnEvent.TextDelta,
    DesktopTurnEvent.ToolCall,
    DesktopTurnEvent.ToolResult,
    DesktopTurnEvent.ApprovalPending,
    DesktopTurnEvent.ApprovalResolved,
    DesktopTurnEvent.Completed,
    DesktopTurnEvent.Canceled,
    DesktopTurnEvent.Failed)
{
    /// <summary>人刚发出的一句（§704 真机走查补回：此前桌面时间线只显示模型那一半）。</summary>
    /// <param name="Text">用户正文。</param>
    public sealed record UserText(string Text);

    /// <summary>模型开始一次尝试（第一个 chunk 之前）。</summary>
    /// <param name="Turn">回合号。</param>
    /// <param name="Step">步号。</param>
    public sealed record StreamStarted(long Turn, long Step);

    /// <summary>一段文本增量（上游 chunk 的 `text-delta`）。</summary>
    /// <param name="Text">这一段的正文（不累加；视图自己决定要不要拼接）。</param>
    public sealed record TextDelta(string Text);

    /// <summary>模型请求调用一个工具。</summary>
    /// <param name="Name">工具名。</param>
    /// <param name="Arguments">参数的原始 JSON 文本（与落盘的那一格**逐字一致**）。</param>
    /// <param name="CallId">工具调用标识（上游 tool-call 节点的 <c>root.callId</c>，§1217）：
    /// 视图按它把审批明细对回运行中的调用；缺席或空 id 为 <see langword="null"/>。</param>
    public sealed record ToolCall(string Name, string Arguments, string? CallId = null);

    /// <summary>一次工具调用的回执。</summary>
    /// <param name="Name">工具名。</param>
    /// <param name="Card">收窄后的卡片；工具没有呈现回调时为 <see langword="null"/>。</param>
    /// <param name="CallId">被回执结算的工具调用标识（与 <see cref="ToolCall"/> 同值，§1217）；
    /// 回执到达即该调用不再处于「运行中」（上游节点根转成 <c>tool-result</c>）。</param>
    public sealed record ToolResult(string Name, ToolResultView? Card, string? CallId = null);

    /// <summary>
    /// 一次正在等人的审批（`C402`）。**待决对象是值，不是一个"稍后再说"的回调**——
    /// 界面拿得到工具名与理由，才知道该把哪张卡片摆到人面前。
    /// </summary>
    /// <param name="Id">待决票据身份；视图用它把结论与答案对回某一张卡片（§1216 多张待决并存的路由键）。
    /// 空串＝没有应答缝的桥接行（时间线普通一行，不接管输入区）。</param>
    /// <param name="ToolName">请求升级的工具。</param>
    /// <param name="Reason">审计理由（含目标模式）。</param>
    /// <param name="CallId">关联的工具调用标识（上游 detail slot 的关联键）；没有时为 <see langword="null"/>。</param>
    public sealed record ApprovalPending(string Id, string ToolName, string Reason, string? CallId);

    /// <summary>同一次审批的收束；结论按票据身份与待决对象一一对上。</summary>
    /// <param name="Id">待决票据身份（与 <see cref="ApprovalPending"/> 同值）；桥接行是空串。</param>
    /// <param name="ToolName">请求升级的工具。</param>
    /// <param name="Outcome">人的决定。</param>
    public sealed record ApprovalResolved(string Id, string ToolName, ApprovalOutcome Outcome);

    /// <summary>这一轮结束（回合的终态事件已经落盘）。</summary>
    public sealed record Completed();

    /// <summary>这一轮被调用方取消；订阅到此为止。</summary>
    public sealed record Canceled();

    /// <summary>这一轮异常结束；订阅到此为止。</summary>
    /// <param name="Type">异常类型名。</param>
    /// <param name="Message">异常文案。</param>
    public sealed record Failed(string Type, string Message);
}
