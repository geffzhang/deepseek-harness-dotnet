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
    /// <param name="registry">内存会话注册表。</param>
    /// <param name="parameters">resume 请求参数。</param>
    /// <param name="realPath">解析符号链接后的真实路径接缝。</param>
    /// <param name="isLiveElsewhere">该会话是否被别的桥持有。</param>
    /// <param name="persistedStat">
    /// §1077：内存注册表没有这条头时，向真持久化后端做一次点 stat；缺席或未命中时按
    /// <c>session is not resumable</c> 拒绝。冷进程（新 <c>Context</c>）的注册表为空，
    /// 只有这一格能把盘上已落盘的可恢复头带进门。
    /// </param>
    /// <param name="cancellationToken">取消（上游传给 <c>persistence.stat</c> 的 signal）。</param>
    /// <returns>命中的可恢复头。</returns>
    /// <exception cref="AcpRequestException">任一前置不成立：<c>-32602</c>。</exception>
    public static async Task<AcpListedSession> AdmitAsync(
        AcpSessionRegistry registry,
        JsonObject parameters,
        Func<string, string>? realPath = null,
        Func<string, bool>? isLiveElsewhere = null,
        Func<string, CancellationToken, Task<AcpPersistedHeader?>>? persistedStat = null,
        CancellationToken cancellationToken = default)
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
        if (header is null && persistedStat is not null)
        {
            // 内存没登记（冷进程 / 新 Context）：向上游 persistence.stat 同义的点 stat 取盘上头。
            header = await persistedStat(sessionId, cancellationToken).ConfigureAwait(false);
        }

        if (header is null)
        {
            throw AcpProtocolError.InvalidParams($"session is not resumable: {sessionId}");
        }

        // 上游 index.ts:245：子代理与 fork 血缘的头不可恢复；内存路径与持久化路径同判。
        if (header.Origin is not null || header.ParentSession is not null)
        {
            throw AcpProtocolError.InvalidParams($"session is not resumable: {sessionId}");
        }

        realPath ??= Path.GetFullPath;
        if (header.Cwd is null || !AcpWorkspaceIdentity.SameDirectory(header.Cwd, cwd, realPath))
        {
            throw AcpProtocolError.InvalidParams($"session cwd does not match: {cwd}");
        }

        // 门确认过的持久化头补登记进注册表：冷进程里 TryBeginResume 要求 persisted 表已有它
        //（上游此时写 activating 表，本仓注册表把「已知可恢复」与「占用」分在两张表）。
        if (!registry.IsPersisted(sessionId))
        {
            registry.AddPersistedHeader(header);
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
