namespace Dsh.Acp;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// <c>session/prompt</c> 的桥级入口门（上游 <c>index.ts:365-368</c> 的 <c>requireSession</c>）。
/// </summary>
/// <remarks>
/// 只回答“这条 prompt 能不能进桥”：会话必须还在注册表里，<c>prompt</c> 必须是内容块数组。
/// 内容块本身仍由已有的 <see cref="AcpPromptAdmission"/> 负责，这里不重复解析图片/文本。
/// </remarks>
public static class AcpPromptRequestGate
{
    /// <summary>校验入口并返回各内容块的 <c>type</c> 字面量，按线上顺序。</summary>
    /// <exception cref="AcpRequestException">未知会话或 request 形状不对：<c>-32602</c>。</exception>
    public static IReadOnlyList<string> Admit(AcpSessionRegistry registry, JsonObject parameters)
    {
        _ = RequireSession(registry, parameters);
        return AdmitPrompt(parameters);
    }

    internal static string RequireSession(AcpSessionRegistry registry, JsonObject parameters)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(parameters);

        if (parameters["sessionId"] is not JsonValue sessionNode
            || sessionNode.GetValueKind() != JsonValueKind.String)
        {
            throw AcpProtocolError.InvalidParams("sessionId requires a string");
        }

        var sessionId = sessionNode.GetValue<string>();
        if (!registry.Contains(sessionId))
        {
            throw AcpProtocolError.InvalidParams($"unknown session: {sessionId}");
        }
        return sessionId;
    }

    internal static IReadOnlyList<string> AdmitPrompt(JsonObject parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        if (parameters["prompt"] is not JsonArray prompt)
        {
            throw AcpProtocolError.InvalidParams("session/prompt requires a prompt array");
        }

        var types = new List<string>(prompt.Count);
        foreach (var node in prompt)
        {
            if (node is not JsonObject block
                || block["type"] is not JsonValue typeNode
                || typeNode.GetValueKind() != JsonValueKind.String)
            {
                throw AcpProtocolError.InvalidParams("prompt content block requires a string type");
            }

            types.Add(typeNode.GetValue<string>());
        }

        return types;
    }
}
