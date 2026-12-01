namespace Dsh.Acp;

using System.Text.Json.Nodes;

/// <summary>
/// 宿主提供的 prompt 执行器：返回标准 <c>stopReason</c> 与可选助手文本。
/// </summary>
/// <remarks>
/// 桥层不替它造“成功”。没有执行器时 <c>session/prompt</c> 继续 fail loud。
/// </remarks>
public delegate Task<AcpPromptResult> AcpPromptExecutor(
    string sessionId,
    JsonArray prompt,
    CancellationToken cancellationToken);
