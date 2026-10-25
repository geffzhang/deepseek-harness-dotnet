namespace Dsh.Cosmokit.Tests;

/// <summary>JS 数字落地格式（ECMA-262 的 Number::toString）。</summary>
/// <remarks>
/// <para>
/// 这个格式化器原本长在 <c>Dsh.Schema.JsValue</c> 上，B1.4 搬到 <see cref="JsNumbers"/>。
/// 搬家的理由不是整洁，是**第二个消费者出现了而它不该引 <c>Dsh.Schema</c>**。
/// 于是这些测试的意义有两层：钉住 ECMA-262 的边界，以及钉住"搬家没有改变字节"
/// ——后者由 <c>Dsh.Schema.Tests</c> 的 71 条原样绿来证。
/// </para>
/// <para>
/// <b>每一条都写上了 "JS 给的是什么"。</b> 因为这些断言一旦写错，实现与测试会一起错，
/// 而错的形状恰好是".NET 也这么写"——那种错误只能靠"JS 确实不是这样"来发现。
/// </para>
/// </remarks>
public sealed class JsNumbersTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(1, "1")]
    [InlineData(-1, "-1")]
    [InlineData(500, "500")]
    [InlineData(11_000, "11000")]
    [InlineData(1.5, "1.5")]
    [InlineData(-0.5, "-0.5")]
    public void Format_WritesShortestRoundTripForm(double value, string expected) =>
        Assert.Equal(expected, JsNumbers.Format(value));

    /// <summary>
    /// 小数的分界线是 <c>1e-6</c>：`1e-7` 走指数写法，`1e-6` 仍走 <c>0.000001</c>。
    /// .NET 的 <c>"R"</c> 在这个区间一律给 <c>1E-07</c>，所以这条是搬家时最容易漏的边界。
    /// </summary>
    [Theory]
    [InlineData(1e-5, "0.00001")]
    [InlineData(1e-6, "0.000001")]
    [InlineData(1e-7, "1e-7")]
    [InlineData(1.23e-7, "1.23e-7")]
    public void Format_UsesFixedNotationOnlyDownTo1eMinus6(double value, string expected) =>
        Assert.Equal(expected, JsNumbers.Format(value));

    /// <summary>大数的分界线是 <c>1e21</c>：`1e20` 仍写成整数，`1e21` 走指数。</summary>
    [Theory]
    [InlineData(1e20, "100000000000000000000")]
    [InlineData(1e21, "1e+21")]
    [InlineData(1.5e21, "1.5e+21")]
    public void Format_LeavesFixedNotationAt1e21(double value, string expected) =>
        Assert.Equal(expected, JsNumbers.Format(value));

    /// <summary>指数部分**不带前导零**，正指数带 <c>+</c>。C# 的 <c>"R"</c> 两种都做错。</summary>
    [Fact]
    public void Format_NeverPadsTheExponent()
    {
        Assert.Equal("1e+21", JsNumbers.Format(1e21));
        Assert.Equal("1.5e-9", JsNumbers.Format(1.5e-9));
    }

    /// <summary>非有限值在这里是那三个 JS 词；写 <c>null</c> 是序列化器的规则，不是格式化器的。</summary>
    [Fact]
    public void Format_NamesTheThreeNonFiniteValues()
    {
        Assert.Equal("NaN", JsNumbers.Format(double.NaN));
        Assert.Equal("Infinity", JsNumbers.Format(double.PositiveInfinity));
        Assert.Equal("-Infinity", JsNumbers.Format(double.NegativeInfinity));
    }

    /// <summary><c>String(-0)</c> 是 <c>"0"</c>：负零的符号在 JS 里被丢掉。</summary>
    [Fact]
    public void Format_DropsTheNegativeZeroSign()
    {
        Assert.Equal("0", JsNumbers.Format(-0d));
    }

    /// <summary>
    /// C# 的 <c>double.ToString("R")</c> 与 JS 的差别正是这个类存在的理由。
    /// 这条不测实现，测的是"我们确实没有直接用它"——一旦有人图省事改成
    /// <c>value.ToString(CultureInfo.InvariantCulture)</c>，上面几条会红而这条会先给出原因。
    /// </summary>
    [Fact]
    public void Format_DiffersFromDotNetRoundTripOnSmallMagnitudes()
    {
        Assert.Equal("1E-05", (1e-5).ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("0.00001", JsNumbers.Format(1e-5));
    }
}
