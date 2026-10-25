namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>v4 的 developer 消息与延迟加载的工具定义（上游 <c>developer.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一批讲的是"两组键必须成对出现"。</b> <c>headerSeq</c> 与 <c>tool-addition</c> 是一对
/// （有新增工具才引用请求头，只有删除则必须不带）；<c>role:'developer'</c> 与
/// <c>type:'developer/message'</c> 是一对（角色与事件类型互相自证）。两条都不是"顺手补一个
/// 默认值"能糊过去的：补了默认值，日志里就再也分不出"写方漏了"和"写方就是这么写的"。
/// </para>
/// <para>
/// <b>上游这条 spec 全程只用 <c>codec</c> / <c>assertV4RowAdmission</c> /
/// <c>restoreReleasedV4Artifact</c>，不依赖会话格式目录</b>，所以这里是逐条对译，没有替代通道。
/// </para>
/// </remarks>
public sealed class DeveloperTests
{
    private static SessionFormatHeader Header => V4.Header(id: "developer", createdAt: 1);

    private static SessionJsonObject Message => V4.O("""
        {"id":"developer-1","role":"developer","source":{"kind":"tool-registry"},
         "content":[{"type":"tool-addition","toolName":"search"},{"type":"tool-removal","toolName":"old"}]}
        """);

    private static SessionJsonObject RequestData => V4.O("""
        {"reason":"initial","header":{"config":{"provider":"test","model":"test"},
         "tools":[{"name":"search","description":"Search","parameters":{},"deferLoading":true}]}}
        """);

    private static SessionFormatEvent Turn => V4.Event("turn/start", 0, 1, V4.O("""{"turn":1}"""));

    private static SessionFormatEvent Step => V4.Event("step/start", 1, 2, V4.O("""{"turn":1,"step":1}"""));

    private static SessionFormatEvent Request(SessionJsonObject? data = null) =>
        V4.Event("request/header", 2, 3, data ?? RequestData);

    private static SessionFormatEvent Developer() => V4.Event(
        "developer/message",
        3,
        4,
        V4.Obj(
            ("turn", V4.Num(1)),
            ("step", V4.Num(1)),
            ("headerSeq", V4.Num(2)),
            ("message", Message)),
        V4.Append());

    private static SessionFormatEvent[] Events() =>
    [
        Turn,
        Step,
        Request(),
        Developer(),
        V4.Event("step/end", 4, 5, V4.O("""{"turn":1,"step":1}""")),
        V4.Event("turn/end", 5, 6, V4.O("""{"turn":1,"reason":{"kind":"completed"}}""")),
    ];

    private static SessionFormatEvent DeveloperData(SessionJsonObject data) =>
        V4.Event("developer/message", 3, 4, data, V4.Append());

    private static SessionFormatEvent DeveloperRow(string dataJson) => DeveloperData(V4.O(
        dataJson.Replace("@message@", SessionJsonText.Render(Message), StringComparison.Ordinal)));

    private static SessionFormatEvent MessageRow(SessionJsonObject message) => DeveloperData(V4.Obj(
        ("turn", V4.Num(1)),
        ("step", V4.Num(1)),
        ("headerSeq", V4.Num(2)),
        ("message", message)));

    private static SessionFormatEvent[] RoundTrip(IReadOnlyList<SessionFormatEvent> input)
    {
        var codec = ReleasedV4SessionFormatCodec.Instance;
        var collector = new SessionFormatEventCollector();
        var decoder = codec.CreateDecoder(codec.EncodeHeader(Header, 0), SessionFormatRecovery.Strict);
        foreach (var @event in input)
        {
            decoder.DecodeRow(codec.EncodeEvent(@event), collector);
        }

        decoder.Finish(collector);
        return [.. collector.Values];
    }

    private static SessionFormatArtifact Restore(
        IReadOnlyList<SessionFormatEvent> events,
        IReadOnlySet<string>? known = null,
        SessionFormatHeader? header = null,
        long inherited = 0) =>
        ReleasedV4Validation.RestoreReleasedV4Artifact(
            V4.Artifact(events, header ?? Header, inherited),
            known ?? V4.TypesOf(events));

    [Fact]
    public void RoundTripsNativeMessagesAndDeferredSchemasWithoutRewritingNativePayloads()
    {
        var input = Events();
        Assert.Equal(SessionJsonText.Render(V4.Arr(input)), SessionJsonText.Render(V4.Arr(RoundTrip(input))));
        var artifact = V4.Artifact(input);
        Assert.Same(artifact, ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, V4.TypesOf(input)));
    }

    [Fact]
    public void PreservesAdditionalJsonFieldsInDeveloperDataMessagesSourcesAndBlocks()
    {
        var input = Events();
        input[3] = DeveloperData(V4.O("""
            {"turn":1,"step":1,"headerSeq":2,"metadata":{"future":true},
             "message":{"id":"developer-1","role":"developer","metadata":["retained"],
              "source":{"kind":"tool-registry","future":1},
              "content":[{"type":"tool-addition","toolName":"search","future":true},
                         {"type":"tool-removal","toolName":"old","future":true}]}}
            """));
        input[2] = Request(V4.O("""
            {"reason":"initial","header":{"config":{"provider":"test","model":"test"},
             "tools":[{"name":"search","description":"Search","parameters":{},"deferLoading":true,"future":{"retained":true}}]}}
            """));
        Assert.Equal(SessionJsonText.Render(V4.Arr(input)), SessionJsonText.Render(V4.Arr(RoundTrip(input))));
        var artifact = V4.Artifact(input);
        Assert.Same(artifact, ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, V4.TypesOf(input)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("\"\"")]
    [InlineData("1")]
    public void RejectsAMalformedAdditionName(string? toolName)
    {
        var row = MessageRow(Message.With("content", V4.Arr(toolName is null
            ? V4.O("""{"type":"tool-addition"}""")
            : V4.O("""{"type":"tool-addition","toolName":@name@}""".Replace("@name@", toolName, StringComparison.Ordinal)))));
        var encoded = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.Instance.EncodeEvent(row));
        Assert.Contains("nonempty toolName", encoded.Message, StringComparison.Ordinal);
        var admitted = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(row));
        Assert.Contains("nonempty toolName", admitted.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesAnInlineDefinitionEvenWhenAHeaderAndNameArePresent()
    {
        var row = MessageRow(Message.With("content", V4.Arr(V4.O(
            """{"type":"tool-addition","toolName":"search","tool":{"name":"search","description":"Duplicate","parameters":{}}}"""))));
        var encoded = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.Instance.EncodeEvent(row));
        Assert.Contains("omit inline tool definitions", encoded.Message, StringComparison.Ordinal);
        var admitted = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(row));
        Assert.Contains("omit inline tool definitions", admitted.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("-1")]
    [InlineData("-0")]
    [InlineData("1.5")]
    [InlineData("\"2\"")]
    public void RejectsAnAbsentOrInvalidAdditionHeaderSequence(string? headerSeq)
    {
        if (headerSeq == "-0")
        {
            // 上游是走到 headerSeq 校验才拒掉负零；本仓的值模型在**构造期**就拒（`C123`：
            // 无损 JSON 的拒绝条件被闭类型吸收）。结果同样是"这条记录进不来"，所以这里
            // 断言的是同一个结局，只是它发生在更早的一步。
            var negativeZero = Assert.ThrowsAny<Exception>(() => DeveloperRow("""
                {"turn":1,"step":1,"message":@message@,"headerSeq":-0}
                """));
            Assert.Contains("negative zero", negativeZero.Message, StringComparison.Ordinal);
            return;
        }

        var row = DeveloperRow(headerSeq is null
            ? """{"turn":1,"step":1,"message":@message@}"""
            : """{"turn":1,"step":1,"message":@message@,"headerSeq":@hdr@}"""
                .Replace("@hdr@", headerSeq, StringComparison.Ordinal));
        var encoded = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.Instance.EncodeEvent(row));
        Assert.Contains("headerSeq", encoded.Message, StringComparison.Ordinal);
        var admitted = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(row));
        Assert.Contains("headerSeq", admitted.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RequiresRemovalOnlyMessagesToOmitTheHeaderSequence()
    {
        var row = MessageRow(Message.With("content", V4.Arr(V4.O(
            """{"type":"tool-removal","toolName":"search"}"""))));
        var error = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.Instance.EncodeEvent(row));
        Assert.Contains("omit headerSeq", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(50)]
    public void RefusesANonHeaderOrNonEarlierSchemaReference(int headerSeq)
    {
        var input = Events();
        input[3] = DeveloperData(V4.Obj(
            ("turn", V4.Num(1)),
            ("step", V4.Num(1)),
            ("headerSeq", V4.Num(headerSeq)),
            ("message", Message)));
        var error = Assert.ThrowsAny<Exception>(() => Restore(input));
        Assert.Contains("headerSeq", error.Message, StringComparison.Ordinal);
        Assert.Contains("earlier", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesMissingOrAmbiguousNamesInTheReferencedHeader()
    {
        var tools = new SessionJsonValue?[]
        {
            null,
            V4.Arr(V4.Null),
            V4.Arr(V4.O("""{"name":"different","description":"","parameters":{}}""")),
            V4.Arr(
                V4.O("""{"name":"search","description":"First","parameters":{}}"""),
                V4.O("""{"name":"search","description":"Second","parameters":{}}""")),
        };
        foreach (var entries in tools)
        {
            var header = V4.Obj(
                ("config", V4.Obj(("provider", V4.Str("test")), ("model", V4.Str("test")))));
            if (entries is not null)
            {
                header = header.With("tools", entries);
            }

            var input = Events();
            input[2] = Request(V4.Obj(("reason", V4.Str("initial")), ("header", header)));
            var error = Assert.ThrowsAny<Exception>(() => Restore(input));
            Assert.Contains("exactly one tool", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RefusesAnIncompleteReferencedDefinition()
    {
        var tools = new[]{"""{"name":"search"}""","""{"name":"search","description":null,"parameters":{}}""",
            """{"name":"search","description":"","parameters":[]}""","""{"name":"search","description":"","parameters":null}"""};
        foreach (var tool in tools)
        {
            var input = Events();
            input[2] = Request(V4.O("""
                {"reason":"initial","header":{"config":{"provider":"test","model":"test"},"tools":[@tool@]}}
                """.Replace("@tool@", tool, StringComparison.Ordinal)));
            var error = Assert.ThrowsAny<Exception>(() => Restore(input));
            Assert.Contains("complete tool definition", error.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("data")]
    public void DoesNotInterpretAnUnknownIgnorableHeaderReferencedByAKnownDeveloperEvent(string payload)
    {
        var input = Events();
        input[2] = V4.Event(
            "request/header",
            2,
            3,
            payload == "null" ? V4.Null : RequestData,
            ("ignorable", V4.Bool(true)));
        var known = V4.TypesOf(input);
        known.Remove("request/header");
        var error = Assert.ThrowsAny<Exception>(() => Restore(input, known));
        Assert.Contains("known request/header", error.Message, StringComparison.Ordinal);

        input[3] = V4.Event(
            "developer/message",
            3,
            4,
            V4.Obj(("opaque", V4.Bool(true)), ("headerSeq", V4.Obj(("future", V4.Bool(true))))),
            ("ignorable", V4.Bool(true)),
            ("surfaceOp", V4.Obj(("future", V4.Bool(true)))));
        known.Remove("developer/message");
        var artifact = V4.Artifact(input, Header, 0);
        Assert.Same(artifact, ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, known));
    }

    [Fact]
    public void KeepsHistoricalSchemaReferencesWhenCompactionShadowsTheirDeveloperNodes()
    {
        var head = Events();
        var input = head.Take(4)
            .Append(V4.Event("compaction/prune", 4, 5, V4.O(
                """{"shadowedRange":{"start":3,"end":3},"shadowedSeqs":[3],"shadowedTokenCount":0}""")))
            .Concat(head.Skip(4).Select(@event => @event.With("seq", SessionJsonNumber.Of(@event.Seq + 1))))
            .ToArray();
        var artifact = V4.Artifact(input);
        Assert.Same(artifact, ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, V4.TypesOf(input)));
        Assert.Equal(SessionJsonText.Render(RequestData), SessionJsonText.Render(input[2].Data));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"invalid\"")]
    public void RefusesNonObjectDeveloperDataBeforeRecovery(string dataJson)
    {
        var row = V4.Event("developer/message", 3, 4, V4.J(dataJson), V4.Append());
        var encoded = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.Instance.EncodeEvent(row));
        Assert.Contains("developer/message data must be an object", encoded.Message, StringComparison.Ordinal);
        var admitted = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(row));
        Assert.Contains("developer/message data must be an object", admitted.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"turn":1,"step":1}""")]
    [InlineData("""{"turn":1,"step":1,"message":null}""")]
    public void RejectsMalformedDeveloperEventFields(string dataJson)
    {
        var row = V4.Event("developer/message", 3, 4, V4.O(dataJson), V4.Append());
        var error = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.Instance.EncodeEvent(row));
        Assert.Contains("requires turn, step, and a developer message", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LeavesMalformedLegacyStreamChunksToCanonicalDecoding()
    {
        ReleasedV4SessionFormatCodec.AssertV4RowAdmission(V4.Event(
            "assistant/attempt",
            2,
            3,
            V4.O("""{"stream":[{"type":"chunk","chunk":null}]}""")));
    }

    [Theory]
    [InlineData("agent/inbox/spliced")]
    [InlineData("session/title-llm-request")]
    public void LeavesMalformedOrdinaryArraysToCanonicalDecoding(string type)
    {
        var key = type == "agent/inbox/spliced" ? "inserted" : "messages";
        ReleasedV4SessionFormatCodec.AssertV4RowAdmission(V4.Event(
            type,
            2,
            3,
            V4.Obj((key, V4.Null))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreservesOrdinaryToolsAlongsideDeferredTools(bool mixed)
    {
        var ordinary = V4.O("""{"name":"ordinary","description":"Ordinary","parameters":{}}""");
        var tools = mixed
            ? V4.Arr(ordinary, ordinary.With("name", V4.Str("deferred")).With("deferLoading", V4.Bool(true)))
            : V4.Arr(ordinary);
        var input = Events();
        input[2] = Request(V4.Obj(
            ("reason", V4.Str("initial")),
            ("header", V4.Obj(
                ("config", V4.Obj(("provider", V4.Str("test")), ("model", V4.Str("test")))),
                ("tools", tools)))));
        Assert.Equal(SessionJsonText.Render(V4.Arr(input)), SessionJsonText.Render(V4.Arr(RoundTrip(input))));
    }

    [Fact]
    public void DoesNotInterpretToolEntriesWithoutDeferredMarkers()
    {
        ReleasedV4SessionFormatCodec.AssertV4RowAdmission(Request(V4.Obj(
            ("reason", V4.Str("initial")),
            ("header", V4.Obj(
                ("config", V4.Obj(("provider", V4.Str("test")), ("model", V4.Str("test")))),
                ("tools", V4.Arr(V4.Null)))))));
    }

    [Fact]
    public void PreservesTheHistoricalHeaderWhileReplacingADeveloperSurfaceNode()
    {
        var head = Events();
        var replacement = V4.Event(
            "developer/message",
            4,
            5,
            V4.Obj(
                ("turn", V4.Num(1)),
                ("step", V4.Num(1)),
                ("headerSeq", V4.Num(2)),
                ("message", Message.With("id", V4.Str("developer-2")))),
            ("surfaceOp", V4.Obj(
                ("op", V4.Str("replace")),
                ("startSeq", V4.Num(3)),
                ("endSeq", V4.Num(3)))),
            ("sourceEventSeqs", V4.Arr(V4.Num(3))));
        var input = head.Take(4)
            .Append(replacement)
            .Concat(head.Skip(4).Select(@event => @event.With("seq", SessionJsonNumber.Of(@event.Seq + 1))))
            .ToArray();
        Assert.Equal(SessionJsonText.Render(V4.Arr(input)), SessionJsonText.Render(V4.Arr(RoundTrip(input))));
        var restored = Restore(input);
        Assert.Equal(SessionJsonText.Render(V4.Arr(input)), SessionJsonText.Render(V4.Arr([.. restored.Events])));
    }

    [Theory]
    [InlineData("false")]
    [InlineData("null")]
    [InlineData("\"true\"")]
    [InlineData("1")]
    public void RejectsInvalidDeferredMarker(string deferLoading)
    {
        var row = Request(V4.O("""
            {"reason":"initial","header":{"config":{"provider":"test","model":"test"},
             "tools":[{"name":"search","description":"","parameters":{},"deferLoading":@value@}]}}
            """.Replace("@value@", deferLoading, StringComparison.Ordinal)));
        var encoded = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.Instance.EncodeEvent(row));
        Assert.Contains("deferLoading", encoded.Message, StringComparison.Ordinal);
        var admitted = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(row));
        Assert.Contains("deferLoading", admitted.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("role")]
    [InlineData("id")]
    [InlineData("source")]
    [InlineData("addition")]
    [InlineData("removal")]
    public void RejectsMalformedDeveloperMessage(string variant)
    {
        var invalid = variant switch
        {
            "role" => Message.With("role", V4.Str("user")),
            "id" => Message.With("id", V4.Str(string.Empty)),
            "source" => Message.With("source", V4.Obj(("kind", V4.Str("plugin")))),
            "addition" => Message.With("content", V4.Arr(V4.O("""{"type":"tool-addition","toolName":""}"""))),
            "removal" => Message.With("content", V4.Arr(V4.O("""{"type":"tool-removal","toolName":""}"""))),
            _ => throw new ArgumentOutOfRangeException(nameof(variant), variant, "unknown variant"),
        };
        var row = DeveloperData(V4.Obj(
            ("turn", V4.Num(1)),
            ("step", V4.Num(1)),
            ("message", invalid)));
        Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.Instance.EncodeEvent(row));
        Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(row));
    }

    [Fact]
    public void PreservesDeveloperMessagesInsideAnInheritedPrefix()
    {
        var inheritedHeader = V4.Header(id: "developer", createdAt: 1, isSeeded: true, parent: "parent");
        var head = Events();
        var inherited = head.Take(4)
            .Append(V4.Event("session/end-seed", 4, 5, V4.O("""{"inherited":true}""")))
            .Concat(head.Skip(4).Select(@event => @event.With("seq", SessionJsonNumber.Of(@event.Seq + 1))))
            .ToArray();
        var codec = ReleasedV4SessionFormatCodec.Instance;
        var collector = new SessionFormatEventCollector();
        var decoder = codec.CreateDecoder(codec.EncodeHeader(inheritedHeader, 4), SessionFormatRecovery.Strict);
        foreach (var @event in inherited)
        {
            decoder.DecodeRow(codec.EncodeEvent(@event), collector);
        }

        Assert.Equal(4, decoder.Finish(collector));
        Assert.Equal(SessionJsonText.Render(V4.Arr(inherited)), SessionJsonText.Render(V4.Arr([.. collector.Values])));
        var artifact = V4.Artifact([.. collector.Values], inheritedHeader, 4);
        Assert.Same(artifact, ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, V4.TypesOf(inherited)));
    }

    [Fact]
    public void RefusesDeveloperHistoryWhenTheReaderDoesNotKnowTheEventType()
    {
        var input = Events();
        var known = V4.TypesOf(input);
        known.Remove("developer/message");
        var error = Assert.ThrowsAny<Exception>(() => Restore(input, known));
        Assert.Contains("unknown event type", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ChecksRequestCoordinatesAndTheOpenStep()
    {
        var input = Events();
        input[3] = DeveloperData(V4.Obj(
            ("turn", V4.Num(1)),
            ("step", V4.Num(2)),
            ("headerSeq", V4.Num(2)),
            ("message", Message)));
        var error = Assert.ThrowsAny<Exception>(() => Restore(input));
        Assert.Contains("open", error.Message, StringComparison.Ordinal);
        Assert.Contains("step", error.Message, StringComparison.Ordinal);

        var coordinate = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.Instance.EncodeEvent(
            DeveloperData(V4.Obj(("turn", V4.Num(0)), ("step", V4.Num(1)), ("message", Message)))));
        Assert.Contains("positive", coordinate.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("user")]
    [InlineData("system")]
    [InlineData("assistant")]
    [InlineData("tool")]
    public void RejectsToolChangeBlocksInOtherRoles(string role)
    {
        foreach (var type in new[] { "tool-addition", "tool-removal" })
        {
            var source = role switch
            {
                "system" => V4.O("""{"kind":"system-prompt"}"""),
                "assistant" => V4.O("""{"kind":"model","provider":"test","model":"test"}"""),
                "tool" => V4.O("""{"kind":"tool","callId":"call"}"""),
                _ => V4.O("""{"kind":"user"}"""),
            };
            var invalid = Message
                .With("role", V4.Str(role))
                .With("source", source)
                .With("content", V4.Arr(V4.Obj(("type", V4.Str(type)), ("toolName", V4.Str("search")))));
            if (role == "tool")
            {
                invalid = invalid.With("toolCallId", V4.Str("call")).With("isError", V4.Bool(false));
            }

            var eventType = role == "tool" ? "tool/result" : role + "/message";
            var row = V4.Event(
                eventType,
                3,
                4,
                role == "user" ? invalid : V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)), ("message", invalid)),
                V4.Append());
            var encoded = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.Instance.EncodeEvent(row));
            Assert.Contains("developer role", encoded.Message, StringComparison.Ordinal);
            var admitted = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(row));
            Assert.Contains("developer role", admitted.Message, StringComparison.Ordinal);
            var decoder = ReleasedV4SessionFormatCodec.Instance.CreateDecoder(
                ReleasedV4SessionFormatCodec.Instance.EncodeHeader(Header, 0),
                SessionFormatRecovery.Strict);
            var decoded = Assert.ThrowsAny<Exception>(() => decoder.DecodeRow(row, new SessionFormatEventCollector()));
            Assert.Contains("developer role", decoded.Message, StringComparison.Ordinal);

            var input = Events();
            input[3] = row;
            var restored = Assert.ThrowsAny<Exception>(() => Restore(input));
            Assert.Contains("developer role", restored.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("user/message")]
    [InlineData("system/message")]
    [InlineData("assistant/message")]
    [InlineData("tool/result")]
    public void RejectsDeveloperRoleInsideOtherEventTypesBeforePayloadRecovery(string type)
    {
        var row = V4.Event(
            type,
            3,
            4,
            type == "user/message"
                ? Message
                : V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)), ("message", Message)),
            V4.Append());
        var encoded = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.Instance.EncodeEvent(row));
        Assert.True(
            encoded.Message.Contains("must occur together", StringComparison.Ordinal)
            || encoded.Message.Contains("requires a tool-role message", StringComparison.Ordinal),
            encoded.Message);
        var admitted = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(row));
        Assert.Contains("must occur together", admitted.Message, StringComparison.Ordinal);
        var decoder = ReleasedV4SessionFormatCodec.Instance.CreateDecoder(
            ReleasedV4SessionFormatCodec.Instance.EncodeHeader(Header, 0),
            SessionFormatRecovery.Strict);
        var decoded = Assert.ThrowsAny<Exception>(() => decoder.DecodeRow(row, new SessionFormatEventCollector()));
        Assert.Contains("must occur together", decoded.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("agent/inbox/spliced")]
    [InlineData("session/title-llm-request")]
    public void RejectsDeveloperRoleInMessageArrays(string type)
    {
        var key = type == "agent/inbox/spliced" ? "inserted" : "messages";
        var row = V4.Event(type, 3, 4, V4.Obj((key, V4.Arr(V4.Null, Message))));
        var encoded = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.Instance.EncodeEvent(row));
        Assert.Contains("must occur together", encoded.Message, StringComparison.Ordinal);
        var admitted = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(row));
        Assert.Contains("must occur together", admitted.Message, StringComparison.Ordinal);
        var decoder = ReleasedV4SessionFormatCodec.Instance.CreateDecoder(
            ReleasedV4SessionFormatCodec.Instance.EncodeHeader(Header, 0),
            SessionFormatRecovery.Strict);
        var decoded = Assert.ThrowsAny<Exception>(() => decoder.DecodeRow(row, new SessionFormatEventCollector()));
        Assert.Contains("must occur together", decoded.Message, StringComparison.Ordinal);

        var input = Events();
        input[3] = row;
        var restored = Assert.ThrowsAny<Exception>(() => Restore(input));
        Assert.Contains("must occur together", restored.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RetainsUnknownIgnorableDeveloperRecordsWithoutInterpretingTheirPayloadOrSurface()
    {
        var input = Events();
        input[3] = V4.Event(
            "developer/message",
            3,
            4,
            V4.Obj(("future", V4.Bool(true))),
            ("ignorable", V4.Bool(true)),
            ("surfaceOp", V4.Obj(("future", V4.Bool(true)))));
        var known = V4.TypesOf(input);
        known.Remove("developer/message");
        var artifact = V4.Artifact(input);
        Assert.Same(artifact, ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, known));
    }

    [Fact]
    public void StillValidatesKnownIgnorableDeveloperRecords()
    {
        var input = Events();
        input[3] = V4.Event(
            "developer/message",
            3,
            4,
            V4.Obj(
                ("turn", V4.Num(1)),
                ("step", V4.Num(2)),
                ("headerSeq", V4.Num(2)),
                ("message", Message)),
            ("ignorable", V4.Bool(true)));
        var known = V4.TypesOf(input);
        var error = Assert.ThrowsAny<Exception>(() => Restore(input, known));
        Assert.Contains("open", error.Message, StringComparison.Ordinal);
        Assert.Contains("step", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tool-addition")]
    [InlineData("tool-removal")]
    public void RejectsToolChangeBlocksOutsideDeveloperContentIncludingStreamedBlocks(string type)
    {
        var block = V4.Obj(("type", V4.Str(type)), ("toolName", V4.Str("search")));
        var userMessage = Message
            .With("role", V4.Str("user"))
            .With("source", V4.O("""{"kind":"user"}"""))
            .With("content", V4.Arr(block));
        var payloads = new[]
        {
            V4.Obj(("type", V4.Str("compaction/summary")), ("data", V4.Obj(("summary", V4.Arr(block))))),
            V4.Obj(("type", V4.Str("compaction/summary")), ("data", V4.Obj(("rawOutput", V4.Arr(block))))),
            V4.Obj(("type", V4.Str("assistant/attempt")), ("data", V4.Obj(("stream", V4.Arr(
                V4.Obj(("type", V4.Str("chunk")), ("chunk", V4.Obj(("type", V4.Str("block-end")), ("block", block))))))))),
            V4.Obj(("type", V4.Str("assistant/attempt")), ("data", V4.Obj(("stream", V4.Arr(
                V4.Obj(("type", V4.Str("chunk")), ("chunk", V4.Obj(("type", V4.Str("block-start")), ("blockType", V4.Str(type)))))))))),
            V4.Obj(("type", V4.Str("agent/inbox/spliced")), ("data", V4.Obj(("inserted", V4.Arr(userMessage))))),
            V4.Obj(("type", V4.Str("session/title-llm-request")), ("data", V4.Obj(("messages", V4.Arr(userMessage))))),
        };
        foreach (var payload in payloads)
        {
            var row = ((SessionJsonObject)payload)
                .With("seq", V4.Num(2))
                .With("time", V4.Num(3));
            var error = Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(row));
            Assert.Contains("developer role", error.Message, StringComparison.Ordinal);
        }
    }
}
