using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Session;

// `Dsh.Session` 既是命名空间又是该命名空间里的类名，模式匹配里必须用别名消歧（CS0118）。
using SessionEntity = Dsh.Session.Session;

namespace Dsh.Sdk;

/// <summary>
/// 一条**还没有被耐久终点表示**的活失败（上游 <c>SessionRecord.failure</c> 的那个值）。
/// </summary>
/// <param name="Error">失败本身，原样保留（上游 <c>readonly error: unknown</c>）。</param>
/// <param name="AtOffset">
/// 失败浮现时那条会话日志的**长度**（上游 <c>agent.session.seq</c>）。
/// 它不是失败事件的序号，而是"下一条事件将会拿到的序号"——这个区别是
/// 「终点能不能清除它」唯一的分辨点，见 <see cref="SdkWaitFailureTable.Represented"/>。
/// </param>
public sealed record SdkWaitFailure(Exception Error, SessionLogOffset AtOffset);

/// <summary>
/// 上游 <c>packages/sdk/server/src/server.ts:39-41</c> 的 <c>SessionRecord.failure</c>
/// 那一格：**最近一条还没有被后续耐久终点取代的活失败**。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 它为什么必须是一张表，而不是"有错就抛"。</b> 一次失败有两种命运，而它们在
/// <c>agent/error</c> 发出**那一刻**还分不出来：
/// ① 普通错误回合——驱动器先发 <c>agent/error</c>、再在 <c>finally</c> 里提交 <c>turn/end</c>，
/// 于是这次失败**已经被写进耐久日志**了，客户端读日志就能看到它，<c>wait</c> 不该再抛一遍；
/// ② 没有耐久终点的失败（<c>turn/start</c> 提交失败、<c>turn/end</c> 提交失败、
/// 或者终点发布期间才浮现的失败）——日志里没有任何一条记录说"这一回合以错误收口"，
/// <c>wait</c> 若不抛，客户端就**永远看不到它**。
/// 分辨这两者的唯一依据是"失败之后有没有一条序号够大的 <c>turn/end</c>"，
/// 而那需要**先记下来、再等终点来清**。这就是这张表存在的全部理由。
/// </para>
/// <para>
/// <b>⚠️ <c>atOffset</c> 取的是"日志长度"而不是"失败事件的序号"。</b> 上游写的是
/// <c>atOffset: agent.session.seq</c>，而 <c>Session.seq</c> 的定义是
/// <em>"The next event's sequence number — always the log length"</em>。
/// 于是清除条件 <c>event.seq &gt;= atOffset</c> 恰好表达"这条终点**是这次失败之后**
/// 提交的"——包括"紧接着提交的那一条"（它的序号正好等于失败时的日志长度）。
/// 若误取失败事件的序号，正常错误回合的 <c>turn/end</c> 会因为序号相等而被判成"不够大"，
/// 于是每一个普通错误回合都会在 <c>wait</c> 上多抛一次（重复上报）。
/// </para>
/// <para>
/// <b>⚠️ 归属用引用相等，不是 id 相等。</b> 上游写入前判 <c>record?.handle.agent !== agent</c>、
/// 清除前判 <c>record?.handle.agent.session === session</c>——两处都是 <c>===</c>。
/// 这条约束的实际作用是"**未被本服务拥有的后代代理**的失败不许算到根上"：
/// 一条子会话的失败进不了根会话的记录，因为它的 session 不是记录里的那个对象。
/// 本仓照抄引用相等（<c>ReferenceEquals</c>），用 <c>AgentRegistry</c> 里的活条目当
/// "记录里那个代理"——这正是上游 <c>record.handle.agent</c> 的等价物。
/// </para>
/// <para>
/// <b>⚠️ 服务缺席时返回"没有失败"，而不是抛。</b> <see cref="AgentRegistry"/> 没挂上时
/// 本表记不下任何东西（写入口的前置条件不成立），这与上游"<c>sessions</c> 表是空的、
/// 于是每个 <c>agent/error</c> 都走 <c>record?.handle.agent !== agent</c> 那一支返回"
/// 是同一个后果。形状差见 <c>N031</c>。
/// </para>
/// </remarks>
public sealed class SdkWaitFailureTable
{
    /// <summary>本表在宿主上下文上的服务名。</summary>
    public const string ServiceName = "sdk.waitFailures";

    private readonly Context _ctx;

    /// <summary>
    /// 读写都上锁：`wait` 在自己的异步续体里读，而 <c>agent/error</c> 与
    /// <c>session/event</c> 在提交线程上写。上游是单线程事件循环，没有这一层；
    /// 本仓有，所以必须显式加——不加的症状是"偶发地漏抛一次失败"，
    /// 而那正是本片要消灭的东西。
    /// </summary>
    private readonly Lock _gate = new();

    private readonly Dictionary<string, SdkWaitFailure> _failures = new(StringComparer.Ordinal);

    private SdkWaitFailureTable(Context ctx) => _ctx = ctx;

    /// <summary>
    /// 把本表挂到宿主上下文：登记服务、订阅 <c>agent/error</c> 与 <c>session/event</c>。
    /// </summary>
    /// <param name="ctx">代理与会话事件所在的宿主上下文。</param>
    /// <returns>挂好的表；同一个上下文重复调用返回**同一个**实例。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 幂等。</b> 上游那张表是服务器构造函数里的一个字段，天然只有一份；
    /// 本仓的挂载点是 <see cref="AgentRegistrySessionDirectory"/> 的构造函数，
    /// 而它可能被造不止一次（宿主装配根一次、判据里再单独造一次）。
    /// 重复订阅会让同一次失败被写两遍——结果一样，但那是运气不是设计，
    /// 所以这里用"已登记就复用"把它变成明确的只有一份。
    /// </para>
    /// <para>
    /// <b>订阅归 <paramref name="ctx"/> 的 fiber 所有</b>，上下文卸载时一起摘掉——
    /// 这与上游把五条订阅塞进 <c>disposers</c>、shutdown 时统一排空是同一件事，
    /// 只是本仓的回收边界是 fiber 而不是 <c>shutdown()</c>（后者仍是 <c>N020</c> 的 gap）。
    /// </para>
    /// </remarks>
    public static SdkWaitFailureTable Attach(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        if (ctx.Get<SdkWaitFailureTable>(ServiceName, strict: false) is { } attached)
        {
            return attached;
        }

        var table = new SdkWaitFailureTable(ctx);

        // ⚠️ 先登记服务、再订阅：订阅回调里可能立刻就要读表（`session/event` 的
        //    重入场景），服务晚一步登记会让那次回调拿到一张"还没挂上的表"。
        _ = ctx.Provide(ServiceName, table);

        // ⚠️ 这两条订阅是**本层自己挂的**，所以要进待排空集合（上游把五条订阅
        //    全塞进 `this.disposers`，shutdown 时统一 `pop` 掉）。不登记的话
        //    `shutdown` 之后 `agent/error`／`session/event` 仍会写这张表——
        //    表还在、只是没人读了，那是最难发现的一类泄漏。
        var disposers = SdkDisposers.Attach(ctx);

        disposers.Track(ctx.On(AgentEventNames.Error, args =>
        {
            // `AgentEvents.EmitError` 只塞一个强类型载荷；认不出的形状按上游「没有意见」跳过。
            if (args.Length < 1 || args[0] is not AgentErrorPayload payload)
            {
                return null;
            }

            table.Record(payload.Agent, payload.Error);
            return null;
        }));

        disposers.Track(ctx.On(SessionStore.EventEvent, args =>
        {
            // `session/flush` / `session/disposed` 只带 {Session}；认不出的形状静默跳过。
            if (args.Length < 2
                || args[0] is not SessionEntity session
                || args[1] is not SessionEvent @event)
            {
                return null;
            }

            table.Represented(session, @event);
            return null;
        }));

        return table;
    }

    /// <summary>
    /// 记下一条活失败（上游 <c>agent/error</c> 那一格）。
    /// </summary>
    /// <param name="agent">报出这次失败的代理。</param>
    /// <param name="error">失败本身，原样保存。</param>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 只有"本服务拥有的那个代理实例"的失败才进表。</b> 上游写的是
    /// <c>const record = this.sessions.get(agent.session.id); if (record?.handle.agent !== agent) return</c>。
    /// 半句 <c>record?</c> 挡的是"这条会话根本不归本服务"（后代代理的子会话就是这种），
    /// 半句 <c>!==</c> 挡的是"归本服务，但报错的不是记录里那个实例"（被换掉之后又来报到的旧代理）。
    /// 本仓用注册表的 <c>Get</c> 当 <c>record.handle.agent</c>：注册表里当前那条
    /// **不是**这个实例时，同样返回。
    /// </para>
    /// <para>
    /// <b>⚠️ 覆盖而不是追加。</b> 上游是 <c>record.failure = { ... }</c>。
    /// 一个回合里可以出不止一次错（<c>step</c> 失败后 <c>turn/end</c> 又失败），
    /// 表里只留**最后那条**——因为 <c>wait</c> 只抛一个异常，而上游选的是最新那个。
    /// </para>
    /// </remarks>
    public void Record(IAgent agent, Exception error)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(error);

        try
        {
            if (!ReferenceEquals(OwnerOf(agent.Session.Id), agent))
            {
                return;
            }

            // ⚠️ `agent.Session.Seq` 是**日志长度**，不是任何一条事件的序号。
            //    见类型文档里关于 `atOffset` 的那一段——这是本表唯一容易被写错的一格。
            var failure = new SdkWaitFailure(error, agent.Session.Seq);
            lock (_gate)
            {
                _failures[agent.Session.Id.ToString()] = failure;
            }
        }
        catch (ObjectDisposedException)
        {
            // 会话在报错与登记之间被拆掉：没有可观察的后果（那条会话不会再被 wait 到）。
        }
    }

    /// <summary>
    /// 一条耐久终点提交了：若它足够新，就把之前那条失败清掉（上游 <c>session/event</c> 那一格）。
    /// </summary>
    /// <param name="session">刚刚提交事件的会话。</param>
    /// <param name="event">刚提交的那条事件。</param>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 三个条件缺一不可</b>，逐个对着上游
    /// <c>event.type === 'turn/end' &amp;&amp; record?.handle.agent.session === session
    /// &amp;&amp; record.failure !== undefined &amp;&amp; event.seq &gt;= record.failure.atOffset</c>：
    /// </para>
    /// <list type="number">
    /// <item><description>
    /// <b>类型必须是 <c>turn/end</c>。</b> 只有回合终点代表"这一回合有结论了"；
    /// <c>step/end</c> 不算——一个回合里可以有好多步，某一步结束不代表整回合收口。
    /// </description></item>
    /// <item><description>
    /// <b>会话必须是记录里那个代理驱动的那个。</b> 用引用相等，理由见 <see cref="Record"/>：
    /// 一条**别的**会话的 <c>turn/end</c> 不许清掉这条会话的失败。
    /// </description></item>
    /// <item><description>
    /// <b><c>event.seq &gt;= atOffset</c>。</b> 判的是"这条终点是失败**之后**提交的"。
    /// 正常错误回合里，<c>turn/end</c> 紧跟在 <c>agent/error</c> 之后提交，
    /// 它的序号正好等于失败时的日志长度 ⇒ 相等成立 ⇒ 清除。
    /// 而"在终点发布期间才浮现的失败"（上游 <c>wait.spec.ts</c> 专有一格）此时
    /// <c>atOffset</c> 已经比该终点的序号大 1 ⇒ 不成立 ⇒ 保留。
    /// </description></item>
    /// </list>
    /// </remarks>
    public void Represented(SessionEntity session, SessionEvent @event)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(@event);

        if (!string.Equals(@event.Type, SessionEventTypes.TurnEnd, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            // 上游 `record?.handle.agent.session === session`：那条记录里的代理，
            // 它驱动的会话必须**就是**刚提交事件的这个对象。
            if (OwnerOf(session.Id)?.Session is not { } owned || !ReferenceEquals(owned, session))
            {
                return;
            }

            lock (_gate)
            {
                if (_failures.TryGetValue(session.Id.ToString(), out var failure)
                    && @event.Seq.Value >= failure.AtOffset.Value)
                {
                    _failures.Remove(session.Id.ToString());
                }
            }
        }
        catch (ObjectDisposedException)
        {
            // 同 Record：会话已经没了，没有可观察的后果。
        }
    }

    /// <summary>这条会话当前挂着的那条活失败；没有时 <see langword="null"/>。</summary>
    /// <param name="sessionId">线上的 `sessionId` 字符串。</param>
    /// <returns>失败本身（原样那个异常），或 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sessionId"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>⚠️ 读是**非消费性**的。</b> 上游 <c>wait</c> 里是
    /// <c>if (rec.failure !== undefined) throw rec.failure.error</c>——抛完不清。
    /// 于是"同一个失败再 wait 一次还会抛"，直到一条足够新的 <c>turn/end</c> 把它取代。
    /// 把它做成"取走即清"会让第一次抛之后的第二次 wait 静默成功——
    /// 而那正是上游判据 <c>wait.spec.ts:209</c> 要防的（它在 <c>rejects</c> 之后
    /// 靠一次成功回合才让 <c>wait</c> 变成 <c>resolves</c>）。
    /// </remarks>
    public Exception? Find(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);

        lock (_gate)
        {
            return _failures.TryGetValue(sessionId, out var failure) ? failure.Error : null;
        }
    }

    /// <summary>这条会话 id 当前登记的失败副本（诊断用；判据读它来钉 <c>atOffset</c>）。</summary>
    /// <param name="sessionId">线上的 `sessionId` 字符串。</param>
    /// <returns>失败记录；没有时为 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sessionId"/> 为 <see langword="null"/>。</exception>
    public SdkWaitFailure? Inspect(string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);

        lock (_gate)
        {
            return _failures.TryGetValue(sessionId, out var failure) ? failure : null;
        }
    }

    /// <summary>
    /// 上游 <c>record.handle.agent</c> 的等价物：注册表里这条会话当前的那个活代理。
    /// </summary>
    /// <param name="id">会话 id。</param>
    /// <returns>活代理；注册表缺席或表里没有这一条时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 每次都当场查，不缓存。</b> 与 <see cref="AgentRegistrySessionDirectory"/> 同一条
    /// 理由：缓存会让"代理被换掉"这件事在表里不可见，于是旧实例的失败会一直算在新实例头上。
    /// </remarks>
    private IAgent? OwnerOf(SessionId id) =>
        _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)?.Get(id);
}
