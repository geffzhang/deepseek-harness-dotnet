namespace Dsh.Ai.Tests;

using Dsh.Ai;

/// <summary><see cref="AssistantStreamAccumulator"/> 与 <see cref="AssistantStreams"/> 的行为测试。</summary>
/// <remarks>
/// 压缩记录的写侧与读侧是**一对互逆运算**，而它们唯一的裁判是"展开后是否与原流一致"。
/// 所以这里的主力是往返断言，其余断的是"什么时候必须开新段"——那条判据写错，
/// 压缩率会异常而内容仍然正确，属于最难发现的一类。
/// </remarks>
public sealed class AssistantStreamTests
{
    [Fact]
    public void Snapshot_WhenConsecutiveTextDeltas_ShouldPackIntoASingleRun()
    {
        var accumulator = new AssistantStreamAccumulator();
        accumulator.Push(new TimedStreamChunk(100, new TextDeltaChunk(0, "ab")));
        accumulator.Push(new TimedStreamChunk(140, new TextDeltaChunk(0, "cd")));

        var record = Assert.IsType<TextChunksRecord>(Assert.Single(accumulator.Snapshot()));

        Assert.Equal(100, record.Time0);
        Assert.Equal(0, record.Index);
        Assert.Equal(["ab", "cd"], record.Texts);
        // 间隔只为第二个及以后的成员记录。
        Assert.Equal([40], record.Dt);
    }

    [Fact]
    public void Snapshot_WhenIndexChanges_ShouldStartANewRun()
    {
        var accumulator = new AssistantStreamAccumulator();
        accumulator.Push(new TimedStreamChunk(100, new TextDeltaChunk(0, "a")));
        accumulator.Push(new TimedStreamChunk(110, new TextDeltaChunk(1, "b")));

        Assert.Equal(2, accumulator.Snapshot().Count);
    }

    [Fact]
    public void Snapshot_WhenTypesAlternate_ShouldProduceOneRunPerContiguousStretch()
    {
        var accumulator = new AssistantStreamAccumulator();
        accumulator.Push(new TimedStreamChunk(100, new TextDeltaChunk(0, "a")));
        accumulator.Push(new TimedStreamChunk(110, new ReasoningDeltaChunk(0, "b")));
        accumulator.Push(new TimedStreamChunk(120, new TextDeltaChunk(0, "c")));

        // 只有"与紧邻的上一条同类型同下标"才并入；不是按下标分组。
        var records = accumulator.Snapshot();
        Assert.Equal(3, records.Count);
        Assert.IsType<TextChunksRecord>(records[0]);
        Assert.IsType<ReasoningChunksRecord>(records[1]);
        Assert.IsType<TextChunksRecord>(records[2]);
    }

    [Fact]
    public void Snapshot_WhenToolCallHasEmptyId_ShouldBecomeARawChunk()
    {
        var accumulator = new AssistantStreamAccumulator();
        accumulator.Push(new TimedStreamChunk(100, new ToolCallDeltaChunk(0, default, "t", "{}")));

        // 压缩记录把 id 提升成段级字段；一条空 id 的 delta 一旦并进任何一段，整段的 id 就错了。
        var raw = Assert.IsType<RawChunkRecord>(Assert.Single(accumulator.Snapshot()));
        Assert.IsType<ToolCallDeltaChunk>(raw.Chunk);
    }

    [Fact]
    public void Snapshot_WhenToolCallHasEmptyName_ShouldBecomeARawChunk()
    {
        var accumulator = new AssistantStreamAccumulator();
        accumulator.Push(new TimedStreamChunk(100, new ToolCallDeltaChunk(0, new ToolCallId("c"), "", "{}")));

        Assert.IsType<RawChunkRecord>(Assert.Single(accumulator.Snapshot()));
    }

    [Fact]
    public void Snapshot_WhenToolCallIdChanges_ShouldStartANewRun()
    {
        var accumulator = new AssistantStreamAccumulator();
        accumulator.Push(new TimedStreamChunk(100, new ToolCallDeltaChunk(0, new ToolCallId("a"), "t", "{")));
        accumulator.Push(new TimedStreamChunk(110, new ToolCallDeltaChunk(0, new ToolCallId("b"), "t", "}")));

        Assert.Equal(2, accumulator.Snapshot().Count);
    }

    [Fact]
    public void Snapshot_WhenNamePresenceDiffers_ShouldStartANewRun()
    {
        var accumulator = new AssistantStreamAccumulator();
        accumulator.Push(new TimedStreamChunk(100, new ToolCallDeltaChunk(0, new ToolCallId("a"), "t", "{")));
        accumulator.Push(new TimedStreamChunk(110, new ToolCallDeltaChunk(0, new ToolCallId("a"), null, "}")));

        // name 的"有无"本身是语义：并进一段后段名取决于谁先来，那是巧合不是规则。
        var records = accumulator.Snapshot();
        Assert.Equal(2, records.Count);
        Assert.Equal("t", Assert.IsType<ToolCallChunksRecord>(records[0]).Name);
        Assert.Null(Assert.IsType<ToolCallChunksRecord>(records[1]).Name);
    }

    [Fact]
    public void Snapshot_WhenTimesGoBackwards_ShouldStillMerge()
    {
        var accumulator = new AssistantStreamAccumulator();
        accumulator.Push(new TimedStreamChunk(200, new TextDeltaChunk(0, "a")));
        accumulator.Push(new TimedStreamChunk(150, new TextDeltaChunk(0, "b")));

        // 上游的 safeGap 也会接受负间隔（`previous + gap === next` 成立），所以合并。
        // 本仓时间就是 long，间隔天然是整数，这条判据不会拒绝任何可表示输入。
        var record = Assert.IsType<TextChunksRecord>(Assert.Single(accumulator.Snapshot()));
        Assert.Equal([-50], record.Dt);
    }

    [Fact]
    public void Push_WhenIndexIsNegative_ShouldThrow()
    {
        var accumulator = new AssistantStreamAccumulator();

        var error = Assert.Throws<ArgumentOutOfRangeException>(
            () => accumulator.Push(new TimedStreamChunk(0, new TextDeltaChunk(-1, "x"))));
        Assert.Contains("non-negative safe integer", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Snapshot_ShouldBeIndependentOfLaterPushes()
    {
        var accumulator = new AssistantStreamAccumulator();
        accumulator.Push(new TimedStreamChunk(100, new TextDeltaChunk(0, "a")));
        var first = accumulator.Snapshot();

        accumulator.Push(new TimedStreamChunk(110, new TextDeltaChunk(0, "b")));

        Assert.Equal(["a"], Assert.IsType<TextChunksRecord>(Assert.Single(first)).Texts);
    }

    [Fact]
    public void Expand_ShouldReconstructEveryOriginalDeltaAndTimestamp()
    {
        TimedStreamChunk[] original =
        [
            new(100, new BlockStartChunk(0, ContentBlockTypes.Text)),
            new(110, new TextDeltaChunk(0, "he")),
            new(125, new TextDeltaChunk(0, "llo")),
            new(130, new BlockEndChunk(0, new TextBlock("hello"))),
            new(140, new ToolCallDeltaChunk(1, new ToolCallId("call-a"), "read_file", "{\"a\"")),
            new(155, new ToolCallDeltaChunk(1, new ToolCallId("call-a"), "read_file", ":1}")),
            new(160, new UsageChunk(new TokenUsage(3, 4))),
            new(170, new FinishChunk(StopFinish.Instance)),
        ];

        var accumulator = new AssistantStreamAccumulator();
        foreach (var chunk in original)
        {
            accumulator.Push(chunk);
        }

        var expanded = AssistantStreams.Expand(accumulator.Snapshot());

        // 往返是这一对函数的唯一裁判：压缩丢一个时间戳，重放出来的 token 计数、截断判定
        // 与工具参数解析都会跟着偏。
        Assert.Equal(original, expanded);
    }

    [Fact]
    public void Expand_WhenDtLengthDoesNotMatchMembers_ShouldThrow()
    {
        AssistantStreamRecord[] stream =
        [
            new TextChunksRecord(100, 0, [10, 20], ["a", "b"]),
        ];

        var error = Assert.Throws<ArgumentException>(() => AssistantStreams.Expand(stream));
        Assert.Contains("dt length must be one less than its members", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Expand_WhenPackedRunHasNoMembers_ShouldThrow()
    {
        AssistantStreamRecord[] stream = [new TextChunksRecord(100, 0, [], [])];

        var error = Assert.Throws<ArgumentException>(() => AssistantStreams.Expand(stream));
        Assert.Contains("members must be non-empty", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Expand_WhenToolCallRunHasEmptyId_ShouldThrow()
    {
        AssistantStreamRecord[] stream =
        [
            new ToolCallChunksRecord(100, 0, [], default, "t", ["{}"]),
        ];

        var error = Assert.Throws<ArgumentException>(() => AssistantStreams.Expand(stream));
        Assert.Contains("id must be a non-empty string", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Expand_WhenToolCallRunHasEmptyName_ShouldThrow()
    {
        AssistantStreamRecord[] stream =
        [
            new ToolCallChunksRecord(100, 0, [], new ToolCallId("c"), "", ["{}"]),
        ];

        var error = Assert.Throws<ArgumentException>(() => AssistantStreams.Expand(stream));
        Assert.Contains("name must be a non-empty string", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Assemble_ShouldProduceTheSameBlocksAsPerMemberDeltas()
    {
        var perMember = new BlockAssembler();
        perMember.Push(new TextDeltaChunk(0, "he"));
        perMember.Push(new TextDeltaChunk(0, "llo"));
        perMember.Push(new ToolCallDeltaChunk(1, new ToolCallId("c"), "t", "{\"a\""));
        perMember.Push(new ToolCallDeltaChunk(1, new ToolCallId("c"), null, ":1}"));

        var accumulator = new AssistantStreamAccumulator();
        accumulator.Push(new TimedStreamChunk(1, new TextDeltaChunk(0, "he")));
        accumulator.Push(new TimedStreamChunk(2, new TextDeltaChunk(0, "llo")));
        accumulator.Push(new TimedStreamChunk(3, new ToolCallDeltaChunk(1, new ToolCallId("c"), "t", "{\"a\"")));
        accumulator.Push(new TimedStreamChunk(4, new ToolCallDeltaChunk(1, new ToolCallId("c"), null, ":1}")));
        var fromRuns = AssistantStreams.Assemble(accumulator.Snapshot());

        // 装配对文本只做字符串拼接，所以"拼一次"与"拼 n 次"结果相同——重放不必逐 delta 走。
        Assert.Equal(perMember.Blocks(), fromRuns.Blocks());
    }

    [Fact]
    public void Assemble_WhenCalledWithoutAssembler_ShouldReturnAFreshOne()
    {
        var assembler = AssistantStreams.Assemble([new RawChunkRecord(0, new TextDeltaChunk(0, "x"))]);

        Assert.Equal("x", Assert.IsType<TextBlock>(Assert.Single(assembler.Blocks())).Text);
    }

    [Fact]
    public void IsTokenDelta_WhenTextIsEmpty_ShouldBeFalse()
    {
        Assert.False(AssistantStreams.IsTokenDelta(new TextDeltaChunk(0, string.Empty)));
        Assert.True(AssistantStreams.IsTokenDelta(new TextDeltaChunk(0, "x")));
    }

    [Fact]
    public void IsTokenDelta_WhenToolCallCarriesOnlyAName_ShouldBeTrue()
    {
        // 名字出现本身就是"模型开始输出"的信号，哪怕参数增量还是空的。
        Assert.True(AssistantStreams.IsTokenDelta(
            new ToolCallDeltaChunk(0, new ToolCallId("c"), "t", string.Empty)));
        Assert.False(AssistantStreams.IsTokenDelta(
            new ToolCallDeltaChunk(0, new ToolCallId("c"), null, string.Empty)));
    }

    [Fact]
    public void IsTokenDelta_WhenChunkIsBlockOrUsageOrFinish_ShouldBeFalse()
    {
        Assert.False(AssistantStreams.IsTokenDelta(new BlockStartChunk(0, ContentBlockTypes.Text)));
        Assert.False(AssistantStreams.IsTokenDelta(new UsageChunk(new TokenUsage(1, 2))));
        Assert.False(AssistantStreams.IsTokenDelta(new FinishChunk(StopFinish.Instance)));
    }

    [Fact]
    public void IsVisibleChunk_WhenToolCallBlockStarts_ShouldBeFalse()
    {
        // 工具调用是协议而不是内容：用户不该在转写里看到一串 JSON。
        Assert.False(AssistantStreams.IsVisibleChunk(new BlockStartChunk(0, ContentBlockTypes.ToolCall)));
        Assert.True(AssistantStreams.IsVisibleChunk(new BlockStartChunk(0, ContentBlockTypes.Image)));
    }

    [Fact]
    public void IsVisibleChunk_WhenTextBlockEndsWithWhitespace_ShouldBeFalse()
    {
        Assert.False(AssistantStreams.IsVisibleChunk(new BlockEndChunk(0, new TextBlock("  \n"))));
        Assert.True(AssistantStreams.IsVisibleChunk(new BlockEndChunk(0, new TextBlock("x"))));
    }

    [Fact]
    public void ChunkHasVisibleText_WhenReasoningBlockEnds_ShouldBeFalse()
    {
        Assert.False(AssistantStreams.ChunkHasVisibleText(new BlockEndChunk(0, new ReasoningBlock("x"))));
        Assert.True(AssistantStreams.ChunkHasVisibleText(new BlockEndChunk(0, new TextBlock("x"))));
    }

    [Fact]
    public void RunFirstTokenTime_WhenToolCallRunHasAName_ShouldBeTime0()
    {
        var run = new ToolCallChunksRecord(500, 0, [10], new ToolCallId("c"), "t", [string.Empty, "{}"]);

        Assert.Equal(500, AssistantStreams.RunFirstTokenTime(run));
    }

    [Fact]
    public void RunFirstTokenTime_ShouldSkipEmptyFragments()
    {
        var run = new TextChunksRecord(500, 0, [10, 20], [string.Empty, string.Empty, "x"]);

        Assert.Equal(530, AssistantStreams.RunFirstTokenTime(run));
    }

    [Fact]
    public void RunFirstVisibleTime_WhenToolCallRun_ShouldBeNull()
    {
        var run = new ToolCallChunksRecord(500, 0, [], new ToolCallId("c"), "t", ["{}"]);

        Assert.Null(AssistantStreams.RunFirstVisibleTime(run));
    }

    [Fact]
    public void RunFirstVisibleTime_ShouldSkipWhitespaceFragments()
    {
        var run = new ReasoningChunksRecord(500, 0, [10, 20], ["   ", "\ufeff", "x"]);

        // \ufeff 在 JS 空白集合里，所以跳过它。
        Assert.Equal(530, AssistantStreams.RunFirstVisibleTime(run));
    }

    [Fact]
    public void FirstTokenTime_WhenStreamHasNoToken_ShouldBeNull()
    {
        AssistantStreamRecord[] stream =
        [
            new RawChunkRecord(10, new BlockStartChunk(0, ContentBlockTypes.Text)),
            new RawChunkRecord(20, new FinishChunk(StopFinish.Instance)),
        ];

        Assert.Null(AssistantStreams.FirstTokenTime(stream));
    }

    [Fact]
    public void FirstTokenTime_ShouldStopAtTheFirstQualifyingMember()
    {
        AssistantStreamRecord[] stream =
        [
            new TextChunksRecord(100, 0, [10], [string.Empty, "x"]),
            new RawChunkRecord(999, new TextDeltaChunk(1, "y")),
        ];

        Assert.Equal(110, AssistantStreams.FirstTokenTime(stream));
    }

    [Fact]
    public void HasVisibleContent_WhenOnlyToolCallsStreamed_ShouldBeFalse()
    {
        AssistantStreamRecord[] stream =
        [
            new ToolCallChunksRecord(100, 0, [], new ToolCallId("c"), "t", ["{}"]),
        ];

        Assert.False(AssistantStreams.HasVisibleContent(stream));
    }

    [Fact]
    public void HasVisibleContent_WhenImageBlockStarts_ShouldBeTrue()
    {
        AssistantStreamRecord[] stream =
        [
            new RawChunkRecord(100, new BlockStartChunk(0, ContentBlockTypes.Image)),
        ];

        Assert.True(AssistantStreams.HasVisibleContent(stream));
    }

    [Fact]
    public void HasVisibleText_WhenOnlyReasoningStreamed_ShouldBeFalse()
    {
        AssistantStreamRecord[] stream =
        [
            new ReasoningChunksRecord(100, 0, [], ["thinking"]),
        ];

        Assert.False(AssistantStreams.HasVisibleText(stream));
    }

    [Fact]
    public void HasVisibleText_WhenTextRunHasOnlyWhitespace_ShouldBeFalse()
    {
        AssistantStreamRecord[] stream = [new TextChunksRecord(100, 0, [10], ["  ", "\n"])];

        Assert.False(AssistantStreams.HasVisibleText(stream));
    }

    [Fact]
    public void HasVisibleText_WhenRawTextDeltaHasContent_ShouldBeTrue()
    {
        AssistantStreamRecord[] stream = [new RawChunkRecord(100, new TextDeltaChunk(0, "x"))];

        Assert.True(AssistantStreams.HasVisibleText(stream));
    }

    [Fact]
    public void LastChunk_WhenDeltaTypeIsRequested_ShouldBeNull()
    {
        var accumulator = new AssistantStreamAccumulator();
        accumulator.Push(new TimedStreamChunk(1, new TextDeltaChunk(0, "x")));
        var snapshot = accumulator.Snapshot();

        // delta 躺在压缩段里，不在原始记录里。C# 表达不了"排除三个 delta 类型"的约束，
        // 所以传 delta 类型不算错，但必然得到空结果。
        Assert.Null(AssistantStreams.LastChunk<TextDeltaChunk>(snapshot));
    }

    [Fact]
    public void LastChunk_WhenSeveralFinishChunksExist_ShouldReturnTheLastOne()
    {
        AssistantStreamRecord[] stream =
        [
            new RawChunkRecord(1, new FinishChunk(new ErrorFinish(new LlmFailure("a", "X")))),
            new RawChunkRecord(2, new FinishChunk(StopFinish.Instance)),
        ];

        Assert.IsType<StopFinish>(AssistantStreams.LastChunk<FinishChunk>(stream)!.Reason);
    }

    [Fact]
    public void JoinText_ShouldConcatenateOnlyTextDeltas()
    {
        var accumulator = new AssistantStreamAccumulator();
        accumulator.Push(new TimedStreamChunk(1, new ReasoningDeltaChunk(0, "hmm")));
        accumulator.Push(new TimedStreamChunk(2, new TextDeltaChunk(1, "he")));
        accumulator.Push(new TimedStreamChunk(3, new TextDeltaChunk(1, "llo")));
        accumulator.Push(new TimedStreamChunk(4, new ToolCallDeltaChunk(2, new ToolCallId("c"), "t", "{}")));

        Assert.Equal("hello", AssistantStreams.JoinText(accumulator.Snapshot()));
    }

    [Fact]
    public void Chunks_ShouldReturnEveryRawChunkOfTheRequestedType()
    {
        AssistantStreamRecord[] stream =
        [
            new RawChunkRecord(1, new UsageChunk(new TokenUsage(1, 2))),
            new TextChunksRecord(2, 0, [], ["x"]),
            new RawChunkRecord(3, new UsageChunk(new TokenUsage(3, 4))),
        ];

        Assert.Equal(2, AssistantStreams.Chunks<UsageChunk>(stream).Count);
    }
}
