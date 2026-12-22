namespace Dsh.Sdk;

using Dsh.AgentLoop;
using Dsh.Cordis;

/// <summary>
/// 创建一条上游 <c>SessionRecord</c> 的接缝（<c>server.ts:398-417</c> 的
/// <c>ctx.agents.create({sessionId, meta, agentOptions})</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 为什么是接缝而不是直接调 <see cref="AgentRegistry.CreateAsync"/>：</b>
/// 上游 <c>createSession</c> 从 <c>ctx.agents</c> 取工厂；本仓是否需要真创建取决于
/// 宿主是否装了 agent-loop 工厂（<see cref="AgentRegistry.NoFactoryMessage"/>）。
/// 把创建动作留在接缝上，判据才能用可控的 factory 钉住「只调一次」与「失败后重试」，
/// 而生产装配决定这条缝接不接。
/// </remarks>
public interface ISdkSessionCreator
{
    /// <summary>创建一条会话并交回句柄。</summary>
    /// <param name="sessionId">线上的 sessionId。</param>
    /// <param name="route">握手时确定的路由。</param>
    /// <returns>刚创建的句柄。</returns>
    Task<AgentHandle> CreateAsync(string sessionId, SdkInitializeRoute route);
}

/// <summary>
/// 一条会话记录：上游 <c>SessionRecord</c> 的等价物（<c>server.ts:37-41</c>）。
/// </summary>
/// <param name="Handle">上游 <c>handle</c> 对应的活代理句柄。</param>
/// <param name="Failure">尚未被后续耐久终点表示的最新失败；没有时为 <see langword="null"/>。</param>
public sealed record SdkSessionRecord(AgentHandle Handle, Exception? Failure);

/// <summary>
/// 会话表本体与 <c>sessionCreations</c> 并发合并（上游 <c>server.ts:90-91</c>、
/// <c>:379-405</c>）。绑定到 <see cref="Context"/> 的单例服务。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 为什么是 Context 单例：</b>上游那两张 Map 是服务器对象的字段，天然只有一份。
/// 本仓 <see cref="SdkServer.CreateHandlers(Context, ISdkImageStore?)"/> 交出的是一组
/// handler 而不是 server 对象；照 <see cref="SdkDisposers"/>／<see cref="SdkWaitFailureTable"/>
/// 的既有范式 <c>Attach(ctx)</c> ＋ <c>ctx.Provide</c>，让同一上下文上的多个装配点
/// 拿到同一张表，而不给 handler 构造函数再加必填参数。
/// </para>
/// <para>
/// <b>⚠️ 与 <see cref="AgentRegistrySessionDirectory"/> 的分工：</b>目录是**读面**，
/// 它回答「这条 id 现在归不归本服务」，数据源是 <see cref="AgentRegistry"/>；
/// 本表是**创建面**，只记录本层真的创建过的会话，供 <c>getOrCreateSession</c> 合并
/// 与 <c>shutdown</c> 排空。两者刻意不共用一张表——把查询换成表内查找会让
/// 宿主自己创建的代理在本表里「查不到」，而那些代理本来就不归本层拆。
/// </para>
/// <para>
/// <b>⚠️ 失败必须清表：</b>上游 <c>openSession</c> 用 <c>creation.then(success, failure)</c>
/// 两条支都删 <c>sessionCreations</c>；失败不清会让一条永远 faulted 的 Task 焊死那个 id，
/// 之后所有 prompt 都拿到同一次失败。这是上游判据
/// <c>server.spec.ts:1204</c>「retries a failed creation」要钉的核心。
/// </para>
/// </remarks>
public sealed class SdkSessionCoordinator
{
    /// <summary>本服务在宿主上下文上的服务名。</summary>
    public const string ServiceName = "sdk.sessionCoordinator";

    private readonly Lock _gate = new();
    private readonly Dictionary<string, SdkSessionRecord> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task<SdkSessionRecord>> _creations = new(StringComparer.Ordinal);

    private SdkSessionCoordinator()
    {
    }

    /// <summary>取（或建）这个上下文上的会话表。</summary>
    /// <param name="ctx">宿主上下文。</param>
    /// <returns>挂好的表；同一上下文重复调用返回同一个实例。</returns>
    /// <remarks>
    /// <b>⚠️ 幂等。</b>与 <see cref="SdkDisposers.Attach"/> 同一条理由：装配点可能被造不止一次，
    /// 每次建新表会让「我创建在 A、shutdown 从 B 排空」成为一种能编译的状态。
    /// </remarks>
    public static SdkSessionCoordinator Attach(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        if (ctx.Get<SdkSessionCoordinator>(ServiceName, strict: false) is { } attached)
        {
            return attached;
        }

        var table = new SdkSessionCoordinator();
        _ = ctx.Provide(ServiceName, table);
        return table;
    }

    /// <summary>表里有没有这条已建成的会话。</summary>
    public bool Has(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        lock (_gate)
        {
            return _sessions.ContainsKey(sessionId);
        }
    }

    /// <summary>取已建成的会话记录；没有时 <see langword="null"/>。</summary>
    public SdkSessionRecord? Find(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        lock (_gate)
        {
            return _sessions.GetValueOrDefault(sessionId);
        }
    }

    /// <summary>正在创建中的会话数（供判据观察并发合并与清表）。</summary>
    public int PendingCount
    {
        get
        {
            lock (_gate)
            {
                return _creations.Count;
            }
        }
    }

    /// <summary>
    /// 取或创建一条会话；同一 id 的并发调用共享同一个任务。
    /// </summary>
    /// <param name="sessionId">线上的 sessionId。</param>
    /// <param name="route">握手时确定的路由。</param>
    /// <param name="creator">真正造代理的实现。</param>
    /// <returns>已建成的记录；调用之间引用相等。</returns>
    /// <remarks>
    /// <b>⚠️ 先查建成表、再查在建表、最后才开创建</b>，顺序与上游
    /// <c>getOrCreateSession</c> 逐字对应。三步都在同一把锁里完成，
    /// 否则两个并发调用会各自开一次创建。
    /// </remarks>
    public Task<SdkSessionRecord> GetOrCreateAsync(
        string sessionId, SdkInitializeRoute route, ISdkSessionCreator creator)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(creator);

        TaskCompletionSource<SdkSessionRecord> completion;
        lock (_gate)
        {
            if (_sessions.TryGetValue(sessionId, out var existing))
            {
                return Task.FromResult(existing);
            }

            if (_creations.TryGetValue(sessionId, out var pending))
            {
                return pending;
            }

            completion = new TaskCompletionSource<SdkSessionRecord>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _creations.Add(sessionId, completion.Task);
        }

        // ⚠️ 在锁外启动：造代理会 await 宿主工厂，不能把锁带过异步边界。
        _ = RunCreationAsync(sessionId, route, creator, completion);
        return completion.Task;
    }

    private async Task RunCreationAsync(
        string sessionId,
        SdkInitializeRoute route,
        ISdkSessionCreator creator,
        TaskCompletionSource<SdkSessionRecord> completion)
    {
        try
        {
            var handle = await creator.CreateAsync(sessionId, route).ConfigureAwait(false);
            var record = new SdkSessionRecord(handle, null);
            lock (_gate)
            {
                _sessions[sessionId] = record;
            }

            completion.TrySetResult(record);
        }
        catch (Exception error)
        {
            completion.TrySetException(error);
        }
        finally
        {
            // ⚠️ 成功与失败两条支都清（上游 .then 的两个回调）。
            lock (_gate)
            {
                _creations.Remove(sessionId);
            }
        }
    }

    /// <summary>
    /// 等所有在建会话落定，并清空在建表（上游 <c>performShutdown</c> 的第 ① 步）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 等价 <c>Promise.allSettled</c>：</b>一条失败不打断其余；失败不在这一层抛，
    /// 交给 <c>shutdown</c> 的失败聚合统一处理（上游同样不在这里读结果）。
    /// </remarks>
    public async Task WaitForCreationsAsync()
    {
        Task<SdkSessionRecord>[] pending;
        lock (_gate)
        {
            pending = [.. _creations.Values];
        }

        foreach (var creation in pending)
        {
            try
            {
                await creation.ConfigureAwait(false);
            }
            catch
            {
                // allSettled：吞掉这一条，继续等下一条。
            }
        }

        lock (_gate)
        {
            _creations.Clear();
        }
    }

    /// <summary>
    /// 取出并清空建成的会话表（上游 <c>performShutdown</c> 的第 ② 步）。
    /// </summary>
    /// <returns>按进入顺序的记录集合。</returns>
    public IReadOnlyList<SdkSessionRecord> TakeRecords()
    {
        lock (_gate)
        {
            var records = _sessions.Values.ToArray();
            _sessions.Clear();
            return records;
        }
    }
}
