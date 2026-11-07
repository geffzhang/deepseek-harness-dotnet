namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>
/// 会话日志的三条性质（上游 <c>packages/core/session/tests/properties.spec.ts</c> 的
/// <c>:115</c>／<c>:126</c>／<c>:136</c>，<c>describe('Session properties')</c> 里的三条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：按 §198 换族。</b> §274 收口 <c>agent-loop/tests/properties.spec.ts</c>
/// 之后，余账里的 <c>session/tests/properties.spec.ts</c> 其实是<b>同一个
/// <c>describe('Session properties')</c> 的 6 条</b>（<c>:100</c>／<c>:107</c>／
/// <c>:115</c>／<c>:126</c>／<c>:136</c>／<c>:161</c>），比 §274 更容易凑一族。
/// 逐格判重后取三条真缺口：
/// ① <c>:100</c>「同一日志两次派生相同」已由
/// <c>SessionTests.DeriveMessages_ReturnsAFreshArrayEachCall</c> 的
/// <c>Assert.Same(first[0], second[0])</c>（共享冻结投影，比深比较更强）与
/// §272 <c>SessionDerivedCacheTests</c> 的逐位 <c>Project</c> 覆盖；
/// ② <c>:107</c>「seq 从 0 连续」已由
/// <c>SessionTests.Append_AssignsSeqAndTime_AndIsTheSeqEqualsLengthContract</c>
/// 与 <c>Seed_RejectsANonContiguousSeq</c> 覆盖大半；
/// ③ <c>:161</c> 的 <c>Object.isFrozen</c> 在本仓无等价物，
/// <c>sealed record</c>＋<c>init</c>-only 已由类型系统保证，其等价后果
/// （派生不改日志、每次返回新数组且共享投影）由 §272 T3 判过。
/// <b>剩下三条不是既有同族判据的重复，逐一点名：</b>
/// <c>SessionTests.SeededReplay_ReproducesTheHistoryAndAppendsOneMarker</c>
/// 只判 <c>Assert.Equal(original.DeriveMessages().Count, replayed.DeriveMessages().Count)</c>
/// —— <b>只比条数、不比内容</b>，也没判「派生结果与逐事件投影 oracle 一致」；
/// <c>SessionTests.ExplicitlyEmptySeed_GetsAResumeMarker_AndIsNotAFreshSession</c>
/// 里的 <c>reopened</c> 是<b>空 seed 的特例</b>，只判 <c>Assert.Single</c>
/// 与一条事件的值相等，不判任意长度日志、不判两次重开后派生历史仍一致；
/// <c>SessionTests.DeriveMessages_WalksTheSurface_NotTheRawLog</c>
/// 是<b>一种固定交错</b>，只判 3 条消息的类型，不判任意交错下的逐位一致，
/// 也不判「噪声真的进了日志」这个正对照。
/// <b>Count 相等 ≠ 派生内容逐位一致；空 seed 特例 ≠ 任意日志的幂等重开；
/// 固定交错 ≠ 任意交错保持各流相对顺序。</b>
/// </para>
/// <para>
/// <b>形状差（均为夹具写法等价物，不新增差异号）：</b>
/// ① <c>fc.assert(fc.property(logArb, ...))</c> 上游 <c>logArb</c> 是
/// <c>fc.array(anyEventArb, { maxLength: 25 })</c> ⇒ 按 <c>maxLength</c>
/// 取固定边界样本 <c>1</c>／<c>6</c>／<c>25</c> 条，
/// <b>期望值仍动态生成</b>（<c>Project(original.DeriveMessages())</c>），不把 N 写死；
/// ② <c>:136</c> 的两条流各 <c>maxLength: 12</c> ⇒ 边界样本
/// <c>(1,0)/(1,1)/(3,6)/(6,12)/(12,12)</c>，
/// <c>fc.infiniteStream(fc.boolean())</c> ⇒ 四种确定性交错策略
/// （噪声优先／消息优先／交替／固定伪随机）；
/// ③ <c>messageEventArb</c> 的四支 ⇒ 用户消息、无 usage 助手、带 usage 助手、
/// 工具结果四类轮换；<c>nonMessageEventArb</c> 的五支 ⇒
/// <c>turn/start</c>／<c>turn/end</c>／<c>step/start</c>／<c>step/end</c>／
/// <c>assistant/attempt</c> 五类轮换；
/// ④ <c>toEqual</c> 深比较在 C# 是 record 的<b>引用</b>比较
/// （<c>Message.Content</c> 是容器字段）⇒ 逐字段压到内容块一级的
/// <c>Project</c>／<c>ProjectEvents</c>，与 §272 同一套写法；
/// ⑤ <c>Session.create(id, seed)</c> ⇒ <c>Session.Create(id, seed)</c>；
/// <c>session.snapshotEvents().slice(0, original.seq)</c> ⇒
/// <c>SnapshotEvents(SessionLogOffset.Zero, original.Seq)</c>；
/// ⑥ 上游 <c>assistant/attempt</c> 的 <c>text-chunks</c> 流在本仓用空流，
/// 它不带 <c>SurfaceOp</c>、不进表面 ⇒ 观察面逐位不变。
/// </para>
/// <para>
/// <b>⚠️ 判据补格（上游没断过的那一半）：</b>
/// T1 补「原始派生非空」正对照（否则两条空列表的相等是死断言）、
/// 「派生条数恰等于消息事件数」、<c>FirstLiveSeq</c>、
/// 末条是未继承的 <c>SessionEndSeedEvent</c>，以及
/// <b>不经过表面节点折叠的逐事件投影 oracle</b>
/// （<c>DeriveEventMessage</c> 逐条拼出）—— 这是打破「两边对称比较」的独立路径；
/// T2 补「<c>once</c> 末尾确实是 end-seed」正对照（否则「不再追加」是死断言）、
/// <c>Seq</c>／<c>FirstLiveSeq</c> 逐位相等、两次重开后派生历史仍与原始一致；
/// T3 补「噪声真的进了日志」与「消息流非空」两个正对照、
/// 以及<b>交错保持两流各自的相对顺序</b>（上游注释明确要求
/// <c>preserves each stream's relative order</c>，不是固定交替）——
/// 少了这两格，交错器写错也会绿。
/// </para>
/// <para>
/// <b>⚠️ 变异方向的判据（写变异前先问「这一刻有没有落差」）：</b>
/// T1／T3 都是「两边对称比较」，凡是对称地改
/// <c>DeriveMessages()</c>／<c>SessionEventSnapshot.Capture</c>
/// （后者同时被 <c>AppendCore</c> 与 seed 循环调用）都会<b>绿得有理</b>。
/// 有落差的方向只有三类：
/// <b>① 只有 replay 才走</b>（<c>Session.Create</c> 构造末尾的
/// <c>end-seed</c> 追加闸门，<c>src/Dsh.Session/Session.cs:225-229</c>）；
/// <b>② 只有「含噪声」才走</b>（<c>SurfaceFold.ApplyPlan</c> 的
/// append 分支，<c>src/Dsh.Session/SurfaceFold.cs:319</c>）；
/// <b>③ 只有逐事件投影 oracle 才走</b>（不经过 <c>Nodes</c>）。
/// </para>
/// </remarks>
public sealed class SessionPropertiesTests
{
    /// <summary>上游 <c>logArb</c> 的 <c>maxLength: 25</c> ⇒ 下界／中段／上界。</summary>
    private static readonly int[] LogLengths = [1, 6, 25];

    /// <summary>上游 <c>:136</c> 两条流各 <c>maxLength: 12</c> ⇒ 边界样本。</summary>
    private static readonly (int Messages, int Noise)[] InterleavingSamples =
    [
        (1, 0),
        (1, 1),
        (3, 6),
        (6, 12),
        (12, 12),
    ];

    private static readonly Interleaving[] Interleavings =
    [
        Interleaving.NoiseFirst,
        Interleaving.MessagesFirst,
        Interleaving.Alternating,
        Interleaving.PseudoRandom,
    ];

    private static SessionId Sid(string stem, int index) => new($"{stem}-{index}");

    // ---- 上游 messageEventArb 的四支 -----------------------------------------

    private static UserMessageEvent UserText(string text) =>
        new(Messages.CreateUserMessage([new TextBlock(text)]))
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static AssistantMessageEvent AssistantText(string text, bool withUsage) =>
        new(
            1,
            1,
            Messages.CreateAssistantMessage([new TextBlock(text)], "mock", "mock"),
            [],
            withUsage ? new TokenUsage(1, 1) : null)
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static ToolResultEvent ToolText(string callId, string text) =>
        new(
            1,
            1,
            Messages.CreateToolResultMessage(new ToolCallId(callId), [new TextBlock(text)], isError: false))
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static SessionEvent MessageEventAt(int index) => (index % 4) switch
    {
        0 => UserText($"u-{index}"),
        1 => AssistantText($"a-{index}", withUsage: false),
        2 => AssistantText($"a-{index}-usage", withUsage: true),
        _ => ToolText($"c-{index}", $"r-{index}"),
    };

    // ---- 上游 nonMessageEventArb 的五支 --------------------------------------

    private static SessionEvent NoiseEventAt(int index) => (index % 5) switch
    {
        0 => new TurnStartEvent(1),
        1 => new TurnEndEvent(1, new CompletedTurnEnd()),
        2 => new StepStartEvent(1, 1),
        3 => new StepEndEvent(1, 1),
        _ => new AssistantAttemptEvent(1, 1, []),
    };

    private static List<SessionEvent> MixedLog(int length)
    {
        var events = new List<SessionEvent>(length);
        for (var index = 0; index < length; index++)
        {
            events.Add(index % 3 == 0 ? MessageEventAt(index) : NoiseEventAt(index));
        }

        return events;
    }

    private static Session Build(string stem, int index, IEnumerable<SessionEvent> events)
    {
        var session = Session.Create(Sid(stem, index));
        foreach (var evt in events)
        {
            session.Append(evt);
        }

        return session;
    }

    // ---- toEqual 的等价物：逐字段压到内容块一级 -------------------------------

    private static string ContentText(IReadOnlyList<ContentBlock> content) =>
        string.Join(",", content.Select(block => block switch
        {
            TextBlock text => "text:" + text.Text,
            _ => block.GetType().Name,
        }));

    private static List<string> Project(IEnumerable<Message> messages) =>
        messages.Select(message => string.Join(
            "|",
            message.GetType().Name,
            message.Role,
            message.Source.Kind,
            message.Id,
            message.Content.Count,
            ContentText(message.Content))).ToList();

    private static List<string> ProjectEvents(IEnumerable<SessionEvent> events) =>
        events.Select(evt => string.Join(
            "|",
            evt.GetType().Name,
            evt.Seq.Value,
            evt switch
            {
                SurfaceSessionEvent { SurfaceOp.IsReplace: true } => "replace",
                SurfaceSessionEvent => "append",
                _ => "log-only",
            },
            evt switch
            {
                UserMessageEvent user => "user:" + ContentText(user.Message.Content),
                AssistantMessageEvent assistant =>
                    "assistant:" + ContentText(assistant.Message.Content) + ":" + (assistant.Usage is not null),
                ToolResultEvent tool => "tool:" + ContentText(tool.Message.Content),
                SessionEndSeedEvent seed => "seed:" + seed.Inherited,
                TurnStartEvent start => "turn-start:" + start.Turn,
                TurnEndEvent end => "turn-end:" + end.Turn + ":" + end.Reason.GetType().Name,
                StepStartEvent step => "step-start:" + step.Turn + ":" + step.Step,
                StepEndEvent step => "step-end:" + step.Turn + ":" + step.Step,
                AssistantAttemptEvent attempt => "attempt:" + attempt.Stream.Count,
                _ => "",
            })).ToList();

    private static bool IsMessageEvent(SessionEvent evt) =>
        evt is UserMessageEvent or AssistantMessageEvent or ToolResultEvent;

    private static string Shape(SessionEvent evt) => evt switch
    {
        UserMessageEvent user => "user:" + ContentText(user.Message.Content),
        AssistantMessageEvent assistant => "assistant:" + ContentText(assistant.Message.Content),
        ToolResultEvent tool => "tool:" + ContentText(tool.Message.Content),
        TurnStartEvent start => "turn-start:" + start.Turn,
        TurnEndEvent end => "turn-end:" + end.Turn + ":" + end.Reason.GetType().Name,
        StepStartEvent step => "step-start:" + step.Turn + ":" + step.Step,
        StepEndEvent step => "step-end:" + step.Turn + ":" + step.Step,
        AssistantAttemptEvent attempt => "attempt:" + attempt.Stream.Count,
        _ => evt.GetType().Name,
    };

    // ---- 上游 :115 -----------------------------------------------------------

    /// <summary>
    /// <c>:115</c>：从任意日志重放一份种子会话，派生消息与事件前缀逐位一致，
    /// 且恰好长出一条 log-only 边界。
    /// </summary>
    [Fact]
    public void ReplayFromSeedReproducesTheDerivedHistoryIdentically()
    {
        foreach (var length in LogLengths)
        {
            var events = MixedLog(length);
            var original = Build("prop-replay", length, events);
            var originalMessages = original.DeriveMessages();
            var expectedMessageCount = events.Count(IsMessageEvent);

            // 正对照：派生历史非空、且条数恰等于消息事件数（噪声事件不进派生）。
            Assert.True(originalMessages.Count > 0, $"[{length}] 派生历史不该为空");
            Assert.Equal(expectedMessageCount, originalMessages.Count);

            var replayed = Session.Create(Sid("prop-replay-seeded", length), original.SnapshotEvents());

            // 上游 :119 `expect(replayed.deriveMessages()).toEqual(original.deriveMessages())`
            Assert.Equal(Project(originalMessages), Project(replayed.DeriveMessages()));

            // 上游 :121 `expect(replayed.snapshotEvents().slice(0, original.seq)).toEqual(original.snapshotEvents())`
            Assert.Equal(
                ProjectEvents(original.SnapshotEvents()),
                ProjectEvents(replayed.SnapshotEvents(SessionLogOffset.Zero, original.Seq)));

            // 上游 :122 `expect(replayed.seq).toBe(original.seq + 1)`
            Assert.Equal(original.Seq.Value + 1, replayed.Seq.Value);

            // 补格：边界位置、末条边界的形状，以及不经过表面折叠的独立 oracle。
            Assert.Equal(original.Seq.Value, replayed.FirstLiveSeq.Value);
            var marker = Assert.IsType<SessionEndSeedEvent>(replayed.SnapshotEvents()[^1]);
            Assert.False(marker.Inherited);

            var oracle = original.SnapshotEvents()
                .Select(original.DeriveEventMessage)
                .Where(message => message is not null)
                .Select(message => message!)
                .ToList();
            Assert.Equal(Project(oracle), Project(replayed.DeriveMessages()));
        }
    }

    // ---- 上游 :126 -----------------------------------------------------------

    /// <summary>
    /// <c>:126</c>：日志末尾已经是 <c>end-seed</c> 时再重开一次不再追加标记，
    /// 任意长度日志都成立（上游注：browsing a pickup 不能每次 open 都长一段）。
    /// </summary>
    [Fact]
    public void ReplayingALogThatAlreadyEndsInEndSeedAddsNoFurtherMarker()
    {
        foreach (var length in LogLengths)
        {
            var events = MixedLog(length);
            var original = Build("prop-idem", length, events);
            var once = Session.Create(Sid("prop-idem-once", length), original.SnapshotEvents());

            // 正对照：once 末尾真的是 end-seed，否则「不再追加」是死断言。
            Assert.IsType<SessionEndSeedEvent>(once.SnapshotEvents()[^1]);
            Assert.Equal(original.Seq.Value + 1, once.Seq.Value);

            var twice = Session.Create(Sid("prop-idem-twice", length), once.SnapshotEvents());

            // 上游 :132 `expect(twice.snapshotEvents()).toEqual(once.snapshotEvents())`
            Assert.Equal(ProjectEvents(once.SnapshotEvents()), ProjectEvents(twice.SnapshotEvents()));

            // 补格：长度／边界位置／末条形状，以及两次重开后的派生历史。
            Assert.Equal(once.Seq.Value, twice.Seq.Value);
            // ⚠️ 不判 `FirstLiveSeq` 相等：它是构造时 seed 的长度，第二次重开必然
            // 前移一格（把 once 的 marker 也算进继承前缀）——那正是「不再追加」的成因，
            // 上游 :132 只判日志逐位一致。改钉直接后果：marker 恰好一条。
            Assert.Single(twice.SnapshotEvents().OfType<SessionEndSeedEvent>());
            Assert.IsType<SessionEndSeedEvent>(twice.SnapshotEvents()[^1]);
            Assert.False(Assert.IsType<SessionEndSeedEvent>(twice.SnapshotEvents()[^1]).Inherited);
            Assert.Equal(Project(original.DeriveMessages()), Project(twice.DeriveMessages()));
            Assert.Equal(Project(once.DeriveMessages()), Project(twice.DeriveMessages()));
        }
    }

    // ---- 上游 :136 -----------------------------------------------------------

    /// <summary>
    /// <c>:136</c>：任意保持两流相对顺序的交错下，非消息事件都不改变派生历史。
    /// </summary>
    [Fact]
    public void NonMessageEventsNeverAffectDerivedHistoryAtAnyInterleaving()
    {
        var caseIndex = 0;
        foreach (var sample in InterleavingSamples)
        {
            var messages = Enumerable.Range(0, sample.Messages).Select(MessageEventAt).ToList();
            var noise = Enumerable.Range(0, sample.Noise).Select(NoiseEventAt).ToList();

            foreach (var strategy in Interleavings)
            {
                caseIndex++;
                var clean = Build("prop-noise-clean", caseIndex, messages);
                var interleaved = Interleave(messages, noise, strategy);
                var withNoise = Build("prop-noise-mixed", caseIndex, interleaved);

                // 正对照：噪声真的进了日志、消息流真的派生出了消息。
                Assert.Equal(sample.Messages, clean.SnapshotEvents().Count);
                Assert.Equal(sample.Messages + sample.Noise, withNoise.SnapshotEvents().Count);
                Assert.True(clean.DeriveMessages().Count > 0, $"[{sample}/{strategy}] 派生历史不该为空");

                // 上游 :156 `expect(withNoise).toEqual(clean)`
                Assert.Equal(Project(clean.DeriveMessages()), Project(withNoise.DeriveMessages()));

                // 补格：交错确实保持两流各自的相对顺序（不是固定交替，也不是丢事件）。
                Assert.Equal(
                    messages.Select(Shape),
                    withNoise.SnapshotEvents().Where(IsMessageEvent).Select(Shape));
                Assert.Equal(
                    noise.Select(Shape),
                    withNoise.SnapshotEvents().Where(evt => !IsMessageEvent(evt)).Select(Shape));
            }
        }
    }

    private enum Interleaving
    {
        NoiseFirst,
        MessagesFirst,
        Alternating,
        PseudoRandom,
    }

    /// <summary>
    /// 上游 <c>fc.infiniteStream(fc.boolean())</c> 的确定性等价物：
    /// 只按 <c>(mi, ni)</c> 决定先取哪一流，四条策略都保持各流自己的相对顺序。
    /// </summary>
    private static bool TakeNoise(Interleaving strategy, int messageIndex, int noiseIndex) => strategy switch
    {
        Interleaving.NoiseFirst => true,
        Interleaving.MessagesFirst => false,
        Interleaving.Alternating => (messageIndex + noiseIndex) % 2 == 0,
        _ => (messageIndex * 31 + noiseIndex * 17 + 7) % 5 < 2,
    };

    private static List<SessionEvent> Interleave(
        IReadOnlyList<SessionEvent> messages,
        IReadOnlyList<SessionEvent> noise,
        Interleaving strategy)
    {
        var result = new List<SessionEvent>(messages.Count + noise.Count);
        var messageIndex = 0;
        var noiseIndex = 0;
        while (messageIndex < messages.Count || noiseIndex < noise.Count)
        {
            var takeNoise = noiseIndex < noise.Count
                && (messageIndex >= messages.Count
                    || TakeNoise(strategy, messageIndex, noiseIndex));
            result.Add(takeNoise ? noise[noiseIndex++] : messages[messageIndex++]);
        }

        return result;
    }
}
