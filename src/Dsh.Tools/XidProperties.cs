namespace Dsh.Tools;

using System.Text;

/// <summary>Unicode 标识符属性的两个谓词（UAX #31 的 <c>XID_Start</c> / <c>XID_Continue</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么要有这个类。</b> .NET 的正则**没有** <c>\p{XID_Start}</c> / <c>\p{XID_Continue}</c>
/// 这两个属性，BCL 也没有任何 API 暴露它们（只有通用类别 <c>\p{Lu}</c> 之类）。上游
/// <c>py-types.ts</c> 的两处判断直接压在 <c>\p{XID_Start}</c> / <c>\p{XID_Continue}</c> 上，
/// 所以这里必须自己提供——见 <see cref="XidTables"/> 的生成说明。
/// </para>
/// <para>
/// <b>为什么不拿"字母＋数字＋下划线"近似。</b> 近似的差集不是小数：U+200C（ZWNJ）与 U+200D（ZWJ）
/// 的通用类别是 <c>Cf</c>，却在 Unicode 15.1 起**属于** <c>XID_Continue</c>；反过来
/// <c>Other_ID_Start</c> 里有几个不是字母的成员。用类别去拼，这两类必然错，
/// 而错的表现是"某个字段名被降级成 <c>dict[str, Any]</c>"——不报错，只是语义悄悄变宽。
/// </para>
/// <para>
/// <b>这是"引擎表"的移植，不是"语言"的移植。</b> 上游自己就写着两边表版本独立、
/// 偏移只落在版本差集上。<see cref="XidTables.UnicodeVersion"/> 记着这份表的版本，
/// 换 Node 大版本要重新生成。
/// </para>
/// </remarks>
internal static class XidProperties
{
    /// <summary>这个码位能不能**起头**一个标识符。</summary>
    /// <param name="codePoint">码位。</param>
    /// <returns>是 <c>XID_Start</c> 为真。</returns>
    /// <remarks>
    /// <b>下划线不在里面。</b> 上游写的是 <c>[\p{XID_Start}_]</c>——<c>_</c> 是 <c>Pc</c>，
    /// 属于 <c>XID_Continue</c> 但**不属于** <c>XID_Start</c>，所以要由调用方补上。
    /// 这条差别有判据：把 <c>_</c> 当起始字符的实现，会让 <c>_foo</c> 走"裸写"分支，
    /// 而 Python 的名改编与 dunder 解析都需要它走下标分支。
    /// </remarks>
    internal static bool IsXidStart(int codePoint) => Contains(XidTables.StartRanges, codePoint);

    /// <summary>这个码位能不能**续在**标识符里。</summary>
    /// <param name="codePoint">码位。</param>
    /// <returns>是 <c>XID_Continue</c> 为真。</returns>
    /// <remarks>下划线**在**里面（<c>Pc</c> 属 <c>XID_Continue</c>）。</remarks>
    internal static bool IsXidContinue(int codePoint) => Contains(XidTables.ContinueRanges, codePoint);

    /// <summary>同上，按 <see cref="Rune"/> 判。</summary>
    /// <param name="rune">码位。</param>
    /// <returns>是 <c>XID_Start</c> 为真。</returns>
    internal static bool IsXidStart(Rune rune) => IsXidStart(rune.Value);

    /// <summary>同上，按 <see cref="Rune"/> 判。</summary>
    /// <param name="rune">码位。</param>
    /// <returns>是 <c>XID_Continue</c> 为真。</returns>
    internal static bool IsXidContinue(Rune rune) => IsXidContinue(rune.Value);

    /// <summary>区间表是"起、止、起、止……"的扁平数组，二分查找。</summary>
    /// <param name="ranges">扁平区间表。</param>
    /// <param name="codePoint">码位。</param>
    /// <returns>落在某个区间里为真。</returns>
    private static bool Contains(ReadOnlySpan<int> ranges, int codePoint)
    {
        var low = 0;
        var high = (ranges.Length / 2) - 1;
        while (low <= high)
        {
            var middle = (low + high) >> 1;
            var start = ranges[middle * 2];
            var end = ranges[(middle * 2) + 1];
            if (codePoint < start)
            {
                high = middle - 1;
            }
            else if (codePoint > end)
            {
                low = middle + 1;
            }
            else
            {
                return true;
            }
        }

        return false;
    }
}
