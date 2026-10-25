namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>尾部修复：合成关闭事件、序号与时间戳的推法、以及四段模型可见文案。</summary>
/// <remarks>
/// <para>
/// 上游 <c>repair.spec.ts</c> 447 行。这里逐条对上它的 12 个用例，另加两条本仓独有的
/// （错误码在两种原因之间共享、<see cref="SessionRepair.InterruptedTurnClosers"/> 只是
/// 固定原因的那个入口）。
/// </para>
/// <para>
/// <b>为什么要专门测这些序号。</b> 合成事件的序号必须**接在最后一个真实事件之后且连续**，
/// 时间戳必须**复用**它的时刻。"自己造一个时间"看起来更自然，但造出来的要么在过去
/// （伪造历史）要么在未来（比真实事件还晚）；而序号断一个，整份日志就读不回来了。
/// </para>
/// </remarks>
public sealed class SessionRepairTests
{
    private static TurnStartEvent TurnStart(long turn, int seq) =>
        new(turn) { Seq = new SessionSeq(seq), Time = seq };

    private static StepStartEvent StepStart(long turn, long step, int seq) =>
        new(turn, step) { Seq = new SessionSeq(seq), Time = seq };

    private static StepEndEvent StepEnd(long turn, long step, int seq) =>
        new(turn, step) { Seq = new SessionSeq(seq), Time = seq };

    private static TurnEndEvent TurnEnd(long turn, int seq) =>
        new(turn, new CompletedTurnEnd()) { Seq = new SessionSeq(seq), Time = seq };

    /// <summary>没有助手消息的时钟约束时，时间戳就跟序号同值。</summary>
    private static AssistantMessageEvent AssistantWithCalls(long turn, long step, int seq, params string[] callIds) =>
        AssistantWithCallsAt(turn, step, seq, seq, callIds);

    /// <summary>
    /// 显式给时间戳的版本。
    /// </summary>
    /// <remarks>
    /// 拆成两个方法而不是给一个可选参数：<c>params</c> 必须排在最后，所以"可选 time +
    /// <c>params</c> 调用号"这两个参数会互相抢——`AssistantWithCalls(3, 2, 21, "started")`
    /// 会把字符串绑到 time 上（B1.4 的 `RandomScript` 就是这么静默绑错的）。
    /// </remarks>
    private static AssistantMessageEvent AssistantWithCallsAt(
        long turn,
        long step,
        int seq,
        long time,
        params string[] callIds) =>
        new(
            turn,
            step,
            Messages.CreateAssistantMessage(
                [.. callIds.Select(id => (ContentBlock)new ToolCallBlock(new ToolCallId(id), "bash", "{}"))],
                "mock",
                "mock"),
            [])
        {
            Seq = new SessionSeq(seq),
            Time = time,
            SurfaceOp = SurfaceOp.Append,
        };

    private static ToolCallEvent ToolCall(long turn, long step, string callId, int seq) =>
        new(turn, step, new ToolCallId(callId), "bash", "{}") { Seq = new SessionSeq(seq), Time = seq };

    private static ToolCallEvent ToolCallAt(long turn, long step, string callId, int seq, long time) =>
        new(turn, step, new ToolCallId(callId), "bash", "{}") { Seq = new SessionSeq(seq), Time = time };

    private static ToolResultEvent ToolResult(
        long turn,
        long step,
        string callId,
        int seq,
        SurfaceOp? surfaceOp = null) =>
        new(
            turn,
            step,
            Messages.CreateToolResultMessage(new ToolCallId(callId), [], isError: false))
        {
            Seq = new SessionSeq(seq),
            Time = seq,
            SurfaceOp = surfaceOp ?? SurfaceOp.Append,
        };

    private static readonly OpenTurnCloseCause[] Causes =
        [OpenTurnCloseCause.Interrupted, OpenTurnCloseCause.Forked];

    private static string KindOf(OpenTurnCloseCause cause) =>
        cause == OpenTurnCloseCause.Interrupted ? "interrupted" : "forked";

    [Fact]
    public void Recovery_ObservesALiveStepAndRetainsRepairsUntilTheirCommitsArrive()
    {
        var recovery = new SessionRepair.ToolCallRecovery();
        Assert.Empty(recovery.Results());

        // 时间戳刻意与序号错开（100/110/120 对 20/21/22）：只有这样才能证明
        // 合成结果的时刻是**复用最后一个事件**，而不是从序号推出来的。
        recovery.Observe(StepStart(3, 2, 20) with { Time = 100 });
        recovery.Observe(AssistantWithCallsAt(3, 2, 21, 110, "started", "pending"));
        recovery.Observe(ToolCallAt(3, 2, "started", 22, 120));

        var results = recovery.Results();
        Assert.Equal([23L, 24L], results.Select(entry => entry.Seq.Value));
        Assert.Equal([120L, 120L], results.Select(entry => entry.Time));

        var typed = results.Cast<ToolResultEvent>().ToArray();
        Assert.Equal(3L, typed[0].Turn);
        Assert.Equal(2L, typed[0].Step);
        Assert.Equal("started", typed[0].Message.ToolCallId.Value);
        Assert.Equal(SessionRecoveryCodes.ToolOutcomeUnknown, typed[0].Error!.Code);
        Assert.Equal(new SessionSeq(22), Assert.Single(typed[0].SourceEventSeqs!));

        Assert.Equal("pending", typed[1].Message.ToolCallId.Value);
        Assert.Equal(SessionRecoveryCodes.ToolNotStarted, typed[1].Error!.Code);
        Assert.Null(typed[1].SourceEventSeqs);

        // 读两次不改状态：Results() 是纯的，提交才推进游标。
        Assert.Equal(
            results.Select(entry => entry.Seq.Value),
            recovery.Results().Select(entry => entry.Seq.Value));

        // 一条一条提交（并让它们被再次观察），剩余集合随之缩短。
        for (var index = 0; index < results.Count; index++)
        {
            recovery.Observe(results[index]);
            Assert.Equal(
                results.Skip(index + 1).Select(entry => entry.Seq.Value),
                recovery.Results().Select(entry => entry.Seq.Value));
        }
    }

    /// <summary>
    /// 三种"复用同一个 callId 却不能算回答"的情形：replace 型结果、别的回合、别的步。
    /// </summary>
    [Theory]
    [InlineData("replacement", 3L, 2L)]
    [InlineData("other turn", 2L, 2L)]
    [InlineData("other step", 3L, 1L)]
    public void Recovery_DoesNotAcknowledgeWithAReusedId(string kind, long turn, long step)
    {
        var recovery = new SessionRepair.ToolCallRecovery();
        recovery.Observe(AssistantWithCalls(3, 2, 21, "started", "pending"));
        recovery.Observe(ToolResult(
            turn,
            step,
            "started",
            22,
            kind == "replacement" ? SurfaceOp.Replace(new SessionSeq(10), new SessionSeq(10)) : SurfaceOp.Append));

        Assert.Equal(
            ["started", "pending"],
            recovery.Results().Cast<ToolResultEvent>().Select(entry => entry.Message.ToolCallId.Value));
    }

    [Fact]
    public void Recovery_DoesNotAcknowledgeBeforeAnyEvent()
    {
        Assert.Empty(new SessionRepair.ToolCallRecovery().Results());
    }

    [Theory]
    [InlineData(OpenTurnCloseCause.Interrupted)]
    [InlineData(OpenTurnCloseCause.Forked)]
    public void OpenTurnClosers_ReturnsNothingForABalancedLog(OpenTurnCloseCause cause)
    {
        SessionEvent[] balanced = [TurnStart(1, 0), TurnEnd(1, 1)];

        Assert.Empty(SessionRepair.OpenTurnClosers(balanced, cause));
    }

    [Theory]
    [InlineData(OpenTurnCloseCause.Interrupted)]
    [InlineData(OpenTurnCloseCause.Forked)]
    public void OpenTurnClosers_ReturnsNothingForAnEmptyLog(OpenTurnCloseCause cause)
    {
        Assert.Empty(SessionRepair.OpenTurnClosers([], cause));
    }

    [Theory]
    [InlineData(OpenTurnCloseCause.Interrupted)]
    [InlineData(OpenTurnCloseCause.Forked)]
    public void OpenTurnClosers_ClosesAnOpenTurnWithNoOpenStep(OpenTurnCloseCause cause)
    {
        var closers = SessionRepair.OpenTurnClosers([TurnStart(1, 0)], cause);

        var end = Assert.IsType<TurnEndEvent>(Assert.Single(closers));
        Assert.Equal(1, end.Seq.Value);
        Assert.Equal(1, end.Turn);
        Assert.Equal(KindOf(cause), end.Reason.Kind);
    }

    [Theory]
    [InlineData(OpenTurnCloseCause.Interrupted)]
    [InlineData(OpenTurnCloseCause.Forked)]
    public void OpenTurnClosers_ClosesAnOpenStepBeforeTheTurn(OpenTurnCloseCause cause)
    {
        var closers = SessionRepair.OpenTurnClosers([TurnStart(1, 0), StepStart(1, 1, 1)], cause);

        Assert.Equal(["step/end", "turn/end"], closers.Select(entry => entry.Type));
        Assert.Equal([2L, 3L], closers.Select(entry => entry.Seq.Value));
    }

    [Theory]
    [InlineData(OpenTurnCloseCause.Interrupted)]
    [InlineData(OpenTurnCloseCause.Forked)]
    public void OpenTurnClosers_MarksAnUnrecordedAssistantCallAsNotStarted(OpenTurnCloseCause cause)
    {
        SessionEvent[] events =
        [
            TurnStart(2, 0),
            StepStart(2, 1, 1),
            AssistantWithCalls(2, 1, 2, "call-1"),
        ];

        var closers = SessionRepair.OpenTurnClosers(events, cause);

        Assert.Equal(["tool/result", "step/end", "turn/end"], closers.Select(entry => entry.Type));
        Assert.Equal([3L, 4L, 5L], closers.Select(entry => entry.Seq.Value));

        var result = Assert.IsType<ToolResultEvent>(closers[0]);
        Assert.Equal(2, result.Turn);
        Assert.Equal(1, result.Step);
        Assert.Equal($"{KindOf(cause)}-tool-result-call-1-3", result.Message.Id.Value);
        Assert.Equal("call-1", result.Message.ToolCallId.Value);
        Assert.True(result.Message.IsError);
        Assert.Equal(SessionRecoveryCodes.ToolNotStarted, result.Error!.Code);
        Assert.Equal("ToolNotStartedError", result.Error.Name);
        Assert.Null(result.SourceEventSeqs);
        Assert.Equal("append", result.SurfaceOp.ToString());

        // 时刻复用最后一个真实事件（assistant/message 的 time=2），不是新造的。
        Assert.Equal(2, result.Time);
    }

    [Theory]
    [InlineData(OpenTurnCloseCause.Interrupted)]
    [InlineData(OpenTurnCloseCause.Forked)]
    public void OpenTurnClosers_DoesNotSynthesizeForAnAnsweredCall(OpenTurnCloseCause cause)
    {
        SessionEvent[] events =
        [
            TurnStart(2, 0),
            StepStart(2, 1, 1),
            AssistantWithCalls(2, 1, 2, "call-1"),
            ToolResult(2, 1, "call-1", 3),
        ];

        var closers = SessionRepair.OpenTurnClosers(events, cause);

        Assert.Equal(["step/end", "turn/end"], closers.Select(entry => entry.Type));
    }

    /// <summary>
    /// 回答它的 step 已经关掉了，但回合还开着：**调用不再待定**（step/end 清空），
    /// 所以只补回合边界。这条与上一条的差别只在"step 是否闭过"，而结果同一个。
    /// </summary>
    [Theory]
    [InlineData(OpenTurnCloseCause.Interrupted)]
    [InlineData(OpenTurnCloseCause.Forked)]
    public void OpenTurnClosers_PreservesAnUnansweredCallAfterItsStepClosed(OpenTurnCloseCause cause)
    {
        SessionEvent[] events =
        [
            TurnStart(2, 0),
            StepStart(2, 1, 1),
            AssistantWithCalls(2, 1, 2, "call-1"),
            StepEnd(2, 1, 3),
        ];

        var closers = SessionRepair.OpenTurnClosers(events, cause);

        var end = Assert.IsType<TurnEndEvent>(Assert.Single(closers));
        Assert.Equal(4, end.Seq.Value);
        Assert.Equal(3, end.Time);
        Assert.Equal(KindOf(cause), end.Reason.Kind);
    }

    /// <summary>只补仍然开着的那个回合：已提交的早期回合里的调用一个都不碰。</summary>
    [Theory]
    [InlineData(OpenTurnCloseCause.Interrupted)]
    [InlineData(OpenTurnCloseCause.Forked)]
    public void OpenTurnClosers_OnlySynthesizesForTheStillOpenTurn(OpenTurnCloseCause cause)
    {
        SessionEvent[] events =
        [
            TurnStart(1, 0),
            StepStart(1, 1, 1),
            AssistantWithCalls(1, 1, 2, "old-call"),
            ToolResult(1, 1, "old-call", 3),
            StepEnd(1, 1, 4),
            TurnEnd(1, 5),
            TurnStart(2, 6),
            StepStart(2, 1, 7),
            AssistantWithCalls(2, 1, 8, "new-call"),
        ];

        var closers = SessionRepair.OpenTurnClosers(events, cause);

        Assert.Equal(["tool/result", "step/end", "turn/end"], closers.Select(entry => entry.Type));
        Assert.Equal("new-call", Assert.IsType<ToolResultEvent>(closers[0]).Message.ToolCallId.Value);
    }

    [Theory]
    [InlineData(OpenTurnCloseCause.Interrupted)]
    [InlineData(OpenTurnCloseCause.Forked)]
    public void OpenTurnClosers_SynthesizesForEachUnansweredCallInLogOrder(OpenTurnCloseCause cause)
    {
        SessionEvent[] events =
        [
            TurnStart(1, 0),
            StepStart(1, 1, 1),
            AssistantWithCalls(1, 1, 2, "call-a", "call-b"),
            ToolResult(1, 1, "call-a", 3),
        ];

        var closers = SessionRepair.OpenTurnClosers(events, cause);

        Assert.Equal(3, closers.Count);
        Assert.Equal("call-b", Assert.IsType<ToolResultEvent>(closers[0]).Message.ToolCallId.Value);
    }

    /// <summary>记过 <c>tool/call</c> 的调用，结果里要带上它的序号作为来源引用。</summary>
    [Theory]
    [InlineData(OpenTurnCloseCause.Interrupted)]
    [InlineData(OpenTurnCloseCause.Forked)]
    public void OpenTurnClosers_CarriesSurfaceOpAndSourceSeqsWhenTheCallWasLogged(OpenTurnCloseCause cause)
    {
        SessionEvent[] events =
        [
            TurnStart(1, 0),
            StepStart(1, 1, 1),
            AssistantWithCalls(1, 1, 2, "call-1"),
            ToolCall(1, 1, "call-1", 3),
        ];

        var result = Assert.IsType<ToolResultEvent>(SessionRepair.OpenTurnClosers(events, cause)[0]);

        Assert.Equal("append", result.SurfaceOp.ToString());
        Assert.Equal(new SessionSeq(3), Assert.Single(result.SourceEventSeqs!));
        Assert.Equal("ToolOutcomeUnknownError", result.Error!.Name);
        Assert.Equal(SessionRecoveryCodes.ToolOutcomeUnknown, result.Error.Code);

        var text = Assert.IsType<TextBlock>(Assert.Single(result.Message.Content)).Text;
        Assert.Contains("retry only if the operation is read-only or idempotent", text, StringComparison.Ordinal);
        Assert.Contains("first verify external state or ask the user", text, StringComparison.Ordinal);
    }

    /// <summary>没有对应助手消息的裸 <c>tool/call</c> 不算待定：没有东西可回答。</summary>
    [Theory]
    [InlineData(OpenTurnCloseCause.Interrupted)]
    [InlineData(OpenTurnCloseCause.Forked)]
    public void OpenTurnClosers_HandlesAnOrphanToolCall(OpenTurnCloseCause cause)
    {
        SessionEvent[] events =
        [
            TurnStart(1, 0),
            StepStart(1, 1, 1),
            ToolCall(1, 1, "orphan", 2),
        ];

        var closers = SessionRepair.OpenTurnClosers(events, cause);

        Assert.Equal(["step/end", "turn/end"], closers.Select(entry => entry.Type));
    }

    /// <summary>四段文案逐字（它们直接进模型上下文，改一个字就是改提示词）。</summary>
    [Theory]
    [InlineData(
        OpenTurnCloseCause.Interrupted,
        false,
        "The tool call was interrupted before the Harness recorded it as started. Retry it if it is still needed.")]
    [InlineData(
        OpenTurnCloseCause.Interrupted,
        true,
        "The tool call was interrupted after it was recorded, but no result was durably recorded. Its outcome is unknown. Decide whether to retry from the tool semantics: retry only if the operation is read-only or idempotent; if it may have side effects, first verify external state or ask the user. Do not retry blindly.")]
    [InlineData(
        OpenTurnCloseCause.Forked,
        false,
        "The history inherited by this branch has no record of this tool call starting. The parent session may have executed it after the fork point. Decide whether to retry from the tool semantics: retry only if the operation is read-only or idempotent; if it may have side effects, first verify external state or ask the user. Do not retry blindly.")]
    [InlineData(
        OpenTurnCloseCause.Forked,
        true,
        "The history inherited by this branch records this tool call starting but does not include its result. The parent session may have completed it after the fork point. Decide whether to retry from the tool semantics: retry only if the operation is read-only or idempotent; if it may have side effects, first verify external state or ask the user. Do not retry blindly.")]
    public void OpenTurnClosers_PinsTheExactModelVisibleWording(
        OpenTurnCloseCause cause,
        bool started,
        string expected)
    {
        SessionEvent[] events = started
            ?
            [
                TurnStart(1, 0),
                StepStart(1, 1, 1),
                AssistantWithCalls(1, 1, 2, "call-1"),
                ToolCall(1, 1, "call-1", 3),
            ]
            :
            [
                TurnStart(1, 0),
                StepStart(1, 1, 1),
                AssistantWithCalls(1, 1, 2, "call-1"),
            ];

        var result = Assert.IsType<ToolResultEvent>(SessionRepair.OpenTurnClosers(events, cause)[0]);
        var text = Assert.IsType<TextBlock>(Assert.Single(result.Message.Content)).Text;

        Assert.Equal(expected, text);
    }

    /// <summary>
    /// 错误码在两种原因之间**共享**：它们陈述的是同一个关于"调用记录到了哪一步"的事实，
    /// 不同的只是"谁把它打断了"。文案才需要按原因分开。
    /// </summary>
    [Fact]
    public void RecoveryCodes_AreSharedAcrossCauses()
    {
        foreach (var cause in Causes)
        {
            var notStarted = Assert.IsType<ToolResultEvent>(
                SessionRepair.OpenTurnClosers([TurnStart(1, 0), AssistantWithCalls(1, 1, 2, "call-1")], cause)[0]);
            Assert.Equal("ToolNotStartedError", notStarted.Error!.Name);
            Assert.Equal(SessionRecoveryCodes.ToolNotStarted, notStarted.Error.Code);

            var started = Assert.IsType<ToolResultEvent>(
                SessionRepair.OpenTurnClosers(
                    [TurnStart(1, 0), AssistantWithCalls(1, 1, 2, "call-1"), ToolCall(1, 1, "call-1", 3)],
                    cause)[0]);
            Assert.Equal("ToolOutcomeUnknownError", started.Error!.Name);
            Assert.Equal(SessionRecoveryCodes.ToolOutcomeUnknown, started.Error.Code);
        }
    }

    /// <summary>公开入口只固定了原因；原因选择本身是内部的。</summary>
    [Fact]
    public void InterruptedTurnClosers_IsTheInterruptedCauseEntry()
    {
        SessionEvent[] events = [TurnStart(1, 0), AssistantWithCalls(1, 1, 2, "call-1")];

        // 不比整个 record：SessionEvent 的自动相等对载荷里的集合是**引用**比，
        // 两次调用产出不同的 List 实例，于是整型比永远不等（上游 vitest 用的是深比较）。
        Assert.Equal(
            SessionRepair.OpenTurnClosers(events, OpenTurnCloseCause.Interrupted)
                .Select(entry => (entry.Type, entry.Seq.Value)),
            SessionRepair.InterruptedTurnClosers(events)
                .Select(entry => (entry.Type, entry.Seq.Value)));

        var end = Assert.IsType<TurnEndEvent>(SessionRepair.InterruptedTurnClosers(events)[^1]);
        Assert.IsType<InterruptedTurnEnd>(end.Reason);
    }

    /// <summary>同一批空调用被连续恢复两次时，id 里那个序号会变——所以它们不是同一条事件。</summary>
    [Fact]
    public void SynthesizedMessageIdsTrackTheirSeq()
    {
        SessionEvent[] events = [TurnStart(1, 0), AssistantWithCalls(1, 1, 2, "call-1")];

        var first = Assert.IsType<ToolResultEvent>(SessionRepair.InterruptedTurnClosers(events)[0]);
        var again = Assert.IsType<ToolResultEvent>(SessionRepair.InterruptedTurnClosers(events)[0]);

        Assert.Equal("interrupted-tool-result-call-1-3", first.Message.Id.Value);
        Assert.Equal(first.Message.Id, again.Message.Id);
    }
}
