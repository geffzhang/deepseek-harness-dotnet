namespace Dsh.Session.Format.V2ToV3.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V2ToV3;

/// <summary>PTC 词表改名与它在冻结关系层里的生命周期（上游 <c>migration.spec.ts</c> 后两段）。</summary>
/// <remarks>
/// <para>
/// <b>改名只改"归属槽"。</b> 工具参数里的 <c>tools-code-mode</c>、正文里的
/// <c>tool/code-dispatch</c>、消息 id 都不是归属槽——在它们上面做字符串替换会把用户数据改坏。
/// </para>
/// <para>
/// <b>冻结的关系层只认旧名字。</b> v3 的 <c>tool/ptc-dispatch*</c> 要投影成
/// <c>tool/code-dispatch*</c> 才能过生命周期校验（根/父/子 callId、重复开始、孤儿结算）。
/// 已退役的旧名字反过来只有带 <c>ignorable</c> 才放行。
/// </para>
/// </remarks>
public sealed class PtcTests
{
    private static SessionFormatHeader Header => V3.SourceHeader(id: "identity");

    private static SessionJsonValue Append => V3.Str("append");

    private static SessionFormatEvent E(string type, SessionJsonValue? data, SessionJsonValue? surfaceOp = null) =>
        surfaceOp is null
            ? V3.Event(type, 0, 42, data)
            : V3.Event(type, 0, 42, data, ("surfaceOp", surfaceOp));

    private static SessionFormatEvent User(string id = "user") =>
        E("user/message", V3.UserMessage(id, id), Append);

    private static SessionFormatEvent PluginUser(string plugin, string id) =>
        E("user/message", V3.Obj(
            ("id", V3.Str(id)),
            ("role", V3.Str("user")),
            ("content", V3.Arr(V3.Text(id))),
            ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str(plugin))))), Append);

    private static SessionFormatEvent Request(string? system = null) => E("request/header", V3.Request(system));

    private static IReadOnlyList<SessionFormatEvent> Opening() =>
    [
        E("turn/start", V3.Obj(("turn", V3.Num(1)))),
        E("step/start", V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
    ];

    private static SessionFormatArtifact Migrate(IReadOnlyList<SessionFormatEvent> events) =>
        V3.MigrateAndRestore(V3.Dense([.. events]), Header);

    private static SessionJsonObject Dispatch() => V3.Obj(
        ("rootCallId", V3.Str("tools-code-mode:root")),
        ("parentCallId", V3.Str("tools-code-mode:root")),
        ("subCallId", V3.Str("tools-code-mode:child")),
        ("name", V3.Str("read")),
        ("arguments", V3.Obj(
            ("text", V3.Str("tools-code-mode")),
            ("type", V3.Str("tool/code-dispatch")))));

    [Fact]
    public void RenamesPtcAfterSystemInsertionAndRemapsLocalReferencesWithoutTouchingToolJsonOrIdentities()
    {
        var dispatch = Dispatch();
        var input = V3.Dense(
        [
            .. Opening(),
            PluginUser("tools-code-mode", "tools-code-mode:message"),
            Request("prompt"),
            E("tool/code-dispatch-start", dispatch),
            E("tool/code-dispatch", V3.Obj(
                ("rootCallId", V3.Str("tools-code-mode:root")),
                ("parentCallId", V3.Str("tools-code-mode:root")),
                ("subCallId", V3.Str("tools-code-mode:child")),
                ("name", V3.Str("read")),
                ("arguments", V3.Obj(
                    ("text", V3.Str("tools-code-mode")),
                    ("type", V3.Str("tool/code-dispatch")))),
                ("isError", V3.Bool(false)),
                ("content", V3.Arr(V3.Text("tool/code-dispatch tools-code-mode"))))),
            E("command/run", V3.Obj(
                ("commandId", V3.Str("cmd")),
                ("name", V3.Str("test")),
                ("source", V3.Obj(("kind", V3.Str("user")))))),
            E("command/done", V3.Obj(
                ("commandId", V3.Str("cmd")),
                ("kind", V3.Str("success")),
                ("sourceEventSeq", V3.Num(5)))),
            V3.Event(
                "user/message",
                0,
                42,
                V3.Obj(
                    ("id", V3.Str("tools-ptc:message")),
                    ("role", V3.Str("user")),
                    ("content", V3.Arr(V3.Text("tools-ptc:message"))),
                    ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("tools-ptc"))))),
                ("surfaceOp", V3.Replace(2, 2)),
                ("sourceEventSeqs", V3.Arr(V3.Num(2), V3.Num(5)))),
            Request(),
        ]);

        var output = Migrate(input);

        // 工具参数整块原样带走：里面的 tools-code-mode / tool/code-dispatch 不是归属槽。
        Assert.Equal(dispatch, output.Events.First(@event => @event.Type == "tool/ptc-dispatch-start").Data);
        var settle = output.Events.First(@event => @event.Type == "tool/ptc-dispatch");
        Assert.Equal(input[5].Data, settle.Data);
        Assert.Equal(
            V3.Num(settle.Seq),
            ((SessionJsonObject)output.Events.First(@event => @event.Type == "command/done").Data).Get("sourceEventSeq"));

        var users = output.Events.Where(@event => @event.Type == "user/message").ToArray();
        Assert.Equal(
            V3.Obj(
                ("id", V3.Str("tools-code-mode:message")),
                ("role", V3.Str("user")),
                ("content", V3.Arr(V3.Text("tools-code-mode:message"))),
                ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("tools-ptc"))))),
            users[0].Data);
        Assert.Equal(
            V3.Obj(
                ("id", V3.Str("tools-ptc:message")),
                ("role", V3.Str("user")),
                ("content", V3.Arr(V3.Text("tools-ptc:message"))),
                ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("tools-ptc"))))),
            users[1].Data);
        Assert.Equal(V3.Arr(V3.Num(users[0].Seq), V3.Num(settle.Seq)), users[1].Get("sourceEventSeqs"));
        V3.AssertSameRequests(V3.Requests(input, 2), V3.Requests(output.Events, 3));
    }

    [Fact]
    public void RenamesExactAttributionSlotsInInboxAndTitleMessagesButNotSimilarPluginLabelsOrText()
    {
        var old = V3.Obj(
            ("id", V3.Str("tools-code-mode")),
            ("role", V3.Str("user")),
            ("content", V3.Arr(V3.Text("tools-code-mode"))),
            ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("tools-code-mode")))));
        var untouched = V3.Obj(
            ("id", V3.Str("tools-code-mode-extra")),
            ("role", V3.Str("user")),
            ("content", V3.Arr(V3.Text("tools-code-mode-extra"))),
            ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("tools-code-mode-extra")))));
        var input = V3.Dense(
        [
            E("agent/inbox/spliced", V3.Obj(
                ("target", V3.Str("next-turn")),
                ("start", V3.Num(0)),
                ("inserted", V3.Arr(old, untouched)))),
            .. Opening(),
            User("human"),
            E("session/title-llm-request", V3.Obj(
                ("titleProvider", V3.Str("mock")),
                ("messageSeqs", V3.Arr(V3.Num(3))),
                ("route", V3.Config()),
                ("system", V3.Str("tools-code-mode")),
                ("messages", V3.Arr(old, untouched)),
                ("maxTokens", V3.Num(10)))),
        ]);

        var (stage, collector, _) = V3.Start(Header);
        foreach (var @event in input)
        {
            stage.TransformEvent(@event, collector);
        }

        Assert.Equal(
            V3.Arr(
                V3.Obj(
                    ("id", V3.Str("tools-code-mode")),
                    ("role", V3.Str("user")),
                    ("content", V3.Arr(V3.Text("tools-code-mode"))),
                    ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("tools-ptc"))))),
                untouched),
            ((SessionJsonObject)collector.Values[0].Data).Get("inserted"));
        var title = (SessionJsonObject)collector.Values[^1].Data;
        Assert.Equal(
            V3.Arr(
                V3.Obj(
                    ("id", V3.Str("tools-code-mode")),
                    ("role", V3.Str("user")),
                    ("content", V3.Arr(V3.Text("tools-code-mode"))),
                    ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("tools-ptc"))))),
                untouched),
            title.Get("messages"));
        // 系统提示词整段是正文，不是归属槽。
        Assert.Equal(V3.Str("tools-code-mode"), title.Get("system"));
    }

    public static IEnumerable<object?[]> SourceKinds =>
    [
        [SessionFormatSourceKind.Decoded],
        [SessionFormatSourceKind.Transformed],
    ];

    [Theory]
    [MemberData(nameof(SourceKinds))]
    public void RefusesBothRequiredAndIgnorableReservedPtcTagsInAnySourceKind(SessionFormatSourceKind kind)
    {
        foreach (var type in (string[])["tool/ptc-dispatch-start", "tool/ptc-dispatch"])
        {
            foreach (var ignorable in (bool[])[false, true])
            {
                var stage = SessionFormatV2ToV3Migration.Instance.CreateStage(new SessionFormatMigrationStageInput(
                    Header,
                    Header.WithVersion(3),
                    Dsh.Cosmokit.Optional<long>.Of(0),
                    kind));
                var bare = V3.Event(type, 0, 42, V3.Null);
                var failure = Assert.Throws<SessionFormatUnsupportedMigrationException>(
                    () => stage.TransformEvent(bare, new SessionFormatEventCollector()));
                Assert.Contains("unclassified", failure.Message, StringComparison.Ordinal);

                var marked = ignorable
                    ? bare.With("ignorable", V3.Bool(true))
                    : bare;
                var other = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => Migrate([marked]));
                Assert.Contains("unclassified", other.Message, StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData("tool/code-dispatch-start")]
    [InlineData("tool/code-dispatch")]
    public void RefusesRetiredRequiredTagsAfterRecoverableCorruption(string type)
    {
        var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(
            V3.PhysicalV3Header(),
            SessionFormatRecovery.Recoverable);
        var collector = new SessionFormatEventCollector();
        var row = V3.Event(type, 0, 1, V3.Null);
        var failure = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => decoder.DecodeRow(row, collector));
        Assert.Contains("unknown event type", failure.Message, StringComparison.Ordinal);
        var encoded = Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => ReleasedV3SessionFormatCodec.Instance.EncodeEvent(V3.Event(type, 0, 42, V3.Null)));
        Assert.Contains("unknown event type", encoded.Message, StringComparison.Ordinal);
    }

    private static SessionJsonObject DispatchV3() => V3.Obj(
        ("rootCallId", V3.Str("tools-code-mode:root")),
        ("parentCallId", V3.Str("tools-code-mode:root")),
        ("subCallId", V3.Str("tools-code-mode:child")),
        ("name", V3.Str("read")),
        ("arguments", V3.Obj(
            ("path", V3.Str("tools-code-mode")),
            ("nested", V3.Arr(V3.Num(1), V3.Obj(("text", V3.Str("tool/code-dispatch"))))))));

    private static SessionFormatEvent Turn() =>
        V3.Event("turn/start", 0, 1, V3.Obj(("turn", V3.Num(1))));

    private static SessionFormatEvent PtcStart() =>
        V3.Event("tool/ptc-dispatch-start", 1, 2, DispatchV3());

    private static SessionFormatEvent PtcSettle() =>
        V3.Event("tool/ptc-dispatch", 2, 3, DispatchV3()
            .With("isError", V3.Bool(false))
            .With("content", V3.Arr(V3.Text("tools-code-mode"))));

    private static SessionFormatArtifact Native(IReadOnlyList<SessionFormatEvent> events) =>
        V3.Artifact(events);

    [Fact]
    public void ValidatesAFrozenCompletePtcLifecycleAndReturnsOriginalNamesIdsAndReferences()
    {
        var events = new List<SessionFormatEvent>
        {
            Turn(),
            PtcStart(),
            PtcSettle(),
            V3.Event("turn/end", 3, 4, V3.Obj(("turn", V3.Num(1)), ("reason", V3.Obj(("kind", V3.Str("completed")))))),
        };
        var source = Native(events);
        var restored = V3.Restore(source, "tool/ptc-dispatch-start", "tool/ptc-dispatch");
        Assert.Same(source, restored);
        for (var index = 0; index < events.Count; index++)
        {
            Assert.Same(events[index], restored.Events[index]);
        }
    }

    [Fact]
    public void AcceptsAnUnfinishedPtcStartWithoutRequiringAFabricatedSettlement()
    {
        var source = Native([Turn(), PtcStart()]);
        Assert.Same(source, V3.Restore(source));
    }

    [Fact]
    public void RejectsAnOrphanPtcSettlement()
    {
        var source = Native([Turn(), PtcSettle().With("seq", V3.Num(1))]);
        var failure = Assert.Throws<SessionFormatException>(() => V3.Restore(source));
        Assert.Contains("no unique start", failure.Message, StringComparison.Ordinal);
    }

    public static IEnumerable<object?[]> DisagreeingSettlements =>
    [
        [V3.Obj(("name", V3.Str("other")))],
        [V3.Obj(("arguments", V3.Obj(("path", V3.Str("different")))))],
        [V3.Obj(("subCallId", V3.Str("other-child")))],
        [V3.Obj(("parentCallId", V3.Str("missing-parent")))],
        [V3.Obj(("rootCallId", V3.Str("different-root")))],
    ];

    [Theory]
    [MemberData(nameof(DisagreeingSettlements))]
    public void RejectsAPtcSettlementWhoseIdentityOrInputDisagreesWithItsStart(SessionJsonObject replacement)
    {
        var settle = PtcSettle();
        var merged = (SessionJsonObject)settle.Data!;
        foreach (var (key, value) in replacement.Entries)
        {
            merged = merged.With(key, value);
        }

        var source = Native([Turn(), PtcStart(), settle.WithData(merged)]);
        var failure = Assert.Throws<SessionFormatException>(() => V3.Restore(source));
        Assert.True(
            failure.Message.Contains("does not match", StringComparison.Ordinal)
            || failure.Message.Contains("no unique start", StringComparison.Ordinal)
            || failure.Message.Contains("parentCallId", StringComparison.Ordinal)
            || failure.Message.Contains("rootCallId", StringComparison.Ordinal),
            failure.Message);
    }

    [Fact]
    public void RejectsPtcEventsOutsideAnOpenTurn()
    {
        foreach (var @event in (SessionFormatEvent[])[PtcStart(), PtcSettle()])
        {
            var source = Native([@event.With("seq", V3.Num(0))]);
            var failure = Assert.Throws<SessionFormatException>(() => V3.Restore(source));
            Assert.Contains("outside an open turn", failure.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RejectsDuplicatePtcStartsAndSettlements()
    {
        var repeated = Assert.Throws<SessionFormatException>(
            () => V3.Restore(Native([Turn(), PtcStart(), PtcStart().With("seq", V3.Num(2))])));
        Assert.Contains("repeats subCallId", repeated.Message, StringComparison.Ordinal);

        var settled = Assert.Throws<SessionFormatException>(
            () => V3.Restore(Native([Turn(), PtcStart(), PtcSettle(), PtcSettle().With("seq", V3.Num(3))])));
        Assert.Contains("no unique start", settled.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tool/code-dispatch-start")]
    [InlineData("tool/code-dispatch")]
    public void RejectsRequiredObsoleteTagsEvenWhenInstalled(string type)
    {
        var source = Native([V3.Event(type, 0, 1, V3.Null)]);
        var failure = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => V3.Restore(source, type));
        Assert.Contains("format v3 contains unknown event type", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tool/code-dispatch-start")]
    [InlineData("tool/code-dispatch")]
    [InlineData("external/future")]
    public void PreservesIgnorableObsoleteTagsAsOpaqueDataOutsideATurn(string type)
    {
        var source = Native([V3.Event(type, 0, -5, V3.Obj(
            ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("tools-code-mode")))),
            ("invalidLifecycle", V3.Bool(true)),
            ("content", V3.Arr(V3.Str("tool/code-dispatch")))), ("ignorable", V3.Bool(true)))]);
        Assert.Same(source, V3.Restore(source));
        Assert.Equal(type, source.Events[0].Type);
    }

    [Fact]
    public void DoesNotLetAnIgnorableObsoleteStartSatisfyACurrentPtcSettlement()
    {
        var obsolete = PtcStart()
            .With("type", V3.Str("tool/code-dispatch-start"))
            .With("ignorable", V3.Bool(true));
        var failure = Assert.Throws<SessionFormatException>(
            () => V3.Restore(Native([Turn(), obsolete, PtcSettle()])));
        Assert.Contains("no unique start", failure.Message, StringComparison.Ordinal);
    }
}
