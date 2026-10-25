namespace Dsh.Session.Format.V2ToV3.Tests;

using Dsh.Session.Format;

/// <summary>结构提升必须守住"每次请求当年看到的历史"（上游 <c>structural-regressions.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一份是整批里判据最硬的一组：</b> 它不逐条比对事件形状，而是**按表面操作重放**
/// 每一段日志，问"每个 <c>request/header</c> 时刻模型看到的输入序列是什么"。提示词从
/// 请求快照变成表面事件之后，只要重放结果逐条相同，迁移就没改变行为。
/// </para>
/// <para>
/// <b>本文件里时间戳是刻意挑的：</b> <c>time = -100 + seq * 7</c>，既不是 <c>seq + 1</c>
/// 也不是单调对齐的 <c>seq</c>。插入的 <c>system/message</c> 取的是**锚点事件的时间**，
/// 用等差时间才看得出它抄的是哪一条。
/// </para>
/// </remarks>
public sealed class StructuralRegressionTests
{
    private static SessionFormatHeader Header => V3.SourceHeader(id: "structural-regressions");

    private static SessionJsonObject Config => V3.Config();

    /// <summary>一条消息本体（上游 <c>message(id)</c>）。</summary>
    private static SessionJsonObject Message(string id) =>
        V3.Obj(
            ("id", V3.Str(id)),
            ("role", V3.Str("user")),
            ("source", V3.Obj(("kind", V3.Str("user")))),
            ("content", V3.Arr(V3.Text(id))));

    /// <summary>上游 <c>row()</c>：序号与时间都是 0，由 <see cref="Dense"/> 重排。</summary>
    private static SessionFormatEvent Row(
        string type,
        SessionJsonValue data,
        params (string Key, SessionJsonValue Value)[] fields) =>
        V3.Event(type, 0, 0, data, fields);

    private static SessionFormatEvent User(string id) =>
        Row("user/message", Message(id), ("surfaceOp", V3.Str("append")));

    private static SessionFormatEvent Request(string? system = null)
    {
        var header = system is null
            ? V3.Obj(("config", Config))
            : V3.Obj(("config", Config), ("system", V3.Str(system)));
        return Row("request/header", V3.Obj(("reason", V3.Str("initial")), ("header", header)));
    }

    /// <summary>上游 <c>dense()</c>：序号按下标重排，时间取 <c>-100 + seq * 7</c>。</summary>
    private static SessionFormatEvent[] Dense(params SessionFormatEvent[] events) =>
    [
        .. events.Select((@event, seq) => @event
            .With("seq", V3.Num(seq))
            .With("time", V3.Num(-100 + (seq * 7)))),
    ];

    private static SessionFormatEvent[] Opening(long turn = 1, long step = 1) =>
    [
        Row("turn/start", V3.Obj(("turn", V3.Num(turn)))),
        Row("step/start", V3.Obj(("turn", V3.Num(turn)), ("step", V3.Num(step)))),
    ];

    private static SessionFormatEvent[] Closing(long turn = 1, long step = 1) =>
    [
        Row("step/end", V3.Obj(("turn", V3.Num(turn)), ("step", V3.Num(step)))),
        Row("turn/end", V3.Obj(("turn", V3.Num(turn)), ("reason", V3.Obj(("kind", V3.Str("completed")))))),
    ];

    /// <summary>一整轮：开头 + 一条用户消息 + 一次请求 + 收尾。</summary>
    private static SessionFormatEvent[] Turn(long number, string prompt) =>
    [
        .. Opening(number),
        User("user-" + number),
        Request(prompt),
        .. Closing(number),
    ];

    /// <summary>这一份的 <c>migrate</c>：搬完立刻按 v3 校验（上游就是搬 + restore）。</summary>
    /// <remarks>
    /// <b>注意切点的默认值：</b> 上游这份 spec 的 <c>sourceInheritedEventCount</c> 不传就是
    /// <c>undefined</c>（"不知道"），不是 <c>0</c>。所以默认传 <c>null</c> 走 <c>Unset</c>。
    /// </remarks>
    private static SessionFormatArtifact Migrate(
        IReadOnlyList<SessionFormatEvent> events,
        SessionFormatHeader? source = null,
        long? sourceCut = null) =>
        V3.MigrateAndRestore(events, source ?? Header, sourceCut);

    private static SessionFormatEvent[] Systems(SessionFormatArtifact artifact) =>
        [.. artifact.Events.Where(@event => @event.Type == "system/message")];

    private static string SystemId(SessionFormatEvent @event) =>
        ((SessionJsonString)((SessionJsonObject)((SessionJsonObject)@event.Data).Get("message")!).Get("id")!).Value;

    private static SessionJsonObject Visible(string role, string text) =>
        V3.Obj(("role", V3.Str(role)), ("content", V3.Arr(V3.Text(text))));

    /// <summary>一条声明了工具调用的助手消息加它的 <c>tool/call</c>。</summary>
    private static SessionFormatEvent[] StartedToolCall()
    {
        var call = V3.Obj(
            ("type", V3.Str("tool-call")),
            ("id", V3.Str("call")),
            ("name", V3.Str("read")),
            ("arguments", V3.Str("{}")));
        var message = V3.Obj(
            ("id", V3.Str("tool-request")),
            ("role", V3.Str("assistant")),
            ("source", V3.ModelSource()),
            ("content", V3.Arr(call)));
        return
        [
            Row(
                "assistant/message",
                V3.Obj(
                    ("turn", V3.Num(1)),
                    ("step", V3.Num(1)),
                    ("stream", V3.Arr()),
                    ("message", message)),
                ("surfaceOp", V3.Str("append"))),
            Row("tool/call", V3.Obj(
                ("turn", V3.Num(1)),
                ("step", V3.Num(1)),
                ("callId", V3.Str("call")),
                ("name", V3.Str("read")),
                ("arguments", V3.Str("{}")))),
        ];
    }

    /// <summary>上游的 <c>carriers</c>：能装一条消息的五种载体。</summary>
    private static (string Name, Func<SessionJsonObject, SessionFormatEvent> Carry)[] Carriers =>
    [
        ("user", value => Row("user/message", value, ("surfaceOp", V3.Str("append")))),
        ("assistant", value => Row(
            "assistant/message",
            V3.Obj(
                ("turn", V3.Num(1)),
                ("step", V3.Num(1)),
                ("stream", V3.Arr()),
                ("message", V3.Obj(
                    ("id", value.Get("id")!),
                    ("role", V3.Str("assistant")),
                    ("source", V3.ModelSource()),
                    ("content", value.Get("content")!)))),
            ("surfaceOp", V3.Str("append")))),
        ("tool", value => Row(
            "tool/result",
            V3.Obj(
                ("turn", V3.Num(1)),
                ("step", V3.Num(1)),
                ("message", V3.Obj(
                    ("id", value.Get("id")!),
                    ("role", value.Get("role")!),
                    ("source", V3.Obj(("kind", V3.Str("tool")), ("callId", V3.Str("call")))),
                    ("content", V3.Arr(V3.Obj(
                        ("type", V3.Str("tool-result")),
                        ("toolCallId", V3.Str("call")),
                        ("content", V3.Arr()))))))),
            ("surfaceOp", V3.Str("append")))),
        ("inbox", value => Row(
            "agent/inbox/spliced",
            V3.Obj(
                ("target", V3.Str("next-turn")),
                ("start", V3.Num(0)),
                ("inserted", V3.Arr(value))))),
        ("title", value => Row(
            "session/title-llm-request",
            V3.Obj(
                ("titleProvider", V3.Str("mock")),
                ("messageSeqs", V3.Arr(V3.Num(2))),
                ("route", Config),
                ("system", V3.Str("title")),
                ("messages", V3.Arr(V3.Obj(
                    ("id", value.Get("id")!) ,
                    ("role", value.Get("role")!),
                    ("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("dsh-session-title-llm")))),
                    ("content", value.Get("content")!)))),
                ("maxTokens", V3.Num(20))))),
    ];

    /// <summary>上游的 <c>carriers</c> 表（供 <c>[MemberData]</c> 用）。</summary>
    public static IEnumerable<object?[]> CarrierNames =>
        Carriers.Select(carrier => new object?[] { carrier.Name });

    [Fact]
    public void PreservesEveryRequestAcrossStepAndTurnChangesRepeatedTextClearAndReintroduction()
    {
        var input = Dense(
        [
            .. Opening(),
            User("a"),
            Request("alpha"),
            Row("step/end", V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
            Row("step/start", V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(2)))),
            User("b"),
            Request("beta"),
            Request("beta"),
            .. Closing(1, 2),
            .. Opening(2),
            User("c"),
            Request(),
            Request("alpha"),
            .. Closing(2),
        ]);
        var before = (SessionFormatEvent[])input.Clone();

        var target = Migrate(input);

        // ① 每个请求时刻的输入序列。这条是真正的判据。
        V3.AssertSameRequests(
            [
                [Visible("system", "alpha"), Visible("user", "a")],
                [Visible("system", "beta"), Visible("user", "a"), Visible("user", "b")],
                [Visible("system", "beta"), Visible("user", "a"), Visible("user", "b")],
                [Visible("user", "a"), Visible("user", "b"), Visible("user", "c")],
                [Visible("system", "alpha"), Visible("user", "a"), Visible("user", "b"), Visible("user", "c")],
            ],
            V3.Requests(target.Events, 3));

        // ② 生成的系统消息：序号、时间（抄锚点）、轮/步、表面操作、以及被遮住的是谁。
        Assert.Equal(
            (SessionJsonValue[])
            [
                SystemEvent(2, input[1], 1, 1, V3.Str("append"), null),
                SystemEvent(4, input[3], 1, 1, V3.ReplaceV3(2, 2), V3.Arr(V3.Num(2))),
                SystemEvent(9, input[7], 1, 2, V3.ReplaceV3(4, 4), V3.Arr(V3.Num(4))),
                SystemEvent(17, input[14], 2, 1, V3.ReplaceV3(9, 9), V3.Arr(V3.Num(9))),
                SystemEvent(19, input[15], 2, 1, V3.ReplaceV3(17, 17), V3.Arr(V3.Num(17))),
            ],
            [.. Systems(target).Select(SystemEvent)]);

        // ③ 用户消息本体一个字都没动（提示词是邻居，不是改写）。
        Assert.Equal(
            (SessionJsonValue[])[Message("a"), Message("b"), Message("c")],
            [.. target.Events.Where(@event => @event.Type == "user/message").Select(@event => @event.Data)]);

        // ④ 除插入的 system/message 之外，其余事件的类型与时间逐条对齐源。
        Assert.Equal(
            input.Select(@event => (SessionJsonValue)V3.Obj(("type", V3.Str(@event.Type)), ("time", @event.Get("time")!))).ToArray(),
            [.. target.Events.Where(@event => @event.Type != "system/message")
                .Select(@event => (SessionJsonValue)V3.Obj(("type", V3.Str(@event.Type)), ("time", @event.Get("time")!)))]);

        // ⑤ 请求快照里只剩 config：system 被提走了，不是被复制了一份。
        var requests = target.Events.Where(@event => @event.Type == "request/header").ToArray();
        Assert.Equal(5, requests.Length);
        foreach (var request in requests)
        {
            Assert.Equal(
                V3.Obj(("reason", V3.Str("initial")), ("header", V3.Obj(("config", Config)))),
                request.Data);
        }

        AssertRoundTrip(target);

        // ⑥ 源事件是不可变对象，"没被改写"是结构性的：这里判它一份都没换。
        Assert.Equal(before.Length, input.Length);
        V3.AssertSame(before, input);
    }

    [Fact]
    public void KeepsGeneratedIdentitiesStableAcrossReadsButDistinctAcrossSessionIdsAndSourceAnchors()
    {
        var input = Dense([.. Opening(), Request("alpha"), Request("beta"), Request("alpha")]);

        var ids = Systems(Migrate(input)).Select(SystemId).ToArray();

        Assert.Equal(4, ids.Distinct(StringComparer.Ordinal).Count());
        // 同一份源读多少次都是同一批 id。
        Assert.Equal(ids, Systems(Migrate(input)).Select(SystemId).ToArray());
        // 换会话 id → 全部换一批。
        Assert.All(
            Systems(Migrate(input, Header.With("id", V3.Str("another-session")))).Select(SystemId),
            id => Assert.DoesNotContain(id, ids));
        // 换时间戳不影响 id：身份锚在(会话, 源序号, 源类型)，不含时间。
        Assert.Equal(
            ids,
            Systems(Migrate(input.Select(@event => @event.With("time", V3.Num(1000 + (long)((SessionJsonNumber)@event.Get("time")!).Value))).ToArray()))
                .Select(SystemId).ToArray());
    }

    [Theory]
    [MemberData(nameof(CarrierNames))]
    public void RefusesGeneratedHeadIdsInLaterMessageCarriers(string name)
    {
        var carry = Carriers.Single(carrier => carrier.Name == name).Carry;
        var prefix = Dense(
        [
            .. Opening(),
            User("human"),
            Request("prompt"),
            ..(name == "tool" ? StartedToolCall() : []),
        ]);
        var id = SystemId(Systems(Migrate(prefix))[0]);

        // 先确认这份前缀本身是合法的：一条普通消息能过。
        var ordinary = carry(Message("ordinary"));
        var control = Migrate(Dense([.. prefix, ordinary, .. Closing()]));
        Assert.Equal(
            name == "title"
                ? (SessionJsonValue)((SessionJsonObject)ordinary.Data).With("messageSeqs", V3.Arr(V3.Num(3)))
                : ordinary.Data,
            control.Events[^3].Data);
        AssertRoundTrip(control);

        // 再把生成出来的头 id 当作后续消息的 id → 拒。
        var colliding = Dense([.. prefix, carry(Message(id)), .. Closing()]);
        var failure = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => Migrate(colliding));
        Assert.Contains("source message id collides", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(13L)]
    public void MapsTheLastInheritedMarkerIndependentlyOfLaterLocalPromptInsertions(long? sourceCut)
    {
        var input = Dense(
        [
            .. Turn(1, "grandparent"),
            Row("session/end-seed", V3.Obj(("inherited", V3.Bool(true)))),
            .. Turn(2, "parent"),
            Row("session/end-seed", V3.Obj(("inherited", V3.Bool(true)))),
            .. Turn(3, "local"),
            Row("session/end-seed", V3.Obj()),
        ]);

        var target = Migrate(
            input,
            Header.With("isSeeded", V3.Bool(true)).With("parentSession", V3.Str("parent")),
            sourceCut);

        Assert.Equal(16L, target.InheritedEventCount);
        Assert.Equal(
            (SessionJsonValue[])
            [
                input[6].With("seq", V3.Num(8)),
                input[13].With("seq", V3.Num(16)),
                input[20].With("seq", V3.Num(24)),
            ],
            [.. target.Events.Where(@event => @event.Type == "session/end-seed")]);
        // 前三个系统消息落在继承区内，最后一个（本地提示词）落在外。
        Assert.Equal(
            [true, true, true, false],
            Systems(target).Select(@event => (long)((SessionJsonNumber)@event.Get("seq")!).Value < target.InheritedEventCount));
        V3.AssertSameRequests(
            [
                [Visible("system", "grandparent"), Visible("user", "user-1")],
                [Visible("system", "parent"), Visible("user", "user-1"), Visible("user", "user-2")],
                [Visible("system", "local"), Visible("user", "user-1"), Visible("user", "user-2"), Visible("user", "user-3")],
            ],
            V3.Requests(target.Events, 3));
        AssertRoundTrip(target);
    }

    [Fact]
    public void KeepsAZeroLengthInheritedPrefixWhenTheFirstStepAndAllGeneratedSystemsAreLocal()
    {
        var input = Dense(
        [
            Row("session/end-seed", V3.Obj(("inherited", V3.Bool(true)))),
            .. Turn(1, "local"),
        ]);

        var target = Migrate(
            input,
            Header.With("isSeeded", V3.Bool(true)).With("parentSession", V3.Str("parent")),
            0);

        Assert.Equal(0L, target.InheritedEventCount);
        V3.AssertSame([input[0]], [target.Events[0]]);
        Assert.Equal(
            (SessionJsonValue[])[V3.Num(3), V3.Num(5)],
            [.. Systems(target).Select(@event => @event.Get("seq")!)]);
        AssertRoundTrip(target);
    }

    [Fact]
    public void RemapsReferencesOnBothSidesOfAPromptInsertionWithoutReinterpretingSameSessionCapturesOrFramedTitleInput()
    {
        var capture = V3.Obj(
            ("sessionId", V3.Str("structural-regressions")),
            ("label", V3.Str("same-session")),
            ("capturedThroughSeq", V3.Num(2)),
            ("capturedFormatVersion", V3.Num(2)),
            ("compacted", V3.Bool(false)),
            ("originalMessages", V3.Num(1)),
            ("retainedMessages", V3.Num(1)),
            ("omittedMessages", V3.Num(0)),
            ("omittedBytes", V3.Num(0)),
            ("truncated", V3.Bool(false)),
            ("inputIndex", V3.Num(0)));
        var recalled = Message("capture").With("source", V3.Obj(
            ("kind", V3.Str("session-reference")),
            ("form", V3.Str("recall")),
            ("version", V3.Num(1)),
            ("references", V3.Arr(capture))));
        var titleInput = Message("title-input")
            .With("source", V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("dsh-session-title-llm"))))
            .With("content", V3.Arr(V3.Text(
                "Generate the session title from this JSON array of human messages:\n[{\"seq\":2,\"text\":\"a\"},{\"seq\":4,\"text\":\"b\"}]")));
        var input = Dense(
        [
            .. Opening(),
            User("a"),
            Request("prompt"),
            User("b"),
            Row("user/message", recalled, ("surfaceOp", V3.Str("append")), ("sourceEventSeqs", V3.Arr(V3.Num(2), V3.Num(4)))),
            Row("command/run", V3.Obj(
                ("commandId", V3.Str("command")),
                ("name", V3.Str("recall")),
                ("source", V3.Obj(("kind", V3.Str("user")))))),
            Row("command/done", V3.Obj(
                ("commandId", V3.Str("command")),
                ("kind", V3.Str("success")),
                ("sourceEventSeq", V3.Num(5)))),
            Row("session/title", V3.Obj(
                ("title", V3.Str("title")),
                ("messageSeqs", V3.Arr(V3.Num(2), V3.Num(4))),
                ("source", V3.Obj(("kind", V3.Str("fallback")))))),
            Row("session/title-llm-request", V3.Obj(
                ("titleProvider", V3.Str("mock")),
                ("messageSeqs", V3.Arr(V3.Num(2), V3.Num(4))),
                ("route", Config),
                ("system", V3.Str("title prompt")),
                ("messages", V3.Arr(titleInput)),
                ("maxTokens", V3.Num(20)))),
        ]);

        var target = Migrate(input);

        Assert.Equal(input[5].With("seq", V3.Num(7)).With("sourceEventSeqs", V3.Arr(V3.Num(3), V3.Num(6))), target.Events[7]);
        // 同会话的抓取坐标**不**重映射：那是"当年读到的坐标"，不是同一个坐标系。
        Assert.Equal(recalled, target.Events[7].Data);
        Assert.Equal(
            V3.Obj(("commandId", V3.Str("command")), ("kind", V3.Str("success")), ("sourceEventSeq", V3.Num(7))),
            target.Events[9].Data);
        Assert.Equal(
            V3.Obj(("title", V3.Str("title")), ("messageSeqs", V3.Arr(V3.Num(3), V3.Num(6))), ("source", V3.Obj(("kind", V3.Str("fallback"))))),
            target.Events[10].Data);
        Assert.Equal(
            V3.Obj(
                ("titleProvider", V3.Str("mock")),
                ("messageSeqs", V3.Arr(V3.Num(3), V3.Num(6))),
                ("route", Config),
                ("system", V3.Str("title prompt")),
                ("messages", V3.Arr(titleInput)),
                ("maxTokens", V3.Num(20))),
            target.Events[11].Data);
        AssertRoundTrip(target);
    }

    public static IEnumerable<object?[]> NestedCarrierNames =>
        Carriers.Where(carrier => carrier.Name is not ("assistant" or "tool"))
            .Select(carrier => new object?[] { carrier.Name });

    [Theory]
    [MemberData(nameof(NestedCarrierNames))]
    public void RefusesUnknownContentInMessageCarriersEvenWhenTheEventIsIgnorable(string name)
    {
        var carry = Carriers.Single(carrier => carrier.Name == name).Carry;
        var event_ = carry(Message("future").With("content", V3.Arr(V3.Obj(
            ("type", V3.Str("future-block")),
            ("sourceEventSeq", V3.Num(2))))));
        var input = Dense([.. Opening(), User("human"), event_.With("ignorable", V3.Bool(true))]);

        var failure = Assert.ThrowsAny<SessionFormatException>(() => Migrate(input));
        Assert.Contains("cannot safely transform unclassified message content", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AuditsNestedToolResultContentInsteadOfPreservingUnknownBlocksAsOpaqueToolJson()
    {
        static SessionFormatEvent Result(SessionJsonValue content) =>
            Row(
                "tool/result",
                V3.Obj(
                    ("turn", V3.Num(1)),
                    ("step", V3.Num(1)),
                    ("message", V3.Obj(
                        ("id", V3.Str("result")),
                        ("role", V3.Str("user")),
                        ("source", V3.Obj(("kind", V3.Str("tool")), ("callId", V3.Str("call")))),
                        ("content", V3.Arr(V3.Obj(
                            ("type", V3.Str("tool-result")),
                            ("toolCallId", V3.Str("call")),
                            ("content", content))))))),
                ("surfaceOp", V3.Str("append")),
                ("ignorable", V3.Bool(true)));

        List<SessionFormatEvent> prefix = [.. Opening(), Request("prompt"), .. StartedToolCall()];

        var ordinary = Result(V3.Arr(V3.Text("file contents")));
        var control = Migrate(Dense([.. prefix, ordinary, .. Closing()]));
        Assert.Equal(ordinary.Data, control.Events[^3].Data);
        AssertRoundTrip(control);

        var unknown = Result(V3.Arr(V3.Obj(("type", V3.Str("future-block")), ("sourceEventSeq", V3.Num(2)))));
        var failure = Assert.ThrowsAny<SessionFormatException>(
            () => Migrate(Dense([.. prefix, unknown, .. Closing()])));
        Assert.Contains("cannot safely transform unclassified message content", failure.Message, StringComparison.Ordinal);
    }

    /// <summary>一条生成出来的系统消息投影（序号取给定值，时间抄锚点）。</summary>
    private static SessionJsonObject SystemEvent(
        long seq,
        SessionFormatEvent anchor,
        long turn,
        long step,
        SessionJsonValue operation,
        SessionJsonValue? sources)
    {
        var projected = V3.Obj(
            ("seq", V3.Num(seq)),
            ("time", anchor.Get("time")!),
            ("turn", V3.Num(turn)),
            ("step", V3.Num(step)),
            ("surfaceOp", operation));
        return sources is null ? projected : projected.With("sourceEventSeqs", sources);
    }

    /// <summary>把一条生成出来的系统消息投影成"序号/时间/轮/步/表面操作/被遮住的是谁"。</summary>
    private static SessionJsonObject SystemEvent(SessionFormatEvent @event)
    {
        var data = (SessionJsonObject)@event.Data;
        var projected = V3.Obj(
            ("seq", @event.Get("seq")!),
            ("time", @event.Get("time")!),
            ("turn", data.Get("turn")!),
            ("step", data.Get("step")!),
            ("surfaceOp", @event.Get("surfaceOp")!));
        return @event.Get("sourceEventSeqs") is { } sources
            ? projected.With("sourceEventSeqs", sources)
            : projected;
    }

    private static void AssertRoundTrip(SessionFormatArtifact artifact)
    {
        var reopened = V3.RoundTrip(artifact);
        V3.AssertSameArtifact(artifact, reopened);
    }
}
