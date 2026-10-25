namespace Dsh.Session;

using Dsh.Ai;

/// <summary>助手请求的工具调用从未到达"已记录的开始"（上游 <c>TOOL_NOT_STARTED</c>）。</summary>
public static class SessionRecoveryCodes
{
    /// <summary>助手请求过这个工具，但日志里没有它的开始记录。</summary>
    public const string ToolNotStarted = "TOOL_NOT_STARTED";

    /// <summary>工具调用有开始记录，但完成结果没有落盘。</summary>
    public const string ToolOutcomeUnknown = "TOOL_OUTCOME_UNKNOWN";
}

/// <summary>用一个未闭合回合被合成事件关闭（上游 <c>repair.ts</c>，211 行）。</summary>
/// <remarks>
/// <para>
/// <b>这一段解决的是"日志尾部不干净"这一类问题。</b> 进程崩在一步中间、
/// 用户在中途 fork、恢复一份被截断的日志——三种情况下日志的最后都停在一个
/// <c>turn/start</c> 之后、<c>turn/end</c> 之前。不补这个尾巴，任何"读日志重建状态"
/// 的路径都会看到一个永远开着、永远等不到闭合的回合。
/// </para>
/// <para>
/// <b>补的东西只有两样：缺的工具结果与缺的生命周期边界。</b> 已经闭合的 step 一律不动、
/// 已有的内容一律不改——这些合成事件是**追加**在真实日志之后的，真实日志的字节不动。
/// </para>
/// <para>
/// 四段文案是**模型可见的契约**（下一节逐字照抄）。它们不是提示语的装饰：
/// 模型要在"这个调用结果不明"的时候决定重试与否，而"结果不明"和"没开始过"
/// 需要完全不同的判断——前者可能已经产生了副作用，后者一定没有。
/// </para>
/// </remarks>
public static class SessionRepair
{
    private const string InterruptedStartedText =
        "The tool call was interrupted after it was recorded, but no result was durably recorded. Its outcome is unknown. Decide whether to retry from the tool semantics: retry only if the operation is read-only or idempotent; if it may have side effects, first verify external state or ask the user. Do not retry blindly.";

    private const string InterruptedNotStartedText =
        "The tool call was interrupted before the Harness recorded it as started. Retry it if it is still needed.";

    private const string ForkedStartedText =
        "The history inherited by this branch records this tool call starting but does not include its result. The parent session may have completed it after the fork point. Decide whether to retry from the tool semantics: retry only if the operation is read-only or idempotent; if it may have side effects, first verify external state or ask the user. Do not retry blindly.";

    private const string ForkedNotStartedText =
        "The history inherited by this branch has no record of this tool call starting. The parent session may have executed it after the fork point. Decide whether to retry from the tool semantics: retry only if the operation is read-only or idempotent; if it may have side effects, first verify external state or ask the user. Do not retry blindly.";

    /// <summary>崩溃恢复入口：给一份尾部回合未闭合的落盘日志补齐合成闭合事件。</summary>
    /// <param name="events">已落盘的日志，可能结束在一个开着的回合里。</param>
    /// <returns>
    /// 要追加在 <paramref name="events"/> 之后的 <c>interrupted</c> 闭合事件；日志已平衡时为空。
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="events"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// fork 种子的闭合事件走另一条路（<c>buildForkSeed</c>，B3.1c），因为它的原因不同、
    /// 文案也不同。两条路共用 <see cref="OpenTurnClosers"/>，只是传入的原因不一样。
    /// </remarks>
    public static IReadOnlyList<SessionEvent> InterruptedTurnClosers(IReadOnlyList<SessionEvent> events) =>
        OpenTurnClosers(events, OpenTurnCloseCause.Interrupted);

    /// <summary>补出一组合成事件，把一个未闭合的尾部回合关掉。</summary>
    /// <param name="events">要扫的落盘日志（一个已提交的前缀，尾部可能崩过）。</param>
    /// <param name="cause">拥有这次关闭操作的一方：决定文案与 <c>turn/end</c> 的原因。</param>
    /// <returns>要按序追加在 <paramref name="events"/> 之后的合成事件；日志已平衡时为空。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="events"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>顺序是：先补未闭环的工具结果，再补 <c>step/end</c>，最后补 <c>turn/end</c>。</b>
    /// provider 拒绝"助手声明了调用却没有结果"的历史，所以结果必须在 step 关掉之前出现。
    /// </para>
    /// <para>
    /// <b>序号与时间戳都从最后一个真实事件推。</b> 序号接在它后面连续排；时间戳**复用**
    /// 它的时刻。不复用就只能自己造一个时间，而造出来的时间要么落在过去（伪造历史）
    /// 要么落在未来（比真实事件还晚），两者都比"和最后一个事件同一时刻"更糟。
    /// </para>
    /// <para>
    /// 平衡的日志返回空——包括空日志。未闭合的回合意味着 <c>events</c> 一定非空
    /// （它的 <c>turn/start</c> 被记过），所以"有回合但日志为空"不可达。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<SessionEvent> OpenTurnClosers(
        IReadOnlyList<SessionEvent> events,
        OpenTurnCloseCause cause)
    {
        ArgumentNullException.ThrowIfNull(events);

        long? openTurn = null;
        long? openStep = null;
        var recovery = new ToolCallRecovery(cause);
        foreach (var entry in events)
        {
            recovery.Observe(entry);
            switch (entry)
            {
                case TurnStartEvent start:
                    openTurn = start.Turn;
                    openStep = null;
                    break;
                case TurnEndEvent:
                    openTurn = null;
                    openStep = null;
                    break;
                case StepStartEvent stepStart:
                    openStep = stepStart.Step;
                    break;
                case StepEndEvent:
                    openStep = null;
                    break;

                // 其余事件不移动回合/步的边界游标。
                default:
                    break;
            }
        }

        if (openTurn is null || events.Count == 0)
        {
            return [];
        }

        var last = events[^1];
        var closers = new List<SessionEvent>(recovery.Results());

        // 序号接在"所有已合成的结果"之后。上游写的是 `last.seq + closers.length + 1`：
        // 结果内部已经用掉了 last.seq+1 起的 n 个序号，这里从第 n+1 个继续。
        var seq = last.Seq.Value + closers.Count + 1;
        var time = last.Time;

        // 先关开着的 step，再关它的回合：反过来就是"先关容器后关内容"。
        if (openStep is { } step)
        {
            closers.Add(new StepEndEvent(openTurn.Value, step) { Seq = new SessionSeq(seq++), Time = time });
        }

        closers.Add(new TurnEndEvent(openTurn.Value, ReasonFor(cause)) { Seq = new SessionSeq(seq), Time = time });
        return closers;
    }

    private static TurnEndReason ReasonFor(OpenTurnCloseCause cause) => cause switch
    {
        OpenTurnCloseCause.Interrupted => new InterruptedTurnEnd(),
        OpenTurnCloseCause.Forked => new ForkedTurnEnd(),
        _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, "unknown open-turn close cause"),
    };

    private static (string Started, string NotStarted) TextsFor(OpenTurnCloseCause cause) => cause switch
    {
        OpenTurnCloseCause.Interrupted => (InterruptedStartedText, InterruptedNotStartedText),
        OpenTurnCloseCause.Forked => (ForkedStartedText, ForkedNotStartedText),
        _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, "unknown open-turn close cause"),
    };

    private static string KindOf(OpenTurnCloseCause cause) => cause switch
    {
        OpenTurnCloseCause.Interrupted => "interrupted",
        OpenTurnCloseCause.Forked => "forked",
        _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, "unknown open-turn close cause"),
    };

    /// <summary>从一个 Session 的已提交事件里跟踪没有回答的助手工具请求。</summary>
    /// <remarks>
    /// <para>
    /// <b>只保留待定身份，不保留事件历史。</b> 一份跑了几百步的会话里待定的调用
    /// 通常只有个位数；把整段日志留在内存里只为回答"哪些调用没有结果"是不必要的。
    /// </para>
    /// <para>
    /// <b>从"这个 step 的开头"或"重放前缀的开头"开始观察，并在它的 step 关掉之前恢复。</b>
    /// 中途开始观察会漏掉更早的请求，观察得太晚会看到已闭合的 step。
    /// </para>
    /// </remarks>
    public sealed class ToolCallRecovery
    {
        /// <summary>
        /// 待定调用。用 <see cref="OrderedDictionary{TKey,TValue}"/> 而不是
        /// <see cref="Dictionary{TKey,TValue}"/>：<see cref="Results"/> 的输出顺序
        /// 就是**转录顺序**，而 Dictionary 在删除之后会复用空闲槽位，
        /// 于是"删掉一个、再加一个"之后枚举顺序不再等于插入顺序（`C003`）。
        /// </summary>
        private readonly OrderedDictionary<ToolCallId, PendingCall> _pendingCalls = [];

        private readonly OpenTurnCloseCause _cause;

        private (SessionSeq Seq, long Time)? _last;

        /// <summary>构造一个跟踪器。</summary>
        /// <param name="cause">默认是崩溃/中断恢复；fork 种子构造会传自己的原因。</param>
        public ToolCallRecovery(OpenTurnCloseCause cause = OpenTurnCloseCause.Interrupted) => _cause = cause;

        /// <summary>消费下一条已提交事件；闭合的 step 与回合边界会丢弃待定请求。</summary>
        /// <param name="entry">同一个 Session 按序号排列的下一条事件。</param>
        /// <exception cref="ArgumentNullException"><paramref name="entry"/> 为 <see langword="null"/>。</exception>
        public void Observe(SessionEvent entry)
        {
            ArgumentNullException.ThrowIfNull(entry);

            _last = (entry.Seq, entry.Time);
            switch (entry)
            {
                case TurnStartEvent:
                case TurnEndEvent:
                case StepEndEvent:
                    // 三条边界上"没有结果的调用"都不再待定：回合结束意味着它不会再有结果，
                    // step 结束意味着该 step 的调用已经被结算过。
                    _pendingCalls.Clear();
                    break;

                case AssistantMessageEvent assistant:
                    foreach (var block in assistant.Message.Content)
                    {
                        if (block is ToolCallBlock call)
                        {
                            _pendingCalls[call.Id] = new PendingCall(assistant.Turn, assistant.Step);
                        }
                    }

                    break;

                case ToolCallEvent call:
                    if (_pendingCalls.TryGetValue(call.CallId, out var entryForCall))
                    {
                        entryForCall.CallSeq = call.Seq;
                    }

                    break;

                case ToolResultEvent result:
                    // 只有"追加型"结果才算回答了调用：replace 型结果替换的是表面节点，
                    // 它出现在这里表示一段被压缩的历史，不是这次调用的答案。
                    if (result.SurfaceOp == SurfaceOp.Append
                        && result.Message.Source is ToolMessageSource source
                        && _pendingCalls.TryGetValue(source.CallId, out var pending)
                        && pending.Turn == result.Turn
                        && pending.Step == result.Step)
                    {
                        _pendingCalls.Remove(source.CallId);
                    }

                    break;

                // 其余事件保留待定请求：它们是无关的日志记录。
                default:
                    break;
            }
        }

        /// <summary>按助手顺序造出保守的错误结果，不改动被跟踪的状态。</summary>
        /// <returns>仍未得到回答的工具结果事件；没有剩余时为空。</returns>
        /// <remarks>
        /// <para>
        /// 序号接在最后一条被观察事件之后，时间戳复用它。**调用方负责提交这些结果
        /// 并让它们被再次观察**，然后才能再恢复一次——否则下一次 <see cref="Results"/>
        /// 会重复给出同一批结果。
        /// </para>
        /// <para>
        /// <paramref name="PendingCall"/> 的插入顺序保证"在 step 关掉之前、
        /// 按转录顺序"闭合调用；两者都是 provider 接受的必要条件。
        /// </para>
        /// </remarks>
        public IReadOnlyList<SessionEvent> Results()
        {
            if (_last is not { } last)
            {
                return [];
            }

            var (startedText, notStartedText) = TextsFor(_cause);
            // 顺序：先取两条文案的整体，再按"是否已开始"挑。写成 switch 表达式会让
            // 每个调用各做一次判定，而判定结果只取决于 cause 与 callSeq，与调用无关。
            var seq = last.Seq.Value + 1;
            var results = new List<SessionEvent>(_pendingCalls.Count);
            var kind = KindOf(_cause);

            foreach (var pair in _pendingCalls)
            {
                var callId = pair.Key;
                var pending = pair.Value;
                var started = pending.CallSeq is not null;
                var message = new ToolResultMessage(
                    new MessageId($"{kind}-tool-result-{callId.Value}-{seq}"),
                    [new TextBlock(started ? startedText : notStartedText)],
                    callId,
                    isError: true);

                results.Add(new ToolResultEvent(
                    pending.Turn,
                    pending.Step,
                    message,
                    started
                        ? new ToolResultError("ToolOutcomeUnknownError", SessionRecoveryCodes.ToolOutcomeUnknown)
                        : new ToolResultError("ToolNotStartedError", SessionRecoveryCodes.ToolNotStarted))
                {
                    Seq = new SessionSeq(seq),
                    Time = last.Time,

                    // 来源引用只在"确实有开始记录"时给出：指一个不存在的开始序号
                    // 会让表面层在重建引用图时报错，而那条错误指向的是这里。
                    SurfaceOp = SurfaceOp.Append,
                    SourceEventSeqs = started ? [pending.CallSeq!.Value] : null,
                });

                seq++;
            }

            return results;
        }

        /// <summary>一个待定的工具调用。</summary>
        private sealed class PendingCall
        {
            /// <summary>构造一个待定调用。</summary>
            /// <param name="turn">请求它的回合。</param>
            /// <param name="step">请求它的步。</param>
            public PendingCall(long turn, long step)
            {
                Turn = turn;
                Step = step;
            }

            /// <summary>请求它的回合。</summary>
            public long Turn { get; }

            /// <summary>请求它的步。</summary>
            public long Step { get; }

            /// <summary>它对应的 <c>tool/call</c> 序号；没记到开始就是空。</summary>
            public SessionSeq? CallSeq { get; set; }
        }
    }
}
