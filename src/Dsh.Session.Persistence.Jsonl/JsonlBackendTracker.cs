namespace Dsh.Session.Persistence.Jsonl;

/// <summary>一个"已创建但未物化"的会话，只记在本进程里（上游 <c>PendingSession</c>）。</summary>
/// <param name="Header">校验过的头。</param>
/// <param name="Revision">内存内的修订令牌。</param>
/// <param name="InheritedEventCount">创建时给的确切 fork 继承前缀长度。</param>
public sealed record JsonlPendingSession(
    SessionHeader Header,
    SessionPersistenceRevision Revision,
    SessionLogOffset InheritedEventCount);

/// <summary>JSONL 后端在本进程内的记账：单写者所有权、要拆的句柄集合、已创建未物化的会话。</summary>
/// <remarks>
/// <para>
/// <b>物化之前，这份记账是唯一的守卫。</b> 会话 id 不跨进程相撞，而且磁盘上没有任何东西
/// 让别的进程打开——所以"这个 id 已被创建"这件事在物化之前没有别的地方可记。
/// 句柄在**第一次物化写入**时才去取跨进程锁。
/// </para>
/// <para>
/// <b>所有权表里允许出现 <see langword="null"/>，且那不是空洞。</b> 它表示"这个 id 的所有权
/// 已经占住，但句柄还在构造中"——服务级 flush 必须**跳过**这种条目（它还没有任何东西可路由），
/// 而不是把它当成"没人拥有"。把 <c>null</c> 当空洞会让 flush 在构造窗口里漏掉一个写者，
/// 却仍然对外宣告"都刷干净了"。
/// </para>
/// </remarks>
public sealed class JsonlBackendTracker
{
    private readonly Lock _gate = new();
    private readonly Dictionary<SessionId, JsonlSessionHandle?> _writers = [];
    private readonly Dictionary<SessionId, JsonlPendingSession> _pending = [];
    private readonly HashSet<JsonlSessionHandle> _openHandles = [];
    private long _counter;

    /// <summary>建一个记账器。</summary>
    /// <param name="name">后端标签，进内存修订令牌与拆除错误文案。</param>
    public JsonlBackendTracker(string name)
    {
        Name = name;
    }

    /// <summary>后端标签。</summary>
    public string Name { get; }

    /// <summary>所有还开着的句柄；拆除时关掉剩下的。</summary>
    public IReadOnlyCollection<JsonlSessionHandle> OpenHandles
    {
        get
        {
            lock (_gate)
            {
                return [.. _openHandles];
            }
        }
    }

    /// <summary>占住写所有权，并把创建的会话记成待物化——让它在物化之前就对本进程可见。</summary>
    /// <param name="header">校验过的头。</param>
    /// <param name="inheritedEventCount">确切的 fork 继承前缀长度。</param>
    /// <exception cref="SessionAlreadyExistsException">并发创建或一个写句柄已经占着这个 id。</exception>
    public void RegisterCreated(SessionHeader header, SessionLogOffset inheritedEventCount)
    {
        ArgumentNullException.ThrowIfNull(header);

        lock (_gate)
        {
            if (_writers.ContainsKey(header.Id))
            {
                throw new SessionAlreadyExistsException(header.Id);
            }

            _writers[header.Id] = null;
            _pending[header.Id] = new JsonlPendingSession(
                header,
                new SessionPersistenceRevision($"memory:{Name}:{++_counter}"),
                inheritedEventCount);
        }
    }

    /// <summary>给一个已存在的会话占住写所有权。</summary>
    /// <param name="id">要占的会话。</param>
    /// <exception cref="SessionAlreadyOwnedException">已经有一个活着的写句柄。</exception>
    public void ClaimWrite(SessionId id)
    {
        lock (_gate)
        {
            if (_writers.ContainsKey(id))
            {
                throw new SessionAlreadyOwnedException(id);
            }

            _writers[id] = null;
        }
    }

    /// <summary>把一次失败的写打开回滚掉。</summary>
    /// <param name="id">要被丢掉所有权的会话。</param>
    public void ReleaseClaim(SessionId id)
    {
        lock (_gate)
        {
            _ = _writers.Remove(id);
        }
    }

    /// <summary>一个已创建未物化会话的待物化条目（如果有）。</summary>
    /// <param name="id">要查的会话。</param>
    /// <returns>待物化的头与内存修订令牌。</returns>
    public JsonlPendingSession? PendingOf(SessionId id)
    {
        lock (_gate)
        {
            return _pending.GetValueOrDefault(id);
        }
    }

    /// <summary>当前持有某个 id 写所有权的句柄（活写事件按 id 路由到它）。</summary>
    /// <param name="id">会话。</param>
    /// <returns>那个写句柄；没有或仍在构造中时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b><see langword="null"/> 有两个来源，都必须当成"不要路由"：</b> 没人拥有这个 id，
    /// 以及"所有权占位还在、句柄没构造完"（那一份路由不到任何东西）。
    /// </remarks>
    public JsonlSessionHandle? WriterFor(SessionId id)
    {
        lock (_gate)
        {
            return _writers.GetValueOrDefault(id);
        }
    }

    /// <summary>本进程是否还记着一个已创建未物化的会话。</summary>
    /// <param name="id">要测的会话。</param>
    /// <returns>待物化条目还在时为真。</returns>
    public bool HasPending(SessionId id)
    {
        lock (_gate)
        {
            return _pending.ContainsKey(id);
        }
    }

    /// <summary>遍历待物化会话（列目录用）。</summary>
    /// <returns>按会话 id 排的待物化条目快照。</returns>
    public IReadOnlyList<KeyValuePair<SessionId, JsonlPendingSession>> PendingEntries()
    {
        lock (_gate)
        {
            return [.. _pending];
        }
    }

    /// <summary>会话耐久物化之后丢掉待物化条目。</summary>
    /// <param name="id">到达了耐久存储的会话。</param>
    public void Materialized(SessionId id)
    {
        lock (_gate)
        {
            _ = _pending.Remove(id);
        }
    }

    /// <summary>登记一个打开的句柄以便拆除；写句柄同时成为这个会话的活事件路由目标。</summary>
    /// <param name="handle">刚构造好的句柄。</param>
    /// <returns>同一个句柄，便于在构造处链式书写。</returns>
    public JsonlSessionHandle Adopt(JsonlSessionHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        lock (_gate)
        {
            _ = _openHandles.Add(handle);
            if (handle.Access == SessionAccess.Write)
            {
                _writers[handle.Id] = handle;
            }
        }

        return handle;
    }

    /// <summary>句柄关闭时释放它的记账。</summary>
    /// <param name="handle">正在关闭的句柄。</param>
    /// <param name="materialized">这份会话是否到了耐久存储。</param>
    /// <remarks>
    /// 一个从未物化的创建者什么都不留下——那个会话从来没有存在过。
    /// </remarks>
    public void Release(JsonlSessionHandle handle, bool materialized)
    {
        ArgumentNullException.ThrowIfNull(handle);

        lock (_gate)
        {
            _ = _openHandles.Remove(handle);
            if (handle.Access != SessionAccess.Write)
            {
                return;
            }

            _ = _writers.Remove(handle.Id);
            if (!materialized)
            {
                _ = _pending.Remove(handle.Id);
            }
        }
    }

    /// <summary>把每一个活着的写句柄排空并刷新——服务级 flush 背后那道耐久屏障。</summary>
    /// <returns>全部刷完。</returns>
    /// <exception cref="AggregateException">点名每个刷新失败的会话；其余句柄照旧刷完。</exception>
    public async Task FlushAllAsync()
    {
        List<JsonlSessionHandle?> writers;
        lock (_gate)
        {
            writers = [.. _writers.Values];
        }

        var errors = new List<Exception>();
        foreach (var writer in writers)
        {
            if (writer is null)
            {
                continue; // 构造中的所有权占位：还没有任何东西可路由
            }

            try
            {
                await writer.DrainLiveAsync().ConfigureAwait(false);
                await writer.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                // 扫描期间被关掉的句柄算已刷过：close 自己在拒绝这次 flush 之前
                // 已经把路由缓冲耐久排空了。
                if (error is SessionHandleClosedException)
                {
                    continue;
                }

                errors.Add(error);
            }
        }

        if (errors.Count > 0)
        {
            throw new AggregateException($"{Name} flush failed", errors);
        }
    }

    /// <summary>拆除扫描：关掉所有还开着的句柄（close 会排空路由缓冲），并聚合失败。</summary>
    /// <returns>全部关完。</returns>
    /// <exception cref="AggregateException">点名每个关闭失败的句柄。</exception>
    /// <remarks>
    /// 上游这段体在 <c>install(ctx)</c> 的 <c>ctx.effect</c> 里；本仓把"扫一遍并关掉"与
    /// cordis 的生命周期接线分开放：接线归 <c>index.ts</c>，因为只有那里才有真实的
    /// <c>Context</c> 与监听器顺序可测。**顺序是契约的一半**：监听器先摘、句柄后关。
    /// </remarks>
    public async Task CloseAllAsync()
    {
        List<JsonlSessionHandle> open;
        lock (_gate)
        {
            open = [.. _openHandles];
        }

        var errors = new List<Exception>();
        foreach (var handle in open)
        {
            try
            {
                await handle.CloseAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                errors.Add(error);
            }
        }

        if (errors.Count > 0)
        {
            throw new AggregateException($"{Name} dispose failed", errors);
        }
    }
}
