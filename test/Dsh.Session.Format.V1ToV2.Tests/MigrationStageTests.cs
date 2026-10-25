namespace Dsh.Session.Format.V1ToV2.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V0ToV1;
using Dsh.Session.Format.V1ToV2;

/// <summary>v1→v2 正文阶段的逐条行为（上游 <c>migration.spec.ts</c> 的前十二块）。</summary>
/// <remarks>
/// <para>
/// <b>这一层要比整条链更细</b>：<c>stageHarness</c> 直接拿正文阶段，绕过物理解码与最终校验，
/// 所以"合并窗口什么时候断""切点插在哪"这类判断在这里才看得见。整条链的用例在
/// <see cref="MigrationArtifactTests"/>。
/// </para>
/// <para>
/// <b>上游的表驱动块在本仓是循环</b>：<c>it.each</c> 的每一行是一条断言，不是一条独立用例，
/// 合并进同一个 <c>[Fact]</c> 与"相邻块并成一条"是同一个口径（见 <c>porting/05-roadmap.md</c> §26 九）。
/// </para>
/// </remarks>
public sealed class MigrationStageTests
{
    private static SessionFormatHeader WithVersion(SessionFormatHeader header, long version) =>
        new([.. header.Entries.Select(entry => entry.Key == "version"
            ? new KeyValuePair<string, SessionJsonValue>("version", SessionJsonNumber.Of(version))
            : entry)]);

    private static string Json(SessionJsonValue value) => SessionJsonText.Render(value);

    [Fact]
    public void MigratesOneExactReleasedV1HeaderWithoutReadingEvents()
    {
        var header = V2.V1Header("header-only");
        var target = SessionFormatV1ToV2Migration.Instance.MigrateHeader(header);
        Assert.True(target.DeepEquals(WithVersion(header, 2)));

        Assert.Contains("v1 header", Assert.ThrowsAny<SessionFormatException>(
            () => SessionFormatV1ToV2Migration.Instance.MigrateHeader(WithVersion(header, 0))).Message);
    }

    [Fact]
    public void ValidatesADirectlyDecodedV1SourceBeforeTransformingIt()
    {
        Assert.Contains("unknown event type", Assert.ThrowsAny<SessionFormatException>(() => V2.Migrate(
            V2.Artifact([V2.Event("external/post-v1", 0, 1, SessionJsonNull.Instance)]))).Message);

        Assert.Contains("unexpected member", Assert.ThrowsAny<SessionFormatException>(() => V2.Migrate(
            V2.Artifact([V2.Event("turn/start", 0, 1, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("postReleaseMember", SessionJsonBoolean.True)))]))).Message);
    }

    [Fact]
    public void RefusesAnAssistantChunkEnvelopeWithAnUnexpectedMember()
    {
        var cases = new (SessionFormatEvent Candidate, string Expected)[]
        {
            (V2.Event("assistant/chunk", 0, 1, V2.Obj(), ("extra", SessionJsonBoolean.True)), "unexpected member extra"),
            (V2.Event("assistant/chunk", 0, 1, V2.Obj(), ("ignorable", SessionJsonBoolean.False)), "ignorable must be true"),
        };

        foreach (var (candidate, expected) in cases)
        {
            var (stage, output) = V2.Harness(kind: SessionFormatSourceKind.Transformed);
            Assert.Contains(expected, Assert.ThrowsAny<SessionFormatException>(
                () => stage.TransformEvent(candidate, output)).Message);
        }

        // 上游这一块还有第三行（少一个 `data` 成员）。本仓造不出来：`SessionFormatEvent` 在构造期
        // 就要求 type/seq/time/data，所以"缺成员的信封"不是一种可以存在的值，
        // 与 `C123` 的七类拒绝同源。校验代码保留（它守着物理行的边界），但没有可写的反例。
    }

    [Fact]
    public void ChecksOwnGenerationDeliveryMarkersButAcceptsInheritedMarkers()
    {
        static SessionFormatEvent Marker(string sessionId) =>
            V2.Event("session-log-deepseek/delivery-accepted", 1, 2, V2.Obj(
                ("sessionId", new SessionJsonString(sessionId)),
                ("throughSeq", SessionJsonNumber.Of(0)),
                ("sessionFormatVersion", SessionJsonNumber.Of(1))));

        var own = V2.Harness("child");
        Assert.Contains("wrong Session", Assert.ThrowsAny<SessionFormatException>(
            () => own.Stage.TransformEvent(Marker("other"), own.Output)).Message);

        var inherited = V2.Harness("child", seeded: true, sourceCut: 2);
        inherited.Stage.TransformEvent(Marker("parent"), inherited.Output);
        var only = Assert.Single(inherited.Output.Values);
        Assert.Equal(0, only.Seq);
        Assert.True(only.DeepEquals(V2.Event("session-log-deepseek/delivery-accepted", 0, 2, V2.Obj(
            ("sessionId", new SessionJsonString("parent")),
            ("throughSeq", SessionJsonNumber.Of(0)),
            ("sessionFormatVersion", SessionJsonNumber.Of(1))))));
    }

    [Fact]
    public void ExpandsGenericRunsAndRefusesAPackedRunSplitByTheInheritedCut()
    {
        var generic = V2.Harness(kind: SessionFormatSourceKind.Transformed);
        var retained = V2.Event("feedback/record", 0, 1, V2.Obj(("text", new SessionJsonString("retained"))));
        generic.Stage.TransformRun(new FakeRun("test-run", 0, retained), generic.Output);
        Assert.Equal(Json(retained), Json(Assert.Single(generic.Output.Values)));

        var split = V2.Harness(seeded: true, sourceCut: 1);
        Assert.Contains("splits one Assistant attempt", Assert.ThrowsAny<SessionFormatException>(
            () => split.Stage.TransformRun(V2.PackedRun(
                0,
                V2.Obj(
                    ("type", new SessionJsonString("text-chunks")),
                    ("time0", SessionJsonNumber.Of(1)),
                    ("index", SessionJsonNumber.Of(0)),
                    ("dt", V2.Arr(SessionJsonNumber.Of(1))),
                    ("texts", V2.Arr(new SessionJsonString("a"), new SessionJsonString("b")))),
                2,
                eventCount: 2), split.Output)).Message);
    }

    [Fact]
    public void CoalescesAdjacentPackedTextAndToolCallRunsWithoutExpandingThem()
    {
        var text = V2.Harness();
        text.Stage.TransformRun(V2.PackedRun(
            0,
            V2.Obj(
                ("type", new SessionJsonString("text-chunks")),
                ("time0", SessionJsonNumber.Of(1)),
                ("index", SessionJsonNumber.Of(0)),
                ("dt", V2.Arr()),
                ("texts", V2.Arr(new SessionJsonString("a")))),
            1), text.Output);
        text.Stage.TransformRun(V2.PackedRun(
            1,
            V2.Obj(
                ("type", new SessionJsonString("text-chunks")),
                ("time0", SessionJsonNumber.Of(3)),
                ("index", SessionJsonNumber.Of(0)),
                ("dt", V2.Arr(SessionJsonNumber.Of(1))),
                ("texts", V2.Arr(new SessionJsonString("b"), new SessionJsonString("c")))),
            4,
            eventCount: 2), text.Output);
        text.Stage.Finish(text.Output);
        var textStream = Assert.IsType<SessionJsonObject>(Assert.Single(text.Output.Values).Data).Get("stream");
        Assert.Equal(
            Json(V2.Arr(PackedText(1, [2, 1], ["a", "b", "c"]))),
            Json(textStream!));

        var tool = V2.Harness();
        var toolDelta = V2.Obj(
            ("type", new SessionJsonString("tool-call-delta")),
            ("index", SessionJsonNumber.Of(0)),
            ("id", new SessionJsonString("call")),
            ("name", new SessionJsonString("read")),
            ("argumentsDelta", new SessionJsonString("{")));
        tool.Stage.TransformEvent(V2.Event("assistant/chunk", 0, 1, V2.Obj(
            ("turn", SessionJsonNumber.Of(1)),
            ("step", SessionJsonNumber.Of(1)),
            ("chunk", toolDelta))), tool.Output);
        tool.Stage.TransformRun(V2.PackedRun(
            1,
            V2.Obj(
                ("type", new SessionJsonString("tool-call-chunks")),
                ("time0", SessionJsonNumber.Of(2)),
                ("index", SessionJsonNumber.Of(0)),
                ("id", new SessionJsonString("call")),
                ("name", new SessionJsonString("read")),
                ("dt", V2.Arr(SessionJsonNumber.Of(1))),
                ("args", V2.Arr(new SessionJsonString("}"), new SessionJsonString("!")))),
            3,
            eventCount: 2), tool.Output);
        tool.Stage.Finish(tool.Output);
        var toolStream = Assert.IsType<SessionJsonObject>(Assert.Single(tool.Output.Values).Data).Get("stream");
        Assert.Equal(
            Json(V2.Arr(V2.Obj(
                ("type", new SessionJsonString("tool-call-chunks")),
                ("time0", SessionJsonNumber.Of(1)),
                ("index", SessionJsonNumber.Of(0)),
                ("dt", V2.Arr(SessionJsonNumber.Of(1), SessionJsonNumber.Of(1))),
                ("id", new SessionJsonString("call")),
                ("name", new SessionJsonString("read")),
                ("args", V2.Arr(new SessionJsonString("{"), new SessionJsonString("}"), new SessionJsonString("!")))))),
            Json(toolStream!));
    }

    [Fact]
    public void KeepsIncompatiblePackedRecordsAndAttemptGroupsSeparate()
    {
        var mismatched = new (long Index, string Id, string Name, long Time0)[]
        {
            (1, "call", "read", 2),
            (0, "other", "read", 2),
            (0, "call", "write", 2),
            (0, "call", "read", 9_007_199_254_740_991),
        };

        for (var position = 0; position < mismatched.Length; position++)
        {
            var (nextIndex, nextId, nextName, nextTime0) = mismatched[position];
            var last = position == mismatched.Length - 1;
            var current = V2.Harness();
            current.Stage.TransformRun(V2.PackedRun(
                0,
                V2.Obj(
                    ("type", new SessionJsonString("tool-call-chunks")),
                    ("time0", SessionJsonNumber.Of(last ? -9_007_199_254_740_991 : 1)),
                    ("index", SessionJsonNumber.Of(0)),
                    ("id", new SessionJsonString("call")),
                    ("name", new SessionJsonString("read")),
                    ("dt", V2.Arr()),
                    ("args", V2.Arr(new SessionJsonString("a")))),
                last ? -9_007_199_254_740_991 : 1), current.Output);
            current.Stage.TransformRun(V2.PackedRun(
                1,
                V2.Obj(
                    ("type", new SessionJsonString("tool-call-chunks")),
                    ("time0", SessionJsonNumber.Of(nextTime0)),
                    ("index", SessionJsonNumber.Of(nextIndex)),
                    ("id", new SessionJsonString(nextId)),
                    ("name", new SessionJsonString(nextName)),
                    ("dt", V2.Arr()),
                    ("args", V2.Arr(new SessionJsonString("b")))),
                nextTime0), current.Output);
            current.Stage.Finish(current.Output);

            var stream = Assert.IsType<SessionJsonArray>(Assert.IsType<SessionJsonObject>(Assert.Single(current.Output.Values).Data).Get("stream"));
            Assert.Equal(2, stream.Items.Count);
        }

        var groups = V2.Harness();
        groups.Stage.TransformRun(V2.PackedRun(
            0,
            V2.Obj(
                ("type", new SessionJsonString("text-chunks")),
                ("time0", SessionJsonNumber.Of(1)),
                ("index", SessionJsonNumber.Of(0)),
                ("dt", V2.Arr()),
                ("texts", V2.Arr(new SessionJsonString("a")))),
            1), groups.Output);
        groups.Stage.TransformRun(V2.PackedRun(
            1,
            V2.Obj(
                ("type", new SessionJsonString("text-chunks")),
                ("time0", SessionJsonNumber.Of(2)),
                ("index", SessionJsonNumber.Of(0)),
                ("dt", V2.Arr()),
                ("texts", V2.Arr(new SessionJsonString("b")))),
            2,
            step: 2), groups.Output);
        groups.Stage.Finish(groups.Output);
        Assert.Equal(2, groups.Output.Values.Count);
    }

    [Fact]
    public void CopiesIncompatibleAccumulatorRecordsBehindAnOwnedPackedPrefix()
    {
        var text = V2.Harness();
        text.Stage.TransformRun(V2.PackedRun(
            0,
            V2.Obj(
                ("type", new SessionJsonString("text-chunks")),
                ("time0", SessionJsonNumber.Of(1)),
                ("index", SessionJsonNumber.Of(0)),
                ("dt", V2.Arr()),
                ("texts", V2.Arr(new SessionJsonString("packed")))),
            1), text.Output);
        text.Stage.TransformEvent(TextDelta(1, 2, 1, "a"), text.Output);
        text.Stage.TransformEvent(TextDelta(2, 3, 1, "b"), text.Output);
        text.Stage.TransformRun(V2.PackedRun(
            3,
            V2.Obj(
                ("type", new SessionJsonString("reasoning-chunks")),
                ("time0", SessionJsonNumber.Of(4)),
                ("index", SessionJsonNumber.Of(0)),
                ("dt", V2.Arr()),
                ("texts", V2.Arr(new SessionJsonString("flush")))),
            4), text.Output);
        text.Stage.Finish(text.Output);
        var textStream = Assert.IsType<SessionJsonArray>(Assert.IsType<SessionJsonObject>(Assert.Single(text.Output.Values).Data).Get("stream"));
        Assert.Equal(3, textStream.Items.Count);

        var tool = V2.Harness();
        tool.Stage.TransformRun(V2.PackedRun(
            0,
            V2.Obj(
                ("type", new SessionJsonString("tool-call-chunks")),
                ("time0", SessionJsonNumber.Of(1)),
                ("index", SessionJsonNumber.Of(0)),
                ("id", new SessionJsonString("call")),
                ("dt", V2.Arr()),
                ("args", V2.Arr(new SessionJsonString("a")))),
            1), tool.Output);
        tool.Stage.TransformEvent(V2.Event("assistant/chunk", 1, 2, V2.Obj(
            ("turn", SessionJsonNumber.Of(1)),
            ("step", SessionJsonNumber.Of(1)),
            ("chunk", V2.Obj(
                ("type", new SessionJsonString("tool-call-delta")),
                ("index", SessionJsonNumber.Of(0)),
                ("id", new SessionJsonString("other")),
                ("argumentsDelta", new SessionJsonString("b")))))), tool.Output);
        tool.Stage.TransformRun(V2.PackedRun(
            2,
            V2.Obj(
                ("type", new SessionJsonString("text-chunks")),
                ("time0", SessionJsonNumber.Of(3)),
                ("index", SessionJsonNumber.Of(0)),
                ("dt", V2.Arr()),
                ("texts", V2.Arr(new SessionJsonString("flush")))),
            3), tool.Output);
        tool.Stage.Finish(tool.Output);
        var toolStream = Assert.IsType<SessionJsonArray>(Assert.IsType<SessionJsonObject>(Assert.Single(tool.Output.Values).Data).Get("stream"));
        Assert.Equal(3, toolStream.Items.Count);
    }

    [Fact]
    public void SeparatesATerminalPackedSuccessorAndAMessageFromAnotherAttempt()
    {
        var terminal = V2.Harness();
        terminal.Stage.TransformEvent(V2.Event("assistant/chunk", 0, 1, V2.Obj(
            ("turn", SessionJsonNumber.Of(1)),
            ("step", SessionJsonNumber.Of(1)),
            ("chunk", V2.Obj(
                ("type", new SessionJsonString("finish")),
                ("reason", V2.Obj(("kind", new SessionJsonString("stop")))))))), terminal.Output);
        terminal.Stage.TransformRun(V2.PackedRun(
            1,
            V2.Obj(
                ("type", new SessionJsonString("text-chunks")),
                ("time0", SessionJsonNumber.Of(2)),
                ("index", SessionJsonNumber.Of(0)),
                ("dt", V2.Arr()),
                ("texts", V2.Arr(new SessionJsonString("next")))),
            2), terminal.Output);
        terminal.Stage.Finish(terminal.Output);
        Assert.Equal(2, terminal.Output.Values.Count);

        var messageMismatch = V2.Harness();
        messageMismatch.Stage.TransformEvent(TextDelta(0, 1, 0, "partial"), messageMismatch.Output);
        messageMismatch.Stage.TransformEvent(
            V2.Event("assistant/message", 1, 2, V2.Obj(
                ("turn", SessionJsonNumber.Of(2)),
                ("step", SessionJsonNumber.Of(1)),
                ("message", V2.Message())),
            ("surfaceOp", new SessionJsonString("append"))),
            messageMismatch.Output);
        Assert.Equal(2, messageMismatch.Output.Values.Count);
    }

    [Fact]
    public void SettlesIncrementalAttemptsAndRejectsAmbiguousStreamedInput()
    {
        var header = V2.V1Header("streaming");
        SessionFormatEvent Chunk(long seq, string? value, long turn = 1) =>
            V2.Event("assistant/chunk", seq, seq + 1, V2.Obj(
                ("turn", SessionJsonNumber.Of(turn)),
                ("step", SessionJsonNumber.Of(1)),
                ("chunk", value is null
                    ? V2.Obj(
                        ("type", new SessionJsonString("finish")),
                        ("reason", V2.Obj(("kind", new SessionJsonString("stop")))))
                    : V2.Obj(
                        ("type", new SessionJsonString("text-delta")),
                        ("index", SessionJsonNumber.Of(0)),
                        ("text", new SessionJsonString(value))))));
        SessionFormatEvent Assistant(long seq, long turn, long[]? sourceEventSeqs = null) =>
            sourceEventSeqs is null
                ? V2.Event("assistant/message", seq, seq + 1, V2.Obj(
                    ("turn", SessionJsonNumber.Of(turn)),
                    ("step", SessionJsonNumber.Of(1)),
                    ("message", V2.Message())), ("surfaceOp", new SessionJsonString("append")))
                : V2.Event("assistant/message", seq, seq + 1, V2.Obj(
                    ("turn", SessionJsonNumber.Of(turn)),
                    ("step", SessionJsonNumber.Of(1)),
                    ("message", V2.Message())),
                    ("sourceEventSeqs", V2.Arr([.. sourceEventSeqs.Select(SessionJsonNumber.Of)])),
                    ("surfaceOp", new SessionJsonString("append")));

        var restarted = V2.Migrate(V2.Artifact(
        [
            V2.Event("turn/start", 0, 1, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 2, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            Chunk(2, "first"),
            Chunk(3, null),
            Chunk(4, "second"),
            V2.Event("step/end", 5, 6, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("turn/end", 6, 7, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
        ], header));
        Assert.Equal(2, restarted.Events.Count(candidate => candidate.Type == "assistant/attempt"));

        Assert.Contains("does not cite", Assert.ThrowsAny<SessionFormatException>(() => V2.Migrate(
            V2.Artifact([Chunk(0, "partial"), Assistant(1, 1)], header))).Message);
        Assert.Contains("complete ordered attempt", Assert.ThrowsAny<SessionFormatException>(() => V2.Migrate(
            V2.Artifact([Chunk(0, "partial"), Assistant(1, 1, [1])], header))).Message);
        Assert.Contains("unknown event type", Assert.ThrowsAny<SessionFormatException>(() => V2.Migrate(
            V2.Artifact([V2.Event("external/unknown", 0, 1, SessionJsonNull.Instance)], header))).Message);

        var seededHeader = V2.V1Header("streaming", isSeeded: true, parent: true);
        var emptySeed = V2.Migrate(V2.Artifact([], seededHeader));
        Assert.Equal(
            Json(V2.Event("session/end-seed", 0, 1, V2.Obj(("inherited", SessionJsonBoolean.True)))),
            Json(Assert.Single(emptySeed.Events)));

        var retainedSeed = V2.Migrate(V2.Artifact(
            [V2.Event("turn/start", 0, 2, V2.Obj(("turn", SessionJsonNumber.Of(1))))], seededHeader));
        Assert.Equal(
            Json(V2.Event("session/end-seed", 0, 2, V2.Obj(("inherited", SessionJsonBoolean.True)))),
            Json(retainedSeed.Events[0]));

        Assert.Contains("splits one Assistant attempt", Assert.ThrowsAny<SessionFormatException>(() => V2.Migrate(
            V2.Artifact([Chunk(0, "partial"), Assistant(1, 1, [0])], seededHeader, 1))).Message);
    }

    [Fact]
    public void SplitsALegacyGoalMutationFromItsPreservedModelVisibleMessage()
    {
        var change = V2.Obj(
            ("kind", new SessionJsonString("goal/change")),
            ("version", SessionJsonNumber.Of(1)),
            ("operation", new SessionJsonString("create")),
            ("goal", V2.Obj(
                ("id", new SessionJsonString("goal-1")),
                ("revision", SessionJsonNumber.Of(1)),
                ("objective", new SessionJsonString("finish")),
                ("phase", new SessionJsonString("active")),
                ("maxGoalRounds", SessionJsonNumber.Of(2)))),
            ("roundsStarted", SessionJsonNumber.Of(0)),
            ("createdAt", SessionJsonNumber.Of(1)),
            ("updatedAt", SessionJsonNumber.Of(1)));

        // 上游用 `JSON.stringify(payload)` 造这条消息的正文，键序就是下面这个顺序。
        const string Framed =
            "<goal_state>{\"goal\":{\"id\":\"goal-1\",\"revision\":1,\"objective\":\"finish\","
            + "\"phase\":\"active\",\"maxGoalRounds\":2},\"roundsStarted\":0,\"createdAt\":1,\"updatedAt\":1}</goal_state>";

        var source = V2.Artifact(
        [
            V2.Event("user/message", 0, 1, V2.Obj(
                ("id", new SessionJsonString("goal-message")),
                ("role", new SessionJsonString("user")),
                ("content", V2.Arr(V2.Obj(
                    ("type", new SessionJsonString("text")),
                    ("text", new SessionJsonString(Framed))))),
                ("source", V2.Obj(
                    ("kind", new SessionJsonString("goal")),
                    ("goalId", new SessionJsonString("goal-1")),
                    ("revision", SessionJsonNumber.Of(1)),
                    ("round", SessionJsonNumber.Of(0)),
                    ("change", change)))),
                ("surfaceOp", new SessionJsonString("append"))),
        ], V2.V1Header("legacy-goal"));

        var migrated = V2.Migrate(source);
        Assert.Equal("goal/change", migrated.Events[0].Type);
        Assert.Equal(0, migrated.Events[0].Seq);
        Assert.True(migrated.Events[0].Data.DeepEquals(change));

        Assert.Equal("user/message", migrated.Events[1].Type);
        Assert.Equal(1, migrated.Events[1].Seq);
        var source2 = Assert.IsType<SessionJsonObject>(
            Assert.IsType<SessionJsonObject>(migrated.Events[1].Data).Get("source"));
        Assert.Equal("plugin", (source2.Get("kind") as SessionJsonString)?.Value);
        Assert.Equal("goal", (source2.Get("plugin") as SessionJsonString)?.Value);
    }

    [Fact]
    public void ClosesThePriorTurnForTheBoundedLegacyNextTurnResumePattern()
    {
        var source = V2.Artifact(
        [
            V2.Event("turn/start", 0, 1, V2.Obj(("turn", SessionJsonNumber.Of(1)))),
            V2.Event("step/start", 1, 2, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("step/end", 2, 3, V2.Obj(
                ("turn", SessionJsonNumber.Of(1)), ("step", SessionJsonNumber.Of(1)))),
            V2.Event("agent/inbox/spliced", 3, 4, V2.Obj(
                ("target", new SessionJsonString("next-turn")),
                ("start", SessionJsonNumber.Of(0)),
                ("inserted", V2.Arr(V2.UserMessage())))),
            V2.Event("turn/start", 4, 5, V2.Obj(("turn", SessionJsonNumber.Of(2)))),
            V2.Event("turn/end", 5, 6, V2.Obj(
                ("turn", SessionJsonNumber.Of(2)),
                ("reason", V2.Obj(("kind", new SessionJsonString("completed")))))),
        ], V2.V1Header("legacy-turn"));

        var migrated = V2.Migrate(source);
        Assert.Equal(
            ["turn/start", "step/start", "step/end", "agent/inbox/spliced", "turn/end", "turn/start", "turn/end"],
            migrated.Events.Select(candidate => candidate.Type));
        Assert.True(migrated.Events[4].Data.DeepEquals(V2.Obj(
            ("turn", SessionJsonNumber.Of(1)),
            ("reason", V2.Obj(("kind", new SessionJsonString("interrupted")))))));

        var invalid = V2.Artifact(
            [.. source.Events.Select(candidate => candidate.Seq == 3
                ? V2.Event("agent/inbox/spliced", 3, 4, V2.Obj(
                    ("target", new SessionJsonString("next-turn")),
                    ("start", SessionJsonNumber.Of(0)),
                    ("inserted", V2.Arr())))
                : candidate)],
            V2.V1Header("legacy-turn"));
        Assert.Contains("turn/start 2", Assert.ThrowsAny<SessionFormatException>(
            () => V2.Migrate(invalid)).Message);
    }

    private static SessionFormatEvent TextDelta(long seq, long time, long index, string text) =>
        V2.Event("assistant/chunk", seq, time, V2.Obj(
            ("turn", SessionJsonNumber.Of(1)),
            ("step", SessionJsonNumber.Of(1)),
            ("chunk", V2.Obj(
                ("type", new SessionJsonString("text-delta")),
                ("index", SessionJsonNumber.Of(index)),
                ("text", new SessionJsonString(text))))));

    private static SessionJsonObject PackedText(long time0, long[] gaps, string[] texts) =>
        V2.Obj(
            ("type", new SessionJsonString("text-chunks")),
            ("time0", SessionJsonNumber.Of(time0)),
            ("index", SessionJsonNumber.Of(0)),
            ("dt", V2.Arr([.. gaps.Select(SessionJsonNumber.Of)])),
            ("texts", V2.Arr([.. texts.Select(text => (SessionJsonValue)new SessionJsonString(text))])));

    private sealed class FakeRun(string runType, long firstSeq, params SessionFormatEvent[] events)
        : ISessionFormatEventRun
    {
        public string RunType => runType;

        public long FirstSeq => firstSeq;

        public long EventCount => events.Length;

        public IEnumerable<SessionFormatEvent> Expand() => events;
    }
}
