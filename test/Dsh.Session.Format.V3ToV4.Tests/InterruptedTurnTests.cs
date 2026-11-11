namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>中断轮次的修复（上游 <c>interrupted-turn.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>v3 的日志会留下"开着的轮次"。</b> 一个进程在第二轮开始后被杀掉，磁盘上就是
/// <c>turn/start(1) … turn/start(2)</c>——第一条永远等不到它的 <c>turn/end</c>。v4 的关系层
/// 要求轮次成对，所以这一代的迁移必须**补**一条 <c>turn/end {interrupted}</c>。
/// </para>
/// <para>
/// <b>补的判据是三条同时成立，而不是"看到 start 就补"。</b> 必须：上一轮还开着、没有开着的步、
/// 且**紧挨着的上一条**是 <c>agent/inbox/spliced{target:'next-turn', inserted 非空}</c>、
/// 新轮次号恰好是旧轮次号 + 1。三条里任何一条不成立，"这一轮是被中断的"就没有证据——
/// 那更可能是坏日志，而不是被杀掉的进程。于是 "repeated/skipped/empty-splice/step-splice/
/// nonadjacent-splice/open-step" 六种形态都不补，交给关系层去拒。
/// </para>
/// <para>
/// <b>补出来的那条不占映射表一格。</b> 它先 <c>nextSeq++</c> 拿号，再给源事件拿号，
/// 映射表只 <c>push</c> 后者——所以表长恒等于源事件条数，序号重排才有唯一的真源。
/// </para>
/// <para>
/// <b>两条断言在本仓只能到格式层为止。</b> 上游用 <c>Session.fromRestore</c> + <c>deriveMessages</c>
/// 收尾（"表面折叠之后还剩哪几条消息"），以及 <c>imageOffloadProjection</c>（"这条图片已经被
/// 卸载了"）。这两样依赖落盘侧把 JSON 解成 <c>SessionEvent</c> 的桥（B3.1h），本仓还没有，
/// 缺口记在 <c>N013</c> 同一处。事件层与头层的断言一条没少。
/// ⚠️ **§371 时效标注**：上面「本仓还没有」是 B3.1h 时点的快照，按 §337 保留作历史。
/// 「JSON → SessionEvent」的桥已由 §97/§98 落地（见
/// <c>Dsh.Session.Format.Catalog</c> 对 <c>Dsh.Session.Json</c> 的引用），
/// 活会话校验那半已由 §131 收口；<c>imageOffloadProjection</c> 已由 §371 补进
/// <c>MessageProjections.CurrentSessionMessageProjections</c>。
/// 本文件的判据仍只到格式层为止、逐字未改 —— 上游那两条 <c>deriveMessages</c> 断言
/// 现在改由 <c>Dsh.Session.Format.Catalog.Tests/ImageOffloadProjectionTests</c> 覆盖。
/// </para>
/// </remarks>
public sealed class InterruptedTurnTests
{
    private static SessionFormatHeader Header => V4.Source(id: "restart", createdAt: 1);

    private static SessionFormatHeader Native => V4.Header(id: "restart", createdAt: 1);

    private static SessionFormatHeader Seeded => V4.Source(id: "restart", createdAt: 1, isSeeded: true, parent: "parent");

    private static SessionJsonValue User(string id) => V4.Obj(
        ("id", V4.Str(id)),
        ("role", V4.Str("user")),
        ("source", V4.Obj(("kind", V4.Str("user")))),
        ("content", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str(id))))));

    private static SessionJsonValue TitleMessage => V4.Obj(
        ("id", V4.Str("captured seq 4")),
        ("role", V4.Str("user")),
        ("source", V4.Obj(("kind", V4.Str("dsh-session-title-llm")))),
        ("content", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str("captured seq 4"))))));

    private static SessionFormatEvent Start(double turn) =>
        V4.Row("turn/start", V4.Obj(("turn", V4.Num(turn))));

    private static SessionFormatEvent End(double turn) => V4.Row(
        "turn/end",
        V4.Obj(("turn", V4.Num(turn)), ("reason", V4.Obj(("kind", V4.Str("completed"))))));

    private static SessionFormatEvent Step(double turn, double step, string boundary) => V4.Row(
        "step/" + boundary,
        V4.Obj(("turn", V4.Num(turn)), ("step", V4.Num(step))));

    private static SessionFormatEvent Splice() => V4.Row(
        "agent/inbox/spliced",
        V4.Obj(("target", V4.Str("next-turn")), ("inserted", V4.Arr(User("next")))));

    private static SessionFormatEvent[] Prefix() =>
    [
        Start(1),
        Step(1, 1, "start"),
        Step(1, 1, "end"),
        Splice(),
    ];

    private static SessionJsonValue Interrupted(double turn) => V4.Obj(
        ("turn", V4.Num(turn)),
        ("reason", V4.Obj(("kind", V4.Str("interrupted")))));

    /// <summary>上游的 <c>restore(rows)</c>：这一份 spec 的物理头恒是 <c>id: 'restart'</c>。</summary>
    private static SessionFormatArtifact Restore(IReadOnlyList<SessionFormatEvent> rows) =>
        V4.Restore(rows, Header);

    [Fact]
    public void ClosesAnInterruptedTurnAtTheNextTurnRestartAndReopensTheResultingV4Unchanged()
    {
        var source = V4.Timed([.. Prefix(), Start(2), End(2)]);
        var before = SessionJsonText.Render(V4.Arr([.. source]));

        var artifact = Restore(source);

        SessionFormatEvent[] expected =
        [
            .. source.Take(4),
            V4.Event("turn/end", 4, 14, Interrupted(1)),
            source[4].With("seq", V4.Num(5)),
            source[5].With("seq", V4.Num(6)),
        ];
        V4.SameEvents(expected, artifact.Events);
        Assert.Equal(Native, artifact.Header);

        // 同一份产物走一遍 v4 原生编解码再回来：一个字节都不该变。
        var native = V4.RoundTrip(artifact);
        V4.SameEvents(artifact.Events, native.Events);
        Assert.Equal(Native, native.Header);
        Assert.Equal(artifact.InheritedEventCount, native.InheritedEventCount);

        // 源数组没被改写（本仓类型不可变，这条是便宜的护栏，不是装饰）。
        Assert.Equal(before, SessionJsonText.Render(V4.Arr([.. source])));

        // 同一批 v3 行直接喂给 v4 读者（不迁移）：第一条没关掉的轮次就把它挡在门外。
        var rejected = Assert.ThrowsAny<Exception>(() => V4.Restore(source, Native));
        Assert.Contains("does not open the expected turn", rejected.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RetainsOpenTailsAndBalancedTurnsAndRepairsEachIndependentlyEvidencedRestart()
    {
        // 开着的尾巴：没有第二次 turn/start，就不该凭空补一条 turn/end。
        var tail = V4.Timed(Prefix());
        V4.SameEvents(tail, Restore(tail).Events);

        // 已经配对好的轮次：一条都不许动。
        var balanced = V4.Timed([.. Prefix(), End(1), Start(2), End(2)]);
        V4.SameEvents(balanced, Restore(balanced).Events);

        // 两次重启各自独立取证：中间那次 splice 只对紧邻的下一步生效，但补完之后
        // 第二条 splice 又为第三轮提供了证据。
        var twice = Restore(V4.Timed([.. Prefix(), Start(2), Splice(), Start(3), End(3)]));
        V4.SameValue(
            V4.Arr([
                Interrupted(1),
                Interrupted(2),
                V4.Obj(("turn", V4.Num(3)), ("reason", V4.Obj(("kind", V4.Str("completed"))))),
            ]),
            V4.Arr([.. twice.Events.Where(@event => @event.Type == "turn/end").Select(@event => @event.Data!)]),
            "turn/end payloads");
        Assert.Equal(
            Enumerable.Range(0, twice.Events.Count).Select(index => (long)index),
            twice.Events.Select(@event => @event.Seq));
    }

    [Theory]
    [InlineData("repeated turn")]
    [InlineData("skipped turn")]
    [InlineData("empty splice")]
    [InlineData("step splice")]
    [InlineData("nonadjacent splice")]
    [InlineData("open step")]
    [InlineData("unsettled compaction")]
    public void RefusesInvalidRestarts(string name)
    {
        SessionFormatEvent[] rows = name switch
        {
            "repeated turn" => [.. Prefix(), Start(1)],
            "skipped turn" => [.. Prefix(), Start(3)],
            "empty splice" =>
            [
                .. Prefix().Take(3),
                V4.Row("agent/inbox/spliced", V4.Obj(("target", V4.Str("next-turn")), ("inserted", V4.Arr()))),
                Start(2),
            ],
            "step splice" =>
            [
                .. Prefix().Take(3),
                V4.Row(
                    "agent/inbox/spliced",
                    V4.Obj(("target", V4.Str("next-step")), ("inserted", V4.Arr(User("next"))))),
                Start(2),
            ],
            "nonadjacent splice" =>
            [
                .. Prefix(),
                V4.Row("feedback/record", V4.Obj(("text", V4.Str("between")))),
                Start(2),
            ],
            "open step" => [.. Prefix().Take(2), Splice(), Start(2)],
            _ =>
            [
                Start(1),
                V4.Row("compaction/start", V4.Obj(("compactionId", V4.Str("c")), ("turn", V4.Num(1)))),
                Splice(),
                Start(2),
            ],
        };

        Assert.ThrowsAny<Exception>(() => Restore(V4.Timed(rows)));
    }

    [Fact]
    public void RemapsBothSidesOfARestartThroughCompactionSurfaceReplacementCommandCompletionAndTitles()
    {
        var source = V4.Timed(
        [
            Start(1),
            V4.Row("user/message", User("before"), V4.Append()),
            Splice(),
            Start(2),
            V4.Row("user/message", User("after"), V4.Append()),
            V4.Row("compaction/start", V4.Obj(("compactionId", V4.Str("c")), ("turn", V4.Num(2)))),
            V4.Row("compaction/summary", V4.Obj(
                ("compactionId", V4.Str("c")),
                ("summary", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str("summary"))))),
                ("shadowedRange", V4.Obj(("start", V4.Num(1)), ("end", V4.Num(4)))),
                ("shadowedSeqs", V4.Arr(V4.Num(1), V4.Num(4))),
                ("shadowedTokenCount", V4.Num(1)),
                ("provider", V4.Str("mock")),
                ("model", V4.Str("mock")))),
            V4.Row(
                "user/message",
                V4.Obj(
                    ("id", V4.Str("checkpoint")),
                    ("role", V4.Str("user")),
                    ("source", V4.Obj(
                        ("kind", V4.Str("plugin")),
                        ("plugin", V4.Str("compact")),
                        ("compactionId", V4.Str("c")))),
                    ("content", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str("checkpoint")))))),
                V4.Extra("surfaceOp", V4.Obj(("op", V4.Str("replace")), ("startSeq", V4.Num(1)), ("endSeq", V4.Num(4)))),
                V4.Extra("sourceEventSeqs", V4.Arr(V4.Num(1), V4.Num(4), V4.Num(5), V4.Num(6)))),
            V4.Row("compaction/end", V4.Obj(("compactionId", V4.Str("c")), ("turn", V4.Num(2)))),
            V4.Row("command/run", V4.Obj(
                ("commandId", V4.Str("cmd")),
                ("name", V4.Str("test")),
                ("source", V4.Obj(("kind", V4.Str("user")))))),
            V4.Row("command/done", V4.Obj(
                ("commandId", V4.Str("cmd")),
                ("kind", V4.Str("success")),
                ("sourceEventSeq", V4.Num(7)))),
            V4.Row("session/title", V4.Obj(
                ("title", V4.Str("title")),
                ("source", V4.Obj(("kind", V4.Str("generated")))),
                ("messageSeqs", V4.Arr(V4.Num(1), V4.Num(4))))),
            V4.Row("session/title-llm-request", V4.Obj(
                ("messageSeqs", V4.Arr(V4.Num(1), V4.Num(4))),
                ("messages", V4.Arr(TitleMessage)))),
            V4.Row("session-log-deepseek/delivery-accepted", V4.Obj(
                ("sessionId", V4.Str("restart")),
                ("sessionFormatVersion", V4.Num(3)),
                ("throughSeq", V4.Num(12)))),
            V4.Row(
                "user/message",
                V4.Obj(
                    ("id", V4.Str("capture")),
                    ("role", V4.Str("user")),
                    ("source", V4.Obj(
                        ("kind", V4.Str("plugin")),
                        ("plugin", V4.Str("session-reference")),
                        ("sessionId", V4.Str("other")),
                        ("seq", V4.Num(4)),
                        ("sessionFormatVersion", V4.Num(3)))),
                    ("content", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str("capture")))))),
                V4.Append()),
            V4.Row(
                "external/opaque",
                V4.Obj(("seq", V4.Num(4))),
                V4.Extra("ignorable", V4.Bool(true)),
                V4.Extra("sourceEventSeqs", V4.Arr(V4.Num(4))),
                V4.Extra("surfaceOp", V4.Obj(("opaque", V4.Num(4))))),
            End(2),
        ]);
        var before = SessionJsonText.Render(V4.Arr([.. source]));

        var artifact = Restore(source);

        // 下标 3 是补出来的 turn/end，4 是搬到 5 的 start(2)，之后每条源事件整体后移一格。
        AssertEventField(
            artifact,
            7,
            "data",
            V4.Obj(
                ("compactionId", V4.Str("c")),
                ("summary", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str("summary"))))),
                ("shadowedRange", V4.Obj(("start", V4.Num(1)), ("end", V4.Num(5)))),
                ("shadowedSeqs", V4.Arr(V4.Num(1), V4.Num(5))),
                ("shadowedTokenCount", V4.Num(1)),
                ("provider", V4.Str("mock")),
                ("model", V4.Str("mock"))));

        // 表面替换的两侧都要重映射：sourceEventSeqs 与 surfaceOp 的 endSeq 各自过一遍映射表。
        Assert.True(artifact.Events[8].Get("surfaceOp")!.DeepEquals(
            V4.Obj(("op", V4.Str("replace")), ("startSeq", V4.Num(1)), ("endSeq", V4.Num(5)))));
        Assert.True(artifact.Events[8].Get("sourceEventSeqs")!.DeepEquals(
            V4.Arr(V4.Num(1), V4.Num(5), V4.Num(6), V4.Num(7))));

        Assert.True(artifact.Events[11].Get("data")!
            .DeepEquals(V4.Obj(("commandId", V4.Str("cmd")), ("kind", V4.Str("success")), ("sourceEventSeq", V4.Num(8)))));
        Assert.True(((SessionJsonObject)artifact.Events[12].Data!).Get("messageSeqs")!
            .DeepEquals(V4.Arr(V4.Num(1), V4.Num(5))));
        Assert.True(artifact.Events[13].Get("data")!.DeepEquals(V4.Obj(
            ("messageSeqs", V4.Arr(V4.Num(1), V4.Num(5))),
            ("messages", V4.Arr(TitleMessage)))));

        // 交付标记说的是 v3，v4 读者不看它的坐标——一字节不改地穿过去。
        V4.SameValue(source[13].Data, artifact.Events[14].Data, "delivery-accepted data");

        // 插件消息的来源在 v4 里取消了 plugin 这层包装。
        V4.SameValue(
            V4.Obj(("kind", V4.Str("session-reference")), ("sessionId", V4.Str("other")), ("seq", V4.Num(4)), ("sessionFormatVersion", V4.Num(3))),
            ((SessionJsonObject)artifact.Events[15].Data!).Get("source"),
            "capture source");

        // 未知但可跳过的事件：换命名空间、只搬序号，载荷与信封其余字段原样。
        V4.SameValue(
            source[15].With("type", V4.Str("plugin:external/opaque")).With("seq", V4.Num(16)),
            artifact.Events[16],
            "opaque event");

        Assert.Equal(Native, artifact.Header);
        Assert.Equal(before, SessionJsonText.Render(V4.Arr([.. source])));

        // 缺口（B3.1h）：上游接着把产物交给 Session.fromRestore + deriveMessages，
        // 断言折叠之后只剩 ['checkpoint', 'capture']——那要 JSON→SessionEvent 的桥。
        // 表面替换的"引用了每一个被遮蔽节点"已经由 v4 关系层在这里拒了。
    }

    [Fact]
    public void RemapsImageOffloadTargetsWhileRetainingOccurrenceIndexesAndImageIdentities()
    {
        var image = V4.Obj(
            ("type", V4.Str("image")),
            ("attachment", V4.Obj(
                ("attachmentId", V4.Str("image")),
                ("mediaType", V4.Str("image/png")),
                ("bytes", V4.Num(1)),
                ("width", V4.Num(1)),
                ("height", V4.Num(1)))));
        var picture = V4.Obj(
            ("id", V4.Str("picture")),
            ("role", V4.Str("user")),
            ("source", V4.Obj(("kind", V4.Str("user")))),
            ("content", V4.Arr(image)));

        var artifact = Restore(V4.Timed(
        [
            .. Prefix(),
            Start(2),
            V4.Row("user/message", picture, V4.Append()),
            V4.Row("image/offload", V4.Obj(("targets", V4.Arr(
                V4.Obj(("seq", V4.Num(5)), ("imageIndexes", V4.Arr(V4.Num(0)))))))),
            End(2),
        ]));

        // 目标序号 5 是**源坐标**：迁移之后那条 user/message 搬到了 6。
        Assert.True(((SessionJsonObject)artifact.Events[7].Data!).Get("targets")!.DeepEquals(
            V4.Arr(V4.Obj(("seq", V4.Num(6)), ("imageIndexes", V4.Arr(V4.Num(0)))))));
        Assert.Equal(Native, artifact.Header);

        // 缺口（B3.1h）：上游再挂 imageOffloadProjection 跑 deriveMessages，断言这张图片
        // 的 content 多了 offloaded: true。投影层（`dsh-compaction-image-offload`）未移植，
        // 序号重映射这一半已在上面断言。
        // ⚠️ **§371 时效标注**：上面三句按 §337 保留作历史。投影的**纯函数**已由 §371
        // 落进 `ImageOffloadProjection` 并挂进当前表（那个包里需要移植的只有这一个函数，
        // 不是整包能力）；本片仍不在这里补 deriveMessages 断言，落点在
        // `Dsh.Session.Format.Catalog.Tests/ImageOffloadProjectionTests`。
    }

    [Fact]
    public void RemapsTheFinalInheritedCutAndValidatesDeliveryOwnershipInSourceCoordinates()
    {
        var marker = V4.Row("session/end-seed", V4.Obj(("inherited", V4.Bool(true))));
        var foreign = V4.Row("session-log-deepseek/delivery-accepted", V4.Obj(
            ("sessionId", V4.Str("parent")),
            ("throughSeq", V4.Num(4)),
            ("sessionFormatVersion", V4.Num(3))));

        var source = V4.Timed([.. Prefix(), Start(2), foreign, End(2), marker]);
        Assert.Equal(8, V4.Restore(source, Seeded).InheritedEventCount);

        // 两个标记之间的外部交付标记属于继承段（它在**源坐标**里早于最后一条标记）。
        Assert.Equal(
            8,
            V4.Restore(V4.Timed([.. Prefix(), Start(2), marker, foreign, marker]), Seeded).InheritedEventCount);

        // 没有中断的日志：切点就停在标记所在的位置，重启不改变它。
        Assert.Equal(
            5,
            V4.Restore(V4.Timed([.. Prefix(), End(1), marker, Start(2), Splice(), Start(3)]), Seeded).InheritedEventCount);

        // 标记之后（源坐标晚于切点）还出现别人的交付标记：那是本代的，归属不对。
        var wrong = Assert.ThrowsAny<Exception>(
            () => V4.Restore(V4.Timed([.. Prefix(), Start(2), marker, foreign]), Seeded));
        Assert.Contains("wrong Session", wrong.Message, StringComparison.Ordinal);

        // 同一份正文也走一遍"整段交进来"的形态（transformRun 而不是逐条），结果必须一样。
        var migration = SessionFormatV3ToV4Migration.Create([]);
        var stage = migration.CreateStage(new SessionFormatMigrationStageInput(
            Seeded,
            migration.MigrateHeader(Seeded),
            Dsh.Cosmokit.Optional<long>.Of(7),
            SessionFormatSourceKind.Decoded));
        var output = new SessionFormatEventCollector();
        stage.TransformRun(new PrefixRun(source), output);
        Assert.Equal(8, stage.Finish(output));
        V4.SameEvents(V4.Restore(source, Seeded).Events, output.Values);
    }

    [Fact]
    public void RefusesUnresolvedToolAdvertisementsEvenWhenARestartHasTheExpectedSplice()
    {
        SessionFormatEvent[] source =
        [
            .. Prefix().Take(2),
            V4.Row(
                "assistant/message",
                V4.Obj(
                    ("turn", V4.Num(1)),
                    ("step", V4.Num(1)),
                    ("stream", V4.Arr()),
                    ("message", V4.Obj(
                        ("id", V4.Str("assistant")),
                        ("role", V4.Str("assistant")),
                        ("source", V4.Obj(("kind", V4.Str("model")), ("provider", V4.Str("mock")), ("model", V4.Str("mock")))),
                        ("content", V4.Arr(V4.Obj(
                            ("type", V4.Str("tool-call")),
                            ("id", V4.Str("call")),
                            ("name", V4.Str("test")),
                            ("arguments", V4.Str("{}")))))))),
                V4.Append()),
            .. Prefix().Skip(2),
            Start(2),
        ];

        var rejected = Assert.ThrowsAny<Exception>(() => Restore(V4.Timed(source)));
        Assert.Contains("unresolved", rejected.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RemapsPruneRangesAndOptionalCommandReferencesWithoutInterpretingUnrelatedData()
    {
        V4.SameValue(
            V4.Obj(
                ("shadowedRange", V4.Obj(("start", V4.Num(0)), ("end", V4.Num(2)))),
                ("shadowedSeqs", V4.Arr(V4.Num(0), V4.Num(2)))),
            V4References.RemapV3References(
                V4.Event(
                    "compaction/prune",
                    2,
                    1,
                    V4.Obj(
                        ("shadowedRange", V4.Obj(("start", V4.Num(0)), ("end", V4.Num(1)))),
                        ("shadowedSeqs", V4.Arr(V4.Num(0), V4.Num(1))))),
                3,
                [0, 2]).Data,
            "prune range");

        // 没有 sourceEventSeq 的 command/done 原样通过：映射表只在有引用时才参与。
        V4.SameValue(
            V4.Obj(("commandId", V4.Str("c")), ("kind", V4.Str("error"))),
            V4References.RemapV3References(
                V4.Event("command/done", 1, 1, V4.Obj(("commandId", V4.Str("c")), ("kind", V4.Str("error")))),
                2,
                [0]).Data,
            "command reference");

        // data 是 null 的事件不改：没有载荷就没有坐标。
        // 断言的是 `SessionJsonNull`，不是 C# 的 null——本仓的 JSON null 是一个值，不是一个缺席。
        Assert.Same(
            SessionJsonNull.Instance,
            V4References.RemapV3References(V4.Event("feedback/record", 1, 1, null), 2, [0]).Data);
    }

    [Theory]
    [InlineData("null data")]
    [InlineData("sourceEventSeq 2")]
    [InlineData("sourceEventSeq -1")]
    [InlineData("null messageSeqs")]
    [InlineData("null targets")]
    [InlineData("null target")]
    public void RefusesMalformedSourceReferencesAfterInsertion(string name)
    {
        var source = name switch
        {
            "null data" => V4.Event("command/done", 2, 1, null),
            "sourceEventSeq 2" => V4.Event("command/done", 2, 1, V4.Obj(("sourceEventSeq", V4.Num(2)))),
            "sourceEventSeq -1" => V4.Event("command/done", 2, 1, V4.Obj(("sourceEventSeq", V4.Num(-1)))),
            "null messageSeqs" => V4.Event("session/title", 2, 1, V4.Obj(("messageSeqs", V4.Null))),
            "null targets" => V4.Event("image/offload", 2, 1, V4.Obj(("targets", V4.Null))),
            _ => V4.Event("image/offload", 2, 1, V4.Obj(("targets", V4.Arr(V4.Null)))),
        };

        Assert.ThrowsAny<Exception>(() => V4References.RemapV3References(source, 3, [0, 2]));
    }

    private static void AssertEventField(
        SessionFormatArtifact artifact,
        int index,
        string key,
        SessionJsonValue expected) =>
        V4.SameValue(expected, artifact.Events[index].Get(key), $"event {index} {key}");

    /// <summary>上游 <c>{runType:'restart', firstSeq:0, *expand(){yield* source}}</c>。</summary>
    private sealed class PrefixRun(IReadOnlyList<SessionFormatEvent> events) : ISessionFormatEventRun
    {
        public string RunType => "restart";

        public long FirstSeq => 0;

        public long EventCount => events.Count;

        public IEnumerable<SessionFormatEvent> Expand() => events;
    }
}
