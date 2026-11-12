namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// §381 —— `agent/inbox/*` 三条通知的载荷主体（上游
/// <c>packages/core/agent/src/runtime-types.ts:288/299/307</c> 的
/// <c>{ agent, message }</c>／<c>{ agent, message, turn }</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么既有 507 条判据里一条都抓不到这一格。</b> §381 之前
/// <c>AgentEventDispatch.Emit</c> 把 <c>[message]</c>／<c>[message, turn]</c> 按参数位摆开
/// （<c>C239</c> 的"没有主体可放"）；既有监听器读的是 <c>args[0]</c> 那一条消息，
/// 于是把 <c>args[0]</c> 机械换成 payload 之后它们**全都照绿** —— 没有一条判过
/// "载荷里的主体是谁"。本片把这一格钉成可观察后果。
/// </para>
/// <para>
/// <b>本片只收 <c>C239</c> 的一格，不推翻 <c>C251</c>。</b> <c>C251</c> 明确让 inbox
/// 这条窄缝继续走 <c>EmitContained</c> 的 <c>failed</c> ＋ <c>Logger.Error(exception)</c>
/// （保留 .NET 的全量异常），而不是 <c>AgentEvents</c> 的 <c>threw</c>／<c>rejected</c>；
/// carrier 过滤也不在这条路上。T3 是这条取舍的正对照：换掉失败通道会红。
/// </para>
/// </remarks>
public sealed class AgentInboxPayloadTests
{
    /// <summary>三条通知各自都带主体，且主体就是这次分发器认定的那个代理。</summary>
    /// <remarks>
    /// <b>三条是三个观察点，不是同一格写三遍。</b> 上游 <c>runtime-types.ts</c> 给三条
    /// 各写了一份载荷声明，<c>claimed</c> 还多一格 <c>turn</c>；生产若只给其中一条
    /// 填了主体（或把 <c>claimed</c> 的回合号丢了），另两条照样绿。
    /// 每条都配了"通知确实发出去了"的 <c>NotEmpty</c>／<c>Single</c> 正对照。
    /// </remarks>
    [Fact]
    public async Task AllThreeInboxAnnouncementsCarryTheAgentTheirDispatcherChose()
    {
        var stack = await Harness.StartAsync();
        _ = stack.RegisterInbox();
        var session = stack.NewSession("payload-all-three");
        var inbox = stack.InboxFor(session);

        var inserted = new List<AgentInboxInsertedPayload>();
        var discarded = new List<AgentInboxDiscardedPayload>();
        var claimed = new List<AgentInboxClaimedPayload>();
        _ = stack.Ctx.On(AgentInboxEvents.Inserted, args =>
        {
            inserted.Add(Assert.IsType<AgentInboxInsertedPayload>(args[0]!));
            return null;
        });
        _ = stack.Ctx.On(AgentInboxEvents.Discarded, args =>
        {
            discarded.Add(Assert.IsType<AgentInboxDiscardedPayload>(args[0]!));
            return null;
        });
        _ = stack.Ctx.On(AgentInboxEvents.Claimed, args =>
        {
            claimed.Add(Assert.IsType<AgentInboxClaimedPayload>(args[0]!));
            return null;
        });

        var first = Harness.Message("first");
        inbox.Append(InboxTarget.NextTurn, first);
        inbox.Clear();
        var second = Harness.Message("second");
        inbox.Append(InboxTarget.NextTurn, second);
        _ = inbox.Claim(InboxTarget.NextTurn, 7);

        // 先钉"三条真的都发了"，否则下面几个 Assert.All 在"整条通知被废掉"时也全绿。
        // ⚠️ 按实测：第二次 Append 也会发一条 inserted（共 2 条），
        // Clear 只丢 first，Claim 只领走 second ⇒ 逐位按到达序钉，不写恒等断言。
        Assert.Equal(2, inserted.Count);
        var discardedOnce = Assert.Single(discarded);
        var claimedOnce = Assert.Single(claimed);

        Assert.All(inserted, payload => Assert.Same(stack.Agent, payload.Agent));
        Assert.Same(stack.Agent, discardedOnce.Agent);
        Assert.Same(stack.Agent, claimedOnce.Agent);

        // 消息与回合号逐位：主体对了但把消息／turn 丢了也不能算落地。
        Assert.Equal(Harness.Text(first), Harness.Text(inserted[0].Message));
        Assert.Equal(Harness.Text(second), Harness.Text(inserted[1].Message));
        Assert.Equal(Harness.Text(first), Harness.Text(discardedOnce.Message));
        Assert.Equal(7, claimedOnce.Turn);
        Assert.Equal(Harness.Text(second), Harness.Text(claimedOnce.Message));
    }

    /// <summary>主体来自分发器，不是 inbox、会话或消息能替它选的。</summary>
    /// <remarks>
    /// <b>同一份投影、同一条事件名，换一个分发器主体就该换一格。</b>
    /// 生产若把主体写成"按 session id 现造一个"或"复用夹具默认那个代理"，
    /// 这条会红；只判 <c>NotEmpty</c>／<c>Same(stack.Agent, ...)</c> 则抓不到。
    /// 这也是 <c>C250</c>「调用方填不了主体」这一条在 inbox 缝上的等价后果：
    /// <see cref="IAgentEventDispatch.Emit(string, UserMessage, long?)"/> 的签名里没有主体。
    /// </remarks>
    [Fact]
    public async Task TheSubjectComesFromTheDispatcherAndCannotBeChosenByTheInbox()
    {
        var stack = await Harness.StartAsync();
        _ = stack.RegisterInbox();
        var first = new TestAgent("dispatcher-first", stack.Ctx);
        var second = new TestAgent("dispatcher-second", stack.Ctx);

        var seen = new List<AgentInboxInsertedPayload>();
        _ = stack.Ctx.On(AgentInboxEvents.Inserted, args =>
        {
            seen.Add(Assert.IsType<AgentInboxInsertedPayload>(args[0]!));
            return null;
        });

        var firstInbox = new ReactLoopInbox(
            stack.Projections,
            stack.NewSession("dispatcher-first-session"),
            new AgentEventDispatch(stack.Ctx, first));
        var secondInbox = new ReactLoopInbox(
            stack.Projections,
            stack.NewSession("dispatcher-second-session"),
            new AgentEventDispatch(stack.Ctx, second));

        var firstMessage = Harness.Message("from-first");
        var secondMessage = Harness.Message("from-second");
        firstInbox.Append(InboxTarget.NextTurn, firstMessage);
        secondInbox.Append(InboxTarget.NextTurn, secondMessage);

        Assert.Equal(2, seen.Count);
        Assert.Same(first, seen[0].Agent);
        Assert.Same(second, seen[1].Agent);
        Assert.NotSame(seen[0].Agent, seen[1].Agent);
        Assert.NotSame(stack.Agent, seen[0].Agent);
        Assert.NotSame(stack.Agent, seen[1].Agent);
        Assert.Equal(Harness.Text(firstMessage), Harness.Text(seen[0].Message));
        Assert.Equal(Harness.Text(secondMessage), Harness.Text(seen[1].Message));
        Assert.NotEqual(Harness.Text(seen[0].Message), Harness.Text(seen[1].Message));
    }

    /// <summary>失败通道仍是 <c>C251</c> 那一条：逐条隔离、<c>failed</c>、不是 <c>threw</c>／<c>rejected</c>。</summary>
    /// <remarks>
    /// <b>这是"本片只改载荷"的正对照。</b> §381 若顺手把窄缝接到
    /// <c>AgentEvents</c> 的融合分发面，两句警告会变成 <c>threw</c>／<c>rejected</c>；
    /// 若换成普通 <c>Emit</c>，第一个监听器抛错会饿死第二个。两者都会在这里红。
    /// 同时判收到的是带主体的强类型载荷，排除"载荷没换、只是日志没变"的假绿。
    /// </remarks>
    [Fact]
    public async Task AContainedListenerFailureKeepsTheC251Contract()
    {
        var stack = await Harness.StartAsync();
        _ = stack.RegisterInbox();
        var session = stack.NewSession("contained-contract");
        var inbox = stack.InboxFor(session);
        var warnings = new WarningSink();
        stack.Ctx.Logger.AddSink(warnings);

        var heard = new List<AgentInboxInsertedPayload>();
        _ = stack.Ctx.On(
            AgentInboxEvents.Inserted,
            _ => throw new InvalidOperationException("listener boom"));
        _ = stack.Ctx.On(AgentInboxEvents.Inserted, args =>
        {
            heard.Add(Assert.IsType<AgentInboxInsertedPayload>(args[0]!));
            return null;
        });

        var pending = Harness.Message("pending");
        inbox.Append(InboxTarget.NextTurn, pending);

        var payload = Assert.Single(heard);
        Assert.Same(stack.Agent, payload.Agent);
        Assert.Equal(Harness.Text(pending), Harness.Text(payload.Message));
        var failure = Assert.Single(warnings.Messages);
        Assert.Equal("agent: an agent/inbox/inserted listener failed", failure);
        Assert.DoesNotContain("threw", failure);
        Assert.DoesNotContain("rejected", failure);
    }
}
