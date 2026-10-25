namespace Dsh.Ai.Retry.Tests;

/// <summary>退避计算：运算顺序与采样次数。</summary>
/// <remarks>
/// <para>
/// <b>三条期望值是从上游测试抄来的，不是我算出来的。</b> 上游 <c>retry.spec.ts</c> 用
/// <c>initialDelayMs: 500</c> / <c>maxDelayMs: 10_000</c> / <c>jitterRatio: 0.1</c> 与采样
/// <c>[0, 1]</c>，断言第一次 <c>450</c>、第二次 <c>1_100</c>；另一条用
/// <c>initialDelayMs: 1 / maxDelayMs: 1 / jitterRatio: 1</c> 与采样 <c>0</c> 断言 <c>0</c>。
/// 抄这些值而不是重新推导，是因为"我按公式算了一遍"只能证明我算得和上周的自己一致。
/// </para>
/// <para>
/// 其余几条是本仓补的边界：<c>maxDelayMs</c> 夹逼、指数上限、以及**采样次数**
/// （有界 <c>Retry-After</c> 命中时不采样）。
/// </para>
/// </remarks>
public sealed class RetryBackoffTests
{
    /// <summary>上游：有界指数退避 + 抖动，两次分别 450 与 1,100。</summary>
    [Fact]
    public void LocalDelay_MatchesUpstreamBoundedJitterSequence()
    {
        var policy = Fixtures.Normal(backoff: Fixtures.Backoff(jitterRatio: 0.1));
        var random = new Fixtures.RandomScript(0, 1);

        Assert.Equal(450d, RetryBackoff.LocalDelay(policy, 1, random.Next));
        Assert.Equal(1_100d, RetryBackoff.LocalDelay(policy, 2, random.Next));
        Assert.Equal(2, random.Calls);
    }

    /// <summary>上游：抖动把延时压到零时，零是合法值而不是"没有值"。</summary>
    [Fact]
    public void LocalDelay_AcceptsTheZeroLowerBound()
    {
        var policy = Fixtures.Normal(backoff: Fixtures.Backoff(1, 1, 1));

        Assert.Equal(0d, RetryBackoff.LocalDelay(policy, 1, () => 0));
    }

    /// <summary>上游：<c>always</c> 收到超上限的 Retry-After 时改走本地退避，得 3。</summary>
    [Fact]
    public void LocalDelay_ProducesTheAlwaysModeFallbackValue()
    {
        var policy = Fixtures.Always(Fixtures.Backoff(2, 4, 0.5));

        Assert.Equal(3d, RetryBackoff.LocalDelay(policy, 1, () => 1));
    }

    /// <summary>指数增长最终被 <c>maxDelayMs</c> 夹住，而不是一路涨到溢出。</summary>
    [Fact]
    public void LocalDelay_ClampsExponentialGrowthAtMaxDelay()
    {
        var policy = Fixtures.Normal(backoff: Fixtures.Backoff(500, 600, 0));

        Assert.Equal(600d, RetryBackoff.LocalDelay(policy, 5, () => 0.5));
    }

    /// <summary>
    /// 指数上限 1024：<c>2 ** 1024</c> 在 JS 里是 <see cref="double.PositiveInfinity"/>，
    /// 乘上 <c>initialDelayMs</c> 仍是无穷，最后被 <c>maxDelayMs</c> 夹住。
    /// 少了这个上限，<c>Math.Pow</c> 会在极大 <c>retry</c> 上给出无穷并一路传下去。
    /// </summary>
    [Fact]
    public void LocalDelay_StaysFiniteAtAbsurdRetryCounts()
    {
        var policy = Fixtures.Normal(backoff: Fixtures.Backoff(500, 10_000, 0));

        Assert.Equal(10_000d, RetryBackoff.LocalDelay(policy, long.MaxValue, () => 0.5));
        Assert.Equal(10_000d, RetryBackoff.LocalDelay(policy, 1024, () => 0.5));
    }

    /// <summary>采样函数每次调用只取一个值：多取一次会让整条序列错位。</summary>
    [Fact]
    public void LocalDelay_SamplesExactlyOncePerCall()
    {
        var policy = Fixtures.Normal(backoff: Fixtures.Backoff(jitterRatio: 0.5));
        var random = new Fixtures.RandomScript(0.25);

        RetryBackoff.LocalDelay(policy, 1, random.Next);
        RetryBackoff.LocalDelay(policy, 2, random.Next);

        Assert.Equal(2, random.Calls);
    }
}
