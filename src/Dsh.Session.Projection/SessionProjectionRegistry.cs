namespace Dsh.Session.Projection;

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Schema;

/// <summary>
/// <c>ctx.sessionProjections</c>：投影单元表与它的驱动（上游 <c>SessionProjectionRegistry</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>服务订阅一次 <c>session/event</c>，之后每条已提交事件都过每个已注册单元的 <c>apply</c>
/// （活驱动）。</b> 状态引用变了才算"变了"；视图只在"变了 ＋ 有监听器"时计算，
/// 通知只在**原始视图结果**按 <see cref="ProjectionIdentity.Same"/> 变了时发出。
/// </para>
/// <para>
/// <b>cell 是惰性建立的。</b> 三种情况都靠惰性：单元在事件流过之后才注册、会话比注册表还老、
/// 以及 <c>hydrate</c> 之后的一次普通读。首次触碰（事件或读）时把 <c>init</c> 折过整个内存日志。
/// </para>
/// <para>
/// <b>注册是 effect</b>：销毁**注册时递进来的那条 fiber**（或调用返回的 disposer）会让这个键
/// 从后续驱动与快照里消失，客户端读到的是"这个能力不存在"。这正是 HMR/插件卸载该有的语义。
/// </para>
/// <para>
/// <b>同一个键可以有 N 个注册者，按引用计数共享一个单元。</b> 上游为它写了一整段理由：
/// 一个 agent preset 里同一个工具包会被挂 N 次，于是 N 个会话在同一个键上各注册一次；
/// 没有计数的话第一个注册者会独占 disposer，它的会话一结束就把投影从**别的**会话上摘掉。
/// </para>
/// <para>
/// <b>⚠️ 本仓用 <c>TryGetState</c> 而不是"返回 <c>null</c> 表示没注册"。</b>
/// 上游 <c>stateOf</c> 返回 <c>undefined</c> 表示键没注册，而 <c>null</c> 本身是合法状态
/// （整值单元在空日志上的状态就是 <c>null</c>）。C# 里两者都是 <see langword="null"/>，
/// 分不开 ⇒ 用 <c>out</c> 布尔承载"在不在"这一位（`C233`）。
/// </para>
/// </remarks>
public sealed class SessionProjectionRegistry
{
    /// <summary>服务名（<c>ctx.get('sessionProjections')</c>）。</summary>
    public const string ServiceName = "sessionProjections";

    /// <summary>作为 cordis 插件加载：造一个注册表并注册成 <c>sessionProjections</c> 服务。</summary>
    public static readonly Plugin Plugin =
        new(static (ctx, _) =>
        {
            _ = new SessionProjectionRegistry(ctx);
            return Effect.None.Instance;
        }, ServiceName);

    private readonly Context _ctx;
    private readonly Dictionary<string, Registration> _registrations = new(StringComparer.Ordinal);
    private readonly List<ProjectionChangeListener> _listeners = [];

    /// <summary>构造注册表、把自己注册成服务，并接上两条会话事件。</summary>
    /// <param name="ctx">挂载上下文；服务的生命周期跟着它的 fiber。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    public SessionProjectionRegistry(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        _ctx = ctx;
        ctx.Provide(ServiceName, this);

        ctx.On(SessionStore.CreatedEvent, args =>
        {
            OnSessionCreated((Session)args[0]!);
            return null;
        });
        ctx.On(SessionStore.EventEvent, args =>
        {
            Drive((Session)args[0]!, (SessionEvent)args[1]!);
            return null;
        });
    }

    /// <summary>注册一个域单元；返回的 disposer 精确地撤销这一次注册。</summary>
    /// <param name="unit">单元定义。</param>
    /// <param name="caller">
    /// 这次注册归谁的 fiber。为空时归注册表自己的 fiber——那样插件的 fiber 卸载了、键还留着，
    /// 于是"卸载一个域插件"不会让它的能力从快照里消失。
    /// </param>
    /// <returns>这次注册的清理动作。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="unit"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="unit"/> 的 <see cref="ProjectionUnit.StateVersion"/> 不是非负整数，
    /// 或同一个键已按另一个版本注册过。
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>版本校验在 effect 之外，共享校验在 effect 之内。</b> 上游就是这么摆的：版本是参数错误，
    /// 连一次 effect 都不该建；而"键已被占"是运行期竞争，它发生在 effect 体里，
    /// 于是失败时 cordis 回滚这次 effect 已经收集的清理（这里是"还没有"）。
    /// </para>
    /// <para>
    /// <b>⚠️ effect 必须挂在 <paramref name="caller"/> 上，不是无条件挂在 <c>_ctx</c> 上。</b>
    /// 上游的 <c>this.ctx.effect(...)</c> 之所以有效，是因为 cordis 的服务是**按访问它的上下文重绑**的
    /// （<c>inner.sessionProjections.register(...)</c> 里的 <c>this.ctx</c> 是 <c>inner</c>）。
    /// 本仓没有那层重绑，调用方只能自己把上下文递进来——形式与
    /// <c>SessionStore.Create(Context? caller = null)</c> 一致。漏了这一格，症状是
    /// "卸载域插件之后键还在、客户端继续读到一个不该存在的值"（`C233`）。
    /// </para>
    /// </remarks>
    public Action Register(ProjectionUnit unit, Context? caller = null)
    {
        ArgumentNullException.ThrowIfNull(unit);

        if (unit.StateVersion < 0)
        {
            throw new InvalidOperationException(
                $"session projection {Quote(unit.Key)} stateVersion must be a non-negative integer, got {unit.StateVersion}");
        }

        var handle = (caller ?? _ctx).Effect(
            () =>
            {
                if (_registrations.TryGetValue(unit.Key, out var existing))
                {
                    if (existing.Unit.StateVersion != unit.StateVersion)
                    {
                        throw new InvalidOperationException(
                            $"session projection key {Quote(unit.Key)} is already registered at stateVersion " +
                            $"{existing.Unit.StateVersion}; refusing to share it with stateVersion {unit.StateVersion}");
                    }

                    existing.Refs += 1;
                }
                else
                {
                    _registrations[unit.Key] = new Registration(unit);
                }

                return (Effect)new Effect.Disposer(() =>
                {
                    Release(unit.Key);
                    return ValueTask.CompletedTask;
                });
            },
            "sessionProjections.register()");

        return () => handle.Dispose();
    }

    /// <summary>订阅变化通知；注册是一次 effect（跟着 <paramref name="caller"/> 的 fiber 走）。</summary>
    /// <param name="listener">监听器。</param>
    /// <param name="caller">这次订阅归谁的 fiber；为空时归注册表自己的。</param>
    /// <returns>精确地撤销这一次订阅的清理动作。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="listener"/> 为 <see langword="null"/>。</exception>
    public Action OnChanged(ProjectionChangeListener listener, Context? caller = null)
    {
        ArgumentNullException.ThrowIfNull(listener);

        var handle = (caller ?? _ctx).Effect(
            () =>
            {
                _listeners.Add(listener);
                return (Effect)new Effect.Disposer(() =>
                {
                    _listeners.Remove(listener);
                    return ValueTask.CompletedTask;
                });
            },
            "sessionProjections.onChanged()");

        return () => handle.Dispose();
    }

    /// <summary>读一个单元的当前宿主状态（会先把所有已注册单元物化到会话水位）。</summary>
    /// <param name="session">要读的会话。</param>
    /// <param name="key">已注册的单元键。</param>
    /// <param name="state">当前状态；键没注册时是 <see langword="null"/> 且返回 <see langword="false"/>。</param>
    /// <returns>这个键是否已注册。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="session"/> 或 <paramref name="key"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>返回值是活动的，调用方不许改它。</b> 上游原文 "The returned value is live; callers must not mutate it"。
    /// 想拿一份能改的副本就走 <see cref="Checkpoint"/>（它给的是深拷贝）。
    /// </remarks>
    public bool TryGetState(Session session, string key, out JsonNode? state)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(key);

        if (!_registrations.TryGetValue(key, out var registration))
        {
            state = null;
            return false;
        }

        MaterializeCells(session);
        state = CellFor(registration, session).State;
        return true;
    }

    /// <summary>取一个会话上每个已注册客户端单元的一致切口。</summary>
    /// <param name="session">要读的会话。</param>
    /// <param name="keys">可选的客户端视图子集；状态物化仍然是全量的。</param>
    /// <returns>快照；没有选中任何已注册客户端单元时 <c>Values</c> 为空。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="session"/> 为 <see langword="null"/>。</exception>
    public ProjectionSnapshot Snapshot(Session session, IReadOnlyCollection<string>? keys = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        MaterializeCells(session);
        foreach (var registration in _registrations.Values)
        {
            if (registration.Unit.Wire is null)
            {
                continue;
            }

            if (keys is not null && !keys.Contains(registration.Unit.Key))
            {
                continue;
            }

            values[registration.Unit.Key] = ViewCell(registration, CellFor(registration, session));
        }

        return new ProjectionSnapshot(CursorBefore(session.Seq), values);
    }

    /// <summary>只读已物化的客户端 cell，不折历史。</summary>
    /// <param name="session">已挂接的会话。</param>
    /// <param name="keys">可选的客户端键子集。</param>
    /// <returns>缓存里最低的公共切口；一个客户端 cell 都没有时返回 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="session"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>值可能落后于会话，所以它是提示而不是完整基线。</b> 这是取值阶梯的零成本一档：
    /// 已经算过的东西直接给，没算过的不算。上游用 <c>undefined</c> 表示"一个都没有"，
    /// 本仓用 <see langword="null"/>（`C233`）。
    /// </remarks>
    public ProjectionSnapshot? CachedSnapshot(Session session, IReadOnlyCollection<string>? keys = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        long? asOfSeq = null;
        foreach (var registration in _registrations.Values)
        {
            if (registration.Unit.Wire is null)
            {
                continue;
            }

            if (keys is not null && !keys.Contains(registration.Unit.Key))
            {
                continue;
            }

            if (!registration.Cells.TryGetValue(session, out var cell))
            {
                continue;
            }

            values[registration.Unit.Key] = ViewCell(registration, cell);
            if (asOfSeq is null || cell.ObservedSeq < asOfSeq)
            {
                asOfSeq = cell.ObservedSeq;
            }
        }

        return asOfSeq is null ? null : new ProjectionSnapshot(asOfSeq.Value, values);
    }

    /// <summary>一个会话上每个持久化单元的状态级检查点。</summary>
    /// <param name="session">要检查点的会话。</param>
    /// <returns>每个已注册键一行。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="session"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>每个 <c>Val</c> 都是脱离的深拷贝，绝不是活动 cell 的引用。</b> cell 是注册表的权威可变状态，
    /// 调用方如果拿到活动引用，就能通过它污染之后所有的快照与帧。状态是 JSON 纯值（单元契约），
    /// 所以 <see cref="JsonNode.DeepClone"/> 是全的。
    /// </remarks>
    public ProjectionCheckpoint Checkpoint(Session session)
    {
        ArgumentNullException.ThrowIfNull(session);

        var rows = new Dictionary<string, ProjectionCheckpointRow>(StringComparer.Ordinal);
        foreach (var registration in _registrations.Values)
        {
            var cell = CellFor(registration, session);
            rows[registration.Unit.Key] = new ProjectionCheckpointRow(
                registration.Unit.StateVersion,
                cell.ObservedSeq,
                cell.State?.DeepClone());
        }

        return new ProjectionCheckpoint(rows);
    }

    /// <summary>
    /// 还原时那次"读尾部"该从哪个偏移开始：比最低可用水位再低一条。
    /// </summary>
    /// <param name="checkpoint">某个会话的持久化行（可能过期、可能为空）。</param>
    /// <returns>
    /// 读存储日志后缀（<c>SessionHandle.read</c>）的起点偏移；
    /// 一个单元都没注册时返回 <see langword="null"/>（不需要读，还原反正只出空值）。
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="checkpoint"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>"再低一条"是载重的。</b> 尾部读回来之后要能证明存储日志还延伸到哪里，
    /// 于是 <c>restore</c> 才判得出"日志被崩溃修复截短到某行水位以下"这件事，
    /// 而不是把过期行当成当前值端上去：从锚点读回来的空尾部会让末端落在所有水位之下，
    /// 于是还原拒绝、改走整份重读。
    /// </para>
    /// <para>
    /// 行的可用性只看版本：版本对得上，它声称的事件数就拿来当需求；
    /// 行缺席或版本不符的键把地板拉到 <c>0</c>（这个键必须重折整份日志）。
    /// </para>
    /// </remarks>
    public SessionLogOffset? RestoreFloor(ProjectionCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);

        long? floor = null;
        foreach (var registration in _registrations.Values)
        {
            var row = checkpoint.Row(registration.Unit.Key);
            var need = row is not null && row.Ver == registration.Unit.StateVersion
                ? Math.Max(row.Seq + 1, 0)
                : 0;
            floor = floor is null ? need : Math.Min(floor.Value, need);
        }

        return floor is null ? null : new SessionLogOffset(Math.Max(floor.Value - 1, 0));
    }

    /// <summary>完全不读日志，只看一份检查点能给出哪些客户端视图。</summary>
    /// <param name="checkpoint">某个会话的持久化行（可能过期、可能为空）。</param>
    /// <param name="keys">可选的客户端可见键；<see langword="null"/> 表示全要。</param>
    /// <returns>每个"行可用"的键一个整值；一个都没有时是空表。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="checkpoint"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>读阶梯的零 I/O 那一级。</b> 值有多旧就有多旧，但**永远不会错**：行缺席、版本不符、
    /// 或状态自身不再通过 <c>stateSchema</c> 的键直接缺席——冷启动或列表型消费者把它当
    /// "还没准备好"，更全的那一级（<see cref="Restore"/>）会把它重折一遍。
    /// </para>
    /// <para>
    /// <b>状态校验失败要"跳过"，视图校验失败要"抛出"。</b> 前者是数据的事（磁盘上那行老了），
    /// 后者是代码的事（单元的视图写错了）——与 <see cref="Snapshot"/> 同一条分界，
    /// 而两种故障对消费者意味着完全不同的东西。
    /// </para>
    /// <para>
    /// <b>纯宿主单元不出现。</b> 它们的行照样在检查点里（写侧不看 <c>wire</c>），
    /// 但这一级只服务客户端可见的那半边。
    /// </para>
    /// </remarks>
    public IReadOnlyDictionary<string, JsonNode?> ViewCheckpoint(
        ProjectionCheckpoint checkpoint,
        IReadOnlyCollection<string>? keys = null)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);

        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var registration in _registrations.Values)
        {
            var wire = registration.Unit.Wire;
            if (wire is null)
            {
                continue;
            }

            if (keys is not null && !keys.Contains(registration.Unit.Key))
            {
                continue;
            }

            var row = checkpoint.Row(registration.Unit.Key);
            if (row is null || row.Ver != registration.Unit.StateVersion)
            {
                continue;
            }

            if (!TryParse(registration.Unit.StateSchema, row.Value, out var state))
            {
                continue;
            }

            values[registration.Unit.Key] = Parse(wire.ViewSchema, wire.View(state));
        }

        return values;
    }

    /// <summary>冷读：把每个持久化单元折过一段存储日志，能从检查点行起步的从行起步。</summary>
    /// <param name="checkpoint">某个会话的持久化行（可能过期、可能为空）。</param>
    /// <param name="events">存储里 <c>seq &gt;= baseSeq</c> 的事件，按序号递增。</param>
    /// <param name="baseSeq"><paramref name="events"/> 的起始序号。</param>
    /// <param name="header">被还原会话的不可变元数据。</param>
    /// <param name="inheritedEventCount">喂给单元初始化的 fork 继承前缀确切长度。</param>
    /// <returns>供给末端切点上的快照（含 <c>AsOfSeq</c>）与同一批刷新后的检查点行。</returns>
    /// <exception cref="ArgumentNullException">任一引用参数为空。</exception>
    /// <exception cref="InvalidOperationException">
    /// 行不可用却要从中途还原（<paramref name="baseSeq"/> 大于零）、跨过缺失的序号，
    /// 或可用行的状态不再通过 <c>stateSchema</c>。
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>一行的可用与否看三件事，缺一条就得从 <c>init</c> 重折：</b>版本对得上、
    /// 不早于 <c>baseSeq - 1</c>（否则它声称的水位在供给的事件之前，折进来会重复计数）、
    /// 不越过供给的末端（否则它声称的事件数超过了日志还剩下的量）。
    /// </para>
    /// <para>
    /// <b>要重折的键在 <paramref name="baseSeq"/> 大于零时不许静默重折，必须抛。</b>
    /// 从 <c>init</c> 重折只在整份日志上才成立：中途开始折等于把前缀丢了，
    /// 而丢前缀不会报错，只会给出一个偏小的值。抛出去让调用方改从 0 读
    /// （崩溃修复把日志截短到某行水位以下，就是这条路径唯一的真实触发点）。
    /// </para>
    /// <para>
    /// <b>序号必须逐条对上。</b> 供给的事件是"事后从磁盘读的一段"，中间少一条就意味着
    /// 那段日志不完整；不检查的话缺的那条事件被默默跳过，状态与水位却都往前走了。
    /// </para>
    /// <para>
    /// 刷新后的行 <b>不脱钩</b>（与 <see cref="Checkpoint"/> 相反）：它们只用于写回，
    /// 而且上游同样直接给出折叠中的那个状态对象——脱钩会在每次冷读上多抄一份整值。
    /// </para>
    /// </remarks>
    public ProjectionRestoreResult Restore(
        ProjectionCheckpoint checkpoint,
        IReadOnlyList<SessionEvent> events,
        SessionLogOffset baseSeq,
        SessionHeader header,
        SessionLogOffset inheritedEventCount) =>
        Restore(checkpoint, events, baseSeq, header, inheritedEventCount, null);

    public ProjectionRestoreResult Restore(
        ProjectionCheckpoint checkpoint,
        IReadOnlyList<SessionEvent> events,
        SessionLogOffset baseSeq,
        SessionHeader header,
        SessionLogOffset inheritedEventCount,
        IReadOnlyCollection<string>? keys)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(header);

        var endSeq = events.Count > 0 ? events[^1].Seq.Value : CursorBefore(baseSeq);
        var beforeBase = CursorBefore(baseSeq);
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        var refreshed = new Dictionary<string, ProjectionCheckpointRow>(StringComparer.Ordinal);

        foreach (var registration in _registrations.Values)
        {
            var unit = registration.Unit;
            if (keys is not null && !keys.Contains(unit.Key)) continue;
            var row = checkpoint.Row(unit.Key);
            var usable = row is not null
                && row.Ver == unit.StateVersion
                && row.Seq >= beforeBase
                && row.Seq <= endSeq;

            if (!usable && baseSeq.Value > 0)
            {
                throw new InvalidOperationException(
                    $"session projection {Quote(unit.Key)} cannot restore from seq {baseSeq.Value}: "
                    + "its checkpoint row is missing, version-mismatched, or beyond the supplied log end; "
                    + "re-read from seq 0");
            }

            var state = usable ? Parse(unit.StateSchema, row!.Value) : unit.Init(header, inheritedEventCount);
            var from = usable ? row!.Seq : beforeBase;

            // 起点是 `from` 之后那一条在 `events` 里的下标；行已覆盖整段时循环一次都不进。
            for (var index = from - baseSeq.Value + 1; index < events.Count; index++)
            {
                var expectedSeq = baseSeq.Value + index;
                var sessionEvent = events[(int)index];
                if (sessionEvent is null || sessionEvent.Seq.Value != expectedSeq)
                {
                    throw new InvalidOperationException(
                        $"session projection {Quote(unit.Key)} cannot restore across missing seq {expectedSeq}");
                }

                state = unit.Apply(state, sessionEvent);
            }

            if (unit.Wire is { } wire)
            {
                values[unit.Key] = Parse(wire.ViewSchema, wire.View(state));
            }

            refreshed[unit.Key] = new ProjectionCheckpointRow(unit.StateVersion, endSeq, state);
        }

        return new ProjectionRestoreResult(
            new ProjectionSnapshot(endSeq, values),
            new ProjectionCheckpoint(refreshed));
    }

    /// <summary>把一个精确切点上的状态装进准备好的会话；之后的活动读与驱动只推进后缀。</summary>
    /// <param name="session">拥有被还原日志前缀的那个准备好的会话。</param>
    /// <param name="checkpoint">这个会话生命周期的持久化行。</param>
    /// <param name="events">观察切点上的确切事件。</param>
    /// <param name="baseSeq">供给的第一条事件序号。</param>
    /// <returns>供给切点上的全部投影值。</returns>
    /// <exception cref="ArgumentNullException">任一引用参数为空。</exception>
    /// <remarks>
    /// <para>
    /// <b>先把"已经完整"这一档单独走掉。</b> 每个注册项的 cell 水位都已经等于末端时，
    /// 再折一遍是纯浪费——这一档只把客户端视图算出来。它也是"发布之后又 hydrate 一次"的路径：
    /// 此时 cell 是发布时建的，水位正好落在末端。
    /// </para>
    /// <para>
    /// <b>装载时不许把已经更靠前的 cell 退回去。</b> 冷读给出的是切点上的状态；如果某个 cell
    /// 的水位已经超过它（并发路径下发布先跑了一步），用旧状态覆盖就是**把值往回退**，
    /// 而"退回去"在日志里看不出任何痕迹——所以那一格直接跳过。
    /// </para>
    /// <para>
    /// 装进去的 cell 拿一份**空的视图缓冲**：上一格与当前格都是空，于是下一条真的变化
    /// 一定会通知（"装载出来的第一份视图"与"什么都没算过"是同一件事）。
    /// </para>
    /// </remarks>
    public ProjectionSnapshot Hydrate(
        Session session,
        ProjectionCheckpoint checkpoint,
        IReadOnlyList<SessionEvent> events,
        SessionLogOffset baseSeq)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(events);

        var endSeq = events.Count > 0 ? events[^1].Seq.Value : CursorBefore(baseSeq);

        var complete = true;
        foreach (var registration in _registrations.Values)
        {
            if (!registration.Cells.TryGetValue(session, out var current) || current.ObservedSeq != endSeq)
            {
                complete = false;
                break;
            }
        }

        if (complete)
        {
            var current = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
            foreach (var registration in _registrations.Values)
            {
                if (registration.Unit.Wire is null)
                {
                    continue;
                }

                _ = registration.Cells.TryGetValue(session, out var cell);
                current[registration.Unit.Key] = ViewCell(registration, cell!);
            }

            return new ProjectionSnapshot(endSeq, current);
        }

        var restored = Restore(checkpoint, events, baseSeq, session.Header, session.InheritedEventCount);
        foreach (var registration in _registrations.Values)
        {
            var row = restored.Checkpoint.Row(registration.Unit.Key);
            if (row is null)
            {
                continue;
            }

            if (registration.Cells.TryGetValue(session, out var cell) && cell.ObservedSeq > row.Seq)
            {
                continue;
            }

            registration.Cells.AddOrUpdate(session, new UnitCell(row.Value, row.Seq, new ViewBuffer()));
        }

        return restored.Snapshot;
    }

    /// <summary>把日志偏移换成它前面那个闭区间游标。</summary>
    /// <param name="offset">日志偏移（事件条数）。</param>
    /// <returns>游标；空日志是 <c>-1</c>。</returns>
    internal static long CursorBefore(SessionLogOffset offset) => offset.Value == 0 ? -1 : offset.Value - 1;

    /// <summary><c>session/created</c> 的处理：空日志会话直接物化一份初始状态。</summary>
    /// <param name="session">刚被公告的会话。</param>
    /// <remarks>
    /// <b>只对 <c>seq === 0</c> 的会话做这件事。</b> 有历史的会话（fork 恢复、持久化重开）
    /// 不走这条捷径——它们的第一次触碰会惰性折整份日志。差别在 <c>observedSeq</c> 的初值：
    /// 这里是 <c>-1</c>（"什么都没折过"），惰性路径是最后一条事件的序号。
    /// </remarks>
    private void OnSessionCreated(Session session)
    {
        if (session.Seq.Value != 0)
        {
            return;
        }

        foreach (var registration in _registrations.Values)
        {
            if (registration.Cells.TryGetValue(session, out _))
            {
                continue;
            }

            registration.Cells.Add(session, new UnitCell(
                registration.Unit.Init(session.Header, session.InheritedEventCount),
                -1,
                new ViewBuffer()));
        }
    }

    /// <summary>一条注册被释放：减计数，最后一个走的人把键连同它的 cell 一起摘掉。</summary>
    /// <param name="key">投影键。</param>
    private void Release(string key)
    {
        if (!_registrations.TryGetValue(key, out var registration))
        {
            return;
        }

        registration.Refs -= 1;
        if (registration.Refs == 0)
        {
            _registrations.Remove(key);
        }
    }

    /// <summary>把所有已注册单元的 cell 物化到会话当前游标。</summary>
    /// <param name="session">目标会话。</param>
    private void MaterializeCells(Session session)
    {
        foreach (var registration in _registrations.Values)
        {
            CellFor(registration, session);
        }
    }

    /// <summary>从 <c>init</c> 折一整串事件，产出一个停在这串末端的 cell。</summary>
    /// <param name="unit">单元。</param>
    /// <param name="header">会话不可变元数据。</param>
    /// <param name="inheritedEventCount">fork 继承前缀长度。</param>
    /// <param name="events">要折叠的事件。</param>
    /// <returns>新 cell。</returns>
    private static UnitCell BuildCell(
        ProjectionUnit unit,
        SessionHeader header,
        SessionLogOffset inheritedEventCount,
        IReadOnlyList<SessionEvent> events)
    {
        var state = unit.Init(header, inheritedEventCount);
        foreach (var sessionEvent in events)
        {
            state = unit.Apply(state, sessionEvent);
        }

        return new UnitCell(state, events.Count > 0 ? events[^1].Seq.Value : -1, new ViewBuffer());
    }

    /// <summary>读一个单元的 cell：没有就折整份内存日志建一个，有就推进到会话游标。</summary>
    /// <param name="registration">注册项。</param>
    /// <param name="session">会话。</param>
    /// <returns>cell。</returns>
    private UnitCell CellFor(Registration registration, Session session)
    {
        if (!registration.Cells.TryGetValue(session, out var cell))
        {
            cell = BuildCell(
                registration.Unit,
                session.Header,
                session.InheritedEventCount,
                session.SnapshotEvents());
            registration.Cells.Add(session, cell);
        }
        else
        {
            AdvanceCell(registration.Unit, cell, session, CursorBefore(session.Seq));
        }

        return cell;
    }

    /// <summary>把一个已有 cell 推进到某个游标为止。</summary>
    /// <param name="unit">单元。</param>
    /// <param name="cell">cell。</param>
    /// <param name="session">会话。</param>
    /// <param name="throughSeq">推到哪个游标（含）。</param>
    /// <exception cref="InvalidOperationException">中间缺了某条事件。</exception>
    private static void AdvanceCell(ProjectionUnit unit, UnitCell cell, Session session, long throughSeq)
    {
        if (cell.ObservedSeq >= throughSeq)
        {
            return;
        }

        for (var seq = cell.ObservedSeq + 1; seq <= throughSeq; seq++)
        {
            var sessionEvent = session.EventAt(new SessionSeq(seq));
            if (sessionEvent is null || sessionEvent.Seq.Value != seq)
            {
                throw new InvalidOperationException(
                    $"session projection {Quote(unit.Key)} cannot advance across missing seq {seq}");
            }

            var next = unit.Apply(cell.State, sessionEvent);
            if (!ProjectionIdentity.Same(next, cell.State))
            {
                cell.Views.Promote();
            }

            cell.State = next;
            cell.ObservedSeq = seq;
        }
    }

    /// <summary>活驱动：把一条已提交事件过每个单元，视图原始引用变了就发通知。</summary>
    /// <param name="session">会话。</param>
    /// <param name="sessionEvent">事件。</param>
    private void Drive(Session session, SessionEvent sessionEvent)
    {
        foreach (var registration in _registrations.Values)
        {
            var unit = registration.Unit;
            if (!registration.Cells.TryGetValue(session, out var cell))
            {
                // 中途才建：先把这条事件之前的历史折掉（seq 就是日志下标，前缀切片是精确的），
                // 再走下面同一道闸门。
                cell = BuildCell(
                    unit,
                    session.Header,
                    session.InheritedEventCount,
                    session.SnapshotEvents(new SessionLogOffset(0), new SessionLogOffset(sessionEvent.Seq.Value)));
                registration.Cells.Add(session, cell);
            }
            else
            {
                if (cell.ObservedSeq >= sessionEvent.Seq.Value)
                {
                    continue;
                }

                AdvanceCell(unit, cell, session, sessionEvent.Seq.Value == 0 ? -1 : sessionEvent.Seq.Value - 1);
            }

            var previousState = cell.State;
            var next = unit.Apply(previousState, sessionEvent);
            var changed = !ProjectionIdentity.Same(next, previousState);
            cell.State = next;
            cell.ObservedSeq = sessionEvent.Seq.Value;

            if (!changed || unit.Wire is null)
            {
                continue;
            }

            // 变化了一定轮转缓冲：上一格的"当前"变成"上一"。
            cell.Views.Promote();
            if (_listeners.Count == 0)
            {
                // 没有监听器就不算视图——"零下游工作"的另一半：当前格空着，
                // 下一次有监听器时算出来的第一份就会与空着的上一格不同，于是照常通知。
                continue;
            }

            var current = unit.Wire.View(next);
            cell.Views.SetCurrent(current);
            if (ProjectionIdentity.Same(cell.Views.Previous, current))
            {
                continue;
            }

            var validated = Parse(unit.Wire.ViewSchema, current);
            foreach (var listener in _listeners.ToArray())
            {
                listener(session, unit.Key, validated, sessionEvent.Seq);
            }
        }
    }

    /// <summary>读一个单元的一次已校验视图。</summary>
    /// <param name="registration">注册项。</param>
    /// <param name="cell">cell。</param>
    /// <returns>视图值。</returns>
    /// <exception cref="InvalidOperationException">这个单元没有客户端视图。</exception>
    private static JsonNode? ViewCell(Registration registration, UnitCell cell)
    {
        var wire = registration.Unit.Wire
            ?? throw new InvalidOperationException(
                $"session projection {Quote(registration.Unit.Key)} has no wire view");

        return Parse(wire.ViewSchema, wire.View(cell.State));
    }

    /// <summary>把校验器当 <c>zod.parse</c> 用：不合格就抛。</summary>
    /// <param name="schema">校验器。</param>
    /// <param name="value">值。</param>
    /// <returns>校验并规范化后的值。</returns>
    /// <exception cref="InvalidOperationException">校验不通过。</exception>
    /// <remarks>
    /// <b>上游的 <c>zod.parse</c> 抛异常，本仓的 <see cref="IConfigSchema.Validate"/> 返回结果。</b>
    /// 差别只在这一层：视图违反自己的 schema 在上游是"抛出来"（那条用例的名字就叫
    /// <c>fails loud when a unit view violates its own schema</c>），本仓必须把它翻成异常，
    /// 否则它会被静默吞掉、变成"这个键没有值"——那是两种完全不同的故障。
    /// </remarks>
    private static JsonNode? Parse(IConfigSchema schema, JsonNode? value)
    {
        var result = schema.Validate(value);
        if (result.Issues is { Count: > 0 } issues)
        {
            throw new InvalidOperationException(
                "session projection value failed its schema: " +
                string.Join("; ", issues.Select(static issue => issue.Message)));
        }

        return Normalize(result.Value);
    }

    /// <summary>校验一个值，不合格时报 <see langword="false"/> 而不是抛。</summary>
    /// <param name="schema">校验器。</param>
    /// <param name="value">值。</param>
    /// <param name="parsed">校验并规范化后的值；不合格时是 <see langword="null"/>。</param>
    /// <returns>是否合格。</returns>
    /// <remarks>
    /// <b>只有"数据不合格"这一种情形返回 <see langword="false"/>。</b>
    /// 校验器规范化出一个非 JSON 的东西是**代码**的事（单元写错了），照旧抛——
    /// 把它并进"跳过"会让一个写错的单元伪装成"磁盘上那行老了"。
    /// </remarks>
    private static bool TryParse(IConfigSchema schema, JsonNode? value, out JsonNode? parsed)
    {
        var result = schema.Validate(value);
        if (result.Issues is { Count: > 0 })
        {
            parsed = null;
            return false;
        }

        parsed = Normalize(result.Value);
        return true;
    }

    private static JsonNode? Normalize(object? value) => value switch
    {
        null => null,
        JsonNode node => node,
        var other => throw new InvalidOperationException(
            "session projection schemas must normalise to JSON values; the schema returned " +
            other.GetType().Name),
    };

    private static string Quote(string key) => '"' + key + '"';

    /// <summary>一个活注册：单元 ＋ 它的按会话 cell ＋ 引用计数。</summary>
    private sealed class Registration
    {
        public Registration(ProjectionUnit unit) => Unit = unit;

        public ProjectionUnit Unit { get; }

        /// <summary>按会话的 cell。<b>弱表</b>：cell 是"会话对象上的隐藏字段"，不该延长会话的生命。</summary>
        /// <remarks>
        /// 上游用 <c>WeakMap&lt;Session, UnitCell&gt;</c>。换成 <see cref="Dictionary{TKey,TValue}"/>
        /// 会让一个被注册表记住的会话永远收不掉——而那正是"卸载插件之后会话还在"这种
        /// 悬空引用的来源。弱表还有一个副作用：没有 <c>Size</c>／枚举，于是本仓所有
        /// "过一遍所有 cell"的路径都只能按会话查（与上游一致，上游同样是逐会话 <c>get</c>）。
        /// </remarks>
        public ConditionalWeakTable<Session, UnitCell> Cells { get; } = [];

        /// <summary>共享这个单元的活注册者数；最后一个走的人把键摘掉。</summary>
        public int Refs { get; set; } = 1;
    }

    /// <summary>一个会话上一个单元的水位与固定的活驱动视图缓冲。</summary>
    private sealed class UnitCell(JsonNode? state, long observedSeq, ViewBuffer views)
    {
        public JsonNode? State { get; set; } = state;

        /// <summary>过过 <c>apply</c> 的最后一条事件序号（不论变没变）。</summary>
        public long ObservedSeq { get; set; } = observedSeq;

        public ViewBuffer Views { get; } = views;
    }

    /// <summary>两份视图的固定缓冲：<c>[上一, 当前]</c>。</summary>
    /// <remarks>
    /// <b>为什么只有两格。</b> 通知的语义是"与上一次**计算出来**的视图不同"，
    /// 于是只需要一份可比对象。上游用 <c>[undefined, undefined]</c> 的定长数组，
    /// 本仓用两个字段加两个动作，语义一一对应：
    /// <list type="bullet">
    /// <item><description><see cref="Promote"/>：当前 → 上一、当前清空（状态变了，旧的可比对象还在上一格）。</description></item>
    /// <item><description><see cref="SetCurrent"/>：写入刚算出来的视图。</description></item>
    /// </list>
    /// "没人在听就不算视图"因此等价于"只 Promote 不 SetCurrent"：当前格空着，
    /// 下一次算出来的第一份与空着的上一格必然不同 ⇒ 照常通知。
    /// </remarks>
    private sealed class ViewBuffer
    {
        public JsonNode? Previous { get; private set; }

        public JsonNode? Current { get; private set; }

        public void Promote()
        {
            Previous = Current;
            Current = null;
        }

        public void SetCurrent(JsonNode? value) => Current = value;
    }
}
