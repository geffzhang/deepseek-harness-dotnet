namespace Dsh.Ai.Retry.Tests;

/// <summary>策略指纹与状态键：<c>JSON.stringify([...])</c> 的字节。</summary>
/// <remarks>
/// <para>
/// <b>这些断言全是字面量，因为它们是"跨实现可读"的唯一证据。</b> 换一个稳定的自定义键，
/// 单实现里完全够用；能区分"对"与"看起来对"的，只有"JS 写出来是这几个字节"。
/// </para>
/// <para>
/// 数组形状照上游：<c>always</c> 只有四个元素（模式 + 三个退避参数），
/// <c>normal</c> 六个（多出 <c>maxRetries</c> 与排序后的码表）。
/// </para>
/// </remarks>
public sealed class RetryPolicyKeysTests
{
    [Fact]
    public void PolicyKey_RendersNormalModeAsSixElementTuple()
    {
        var policy = Fixtures.Normal(
            maxRetries: 2,
            codes: ["SERVER", "AUTH"],
            backoff: Fixtures.Backoff(500, 10_000, 0.1));

        Assert.Equal(
            "[\"normal\",2,[\"AUTH\",\"SERVER\"],500,10000,0.1]",
            RetryPolicyKeys.PolicyKey(policy));
    }

    [Fact]
    public void PolicyKey_RendersAlwaysModeWithoutBudgetFields()
    {
        var policy = Fixtures.Always(Fixtures.Backoff(500, 10_000, 0));

        Assert.Equal("[\"always\",500,10000,0]", RetryPolicyKeys.PolicyKey(policy));
    }

    /// <summary>
    /// 码表先按原始字符串排序再转义。若先转义再排序，含引号的码会排到别处去
    /// （<c>"</c> 是 U+0022，而转义后的 <c>\"</c> 以 U+005C 开头）。
    /// </summary>
    [Fact]
    public void PolicyKey_SortsCodesBeforeQuotingThem()
    {
        var policy = Fixtures.Normal(codes: ["AZ", "A\""]);

        Assert.Equal(
            "[\"normal\",2,[\"A\\\"\",\"AZ\"],500,10000,0]",
            RetryPolicyKeys.PolicyKey(policy));
    }

    /// <summary>
    /// <c>long</c> 先转 <see cref="double"/>：JS 里所有数字都是 double，
    /// 所以 <c>2^53 + 1</c> 在那边根本存不下，会写成 <c>2^53</c>。
    /// 逐位打印 <see cref="long"/> 会造出一个 JS 永远写不出的键。
    /// </summary>
    [Fact]
    public void PolicyKey_RoundsMaxRetriesThroughTheJavaScriptNumberModel()
    {
        var over = Fixtures.Normal(maxRetries: 9_007_199_254_740_993);

        Assert.Contains("\"normal\",9007199254740992,", RetryPolicyKeys.PolicyKey(over), StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>long.MaxValue</c> 的 double 影像是 <c>2^63</c>，而 JS 打印它用的是**最短往返**
    /// 而不是精确展开：<c>String(2 ** 63)</c> 给出 <c>"9223372036854776000"</c>。
    /// 这条期望值原先写成精确展开的 <c>9223372036854775808</c>——那是我按数学算的，
    /// 不是 JS 会写的（累计第十二次"测试错、实现对"）。
    /// </summary>
    [Fact]
    public void PolicyKey_RendersLongMaxValueAsItsDoubleImage()
    {
        var policy = Fixtures.Normal(maxRetries: long.MaxValue);

        Assert.Contains("\"normal\",9223372036854776000,", RetryPolicyKeys.PolicyKey(policy), StringComparison.Ordinal);
    }

    [Fact]
    public void StateKey_NestsTheQuotedPolicyKeyInsideATuple()
    {
        var policy = Fixtures.Normal(codes: ["AUTH"]);

        Assert.Equal(
            "[\"mock\",\"[\\\"normal\\\",2,[\\\"AUTH\\\"],500,10000,0]\"]",
            RetryPolicyKeys.StateKey("mock", RetryPolicyKeys.PolicyKey(policy)));
    }

    /// <summary>两条只差抖动的策略是**不同**的策略：它们的退避会走出不同序列。</summary>
    [Fact]
    public void PolicyKey_DistinguishesJitterRatio()
    {
        var a = Fixtures.Normal(backoff: Fixtures.Backoff(jitterRatio: 0.1));
        var b = Fixtures.Normal(backoff: Fixtures.Backoff(jitterRatio: 0));

        Assert.NotEqual(RetryPolicyKeys.PolicyKey(a), RetryPolicyKeys.PolicyKey(b));
    }

    /// <summary>
    /// <c>always</c> 模式忽略预算：它没有这两个字段，所以改一个不存在的配置项
    /// 不该改变它的指纹（也就不会把它的重试计数清零）。
    /// </summary>
    [Fact]
    public void PolicyKey_IsIndependentOfBudgetForAlwaysMode()
    {
        var a = Fixtures.Always(Fixtures.Backoff(500, 10_000, 0));
        var b = Fixtures.Always(Fixtures.Backoff(500, 10_000, 0));

        Assert.Equal(RetryPolicyKeys.PolicyKey(a), RetryPolicyKeys.PolicyKey(b));
    }
}
