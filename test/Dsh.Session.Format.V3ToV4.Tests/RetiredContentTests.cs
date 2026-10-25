namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>退役的 <c>tool-result</c> 内容包装在 v4 一律不许出现（上游 <c>retired-content.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>退役的是"包装"这个形状，不是它的位置。</b> v3 里工具结果可以写成一个
/// <c>{type:'tool-result', toolCallId, content}</c> 块；v4 把它摊平成"消息级别的
/// <c>role:'tool'</c>"。于是这个包装在 v4 的任何**载荷槽**里都是噪声——消息内容、
/// 压缩摘要、原始输出、PTC 结果、团队消息、流的块边界，一处不漏。
/// </para>
/// <para>
/// <b>但"载荷槽"是有边界的，这条边界比形状本身更容易写错。</b> 工具参数（一个 JSON 字符串）、
/// 重放状态、工具 schema 的 <c>examples</c>、未知可跳过事件的载荷——这些都是**不透明**的：
/// 同样是这个形状，出现在它们里面就一个字节都不许动。这份 spec 的后半段（
/// <see cref="KeepsToolArgumentsReplayStateSchemasNestedMetadataAndUnknownIgnorablePayloadsOpaque"/>）
/// 与前半段一样重要。
/// </para>
/// <para>
/// <b>三条通道都要拒。</b> 编码（写日志的那一头）、整份产物校验（读日志的那一头）、
/// 以及逐行解码——**包括可恢复模式**：可恢复模式吞的是"这条载荷解释不了"，而
/// "这个形状已经退役"是行准入问题，在可恢复之前就该拒。
/// </para>
/// </remarks>
public sealed class RetiredContentTests
{
    private static SessionFormatHeader Header => V4.Header(id: "retired-content", createdAt: 1);

    private static SessionJsonObject Wrapper => V4.O(
        """{"type":"tool-result","toolCallId":"retired-call","content":[{"type":"text","text":"saved result"}]}""");

    private static SessionJsonValue Content => V4.Arr(Wrapper);

    private static SessionJsonObject User => V4.Obj(
        ("id", V4.Str("user")),
        ("role", V4.Str("user")),
        ("source", V4.Obj(("kind", V4.Str("user")))),
        ("content", Content));

    private static SessionJsonObject Message(string role)
    {
        var source = role switch
        {
            "assistant" => V4.Obj(("kind", V4.Str("model")), ("provider", V4.Str("test")), ("model", V4.Str("test"))),
            "tool" => V4.Obj(("kind", V4.Str("tool")), ("callId", V4.Str("call"))),
            _ => V4.Obj(("kind", V4.Str(role + "-prompt"))),
        };
        var message = V4.Obj(
            ("id", V4.Str(role)),
            ("role", V4.Str(role)),
            ("content", Content),
            ("source", source));
        return role == "tool" ? message.With("toolCallId", V4.Str("call")) : message;
    }

    private static SessionJsonValue Block(string kind) => kind == "block-start"
        ? V4.Obj(("type", V4.Str("block-start")), ("index", V4.Num(0)), ("blockType", V4.Str("tool-result")))
        : V4.Obj(("type", V4.Str("block-end")), ("index", V4.Num(0)), ("block", Wrapper));

    private static SessionJsonValue Stream(string kind) => V4.Arr(V4.Obj(
        ("type", V4.Str("chunk")),
        ("elapsedMs", V4.Num(0)),
        ("chunk", Block(kind))));

    private static SessionJsonObject AssistantMessage(string kind) => V4.Obj(
        ("turn", V4.Num(1)),
        ("step", V4.Num(1)),
        ("message", Message("assistant").With("content", V4.Arr())),
        ("stream", Stream(kind)));

    /// <summary>15 种载荷槽，逐个都塞进同一个退役包装。</summary>
    private static (string Type, SessionJsonObject Data) Case(string name) => name switch
    {
        "user message" => ("user/message", User),
        "system message" => ("system/message", V4.Obj(
            ("turn", V4.Num(1)), ("step", V4.Num(1)), ("message", Message("system")))),
        "developer message" => ("developer/message", V4.Obj(
            ("turn", V4.Num(1)), ("step", V4.Num(1)), ("message", Message("developer")))),
        "assistant message" => ("assistant/message", V4.Obj(
            ("turn", V4.Num(1)), ("step", V4.Num(1)), ("message", Message("assistant")))),
        "native tool message" => ("tool/result", V4.Obj(
            ("turn", V4.Num(1)), ("step", V4.Num(1)), ("message", Message("tool")))),
        "queued input" => ("agent/inbox/spliced", V4.Obj(
            ("target", V4.Str("next-turn")),
            ("start", V4.Num(0)),
            ("inserted", V4.Arr(User)))),
        "title request" => ("session/title-llm-request", V4.Obj(("messages", V4.Arr(User)))),
        "compaction summary" => ("compaction/summary", V4.Obj(("summary", Content))),
        "compaction raw output" => ("compaction/summary", V4.Obj(
            ("summary", V4.Arr()), ("rawOutput", Content))),
        "PTC result" => ("tool/ptc-dispatch", V4.Obj(("content", Content))),
        "team message" => ("team/message/queued", V4.Obj(("message", User))),
        "assistant/message stream block-start" => ("assistant/message", AssistantMessage("block-start")),
        "assistant/message stream block-end" => ("assistant/message", AssistantMessage("block-end")),
        "assistant/attempt stream block-start" => ("assistant/attempt", AssistantMessage("block-start")),
        _ => ("assistant/attempt", AssistantMessage("block-end")),
    };

    public static TheoryData<string> RetiredCases => new()
    {
        "user message",
        "system message",
        "developer message",
        "assistant message",
        "native tool message",
        "queued input",
        "title request",
        "compaction summary",
        "compaction raw output",
        "PTC result",
        "team message",
        "assistant/message stream block-start",
        "assistant/message stream block-end",
        "assistant/attempt stream block-start",
        "assistant/attempt stream block-end",
    };

    [Theory]
    [MemberData(nameof(RetiredCases))]
    public void RefusesRetiredToolResultContentInNativeEncodingRestorationAndRecoverableSuffixes(string name)
    {
        var (type, data) = Case(name);
        var @event = V4.Row(type, data);
        var before = SessionJsonText.Render(@event);
        // 系统消息那条的拒绝文案不同：它拒绝的是"系统提示里出现工具结果块"，不是"包装没摊平"。
        var expected = name == "system message" ? "rejects retired tool-result" : "released tool-result wrapper";
        var codec = ReleasedV4SessionFormatCodec.Instance;

        var encoded = Assert.ThrowsAny<Exception>(() => codec.EncodeEvent(@event));
        Assert.Contains(expected, encoded.Message, StringComparison.Ordinal);

        var restored = Assert.ThrowsAny<Exception>(
            () => ReleasedV4Validation.RestoreReleasedV4Artifact(
                new SessionFormatArtifact(Header, 0, [@event]),
                new HashSet<string>([type], StringComparer.Ordinal)));
        Assert.Contains(expected, restored.Message, StringComparison.Ordinal);

        foreach (var recovery in new[] { SessionFormatRecovery.Strict, SessionFormatRecovery.Recoverable })
        {
            var decoder = codec.CreateDecoder(
                codec.EncodeHeader(Header.WithVersion(4), 0),
                recovery);
            var collector = new SessionFormatEventCollector();
            if (recovery == SessionFormatRecovery.Recoverable)
            {
                // 先喂一个空行，让"可恢复"确实处在"已经见过一个问题"的状态上。
                decoder.DecodeRow(SessionJsonNull.Instance, collector);
            }

            var rejected = Assert.ThrowsAny<Exception>(() => decoder.DecodeRow(@event, collector));
            Assert.Contains(expected, rejected.Message, StringComparison.Ordinal);
        }

        Assert.Equal(before, SessionJsonText.Render(@event));
    }

    [Fact]
    public void RefusesAV3UserWrapperAtTheV4TargetWhileLeavingTheReleasedReaderAndSourceIntact()
    {
        var @event = V4.Row("user/message", User, V4.Append());
        var before = SessionJsonText.Render(@event);
        var physical = V4.Header(id: "retired-content", createdAt: 1, version: 3);

        // 历史读者只读到 v3 就停：它认识这个包装，事件一条不改地出来。
        V4.SameEvents([@event], V4.Decode([@event], physical).Events);

        // 同一个包装走到 v4 目标：摊平规则不认识它，迁移后的产物在 v4 准入上被拒。
        var rejected = Assert.ThrowsAny<Exception>(() => V4.Restore([@event], physical));
        Assert.Contains("released tool-result wrapper", rejected.Message, StringComparison.Ordinal);
        Assert.Equal(before, SessionJsonText.Render(@event));
    }

    [Fact]
    public void InterpretsIgnorableDeveloperContentOnlyForAReaderThatKnowsTheEventOrForEncoding()
    {
        var @event = V4.Row(
            "developer/message",
            V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)), ("message", Message("developer"))),
            V4.Extra("ignorable", V4.Bool(true)));
        var codec = ReleasedV4SessionFormatCodec.Instance;
        var decoder = codec.CreateDecoder(codec.EncodeHeader(Header, 0), SessionFormatRecovery.Strict);
        var collector = new SessionFormatEventCollector();

        // 读者不认识 developer/message 的载荷：原样交出，连形状都不问。
        decoder.DecodeRow(@event, collector);
        V4.SameEvents([@event], collector.Values);

        // 词表空着时准入放行；词表里有这个词，同一个载荷就要逐条校验。
        ReleasedV4SessionFormatCodec.AssertV4RowAdmission(@event, new HashSet<string>(StringComparer.Ordinal));
        var rejected = Assert.ThrowsAny<Exception>(
            () => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(
                @event,
                new HashSet<string>(["developer/message"], StringComparer.Ordinal)));
        Assert.Contains("released tool-result wrapper", rejected.Message, StringComparison.Ordinal);

        // 写日志那一头永远解释：它知道自己写的是哪一代。
        Assert.ThrowsAny<Exception>(() => codec.EncodeEvent(@event));

        var artifact = new SessionFormatArtifact(Header, 0, [@event]);
        Assert.Same(
            artifact,
            ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, new HashSet<string>(StringComparer.Ordinal)));
    }

    [Fact]
    public void KeepsToolArgumentsReplayStateSchemasNestedMetadataAndUnknownIgnorablePayloadsOpaque()
    {
        SessionFormatEvent[] rows =
        [
            V4.Row(
                "user/message",
                User
                    .With("content", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str("text")), ("metadata", Wrapper))))
                    .With("replayState", V4.Obj(("content", Content))),
                V4.Append()),
            V4.Row(
                "tool/call",
                V4.Obj(
                    ("arguments", V4.Str(SessionJsonText.Render(Wrapper))),
                    ("metadata", V4.Obj(("content", Content))))),
            V4.Row("tool/ptc-dispatch", V4.Obj(
                ("content", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str("result"))))),
                ("arguments", Wrapper))),
            V4.Row("request/header", V4.Obj(
                ("header", V4.Obj(
                    ("config", V4.Obj(("provider", V4.Str("test")), ("model", V4.Str("test")))),
                    ("tools", V4.Arr(V4.Obj(
                        ("name", V4.Str("example")),
                        ("description", V4.Str(string.Empty)),
                        ("parameters", V4.Obj(
                            ("type", V4.Str("object")),
                            ("examples", V4.Arr(Wrapper))))))))))),
            V4.Row(
                "future/opaque",
                V4.Obj(
                    ("content", Content),
                    ("message", User),
                    ("stream", V4.Arr(V4.Obj(
                        ("type", V4.Str("chunk")),
                        ("chunk", V4.Obj(("type", V4.Str("block-end")), ("block", Wrapper))))))),
                V4.Extra("ignorable", V4.Bool(true))),
        ];
        var codec = ReleasedV4SessionFormatCodec.Instance;

        for (var index = 0; index < rows.Length; index++)
        {
            // 每一行都从 seq 0 开始：上游用 `row(type, data)` 造行，编号恒是 0，
            // 而解码器是**每条一个新实例**。把下标写进 seq 会让第二条起报 "seq gap"。
            var row = rows[index];
            Assert.Equal(0, row.Seq);
            var before = SessionJsonText.Render(row);
            var collector = new SessionFormatEventCollector();
            codec.CreateDecoder(codec.EncodeHeader(Header, 0), SessionFormatRecovery.Strict)
                .DecodeRow(codec.EncodeEvent(row), collector);
            // 不透明的意思是"编码再解码之后逐字一样"——而不是"跳过不查"。
            V4.SameEvents([row], collector.Values);
            Assert.Equal(before, SessionJsonText.Render(row));
        }

        // 未知可跳过的事件经过迁移只会换命名空间，载荷一个字节不动。
        var opaque = rows[^1];
        V4.SameEvents(
            [opaque.With("type", V4.Str("plugin:future/opaque"))],
            V4.Restore([opaque], V4.Header(id: "retired-content", createdAt: 1, version: 3)).Events);
    }
}
