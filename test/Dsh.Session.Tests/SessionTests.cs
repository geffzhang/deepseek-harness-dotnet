namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>
/// <see cref="Session"/> 本体：日志与序号、三个边界、五个折叠缓存、单写者语义。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>session.spec.ts</c> 1,820 行里，<c>Session</c> 那半边（25–1257 行）有一大半
/// 是"从一段**畸形 JSON** 构造事件"的用例：<c>surfaceOp</c> 形状不对、<c>data</c> 是
/// 稀疏数组、头是 <c>'old-header'</c> 字符串、事件外壳带自定义原型。这些值在本仓
/// **构造不出来**——事件是具名 record，头是 <c>sealed record</c>——所以拒绝它们的位置
/// 搬到了 JSONL 读取器（`C115`，随 B3.1e）。本文件覆盖的是**类型能表达的那部分**：
/// 序号连续、表面跃迁、头字段越界、边界关系、缓存失效、以及单写者的三条。
/// </para>
/// <para>
/// 剩下那半边（<c>SessionStore</c>）是 B3.1e，本文件不碰。
/// </para>
/// </remarks>
public sealed class SessionTests
{
    private static SessionId Sid(string value) => new(value);

    private static SessionSeq S(int value) => new(value);

    private static UserMessageEvent UserMessage(string text) =>
        new(Messages.CreateUserMessage([new TextBlock(text)])) { SurfaceOp = SurfaceOp.Append };

    private static AssistantMessageEvent AssistantMessage(string text) =>
        new(
            1,
            1,
            Messages.CreateAssistantMessage([new TextBlock(text)], "mock", "mock"),
            []) { SurfaceOp = SurfaceOp.Append };

    private static ToolResultEvent ToolResult(string callId, string text) =>
        new(
            1,
            1,
            Messages.CreateToolResultMessage(new ToolCallId(callId), [new TextBlock(text)], isError: false))
        { SurfaceOp = SurfaceOp.Append };

    // ---- 表面视图与派生 -----------------------------------------------------

    [Fact]
    public void Surface_IsOneStableView()
    {
        var session = Session.Create(Sid("surface-view"));

        Assert.Same(session.Surface, session.Surface);
    }

    [Fact]
    public void DeriveMessages_WalksTheSurface_NotTheRawLog()
    {
        var session = Session.Create(Sid("s1"));

        session.Append(new TurnStartEvent(1));
        session.Append(UserMessage("hello"));
        session.Append(new AssistantAttemptEvent(1, 1, []));
        session.Append(AssistantMessage("let me check"));
        session.Append(ToolResult("c1", "ok"));
        session.Append(new TurnEndEvent(1, new CompletedTurnEnd()));

        var messages = session.DeriveMessages();

        // 原始 chunk / 回合边界不进派生历史：只有那五类消息类的表面节点算。
        Assert.Equal(3, messages.Count);
        Assert.IsType<UserMessage>(messages[0]);
        Assert.IsType<AssistantMessage>(messages[1]);
        Assert.IsType<ToolResultMessage>(messages[2]);
    }

    [Fact]
    public void DeriveMessages_DropsAnEmptyAssistantMessage()
    {
        var session = Session.Create(Sid("empty-assistant"));
        session.Append(new AssistantMessageEvent(
            1, 1, Messages.CreateAssistantMessage([], "mock", "mock"), []) { SurfaceOp = SurfaceOp.Append });

        Assert.Empty(session.DeriveMessages());
        // 事件本身在日志里，也在表面上——只是派生不出消息。
        Assert.Single(session.SnapshotEvents());
        Assert.Single(session.Surface.Nodes);
    }

    [Fact]
    public void DeriveMessages_ReturnsAFreshArrayEachCall()
    {
        var session = Session.Create(Sid("fresh-array"));
        session.Append(UserMessage("a"));

        var first = session.DeriveMessages();
        var second = session.DeriveMessages();

        Assert.NotSame(first, second);
        Assert.Same(first[0], second[0]); // 消息本身是共享的
    }

    [Fact]
    public void DeriveMessages_RebuildsAfterAReplacement()
    {
        var session = Session.Create(Sid("replacement"));
        session.Append(UserMessage("a"));
        session.Append(UserMessage("b"));
        Assert.Equal(2, session.DeriveMessages().Count);

        // 用一条替换把两个节点换成一个：内容代变化 → 派生缓存从头重建。
        session.Append(new UserMessageEvent(Messages.CreateUserMessage([new TextBlock("ab")]))
        {
            SurfaceOp = SurfaceOp.Replace(S(0), S(1)),
            SourceEventSeqs = [S(0), S(1)],
        });

        var messages = session.DeriveMessages();
        Assert.Single(messages);
        Assert.Equal("ab", Assert.IsType<TextBlock>(messages[0].Content[0]).Text);
    }

    [Fact]
    public void DeriveEventMessage_ProjectsWithoutTouchingTheLog()
    {
        var session = Session.Create(Sid("project"));
        var original = session.Append(UserMessage("a"));

        var projected = session.DeriveEventMessage(original);

        Assert.Same(Assert.IsType<UserMessageEvent>(original).Message, projected);
        Assert.Same(original, session.EventAt(S(0)));
    }

    // ---- 序号与三个边界 -----------------------------------------------------

    [Fact]
    public void Append_AssignsSeqAndTime_AndIsTheSeqEqualsLengthContract()
    {
        var session = Session.Create(Sid("assign"));
        Assert.Equal(0, session.Seq.Value);

        var first = session.Append(new TurnStartEvent(1));
        var second = session.Append(new TurnEndEvent(1, new CompletedTurnEnd()));

        Assert.Equal(0, first.Seq.Value);
        Assert.Equal(1, second.Seq.Value);
        Assert.Equal(2, session.Seq.Value);
        Assert.True(first.Time > 0);
        Assert.Same(first, session.EventAt(S(0)));
        Assert.Same(second, session.EventAt(S(1)));
        Assert.Null(session.EventAt(S(2)));
    }

    [Fact]
    public void FreshSession_HasNoSeedMarker_AndFirstLiveSeqIsZero()
    {
        var fresh = Session.Create(Sid("fresh-empty"));

        Assert.Empty(fresh.SnapshotEvents());
        Assert.Equal(0, fresh.FirstLiveSeq.Value);
        Assert.Equal(0, fresh.FirstLifecycleSeq.Value);
        Assert.Equal(0, fresh.InheritedEventCount.Value);
        Assert.False(fresh.Header.IsSeeded);
    }

    [Fact]
    public void ExplicitlyEmptySeed_GetsAResumeMarker_AndIsNotAFreshSession()
    {
        var resumed = Session.Create(Sid("resumed-empty"), []);

        Assert.Equal(0, resumed.FirstLiveSeq.Value);
        var marker = Assert.IsType<SessionEndSeedEvent>(Assert.Single(resumed.SnapshotEvents()));
        Assert.False(marker.Inherited);
        Assert.Equal(1, resumed.Seq.Value);

        // 重开一份：Seed 不是空数组，而是那条标记，于是"末尾已是 end-seed"成立 → 不再追加。
        var reopened = Session.Create(Sid("reopened-empty"), resumed.SnapshotEvents());
        Assert.Equal(1, reopened.FirstLiveSeq.Value);
        Assert.Single(reopened.SnapshotEvents());
        // 快照构造复制了外壳（`with { }`），所以是**值相等**而不是同一个实例。
        Assert.Equal(resumed.SnapshotEvents()[0], reopened.SnapshotEvents()[0]);
    }

    [Fact]
    public void SeededReplay_ReproducesTheHistoryAndAppendsOneMarker()
    {
        var original = Session.Create(Sid("s3"));
        original.Append(new TurnStartEvent(1));
        original.Append(UserMessage("q"));
        original.Append(AssistantMessage("a"));
        original.Append(new TurnEndEvent(1, new CompletedTurnEnd()));

        var replayed = Session.Create(Sid("s3-replay"), original.SnapshotEvents());

        Assert.Equal(original.DeriveMessages().Count, replayed.DeriveMessages().Count);
        Assert.Equal(original.Seq.Value + 1, replayed.Seq.Value);
        Assert.Equal(original.Seq.Value, replayed.FirstLiveSeq.Value);

        var seed = replayed.SnapshotEvents(SessionLogOffset.Zero, original.Seq);
        Assert.Equal(original.Seq.Value, seed.Count);
        for (var index = 0; index < seed.Count; index++)
        {
            // 上游这里断言的是 `toEqual`（深相等）：`Session.create` 的快照语义
            // 经一次 JSON 往返，产出的也是新对象。
            //
            // **本仓不能直接 `Assert.Equal(事件, 事件)`**：事件的相等性来自 record，
            // 而 `Message.Content` 是 `IReadOnlyList`，记录对它做**引用**比较。
            // 种子经过脱钩（`SessionEventSnapshot`）之后内容列表是新的实例，
            // 于是整条事件的相等性必然为假——那正是"复制发生了"的证据，不是回归。
            // 所以这里逐字段比到内容块一级（块本身是标量 record，按值相等）。
            AssertSameEventData(original.SnapshotEvents()[index], seed[index]);
        }

        Assert.False(Assert.IsType<SessionEndSeedEvent>(replayed.SnapshotEvents()[^1]).Inherited);
    }

    /// <summary>逐字段比两条事件的数据，而不是比记录相等性（内容列表是引用比）。</summary>
    /// <param name="expected">期望的事件。</param>
    /// <param name="actual">实际的事件。</param>
    /// <remarks>
    /// <b>只覆盖 Replay 用例里会出现的四种事件。</b> 写成"支持全部事件类型"会变成一份
    /// 与产品实现并列的第二套走查——那种并列写法在这里没有收益：
    /// 复原的完整性已经由 <see cref="SessionEventSnapshotTests"/> 从脱钩一侧覆盖。
    /// </remarks>
    private static void AssertSameEventData(SessionEvent expected, SessionEvent actual)
    {
        Assert.Equal(expected.GetType(), actual.GetType());
        Assert.Equal(expected.Seq, actual.Seq);
        Assert.Equal(expected.Time, actual.Time);

        switch (expected)
        {
            case TurnStartEvent start:
                Assert.Equal(start.Turn, Assert.IsType<TurnStartEvent>(actual).Turn);
                break;
            case TurnEndEvent end:
                Assert.Equal(end.Turn, Assert.IsType<TurnEndEvent>(actual).Turn);
                Assert.Equal(end.Reason, Assert.IsType<TurnEndEvent>(actual).Reason);
                break;
            case UserMessageEvent user:
                Assert.Equal(user.Message.Id, Assert.IsType<UserMessageEvent>(actual).Message.Id);
                Assert.Equal(user.Message.Content, Assert.IsType<UserMessageEvent>(actual).Message.Content);
                break;
            case AssistantMessageEvent assistant:
                Assert.Equal(
                    assistant.Message.Id,
                    Assert.IsType<AssistantMessageEvent>(actual).Message.Id);
                Assert.Equal(
                    assistant.Message.Content,
                    Assert.IsType<AssistantMessageEvent>(actual).Message.Content);
                break;
            default:
                Assert.Fail($"replay assertion needs a case for {expected.GetType().Name}");
                break;
        }
    }

    [Fact]
    public void OwnEventsAndIsOwnSeq_SplitAtTheInheritedCount()
    {
        var parent = Session.Create(Sid("parent"));
        parent.Append(new TurnStartEvent(1));
        parent.Append(new TurnEndEvent(1, new CompletedTurnEnd()));

        var seed = SessionForkSeed.Build(parent.SnapshotEvents(), S(0));

        var child = Session.Create(
            Sid("child"),
            seed,
            new SessionHeader { Id = Sid("child"), CreatedAt = 1, IsSeeded = true, ParentSession = Sid("parent") },
            new SessionLogOffset(1));

        Assert.Equal(1, child.InheritedEventCount.Value);
        // 继承前缀 1 条；子会话自有的是标记 + 合成关闭事件，所以是 2 条而不是 1 条。
        Assert.Equal(2, child.OwnEvents().Count);
        Assert.False(child.IsOwnSeq(S(0)));
        Assert.True(child.IsOwnSeq(S(1)));
        Assert.False(child.IsOwnSeq(new SessionSeq(child.Seq.Value)));
    }

    // ---- 边界校验 -----------------------------------------------------------

    [Fact]
    public void SeededHeader_RequiresAnExplicitSeed()
    {
        var header = new SessionHeader { Id = Sid("seeded"), CreatedAt = 1, IsSeeded = true };

        var error = Assert.Throws<InvalidOperationException>(
            () => Session.Create(Sid("seeded"), header: header));

        Assert.Equal("seeded session requires an explicit constructor seed", error.Message);
    }

    [Fact]
    public void SeededHeader_RequiresAnInheritedEventCount()
    {
        var header = new SessionHeader { Id = Sid("seeded"), CreatedAt = 1, IsSeeded = true };

        var error = Assert.Throws<InvalidOperationException>(
            () => Session.Create(Sid("seeded"), [], header));

        Assert.Equal("seeded session requires an inherited event count", error.Message);
    }

    [Fact]
    public void UnseededHeader_RejectsANonZeroInheritedCount()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => Session.Create(Sid("plain"), [], inheritedEventCount: new SessionLogOffset(1)));

        Assert.Equal("unseeded session inherited event count must be 0", error.Message);
    }

    [Fact]
    public void InheritedCount_CannotExceedTheLog()
    {
        var header = new SessionHeader { Id = Sid("over"), CreatedAt = 1, IsSeeded = true };

        var error = Assert.Throws<InvalidOperationException>(
            () => Session.Create(Sid("over"), [], header, new SessionLogOffset(1)));

        Assert.Equal("session inherited event count exceeds its event log", error.Message);
    }

    [Fact]
    public void SeededConstructorSeed_MustEqualItsInheritedPrefix()
    {
        var header = new SessionHeader { Id = Sid("cut"), CreatedAt = 1, IsSeeded = true };

        // 两条事件、继承前缀 1 条，而第 1 条不是 inherited 标记 → 切点无从判断。
        var error = Assert.Throws<InvalidOperationException>(
            () => Session.Create(
                Sid("cut"),
                [new TurnStartEvent(1) { Seq = S(0) }, new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = S(1) }],
                header,
                new SessionLogOffset(1)));

        Assert.Equal(
            "seeded session constructor seed must equal its inherited prefix or mark its inherited cut",
            error.Message);
    }

    [Fact]
    public void InheritedCount_MustIdentifyTheFinalInheritedMarker()
    {
        var header = new SessionHeader { Id = Sid("final"), CreatedAt = 1, IsSeeded = true };

        var error = Assert.Throws<InvalidOperationException>(
            () => Session.Create(
                Sid("final"),
                [
                    new SessionEndSeedEvent(Inherited: true) { Seq = S(0) },
                    new SessionEndSeedEvent(Inherited: true) { Seq = S(1) },
                ],
                header,
                new SessionLogOffset(0)));

        Assert.Equal("session inherited event count must identify the final inherited marker", error.Message);
    }

    [Fact]
    public void Seed_RejectsANonContiguousSeq()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => Session.Create(
                Sid("gap"),
                [new TurnStartEvent(1) { Seq = S(0) }, new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = S(2) }]));

        Assert.Equal(
            "seed event at index 1 has seq 2 (expected 1); seed must be contiguous from 0",
            error.Message);
    }

    [Fact]
    public void Seed_RejectsAnInvalidSurfaceTransition_WithTheIndexInTheMessage()
    {
        // 表面节点 0 只能被"一条系统消息覆盖且只覆盖它"，拿一条 user 消息去替换它不成立。
        var error = Assert.Throws<InvalidOperationException>(
            () => Session.Create(
                Sid("bad-transition"),
                [
                    new UserMessageEvent(Messages.CreateUserMessage([new TextBlock("u")]))
                    {
                        Seq = S(0),
                        SurfaceOp = SurfaceOp.Replace(S(0), S(0)),
                        SourceEventSeqs = [S(0)],
                    },
                ]));

        Assert.StartsWith("invalid seed event at index 0: ", error.Message);
    }

    // ---- 五个折叠缓存 -------------------------------------------------------

    [Fact]
    public void SnapshotEvents_ReusesTheFullSnapshot_AndPreviousOnesStayStable()
    {
        var session = Session.Create(Sid("snapshot-cache"));
        session.Append(new TurnStartEvent(1));

        var first = session.SnapshotEvents();
        var again = session.SnapshotEvents();
        Assert.Same(first, again);

        session.Append(new TurnEndEvent(1, new CompletedTurnEnd()));

        var third = session.SnapshotEvents();
        Assert.NotSame(first, third);
        Assert.Single(first);      // 调用方手上那份不会变长
        Assert.Equal(2, third.Count);
    }

    [Fact]
    public void SnapshotEvents_SlicesHalfOpenRanges()
    {
        var session = Session.Create(Sid("slice"));
        session.Append(new TurnStartEvent(1));
        session.Append(new TurnEndEvent(1, new CompletedTurnEnd()));
        session.Append(new TurnStartEvent(2));

        var middle = session.SnapshotEvents(new SessionLogOffset(1), new SessionLogOffset(2));
        Assert.Single(middle);
        Assert.IsType<TurnEndEvent>(middle[0]);

        Assert.Empty(session.SnapshotEvents(new SessionLogOffset(2), new SessionLogOffset(2)));
        // 越界端点按日志长度截断，与 JS 的 slice 一致。
        Assert.Equal(3, session.SnapshotEvents(new SessionLogOffset(0), new SessionLogOffset(99)).Count);
    }

    [Fact]
    public void RequestHeader_FoldsIncrementally()
    {
        var session = Session.Create(Sid("header"));
        Assert.Null(session.RequestHeader());

        session.Append(new RequestHeaderEvent(
            new EpochHeader { Config = new LlmCallConfig { Provider = "mock", Model = "mock" } },
            RequestHeaderReason.Initial));

        var folded = session.RequestHeader();
        Assert.NotNull(folded);
        Assert.Equal("mock", folded.Config.Model);

        session.Append(new RequestHeaderEvent(
            new EpochHeader { Config = new LlmCallConfig { Provider = "mock", Model = "next" } },
            RequestHeaderReason.Change));

        Assert.Equal("next", session.RequestHeader()!.Config.Model);
        // 增量：前一份不因为后来追加而变化。
        Assert.Equal("mock", folded!.Config.Model);
    }

    // ---- request/context 的活动折叠（上游 request-header.spec.ts:87 的六条里缺的三条） ----
    // 上游还有一条 "exposes a frozen record"：JS 要 Object.isFrozen 挡住可变对象，
    // 本仓 <see cref="RequestContext"/> 是不可变 record，这条判据没有靶子（形状缺口，不登号）。

    [Fact]
    public void RequestContext_FoldsTheWholeSeedOnFirstRead_TakingTheLastRecord()
    {
        // 折叠水位从 0 起、种子已在日志里 ⇒ 首次读取必须把整段种子折完，取最后一条，
        // 而不是"从水位之后才折"把种子跳掉（上游注释原文的要点）。
        var seed = new SessionEvent[]
        {
            new TurnStartEvent(1) { Seq = S(0) },
            new RequestContextEvent(new RequestContext("mock", "m", 128_000)) { Seq = S(1) },
            new RequestContextEvent(new RequestContext("mock", "later", 256_000)) { Seq = S(2) },
        };
        var session = Session.Create(Sid("seeded-context"), seed);

        Assert.Equal(new RequestContext("mock", "later", 256_000), session.RequestContext());
    }

    [Fact]
    public void RequestContext_AdvancesAcrossAppends_AndSkipsUnrelatedEvents()
    {
        var session = Session.Create(Sid("incremental-context"));
        session.Append(new TurnStartEvent(1));
        session.Append(new RequestContextEvent(new RequestContext("mock", "m", 128_000)));
        Assert.Equal(new RequestContext("mock", "m", 128_000), session.RequestContext());

        session.Append(UserMessage("unrelated"));
        Assert.Equal(new RequestContext("mock", "m", 128_000), session.RequestContext());

        session.Append(new RequestContextEvent(new RequestContext("mock", "next", 64_000)));
        Assert.Equal(new RequestContext("mock", "next", 64_000), session.RequestContext());

        // 没有能力字段的记录也照样是"最新那份"，逐字段替换而不是合并。
        session.Append(new RequestContextEvent(new RequestContext("mock", "unknown")));
        Assert.Equal(new RequestContext("mock", "unknown"), session.RequestContext());
    }

    [Fact]
    public void RequestContext_FoldsABatchAppendedBetweenTwoReads()
    {
        var session = Session.Create(Sid("batched-context"));
        session.Append(new TurnStartEvent(1));
        session.Append(new RequestContextEvent(new RequestContext("mock", "m", 128_000)));
        Assert.Equal(new RequestContext("mock", "m", 128_000), session.RequestContext());

        // 两次读取之间追加了**一批**：中间夹无关事件也不许把后面的 context 漏掉。
        session.Append(new RequestContextEvent(new RequestContext("mock", "m", 200_000)));
        session.Append(UserMessage("unrelated"));
        session.Append(new RequestContextEvent(new RequestContext("mock", "m", 300_000)));

        Assert.Equal(300_000L, session.RequestContext()!.ContextWindow);
    }

    [Fact]
    public void RequestContext_KeepsTheLatestRouteMetadata()
    {
        var session = Session.Create(Sid("context"));
        Assert.Null(session.RequestContext());

        session.Append(new RequestContextEvent(new RequestContext("mock", "a", 100)));
        session.Append(new TurnStartEvent(1));
        session.Append(new RequestContextEvent(new RequestContext("mock", "b")));

        var context = session.RequestContext();
        Assert.Equal("b", context!.Model);
        Assert.Null(context.ContextWindow);
    }

    [Fact]
    public void ToolHistory_ConsumesOnlyUnseenEvents()
    {
        var session = Session.Create(Sid("tool-history"));
        var empty = session.ToolHistory();
        Assert.Empty(empty.Tools);

        session.Append(new RequestHeaderEvent(
            new EpochHeader
            {
                Config = new LlmCallConfig { Provider = "mock", Model = "mock" },
                Tools = [new ToolSchema("echo", "echo back", new Dictionary<string, object?> { ["type"] = "object" })],
            },
            RequestHeaderReason.Initial));

        Assert.Single(session.ToolHistory().Tools);
        // 再读一次是同一份（没有新事件）。
        Assert.Same(session.ToolHistory(), session.ToolHistory());
    }

    // ---- 单写者语义 ---------------------------------------------------------

    [Fact]
    public void DetachedSession_PublishesNothing()
    {
        var session = Session.Create(Sid("detached"));
        session.Append(new TurnStartEvent(1));

        Assert.Single(session.SnapshotEvents());
    }

    [Fact]
    public void ReentrantAppendFromAnObserver_IsRejected_ButDoesNotFailTheOuterCommit()
    {
        var session = Session.Create(Sid("reentrant"));
        Exception? captured = null;
        session.Publication = new TestPublication(session)
        {
            Observer = (owner, _) =>
            {
                try
                {
                    owner.Append(new TurnEndEvent(9, new CompletedTurnEnd()));
                }
                catch (InvalidOperationException error)
                {
                    captured = error;
                }
            },
        };

        session.Append(new TurnStartEvent(1));

        Assert.Equal(
            "session append cannot reenter while another append is being published",
            Assert.IsType<InvalidOperationException>(captured).Message);
        // 内层被拒，外层照常提交——这正是上游那条"含住重入的观察者 append"的语义。
        Assert.Single(session.SnapshotEvents());
        Assert.Equal(1, session.Seq.Value);
    }

    [Fact]
    public void ObserversAreResolvedBeforeThePush_AndInvokedAfterIt()
    {
        var session = Session.Create(Sid("two-phase"));
        var publication = new TestPublication(session);
        session.Publication = publication;

        session.Append(new TurnStartEvent(1));

        Assert.Equal(0, publication.SeqAtResolve);   // 还没进日志
        Assert.Equal(1, publication.SeqAtInvoke);    // 已经在日志里
        Assert.Equal(["resolve:0", "invoke:0"], publication.Trace);
    }

    [Fact]
    public void ADetachRequestedDuringTheAppend_WaitsForTheAppendToUnwind()
    {
        var session = Session.Create(Sid("deferred-detach"));
        var publication = new TestPublication(session) { RequestDetachOnResolve = true };
        session.Publication = publication;

        session.Append(new TurnStartEvent(1));

        Assert.Equal(["resolve:0", "invoke:0", "detach"], publication.Trace);
        Assert.Equal(1, publication.DetachCalls);
        // 卸载之后接缝已经摘掉，`Appending` 也回落到假。
        Assert.False(publication.Appending);
    }

    [Fact]
    public void ADetachRequestedWhileAnnouncing_IsNotTakenDuringTheAppend()
    {
        var session = Session.Create(Sid("announcing-detach"));
        var publication = new TestPublication(session) { RequestDetachOnResolve = true, Announcing = true };
        session.Publication = publication;

        session.Append(new TurnStartEvent(1));

        Assert.Equal(["resolve:0", "invoke:0"], publication.Trace);
        Assert.Equal(0, publication.DetachCalls);
        Assert.True(publication.DetachRequested);
    }

    /// <summary>一个记账用的发布接缝：把"什么时候被问到、什么时候被调用"写成一条轨迹。</summary>
    private sealed class TestPublication : ISessionPublication
    {
        private readonly Session _session;

        public TestPublication(Session session) => _session = session;

        public bool Appending { get; set; }

        public bool Announcing { get; set; }

        public bool DetachRequested { get; private set; }

        public bool RequestDetachOnResolve { get; init; }

        public Action<Session, SessionEvent>? Observer { get; init; }

        public int DetachCalls { get; private set; }

        public long SeqAtResolve { get; private set; } = -1;

        public long SeqAtInvoke { get; private set; } = -1;

        public List<string> Trace { get; } = [];

        bool ISessionPublication.Announcing => Announcing;

        bool ISessionPublication.DetachRequested => DetachRequested;

        public IReadOnlyList<Func<object?>> ResolveEventCallbacks(SessionEvent evt)
        {
            SeqAtResolve = _session.Seq.Value;
            Trace.Add($"resolve:{evt.Seq.Value}");

            if (RequestDetachOnResolve)
            {
                DetachRequested = true;
            }

            return Observer is null ? [] : [() => { Observer(_session, evt); return null; }];
        }

        public void InvokeEventObservers(SessionEvent evt, IReadOnlyList<Func<object?>> callbacks)
        {
            SeqAtInvoke = _session.Seq.Value;
            Trace.Add($"invoke:{evt.Seq.Value}");

            foreach (var callback in callbacks)
            {
                try
                {
                    callback();
                }
                catch (InvalidOperationException)
                {
                    // 与存储侧的实现一样：观察者的失败被吞掉，不外溢成提交失败。
                }
            }
        }

        void ISessionPublication.Detach()
        {
            DetachCalls++;
            Trace.Add("detach");
            DetachRequested = false;
        }
    }
}
