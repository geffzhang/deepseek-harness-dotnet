namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;

/// <summary>
/// 子代理结算通知（上游
/// <c>packages/subagent/subagent/src/continuation-messages.ts</c> 的
/// <c>createSettlementMessage</c>／<c>settlementSummary</c>；判据
/// <c>tests/continuation-messages.spec.ts</c> 4 条，全部直呼）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落 2 个纯函数。</b> 同文件另两个（<c>createAgentMessage</c>、
/// <c>withContinuableReturnGuidance</c>）要活 <c>Agent</c> 对象 ⇒ 随服务栈留后。
/// </para>
/// </remarks>
public sealed class SubagentSettlementMessageTests
{
    private const string ChildId = "settled-child";

    private static ContentBlock Text(string value) => new TextBlock(value);

    private static readonly ContentBlock Reasoning = new ReasoningBlock("private child reasoning");

    private static readonly ContentBlock ToolCall =
        new ToolCallBlock(new ToolCallId("child-call"), "read", "{}");

    private static ContentBlock SummaryBlock() =>
        Text($"Background subagent {ChildId} finished and will do no further work unless you send it more.");

    /// <summary>
    /// 一比一 <c>:11</c>：只报告收尾文本，且不动原输出（两档：推理在前 / 工具调用在后）。
    /// </summary>
    [Theory]
    [InlineData("reasoning first")]
    [InlineData("tool call last")]
    public void ReportsOnlyTheClosingText(string label)
    {
        ContentBlock[] output = label == "reasoning first"
            ? [Reasoning, Text("answer")]
            : [Text("answer"), ToolCall];

        var message = SubagentSettlementMessage.CreateSettlementMessage(
            ChildId, new SubagentResult(output, SubagentStopReason.Completed));

        Assert.Equal("user", message.Role);
        Assert.Equal(
            [SummaryBlock(), Text("Its closing message:"), Text("answer")],
            message.Content);

        // 原输出未被改动：上游那条判据用 structuredClone 前后比对，这里比长度与逐位值。
        Assert.Equal(2, output.Length);
        Assert.Equal(
            label == "reasoning first" ? [Reasoning, Text("answer")] : [Text("answer"), ToolCall],
            output);
    }

    /// <summary>
    /// 一比一 <c>:26</c>：没有收尾消息的三种形态（空输出／只有推理／空文本）。
    /// </summary>
    [Theory]
    [InlineData("empty output")]
    [InlineData("reasoning only")]
    [InlineData("empty text")]
    public void ReportsNoClosingMessage(string label)
    {
        ContentBlock[] output = label switch
        {
            "empty output" => [],
            "reasoning only" => [Reasoning],
            _ => [Text(string.Empty)],
        };

        var message = SubagentSettlementMessage.CreateSettlementMessage(
            ChildId, new SubagentResult(output, SubagentStopReason.Completed));

        Assert.Equal(
            [SummaryBlock(), Text("It left no closing message.")],
            message.Content);
    }

    /// <summary>一比一 <c>:41</c>：保持文本块的顺序与字节，跳过的推理与工具调用不出现。</summary>
    [Fact]
    public void PreservesTextBlockOrderAndBytesAroundOmittedReasoningAndToolCalls()
    {
        var first = Text("  first\n");
        var second = Text("\n第二段  ");

        var message = SubagentSettlementMessage.CreateSettlementMessage(
            ChildId,
            new SubagentResult([Reasoning, first, ToolCall, second], SubagentStopReason.Completed));

        Assert.Equal(
            [SummaryBlock(), Text("Its closing message:"), first, second],
            message.Content);
    }

    /// <summary>一比一 <c>:57</c>：收尾文本与结构化结果、诊断一起出现（且顺序固定）。</summary>
    [Fact]
    public void IncludesClosingTextAlongsideStructuredResultsAndDiagnostics()
    {
        var message = SubagentSettlementMessage.CreateSettlementMessage(
            ChildId,
            new SubagentResult(
                [Text("final answer")],
                SubagentStopReason.Completed,
                Structured: new Dictionary<string, object> { ["answer"] = 42 },
                Diagnostic: "safe diagnostic"));

        Assert.Equal(
            [
                SummaryBlock(),
                Text("Its closing message:"),
                Text("final answer"),
                Text("Structured result: {\"answer\":42}"),
                Text("safe diagnostic"),
            ],
            message.Content);
    }

    /// <summary>
    /// 甲：五种结束方式的措辞各不相同，且只有 <c>Completed</c> 分「可续／不可续」。
    /// </summary>
    /// <remarks>
    /// <b>这是上游 <c>settlementSummary</c> 的核心语义、但 4 条判据只覆盖了 completed 一档。</b>
    /// 其余四种（被停／超 token／拒绝／失败）都**不该让父代理以为任务完成**——
    /// 文案里不能出现「finished」以外的完成暗示，这条落地它。
    /// </remarks>
    [Fact]
    public void EveryStopReasonHasItsOwnWordingAndOnlyCompletedSplitsOnContinuable()
    {
        var completed = SubagentSettlementMessage.SettlementSummary(ChildId, SubagentStopReason.Completed, true);
        var notContinuable = SubagentSettlementMessage.SettlementSummary(ChildId, SubagentStopReason.Completed, false);
        Assert.NotEqual(completed, notContinuable);
        Assert.Contains("unless you send it more", completed, StringComparison.Ordinal);
        Assert.Contains("cannot receive follow-up", notContinuable, StringComparison.Ordinal);

        var others = new[]
        {
            SubagentSettlementMessage.SettlementSummary(ChildId, SubagentStopReason.Aborted, true),
            SubagentSettlementMessage.SettlementSummary(ChildId, SubagentStopReason.MaxTokens, true),
            SubagentSettlementMessage.SettlementSummary(ChildId, SubagentStopReason.Refusal, true),
            SubagentSettlementMessage.SettlementSummary(ChildId, SubagentStopReason.Error, true),
        };

        // 四种非完成结束两两不同，且都不等于 completed 的两种说法。
        Assert.Equal(4, others.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain(completed, others);
        Assert.DoesNotContain(notContinuable, others);

        // 不可续对非完成结束**没有影响**（上游只有 completed 分支读 continuable）。
        Assert.Equal(others[0], SubagentSettlementMessage.SettlementSummary(ChildId, SubagentStopReason.Aborted, false));
    }

    /// <summary>
    /// 乙：认不出的结束方式按「异常结束」叙述，**不静默当成成功**。
    /// </summary>
    /// <remarks>
    /// 上游那条 <c>default</c> 分支的注释写得很清楚：<c>SubagentResult['stopReason']</c> 是
    /// merge-extensible 的，需要后端加变体；**一个无法命名的结束方式应当报成「没完成」，
    /// 而不是静默算成功**。本仓用 <see cref="SubagentStopReason.Unknown"/> 兜底。
    /// </remarks>
    [Fact]
    public void AnUnrecognizedStopReasonReadsAsAbnormalNotSuccess()
    {
        var summary = SubagentSettlementMessage.SettlementSummary(ChildId, SubagentStopReason.Unknown, true);

        Assert.Contains("ended abnormally", summary, StringComparison.Ordinal);
        Assert.Contains("before it finished", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("finished and will do no further work", summary, StringComparison.Ordinal);
    }

    /// <summary>
    /// 丙：来源是 <c>subagent-settled</c> 且 form 是 <c>notice</c>，summary 已被截断。
    /// </summary>
    /// <remarks>
    /// <b>这条钉两件事</b>：①「agent 消息」与「子代理结算」必须是**不同的 kind**
    /// （上游注释：合并会把孩子没说过的话算到它头上）；② 落进日志的 summary 走
    /// <see cref="ContextSummaries.Bound"/>，因为输入里含调用方文本、可能任意长。
    /// </remarks>
    [Fact]
    public void TheSourceIsSubagentSettledWithANoticeFormAndABoundedSummary()
    {
        var longDiagnostic = new string('x', 400);
        var message = SubagentSettlementMessage.CreateSettlementMessage(
            ChildId,
            new SubagentResult([Text("answer")], SubagentStopReason.Completed, Diagnostic: longDiagnostic));

        var source = Assert.IsType<SubagentSettledMessageSource>(message.Source);
        Assert.Equal("subagent-settled", source.Kind);
        Assert.Equal(ChildId, source.SenderSessionId);

        var form = Assert.IsType<NoticeMessageSourceForm>(source.Form);
        Assert.Equal("notice", form.Kind);
        Assert.True(form.Summary.Length <= ContextSummaries.SummaryMaxChars);

        // FormOf 必须认出这个来源（否则消费方取不到 form）。
        Assert.Same(source.Form, MessageSources.FormOf(source));

        // ⚠️ 上面那档的 summary 只有几十个字符、**达不到 120 的上限**，
        // 钉不到「截断」这条路径。补一档超长 childId 的场景：
        // summary 里内嵌 childId，于是 id 够长就能把整句推过上限。
        var longChildId = new string('c', 300);
        var longMessage = SubagentSettlementMessage.CreateSettlementMessage(
            longChildId,
            new SubagentResult([Text("answer")], SubagentStopReason.Completed));
        var longSource = Assert.IsType<SubagentSettledMessageSource>(longMessage.Source);

        Assert.Equal(ContextSummaries.SummaryMaxChars, longSource.Summary.Length);
        Assert.EndsWith("…", longSource.Summary, StringComparison.Ordinal);
    }

    /// <summary>
    /// 丁：<c>agent-message</c> 是另一个 kind、form 恒为 <c>relay</c>。
    /// </summary>
    [Fact]
    public void AgentMessageSourceIsADifferentKindWithRelayForm()
    {
        var source = new AgentMessageSource("sender-1");

        Assert.Equal("agent-message", source.Kind);
        Assert.Equal("sender-1", source.SenderSessionId);
        Assert.Equal("relay", source.Form.Kind);
        Assert.Same(source.Form, MessageSources.FormOf(source));
    }
}
