namespace Dsh.Acp;

using System.Text.Json.Nodes;

/// <summary>
/// 宿主提供的 prompt 执行器：返回上游 ACP 的 <c>PromptResponse</c> wire 对象。
/// </summary>
/// <remarks>
/// 它必须自己给出 <c>stopReason</c>；桥层不替它造“成功”。没有执行器时
/// <c>session/prompt</c> 继续 fail loud。
/// </remarks>
public delegate Task<JsonObject> AcpPromptExecutor(
    string sessionId,
    JsonArray prompt,
    CancellationToken cancellationToken);
