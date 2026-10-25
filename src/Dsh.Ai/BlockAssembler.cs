namespace Dsh.Ai;

/// <summary>
/// 增量把原始 <see cref="StreamChunk"/> 装配成完整 <see cref="ContentBlock"/> 与最终助手消息。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是整个移植里唯一一处"装配算法"。</b> 上游注释写明它是"单一权威装配算法"：
/// 循环一边喂它、一边把原始 chunk 记进日志以便重放；流结束后读
/// <see cref="Blocks"/> / <see cref="Message"/> / <see cref="Usage"/> / <see cref="Finish"/>，
/// 被取消截断时读 <see cref="InterruptedBlocks"/>。若哪天出现第二处把 chunk 拼成块的地方，
/// 两处一定会在某个边界上分叉（空块、重开块、截断块），而分叉不会报错。
/// </para>
/// <para>
/// <b>容忍"只有 delta、没有 block-start/block-end"的协议</b>（<see cref="Ensure"/> 会补建）。
/// 这一点不是宽容，是必需：三个已知适配器里有一个不发块边界，
/// 装配器若不补建就会把它整条流当成空的。
/// </para>
/// <para>
/// <b>已由 <c>block-end</c> 关闭的下标，其后的 delta 一律忽略。</b> 上游的理由是
/// "行为不端的适配器不许因此长内存或改坏已完成的块"——换句话说这是防攻击/防 bug，
/// 不是容错。忽略而不是抛，是因为抛会让一条本来只说错一点点的流整条失败。
/// </para>
/// </remarks>
public sealed class BlockAssembler
{
    private readonly Dictionary<int, PartialBlock> _partials = [];
    private readonly List<int> _order = [];
    private TokenUsage? _usage;
    private FinishReason? _finish;
    private ReplayEnvelope? _replayState;

    /// <summary>把一个 chunk 喂进装配状态。</summary>
    /// <param name="chunk">按流顺序的下一个原始 chunk。</param>
    /// <exception cref="ArgumentNullException"><paramref name="chunk"/> 为 <see langword="null"/>。</exception>
    public void Push(StreamChunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);

        switch (chunk)
        {
            case BlockStartChunk start:
                if (!_partials.ContainsKey(start.Index))
                {
                    _order.Add(start.Index);
                    _partials[start.Index] = new PartialBlock(start.BlockType);
                }

                return;

            case TextDeltaChunk text:
            {
                var partial = Ensure(text.Index, ContentBlockTypes.Text);
                if (partial.Block is not null)
                {
                    return;
                }

                partial.Text += text.Text;
                return;
            }

            case ReasoningDeltaChunk reasoning:
            {
                var partial = Ensure(reasoning.Index, ContentBlockTypes.Reasoning);
                if (partial.Block is not null)
                {
                    return;
                }

                partial.Text += reasoning.Text;
                return;
            }

            case ToolCallDeltaChunk toolCall:
            {
                var partial = Ensure(toolCall.Index, ContentBlockTypes.ToolCall);
                if (partial.Block is not null)
                {
                    return;
                }

                partial.ToolCallId = toolCall.Id;

                // 上游写的是 `if (chunk.name)`——JS 的真值判断，**空串不覆盖**。
                // 这条很关键：适配器常常第一条 delta 带 name、后续不带，
                // 若把"没带"当成"名字是空"就会把工具名抹掉。
                if (!string.IsNullOrEmpty(toolCall.Name))
                {
                    partial.ToolCallName = toolCall.Name;
                }

                partial.ToolCallArguments += toolCall.ArgumentsDelta;
                return;
            }

            case BlockEndChunk end:
            {
                var partial = Ensure(end.Index, end.Block.Type);

                // 先关者胜。忽略重复关闭能让"流式输出"与"最终装配块"保持一致。
                if (partial.Block is not null)
                {
                    return;
                }

                partial.Block = end.Block;
                return;
            }

            case UsageChunk usage:
                _usage = usage.Usage;
                return;

            case FinishChunk finish:
                _finish = finish.Reason;
                _replayState = finish.ReplayState;
                return;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(chunk), chunk.Type, "unknown stream chunk type");
        }
    }

    private PartialBlock Ensure(int index, string blockType)
    {
        if (_partials.TryGetValue(index, out var partial))
        {
            return partial;
        }

        partial = new PartialBlock(blockType);
        _partials[index] = partial;
        _order.Add(index);
        return partial;
    }

    private static ContentBlock Assemble(PartialBlock partial, int index)
    {
        if (partial.Block is not null)
        {
            return partial.Block;
        }

        return partial.BlockType switch
        {
            ContentBlockTypes.Text => new TextBlock(partial.Text),
            ContentBlockTypes.Reasoning => new ReasoningBlock(partial.Text),

            // 兜底 id 是**行为契约**而不是防御：适配器不发 id 时，工具结果仍必须能挂回
            // 某个调用上，否则这一轮的每个结果都会因为"找不到调用"被丢弃，
            // 而症状是"工具跑了但模型没看见结果"。
            ContentBlockTypes.ToolCall => new ToolCallBlock(
                partial.ToolCallId ?? new ToolCallId($"call-{index}"),
                partial.ToolCallName ?? string.Empty,
                partial.ToolCallArguments),

            _ => throw new InvalidOperationException(
                $"cannot assemble incomplete block of type \"{partial.BlockType}\""),
        };
    }

    private PartialBlock MustGet(int index) =>
        _partials.TryGetValue(index, out var partial)
            ? partial
            : throw new InvalidOperationException(
                $"BlockAssembler invariant violated: no partial for index {index}");

    /// <summary>
    /// 对全部已见块做**唯一一次**保留/丢弃判定，块列表与重放元数据都从这一次结果派生。
    /// </summary>
    /// <remarks>
    /// 把判定写成"先算块、再按同一套规则剪元数据"是刻意的：
    /// 上游注释写明"发出的块与重放元数据都来自这个结果，所以它们不可能不一致"。
    /// 分成两处各算一次，早晚会在"截断 + 有元数据"这个组合上错位。
    /// </remarks>
    private (IReadOnlyList<ContentBlock> Blocks, ReplayEnvelope? Replay) Assembled()
    {
        var all = new List<ContentBlock>(_order.Count);
        foreach (var index in _order)
        {
            all.Add(Assemble(MustGet(index), index));
        }

        bool[]? kept = null;
        if (Finish.Kind == FinishKinds.MaxTokens)
        {
            kept = new bool[all.Count];
            for (var position = 0; position < all.Count; position++)
            {
                kept[position] = all[position].Type != ContentBlockTypes.ToolCall;
            }
        }

        var blocks = new List<ContentBlock>(all.Count);
        for (var position = 0; position < all.Count; position++)
        {
            if (kept is null || kept[position])
            {
                blocks.Add(all[position]);
            }
        }

        var envelope = _replayState;
        if (envelope?.Blocks is null)
        {
            return (blocks, envelope);
        }

        // 条目数与"已发出的块数"不一致 → 整个信封作废。这里比的是**丢弃前**的数量：
        // 元数据是每个已发出块一条，与最终保留几张无关。
        if (envelope.Blocks.Count != all.Count)
        {
            return (blocks, null);
        }

        if (kept is null || blocks.Count == all.Count)
        {
            return (blocks, envelope);
        }

        var pruned = new List<object?>(blocks.Count);
        for (var position = 0; position < all.Count; position++)
        {
            if (kept[position])
            {
                pruned.Add(envelope.Blocks[position]);
            }
        }

        return (blocks, envelope with { Blocks = pruned });
    }

    /// <summary>按流顺序装配已见过的全部块。</summary>
    /// <returns>
    /// 每个见过的下标一个块，**除了** max-token 截断时丢弃无法安全执行的工具调用；
    /// 未关闭的文本/推理块由累积的 delta 装配，未关闭的未知类型块会抛。
    /// </returns>
    public IReadOnlyList<ContentBlock> Blocks() => Assembled().Blocks;

    /// <summary>
    /// 装配一个被中断的流可以安全收尾的那部分：已关闭或有内容的文本/推理块，按流顺序。
    /// </summary>
    /// <returns>保留的块；中断前什么都没流出时为空。</returns>
    /// <remarks>
    /// <b>工具调用一律不保留。</b> 中断发生在派发之前，留下一个工具调用块就必须
    /// 编造一条结果来回应它——而那等于把"没执行"记成"执行了"。
    /// 未关闭的未知类型块同理省略：不知道它是什么，就没法判断它安不安全。
    /// </remarks>
    public IReadOnlyList<ContentBlock> InterruptedBlocks()
    {
        var kept = new List<ContentBlock>();
        foreach (var index in _order)
        {
            var partial = MustGet(index);
            var type = partial.Block?.Type ?? partial.BlockType;
            if (type is not (ContentBlockTypes.Text or ContentBlockTypes.Reasoning))
            {
                continue;
            }

            var block = Assemble(partial, index);
            // 上游是 `block.text.trim() !== ''`。trim 之后非空 ⟺ 存在非空白字符，
            // 所以用"含非空白"判定，且空白集合必须用 JS 的那一套（见 JsText）。
            var text = block switch
            {
                TextBlock textBlock => textBlock.Text,
                ReasoningBlock reasoningBlock => reasoningBlock.Text,
                _ => null,
            };

            if (text is not null && JsText.HasNonWhitespace(text))
            {
                kept.Add(block);
            }
        }

        return kept;
    }

    /// <summary>来自 <c>usage</c> chunk 的记账；尚未到达时为 <see langword="null"/>。</summary>
    public TokenUsage? Usage => _usage;

    /// <summary>来自 <c>finish</c> chunk 的结束原因；没有收到时为 <see cref="StopFinish"/>。</summary>
    /// <remarks>
    /// <b>缺省是 <c>stop</c> 而不是 <c>error</c>。</b> 这条看着随意，实际是契约：
    /// 一个只发 delta 不发 finish 的适配器仍然是成功的调用，
    /// 若缺省成 error，那条流会被循环判成失败并重试——而它其实已经成功。
    /// </remarks>
    public FinishReason Finish => _finish ?? StopFinish.Instance;

    /// <summary>来自终态 <c>finish</c> chunk 的重放元数据（逐块条目已随 <see cref="Blocks"/> 同步剪裁）。</summary>
    public ReplayEnvelope? ReplayState => Assembled().Replay;

    /// <summary>装配出的助手消息。</summary>
    /// <param name="provider">产出这条消息的 provider 路由。</param>
    /// <param name="model">产出这条消息的模型 id。</param>
    /// <param name="replayState">要写进消息来源的重放状态；通常就是 <see cref="ReplayState"/>。</param>
    /// <returns>基于 <see cref="Blocks"/> 的助手角色消息。</returns>
    public AssistantMessage Message(string provider, string model, object? replayState = null) =>
        Messages.CreateAssistantMessage(Blocks(), provider, model, replayState);

    /// <summary>正在装配中的块。</summary>
    /// <remarks>
    /// 可变类是刻意的：这是装配器的**内部状态**，不是消息。把它做成记录会让每次
    /// 追加 delta 都复制一遍已累积的文本，而流式场景下那是 O(n²)。
    /// </remarks>
    private sealed class PartialBlock(string blockType)
    {
        public string BlockType { get; } = blockType;

        public string Text { get; set; } = string.Empty;

        public ToolCallId? ToolCallId { get; set; }

        public string? ToolCallName { get; set; }

        public string ToolCallArguments { get; set; } = string.Empty;

        /// <summary>由 <c>block-end</c> 设置——权威，并且冻结这个 partial。</summary>
        public ContentBlock? Block { get; set; }
    }
}
