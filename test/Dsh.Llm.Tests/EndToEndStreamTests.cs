namespace Dsh.Llm.Tests;

using Dsh.Ai;

/// <summary>判据 ①：零凭据跑通一次完整模型流，并把流装配成一条消息。</summary>
/// <remarks>
/// <para>
/// 这条测试是 B1 的<b>第一条真判据</b>（见 <c>03-acceptance.md</c> 的 B1 行）。
/// 它不碰任何 provider、不读任何环境变量、不发任何网络请求：
/// 适配器是测试替身，凭据根本不存在，而整条路径——注册 → 准备 → waterfall →
/// 投影 → dispatch → 失败边界 → 装配 → 消息——全部走真实实现。
/// </para>
/// <para>
/// <b>判据 ⑤（<c>IChatClient</c> 不丢 <c>Partial</c> 快照）在这一层能证的部分也在这里：</b>
/// 上游的 <c>Partial</c> 是 <c>agent-loop</c> 那一层的概念，本层的 <c>StreamChunk</c> 不含它；
/// 本层要保证的是"跨过运行时之后，chunk 序列仍然足以重建同样的块"。
/// 于是做法是：同一批 chunk 分别经运行时和直接喂装配器，两次结果必须一致。
/// </para>
/// </remarks>
public sealed class EndToEndStreamTests
{
    private static ScriptedAdapter Streaming(string provider = "deepseek", string model = "deepseek-chat")
    {
        return new ScriptedAdapter
        {
            ModelHook = (p, m) => new LlmResolvedModelInfo
            {
                Provider = p,
                Id = m,
                Name = m,
                Context = new LlmModelContext(64_000),
                DefaultMaxTokens = 8_192,
                InputModalities = [ModelModality.Text],
                ToolUpdate = ToolUpdate.InHistory,
                Reasoning = new LlmModelReasoningInfo(
                    [new LlmReasoningEffortInfo(new ReasoningEffortId("high"), "High")]),
            },
            StreamHook = _ => StreamSources.Yield(Script()),
        };
    }

    [Fact]
    public async Task FullStream_ShouldAssembleACompleteMessageWithoutAnyCredential()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["deepseek"], Streaming());

        var prepared = await fixture.Runtime.PrepareCallAsync(new LlmCallConfig
        {
            Provider = "deepseek",
            Model = "deepseek-chat",
        });

        Assert.Equal(8_192, prepared.Config.MaxTokens);
        Assert.Equal(64_000, prepared.Context!.ContextWindow);

        var request = new GenerateOptions
        {
            Provider = "deepseek",
            Model = "deepseek-chat",
            Messages = [new RequestUserInput([new TextBlock("read notes.md")])],
            MaxTokens = prepared.Config.MaxTokens,
            ReasoningEffort = prepared.Config.ReasoningEffort,
        };

        var assembler = new BlockAssembler();
        await foreach (var chunk in prepared.Stream(request))
        {
            assembler.Push(chunk);
        }

        var blocks = assembler.Blocks();
        Assert.Equal(
            new[] { ContentBlockTypes.Reasoning, ContentBlockTypes.Text, ContentBlockTypes.ToolCall },
            blocks.Select(block => block.Type).ToArray());

        Assert.Equal("Reading the file.", Assert.IsType<TextBlock>(blocks[1]).Text);
        var toolCall = Assert.IsType<ToolCallBlock>(blocks[2]);
        Assert.Equal("read_file", toolCall.Name);
        Assert.Equal("{\"path\":\"notes.md\"}", toolCall.Arguments);

        Assert.IsType<ToolCallsFinish>(assembler.Finish);
        Assert.Equal(168, assembler.Usage!.TotalTokens);

        var message = assembler.Message("deepseek", "deepseek-chat", assembler.ReplayState);
        Assert.Equal(MessageRoles.Assistant, message.Role);
        Assert.Equal("deepseek", message.Source.Provider);
        Assert.IsType<ReplayEnvelope>(message.Source.ReplayState);
    }

    [Fact]
    public async Task FullStream_ShouldReconstructTheSameBlocksAsTheRawChunks()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["deepseek"], Streaming());

        var raw = new BlockAssembler();
        foreach (var chunk in Script())
        {
            raw.Push(chunk);
        }

        var throughRuntime = new BlockAssembler();
        await foreach (var chunk in fixture.Runtime.StreamAsync(LlmFixture.Request("deepseek", "deepseek-chat")))
        {
            throughRuntime.Push(chunk);
        }

        // 跨过运行时之后，chunk 序列仍然足以重建同样的块 —— 运行时既不丢也不改块的内容。
        Assert.Equal(
            raw.Blocks().Select(Describe).ToArray(),
            throughRuntime.Blocks().Select(Describe).ToArray());

        Assert.Equal(raw.Usage!.InputTokens, throughRuntime.Usage!.InputTokens);
        Assert.Equal(raw.Finish.Kind, throughRuntime.Finish.Kind);

        static string Describe(ContentBlock block) => block switch
        {
            TextBlock text => $"text:{text.Text}",
            ReasoningBlock reasoning => $"reasoning:{reasoning.Text}",
            ToolCallBlock call => $"call:{call.Id.Value}:{call.Name}:{call.Arguments}",
            _ => $"other:{block.Type}",
        };
    }

    [Fact]
    public async Task FullStream_WhenTheProviderFails_ShouldStillAssembleWhatArrived()
    {
        using var fixture = new LlmFixture();
        fixture.Runtime.RegisterAdapter(["deepseek"], new ScriptedAdapter
        {
            StreamHook = _ => StreamSources.ThrowAfter(
                new TextDeltaChunk(0, "half an answer"),
                new LlmError("provider said no", "SERVER", new LlmFailure("provider said no", "SERVER", 503))),
        });

        var assembler = new BlockAssembler();
        await foreach (var chunk in fixture.Runtime.StreamAsync(LlmFixture.Request("deepseek", "deepseek-chat")))
        {
            assembler.Push(chunk);
        }

        // 已到达的文本保留下来，终态是 error 而不是 stop —— 循环据此判失败并（按策略）重试。
        Assert.Equal("half an answer", Assert.IsType<TextBlock>(Assert.Single(assembler.Blocks())).Text);
        var reason = Assert.IsType<ErrorFinish>(assembler.Finish);
        Assert.Equal(503, reason.Failure.Status);
    }

    private static StreamChunk[] Script() =>
    [
        new BlockStartChunk(0, ContentBlockTypes.Reasoning),
        new ReasoningDeltaChunk(0, "let me think"),
        new BlockEndChunk(0, new ReasoningBlock("let me think")),
        new BlockStartChunk(1, ContentBlockTypes.Text),
        new TextDeltaChunk(1, "Reading "),
        new TextDeltaChunk(1, "the file."),
        new BlockEndChunk(1, new TextBlock("Reading the file.")),
        new BlockStartChunk(2, ContentBlockTypes.ToolCall),
        new ToolCallDeltaChunk(2, new ToolCallId("call_1"), "read_file", "{\"path\":"),
        new ToolCallDeltaChunk(2, new ToolCallId("call_1"), null, "\"notes.md\"}"),
        new BlockEndChunk(2, new ToolCallBlock(new ToolCallId("call_1"), "read_file", "{\"path\":\"notes.md\"}")),
        new UsageChunk(new TokenUsage(120, 48, 168, CacheReadTokens: 64)),
        new FinishChunk(new ToolCallsFinish(), new ReplayEnvelope("resp-1")),
    ];
}
