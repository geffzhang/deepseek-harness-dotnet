namespace Dsh.Session;

using Dsh.Ai;

/// <summary>一个事件溯源会话：一条只追加的事件日志（上游 <c>Session</c>）。</summary>
/// <remarks>
/// <para>
/// <b>它是 <c>seq = 日志长度</c> 这条不变量的唯一守卫。</b> 整条链（表面、请求头折叠、
/// 工具历史、派生消息、落盘序号、fork 切点）都假定序号从 0 连续排到长度减一，
/// 于是"序号由 append 算"不是方便，而是把这条假定收进一个地方。
/// </para>
/// <para>
/// <b>它不是服务。</b> 上游的注释写得很明确：活实例走 <c>ctx.sessions.create()</c>，
/// 分离实例走 <c>Session.create()</c>。本批只有后者；<c>SessionStore</c> 是 `C112`
/// 的余下部分（B3.1e）。
/// </para>
/// <para>
/// <b>五个折叠缓存，各自的失效条件不同。</b> 请求头与请求上下文按"消费到哪一条"增量；
/// 工具历史同样增量但状态是可变的；派生消息额外盯着表面的 <c>contentGeneration</c>——
/// 一次 <c>replace</c> 或一次插件改写会让它从头重建。唯一**全量失效**的是
/// <see cref="SnapshotEvents"/> 的全量快照：它按定义就是"当下的日志"，而日志在变。
/// </para>
/// </remarks>
public sealed class Session
{
    private readonly List<SessionEvent> _log = [];
    private readonly SurfaceManager _surfaceManager;

    /// <summary>写侧（<c>AppendCore</c>）与全量快照共用的闸门。</summary>
    /// <remarks>
    /// <para>
    /// <b>它不是"防御性编程"，是上游语义的直接翻译。</b> 上游的会话是单线程的：两条
    /// <c>append</c> 之间只有微任务边界，于是"读到的长度就是我要的那个序号"永远成立。
    /// 本仓的调用方会把追加交给线程池（<c>run_code</c> 的耐久记录就是"先给值、再记账"），
    /// 两条追加可以真的同时到达：都读到 <c>_log.Count == 0</c>，都算成 <c>seq 0</c>，
    /// 后到的那条被"序号不连续"拒掉——而调用方那一层只记日志不传话，于是**静默少一条**。
    /// 见 `test/Dsh.Session.Tests/SessionConcurrencyTests.cs`。
    /// </para>
    /// <para>
    /// <b>可重入是必需的。</b> <c>session/event</c> 观察者在提交里同步跑，它可能再读一次
    /// 快照（同线程）；重入写仍然由 <see cref="PublicationEntry"/> 那句
    /// "cannot reenter while another append is being published" 拒掉，行为不变。
    /// </para>
    /// <para>
    /// <b>只护"日志 ＋ 两个缓存"，不护五个折叠游标。</b> 折法是增量读，并发调用会让同一段
    /// 被折两次（自己不损坏）；本仓没有并发折的调用方，把它一起锁进来只会让热路径变长。
    /// </para>
    /// </remarks>
    private readonly Lock _gate = new();

    // ---- 五个缓存 ----------------------------------------------------------

    /// <summary>全量事件快照；下一次追加时清空。</summary>
    private IReadOnlyList<SessionEvent>? _eventsSnapshot;

    /// <summary>请求头折到哪了。</summary>
    private EpochHeader? _headerFold;
    private int _headerFoldSeq;

    /// <summary>请求上下文折到哪了。</summary>
    private RequestContext? _contextFold;
    private int _contextFoldSeq;

    /// <summary>工具历史折到哪了（折叠状态本身在对象里）。</summary>
    private readonly ToolHistoryProjection _toolHistoryProjection = new();
    private int _toolHistorySeq;

    /// <summary>派生消息缓存，以及它在表面上折到了第几个节点。</summary>
    private List<Message> _derived = [];
    private int _derivedNodes;

    /// <summary>派生消息缓存是在哪个 <c>contentGeneration</c> 下建的。</summary>
    private long _derivedGeneration;

    /// <summary>构造一个分离的会话。</summary>
    /// <param name="id">会话标识。</param>
    /// <param name="seed">借来的重放或 fork 事件。</param>
    /// <param name="header">借来的存储元数据。</param>
    /// <param name="inheritedEventCount">种子里 fork 继承前缀的确切长度。</param>
    /// <param name="projections">插件自有消息改写的纯解释器。</param>
    /// <returns>分离的会话。</returns>
    /// <exception cref="InvalidOperationException">
    /// 种子事件越界或不连续、表面跃迁非法、头字段非法，或种子与继承切点不一致。
    /// </exception>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> 为默认值以外的路径上参数为空。</exception>
    /// <remarks>
    /// 这是上游的 <c>Session.create</c>：种子**借来**，所以构造期要把它脱钩
    /// （本仓目前只脱钩外壳，见 `C115`）。
    /// </remarks>
    public static Session Create(
        SessionId id,
        IReadOnlyList<SessionEvent>? seed = null,
        SessionHeader? header = null,
        SessionLogOffset? inheritedEventCount = null,
        IReadOnlyList<ISessionMessageProjection>? projections = null) =>
        new(id, seed, header, restore: false, inheritedEventCount, projections, SessionSeedEventState.Detached);

    /// <summary>恢复一个分离的会话：种子已归调用方独占或已深冻结，因此就地采纳、不复制。</summary>
    /// <param name="id">恢复出来的会话标识。</param>
    /// <param name="seed">独占或已深冻结的种子事件。</param>
    /// <param name="header">独占的存储元数据。</param>
    /// <param name="inheritedEventCount">从存储解出来的 fork 继承前缀确切长度。</param>
    /// <param name="eventState">种子事件的别名状态。</param>
    /// <param name="projections">插件自有消息改写的纯解释器。</param>
    /// <returns>恢复出来的分离会话。</returns>
    /// <exception cref="InvalidOperationException">同 <see cref="Create"/>。</exception>
    /// <remarks>
    /// <b>与 <see cref="Create"/> 的差别有两处，都在"要不要复制"上。</b>
    /// 一是种子外壳不再复制；二是头的校验走"已独占"那条（本仓两条合流，见
    /// <see cref="SessionHeaderRules"/>）。恢复**不会**给种子补
    /// <c>session/end-seed {inherited:true}</c>——那条标记已经在磁盘上，
    /// 复制一份等于把继承切点往后挪。
    /// </remarks>
    public static Session FromRestore(
        SessionId id,
        IReadOnlyList<SessionEvent> seed,
        SessionHeader header,
        SessionLogOffset inheritedEventCount,
        SessionSeedEventState eventState,
        IReadOnlyList<ISessionMessageProjection>? projections = null) =>
        new(id, seed, header, restore: true, inheritedEventCount, projections, eventState);

    private Session(
        SessionId id,
        IReadOnlyList<SessionEvent>? seed,
        SessionHeader? header,
        bool restore,
        SessionLogOffset? suppliedInheritedEventCount,
        IReadOnlyList<ISessionMessageProjection>? projections,
        SessionSeedEventState eventState = SessionSeedEventState.SharedFrozen)
    {
        _surfaceManager = new SurfaceManager(_log, SessionLogOffset.Zero, projections);
        SeedEventState = eventState;

        var restoredHeader = restore
            ? SessionHeaderRules.Validate(id, header!)
            : null;

        if (seed is not null)
        {
            for (var index = 0; index < seed.Count; index++)
            {
                // 恢复：种子已被声明为独占或深冻结，就地采纳（上游 `adoptSessionEvent` 的
                // 前提）。快照：借来的种子要脱钩——连嵌套集合一起，见
                // `SessionEventSnapshot`。上游在同一步做的是 `snapshotJsonValue(source)`。
                var snapshot = restore
                    ? seed[index]
                    : SessionEventSnapshot.Capture(seed[index], $"seed event at index {index}");

                if (snapshot.Seq.Value != index)
                {
                    throw new InvalidOperationException(
                        $"seed event at index {index} has seq {snapshot.Seq} (expected {index}); "
                        + "seed must be contiguous from 0");
                }

                try
                {
                    _surfaceManager.ValidateNext(snapshot);
                }
                catch (InvalidOperationException error)
                {
                    throw new InvalidOperationException(
                        $"invalid seed event at index {index}: {error.Message}", error);
                }

                _log.Add(snapshot);
            }
        }

        FirstLiveSeq = new SessionLogOffset(_log.Count);
        Header = restoredHeader ?? SessionHeaderRules.Snapshot(id, header);

        if (Header.IsSeeded && seed is null)
        {
            throw new InvalidOperationException("seeded session requires an explicit constructor seed");
        }

        if (Header.IsSeeded && suppliedInheritedEventCount is null)
        {
            throw new InvalidOperationException("seeded session requires an inherited event count");
        }

        var inheritedEventCount = suppliedInheritedEventCount ?? SessionLogOffset.Zero;
        if (!Header.IsSeeded && inheritedEventCount.Value != 0)
        {
            throw new InvalidOperationException("unseeded session inherited event count must be 0");
        }

        if (inheritedEventCount.Value > _log.Count)
        {
            throw new InvalidOperationException("session inherited event count exceeds its event log");
        }

        var markedSeed = inheritedEventCount.Value < _log.Count
            && _log[(int)inheritedEventCount.Value] is SessionEndSeedEvent { Inherited: true };

        if (!restore && Header.IsSeeded && inheritedEventCount.Value != _log.Count && !markedSeed)
        {
            throw new InvalidOperationException(
                "seeded session constructor seed must equal its inherited prefix or mark its inherited cut");
        }

        if (markedSeed
            && _log.Skip((int)inheritedEventCount.Value + 1)
                .Any(e => e is SessionEndSeedEvent { Inherited: true }))
        {
            throw new InvalidOperationException(
                "session inherited event count must identify the final inherited marker");
        }

        InheritedEventCount = inheritedEventCount;
        FirstLifecycleSeq = !restore && Header.IsSeeded ? inheritedEventCount : FirstLiveSeq;

        // 一个新建的 seeded 子会话**总是**在自己的继承切点上带一条标记，即使复制来的前缀
        // 本身已经以一条祖先标记结尾——那两条标记说的是两件事（谁是祖先的切点、谁是我的）。
        // 恢复则相反：那条标记已经落过盘，只补一条普通的恢复标记。
        //
        // 空种子也走第二条分支（日志末尾"不是 end-seed"对空日志为真），
        // 于是"重开一份空会话"与"新建一份空会话"的日志字节不同——前者有一条恢复边界。
        if (seed is not null && !restore && Header.IsSeeded && !markedSeed)
        {
            Append(new SessionEndSeedEvent(Inherited: true));
        }
        else if (seed is not null
            && !(!restore && Header.IsSeeded)
            && (_log.Count == 0 || _log[^1] is not SessionEndSeedEvent))
        {
            Append(new SessionEndSeedEvent());
        }
    }

    /// <summary>存储挂在这个会话上的发布接缝；分离会话为 <see langword="null"/>。</summary>
    internal ISessionPublication? Publication { get; set; }

    /// <summary>构造这个会话时对种子声明的别名状态。</summary>
    /// <remarks>
    /// 快照构造（<see cref="Create"/>）声明 <see cref="SessionSeedEventState.Detached"/>：
    /// 它把借来的种子复制进自己的日志。恢复构造（<see cref="FromRestore"/>）记录调用方
    /// 声明的那个值，供后续需要重放种子的一方判断"能不能再就地采纳"。
    /// </remarks>
    public SessionSeedEventState SeedEventState { get; }

    /// <summary>不可变的创建元数据（格式版本、cwd、血缘、是否含 fork 历史）。</summary>
    public SessionHeader Header { get; }

    /// <summary>种子里从 fork 父会话继承来的前缀事件数。</summary>
    public SessionLogOffset InheritedEventCount { get; }

    /// <summary>会话标识，取自头的唯一一份。</summary>
    public SessionId Id => Header.Id;

    /// <summary>构造期种子长度（没有种子时为 0），在任何自动追加之前。</summary>
    /// <remarks>
    /// 种子事件不在 <c>session/event</c> 上发布。构造期追加的那条标记占据这个序号，
    /// 同样不发布；否则这个序号就是下一次 append 要用的那个。
    /// </remarks>
    public SessionLogOffset FirstLiveSeq { get; }

    /// <summary>本对象生命周期里产出的第一条事件。</summary>
    public SessionLogOffset FirstLifecycleSeq { get; }

    /// <summary>有序表面：本会话事件日志之上的只读视图。</summary>
    public ISessionSurface Surface => _surfaceManager;

    /// <summary>下一条事件的序号——恒等于日志长度。</summary>
    public SessionLogOffset Seq => new(_log.Count);

    /// <summary>取某个序号上的事件。</summary>
    /// <param name="seq">事件序号。</param>
    /// <returns>该序号上的事件；日志里没有它时为 <see langword="null"/>。</returns>
    public SessionEvent? EventAt(SessionSeq seq) =>
        seq.Value < _log.Count ? _log[(int)seq.Value] : null;

    /// <summary>取半开区间上的不可变快照。</summary>
    /// <param name="fromSeq">含起点，默认日志开头。</param>
    /// <param name="toSeqExclusive">不含终点，默认当前末尾。</param>
    /// <returns>选定事件的冻结副本。</returns>
    /// <remarks>
    /// <b>全量快照会被复用，且必须在下次追加前复用。</b> 复用是安全的：返回的是
    /// 一份**拷贝**，之后的追加只会在缓存里换一个新的数组，调用方手上那份不会变长。
    /// 上游 spec 专门断言了这一点（"does not grow after append"）。
    /// </remarks>
    public IReadOnlyList<SessionEvent> SnapshotEvents(
        SessionLogOffset fromSeq = default,
        SessionLogOffset? toSeqExclusive = null)
    {
        // 长度与缓存必须同源：分开读会得到"长度说 3、数组只有 2"（§225，
        // `SessionConcurrencyTests.ASnapshotTakenDuringAnAppendNeverDisagreesWithItself`）。
        lock (_gate)
        {
            var toSeq = toSeqExclusive ?? Seq;

            if (fromSeq.Value == 0 && toSeq.Value == _log.Count)
            {
                return _eventsSnapshot ??= _log.ToArray();
            }

            var start = Math.Min(fromSeq.Value, _log.Count);
            var end = Math.Min(toSeq.Value, _log.Count);
            if (end <= start)
            {
                return [];
            }

            var slice = new SessionEvent[end - start];
            _log.CopyTo((int)start, slice, 0, (int)(end - start));
            return slice;
        }
    }

    /// <summary>取 fork 继承前缀之后的事件。</summary>
    /// <returns>按日志顺序排列的、属于本会话的事件。</returns>
    public IReadOnlyList<SessionEvent> OwnEvents() => SnapshotEvents(InheritedEventCount);

    /// <summary>某个已存在的位置是否在 fork 继承前缀之外。</summary>
    /// <param name="seq">本会话里的事件位置。</param>
    /// <returns>该事件属于本会话而不是父会话时为 <see langword="true"/>。</returns>
    public bool IsOwnSeq(SessionSeq seq) =>
        seq.Value >= InheritedEventCount.Value && seq.Value < _log.Count;

    /// <summary>把一条候选事件追加进日志，并同步通知观察者。</summary>
    /// <typeparam name="T">事件类型。</typeparam>
    /// <param name="candidate">候选事件；它的 <see cref="SessionEvent.Seq"/> 与
    /// <see cref="SessionEvent.Time"/> 会被覆写。</param>
    /// <returns>进了日志的那条事件（序号与时刻已定）。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="candidate"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">
    /// 载荷违反请求头空字段或工具错误一致性规则，或违反表面契约（标记形状与资格、
    /// 源事件引用唯一且在更早的位置、替换区间有效、被遮蔽节点全部覆盖），
    /// 或者在前一次接纳/发布边界尚未退出时重入。
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>热路径不阻塞 I/O。</b> 持久化插件自己异步缓冲；事件一旦进日志就算提交了，
    /// 观察者的失败被逐条记日志并吞掉，既不改变返回值，也不阻止后面的观察者看到同一条事件。
    /// </para>
    /// <para>
    /// <b>重入在这里就被拒，而不是等到日志已经变了。</b> 一个 <c>session/event</c> 监听器
    /// 在分发里再 append 一次，会让"这一次提交的观察者顺序"变成两个提交交错的顺序。
    /// 上游 spec 里有一条专门的用例（"contains a reentrant observer append"），
    /// 它的期望是：内层那次失败、外层那次照常，且后面的观察者不被打乱。
    /// </para>
    /// <para>
    /// <b>顺序是"先查重入、再校验载荷、最后提交"。</b> 与上游一致——重入判据比载荷判据更早，
    /// 于是"重入且载荷也坏"时报的是重入。
    /// </para>
    /// </remarks>
    public T Append<T>(T candidate)
        where T : SessionEvent
    {
        ArgumentNullException.ThrowIfNull(candidate);

        return (T)AppendCore(candidate);
    }

    /// <summary>追加一条插件记录；<see cref="PluginRecords.Append"/> 是唯一调用方。</summary>
    /// <param name="type">记录类型，按插件记录文法检查。</param>
    /// <param name="data">载荷。</param>
    /// <returns>记录的序号。</returns>
    /// <exception cref="InvalidOperationException">类型不在文法内，或重入。</exception>
    internal SessionSeq AppendRecord(string type, object? data)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (!PluginRecords.IsPluginRecordType(type))
        {
            throw new InvalidOperationException(
                $"plugin record type \"{type}\" must be \"plugin:\" followed by lowercase slash-separated segments");
        }

        return AppendCore(new UnknownSessionEvent(type, data) { Ignorable = true }).Seq;
    }

    /// <summary>请求头折叠的当前值：下一次请求要拿来比的那一份。</summary>
    /// <returns>折出来的头；还没有任何请求头事件时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// 上游注释里的要点：它是 <c>foldRequestHeader(session.snapshotEvents())</c> 的增量形态，
    /// 每条头事件只在**第一次见到时**折一次，于是按步读取的代价是 O(新事件)。
    /// </remarks>
    public EpochHeader? RequestHeader()
    {
        if (_headerFoldSeq < _log.Count)
        {
            _headerFold = SessionRequestHeader.Fold(
                _log.GetRange(_headerFoldSeq, _log.Count - _headerFoldSeq),
                _headerFold);
            _headerFoldSeq = _log.Count;
        }

        return _headerFold;
    }

    /// <summary>最新的已解析路由元数据。</summary>
    /// <returns>最新那份；还没有任何 <c>request/context</c> 事件时为 <see langword="null"/>。</returns>
    public RequestContext? RequestContext()
    {
        if (_contextFoldSeq < _log.Count)
        {
            for (var index = _contextFoldSeq; index < _log.Count; index++)
            {
                if (_log[index] is RequestContextEvent context)
                {
                    _contextFold = context.Context;
                }
            }

            _contextFoldSeq = _log.Count;
        }

        return _contextFold;
    }

    /// <summary>把还没消费的已提交事件折进与能力无关的工具历史。</summary>
    /// <returns>给请求装配用的不可变快照，含历史新增的工具定义。</returns>
    public ToolHistory ToolHistory()
    {
        for (var index = _toolHistorySeq; index < _log.Count; index++)
        {
            _toolHistoryProjection.Apply(_log[index]);
        }

        _toolHistorySeq = _log.Count;
        return _toolHistoryProjection.Snapshot();
    }

    /// <summary>沿表面维护的消息序列派生 LLM 消息历史。</summary>
    /// <returns>每次调用都给一份新的数组，里面的 <see cref="Message"/> 是共享且只读的。</returns>
    /// <remarks>
    /// <para>
    /// <b>表面是派生历史的唯一来源。</b> 每条产生消息的 append 都记了自己的表面操作，
    /// 于是一条没有标记的原始事件（一个 chunk、一个回合边界）正确地不出现在这里；
    /// 而一次压缩 <c>replace</c> 会把被遮蔽的节点从派生里删掉。
    /// </para>
    /// <para>
    /// <b>缓存只在尾部增长时便宜。</b> 一次替换或一次消息改写会让
    /// <see cref="ISessionSurface.ContentGeneration"/> 变化，此时整个缓存从头重建——
    /// 因为"哪些节点在、它们各自长什么样"已经全变了，增量续不上。
    /// </para>
    /// <para>
    /// <b>空内容的助手消息不进历史。</b> 一个 max-tokens 的步只承载用量，派生结果为
    /// <see langword="null"/>；把它塞进誊本会让模型看到一条空回合。
    /// </para>
    /// </remarks>
    public IReadOnlyList<Message> DeriveMessages()
    {
        var nodes = _surfaceManager.Nodes;
        var generation = _surfaceManager.ContentGeneration;

        if (generation != _derivedGeneration)
        {
            _derived = [];
            _derivedNodes = 0;
            _derivedGeneration = generation;
        }

        for (var index = _derivedNodes; index < nodes.Count; index++)
        {
            var message = _surfaceManager.DeriveEventMessage(_log[(int)nodes[index].Value]);
            if (message is not null)
            {
                _derived.Add(message);
            }
        }

        _derivedNodes = nodes.Count;
        return [.. _derived];
    }

    /// <summary>把一条事件投影成消息，并施加所有已提交的消息改写。</summary>
    /// <param name="evt">要投影的事件。</param>
    /// <returns>派生出来的消息；不产生消息时为 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="evt"/> 为 <see langword="null"/>。</exception>
    /// <remarks>原始日志条目不变——改写是**投影**，不是写回。</remarks>
    public Message? DeriveEventMessage(SessionEvent evt) => _surfaceManager.DeriveEventMessage(evt);

    /// <summary>承载 <see cref="Append{T}"/> 与 <see cref="AppendRecord"/> 的公共路径。</summary>
    /// <param name="candidate">候选事件。</param>
    /// <returns>进了日志的那条事件。</returns>
    private SessionEvent AppendCore(SessionEvent candidate)
    {
        // 序号、日志与快照缓存在闸门里是同一份状态（见 `_gate` 的 remarks）。
        lock (_gate)
        {
            var evt = candidate with
            {
                Seq = new SessionSeq(_log.Count),
                Time = SessionHeaderRules.Now(),
            };

            // 重入判据比载荷判据更早，与上游一致。
            var publication = PublicationEntry();

            var subject = $"session event \"{evt.Type}\" at seq {evt.Seq}";
            SessionEventValidation.ValidateEventData(evt, subject);

            // 进日志之前脱钩：调用方手上那几份可变容器（内容列表、流列表、源事件引用、
            // 无类型载荷）都不能与日志共享。上游在 `append` 里用一次 `snapshotJsonValue`
            // 同时做校验与脱钩；本仓载荷已具名，校验在前、复制在后，两者的判据面是同一张清单。
            var snapshot = SessionEventSnapshot.Capture(evt, subject);

            Commit(snapshot, publication);
            return snapshot;
        }
    }

    /// <summary>读一次发布接缝，并拒绝"上一次接纳/发布还没退出就再进来"。</summary>
    /// <returns>接缝；分离会话为 <see langword="null"/>。</returns>
    private ISessionPublication? PublicationEntry()
    {
        var publication = Publication;
        if (publication is { Appending: true })
        {
            throw new InvalidOperationException(
                "session append cannot reenter while another append is being published");
        }

        return publication;
    }

    /// <summary>把一条已校验、已冻住的候选接进下一个序号，并通知 <c>session/event</c> 观察者。</summary>
    /// <param name="evt">在当前日志长度上造出来的候选。</param>
    /// <param name="publication">造候选之前读到的接缝。</param>
    private void Commit(SessionEvent evt, ISessionPublication? publication)
    {
        _surfaceManager.ValidateNext(evt);

        if (publication is not null)
        {
            publication.Appending = true;
        }

        try
        {
            IReadOnlyList<Func<object?>>? callbacks = null;
            if (publication is not null)
            {
                callbacks = publication.ResolveEventCallbacks(evt);
            }

            _log.Add(evt);
            _eventsSnapshot = null;

            if (publication is not null && callbacks is not null)
            {
                publication.InvokeEventObservers(evt, callbacks);
            }
        }
        finally
        {
            if (publication is not null)
            {
                publication.Appending = false;
                if (publication.DetachRequested && !publication.Announcing)
                {
                    publication.Detach();
                }
            }
        }
    }
}
