namespace Dsh.Ai.ChatClient.Tests;

using Microsoft.Extensions.AI;

/// <summary>
/// 判据 ⑤ 的落点：跨过 <c>IChatClient</c> 边界之后，chunk 序列仍足以重建同样的块。
/// </summary>
/// <remarks>
/// <para>
/// 上游 dsh 的模型流带 <c>Partial</c> 快照与块下标，M.E.AI 的 <see cref="ChatResponseUpdate"/>
/// 两者都没有（<c>N005</c>）。所以"不丢快照"这件事在本仓不能靠投影结果证明，
/// 只能靠**往返**证明：把每条 chunk 投影成 update、再取回来、交给同一个装配器，
/// 结果必须与直接装配完全一致。
/// </para>
/// <para>
/// 同一批数据还要证另一半：一个**只读 <see cref="ChatResponseUpdate.Contents"/>** 的
/// M.E.AI 消费方（不知道 <c>RawRepresentation</c> 这回事）也得拿到正确的文本、用量与结束原因。
/// 两半缺一：只有前者是本仓自娱自乐，只有后者则"看起来对"但块下标与重放信封全丢了。
/// </para>
/// </remarks>
public sealed class BoundaryRoundTripTests
{
    [Fact]
    public void RoundTrip_WhenReplayingAWholeConversation_ShouldAssembleExactlyTheSameBlocks()
    {
        var chunks = Conversation();

        var direct = Assembly.Of(chunks);
        var viaBoundary = Assembly.Of(RoundTrip(chunks));

        Assert.Equal(direct.Blocks(), viaBoundary.Blocks());
        Assert.Equal(direct.Usage, viaBoundary.Usage);
        Assert.Equal(direct.Finish, viaBoundary.Finish);
        Assert.Same(direct.ReplayState!.Response, viaBoundary.ReplayState!.Response);
        Assert.Equal(direct.ReplayState.Blocks?.Count, viaBoundary.ReplayState.Blocks?.Count);
    }

    [Fact]
    public void RoundTrip_ShouldPreserveTheChunkCountAndIdentity()
    {
        var chunks = Conversation();
        var state = new StreamProjectionState();

        var recovered = new List<StreamChunk>();
        foreach (var chunk in chunks)
        {
            recovered.Add(ChatResponseRecovery.Recover(ChatResponseProjection.Project(chunk, state)));
        }

        // "一条 chunk 恰好一个 update"必须真的做到：少一条就意味着某条 chunk 被吞了。
        Assert.Equal(chunks.Count, recovered.Count);
        for (var index = 0; index < chunks.Count; index++)
        {
            Assert.Same(chunks[index], recovered[index]);
        }
    }

    [Fact]
    public void RoundTrip_WhenTheStreamWasTruncated_ShouldKeepTheTruncationSemantics()
    {
        var chunks = TruncatedConversation();

        var direct = Assembly.Of(chunks);
        var viaBoundary = Assembly.Of(RoundTrip(chunks));

        // max-tokens 时装配器丢弃全部工具调用块。这条纪律必须在跨边界之后仍然成立——
        // 它是"截断回合零执行"的唯一依据，丢了它半个工具调用会被真的执行。
        Assert.Equal(direct.Blocks(), viaBoundary.Blocks());
        Assert.DoesNotContain(viaBoundary.Blocks(), block => block is ToolCallBlock);
        Assert.IsType<MaxTokensFinish>(viaBoundary.Finish);
    }

    [Fact]
    public void RoundTrip_WhenTheStreamFailed_ShouldPreserveTheFailureFact()
    {
        var failure = new LlmFailure("upstream 503", LlmErrorCodes.Unknown, Status: 503);
        var chunks = new StreamChunk[]
        {
            new TextDeltaChunk(0, "partial"),
            new FinishChunk(new ErrorFinish(failure)),
        };

        var viaBoundary = Assembly.Of(RoundTrip(chunks));

        var finish = Assert.IsType<ErrorFinish>(viaBoundary.Finish);
        Assert.Equal("upstream 503", finish.Failure.Message);
        Assert.Equal(503, finish.Failure.Status);

        // 已经到达的文本要保住：失败回合不是空回合。
        var blocks = viaBoundary.Blocks();
        Assert.Equal(new TextBlock("partial"), Assert.Single(blocks));
    }

    [Fact]
    public void RoundTrip_WhenTheStreamWasAborted_ShouldStayDistinguishableFromAnError()
    {
        var chunks = new StreamChunk[]
        {
            new FinishChunk(new AbortedFinish(new LlmFailure("cancelled", LlmErrorCodes.Aborted))),
        };

        var viaBoundary = Assembly.Of(RoundTrip(chunks));

        Assert.IsType<AbortedFinish>(viaBoundary.Finish);
    }

    [Fact]
    public void Boundary_WhenConsumerIgnoresRawRepresentation_ShouldStillReadTheWholeText()
    {
        var updates = Project(Conversation());

        var response = updates.ToChatResponse();

        Assert.Equal("Hello", response.Text);
    }

    [Fact]
    public void Boundary_WhenConsumerIgnoresRawRepresentation_ShouldStillSeeUsageAndFinish()
    {
        var response = Project(Conversation()).ToChatResponse();

        Assert.Equal(ChatFinishReason.ToolCalls, response.FinishReason);
        Assert.NotNull(response.Usage);
        Assert.Equal(15, response.Usage.InputTokenCount);
        Assert.Equal(5, response.Usage.OutputTokenCount);
        Assert.Equal(20, response.Usage.TotalTokenCount);
    }

    [Fact]
    public void Boundary_WhenConsumerIgnoresRawRepresentation_ShouldStillSeeReasoningContent()
    {
        var response = Project(Conversation()).ToChatResponse();

        var reasoning = response.Messages
            .SelectMany(message => message.Contents)
            .OfType<TextReasoningContent>()
            .ToList();

        Assert.Equal("think", Assert.Single(reasoning).Text);
    }

    [Fact]
    public void Boundary_WhenToolCallIsStreamed_ShouldExposeEveryDeltaSeparately()
    {
        var response = Project(Conversation()).ToChatResponse();

        var calls = response.Messages
            .SelectMany(message => message.Contents)
            .OfType<FunctionCallContent>()
            .ToList();

        // 两个增量就是两条内容：合并会把"真增量"这件事在边界上抹掉。
        Assert.Equal(2, calls.Count);
        Assert.All(calls, call => Assert.Null(call.Arguments));
        Assert.Equal("get_weather", calls[0].Name);
        Assert.Equal("get_weather", calls[1].Name);
        Assert.Equal("""{"city":""", calls[0].AdditionalProperties!["dsh.argumentsDelta"]);
        Assert.Equal("""sf"}""", calls[1].AdditionalProperties!["dsh.argumentsDelta"]);
    }

    /// <summary>reasoning + text + tool-call + usage + 成功结束。</summary>
    private static List<StreamChunk> Conversation()
    {
        var callId = new ToolCallId("call-1");
        const string arguments = """{"city":"sf"}""";

        return
        [
            new BlockStartChunk(0, ContentBlockTypes.Reasoning),
            new ReasoningDeltaChunk(0, "think"),
            new BlockEndChunk(0, new ReasoningBlock("think")),

            new BlockStartChunk(1, ContentBlockTypes.Text),
            new TextDeltaChunk(1, "Hel"),
            new TextDeltaChunk(1, "lo"),
            new BlockEndChunk(1, new TextBlock("Hello")),

            new BlockStartChunk(2, ContentBlockTypes.ToolCall),
            new ToolCallDeltaChunk(2, callId, "get_weather", """{"city":"""),
            new ToolCallDeltaChunk(2, callId, null, """sf"}"""),
            new BlockEndChunk(2, new ToolCallBlock(callId, "get_weather", arguments)),

            // 互斥计数：未命中 10 + 命中 3 + 写入 2 = 计费输入 15。
            // 不做加法的话这里会是 10，而"少算输入"只在有缓存命中时出现，没有任何断言会红。
            new UsageChunk(new TokenUsage(10, 5, 20, CacheReadTokens: 3, CacheWriteTokens: 2)),
            new FinishChunk(
                ToolCallsFinish.Instance,
                new ReplayEnvelope("resp-1", ["r", "t", "c"])),
        ];
    }

    /// <summary>达到输出上限、工具调用只写了一半。</summary>
    private static List<StreamChunk> TruncatedConversation()
    {
        var callId = new ToolCallId("call-1");

        return
        [
            new BlockStartChunk(0, ContentBlockTypes.Text),
            new TextDeltaChunk(0, "let me check"),
            new BlockEndChunk(0, new TextBlock("let me check")),

            new BlockStartChunk(1, ContentBlockTypes.ToolCall),
            new ToolCallDeltaChunk(1, callId, "get_weather", """{"city":"""),
            new UsageChunk(new TokenUsage(10, 4096)),
            new FinishChunk(MaxTokensFinish.Instance),
        ];
    }

    private static List<StreamChunk> RoundTrip(IEnumerable<StreamChunk> chunks)
    {
        var state = new StreamProjectionState();
        var recovered = new List<StreamChunk>();
        foreach (var chunk in chunks)
        {
            recovered.Add(ChatResponseRecovery.Recover(ChatResponseProjection.Project(chunk, state)));
        }

        return recovered;
    }

    private static List<ChatResponseUpdate> Project(List<StreamChunk> chunks)
    {
        var state = new StreamProjectionState();
        return [.. chunks.Select(chunk => ChatResponseProjection.Project(chunk, state))];
    }
}
