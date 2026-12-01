namespace Dsh.Acp;

/// <summary>宿主 prompt 执行器的结果：标准响应 + 可选助手文本。</summary>
/// <param name="StopReason">上游 <c>PromptResponse.stopReason</c> 字面量。</param>
/// <param name="MessageText">要作为 <c>agent_message_chunk</c> 发布的助手文本；无文本时为 null。</param>
public sealed record AcpPromptResult(string StopReason, string? MessageText = null);
