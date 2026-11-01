namespace Dsh.Tools;

/// <summary>JS 的大小写映射语义（<c>toUpperCase</c> 作用在**一个 code unit** 上）。</summary>
/// <remarks>
/// <para>
/// <b>为什么不能用 <see cref="char.ToUpperInvariant(char)"/>。</b> JS 的
/// <c>toUpperCase()</c> 走**全量**大小写映射：<c>'ß'</c> 展成 <c>'SS'</c>、<c>'ﬁ'</c> 展成
/// <c>'FI'</c>，长度会变。.NET 只做**简单**映射（1 码位对 1 码位），实测
/// <c>char.ToUpperInvariant('ﬁ')</c> 是 <c>'ﬁ'</c> 本身。上游 <c>py-types.ts</c> 的
/// <c>camelCase</c> 用 <c>${part.charAt(0).toUpperCase()}${part.slice(1)}</c>，所以
/// 一个以 <c>ﬁ</c> 开头的工具名在那边得到类名基 <c>FInd</c>；用简单映射会得到 <c>find</c>
/// ——首字母没被大写，而本仓的类名分配器从不产出小写开头的名字。
/// </para>
/// <para>
/// <b>查表而不同时问 .NET。</b> 命中用表、不命中恒等，一次也不落回
/// <see cref="char.ToUpperInvariant(char)"/>：两边 Unicode 表版本独立，混用之后
/// "这个字符是走哪张表"就无法回答，而版本偏移正是上游记的那个暴露面。
/// 表由 <c>porting/scripts/gen_case_tables.mjs</c> 从 Node 引擎生成（Unicode 17.0）。
/// </para>
/// <para>
/// <b>单独一个代理原样返回。</b> <c>charAt(0)</c> 取的是一个 code unit，星平面字符的
/// 首个 code unit 是高位代理；单独一个代理没有大写形式，JS 的 <c>toUpperCase()</c>
/// 也原样返回它。
/// </para>
/// </remarks>
internal static class JsCase
{
    /// <summary>把单个 code unit 按 JS 的 <c>toUpperCase</c> 映射。</summary>
    /// <param name="codeUnit">一个 code unit。</param>
    /// <returns>映射后的文本（可能是两个字符，如 <c>ß</c> → <c>SS</c>）。</returns>
    internal static string ToUpper(char codeUnit)
    {
        if (char.IsSurrogate(codeUnit))
        {
            return codeUnit.ToString();
        }

        if (JsCaseTables.Expansion(codeUnit) is { } expansion)
        {
            return expansion;
        }

        return TryMapFromRange(JsCaseTables.SingleRanges, codeUnit, out var mapped)
            ? ((char)mapped).ToString()
            : codeUnit.ToString();
    }

    /// <summary>在 <c>start, end, delta</c> 三元组的升序段表里二分。</summary>
    /// <param name="ranges">段表。</param>
    /// <param name="codeUnit">码位。</param>
    /// <param name="mapped">映射结果。</param>
    /// <returns>命中为真。</returns>
    private static bool TryMapFromRange(ReadOnlySpan<int> ranges, int codeUnit, out int mapped)
    {
        var low = 0;
        var high = (ranges.Length / 3) - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var start = ranges[middle * 3];
            var end = ranges[(middle * 3) + 1];
            if (codeUnit < start)
            {
                high = middle - 1;
                continue;
            }

            if (codeUnit > end)
            {
                low = middle + 1;
                continue;
            }

            mapped = codeUnit + ranges[(middle * 3) + 2];
            return true;
        }

        mapped = 0;
        return false;
    }
}
