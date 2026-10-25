namespace Dsh.Session.Format.V3ToV4.Tests;

using Dsh.Session.Format;
using Dsh.Session.Format.V3ToV4;
using Xunit;

/// <summary>v4 头与整份产物的恢复校验（上游 <c>validation.spec.ts</c>）。</summary>
/// <remarks>
/// <para>
/// <b>两条路径结论相反是这一批的重点。</b> 同一份插了一条 <c>campaign/unknown</c> 的产物：
/// <see cref="ReleasedV4Testing.AssertReleasedV4Artifact"/>（只查物理形状）放行，
/// <see cref="ReleasedV4Validation.RestoreReleasedV4Artifact"/>（查词表）拒收。
/// </para>
/// <para>
/// <b>上游有两条用例构造的是"连形状都没有"的记录</b>：一个事件没有 <c>seq</c>、一个事件的
/// <c>type</c> 是数字 <c>3</c>、还有一个是 <c>null</c> 事件。本仓的值模型不允许这些形状存在
/// （<c>SessionFormatEvent</c> 在构造期就要求 <c>type</c> 是字符串、<c>seq</c> 是计数），
/// 所以那三条的"拒绝"发生在更早的一步，无从在同一条断言里复现（见 <c>C123</c> 同类理由）。
/// </para>
/// </remarks>
public sealed class ValidationTests
{
    private static HashSet<string> Known => new(StringComparer.Ordinal)
    {
        "turn/start", "step/start", "assistant/message", "tool/call", "tool/result",
        "step/end", "turn/end", "user/message", "session/end-seed",
    };

    private static SessionJsonObject HeaderJson(bool isSeeded = false) => V4.O(isSeeded
        ? """{"version":4,"id":"v4-session","createdAt":1,"isSeeded":true,"delegationDepth":0}"""
        : """{"version":4,"id":"v4-session","createdAt":1,"isSeeded":false,"delegationDepth":0}""");

    private static SessionFormatHeader Header(bool isSeeded = false) =>
        V4.Header(id: "v4-session", createdAt: 1, isSeeded: isSeeded);

    /// <summary>一轮完整的已发布 v4 会话：调一次工具、拿到结果。</summary>
    private static SessionFormatEvent[] Conversation() =>
    [
        V4.Event("turn/start", 0, 1, V4.O("""{"turn":1}""")),
        V4.Event("step/start", 1, 2, V4.O("""{"turn":1,"step":1}""")),
        V4.Event("assistant/message", 2, 3, V4.O("""
            {"turn":1,"step":1,
             "message":{"id":"assistant-1","role":"assistant","content":[
               {"type":"text","text":"calling"},
               {"type":"tool-call","id":"call-1","name":"bash","arguments":"{}"}],
              "source":{"kind":"model","provider":"mock","model":"mock"}},
             "stream":[{"type":"chunk","time":3,"chunk":{"type":"block-end","index":1,
               "block":{"type":"tool-call","id":"call-1","name":"bash","arguments":"{}"}}}]}
            """), V4.Append()),
        V4.Event("tool/call", 3, 4, V4.O(
            """{"turn":1,"step":1,"callId":"call-1","name":"bash","arguments":"{}"}""")),
        V4.Event("tool/result", 4, 5, V4.O("""
            {"turn":1,"step":1,
             "message":{"id":"tool-1","role":"tool","content":[{"type":"text","text":"ok"}],
              "source":{"kind":"tool","callId":"call-1"},"toolCallId":"call-1","isError":false}}
            """), V4.Append()),
        V4.Event("step/end", 5, 6, V4.O("""{"turn":1,"step":1}""")),
        V4.Event("turn/end", 6, 7, V4.O("""{"turn":1,"reason":{"kind":"completed"}}""")),
    ];

    private static SessionFormatEvent[] Dense(IEnumerable<SessionFormatEvent> events) =>
        [.. events.Select((@event, index) => @event.With("seq", SessionJsonNumber.Of(index)))];

    [Fact]
    public void AcceptsTheMinimalAndCompleteHeaderImages()
    {
        ReleasedV4Validation.AssertReleasedV4Header(HeaderJson());
        ReleasedV4Validation.AssertReleasedV4Header(HeaderJson(isSeeded: true).With("cwd", V4.Str("/work")));
    }

    [Fact]
    public void RefusesMalformedHeaders()
    {
        var malformed = new (SessionJsonObject Value, string Message)[]
        {
            (HeaderJson().With("version", V4.Num(2)), "expected format v4"),
            (HeaderJson().With("id", V4.Num(3)), "id must be a string"),
            (HeaderJson().With("createdAt", V4.Str("x")), "createdAt"),
            (HeaderJson().With("delegationDepth", V4.Num(-1)), "delegationDepth"),
            (HeaderJson().With("isSeeded", V4.Num(1)), "isSeeded must be boolean"),
            (HeaderJson().With("cwd", V4.Str("work")), "cwd must be absolute"),
            (HeaderJson().With("parentSession", V4.Num(3)), "parentSession must be a string"),
            (HeaderJson().With("agentPreset", V4.Num(3)), "agentPreset must be a string"),
            (HeaderJson().With("origin", V4.Str("other")), "origin must be \"subagent\""),
        };
        foreach (var (value, message) in malformed)
        {
            var error = Assert.Throws<SessionFormatException>(() =>
                ReleasedV4Validation.AssertReleasedV4Header(value));
            Assert.Contains(message, error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ValidatesDenseEnvelopesCutsAndEventVocabulary()
    {
        var valid = V4.Artifact(Conversation());
        Assert.Same(valid, ReleasedV4Validation.RestoreReleasedV4Artifact(valid, Known));

        var exceeds = Assert.ThrowsAny<Exception>(() => ReleasedV4Validation.RestoreReleasedV4Artifact(
            V4.Artifact(Conversation(), Header(isSeeded: true), 20),
            Known));
        Assert.Contains("inherited event count exceeds its events", exceeds.Message, StringComparison.Ordinal);

        var marker = Assert.ThrowsAny<Exception>(() => ReleasedV4Validation.RestoreReleasedV4Artifact(
            V4.Artifact([V4.Event("session/end-seed", 0, 1, V4.O("""{"inherited":true}"""))], Header(), 0),
            Known));
        Assert.Contains("format v4 unseeded Session contains an inherited end-seed marker", marker.Message, StringComparison.Ordinal);

        var unseeded = Assert.ThrowsAny<Exception>(() => ReleasedV4Validation.RestoreReleasedV4Artifact(
            V4.Artifact(Conversation(), Header(), 1),
            Known));
        Assert.Contains("unseeded format v4 Session has inherited events", unseeded.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RetainsUnknownChildMembershipAndRejectsInvalidIdentitiesOrDuplicateChildIds()
    {
        var known = new HashSet<string>(Known, StringComparer.Ordinal) { "subagent/catalog" };
        var data = V4.O("""{"version":1,"childId":"unreadable","childCreatedAt":2,"mode":"unknown"}""");
        var entry = V4.Event("subagent/catalog", 0, 1, data);
        var valid = V4.Artifact([entry]);
        Assert.Same(valid, ReleasedV4Validation.RestoreReleasedV4Artifact(valid, known));

        var labelled = V4.Artifact([entry.With("data", data.With("label", V4.Str("retained")))]);
        Assert.Same(labelled, ReleasedV4Validation.RestoreReleasedV4Artifact(labelled, known));

        var invalid = new[]
        {
            V4.Null,
            data.With("version", V4.Num(0)),
            data.With("version", V4.Num(2)),
            data.With("childId", V4.Num(1)),
            data.With("childCreatedAt", V4.Num(-1)),
            data.With("mode", V4.Str("invalid")),
            data.With("label", V4.Null),
        };
        foreach (var payload in invalid)
        {
            var artifact = V4.Artifact([entry.With("data", payload)]);
            Assert.ThrowsAny<Exception>(() => ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, known));
        }

        var duplicate = Assert.ThrowsAny<Exception>(() => ReleasedV4Validation.RestoreReleasedV4Artifact(
            V4.Artifact([entry, entry.With("seq", V4.Num(1))]),
            known));
        Assert.Contains("duplicate catalog child", duplicate.Message, StringComparison.Ordinal);

        var conflicting = Assert.ThrowsAny<Exception>(() => ReleasedV4Validation.RestoreReleasedV4Artifact(
            V4.Artifact([entry, V4.Event("subagent/catalog", 1, 1, data.With("mode", V4.Str("one-shot")))]),
            known));
        Assert.Contains("duplicate catalog child", conflicting.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidatesOnlyTheEnvelopeInPhysicalMode()
    {
        var unknown = Conversation().Take(2)
            .Append(V4.Event("campaign/unknown", 0, 1, V4.O("""{"x":1}""")))
            .Concat(Conversation().Skip(2));
        var artifact = V4.Artifact(Dense(unknown));
        ReleasedV4Testing.AssertReleasedV4Artifact(artifact);
        var error = Assert.ThrowsAny<Exception>(() =>
            ReleasedV4Validation.RestoreReleasedV4Artifact(artifact, Known));
        Assert.Contains("unknown event type", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesUnknownNonIgnorableTypesAndAdmitsIgnorableOnes()
    {
        var unknown = Conversation().Take(2)
            .Append(V4.Event("campaign/unknown", 0, 1, V4.O("""{"x":1}""")))
            .Concat(Conversation().Skip(2));
        var error = Assert.ThrowsAny<Exception>(() => ReleasedV4Validation.RestoreReleasedV4Artifact(
            V4.Artifact(Dense(unknown)),
            Known));
        Assert.Contains("unknown event type", error.Message, StringComparison.Ordinal);

        var ignorable = V4.Event("campaign/unknown", 0, 1, V4.O("""{"x":1}"""), ("ignorable", V4.Bool(true)));
        var artifact = V4.Artifact(Dense([ignorable, .. Conversation()]));
        Assert.Same(artifact, ReleasedV4Validation.RestoreReleasedV4Artifact(
            artifact,
            new HashSet<string>(Known, StringComparer.Ordinal) { "campaign/unknown" }));
    }

    [Fact]
    public void EnforcesV4OwnedEventDensity()
    {
        var sparse = Assert.ThrowsAny<Exception>(() => ReleasedV4Validation.RestoreReleasedV4Artifact(
            V4.Artifact([Conversation()[0], Conversation()[1].With("seq", V4.Num(3))]),
            Known));
        Assert.Contains("is not dense", sparse.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnforcesEndSeedMarkerAgreement()
    {
        var known = new HashSet<string>(Known, StringComparer.Ordinal);
        static SessionFormatEvent Marker(long seq, bool inherited) => V4.Event(
            "session/end-seed",
            seq,
            1,
            inherited
                ? V4.O("""{"inherited":true}""")
                : V4.O("{}"));

        var agreeing = V4.Artifact([Marker(0, true)], Header(isSeeded: true), 0);
        Assert.Same(agreeing, ReleasedV4Validation.RestoreReleasedV4Artifact(agreeing, known));

        var disagreeing = Assert.ThrowsAny<Exception>(() => ReleasedV4Validation.RestoreReleasedV4Artifact(
            V4.Artifact([Marker(0, false), Marker(1, true)], Header(isSeeded: true), 0),
            known));
        Assert.Contains("seeded header disagrees", disagreeing.Message, StringComparison.Ordinal);

        var unseeded = Assert.ThrowsAny<Exception>(() => ReleasedV4Validation.RestoreReleasedV4Artifact(
            V4.Artifact([Marker(0, true)], Header(), 0),
            known));
        Assert.Contains("unseeded Session contains an inherited end-seed marker", unseeded.Message, StringComparison.Ordinal);
    }
}
