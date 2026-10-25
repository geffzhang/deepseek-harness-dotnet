namespace Dsh.Session.Format.V2ToV3.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V2ToV3;

/// <summary>流式系统提示词提升（上游 <c>migration.spec.ts</c> 的前半段）。</summary>
/// <remarks>
/// <para>
/// <b>这一批判的事只有一件：</b> 把 <c>header.system</c> 提成 <c>system/message</c> 之后，
/// "每次请求模型时看到的消息序列"必须与 v2 一模一样。所以这里有一份 <see cref="Requests"/>
/// ——它按表面操作重放表面，把每个 <c>request/header</c> 时刻的完整输入算出来。
/// 断言写的是"v3 重放 == v2 重放"，而不是"某条事件长什么样"。
/// </para>
/// <para>
/// <b>时间统一是 42。</b> 上游这半段就是这么造的（`time: 42`），断言里的
/// [type, time] 比较实际上只比类型——这是上游的口径，不是遗漏。
/// </para>
/// </remarks>
public sealed class MigrationTests
{
    private static SessionFormatHeader Header => V3.SourceHeader(id: "identity");

    private static SessionJsonValue Append => V3.Str("append");

    private static SessionFormatEvent E(string type, SessionJsonValue? data, SessionJsonValue? surfaceOp = null) =>
        surfaceOp is null
            ? V3.Event(type, 0, 42, data)
            : V3.Event(type, 0, 42, data, ("surfaceOp", surfaceOp));

    private static SessionFormatEvent User(string id = "user") =>
        E("user/message", V3.UserMessage(id, id), Append);

    private static SessionFormatEvent Request(string? system = null, string reason = "initial") =>
        E("request/header", V3.Request(system, reason));

    private static IReadOnlyList<SessionFormatEvent> Opening() =>
    [
        E("turn/start", V3.Obj(("turn", V3.Num(1)))),
        E("step/start", V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
    ];

    private static SessionFormatEvent Closing(string type) =>
        type == "turn/end"
            ? E(type, V3.Obj(("turn", V3.Num(1)), ("reason", V3.Obj(("kind", V3.Str("completed"))))))
            : E(type, V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1))));

    /// <summary>一条边 + v3 校验（上游 migration.spec 的 <c>migrate</c>）。</summary>
    private static SessionFormatArtifact Migrate(
        IReadOnlyList<SessionFormatEvent> events,
        SessionFormatHeader? source = null,
        long? sourceCut = 0) =>
        V3.MigrateAndRestore(
            V3.Dense([.. events]),
            source ?? Header,
            sourceCut,
            "feedback/message-put",
            "feedback/message-delete");

    [Fact]
    public void EmitsAnEmptyHeadImmediatelyAfterFirstStepAndCapturesChangedAndClearedPrompts()
    {
        var input = V3.Dense(
        [
            .. Opening(),
            User(),
            Request("first"),
            Request("first"),
            Request("changed"),
            Request(),
            Request(string.Empty),
        ]);

        var (stage, collector, _) = V3.Start(Header);
        stage.TransformEvent(input[0], collector);
        Assert.Single(collector.Values);
        stage.TransformEvent(input[1], collector);
        Assert.Equal(
            ["turn/start", "step/start", "system/message"],
            collector.Values.Select(@event => @event.Type).ToArray());
        foreach (var @event in input.Skip(2))
        {
            stage.TransformEvent(@event, collector);
        }

        Assert.Equal(0L, stage.Finish(collector));

        var output = Migrate(input);
        Assert.Equal(4, output.Events.Count(@event => @event.Type == "system/message"));
        V3.AssertSameRequests(V3.Requests(input, 2), V3.Requests(output.Events, 3));
        Assert.Equal(
            input.Select(@event => (@event.Type, @event.Time)).ToArray(),
            output.Events.Where(@event => @event.Type != "system/message").Select(@event => (@event.Type, @event.Time)).ToArray());
        Assert.All(
            output.Events.Where(@event => @event.Type == "request/header"),
            @event => Assert.False(((SessionJsonObject)((SessionJsonObject)@event.Data).Get("header")!).ContainsKey("system")));
        V3.AssertSameArtifact(output, Migrate(input));
        Assert.Equal(V3.Request("first"), input[3].Data);
    }

    [Fact]
    public void RemapsExactLocalRangesAndListsWithoutPuttingTheHeadInsideCompaction()
    {
        var source = V3.Dense(
        [
            .. Opening(),
            User("a"),
            Request("sys"),
            User("b"),
            E("compaction/prune", V3.Obj(
                ("shadowedRange", V3.Obj(("start", V3.Num(2)), ("end", V3.Num(4)))),
                ("shadowedSeqs", V3.Arr(V3.Num(2), V3.Num(4))),
                ("shadowedTokenCount", V3.Num(20)))),
            V3.Event(
                "user/message",
                0,
                42,
                V3.UserMessage("replacement", "replacement"),
                ("surfaceOp", V3.Replace(2, 4)),
                ("sourceEventSeqs", V3.Arr(V3.Num(2), V3.Num(4)))),
            E("command/run", V3.Obj(
                ("commandId", V3.Str("c")),
                ("name", V3.Str("x")),
                ("source", V3.Obj(("kind", V3.Str("user")))))),
            E("command/done", V3.Obj(
                ("commandId", V3.Str("c")),
                ("kind", V3.Str("success")),
                ("sourceEventSeq", V3.Num(6)))),
            E("session/title", V3.Obj(
                ("title", V3.Str("title")),
                ("messageSeqs", V3.Arr(V3.Num(2), V3.Num(4))),
                ("source", V3.Obj(("kind", V3.Str("fallback")))))),
        ]);

        var target = Migrate(source);
        var mapped = target.Events.Where(@event => @event.Type != "system/message").ToArray();
        var prune = (SessionJsonObject)mapped[5].Data;

        // 表面：system(2) user a(3) request(5) user b(6) prune(7) 替换(8) ...
        // 所以 2/4 两个源坐标分别落到 3 与 6。
        Assert.Equal(V3.Arr(V3.Num(3), V3.Num(6)), prune.Get("shadowedSeqs"));
        Assert.Equal(prune.Get("shadowedSeqs"), mapped[6].Get("sourceEventSeqs"));
        Assert.Equal(V3.Num(mapped[6].Seq), ((SessionJsonObject)mapped[8].Data).Get("sourceEventSeq"));
        Assert.Equal(prune.Get("shadowedSeqs"), ((SessionJsonObject)mapped[9].Data).Get("messageSeqs"));

        // 把压缩改成遮住受保护的头（v3 里的 4 号就是换过提示词的那条头）→ 拒绝。
        var mutated = target.Events.Select(@event => @event.Type == "compaction/prune"
            ? @event.WithData(((SessionJsonObject)@event.Data)
                .With("shadowedRange", V3.Obj(("start", V3.Num(4)), ("end", V3.Num(4))))
                .With("shadowedSeqs", V3.Arr(V3.Num(4))))
            : @event).ToArray();
        var failure = Assert.Throws<SessionFormatException>(
            () => V3.Restore(target with { Events = mutated }));
        Assert.Contains("protected", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsHeaderlessAbortedStepsAndMetadataOnlyLogsWithoutInventingATailRequest()
    {
        var empty = Migrate([]);
        Assert.Empty(empty.Events);
        Assert.Equal("user/message", Migrate([.. Opening(), User()]).Events[^1].Type);
        Assert.Single(Migrate([E("feedback/record", V3.Obj(("text", V3.Str("metadata"))))]).Events);
    }

    [Fact]
    public void DetectsDeterministicHeadAndUpdateIdentityCollisionsWithSourceMessagesInEitherOrder()
    {
        List<SessionFormatEvent> input = [.. Opening(), User(), Request("system")];
        var output = Migrate(input);
        var ids = output.Events
            .Where(@event => @event.Type == "system/message")
            .Select(@event => ((SessionJsonString)((SessionJsonObject)((SessionJsonObject)@event.Data).Get("message")!).Get("id")!).Value)
            .ToArray();
        Assert.NotEmpty(ids);
        foreach (var id in ids)
        {
            List<SessionFormatEvent> colliding = [.. Opening(), User(id), Request("system")];
            var failure = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => Migrate(colliding));
            Assert.Contains("collides", failure.Message, StringComparison.Ordinal);
        }

        // 前面插一条收件箱事件会让生成的 id 换锚点，于是"同一个 id"要在新的位置上撞。
        var priorInbox = E("agent/inbox/spliced", V3.Obj(
            ("target", V3.Str("next-turn")),
            ("start", V3.Num(0)),
            ("inserted", V3.Arr(V3.UserMessage("placeholder", "placeholder")))));
        var shifted = Migrate([priorInbox, .. input]);
        var head = shifted.Events.First(@event => @event.Type == "system/message");
        var messageId = ((SessionJsonString)((SessionJsonObject)((SessionJsonObject)head.Data).Get("message")!).Get("id")!).Value;
        var collidingInbox = E("agent/inbox/spliced", V3.Obj(
            ("target", V3.Str("next-turn")),
            ("start", V3.Num(0)),
            ("inserted", V3.Arr(V3.UserMessage(messageId, messageId)))));
        Assert.Throws<SessionFormatUnsupportedMigrationException>(() => Migrate([collidingInbox, .. input]));
    }

    [Fact]
    public void RefusesPreStepSurfacesAndChangedPromptsOutsideAStepRatherThanReorderingSourceHistory()
    {
        var beforeStep = Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => Migrate([User(), .. Opening()]));
        Assert.Contains("before first step", beforeStep.Message, StringComparison.Ordinal);

        var early = Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => Migrate([
                E("turn/start", V3.Obj(("turn", V3.Num(1)))),
                Request("early"),
                .. Opening(),
            ]));
        Assert.Contains("outside an open step", early.Message, StringComparison.Ordinal);

        var late = Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => Migrate([.. Opening(), Closing("step/end"), Request("late")]));
        Assert.Contains("outside an open step", late.Message, StringComparison.Ordinal);
    }

    public static IEnumerable<object?[]> DeliveryGenerations =>
    [
        [null],
        [0L],
        [1L],
        [2L],
    ];

    [Theory]
    [MemberData(nameof(DeliveryGenerations))]
    public void PreservesDeliveryGenerationCoordinatesAndValidatesOwnershipBeforePromotion(long? version)
    {
        var marker = version is null
            ? E("session-log-deepseek/delivery-accepted", V3.Obj(
                ("sessionId", V3.Str("identity")),
                ("throughSeq", V3.Num(1))))
            : E("session-log-deepseek/delivery-accepted", V3.Obj(
                ("sessionId", V3.Str("identity")),
                ("throughSeq", V3.Num(1)),
                ("sessionFormatVersion", V3.Num(version.Value))));

        var target = Migrate([.. Opening(), marker]);
        Assert.Equal(marker.Data, target.Events[^1].Data);

        var foreign = marker.WithData(((SessionJsonObject)marker.Data!)
            .With("sessionId", V3.Str("foreign"))
            .With("sessionFormatVersion", V3.Num(2)));
        var failure = Assert.Throws<SessionFormatException>(() => Migrate([.. Opening(), foreign]));
        Assert.Contains("wrong Session", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DerivesUnknownSeededCutsAfterInsertionAndIsolatesSimultaneousStages()
    {
        var source = V3.SourceHeader(id: "identity", isSeeded: true, parent: true);
        var events = V3.Dense(
        [
            .. Opening(),
            Request("seed"),
            E("session-log-deepseek/delivery-accepted", V3.Obj(
                ("sessionId", V3.Str("parent")),
                ("throughSeq", V3.Num(1)),
                ("sessionFormatVersion", V3.Num(2)))),
            E("session/end-seed", V3.Obj(("inherited", V3.Bool(true)))),
        ]);

        var a = V3.Start(source, sourceCut: null);
        var b = V3.Start();
        Assert.False(a.Stage.HeaderInheritedEventCount.HasValue);
        Assert.Equal(0L, b.Stage.HeaderInheritedEventCount.Value);
        foreach (var @event in events)
        {
            a.Stage.TransformEvent(@event, a.Collector);
        }

        // 源切点 4（标记自己的序号）在插入两条系统消息之后变成 6。
        Assert.Equal(6L, a.Stage.Finish(a.Collector));
        Assert.Equal(0L, b.Stage.Finish(b.Collector));
        Assert.Equal(6L, Migrate(events, source, 4).InheritedEventCount);

        var disagree = Assert.Throws<SessionFormatException>(() => Migrate(events, source, 3));
        Assert.Contains("source cut", disagree.Message, StringComparison.Ordinal);

        Assert.ThrowsAny<SessionFormatException>(() => Migrate([], source, null));
        Assert.ThrowsAny<SessionFormatException>(
            () => Migrate([E("session/end-seed", V3.Obj(("inherited", V3.Bool(true))))]));
    }

    [Fact]
    public void PreservesExactToolNotStartedMessageIdsThroughCoordinateShifts()
    {
        const string CallId = "call-with-dashes";
        var assistant = E("assistant/message", V3.Obj(
            ("turn", V3.Num(1)),
            ("step", V3.Num(1)),
            ("stream", V3.Arr()),
            ("message", V3.Obj(
                ("id", V3.Str("assistant")),
                ("role", V3.Str("assistant")),
                ("content", V3.Arr(V3.Obj(
                    ("type", V3.Str("tool-call")),
                    ("id", V3.Str(CallId)),
                    ("name", V3.Str("test")),
                    ("arguments", V3.Str("{}"))))),
                ("source", V3.ModelSource())))), Append);

        var repair = Repair("interrupted-tool-result-" + CallId + "-4", CallId);
        List<SessionFormatEvent> input =
        [
            .. Opening(),
            Request("system"),
            assistant,
            repair,
            Closing("step/end"),
        ];

        var target = Migrate(input);
        var settled = target.Events.First(@event => @event.Type == "tool/result");
        Assert.Equal(repair.Data, settled.Data);
        // 插了两条系统消息：源 4 → 目标 6。
        Assert.Equal(6L, settled.Seq);

        var historical = repair.WithData(RenameRepair(repair.Data, "interrupted-tool-result-" + CallId + "-999"));
        var inherited = Migrate([.. input.Take(4), historical, .. input.Skip(5)]);
        Assert.Equal(historical.Data, inherited.Events.First(@event => @event.Type == "tool/result").Data);
        Assert.Same(inherited, V3.Restore(inherited));

        var arbitrary = repair.WithData(RenameRepair(repair.Data, "arbitrary-repair-id"));
        var failure = Assert.Throws<SessionFormatException>(
            () => Migrate([.. input.Take(4), arbitrary, .. input.Skip(5)]));
        Assert.Contains("canonical historical", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PreservesOtherSessionCapturesWorkflowLocalSeqAndModelInputContainingSourceNumbers()
    {
        var reference = V3.Obj(
            ("kind", V3.Str("session-reference")),
            ("form", V3.Str("recall")),
            ("version", V3.Num(1)),
            ("references", V3.Arr(V3.Obj(
                ("sessionId", V3.Str("other")),
                ("label", V3.Str("other")),
                ("capturedThroughSeq", V3.Num(99)),
                ("capturedFormatVersion", V3.Num(2)),
                ("compacted", V3.Bool(false)),
                ("originalMessages", V3.Num(1)),
                ("retainedMessages", V3.Num(1)),
                ("omittedMessages", V3.Num(0)),
                ("omittedBytes", V3.Num(0)),
                ("truncated", V3.Bool(false)),
                ("inputIndex", V3.Num(0))))));

        var input = V3.Dense(
        [
            .. Opening(),
            E("user/message", V3.Obj(
                ("id", V3.Str("user")),
                ("role", V3.Str("user")),
                ("content", V3.Arr(V3.Text("input"))),
                ("source", reference)), Append),
            E("tool-workflow/agent-start", V3.Obj(
                ("runId", V3.Str("run")),
                ("seq", V3.Num(99)),
                ("label", V3.Str("child")),
                ("childId", V3.Str("other")))),
            User("human"),
            E("session/title-llm-request", V3.Obj(
                ("titleProvider", V3.Str("mock")),
                ("messageSeqs", V3.Arr(V3.Num(4))),
                ("route", V3.Config()),
                ("system", V3.Str("title system")),
                ("messages", V3.Arr(V3.Obj(
                    ("id", V3.Str("title")),
                    ("role", V3.Str("user")),
                    ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("dsh-session-title-llm")))),
                    ("content", V3.Arr(V3.Text("source seq=4 (preserved model input)")))))),
                ("maxTokens", V3.Num(20)))),
        ]);

        var target = Migrate(input);
        var kept = target.Events.Where(@event => @event.Type != "system/message").ToArray();
        Assert.Equal(input[2].Data, kept[2].Data);
        Assert.Equal(input[3].Data, kept[3].Data);
        Assert.Equal(V3.Arr(V3.Num(5)), ((SessionJsonObject)kept[5].Data).Get("messageSeqs"));
        Assert.Equal(
            ((SessionJsonObject)input[5].Data).Get("messages"),
            ((SessionJsonObject)kept[5].Data).Get("messages"));
    }

    [Fact]
    public void ExpandsCompactInputIncrementallyThroughIndependentStageState()
    {
        var (stage, collector, _) = V3.Start(Header);
        var input = V3.Dense([.. Opening(), Request("run")]);
        stage.TransformRun(new FakeRun("test", 0, 3, input), collector);
        Assert.Equal(0L, stage.Finish(collector));
        V3.AssertSame(Migrate(input).Events, collector.Values);
    }

    public static IEnumerable<object?[]> CollapseGenerations => [[0L], [1L]];

    [Theory]
    [MemberData(nameof(CollapseGenerations))]
    public void DerivesTheInheritedCutAfterAssistantChunksCollapseUpstream(long version)
    {
        var chunks = new[]
        {
            E("assistant/chunk", V3.Obj(
                ("turn", V3.Num(1)),
                ("step", V3.Num(1)),
                ("chunk", V3.Obj(("type", V3.Str("text-delta")), ("index", V3.Num(0)), ("text", V3.Str("hello")))))),
            E("assistant/chunk", V3.Obj(
                ("turn", V3.Num(1)),
                ("step", V3.Num(1)),
                ("chunk", V3.Obj(("type", V3.Str("finish")), ("reason", V3.Obj(("kind", V3.Str("stop")))))))),
        };
        var assistant = V3.Event(
            "assistant/message",
            0,
            42,
            V3.Obj(
                ("turn", V3.Num(1)),
                ("step", V3.Num(1)),
                ("message", V3.Obj(
                    ("id", V3.Str("assistant")),
                    ("role", V3.Str("assistant")),
                    ("source", V3.ModelSource()),
                    ("content", V3.Arr(V3.Text("hello")))))),
            ("surfaceOp", Append),
            ("sourceEventSeqs", V3.Arr(V3.Num(3), V3.Num(4))));
        var source = V3.Dense(
        [
            .. Opening(),
            Request("seed"),
            .. chunks,
            assistant,
            Closing("step/end"),
            Closing("turn/end"),
            E("session/end-seed", V3.Obj()),
        ]);

        var physical = V3.Obj(
            ("type", V3.Str("session")),
            ("version", V3.Num(version)),
            ("id", V3.Str("identity")),
            ("createdAt", V3.Num(1)),
            ("delegationDepth", V3.Num(0)),
            ("seedLength", V3.Num(8)));
        var output = V3.Reopen(source, physical);
        Assert.Equal(8L, output.InheritedEventCount);
        Assert.DoesNotContain(output.Events, @event => @event.Type == "assistant/chunk");
        Assert.Equal(2, output.Events.Count(@event => @event.Type == "system/message"));
        Assert.Equal(output.InheritedEventCount, output.Events[^1].Seq);
    }

    public static IEnumerable<object?[]> SeededGenerations => [[0L], [1L], [2L]];

    [Theory]
    [MemberData(nameof(SeededGenerations))]
    public void RestoresSeededSessionsThroughPhysicalCodecsAndEveryAdjacentStage(long version)
    {
        var source = V3.Dense(
        [
            .. Opening(),
            User(),
            Request("seed"),
            Closing("step/end"),
            Closing("turn/end"),
            E("session/end-seed", version == 2 ? V3.Obj(("inherited", V3.Bool(true))) : V3.Obj()),
        ]);
        var physical = version == 2
            ? V3.Obj(
                ("type", V3.Str("session")),
                ("version", V3.Num(2)),
                ("id", V3.Str("identity")),
                ("createdAt", V3.Num(1)),
                ("isSeeded", V3.Bool(true)),
                ("delegationDepth", V3.Num(0)))
            : V3.Obj(
                ("type", V3.Str("session")),
                ("version", V3.Num(version)),
                ("id", V3.Str("identity")),
                ("createdAt", V3.Num(1)),
                ("delegationDepth", V3.Num(0)),
                ("seedLength", V3.Num(6)));

        var output = V3.Reopen(source, physical);
        Assert.Equal(8L, output.InheritedEventCount);
        V3.AssertSameRequests(V3.Requests(source, 2), V3.Requests(output.Events, 3));
    }

    public static IEnumerable<object?[]> UnauditedPayloads => new[]
    {
        E("external/opaque", V3.Obj(("seq", V3.Num(1)))),
        V3.Event("external/opaque", 0, 42, V3.Obj(), ("ignorable", V3.Bool(true))),
        V3.Event("request/header", 0, 42, V3.Obj(
            ("reason", V3.Str("initial")),
            ("header", V3.Obj(("config", V3.Config()), ("system", V3.Str(string.Empty)))),
            ("futureRef", V3.Num(0)))),
        E("user/message", V3.Obj(
            ("id", V3.Str("user")),
            ("role", V3.Str("user")),
            ("content", V3.Arr(V3.Text("input"))),
            ("source", V3.Obj(("kind", V3.Str("future")), ("seq", V3.Num(0))))), Append),
    }.Select(value => new object?[] { value });

    [Theory]
    [MemberData(nameof(UnauditedPayloads))]
    public void RejectsUnauditedPayloads(SessionFormatEvent bad)
    {
        var failure = Assert.ThrowsAny<SessionFormatException>(() => Migrate([.. Opening(), bad]));
        Assert.True(
            failure.Message.Contains("unclassified", StringComparison.Ordinal)
            || failure.Message.Contains("unexpected", StringComparison.Ordinal),
            failure.Message);
    }

    [Fact]
    public void RejectsInvalidReferencesFutureGenerationClaimsAndUnclassifiedMessageContent()
    {
        var dangling = V3.Event(
            "user/message",
            0,
            42,
            V3.UserMessage(),
            ("surfaceOp", Append),
            ("sourceEventSeqs", V3.Arr(V3.Num(99))));
        var earlier = Assert.Throws<SessionFormatException>(() => Migrate([.. Opening(), dangling]));
        Assert.Contains("earlier", earlier.Message, StringComparison.Ordinal);

        var unknown = Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => Migrate([.. Opening(), E("system/message", V3.Obj())]));
        Assert.Contains("unclassified", unknown.Message, StringComparison.Ordinal);

        var future = Assert.Throws<SessionFormatException>(() => Migrate([
            .. Opening(),
            E("session-log-deepseek/delivery-accepted", V3.Obj(
                ("sessionId", V3.Str("identity")),
                ("throughSeq", V3.Num(1)),
                ("sessionFormatVersion", V3.Num(3)))),
        ]));
        Assert.Contains("format v3", future.Message, StringComparison.Ordinal);

        var content = V3.Event(
            "user/message",
            0,
            42,
            V3.Obj(
                ("id", V3.Str("user")),
                ("role", V3.Str("user")),
                ("content", V3.Arr(V3.Obj(("type", V3.Str("future-block")), ("seq", V3.Num(1))))),
                ("source", V3.Obj(("kind", V3.Str("user"))))),
            ("surfaceOp", Append));
        var blocked = Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => Migrate([.. Opening(), content]));
        Assert.Contains("unclassified message content", blocked.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MigratesAuditedAgentRelaySourcesAndFileBlocksVerbatimRefusingUnclassifiedMembers()
    {
        var relay = V3.Obj(
            ("kind", V3.Str("agent-message")),
            ("form", V3.Str("relay")),
            ("senderSessionId", V3.Str("other-session")));
        var attachment = V3.Obj(
            ("attachmentId", V3.Str("sha256:content")),
            ("name", V3.Str("poem.txt")),
            ("bytes", V3.Num(16)));
        var message = V3.Obj(
            ("id", V3.Str("relay")),
            ("role", V3.Str("user")),
            ("source", relay),
            ("content", V3.Arr(V3.Obj(("type", V3.Str("file")), ("attachment", attachment)))));
        var inbox = E("agent/inbox/spliced", V3.Obj(
            ("target", V3.Str("next-turn")),
            ("start", V3.Num(0)),
            ("inserted", V3.Arr(message))));

        var output = Migrate([inbox, .. Opening(), V3.Event("user/message", 0, 42, message, ("surfaceOp", Append))]);
        Assert.Equal(inbox.Data, output.Events[0].Data);
        Assert.Equal(message, output.Events[^1].Data);

        var bad = new[]
        {
            message.With("source", relay.With("sourceEventSeq", V3.Num(0))),
            message.With("source", relay.With("form", V3.Str("notice"))),
            message.With("content", V3.Arr(V3.Obj(("type", V3.Str("file")), ("attachment", attachment.With("seq", V3.Num(0)))))),
            message.With("content", V3.Arr(V3.Obj(("type", V3.Str("file")), ("attachment", attachment.With("bytes", V3.Num(-1)))))),
        };
        foreach (var value in bad)
        {
            Assert.ThrowsAny<SessionFormatException>(
                () => Migrate([.. Opening(), V3.Event("user/message", 0, 42, value, ("surfaceOp", Append))]));
        }
    }

    public static IEnumerable<object?[]> AttemptGenerations => [[0L], [1L], [2L]];

    [Theory]
    [MemberData(nameof(AttemptGenerations))]
    public void RestoresLogOnlyFailedAttemptsWithoutInvokingTheV0EventInventory(long version)
    {
        var finish = V3.Obj(
            ("type", V3.Str("finish")),
            ("reason", V3.Obj(
                ("kind", V3.Str("error")),
                ("error", V3.Obj(("name", V3.Str("ProviderError")), ("message", V3.Str("failed")))))));
        var attempts = version == 2
            ? new[] { E("assistant/attempt", V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)), ("stream", V3.Arr(finish)))) }
            : [E("assistant/chunk", V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)), ("chunk", finish)))];
        var source = V3.Dense([.. Opening(), .. attempts]);
        var physical = version == 2
            ? V3.Obj(
                ("type", V3.Str("session")),
                ("version", V3.Num(2)),
                ("id", V3.Str("identity")),
                ("createdAt", V3.Num(1)),
                ("isSeeded", V3.Bool(false)),
                ("delegationDepth", V3.Num(0)))
            : V3.Obj(
                ("type", V3.Str("session")),
                ("version", V3.Num(version)),
                ("id", V3.Str("identity")),
                ("createdAt", V3.Num(1)),
                ("delegationDepth", V3.Num(0)));

        Assert.Equal("assistant/attempt", V3.Reopen(source, physical).Events[^1].Type);
    }

    [Fact]
    public void RejectsMalformedAttemptsAndUnauditedAttemptFields()
    {
        var invalid = new[]
        {
            V3.Obj(("turn", V3.Num(0)), ("step", V3.Num(1)), ("stream", V3.Arr())),
            V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)), ("stream", V3.Null)),
            V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)), ("stream", V3.Arr()), ("seqRef", V3.Num(0))),
        };
        foreach (var data in invalid)
        {
            Assert.ThrowsAny<SessionFormatException>(() => Migrate([.. Opening(), E("assistant/attempt", data)]));
        }
    }

    [Fact]
    public void PreservesMessageFeedbackIdentitiesAndRejectsUnauditedFeedbackFields()
    {
        var feedback = E("feedback/message-put", V3.Obj(
            ("sessionId", V3.Str("other")),
            ("item", V3.Obj(
                ("messageId", V3.Str("unchanged")),
                ("rating", V3.Str("positive")),
                ("version", V3.Str("opaque")),
                ("createdAt", V3.Num(1)),
                ("updatedAt", V3.Num(2))))));
        Assert.Equal(feedback.Data, Migrate([.. Opening(), feedback]).Events[^1].Data);

        var bad = feedback.WithData(((SessionJsonObject)feedback.Data!).With("seq", V3.Num(2)));
        var failure = Assert.Throws<SessionFormatException>(() => Migrate([.. Opening(), bad]));
        Assert.Contains("unexpected", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>一条 <c>TOOL_NOT_STARTED</c> 修复结果。</summary>
    private static SessionFormatEvent Repair(string id, string callId)
    {
        var block = V3.Obj(
            ("type", V3.Str("tool-result")),
            ("toolCallId", V3.Str(callId)),
            ("isError", V3.Bool(true)),
            ("content", V3.Arr(V3.Text(
                "The tool call was interrupted before the Harness recorded it as started. Retry it if it is still needed."))));
        var message = V3.Obj(
            ("id", V3.Str(id)),
            ("role", V3.Str("user")),
            ("source", V3.Obj(("kind", V3.Str("tool")), ("callId", V3.Str(callId)))),
            ("content", V3.Arr(block)));
        return E("tool/result", V3.Obj(
            ("turn", V3.Num(1)),
            ("step", V3.Num(1)),
            ("error", V3.Obj(("name", V3.Str("ToolNotStartedError")), ("code", V3.Str("TOOL_NOT_STARTED")))),
            ("message", message)), Append);
    }

    private static SessionJsonValue RenameRepair(SessionJsonValue data, string id) =>
        ((SessionJsonObject)data).With(
            "message",
            ((SessionJsonObject)((SessionJsonObject)data).Get("message")!).With("id", V3.Str(id)));

    /// <summary>一条把一组已排好序的事件原样吐出来的紧凑串（上游内联的 <c>{ expand() { yield* input } }</c>）。</summary>
    private sealed class FakeRun(string runType, long firstSeq, long eventCount, IReadOnlyList<SessionFormatEvent> events)
        : ISessionFormatEventRun
    {
        public string RunType => runType;

        public long FirstSeq => firstSeq;

        public long EventCount => eventCount;

        public IEnumerable<SessionFormatEvent> Expand() => events;
    }
}
