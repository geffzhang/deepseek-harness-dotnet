namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>事件词表的开放语义：不认识的载荷一律不解释（上游 <c>open-vocabulary.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>"不认识"与"不认识但可跳过"是两件不同的事。</b> 事件类型不在读者的词表里：带
/// <c>ignorable: true</c> 就原样留着、连载荷形状都不问；不带就整份拒收。而**在**词表里的事件
/// 就算标了 <c>ignorable</c> 也照样逐条校验——那个标记说的是"这个词我不认识"，不是"这条我不查"。
/// </para>
/// <para>
/// <b>三处"不解释"的证据在这里各有一条。</b> 一条可跳过的 <c>session/end-seed</c> 不会清掉
/// 开着的压缩（它没被解释，所以它不是继承标记）；一条可跳过的 <c>user/message</c> 不能被
/// 标题的引用当成"人说过的话"；信封（<c>seq</c> 稠密、类型必填）对谁都成立。
/// </para>
/// </remarks>
public sealed class OpenVocabularyTests
{
    private static SessionFormatHeader Header => V4.Header(id: "open-vocabulary", createdAt: 1);

    private static SessionFormatArtifact Artifact(params SessionFormatEvent[] rows) =>
        new(Header, 0, V4.Timed(rows, 0));

    private static HashSet<string> Known(params string[] types) => new(types, StringComparer.Ordinal);

    private static SessionFormatEvent Opaque(string type) =>
        V4.Row(type, V4.Null, V4.Extra("ignorable", V4.Bool(true)));

    [Fact]
    public void KeepsUnknownIgnorablePayloadsAndCoordinatesOpaqueToEveryNativeSemanticPass()
    {
        // 九种**本构建认识**的类型，全部标成可跳过。读者不该因为认识这个词就去解释这条载荷。
        string[] unknown =
        [
            "tool/result",
            "system/message",
            "request/header",
            "session/title-llm-request",
            "subagent/catalog",
            "session-log-deepseek/delivery-accepted",
            "compaction/start",
            "compaction/end",
            "session/end-seed",
        ];
        var input = Artifact(
        [
            .. unknown.Select(Opaque),
            V4.Row("turn/start", V4.Obj(("turn", V4.Num(1)))),
            V4.Row("turn/end", V4.Obj(("turn", V4.Num(1)))),
        ]);
        var before = SessionJsonText.Render(V4.Arr([.. input.Events]));

        Assert.Same(
            input,
            ReleasedV4Validation.RestoreReleasedV4Artifact(input, Known("turn/start", "turn/end")));
        Assert.Equal(before, SessionJsonText.Render(V4.Arr([.. input.Events])));
        Assert.Equal(unknown.Length + 1, input.Events[^1].Seq);
    }

    [Fact]
    public void DoesNotLetAnOpaqueEndSeedClearAnOwnedCompaction()
    {
        var input = Artifact(
            V4.Row("compaction/start", V4.Obj(("compactionId", V4.Str("owner")), ("turn", V4.Null))),
            Opaque("session/end-seed"),
            V4.Row("turn/start", V4.Obj(("turn", V4.Num(1)))));

        var rejected = Assert.ThrowsAny<Exception>(
            () => ReleasedV4Validation.RestoreReleasedV4Artifact(input, Known("compaction/start", "turn/start")));
        Assert.Contains("crosses an open compaction", rejected.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DoesNotReinterpretAnUnknownIgnorableUserRowThroughAKnownTitleCitation()
    {
        var input = Artifact(
            Opaque("user/message"),
            V4.Row("session/title", V4.Obj(
                ("title", V4.Str("title")),
                ("source", V4.Obj(("kind", V4.Str("generated")))),
                ("messageSeqs", V4.Arr(V4.Num(0))))));

        var rejected = Assert.ThrowsAny<Exception>(
            () => ReleasedV4Validation.RestoreReleasedV4Artifact(input, Known("session/title")));
        Assert.Contains("earlier human user/message", rejected.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void StillValidatesKnownEventsMarkedIgnorable()
    {
        var input = Artifact(Opaque("tool/result"));

        var rejected = Assert.ThrowsAny<Exception>(
            () => ReleasedV4Validation.RestoreReleasedV4Artifact(input, Known("tool/result")));
        Assert.Contains("data must be an object", rejected.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void StillValidatesUnknownEnvelopesAndRefusesUnknownRequiredTypes()
    {
        var required = new SessionFormatArtifact(Header, 0, [V4.Row("external/event", V4.Null)]);
        var missing = Assert.ThrowsAny<Exception>(
            () => ReleasedV4Validation.RestoreReleasedV4Artifact(required, Known()));
        Assert.Contains("unknown event type", missing.Message, StringComparison.Ordinal);

        // 可跳过也逃不掉信封：`seq` 必须与下标一致。
        var sparse = new SessionFormatArtifact(
            Header,
            0,
            [Opaque("external/event").With("seq", V4.Num(3))]);
        var dense = Assert.ThrowsAny<Exception>(
            () => ReleasedV4Validation.RestoreReleasedV4Artifact(sparse, Known()));
        Assert.Contains("not dense", dense.Message, StringComparison.Ordinal);
    }
}
