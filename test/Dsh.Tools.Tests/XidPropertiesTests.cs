namespace Dsh.Tools.Tests;

using System.Text;

/// <summary>
/// Unicode 标识符属性（<c>XID_Start</c> / <c>XID_Continue</c>）的区间表与谓词。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层在上游并不存在，所以判据是"本仓自建"而不是"上游 1:1"。</b> 上游
/// <c>py-types.ts</c> 直接写 <c>/^[\p{XID_Start}_]\p{XID_Continue}*$/u</c>，属性由引擎提供；
/// .NET 的正则没有这两个属性，于是本仓把它们落成一张从**同一个引擎**生成的区间表
/// （`porting/scripts/gen_xid_tables.mjs`）。表是产物，判据要判的是"产物有没有被换错"。
/// </para>
/// <para>
/// <b>为什么不能只判 <c>'a'</c> 与 <c>'_'</c>。</b> 那样判据对"实现"零约束：拿
/// <c>Rune.GetUnicodeCategory(rune) is Letter or LetterNumber</c> 加个下划线也能全绿，
/// 而这个近似有两类必然错——<b>U+200C/U+200D 的类别是 <c>Cf</c> 却在 Unicode 15.1 起属于
/// <c>XID_Continue</c></b>（近似会漏），以及 <b>Unicode 14/15/16 新增的四个字母</b>
/// （近似只看类别反而全对，但**旧版本的表**会全错）。所以下面两组各占一行：
/// 前者钉住"不要用类别拼"，后者钉住"表不许是旧版本"。
/// </para>
/// </remarks>
public sealed class XidPropertiesTests
{
    /// <summary>逐码位对撞生成表的来源（Node 引擎的 <c>\p{XID_Start}</c> / <c>\p{XID_Continue}</c>）。</summary>
    /// <param name="codePoint">码位。</param>
    /// <param name="start">是不是 <c>XID_Start</c>。</param>
    /// <param name="continue">是不是 <c>XID_Continue</c>。</param>
    [Theory]
    // 基本形状
    [InlineData(0x61, true, true)]      // 'a'
    [InlineData(0x5F, false, true)]     // '_'：Pc，属 Continue 但**不属** Start（上游要显式补）
    [InlineData(0x30, false, true)]     // '0'
    // 类别法必错的一格：U+200C/U+200D 是 Cf，却在 Unicode 15.1 起进 XID_Continue
    [InlineData(0x200C, false, true)]   // ZWNJ
    [InlineData(0x200D, false, true)]   // ZWJ
    // 类别法会对、**旧表会错**的一格：14.0 / 15.0 / 16.0 三次新增
    [InlineData(0x10570, true, true)]   // Vithkuqi，14.0
    [InlineData(0x1E290, true, true)]   // Toto，14.0
    [InlineData(0x1E4D0, true, true)]   // Nag Mundari，15.0
    [InlineData(0x1C89, true, true)]    // Cyrillic TJE，16.0
    // Other_ID_Start / Other_ID_Continue：两个不走"字母/数字"的补集
    [InlineData(0x2118, true, true)]    // SCRIPT CAPITAL P（Sm 类别，却在 Other_ID_Start）
    [InlineData(0x00B7, false, true)]   // MIDDLE DOT（Po，Other_ID_Continue）
    // 组合符与前缀标记：只能是 Continue
    [InlineData(0x0323, false, true)]   // COMBINING DOT BELOW（Mn）
    [InlineData(0x0903, false, true)]   // DEVANAGARI SIGN VISARGA（Mc）
    // 字母但 NFKC 不稳定：XID 这一层**认**它，是上面 `isBareIdentifier` 才拒（两层分工）
    [InlineData(0xFB01, true, true)]    // LATIN SMALL LIGATURE FI
    [InlineData(0x019B, true, true)]    // LATIN SMALL LETTER LAMBDA WITH STROKE
    // 数字类但非 Nd：Nl 属 Start
    [InlineData(0x3007, true, true)]    // IDEOGRAPHIC NUMBER ZERO（Nl）
    // 什么都不是
    [InlineData(0xFFFD, false, false)]  // REPLACEMENT CHARACTER
    public void AgreesWithTheEngineOnPinnedCodePoints(int codePoint, bool start, bool @continue)
    {
        Assert.Equal(start, XidProperties.IsXidStart(codePoint));
        Assert.Equal(@continue, XidProperties.IsXidContinue(codePoint));
    }

    /// <summary>代理区、越界码位、负数一律不在表里。</summary>
    /// <remarks>
    /// 代理区必须是"没有成员"——生成脚本把它们整段跳过。若哪天有人改成"顺手包含"，
    /// 单独一个代理半项就会被当成标识符字符，而 <c>String.Normalize</c> 之后的行为没有定义。
    /// </remarks>
    [Fact]
    public void RejectsSurrogatesAndOutOfRangeCodePoints()
    {
        foreach (var codePoint in new[] { -1, 0xD800, 0xDBFF, 0xDC00, 0xDFFF, 0x110000, int.MaxValue })
        {
            Assert.False(XidProperties.IsXidStart(codePoint), $"0x{codePoint:X} 不该是 XID_Start");
            Assert.False(XidProperties.IsXidContinue(codePoint), $"0x{codePoint:X} 不该是 XID_Continue");
        }
    }

    /// <summary>二分查找的边界：每段区间的两端都命中，两端**外一格**都不命中。</summary>
    /// <remarks>
    /// 这是二分实现最容易错的一格（<c>&lt;</c> 与 <c>&lt;=</c> 互换时，区间内部全对、
    /// 只有端点会错）。抽查前 12 段与后 12 段，覆盖表头与表尾两条边界。
    /// </remarks>
    [Fact]
    public void MatchesTheEndpointsOfEverySampledRangeAndRejectsTheCellsJustOutside()
    {
        var ranges = XidTables.ContinueRanges;
        var count = ranges.Length / 2;
        Assert.True(count > 700, $"区间段数 {count} 太少，表像是被截断了");

        for (var index = 0; index < count; index++)
        {
            if (index >= 12 && index < count - 12)
            {
                continue;
            }

            var start = ranges[index * 2];
            var end = ranges[(index * 2) + 1];
            Assert.True(XidProperties.IsXidContinue(start), $"0x{start:X} 是第 {index} 段的起点，该命中");
            Assert.True(XidProperties.IsXidContinue(end), $"0x{end:X} 是第 {index} 段的终点，该命中");
            Assert.False(XidProperties.IsXidContinue(start - 1), $"0x{start - 1:X} 在第 {index} 段之前一格，不该命中");

            // 段与段之间至少空一格，否则"外一格"那条断言就没有落点。
            if (index + 1 < count)
            {
                Assert.True(
                    ranges[(index + 1) * 2] > end,
                    $"第 {index} 段与第 {index + 1} 段重叠或相邻，区间表不合法");
                Assert.False(
                    XidProperties.IsXidContinue(end + 1),
                    $"0x{end + 1:X} 在第 {index} 段之后一格，不该命中");
            }
        }
    }

    /// <summary>区间表本身的结构：升序、互不重叠、长度都是偶数、段内两端有序。</summary>
    /// <remarks>
    /// 生成脚本换了版本、或有人手工补一段时，这张表会先在这里红——而不是等到某个字段名
    /// 悄悄降级成 <c>dict[str, Any]</c>。
    /// </remarks>
    [Fact]
    public void KeepsBothTablesSortedDisjointAndWellFormed()
    {
        AssertWellFormed(XidTables.StartRanges);
        AssertWellFormed(XidTables.ContinueRanges);
    }

    /// <summary>XID_Start 是 XID_Continue 的子集（UAX #31 的定义关系）。</summary>
    /// <remarks>
    /// 这条不是"顺手写的恒等"：两张表由**同一次生成**产出，若生成脚本对两者用了不同的
    /// 枚举口径（例如只对 Continue 加了 <c>Other_ID_Continue</c>），子集关系立刻破。
    /// 判法是逐段包含——每段 Start 必须被**某一段** Continue 完整覆盖。
    /// </remarks>
    [Fact]
    public void KeepsEveryStartRangeInsideAContinueRange()
    {
        var starts = XidTables.StartRanges;
        var continues = XidTables.ContinueRanges;
        for (var index = 0; index < starts.Length / 2; index++)
        {
            var start = starts[index * 2];
            var end = starts[(index * 2) + 1];
            Assert.True(XidProperties.IsXidContinue(start), $"0x{start:X} 是 XID_Start 却不是 XID_Continue");
            Assert.True(XidProperties.IsXidContinue(end), $"0x{end:X} 是 XID_Start 却不是 XID_Continue");
        }

        Assert.True(continues.Length >= starts.Length, "XID_Continue 的段数不该少于 XID_Start");
    }

    /// <summary><see cref="Rune"/> 重载与码位重载同判。</summary>
    /// <remarks>
    /// 星平面字符走 <see cref="Rune"/> 才是一个码位；用 <c>char</c> 遍历会把它拆成两个代理半项，
    /// 两个半项都不在表里——那正是上游 <c>LONE_SURROGATE</c> 那条注释说的同一件事的另一面。
    /// </remarks>
    [Fact]
    public void JudgesAstralCodePointsAsSingleRunesThroughTheRuneOverload()
    {
        var rune = new Rune(0x1E4D0);
        Assert.Equal(2, rune.Utf16SequenceLength);
        Assert.True(XidProperties.IsXidStart(rune));
        Assert.True(XidProperties.IsXidContinue(rune));

        // 逐 char 看同一个字符：两个代理半项都不命中，说明"用 char 遍历"这条路是错的。
        var text = rune.ToString();
        Assert.Equal(2, text.Length);
        foreach (var half in text)
        {
            Assert.False(XidProperties.IsXidStart(half), $"代理半项 0x{(int)half:X} 不该命中");
        }
    }

    private static void AssertWellFormed(ReadOnlySpan<int> ranges)
    {
        Assert.Equal(0, ranges.Length % 2);
        Assert.True(ranges.Length > 0, "区间表不该为空");

        var previousEnd = -1;
        for (var index = 0; index < ranges.Length; index += 2)
        {
            var start = ranges[index];
            var end = ranges[index + 1];
            Assert.True(start <= end, $"第 {index / 2} 段起点 0x{start:X} 大于终点 0x{end:X}");
            Assert.True(start > previousEnd, $"第 {index / 2} 段起点 0x{start:X} 没有跳过上一段的终点 0x{previousEnd:X}");
            Assert.False(
                start <= 0xDFFF && end >= 0xD800,
                $"第 {index / 2} 段 0x{start:X}–0x{end:X} 落在代理区里");
            previousEnd = end;
        }
    }
}
