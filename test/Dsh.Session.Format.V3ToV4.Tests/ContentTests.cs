namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>v3 内容标签的命名空间化、以及"v3 里出现 v4 才有的字段"的拒收（上游 <c>content.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// 这一批里最贵的两条判据都是**引用相等**：<c>expect(...).toBe(content)</c> 的意思是
/// "这条路径没有碰它"，不是"值相等"。所以下面凡是上游写 <c>toBe</c> 的地方都用
/// <c>Assert.Same</c>；写 <c>toEqual</c> 的地方才比内容。
/// </para>
/// <para>
/// 上游的 JSON 字面量用 <c>@token@</c> 占位再替换，而不是 <c>$$"""</c> 内插——这些字面量
/// 里 {@code {"..."}} 太密，内插的右大括号会跟内容连成一片。
/// </para>
/// </remarks>
public sealed class ContentTests
{
    private static SessionJsonObject Image { get; } = V4.O(
        """{"type":"image","attachment":{"attachmentId":"image","mediaType":"image/png","bytes":1,"width":1,"height":1}}""");

    private static SessionJsonObject Wrapper { get; } = V4.O(
        """{"type":"future","content":[{"type":"tool-result","toolCallId":"opaque","content":[@image@]}]}"""
            .Replace("@image@", SessionJsonText.Render(Image), StringComparison.Ordinal));

    private static SessionJsonObject ConvertedBlock { get; } = Wrapper.With("type", V4.Str("plugin:future"));

    private static SessionJsonObject User { get; } = Json("""{"id":"user","role":"user","source":{"kind":"user"},"content":[@wrapper@]}""");

    /// <summary>解析一段带占位的 JSON 字面量。</summary>
    private static SessionJsonObject Json(string template) => V4.O(
        template
            .Replace("@image@", SessionJsonText.Render(Image), StringComparison.Ordinal)
            .Replace("@wrapper@", SessionJsonText.Render(Wrapper), StringComparison.Ordinal)
            .Replace("@converted@", SessionJsonText.Render(ConvertedBlock), StringComparison.Ordinal));

    /// <summary>跑一遍完整边，取第一条产出（上游 <c>migrate()</c>）。</summary>
    private static SessionFormatEvent Migrate(SessionFormatEvent row) => V4.Migrate([row]).Events[0];

    [Fact]
    public void PreservesOwnExtensionKeysWithoutChangingOpaqueValuesOrSourceContent()
    {
        var old = V4.O("""{"type":"vendor","metadata":{"tag":"old"},"__proto__":{"saved":true},"constructor":{"saved":false}}""");
        var actual = V4Content.MigrateV3Content(V4.Arr(old, Image), "sample");
        Assert.Equal(SessionJsonText.Render(V4.Arr(old.With("type", V4.Str("plugin:vendor")), Image)), SessionJsonText.Render(actual));
        var data = (SessionJsonObject)actual.Items[0]!;
        Assert.True(data.ContainsKey("__proto__"));
        Assert.Same(Image, actual.Items[1]);
        Assert.Equal("vendor", ((SessionJsonString)old.Get("type")!).Value);
    }

    [Theory]
    [InlineData("message")]
    [InlineData("extension")]
    [InlineData("tool-addition")]
    [InlineData("tool-removal")]
    [InlineData("")]
    [InlineData("future")]
    [InlineData("plugin:future")]
    public void KeepsTheUnknownV3TagOpaque(string type)
    {
        var block = Json("""
            {"type":"@type@","content":[@wrapper@],"message":{"role":"tool","content":[@wrapper@]},"data":@wrapper@}
            """.Replace("@type@", type, StringComparison.Ordinal));
        var converted = V4Content.MigrateV3Content(V4.Arr(block), "sample");
        Assert.Equal(
            SessionJsonText.Render(V4.Arr(block.With("type", V4.Str("plugin:" + type)))),
            SessionJsonText.Render(converted));
    }

    [Fact]
    public void SharesUnchangedLeavesAndIgnoresJsonThatIsNotADeclaredContentSlot()
    {
        var content = V4.Arr(
            Json("""{"type":"text","text":"saved","metadata":@wrapper@}"""),
            V4.Obj(
                ("type", V4.Str("tool-call")),
                ("id", V4.Str("call")),
                ("name", V4.Str("echo")),
                ("arguments", V4.Str(SessionJsonText.Render(Wrapper)))),
            Image);
        Assert.Same(content, V4Content.MigrateV3Content(content, "sample"));

        var row = V4.Event("user/message", 0, User
            .With("content", content)
            .With("replayState", Wrapper)
            .With("schema", V4.Obj(("examples", V4.Arr(Wrapper)))));
        Assert.Same(row, V4Content.MigrateV3EventContent(row));

        var opaque = V4.Event("future", 0, V4.Obj(("content", V4.Arr(Wrapper))));
        Assert.Same(opaque, V4Content.MigrateV3EventContent(opaque));

        var scalar = V4.Event("future", 0, V4.Null);
        Assert.Same(scalar, V4Content.MigrateV3EventContent(scalar));
    }

    [Theory]
    [InlineData("user/message")]
    [InlineData("system/message")]
    [InlineData("assistant/message")]
    [InlineData("agent/inbox/spliced")]
    [InlineData("session/title-llm-request")]
    [InlineData("compaction/summary")]
    [InlineData("compaction/summary-empty")]
    [InlineData("tool/ptc-dispatch")]
    [InlineData("team/message/queued")]
    [InlineData("team/message/queued-empty")]
    [InlineData("team/message/queued-null")]
    public void ConvertsDeclaredContentWithoutChangingEnvelopeCoordinates(string scenario)
    {
        var (type, input, expected) = scenario switch
        {
            "user/message" => ("user/message", User, User.With("content", V4.Arr(ConvertedBlock))),
            "system/message" => ("system/message",
                V4.Obj(("message", User)),
                V4.Obj(("message", User.With("content", V4.Arr(ConvertedBlock))))),
            "assistant/message" => ("assistant/message",
                V4.Obj(("message", User)),
                V4.Obj(("message", User.With("content", V4.Arr(ConvertedBlock))))),
            "agent/inbox/spliced" => ("agent/inbox/spliced",
                V4.Obj(("inserted", V4.Arr(User))),
                V4.Obj(("inserted", V4.Arr(User.With("content", V4.Arr(ConvertedBlock)))))),
            "session/title-llm-request" => ("session/title-llm-request",
                V4.Obj(("messages", V4.Arr(User))),
                V4.Obj(("messages", V4.Arr(User.With("content", V4.Arr(ConvertedBlock)))))),
            "compaction/summary" => ("compaction/summary",
                V4.Obj(("summary", V4.Arr(Wrapper)), ("rawOutput", V4.Arr(Wrapper))),
                V4.Obj(("summary", V4.Arr(ConvertedBlock)), ("rawOutput", V4.Arr(ConvertedBlock)))),
            "compaction/summary-empty" => ("compaction/summary",
                V4.Obj(("summary", V4.Arr())),
                V4.Obj(("summary", V4.Arr()))),
            "tool/ptc-dispatch" => ("tool/ptc-dispatch",
                V4.Obj(("content", V4.Arr(Wrapper))),
                V4.Obj(("content", V4.Arr(ConvertedBlock)))),
            "team/message/queued" => ("team/message/queued",
                V4.Obj(("message", User)),
                V4.Obj(("message", User.With("content", V4.Arr(ConvertedBlock))))),
            "team/message/queued-empty" => ("team/message/queued",
                V4.Obj(("message", User.With("content", V4.Arr()))),
                V4.Obj(("message", User.With("content", V4.Arr())))),
            "team/message/queued-null" => ("team/message/queued",
                V4.Obj(("message", V4.Null)),
                V4.Obj(("message", V4.Null))),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "unknown scenario"),
        };

        // 信封里塞几个"看起来像内容槽"的字段：extra.content 不在声明的位置上，不许被改写。
        var row = V4.Event(type, 3, 1, input, Envelope());
        var expectedEvent = V4.Event(type, 3, 1, expected, Envelope());
        var before = SessionJsonText.Render(row);
        Assert.Equal(SessionJsonText.Render(expectedEvent), SessionJsonText.Render(V4Content.MigrateV3EventContent(row)));
        Assert.Equal(before, SessionJsonText.Render(row));
    }

    [Theory]
    [InlineData("assistant/message")]
    [InlineData("assistant/attempt")]
    public void ConvertsRawStartEndBlocksAndPreservesStartOwnedFields(string type)
    {
        var stream = new SessionJsonValue[]
        {
            Chunk(Json("""{"type":"block-start","index":0,"blockType":"future","extensionName":"old","metadata":{"old":true},"custom":@wrapper@}""")),
            Chunk(Json("""{"type":"block-end","index":0,"block":@wrapper@}""")),
            Chunk(Json("""{"type":"block-start","index":1,"blockType":"message"}""")),
            Chunk(Json("""{"type":"block-end","index":1,"block":{"type":"message","content":[@wrapper@]}}""")),
            Chunk(Json("""{"type":"block-start","index":2,"blockType":"text"}""")),
            Chunk(Json("""{"type":"block-start","index":3,"blockType":"text","metadata":{"original":true}}""")),
            Chunk(Json("""{"type":"block-end","index":2,"block":{"type":"text","text":"after"}}""")),
            Chunk(Json("""{"type":"text-delta","index":2,"text":"after"}""")),
            Chunk(V4.Null),
            V4.Null,
            V4.Obj(("type", V4.Str("annotation")), ("data", Wrapper)),
        };
        var message = User.With("content", V4.Arr());
        var actual = V4Content.MigrateV3EventContent(
            V4.Event(type, 0, V4.Obj(("message", message), ("stream", V4.Arr(stream)))));
        var expected = V4.Obj(
            ("message", message),
            ("stream", V4.Arr(
                Chunk(Json("""{"type":"block-start","index":0,"blockType":"plugin:future","extensionName":"old","metadata":{"old":true},"custom":@wrapper@}""")),
                Chunk(Json("""{"type":"block-end","index":0,"block":@converted@}""")),
                Chunk(Json("""{"type":"block-start","index":1,"blockType":"plugin:message"}""")),
                Chunk(Json("""{"type":"block-end","index":1,"block":{"type":"plugin:message","content":[@wrapper@]}}""")),
                stream[4],
                stream[5],
                stream[6],
                stream[7],
                stream[8],
                stream[9],
                stream[10])));
        Assert.Equal(SessionJsonText.Render(expected), SessionJsonText.Render(actual.Data));

        var unchanged = V4.Event(type, 0, V4.Obj(("message", message), ("stream", V4.Arr(stream[6], stream[7], stream[8], stream[9], stream[10]))));
        Assert.Same(unchanged, V4Content.MigrateV3EventContent(unchanged));
    }

    [Fact]
    public void PreservesV3RequestToolMetadataKeysAndValues()
    {
        var parameters = Json("""{"type":"object","properties":{},"examples":[@wrapper@],"deferLoading":true}""");
        var extras = V4.O(
            """{"vendor":{"saved":true},"plugin:vendor":{"saved":false},"plugin:deferLoading":false,"__proto__":{"saved":"prototype"},"constructor":{"saved":"constructor"}}""");
        var toolEntries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("name", V4.Str("echo")),
            new("description", V4.Str("Echo")),
            new("parameters", parameters),
        };
        toolEntries.AddRange(extras.Entries);
        var tool = new SessionJsonObject(toolEntries);
        var row = V4.Event("request/header", 0, V4.Obj(
            ("reason", V4.Str("initial")),
            ("header", V4.Obj(
                ("config", V4.Obj(("provider", V4.Str("mock")), ("model", V4.Str("mock")))),
                ("tools", V4.Arr(tool))))));

        var before = SessionJsonText.Render(row);
        var converted = Migrate(row);
        Assert.Same(row, converted);
        Assert.Equal(before, SessionJsonText.Render(converted));
        ReleasedV4SessionFormatCodec.Instance.EncodeEvent(converted);
        Assert.True(tool.ContainsKey("__proto__"));
        Assert.Equal(V4.Bool(true), ((SessionJsonObject)tool.Get("parameters")!).Get("deferLoading"));
        Assert.Equal(V4.Bool(false), tool.Get("plugin:deferLoading"));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("null")]
    [InlineData("\"custom\"")]
    public void RefusesAnUnsupportedV3TopLevelDeferLoadingValueWithoutAlteringTheSource(string deferLoading)
    {
        var tool = Json("""{"name":"echo","description":"Echo","parameters":{},"deferLoading":@value@}"""
            .Replace("@value@", deferLoading, StringComparison.Ordinal));
        var row = V4.Event("request/header", 0, V4.Obj(
            ("reason", V4.Str("initial")),
            ("header", V4.Obj(
                ("config", V4.Obj(("provider", V4.Str("mock")), ("model", V4.Str("mock")))),
                ("tools", V4.Arr(
                    Json("""{"name":"first","description":"First","parameters":{}}"""),
                    tool))))));
        var before = SessionJsonText.Render(row);
        var error = Assert.Throws<SessionFormatUnsupportedMigrationException>(() => Migrate(row));
        Assert.Contains("request/header at seq 0", error.Message, StringComparison.Ordinal);
        Assert.Contains("tools[1]", error.Message, StringComparison.Ordinal);
        Assert.Contains("deferLoading", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, SessionJsonText.Render(row));
    }

    [Fact]
    public void PreservesStreamStartExtraKeysWhileConvertingItsUnknownBlockType()
    {
        var extras = V4.O(
            """{"deferLoading":true,"plugin:deferLoading":false,"metadata":{"saved":1},"plugin:metadata":{"saved":2},"__proto__":{"saved":3}}""");
        var startEntries = new List<KeyValuePair<string, SessionJsonValue>>
        {
            new("type", V4.Str("block-start")),
            new("index", V4.Num(7)),
            new("blockType", V4.Str("plugin:text")),
        };
        startEntries.AddRange(extras.Entries);
        var start = new SessionJsonObject(startEntries);
        var stream = V4Content.MigrateV3EventContent(V4.Event(
            "assistant/attempt",
            0,
            V4.Obj(("stream", V4.Arr(V4.Obj(("type", V4.Str("chunk")), ("chunk", start)))))));
        Assert.Equal(
            SessionJsonText.Render(V4.Obj(("stream", V4.Arr(V4.Obj(
                ("type", V4.Str("chunk")),
                ("chunk", start.With("blockType", V4.Str("plugin:plugin:text")))))))),
            SessionJsonText.Render(stream.Data));
        Assert.Equal(V4.Bool(true), extras.Get("deferLoading"));
        Assert.True(extras.ContainsKey("__proto__"));
    }

    [Fact]
    public void RetainsNativeV4DeferredLoadingDeclarationValidation()
    {
        var tool = Json("""{"name":"echo","description":"Echo","parameters":{},"deferLoading":true}""");
        var header = V4.Obj(
            ("config", V4.Obj(("provider", V4.Str("mock")), ("model", V4.Str("mock")))),
            ("tools", V4.Arr(tool)));
        var row = V4.Event("request/header", 0, V4.Obj(("header", header)));
        var codec = ReleasedV4SessionFormatCodec.Instance;
        var collector = new SessionFormatEventCollector();
        codec.CreateDecoder(V4.Physical(V4.Header(id: "native", createdAt: 0)), SessionFormatRecovery.Strict)
            .DecodeRow(codec.EncodeEvent(row), collector);
        Assert.Equal(SessionJsonText.Render(V4.Arr(row)), SessionJsonText.Render(V4.Arr([.. collector.Values])));

        var bad = V4.Event("request/header", 0, V4.Obj(("header", header.With(
            "tools",
            V4.Arr(tool.With("deferLoading", V4.Bool(false)))))));
        var error = Assert.Throws<SessionFormatException>(() => codec.EncodeEvent(bad));
        Assert.Contains("deferLoading must be true", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SharesV3RequestToolsWithNoExtensionFieldsAndLeavesMalformedToolsDecoderOwned()
    {
        var headers = new SessionJsonValue[]
        {
            V4.Null,
            V4.Obj(),
            V4.Obj(("tools", V4.Null)),
            V4.Obj(("tools", V4.Arr(
                Json("""{"name":"echo","description":"Echo","parameters":{}}"""),
                V4.Null))),
        };
        foreach (var header in headers)
        {
            var row = V4.Event("request/header", 0, V4.Obj(("header", header)));
            Assert.Same(row, V4Content.MigrateV3EventContent(row));
        }
    }

    [Fact]
    public void LeavesMissingMessageSourcesForNativeAdmissionToReject()
    {
        var row = V4.Event("user/message", 0, V4.Obj(
            ("id", V4.Str("missing-source")),
            ("role", V4.Str("user")),
            ("content", V4.Arr())));
        var converted = Migrate(row);
        Assert.Same(row, converted);
        var error = Assert.Throws<SessionFormatException>(() => V4MessageSources.AssertV4MessageSources(converted));
        Assert.Contains("producer-owned source kind", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsNonArrayContentAtTheDurableConversionBoundary()
    {
        var error = Assert.Throws<SessionFormatException>(() => V4Content.MigrateV3Content(V4.Obj(), "sample"));
        Assert.Contains("content must be an array", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"type":4}""")]
    public void RejectsTypeInvalidContent(string block)
    {
        var error = Assert.Throws<SessionFormatException>(() =>
            V4Content.MigrateV3Content(V4.Arr(V4.J(block)), "sample"));
        Assert.Contains("string type tags", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAStreamStartWithoutAStringBlockType()
    {
        var error = Assert.Throws<SessionFormatException>(() => V4Content.MigrateV3EventContent(V4.Event(
            "assistant/attempt",
            0,
            V4.Obj(("stream", V4.Arr(V4.Obj(
                ("type", V4.Str("chunk")),
                ("chunk", V4.Obj(("type", V4.Str("block-start")), ("index", V4.Num(0)))))))))));
        Assert.Contains("blockType must be a string", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("system")]
    [InlineData("user")]
    public void RoundTripsOpaqueExtensionContent(string role)
    {
        var message = User
            .With("role", V4.Str(role))
            .With("source", V4.Obj(("kind", V4.Str(role == "system" ? "system-prompt" : "user"))))
            .With("content", V4.Arr(ConvertedBlock, Json("""{"type":"plugin:future","content":[@wrapper@]}""")));
        var row = V4.Event(
            role + "/message",
            0,
            role == "user"
                ? message
                : V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)), ("message", message)));
        var codec = ReleasedV4SessionFormatCodec.Instance;
        var collector = new SessionFormatEventCollector();
        codec.CreateDecoder(V4.Physical(V4.Header(id: "native", createdAt: 0)), SessionFormatRecovery.Strict)
            .DecodeRow(codec.EncodeEvent(row), collector);
        Assert.Equal(SessionJsonText.Render(V4.Arr(row)), SessionJsonText.Render(V4.Arr([.. collector.Values])));
    }

    [Theory]
    [InlineData("developer/message")]
    [InlineData("plugin:developer/message")]
    [InlineData("future")]
    [InlineData("\uD800")]
    public void NamespacesUnknownEventIdentitiesWhileRetainingOpaqueDataAndEnvelopeFields(string type)
    {
        var row = V4.Event(
            type,
            0,
            V4.Obj(("message", User), ("content", V4.Arr(Wrapper))),
            ("ignorable", V4.Bool(true)),
            ("sourceEventSeqs", V4.Arr(V4.Num(0))),
            ("surfaceOp", V4.Str("append")),
            ("extra", V4.Obj(("saved", V4.Bool(true)))));
        var expected = row.WithType("plugin:" + type);
        var migrated = Migrate(row);
        Assert.Equal(SessionJsonText.Render(expected), SessionJsonText.Render(migrated));
        Assert.Same(row.Data, migrated.Data);
        Assert.NotEqual(expected.Type, V4ExtensionIdentities.NamespaceOpaqueEvent(expected).Type);
    }

    [Fact]
    public void LeavesIncompleteDeliveryPayloadsForGenerationValidation()
    {
        var payloads = new SessionJsonValue[] { V4.Null, V4.Obj(), V4.Obj(("sessionFormatVersion", V4.Str("4"))) };
        foreach (var data in payloads)
        {
            var row = V4.Event("session-log-deepseek/delivery-accepted", 0, data);
            Assert.Same(row, V4ExtensionIdentities.NamespaceOpaqueEvent(row));
        }
    }

    [Fact]
    public void LeavesRequiredUnknownEventIdentitiesForTheMigrationStageToReject()
    {
        var unknown = V4.Event("future", 0, V4.Obj());
        Assert.Same(unknown, V4ExtensionIdentities.NamespaceOpaqueEvent(unknown));
        var known = V4.Event("turn/start", 0, V4.Obj(("turn", V4.Num(1))));
        Assert.Same(known, V4ExtensionIdentities.NamespaceOpaqueEvent(known));
    }

    /// <summary>上游那个"看起来像内容槽"的信封：<c>extra.content</c> 不在声明位置上。</summary>
    private static (string, SessionJsonValue)[] Envelope() =>
    [
        ("sourceEventSeqs", V4.Arr(V4.Num(0), V4.Num(2))),
        ("surfaceOp", V4.Obj(("op", V4.Str("replace")), ("startSeq", V4.Num(0)), ("endSeq", V4.Num(2)))),
        ("extra", V4.Obj(("content", V4.Arr(Wrapper)))),
    ];

    private static SessionJsonObject Chunk(SessionJsonValue value) =>
        V4.Obj(("type", V4.Str("chunk")), ("chunk", value), ("time", V4.Num(7)));
}
