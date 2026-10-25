namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Cosmokit;
using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>跨代读入到 v4 的整链（上游 <c>canonical.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一份是"整条链一起跑"的用例，起点是 v2。</b> 于是它同时考三件事：v2→v3 对请求头的
/// 规范化（把 <c>request/header.system</c> 长成独立的三条 <c>system/message</c>）、
/// v3→v4 的摊平与重映射（<c>tool/code-dispatch*</c> 改名、插件消息来源降级成
/// <c>runtime-context</c> / <c>ptc-mode</c>、<c>surfaceOp</c> 的 <c>start/end</c> 变成
/// <c>startSeq/endSeq</c>），以及**继承切点跨代平移**（11 条源事件最终落在 13 上）。
/// </para>
/// <para>
/// <b><c>toMatchObject</c> 是部分匹配，不是相等。</b> 上游这五处断言只关心"这几层键长什么样"，
/// 事件里其余字段（id、time、其余内容块）它不看。本仓的 <see cref="V4.Partial"/> 照这个口径：
/// 对象比期望的键，数组比长度与下标。
/// </para>
/// <para>
/// <b>三条 <c>system/message</c> 的顺序也是行为。</b> <c>initial</c> 带 <c>system: 'system'</c>、
/// 第二条带 <c>system: ''</c>（空串，不产生新头）、第三条是替换之后的那份——所以"三条"
/// 这个数本身就在说"空串不产头"。
/// </para>
/// </remarks>
public sealed class CanonicalTests
{
    private static SessionFormatHeader Header => V4.Header(
        id: "canonical-v4",
        createdAt: 1,
        isSeeded: true,
        parent: "parent",
        version: 2);

    private static SessionJsonValue User(SessionJsonValue source, string id = "context") => V4.Obj(
        ("id", V4.Str(id)),
        ("role", V4.Str("user")),
        ("source", source),
        ("content", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str(id))))));

    private static SessionJsonValue PluginSource(string plugin) =>
        V4.Obj(("kind", V4.Str("plugin")), ("plugin", V4.Str(plugin)));

    private static SessionJsonObject Dispatch => V4.Obj(
        ("rootCallId", V4.Str("root")),
        ("parentCallId", V4.Str("root")),
        ("subCallId", V4.Str("child")),
        ("name", V4.Str("test")),
        ("arguments", V4.Obj(("kind", V4.Str("plugin")), ("plugin", V4.Str("tools-ptc")))));

    private static SessionFormatEvent[] Source()
    {
        var user = User(PluginSource("@deepseek-ai/dsh-system-prompt"));
        return
        [
            V4.Row("turn/start", V4.Obj(("turn", V4.Num(1)))),
            V4.Row("step/start", V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)))),
            V4.Row("request/header", V4.Obj(
                ("reason", V4.Str("initial")),
                ("header", V4.Obj(
                    ("config", V4.Obj(("provider", V4.Str("mock")), ("model", V4.Str("mock")))),
                    ("system", V4.Str("system")),
                    ("tools", V4.Arr()))))),
            V4.Row("user/message", user, V4.Append()),
            V4.Row("tool/code-dispatch-start", Dispatch),
            V4.Row("tool/code-dispatch", Dispatch.With("isError", V4.Bool(false)).With("content", V4.Arr())),
            V4.Row(
                "user/message",
                User(PluginSource("tools-code-mode"), "replacement"),
                V4.Extra("surfaceOp", V4.Obj(("op", V4.Str("replace")), ("start", V4.Num(3)), ("end", V4.Num(3)))),
                V4.Extra("sourceEventSeqs", V4.Arr(V4.Num(3)))),
            V4.Row("request/header", V4.Obj(
                ("reason", V4.Str("change")),
                ("header", V4.Obj(
                    ("config", V4.Obj(("provider", V4.Str("mock")), ("model", V4.Str("mock")))),
                    ("system", V4.Str(string.Empty)))))),
            V4.Row("step/end", V4.Obj(("turn", V4.Num(1)), ("step", V4.Num(1)))),
            V4.Row("turn/end", V4.Obj(("turn", V4.Num(1)), ("reason", V4.Obj(("kind", V4.Str("completed")))))),
            V4.Row("session/end-seed", V4.Obj(("inherited", V4.Bool(true)))),
        ];
    }

    /// <summary>上游的 <c>migrated()</c>：从 v2 物理头读进来，v3→v4 那条边不带子会话。</summary>
    private static SessionFormatArtifact Migrated() => V4.Restore(V4.Timed(Source()), Header);

    [Fact]
    public void ComposesSeededSystemsSourceOwnershipPtcCanonicalReplacementsAndNativeRoundTrip()
    {
        var target = Migrated();
        Assert.Equal(4, target.Header.Version);
        Assert.Equal(13, target.InheritedEventCount);

        var systems = target.Events.Where(@event => @event.Type == "system/message").ToArray();
        Assert.Equal(3, systems.Length);
        foreach (var system in systems)
        {
            V4.Partial(
                V4.O("""{"message":{"role":"system","source":{"kind":"system-prompt"}}}"""),
                system.Data,
                "system head");
        }

        var users = target.Events.Where(@event => @event.Type == "user/message").ToArray();
        V4.Partial(V4.O("""{"source":{"kind":"runtime-context"}}"""), users[0].Data, "context head");
        V4.Partial(
            V4.O("""{"surfaceOp":{"op":"replace","startSeq":5,"endSeq":5},"sourceEventSeqs":[5],"data":{"source":{"kind":"ptc-mode"}}}"""),
            users[1],
            "canonical replacement");

        V4.Partial(
            V4.O("""{"arguments":{"kind":"plugin","plugin":"tools-ptc"}}"""),
            target.Events.First(@event => @event.Type == "tool/ptc-dispatch").Data,
            "ptc arguments");

        var before = SessionJsonText.Render(V4.Arr([.. target.Events]));

        // 词表完整（就是它自己用到的那几个）时，校验应当原样放行并且是同一个实例。
        Assert.Same(
            target,
            ReleasedV4Validation.RestoreReleasedV4Artifact(target, V4.TypesOf(target.Events)));

        // 原生编解码往返：头、切点、每一条事件都不许变。
        var reopened = V4.RoundTrip(target);
        Assert.Equal(Header.WithVersion(4), reopened.Header);
        Assert.Equal(target.InheritedEventCount, reopened.InheritedEventCount);
        V4.SameEvents(target.Events, reopened.Events);

        Assert.Equal(before, SessionJsonText.Render(V4.Arr([.. target.Events])));
    }

    /// <summary>上游 <c>reopen(artifact)</c>：重写物理形状再读回来，然后跑 v4 头/信封/关系校验。</summary>
    private static SessionFormatArtifact Reopen(SessionFormatArtifact artifact)
    {
        var reopened = V4.RoundTrip(artifact);
        return ReleasedV4Validation.RestoreReleasedV4Artifact(reopened, V4.TypesOf(reopened.Events));
    }

    [Fact]
    public void RejectsNoncanonicalNativeMetadata()
    {
        var target = Migrated();
        var system = target.Events.First(@event => @event.Type == "system/message");
        // v3 的 surfaceOp 用 start/end，v4 只认 startSeq/endSeq：`earlier(undefined, …)` 当场拒。
        var bad = system.With("surfaceOp", V4.Obj(
            ("op", V4.Str("replace")),
            ("start", V4.Num(0)),
            ("end", V4.Num(0))));
        SessionFormatEvent[] events = [.. target.Events.Select(@event => ReferenceEquals(@event, system) ? bad : @event)];

        Assert.ThrowsAny<Exception>(
            () => Reopen(new SessionFormatArtifact(target.Header, target.InheritedEventCount, events)));
    }

    [Fact]
    public void LeavesEmptyCiteSetsToSessionRestoration()
    {
        var target = Migrated();
        var system = target.Events.First(@event => @event.Type == "system/message");
        SessionFormatEvent[] events =
        [
            .. target.Events.Select(@event => ReferenceEquals(@event, system)
                ? @event.With("sourceEventSeqs", V4.Arr())
                : @event),
        ];

        // 上游把这一条与上一条放在同一个 `it.each` 里，但拒绝它的**不是**格式层：
        // `surfaceOp: 'append'` 的折叠根本不看 `sourceEventSeqs`，所以这里安静通过。
        // 真正拒它的是 `Session.fromRestore` 的事件元数据校验（`sourceEventSeqs must not be empty`），
        // 也就是 `Dsh.Session.SessionEventValidation.AssertSourceEventReferences`，那边有自己的用例。
        // 本仓把这两条拆成两个用例，正是因为"谁拒的"是行为的一部分。
        Reopen(new SessionFormatArtifact(target.Header, target.InheritedEventCount, events));
    }

    [Fact]
    public void LeavesCommonEventAndMessageValidationToCurrentSessionRestoration()
    {
        var codec = ReleasedV4SessionFormatCodec.Instance;
        var decoder = codec.CreateDecoder(
            codec.EncodeHeader(V4.Header(id: "canonical-v4", createdAt: 1, parent: "parent"), 0),
            SessionFormatRecovery.Recoverable);
        var output = new SessionFormatEventCollector();

        // 空行（JSON null）：可恢复模式下它只被记成"第一个问题"，收尾照样给 0。
        // 这一条的存在是为了钉住"v4 的编解码器不解释常见事件与消息"——那是 Session 恢复的事。
        decoder.DecodeRow(SessionJsonNull.Instance, output);
        Assert.Equal(0, decoder.Finish(output));
    }

    [Fact]
    public void KeepsEarlierGenerationDeliveryMarkersIgnoredAndValidatesNativeCurrentOwnership()
    {
        const string Delivery = "session-log-deepseek/delivery-accepted";
        SessionFormatEvent Marker(long version) => V4.Event(
            Delivery,
            0,
            1,
            V4.Obj(
                ("sessionId", V4.Str("other")),
                ("throughSeq", V4.Num(0)),
                ("sessionFormatVersion", V4.Num(version))));

        var artifact = new SessionFormatArtifact(
            V4.Header(id: "canonical-v4", createdAt: 1),
            0,
            [Marker(3)]);
        // v3 的交付标记在 v4 读者眼里是"上一代的水位"，坐标为 0 也不查——直接放行。
        Assert.Same(
            artifact,
            ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, V4.TypesOf(artifact.Events)));

        var wrong = new SessionFormatArtifact(
            V4.Header(id: "canonical-v4", createdAt: 1),
            0,
            [
                V4.Event("feedback/record", 0, 1, V4.Obj(), V4.Extra("ignorable", V4.Bool(true))),
                Marker(4).With("seq", V4.Num(1)).With("time", V4.Num(2)),
            ]);
        var rejected = Assert.ThrowsAny<Exception>(
            () => ReleasedV4Validation.RestoreReleasedV4Artifact(wrong, V4.TypesOf(wrong.Events)));
        Assert.Contains("wrong Session", rejected.Message, StringComparison.Ordinal);

        // 同一份坐标在**迁移路径**上也归迁移自己判：v3 标记说别人，切点是 0 时它落在本代范围里。
        var refusal = Assert.ThrowsAny<Exception>(() => V4.Restore(
            V4.Timed(
            [
                V4.Row("turn/start", V4.Obj(("turn", V4.Num(1)))),
                Marker(3).With("seq", V4.Num(1)).With("time", V4.Num(2)),
            ]),
            V4.Header(id: "canonical-v4", createdAt: 1, parent: "parent", version: 3)));
        Assert.Contains("wrong Session", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RetainsNativeCompactionCheckpointSourcesDuringRestoration()
    {
        var artifact = new SessionFormatArtifact(
            V4.Header(id: "compact-v4", createdAt: 1),
            0,
            [
                V4.Event("turn/start", 0, 1, V4.Obj(("turn", V4.Num(1)))),
                V4.Event(
                    "user/message",
                    1,
                    2,
                    V4.Obj(
                        ("id", V4.Str("input")),
                        ("role", V4.Str("user")),
                        ("source", V4.Obj(("kind", V4.Str("user")))),
                        ("content", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str("input")))))),
                    V4.Append()),
                V4.Event("compaction/start", 2, 3, V4.Obj(("compactionId", V4.Str("compact-1")), ("turn", V4.Num(1)))),
                V4.Event("compaction/summary", 3, 4, V4.Obj(
                    ("compactionId", V4.Str("compact-1")),
                    ("summary", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str("summary"))))),
                    ("shadowedRange", V4.Obj(("start", V4.Num(1)), ("end", V4.Num(1)))),
                    ("shadowedSeqs", V4.Arr(V4.Num(1))),
                    ("shadowedTokenCount", V4.Num(1)),
                    ("provider", V4.Str("mock")),
                    ("model", V4.Str("mock")))),
                V4.Event(
                    "user/message",
                    4,
                    5,
                    V4.Obj(
                        ("id", V4.Str("checkpoint")),
                        ("role", V4.Str("user")),
                        ("source", V4.Obj(("kind", V4.Str("compact-checkpoint")), ("compactionId", V4.Str("compact-1")))),
                        ("content", V4.Arr(V4.Obj(("type", V4.Str("text")), ("text", V4.Str("summary")))))),
                    V4.Extra("surfaceOp", V4.Obj(("op", V4.Str("replace")), ("startSeq", V4.Num(1)), ("endSeq", V4.Num(1)))),
                    // 引用集刻意乱序：它比的是集合，不是序列。
                    V4.Extra("sourceEventSeqs", V4.Arr(V4.Num(2), V4.Num(3), V4.Num(1)))),
                V4.Event("compaction/end", 5, 6, V4.Obj(("compactionId", V4.Str("compact-1")), ("turn", V4.Num(1)))),
                V4.Event("turn/end", 6, 7, V4.Obj(("turn", V4.Num(1)), ("reason", V4.Obj(("kind", V4.Str("completed")))))),
            ]);

        Assert.Same(
            artifact,
            ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, V4.TypesOf(artifact.Events)));
        V4.Partial(
            V4.O("""{"source":{"kind":"compact-checkpoint","compactionId":"compact-1"}}"""),
            artifact.Events[4].Data,
            "checkpoint source");
    }
}
