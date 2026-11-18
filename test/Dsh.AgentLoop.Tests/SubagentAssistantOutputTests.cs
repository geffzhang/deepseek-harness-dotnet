namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 子代理最终助手输出的规范化选择（上游
/// <c>packages/subagent/subagent/src/assistant-output.ts</c>；判据
/// <c>tests/assistant-output.spec.ts</c> 7 条 <c>it</c>，全部直呼、零 <c>Context</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>选片：</b> <c>subagent/subagent</c> 本体 5143 行、约 340 条判据，其中绝大多数要起服务栈。
/// 本文件是那一格里**唯一完全不需要 Context** 的一格（输入是事件数组、输出是内容块）。
/// §462 收尾后按「核心运行时可交付」的目标选它。
/// </para>
/// <para>
/// <b>零新增依赖：</b> <see cref="AssistantStreams.JoinText"/> 就是上游
/// <c>joinAssistantStreamText</c>（语义逐条相同）；<see cref="ContentBlock"/> 与两个助手事件
/// 类型都已落地。
/// </para>
/// </remarks>
public sealed class SubagentAssistantOutputTests
{
    private static AssistantMessageEvent Message(params ContentBlock[] content) =>
        new(1, 1, Messages.CreateAssistantMessage(content, "mock", "mock"), [])
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static AssistantAttemptEvent TextDelta(string text) =>
        new(1, 1, [new TextChunksRecord(0, 0, [], [text])]);

    private static AssistantAttemptEvent ReasoningDelta(string text) =>
        new(1, 1, [new ReasoningChunksRecord(0, 0, [], [text])]);

    private static ToolResultEvent ToolResult(string text) =>
        new(1, 1, new ToolResultMessage(new MessageId("t1"), [new TextBlock(text)], new ToolCallId("call-1"), isError: false))
        {
            SurfaceOp = SurfaceOp.Append,
        };

    /// <summary>一比一 <c>:39</c>：越过后面那条空用量消息，选最后一条非空消息。</summary>
    [Fact]
    public void SelectsTheLastNonEmptyMessagePastALaterEmptyUsageOnlyMessage()
    {
        var events = new SessionEvent[]
        {
            Message(new TextBlock("step one")),
            Message(new TextBlock("step two")),
            Message(),
        };

        Assert.Equal([new TextBlock("step two")], SubagentAssistantOutput.Final(events));
    }

    /// <summary>一比一 <c>:47</c>：非空消息优先于它前后流式到达的文本。</summary>
    [Fact]
    public void PrefersANonEmptyMessageOverTextStreamedBeforeAndAfterIt()
    {
        var events = new SessionEvent[]
        {
            TextDelta("earlier partial"),
            Message(new TextBlock("complete answer")),
            TextDelta("later partial"),
            Message(),
        };

        Assert.Equal([new TextBlock("complete answer")], SubagentAssistantOutput.Final(events));
    }

    /// <summary>一比一 <c>:54</c>：无文本的助手内容也算「非空消息」。</summary>
    [Fact]
    public void TreatsTextlessAssistantContentAsANonEmptyMessage()
    {
        ContentBlock[] content = [new ReasoningBlock("complete reasoning")];

        Assert.Equal(
            content,
            SubagentAssistantOutput.Final([TextDelta("streamed text"), Message(content), TextDelta("later partial")]));
    }

    /// <summary>一比一 <c>:59</c>：回退到文本增量，**不含**推理与工具结果内容。</summary>
    [Fact]
    public void FallsBackToTextDeltasWithoutIncludingReasoningOrToolResultContent()
    {
        var events = new SessionEvent[]
        {
            ReasoningDelta("thinking"),
            TextDelta("partial "),
            ToolResult("tool output"),
            TextDelta("answer"),
            Message(),
        };

        Assert.Equal([new TextBlock("partial answer")], SubagentAssistantOutput.Final(events));
    }

    /// <summary>一比一 <c>:70</c>：孩子既没消息也没文本时返回 null。</summary>
    [Fact]
    public void ReturnsNullWhenTheChildProducedNeitherMessagesNorText()
    {
        Assert.Null(SubagentAssistantOutput.Final([]));
        Assert.Null(SubagentAssistantOutput.Final([ReasoningDelta("thinking"), Message()]));
    }

    /// <summary>一比一 <c>:77</c>：把原始文本片段折进同一个流式回退（ACP 块传输）。</summary>
    [Fact]
    public void FoldsRawTextPiecesIntoTheSameStreamedFallback()
    {
        var fold = new AssistantOutputFold();
        fold.PushText("partial ");
        fold.PushText(string.Empty);
        fold.PushText("answer");

        Assert.Equal([new TextBlock("partial answer")], fold.Collect());
    }

    /// <summary>一比一 <c>:85</c>：在折进任何输出之前 <c>Collect</c> 返回 null。</summary>
    [Fact]
    public void CollectsNullUntilAnyOutputIsFolded()
    {
        Assert.Null(new AssistantOutputFold().Collect());
    }
}
