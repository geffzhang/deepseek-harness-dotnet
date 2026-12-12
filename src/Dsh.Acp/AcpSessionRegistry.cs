namespace Dsh.Acp;

using System.Text.Json.Nodes;

/// <summary>一条来自持久化层的会话头；<see cref="Cwd"/> 为空表示不可恢复。</summary>
/// <param name="SessionId">会话 id。</param>
/// <param name="Cwd">持久化时的工作目录；相对路径或缺席都不可恢复。</param>
/// <param name="CreatedAt">排序用时间戳。</param>
/// <param name="Origin">非 null 时是子代理会话。</param>
/// <param name="ParentSession">非 null 时是 fork 会话。</param>
public sealed record AcpPersistedHeader(
    string SessionId,
    string? Cwd,
    long CreatedAt,
    string? Origin = null,
    string? ParentSession = null);

/// <summary>
/// 桥本体的最小会话注册表：活跃会话与已关闭的持久化会话分表。
/// </summary>
/// <remarks>
/// ⚠️【§778 更正】先前把 <c>session/list</c> 写成“列活跃会话”是读错了判据。
/// 上游 <c>index.ts:308-325</c> 明确把 active / activating / ctx.sessions 都过滤掉，
/// 列的是**已关闭、可恢复的持久化头**：<c>bridge.spec.ts:190-205</c> 关掉空会话后仍能列出并 resume。
/// 所以这里关闭时把条目从 active 移到 persisted，<see cref="List"/> 只列 persisted。
/// </remarks>
public sealed class AcpSessionRegistry
{
    private readonly Dictionary<string, AcpListedSession> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AcpListedSession> _persisted = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AcpPersistedHeader> _headers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _resuming = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly AcpFileSessionStore? _store;
    private long _clock;

    /// <summary>创建注册表；给出文件存储时先加载其中已有的持久化头。</summary>
    public AcpSessionRegistry(AcpFileSessionStore? store = null)
    {
        _store = store;
        if (store is null) return;
        foreach (var header in store.Load()) AddHeaderCore(header);
    }

    /// <summary>创建一个会话并返回它的 id。</summary>
    /// <exception cref="ArgumentException">cwd 不是绝对路径。</exception>
    public string Create(string cwd)
    {
        AcpSessionList.ValidateWorkspace(cwd, null);
        lock (_gate)
        {
            var id = $"sess_{++_clock:D6}";
            _active[id] = new AcpListedSession(id, cwd, _clock);
            return id;
        }
    }

    /// <summary>这个 id 当前是否活跃或正在恢复。</summary>
    public bool Contains(string sessionId)
    {
        lock (_gate) return _active.ContainsKey(sessionId) || _resuming.Contains(sessionId);
    }

    /// <summary>占用一个 persisted id 直到 resume 完成；重复占用返回 false。</summary>
    public bool TryBeginResume(string sessionId)
    {
        lock (_gate)
        {
            if (_active.ContainsKey(sessionId) || !_persisted.ContainsKey(sessionId) || !_resuming.Add(sessionId))
            {
                return false;
            }
            return true;
        }
    }

    /// <summary>结束 resume；成功时把 persisted 头提升为 active，失败时回滚占用。</summary>
    public void EndResume(string sessionId, bool activated)
    {
        lock (_gate)
        {
            _resuming.Remove(sessionId);
            if (activated && _persisted.Remove(sessionId, out var entry)) _active[sessionId] = entry;
        }
    }

    /// <summary>这个 id 是否已经有可恢复的持久化头。</summary>
    public bool IsPersisted(string sessionId) => _persisted.ContainsKey(sessionId);

    /// <summary>登记一条持久化层会话头；只有可恢复的头进入列表。</summary>
    public void AddPersistedHeader(AcpPersistedHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        lock (_gate) AddHeaderCore(header);
        _store?.Save(header);
    }

    private void AddHeaderCore(AcpPersistedHeader header)
    {
        _headers[header.SessionId] = header;
        if (IsListableHeader(header))
        {
            _persisted[header.SessionId] =
                new AcpListedSession(header.SessionId, header.Cwd!, header.CreatedAt);
        }
        else
        {
            _persisted.Remove(header.SessionId);
        }
    }

    /// <summary>取一条可恢复头的副本；不存在时为 <see langword="null"/>。</summary>
    public AcpListedSession? Stat(string sessionId) =>
        _persisted.TryGetValue(sessionId, out var entry) ? entry with { } : null;

    /// <summary>取一条持久化层原始头；用于 resume 的点 stat，不经过 list 过滤。</summary>
    public AcpPersistedHeader? StatHeader(string sessionId) =>
        _headers.TryGetValue(sessionId, out var header) ? header with { } : null;

    /// <summary>回滚一次尚未成功的 new：清掉 active 记录，不留下 persisted 头。</summary>
    public void RollbackNew(string sessionId)
    {
        lock (_gate)
        {
            _active.Remove(sessionId);
            _persisted.Remove(sessionId);
            _resuming.Remove(sessionId);
        }
    }

    /// <summary>桥拥有的活跃会话 id，按创建顺序之外的稳定 id 排序。</summary>
    public IReadOnlyList<string> ActiveSessionIds()
    {
        lock (_gate)
        {
            return _active.Keys.Order(StringComparer.Ordinal).ToArray();
        }
    }

    /// <summary>
    /// 桥卸载时移除活跃所有权，但不改写持久化头：卸载不是 <c>session/close</c>。
    /// </summary>
    public bool RemoveActive(string sessionId)
    {
        lock (_gate)
        {
            var removed = _active.Remove(sessionId);
            return _resuming.Remove(sessionId) | removed;
        }
    }

    /// <summary>
    /// 关闭一个会话：从 active 移到 persisted；重复关闭是 no-op。
    /// </summary>
    public bool Close(string sessionId)
    {
        AcpPersistedHeader header;
        lock (_gate)
        {
            if (!_active.Remove(sessionId, out var entry)) return false;
            header = new AcpPersistedHeader(sessionId, entry.Cwd, entry.CreatedAt);
            AddHeaderCore(header);
        }
        _store?.Save(header);
        return true;
    }

    /// <summary>
    /// 列出已关闭、可恢复的会话；<paramref name="cwd"/> 非 null 时按 sameDirectory 过滤。
    /// </summary>
    public (IReadOnlyList<AcpListedSession> Page, string? NextCursor) List(
        string? cwd = null,
        string? cursor = null,
        Func<string, string>? realPath = null,
        int pageSize = AcpSessionList.DefaultPageSize,
        Func<string, bool>? isLiveElsewhere = null)
    {
        if (cwd is not null) AcpSessionList.ValidateWorkspace(cwd, null);
        var decoded = AcpSessionList.DecodeCursor(cursor);
        realPath ??= Path.GetFullPath;

        IEnumerable<AcpListedSession> entries;
        lock (_gate)
        {
            entries = _headers.Values
                .Where(IsListableHeader)
                .Where(header => !_active.ContainsKey(header.SessionId))
                .Where(header => !_resuming.Contains(header.SessionId))
                .Where(header => isLiveElsewhere?.Invoke(header.SessionId) != true)
                .Where(header => cwd is null || AcpWorkspaceIdentity.SameDirectory(header.Cwd!, cwd, realPath))
                .Select(header => new AcpListedSession(
                    header.SessionId, header.Cwd!, header.CreatedAt))
                .ToList();
        }
        return AcpSessionList.Paginate(AcpSessionList.Sort(entries), decoded, pageSize);
    }

    private static bool IsListableHeader(AcpPersistedHeader header) =>
        header.Origin is null
        && header.ParentSession is null
        && header.Cwd is not null
        && Path.IsPathRooted(header.Cwd);
}

/// <summary>上游要求存在但语义恒为 no-op 的 <c>authenticate</c>。</summary>
public static class AcpSimpleHandlers
{
    /// <summary>接受任何 methodId，返回空对象。</summary>
    public static Task<JsonNode?> Authenticate(JsonObject parameters, CancellationToken cancellationToken) =>
        Task.FromResult<JsonNode?>(new JsonObject());
}
