namespace Dsh.Sdk;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 上游 <c>SubagentRunEndInfo</c> 在本仓的等价载荷（只含通知桥会读的几格）。
/// </summary>
/// <param name="Provider">provider 名（不是会话 id）。</param>
/// <param name="Id">子代理／子会话 id。</param>
/// <param name="Local">是否进程内子会话；非 local 一律不发通知。</param>
/// <param name="StopReason">上游的 stopReason（completed / max-tokens / error …）。</param>
/// <param name="LastAssistantMessage">可选的末尾助手正文；缺席时通知里不写这一格。</param>
public sealed record SubagentEndInfo(
    string Provider,
    SessionId Id,
    bool Local,
    string StopReason,
    IReadOnlyList<ContentBlock>? LastAssistantMessage = null);
