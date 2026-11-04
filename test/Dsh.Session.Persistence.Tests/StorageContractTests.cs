namespace Dsh.Session.Persistence.Tests;

using Dsh.Ai;
using static PersistenceFixture;

/// <summary>后端共用的六个校验函数（上游 <c>tests/storage-contract.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这个文件里有两条上游用例搬不过来，理由写在对应位置。</b> 它们不是"懒得搬"，
/// 而是本仓的类型让那些输入**构造不出来**：退役的 <c>fallback</c> 原因
/// （判据下移到 JSON 读取器，`C149`）与"adopt 自己抛格式拒绝"的透传（`C150`）。
/// </para>
/// <para>
/// <b>所有文案断言都逐字对照上游。</b> 这些字符串是跨语言的可观察行为：
/// 用户会拿它去搜、日志清理脚本会匹配它。改一个标点都算行为变化。
/// </para>
/// </remarks>
public sealed class StorageContractTests
{
    private static readonly SessionLocation Location = new("jsonl", "/store/session.jsonl");

    /// <summary>绑定正确的头通过；不匹配时两个 id 都出现在文案里。</summary>
    [Fact]
    public void AssertsABoundHeaderAndNamesBothIdsOnMismatch()
    {
        var meta = Meta("bound");

        StorageContract.AssertStoredId(meta.Id, meta);

        var error = Assert.Throws<InvalidOperationException>(() =>
            StorageContract.AssertStoredId(new SessionId("requested"), meta));
        Assert.Equal(
            "stored session identity mismatch: requested \"requested\", header contains \"bound\"",
            error.Message);
    }

    /// <summary>当前格式版本通过。</summary>
    [Fact]
    public void AcceptsTheCurrentFormatVersion() =>
        StorageContract.AssertVersion(FormatMeta("current", SessionFormats.Version));

    /// <summary>更新的版本：文案指向"去升级"，并带上原始日志位置。</summary>
    /// <remarks>
    /// <b>后缀与 <see cref="SessionFormatUnsupportedException.Location"/> 必须同时出现。</b>
    /// 只写进文案不写进属性，调用方就没法在不解析字符串的前提下打开那个文件。
    /// </remarks>
    [Fact]
    public void RefusesANewerVersionWithTheUpgradeDirectionAndTheArtifactLocation()
    {
        var newer = FormatMeta("newer", SessionFormats.Version + 42L);

        var error = Assert.Throws<SessionFormatUnsupportedException>(() =>
            StorageContract.AssertVersion(newer, Location));

        Assert.Contains("written by a newer harness — upgrade the harness to open it", error.Message, StringComparison.Ordinal);
        Assert.Contains($"(raw log: {Location.Path})", error.Message, StringComparison.Ordinal);
        Assert.Same(Location, error.Location);
    }

    /// <summary>更旧的版本：没有产物时**不加**后缀，且属性为空。</summary>
    [Fact]
    public void RefusesAnOlderVersionWithoutALocationSuffixWhenNoArtifactExists()
    {
        var older = FormatMeta("older", SessionFormats.Version - 1L);

        var error = Assert.Throws<SessionFormatUnsupportedException>(() =>
            StorageContract.AssertVersion(older));

        Assert.Equal(
            SessionFormatRefusals.SessionFormatVersionRefusal("older", SessionFormats.Version - 1L),
            error.Message);
        Assert.Contains("this build ships no upgrade path for it", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("raw log", error.Message, StringComparison.Ordinal);
        Assert.Null(error.Location);
    }

    /// <summary>拒绝文案对两个方向给出不同的出路。</summary>
    /// <remarks>
    /// <b>两个方向的差别只在"有没有出路"。</b> 更新的一侧让用户去升级；更旧的一侧说这一份构建
    /// 没有升级路径。写成同一句话，用户会去翻更新日志找一个不存在的东西。
    /// </remarks>
    [Fact]
    public void StatesTheDirectionForNewerAndOlderStoredVersions()
    {
        Assert.Equal(
            $"session \"s\" uses log format v{SessionFormats.Version + 1}, but this harness reads only v{SessionFormats.Version}: the log was written by a newer harness — upgrade the harness to open it",
            SessionFormatRefusals.SessionFormatVersionRefusal("s", SessionFormats.Version + 1L));

        Assert.Equal(
            $"session \"s\" uses log format v{SessionFormats.Version - 1}, older than the supported v{SessionFormats.Version}, and this build ships no upgrade path for it",
            SessionFormatRefusals.SessionFormatVersionRefusal("s", SessionFormats.Version - 1L));
    }

    /// <summary>合法事件原样通过，返回的是**同一个**序列实例。</summary>
    /// <remarks>
    /// <b>上游断言的是"就地替换并冻结"。</b> 本仓事件不可变，没有可替换的余地，
    /// 所以等价断言只剩"返回同一个序列、内容没被改"（`C126` 记过冻结那一半无对等物）。
    /// </remarks>
    [Fact]
    public void AdoptsAndReturnsTheSameEventsInPlace()
    {
        var meta = Meta("adopted");
        IReadOnlyList<SessionEvent> events = [TurnStart(0), UserMessage(1)];

        var validated = StorageContract.ValidateStoredEvents(meta, events);

        Assert.Same(events, validated);
        Assert.Equal("stored-user", ((UserMessageEvent)validated[1]).Message.Id.Value);
    }

    /// <summary>闭集之外的 <c>turn/end</c> 原因被接受（上游 <c>merge-extensible</c>）。</summary>
    /// <remarks>
    /// <b>这条守的是"原因集合是开放的"。</b> 上游 <c>TurnEndReason</c> 可以被插件通过声明合并
    /// 扩展；本仓的 <c>TurnEndReason</c> 是 public 抽象 record，外部程序集继承即可。
    /// 校验层对 <c>turn/end</c> 不解释原因——只看外壳——所以扩展值是安全的。
    /// </remarks>
    [Fact]
    public void AdoptsAMergeExtendedTurnEndReasonOutsideTheClosedBuiltInSet()
    {
        var meta = Meta("extended-reason");
        IReadOnlyList<SessionEvent> events =
        [
            TurnStart(0),
            new TurnEndEvent(1, new PluginTurnEnd()) { Seq = new SessionSeq(1), Time = 2 },
        ];

        Assert.Same(events, StorageContract.ValidateStoredEvents(meta, events));
    }

    /// <summary>不认识的类型在 adopt 之前就拒，并带上原始日志位置。</summary>
    [Fact]
    public void RefusesAnUnknownEventTypeBeforeAdoptingAnything()
    {
        var meta = Meta("unknown-type");
        IReadOnlyList<SessionEvent> events = [new UnknownSessionEvent("mystery/event") { Seq = new SessionSeq(0), Time = 1 }];

        var error = Assert.Throws<SessionFormatUnsupportedException>(() =>
            StorageContract.ValidateStoredEvents(meta, events));
        Assert.Equal(
            "session \"unknown-type\" contains event type \"mystery/event\" (seq 0) unknown to this harness and not marked ignorable; refusing to interpret the log — it was likely written by a newer harness",
            error.Message);

        var withLocation = Assert.Throws<SessionFormatUnsupportedException>(() =>
            StorageContract.ValidateStoredEvents(meta, events, Location));
        Assert.Contains($"(raw log: {Location.Path})", withLocation.Message, StringComparison.Ordinal);
        Assert.Same(Location, withLocation.Location);
    }

    /// <summary>写入方标了可忽略的不认识类型被保留。</summary>
    [Fact]
    public void RetainsAnUnknownEventTypeItsWriterMarkedIgnorable()
    {
        var meta = Meta("ignorable-unknown");
        IReadOnlyList<SessionEvent> events =
            [new UnknownSessionEvent("foreign/telemetry") { Seq = new SessionSeq(0), Time = 1, Ignorable = true }];

        Assert.Same(events, StorageContract.ValidateStoredEvents(meta, events));
    }

    /// <summary>记录级校验失败包成损坏异常，并把原因留住。</summary>
    /// <remarks>
    /// <b>用"没有身份的消息"当坏记录。</b> 上游用的是缺 <c>id</c> 的 <c>user/message</c>；
    /// 本仓的 <see cref="MessageId"/> 允许空串，所以这条**可达**，且正好对上
    /// <c>adoptSessionEvent</c> 里那条 <c>lacks an identified message</c>。
    /// </remarks>
    [Fact]
    public void WrapsARecordValidationFailureAsCorruptionWithItsCause()
    {
        var meta = Meta("damaged");
        IReadOnlyList<SessionEvent> events =
        [
            new UserMessageEvent(
                new Dsh.Ai.UserMessage(
                    new Dsh.Ai.MessageId(string.Empty),
                    [],
                    new Dsh.Ai.UserMessageSource()))
            {
                Seq = new SessionSeq(0),
                Time = 1,
                SurfaceOp = SurfaceOp.Append,
            },
        ];

        var error = Assert.Throws<SessionPersistenceCorruptionException>(() =>
            StorageContract.ValidateStoredEvents(meta, events));

        Assert.Contains("stored session \"damaged\" failed validation", error.Message, StringComparison.Ordinal);
        Assert.Contains("lacks an identified message", error.Message, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(error.InnerException);
    }

    /// <summary>恰好接上游标的批次通过，空批次也通过。</summary>
    [Fact]
    public void AcceptsABatchContinuingExactlyAtTheCursor()
    {
        StorageContract.AssertContiguous(new SessionId("ok"), [TurnStart(6, 2), TurnEnd(7)], 6);
        StorageContract.AssertContiguous(new SessionId("ok"), [], 6);
    }

    /// <summary>过期的批次与中途的缺口都报出期望的序号。</summary>
    [Fact]
    public void NamesTheExpectedSeqForAStaleBatchAndForAMidBatchGap()
    {
        var stale = Assert.Throws<InvalidOperationException>(() =>
            StorageContract.AssertContiguous(new SessionId("stale"), [TurnStart(0)], 6));
        Assert.Equal("append seq mismatch for \"stale\": expected 6 at index 0, got 0", stale.Message);

        var gapped = Assert.Throws<InvalidOperationException>(() =>
            StorageContract.AssertContiguous(new SessionId("gapped"), [TurnStart(6, 2), TurnEnd(8)], 6));
        Assert.Equal("append seq mismatch for \"gapped\": expected 7 at index 1, got 8", gapped.Message);
    }

    /// <summary>追加批交付的是一份脱离的副本。</summary>
    /// <remarks>
    /// <b>上游断言"改调用方的批次不会改变已交付的副本"。</b> 本仓事件不可变，改不了内容；
    /// 但**外层列表**是可变的（调用方可以换成别的元素），所以那条意图仍然有意义：
    /// 交付的副本必须是独立的列表。
    /// </remarks>
    [Fact]
    public void ReturnsADetachedBatchSnapshot()
    {
        var original = new List<SessionEvent> { TurnStart(0) };

        var batch = StorageContract.MaterializeAppendBatch(original);

        Assert.NotSame(original, batch);
        Assert.Equal(original.Count, batch.Count);
        Assert.Same(original[0], batch[0]);

        // 换掉调用方列表里的元素，副本不该跟着动。
        original[0] = TurnStart(9);
        Assert.Equal(0, batch[0].Seq.Value);
    }

    /// <summary>每一种无损 JSON 之外的值都被拒。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游这条用例列了七种值：BigInt、undefined、Infinity、函数、Symbol、Map、循环引用。</b>
    /// 本仓的对等集合是：<c>±Infinity</c>、<c>NaN</c>、<c>-0</c>、委托、<c>Task</c>、循环引用。
    /// BigInt / undefined / Symbol 在 C# 里没有对等物，Map 对应的
    /// <c>Dictionary&lt;string, object?&gt;</c> 在本仓**是**合法 JSON，正好方向相反。
    /// </para>
    /// <para>
    /// <b>用 <see cref="UnknownSessionEvent"/> 装载荷。</b> 它是本仓唯一"整块任意值"的字段，
    /// 与上游把坏值塞进 <c>data.extra</c> 等价。
    /// </para>
    /// </remarks>
    [Fact]
    public void RejectsEveryNonJsonValue()
    {
        var cyclic = new Dictionary<string, object?>(StringComparer.Ordinal);
        cyclic["self"] = cyclic;

        object?[] bad =
        [
            double.PositiveInfinity,
            double.NaN,
            -0.0,
            new Action(() => { }),
            Task.CompletedTask,
            cyclic,
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["deep"] = new object[] { 1, double.NegativeInfinity } },
        ];

        foreach (var payload in bad)
        {
            IReadOnlyList<SessionEvent> events =
                [new UnknownSessionEvent("probe", payload) { Seq = new SessionSeq(0), Time = 1 }];

            var error = Assert.Throws<ArgumentException>(() =>
                StorageContract.MaterializeAppendBatch(events));
            Assert.Contains("losslessly JSON-serializable", error.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>坏值藏在**强类型载荷**里也要拒——这正是清单必须下钻的原因。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游判整棵树，所以这四条都在拒绝范围内。</b> <c>snapshotJsonValue(events)</c>
    /// 会走到 <c>data.header.config.temperature</c>、<c>data.header.tools[0].parameters.x</c>、
    /// <c>data.message.source.replayState</c> 和 <c>data.stream[0].chunk.replayState.response</c>。
    /// </para>
    /// <para>
    /// <b>第一版只查了两处 <c>object?</c>，四条里有三条被放行。</b> 原因是 <c>grep "object?"</c>
    /// 只看得到字段声明，看不到嵌在 record 构造参数与
    /// <c>IReadOnlyDictionary&lt;string, object?&gt;</c> 里的通道；
    /// 而 <c>temperature</c> 那条根本是 <c>double?</c>（<c>NaN</c> 合法但不是 JSON），
    /// 连 <c>object?</c> 都不是。少一条的症状是"坏值可以落盘"，而且不崩——等重放时才炸。
    /// </para>
    /// </remarks>
    [Fact]
    public void RejectsBadValuesNestedInTypedPayloads()
    {
        static LlmCallConfig Config(double? temperature = null) => new()
        {
            Provider = "mock",
            Model = "m",
            Temperature = temperature,
        };

        SessionEvent[] bad =
        [
            // 通道③：double? 采样标量。
            new RequestHeaderEvent(
                new EpochHeader { Config = Config(double.NaN) },
                RequestHeaderReason.Initial),

            // 通道④：工具 JSON Schema。
            new RequestHeaderEvent(
                new EpochHeader
                {
                    Config = Config(),
                    Tools =
                    [
                        new ToolSchema(
                            "probe",
                            "d",
                            new Dictionary<string, object?>(StringComparer.Ordinal) { ["x"] = double.PositiveInfinity }),
                    ],
                },
                RequestHeaderReason.Initial),

            // 通道⑤：助手消息的模型来源重放状态。
            new AssistantMessageEvent(
                1,
                1,
                new AssistantMessage(
                    new MessageId("m1"),
                    [new TextBlock("hi")],
                    new ModelMessageSource("p", "m", new Action(() => { }))),
                [])
            {
                SurfaceOp = SurfaceOp.Append,
            },

            // 通道⑥⑦：终态 finish chunk 的重放信封。
            new AssistantMessageEvent(
                1,
                1,
                new AssistantMessage(
                    new MessageId("m2"),
                    [new TextBlock("hi")],
                    new ModelMessageSource("p", "m")),
                [new RawChunkRecord(1, new FinishChunk(StopFinish.Instance, new ReplayEnvelope(new Action(() => { }))))])
            {
                SurfaceOp = SurfaceOp.Append,
            },

            // 通道⑦：同一信封的逐块元数据列表，走的是与 Response 不同的分支。
            new AssistantMessageEvent(
                1,
                1,
                new AssistantMessage(
                    new MessageId("m3"),
                    [new TextBlock("hi")],
                    new ModelMessageSource("p", "m")),
                [new RawChunkRecord(1, new FinishChunk(StopFinish.Instance, new ReplayEnvelope("ok", [new Action(() => { })])))])
            {
                SurfaceOp = SurfaceOp.Append,
            },
        ];

        foreach (var probe in bad)
        {
            var error = Assert.Throws<ArgumentException>(() =>
                StorageContract.MaterializeAppendBatch([probe]));
            Assert.Contains("losslessly JSON-serializable", error.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>四条嵌套通道在**合法取值**下全部通过——否则上一条会因别的原因假绿。</summary>
    [Fact]
    public void AcceptsTheSameFourChannelsWhenTheirValuesAreJson()
    {
        var events = new SessionEvent[]
        {
            new RequestHeaderEvent(
                new EpochHeader
                {
                    Config = new LlmCallConfig { Provider = "mock", Model = "m", Temperature = 0.5 },
                    Tools =
                    [
                        new ToolSchema(
                            "probe",
                            "d",
                            new Dictionary<string, object?>(StringComparer.Ordinal) { ["type"] = "object" }),
                    ],
                },
                RequestHeaderReason.Initial),
            new AssistantMessageEvent(
                1,
                1,
                new AssistantMessage(
                    new MessageId("m1"),
                    [new TextBlock("hi")],
                    new ModelMessageSource("p", "m", new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = "resp" })),
                [new RawChunkRecord(1, new FinishChunk(StopFinish.Instance, new ReplayEnvelope("ok", [1, null, true])))])
            {
                SurfaceOp = SurfaceOp.Append,
            },
        };

        var batch = StorageContract.MaterializeAppendBatch(events);
        Assert.Equal(2, batch.Count);
    }

    /// <summary><c>agent/inbox/spliced</c> 带普通插入消息通过，合法的重放状态也通过。</summary>
    /// <remarks>
    /// <para>
    /// <b>本仓补格（<c>C368</c> 收口的正对照）。</b> 上游没有 <c>agent/inbox/spliced</c> 的专项用例——
    /// 它判整棵树（<c>snapshotJsonValue(events)</c>），事件类型对判定透明。本仓判「类型清单 + 通道」，
    /// 每新增一种事件都要有**自己的**接受判据，否则清单漏登记时这一类会被
    /// fail-closed 分支静默拒掉（<c>C368</c> 正是这样发生的：追加在真后端上抛
    /// <c>session event batch is not losslessly JSON-serializable</c>）。
    /// </para>
    /// <para>
    /// <b>第三条事件是通道⑧的正对照。</b> 插入消息带**合法 JSON**的重放状态必须通过——
    /// 否则拒绝判据会因"检查根本不存在"而假绿。
    /// </para>
    /// </remarks>
    [Fact]
    public void AcceptsASplicedBatchOfPlainInsertions()
    {
        var batch = StorageContract.MaterializeAppendBatch(
        [
            // 纯插入：两条普通用户消息，start 坐标已归一化。
            new AgentInboxSplicedEvent(
                InboxTarget.NextTurn,
                0,
                [
                    new Dsh.Ai.UserMessage(new MessageId("u1"), [new TextBlock("next")], new UserMessageSource()),
                    new Dsh.Ai.UserMessage(new MessageId("u2"), [new TextBlock("step")], new UserMessageSource()),
                ])
            {
                Seq = new SessionSeq(0),
                Time = 1,
            },

            // 纯删除：canceled 的落盘取值只在真的删掉了东西时出现。
            new AgentInboxSplicedEvent(InboxTarget.NextStep, 1, []) { RemovedCount = 2, Canceled = true },

            // 通道⑧正对照：模型来源带合法 JSON 重放状态照样能插。
            new AgentInboxSplicedEvent(
                InboxTarget.NextTurn,
                2,
                [
                    new Dsh.Ai.UserMessage(
                        new MessageId("u3"),
                        [new TextBlock("hi")],
                        new ModelMessageSource(
                            "p",
                            "m",
                            new Dictionary<string, object?>(StringComparer.Ordinal) { ["id"] = "resp" })),
                ]),
        ]);

        Assert.Equal(3, batch.Count);
    }

    /// <summary>坏值藏在 splice 的插入消息里也要拒——通道⑧的反向半边。</summary>
    /// <remarks>
    /// <para>
    /// <b>插入的是 <see cref="Dsh.Ai.UserMessage"/>，而它的构造收**任意**
    /// <see cref="MessageSource"/>。</b> 模型来源的重放状态（适配器私有的整块任意值）
    /// 照样能塞进去，所以这条通道必须下钻，不能因为"用户消息"三个字就当它全是标量。
    /// </para>
    /// <para>
    /// <b>上游等价行为。</b> <c>snapshotJsonValue(events)</c> 走进
    /// <c>data.inserted[0].source.replayState</c>，遇非有限值整批返回 <c>undefined</c>，
    /// <c>materializeAppendBatch</c> 抛同一句 <c>TypeError</c>。
    /// </para>
    /// </remarks>
    [Fact]
    public void RejectsANonJsonReplayStateInsideASplicedInsertion()
    {
        IReadOnlyList<SessionEvent> events =
        [
            new AgentInboxSplicedEvent(
                InboxTarget.NextTurn,
                0,
                [
                    new Dsh.Ai.UserMessage(
                        new MessageId("u1"),
                        [new TextBlock("hi")],
                        new ModelMessageSource("p", "m", new Action(() => { }))),
                ])
            {
                Seq = new SessionSeq(0),
                Time = 1,
            },
        ];

        var error = Assert.Throws<ArgumentException>(() =>
            StorageContract.MaterializeAppendBatch(events));
        Assert.Contains("losslessly JSON-serializable", error.Message, StringComparison.Ordinal);
    }

    /// <summary>插入列表要**每一条**都下钻，只查第一条或最后一条都拦不住。</summary>
    /// <remarks>
    /// <b>两个方向各放一条坏值。</b> 上游判整棵树，任何一条插入消息带坏值整批都被拒；
    /// 白名单把语义搬过来时若写成"查一条"，坏值换个位置就能落盘——而且不崩，重放时才炸。
    /// </remarks>
    [Fact]
    public void ChecksEveryInsertedMessageNotJustOneOfThem()
    {
        static AgentInboxSplicedEvent Splice(params Dsh.Ai.UserMessage[] inserted) => new(
            InboxTarget.NextTurn,
            0,
            inserted)
        {
            Seq = new SessionSeq(0),
            Time = 1,
        };

        static Dsh.Ai.UserMessage Plain(string id) =>
            new(new MessageId(id), [new TextBlock("hi")], new UserMessageSource());

        static Dsh.Ai.UserMessage Bad(string id) =>
            new(
                new MessageId(id),
                [new TextBlock("hi")],
                new ModelMessageSource("p", "m", new Action(() => { })));

        // 第一条好、第二条坏：只查头一条的写法拦不住。
        var error = Assert.Throws<ArgumentException>(() =>
            StorageContract.MaterializeAppendBatch([Splice(Plain("good"), Bad("bad"))]));
        Assert.Contains("losslessly JSON-serializable", error.Message, StringComparison.Ordinal);

        // 第一条坏、第二条好：只查末一条（或"找到一个就放行"）的写法也拦不住。
        error = Assert.Throws<ArgumentException>(() =>
            StorageContract.MaterializeAppendBatch([Splice(Bad("bad"), Plain("good"))]));
        Assert.Contains("losslessly JSON-serializable", error.Message, StringComparison.Ordinal);
    }

    /// <summary>审批三件套（<c>approval/asked</c>／<c>approval/decided</c>／<c>approval/policy</c>）全部通过。</summary>
    /// <remarks>
    /// <para>
    /// <b>本仓补格，与上一组同族（<c>C368</c> 的探针续章）。</b> 上游没有审批事件的专项用例
    /// ——判定对事件类型透明。但 <c>C368</c> 的教训是"漏登记要**扫封闭集**才看得见"：
    /// 只按手头场景出现过的事件探一遍是十一种，扫程序集是二十种，而审批三件套在
    /// <c>Dsh.Approval</c> 里有真实的 <c>session.Append</c> 产出点
    /// （提问、决定、切策略各一条）——真后端上整条审批流会被 fail-closed 分支拒掉，
    /// 症状与 <c>agent/inbox/spliced</c> 一模一样。
    /// </para>
    /// <para>
    /// <b>三条的字段全是标量</b>：<see cref="ApprovalRequestId"/> 是字符串名义结构，
    /// <see cref="ApprovalOutcome"/>／<see cref="ApprovalPolicy"/> 是枚举，
    /// <see cref="ToolCallId"/> 与缺席键是 <see cref="string"/>——所以登记进简单事件组即可，
    /// 没有需要下钻的通道。这条是它们**唯一的**接受判据。
    /// </para>
    /// </remarks>
    [Fact]
    public void AcceptsTheApprovalAuditTrio()
    {
        var batch = StorageContract.MaterializeAppendBatch(
        [
            new ApprovalPolicyEvent(ApprovalPolicy.Ask),
            new ApprovalAskedEvent(new ApprovalRequestId("req-1"), "shell", new ToolCallId("call-1"), "runs a command"),
            new ApprovalAskedEvent(new ApprovalRequestId("req-2"), "browser"),
            new ApprovalDecidedEvent(new ApprovalRequestId("req-1"), ApprovalOutcome.Rejected),
        ]);

        Assert.Equal(4, batch.Count);
    }

    /// <summary>合法的 JSON 值全部通过，含共享子结构（不是环）。</summary>
    /// <remarks>
    /// <b>这条与上一条方向相反，缺一不可。</b> 环检测若写成"见过就拒"，
    /// 共享同一份只读子结构的载荷会被误判——而 JSON 展开两份完全没问题。
    /// </remarks>
    [Fact]
    public void AcceptsSharedSubstructuresThatAreNotCycles()
    {
        object? shared = new Dictionary<string, object?>(StringComparer.Ordinal) { ["k"] = "v" };
        IReadOnlyList<SessionEvent> events =
        [
            new UnknownSessionEvent("probe", new object?[] { shared, shared, 1, "s", true, null })
            {
                Seq = new SessionSeq(0),
                Time = 1,
            },
        ];

        var batch = StorageContract.MaterializeAppendBatch(events);
        Assert.Single(batch);
    }

    /// <summary>创建时的头被校验时刻并交付副本。</summary>
    [Fact]
    public void RejectsANegativeOrUnsafeCreatedAtAndDetachesTheHeader()
    {
        var negative = new SessionHeader { Id = new SessionId("bad"), CreatedAt = -1, IsSeeded = false };
        var tooLarge = new SessionHeader
        {
            Id = new SessionId("bad"),
            CreatedAt = SessionPositions.MaxSafeInteger + 1,
            IsSeeded = false,
        };

        foreach (var header in new[] { negative, tooLarge })
        {
            var error = Assert.Throws<ArgumentException>(() =>
                StorageContract.MaterializeCreateHeader(header));
            Assert.Contains("createdAt must be a non-negative safe integer", error.Message, StringComparison.Ordinal);
        }

        var good = Meta("good", "/work");
        var materialized = StorageContract.MaterializeCreateHeader(good);
        Assert.NotSame(good, materialized);
        Assert.Equal(good, materialized);
    }

    private static TurnEndEvent TurnEnd(long seq) => new(2, new CompletedTurnEnd())
    {
        Seq = new SessionSeq(seq),
        Time = seq + 1,
    };

    /// <summary>闭集之外的回合结束原因（模拟插件通过声明合并加进来的那个）。</summary>
    private sealed record PluginTurnEnd : TurnEndReason
    {
        /// <inheritdoc />
        public override string Kind => "plugin/custom-outcome";
    }
}
