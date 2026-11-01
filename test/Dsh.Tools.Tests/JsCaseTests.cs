namespace Dsh.Tools.Tests;

/// <summary>
/// <see cref="JsCase"/> 的判据：JS 的 <c>toUpperCase</c> 在**一个 code unit** 上的行为。
/// </summary>
/// <remarks>
/// <b>为什么值得单独判。</b> .NET 只有**简单**大小写映射（1 码位对 1 码位），JS 的是**全量**
/// 映射（<c>ß</c> → <c>SS</c>），所以这条路只能走自带表。表出错的症状很轻——一个类名多一个
/// 或少一个字母，输出照样是合法 Python——所以它需要判据，而不是靠"渲染看起来对"。
/// </remarks>
public sealed class JsCaseTests
{
    /// <summary>多字符展开：长度会变。</summary>
    /// <remarks>
    /// <c>ß</c> → <c>SS</c>、<c>ﬁ</c> → <c>FI</c>。后者正是上游 <c>py-types.spec.ts</c> 那条
    /// <c>ﬁnd → FIndArgs</c> 判据的依据；用 <c>char.ToUpperInvariant</c> 这两格都错。
    /// </remarks>
    [Fact]
    public void ExpandsMultiCharacterMappings()
    {
        Assert.Equal("SS", JsCase.ToUpper('\u00DF'));
        Assert.Equal("FI", JsCase.ToUpper('\uFB01'));
        Assert.Equal("FF", JsCase.ToUpper('\uFB00'));
    }

    /// <summary>单个映射、以及没有映射的字符。</summary>
    [Fact]
    public void MapsSingleCharactersAndLeavesTheRestAlone()
    {
        Assert.Equal("A", JsCase.ToUpper('a'));
        Assert.Equal("Z", JsCase.ToUpper('z'));
        Assert.Equal("1", JsCase.ToUpper('1'));
        Assert.Equal("\u0391", JsCase.ToUpper('\u03B1'));
    }

    /// <summary>单独一个代理原样返回（<c>charAt(0)</c> 取的是一个 code unit）。</summary>
    [Fact]
    public void LeavesLoneSurrogatesAlone()
    {
        Assert.Equal("\uD800", JsCase.ToUpper('\uD800'));
        Assert.Equal("\uDC00", JsCase.ToUpper('\uDC00'));
    }

    /// <summary>表里那几行"最近才有"的映射来自引擎，不是 BCL。</summary>
    /// <remarks>
    /// ƛ（U+019B）映射到 Ƛ（U+A7DC），两者都是 Unicode 16.0 才进来的。这一格曾经是本仓与
    /// 上游的**已知差异**（.NET 10 上映射为自身）；换成本表之后它判的不再是 BCL 的版本，
    /// 而是"这张表是引擎给的"。
    /// </remarks>
    [Fact]
    public void UsesTheEngineTableForRecentRows()
    {
        Assert.Equal("\uA7DC", JsCase.ToUpper('\u019B'));
    }

    /// <summary>段表升序且不重叠（查表是二分）。</summary>
    [Fact]
    public void EmitsRangesInAscendingOrder()
    {
        var ranges = JsCaseTables.SingleRanges;
        Assert.Equal(0, ranges.Length % 3);
        for (var index = 3; index < ranges.Length; index += 3)
        {
            Assert.True(ranges[index] > ranges[index - 2], $"段 {index / 3} 的起点不大于上一段的终点");
        }
    }
}
