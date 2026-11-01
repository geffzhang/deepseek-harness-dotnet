namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Format;

/// <summary>
/// 审批那三条事件的线格式，以及 <c>user-approval</c> 那个消息来源。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么这些判据住在这里而不是 `Dsh.Approval.Tests`。</b> 上游有一条判据
/// （"omits absent optional fields from the asked audit event"）判的是
/// <c>Object.keys(appended[0].data)</c>——JS 里"键不存在"与"值是 <c>null</c>"分得开。
/// 本仓内存里的 <see cref="ApprovalAskedEvent"/> 永远有那两个属性，"键不存在"只存在于
/// **写出去的那份字节**里，所以那一半只能落在这一层；服务那一侧只判"服务没编"。
/// </para>
/// <para>
/// <b>读侧是另一个实现，必须单独判。</b> 会话在内存里存的是 record，折叠拿到的也是 record，
/// <see cref="SessionEventReader"/> 一次都不会被调到——只判写一侧的话，"今天写的日志明天读不回来"
/// 没有任何东西会红。三个 <c>TryParse</c> 的失败方向（越界的 <c>outcome</c>、越界的
/// <c>policy</c>、越界的 <c>source</c>）各判一次，因为它们的处置是**抛**而不是落回默认值：
/// 落回 <c>unavailable</c> 会把"日志里有第五种结局"静默改写成"当时没人应答"。
/// </para>
/// </remarks>
public sealed class ApprovalEventJsonTests
{
    /// <summary><c>approval/asked</c> 一对应有的全部键，按上游展开顺序。</summary>
    [Fact]
    public void Encode_AskedWritesIdAndToolNameAndOmitsTheAbsentOptionals()
    {
        Assert.Equal(
            "{\"type\":\"approval/asked\",\"seq\":3,\"time\":4,\"data\":{\"id\":\"req-1\",\"toolName\":\"echo\"}}",
            Bridge.Text(Asked()));
    }

    /// <summary>两个可选键在场时按 <c>callId</c> 再 <c>reason</c> 的顺序写。</summary>
    /// <remarks>
    /// <b>顺序与"写不写"是两件事，各有一条判据。</b> 上游的条件展开是
    /// <c>...req.callId !== undefined ? { callId } : {}</c> 紧跟着 <c>...req.reason !== undefined ? { reason } : {}</c>，
    /// 于是键序由源码顺序决定；写反不影响读回来的值，只影响逐字节对账。
    /// </remarks>
    [Fact]
    public void Encode_AskedWritesTheOptionalsInTheUpstreamOrder()
    {
        Assert.Equal(
            "{\"type\":\"approval/asked\",\"seq\":3,\"time\":4,\"data\":"
            + "{\"id\":\"req-1\",\"toolName\":\"echo\",\"callId\":\"call-1\",\"reason\":\"hook says ask\"}}",
            Bridge.Text(Asked("call-1", "hook says ask")));
    }

    /// <summary>四个结局的落盘拼法各写一遍。</summary>
    /// <param name="wire">线上的拼法。</param>
    /// <param name="outcome">对应的枚举值。</param>
    [Theory]
    [InlineData("allowed-once", ApprovalOutcome.AllowedOnce)]
    [InlineData("rejected", ApprovalOutcome.Rejected)]
    [InlineData("cancelled", ApprovalOutcome.Cancelled)]
    [InlineData("unavailable", ApprovalOutcome.Unavailable)]
    public void Encode_DecidedWritesTheWireSpellingOfEveryOutcome(string wire, ApprovalOutcome outcome)
    {
        Assert.Equal(
            "{\"type\":\"approval/decided\",\"seq\":3,\"time\":4,\"data\":{\"id\":\"req-1\",\"outcome\":\""
            + wire + "\"}}",
            Bridge.Text(new ApprovalDecidedEvent(new ApprovalRequestId("req-1"), outcome) { Seq = Bridge.Seq, Time = 4 }));
    }

    /// <summary><c>approval/policy</c> 只写拼法，<c>source</c> 按在不在场写。</summary>
    /// <param name="delegation">是否为派发种进来的覆盖。</param>
    /// <param name="expected">期望的整行。</param>
    /// <remarks>
    /// <b><c>source</c> 只有一个合法值，所以它是"在不在场"而不是一个字符串。</b>
    /// 写成 <c>"source": null</c> 或 <c>"source": "manual"</c> 都会被读侧硬拒——
    /// 前者是上游产不出的形状，后者是没人定义过的语义。
    /// </remarks>
    [Theory]
    [InlineData(false, "{\"type\":\"approval/policy\",\"seq\":3,\"time\":4,\"data\":{\"policy\":\"never\"}}")]
    [InlineData(true, "{\"type\":\"approval/policy\",\"seq\":3,\"time\":4,\"data\":{\"policy\":\"never\",\"source\":\"delegation\"}}")]
    public void Encode_PolicyWritesTheWireSpellingAndOnlyTheDelegationMarker(bool delegation, string expected)
    {
        Assert.Equal(
            expected,
            Bridge.Text(new ApprovalPolicyEvent(ApprovalPolicy.Never, delegation) { Seq = Bridge.Seq, Time = 4 }));
    }

    /// <summary>三种形状各往返一次，字节不变。</summary>
    /// <remarks>
    /// <b>"字节不变"比"字段相等"更严，而这一层要的正是前者。</b> 同一段历史两次落盘不同字节，
    /// 检查点与日志就对不上账。四支用例里"asked 带可选键"与"asked 不带"各一遍，
    /// 因为读侧对缺席的处理与在场的处理是两条分支。
    /// </remarks>
    [Theory]
    [MemberData(nameof(RowsInPlay))]
    public void RoundTrip_PreservesTheExactBytes(SessionEvent @event)
    {
        var written = Bridge.Text(@event);
        Assert.Equal(written, Bridge.Text(Rows.RoundTrip(@event)));
    }

    /// <summary>四种往返形状。</summary>
    public static TheoryData<SessionEvent> RowsInPlay => new()
    {
        Asked(),
        Asked("call-1", "hook says ask"),
        new ApprovalDecidedEvent(new ApprovalRequestId("req-1"), ApprovalOutcome.Cancelled) { Seq = Bridge.Seq, Time = 4 },
        new ApprovalPolicyEvent(ApprovalPolicy.Never, IsDelegation: true) { Seq = Bridge.Seq, Time = 4 },
    };

    /// <summary>词表之外的结局在读侧**抛**，不落回 <c>unavailable</c>。</summary>
    [Fact]
    public void Decode_RejectsAnOutcomeOutsideTheVocabulary()
    {
        var error = Assert.Throws<SessionFormatException>(
            () => DecodePayload("approval/decided", "{\"id\":\"req-1\",\"outcome\":\"yolo\"}"));

        Assert.Contains("is not a known outcome", error.Message, StringComparison.Ordinal);
    }

    /// <summary>词表之外的策略同样抛。</summary>
    [Fact]
    public void Decode_RejectsAPolicyOutsideTheVocabulary()
    {
        var error = Assert.Throws<SessionFormatException>(
            () => DecodePayload("approval/policy", "{\"policy\":\"sometimes\"}"));

        Assert.Contains("is not a known policy", error.Message, StringComparison.Ordinal);
    }

    /// <summary><c>source</c> 只有一个合法值，别的值一律拒。</summary>
    /// <remarks>
    /// <b>这一格与"结局越界"不同：它拒的是一个**枚举值**，不是词表外的拼法。</b>
    /// 上游的类型是 <c>source?: 'delegation'</c>，写别的根本编译不过；本仓从字节读进来，
    /// 于是"编译不过"必须换成"读的时候抛"。
    /// </remarks>
    [Fact]
    public void Decode_RejectsAPolicySourceOtherThanDelegation()
    {
        var error = Assert.Throws<SessionFormatException>(
            () => DecodePayload("approval/policy", "{\"policy\":\"ask\",\"source\":\"manual\"}"));

        Assert.Contains("is not a known source", error.Message, StringComparison.Ordinal);
    }

    /// <summary><c>user-approval</c> 来源写出的形状就是它自己（没有 <c>form</c>）。</summary>
    /// <remarks>
    /// <b>这一条判的是"策略切换那句通知写得进日志"。</b> 上游 <c>setPolicy</c> 造的消息来源是
    /// <c>{ kind: 'user-approval' }</c>（不带 <c>form</c>）；本仓没有这一支时，
    /// <c>Session.append</c> 会在编码那一刻抛——而它只在那句通知真落盘时才走到。
    /// </remarks>
    [Fact]
    public void Encode_UserApprovalSourceWritesOnlyItsKind()
    {
        var source = new UserApprovalMessageSource();

        Assert.Equal("{\"kind\":\"user-approval\"}", SessionJsonText.Render(MessageJson.EncodeSource(source)));
        Assert.Equal("user-approval", source.Kind);
        Assert.Null(MessageSources.FormOf(source));
    }

    /// <summary>读得回来，而且判别落在同一个 kind 上。</summary>
    [Fact]
    public void Decode_UserApprovalSourceRoundTripsByteForByte()
    {
        const string Row = "{\"kind\":\"user-approval\"}";
        var read = MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse("{\"source\":" + Row + "}"),
            "test");

        Assert.IsType<UserApprovalMessageSource>(read);
        Assert.Equal(Row, SessionJsonText.Render(MessageJson.EncodeSource(read)));
    }

    /// <summary>带 <c>form</c> 的 <c>user-approval</c> 也读得回来（上游那个 kind 是可带 form 的）。</summary>
    /// <remarks>
    /// <b>上游把它声明成 <c>{ kind: 'user-approval' } &amp; ContextFormed</c>。</b>
    /// 本仓的服务今天不写 <c>form</c>，但读侧必须收得下——否则一条上游写下的日志会在这里
    /// 被读成"来源丢失"。
    /// </remarks>
    [Fact]
    public void Decode_UserApprovalSourceAcceptsAForm()
    {
        const string Row = "{\"kind\":\"user-approval\",\"form\":\"notice\",\"summary\":\"policy changed\"}";
        var read = MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse("{\"source\":" + Row + "}"),
            "test");

        var source = Assert.IsType<UserApprovalMessageSource>(read);
        Assert.Equal("notice", MessageSources.FormOf(source)?.Kind);
        Assert.Equal(Row, SessionJsonText.Render(MessageJson.EncodeSource(read)));
    }

    /// <summary>造一条 <c>approval/asked</c>。</summary>
    /// <param name="callId">工具调用 id；省略表示提问方没有。</param>
    /// <param name="reason">原因；省略表示没给。</param>
    /// <returns>事件。</returns>
    private static ApprovalAskedEvent Asked(string? callId = null, string? reason = null) =>
        new(
            new ApprovalRequestId("req-1"),
            "echo",
            callId is null ? null : new ToolCallId(callId),
            reason)
        {
            Seq = Bridge.Seq,
            Time = 4,
        };

    /// <summary>手搓一条审批记录并读回来。</summary>
    /// <param name="type">事件类型。</param>
    /// <param name="payload">载荷 JSON。</param>
    /// <returns>读回来的事件。</returns>
    /// <remarks>
    /// <b>畸形载荷用手搓的键值对造。</b> 越界的 <c>outcome</c> / <c>policy</c> / <c>source</c>
    /// 正是**编码器永远产不出**的形状，用编码器造不出来，只能直接拼一条记录。
    /// </remarks>
    private static SessionEvent DecodePayload(string type, string payload) =>
        Rows.Decode(Rows.Raw(
            ("type", new SessionJsonString(type)),
            ("seq", SessionJsonNumber.Of(3)),
            ("time", SessionJsonNumber.Of(4)),
            ("data", SessionJsonText.Parse(payload))));
}
