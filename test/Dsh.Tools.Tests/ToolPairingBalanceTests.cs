using Dsh.Ai;
using Session = global::Dsh.Session.Session;
using SessionEvent = global::Dsh.Session.SessionEvent;
using SessionEventTypes = global::Dsh.Session.SessionEventTypes;
using SurfaceOp = global::Dsh.Session.SurfaceOp;
using AssistantMessageEvent = global::Dsh.Session.AssistantMessageEvent;
using ToolResultEvent = global::Dsh.Session.ToolResultEvent;
using UserMessageEvent = global::Dsh.Session.UserMessageEvent;
using ISessionSurface = global::Dsh.Session.ISessionSurface;
using SessionId = global::Dsh.Session.SessionId;
using SessionSeq = global::Dsh.Session.SessionSeq;

namespace Dsh.Tools.Tests;

/// <summary>
/// 会话表面上的工具配对平衡判据（上游 <c>compaction/tests/tool-pairing.spec.ts</c> 8 条
/// <c>it</c> 的行为面），用真 <see cref="Session"/> ＋真表面，不造假 seam。
/// </summary>
/// <remarks>
/// <b>⚠️ seam 是天然的。</b> 上游只问 <c>surface.nodes</c> 与 <c>eventAt(seq)</c>；本仓
/// <see cref="ISessionSurface"/> 与 <see cref="Session.EventAt"/> 早已存在，判据直接建在真会话上。
/// <para>
/// <b>⚠️ 「平衡」看的是当前表面顺序，不是日志顺序。</b> Compaction 会挪动表面位置，
/// 所以判据要覆盖「替换后重建」「表面条目数回退时防御性重建」这类只在表面变化时才分叉的路径。
/// </para>
/// </remarks>
public sealed class ToolPairingBalanceTests
{
    private static SessionId Id(string name) => new(name);

    private static SessionSeq Seq(global::Dsh.Session.Session session, string type, int nth = 0) =>
        session.OwnEvents().Where(e => e.Type == type).ElementAt(nth).Seq;

    private static SessionSeq SurfaceSeq(global::Dsh.Session.Session session, SessionSeq seq)
    {
        foreach (var candidate in session.Surface.Nodes)
        {
            if (candidate.Value == seq.Value) return candidate;
        }

        throw new InvalidOperationException("seq is not on the surface");
    }

    private static SessionSeq AddToolStep(global::Dsh.Session.Session session, int turn, int step, int callCount)
    {
        var calls = Enumerable.Range(0, callCount)
            .Select(i => (ContentBlock)new ToolCallBlock(new ToolCallId($"c{turn}-{step}-{i}"), "bash", "{}"))
            .ToArray();
        session.Append(new AssistantMessageEvent(
            turn, step, Messages.CreateAssistantMessage(calls, "mock", "mock"), [])
        { SurfaceOp = SurfaceOp.Append });

        foreach (var call in calls.Cast<ToolCallBlock>())
        {
            session.Append(new ToolResultEvent(
                turn,
                step,
                Messages.CreateToolResultMessage(call.Id, [new TextBlock("done")], isError: false))
            { SurfaceOp = SurfaceOp.Append });
        }

        return Seq(session, SessionEventTypes.AssistantMessage, turn - 1);
    }

    private static global::Dsh.Session.Session NewSession(string name) => global::Dsh.Session.Session.Create(Id(name));

    [Fact]
    public void ClassifiesClosedAndOpenSingleCallSteps()
    {
        var session = NewSession("closed");
        var assistant = AddToolStep(session, 1, 1, 1);
        Assert.True(ToolPairingBalance.Before(session, SurfaceSeq(session, assistant)));
        // ⚠️ assistant 之后是 call 未回的切 ⇒ **不平衡**；result 之后才平衡。
        Assert.False(ToolPairingBalance.After(session, SurfaceSeq(session, assistant)));

        // 只 append 一个 assistant tool-call（没有 result）⇒ 其后的切不平衡。
        var open = NewSession("open");
        var openAssistant = AddToolStep(open, 1, 1, 0); // 先建一个没有 call 的 assistant 占位
        var call = new ToolCallBlock(new ToolCallId("lonely"), "bash", "{}");
        open.Append(new AssistantMessageEvent(2, 1, Messages.CreateAssistantMessage([call], "mock", "mock"), [])
        { SurfaceOp = SurfaceOp.Append });
        var openSeq = Seq(open, SessionEventTypes.AssistantMessage, 1);
        Assert.True(ToolPairingBalance.Before(open, SurfaceSeq(open, openAssistant)));
        Assert.False(ToolPairingBalance.After(open, SurfaceSeq(open, openSeq)));
    }

    [Fact]
    public void RequiresEveryResultFromAMultipleCallAssistantMessage()
    {
        var session = NewSession("multi");
        var assistant = AddToolStep(session, 1, 1, 3);
        Assert.True(ToolPairingBalance.Before(session, SurfaceSeq(session, assistant)));
        Assert.False(ToolPairingBalance.After(session, SurfaceSeq(session, assistant)));

        // 三个调用只回两个：最后一个 result 之后的切仍不平衡。
        var partial = NewSession("partial");
        partial.Append(new AssistantMessageEvent(1, 1, Messages.CreateAssistantMessage(
        [
            new ToolCallBlock(new ToolCallId("a"), "bash", "{}"),
            new ToolCallBlock(new ToolCallId("b"), "bash", "{}"),
        ], "mock", "mock"), []) { SurfaceOp = SurfaceOp.Append });
        partial.Append(new ToolResultEvent(1, 1,
            Messages.CreateToolResultMessage(new ToolCallId("a"), [new TextBlock("ok")], false))
        { SurfaceOp = SurfaceOp.Append });
        var tail = Seq(partial, SessionEventTypes.ToolResult, 0);
        Assert.False(ToolPairingBalance.After(partial, SurfaceSeq(partial, tail)));
    }

    [Fact]
    public void NeutralNodesInsideAnOpenPairStayUnbalancedAndFreeNodesBalanced()
    {
        var session = NewSession("neutral");
        session.Append(new AssistantMessageEvent(1, 1, Messages.CreateAssistantMessage(
            [new ToolCallBlock(new ToolCallId("x"), "bash", "{}")], "mock", "mock"), [])
        { SurfaceOp = SurfaceOp.Append });
        // 中性节点：user 消息（不计 delta）。
        session.Append(new UserMessageEvent(Messages.CreateUserMessage([new TextBlock("hi")]))
        { SurfaceOp = SurfaceOp.Append });
        var neutral = Seq(session, SessionEventTypes.UserMessage, 0);
        Assert.False(ToolPairingBalance.After(session, SurfaceSeq(session, neutral)));

        session.Append(new ToolResultEvent(1, 3,
            Messages.CreateToolResultMessage(new ToolCallId("x"), [new TextBlock("done")], false))
        { SurfaceOp = SurfaceOp.Append });
        var result = Seq(session, SessionEventTypes.ToolResult, 0);
        Assert.True(ToolPairingBalance.After(session, SurfaceSeq(session, result))); // 配对闭合后才平衡
        Assert.False(ToolPairingBalance.After(session, SurfaceSeq(session, neutral))); // 中间那个切永远不平衡
    }

    [Fact]
    public void RejectsSeqsRemovedFromCurrentMembership()
    {
        var session = NewSession("membership");
        AddToolStep(session, 1, 1, 1);
        var removed = Seq(session, SessionEventTypes.AssistantMessage, 0);
        // 不在表面的 seq（直接构造一个比日志里任何 seq 都大的序号）。
        var absent = new SessionSeq(9999);
        Assert.Throws<InvalidOperationException>(() => ToolPairingBalance.Before(session, absent));
        Assert.Throws<InvalidOperationException>(() => ToolPairingBalance.After(session, absent));
        // 在表面的照常工作（正对照）。
        Assert.True(ToolPairingBalance.Before(session, SurfaceSeq(session, removed)));
    }

    [Fact]
    public void AnswersRepeatedQueriesFromTheCache()
    {
        var session = NewSession("cache");
        AddToolStep(session, 1, 1, 1);
        var assistant = SurfaceSeq(session, Seq(session, SessionEventTypes.AssistantMessage));
        // 同一个 seq 连问多次，结果必须一致（缓存命中路径）。
        for (var i = 0; i < 5; i += 1)
        {
            Assert.True(ToolPairingBalance.Before(session, assistant));
            Assert.False(ToolPairingBalance.After(session, assistant)); // call 未回
        }
    }

    [Fact]
    public void AnOrphanResultDuringIncrementalFoldThrowsWithoutCommittingPartialState()
    {
        var session = NewSession("orphan");
        AddToolStep(session, 1, 1, 1); // 先建一个平衡的表面
        var assistant = SurfaceSeq(session, Seq(session, SessionEventTypes.AssistantMessage));
        Assert.True(ToolPairingBalance.Before(session, assistant));

        // append 一个没有前置 call 的 result：折叠时必须抛，且不能污染已有缓存。
        session.Append(new ToolResultEvent(2, 1,
            Messages.CreateToolResultMessage(new ToolCallId("orphan"), [new TextBlock("x")], false))
        { SurfaceOp = SurfaceOp.Append });
        var orphan = SurfaceSeq(session, Seq(session, SessionEventTypes.ToolResult, 1));
        Assert.Throws<InvalidOperationException>(() => ToolPairingBalance.After(session, orphan));
        // 再查一次仍然抛（不返回假值、也不把损坏状态当成平衡）。
        Assert.Throws<InvalidOperationException>(() => ToolPairingBalance.Before(session, orphan));
        // 另一个健康会话不受这次失败影响（缓存按 Session 实例隔离）。
        var healthy = NewSession("healthy");
        AddToolStep(healthy, 1, 1, 1);
        Assert.True(ToolPairingBalance.Before(healthy, SurfaceSeq(healthy, Seq(healthy, SessionEventTypes.AssistantMessage))));
    }

    [Fact]
    public void CountsToolCallsInAssistantContentOnly()
    {
        var session = NewSession("mixed-content");
        // assistant 消息里 text + reasoning + tool-call 混排：只数 tool-call。
        session.Append(new AssistantMessageEvent(1, 1, Messages.CreateAssistantMessage(
        [
            new TextBlock("thinking"),
            new ReasoningBlock("private"),
            new ToolCallBlock(new ToolCallId("one"), "bash", "{}"),
        ], "mock", "mock"), []) { SurfaceOp = SurfaceOp.Append });
        var assistant = Seq(session, SessionEventTypes.AssistantMessage);
        Assert.True(ToolPairingBalance.Before(session, SurfaceSeq(session, assistant)));
        Assert.False(ToolPairingBalance.After(session, SurfaceSeq(session, assistant)));

        session.Append(new ToolResultEvent(1, 2,
            Messages.CreateToolResultMessage(new ToolCallId("one"), [new TextBlock("done")], false))
        { SurfaceOp = SurfaceOp.Append });
        var result = Seq(session, SessionEventTypes.ToolResult, 0);
        Assert.True(ToolPairingBalance.After(session, SurfaceSeq(session, result)));
    }
}
