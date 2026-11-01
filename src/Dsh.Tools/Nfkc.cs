namespace Dsh.Tools;

using System.Text;

/// <summary>NFKC 归一化（自带表，不用 <see cref="string.Normalize()"/>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么不能用 BCL。</b> 本仓开着 <c>InvariantGlobalization</c>（C015/C016：一切格式化与
/// 比较走 Invariant/Ordinal），而在 invariant 模式下 <c>string.Normalize</c> 是**空操作**——
/// 它把入参原样返回。实测：<c>ﬁeld</c>（U+FB01 连字开头）在本仓被 <see cref="PyTypes"/> 的
/// <c>IsBareIdentifier</c> 判成"NFKC 稳定"，于是 <c>ﬁeld: str</c> 当成合法字段发出去，
/// 而 CPython 编译出来的是 <c>field</c>——SDK 用一个 harness 从不接受的拼法公布了那个键。
/// 上游那条 <c>name.normalize('NFKC') === name</c> 是**第二个、独立的**条件，必须真的算。
/// </para>
/// <para>
/// <b>算法：逐码位映射 ＋ 相邻规范合成。</b> 先把每个码位换成它的 <c>NFKC</c>（表来自
/// <see cref="NfkcTables"/>），再从左到右把相邻的"规范合成对"合起来（Hangul 走算术，
/// 不进表）。这覆盖了单码位的兼容分解（连字、全角、CJK 兼容表意文字）与跨边界的合成
/// （<c>l</c>＋组合尖音、<c>L</c> jamo＋<c>V</c> jamo、<c>LV</c>＋<c>T</c>）。
/// </para>
/// <para>
/// <b>⚠️ 少掉的是 ccc 正规排序与阻断规则</b>（已登记为差异 <c>C281</c>）：真正的 NFKC 先按
/// 组合类（ccc）把同一基字上的组合记号排序，再在"中间没有 ccc 不小于它的记号"时才合成。
/// 这里按相邻顺序直接合成，于是**只有**"同一基字上多个组合记号且书写顺序不是规范顺序"
/// 这一类输入会和引擎给出不同结果——那种名字既不常见，两种结果也都是合法标识符。
/// 不做排序的另一半原因是 ccc 拿不到：.NET 在 invariant 模式下不提供它，Node 也不暴露。
/// </para>
/// <para>
/// <b>不按 code point 遍历，按 code unit。</b> <see cref="string.EnumerateRunes"/> 会把
/// **未成对代理**换成 U+FFFD，而工具名与字段名里允许出现孤立代理（线上的 <c>"\ud800"</c>
/// 转义解出来就是它）——那一路由 <c>DescribeText</c> 负责转义，这里必须原样传过去。
/// </para>
/// </remarks>
internal static class Nfkc
{
    private const int SBase = 0xAC00;
    private const int LBase = 0x1100;
    private const int VBase = 0x1161;
    private const int TBase = 0x11A7;
    private const int LCount = 19;
    private const int VCount = 21;
    private const int TCount = 28;
    private const int NCount = VCount * TCount;
    private const int SCount = LCount * NCount;

    /// <summary>把一段文本归一到 NFKC。</summary>
    /// <param name="value">原始文本。</param>
    /// <returns>归一后的文本。</returns>
    internal static string Apply(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (IsAscii(value))
        {
            // ASCII 没有分解映射，也不可能与谁合成——绝大多数名字走这条路。
            return value;
        }

        var decomposed = new List<int>(value.Length + 4);
        for (var index = 0; index < value.Length; index++)
        {
            var unit = value[index];
            if (char.IsHighSurrogate(unit) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1]))
            {
                MapInto(decomposed, char.ConvertToUtf32(unit, value[index + 1]));
                index++;
                continue;
            }

            MapInto(decomposed, unit);
        }

        return Compose(decomposed);
    }

    /// <summary>判断整段是不是纯 ASCII。</summary>
    /// <param name="value">文本。</param>
    /// <returns>纯 ASCII 为真。</returns>
    private static bool IsAscii(string value)
    {
        foreach (var unit in value)
        {
            if (unit >= 0x80)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>把一个码位的 NFKC 形态追加进分解序列。</summary>
    /// <param name="target">分解序列。</param>
    /// <param name="codePoint">码位。</param>
    private static void MapInto(List<int> target, int codePoint)
    {
        if (TrySingle(codePoint, out var mapped))
        {
            target.Add(mapped);
            return;
        }

        var multiIndex = MultiIndex(codePoint);
        if (multiIndex < 0)
        {
            target.Add(codePoint);
            return;
        }

        foreach (var unit in NfkcTables.MultiValues[multiIndex])
        {
            target.Add(unit);
        }
    }

    /// <summary>单码位映射（连续段 ＋ 常量增量）。</summary>
    /// <param name="codePoint">码位。</param>
    /// <param name="mapped">映射结果。</param>
    /// <returns>命中为真。</returns>
    private static bool TrySingle(int codePoint, out int mapped)
    {
        var ranges = NfkcTables.SingleRanges;
        var low = 0;
        var high = (ranges.Length / 3) - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var start = ranges[middle * 3];
            var end = ranges[(middle * 3) + 1];
            if (codePoint < start)
            {
                high = middle - 1;
                continue;
            }

            if (codePoint > end)
            {
                low = middle + 1;
                continue;
            }

            mapped = codePoint + ranges[(middle * 3) + 2];
            return true;
        }

        mapped = 0;
        return false;
    }

    /// <summary>多码位展开的下标。</summary>
    /// <param name="codePoint">码位。</param>
    /// <returns>下标；未命中是 <c>-1</c>。</returns>
    private static int MultiIndex(int codePoint)
    {
        var keys = NfkcTables.MultiKeys;
        var low = 0;
        var high = keys.Length - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var key = keys[middle];
            if (codePoint < key)
            {
                high = middle - 1;
                continue;
            }

            if (codePoint > key)
            {
                low = middle + 1;
                continue;
            }

            return middle;
        }

        return -1;
    }

    /// <summary>从左到右把相邻的规范合成对合起来。</summary>
    /// <param name="decomposed">分解后的码位序列。</param>
    /// <returns>归一后的文本。</returns>
    private static string Compose(List<int> decomposed)
    {
        var composed = new StringBuilder(decomposed.Count);
        var last = -1;
        var lastLength = 0;
        foreach (var codePoint in decomposed)
        {
            if (last >= 0 && TryComposite(last, codePoint, out var composite))
            {
                composed.Length -= lastLength;
                last = composite;
                lastLength = Append(composed, composite);
                continue;
            }

            last = codePoint;
            lastLength = Append(composed, codePoint);
        }

        return composed.ToString();
    }

    /// <summary>把一个码位写进缓冲区，返回写了几个 code unit。</summary>
    /// <param name="target">缓冲区。</param>
    /// <param name="codePoint">码位。</param>
    /// <returns>写入的 code unit 数。</returns>
    /// <remarks>
    /// 孤立代理走 <see cref="char.ConvertFromUtf32(int)"/> 会抛（它要求非代理码位），
    /// 而这条路径上孤立代理是**合法输入**——原样写一个 code unit 就行。
    /// </remarks>
    private static int Append(StringBuilder target, int codePoint)
    {
        if (codePoint is >= 0xD800 and <= 0xDFFF)
        {
            target.Append((char)codePoint);
            return 1;
        }

        if (codePoint <= 0xFFFF)
        {
            target.Append((char)codePoint);
            return 1;
        }

        target.Append(char.ConvertFromUtf32(codePoint));
        return 2;
    }

    /// <summary>两个码位能不能合成一个（Hangul 走算术，其余查表）。</summary>
    /// <param name="first">前一个码位。</param>
    /// <param name="second">后一个码位。</param>
    /// <param name="composite">合成结果。</param>
    /// <returns>能合成为真。</returns>
    private static bool TryComposite(int first, int second, out int composite)
    {
        // Hangul：L ＋ V → LV，LV ＋ T → LVT（Unicode 3.12 的算法式合成）。
        if (first is >= LBase and < LBase + LCount && second is >= VBase and < VBase + VCount)
        {
            composite = SBase + (((first - LBase) * VCount) + (second - VBase)) * TCount;
            return true;
        }

        if ((first - SBase) is >= 0 and < SCount && (first - SBase) % TCount == 0
            && second is > TBase and < TBase + TCount)
        {
            composite = first + (second - TBase);
            return true;
        }

        var firsts = NfkcTables.PairFirst;
        var seconds = NfkcTables.PairSecond;
        var low = 0;
        var high = firsts.Length - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var firstKey = firsts[middle];
            var secondKey = seconds[middle];
            var order = firstKey != first ? first.CompareTo(firstKey) : second.CompareTo(secondKey);
            if (order < 0)
            {
                high = middle - 1;
                continue;
            }

            if (order > 0)
            {
                low = middle + 1;
                continue;
            }

            composite = NfkcTables.PairValue[middle];
            return true;
        }

        composite = 0;
        return false;
    }
}
