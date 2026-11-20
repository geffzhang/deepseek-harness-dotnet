using Dsh.Ai;

namespace Dsh.Tools;

/// <summary>
/// 确定性的 head/middle/tail 工具结果裁剪（上游
/// <c>compaction-tool-result-pruner/src/index.ts</c> 的 <c>measureContent</c> 与
/// <c>pruneContent</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 只落内容变换，不落会话事务。</b> 上游 <c>ToolResultPruner</c> 还有
/// <c>pruneSession</c>（要真 Session ＋ TokenMeter 定价 ＋ <c>compaction/prune</c> 影子事件），
/// 那是服务层；本类是它调用的纯函数，判据自立，不需要 Context。
/// <para>
/// <b>⚠️ 按 Unicode 码点切，不拆代理对。</b> head/tail 边界落在码点上，emoji 不会被切成
/// 两半；但 grapheme cluster（如组合音标）仍可能被切开——与上游一致，不做全 grapheme 切分。
/// </para>
/// <para>
/// <b>⚠️ 非文本块原样保留、相对顺序不变。</b> reasoning / tool-call 块不计数、不裁剪，
/// 但必须按原顺序穿过——把替换实现成"删掉再追加"会让模型读到调换顺序的内容。
/// </para>
/// </remarks>
public static class ToolResultPruneTransform
{
    /// <summary>量一段内容的文本码点数（非文本块记 0）。</summary>
    /// <param name="blocks">工具结果内容。</param>
    /// <returns>所有文本块的码点数之和。</returns>
    public static int MeasureContent(IReadOnlyList<ContentBlock> blocks)
    {
        var chars = 0;
        foreach (var block in blocks)
        {
            if (block is TextBlock text)
            {
                chars += ToolResultPruneConfig.CodePointLength(text.Text);
            }
        }

        return chars;
    }

    /// <summary>
    /// 把超预算的文本中间段换成 <see cref="ToolResultPruneConfig.PruneMarker"/>；
    /// 预算内返回 <see langword="null"/>（不改）。
    /// </summary>
    /// <param name="blocks">原内容。</param>
    /// <param name="budgets">已校验的预算。</param>
    /// <returns>裁剪后的内容，或 <see langword="null"/>。</returns>
    /// <exception cref="InvalidOperationException">替换后仍超预算或没变小（配置不变量的守卫）。</exception>
    public static IReadOnlyList<ContentBlock>? PruneContent(
        IReadOnlyList<ContentBlock> blocks,
        ToolResultPruneBudgets budgets)
    {
        var totalChars = MeasureContent(blocks);
        if (totalChars <= budgets.ThresholdChars)
        {
            return null;
        }

        var removedStart = budgets.HeadChars;
        var removedEnd = totalChars - budgets.TailChars;
        var pruned = new List<ContentBlock>();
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
            var marker = intersectsRemoved && !markerInserted ? ToolResultPruneConfig.PruneMarker : string.Empty;
            if (marker.Length > 0)
            {
                markerInserted = true;
            }

            var text = string.Concat(points.GetRange(0, headEnd))
                + marker
                + string.Concat(points.GetRange(tailStart, points.Count - tailStart));
            if (text.Length > 0)
            {
                pruned.Add(new TextBlock(text));
            }

            consumed = blockEnd;
        }

        if (!markerInserted)
        {
            throw new InvalidOperationException("tool-result prune: failed to locate the removed text span");
        }

        var charsAfter = MeasureContent(pruned);
        if (charsAfter > budgets.ThresholdChars || charsAfter >= totalChars)
        {
            throw new InvalidOperationException("tool-result prune: replacement must be smaller and within threshold");
        }

        return pruned;
    }

    /// <summary>按 Unicode 码点分组：代理对合成一个字符串，孤立代理各自成一个。</summary>
    private static List<string> ToCodePoints(string text)
    {
        var result = new List<string>(text.Length);
        for (var i = 0; i < text.Length; i += 1)
        {
            if (text[i] is >= (char)0xd800 and <= (char)0xdbff
                && i + 1 < text.Length
                && text[i + 1] is >= (char)0xdc00 and <= (char)0xdfff)
            {
                result.Add(text.Substring(i, 2));
                i += 1;
            }
            else
            {
                result.Add(text[i].ToString());
            }
        }

        return result;
    }
}
