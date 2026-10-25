namespace Dsh.Session.Format.V2ToV3.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V2ToV3;

/// <summary>v3 的信封规范化、准入与物理层（上游 <c>canonical-envelopes.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一份守的是"两套合格标准方向相反"。</b> 迁入侧（v2）宁可拒绝也不猜；迁出侧（v3）
/// 要能当写出前的最后一关用。同一条事件在两边的诊断文案不同，所以这套用例里
/// 每个判据都分了 <c>migration</c> / <c>native V3</c> 两种口径。
/// </para>
/// <para>
/// <b>一批用例在本仓造不出来：</b> 上游信封是普通对象，"少一个成员"可以表示；
/// 本仓的 <see cref="SessionFormatEvent"/> 在构造时就把
/// <c>type</c>/<c>seq</c>/<c>time</c>/<c>data</c> 判过一遍（`C123`），所以
/// "缺成员"与"type 不是字符串"这两组只能靠物理行那条路（上游也是这么做的）。
/// </para>
/// </remarks>
public sealed class CanonicalEnvelopeTests
{
    private static SessionFormatHeader Header => V3.SourceHeader(id: "canonical-envelopes");

    private static SessionJsonValue Append => V3.Str("append");

    private static SessionFormatEvent Event(string type, long seq, SessionJsonValue? data) =>
        V3.Event(type, seq, seq + 1, data);

    private static SessionFormatEvent User(long seq) =>
        V3.Event(
            "user/message",
            seq,
            seq + 1,
            V3.Obj(
                ("id", V3.Str("user-" + seq)),
                ("role", V3.Str("user")),
                ("content", V3.Arr(V3.Text("hello"))),
                ("source", V3.Obj(("kind", V3.Str("user"))))),
            ("surfaceOp", Append));

    /// <summary>一条没有 <c>surfaceOp</c> 的用户消息（上游 <c>user(seq, {})</c>）。</summary>
    private static SessionFormatEvent BareUser(long seq) =>
        Event("user/message", seq, V3.Obj(
            ("id", V3.Str("user-" + seq)),
            ("role", V3.Str("user")),
            ("content", V3.Arr(V3.Text("hello"))),
            ("source", V3.Obj(("kind", V3.Str("user"))))));

    private static IReadOnlyList<SessionFormatEvent> Opening() =>
    [
        Event("turn/start", 0, V3.Obj(("turn", V3.Num(1)))),
        Event("step/start", 1, V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
    ];

    /// <summary>一条边，不跑最终校验（上游这半段的 <c>migrate</c>）。</summary>
    private static SessionFormatArtifact Migrate(
        IReadOnlyList<SessionFormatEvent> events,
        SessionFormatHeader? source = null,
        long? sourceCut = 0) =>
        V3.Migrate(events, source ?? Header, sourceCut);

    private static SessionFormatArtifact Restore(SessionFormatArtifact artifact, params string[] known) =>
        V3.Restore(artifact, known);

    private static SessionFormatArtifact Native(IReadOnlyList<SessionFormatEvent> events) =>
        V3.Artifact(events, Header.WithVersion(3));

    /// <summary>一段带一次工具调用的完整轮次。</summary>
    private static SessionFormatEvent[] ToolLog(bool isError, SessionJsonValue? error = null)
    {
        var resultData = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("turn", V3.Num(1)),
            new("step", V3.Num(1)),
            new("message", V3.Obj(
                ("id", V3.Str("tool")),
                ("role", V3.Str("user")),
                ("source", V3.Obj(("kind", V3.Str("tool")), ("callId", V3.Str("call")))),
                ("content", V3.Arr(V3.Obj(
                    ("type", V3.Str("tool-result")),
                    ("toolCallId", V3.Str("call")),
                    ("isError", V3.Bool(isError)),
                    ("content", V3.Arr(V3.Text("result")))))))),
        };
        if (error is not null)
        {
            resultData.Add(new("error", error));
        }

        return
        [
            Event("turn/start", 0, V3.Obj(("turn", V3.Num(1)))),
            Event("step/start", 1, V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
            V3.Event(
                "assistant/message",
                2,
                3,
                V3.Obj(
                    ("turn", V3.Num(1)),
                    ("step", V3.Num(1)),
                    ("stream", V3.Arr()),
                    ("message", V3.Obj(
                        ("id", V3.Str("assistant")),
                        ("role", V3.Str("assistant")),
                        ("source", V3.ModelSource()),
                        ("content", V3.Arr(V3.Obj(
                            ("type", V3.Str("tool-call")),
                            ("id", V3.Str("call")),
                            ("name", V3.Str("read")),
                            ("arguments", V3.Str("{}")))))))),
                ("surfaceOp", Append)),
            Event("tool/call", 3, V3.Obj(
                ("turn", V3.Num(1)),
                ("step", V3.Num(1)),
                ("callId", V3.Str("call")),
                ("name", V3.Str("read")),
                ("arguments", V3.Str("{}")))),
            V3.Event("tool/result", 4, 5, new SessionJsonObject(resultData), ("surfaceOp", Append), ("sourceEventSeqs", V3.Arr(V3.Num(3)))),
            Event("step/end", 5, V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
            Event("turn/end", 6, V3.Obj(("turn", V3.Num(1)), ("reason", V3.Obj(("kind", V3.Str("completed")))))),
        ];
    }

    [Fact]
    public void RenamesReplacementKeysAfterStructuralInsertionAndRemapsSourceEventReferences()
    {
        var first = User(2);
        var replacement = V3.Event(
            "user/message",
            3,
            4,
            V3.Obj(
                ("id", V3.Str("user-3")),
                ("role", V3.Str("user")),
                ("content", V3.Arr(V3.Text("hello"))),
                ("source", V3.Obj(("kind", V3.Str("user"))))),
            ("surfaceOp", V3.Replace(2, 2)),
            ("sourceEventSeqs", V3.Arr(V3.Num(2))));
        List<SessionFormatEvent> source = [.. Opening(), first, replacement];

        var target = Migrate(source);

        // 未移动的事件：**结构**相等而不是引用相等（上游 `toEqual`）。
        // `remapEvent` 是 `{...event, seq, data}`，它自己就返回新对象，所以哪怕一个键都没改，
        // 也不能拿 `assert same` 去判"没动过"——这里只有 `data` 才是同一个实例。
        V3.AssertSame(
            [
                first.With("seq", V3.Num(3)),
                replacement.With("seq", V3.Num(4))
                    .With("surfaceOp", V3.ReplaceV3(3, 3))
                    .With("sourceEventSeqs", V3.Arr(V3.Num(3))),
            ],
            [.. target.Events.Skip(3)]);
        V3.AssertSame([source[0]], [target.Events[0]]);
        // 搬过的事件不是同一个对象，但它的载荷是同一个实例（上游 `not.toBe` + `data).toBe`）。
        Assert.NotSame(replacement, target.Events[4]);
        Assert.Same(replacement.Data, target.Events[4].Data);
        Assert.Same(target, Restore(target));
    }

    [Fact]
    public void RemapsTheSeedCutAndRetainsOtherSessionCapturedReferences()
    {
        var reference = V3.Obj(
            ("sessionId", V3.Str("source")),
            ("label", V3.Str("source")),
            ("capturedFormatVersion", V3.Num(2)),
            ("capturedThroughSeq", V3.Num(9)),
            ("compacted", V3.Bool(false)),
            ("originalMessages", V3.Num(1)),
            ("retainedMessages", V3.Num(1)),
            ("omittedMessages", V3.Num(0)),
            ("omittedBytes", V3.Num(0)),
            ("truncated", V3.Bool(false)),
            ("inputIndex", V3.Num(0)));
        var captured = V3.Event(
            "user/message",
            2,
            3,
            V3.Obj(
                ("id", V3.Str("user-2")),
                ("role", V3.Str("user")),
                ("content", V3.Arr(V3.Text("hello"))),
                ("source", V3.Obj(
                    ("kind", V3.Str("session-reference")),
                    ("form", V3.Str("recall")),
                    ("version", V3.Num(1)),
                    ("references", V3.Arr(reference))))),
            ("surfaceOp", Append));
        List<SessionFormatEvent> source =
        [
            .. Opening(),
            captured,
            Event("session/end-seed", 3, V3.Obj(("inherited", V3.Bool(true)))),
            User(4),
        ];

        var target = Migrate(source, V3.SourceHeader(id: "canonical-envelopes", isSeeded: true, parent: true), 3);

        Assert.Equal(4L, target.InheritedEventCount);
        V3.AssertSame([source[0]], [target.Events[0]]);
        Assert.Same(source[2].Data, target.Events[3].Data);
        V3.AssertSame([source[3].With("seq", V3.Num(4))], [target.Events[4]]);
        V3.AssertSame([source[4].With("seq", V3.Num(5))], [target.Events[5]]);
        // 别的会话的抓取坐标不重映射：那是别人的坐标系。
        Assert.Equal(
            V3.Arr(reference),
            ((SessionJsonObject)((SessionJsonObject)target.Events[3].Data).Get("source")!).Get("references"));
        Assert.Same(target, Restore(target));
    }

    public static IEnumerable<object?[]> EmptyRequestOptionals =>
    [
        [V3.Obj(("system", V3.Str(string.Empty))), "header.system"],
        [V3.Obj(("tools", V3.Arr()), ("adapterDefaults", V3.Obj())), "empty optional header fields"],
        [V3.Obj(("system", V3.Str(string.Empty)), ("tools", V3.Arr()), ("adapterDefaults", V3.Obj())), "header.system"],
    ];

    [Theory]
    [MemberData(nameof(EmptyRequestOptionals))]
    public void OmitsEmptyRequestHeaderOptionalsAfterExtractingSystem(SessionJsonObject empty, string diagnostic)
    {
        var config = V3.Config();
        var header = new List<KeyValuePair<string, SessionJsonValue>> { new("config", config) };
        foreach (var (key, value) in empty.Entries)
        {
            header.Add(new(key, value));
        }

        var request = Event("request/header", 2, V3.Obj(("reason", V3.Str("initial")), ("header", new SessionJsonObject(header))));
        List<SessionFormatEvent> source = [.. Opening(), request];

        var target = Migrate(source);

        Assert.Equal(
            V3.Obj(("reason", V3.Str("initial")), ("header", V3.Obj(("config", config)))),
            target.Events[3].Data);
        Assert.Same(config, ((SessionJsonObject)((SessionJsonObject)target.Events[3].Data).Get("header")!).Get("config"));
        Assert.Same(target, Restore(target));

        // 同样的输入按 v3 原生读 → 拒绝（v3 用"缺席"表示"没有"）。
        var failure = Assert.ThrowsAny<SessionFormatException>(() => Restore(Native(source)));
        Assert.Contains(diagnostic, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RetainsNonemptyToolsAndDefaultsWhileExtractingEveryNonemptySystemPrompt()
    {
        var tools = V3.Arr(V3.Obj(("name", V3.Str("read")), ("description", V3.Str("read")), ("parameters", V3.Obj())));
        var adapterDefaults = V3.Obj(("maxTokens", V3.Bool(true)));
        foreach (var system in (string?[])[null, " "])
        {
            var header = V3.Obj(
                ("config", V3.Config().With("maxTokens", V3.Num(20))),
                ("tools", tools),
                ("adapterDefaults", adapterDefaults));
            if (system is not null)
            {
                header = header.With("system", V3.Str(system));
            }

            var request = Event("request/header", 2, V3.Obj(("reason", V3.Str("initial")), ("header", header)));
            var target = Migrate([.. Opening(), request]);
            var targetHeader = (SessionJsonObject)((SessionJsonObject)target.Events[^1].Data).Get("header")!;

            Assert.Same(tools, targetHeader.Get("tools"));
            Assert.Same(adapterDefaults, targetHeader.Get("adapterDefaults"));
            Assert.Equal(
                system is null ? 1 : 2,
                target.Events.Count(@event => @event.Type == "system/message"));
            Assert.Same(target, Restore(target));
        }
    }

    public static IEnumerable<object?[]> MalformedReplacements =>
    [
        [SessionJsonNull.Instance],
        [V3.Arr()],
        [V3.Bool(true)],
        [V3.Obj(("op", V3.Str("replace")), ("start", V3.Num(0)))],
        [V3.Obj(("op", V3.Str("append")), ("start", V3.Num(0)), ("end", V3.Num(0)))],
        [V3.Obj(("op", V3.Str("replace")), ("start", V3.Num(0)), ("end", V3.Num(0)), ("extra", V3.Bool(true)))],
        [V3.Obj(("op", V3.Str("replace")), ("startSeq", V3.Num(0)), ("endSeq", V3.Num(0)))],
        [V3.Obj(("op", V3.Str("replace")), ("start", V3.Num(0)), ("endSeq", V3.Num(0)))],
        [V3.Obj(("op", V3.Str("replace")), ("start", V3.Num(0)), ("end", V3.Num(0)), ("startSeq", V3.Num(0)), ("endSeq", V3.Num(0)))],
        [V3.Obj(("op", V3.Str("replace")), ("start", V3.Num(-1)), ("end", V3.Num(0)))],
        [V3.Obj(("op", V3.Str("replace")), ("start", V3.Num(0)), ("end", V3.Num(0.5)))],
        [V3.Obj(("op", V3.Str("replace")), ("start", V3.Num(2)), ("end", V3.Num(3)))],
    ];

    [Theory]
    [MemberData(nameof(MalformedReplacements))]
    public void RefusesMalformedV2ReplacementRatherThanRepairingIt(SessionJsonValue surfaceOp)
    {
        var replacement = V3.Event(
            "user/message",
            3,
            4,
            V3.Obj(
                ("id", V3.Str("user-3")),
                ("role", V3.Str("user")),
                ("content", V3.Arr(V3.Text("hello"))),
                ("source", V3.Obj(("kind", V3.Str("user"))))),
            ("surfaceOp", surfaceOp),
            ("sourceEventSeqs", V3.Arr(V3.Num(2))));
        var failure = Assert.ThrowsAny<SessionFormatException>(
            () => Migrate([.. Opening(), User(2), replacement]));
        Assert.True(
            failure.Message.Contains("surface", StringComparison.Ordinal)
            || failure.Message.Contains("replace", StringComparison.Ordinal)
            || failure.Message.Contains("replacement", StringComparison.Ordinal),
            failure.Message);
    }

    public static IEnumerable<object?[]> MalformedReleasedMarkers =>
    [
        [V3.Obj(("op", V3.Str("replace")), ("start", V3.Num(0)), ("end", V3.Num(0)), ("extra", V3.Bool(true)))],
        [V3.Obj(("op", V3.Str("append")), ("start", V3.Num(0)), ("end", V3.Num(0)))],
        [V3.Obj(("op", V3.Str("replace")), ("startSeq", V3.Num(0)), ("end", V3.Num(0)))],
        [V3.Obj(("op", V3.Str("replace")), ("start", V3.Num(0)), ("endSeq", V3.Num(0)))],
    ];

    [Theory]
    [MemberData(nameof(MalformedReleasedMarkers))]
    public void RefusesMalformedReleasedMarkersAtTransformedEventAdmission(SessionJsonObject surfaceOp)
    {
        var source = V3.Event("user/message", 1, 2, V3.UserMessage(), ("surfaceOp", surfaceOp), ("sourceEventSeqs", V3.Arr(V3.Num(0))));
        var failure = Assert.Throws<SessionFormatException>(() => V3Payload.CanonicalizeTransformedEvent(source));
        Assert.Equal("format v2 user/message at seq 1 requires exact replace fields op/start/end", failure.Message);
    }

    public static IEnumerable<object?[]> NonCanonicalReplacements =>
    [
        [V3.Obj(("op", V3.Str("replace")), ("start", V3.Num(0)), ("end", V3.Num(0)))],
        [V3.Obj(("op", V3.Str("replace")), ("start", V3.Num(0)), ("endSeq", V3.Num(0)))],
        [V3.Obj(("op", V3.Str("replace")), ("start", V3.Num(0)), ("end", V3.Num(0)), ("startSeq", V3.Num(0)), ("endSeq", V3.Num(0)))],
        [V3.Obj()],
        [V3.Obj(("op", V3.Str("replace")), ("startSeq", V3.Num(0)))],
        [V3.Obj(("op", V3.Str("replace")), ("startSeq", V3.Num(0)), ("endSeq", V3.Num(0)), ("extra", V3.Bool(true)))],
    ];

    [Theory]
    [MemberData(nameof(NonCanonicalReplacements))]
    public void RequiresCanonicalReplacementFieldsOnNativeV3(SessionJsonObject surfaceOp)
    {
        var replacement = V3.Event(
            "user/message",
            1,
            2,
            V3.Obj(
                ("id", V3.Str("user-1")),
                ("role", V3.Str("user")),
                ("content", V3.Arr(V3.Text("hello"))),
                ("source", V3.Obj(("kind", V3.Str("user"))))),
            ("surfaceOp", surfaceOp),
            ("sourceEventSeqs", V3.Arr(V3.Num(0))));
        var failure = Assert.ThrowsAny<SessionFormatException>(
            () => Restore(Native([User(0), replacement])));
        Assert.Contains("exact replace fields", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("user/message")]
    [InlineData("assistant/message")]
    [InlineData("tool/result")]
    public void RequiresASurfaceMarker(string type)
    {
        var bare = Event(type, 0, V3.Obj());

        var migration = Assert.ThrowsAny<SessionFormatException>(() => Migrate([bare]));
        Assert.Contains("requires surfaceOp", migration.Message, StringComparison.Ordinal);

        var native = Assert.ThrowsAny<SessionFormatException>(() => Restore(Native([bare])));
        Assert.Contains("requires a surfaceOp", native.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("feedback/record")]
    [InlineData("assistant/attempt")]
    public void ForbidsSurfaceMetadataOnLogOnlyEvents(string type)
    {
        foreach (var metadata in ((string Key, SessionJsonValue Value)[])[
            ("surfaceOp", Append),
            ("sourceEventSeqs", V3.Arr()),
        ])
        {
            var marked = V3.Event(type, 0, 1, V3.Obj(), metadata);
            var migration = Assert.ThrowsAny<SessionFormatException>(() => Migrate([marked]));
            Assert.Contains("unexpected field", migration.Message, StringComparison.Ordinal);
            var native = Assert.ThrowsAny<SessionFormatException>(() => Restore(Native([marked])));
            Assert.Contains("unexpected field", native.Message, StringComparison.Ordinal);
        }
    }

    public static IEnumerable<object?[]> AssistantSources =>
    [
        [V3.Arr()],
        [V3.Arr(V3.Num(0))],
        [SessionJsonNull.Instance],
        [V3.Bool(false)],
    ];

    [Theory]
    [MemberData(nameof(AssistantSources))]
    public void ForbidsAssistantSourceEventSeqs(SessionJsonValue sources)
    {
        var events = ToolLog(false);
        events[2] = events[2].With("sourceEventSeqs", sources);

        var migration = Assert.ThrowsAny<SessionFormatException>(() => Migrate(events));
        Assert.Contains("chunk references", migration.Message, StringComparison.Ordinal);

        var native = Assert.ThrowsAny<SessionFormatException>(() => Restore(Native(events)));
        Assert.Contains("cannot carry sourceEventSeqs", native.Message, StringComparison.Ordinal);
    }

    public static IEnumerable<object?[]> InvalidSourceReferences =>
    [
        [V3.Arr()],
        [V3.Num(0)],
        [SessionJsonNull.Instance],
        [V3.Arr(V3.Num(-1))],
        [V3.Arr(V3.Num(0.5))],
        [V3.Arr(SessionJsonNumber.Of(SessionFormatJson.MaxSafeInteger + 1.0))],
        [V3.Arr(V3.Num(3))],
        [V3.Arr(V3.Num(4))],
        [V3.Arr(V3.Num(0), V3.Num(0))],
    ];

    [Theory]
    [MemberData(nameof(InvalidSourceReferences))]
    public void RefusesInvalidSourceEventReferences(SessionJsonValue sources)
    {
        var marked = V3.Event(
            "user/message",
            3,
            4,
            V3.Obj(
                ("id", V3.Str("user-3")),
                ("role", V3.Str("user")),
                ("content", V3.Arr(V3.Text("hello"))),
                ("source", V3.Obj(("kind", V3.Str("user"))))),
            ("surfaceOp", Append),
            ("sourceEventSeqs", sources));
        List<SessionFormatEvent> source = [.. Opening(), User(2), marked];

        var migration = Assert.ThrowsAny<SessionFormatException>(() => Migrate(source));
        Assert.Contains("sourceEventSeqs", migration.Message, StringComparison.Ordinal);

        var native = Assert.ThrowsAny<SessionFormatException>(() => Restore(Native(source)));
        Assert.Contains("sourceEventSeqs", native.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectsInvalidIgnorableMarkers(bool asNull)
    {
        var marked = V3.Event(
            "user/message",
            0,
            1,
            V3.UserMessage(),
            ("ignorable", asNull ? SessionJsonNull.Instance : V3.Bool(false)));

        var migration = Assert.ThrowsAny<SessionFormatException>(() => Migrate([marked]));
        Assert.Contains("ignorable must be true", migration.Message, StringComparison.Ordinal);

        var native = Assert.ThrowsAny<SessionFormatException>(() => Restore(Native([marked])));
        Assert.Contains("ignorable must be true", native.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsASuccessfulToolResultCarryingErrorMetadata()
    {
        var events = ToolLog(false, V3.Obj(("name", V3.Str("ReadError")), ("code", V3.Str("READ_FAILED"))));

        var migration = Assert.ThrowsAny<SessionFormatException>(() => Migrate(events));
        Assert.Contains("error metadata for a non-error tool result", migration.Message, StringComparison.Ordinal);

        var native = Assert.ThrowsAny<SessionFormatException>(() => Restore(Native(events)));
        Assert.Contains("error metadata for a non-error tool result", native.Message, StringComparison.Ordinal);
    }

    public static IEnumerable<object?[]> ToolErrorMetadata =>
    [
        [null],
        [V3.Obj(("name", V3.Str("ReadError")), ("code", V3.Str("READ_FAILED")))],
    ];

    [Theory]
    [MemberData(nameof(ToolErrorMetadata))]
    public void PreservesFailedToolResultsWithoutInventingOrDeletingErrorMetadata(SessionJsonValue? error)
    {
        var events = ToolLog(true, error);
        var target = Migrate(events);
        var result = target.Events.First(@event => @event.Type == "tool/result");
        Assert.Same(events[4].Data, result.Data);
        Assert.Equal(5L, result.Seq);
        Assert.Equal(V3.Arr(V3.Num(4)), result.Get("sourceEventSeqs"));
        Assert.Same(error, ((SessionJsonObject)result.Data).Get("error"));
        Assert.Same(target, Restore(target));

        var native = Restore(Native(events));
        var kept = native.Events.First(@event => @event.Type == "tool/result");
        Assert.Equal(4L, kept.Seq);
        Assert.Equal(V3.Arr(V3.Num(3)), kept.Get("sourceEventSeqs"));
    }

    [Theory]
    [InlineData("external/future")]
    [InlineData("tool/code-dispatch-start")]
    [InlineData("tool/code-dispatch")]
    public void PreservesArbitraryDataAndSurfaceMetadataOnIgnorableOpaqueEvents(string type)
    {
        foreach (var data in (SessionJsonValue[])[
            SessionJsonNull.Instance,
            V3.Bool(false),
            V3.Arr(V3.Str("opaque")),
            V3.Obj(("nested", V3.Obj(("sourceEventSeqs", V3.Arr(V3.Num(900))), ("surfaceOp", V3.Null)))),
        ])
        {
            foreach (var metadata in ((string Key, SessionJsonValue Value)[])[
                ("sourceEventSeqs", SessionJsonNull.Instance),
                ("sourceEventSeqs", V3.Arr(V3.Num(900), V3.Num(900))),
            ])
            {
                var source = V3.Event(type, 0, 1, data, metadata, ("ignorable", V3.Bool(true)), ("surfaceOp", V3.Bool(false)));
                var value = Native([source]);
                Assert.Same(value, Restore(value));

                var failure = Assert.ThrowsAny<SessionFormatException>(() => Migrate([source]));
                Assert.True(
                    type == "external/future"
                        ? failure.Message.Contains("cannot safely transform unclassified event", StringComparison.Ordinal)
                        : failure.Message.Contains("unexpected field sourceEventSeqs", StringComparison.Ordinal),
                    failure.Message);
            }
        }
    }

    [Theory]
    [InlineData("external/future")]
    [InlineData("tool/code-dispatch-start")]
    [InlineData("tool/code-dispatch")]
    public void RoundTripsIgnorableOpaqueEventsWithPhysicalSourceEventRanges(string type)
    {
        foreach (var data in (SessionJsonValue[])[
            SessionJsonNull.Instance,
            V3.Bool(false),
            V3.Arr(V3.Str("opaque")),
            V3.Obj(("nested", V3.Obj(("sourceEventSeqs", V3.Null)))),
        ])
        {
            var source = V3.Event(
                type,
                1,
                2,
                data,
                ("ignorable", V3.Bool(true)),
                ("sourceEventSeqs", V3.Arr(V3.Num(0))),
                ("surfaceOp", V3.Obj(("future", V3.Arr(V3.Str("opaque"))))));
            var codec = ReleasedV3SessionFormatCodec.Instance;
            var row = codec.EncodeEvent(source);
            var decoder = codec.CreateDecoder(V3.PhysicalV3Header(), SessionFormatRecovery.Strict);
            var output = new SessionFormatEventCollector();
            var first = Event("feedback/record", 0, V3.Obj(("text", V3.Str("prior"))));
            decoder.DecodeRow(first, output);
            decoder.DecodeRow(row, output);
            Assert.Equal(0L, decoder.Finish(output));
            V3.AssertSame([first, source], output.Values);
        }
    }

    [Theory]
    [InlineData("system/message")]
    [InlineData("user/message")]
    [InlineData("assistant/message")]
    [InlineData("tool/result")]
    public void RequiresExactReplacementEnvelopeFields(string type)
    {
        var data = type == "system/message"
            ? V3.Obj(
                ("turn", V3.Num(1)),
                ("step", V3.Num(1)),
                ("message", V3.Obj(
                    ("id", V3.Str("system")),
                    ("role", V3.Str("system")),
                    ("content", V3.Arr()),
                    ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("context")))))))
            : V3.Obj();
        foreach (var surfaceOp in (SessionJsonValue[])[
            V3.Obj(("op", V3.Str("replace")), ("start", V3.Num(0)), ("end", V3.Num(0))),
            V3.Obj(("op", V3.Str("replace")), ("startSeq", V3.Num(0)), ("endSeq", V3.Num(0)), ("extra", V3.Bool(true))),
        ])
        {
            var bad = V3.Event(type, 1, 2, data, ("surfaceOp", surfaceOp));
            var failure = Assert.ThrowsAny<SessionFormatException>(
                () => ReleasedV3SessionFormatCodec.Instance.EncodeEvent(bad));
            Assert.Contains("exact replace fields", failure.Message, StringComparison.Ordinal);
        }
    }

    public static IEnumerable<object?[]> NativeHeaderSystems =>
    [
        [V3.Str(string.Empty)],
        [V3.Str("prompt")],
        [SessionJsonNull.Instance],
        [V3.Bool(false)],
        [V3.Arr()],
        [V3.Obj()],
    ];

    [Theory]
    [MemberData(nameof(NativeHeaderSystems))]
    public void HardRefusesNativeHeaderSystemAfterCorruption(SessionJsonValue system)
    {
        var data = V3.Obj(("reason", V3.Str("initial")), ("header", V3.Obj(("config", V3.Config()), ("system", system))));
        var row = Event("request/header", 2, data);

        foreach (var recovery in (SessionFormatRecovery[])[SessionFormatRecovery.Strict, SessionFormatRecovery.Recoverable])
        {
            var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(V3.PhysicalV3Header(), recovery);
            var output = new SessionFormatEventCollector();
            if (recovery == SessionFormatRecovery.Recoverable)
            {
                // 先喂一条"根本不是事件"的行：可恢复模式会把它记成第一条问题、
                // 之后的行一律跳过。但**准入**在这一层之前跑，所以下面那条照样当场点名。
                decoder.DecodeRow(SessionJsonNull.Instance, output);
            }

            var failure = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => decoder.DecodeRow(row, output));
            Assert.Contains("header.system", failure.Message, StringComparison.Ordinal);
        }

        var encoded = Assert.Throws<SessionFormatUnsupportedMigrationException>(
            () => ReleasedV3SessionFormatCodec.Instance.EncodeEvent(row));
        Assert.Contains("header.system", encoded.Message, StringComparison.Ordinal);
    }

    /// <summary>上游 <c>{ type: 'session', ...header, version: 3 }</c>——注意 id 跟着这一份的 <see cref="Header"/> 走。</summary>
    private static SessionJsonObject PhysicalHeader() => V3.PhysicalV3Header(id: "canonical-envelopes");

    private static IReadOnlyList<SessionFormatEvent> OpeningRow() =>
    [
        Event("turn/start", 0, V3.Obj(("turn", V3.Num(1)))),
    ];

    /// <summary>物理层的一批非法行（上游 <c>invalidRows</c>）。</summary>
    public static IEnumerable<object?[]> InvalidRows =>
    [
        [BareUser(1), "requires a surfaceOp"],
        [V3.Event("user/message", 1, 2, V3.UserMessage("user-1"), ("surfaceOp", V3.Replace(0, 0))), "exact replace fields"],
        [V3.Event("user/message", 1, 2, V3.UserMessage("user-1"), ("surfaceOp", V3.ReplaceV3(1, 0)), ("sourceEventSeqs", V3.Arr(V3.Num(0)))), "replacement endpoints must reference earlier events"],
        [V3.Event("user/message", 1, 2, V3.UserMessage("user-1"), ("surfaceOp", V3.ReplaceV3(2, 0)), ("sourceEventSeqs", V3.Arr(V3.Num(0)))), "replacement endpoints must reference earlier events"],
        [V3.Event("user/message", 1, 2, V3.UserMessage("user-1"), ("surfaceOp", V3.ReplaceV3(0, 1)), ("sourceEventSeqs", V3.Arr(V3.Num(0)))), "replacement endpoints must reference earlier events"],
        [V3.Event("user/message", 1, 2, V3.UserMessage("user-1"), ("surfaceOp", V3.ReplaceV3(0, 2)), ("sourceEventSeqs", V3.Arr(V3.Num(0)))), "replacement endpoints must reference earlier events"],
        [Event("request/header", 1, V3.Obj(("reason", V3.Str("initial")), ("header", V3.Obj(("config", V3.Config()), ("tools", V3.Arr()))))), "empty optional header fields"],
        [ToolLog(false, V3.Obj(("code", V3.Str("FAILED"))))[4].With("seq", V3.Num(1)).With("sourceEventSeqs", V3.Arr(V3.Num(0))), "non-error tool result"],
    ];

    [Theory]
    [MemberData(nameof(InvalidRows))]
    public void RejectsInvalidRowsThroughStrictDecodingAndEncoding(SessionFormatEvent invalid, string diagnostic)
    {
        var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(PhysicalHeader(), SessionFormatRecovery.Strict);
        var output = new SessionFormatEventCollector();
        decoder.DecodeRow(OpeningRow()[0], output);
        var decoded = Assert.ThrowsAny<SessionFormatException>(() => decoder.DecodeRow(invalid, output));
        Assert.Contains(diagnostic, decoded.Message, StringComparison.Ordinal);

        var encoded = Assert.ThrowsAny<SessionFormatException>(
            () => ReleasedV3SessionFormatCodec.Instance.EncodeEvent(invalid));
        Assert.Contains(diagnostic, encoded.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(InvalidRows))]
    public void RejectsInvalidRowsEvenWhenCatalogValidationIsTransformed(SessionFormatEvent invalid, string diagnostic)
    {
        var restore = V3.Catalog.CreateRestore(
            PhysicalHeader(),
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Transformed));
        restore.DecodeRow(OpeningRow()[0]);
        var failure = Assert.ThrowsAny<SessionFormatException>(() => restore.DecodeRow(invalid));
        Assert.Contains(diagnostic, failure.Message, StringComparison.Ordinal);
    }

    /// <summary>只要事件本身的那一列（上游这条用例的签名是 <c>(_name, invalid)</c>，只用事件）。</summary>
    public static IEnumerable<object?[]> InvalidRowPayloads =>
        InvalidRows.Select(row => new object?[] { row[0]! });

    [Theory]
    [MemberData(nameof(InvalidRowPayloads))]
    public void DiscardsAnIncompleteInvalidTailContaining(SessionFormatEvent invalid)
    {
        var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(PhysicalHeader(), SessionFormatRecovery.Recoverable);
        var output = new SessionFormatEventCollector();
        var opening = OpeningRow()[0];
        decoder.DecodeRow(opening, output);
        decoder.DecodeRow(invalid, output);
        decoder.DecodeRow(V3.Event("user/message", 2, 3, V3.UserMessage("user-2"), ("surfaceOp", Append)), output);
        Assert.Equal(0L, decoder.Finish(output));
        V3.AssertSame([opening], output.Values);
    }

    [Theory]
    [MemberData(nameof(InvalidRows))]
    public void RefusesALaterCommitAfterAnInvalidRow(SessionFormatEvent invalid, string diagnostic)
    {
        var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(PhysicalHeader(), SessionFormatRecovery.Recoverable);
        var output = new SessionFormatEventCollector();
        decoder.DecodeRow(OpeningRow()[0], output);
        decoder.DecodeRow(invalid, output);

        var turnEnd = Event("turn/end", 2, V3.Obj(("turn", V3.Num(1)), ("reason", V3.Obj(("kind", V3.Str("completed"))))));
        var failure = Assert.ThrowsAny<SessionFormatException>(() => decoder.DecodeRow(turnEnd, output));
        Assert.Contains(diagnostic, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RetainsTheAcceptedSeededCutBeforeADiscardedInvalidMarker()
    {
        var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(
            V3.PhysicalV3Header(isSeeded: true),
            SessionFormatRecovery.Recoverable);
        var output = new SessionFormatEventCollector();
        var first = V3.Event("external/event", 0, 1, V3.Obj(), ("ignorable", V3.Bool(true)));
        var marker = Event("session/end-seed", 1, V3.Obj(("inherited", V3.Bool(true))));
        decoder.DecodeRow(first, output);
        decoder.DecodeRow(marker, output);
        decoder.DecodeRow(Event("session/end-seed", 2, V3.Obj(("inherited", V3.Bool(true)))).With("surfaceOp", Append), output);
        decoder.DecodeRow(V3.Event("user/message", 3, 4, V3.UserMessage("user-3"), ("surfaceOp", Append)), output);
        Assert.Equal(1L, decoder.Finish(output));
        V3.AssertSame([first, marker], output.Values);
    }

    [Fact]
    public void RejectsASeededLogWhoseOnlyInheritedMarkerWasDiscarded()
    {
        var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(
            V3.PhysicalV3Header(isSeeded: true),
            SessionFormatRecovery.Recoverable);
        var output = new SessionFormatEventCollector();
        var marker = Event("session/end-seed", 0, V3.Obj(("inherited", V3.Bool(true)))).With("surfaceOp", Append);
        decoder.DecodeRow(marker, output);
        var failure = Assert.Throws<SessionFormatException>(() => decoder.Finish(output));
        Assert.Contains("lacks an accepted inherited end-seed marker", failure.Message, StringComparison.Ordinal);
        Assert.Empty(output.Values);
    }

    [Fact]
    public void IgnoresADiscardedInheritedMarkerInAnUnseededSemanticTail()
    {
        var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(PhysicalHeader(), SessionFormatRecovery.Recoverable);
        var output = new SessionFormatEventCollector();
        var first = V3.Event("external/event", 0, 1, V3.Obj(), ("ignorable", V3.Bool(true)));
        decoder.DecodeRow(first, output);
        decoder.DecodeRow(BareUser(1), output);
        decoder.DecodeRow(Event("session/end-seed", 2, V3.Obj(("inherited", V3.Bool(true)))), output);
        Assert.Equal(0L, decoder.Finish(output));
        V3.AssertSame([first], output.Values);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    public void RejectsAnAcceptedInheritedMarkerInAnUnseededLogWithADiscardedTail(long seq)
    {
        var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(PhysicalHeader(), SessionFormatRecovery.Recoverable);
        var output = new SessionFormatEventCollector();
        if (seq == 1)
        {
            decoder.DecodeRow(V3.Event("external/event", 0, 1, V3.Obj(), ("ignorable", V3.Bool(true))), output);
        }

        decoder.DecodeRow(Event("session/end-seed", seq, V3.Obj(("inherited", V3.Bool(true)))), output);
        decoder.DecodeRow(BareUser(seq + 1), output);
        var failure = Assert.Throws<SessionFormatException>(() => decoder.Finish(output));
        Assert.Contains("unseeded Session contains an inherited end-seed marker", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PreservesOrdinaryUntaggedMarkersDuringRecovery()
    {
        var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(PhysicalHeader(), SessionFormatRecovery.Recoverable);
        var output = new SessionFormatEventCollector();
        var marker = Event("session/end-seed", 0, V3.Obj());
        decoder.DecodeRow(marker, output);
        // 上游 `user(1, {})`：**没有** surfaceOp，所以它是被丢掉的那一条。
        decoder.DecodeRow(BareUser(1), output);
        Assert.Equal(0L, decoder.Finish(output));
        V3.AssertSame([marker], output.Values);
    }

    [Fact]
    public void PreservesACanonicalNativeArtifactThroughTransformedCatalogDecoding()
    {
        var restore = V3.Catalog.CreateRestore(
            PhysicalHeader(),
            new SessionFormatRestoreOptions(SessionFormatRecovery.Strict, SessionFormatValidation.Transformed));
        var source = ToolLog(false);
        foreach (var item in source)
        {
            restore.DecodeRow(ReleasedV3SessionFormatCodec.Instance.EncodeEvent(item));
        }

        V3.AssertSameArtifact(Native(source), restore.Finish());
    }

    [Fact]
    public void DefersUnclassifiedRequiredMetadataUntilVocabularyAwareRestoration()
    {
        foreach (var metadata in ((string Key, SessionJsonValue Value)[])[
            ("surfaceOp", Append),
            ("sourceEventSeqs", V3.Arr()),
        ])
        {
            var required = V3.Event("future/required", 0, 1, V3.Obj(), metadata);
            var output = new SessionFormatEventCollector();
            var decoder = ReleasedV3SessionFormatCodec.Instance.CreateDecoder(
                V3.PhysicalV3Header(),
                SessionFormatRecovery.Recoverable);
            decoder.DecodeRow(required, output);
            Assert.Equal(0L, decoder.Finish(output));
            V3.AssertSame([required], output.Values);

            var artifact = Native(output.Values);
            var unknown = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => Restore(artifact));
            Assert.Contains("unknown event type", unknown.Message, StringComparison.Ordinal);

            var unexpected = Assert.Throws<SessionFormatException>(
                () => Restore(artifact, "future/required"));
            Assert.Contains("unexpected field", unexpected.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AdmitsInstalledRequiredExtensionPayloadsWithoutSurfaceMetadata()
    {
        var required = V3.Event("future/required", 0, 1, V3.Obj(("extension", V3.Bool(true))));
        var value = Native([required]);
        Assert.Same(value, Restore(value, "future/required"));
    }

    [Fact]
    public void AcceptsRepeatedReplacementWhoseEndpointsReverseNumericOrder()
    {
        List<SessionFormatEvent> source =
        [
            .. Opening(),
            User(2),
            User(3),
            User(4),
            V3.Event(
                "user/message",
                5,
                6,
                V3.UserMessage("user-5"),
                ("surfaceOp", V3.Replace(2, 3)),
                ("sourceEventSeqs", V3.Arr(V3.Num(2), V3.Num(3)))),
            V3.Event(
                "user/message",
                6,
                7,
                V3.UserMessage("user-6"),
                ("surfaceOp", V3.Replace(5, 4)),
                ("sourceEventSeqs", V3.Arr(V3.Num(5), V3.Num(4)))),
        ];

        var target = Migrate(source);
        Assert.Equal(V3.ReplaceV3(6, 5), target.Events[7].Get("surfaceOp"));
        Assert.Same(target, Restore(target));

        var native = Native(
        [
            User(0),
            User(1),
            User(2),
            V3.Event("user/message", 3, 4, V3.UserMessage("user-3"), ("surfaceOp", V3.ReplaceV3(0, 1)), ("sourceEventSeqs", V3.Arr(V3.Num(0), V3.Num(1)))),
            V3.Event("user/message", 4, 5, V3.UserMessage("user-4"), ("surfaceOp", V3.ReplaceV3(3, 2)), ("sourceEventSeqs", V3.Arr(V3.Num(3), V3.Num(2)))),
        ]);
        Assert.Same(native, Restore(native));
    }

    public static IEnumerable<object?[]> RetainedRangeViolations =>
    [
        [2L, 4L, V3.Arr(V3.Num(2), V3.Num(4)), "range is not on the current surface"],
        [4L, 5L, V3.Arr(V3.Num(4), V3.Num(5)), "range is not on the current surface"],
        [5L, 4L, null, "omit a shadowed surface node"],
        [5L, 4L, V3.Arr(V3.Num(5)), "omit a shadowed surface node"],
    ];

    [Theory]
    [MemberData(nameof(RetainedRangeViolations))]
    public void RetainsRangeAndSourceCoverageValidation(long start, long end, SessionJsonValue? sources, string diagnostic)
    {
        var closing = new List<(string Key, SessionJsonValue Value)>
        {
            ("surfaceOp", V3.Replace(start, end)),
        };
        if (sources is not null)
        {
            closing.Add(("sourceEventSeqs", sources));
        }

        List<SessionFormatEvent> source =
        [
            .. Opening(),
            User(2),
            User(3),
            User(4),
            V3.Event(
                "user/message",
                5,
                6,
                V3.UserMessage("user-5"),
                ("surfaceOp", V3.Replace(2, 3)),
                ("sourceEventSeqs", V3.Arr(V3.Num(2), V3.Num(3)))),
            V3.Event("user/message", 6, 7, V3.UserMessage("user-6"), [.. closing]),
        ];

        var target = Migrate(source);
        var failure = Assert.ThrowsAny<SessionFormatException>(() => Restore(target));
        Assert.Contains(diagnostic, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RetainsAdvertisedToolLifecycleValidationAfterLocalEnvelopeAdmission()
    {
        var events = ToolLog(true);
        events[3] = Event("feedback/record", 3, V3.Obj(("text", V3.Str("not a tool call"))));
        var failure = Assert.ThrowsAny<SessionFormatException>(() => Restore(Migrate(events)));
        Assert.Contains("not the exact TOOL_NOT_STARTED repair", failure.Message, StringComparison.Ordinal);
    }
}
