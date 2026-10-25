namespace Dsh.Session;

using Dsh.Ai;

/// <summary>增量的有序表面视图，兼"下一条事件的入口校验器"（上游 <c>SurfaceManager</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它服务的场景是"日志在长，而表面已经被读过"。</b> 完整折叠要扫一遍全部事件，
/// 每次读表面都重扫是不可接受的；所以这里记住"折到哪了"，只处理新来的那几条。
/// 上游的 spec 里有一条专门断言这一点：先读 <c>replaceGeneration</c>（而不是先读
/// <c>nodes</c>），确认 getter **自己**会触发一次增量折叠，而不是搭了别处的顺风车。
/// </para>
/// <para>
/// <b><see cref="Nodes"/> 返回的是**活引用**，而且刻意如此。</b> 上游的状态里
/// <c>nodes</c> 是一个被 <c>push</c>/<c>splice</c> 就地修改的数组，getter 直接返回它；
/// spec 用 <c>toBe</c> 断言"一次被拒的 append 之后还是同一个对象"。
/// 本仓因此返回 <see cref="List{T}"/> 的只读视图而不是每次拷贝——拷贝会让那条断言失去意义
/// （内容对、身份变），也会让"表面没变"的消费方误以为变了。
/// </para>
/// <para>
/// <b>候选事件先校验、后提交。</b> <see cref="ValidateNext"/> 只算出一个跃迁计划就返回，
/// **不动状态**。真正的施加发生在候选事件进入日志之后的那次增量折叠里。
/// 于是"校验通过但日志没接住"不会把表面带歪，而"校验失败"更不会。
/// </para>
/// </remarks>
public sealed class SurfaceManager : ISessionSurface
{
    private readonly IReadOnlyList<SessionEvent> _log;
    private readonly SessionLogOffset _baseSeq;
    private readonly IReadOnlyList<ISessionMessageProjection> _projections;
    private readonly SurfaceFoldState _state = new();

    /// <summary>最后处理过的绝对序号；窗口不从零开始时初始化为 <c>baseSeq - 1</c>。</summary>
    /// <remarks>
    /// 用有符号数不是为了省一个类型，而是空窗口需要一个"比 0 还小"的起点：
    /// <see cref="SessionSeq"/> 的最小值是 0，拿它当"还没处理任何事件"的哨兵会和"处理过第 0 条"
    /// 混起来。
    /// </remarks>
    private long _lastProcessedSeq;

    private Pending? _pending;

    /// <summary>造一个增量表面。</summary>
    /// <param name="log">连续的完整日志，或一段已加载的事件窗口。</param>
    /// <param name="baseSeq">窗口第一条事件的绝对序号。</param>
    /// <param name="projections">活的借用定义；抽掉一个用过的定义会让后续读取失效。</param>
    /// <exception cref="ArgumentNullException"><paramref name="log"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// 构造函数**不折叠**。上游也是空的：真正的折叠推迟到第一次读，理由是这样
    /// "造一个表面"是常量代价，而"读表面"本来就要付一遍扫描。
    /// </remarks>
    public SurfaceManager(
        IReadOnlyList<SessionEvent> log,
        SessionLogOffset baseSeq = default,
        IReadOnlyList<ISessionMessageProjection>? projections = null)
    {
        ArgumentNullException.ThrowIfNull(log);

        _log = log;
        _baseSeq = baseSeq;
        _projections = projections ?? [];
        _lastProcessedSeq = baseSeq.Value == 0 ? -1 : baseSeq.Value - 1;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 每次读都会先把待处理的日志尾巴折掉——**包括这个 getter 自己**。
    /// 上游 spec 那条"先读 <c>replaceGeneration</c>"的用例就是为了钉住这一点。
    /// </remarks>
    public IReadOnlyList<SessionSeq> Nodes
    {
        get
        {
            AssertProjections();
            ProcessDeltaIfNeeded();
            return _state.Nodes;
        }
    }

    /// <inheritdoc />
    public long ReplaceGeneration
    {
        get
        {
            AssertProjections();
            ProcessDeltaIfNeeded();
            return _state.ReplaceGeneration;
        }
    }

    /// <inheritdoc />
    public long ContentGeneration
    {
        get
        {
            AssertProjections();
            ProcessDeltaIfNeeded();
            return _state.ContentGeneration;
        }
    }

    /// <summary>校验下一条候选事件，**不改**已提交的表面。</summary>
    /// <param name="evt">还没进入日志的候选事件。</param>
    /// <exception cref="ArgumentNullException"><paramref name="evt"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">这条事件违反了投影、元数据、引用或替换规则。</exception>
    /// <remarks>
    /// <b>结果留在字段里，不返回。</b> 上游也是这个形状：校验时算出的跃迁计划被记住，
    /// 等日志真的接住了这条事件、增量折叠走到它时直接用，**不重算**。
    /// 重算的代价不只是慢：解释器是插件代码，跑两遍可能给出两个结果。
    /// </remarks>
    public void ValidateNext(SessionEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);

        AssertProjections();
        ProcessDeltaIfNeeded();

        var expectedSeq = new SessionSeq(_baseSeq.Value + _log.Count);
        _pending = new Pending(
            evt,
            expectedSeq,
            SurfaceFolding.PlanEvent(_state, evt, expectedSeq, _log, _baseSeq, _projections));
    }

    /// <summary>投影一条消息，并施加所有已提交的消息改写。</summary>
    /// <param name="evt">消息类事件或 log-only 事件。</param>
    /// <returns>它不可变的投影消息；不产生消息时为 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="evt"/> 为 <see langword="null"/>。</exception>
    public Message? DeriveEventMessage(SessionEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);

        AssertProjections();
        ProcessDeltaIfNeeded();
        return SessionSurfaceGuards.DeriveEventMessage(evt, _state.ProjectedMessages);
    }

    /// <summary>把上次处理之后追加的事件折进来。</summary>
    private void ProcessDeltaIfNeeded()
    {
        var tailSeq = _baseSeq.Value + _log.Count - 1;
        for (var seq = _lastProcessedSeq + 1; seq <= tailSeq; seq++)
        {
            var index = (int)(seq - _baseSeq.Value);
            var evt = _log[index];
            var pending = _pending;
            if (pending is not null
                && ReferenceEquals(pending.Event, evt)
                && pending.ExpectedSeq.Value == seq)
            {
                SurfaceFolding.ApplyPlan(_state, pending.Plan);
            }
            else
            {
                SurfaceFolding.ApplyEvent(
                    _state,
                    evt,
                    new SessionSeq(seq),
                    _log,
                    _baseSeq,
                    _projections);
            }

            if (pending is not null && pending.ExpectedSeq.Value <= seq)
            {
                _pending = null;
            }

            _lastProcessedSeq = seq;
        }
    }

    /// <summary>缓存的消息不能比解释它们的定义活得久。</summary>
    /// <remarks>
    /// <para>
    /// <b>这条检查是"插件被卸载"这个场景的唯一防线。</b> 一条已缓存的消息是按某个解释器
    /// 的规则算出来的；解释器被换掉之后，继续用它等于继续用一份来路不明的历史。
    /// 上游的做法是记住用过的解释器集合，每次访问校验它们**还在**活列表里。
    /// </para>
    /// <para>
    /// <b>"还在"是引用相等，不是类型相等。</b> 换成一个同类型的**新实例**同样是失效：
    /// 新实例背后的插件可能改了规则。上游用 <c>includes</c>，本仓用 <c>ReferenceEquals</c>。
    /// </para>
    /// <para>
    /// <b>还要算上"待定计划里那个"。</b> 候选事件用的解释器可能还没被施加过
    /// （第一次改写时它不在 <c>_state.Projections</c> 里），所以校验集合要把计划里的那个并进来。
    /// 漏了这一条，第一次改写之后的读取会漏检。
    /// </para>
    /// </remarks>
    private void AssertProjections()
    {
        var candidate = _pending;
        SurfacePlan? pending = null;
        if (candidate is not null)
        {
            var index = candidate.ExpectedSeq.Value - _baseSeq.Value;
            if (index >= 0
                && index < _log.Count
                && ReferenceEquals(_log[(int)index], candidate.Event))
            {
                pending = candidate.Plan;
            }
        }

        foreach (var projection in _state.Projections)
        {
            RequireLive(projection);
        }

        if (pending is SurfacePlan.Project project)
        {
            RequireLive(project.Projection);
        }

        void RequireLive(ISessionMessageProjection projection)
        {
            foreach (var live in _projections)
            {
                if (ReferenceEquals(live, projection))
                {
                    return;
                }
            }

            throw new InvalidOperationException(
                $"session message projection \"{projection.Type}\" was removed or replaced; "
                + "restore the session with its owning plugin");
        }
    }

    /// <summary>一个已校验、等日志接住的候选（上游 <c>_pendingPlan</c>）。</summary>
    /// <param name="Event">候选事件。</param>
    /// <param name="ExpectedSeq">它进日志之后应有的序号。</param>
    /// <param name="Plan">校验时算好的跃迁（log-only 事件为 <see langword="null"/>）。</param>
    private sealed record Pending(SessionEvent Event, SessionSeq ExpectedSeq, SurfacePlan? Plan);
}
