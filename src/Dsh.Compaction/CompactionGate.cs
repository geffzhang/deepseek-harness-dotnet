namespace Dsh.Compaction;

/// <summary>
/// 「这次该不该压缩」的判定（上游 <c>compaction-basic/index.ts</c> 的 <c>compactIfNeeded</c> 判定部分）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 上游那个方法一半是判定、一半是执行</b>：判定完就去 <c>pruneSession</c>、
/// 去 <c>compactRegion</c>、去调模型重试。本片只落**判定**——给定"当前压力 + 该路由的预算 +
/// 触发器类别"，回答"压还是不压"。
/// </para>
/// <para>
/// <b>⚠️ 两种触发器语义完全不同，这是本片的核心：</b>
/// <list type="bullet">
/// <item><b><c>pressure</c></b>（正常压力）：**必须真的超过阈值**才压。未超过 ⇒ 什么都不做。</item>
/// <item><b><c>context-overflow</c></b>（provider 明确报了上下文溢出）：**无条件要压**。
/// 它不看阈值——provider 已经拒绝了这次请求，阈值判断已经失效（那个数就是错的）。</item>
/// </list>
/// 把两者混成一个"是否超阈值"的判断，会让溢出恢复**永远不触发**（因为溢出恰恰可能发生在阈值之下）。
/// </para>
/// </remarks>
public static class CompactionGate
{
    /// <summary>
    /// 判定一次自动压缩是否该进行。
    /// </summary>
    /// <param name="trigger">触发这次判定的原因。</param>
    /// <param name="totalTokens">当前请求与响应的压力 token 数。</param>
    /// <param name="spec">该路由按容量算好的预算。</param>
    /// <param name="remeasureAfterPrune">
    /// 可选的"裁剪后重新测量"钩子：返回裁剪后的压力 token 数。
    /// </param>
    /// <returns>该压时为 <see langword="true"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="spec"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ <c>totalTokens</c> 不是"表面 token 之和"。</b> 上游的定义：
    /// *"<c>totalTokens</c>: Non-negative current request-and-response pressure"*，
    /// 而 <c>surfaceTokens</c> 才是*"equals the sum of the node prices"*。
    /// 判定用的是前者——它含基线（上一轮的真实用量）与表面增量的合成。
    /// **拿 §586 的 <c>PriceWithTotal</c> 直接当它用会漏掉基线**，那会让"实际已经超了"判成"还没超"。
    /// </para>
    /// <para>
    /// <b>⚠️ 压力路径要比较两次（上游就是这么写的）。</b> 第一次比较不过 ⇒ 直接返回。
    /// 过了之后，上游先跑那个**免模型**的工具结果裁剪，**再测一次**——
    /// 裁剪之后可能已经降到阈值以下，那就不必再花一次模型调用做摘要。
    /// 这个"二次比较"不是冗余：它省掉的是一次真实的模型调用。
    /// </para>
    /// <para>
    /// 所以这里用 <paramref name="remeasureAfterPrune"/> 表达那第二个判断点：
    /// 调用方在裁剪后重新算一次压力，把它传进来。**本方法不执行裁剪**（那是装配层的事）。
    /// </para>
    /// </remarks>
    public static bool ShouldCompact(
        CompactionTrigger trigger,
        long totalTokens,
        ResolvedCompactSpec spec,
        Func<long>? remeasureAfterPrune = null)
    {
        ArgumentNullException.ThrowIfNull(spec);

        // ⚠️ 溢出无条件要压：provider 已经拒了这次请求，阈值判断已经失效。
        if (trigger == CompactionTrigger.ContextOverflow) return true;

        // 压力路径：未到阈值 ⇒ 什么都不做。
        if (totalTokens < spec.ThresholdTokens) return false;

        // ⚠️ 到了阈值也先看裁剪：上游在这里跑一次免模型的裁剪再测。
        //    裁剪后已经低于阈值 ⇒ 不必再压（省掉一次模型调用）。
        if (remeasureAfterPrune is not null)
        {
            var afterPrune = remeasureAfterPrune();
            if (afterPrune < spec.ThresholdTokens) return false;
        }

        return true;
    }
}

/// <summary>触发一次压缩判定的原因（上游 <c>CompactionTrigger</c>）。</summary>
public enum CompactionTrigger
{
    /// <summary>正常的请求压力（要到阈值才压）。</summary>
    Pressure,

    /// <summary>provider 明确报了上下文溢出（无条件要压）。</summary>
    ContextOverflow,
}
