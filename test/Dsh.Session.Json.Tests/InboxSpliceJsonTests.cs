namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Format;

/// <summary>
/// <c>agent/inbox/spliced</c> 的编解码（键序 `C237`、读侧的拒收方向）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么这一片要单独判。</b> `inbox` 那一侧的判据全部走<b>强类型事件</b>：
/// 会话在内存里存的是 record，折叠拿到的也是 record，<c>SessionEventReader</c>
/// <b>一次都不会被调到</b>。也就是说"写出去"与"读回来"是两条独立的实现，
/// 只判一边的话另一边写错了没有任何东西会红——而症状是"今天写的日志明天读不回来"。
/// </para>
/// <para>
/// <b>判据落在渲染出来的文本上。</b> 键序与可选键的缺席在这一层是契约（`C237`），
/// 用对象相等断言会把两者一起放过。
/// </para>
/// </remarks>
public sealed class InboxSpliceJsonTests
{
    private static UserMessage Pending(string text = "hi", string id = "mid") =>
        new(new MessageId(id), [new TextBlock(text)], new UserMessageSource());

    private static AgentInboxSplicedEvent Splice(
        InboxTarget target,
        long start,
        IReadOnlyList<UserMessage> inserted,
        long? removedCount = null,
        bool canceled = false) =>
        new(target, start, inserted)
        {
            Seq = Bridge.Seq,
            Time = 4,
            RemovedCount = removedCount,
            Canceled = canceled,
        };

    /// <summary>载荷的键序照上游字面量：<c>target</c>、<c>start</c>、<c>removedCount</c>、<c>inserted</c>、<c>outcome</c>。</summary>
    /// <remarks>
    /// <c>removedCount</c> 在 <c>inserted</c> <b>之前</b>是容易记反的一处：直觉会先写
    /// "插了什么"再写"删了几条"，而上游的 <c>mutate</c> 是先展开 <c>removedCount</c>。
    /// 写反不影响读回来的值，只影响逐字节对账。
    /// </remarks>
    [Fact]
    public void Encode_WritesThePayloadInTheUpstreamOrder()
    {
        Assert.Equal(
            "{\"type\":\"agent/inbox/spliced\",\"seq\":3,\"time\":4,\"data\":"
            + "{\"target\":\"next-step\",\"start\":1,\"removedCount\":2,\"inserted\":[],\"outcome\":\"canceled\"}}",
            Bridge.Text(Splice(InboxTarget.NextStep, 1, [], removedCount: 2, canceled: true)));
    }

    /// <summary>两个可选键缺席时**不写**（不是写 <c>null</c>、也不是写 <c>false</c>）。</summary>
    [Fact]
    public void Encode_OmitsTheOptionalKeysWhenAbsent()
    {
        var encoded = Bridge.Text(Splice(InboxTarget.NextTurn, 0, [Pending()]));

        Assert.DoesNotContain("removedCount", encoded, StringComparison.Ordinal);
        Assert.DoesNotContain("outcome", encoded, StringComparison.Ordinal);
        Assert.Contains("\"inserted\":[{", encoded, StringComparison.Ordinal);
        Assert.Contains("\"role\":\"user\",\"id\":\"mid\"", encoded, StringComparison.Ordinal);
    }

    /// <summary>两种形状各往返一次，字节不变；取值也不变。</summary>
    /// <remarks>
    /// <b>"字节不变"比"字段相等"更严，而这一层要的正是前者</b>——同一段历史两次落盘
    /// 不同字节，检查点与日志就对不上账。顺带钉住 <c>removedCount: 0</c>：生产者不会写它，
    /// 但手写／旧版本造得出来，读进来再写出去不许把它抹掉。
    /// </remarks>
    [Fact]
    public void RoundTrip_PreservesTheExactBytesAndTheValues()
    {
        AgentInboxSplicedEvent[] cases =
        [
            Splice(InboxTarget.NextTurn, 0, [Pending()]),
            Splice(InboxTarget.NextStep, 3, [], removedCount: 1, canceled: true),
            Splice(InboxTarget.NextTurn, 2, [Pending("a", "m1")], removedCount: 0),
        ];

        foreach (var candidate in cases)
        {
            var decoded = Assert.IsType<AgentInboxSplicedEvent>(Rows.RoundTrip(candidate));
            Assert.Equal(Bridge.Text(candidate), Bridge.Text(decoded));
            Assert.Equal(candidate.Target.Value, decoded.Target.Value);
            Assert.Equal(candidate.Start, decoded.Start);
            Assert.Equal(candidate.RemovedCount, decoded.RemovedCount);
            Assert.Equal(candidate.Canceled, decoded.Canceled);
        }
    }

    [Fact]
    public void RoundTrip_AgentMessagePreservesRelayAttribution()
    {
        var message = new UserMessage(new MessageId("mid"), [new TextBlock("reply")],
            new AgentMessageSource("sender-42"));
        var splice = Splice(InboxTarget.NextTurn, 0, [message]);

        Assert.Contains(
            "\"source\":{\"kind\":\"agent-message\",\"form\":\"relay\",\"senderSessionId\":\"sender-42\"}",
            Bridge.Text(splice), StringComparison.Ordinal);
        var decoded = Assert.IsType<AgentInboxSplicedEvent>(Rows.RoundTrip(splice));
        var source = Assert.IsType<AgentMessageSource>(Assert.Single(decoded.Inserted).Source);
        Assert.IsType<RelayMessageSourceForm>(source.Form);
        Assert.Equal("sender-42", source.SenderSessionId);
    }

    /// <summary>认不出的 <c>target</c> 直接拒。</summary>
    /// <remarks>
    /// <b>不降级成"某一条列表"。</b> 猜一个目标会让一条改 <c>next-step</c> 的日志
    /// 静默落到 <c>next-turn</c> 上，而读的一方以为自己读到的是对的。
    /// </remarks>
    [Fact]
    public void Decode_RejectsAnUnknownTarget()
    {
        var row = Rows.Raw(
            ("type", "agent/inbox/spliced"),
            ("seq", 3L),
            ("time", 4L),
            ("data", SessionJson.Object(
                ("target", "next"),
                ("start", 0L),
                ("inserted", SessionJson.Array()))));

        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(row));
        Assert.Equal("session event at seq 3 target \"next\" is not a known inbox target", error.Message);
    }

    /// <summary>认不出的 <c>outcome</c> 直接拒，不读成"不是取消"。</summary>
    /// <remarks>
    /// <b>这一格的成本不对称。</b> 降级成 <see langword="false"/> 不会报错，症状是
    /// "取消通知静默消失"——而通知消失本身没有任何痕迹。上游的类型是字面量
    /// <c>'canceled'</c>，换一个词只可能意味着"更新的一版写了别的语义"。
    /// </remarks>
    [Fact]
    public void Decode_RejectsAnUnknownOutcome()
    {
        var row = Rows.Raw(
            ("type", "agent/inbox/spliced"),
            ("seq", 3L),
            ("time", 4L),
            ("data", SessionJson.Object(
                ("target", "next-turn"),
                ("start", 0L),
                ("inserted", SessionJson.Array()),
                ("outcome", "dropped"))));

        var error = Assert.Throws<SessionFormatException>(() => Rows.Decode(row));
        Assert.Equal(
            "session event at seq 3 outcome \"dropped\" is not a known inbox splice outcome",
            error.Message);
    }

    /// <summary><c>inserted</c> 里的元素必须读得成一条用户消息。</summary>
    /// <remarks>
    /// <b>"读得成"这件事在 schema 那一层不判</b>（上游 <c>z.custom</c> 不校验元素），
    /// 所以这一层是唯一的关口。放进一个不是消息的值必须当场拒，
    /// 而不是留到折叠时变成一条空消息。
    /// </remarks>
    [Fact]
    public void Decode_RejectsAnInsertedElementThatIsNotAMessage()
    {
        var row = Rows.Raw(
            ("type", "agent/inbox/spliced"),
            ("seq", 3L),
            ("time", 4L),
            ("data", SessionJson.Object(
                ("target", "next-turn"),
                ("start", 0L),
                ("inserted", SessionJson.Array(SessionJsonNumber.Of(1L))))));

        Assert.Throws<SessionFormatException>(() => Rows.Decode(row));
    }
}
