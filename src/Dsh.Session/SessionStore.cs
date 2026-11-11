namespace Dsh.Session;

using System.Runtime.CompilerServices;
using Dsh.Cordis;
using Dsh.Cosmokit;
using Dsh.Scope;

/// <summary>会话 fork 被拒绝的稳定码（上游 <c>SessionForkErrorCode</c>）。</summary>
public enum SessionForkErrorCode
{
    /// <summary>源会话在当前存储里不存在。</summary>
    SessionNotFound,

    /// <summary>给的是一个同 id 的对象，但它不是存储里那个活实例。</summary>
    SessionNotLive,

    /// <summary>子会话 id 已经被占用。</summary>
    SessionAlreadyExists,

    /// <summary>请求的 fork 边界不在源会话的日志里，或不是一个连续序号。</summary>
    InvalidBoundary,
}

/// <summary>带稳定码的 fork 拒绝（上游 <c>SessionForkError</c>）。</summary>
/// <remarks>
/// <b>为什么要一个专用异常类型。</b> 调用方（agent 工厂、`/fork` 命令、子 agent 派生）
/// 需要区分"源没了"（该重开一个）、"源是旧的"（该换成活实例）、"id 撞了"（该换 id）
/// 与"边界不合法"（该改调用参数）。四件事的补救办法完全不同，而它们的消息文本不是契约。
/// </remarks>
public sealed class SessionForkError : Exception
{
    /// <summary>造一个 fork 拒绝。</summary>
    /// <param name="message">给人看的原因。</param>
    /// <param name="code">稳定码。</param>
    public SessionForkError(string message, SessionForkErrorCode code)
        : base(message) => Code = code;

    /// <summary>稳定码。</summary>
    public SessionForkErrorCode Code { get; }
}

/// <summary>创建会话时可以附上的存储元数据（上游 <c>CreateSessionOptions.meta</c>）。</summary>
/// <remarks>
/// <para>
/// <b>十三个上游校验里有九个在本仓由类型系统承担。</b> 上游的 <c>meta</c> 是
/// <c>unknown</c> 形状的对象，于是它要逐字段检查 <c>typeof</c>：<c>cwd</c> 是字符串、
/// <c>parentSession</c> 是字符串、<c>isSeeded</c> 是布尔、<c>origin</c> 只有
/// <c>'subagent'</c> 一个合法值、<c>agentPreset</c> 是字符串。<see cref="SessionCreationMeta"/>
/// 把这四件事写成了字段类型，于是那九条运行期检查在这里根本表达不出来
/// （`C118`）。运行期只剩三条真的能违规的：<see cref="CreatedAt"/> 与
/// <see cref="DelegationDepth"/> 的"非负安全整数"，以及 <see cref="Cwd"/> 的"绝对路径"。
/// </para>
/// <para>
/// <b>"绝对路径"这条不是形式主义。</b> 存储后端按 <c>cwd</c> 给会话分目录；一个相对路径
/// 会让同一个会话在不同工作目录下落到不同目录里，而两边都不会报错。
/// 判据在 <see cref="SessionHeaderRules"/>（`NodePaths.IsAbsolute`，按平台选表）。
/// </para>
/// </remarks>
public sealed record SessionCreationMeta
{
    /// <summary>创建会话时的绝对工作目录（如果有）。</summary>
    public string? Cwd { get; init; }

    /// <summary>这个会话是从哪个会话 fork 出来的（种子血缘）。</summary>
    public SessionId? ParentSession { get; init; }

    /// <summary>创建时刻；缺席时由存储填当前时间。</summary>
    public long? CreatedAt { get; init; }

    /// <summary>这个会话是否含有一段 fork 继承来的事件前缀。</summary>
    public bool? IsSeeded { get; init; }

    /// <summary>是否为子 agent 而建（上游 <c>origin: 'subagent'</c>）。</summary>
    public bool IsSubagentOrigin { get; init; }

    /// <summary>委派深度：顶层会话缺席（视为零）。</summary>
    public long? DelegationDepth { get; init; }

    /// <summary>这个会话的 agent 由哪个预设组合出来。</summary>
    public string? AgentPreset { get; init; }
}

/// <summary>创建一个会话的选项（上游 <c>CreateSessionOptions</c>）。</summary>
public sealed record CreateSessionOptions
{
    /// <summary>构造期就带着的重放或 fork 历史。</summary>
    /// <remarks>
    /// 造出来的会话会把它**复制**进自己的日志（外壳层面，见 `C115`）。
    /// 只给重放历史**不**等于"这是 fork 的续篇"——那件事由
    /// <see cref="SessionCreationMeta.IsSeeded"/> 说。
    /// </remarks>
    public IReadOnlyList<SessionEvent>? Seed { get; init; }

    /// <summary><see cref="SessionCreationMeta.IsSeeded"/> 为真时，fork 继承前缀的确切长度。</summary>
    public SessionLogOffset? InheritedEventCount { get; init; }

    /// <summary>发布之前读一次的存储元数据。</summary>
    public SessionCreationMeta? Meta { get; init; }
}

/// <summary>恢复一个已落盘会话的选项（上游 <c>RestoredSessionOptions</c>）。</summary>
/// <remarks>
/// <b>它与 <see cref="CreateSessionOptions"/> 的区别是"所有权"而不是"内容"。</b>
/// 这两条路上的 <c>seed</c> 已经被读取器独占（或深冻结过），所以可以直接采纳、
/// 不再复制一遍；而 <c>meta</c> 直接就是那个已经过迁移链的
/// <see cref="SessionHeader"/>，不需要从散字段拼出来。
/// </remarks>
public sealed record RestoredSessionOptions
{
    /// <summary>独立持有或已深冻结的事件。</summary>
    public required IReadOnlyList<SessionEvent> Seed { get; init; }

    /// <summary>独立持有的存储元数据。</summary>
    public required SessionHeader Meta { get; init; }

    /// <summary>从存储解出来的 fork 继承前缀确切长度。</summary>
    public required SessionLogOffset InheritedEventCount { get; init; }

    /// <summary>种子事件的别名状态。</summary>
    public required SessionSeedEventState EventState { get; init; }
}

/// <summary>内存会话存储（<c>ctx.sessions</c>，上游 <c>SessionStore</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这里刻意不实现持久化。</b> agent 生命周期会给每个已发布会话挂一个日志写入器
/// （订阅 <c>session/event</c>、在 <c>session/flush</c> 上收尾）；不经过那条生命周期的会话
/// 什么也不落盘。存储只管"谁活着、谁看得见、什么时候发布"。
/// </para>
/// <para>
/// <b>调用方上下文是显式参数，不是隐式的 <c>this.ctx</c>。</b> 上游的 <c>Service</c> 被
/// 属性访问时返回一个代理，于是 <c>this.ctx</c> 自动是**访问者**的上下文——
/// <c>create()</c> 的 effect 因此挂在调用方的 fiber 上，调用方卸载就会话摘除。
/// 本仓没有属性访问拦截（`C001`/`C037`），所以 <see cref="Create"/> / <see cref="Prepare"/> /
/// <see cref="Enter"/> / <see cref="RegisterMessageProjection"/> 都多一个
/// <c>caller</c> 参数，缺省是存储自己的上下文。**漏传它的后果是静默的**：
/// 会话会挂在存储的 fiber 上，于是"插件卸载了但会话还在、事件还在往监听器里送"。
/// </para>
/// <para>
/// <b>非线程安全。</b> 与上游一致（Node 单线程）。真并发下"同一 id 两个 create"必须由调用方串行化。
/// </para>
/// </remarks>
public sealed class SessionStore
{
    /// <summary>服务名（<c>ctx.get('sessions')</c>）。</summary>
    public const string ServiceName = "sessions";

    /// <summary>创建公告事件名。</summary>
    public const string CreatedEvent = "session/created";

    /// <summary>成对销毁事件名。</summary>
    public const string DisposedEvent = "session/disposed";

    /// <summary>追加之后的通知事件名。</summary>
    public const string EventEvent = "session/event";

    /// <summary>可等待的持久化检查点事件名。</summary>
    public const string FlushEvent = "session/flush";

    /// <summary>作为 cordis 插件加载：造一个存储并注册成 <c>sessions</c> 服务。</summary>
    public static readonly Plugin Plugin =
        new(static (ctx, _) =>
        {
            _ = new SessionStore(ctx);
            return Effect.None.Instance;
        }, ServiceName);

    /// <summary>
    /// 会话对象 → 它挂在哪一次生命周期上。<b>模块级、跨存储</b>。
    /// </summary>
    /// <remarks>
    /// <b>为什么不能每个存储一份。</b> 上游注释说得很直白：一个会话对象同时挂到两个存储上
    /// 必须被拒，否则后挂的那次会覆盖发布钩子，而先挂的那个 detach 之后会去删别人的条目。
    /// 每存储一份的表看不见另一个存储里的挂接，这条判据就失效了。
    /// 用弱表是因为它是"会话对象上的隐藏字段"，不该延长会话的生命。
    /// </remarks>
    private static readonly ConditionalWeakTable<Session, SessionEntry> Attachments = new();

    private readonly Context _ctx;
    private readonly Dictionary<SessionId, SessionEntry> _byId = [];
    private readonly List<SessionEntry> _order = [];

    /// <summary>条目表（<see cref="_byId"/> ＋ <see cref="_order"/> ＋ <see cref="Attachments"/>）的锁。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游没有这把锁，因为它是单线程的（<c>C360</c>）。</b> 同一处原子的"查表 ＋ 写入"
    /// 在 JS 里成立（中间没有 await），在 .NET 里只对同一个线程成立。而并发是真的：
    /// 两个消费者同时在一个 id 上创建代理时，两次 <see cref="Enter"/> 会同时走到这里——
    /// 上游那件事的语义是"最后那次 enter 仲裁，输的那个回滚"，本仓没有锁时它变成
    /// <see cref="InvalidOperationException"/>（"non-concurrent collections"）或者更糟：
    /// 两 <c>Add</c> 都成功、同 id 两个条目。
    /// </para>
    /// <para>
    /// <b>锁里只放容器操作。</b> 公告与追加（<see cref="Announce"/>、<see cref="Append"/> 那条路）
    /// 会调用用户监听器，那些必须在锁外——监听器里重入存储是合法的。
    /// </para>
    /// </remarks>
    private readonly Lock _storeGate = new();
    private readonly List<ISessionMessageProjection> _projections = [];
    private long _counter;

    /// <summary>构造存储并把自己注册成 <c>sessions</c> 服务。</summary>
    /// <param name="ctx">挂载上下文；服务的生命周期跟着它的 fiber。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// 上游在 <c>Service</c> 的构造函数里 <c>super(ctx, 'sessions')</c> 完成同一件事，
    /// 另外还用 <c>ctx.inject(['typert'])</c> 注册了一条 <c>session</c> 查找器。
    /// 那条查找器属于 RPC 表面（`C081`），本仓没有 typert 协议，所以这里没有对应物（`C119`）。
    /// </remarks>
    public SessionStore(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        _ctx = ctx;
        ctx.Provide(ServiceName, this);
    }

    /// <summary>借来的消息解释器定义，按注册序；注册的 fiber 卸载即撤下。</summary>
    /// <remarks>**借来的**：调用方不该改这个列表，也不该指望它是一份快照。</remarks>
    public IReadOnlyList<ISessionMessageProjection> MessageProjections => _projections;

    /// <summary>注册一个事件解释器，作用于活创建、恢复与 fork 三条路。</summary>
    /// <param name="projection">事件所属插件拥有的纯定义。</param>
    /// <param name="caller">注册方上下文（决定这条贡献挂在哪根 fiber 上）；缺省是存储自己的。</param>
    /// <returns>fiber 拥有的销毁句柄。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="projection"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">已经有另一个定义占了这个事件类型。</exception>
    /// <remarks>
    /// <b>查重发生在当前贡献里，而不是在 fiber 装载之后。</b> 上游先 <c>some(...)</c> 再
    /// <c>ctx.effect</c>；顺序反过来会让"重复注册"在两次装载之间有一段两者共存的时间，
    /// 而解释器是"同一类型只能有一个"，共存期间派生出来的消息谁说了算没有定义。
    /// </remarks>
    public IEffectHandle RegisterMessageProjection(
        ISessionMessageProjection projection,
        Context? caller = null)
    {
        ArgumentNullException.ThrowIfNull(projection);

        if (_projections.Any(item => item.Type == projection.Type))
        {
            throw new InvalidOperationException(
                $"session message projection \"{projection.Type}\" is already registered");
        }

        return (caller ?? _ctx).Effect(
            () =>
            {
                _projections.Add(projection);
                return new Effect.Disposer(() =>
                {
                    _projections.Remove(projection);
                    return ValueTask.CompletedTask;
                });
            },
            "sessions.registerMessageProjection()");
    }

    // ── 创建 ────────────────────────────────────────────────────────────────

    /// <summary>创建一个归调用方 fiber 所有的会话。</summary>
    /// <param name="caller">调用方上下文；缺省是存储自己的。**漏传会让会话挂错 fiber**。</param>
    /// <param name="id">会话 id；缺省由存储铸 <c>session-&lt;n&gt;</c>。</param>
    /// <param name="options">种子事件与创建元数据。</param>
    /// <returns>已经进入存储并公告过的活会话。</returns>
    /// <exception cref="InvalidOperationException">同 id 已存在，或头字段非法。</exception>
    /// <remarks>
    /// <para>
    /// <b>顺序是"进入 → 挂清理 → 公告"，不是"进入 → 公告"。</b> 上游把清理条目
    /// <c>yield</c> 在公告之前，于是那条抛错的 <c>session/created</c> 监听器会让 cordis
    /// 跑掉已经 yield 的清理——挂载被回滚，而不是留下一条没人认领的存储条目。
    /// 本仓的 <see cref="Context.Effect"/> 一次性返回清理条目（没有"先 yield、后继续说"这条路），
    /// 所以那条回滚显式写在下面：公告抛错时先 <c>detach()</c> 再重抛。
    /// </para>
    /// <para>
    /// <b>不要用这个方法创建"必须与 agent 循环按序拆除"的会话。</b> 那种场合要把会话生命周期
    /// 折进 agent 自己的那一个 effect（<see cref="Prepare"/> + <see cref="Enter"/> +
    /// <see cref="Announce"/>），否则两者是兄弟 effect，卸载时并发跑，发布钩子会在
    /// 循环的收尾事件提交之前就被摘掉——那几条事件直接消失。
    /// </para>
    /// </remarks>
    public Session Create(
        Context? caller = null,
        SessionId? id = null,
        CreateSessionOptions? options = null)
    {
        var owner = caller ?? _ctx;
        var session = Prepare(caller, id, options);

        // **顺序是"进入 → 登记清理 → 公告"，三段都不能动。**
        // 上游把那条清理 `yield` 在公告之前，于是公告期间发生的卸载（创建监听器把 owner
        // 卸掉）能找到它、把它跑掉。本仓的 effect 体必须一次返回，做不到"yield 之后继续说"，
        // 所以登记清理这一步单独一次 `Effect`，公告挪到它后面。
        var detach = Enter(session, caller);
        IEffectHandle? handle = null;

        try
        {
            handle = owner.Effect(
                () => new Effect.Disposer(() =>
                {
                    detach();
                    return ValueTask.CompletedTask;
                }),
                "sessions.create()");

            Announce(session);
        }
        catch (Exception)
        {
            // 公告抛错 → 回滚；登记本身抛错（owner 的 fiber 已失效）→ 连挂载一起撤掉，
            // 因为登录式地"进入"已经做过了。
            if (handle is null)
            {
                detach();
            }
            else
            {
                handle.Dispose();
            }

            throw;
        }

        return session;
    }

    /// <summary>造一个会话但**不**进入存储（校验 id 与 <c>cwd</c>，构造头）。</summary>
    /// <param name="caller">调用方上下文（决定消息解释器的借用来源）；缺省是存储自己的。</param>
    /// <param name="id">会话 id；缺省由存储铸 <c>session-&lt;n&gt;</c>。</param>
    /// <param name="options">种子事件与创建元数据。</param>
    /// <returns>造好但还没进存储的会话。</returns>
    /// <exception cref="InvalidOperationException">同 id 已存在，或头字段非法（见 <see cref="SessionHeaderRules"/>）。</exception>
    public Session Prepare(
        Context? caller = null,
        SessionId? id = null,
        CreateSessionOptions? options = null) =>
        Prepare(caller, id, options, restored: null);

    /// <summary>从已落盘的存储值恢复一个会话，同样**不**进入存储。</summary>
    /// <param name="caller">调用方上下文；缺省是存储自己的。</param>
    /// <param name="id">会话 id；缺省由存储铸 <c>session-&lt;n&gt;</c>。</param>
    /// <param name="options">独占的种子事件、头与继承长度。</param>
    /// <returns>恢复出来但还没进存储的会话。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">同 id 已存在，或头字段非法。</exception>
    public Session Prepare(Context? caller, SessionId? id, RestoredSessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return Prepare(caller, id, create: null, restored: options);
    }

    private Session Prepare(
        Context? caller,
        SessionId? id,
        CreateSessionOptions? create,
        RestoredSessionOptions? restored)
    {
        _ = caller ?? _ctx;

        var sessionId = id ?? MintId();

        lock (_storeGate)
        {
            if (_byId.ContainsKey(sessionId))
            {
                throw new InvalidOperationException($"session \"{sessionId}\" already exists");
            }
        }

        if (restored is not null)
        {
            return Session.FromRestore(
                sessionId,
                restored.Seed,
                restored.Meta,
                restored.InheritedEventCount,
                restored.EventState,
                _projections);
        }

        var header = BuildHeader(sessionId, create?.Meta);

        return Session.Create(
            sessionId,
            create?.Seed,
            header,
            create?.InheritedEventCount,
            _projections);
    }

    private SessionId MintId()
    {
        // 上游是一个 do/while：计数器只增，撞上了就再试。**不能**改成"从当前条数开始"——
        // 中间被 detach 掉的 id 会被复用，而旧 id 可能还活在别处的日志里。
        SessionId candidate;
        do
        {
            // 计数器本身也要原子：两个线程同时铸 id 会铸出同一个值，而上游的 do/while
            // 保证"铸出来的 id 只增不复用"。
            candidate = new SessionId("session-" + JsNumbers.Format(Interlocked.Increment(ref _counter)));
            lock (_storeGate)
            {
                if (!_byId.ContainsKey(candidate))
                {
                    break;
                }
            }
        }
        while (true);

        return candidate;
    }

    private static SessionHeader BuildHeader(SessionId id, SessionCreationMeta? meta)
    {
        // 缺省字段**不写入**而不是写成空值：上游用条件展开
        // （`...meta?.cwd === undefined ? {} : { cwd }`），于是"没有 cwd"与"cwd 是空串"
        // 在落盘字节上是两件不同的事。
        var header = new SessionHeader
        {
            Id = id,
            CreatedAt = meta?.CreatedAt ?? SessionHeaderRules.Now(),
            IsSeeded = meta?.IsSeeded ?? false,
        };

        if (meta is null)
        {
            return header;
        }

        return header with
        {
            Cwd = meta.Cwd,
            ParentSession = meta.ParentSession,
            IsSubagentOrigin = meta.IsSubagentOrigin,
            DelegationDepth = meta.DelegationDepth,
            AgentPreset = meta.AgentPreset,
        };
    }

    // ── 生命周期 ────────────────────────────────────────────────────────────

    /// <summary>把一个 <see cref="Prepare"/> 过的会话接进存储，并挂上发布钩子。</summary>
    /// <param name="session">还没进存储的会话。</param>
    /// <param name="caller">调用方上下文（成为发布分发上下文）；缺省是存储自己的。</param>
    /// <returns>卸载动作（发布钩子 + 存储条目）。**不公告**，公告是 <see cref="Announce"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="session"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">同 id 已是活条目，或这个对象已经挂在某个存储上。</exception>
    /// <remarks>
    /// <para>
    /// <b>这里要重新查一次 id 冲突。</b> <see cref="Prepare"/> 与 <see cref="Enter"/> 都是公开的
    /// 跨包原语，调用方可以在两者之间插任意动作（甚至插另一个 <see cref="Create"/>）。
    /// 一个过期的 prepared 会话绝不能覆盖同 id 的活条目——它稍后的卸载会把**真会话**删掉。
    /// </para>
    /// <para>
    /// <b>卸载是从这个动作开始的单次能力。</b> 重复调用只生效一次：第二次调用不该能打扰
    /// 后来同 id 的另一条生命周期。
    /// </para>
    /// </remarks>
    public Action Enter(Session session, Context? caller = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        var id = session.Id;

        // 载体键来自**发起这次 enter 的调用方作用域**（上游 `agent.ctx.sessions.enter(session)`
        // 的等价物），而不是会话 id、也不是存储自己被造出来的那一层。工厂传进来的
        // agent ctx 与 `agent/created` 的载体键是同一个 agent，于是 setup 里那两个监听器
        // 都听得见；只被该作用域及其祖先里的监听器看见，更深一层仍不命中。
        var carrier = ScopedCarrier.Target(
            session,
            caller is null ? null : ScopeGraph.Of(caller));

        var entry = new SessionEntry
        {
            Id = id,
            Session = session,
            Carrier = carrier,
            EmitCtx = caller ?? _ctx,
            Detach = DetachEntered,
            Log = Warn,
        };

        // 查表与写入在同一把锁里：两个线程同时造同一个 id 时，中间那一格就是
        // "两条同 id 的活条目"或者一次和真因无关的容器异常（C360）。
        lock (_storeGate)
        {
            if (_byId.ContainsKey(id))
            {
                throw new InvalidOperationException($"session \"{id}\" already exists");
            }

            if (Attachments.TryGetValue(session, out _))
            {
                throw new InvalidOperationException($"session \"{id}\" is already attached to a store");
            }

            _byId[id] = entry;
            _order.Add(entry);
            Attachments.Add(session, entry);
        }

        session.Publication = entry;

        var entered = true;
        return () =>
        {
            if (!entered)
            {
                return;
            }

            entered = false;

            // 生命周期监听器可能握着"更晚才卸"的能力。同步的创建公告或追加发布还没退出时，
            // 条目与它的发布钩子都要继续活着，等那个边界退出再发布成对的销毁边。
            if (entry.Announcing || entry.Appending)
            {
                entry.DetachRequested = true;
                return;
            }

            entry.Detach(entry);
        };
    }

    /// <summary>摘掉一个确切的已进入会话；公告过的话补发成对的销毁边。</summary>
    private void DetachEntered(SessionEntry entry)
    {
        entry.DetachRequested = false;

        // 一个过期的卸载能力不能删掉后来同 id 的生命周期的条目与存储。
        lock (_storeGate)
        {
            if (!_byId.TryGetValue(entry.Id, out var current) || !ReferenceEquals(current, entry))
            {
                return;
            }

            _byId.Remove(entry.Id);
            _order.Remove(entry);
            Attachments.Remove(entry.Session);
        }

        // 发布钩子跟着条目一起消失：不摘它，摘掉之后的追加还会往监听器里送。
        entry.Session.Publication = null;

        if (entry.Announced)
        {
            EmitDisposed(entry);
        }

        // 落点点亮放在**最后**：等到它的调用方看到的是"条目已经真的不在了"，
        // 而不是"正在被摘"。
        _ = entry.Detached.TrySetResult();
    }

    /// <summary>为一个 <see cref="Enter"/> 过的会话公告 <c>session/created</c>，只公告一次。</summary>
    /// <param name="session">已进入的会话。</param>
    /// <exception cref="ArgumentNullException"><paramref name="session"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">会话不活，或已经公告过（含创建监听器里的重入）。</exception>
    /// <remarks>
    /// <para>
    /// <b>先标记、再分发。</b> cordis 的分发可能送给了前面几个监听器之后才抛错；回滚时仍要
    /// 把这次"部分创建"与销毁配对。先标记之后，监听器也不可能递归地造出第二条生命周期边。
    /// </para>
    /// <para>
    /// <b>同步抛出会外溢并否决发布</b>（那是设计：创建监听器有权拒绝）；但一个 <c>async</c>
    /// 监听器返回的任务上的拒绝已经太晚、回滚不了了，所以它被观察下来、记一条警告，
    /// 而不是变成一个没人接的异常。
    /// </para>
    /// </remarks>
    public void Announce(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);

        var entry = LiveEntryFor(session);
        if (entry.Announced || entry.Announcing)
        {
            throw new InvalidOperationException($"session \"{entry.Id}\" was already announced");
        }

        entry.Announced = true;

        // 解析与调用用两个数组：`internal/dispatch` 的观察者能改它拿到的那个，
        // 而监听器必须看见原本要发的那个（上游 spec 有一条就钉这个）。
        var resolveArgs = new object?[] { session };
        var invokeArgs = new object?[] { session };

        entry.Announcing = true;
        try
        {
            var callbacks = entry.Dispatch(CreatedEvent, DispatchMode.Emit, resolveArgs);
            foreach (var callback in callbacks)
            {
                var returned = callback(invokeArgs);
                Observe(
                    returned,
                    $"session \"{entry.Id}\": {CreatedEvent} listener rejected: ");
            }
        }
        finally
        {
            entry.Announcing = false;
            if (entry.DetachRequested && !entry.Appending)
            {
                entry.Detach(entry);
            }
        }
    }

    /// <summary>发布成对的销毁通知，逐个监听器吞掉失败。</summary>
    /// <param name="entry">正在离开存储的条目。</param>
    /// <remarks>
    /// 整体只有一条出路是"记录并继续"：销毁是拆卸的最后一步，这里再抛错只会让调用方
    /// 拿到一个**已经摘掉**的存储里关于别的会话的异常。
    /// </remarks>
    private void EmitDisposed(SessionEntry entry)
    {
        var resolveArgs = new object?[] { entry.Session };
        var invokeArgs = new object?[] { entry.Session };

        try
        {
            var callbacks = entry.Dispatch(DisposedEvent, DispatchMode.Emit, resolveArgs);
            foreach (var callback in callbacks)
            {
                try
                {
                    var returned = callback(invokeArgs);
                    Observe(returned, $"session \"{entry.Id}\": {DisposedEvent} listener rejected: ");
                }
                catch (Exception error)
                {
                    Warn($"session \"{entry.Id}\": {DisposedEvent} listener threw: {Describe(error)}");
                }
            }
        }
        catch (Exception error)
        {
            // 解析（也就是 `internal/dispatch` 观察者）自己抛了：一条监听器也没跑到，
            // 而且这时条目已经摘掉了——只能记下来，不能往回滚。
            Warn($"session \"{entry.Id}\": {DisposedEvent} dispatch threw: {Describe(error)}");
        }
    }

    // ── 持久化检查点 ────────────────────────────────────────────────────────

    /// <summary>为 <paramref name="session"/> 分发可等待的 <c>session/flush</c> 检查点。</summary>
    /// <param name="session">缓冲事件必须落到持久存储的会话。</param>
    /// <returns>是否至少有一个持久化监听器参与（在全部监听器都成功结束之后）。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="session"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">会话不活。</exception>
    /// <remarks>
    /// <para>
    /// <b>这是 flush 的唯一入口。</b> 存储握着进入时捕获的载体，所以调用方（检查点策略的
    /// 每次请求屏障、空闲检查点、拆卸时的排空、读存储之前先自己 flush 的消费者）
    /// 都必须走这里，而不是自己发一个裸的并行分发——一个所有者、一种拼法。
    /// </para>
    /// <para>
    /// <b>"全部跑完，再抛第一个失败的"顺序不能换。</b> 先抛会让排在后面的监听器根本跑不到，
    /// 而它们可能正在做"把已缓冲的事件写完"这种收尾——那等于丢数据。
    /// 并发也是契约：上游把所有回调先同步调起来再等，所以一个慢监听器不会推迟别人开始。
    /// </para>
    /// </remarks>
    public async Task<bool> FlushAsync(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);

        var entry = LiveEntryFor(session);
        var resolveArgs = new object?[] { session };
        var invokeArgs = new object?[] { session };
        var callbacks = entry.Dispatch(FlushEvent, DispatchMode.Parallel, resolveArgs);

        if (callbacks.Count == 0)
        {
            return false;
        }

        // 先把每一个都**同步**调起来（失败也先收成一条已失败的任务），再一起等：
        // 这样"谁先开始"不受前一个有多慢影响，与上游 `Promise.allSettled(map(...))` 一致。
        var slots = new Task[callbacks.Count];
        for (var index = 0; index < callbacks.Count; index++)
        {
            var callback = callbacks[index];
            try
            {
                slots[index] = ToTask(callback(invokeArgs));
            }
            catch (Exception error)
            {
                // 保留监听器抛出的**原值**：flush 是调用方自己的失败边界，
                // 而监听器抛什么它就得看见什么（上游连非 Error 的值也原样透出）。
                slots[index] = Task.FromException(error);
            }
        }

        try
        {
            await Task.WhenAll(slots).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 逐个取回原因，避免把 AggregateException 套两层。
        }

        foreach (var slot in slots)
        {
            if (slot.IsFaulted)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo
                    .Capture(slot.Exception!.InnerException ?? slot.Exception)
                    .Throw();
            }
        }

        return true;
    }

    // ── 读取 ────────────────────────────────────────────────────────────────

    /// <summary>按 id 查一个活会话。</summary>
    /// <param name="id">要查的会话 id。</param>
    /// <returns>会话；没有这个 id 的活会话时为 <see langword="null"/>。</returns>
    /// <summary>等到某个会话的条目真的被摘掉（已摘则立刻完成）。</summary>
    /// <param name="session">会话。</param>
    /// <returns>摘除完成。</returns>
    /// <remarks>
    /// <b>这是"卸载已落地"的唯一稳定落点。</b> 用例等它，而不是等 fiber 的拆除任务或轮询存储——
    /// 判据（这里是"条目被摘掉"）发生在哪一段，就要等哪一段。
    /// </remarks>
    internal Task WhenDetachedAsync(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_storeGate)
        {
            return _byId.TryGetValue(session.Id, out var entry) ? entry.Detached.Task : Task.CompletedTask;
        }
    }

    public Session? Get(SessionId id)
    {
        lock (_storeGate)
        {
            return _byId.TryGetValue(id, out var entry) ? entry.Session : null;
        }
    }

    /// <summary>所有活会话，按创建序。</summary>
    /// <returns>一份新列表；改它不影响存储。</returns>
    public IReadOnlyList<Session> List()
    {
        lock (_storeGate)
        {
            return [.. _order.Select(entry => entry.Session)];
        }
    }

    /// <summary>读一个会话的确切活条目；分离的或只是 prepared 的对象会被拒。</summary>
    /// <param name="session">要查的会话。</param>
    /// <returns>它的存储条目。</returns>
    /// <exception cref="InvalidOperationException">会话不活。</exception>
    private SessionEntry LiveEntryFor(Session session)
    {
        lock (_storeGate)
        {
            if (Attachments.TryGetValue(session, out var entry)
                && _byId.TryGetValue(entry.Id, out var current)
                && ReferenceEquals(current, entry))
            {
                return entry;
            }
        }

        throw new InvalidOperationException($"session \"{session.Id}\" is not live in this store");
    }

    // ── fork ────────────────────────────────────────────────────────────────

    /// <summary>从一个活源会话的确切前缀造一个活子会话。</summary>
    /// <param name="source">活的源会话对象。</param>
    /// <param name="boundary">含端点的源事件序号；缺省是源当前最后一条。</param>
    /// <param name="childSessionId">子会话 id；缺省走存储的 id 策略。</param>
    /// <param name="caller">调用方上下文；缺省是存储自己的。</param>
    /// <returns>造出来的活子会话。</returns>
    /// <exception cref="SessionForkError">源不活、id 已存在，或边界不合法。</exception>
    public Session Fork(
        Session source,
        SessionSeq? boundary = null,
        SessionId? childSessionId = null,
        Context? caller = null)
    {
        ArgumentNullException.ThrowIfNull(source);

        return ForkCore(source, boundary, childSessionId, caller);
    }

    /// <summary>按 id 从一个活源会话的确切前缀造一个活子会话。</summary>
    /// <param name="source">活的源会话 id。</param>
    /// <param name="boundary">含端点的源事件序号；缺省是源当前最后一条。</param>
    /// <param name="childSessionId">子会话 id；缺省走存储的 id 策略。</param>
    /// <param name="caller">调用方上下文；缺省是存储自己的。</param>
    /// <returns>造出来的活子会话。</returns>
    /// <exception cref="SessionForkError">源不存在、id 已存在，或边界不合法。</exception>
    private Session ForkCore(
        object source,
        SessionSeq? boundary,
        SessionId? childSessionId,
        Context? caller)
    {
        if (childSessionId is { } requested && Get(requested) is not null)
        {
            throw new SessionForkError(
                $"session \"{requested}\" already exists",
                SessionForkErrorCode.SessionAlreadyExists);
        }

        var liveSource = ResolveForkSource(source);
        var events = liveSource.SnapshotEvents();
        var resolved = ForkBoundary(liveSource.Id, events, boundary);
        var seed = resolved is null ? [] : SessionForkSeed.Build(events, resolved.Value);

        // **继承长度只数复制过来的源事件**，不含为关闭未闭合尾部而合成的收尾事件。
        // 把那几条算进去会把继承切点往后挪一格，于是"哪些事件属于祖先"在重启后改变。
        var inherited = new SessionLogOffset(resolved is null ? 0 : resolved.Value.Value + 1);

        return Create(caller, childSessionId, new CreateSessionOptions
        {
            Seed = seed,
            InheritedEventCount = inherited,
            Meta = new SessionCreationMeta
            {
                Cwd = liveSource.Header.Cwd,
                ParentSession = liveSource.Id,
                IsSeeded = true,
            },
        });
    }

    /// <summary>按 id fork：源必须存在。</summary>
    /// <param name="source">活的源会话 id。</param>
    /// <param name="boundary">含端点的源事件序号；缺省是源当前最后一条。</param>
    /// <param name="childSessionId">子会话 id；缺省走存储的 id 策略。</param>
    /// <param name="caller">调用方上下文；缺省是存储自己的。</param>
    /// <returns>造出来的活子会话。</returns>
    /// <exception cref="SessionForkError">源不存在、id 已存在，或边界不合法。</exception>
    /// <remarks>
    /// 上游是 <c>SessionForkSource = Session | SessionId</c> 一个联合类型、一个方法；
    /// 本仓写成两个重载（联合类型在这里只会变成"运行时 <c>is</c> 判断"），
    /// 但两条路最后都落到同一个 <see cref="ForkCore"/>，语义没有分叉。
    /// </remarks>
    public Session Fork(
        SessionId source,
        SessionSeq? boundary = null,
        SessionId? childSessionId = null,
        Context? caller = null) =>
        ForkCore(source, boundary, childSessionId, caller);

    /// <summary>解析并校验一个 fork 的边界。</summary>
    /// <param name="sessionId">源会话 id（只用于消息）。</param>
    /// <param name="events">源的完整事件序列。</param>
    /// <param name="requested">请求的边界；<see langword="null"/> 表示"源当前最后一条"。</param>
    /// <returns>含端点的边界；源为空且没指定边界时为 <see langword="null"/>。</returns>
    /// <exception cref="SessionForkError">边界不存在或不连续。</exception>
    /// <remarks>
    /// <b>上游还有一条"必须是非负安全整数"的判据，本仓表达不出来。</b>
    /// <see cref="SessionSeq"/> 的构造函数已经把这条钉在类型上（负值抛、超 <c>2^53-1</c> 抛），
    /// 于是走到这里的边界一定是合法整数——那一条分支在这里不可达，也就没有对应测试
    /// （`C120`）。<b>"不存在"与"不连续"两条仍然可达，都要测。</b>
    /// </remarks>
    private static SessionSeq? ForkBoundary(
        SessionId sessionId,
        IReadOnlyList<SessionEvent> events,
        SessionSeq? requested)
    {
        var lastEvent = events.Count == 0 ? null : events[^1];
        SessionSeq boundary;

        if (requested is { } explicitBoundary)
        {
            boundary = explicitBoundary;
        }
        else
        {
            if (lastEvent is null)
            {
                return null;
            }

            boundary = lastEvent.Seq;
        }

        if (boundary.Value >= events.Count)
        {
            var lastSeq = lastEvent is null ? "none" : lastEvent.Seq.ToString();
            throw new SessionForkError(
                $"fork boundary {boundary} does not exist in session \"{sessionId}\" (last seq: {lastSeq})",
                SessionForkErrorCode.InvalidBoundary);
        }

        if (events[(int)boundary.Value].Seq != boundary)
        {
            throw new SessionForkError(
                $"fork boundary {boundary} does not match a contiguous event seq in session \"{sessionId}\"",
                SessionForkErrorCode.InvalidBoundary);
        }

        return boundary;
    }

    /// <summary>解析 fork 源：必须存在，且若是对象必须是存储里那个活实例。</summary>
    /// <param name="source">源（会话对象或它的 id）。</param>
    /// <returns>活的源会话。</returns>
    /// <exception cref="SessionForkError">不存在，或给的是同 id 的另一个对象。</exception>
    private Session ResolveForkSource(object source)
    {
        if (source is SessionId id)
        {
            return Get(id) ?? throw new SessionForkError(
                $"session \"{id}\" not found",
                SessionForkErrorCode.SessionNotFound);
        }

        var session = (Session)source;
        var live = Get(session.Id);
        if (live is null)
        {
            throw new SessionForkError(
                $"session \"{session.Id}\" not found",
                SessionForkErrorCode.SessionNotFound);
        }

        if (!ReferenceEquals(live, session))
        {
            // 同 id 的另一个对象（比如恢复出来的一份拷贝）不能当源：它的日志可能比活的那个旧，
            // 于是 fork 出来的子会话会缺一段——而它看起来完全正常。
            throw new SessionForkError(
                $"session \"{session.Id}\" is not the live store instance",
                SessionForkErrorCode.SessionNotLive);
        }

        return session;
    }

    // ── 诊断 ────────────────────────────────────────────────────────────────

    private void Warn(string message) => _ctx.Logger.Log(LogLevel.Warning, message);

    /// <summary>把异常渲染成一段诊断文本。</summary>
    /// <remarks>
    /// 上游写的是 <c>String(error)</c>，在 JS 里得到 <c>"Error: 消息"</c>。本仓得到
    /// <c>"InvalidOperationException: 消息"</c>——类型名换了，消息没换（`C121`）。
    /// </remarks>
    private static string Describe(Exception error) => $"{error.GetType().Name}: {error.Message}";

    /// <summary>观察一个监听器返回值上的失败：它已经太晚、回滚不了，只能记下来。</summary>
    /// <param name="returned">监听器返回值。</param>
    /// <param name="prefix">警告前缀（不含异常文本）。</param>
    private void Observe(object? returned, string prefix)
    {
        var task = ToTask(returned);
        if (task.IsCompletedSuccessfully)
        {
            return;
        }

        // 同步完成（多半是已失败）时立刻记一条：这样"观察"这件事在调用点就完成了，
        // 不需要调用方再排一次微任务去等它。
        _ = task.ContinueWith(
            failed => Warn(prefix + Describe(failed.Exception!.InnerException ?? failed.Exception!)),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static Task ToTask(object? returned) => returned switch
    {
        null => Task.CompletedTask,
        Task task => task,
        ValueTask valueTask => valueTask.AsTask(),
        _ => Task.CompletedTask,
    };

    /// <summary>一个确切存储条目的全部可变生命周期状态（上游 <c>SessionEntry</c>）。</summary>
    private sealed class SessionEntry : ISessionPublication
    {
        public required SessionId Id { get; init; }

        public required Session Session { get; init; }

        public required ScopedCarrier Carrier { get; init; }

        public required Context EmitCtx { get; init; }

        /// <summary>摘掉这个条目；由存储填成 <c>DetachEntered</c>。</summary>
        public required Action<SessionEntry> Detach { get; init; }

        /// <summary>"这个条目被摘掉了"这件事本身，供测试与调用方等待。</summary>
        /// <remarks>
        /// <b>为什么要这个落点。</b> 卸载是"请求 → 消费 → 摘除"三段，中间跨了
        /// <c>Announce</c> 的 <c>finally</c> 与 append 提交之后两个消费点，以及 fiber 的异步拆除。
        /// 想在上一层等（fiber 的 <c>Inertia</c>、或者轮询）都**只是等别人的转述**：
        /// 实测 `await Inertia` 13 轮里仍会红 1 次。判据是"条目被摘掉"，那就等这件事本身。
        /// </remarks>
        public TaskCompletionSource Detached { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Announced { get; set; }

        public bool Announcing { get; set; }

        public bool DetachRequested { get; set; }

        /// <summary>当前是否正在"接纳并发布"的边界里（由 <c>Session</c> 读写）。</summary>
        public bool Appending { get; set; }

        /// <summary>记一条警告（由存储注入，取它的 logger）。</summary>
        public required Action<string> Log { get; init; }

        bool ISessionPublication.Announcing => Announcing;

        bool ISessionPublication.DetachRequested => DetachRequested;

        void ISessionPublication.Detach() => Detach(this);

        /// <summary>以本条目捕获的载体为过滤器解析一次分发的监听器。</summary>
        /// <param name="name">事件名。</param>
        /// <param name="mode">分发模式。</param>
        /// <param name="resolveArgs">交给解析（以及 <c>internal/dispatch</c>）的参数。</param>
        /// <returns>监听器快照。</returns>
        public IReadOnlyList<EventCallback> Dispatch(
            string name,
            DispatchMode mode,
            object?[] resolveArgs) =>
            EmitCtx.Filtered(Carrier.Admits).ResolveListeners(mode, name, resolveArgs);

        public IReadOnlyList<Func<object?>> ResolveEventCallbacks(SessionEvent evt)
        {
            var resolveArgs = new object?[] { Session, evt };
            var callbacks = Dispatch(EventEvent, DispatchMode.Emit, resolveArgs);
            if (callbacks.Count == 0)
            {
                return [];
            }

            // 调用用**另一个数组**：解析那一份会被 `internal/dispatch` 的观察者拿到手，
            // 而它有权改它（上游 spec 有一条就测"改了解析那份不能改到监听器看见的"）。
            var invokeArgs = new object?[] { Session, evt };
            var snapshot = new List<Func<object?>>(callbacks.Count);
            foreach (var callback in callbacks)
            {
                snapshot.Add(() => callback(invokeArgs));
            }

            return snapshot;
        }

        public void InvokeEventObservers(SessionEvent evt, IReadOnlyList<Func<object?>> callbacks)
        {
            _ = evt;

            foreach (var callback in callbacks)
            {
                try
                {
                    var returned = callback();
                    ObserveRejection(returned);
                }
                catch (Exception error)
                {
                    // 提交点之后的观察者失败一律吞掉：事件已经进了日志，把它变回失败
                    // 只会让调用方以为"没记上"。
                    Log($"session \"{Id}\": {EventEvent} listener threw: {Describe(error)}");
                }
            }
        }

        private void ObserveRejection(object? returned)
        {
            var task = ToTask(returned);
            if (task.IsCompletedSuccessfully)
            {
                return;
            }

            _ = task.ContinueWith(
                failed => Log(
                    $"session \"{Id}\": {EventEvent} listener rejected: "
                    + Describe(failed.Exception!.InnerException ?? failed.Exception!)),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }
}
