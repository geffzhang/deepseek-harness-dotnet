namespace Dsh.Session.Format.V2ToV3.Tests;

using System.Globalization;
using Dsh.Session.Format;

/// <summary>消息内容的准入：v2 宁可拒绝也不猜，v3 才认扩展原样保留（上游 <c>content-admission.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一份守的是"内容块的白名单是逐层的"。</b> 一条消息能装在九种载体里，每种载体
/// 各有自己的路径（<c>data.content</c>、<c>data.message.content[0].content</c>、
/// <c>data.summary</c>……），而每一层又可能再嵌一层 <c>tool-result</c>。只要哪一层的
/// 检查偷懒，未知块就会被当成"不透明 JSON"混过去——而那正是 v2 时代
/// <c>tools-code-mode</c> 把用户数据写坏的方式。
/// </para>
/// <para>
/// <b>诊断文案本身是判据：</b> 上游有的地方给的是**完整路径**（哪个载体、哪个数组元素、
/// 哪一层），有的地方只给"哪条事件的哪个字段"。照抄这两套口径，才知道拒绝发生在
/// 该发生的那一层。
/// </para>
/// </remarks>
public sealed class ContentAdmissionTests
{
    private static SessionFormatHeader Header => V3.SourceHeader(id: "content-admission");

    private static SessionJsonObject Text => V3.Text("input");

    private static SessionJsonObject Future => V3.Obj(
        ("type", V3.Str("future-content")),
        ("seq", V3.Num(987)),
        ("content", V3.Arr(V3.Text("opaque"))));

    private static SessionJsonObject UserMessage => V3.Obj(
        ("id", V3.Str("user")),
        ("role", V3.Str("user")),
        ("source", V3.Obj(("kind", V3.Str("user")))),
        ("content", V3.Arr(Text)));

    private static SessionJsonObject Model => V3.ModelSource();

    private static SessionJsonObject Dispatch => V3.Obj(
        ("rootCallId", V3.Str("root")),
        ("parentCallId", V3.Str("root")),
        ("subCallId", V3.Str("sub")),
        ("name", V3.Str("read")),
        ("arguments", V3.Obj()));

    /// <summary>上游这份的 <c>event()</c>：序号交给 <see cref="Migrate"/> 重排，时间恒为 1。</summary>
    private static SessionFormatEvent Event(string type, SessionJsonValue data, bool surface = false) =>
        V3.Event(type, 0, 1, data, surface ? [("surfaceOp", V3.Str("append"))] : []);

    private static SessionFormatEvent[] Opening =>
    [
        Event("turn/start", V3.Obj(("turn", V3.Num(1)))),
        Event("step/start", V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
        Event("user/message", UserMessage, surface: true),
    ];

    private static SessionFormatEvent[] Closing =>
    [
        Event("step/end", V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)))),
        Event("turn/end", V3.Obj(("turn", V3.Num(1)), ("reason", V3.Obj(("kind", V3.Str("completed")))))),
    ];

    /// <summary>上游 <c>migrate</c>：按数组下标重排序号，源切点显式给 0。</summary>
    private static SessionFormatArtifact Migrate(IReadOnlyList<SessionFormatEvent> rows) =>
        V3.MigrateIndexed(rows, Header, 0);

    private static SessionJsonObject Nested(SessionJsonValue content) =>
        V3.Obj(("type", V3.Str("tool-result")), ("toolCallId", V3.Str("nested")), ("content", content));

    /// <summary>一条消息本体（<c>{id, role, source, content}</c>）。</summary>
    private static SessionJsonObject OwnedMessage(
        string id,
        string role,
        SessionJsonObject source,
        SessionJsonValue content) =>
        V3.Obj(("id", V3.Str(id)), ("role", V3.Str(role)), ("source", source), ("content", content));

    /// <summary>上游 <c>chunk</c> 投影：一层 <c>{type:'chunk', time, chunk}</c>。</summary>
    private static SessionJsonObject Chunk(long time, SessionJsonObject chunk) =>
        V3.Obj(("type", V3.Str("chunk")), ("time", V3.Num(time)), ("chunk", chunk));

    /// <summary><c>block-start</c> 的紧凑串片段。</summary>
    private static SessionJsonObject BlockStart(long index, SessionJsonValue blockType) =>
        V3.Obj(("type", V3.Str("block-start")), ("index", V3.Num(index)), ("blockType", blockType));

    /// <summary><c>block-end</c> 的紧凑串片段。</summary>
    private static SessionJsonObject BlockEnd(long index, SessionJsonValue block) =>
        V3.Obj(("type", V3.Str("block-end")), ("index", V3.Num(index)), ("block", block));

    /// <summary>一格 <c>tool-call</c> 内容块。</summary>
    private static SessionJsonObject ToolCall(string id, string name, string arguments) => V3.Obj(
        ("type", V3.Str("tool-call")),
        ("id", V3.Str(id)),
        ("name", V3.Str(name)),
        ("arguments", V3.Str(arguments)));

    /// <summary>一条 <c>tool/result</c> 事件（自带 <c>tool-result</c> 块）。</summary>
    private static SessionFormatEvent ToolResultEvent(string callId, SessionJsonValue content, bool surface = true) =>
        Event(
            "tool/result",
            V3.Obj(
                ("turn", V3.Num(1)),
                ("step", V3.Num(1)),
                ("message", OwnedMessage(
                    "result",
                    "user",
                    V3.Obj(("kind", V3.Str("tool")), ("callId", V3.Str(callId))),
                    V3.Arr(V3.Obj(
                        ("type", V3.Str("tool-result")),
                        ("toolCallId", V3.Str(callId)),
                        ("content", content)))))),
            surface: surface);

    /// <summary>一条标题请求（<c>session/title-llm-request</c>）。</summary>
    private static SessionJsonObject TitleRequest(
        SessionJsonValue content,
        SessionJsonValue messageSeqs,
        long maxTokens) =>
        V3.Obj(
            ("titleProvider", V3.Str("mock")),
            ("messageSeqs", messageSeqs),
            ("route", V3.Obj(("provider", V3.Str("mock")), ("model", V3.Str("mock")))),
            ("system", V3.Str("title")),
            ("maxTokens", V3.Num(maxTokens)),
            ("messages", V3.Arr(OwnedMessage(
                "title",
                "user",
                V3.Obj(("kind", V3.Str("plugin")), ("plugin", V3.Str("dsh-session-title-llm"))),
                content))));

    /// <summary>一条 <c>tool/call</c> 事件。</summary>
    private static SessionFormatEvent ToolCallEvent(string callId, string name, string arguments) =>
        Event("tool/call", V3.Obj(
            ("turn", V3.Num(1)),
            ("step", V3.Num(1)),
            ("callId", V3.Str(callId)),
            ("name", V3.Str(name)),
            ("arguments", V3.Str(arguments))));

    /// <summary>上游 <c>assistant(type, stream, content)</c>。</summary>
    private static SessionFormatEvent Assistant(
        string type,
        SessionJsonValue stream,
        SessionJsonValue? content = null,
        SessionJsonObject? source = null)
    {
        var data = V3.Obj(
            ("turn", V3.Num(1)),
            ("step", V3.Num(1)),
            ("stream", stream));
        if (type == "assistant/message")
        {
            data = data.With("message", V3.Obj(
                ("id", V3.Str("assistant")),
                ("role", V3.Str("assistant")),
                ("source", source ?? Model),
                ("content", content ?? V3.Arr(Text))));
        }

        return Event(type, data, surface: type == "assistant/message");
    }

    private sealed record Carrier(string Type, string Path, long Seq, Func<SessionJsonValue, SessionFormatEvent[]> Rows);

    /// <summary>上游的 <c>carriers</c>：九种能装内容的载体，各自带"内容在第几条、哪条路径"。</summary>
    private static Carrier[] Carriers =>
    [
        new Carrier(
            "user/message",
            "data.content",
            3,
            content =>
            [
                Event("user/message", UserMessage.With("id", V3.Str("second")).With("content", content), surface: true),
            ]),
        new Carrier(
            "assistant/message",
            "data.message.content",
            3,
            content =>
            [
                Event(
                    "assistant/message",
                    V3.Obj(
                        ("turn", V3.Num(1)),
                        ("step", V3.Num(1)),
                        ("stream", V3.Arr()),
                        ("message", V3.Obj(
                            ("id", V3.Str("assistant")),
                            ("role", V3.Str("assistant")),
                            ("source", Model),
                            ("content", content)))),
                    surface: true),
            ]),
        new Carrier(
            "tool/result",
            "data.message.content[0].content",
            5,
            content =>
            [
                Assistant("assistant/message", V3.Arr(), V3.Arr(ToolCall("call", "read", "{}"))),
                ToolCallEvent("call", "read", "{}"),
                ToolResultEvent("call", content),
            ]),
        new Carrier(
            "agent/inbox/spliced",
            "data.inserted[0].content",
            3,
            content =>
            [
                Event("agent/inbox/spliced", V3.Obj(
                    ("target", V3.Str("next-turn")),
                    ("start", V3.Num(0)),
                    ("inserted", V3.Arr(UserMessage.With("id", V3.Str("inbox")).With("content", content))))),
            ]),
        new Carrier(
            "session/title-llm-request",
            "data.messages[0].content",
            3,
            content =>
            [
                Event("session/title-llm-request", TitleRequest(
                    content,
                    messageSeqs: V3.Arr(V3.Num(2)),
                    maxTokens: 987)),
            ]),
        new Carrier(
            "team/message/queued",
            "data.message.content",
            3,
            content =>
            [
                Event("team/message/queued", V3.Obj(
                    ("version", V3.Num(1)),
                    ("teamId", V3.Str("team")),
                    ("message", V3.Obj(
                        ("id", V3.Str("queued")),
                        ("senderId", V3.Str("lead")),
                        ("senderName", V3.Str("lead")),
                        ("targetId", V3.Str("worker")),
                        ("delivery", V3.Str("quiet")),
                        ("content", content))))),
            ]),
        .. new[] { "summary", "rawOutput" }.Select(slot => new Carrier(
            "compaction/summary",
            "data." + slot,
            4,
            content =>
            [
                Event("compaction/start", V3.Obj(("compactionId", V3.Str("compact")), ("turn", V3.Num(1)))),
                Event("compaction/summary", V3.Obj(
                    ("compactionId", V3.Str("compact")),
                    ("provider", V3.Str("mock")),
                    ("model", V3.Str("mock")),
                    ("summary", V3.Arr(Text)),
                    (slot, content),
                    ("shadowedRange", V3.Obj(("start", V3.Num(2)), ("end", V3.Num(2)))),
                    ("shadowedSeqs", V3.Arr(V3.Num(2))),
                    ("shadowedTokenCount", V3.Num(987)))),
                Event("compaction/end", V3.Obj(("compactionId", V3.Str("compact")), ("turn", V3.Num(1)))),
            ])),
        new Carrier(
            "tool/code-dispatch",
            "data.content",
            4,
            content =>
            [
                Event("tool/code-dispatch-start", Dispatch),
                Event("tool/code-dispatch", Dispatch.With("content", content).With("isError", V3.Bool(false))),
            ]),
    ];

    /// <summary>九种载体（上游 <c>carriers</c> 的长度）。</summary>
    private const int CarrierCount = 9;

    /// <summary>证据块：v2 时代就认识的全部消息内容种类。</summary>
    private static SessionJsonObject[] Admitted =>
    [
        Text,
        V3.Obj(("type", V3.Str("reasoning")), ("text", V3.Str(string.Empty))),
        V3.Obj(
            ("type", V3.Str("image")),
            ("attachment", V3.Obj(
                ("attachmentId", V3.Str("image")),
                ("mediaType", V3.Str("image/png")),
                ("bytes", V3.Num(987)),
                ("width", V3.Num(1)),
                ("height", V3.Num(2)),
                ("name", V3.Str(string.Empty)),
                ("originalDimensions", V3.Obj(("width", V3.Num(3)), ("height", V3.Num(4))))))),
        V3.Obj(
            ("type", V3.Str("file")),
            ("attachment", V3.Obj(
                ("attachmentId", V3.Str("file")),
                ("name", V3.Str(string.Empty)),
                ("bytes", V3.Num(987))))),
        V3.Obj(
            ("type", V3.Str("tool-call")),
            ("id", V3.Str("opaque-call")),
            ("name", V3.Str("read")),
            ("arguments", V3.Str("{\"type\":\"future-content\",\"seq\":987}"))),
        Nested(V3.Arr(Text)).With("isError", V3.Bool(false)),
    ];

    private static (SessionJsonObject Block, string Kind)[] Malformed =>
    [
        (V3.Obj(("type", V3.Str("text")), ("text", V3.Num(12))), "text"),
        (V3.Obj(("type", V3.Str("reasoning")), ("text", V3.Str("ok")), ("extra", V3.Bool(true))), "reasoning"),
        (V3.Obj(("type", V3.Str("image")), ("attachment", V3.Obj())), "image"),
        (V3.Obj(
            ("type", V3.Str("file")),
            ("attachment", V3.Obj(("attachmentId", V3.Str("file")), ("name", V3.Str("file")), ("bytes", V3.Num(-1))))), "file"),
        (V3.Obj(
            ("type", V3.Str("tool-call")),
            ("id", V3.Str(string.Empty)),
            ("name", V3.Str("read")),
            ("arguments", V3.Str("{}"))), "tool-call"),
        (V3.Obj(("type", V3.Str("tool-result")), ("toolCallId", V3.Str(string.Empty)), ("content", V3.Arr())), "tool-result"),
        (V3.Obj(("type", V3.Str("tool-result")), ("toolCallId", V3.Str("call")), ("content", V3.Null)), "tool-result"),
    ];

    /// <summary>经目录从某一代物理头读进来（上游 <c>catalog</c>）。</summary>
    private static SessionFormatArtifact ThroughCatalog(
        IReadOnlyList<SessionFormatEvent> rows,
        long version,
        SessionFormatValidation validation = SessionFormatValidation.Current)
    {
        // 上游 `catalog()` 也是按下标重排序号的：喂进去的行不必自带正确的 seq。
        var dense = new SessionFormatEvent[rows.Count];
        for (var index = 0; index < rows.Count; index++)
        {
            dense[index] = rows[index].With("seq", V3.Num(index));
        }

        return V3.Reopen(dense, Physical(version), validation);
    }

    /// <summary>某一代的物理头。</summary>
    /// <remarks>
    /// 0/1 那两代还没有 <c>isSeeded</c>：上游写的是
    /// <c>{ type, version, id, createdAt, delegationDepth }</c>，v3 才把整个逻辑头摊进去。
    /// </remarks>
    private static SessionJsonObject Physical(long version) => version == 3
        ? V3.PhysicalV3Header(id: "content-admission")
        : V3.Obj(
            ("type", V3.Str("session")),
            ("version", V3.Num(version)),
            ("id", V3.Str("content-admission")),
            ("createdAt", V3.Num(1)),
            ("delegationDepth", V3.Num(0)));

    private static string At(long value) => value.ToString(CultureInfo.InvariantCulture);

    [Fact]
    public void PreservesOpaqueJsonSerializedArgumentsCompactRunsAndNonContentCountersExactly()
    {
        var opaque = Future
            .With("blockType", V3.Str("future-content"))
            .With("block", Future)
            .With("blocks", V3.Arr(Future))
            .With("summary", V3.Arr(Future))
            .With("message", V3.Obj(("content", V3.Arr(Future))));
        var serialized = SessionJsonText.Render(opaque);
        var replayState = V3.Obj(("response", opaque), ("blocks", V3.Arr(opaque, opaque)));
        var stream = V3.Arr(
            V3.Obj(
                ("type", V3.Str("text-chunks")),
                ("time0", V3.Num(1)),
                ("index", V3.Num(0)),
                ("dt", V3.Arr(V3.Num(0))),
                ("texts", V3.Arr(V3.Str(serialized), V3.Str(string.Empty)))),
            V3.Obj(
                ("type", V3.Str("tool-call-chunks")),
                ("time0", V3.Num(1)),
                ("index", V3.Num(1)),
                ("id", V3.Str("opaque-call")),
                ("name", V3.Str("read")),
                ("dt", V3.Arr()),
                ("args", V3.Arr(V3.Str(serialized)))),
            V3.Obj(
                ("type", V3.Str("chunk")),
                ("time", V3.Num(1)),
                ("chunk", V3.Obj(
                    ("type", V3.Str("finish")),
                    ("reason", V3.Obj(("kind", V3.Str("tool-calls")))),
                    ("replayState", replayState)))));
        var nestedDispatch = Dispatch.With("arguments", opaque);
        SessionFormatEvent[] input =
        [
            .. Opening,
            Event("tool/code-dispatch-start", nestedDispatch),
            Event("tool/code-dispatch", nestedDispatch.With("content", V3.Arr(Text)).With("isError", V3.Bool(false))),
            Assistant(
                "assistant/message",
                stream,
                V3.Arr(
                    V3.Obj(("type", V3.Str("text")), ("text", V3.Str(serialized))),
                    ToolCall("opaque-call", "read", serialized)),
                Model.With("replayState", replayState)),
            ToolCallEvent("opaque-call", "read", serialized),
            ToolResultEvent("opaque-call", V3.Arr(Text)),
            .. Closing,
        ];

        var output = Migrate(input);

        Assert.Same(output, V3.Restore(output));
        // 改名只改类型，载荷一个字节都不动（不透明块、序列化参数、紧凑串、复放状态全在内）。
        Assert.Equal(
            (SessionJsonValue[])[.. input[3..6].Select(row => row.Data)],
            [.. output.Events
                .Where(row => row.Type is "tool/ptc-dispatch-start" or "tool/ptc-dispatch" or "assistant/message")
                .Select(row => row.Data)]);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    public void RoutesHistoricalQueuedContentThroughV2Admission(long version)
    {
        var carrier = Carriers[5];
        Assert.Equal("team/message/queued", carrier.Type);
        var good = carrier.Rows(V3.Arr(Text));
        Assert.Equal(3L, ThroughCatalog([.. Opening, .. good, .. Closing], version).Header.Version);

        var bad = carrier.Rows(V3.Arr(Nested(V3.Arr(Future))));
        var failure = Assert.ThrowsAny<SessionFormatException>(
            () => ThroughCatalog([.. Opening, .. bad, .. Closing], version));
        Assert.Contains(
            "format v2 team/message/queued at seq 3 data.message.content[0].content[0]",
            failure.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    public void RoutesHistoricalChunkStartsAndEndsThroughV2Admission(long version)
    {
        foreach (var chunk in (SessionJsonObject[])
        [
            V3.Obj(("type", V3.Str("block-start")), ("index", V3.Num(987)), ("blockType", V3.Str("text"))),
            V3.Obj(("type", V3.Str("block-end")), ("index", V3.Num(987)), ("block", Text)),
        ])
        {
            var good = Event("assistant/chunk", V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)), ("chunk", chunk)));
            Assert.Equal(3L, ThroughCatalog([.. Opening, good], version).Header.Version);
        }

        foreach (var chunk in (SessionJsonObject[])
        [
            V3.Obj(("type", V3.Str("block-start")), ("index", V3.Num(987)), ("blockType", V3.Str("future-content"))),
            V3.Obj(("type", V3.Str("block-end")), ("index", V3.Num(987)), ("block", Nested(V3.Arr(Future)))),
        ])
        {
            // 单条 `assistant/chunk` 在 v2 行格式里就是一段 `assistant/attempt` 的紧凑串。
            var bad = Event("assistant/chunk", V3.Obj(("turn", V3.Num(1)), ("step", V3.Num(1)), ("chunk", chunk)));
            var failure = Assert.ThrowsAny<SessionFormatException>(() => ThroughCatalog([.. Opening, bad], version));
            Assert.Contains("format v2 assistant/attempt at seq 3 data.stream[0].chunk", failure.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(SessionFormatValidation.Current)]
    [InlineData(SessionFormatValidation.Transformed)]
    public void KeepsNativeV3ExtensionAcceptanceInContentAndRawStreamRecords(SessionFormatValidation validation)
    {
        var migrated = Migrate([.. Opening, .. Closing]);
        var body = migrated.Events.Take(migrated.Events.Count - 2).ToArray();
        SessionFormatEvent[] extensionRows =
        [
            Event(
                "user/message",
                UserMessage.With("id", V3.Str("extension")).With("content", V3.Arr(Future, Nested(V3.Arr(Future)))),
                surface: true),
            .. Carriers[5].Rows(V3.Arr(Future)),
            Assistant("assistant/message", V3.Arr(Chunk(987, BlockEnd(987, Future)))),
            Assistant("assistant/attempt", V3.Arr(Chunk(987, BlockStart(987, V3.Str("future-content"))))),
        ];

        var output = ThroughCatalog([.. body, .. extensionRows, .. Closing], 3, validation);

        // v3 原生读法认得未来块 → 不拒绝、不改写（只有 v2 迁入侧才拒）。
        Assert.Equal(
            (SessionJsonValue[])[.. extensionRows.Select(row => row.Data)],
            [.. output.Events.Skip(body.Length).Take(extensionRows.Length).Select(row => row.Data)]);
    }

    public static IEnumerable<object?[]> CarrierIndexes =>
        Enumerable.Range(0, CarrierCount).Select(index => new object?[] { index });

    public static IEnumerable<object?[]> NonTitleCarrierIndexes =>
        Enumerable.Range(0, CarrierCount)
            .Where(index => Carriers[index].Type != "session/title-llm-request")
            .Select(index => new object?[] { index });

    public static IEnumerable<object?[]> MalformedCarrierCases =>
        from carrier in Enumerable.Range(0, CarrierCount)
        from block in Enumerable.Range(0, 7)
        select new object?[] { carrier, block };

    public static IEnumerable<object?[]> MalformedArrayCases =>
        from carrier in Enumerable.Range(0, CarrierCount)
        from shape in Enumerable.Range(0, 5)
        select new object?[] { carrier, shape };

    public static IEnumerable<object?[]> UnknownKindCases =>
        from carrier in Enumerable.Range(0, CarrierCount)
        from deep in new[] { false, true }
        select new object?[] { carrier, deep };

    public static IEnumerable<object?[]> AssistantTypeAndIndex =>
        from type in new[] { "assistant/message", "assistant/attempt" }
        from index in Enumerable.Range(0, 7)
        select new object?[] { type, index };

    public static IEnumerable<object?[]> AssistantTypeAndFour =>
        from type in new[] { "assistant/message", "assistant/attempt" }
        from index in Enumerable.Range(0, 4)
        select new object?[] { type, index };

    public static IEnumerable<object?[]> AssistantTypeAndSix =>
        from type in new[] { "assistant/message", "assistant/attempt" }
        from index in Enumerable.Range(0, 6)
        select new object?[] { type, index };

    public static IEnumerable<object?[]> AssistantTypeAndTwo =>
        from type in new[] { "assistant/message", "assistant/attempt" }
        from deep in new[] { false, true }
        select new object?[] { type, deep };

    [Theory]
    [MemberData(nameof(NonTitleCarrierIndexes))]
    public void AcceptsEmptyContentArrays(int index)
    {
        var carrier = Carriers[index];
        var output = Migrate([.. Opening, .. carrier.Rows(V3.Arr()), .. Closing]);

        Assert.Same(output, V3.Restore(output));
    }

    [Theory]
    [MemberData(nameof(CarrierIndexes))]
    public void AcceptsValidHistoricalContent(int index)
    {
        var carrier = Carriers[index];
        var output = Migrate([.. Opening, .. carrier.Rows(V3.Arr(Text)), .. Closing]);

        Assert.Same(output, V3.Restore(output));
    }

    [Theory]
    [MemberData(nameof(CarrierIndexes))]
    public void PreservesValidContentWithoutMutatingTheCarrier(int index)
    {
        var carrier = Carriers[index];
        // 标题请求的关系校验只收单个文本块；其余载体要把"工具广告必须有结果"这条满足掉。
        var content = carrier.Type == "session/title-llm-request"
            ? V3.Arr(Text)
            : V3.Arr([Nested(V3.Arr(Admitted)), .. Admitted.Where(block => (block.Get("type") as SessionJsonString)?.Value != "tool-call")]);
        SessionFormatEvent[] input = [.. Opening, .. carrier.Rows(content), .. Closing];

        var output = Migrate(input);

        Assert.Same(output, V3.Restore(output));
        var migratedType = carrier.Type == "tool/code-dispatch" ? "tool/ptc-dispatch" : carrier.Type;
        var migrated = output.Events.Single(row => row.Type == migratedType && row.Seq == carrier.Seq + 1);
        var source = (SessionJsonObject)input[carrier.Seq].Data;
        Assert.Equal(
            carrier.Type switch
            {
                // 压缩摘要与标题请求**顺带**重映射引用坐标；其余载体的载荷应当逐字相同。
                "compaction/summary" => (SessionJsonValue)source
                    .With("shadowedRange", V3.Obj(("start", V3.Num(3)), ("end", V3.Num(3))))
                    .With("shadowedSeqs", V3.Arr(V3.Num(3))),
                "session/title-llm-request" => source.With("messageSeqs", V3.Arr(V3.Num(3))),
                _ => source,
            },
            migrated.Data);
    }

    [Theory]
    [MemberData(nameof(MalformedCarrierCases))]
    public void RejectsMalformedBlocksInMessageCarriers(int carrierIndex, int blockIndex)
    {
        var carrier = Carriers[carrierIndex];
        var (block, kind) = Malformed[blockIndex];
        SessionFormatEvent[] input = [.. Opening, .. carrier.Rows(V3.Arr(Nested(V3.Arr(block)))), .. Closing];

        var failure = Assert.ThrowsAny<SessionFormatException>(() => Migrate(input));
        Assert.Contains(
            "format v2 " + carrier.Type + " at seq " + At(carrier.Seq) + " " + carrier.Path + "[0].content[0]",
            failure.Message,
            StringComparison.Ordinal);
        Assert.Contains("kind \"" + kind + "\"", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(MalformedArrayCases))]
    public void RejectsMalformedContentArraysInMessageCarriers(int carrierIndex, int shape)
    {
        var carrier = Carriers[carrierIndex];
        SessionJsonValue[] arrays =
        [
            V3.Null,
            V3.Bool(false),
            V3.Obj(),
            V3.Arr(V3.Null),
            V3.Arr(Nested(V3.Null)),
        ];
        SessionFormatEvent[] input = [.. Opening, .. carrier.Rows(arrays[shape]), .. Closing];

        var failure = Assert.ThrowsAny<SessionFormatException>(() => Migrate(input));
        Assert.Contains(
            "format v2 " + carrier.Type + " at seq " + At(carrier.Seq) + " " + carrier.Path,
            failure.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(UnknownKindCases))]
    public void RejectsUnknownKindsInMessageCarriers(int carrierIndex, bool deep)
    {
        var carrier = Carriers[carrierIndex];
        var content = deep
            ? V3.Arr(Text, Nested(V3.Arr(Text, Nested(V3.Arr(Future)))))
            : V3.Arr(Future);
        var path = carrier.Path + (deep ? "[1].content[1].content[0]" : "[0]");
        SessionFormatEvent[] input = [.. Opening, .. carrier.Rows(content), .. Closing];

        var failure = Assert.ThrowsAny<SessionFormatException>(() => Migrate(input));
        Assert.Contains(
            "format v2 " + carrier.Type + " at seq " + At(carrier.Seq) + " " + path
                + ": cannot safely transform unclassified message content kind \"future-content\"",
            failure.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(AssistantTypeAndIndex))]
    public void RejectsMalformedRawBlockEndsInAssistantStreams(string type, int index)
    {
        var (block, kind) = Malformed[index];
        var stream = V3.Arr(Chunk(4, BlockEnd(987, Nested(V3.Arr(block)))));

        var failure = Assert.ThrowsAny<SessionFormatException>(() => Migrate([.. Opening, Assistant(type, stream)]));
        Assert.Contains(
            "format v2 " + type + " at seq 3 data.stream[0].chunk.block.content[0]",
            failure.Message,
            StringComparison.Ordinal);
        Assert.Contains("kind \"" + kind + "\"", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(AssistantTypeAndFour))]
    public void RejectsMissingOrMalformedBlockStartKinds(string type, int index)
    {
        var chunk = index switch
        {
            0 => V3.Obj(("type", V3.Str("block-start")), ("index", V3.Num(987))),
            1 => V3.Obj(("type", V3.Str("block-start")), ("index", V3.Num(987)), ("blockType", V3.Null)),
            2 => V3.Obj(("type", V3.Str("block-start")), ("index", V3.Num(987)), ("blockType", V3.Num(1))),
            _ => V3.Obj(("type", V3.Str("block-start")), ("index", V3.Num(987)), ("blockType", V3.Str(string.Empty))),
        };
        var stream = V3.Arr(Chunk(4, chunk));

        var failure = Assert.ThrowsAny<SessionFormatException>(() => Migrate([.. Opening, Assistant(type, stream)]));
        Assert.Contains(
            "format v2 " + type + " at seq 3 data.stream[0].chunk.blockType: cannot safely transform unclassified message content kind",
            failure.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(AssistantTypeAndSix))]
    public void NarrowsOwnedDurableStreamContainers(string type, int index)
    {
        SessionJsonValue[] streams =
        [
            V3.Null,
            V3.Obj(),
            V3.Arr(V3.Null),
            V3.Arr(V3.Obj(("type", V3.Str("chunk")))),
            V3.Arr(V3.Obj(("type", V3.Str("chunk")), ("chunk", V3.Arr()))),
            V3.Arr(V3.Obj(("type", V3.Str("chunk")), ("chunk", V3.Obj(("type", V3.Str("block-end")))))),
        ];

        var failure = Assert.ThrowsAny<SessionFormatException>(() => Migrate([.. Opening, Assistant(type, streams[index])]));
        Assert.Contains("format v2 " + type + " at seq 3 data.stream", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(AssistantTypeAndSix))]
    public void PreservesAdmittedRawBlockKinds(string type, int index)
    {
        var block = Admitted[index];
        var blockType = (SessionJsonString)block.Get("type")!;
        var stream = V3.Arr(Chunk(4, BlockStart(987, blockType)), Chunk(5, BlockEnd(987, block)));
        // 一条带工具广告的助手消息必须给出结果，否则关系层不认。
        SessionFormatEvent[] settled = type == "assistant/message" && blockType.Value == "tool-call"
            ?
            [
                ToolCallEvent("opaque-call", "read", "{\"type\":\"future-content\",\"seq\":987}"),
                ToolResultEvent("opaque-call", V3.Arr(Text)),
            ]
            : [];
        SessionFormatEvent[] input = [.. Opening, Assistant(type, stream, V3.Arr(block)), .. settled, .. Closing];

        var output = Migrate(input);

        Assert.Same(output, V3.Restore(output));
        Assert.Equal(input[3].Data, output.Events.Single(row => row.Type == type).Data);
    }

    [Theory]
    [InlineData("assistant/message")]
    [InlineData("assistant/attempt")]
    public void AcceptsHistoricalRawBlockChunks(string type)
    {
        var stream = V3.Arr(Chunk(4, BlockStart(987, V3.Str("text"))), Chunk(5, BlockEnd(987, Text)));
        var output = Migrate([.. Opening, Assistant(type, stream), .. Closing]);

        Assert.Same(output, V3.Restore(output));
    }

    [Theory]
    [MemberData(nameof(AssistantTypeAndTwo))]
    public void RejectsRawBlockEndUnknownKinds(string type, bool deep)
    {
        var block = deep ? Nested(V3.Arr(Future)) : Future;
        var path = "data.stream[0].chunk.block" + (deep ? ".content[0]" : string.Empty);
        var stream = V3.Arr(Chunk(4, BlockEnd(987, block)));

        var failure = Assert.ThrowsAny<SessionFormatException>(
            () => Migrate([.. Opening, Assistant(type, stream), .. Closing]));
        Assert.Contains(
            "format v2 " + type + " at seq 3 " + path + ": cannot safely transform unclassified message content kind \"future-content\"",
            failure.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("assistant/message")]
    [InlineData("assistant/attempt")]
    public void RejectsRawBlockStartUnknownKindWithoutAnEnd(string type)
    {
        var stream = V3.Arr(Chunk(4, BlockStart(987, V3.Str("future-content"))));

        var failure = Assert.ThrowsAny<SessionFormatException>(() => Migrate([.. Opening, Assistant(type, stream)]));
        Assert.Contains(
            "format v2 " + type + " at seq 3 data.stream[0].chunk.blockType: cannot safely transform unclassified message content kind \"future-content\"",
            failure.Message,
            StringComparison.Ordinal);
    }
}
