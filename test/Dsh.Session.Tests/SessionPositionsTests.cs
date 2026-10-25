namespace Dsh.Session.Tests;

/// <summary>日志位置品牌：非负安全整数，且 <c>-0</c> 被拒绝。</summary>
/// <remarks>
/// <para>
/// 上游 <c>sequence-types.spec.ts</c> 直接对五个值断言两种类型的拒绝：
/// <c>-1</c>、<c>-0</c>、<c>0.5</c>、<c>2^53</c>、<c>NaN</c>。
/// 这里逐条对上的同时，把 <c>-0</c> 一条单独写开——它的原因与其余四个不同
/// （其余是"不能当位置用"，它是"能当位置用但落盘后会变成另一个值"）。
/// </para>
/// </remarks>
public sealed class SessionPositionsTests
{
    [Fact]
    public void SeqAndOffsetAdmitNonNegativeSafeIntegers()
    {
        Assert.Equal(3, new SessionSeq(3).Value);
        Assert.Equal(4, new SessionLogOffset(4).Value);
        Assert.Equal(0, SessionLogOffset.Zero.Value);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(9_007_199_254_740_992d)]
    public void SeqRejectsValuesThatAreNotNonNegativeSafeIntegers(double value)
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => SessionSeq.FromJsonNumber(value));

        Assert.StartsWith(
            "SessionSeq must be a non-negative safe integer, got ",
            error.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0.5)]
    [InlineData(double.NaN)]
    [InlineData(9_007_199_254_740_992d)]
    public void OffsetRejectsValuesThatAreNotNonNegativeSafeIntegers(double value)
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => SessionLogOffset.FromJsonNumber(value));

        Assert.StartsWith(
            "SessionLogOffset must be a non-negative safe integer, got ",
            error.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>-0</c> 是**唯一**一个"看起来合法但必须拒绝"的输入：它满足
    /// <c>Number.isSafeInteger</c> 与 <c>&gt;= 0</c>，却会在序列化成 JSON 时变成 <c>0</c>。
    /// 放它进来就得到一个"内存里不等于自己落盘之后"的位置。
    /// </summary>
    [Fact]
    public void SeqRejectsNegativeZero()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionSeq.FromJsonNumber(-0d));
        Assert.Throws<ArgumentOutOfRangeException>(() => SessionLogOffset.FromJsonNumber(-0d));
    }

    /// <summary>
    /// 消息里的数字用 JS 的 <c>String(value)</c> 渲染：<c>-0</c> 印成 <c>0</c>，
    /// 于是那条消息读起来是自相矛盾的（"got 0"）。**上游就是这样**——
    /// 我们照抄，因为改掉它就等于把"谁的渲染规则"这件事悄悄换了一处。
    /// </summary>
    [Fact]
    public void NegativeZeroRendersAsZeroInTheMessage()
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => SessionSeq.FromJsonNumber(-0d));

        Assert.StartsWith(
            "SessionSeq must be a non-negative safe integer, got 0",
            error.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void SeqAcceptsTheLargestSafeInteger()
    {
        Assert.Equal(9_007_199_254_740_991, new SessionSeq(9_007_199_254_740_991).Value);
        Assert.Equal(9_007_199_254_740_991, SessionSeq.FromJsonNumber(9_007_199_254_740_991d).Value);
    }

    /// <summary>值相等按数值比，与来源（构造函数或 JSON 数字）无关。</summary>
    [Fact]
    public void SeqEqualityIgnoresTheConstructionPath()
    {
        Assert.Equal(new SessionSeq(7), SessionSeq.FromJsonNumber(7d));
        Assert.True(new SessionSeq(7) == SessionSeq.FromJsonNumber(7d));
    }

    [Fact]
    public void SeqComparesByValue()
    {
        Assert.True(new SessionSeq(2) < new SessionSeq(10));
        Assert.True(new SessionSeq(2) <= new SessionSeq(2));
        Assert.True(new SessionSeq(10) > new SessionSeq(9));
    }
}
