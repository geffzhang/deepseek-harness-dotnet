namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session.Format;

/// <summary>消息来源桥的边界：认识的造子类，不认识的**整段留着**（`C153` 收窄 → `C169` 补全）。</summary>
/// <remarks>
/// <para>
/// <b>这里换过一次政策，换的理由是"拒"本身读不回自己的语料。</b> §98 给桥加 `plugin:&lt;name&gt;`
/// 之后写下的判据是"只多认识一个形状，别的仍拒"。但上游 <c>MessageSourceMap</c> 是**开放**接口：
/// 二十来个包各自 <c>declare module</c> 声明私有 kind，`runtime-context` 这种核心自己产出的都在其中。
/// 于是"拒"的代价不是"少认识一种"，而是**迁移语料一份都读不回来**（`C169`）。
/// </para>
/// <para>
/// <b>不透明 ≠ 什么都认。</b> 现在的边界是：字段**一个都不解释**，整段对象原样留在
/// <see cref="OpaqueMessageSource"/> 里，写回时原样交出去。所以"半懂的日志"仍然不存在——
/// 半懂指的是"读了一半、剩下的扔了"，而这里一个字节都没扔。判据因此从"抛不抛"变成
/// **"往返之后字节相等"**：那才是"没丢东西"的直接证据。
/// </para>
/// </remarks>
public sealed class MessageSourceBridgeTests
{
    [Fact]
    public void PlainUserMessageRetainsItsSingletonSource()
    {
        var row = Bridge.Text(Bridge.UserMessage());
        var decoded = Assert.IsType<UserMessageEvent>(Rows.Decode(SessionFormatEvent.Snapshot(SessionJsonText.Parse(row))));
        Assert.Same(UserMessageSource.Instance, decoded.Message.Source);
        Assert.Equal(row, Bridge.Text(decoded));
    }

    [Theory]
    [InlineData("""{"kind":"user","extra":1}""")]
    [InlineData("""{"kind":"user","rpcId":"req-1","extra":{"future":true}}""")]
    [InlineData("""{"kind":"user","rpcId":"req-1","clientTimeZone":null}""")]
    public void UnmodelledUserSourceSurvivesUserMessageRoundTrip(string sourceJson)
    {
        var message = MessageReader.ReadUser(SessionJsonText.Parse(
            $$"""{"content":[],"source":{{sourceJson}},"role":"user","id":"mid"}"""), "test");

        var source = Assert.IsType<OpaqueMessageSource>(message.Source);
        Assert.Equal(sourceJson, SessionJsonText.Render(MessageJson.EncodeSource(source)));
    }

    [Theory]
    [InlineData(null, null, """{"kind":"user","rpcId":"req-1"}""")]
    [InlineData("UTC", null, """{"kind":"user","rpcId":"req-1","clientTimeZone":"UTC"}""")]
    [InlineData("Asia/Shanghai", """{"kind":"guest","guest":"g-1"}""",
        """{"kind":"user","rpcId":"req-1","clientTimeZone":"Asia/Shanghai","principal":{"kind":"guest","guest":"g-1"}}""")]
    public void BrowserPromptSurvivesUserMessageRoundTrip(string? zone, string? principal, string sourceJson)
    {
        var message = new UserMessage(new MessageId("mid"), [new TextBlock("continue")],
            new BrowserPromptSource("req-1", zone, principal is null ? null : System.Text.Json.JsonElement.Parse(principal)));
        var line = Bridge.Text(new UserMessageEvent(message) { Seq = Bridge.Seq, Time = 4, SurfaceOp = SurfaceOp.Append });
        var row = SessionFormatEvent.Snapshot(SessionJsonText.Parse(line));
        Assert.Equal(sourceJson, SessionJsonText.Render(Rows.DataMember(row, "source")));
        var decoded = Assert.IsType<UserMessageEvent>(Rows.Decode(row));
        var browser = Assert.IsType<BrowserPromptSource>(decoded.Message.Source);
        Assert.Equal("req-1", browser.RpcId);
        Assert.Equal(zone, browser.ClientTimeZone);
        Assert.Equal(principal, browser.Principal?.GetRawText());
        Assert.Equal(line, Bridge.Text(decoded));
    }

    [Fact]
    public void ReadsAPluginSourceByStrippingItsPrefix()
    {
        var source = MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse("{\"source\":{\"kind\":\"plugin:summary-fixture\"}}"),
            "test");

        var plugin = Assert.IsType<PluginMessageSource>(source);
        Assert.Equal("summary-fixture", plugin.Plugin);
        Assert.Equal("plugin:summary-fixture", plugin.Kind);
    }

    /// <summary>不认识的核心/插件 kind 也要读得回来，而且**字段一个都不许丢**。</summary>
    /// <remarks>
    /// 用 `goal`（上游 <c>goal/domain.ts</c> 声明的私有 kind）作样本：它有四个字段，
    /// 本仓一个都不建模。判据写成"往返字节相等"，而不是"读出来了"——
    /// 后者在"只留 kind、其余丢掉"的实现下也成立。
    /// </remarks>
    [Fact]
    public void PreservesAnUnmodelledSourceVerbatim()
    {
        const string Row =
            "{\"kind\":\"goal\",\"goalId\":\"g-1\",\"revision\":3,\"round\":2}";

        var source = MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse("{\"source\":" + Row + "}"),
            "test");

        var opaque = Assert.IsType<OpaqueMessageSource>(source);
        Assert.Equal("goal", opaque.Kind);
        Assert.Null(opaque.Form);

        // 写回：**逐字节相等**。少一个键都会让这一条红。
        var written = SessionJsonText.Render(MessageJson.EncodeSource(opaque));
        Assert.Equal(Row, written);
    }

    /// <summary>不透明来源也要把 `form` 判别出来——消费方按 `form` 分类的代码不能被迫退回字符串匹配。</summary>
    [Fact]
    public void ReadsTheFormOutOfAnUnmodelledSource()
    {
        var source = MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse(
                "{\"source\":{\"kind\":\"goal\",\"form\":\"notice\",\"summary\":\"round 2 settled\"}}"),
            "test");

        var opaque = Assert.IsType<OpaqueMessageSource>(source);
        var notice = Assert.IsType<NoticeMessageSourceForm>(opaque.Form);
        Assert.Equal("round 2 settled", notice.Summary);
    }

    /// <summary>核心自己产出的 `runtime-context` 是**建模**的，不是不透明。</summary>
    /// <remarks>
    /// 它是 `C169` 里挡路的第一个 kind：上游 `agent-loop/runtime-context.ts` 用
    /// <c>declare module</c> 把它混进 <c>MessageSourceMap</c>。"核心只产出四种来源"这句话只对
    /// **基础映射表**成立。
    /// </remarks>
    [Fact]
    public void ModelsTheCoreRuntimeContextSource()
    {
        var source = MessageReader.ReadSource(
            (SessionJsonObject)SessionJsonText.Parse(
                "{\"source\":{\"kind\":\"runtime-context\",\"form\":\"snapshot\","
                + "\"sections\":[{\"name\":\"time\",\"text\":\"2026-10-26\"}]}}"),
            "test");

        var runtime = Assert.IsType<RuntimeContextMessageSource>(source);
        Assert.Equal("runtime-context", runtime.Kind);
        var snapshot = Assert.IsType<SnapshotMessageSourceForm>(runtime.Form);
        var section = Assert.Single(snapshot.Sections);
        Assert.Equal("time", section.Name);
        Assert.Equal("2026-10-26", section.Text);
    }
}
