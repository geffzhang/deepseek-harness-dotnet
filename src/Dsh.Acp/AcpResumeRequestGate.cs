namespace Dsh.Acp;

using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>
/// <c>session/resume</c> 的入口门（上游 <c>index.ts:243-258</c>）。
/// </summary>
/// <remarks>
/// resume 只走一次 stat，不扫全表；活跃会话、没有可恢复头、cwd 不匹配都按
/// <c>invalidParams</c> 拒绝。这里不恢复 agent，也不伪造 configOptions。
/// </remarks>
public static class AcpResumeRequestGate
{
    /// <summary>校验一次 resume 请求并返回命中的持久化头。</summary>
    /// <exception cref="AcpRequestException">任一前置不成立：<c>-32602</c>。</exception>
    public static AcpListedSession Admit(
        AcpSessionRegistry registry,
        JsonObject parameters,
        Func<string, string>? realPath = null,
        Func<string, bool>? isLiveElsewhere = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(parameters);

        if (parameters["sessionId"] is not JsonValue sessionNode
            || sessionNode.GetValueKind() != JsonValueKind.String)
        {
            throw AcpProtocolError.InvalidParams("sessionId requires a string");
        }

        var sessionId = sessionNode.GetValue<string>();
        if (isLiveElsewhere?.Invoke(sessionId) == true)
        {
            throw AcpProtocolError.InvalidParams($"session is already active: {sessionId}");
        }

        if (parameters["cwd"] is not JsonValue cwdNode
            || cwdNode.GetValueKind() != JsonValueKind.String)
        {
            throw AcpProtocolError.InvalidParams("cwd requires a string");
        }

        var cwd = cwdNode.GetValue<string>();
        ValidateMcpServers(parameters["mcpServers"] as JsonArray);
        var additional = parameters["additionalDirectories"] is JsonArray array
            ? array.Select(node => node?.GetValue<string>() ?? string.Empty).ToArray()
            : null;
        try
        {
            AcpSessionList.ValidateWorkspace(cwd, additional);
        }
        catch (ArgumentException error)
        {
            throw AcpProtocolError.InvalidParams(error.Message);
        }

        if (registry.Contains(sessionId))
        {
            throw AcpProtocolError.InvalidParams($"session is already active: {sessionId}");
        }

        var header = registry.StatHeader(sessionId);
        if (header is null)
        {
            throw AcpProtocolError.InvalidParams($"session is not resumable: {sessionId}");
        }

        realPath ??= Path.GetFullPath;
        if (header.Cwd is null || !AcpWorkspaceIdentity.SameDirectory(header.Cwd, cwd, realPath))
        {
            throw AcpProtocolError.InvalidParams($"session cwd does not match: {cwd}");
        }

        return new AcpListedSession(header.SessionId, header.Cwd, header.CreatedAt);
    }

    private static void ValidateMcpServers(JsonArray? servers)
    {
        if (servers is null) return;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in servers)
        {
            if (node is not JsonObject server
                || server["name"] is not JsonValue nameNode
                || nameNode.GetValueKind() != JsonValueKind.String)
            {
                throw AcpProtocolError.InvalidParams("mcpServers requires a string name");
            }

            var normalized = AcpMcpNameRules.Normalize(nameNode.GetValue<string>());
            if (!names.Add(normalized))
            {
                throw AcpProtocolError.InvalidParams(
                    $"mcpServers contains duplicate normalized name: {normalized}");
            }
        }
    }
}
