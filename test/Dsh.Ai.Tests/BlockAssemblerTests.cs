namespace Dsh.Ai.Tests;

using Dsh.Ai;

/// <summary><see cref="BlockAssembler"/> 的行为测试（上游 <c>assembler.ts</c>，208 行）。</summary>
/// <remarks>
/// 装配器是整个移植里唯一一处"把 chunk 拼成消息"的地方，所以这里的每条断言
/// 都对应一个**下游会依赖**的结论：截断回合零执行、块顺序、兜底 id、中断收尾。
/// </remarks>
public sealed class BlockAssemblerTests
{
    [Fact]
    public void Blocks_WhenOnlyDeltasAreSent_ShouldAssembleFromAccumulatedText()
    {
        var assembler = new BlockAssembler();

        // 不发 block-start 也不发 block-end：三个已知适配器里有一个就是这样。
        assembler.Push(new TextDeltaChunk(0, "he"));
        assembler.Push(new TextDeltaChunk(0, "llo"));

        var blocks = assembler.Blocks();

        var text = Assert.IsType<TextBlock>(Assert.Single(blocks));
        Assert.Equal("hello", text.Text);
    }

    [Fact]
    public void Blocks_WhenMaxTokensTruncates_ShouldDropEveryToolCall()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new TextDeltaChunk(0, "thinking out loud"));
        assembler.Push(new ToolCallDeltaChunk(1, new ToolCallId("call-a"), "read_file", "{\"pa"));
        assembler.Push(new FinishChunk(MaxTokensFinish.Instance));

        var blocks = assembler.Blocks();

        // 截断意味着最后那个工具调用的参数可能只写了一半；执行它等于拿不合法 JSON 猜意图。
        Assert.Single(blocks);
        Assert.IsType<TextBlock>(blocks[0]);
    }

    [Fact]
    public void Blocks_WhenStopWithToolCalls_ShouldKeepThem()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new ToolCallDeltaChunk(0, new ToolCallId("call-a"), "read_file", "{}"));
        assembler.Push(new FinishChunk(ToolCallsFinish.Instance));

        var block = Assert.IsType<ToolCallBlock>(Assert.Single(assembler.Blocks()));
        Assert.Equal("read_file", block.Name);
        Assert.Equal("{}", block.Arguments);
    }

    [Fact]
    public void Blocks_WhenNoFinishChunkArrives_ShouldTreatAsStopNotError()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new ToolCallDeltaChunk(0, new ToolCallId("call-a"), "read_file", "{}"));

        Assert.IsType<StopFinish>(assembler.Finish);

        // 缺省成 error 会让一条其实成功的流被循环判失败并重试。
        Assert.IsType<ToolCallBlock>(Assert.Single(assembler.Blocks()));
    }

    [Fact]
    public void Blocks_WhenToolCallBlockNeverGotADelta_ShouldSynthesizeCallPlusIndex()
    {
        var assembler = new BlockAssembler();

        // 兜底 id 的唯一可达路径：适配器声明了一个 tool-call 块却一条 delta 都没发。
        // 这不是假想——"先发 block-start、再按需发 delta"的适配器在流被截断时就是这个形状。
        assembler.Push(new BlockStartChunk(2, ContentBlockTypes.ToolCall));

        var block = Assert.IsType<ToolCallBlock>(Assert.Single(assembler.Blocks()));
        Assert.Equal("call-2", block.Id.Value);
        Assert.Equal(string.Empty, block.Name);
        Assert.Equal(string.Empty, block.Arguments);
    }

    [Fact]
    public void Blocks_WhenToolCallDeltaCarriesAnEmptyId_ShouldKeepTheEmptyIdNotTheFallback()
    {
        var assembler = new BlockAssembler();

        // 空串不是"缺失"：上游写的是 `partial.toolCallId ?? fallback`，空串不会触发兜底。
        // 这条照抄很要紧——把它"顺手修正"成"空就用 index"，会让一个本应被判为坏流的输入
        // 变得看起来正常，而结果挂错的调用永远查不出来。
        assembler.Push(new ToolCallDeltaChunk(0, new ToolCallId(string.Empty), "read_file", "{}"));

        Assert.Equal(string.Empty, Assert.IsType<ToolCallBlock>(assembler.Blocks()[0]).Id.Value);
    }

    [Fact]
    public void Blocks_WhenToolCallHasNoName_ShouldUseEmptyName()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new ToolCallDeltaChunk(0, new ToolCallId("call-a"), null, "{}"));

        Assert.Equal(string.Empty, Assert.IsType<ToolCallBlock>(assembler.Blocks()[0]).Name);
    }

    [Fact]
    public void Push_WhenLaterDeltaOmitsName_ShouldKeepTheFirstName()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new ToolCallDeltaChunk(0, new ToolCallId("call-a"), "read_file", "{\"a\""));
        assembler.Push(new ToolCallDeltaChunk(0, new ToolCallId("call-a"), null, ":1}"));

        var block = Assert.IsType<ToolCallBlock>(assembler.Blocks()[0]);
        Assert.Equal("read_file", block.Name);
        Assert.Equal("{\"a\":1}", block.Arguments);
    }

    [Fact]
    public void Push_WhenDeltaArrivesAfterBlockEnd_ShouldIgnoreIt()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new BlockStartChunk(0, ContentBlockTypes.Text));
        assembler.Push(new BlockEndChunk(0, new TextBlock("closed")));
        assembler.Push(new TextDeltaChunk(0, "-straggler"));

        // 已经由 block-end 关闭的块，其后的 delta 一律忽略（防行为不端的适配器改坏已完成的块）。
        Assert.Equal("closed", Assert.IsType<TextBlock>(assembler.Blocks()[0]).Text);
    }

    [Fact]
    public void Push_WhenBlockEndArrivesTwice_ShouldKeepTheFirstBlock()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new BlockEndChunk(0, new TextBlock("first")));
        assembler.Push(new BlockEndChunk(0, new TextBlock("second")));

        // 先关者胜：流式输出与最终装配块必须一致，否则用户看到的与写进日志的不同。
        Assert.Equal("first", Assert.IsType<TextBlock>(assembler.Blocks()[0]).Text);
    }

    [Fact]
    public void Push_WhenBlockStartDeclaresOneTypeAndBlockEndAnother_ShouldTrustBlockEnd()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new BlockStartChunk(0, ContentBlockTypes.Text));
        assembler.Push(new BlockEndChunk(0, new ReasoningBlock("hmm")));

        // block-end 携带的块是权威：它已经是装配好的结果，不再从 blockType 重新装配。
        Assert.Equal("hmm", Assert.IsType<ReasoningBlock>(assembler.Blocks()[0]).Text);
    }

    [Fact]
    public void Blocks_ShouldFollowFirstSeenIndexOrderNotAscendingIndex()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new TextDeltaChunk(1, "second-seen"));
        assembler.Push(new TextDeltaChunk(0, "first-seen"));

        var blocks = assembler.Blocks();

        Assert.Equal(2, blocks.Count);
        Assert.Equal("second-seen", Assert.IsType<TextBlock>(blocks[0]).Text);
        Assert.Equal("first-seen", Assert.IsType<TextBlock>(blocks[1]).Text);
    }

    [Fact]
    public void Blocks_WhenUnknownBlockTypeNeverClosed_ShouldThrow()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new BlockStartChunk(0, "video"));

        var error = Assert.Throws<InvalidOperationException>(() => assembler.Blocks());

        Assert.Contains("cannot assemble incomplete block of type \"video\"", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void InterruptedBlocks_ShouldOmitToolCalls()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new TextDeltaChunk(0, "partial answer"));
        assembler.Push(new ToolCallDeltaChunk(1, new ToolCallId("call-a"), "read_file", "{}"));

        var blocks = assembler.InterruptedBlocks();

        // 中断发生在派发之前；留下一个工具调用块就必须编造一条结果来回应它。
        Assert.Single(blocks);
        Assert.IsType<TextBlock>(blocks[0]);
    }

    [Fact]
    public void InterruptedBlocks_ShouldOmitWhitespaceOnlyText()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new TextDeltaChunk(0, "   \n\t "));
        assembler.Push(new TextDeltaChunk(1, " real"));

        var blocks = assembler.InterruptedBlocks();

        Assert.Single(blocks);
        Assert.Equal(" real", Assert.IsType<TextBlock>(blocks[0]).Text);
    }

    [Fact]
    public void InterruptedBlocks_WhenTextIsOnlyBom_ShouldOmitIt()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new TextDeltaChunk(0, "\ufeff"));

        // U+FEFF 在 JS 的 \s 里，在 .NET 的 char.IsWhiteSpace 里不是。
        // 这一条守的是"空白集合必须用 JS 那一套"，不是 BOM 冷知识。
        Assert.Empty(assembler.InterruptedBlocks());
    }

    [Fact]
    public void InterruptedBlocks_WhenTextIsOnlyFileSeparator_ShouldKeepIt()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new TextDeltaChunk(0, "\u001c"));

        // U+001C 在 .NET 的 char.IsWhiteSpace 里是空白，在 JS 的 \s 里**不是**。
        // 若照 .NET 语义实现，这段内容会被当成空而丢掉。
        Assert.Single(assembler.InterruptedBlocks());
    }

    [Fact]
    public void InterruptedBlocks_WhenNothingStreamed_ShouldBeEmpty()
    {
        Assert.Empty(new BlockAssembler().InterruptedBlocks());
    }

    [Fact]
    public void Usage_WhenNoUsageChunkArrives_ShouldBeNull()
    {
        Assert.Null(new BlockAssembler().Usage);
    }

    [Fact]
    public void Usage_WhenUsageChunkArrives_ShouldBeExposed()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new UsageChunk(new TokenUsage(10, 20)));

        Assert.Equal(10, assembler.Usage!.InputTokens);
        Assert.Equal(20, assembler.Usage.OutputTokens);
    }

    [Fact]
    public void Message_ShouldTagAssistantRoleAndModelSource()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new TextDeltaChunk(0, "hi"));

        var message = assembler.Message("deepseek", "deepseek-chat");

        Assert.Equal(MessageRoles.Assistant, message.Role);
        Assert.Equal("deepseek", message.Source.Provider);
        Assert.Equal("deepseek-chat", message.Source.Model);
        Assert.Equal("model", message.Source.Kind);
    }

    [Fact]
    public void ReplayState_WhenEnvelopeHasNoBlocks_ShouldPassThroughUnchanged()
    {
        var envelope = new ReplayEnvelope(new { id = "resp-1" });
        var assembler = new BlockAssembler();
        assembler.Push(new TextDeltaChunk(0, "x"));
        assembler.Push(new ToolCallDeltaChunk(1, new ToolCallId("c"), "t", "{}"));
        assembler.Push(new FinishChunk(MaxTokensFinish.Instance, envelope));

        // 块结构与元数据无关的适配器省略 blocks 字段，信封原样穿过装配。
        Assert.Same(envelope, assembler.ReplayState);
    }

    [Fact]
    public void ReplayState_WhenTruncationDropsABlock_ShouldPruneTheEntryAtTheSamePosition()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new TextDeltaChunk(0, "x"));
        assembler.Push(new ToolCallDeltaChunk(1, new ToolCallId("c"), "t", "{}"));
        assembler.Push(new FinishChunk(
            MaxTokensFinish.Instance,
            new ReplayEnvelope("resp", ["meta-text", "meta-tool"])));

        var replay = assembler.ReplayState;

        Assert.NotNull(replay);
        Assert.Equal("resp", replay.Response);
        Assert.Equal(["meta-text"], replay.Blocks!);
    }

    [Fact]
    public void ReplayState_WhenEnvelopeEntryCountDoesNotMatchEmittedBlocks_ShouldDiscardWholeEnvelope()
    {
        var assembler = new BlockAssembler();
        assembler.Push(new TextDeltaChunk(0, "x"));
        assembler.Push(new ToolCallDeltaChunk(1, new ToolCallId("c"), "t", "{}"));
        assembler.Push(new FinishChunk(StopFinish.Instance, new ReplayEnvelope("resp", ["only-one"])));

        // 元数据是"每个已发出块一条"；数量对不上说明日志与内容已经错位，整封信封都不可信。
        Assert.Null(assembler.ReplayState);
    }

    [Fact]
    public void ReplayState_WhenStopKeepsEveryBlock_ShouldReturnEnvelopeAsIs()
    {
        var envelope = new ReplayEnvelope("resp", ["a", "b"]);
        var assembler = new BlockAssembler();
        assembler.Push(new TextDeltaChunk(0, "x"));
        assembler.Push(new TextDeltaChunk(1, "y"));
        assembler.Push(new FinishChunk(StopFinish.Instance, envelope));

        Assert.Same(envelope, assembler.ReplayState);
    }

    [Fact]
    public void Push_WhenChunkIsNull_ShouldThrow()
    {
        Assert.Throws<ArgumentNullException>(() => new BlockAssembler().Push(null!));
    }
}
