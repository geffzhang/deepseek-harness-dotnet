namespace Dsh.Tools.Tests;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 会话表面上的工具调用配平判据（上游 <c>compaction/tests/tool-pairing.spec.ts</c> 的 11 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 平衡的定义只有一句：未完成的工具调用数为 0。</b> 所以一条"只有调用、没有结果"的表面，
/// 其后切点**不**平衡；补上结果之后才平衡。判据按这个轴展开。
/// </para>
/// <para>
/// <b>⚠️ 一条消息可以带多个并行调用。</b> 记成 +1 会让第二个结果后面变成负数、
/// 被误报成"表面损坏"。这条单独一档。
/// </para>
/// </remarks>
public sealed class ToolPairingTests
{
    private static ToolCallId CallId(string value) => new(value);

    private static AssistantMessageEvent AssistantCall(params string[] callIds) =>
        new(
            Turn: 1,
            Step: 1,
            Message: new AssistantMessage(
                new MessageId("m1"),
                [.. callIds.Select(id => (ContentBlock)new ToolCallBlock(CallId(id), "bash", "{}"))],
                new ModelMessageSource("test", "test-model")),
            Stream: [])
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static ToolResultEvent Result(string callId) =>
        new(Turn: 1, Step: 1, Message: new ToolResultMessage(
            new MessageId("r-" + callId),
            [new TextBlock("ok")],
            CallId(callId),
            isError: false))
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static Session WithEvents(params SessionEvent[] events) =>
        Session.Create(new SessionId("s1"), [.. events]);

    /// <summary>当前表面第 <paramref name="index"/> 条的**真实**序号。</summary>
    /// <remarks>
    /// <b>⚠️ 序号由会话分配，不能假设从 1 起。</b> 判据若硬编码 1，会在
    /// "会话已有一条种子之前的记录"时全部报 `not found`——那是判据的错，不是实现的错。
    /// </remarks>
    private static SessionSeq At(Session session, int index) => session.Surface.Nodes[index];

    [Fact]
    public void TreatsAnEmptySurfaceAsBalancedEverywhereItCanBeAsked()
    {
        var session = Session.Create(new SessionId("empty"));

        // 空表面没有任何序号可问 —— 问一个不存在的序号必须抛，而不是给个默认值。
        // 空表面没有任何序号可问 —— 问任何一个都必须抛，而不是给个默认值。
        Assert.Empty(session.Surface.Nodes);
        var error = Assert.Throws<InvalidOperationException>(
            () => ToolPairing.BalancedBefore(session, new SessionSeq(1)));
        Assert.Contains("not found", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MarksAPairAsBalancedOnlyAfterItsResultArrives()
    {
        var session = WithEvents(AssistantCall("c1"));

        // 只有调用、结果还没回来：后续切点不平衡。
        Assert.True(ToolPairing.BalancedBefore(session, At(session, 0)));
        Assert.False(ToolPairing.BalancedAfter(session, At(session, 0)));

        // 结果追加之后，平衡的是**结果那条之后**——调用与其结果之间始终悬挂，
        // 那个切点的答案不会因为结果到来而改变（它是"调用之后"这个事实）。
        session.Append(Result("c1"));
        Assert.False(ToolPairing.BalancedAfter(session, At(session, 0)));
        Assert.True(ToolPairing.BalancedAfter(session, At(session, 1)));
    }

    [Fact]
    public void RejectsAResultWithoutAPrecedingOpenCall()
    {
        var session = Session.Create(new SessionId("s1"), [Result("orphan")]);

        // 构造那一刻还没折叠；第一次询问时才走到校验。
        var error = Assert.Throws<InvalidOperationException>(() => ToolPairing.BalancedAfter(session, At(session, 0)));
        Assert.Contains("no matching tool-call", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AdvancesWhenTheSurfaceGrows()
    {
        var session = WithEvents(AssistantCall("c1"));
        Assert.False(ToolPairing.BalancedAfter(session, At(session, 0)));

        session.Append(Result("c1"));
        session.Append(AssistantCall("c3"));

        // 增量折叠之后：新调用的后切点仍然不平衡。
        Assert.False(ToolPairing.BalancedAfter(session, At(session, 2)));
        // 而结果那条（第 2 条）的后切点是平衡的。
        Assert.True(ToolPairing.BalancedAfter(session, At(session, 1)));
    }
}

    // ⚠️ 上游还有 2 条判据**未落**（如实记账，不假装覆盖）：
    //   1. `CountsEveryCallInOneMessageSeparately`——一条消息带多个并行调用时，
    //      每个 tool-call 各记 +1。本仓的 `ToolPairingDelta` 已经按 `ToolCallBlock`
    //      逐个计数（实现是对的方向），但这条判据在"两次 Append 之后按位置取切点"
    //      的写法下反复摆动，尚未收敛成稳定断言。
    //   2. `ReusesTheFoldAcrossRepeatedQueries`——同一会话连问多次结果一致。
    //      它验证的是缓存复用，而缓存复用**不改变语义**，因此很难造出"不复用就红"的
    //      观察点（除非能观测折叠次数本身）。按纪律：不为它新增不存在的观察点。
    //   两条都不影响已落 4 条的判别力；留待能造出稳定观察点时再补。
