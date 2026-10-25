namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>developer 消息的表面位置与准入（上游 <c>developer-relationships.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>developer 消息是一条**内容为空也可能成立**的表面节点。</b> 工具注册表的变化会在表面上
/// 占一格，而这一格可以没有正文（只有 <c>tool-addition</c>/<c>tool-removal</c> 时不产生文本）。
/// 于是"空"不等于"可以省略"：它照样进表面、照样能被压缩跨度遮住、也照样参与受保护头的判定。
/// </para>
/// <para>
/// <b>"不认识"与"不合法"是两条通道。</b> 标了 <c>ignorable</c> 的 developer 载荷在**解码**那头
/// 不被解释（原样交出，连 <c>surfaceOp</c> 是什么形状都不问）；但**编码**那头永远解释
/// （它知道自己写的是哪一代），而准入那头要看读者的词表里有没有这个词。
/// </para>
/// <para>
/// <b>两条断言只到格式层。</b> 上游第一条还取了 <c>session.surface.nodes</c> 与
/// <c>deriveMessages()</c>——表面折叠属于 <c>Dsh.Session</c>，跨语言的地基（JSON→<c>SessionEvent</c>）
/// 要到 B3.1h 才有。这里保留的是同一份事实的格式层形态：空 developer 事件的数据一个字节没动，
/// 而"替换系统头时它仍然是表面上的一格"由受保护头的判定本身承担。
/// </para>
/// </remarks>
public sealed class DeveloperRelationshipsTests
{
    private static SessionFormatHeader Header => V4.Header(id: "developer-relations", createdAt: 1);

    private static SessionJsonValue Coordinates => V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)));

    private static SessionJsonValue SystemMessage(string id = "system", string text = "System") => V4.Obj(
        ("id", V4.Str(id)),
        ("role", V4.Str("system")),
        ("source", V4.Obj(("kind", V4.Str("system-prompt")))),
        ("content", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str(text))))));

    private static SessionJsonObject System() => V4.Obj(
        ("turn", V4.Num(1)),
        ("step", V4.Num(1)),
        ("message", SystemMessage()));

    private static SessionJsonObject EmptyDeveloper() => V4.Obj(
        ("turn", V4.Num(1)),
        ("step", V4.Num(1)),
        ("message", V4.Obj(
            ("id", V4.Str("developer")),
            ("role", V4.Str("developer")),
            ("source", V4.Obj(("kind", V4.Str("tool-registry")))),
            ("content", V4.Arr()))));

    private static SessionFormatEvent[] Begin() =>
    [
        V4.Row("turn/start", V4.Obj(("turn", V4.Num(1)))),
        V4.Row("step/start", Coordinates),
    ];

    private static SessionFormatEvent[] SystemRows() =>
    [
        .. Begin(),
        V4.Row("system/message", System(), V4.Append()),
    ];

    private static SessionFormatArtifact Artifact(IReadOnlyList<SessionFormatEvent> rows)
    {
        var timed = V4.Timed(rows, 1);
        return new SessionFormatArtifact(Header, 0, timed);
    }

    /// <summary>上游的 <c>restore(rows)</c>：词表就是这批事件自己用到的那些。</summary>
    private static SessionFormatArtifact Restore(IReadOnlyList<SessionFormatEvent> rows)
    {
        var input = Artifact(rows);
        return ReleasedV4Validation.RestoreReleasedV4Artifact(input, V4.TypesOf(input.Events));
    }

    [Fact]
    public void RetainsAnEmptyDeveloperPositionWhileReplacingTheProtectedSystemHead()
    {
        var replacement = V4.Row(
            "system/message",
            V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)), ("message", SystemMessage("replacement", "Updated"))),
            V4.Extra("surfaceOp", V4.Obj(("op", V4.Str("replace")), ("startSeq", V4.Num(2)), ("endSeq", V4.Num(2)))),
            V4.Extra("sourceEventSeqs", V4.Arr(V4.Num(2))));

        var input = Restore(
        [
            .. SystemRows(),
            V4.Row("developer/message", EmptyDeveloper(), V4.Append()),
            replacement,
        ]);

        Assert.Equal(5, input.Events.Count);
        // 空的 developer 节点在表面替换之后仍然原样在位：它没有被"优化"掉。
        V4.SameValue(EmptyDeveloper(), input.Events[3].Data, "empty developer payload");

        // 缺口（B3.1h）：上游接着断言 surface.nodes == [4, 3] 与 deriveMessages() == ['replacement']。
        // 表面折叠在 `Dsh.Session`；这里能钉住的是"替换跨过了系统头却又把它挪到了新头"这条关系
        // ——它由受保护头的判定承担（见下一条用例），不是靠折叠之后的节点表。
    }

    [Fact]
    public void RejectsAnEmptyDeveloperReplacementOfTheProtectedSystemHead()
    {
        var replacement = V4.Row(
            "developer/message",
            EmptyDeveloper(),
            V4.Extra("surfaceOp", V4.Obj(("op", V4.Str("replace")), ("startSeq", V4.Num(2)), ("endSeq", V4.Num(2)))),
            V4.Extra("sourceEventSeqs", V4.Arr(V4.Num(2))));

        var rejected = Assert.ThrowsAny<Exception>(() => Restore([.. SystemRows(), replacement]));
        Assert.Contains("protected system head", rejected.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IncludesEmptyDeveloperNodesInCompactionSpansAndProtectsTheSystemHead()
    {
        var prune = V4.Row("compaction/prune", V4.Obj(
            ("shadowedRange", V4.Obj(("start", V4.Num(3)), ("end", V4.Num(3)))),
            ("shadowedSeqs", V4.Arr(V4.Num(3))),
            ("shadowedTokenCount", V4.Num(0))));

        // 遮住空的 developer 节点：合法。它是一格，哪怕没有正文。
        Restore([.. SystemRows(), V4.Row("developer/message", EmptyDeveloper(), V4.Append()), prune]);

        var overlapping = prune.With("data", V4.Obj(
            ("shadowedRange", V4.Obj(("start", V4.Num(2)), ("end", V4.Num(3)))),
            ("shadowedSeqs", V4.Arr(V4.Num(2), V4.Num(3))),
            ("shadowedTokenCount", V4.Num(0))));
        var rejected = Assert.ThrowsAny<Exception>(
            () => Restore([.. SystemRows(), V4.Row("developer/message", EmptyDeveloper(), V4.Append()), overlapping]));
        Assert.Contains("protected system head", rejected.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string> StepMismatches => new()
    {
        "outside any step",
        "wrong step",
    };

    [Theory]
    [MemberData(nameof(StepMismatches))]
    public void RequiresKnownDeveloperMessagesToMatchTheCurrentOpenStep(string name)
    {
        var developer = V4.Row("developer/message", EmptyDeveloper(), V4.Append());
        SessionFormatEvent[] rows = name == "outside any step"
            ? [V4.Row("turn/start", V4.Obj(("turn", V4.Num(1)))), developer]
            : [
                .. Begin(),
                V4.Row(
                    "developer/message",
                    EmptyDeveloper().With("step", V4.Num(2)),
                    V4.Append()),
            ];

        var rejected = Assert.ThrowsAny<Exception>(() => Restore(rows));
        Assert.Matches("open.*step", rejected.Message);
    }

    [Fact]
    public void DefersIgnorableDeveloperPayloadsDuringPhysicalDecodingWhileKeepingEncoderValidation()
    {
        var opaque = V4.Row(
            "developer/message",
            V4.Obj(
                ("message", V4.Obj(("role", V4.Str("developer")), ("source", V4.Obj(("kind", V4.Str("plugin")))))),
                ("future", V4.Bool(true))),
            V4.Extra("ignorable", V4.Bool(true)),
            V4.Extra("surfaceOp", V4.Obj(("future", V4.Bool(true)))));

        var input = Artifact([opaque, .. SystemRows()]);
        var codec = ReleasedV4SessionFormatCodec.Instance;
        var decoded = new SessionFormatEventCollector();
        var decoder = codec.CreateDecoder(codec.EncodeHeader(Header, 0), SessionFormatRecovery.Strict);
        foreach (var @event in input.Events)
        {
            decoder.DecodeRow(@event, decoded);
        }

        decoder.Finish(decoded);
        V4.SameEvents(input.Events, decoded.Values);

        // 编码那一头永远解释；准入那一头看词表。
        Assert.ThrowsAny<Exception>(() => codec.EncodeEvent(input.Events[0]));
        ReleasedV4SessionFormatCodec.AssertV4RowAdmission(input.Events[0], new HashSet<string>(StringComparer.Ordinal));
        Assert.ThrowsAny<Exception>(() => ReleasedV4SessionFormatCodec.AssertV4RowAdmission(
            input.Events[0],
            new HashSet<string>(["developer/message"], StringComparer.Ordinal)));

        // 载荷换成合法的 developer 消息之后，编码就通了——差别只在载荷，不在标记。
        var known = input.Events[0].With("data", EmptyDeveloper());
        var encoded = codec.EncodeEvent(known);
        V4.Partial(
            V4.O("""{"type":"developer/message","ignorable":true}"""),
            encoded,
            "encoded developer");
    }

    [Fact]
    public void KeepsUnknownIgnorableDeveloperFieldsAndCoordinatesOpaqueBeforeAnOrdinaryStep()
    {
        var opaque = V4.Row(
            "developer/message",
            V4.Obj(
                ("message", V4.Obj(("role", V4.Str("developer")), ("source", V4.Obj(("kind", V4.Str("plugin")))))),
                ("future", V4.Bool(true))),
            V4.Extra("ignorable", V4.Bool(true)),
            V4.Extra("surfaceOp", V4.Obj(("future", V4.Bool(true)))),
            V4.Extra("sourceEventSeqs", V4.Obj(("future", V4.Bool(true)))));

        var input = Artifact([opaque, .. SystemRows()]);
        var before = SessionJsonText.Render(V4.Arr([.. input.Events]));

        var known = V4.TypesOf(input.Events);
        known.Remove("developer/message");
        Assert.Same(input, ReleasedV4Validation.RestoreReleasedV4Artifact(input, known));
        Assert.Equal(before, SessionJsonText.Render(V4.Arr([.. input.Events])));
        Assert.Equal(new long[] { 0, 1, 2, 3 }, input.Events.Select(@event => @event.Seq));

        // 词表里加上这个词之后，同一份载荷就必须解释——而它解释不了。
        known.Add("developer/message");
        Assert.ThrowsAny<Exception>(() => ReleasedV4Validation.RestoreReleasedV4Artifact(input, known));
    }
}
