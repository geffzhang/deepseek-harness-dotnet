namespace Dsh.Infra;

/// <summary>折叠列表的头尾切片指标；调用方自己按行数切自己的行。</summary>
public sealed record HeadTailCapMetrics(int Hidden, bool Capped, int HeadLines, int TailLines);

/// <summary>计算折叠高度上限下的头尾切片，算法与上游 headTailCap 一致。</summary>
public static class HeadTailCapRules
{
    /// <summary>hidden 是超出上限的行数；capped 只在超限且未展开时为真。</summary>
    public static HeadTailCapMetrics Of(int total, int maxLines, bool expanded)
    {
        var hidden = total - maxLines;
        // 奇数上限的头多一行；除法形式避开 maxLines + 1 的溢出。
        var headLines = maxLines / 2 + maxLines % 2;
        return new HeadTailCapMetrics(hidden, hidden > 0 && !expanded, headLines, maxLines - headLines);
    }
}
