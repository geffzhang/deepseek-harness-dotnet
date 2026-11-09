namespace Dsh.Ai.ChatClient.Tests;

using Microsoft.Extensions.AI;

/// <summary>
/// §329 —— <c>C033</c> 硬约束「本仓 <c>DshChatClient</c> 必须永不返回
/// <c>ConversationId</c>」的**真入口**三条判据。
/// </summary>
/// <remarks>
/// <para>
/// 差异账 <c>C033.decision</c> ①：<c>ChatClientAgentOptions.ThrowOnChatHistoryProviderConflict</c>
/// 默认 <c>true</c> —— 一旦客户端回报 <c>ChatResponse.ConversationId</c>，同时配了
/// history provider 的 MAF Agent 会直接抛。本仓的方案是日志权威 ＋ 派生缓存，
/// 不让 MAF 通过 service conversation 接管历史，所以会话身份**只进不出**。
/// </para>
/// <para>
/// ⚠️ **判重（按观察点数到格）**：既有 <c>ResponseProjectionTests.Project_ShouldNeverSetConversationIdOrMessageId</c>
/// 直接调 <c>ChatResponseProjection.Project</c>（单元），
/// <c>RequestProjectionTests.Project_WhenConversationIdIsGiven_ShouldBecomeTheSessionId</c>
/// 直接调 <c>ChatRequestProjection.Project</c>（单元），
/// <c>DshReplayChatClientTests</c> 判的是另一个实现（回放客户端）。
/// 三条都**没有**经过 <c>DshChatClient.GetStreamingResponseAsync</c>／<c>GetResponseAsync</c>
/// 这条真入口 ⇒ 「单元判据 ≠ 入口判据」，本片钉的是整条链。
/// </para>
/// <para>
/// ⚠️ **结构恒真 ≠ 没得判**：投影单元从不设置 <c>ConversationId</c>，只判「null」会恒真。
/// 本片把牙齿放在**真入口可能被加回填**这一层：变异在 <c>DshChatClient</c> 里
/// 把 <c>request.SessionId</c> 写回 update／response，既有单元判据一条都不会红，
/// 只有这三条真入口判据会红。
/// </para>
/// <para>
/// ⚠️ **三条按观察点拆开**（§326/§327/§328 教训）：T1 只钉流式出口、
/// T2 只钉三档请求侧映射、T3 只钉非流式聚合出口；每条配「流真的跑完／文本逐字」
/// 的成功路径正对照，不把「零异常」当判据。
/// </para>
/// <para>
/// ⚠️ 规划路径 <c>tests/Dsh.Agent.Maf.Tests/ChatClientNeverReturnsConversationIdTests.cs</c>
/// **未采用**：被测对象 <c>DshChatClient</c> 住在 <c>Dsh.Ai.ChatClient</c>，
/// 夹具（<c>ScriptedStream</c>／<c>Inputs</c>／<c>Collect</c>）也在这个测试工程里。
/// </para>
/// </remarks>
public sealed class ChatClientConversationBoundaryTests
{
    [Fact]
    public async Task AStreamingTurnNeverReportsTheConversationIdBack()
    {
        var scripted = ScriptedStream.Of(
            new TextDeltaChunk(0, "a"),
            new FinishChunk(StopFinish.Instance));
        var client = Client(scripted);

        var updates = await Collect.AllAsync(client.GetStreamingResponseAsync(
            [Inputs.User("hi")],
            Inputs.Options(options => options.ConversationId = "conv-7")));

        // 本条**只钉流式出口**：正对照是流真跑完（两条 update、文本逐字），
        // 不是「因为整条循环被废掉所以没有回报」。
        Assert.Equal(2, updates.Count);
        Assert.Equal("a", updates[0].Text);
        Assert.All(updates, update => Assert.Null(update.ConversationId));
    }

    [Fact]
    public async Task EachTurnProjectsItsOwnConversationIdIntoTheSessionId()
    {
        var scripted = ScriptedStream.Of(new TextDeltaChunk(0, "x"));
        var client = Client(scripted);

        // 三档属性组合：给了身份 / 不给 / 换一个身份。
        // 第二档 null 承担「第一趟的身份没有被客户端缓存、没有累积到下一趟」。
        await Collect.AllAsync(client.GetStreamingResponseAsync(
            [Inputs.User("one")],
            Inputs.Options(options => options.ConversationId = "conv-7")));
        var second = await Collect.AllAsync(client.GetStreamingResponseAsync([Inputs.User("two")]));
        await Collect.AllAsync(client.GetStreamingResponseAsync(
            [Inputs.User("three")],
            Inputs.Options(options => options.ConversationId = "conv-9")));

        // 本条**只钉请求侧逐位映射**；正对照：三趟都真的发到了供应商。
        Assert.Equal(3, scripted.Enumerations);
        Assert.Single(second);
        Assert.Equal(
            new string?[] { "conv-7", null, "conv-9" },
            scripted.Requests.Select(request => request.SessionId).ToArray());
    }

    [Fact]
    public async Task TheBufferedAggregateNeverReportsAConversationId()
    {
        var scripted = ScriptedStream.Of(
            new TextDeltaChunk(0, "ok"),
            new FinishChunk(StopFinish.Instance));
        var client = Client(scripted);

        var response = await client.GetResponseAsync(
            [Inputs.User("hi")],
            Inputs.Options(options => options.ConversationId = "conv-9"));

        // 本条**只钉非流式聚合出口**；正对照：聚合结果确实带着流里的文本，不是空响应。
        Assert.Null(response.ConversationId);
        Assert.Equal("ok", response.Text);
    }

    private static DshChatClient Client(ScriptedStream scripted) =>
        new("deepseek", scripted.Stream, new DshChatClientOptions { Model = "m" });
}
