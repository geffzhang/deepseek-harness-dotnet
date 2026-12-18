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
    /// 校验一次 list 请求的 cwd 与游标（上游 <c>listSessions</c> 在 <c>persistence.list</c>
    /// 之前的两次校验；§1078 由 handler 先调用，避免把无效请求打到持久化后端）。
    /// </summary>
    /// <param name="cwd">请求的 cwd 过滤值；可空。</param>
    /// <param name="cursor">请求的续页游标；可空。</param>
    /// <returns>解码后的游标；没有游标时为 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentException">cwd 不是绝对路径。</exception>
    /// <exception cref="FormatException">游标不是合法的规范编码。</exception>
    public static AcpSessionListCursor? ValidateListRequest(string? cwd, string? cursor)
    {
        if (cwd is not null) AcpSessionList.ValidateWorkspace(cwd, null);
        return AcpSessionList.DecodeCursor(cursor);
    }

    /// <summary>
    /// 列出已关闭、可恢复的会话；<paramref name="cwd"/> 非 null 时按 sameDirectory 过滤。
    /// </summary>
    /// <param name="cwd">主工作区过滤；null 表示全部工作区。</param>
    /// <param name="cursor">上一页返回的续页游标。</param>
    /// <param name="realPath">真实路径解析接缝；缺席时用 <see cref="Path.GetFullPath(string)"/>。</param>
    /// <param name="pageSize">每页条数。</param>
    /// <param name="isLiveElsewhere">该会话是否在别的桥/前端里活着。</param>
    /// <param name="persistedHeaders">
    /// §1078：真持久化后端 <c>list</c> 返回的头；非 null 时以上游语义的持久化头为准
    /// （同 id 以持久化头覆盖内存镜像），内存注册表只补后端缺席的 id。冷进程（新
    /// <see cref="Dsh.Cordis.Context"/>）靠这一格列出盘上已关闭的会话。
    /// </param>
    public (IReadOnlyList<AcpListedSession> Page, string? NextCursor) List(
        string? cwd = null,
        string? cursor = null,
        Func<string, string>? realPath = null,
        int pageSize = AcpSessionList.DefaultPageSize,
        Func<string, bool>? isLiveElsewhere = null,
        IReadOnlyList<AcpPersistedHeader>? persistedHeaders = null)
    {
        return ListWithCursor(
            cwd, ValidateListRequest(cwd, cursor), realPath, pageSize, isLiveElsewhere, persistedHeaders);
    }

    /// <summary>
    /// 已经过 <see cref="ValidateListRequest"/> 的列表查询；§1078 的 async handler 先校验、
    /// 再等持久化 <c>list</c>、再调用这里，复用的仍是同一个解码后的游标。
    /// </summary>
    internal (IReadOnlyList<AcpListedSession> Page, string? NextCursor) ListWithCursor(
        string? cwd,
        AcpSessionListCursor? decoded,
        Func<string, string>? realPath,
        int pageSize,
        Func<string, bool>? isLiveElsewhere,
        IReadOnlyList<AcpPersistedHeader>? persistedHeaders)
    {
        realPath ??= Path.GetFullPath;

        IEnumerable<AcpListedSession> entries;
        lock (_gate)
        {
            entries = HeadersForList(persistedHeaders)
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

    /// <summary>
    /// §1078：持久化头与内存镜像按 id 合并；持久化头优先（上游只读持久化后端）。
    /// 无持久化头时保持旧行为，只列内存镜像。
    /// </summary>
    private IEnumerable<AcpPersistedHeader> HeadersForList(
        IReadOnlyList<AcpPersistedHeader>? persistedHeaders)
    {
        if (persistedHeaders is null)
        {
            return _headers.Values;
        }

        var merged = new Dictionary<string, AcpPersistedHeader>(StringComparer.Ordinal);
        foreach (var pair in _headers) merged[pair.Key] = pair.Value;
        foreach (var header in persistedHeaders) merged[header.SessionId] = header;
        return merged.Values;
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
