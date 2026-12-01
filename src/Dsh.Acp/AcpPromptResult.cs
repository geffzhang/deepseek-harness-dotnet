namespace Dsh.Acp;

/// <summary>宿主 prompt 执行器的结果：标准响应 + 可选通知事实。</summary>
/// <param name="StopReason">上游 <c>PromptResponse.stopReason</c> 字面量。</param>
/// <param name="MessageText">要作为 <c>agent_message_chunk</c> 发布的助手文本；无文本时为 null。</param>
/// <param name="UsedTokens">当前已用 token；只有与 <paramref name="ContextWindowSize"/> 同时给出才发 usage_update。</param>
/// <param name="ContextWindowSize">上下文窗口大小；只有与 <paramref name="UsedTokens"/> 同时给出才发 usage_update。</param>
public sealed record AcpPromptResult(
    string StopReason,
    string? MessageText = null,
    int? UsedTokens = null,
    int? ContextWindowSize = null);
