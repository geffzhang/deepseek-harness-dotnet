namespace Dsh.Ai.Retry;

using Dsh.Ai;

/// <summary>退避计算（上游 <c>llm-retry/src/index.ts</c> 的 <c>localDelay</c>）。</summary>
/// <remarks>
/// <para>
/// <b>运算顺序就是行为。</b> 同一个公式换个括号，<c>500 × 0.9</c> 会从 <c>450</c>
/// 变成 <c>450.00000000000006</c>，而那个数字**会落进会话日志并显示给用户**。
/// 所以这里的每个括号都照抄上游，包括 <c>1 - ratio + 2 * ratio * random</c> 这个
/// 看起来可以化简成 <c>1 + ratio * (2 * random - 1)</c> 的形状——后者在
/// <c>random = 0.5</c> 时给出 <c>1</c> 而前者给出 <c>1.0000000000000002</c> 之类的值，
/// 两者在 <c>maxDelayMs</c> 边界上会分出不同的结果。
/// </para>
/// <para>
/// <b>指数上限 1024 是防止 <c>2 ** retry</c> 溢出成 <see cref="double.PositiveInfinity"/> 之后
/// 再乘出 <c>NaN</c>。</b> 上限本身照抄：<c>Math.min(retry - 1, 1024)</c>。
/// </para>
/// </remarks>
public static class RetryBackoff
{
    /// <summary>指数上限；照抄上游的 <c>Math.min(retry - 1, 1024)</c>。</summary>
    public const int MaxExponent = 1024;

    /// <summary>算出第 <paramref name="retry"/> 次重试的本地退避毫秒数。</summary>
    /// <param name="policy">已解析的重试策略。</param>
    /// <param name="retry">这是第几次重试（从 1 开始）。</param>
    /// <param name="random">零到一的随机采样函数；**每次调用取一次**。</param>
    /// <returns>毫秒数，已按 <c>maxDelayMs</c> 夹住。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="policy"/> 或 <paramref name="random"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>为什么收 <see cref="Func{TResult}"/> 而不是一个已采样的值。</b> "采样了几次"本身是
    /// 可观察行为：有界 <c>Retry-After</c> 命中时上游**不调用** <c>localDelay</c>，
    /// 于是不消耗随机数。测试用一个会记账的采样器就能把这条钉住；
    /// 换成"调用方先采样再传进来"，采样时机就散到调用方去了。
    /// </remarks>
    public static double LocalDelay(ResolvedRetryPolicy policy, long retry, Func<double> random)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(random);

        var backoff = policy.Backoff;
        var exponent = Math.Min(retry - 1, MaxExponent);
        var exponential = Math.Min(
            backoff.InitialDelayMs * Math.Pow(2, exponent),
            backoff.MaxDelayMs);
        var jitter = 1 - backoff.JitterRatio + (2 * backoff.JitterRatio * random());
        return Math.Min(exponential * jitter, backoff.MaxDelayMs);
    }
}
