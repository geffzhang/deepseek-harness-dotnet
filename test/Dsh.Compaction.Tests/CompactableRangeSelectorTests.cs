namespace Dsh.Compaction.Tests;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// 可压缩区间选址的判据（上游 <c>compaction-basic/region.ts</c> 的 <c>selectCompactableRange</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这组判据的轴是三条约束，缺一条都会压坏东西：</b>
/// ① 保留至少 <c>retainTokens</c> 的近期尾巴；② 绝不切开工具调用与结果；
/// ③ 开头的 <c>system/message</c> 不纳入区间。
/// </para>
/// <para>
/// <b>⚠️ 两边的对齐也必须判。</b> 计量的节点若与表面不逐位一致，算法会选中完全错误的区间，
/// 而**那种错误没有任何症状**：压缩照样成功，只是压掉了不该压的历史。
/// </para>
/// </remarks>
public sealed class CompactableRangeSelectorTests
{
    private static AssistantMessageEvent AssistantCall(string callId) =>
        new(
            Turn: 1,
            Step: 1,
            Message: new AssistantMessage(
                new MessageId("m-" + callId),
                [new ToolCallBlock(new ToolCallId(callId), "bash", "{}")],
                new ModelMessageSource("test", "test-model")),
            Stream: [])
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static ToolResultEvent Result(string callId) =>
        new(Turn: 1, Step: 1, Message: new ToolResultMessage(
            new MessageId("r-" + callId),
            [new TextBlock("ok")],
            new ToolCallId(callId),
            isError: false))
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static UserMessageEvent Turn(string text) =>
        new(new UserMessage(
            new MessageId("u-" + text),
            [new TextBlock(text)],
            UserMessageSource.Instance))
        {
            SurfaceOp = SurfaceOp.Append,
        };

    /// <summary>
    /// 造一个带连续序号的会话。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 种子事件必须从 <c>Seq = 0</c> 起连续</b>（<c>Session.Create</c> 会校验）。
    /// 不在这里统一赋值，每条判据都要自己算一遍序号，而算错时的报错（<c>seed event at index N has seq M</c>）
    /// 说的是会话装配问题，不是被判的那个算法——那会把失败指向错误的地方。
    /// </remarks>
    private static Session WithEvents(params SessionEvent[] events)
    {
        // ⚠️ 序号由会话自己分配：`SessionEvent.Seq` 是 init-only，拿到实例后改不了；
        //    而 `Session.Create` 的种子要求"从 0 起连续"。所以先建空会话，再逐条 Append。
        var session = Session.Create(new SessionId("s1"));
        foreach (var @event in events)
        {
            session.Append(@event);
        }

        return session;
    }

    /// <summary>按表面顺序给每个节点同样的 token 数。</summary>
    private static TokenMeasurement Measure(Session session, long tokensPerNode) =>
        new([.. session.Surface.Nodes.Select(seq => new TokenSurfaceNode(seq, tokensPerNode))]);

    [Fact]
    public void ReturnsNullForAnEmptyMeasurement()
    {
        var session = Session.Create(new SessionId("empty"));

        Assert.Null(CompactableRangeSelector.Select(session, new TokenMeasurement([]), retainTokens: 0));
    }

    [Fact]
    public void KeepsTheRecentTailWithinTheRetainBudget()
    {
        // 四个节点各 10 token，保留预算 25 ⇒ 尾巴至少吃满 25（三个节点）
        // ⇒ 可压的只剩第一个。
        var session = WithEvents(Turn("a"), Turn("b"), Turn("c"), Turn("d"));

        var range = CompactableRangeSelector.Select(session, Measure(session, 10), retainTokens: 25);

        Assert.NotNull(range);
        Assert.Equal(session.Surface.Nodes[0], range.Value.Start);
        Assert.Equal(session.Surface.Nodes[0], range.Value.End);
    }

    [Fact]
    public void ReturnsNullWhenTheBudgetAlreadyCoversEverything()
    {
        // 保留预算吃掉整个表面 ⇒ 没有可压的。
        var session = WithEvents(Turn("a"), Turn("b"));

        Assert.Null(CompactableRangeSelector.Select(session, Measure(session, 10), retainTokens: 100));
    }

    [Fact]
    public void StopsShrinkingAtAToolPairBoundary()
    {
        // ⚠️ 这是本片最要紧的一条：绝不切开 assistant 的工具调用与它的结果。
        //
        // ⚠️ **这条判据的第一版场景选错了**（§577 变异 M3 不咬）：我用了
        //    `[调用 c1] [结果 c1] [轮次 x]`——那个表面上每个切点本来就平衡，
        //    收缩分支一次都没被触发，于是"去掉收缩"不影响结果。
        //    而且它断言的 `BalancedAfter(range.End)` 是**必然成立**的性质（结果已到即配对完整），
        //    所以那条断言即使不收缩也照红不起来。
        //
        // 正确的场景必须让**默认切点不平衡**：表面 = `[轮次 a] [轮次 b] [调用 c1]`，
        // c1 的结果还没回来。预算只保留最后节点 ⇒ 默认切点在"调用 c1 之前"，那是**平衡**的；
        // 只要再多压一格（切到 c1 之后）就不平衡。所以这里要判的是**它没有多压**。
        var session = WithEvents(Turn("a"), Turn("b"), AssistantCall("c1"));

        var range = CompactableRangeSelector.Select(session, Measure(session, 10), retainTokens: 10);

        Assert.NotNull(range);
        // 可压区间必须是 [轮次 a]..[轮次 b]——**到 c1 之前为止**。
        Assert.Equal(session.Surface.Nodes[0], range.Value.Start);
        Assert.Equal(session.Surface.Nodes[1], range.Value.End);
        // 并且切点必须平衡：把 c1 一起压掉会让模型看到"有调用没结果"。
        Assert.True(ToolPairing.BalancedAfter(session, range.Value.End));
    }

    [Fact]
    public void ShrinksFurtherWhenTheDefaultCutWouldSplitAPair()
    {
        // ⚠️ 上一条判"没有多压"，这一条判"该缩的时候真缩"。
        //    表面 = `[调用 c1] [结果 c1] [轮次 x]`，预算 0（保住最后一个节点）。
        //    默认切点在"轮次 x 之前"——那是**平衡**的，所以不缩也对。
        //    要逼出收缩，得让默认切点落在配对中间：表面 = `[轮次 a] [调用 c1] [结果 c1]`，
        //    预算 10（保住最后一个节点 = 结果 c1）⇒ 默认切点在"结果 c1 之前"，
        //    而那个切点上 c1 的调用还悬挂着 ⇒ **必须往前缩到"调用 c1 之前"**。
        var session = WithEvents(Turn("a"), AssistantCall("c1"), Result("c1"));

        var range = CompactableRangeSelector.Select(session, Measure(session, 10), retainTokens: 10);

        Assert.NotNull(range);
        // 缩到"调用 c1 之前"：可压的只剩 [轮次 a]。
        Assert.Equal(session.Surface.Nodes[0], range.Value.Start);
        Assert.Equal(session.Surface.Nodes[0], range.Value.End);
    }

    [Fact]
    public void SkipsALeadingSystemMessage()
    {
        // 开头的 system/message 不属于"可压缩的对话历史"——它必须是第一个可压节点的**之后**。
        var session = WithEvents(
            new SystemMessageEvent(
                Turn: 0,
                Step: 0,
                new SystemMessage(new MessageId("s"), [new TextBlock("sys")]))
            {
                SurfaceOp = SurfaceOp.Append,
            },
            Turn("a"),
            Turn("b"),
            Turn("c"));

        var range = CompactableRangeSelector.Select(session, Measure(session, 10), retainTokens: 10);

        Assert.NotNull(range);
        // 起点必须是第二个节点（第一个是系统消息）。
        Assert.Equal(session.Surface.Nodes[1], range.Value.Start);
    }

    [Fact]
    public void ThrowsWhenTheMeasurementDoesNotMatchTheSurface()
    {
        var session = WithEvents(Turn("a"), Turn("b"));
        // 少一个节点 —— 错位。
        var measurement = new TokenMeasurement([new TokenSurfaceNode(session.Surface.Nodes[0], 10)]);

        var error = Assert.Throws<InvalidOperationException>(
            () => CompactableRangeSelector.Select(session, measurement, retainTokens: 0));

        Assert.Contains("does not match", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ThrowsWhenANodeSeqDiffersEvenWithMatchingCounts()
    {
        // 数量对得上、序号对不上 —— 同样是错位，同样必须抛。
        var session = WithEvents(Turn("a"), Turn("b"));
        var measurement = new TokenMeasurement(
        [
            new TokenSurfaceNode(session.Surface.Nodes[1], 10),
            new TokenSurfaceNode(session.Surface.Nodes[0], 10),
        ]);

        var error = Assert.Throws<InvalidOperationException>(
            () => CompactableRangeSelector.Select(session, measurement, retainTokens: 0));

        Assert.Contains("does not match", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CompactsEverythingButTheTailWhenTheBudgetIsZero()
    {
        // 预算 0 ⇒ 反向累加在第一个节点就够（>= 0），保住最后一个节点，其余都可压。
        var session = WithEvents(Turn("a"), Turn("b"), Turn("c"));

        var range = CompactableRangeSelector.Select(session, Measure(session, 10), retainTokens: 0);

        Assert.NotNull(range);
        Assert.Equal(session.Surface.Nodes[0], range.Value.Start);
        Assert.Equal(session.Surface.Nodes[1], range.Value.End);
    }

    [Fact]
    public void ReturnsNullForASingleNodeSurface()
    {
        // 一个节点：保住它之后没有可压的。
        var session = WithEvents(Turn("a"));

        Assert.Null(CompactableRangeSelector.Select(session, Measure(session, 10), retainTokens: 0));
    }

    [Fact]
    public void RejectsANegativeRetainBudget()
    {
        var session = WithEvents(Turn("a"));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => CompactableRangeSelector.Select(session, Measure(session, 10), retainTokens: -1));
    }
}
