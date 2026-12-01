namespace Dsh.Acp;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// <c>session/set_config_option</c> 的桥级入口门（上游 <c>index.ts:337-350</c>）。
/// </summary>
/// <remarks>
/// 只钉请求形状与标准选项 id：会话必须在场，configId/value 必须是字符串，
/// 非标准 id 按上游文案拒绝。这里没有 catalog / agent 状态，
/// 所以不校验具体可选值，也不返回伪造的 configOptions。
/// </remarks>
public static class AcpConfigOptionRequestGate
{
    /// <summary>本桥知道的标准选项 id（上游 <c>model</c> / <c>reasoning_effort</c>）。</summary>
    public static readonly string[] StandardConfigIds = ["model", "reasoning_effort"];

    /// <summary>校验一次请求并返回 (configId, value)。</summary>
    /// <exception cref="AcpRequestException">会话或请求形状不对：<c>-32602</c>。</exception>
    public static (string ConfigId, string Value) Admit(
        AcpSessionRegistry registry,
        JsonObject parameters)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(parameters);

        var sessionId = RequireString(parameters, "sessionId");
        if (!registry.Contains(sessionId))
        {
            throw AcpProtocolError.InvalidParams($"unknown session: {sessionId}");
        }

        var configId = RequireString(parameters, "configId");
        var value = RequireString(parameters, "value");
        if (!Array.Exists(StandardConfigIds, id => string.Equals(id, configId, StringComparison.Ordinal)))
        {
            throw AcpProtocolError.InvalidParams($"unknown session config option: {configId}");
        }

        return (configId, value);
    }

    private static string RequireString(JsonObject parameters, string name)
    {
        if (parameters[name] is not JsonValue node || node.GetValueKind() != JsonValueKind.String)
        {
            throw AcpProtocolError.InvalidParams($"{name} requires a string");
        }

        return node.GetValue<string>();
    }
}
