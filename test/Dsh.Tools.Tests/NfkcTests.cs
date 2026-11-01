namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="Nfkc"/> 的判据。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层为什么要有自己的判据。</b> 本仓开着 <c>InvariantGlobalization</c>，
/// <c>string.Normalize</c> 在那儿是空操作——所以"NFKC 到底做了什么"完全由
/// <c>Nfkc</c> ＋ 三张生成表决定，没有任何 BCL 兜底。它承重的地方在三处：
/// <c>IsBareIdentifier</c> 的"稳定性"、<c>camelCase</c> 的拼接归一、<c>childClassName</c>
/// 的接缝归一。这里判的是那张表**本身**——从渲染器反推会分不清是表错还是渲染错
/// （与 <see cref="XidPropertiesTests"/> 同一个理由）。
/// </para>
/// <para>
/// <b>⚠️ 一条已知分歧在这里被钉住</b>（<c>C281</c>）：真正的 NFKC 会按组合类（ccc）排序
/// 同一基字上的组合记号，这里按书写顺序直接合成。那条判据钉的是"现在的行为是什么"，
/// 不是"这样对"——它存在的意义是让日后有人补上 ccc 排序时**这条会红**，
/// 从而必须连同登记一起改。
/// </para>
/// </remarks>
public sealed class NfkcTests
{
    /// <summary>纯 ASCII 原样返回（NFKC 在 ASCII 上是恒等）。</summary>
    /// <remarks>
    /// 这是全仓最常见的一格：工具名、字段名绝大多数是 ASCII。判据覆盖整个 ASCII 区
    /// 而不是挑几个字母——挑字母会让一个"只放行字母数字"的近似实现也是绿的。
    /// </remarks>
    [Fact]
    public void LeavesEveryAsciiCharacterAlone()
    {
        for (var code = 0; code < 0x80; code++)
        {
            var text = ((char)code).ToString();
            Assert.Equal(text, Nfkc.Apply(text));
        }

        Assert.Equal("my-mcp.tool", Nfkc.Apply("my-mcp.tool"));
    }

    /// <summary>兼容分解：连字与全角、CJK 兼容表意文字都换回规范形态。</summary>
    [Fact]
    public void ExpandsCompatibilityDecompositions()
    {
        Assert.Equal("field", Nfkc.Apply("\uFB01eld"));
        Assert.Equal("A", Nfkc.Apply("\uFF21"));
        Assert.Equal("\u8C48", Nfkc.Apply("\uF900"));
    }

    /// <summary>跨边界合成：基字 ＋ 后面的组合记号。</summary>
    /// <remarks>
    /// <c>Tool</c> ＋ U+0301 会合成成 <c>Tooĺ</c>——这正是 <c>camelCase</c> 补前缀之后那道
    /// 接缝，只归一"被前缀的那部分"就会漏掉它。
    /// </remarks>
    [Fact]
    public void ComposesABaseWithAFollowingMarkAcrossTheBoundary()
    {
        Assert.Equal("Too\u013A", Nfkc.Apply("Tool\u0301"));
        Assert.Equal("\u00E9", Nfkc.Apply("e\u0301"));
    }

    /// <summary>Hangul 走算术合成：L＋V 出 LV 音节，再＋T 出 LVT。</summary>
    [Fact]
    public void ComposesHangulJamo()
    {
        Assert.Equal("\uAC00", Nfkc.Apply("\u1100\u1161"));
        Assert.Equal("\uAC01", Nfkc.Apply("\u1100\u1161\u11A8"));
        Assert.Equal("\uAC01", Nfkc.Apply("\uAC00\u11A8"));
    }

    /// <summary>合不成的地方保持原样（LV 音节 ＋ L jamo 不合成）。</summary>
    /// <remarks>
    /// 这条是"归一不是见东西就合"的正对照：没有它，一个"无脑把相邻码位相加"的实现
    /// 也能过上面那条 Hangul 判据。
    /// </remarks>
    [Fact]
    public void KeepsPairsThatDoNotCompose()
    {
        Assert.Equal("\uAC00\u1100", Nfkc.Apply("\uAC00\u1100"));
        Assert.Equal("ab", Nfkc.Apply("ab"));
    }

    /// <summary>孤立代理原样通过，绝不换成 U+FFFD。</summary>
    /// <remarks>
    /// <see cref="string.EnumerateRunes"/> 会把未成对代理换成替换字符，而工具名与描述里
    /// 允许出现孤立代理（线上的 <c>"\ud800"</c> 转义解出来就是它）。换掉之后
    /// <c>DescribeText</c> 那一路的转义判据会被"已经变成另一个字符"掩盖。
    /// </remarks>
    [Fact]
    public void PassesLoneSurrogatesThrough()
    {
        Assert.Equal("\uD800", Nfkc.Apply("\uD800"));
        Assert.Equal("a\uDC00b", Nfkc.Apply("a\uDC00b"));
    }

    /// <summary>⚠️ 不按 ccc 排序：同一基字上乱序的组合记号原样留着（<c>C281</c>）。</summary>
    /// <remarks>
    /// 真正的 NFKC 会把 U+0301（ccc 230）与 U+0316（ccc 220）按组合类排好再合成；
    /// 这里按书写顺序处理，于是两者都不动、也不合成。判据钉的是**当前行为**：
    /// 日后补上 ccc 排序时它会红，而那正是必须同时改登记的时刻。
    /// </remarks>
    [Fact]
    public void DoesNotReorderCombiningMarksWithinOneBase()
    {
        Assert.Equal("a\u0316\u0301", Nfkc.Apply("a\u0316\u0301"));
    }

    /// <summary>三张表的结构：升序、段不重叠、合成对按键有序。</summary>
    /// <remarks>
    /// 查表全是二分，而**没排好的数组上二分会给出"没命中"**——症状是"某个字符没归一"，
    /// 离原因很远（本片就踩过一次：合成对按合成结果序发出去，症状是某个组合记号不合）。
    /// 所以排序本身要有一条判据，而不是靠"跑起来看输出对不对"。
    /// </remarks>
    [Fact]
    public void EmitsTablesInAscendingOrder()
    {
        var ranges = NfkcTables.SingleRanges;
        Assert.Equal(0, ranges.Length % 3);
        for (var index = 3; index < ranges.Length; index += 3)
        {
            Assert.True(ranges[index] > ranges[index - 2], $"段 {index / 3} 的起点不大于上一段的终点");
        }

        var keys = NfkcTables.MultiKeys;
        for (var index = 1; index < keys.Length; index++)
        {
            Assert.True(keys[index] > keys[index - 1], $"多码位展开第 {index} 个键没有升序");
        }

        Assert.Equal(keys.Length, NfkcTables.MultiValues.Count);

        var firsts = NfkcTables.PairFirst;
        Assert.Equal(firsts.Length, NfkcTables.PairSecond.Length);
        Assert.Equal(firsts.Length, NfkcTables.PairValue.Length);
        for (var index = 1; index < firsts.Length; index++)
        {
            var previous = (firsts[index - 1], NfkcTables.PairSecond[index - 1]);
            var current = (firsts[index], NfkcTables.PairSecond[index]);
            Assert.True(
                current.Item1 > previous.Item1 || (current.Item1 == previous.Item1 && current.Item2 > previous.Item2),
                $"合成对第 {index} 个键没有升序");
        }
    }
}
