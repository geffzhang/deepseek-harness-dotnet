namespace Dsh.Session.Json.Tests;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Format;

/// <summary>助手那半边：流记录、七个 chunk、五个结束原因、重放信封、用量，以及两个事件的载荷。</summary>
/// <remarks>
/// <b>这里最关键的一条断言是"少一个键"。</b> <see cref="PackedStreamRun.Members"/> 是本仓的
/// 抽象计算属性，上游根本没有这个名字；v4 的键集判据要求完全相等，多一个键整条记录被拒。
/// 那种错在往返测试里看不出来（读回来时用的是同一个类），只有逐字比文本才抓得到。
/// </remarks>
public sealed class StreamJsonTests
{
    [Fact]
    public void TextChunksRecordHasExactlyTheUpstreamKeys()
    {
        Assert.Equal(
            "{\"type\":\"text-chunks\",\"time0\":100,\"index\":0,\"dt\":[1,2],\"texts\":[\"a\",\"b\",\"c\"]}",
            Record(Bridge.TextChunks()));
    }

    [Fact]
    public void ReasoningChunksRecordHasExactlyTheUpstreamKeys()
    {
        Assert.Equal(
            "{\"type\":\"reasoning-chunks\",\"time0\":100,\"index\":1,\"dt\":[5],\"texts\":[\"t\",\"u\"]}",
            Record(Bridge.ReasoningChunks()));
    }

    [Fact]
    public void ToolCallChunksRecordWritesNameOnlyWhenPresent()
    {
        // name 的"有无"本身是语义：上游 `name?: string`。空串是"带了名字，名字是空串"，
        // 与"没带名字"不是一件事——压缩记录据此判能不能并段。
        Assert.Equal(
            "{\"type\":\"tool-call-chunks\",\"time0\":100,\"index\":2,\"dt\":[7],"
            + "\"id\":\"call-0\",\"args\":[\"{\\\"a\\\"\",\":1}\"]}",
            Record(Bridge.ToolCallChunks(name: null)));

        Assert.Equal(
            "{\"type\":\"tool-call-chunks\",\"time0\":100,\"index\":2,\"dt\":[7],"
            + "\"id\":\"call-0\",\"name\":\"bash\",\"args\":[\"{\\\"a\\\"\",\":1}\"]}",
            Record(Bridge.ToolCallChunks()));

        Assert.Equal(
            "{\"type\":\"tool-call-chunks\",\"time0\":100,\"index\":2,\"dt\":[7],"
            + "\"id\":\"call-0\",\"name\":\"\",\"args\":[\"{\\\"a\\\"\",\":1}\"]}",
            Record(Bridge.ToolCallChunks(name: string.Empty)));
    }

    [Theory]
    [InlineData("text-chunks")]
    [InlineData("reasoning-chunks")]
    [InlineData("tool-call-chunks")]
    public void PackedRunsNeverSerializeTheComputedMembersAlias(string kind)
    {
        AssistantStreamRecord record = kind switch
        {
            "text-chunks" => Bridge.TextChunks(),
            "reasoning-chunks" => Bridge.ReasoningChunks(),
            _ => Bridge.ToolCallChunks(),
        };

        Assert.DoesNotContain("\"members\"", Record(record), StringComparison.Ordinal);
    }

    [Fact]
    public void RawChunkRecordWrapsTheChunkUnderTime()
    {
        Assert.Equal(
            "{\"type\":\"chunk\",\"time\":100,\"chunk\":"
            + "{\"type\":\"text-delta\",\"index\":0,\"text\":\"x\"}}",
            Record(Bridge.Raw(new TextDeltaChunk(0, "x"))));
    }

    [Fact]
    public void TheSevenChunkShapesMatchTheirUpstreamLiterals()
    {
        Assert.Equal(
            "{\"type\":\"block-start\",\"index\":0,\"blockType\":\"text\"}",
            Chunk(new BlockStartChunk(0, ContentBlockTypes.Text)));

        Assert.Equal(
            "{\"type\":\"reasoning-delta\",\"index\":1,\"text\":\"r\"}",
            Chunk(new ReasoningDeltaChunk(1, "r")));

        Assert.Equal(
            "{\"type\":\"block-end\",\"index\":2,\"block\":{\"type\":\"text\",\"text\":\"x\"}}",
            Chunk(new BlockEndChunk(2, new TextBlock("x"))));

        Assert.Equal(
            "{\"type\":\"usage\",\"usage\":{\"inputTokens\":5,\"outputTokens\":6}}",
            Chunk(new UsageChunk(new TokenUsage(5, 6))));

        Assert.Equal(
            "{\"type\":\"finish\",\"reason\":{\"kind\":\"stop\"}}",
            Chunk(new FinishChunk(new StopFinish())));
    }

    [Fact]
    public void ToolCallDeltaWritesNameOnlyWhenPresent()
    {
        Assert.Equal(
            "{\"type\":\"tool-call-delta\",\"index\":0,\"id\":\"c0\",\"argumentsDelta\":\"{}\"}",
            Chunk(new ToolCallDeltaChunk(0, new ToolCallId("c0"), Name: null, "{}")));

        Assert.Equal(
            "{\"type\":\"tool-call-delta\",\"index\":0,\"id\":\"c0\",\"name\":\"\",\"argumentsDelta\":\"{}\"}",
            Chunk(new ToolCallDeltaChunk(0, new ToolCallId("c0"), Name: string.Empty, "{}")));
    }

    [Fact]
    public void UsageOmitsCountsThatWereNotReported()
    {
        Assert.Equal(
            "{\"inputTokens\":5,\"outputTokens\":6}",
            SessionJsonText.Render(StreamJson.EncodeUsage(new TokenUsage(5, 6))));

        Assert.Equal(
            "{\"inputTokens\":5,\"outputTokens\":6,\"totalTokens\":11,\"cacheReadTokens\":2,"
            + "\"cacheWriteTokens\":3,\"reasoningTokens\":4}",
            SessionJsonText.Render(StreamJson.EncodeUsage(
                new TokenUsage(5, 6, TotalTokens: 11, CacheReadTokens: 2, CacheWriteTokens: 3, ReasoningTokens: 4))));
    }

    [Fact]
    public void FinishReasonPayloadFieldIsNamedFailureNotError()
    {
        // `turn/end` 的失败载荷叫 error，`finish` 的叫 failure —— 两处照各自的上游类型写，别统一。
        Assert.Equal(
            "{\"kind\":\"error\",\"failure\":{\"message\":\"boom\",\"code\":\"UNKNOWN\"}}",
            SessionJsonText.Render(StreamJson.EncodeFinishReason(
                new ErrorFinish(new LlmFailure("boom", "UNKNOWN")))));

        Assert.Equal(
            "{\"kind\":\"aborted\",\"failure\":{\"message\":\"stop\",\"code\":\"ABORTED\"}}",
            SessionJsonText.Render(StreamJson.EncodeFinishReason(
                new AbortedFinish(new LlmFailure("stop", "ABORTED")))));
    }

    [Theory]
    [InlineData("tool-calls")]
    [InlineData("max-tokens")]
    public void FinishReasonBareKindsHaveNoPayload(string expected)
    {
        FinishReason reason = expected == "tool-calls" ? new ToolCallsFinish() : new MaxTokensFinish();

        Assert.Equal(
            "{\"kind\":\"" + expected + "\"}",
            SessionJsonText.Render(StreamJson.EncodeFinishReason(reason)));
    }

    [Fact]
    public void FinishChunkCarriesTheReplayEnvelope()
    {
        Assert.Equal(
            "{\"type\":\"finish\",\"reason\":{\"kind\":\"stop\"},\"replayState\":"
            + "{\"response\":{\"native\":\"stop\"},\"blocks\":[{\"i\":0},null]}}",
            Chunk(new FinishChunk(
                new StopFinish(),
                new ReplayEnvelope(
                    new Dictionary<string, object?> { ["native"] = "stop" },
                    [new Dictionary<string, object?> { ["i"] = 0 }, null]))));
    }

    [Fact]
    public void ReplayEnvelopeOmitsBlocksWhenTheAdapterHasNoPerBlockState()
    {
        // 缺席 = "元数据与块结构无关，信封原样穿过装配"；空数组 = "有关，但一块都没发出"。
        Assert.Equal(
            "{\"type\":\"finish\",\"reason\":{\"kind\":\"stop\"},\"replayState\":{\"response\":null}}",
            Chunk(new FinishChunk(new StopFinish(), new ReplayEnvelope(null))));

        Assert.Equal(
            "{\"type\":\"finish\",\"reason\":{\"kind\":\"stop\"},\"replayState\":{\"response\":null,\"blocks\":[]}}",
            Chunk(new FinishChunk(new StopFinish(), new ReplayEnvelope(null, []))));
    }

    [Fact]
    public void AssistantMessageCarriesTurnStepMessageAndStream()
    {
        Assert.Equal(
            "{\"type\":\"assistant/message\",\"seq\":3,\"time\":4,\"data\":"
            + "{\"turn\":1,\"step\":2,"
            + "\"message\":{\"role\":\"assistant\",\"content\":[{\"type\":\"text\",\"text\":\"x\"}],"
            + "\"source\":{\"kind\":\"model\",\"provider\":\"deepseek\",\"model\":\"chat\"},\"id\":\"amid\"},"
            + "\"stream\":[{\"type\":\"text-chunks\",\"time0\":100,\"index\":0,\"dt\":[1,2],"
            + "\"texts\":[\"a\",\"b\",\"c\"]}]},"
            + "\"surfaceOp\":\"append\"}",
            Bridge.Text(Bridge.AssistantMessage([Bridge.TextChunks()])));
    }

    [Fact]
    public void AssistantMessageOmitsUsageAndInterruptedWhenAbsent()
    {
        var text = Bridge.Text(Bridge.AssistantMessage());

        Assert.DoesNotContain("\"usage\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("interrupted", text, StringComparison.Ordinal);
        Assert.Contains("\"stream\":[]", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AssistantMessageWritesUsageBeforeInterrupted()
    {
        var text = Bridge.Text(Bridge.AssistantMessage(
            usage: new TokenUsage(5, 6),
            interrupted: true));

        Assert.Contains(
            "\"usage\":{\"inputTokens\":5,\"outputTokens\":6},\"interrupted\":true}",
            text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void AssistantMessageHasSurfaceOpButNoSourceEventSeqs()
    {
        // 助手消息无法引用更早的源事件（上游用条件类型表达成 `sourceEventSeqs?: never`）。
        var text = Bridge.Text(Bridge.AssistantMessage());

        Assert.Contains("\"surfaceOp\":\"append\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("sourceEventSeqs", text, StringComparison.Ordinal);
    }

    [Fact]
    public void AssistantAttemptIsLogOnlyAndHasNoSurfaceMetadata()
    {
        // assistant/attempt 不在 SurfaceEventType 里：它不产生表面消息，只留下证据。
        Assert.Equal(
            "{\"type\":\"assistant/attempt\",\"seq\":3,\"time\":4,\"data\":"
            + "{\"turn\":1,\"step\":2,\"stream\":[{\"type\":\"chunk\",\"time\":100,\"chunk\":"
            + "{\"type\":\"text-delta\",\"index\":0,\"text\":\"x\"}}]}}",
            Bridge.Text(Bridge.AssistantAttempt([Bridge.Raw(new TextDeltaChunk(0, "x"))])));
    }

    [Fact]
    public void UnbridgedChunkShapesThrow()
    {
        Assert.Throws<NotSupportedException>(() => StreamJson.EncodeChunk(new PluginChunk()));
        Assert.Throws<NotSupportedException>(() => StreamJson.EncodeFinishReason(new PluginFinish()));
        Assert.Throws<NotSupportedException>(() => StreamJson.EncodeRecord(new PluginRecord()));
    }

    private static string Record(AssistantStreamRecord record) =>
        SessionJsonText.Render(StreamJson.EncodeRecord(record));

    private static string Chunk(StreamChunk chunk) =>
        SessionJsonText.Render(StreamJson.EncodeChunk(chunk));

    private sealed record PluginChunk : StreamChunk
    {
        public override string Type => "plugin-chunk";
    }

    private sealed record PluginFinish : FinishReason
    {
        public override string Kind => "plugin-finish";
    }

    private sealed record PluginRecord : AssistantStreamRecord;
}
