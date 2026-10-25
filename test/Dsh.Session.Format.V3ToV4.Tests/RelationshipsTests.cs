namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>v4 的生命周期、压缩、依赖事件与表面归属（上游 <c>relationships.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一份 spec 走的是 v4 自己的读者，不经过 v3→v4 那条边。</b> 上游的 <c>reopen()</c> 是
/// "写一遍物理 JSON、再用当前目录的读取器读回来"——所以它同时考了编码器的准入、解码器的信封、
/// 以及关系层。本仓的等价物是 <see cref="Reopen"/>：<c>EncodeEvent</c> → <c>DecodeRow</c> →
/// <c>RestoreReleasedV4Artifact</c>。少了编码那一步，<c>commandId: ''</c> 与 <c>messageSeqs: null</c>
/// 这两类"形状就不对"的用例根本不会红。
/// </para>
/// <para>
/// <b>三条断言只到格式层。</b> 上游用 <c>Session.fromRestore(...).deriveMessages()</c> 收尾
/// （折叠之后还剩哪几条消息、它们的 role/source 是什么）。折叠属于 <c>Dsh.Session</c>，
/// 而把 JSON 解成 <c>SessionEvent</c> 的桥要到 B3.1h 才有。本仓保留的是**同一份事实的格式层形态**：
/// 表面追加的是哪三条事件、检查点的 <c>source</c> 长什么样、忽略事件的载荷是否原样。
/// 这三条不是"降级成更弱的断言"，而是"换了一层问同一个问题"——真正的折叠由
/// <c>Dsh.Session.Tests</c> 自己覆盖。
/// </para>
/// </remarks>
public sealed class RelationshipsTests
{
    private static SessionJsonValue Text(string value) =>
        V4.Obj(("type", V4.Str("text")), ("text", V4.Str(value)));

    private static SessionJsonObject UserMessage(string kind = "user") => V4.Obj(
        ("id", V4.Str("input")),
        ("role", V4.Str("user")),
        ("source", V4.Obj(("kind", V4.Str(kind)))),
        ("content", V4.Arr(Text("input"))));

    private static SessionJsonValue Step => V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)));

    private static SessionJsonValue Call => V4.Obj(
        ("type", V4.Str("tool-call")),
        ("id", V4.Str("call")),
        ("name", V4.Str("read")),
        ("arguments", V4.Str("{}")));

    private static SessionFormatEvent Input(string kind = "user") =>
        V4.Row("user/message", UserMessage(kind), V4.Append());

    private static SessionFormatEvent Assistant(SessionJsonValue? content = null) => V4.Row(
        "assistant/message",
        V4.Obj(
            ("turn", V4.Num(1)),
            ("step", V4.Num(1)),
            ("stream", V4.Arr()),
            ("message", V4.Obj(
                ("id", V4.Str("assistant")),
                ("role", V4.Str("assistant")),
                ("source", V4.Obj(
                    ("kind", V4.Str("model")),
                    ("provider", V4.Str("mock")),
                    ("model", V4.Str("mock")))),
                ("content", content ?? V4.Arr(Call))))),
        V4.Append());

    private static SessionFormatEvent Result(string id = "call", params (string Key, SessionJsonValue Value)[] extra)
    {
        var message = V4.Obj(
            ("id", V4.Str("result")),
            ("role", V4.Str("tool")),
            ("source", V4.Obj(("kind", V4.Str("tool")), ("callId", V4.Str(id)))),
            ("toolCallId", V4.Str(id)),
            ("content", V4.Arr(Text("done"))));
        foreach (var (key, value) in extra)
        {
            message = message.With(key, value);
        }

        return V4.Row(
            "tool/result",
            V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)), ("message", message)),
            V4.Append());
    }

    private static SessionFormatEvent[] Begin() =>
    [
        V4.Row("turn/start", V4.Obj(("turn", V4.Num(1)))),
        V4.Row("step/start", Step),
    ];

    private static SessionFormatEvent[] End() =>
    [
        V4.Row("step/end", Step),
        V4.Row("turn/end", V4.Obj(("turn", V4.Num(1)), ("reason", V4.Obj(("kind", V4.Str("completed")))))),
    ];

    private static SessionFormatEvent ToolCall() => V4.Row(
        "tool/call",
        V4.Obj(
            ("turn", V4.Num(1)),
            ("step", V4.Num(1)),
            ("callId", V4.Str("call")),
            ("name", V4.Str("read")),
            ("arguments", V4.Str("{}"))));

    private static SessionFormatEvent Request() => V4.Row(
        "request/header",
        V4.Obj(
            ("reason", V4.Str("initial")),
            ("header", V4.Obj(
                ("config", V4.Obj(("provider", V4.Str("mock")), ("model", V4.Str("mock"))))))));

    private static SessionFormatEvent[] Compact() =>
    [
        V4.Row("turn/start", V4.Obj(("turn", V4.Num(1)))),
        Input(),
        V4.Row("compaction/start", V4.Obj(
            ("compactionId", V4.Str("c")),
            ("turn", V4.Num(1)),
            ("sourceCommandId", V4.Str("cmd")))),
        V4.Row("compaction/summary", V4.Obj(
            ("compactionId", V4.Str("c")),
            ("sourceCommandId", V4.Str("cmd")),
            ("summary", V4.Arr(Text("summary"))),
            ("shadowedRange", V4.Obj(("start", V4.Num(1)), ("end", V4.Num(1)))),
            ("shadowedSeqs", V4.Arr(V4.Num(1))),
            ("shadowedTokenCount", V4.Num(1)),
            ("provider", V4.Str("mock")),
            ("model", V4.Str("mock")))),
        V4.Row(
            "user/message",
            V4.Obj(
                ("id", V4.Str("checkpoint")),
                ("role", V4.Str("user")),
                ("source", V4.Obj(
                    ("kind", V4.Str("compact-checkpoint")),
                    ("compactionId", V4.Str("c")),
                    ("sourceCommandId", V4.Str("cmd")))),
                ("content", V4.Arr(Text("input")))),
            V4.Extra("surfaceOp", V4.Obj(
                ("op", V4.Str("replace")),
                ("startSeq", V4.Num(1)),
                ("endSeq", V4.Num(1)))),
            V4.Extra("sourceEventSeqs", V4.Arr(V4.Num(1), V4.Num(2), V4.Num(3)))),
        V4.Row("compaction/end", V4.Obj(
            ("compactionId", V4.Str("c")),
            ("sourceCommandId", V4.Str("cmd")),
            ("turn", V4.Num(1)))),
        V4.Row("turn/end", V4.Obj(("turn", V4.Num(1)), ("reason", V4.Obj(("kind", V4.Str("completed")))))),
    ];

    private static SessionFormatEvent[] Change(
        IReadOnlyList<SessionFormatEvent> rows,
        int index,
        params (string Key, SessionJsonValue Value)[] data)
    {
        var merged = (SessionJsonObject)rows[index].Get("data")!;
        foreach (var (key, value) in data)
        {
            merged = merged.With(key, value);
        }

        var copy = rows.ToArray();
        copy[index] = rows[index].With("data", merged);
        return copy;
    }

    private static SessionFormatEvent Retry(params (string Key, SessionJsonValue Value)[] changes) =>
        V4.Row("llm/retry", Merge(
            [
                ("turn", V4.Num(1)),
                ("step", V4.Num(1)),
                ("retryId", V4.Str("retry")),
                ("retry", V4.Num(1)),
                ("provider", V4.Str("mock")),
                ("policyKey", V4.Str("policy")),
            ],
            changes));

    private static SessionFormatEvent RetryStart(params (string Key, SessionJsonValue Value)[] changes) =>
        V4.Row("llm/retry-started", Merge(
            [
                ("turn", V4.Num(1)),
                ("step", V4.Num(1)),
                ("retryId", V4.Str("retry")),
                ("retry", V4.Num(1)),
            ],
            changes));

    private static SessionFormatEvent Dispatch(bool start, params (string Key, SessionJsonValue Value)[] changes) =>
        V4.Row(
            start ? "tool/ptc-dispatch-start" : "tool/ptc-dispatch",
            Merge(
                [
                    ("rootCallId", V4.Str("root")),
                    ("parentCallId", V4.Str("root")),
                    ("subCallId", V4.Str("child")),
                    ("name", V4.Str("read")),
                    ("arguments", V4.Obj(("a", V4.Num(1)), ("b", V4.Num(2)))),
                ],
                changes));

    /// <summary>先按给定的键序造对象，再用改动覆盖同名的键（上游的 <c>{...base, ...changes}</c>）。</summary>
    private static SessionJsonValue Merge(
        (string Key, SessionJsonValue Value)[] entries,
        (string Key, SessionJsonValue Value)[] changes)
    {
        var merged = V4.Obj(entries);
        foreach (var (key, value) in changes)
        {
            // 同名的键就地覆盖（值不同才算覆盖，键序沿用 base 的位置），新键追加在后面。
            merged = merged.With(key, value);
        }

        return merged;
    }

    /// <summary>
    /// 上游的 <c>reopen()</c>：写一遍物理形状再读回来，然后跑 v4 的头/信封/关系校验。
    /// </summary>
    /// <param name="rows">逻辑事件（序号与时刻由这里按下标给定，与上游一致：<c>seq</c> 与 <c>seq + 1</c>）。</param>
    /// <param name="inherited">调用方声称的继承长度。</param>
    /// <param name="seeded">是否是继承来的会话。</param>
    /// <returns>校验过的产物。</returns>
    private static SessionFormatArtifact Reopen(
        IReadOnlyList<SessionFormatEvent> rows,
        long inherited = 0,
        bool seeded = false)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var codec = ReleasedV4SessionFormatCodec.Instance;
        var header = V4.Header(
            id: "native-relations",
            createdAt: 1,
            isSeeded: seeded,
            parent: seeded ? "parent" : null);
        var decoder = codec.CreateDecoder(
            codec.EncodeHeader(header, inherited),
            SessionFormatRecovery.Strict);
        var output = new SessionFormatEventCollector();
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index].With("seq", V4.Num(index)).With("time", V4.Num(index + 1));
            decoder.DecodeRow(codec.EncodeEvent(row), output);
        }

        var artifact = ReleasedV4Validation.RestoreReleasedV4Artifact(
            new SessionFormatArtifact(decoder.Header, decoder.Finish(output), output.Values),
            V4.KnownTypes());
        Assert.Equal(inherited, artifact.InheritedEventCount);
        return artifact;
    }

    [Fact]
    public void RetainsValidOrdinaryToolExchangesAndOpenInterruptedTails()
    {
        SessionFormatEvent[] rows =
        [
            .. Begin(),
            Input(),
            Request(),
            Assistant(),
            ToolCall(),
            Result(),
            .. End(),
        ];

        // 折叠本身在 `Dsh.Session`（deriveMessages）。格式层能问的是同一个问题的另一半：
        // 表面按序追加的正是这三条，角色与类型一一对应。
        Assert.Equal(
            ["user/message", "assistant/message", "tool/result"],
            Reopen(rows).Events
                .Where(@event => @event.Get("surfaceOp") is not null)
                .Select(@event => @event.Type));

        // 任何前缀（含空日志）都不该因为"轮次没走完"被拒——开着的尾巴是正常历史。
        for (var length = 0; length < rows.Length; length++)
        {
            Reopen(rows.Take(length).ToArray());
        }
    }

    public static TheoryData<string, SessionFormatEvent[]> RejectedLifecycles => new()
    {
        { "turn order", [V4.Row("turn/start", V4.Obj(("turn", V4.Num(2))))] },
        {
            "duplicate turn",
            [V4.Row("turn/start", V4.Obj(("turn", V4.Num(1)))), V4.Row("turn/start", V4.Obj(("turn", V4.Num(1))))]
        },
        {
            "unopened turn end",
            [V4.Row("turn/end", V4.Obj(("turn", V4.Num(1)), ("reason", V4.Obj(("kind", V4.Str("completed"))))))]
        },
        {
            "open step at turn end",
            [.. Begin(), V4.Row("turn/end", V4.Obj(("turn", V4.Num(1)), ("reason", V4.Obj(("kind", V4.Str("completed"))))))]
        },
        { "unopened step", [V4.Row("step/start", Step)] },
        {
            "step sequence",
            [
                V4.Row("turn/start", V4.Obj(("turn", V4.Num(1)))),
                V4.Row("step/start", V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(2)))),
            ]
        },
        { "mismatched step end", [.. Begin(), V4.Row("step/end", V4.Obj(("turn", V4.Num(2)), ("step", V4.Num(1))))] },
        { "assistant outside step", [Assistant(V4.Arr())] },
        { "assistant attempt outside step", [V4.Row("assistant/attempt", V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)), ("stream", V4.Arr())))] },
        { "tool without advertisement", [.. Begin(), ToolCall()] },
        { "result without advertisement", [.. Begin(), Result()] },
        { "repeated advertisement", [.. Begin(), Assistant(V4.Arr(Call, Call))] },
        {
            "changed tool name",
            [.. Begin(), Assistant(), V4.Row("tool/call", V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)), ("callId", V4.Str("call")), ("name", V4.Str("other")), ("arguments", V4.Str("{}"))))]
        },
        {
            "changed tool arguments",
            [.. Begin(), Assistant(), V4.Row("tool/call", V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)), ("callId", V4.Str("call")), ("name", V4.Str("read")), ("arguments", V4.Str("[]"))))]
        },
        { "repeated start", [.. Begin(), Assistant(), ToolCall(), ToolCall()] },
        { "unstarted success", [.. Begin(), Assistant(), Result()] },
        { "repeated result", [.. Begin(), Assistant(), ToolCall(), Result(), Result()] },
        { "unresolved advertised call", [.. Begin(), Assistant(), .. End()] },
        { "unresolved started call", [.. Begin(), Assistant(), ToolCall(), .. End()] },
        { "header outside turn", [Request()] },
        { "context outside turn", [V4.Row("request/context", V4.Obj(("provider", V4.Str("mock")), ("model", V4.Str("mock"))))] },
    };

    [Theory]
    [MemberData(nameof(RejectedLifecycles))]
    public void RejectsInvalidLifecycles(string name, SessionFormatEvent[] rows)
    {
        Assert.NotNull(name);
        Assert.ThrowsAny<Exception>(() => Reopen(rows));
    }

    [Fact]
    public void AcceptsExactNotStartedRepairsWithPreservedHistoricalIdentitySuffixes()
    {
        var repaired = Result(
            "call",
            ("id", V4.Str("interrupted-tool-result-call-200")),
            ("isError", V4.Bool(true)),
            ("content", V4.Arr(Text(
                "The tool call was interrupted before the Harness recorded it as started. Retry it if it is still needed."))));
        repaired = repaired.With(
            "data",
            ((SessionJsonObject)repaired.Data!).With(
                "error",
                V4.Obj(("name", V4.Str("ToolNotStartedError")), ("code", V4.Str("TOOL_NOT_STARTED")))));

        Reopen([.. Begin(), Assistant(), repaired, .. End()]);

        (string Key, SessionJsonValue Value)[] rejectedExtras =
        [
            ("id", V4.Str("made-up")),
            ("id", V4.Str("interrupted-tool-result-call-01")),
            ("id", V4.Str("interrupted-tool-result-call-9007199254740992")),
            ("content", V4.Arr()),
            ("content", V4.Arr(Text("invented repair"))),
        ];

        // 修复记录的 id 与内容都是**证据**，不是自由文本：后缀必须是被打断的那次调用的序号。
        foreach (var (key, value) in rejectedExtras)
        {
            var message = ((SessionJsonObject)((SessionJsonObject)repaired.Data!).Get("message")!).With(key, value);
            var invalid = repaired.With("data", ((SessionJsonObject)repaired.Data!).With("message", message));
            Assert.ThrowsAny<Exception>(() => Reopen([.. Begin(), Assistant(), invalid]));
        }

        Assert.ThrowsAny<Exception>(
            () => Reopen([.. Begin(), Assistant(), repaired.With("sourceEventSeqs", V4.Arr(V4.Num(2)))]));
        Assert.ThrowsAny<Exception>(() => Reopen(
        [
            .. Begin(),
            Assistant(),
            repaired.With(
                "data",
                ((SessionJsonObject)repaired.Data!).With(
                    "error",
                    V4.Obj(("name", V4.Str("OtherError")), ("code", V4.Str("TOOL_NOT_STARTED"))))),
        ]));
    }

    [Fact]
    public void PreservesIgnorablePayloadsAndUnknownAttributionMetadata()
    {
        var source = V4.O("""{"kind":"external","__proto__":{"x":1},"meta":{"a":2}}""");
        var message = UserMessage().With("source", source);
        var opaque = V4.Row(
            "external/event",
            V4.Obj(("arbitrary", V4.Bool(true))),
            V4.Extra("ignorable", V4.Bool(true)));

        var reopened = Reopen([opaque, V4.Row("user/message", message, V4.Append())]);

        V4.SameValue(V4.Obj(("arbitrary", V4.Bool(true))), reopened.Events[0].Data, "ignorable payload");
        V4.SameValue(source, ((SessionJsonObject)reopened.Events[1].Data!).Get("source"), "external source");
    }

    [Fact]
    public void RetainsMatchingCheckpointSourcesAndInheritedUnfinishedCompactions()
    {
        V4.SameValue(
            V4.Obj(
                ("kind", V4.Str("compact-checkpoint")),
                ("compactionId", V4.Str("c")),
                ("sourceCommandId", V4.Str("cmd"))),
            ((SessionJsonObject)Reopen(Compact()).Events[4].Data!).Get("source"),
            "checkpoint source");

        SessionFormatEvent[] inherited =
        [
            V4.Row("compaction/start", V4.Obj(("compactionId", V4.Str("old")), ("turn", V4.Null))),
            .. Begin(),
            .. End(),
            V4.Row("session/end-seed", V4.Obj(("inherited", V4.Bool(true)))),
        ];
        Reopen(inherited, 5, seeded: true);

        // 继承下来的一段里，压缩可以是"没完就断了"的：它属于祖先，本代不接这桩账。
        Reopen(
        [
            V4.Row("compaction/start", V4.Obj(("compactionId", V4.Str("c")), ("turn", V4.Null))),
            V4.Row("compaction/end", V4.Obj(
                ("compactionId", V4.Str("c")),
                ("turn", V4.Null),
                ("error", V4.Str("cancelled")))),
        ]);

        // 压缩进行到一半的尾巴同样合法（没有 compaction/end）。
        Reopen(Compact().Take(5).ToArray());
    }

    public static TheoryData<string, SessionFormatEvent[]> RejectedCompactions => new()
    {
        {
            "checkpoint identity",
            Change(Compact(), 4, ("source", V4.Obj(
                ("kind", V4.Str("compact-checkpoint")),
                ("compactionId", V4.Str("WRONG")),
                ("sourceCommandId", V4.Str("cmd")))))
        },
        {
            "checkpoint command",
            Change(Compact(), 4, ("source", V4.Obj(
                ("kind", V4.Str("compact-checkpoint")),
                ("compactionId", V4.Str("c")),
                ("sourceCommandId", V4.Str("WRONG")))))
        },
        { "summary identity", Change(Compact(), 3, ("compactionId", V4.Str("WRONG"))) },
        { "end identity", Change(Compact(), 5, ("compactionId", V4.Str("WRONG"))) },
        { "end turn", Change(Compact(), 5, ("turn", V4.Null)) },
        { "start turn", Change(Compact(), 2, ("turn", V4.Null)) },
        { "wrong span", Change(Compact(), 3, ("shadowedSeqs", V4.Arr())) },
        {
            "missing span",
            Change(Compact(), 3, ("shadowedRange", V4.Obj(("start", V4.Num(0)), ("end", V4.Num(0)))), ("shadowedSeqs", V4.Arr(V4.Num(0))))
        },
        {
            "overlap",
            [.. Compact().Take(3), V4.Row("compaction/start", V4.Obj(("compactionId", V4.Str("second")), ("turn", V4.Num(1))))]
        },
        { "repeated summary", [.. Compact().Take(4), Compact()[3]] },
        { "success without summary", [.. Compact().Take(3), Compact()[5]] },
        { "turn closes transaction", [.. Compact().Take(3), Compact()[6]] },
        { "unowned end", [V4.Row("compaction/end", V4.Obj(("compactionId", V4.Str("c")), ("turn", V4.Null)))] },
    };

    [Theory]
    [MemberData(nameof(RejectedCompactions))]
    public void RejectsInvalidCompactions(string name, SessionFormatEvent[] rows)
    {
        Assert.NotNull(name);
        Assert.ThrowsAny<Exception>(() => Reopen(rows));
    }

    [Fact]
    public void AcceptsPtcNestingAndSettlementsWithEqualArgumentObjects()
    {
        SessionFormatEvent[] rows =
        [
            .. Begin(),
            Dispatch(start: true),
            Dispatch(start: true, ("subCallId", V4.Str("grandchild")), ("parentCallId", V4.Str("child"))),
            Dispatch(start: false, ("subCallId", V4.Str("grandchild")), ("parentCallId", V4.Str("child"))),
            // 参数按**值**相等即可：键序不同不算改动。
            Dispatch(start: false, ("arguments", V4.Obj(("b", V4.Num(2)), ("a", V4.Num(1))))),
            .. End(),
        ];

        Reopen(rows);
    }

    public static TheoryData<string, SessionFormatEvent[]> RejectedDispatches => new()
    {
        { "outside turn", [Dispatch(start: true)] },
        { "without start", [.. Begin(), Dispatch(start: false)] },
        { "duplicate start", [.. Begin(), Dispatch(start: true), Dispatch(start: true)] },
        { "duplicate settlement", [.. Begin(), Dispatch(start: true), Dispatch(start: false), Dispatch(start: false)] },
        { "unknown parent", [.. Begin(), Dispatch(start: true, ("parentCallId", V4.Str("unknown")))] },
        { "root changes", [.. Begin(), Dispatch(start: true), Dispatch(start: false, ("rootCallId", V4.Str("different")))] },
        { "arguments change", [.. Begin(), Dispatch(start: true), Dispatch(start: false, ("arguments", V4.Obj()))] },
        { "name changes", [.. Begin(), Dispatch(start: true), Dispatch(start: false, ("name", V4.Str("different")))] },
    };

    [Theory]
    [MemberData(nameof(RejectedDispatches))]
    public void RejectsInvalidPtcDispatches(string name, SessionFormatEvent[] rows)
    {
        Assert.NotNull(name);
        Assert.ThrowsAny<Exception>(() => Reopen(rows));
    }

    [Fact]
    public void AcceptsRetryChainsIncludingRetriesScheduledAfterTheStepEnds()
    {
        SessionFormatEvent[] rows =
        [
            .. Begin(),
            Request(),
            Retry(),
            RetryStart(),
            Retry(("retry", V4.Num(2))),
            RetryStart(("retry", V4.Num(2))),
            V4.Row("step/end", Step),
            // 步结束之后还能排下一次重试：重试的坐标是"这次调用"，不是"这个步"。
            Retry(("retry", V4.Num(3))),
            V4.Row("turn/end", V4.Obj(("turn", V4.Num(1)), ("reason", V4.Obj(("kind", V4.Str("completed")))))),
        ];

        Reopen(rows);
    }

    public static TheoryData<string, SessionFormatEvent[]> RejectedRetries => new()
    {
        { "outside turn", [Retry()] },
        { "wrong step", [.. Begin(), Request(), Retry(("step", V4.Num(2)))] },
        { "wrong provider", [.. Begin(), Request(), Retry(("provider", V4.Str("other")))] },
        { "skip attempt", [.. Begin(), Request(), Retry(("retry", V4.Num(2)))] },
        { "changed identity", [.. Begin(), Request(), Retry(), Retry(("retry", V4.Num(2)), ("retryId", V4.Str("other")))] },
        { "reused identity", [.. Begin(), Request(), Retry(), Retry(("policyKey", V4.Str("other")))] },
        { "unpaired start", [RetryStart()] },
        { "changed start coordinates", [.. Begin(), Request(), Retry(), RetryStart(("step", V4.Num(2)))] },
        { "duplicate start", [.. Begin(), Request(), Retry(), RetryStart(), RetryStart()] },
    };

    [Theory]
    [MemberData(nameof(RejectedRetries))]
    public void RejectsInvalidRetryChains(string name, SessionFormatEvent[] rows)
    {
        Assert.NotNull(name);
        Assert.ThrowsAny<Exception>(() => Reopen(rows));
    }

    [Fact]
    public void RequiresCommandCompletionToCiteItsRunAndAnEarlierNonCommandSuccessEvent()
    {
        var run = V4.Row("command/run", V4.Obj(
            ("commandId", V4.Str("cmd")),
            ("name", V4.Str("test")),
            ("source", V4.Obj(("kind", V4.Str("user"))))));
        var done = V4.Row("command/done", V4.Obj(
            ("commandId", V4.Str("cmd")),
            ("kind", V4.Str("success")),
            ("sourceEventSeq", V4.Num(1))));

        Reopen([run, Input(), done, V4.Row("command/done", V4.Obj(
            ("commandId", V4.Str("cmd")),
            ("kind", V4.Str("error"))))]);

        SessionFormatEvent[][] rejected =
        [
            [done],
            [run, run],
            [run, done],
            [run, Input(), done.With("data", ((SessionJsonObject)done.Data!).With("kind", V4.Str("error")))],
            [run, Input(), done.With("data", ((SessionJsonObject)done.Data!).With("sourceEventSeq", V4.Num(10)))],
        ];

        foreach (var rows in rejected)
        {
            Assert.ThrowsAny<Exception>(() => Reopen(rows));
        }
    }

    [Fact]
    public void RequiresTitlesAndDurableTitleRequestsToCiteEarlierHumanMessages()
    {
        var title = V4.Row("session/title", V4.Obj(
            ("title", V4.Str("Example")),
            ("source", V4.Obj(("kind", V4.Str("generated")))),
            ("messageSeqs", V4.Arr(V4.Num(0)))));
        var requestTitle = V4.Row("session/title-llm-request", V4.Obj(
            ("messageSeqs", V4.Arr(V4.Num(0))),
            ("messages", V4.Arr(UserMessage("dsh-session-title-llm").With(
                "content",
                V4.Arr(Text("historical frame with original coordinates")))))));

        Reopen(
        [
            Input(),
            title,
            requestTitle,
            V4.Row("session/title", V4.Obj(
                ("title", V4.Str("Manual")),
                ("source", V4.Obj(("kind", V4.Str("user")))),
                ("messageSeqs", V4.Arr()))),
        ]);

        SessionFormatEvent[][] rejected =
        [
            // 标题的来源必须是**人**输入的消息，'external' 不算。
            [Input("external"), title],
            [Input(), title.With("data", ((SessionJsonObject)title.Data!).With("source", V4.Obj(("kind", V4.Str("user")))))],
            [Input(), title.With("data", ((SessionJsonObject)title.Data!).With("messageSeqs", V4.Arr(V4.Num(0), V4.Num(0))))],
            [Input(), title.With("data", ((SessionJsonObject)title.Data!).With("messageSeqs", V4.Arr(V4.Num(1))))],
            // 持久化的标题请求里存的是**原始帧**：换掉内容就不再是那条消息了。
            [Input(), requestTitle.With("data", ((SessionJsonObject)requestTitle.Data!).With("messages", V4.Arr(UserMessage())))],
            [Input(), requestTitle.With("data", ((SessionJsonObject)requestTitle.Data!).With("messageSeqs", V4.Arr()))],
        ];

        foreach (var rows in rejected)
        {
            Assert.ThrowsAny<Exception>(() => Reopen(rows));
        }
    }

    private static SessionFormatEvent SystemMessage() => V4.Row(
        "system/message",
        V4.Obj(
            ("turn", V4.Num(1)),
            ("step", V4.Num(1)),
            ("message", V4.Obj(
                ("id", V4.Str("system")),
                ("role", V4.Str("system")),
                ("source", V4.Obj(("kind", V4.Str("system-prompt")))),
                ("content", V4.Arr(Text("system")))))),
        V4.Append());

    [Fact]
    public void KeepsTheFirstSystemHeadProtectedAcrossExactReplacements()
    {
        var replacement = SystemMessage()
            .With("surfaceOp", V4.Obj(("op", V4.Str("replace")), ("startSeq", V4.Num(2)), ("endSeq", V4.Num(2))))
            .With("sourceEventSeqs", V4.Arr(V4.Num(2)));

        Reopen([.. Begin(), SystemMessage(), Input(), replacement, SystemMessage(), .. End()]);

        var prune = V4.Row("compaction/prune", V4.Obj(
            ("shadowedRange", V4.Obj(("start", V4.Num(3)), ("end", V4.Num(3)))),
            ("shadowedSeqs", V4.Arr(V4.Num(3))),
            ("shadowedTokenCount", V4.Num(1))));
        Reopen([.. Begin(), SystemMessage(), Input(), prune, .. End()]);

        SessionFormatEvent[][] rejected =
        [
            // 第一条系统消息必须在最前面：人说过话之后就不许再冒出来。
            [.. Begin(), Input(), SystemMessage()],
            // 引用集必须指向那条被替换的节点。
            [.. Begin(), Input(), replacement.With("sourceEventSeqs", V4.Arr(V4.Num(2)))],
            // 人被替换掉同样违约：受保护的是"第一颗头"，不是"系统消息随便换"。
            [
                .. Begin(),
                SystemMessage(),
                Input().With("surfaceOp", V4.Obj(("op", V4.Str("replace")), ("startSeq", V4.Num(2)), ("endSeq", V4.Num(2))))
                    .With("sourceEventSeqs", V4.Arr(V4.Num(2))),
            ],
            // 替换范围跨过系统头。
            [
                .. Begin(),
                SystemMessage(),
                Input(),
                replacement.With("surfaceOp", V4.Obj(("op", V4.Str("replace")), ("startSeq", V4.Num(2)), ("endSeq", V4.Num(3))))
                    .With("sourceEventSeqs", V4.Arr(V4.Num(2), V4.Num(3))),
            ],
            // 起止颠倒。
            [.. Begin(), SystemMessage(), Input(), replacement.With("surfaceOp", V4.Obj(("op", V4.Str("replace")), ("startSeq", V4.Num(0)), ("endSeq", V4.Num(0))))],
            [.. Begin(), SystemMessage(), Input(), replacement.With("surfaceOp", V4.Obj(("op", V4.Str("replace")), ("startSeq", V4.Num(3)), ("endSeq", V4.Num(2))))],
            // 引用集指向系统头自己。
            [.. Begin(), SystemMessage(), Input(), replacement.With("sourceEventSeqs", V4.Arr(V4.Num(0)))],
            // 剪枝不得动系统头。
            [
                .. Begin(),
                SystemMessage(),
                V4.Row("compaction/prune", V4.Obj(
                    ("shadowedRange", V4.Obj(("start", V4.Num(2)), ("end", V4.Num(2)))),
                    ("shadowedSeqs", V4.Arr(V4.Num(2))))),
            ],
        ];

        foreach (var rows in rejected)
        {
            Assert.ThrowsAny<Exception>(() => Reopen(rows));
        }
    }

    [Fact]
    public void RejectsMalformedRelationshipValuesAndMismatchedInheritedTransactionOwnership()
    {
        Assert.ThrowsAny<Exception>(() => Reopen([V4.Row("command/run", V4.Obj(("commandId", V4.Str(string.Empty))))]));
        Assert.ThrowsAny<Exception>(() => Reopen([V4.Row("session/title", V4.Obj(("messageSeqs", V4.Null)))]));

        SessionFormatEvent[] inherited =
        [
            V4.Row("compaction/start", V4.Obj(("compactionId", V4.Str("old")), ("turn", V4.Null))),
            V4.Row("turn/start", V4.Obj(("turn", V4.Num(1)))),
            Input(),
            V4.Row("compaction/summary", V4.Obj(
                ("compactionId", V4.Str("old")),
                ("shadowedRange", V4.Obj(("start", V4.Num(2)), ("end", V4.Num(2)))),
                ("shadowedSeqs", V4.Arr(V4.Num(2))))),
            V4.Row("turn/end", V4.Obj(("turn", V4.Num(1)), ("reason", V4.Obj(("kind", V4.Str("completed")))))),
            V4.Row("session/end-seed", V4.Obj(("inherited", V4.Bool(true)))),
        ];

        var failure = Assert.ThrowsAny<Exception>(() => Reopen(inherited, 5, seeded: true));
        Assert.Contains("does not match the open turn", failure.Message, StringComparison.Ordinal);
    }
}
