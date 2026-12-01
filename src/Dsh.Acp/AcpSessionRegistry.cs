namespace Dsh.Acp;

using System.Text.Json.Nodes;

/// <summary>
/// 桥本体的最小会话注册表：创建、关闭、列出活跃会话。
/// </summary>
/// <remarks>
/// 对应上游 <c>bridge.spec.ts:98/104/128</c>：关闭一个会话不能影响邻居，
/// 关掉的会话立刻不在列表里；<c>session/list</c> 按创建时刻倒序、再按会话 id 比。
/// 这里只管注册表，不拥有 agent 生命周期与持久化头；那是完整桥的事。
/// </remarks>
public sealed class AcpSessionRegistry
{
    private readonly Dictionary<string, AcpListedSession> _active = new(StringComparer.Ordinal);
    private long _clock;

    /// <summary>创建一个会话并返回它的 id。</summary>
    /// <exception cref="ArgumentException">cwd 不是绝对路径。</exception>
    public string Create(string cwd)
    {
        AcpSessionList.ValidateWorkspace(cwd, null);
        var id = $"sess_{++_clock:D6}";
        _active[id] = new AcpListedSession(id, cwd, _clock);
        return id;
    }

    /// <summary>这个 id 当前是否还是活跃会话。</summary>
    public bool Contains(string sessionId) => _active.ContainsKey(sessionId);

    /// <summary>关闭一个会话；重复关闭是 no-op。</summary>
    public bool Close(string sessionId) => _active.Remove(sessionId);

    /// <summary>
    /// 列出活跃会话；<paramref name="cwd"/> 非 null 时按上游的 sameDirectory 过滤。
    /// </summary>
    public (IReadOnlyList<AcpListedSession> Page, string? NextCursor) List(
        string? cwd = null,
        string? cursor = null,
        Func<string, string>? realPath = null,
        int pageSize = AcpSessionList.DefaultPageSize)
    {
        if (cwd is not null) AcpSessionList.ValidateWorkspace(cwd, null);
        var decoded = AcpSessionList.DecodeCursor(cursor);
        realPath ??= Path.GetFullPath;

        var entries = _active.Values.Where(entry =>
            cwd is null || AcpWorkspaceIdentity.SameDirectory(entry.Cwd, cwd, realPath));
        return AcpSessionList.Paginate(AcpSessionList.Sort(entries), decoded, pageSize);
    }
}

/// <summary>上游要求存在但语义恒为 no-op 的 <c>authenticate</c>。</summary>
public static class AcpSimpleHandlers
{
    /// <summary>接受任何 methodId，返回空对象。</summary>
    public static Task<JsonNode?> Authenticate(JsonObject parameters, CancellationToken cancellationToken) =>
        Task.FromResult<JsonNode?>(new JsonObject());
}
