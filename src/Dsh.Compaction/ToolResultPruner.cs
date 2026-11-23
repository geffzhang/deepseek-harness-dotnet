namespace Dsh.Compaction;

using System.Globalization;
using System.Text;
using Dsh.Ai;

/// <summary>
/// 工具结果的**确定性裁剪**（上游 <c>compaction-tool-result-pruner</c> 的
/// <c>codePointLength</c> / <c>measureContent</c> / <c>pruneContent</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 上游把这个服务描述为 "Replay-safe, model-free"——无模型。</b> 这正是它能被判据自立的理由：
/// 裁剪决策是纯粹的"超过预算就保留头尾"，不调模型、不读路由、不写日志。
/// </para>
/// <para>
/// <b>⚠️ 本片只落内容级的裁剪，不落 <c>pruneSession</c>。</b> 后者要往会话里**写替换事件**
/// （还带一个 <c>compaction/prune</c> 影子价格事件），属装配层。
/// 但内容级的裁剪是它的全部决策逻辑，**也是唯一容易写错的地方**。
/// </para>
/// </remarks>
public static class ToolResultPruner
{
    /// <summary>替换被移除中段的固定标记（上游 <c>PRUNE_MARKER</c>）。</summary>
    /// <remarks>
    /// <b>⚠️ 前后各两个换行是标记的一部分。</b> 它要在被切开的两段文本之间独立成行——
    /// 粘在句子中间会让模型误以为那是原文内容。
    /// </remarks>
    public const string PruneMarker = "\n\n[... tool result middle pruned ...]\n\n";

    /// <summary>默认阈值（上游 <c>DEFAULTS</c>）。</summary>
    public const int DefaultThresholdChars = 8192;

    /// <summary>默认保留头部码点数。</summary>
    public const int DefaultHeadChars = 4096;

    /// <summary>默认保留尾部码点数。</summary>
    public const int DefaultTailChars = 1024;

    /// <summary>
    /// 按 **Unicode 码点**数一段文本的长度（上游 <c>codePointLength</c>）。
    /// </summary>
    /// <param name="text">要量的文本。</param>
    /// <returns>码点数。</returns>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 这不是 <c>string.Length</c>。</b> C# 的 <c>string.Length</c> 数的是 UTF-16 代码单元，
    /// 一个 emoji 或一个生僻字在那里算 **2**。上游用 <c>Array.from(text).length</c> 数码点，同样是这个道理。
    /// </para>
    /// <para>
    /// <b>⚠️ 这个区别有实际后果，不是学术问题。</b> 若按代码单元切片，边界可能落在
    /// **一个代理对的两半之间**——那会切出一个孤立的高位代理，而它在 UTF-8 编码时会变成替换字符。
    /// 模型收到的是"半个字"，而且这个错误在中文/emoji 内容上才出现，英文测试永远发现不了。
    /// </para>
    /// </remarks>
    public static int CodePointLength(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var count = 0;
        foreach (var _ in text.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    /// <summary>
    /// 量一组内容块里的文本码点总数（上游 <c>measureContent</c>）。
    /// </summary>
    /// <param name="blocks">工具结果内容。</param>
    /// <returns>文本块的码点总数；非文本块计 0。</returns>
    /// <remarks>
    /// <b>⚠️ 非文本块计 0，不是"跳过不计"。</b> 图片、文件引用这些块没有可裁的"字符数"，
    /// 但它们**仍然会被原样保留**（见 <see cref="PruneContent"/>）——两件事分开：
    /// 计价只看文本，保留看全部。
    /// </remarks>
    public static int MeasureContent(IReadOnlyList<ContentBlock> blocks)
    {
        ArgumentNullException.ThrowIfNull(blocks);

        var chars = 0;
        foreach (var block in blocks)
        {
            if (block is TextBlock text)
            {
                chars += CodePointLength(text.Text);
            }
        }

        return chars;
    }

    /// <summary>
    /// 把超预算的文本中段替换成标记，同时保留富块的原顺序。
    /// </summary>
    /// <param name="blocks">原始工具结果内容。</param>
    /// <param name="config">已校验的裁剪预算。</param>
    /// <returns>裁剪后的内容；文本在预算内时 <see langword="null"/>。</returns>
    /// <exception cref="InvalidOperationException">
    /// 定位不到被移除的文本段，或替换后没有变小（两者都意味着预算配置与内容不自洽）。
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 坐标系是「码点」，跨块累计。</b> 头部预算与尾部预算跨越**多个文本块**共享一个坐标轴：
    /// 第一块用完头部预算之后，第二块的起点要接着算。若按块独立处理，
    /// "保留 4096 个字符"会变成"每块各保留 4096"——总长可能不减反增。
    /// </para>
    /// <para>
    /// <b>⚠️ 标记只插一次，且插在真正跨越被移除区间的那个块上。</b> 一个块完全在被移除区间之内时
    /// 它的切片结果为空 ⇒ 该块被丢掉（空文本块留在消息里毫无意义）。
    /// </para>
    /// <para>
    /// <b>⚠️ 非文本块原样保留在原位置。</b> 上游注释：*"retaining rich-block order"*。
    /// 把图片挪到标记之后会改变语义——那段文字可能在说"就是这张图"。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<ContentBlock>? PruneContent(
        IReadOnlyList<ContentBlock> blocks,
        ToolResultPruneBudget config)
    {
        ArgumentNullException.ThrowIfNull(blocks);
        ArgumentNullException.ThrowIfNull(config);

        var totalChars = MeasureContent(blocks);
        if (totalChars <= config.ThresholdChars) return null;

        var removedStart = config.HeadChars;
        var removedEnd = totalChars - config.TailChars;
        var pruned = new List<ContentBlock>(blocks.Count);
        var consumed = 0;
        var markerInserted = false;

        foreach (var block in blocks)
        {
            if (block is not TextBlock textBlock)
            {
                pruned.Add(block);
                continue;
            }

            var points = ToCodePoints(textBlock.Text);
            var blockStart = consumed;
            var blockEnd = blockStart + points.Count;
            var headEnd = Math.Min(points.Count, Math.Max(0, removedStart - blockStart));
            var tailStart = Math.Min(points.Count, Math.Max(0, removedEnd - blockStart));
            var intersectsRemoved = blockStart < removedEnd && blockEnd > removedStart;
            var marker = intersectsRemoved && !markerInserted ? PruneMarker : string.Empty;
            if (marker.Length > 0) markerInserted = true;

            var text = string.Concat(points.Take(headEnd))
                + marker
                + string.Concat(points.Skip(tailStart));

            // ⚠️ 空块丢掉：一个完全在被移除区间内的块切片后是空串，
            //    把它留下会让消息里多一个无内容的块。
            if (text.Length > 0) pruned.Add(new TextBlock(text));
            consumed = blockEnd;
        }

        if (!markerInserted)
        {
            throw new InvalidOperationException("tool-result prune: failed to locate the removed text span");
        }

        // ⚠️ 两条自检：替换必须**真的变小**且落在预算内。
        //    上游同样检查（注释说预算校验已经保证，但这里不赌"配置一定对"——
        //    这个函数的输出会被直接写进会话，一次错的替换是不可逆的内容损失）。
        var charsAfter = MeasureContent(pruned);
        if (charsAfter > config.ThresholdChars || charsAfter >= totalChars)
        {
            throw new InvalidOperationException(
                "tool-result prune: replacement must be smaller and within threshold");
        }

        return pruned;
    }

    /// <summary>
    /// 校验并落定裁剪预算（上游 <c>resolveConfig</c> 的校验部分）。
    /// </summary>
    /// <param name="budget">原始预算。</param>
    /// <returns>已校验的预算。</returns>
    /// <exception cref="CompactionConfigException">三条约束之一不满足。</exception>
    /// <remarks>
    /// <b>⚠️ 第三条约束是这一组里最有用的：</b>
    /// <c>headChars + marker + tailChars &lt;= thresholdChars</c>。
    /// 它挡住了"裁剪之后还是超预算"这种自相矛盾的配置——那种配置不会报错，
    /// 只会让每次裁剪都白做一遍，而调用方看到的是"裁了还是太大"。
    /// </remarks>
    public static ToolResultPruneBudget ResolveBudget(ToolResultPruneBudget budget)
    {
        ArgumentNullException.ThrowIfNull(budget);

        if (budget.ThresholdChars <= 0)
        {
            throw new CompactionConfigException(
                "tool-result-pruner", $"thresholdChars ({budget.ThresholdChars}) must be a positive integer");
        }

        if (budget.HeadChars < 0)
        {
            throw new CompactionConfigException(
                "tool-result-pruner", $"headChars ({budget.HeadChars}) must be a non-negative integer");
        }

        if (budget.TailChars < 0)
        {
            throw new CompactionConfigException(
                "tool-result-pruner", $"tailChars ({budget.TailChars}) must be a non-negative integer");
        }

        var emitted = budget.HeadChars + CodePointLength(PruneMarker) + budget.TailChars;
        if (emitted > budget.ThresholdChars)
        {
            throw new CompactionConfigException(
                "tool-result-pruner",
                $"headChars + marker + tailChars ({emitted}) must be at most "
                + $"thresholdChars ({budget.ThresholdChars})");
        }

        return budget;
    }

    /// <summary>把一段文本拆成码点。</summary>
    /// <param name="text">文本。</param>
    /// <returns>按码点拆开的片段（每个代理对合成一项）。</returns>
    /// <remarks>
    /// <b>⚠️ 用 <see cref="Rune"/> 而不是 <c>char</c>。</b> <c>char</c> 是 UTF-16 代码单元，
    /// 一个代理对会变成两个 <c>char</c>；按它切片就可能切在代理对中间
    /// （见 <see cref="CodePointLength"/> 的说明）。
    /// </remarks>
    private static List<string> ToCodePoints(string text)
    {
        var points = new List<string>(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            points.Add(rune.ToString());
        }

        return points;
    }
}

/// <summary>
/// 工具结果裁剪的预算（上游 <c>ResolvedConfig</c> 的本仓投影）。
/// </summary>
/// <remarks>
/// <b>⚠️ 三个数各自可空是有意的。</b> 上游用 <c>config.X ?? DEFAULTS.X</c> 逐个填默认值，
/// 本仓保留"未显式给"这个状态，让缺失字段回落到 <see cref="ToolResultPruner"/> 的默认常量，
/// 而不是在这里再抄一遍默认值。
/// </remarks>
public sealed record ToolResultPruneBudget
{
    /// <summary>超过这个码点数才裁剪。</summary>
    public int ThresholdChars { get; init; } = ToolResultPruner.DefaultThresholdChars;

    /// <summary>保留头部的码点数。</summary>
    public int HeadChars { get; init; } = ToolResultPruner.DefaultHeadChars;

    /// <summary>保留尾部的码点数。</summary>
    public int TailChars { get; init; } = ToolResultPruner.DefaultTailChars;
}
