namespace Dsh.Ai.ChatClient.Tests;

using Microsoft.Extensions.AI;

public sealed class ResponseProjectionTests
{
    [Fact]
    public void Project_WhenTextDelta_ShouldProduceExactlyOneUpdateCarryingTheOriginalChunk()
    {
        var chunk = new TextDeltaChunk(0, "hello");

        var update = ChatResponseProjection.Project(chunk, new StreamProjectionState());

        Assert.Same(chunk, update.RawRepresentation);
        Assert.Equal(ChatRole.Assistant, update.Role);
        Assert.Equal("text-delta", update.AdditionalProperties!["dsh.chunkType"]);
        var text = Assert.IsType<TextContent>(Assert.Single(update.Contents));
        Assert.Equal("hello", text.Text);
    }

    [Fact]
    public void Project_WhenReasoningDelta_ShouldUseReasoningContent()
    {
        var update = ChatResponseProjection.Project(
            new ReasoningDeltaChunk(1, "thinking"),
            new StreamProjectionState());

        var reasoning = Assert.IsType<TextReasoningContent>(Assert.Single(update.Contents));
        Assert.Equal("thinking", reasoning.Text);
    }

    [Fact]
    public void Project_WhenTextDeltaIsEmpty_ShouldStillProduceOneUpdate()
    {
        var update = ChatResponseProjection.Project(
            new TextDeltaChunk(0, string.Empty),
            new StreamProjectionState());

        Assert.Single(update.Contents);

        // "一条 chunk 恰好一个 update"是契约：空增量也照样占一个位置，
        // 否则"消费方数了几个 update"与"provider 发了几条 chunk"就不再可比。
        Assert.Equal("text-delta", update.AdditionalProperties!["dsh.chunkType"]);
    }

    [Fact]
    public void Project_WhenToolCallDeltaWithoutName_ShouldRememberTheNameFromTheFirstDelta()
    {
        // 上游只在工具调用的第一个 delta 上带 name。
        var state = new StreamProjectionState();
        var first = ChatResponseProjection.Project(
            new ToolCallDeltaChunk(0, new ToolCallId("call-1"), "get_weather", """{"ci"""),
            state);
        var second = ChatResponseProjection.Project(
            new ToolCallDeltaChunk(0, new ToolCallId("call-1"), null, """ty":"sf"}"""),
            state);

        var firstCall = Assert.IsType<FunctionCallContent>(Assert.Single(first.Contents));
        var secondCall = Assert.IsType<FunctionCallContent>(Assert.Single(second.Contents));

        Assert.Equal("get_weather", firstCall.Name);
        Assert.Equal("get_weather", secondCall.Name);
    }

    [Fact]
    public void Project_WhenToolCallDelta_ShouldKeepArgumentsEmptyAndCarryTheRawDelta()
    {
        var update = ChatResponseProjection.Project(
            new ToolCallDeltaChunk(2, new ToolCallId("call-1"), "get_weather", """{"city":"""),
            new StreamProjectionState());

        var call = Assert.IsType<FunctionCallContent>(Assert.Single(update.Contents));

        // 半截 JSON 不是参数。解析它等于在"抛异常"与"吞掉"之间选一个，
        // 而两种选择都会让断言"截断的半个工具调用"变得不可能。
        Assert.Null(call.Arguments);
        Assert.Equal("""{"city":""", call.AdditionalProperties!["dsh.argumentsDelta"]);
        Assert.Equal(2, call.AdditionalProperties["dsh.index"]);
    }

    [Fact]
    public void Project_WhenTwoToolCallsInterleave_ShouldNotLeakNamesBetweenThem()
    {
        var state = new StreamProjectionState();
        ChatResponseProjection.Project(
            new ToolCallDeltaChunk(0, new ToolCallId("a"), "first", "{}"),
            state);
        ChatResponseProjection.Project(
            new ToolCallDeltaChunk(1, new ToolCallId("b"), "second", "{}"),
            state);

        var update = ChatResponseProjection.Project(
            new ToolCallDeltaChunk(0, new ToolCallId("a"), null, ""),
            state);

        Assert.Equal("first", Assert.IsType<FunctionCallContent>(Assert.Single(update.Contents)).Name);
    }

    [Fact]
    public void Project_WhenToolCallNameWasNeverSeen_ShouldFallBackToAnEmptyName()
    {
        var update = ChatResponseProjection.Project(
            new ToolCallDeltaChunk(0, new ToolCallId("orphan"), null, "{}"),
            new StreamProjectionState());

        Assert.Equal(string.Empty, Assert.IsType<FunctionCallContent>(Assert.Single(update.Contents)).Name);
    }

    [Fact]
    public void Project_WhenBlockStart_ShouldNotProjectStandardContent()
    {
        var update = ChatResponseProjection.Project(
            new BlockStartChunk(3, ContentBlockTypes.Reasoning),
            new StreamProjectionState());

        // 块里的内容由前面的 delta 逐段投影过了；这里再投影一次会让累加型消费方看到两遍。
        Assert.Empty(update.Contents);
        Assert.Equal(ContentBlockTypes.Reasoning, update.AdditionalProperties!["dsh.blockType"]);
        Assert.Equal(3, update.AdditionalProperties["dsh.index"]);
    }

    [Fact]
    public void Project_WhenBlockEnd_ShouldNotProjectStandardContent()
    {
        var update = ChatResponseProjection.Project(
            new BlockEndChunk(0, new TextBlock("hello")),
            new StreamProjectionState());

        Assert.Empty(update.Contents);
        Assert.Equal(0, update.AdditionalProperties!["dsh.index"]);
    }

    [Fact]
    public void Project_WhenUsage_ShouldAddUpTheMutuallyExclusiveCounts()
    {
        var update = ChatResponseProjection.Project(
            new UsageChunk(new TokenUsage(
                InputTokens: 10,
                OutputTokens: 5,
                TotalTokens: 20,
                CacheReadTokens: 3,
                CacheWriteTokens: 2,
                ReasoningTokens: 1)),
            new StreamProjectionState());

        var usage = Assert.IsType<UsageContent>(Assert.Single(update.Contents)).Details;

        // dsh 的 inputTokens 只含**未命中缓存**的部分，计费输入是三者之和。
        Assert.Equal(15, usage.InputTokenCount);
        Assert.Equal(5, usage.OutputTokenCount);
        Assert.Equal(3, usage.CachedInputTokenCount);
        Assert.Equal(1, usage.ReasoningTokenCount);
        Assert.Equal(20, usage.TotalTokenCount);
    }

    [Fact]
    public void Project_WhenUsageOmitsCacheFields_ShouldLeaveThemNull()
    {
        var update = ChatResponseProjection.Project(
            new UsageChunk(new TokenUsage(10, 5)),
            new StreamProjectionState());

        var usage = Assert.IsType<UsageContent>(Assert.Single(update.Contents)).Details;

        Assert.Equal(10, usage.InputTokenCount);
        // "这次没有这个维度"与"有这个维度且为零"是两件事，不能合并。
        Assert.Null(usage.CachedInputTokenCount);
        Assert.Null(usage.ReasoningTokenCount);
        Assert.Equal(15, usage.TotalTokenCount);
    }

    [Fact]
    public void Project_WhenUsageIsPresent_ShouldKeepTheOriginalObjectAlongside()
    {
        var original = new TokenUsage(1, 2, 3, 4, 5, 6);
        var update = ChatResponseProjection.Project(
            new UsageChunk(original),
            new StreamProjectionState());

        var content = Assert.IsType<UsageContent>(Assert.Single(update.Contents));

        // UsageDetails 是投影：cacheWriteTokens 在里面没有位置，靠这份原始对象才不丢。
        Assert.Same(original, content.AdditionalProperties!["dsh.usage"]);
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("tool-calls")]
    [InlineData("max-tokens")]
    public void Project_WhenFinishHasAMapping_ShouldUseIt(string kind)
    {
        FinishReason reason = kind switch
        {
            "stop" => StopFinish.Instance,
            "tool-calls" => ToolCallsFinish.Instance,
            _ => MaxTokensFinish.Instance,
        };

        var update = ChatResponseProjection.Project(
            new FinishChunk(reason),
            new StreamProjectionState());

        var expected = kind switch
        {
            "stop" => ChatFinishReason.Stop,
            "tool-calls" => ChatFinishReason.ToolCalls,
            _ => ChatFinishReason.Length,
        };

        Assert.Equal(expected, update.FinishReason);
        Assert.Empty(update.Contents);
    }

    [Fact]
    public void Project_WhenFinishIsAborted_ShouldLeaveFinishReasonNull()
    {
        var update = ChatResponseProjection.Project(
            new FinishChunk(new AbortedFinish(new LlmFailure("cancelled", LlmErrorCodes.Aborted))),
            new StreamProjectionState());

        // 硬塞一个 Stop 会让"中途被取消"看起来像"正常说完"。
        Assert.Null(update.FinishReason);
    }

    [Fact]
    public void Project_WhenFinishIsError_ShouldLeaveFinishReasonNull()
    {
        var update = ChatResponseProjection.Project(
            new FinishChunk(new ErrorFinish(new LlmFailure("boom", LlmErrorCodes.Unknown))),
            new StreamProjectionState());

        Assert.Null(update.FinishReason);
    }

    [Fact]
    public void Project_ShouldNeverSetConversationIdOrMessageId()
    {
        var update = ChatResponseProjection.Project(
            new TextDeltaChunk(0, "x"),
            new StreamProjectionState());

        // MAF 的 ThrowOnChatHistoryProviderConflict 默认 true：只要客户端回报了会话身份，
        // 同时配了 history provider 的 Agent 会直接抛。dsh 的 chunk 也没有消息身份。
        Assert.Null(update.ConversationId);
        Assert.Null(update.MessageId);
    }

    [Fact]
    public void Project_WhenChunkTypeIsPluginDefined_ShouldPassThroughWithoutGuessing()
    {
        var chunk = new CustomChunk();

        var update = ChatResponseProjection.Project(chunk, new StreamProjectionState());

        Assert.Same(chunk, update.RawRepresentation);
        Assert.Equal("plugin-custom", update.AdditionalProperties!["dsh.chunkType"]);
        Assert.Empty(update.Contents);
    }

    [Fact]
    public void Recover_WhenUpdateCarriesAChunk_ShouldReturnTheSameInstance()
    {
        var chunk = new FinishChunk(StopFinish.Instance, new ReplayEnvelope(new { id = "r1" }));
        var update = ChatResponseProjection.Project(chunk, new StreamProjectionState());

        Assert.Same(chunk, ChatResponseRecovery.Recover(update));
    }

    [Fact]
    public void TryRecover_WhenUpdateIsForeign_ShouldReturnFalse()
    {
        var foreign = new ChatResponseUpdate(ChatRole.Assistant, "hi");

        Assert.False(ChatResponseRecovery.TryRecover(foreign, out var chunk));
        Assert.Null(chunk);
    }

    [Fact]
    public void Recover_WhenUpdateIsForeign_ShouldNameWhatItSaw()
    {
        var foreign = new ChatResponseUpdate(ChatRole.Assistant, "hi")
        {
            RawRepresentation = "raw-provider-object",
        };

        var error = Assert.Throws<DshChatClientException>(() => ChatResponseRecovery.Recover(foreign));

        Assert.Equal(DshChatClientErrorCodes.NotADshUpdate, error.Code);
        // 反推是有损的，所以这里必须拒绝而不是"尽力而为"——错误消息点名看到了什么，
        // 因为最可能的误用是把别的 IChatClient 的流喂进来。
        Assert.Contains("System.String", error.Message, StringComparison.Ordinal);
        Assert.Contains("<none>", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MapFinishReason_WhenReasonIsPluginDefined_ShouldReturnNull()
    {
        Assert.Null(ChatResponseProjection.MapFinishReason(new CustomFinish()));
    }

    private sealed record CustomChunk : StreamChunk
    {
        public override string Type => "plugin-custom";
    }

    private sealed record CustomFinish : FinishReason
    {
        public override string Kind => "plugin-kind";
    }
}
