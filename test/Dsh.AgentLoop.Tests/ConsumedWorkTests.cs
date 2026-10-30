namespace Dsh.AgentLoop.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 一份代理日志怎么交代它消耗掉的活（上游 <c>tests/consumed-work.spec.ts</c>，11 个 <c>it</c> 全部落地）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一条折法的全部难点在"空回合并不可疑"上。</b> 一个回合走到第一步之前就停下来，
/// 它留下的 <c>turn/end</c> 与"拒绝"、"空认领"产生的空回合形状一样；判别全靠 inbox 自己
/// 那条 <c>agent/inbox/spliced</c>：有没有 <c>removedCount</c>、是不是 <c>canceled</c>、
/// 取消之后有没有留下替换。下面 11 条各自钉住其中一个组合。
/// </para>
/// <para>
/// <b>⚠️ 第 3/4/5 条不是同一个用例换了个结束方式。</b> 第 3、4 条是"领了输入、然后失败/被停"，
/// 第 5 条是"没领输入、失败/被停/被拒"——把 <c>claimed</c> 那一格写松（比如不看认领），
/// 第 5 条会绿着通过；把那一格写成"看回合"（不看认领），第 3、4 条会绿着通过。
/// **两条必须都在**：单独任一条都判不出"认领"这件事。
/// </para>
/// </remarks>
public sealed class ConsumedWorkTests
{
    /// <summary>没有消耗任何活的日志什么都不报。</summary>
    [Fact]
    public void ReportsNothingForALogThatConsumedNoWork()
    {
        var session = Session.Create(new SessionId("empty"));
        Accept(session, "queued");

        var work = ConsumedWorkFold.Fold(session.SnapshotEvents());

        Assert.Null(work.End);
        Assert.False(work.DroppedUnrun);
    }

    /// <summary>报出最后一个进了模型步的回合。</summary>
    [Fact]
    public void ReportsTheLatestTurnThatEnteredAModelStep()
    {
        var session = Session.Create(new SessionId("stepped"));
        SteppedTurn(session, 1, new CompletedTurnEnd());
        SteppedTurn(session, 2, new MaxTokensTurnEnd());

        var work = ConsumedWorkFold.Fold(session.SnapshotEvents());

        Assert.Equal(2, work.End!.Turn);
        Assert.IsType<MaxTokensTurnEnd>(work.End.Reason);
        Assert.False(work.DroppedUnrun);
    }

    /// <summary>报出一个领了输入、然后在任何步之前失败的回合。</summary>
    [Fact]
    public void ReportsATurnThatClaimedItsInputAndThenFailedBeforeAnyStep()
    {
        var session = Session.Create(new SessionId("failed-claim"));
        SteppedTurn(session, 1, new CompletedTurnEnd());

        // 步边界要跑耐久检查点与提示词装配，于是回合可以领走输入、然后没进第一步就挂了。
        session.Append(new TurnStartEvent(2));
        Claim(session);
        session.Append(new TurnEndEvent(2, new ErrorTurnEnd(new LlmFailure("ENOSPC", "UNKNOWN"))));

        Assert.Equal(2, ConsumedWorkFold.Fold(session.SnapshotEvents()).End!.Turn);
    }

    /// <summary>报出一个领了输入、然后在任何步之前被停下的回合。</summary>
    [Fact]
    public void ReportsATurnThatClaimedItsInputAndWasThenStoppedBeforeAnyStep()
    {
        var session = Session.Create(new SessionId("stopped-claim"));
        SteppedTurn(session, 1, new CompletedTurnEnd());
        session.Append(new TurnStartEvent(2));
        Claim(session);
        session.Append(new TurnEndEvent(2, new AbortedTurnEnd(new UserAgentCancel())));

        Assert.Equal(2, ConsumedWorkFold.Fold(session.SnapshotEvents()).End!.Turn);
    }

    /// <summary>没领过任何输入就停下、失败或被拒的回合一律不算。</summary>
    [Fact]
    public void IgnoresATurnStoppedFailedOrRejectedWithoutTakingAnyInput()
    {
        var session = Session.Create(new SessionId("no-claim"));
        SteppedTurn(session, 1, new CompletedTurnEnd());
        session.Append(new TurnStartEvent(2));
        session.Append(new TurnEndEvent(2, new AbortedTurnEnd(new ParentAgentCancel())));
        session.Append(new TurnStartEvent(3));
        session.Append(new TurnEndEvent(3, new ErrorTurnEnd(new LlmFailure("x", "UNKNOWN"))));
        session.Append(new TurnStartEvent(4));
        session.Append(new TurnEndEvent(4, new BlockedTurnEnd()));

        // 这三个回合都没描述活：它们开了、没找到自己的东西、关了。
        Assert.Equal(1, ConsumedWorkFold.Fold(session.SnapshotEvents()).End!.Turn);
    }

    /// <summary>报出一个"领到的输入被前步否决丢掉"的回合。</summary>
    [Fact]
    public void ReportsATurnWhoseClaimedInputAPreStepRejectionDiscarded()
    {
        var session = Session.Create(new SessionId("rejected-claim"));
        SteppedTurn(session, 1, new CompletedTurnEnd());
        session.Append(new TurnStartEvent(2));
        Claim(session);
        session.Append(new TurnEndEvent(2, new BlockedTurnEnd()));

        // 否决不留住领到的消息，于是那个 blocked 结束是"这份活永远不会跑"的唯一交代。
        Assert.Equal(2, ConsumedWorkFold.Fold(session.SnapshotEvents()).End!.Turn);
    }

    /// <summary>被自己那个回合掏空的认领不算。</summary>
    [Fact]
    public void IgnoresAClaimItsOwnTurnEmptied()
    {
        var session = Session.Create(new SessionId("emptied-claim"));
        SteppedTurn(session, 1, new CompletedTurnEnd());
        session.Append(new TurnStartEvent(2));
        Claim(session);
        session.Append(new TurnEndEvent(2, new CompletedTurnEnd()));

        // 掏空的认领什么都没跑、也没丢下什么：有个监听器把那一批改写了，那不是这份日志的交代。
        Assert.Equal(1, ConsumedWorkFold.Fold(session.SnapshotEvents()).End!.Turn);
    }

    /// <summary>没有开着的回合时，认领记给"没有回合"。</summary>
    [Fact]
    public void CreditsAClaimWithNoOpenTurnToNoTurnAtAll()
    {
        var session = Session.Create(new SessionId("mid-turn-suffix"));
        SteppedTurn(session, 1, new CompletedTurnEnd());

        // 被拥有的后缀可以从某个回合中间开始，于是认领会出现、却没有回合能归属它。
        Claim(session);
        session.Append(new TurnEndEvent(2, new AbortedTurnEnd(new UserAgentCancel())));

        Assert.Equal(1, ConsumedWorkFold.Fold(session.SnapshotEvents()).End!.Turn);
    }

    /// <summary>回合内部的一次<b>入队</b>不是认领，哪怕那个回合随后就失败。</summary>
    /// <remarks>
    /// <para>
    /// <b>上游那 11 条一条都判不到这件事，这条是本仓补的。</b> 上游第一句就是
    /// <c>if (removedCount === undefined) break</c>——只插不删的拼接（入队）不交代任何活的去向。
    /// 把那一行删掉，那 11 条**全绿**：它们里面没有一条在开着的回合里入队。
    /// </para>
    /// <para>
    /// <b>差别是真的、而且静默。</b> 一个监听器在回合中间往队列追加一条输入，
    /// 那个回合随后被否决或出错——没有这道守卫时，那次入队会被当成认领，
    /// 于是这个回合成了"消耗过活的回合"，而它其实什么都没领。
    /// </para>
    /// </remarks>
    [Fact]
    public void IgnoresAnEnqueueInsideATurnEvenWhenTheTurnThenFails()
    {
        var session = Session.Create(new SessionId("enqueued-mid-turn"));
        session.Append(new TurnStartEvent(1));
        Accept(session, "appended by a listener");
        session.Append(new TurnEndEvent(1, new BlockedTurnEnd()));

        var work = ConsumedWorkFold.Fold(session.SnapshotEvents());

        Assert.Null(work.End);
        Assert.False(work.DroppedUnrun);
    }

    /// <summary>报出最后一个交代回合之后被取消出队的活。</summary>
    [Fact]
    public void ReportsWorkCancelledOutOfTheInboxAfterTheLastAccountingTurn()
    {
        var session = Session.Create(new SessionId("dropped"));
        SteppedTurn(session, 1, new CompletedTurnEnd());
        Accept(session, "never runs");
        CancelPending(session);

        var work = ConsumedWorkFold.Fold(session.SnapshotEvents());

        // 没有回合开在它上面，于是只有那次取消说得出这份活被砍了。
        Assert.Same(
            session.SnapshotEvents().First(sessionEvent => sessionEvent is TurnEndEvent),
            work.End);
        Assert.True(work.DroppedUnrun);
    }

    /// <summary>替换会把活留着待处理，不算丢下。</summary>
    [Fact]
    public void KeepsAReplacementPendingRatherThanCountingItAsDropped()
    {
        var session = Session.Create(new SessionId("replaced"));
        SteppedTurn(session, 1, new CompletedTurnEnd());
        session.Append(new AgentInboxSplicedEvent(InboxTarget.NextTurn, 0, [Message("rewritten")])
        {
            RemovedCount = 1,
            Canceled = true,
        });

        Assert.False(ConsumedWorkFold.Fold(session.SnapshotEvents()).DroppedUnrun);
    }

    /// <summary>后面那个交代回合会把更早的一次丢弃吸收掉。</summary>
    [Fact]
    public void LetsALaterAccountingTurnAbsorbAnEarlierDrop()
    {
        var session = Session.Create(new SessionId("absorbed"));
        SteppedTurn(session, 1, new CompletedTurnEnd());
        CancelPending(session);
        SteppedTurn(session, 2, new CompletedTurnEnd());

        var work = ConsumedWorkFold.Fold(session.SnapshotEvents());

        Assert.Same(
            session.SnapshotEvents().Last(sessionEvent => sessionEvent is TurnEndEvent),
            work.End);
        Assert.False(work.DroppedUnrun);
    }

    // ── 夹具：照 Inbox 三种动作各自写进日志的形状 ──────────────────────────

    /// <summary>一条待处理消息，照 inbox 记录它那样。</summary>
    private static UserMessage Message(string text) =>
        Messages.CreateUserMessage([new TextBlock(text)], UserMessageSource.Instance);

    /// <summary>照 <c>Inbox.Append</c> 那样记下一条被接受的消息。</summary>
    private static void Accept(Session session, string text) =>
        session.Append(new AgentInboxSplicedEvent(InboxTarget.NextTurn, 0, [Message(text)]));

    /// <summary>照 <c>Inbox.Claim</c> 那样记下一次步边界上的读取。</summary>
    private static void Claim(Session session) =>
        session.Append(new AgentInboxSplicedEvent(InboxTarget.NextTurn, 0, []) { RemovedCount = 1 });

    /// <summary>照 <c>Inbox.Clear</c> 那样记下一次取消。</summary>
    private static void CancelPending(Session session) =>
        session.Append(new AgentInboxSplicedEvent(InboxTarget.NextTurn, 0, [])
        {
            RemovedCount = 1,
            Canceled = true,
        });

    /// <summary>跑一整个走到模型步的回合。</summary>
    private static void SteppedTurn(Session session, long turn, TurnEndReason reason)
    {
        session.Append(new TurnStartEvent(turn));
        Claim(session);
        session.Append(new StepStartEvent(turn, 1));
        session.Append(new StepEndEvent(turn, 1));
        session.Append(new TurnEndEvent(turn, reason));
    }
}
