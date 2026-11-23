namespace Dsh.Compaction;

using Dsh.Ai;

/// <summary>
/// 摘要结果的**准入与包装**（上游 <c>compaction-basic/summarizer.ts</c> 的三个纯函数：
/// <c>summaryText</c> / <c>frameSummary</c> / <c>finishError</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这三块是"把模型输出变成 checkpoint 内容"的全部翻译规则</b>，而它们都不需要一次模型调用：
/// </para>
/// <list type="number">
/// <item><see cref="SummaryText"/> 决定**哪些内容块能进 checkpoint**；</item>
/// <item><see cref="FrameSummary"/> 决定那些块**怎么被包成一条替换用的 user 消息**；</item>
/// <item><see cref="FinishError"/> 决定**哪些终态算失败**。</item>
/// </list>
/// <para>
/// 上游把前两个和第三个与 <c>summarizeWithLlm</c>（要 <c>Context</c> 与 <c>ctx.llm.stream</c>）
/// 放在同一个文件里；本仓切开，因为**前者是判据自立的翻译层，后者是一次真实的模型调用**（§554 的切法）。
/// </para>
/// </remarks>
public static class SummaryFraming
{
    /// <summary>包住结构化摘要的开标签（上游 <c>SUMMARY_OPEN_TAG</c>）。</summary>
    public const string SummaryOpenTag = "<compacted-summary>";

    /// <summary>包住结构化摘要的闭标签（上游 <c>SUMMARY_CLOSE_TAG</c>）。</summary>
    public const string SummaryCloseTag = "</compacted-summary>";

    /// <summary>
    /// 让替换消息被当作**已确立的背景**的那段框架文字（上游 <c>CHECKPOINT_PREAMBLE</c>）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 这段文字的每一句都在防一件具体的事</b>，不是客套：
    /// <list type="bullet">
    /// <item>"automatically generated checkpoint … to free up context"——说明它的来历，模型不会误以为这是用户的新要求；</item>
    /// <item>"Treat the captured context as established background and build on it"——
    /// 防模型把摘要**当成待办**去重述一遍（那是压缩后最常见的退化）；</item>
    /// <item>"Continue the task directly … without acknowledging this checkpoint"——
    /// 防模型开头说"我看到你提供了一份摘要"，那是纯粹的浪费。</item>
    /// </list>
    /// </remarks>
    public const string CheckpointPreamble =
        "This is an automatically generated checkpoint condensing an earlier span of the conversation "
        + "to free up context. Treat the captured context as established background and build on it "
        + "without restating it. Continue the task directly from the messages that follow, "
        + "without acknowledging this checkpoint.";

    /// <summary>
    /// 从模型的原始输出里取出可进 checkpoint 的文本块。
    /// </summary>
    /// <param name="blocks">模型的原始输出块。</param>
    /// <returns>只含文本的结果。</returns>
    /// <exception cref="CompactionSummaryException">输出里含图片。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 含图片 ⇒ 抛，不是过滤掉。</b> 上游注释：*"Reject visual output and keep only text"*——
    /// 注意它是**先拒再留**，不是"把图片挑掉继续"。
    /// </para>
    /// <para>
    /// 理由很具体：一条替换掉的 user 消息**必须能被任何后续模型读懂**。摘要进了 checkpoint 之后，
    /// 那份内容会在每一次后续请求里被重放；一个图片引用在里面意味着那张图要一直可解析——
    /// 而它可能是被 <c>compaction-image-offload</c> 卸载掉的、也可能超出了保留期。
    /// **悄悄丢图会让摘要缺一块而不自知；抛出来则能让上层重试或降级。**
    /// </para>
    /// </remarks>
    public static IReadOnlyList<TextBlock> SummaryText(IReadOnlyList<ContentBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);

        foreach (var block in blocks)
        {
            if (block is ImageBlock)
            {
                throw new CompactionSummaryException(
                    "compaction summary cannot contain image output", "UNSUPPORTED_CONTENT");
            }
        }

        return [.. blocks.OfType<TextBlock>()];
    }

    /// <summary>
    /// 把摘要块包成替换用 user 消息的内容（上游 <c>frameSummary</c>）。
    /// </summary>
    /// <param name="summary">已过 <see cref="SummaryText"/> 的纯文本摘要。</param>
    /// <returns>三段：框架文字 + 开标签、摘要本体、闭标签。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 三段而不是一段，是刻意的。</b> 摘要是**多个文本块**，把它们拼成一个大字符串
    /// 会丢掉"这里有若干条独立条目"这个结构；而很多 provider 对单条消息里的长文本会做额外截断。
    /// 保留块边界意味着摘要的结构化条目原样进入请求。
    /// </para>
    /// <para>
    /// <b>⚠️ 开标签粘在框架文字后面，闭标签单独一块。</b> 这是为了让 `&lt;compacted-summary&gt;`
    /// 在拼接后的文本里**恰好出现一次、且成对**——后续要按标签切出摘要部分的消费者（诊断、测试、
    /// 或另一个模型的解析）依赖这个形状。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<ContentBlock> FrameSummary(IReadOnlyList<ContentBlock> summary)
    {
        ArgumentNullException.ThrowIfNull(summary);

        var framed = new List<ContentBlock>(summary.Count + 2)
        {
            new TextBlock($"{CheckpointPreamble}\n\n{SummaryOpenTag}"),
        };
        framed.AddRange(summary);
        framed.Add(new TextBlock(SummaryCloseTag));
        return framed;
    }

    /// <summary>
    /// 把摘要调用的终态映射成该抛的错误；正常结束时给 <see langword="null"/>。
    /// </summary>
    /// <param name="finish">模型给出的终态。</param>
    /// <returns>要抛的错误，或 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ <c>max-tokens</c> 必须算失败。</b> 上游注释：*"summarization truncated at the token cap
    /// (incomplete checkpoint)"*。截断的 checkpoint 会**静默丢失对话的尾巴**——
    /// 而压缩的目的正是"让后来的模型知道之前发生了什么"。丢掉尾巴的摘要比不压缩更糟：
    /// 它看起来完整、实际缺一段，后续模型会基于错误的前提继续工作。
    /// </para>
    /// <para>
    /// <b>⚠️ <c>stop</c> / <c>tool-calls</c> / 未知终态都算成功。</b> 上游的 `default` 分支返回
    /// <c>undefined</c>。工具调用出现在摘要输出里虽然意外，但那不是"摘要不可用"的证据——
    /// 内容本身由 <see cref="SummaryText"/> 判（它会发现"没有文本"）。
    /// **两件事分开判，诊断才能说清是"调用失败"还是"输出没用"。**
    /// </para>
    /// </remarks>
    public static CompactionSummaryException? FinishError(FinishReason finish)
    {
        ArgumentNullException.ThrowIfNull(finish);

        return finish switch
        {
            ErrorFinish error => new CompactionSummaryException(
                error.Failure.Message, error.Failure.Code),
            AbortedFinish aborted => new CompactionSummaryException(
                aborted.Failure.Message, aborted.Failure.Code),
            MaxTokensFinish => new CompactionSummaryException(
                "summarization truncated at the token cap (incomplete checkpoint)", "MAX_TOKENS"),
            _ => null,
        };
    }
}

/// <summary>摘要失败（上游 <c>LlmError</c>／<c>MAX_TOKENS</c> 那几类）。</summary>
public sealed class CompactionSummaryException : Exception
{
    /// <summary>建一个摘要失败。</summary>
    /// <param name="message">给人看的消息（沿用底层失败的消息）。</param>
    /// <param name="code">稳定失败码。</param>
    public CompactionSummaryException(string message, string code)
        : base(message)
    {
        Code = code;
    }

    /// <summary>稳定失败码（<c>UNSUPPORTED_CONTENT</c>／<c>MAX_TOKENS</c>／provider 的码）。</summary>
    public string Code { get; }
}
