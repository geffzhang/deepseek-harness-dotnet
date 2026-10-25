namespace Dsh.Ai.Retry.Tests;

using Dsh.Ai;

/// <summary>夹具：上游测试里那几个策略形状的直译。</summary>
/// <remarks>
/// 参数值与上游 <c>retry.spec.ts</c> 的 <c>normalConfig()</c> / <c>alwaysConfig()</c>
/// 完全一致（<c>initialDelayMs: 500</c> / <c>maxDelayMs: 10_000</c> / <c>jitterRatio: 0</c>），
/// 因为那几条期望值（450、1,100、3、2,000）都是从这组参数算出来的——
/// 换一组参数再抄期望值，就等于自己重算一遍并把自己的算式当成证据。
/// </remarks>
internal static class Fixtures
{
    public static ResolvedRetryBackoff Backoff(
        double initialDelayMs = 500,
        double maxDelayMs = 10_000,
        double jitterRatio = 0) =>
        new(initialDelayMs, maxDelayMs, jitterRatio);

    public static ResolvedNormalRetryPolicy Normal(
        long maxRetries = 2,
        IReadOnlyList<string>? codes = null,
        ResolvedRetryBackoff? backoff = null) =>
        new()
        {
            MaxRetries = maxRetries,
            RetryableCodes = codes ?? RetryPolicies.DefaultRetryableCodes,
            Backoff = backoff ?? Backoff(),
        };

    public static ResolvedAlwaysRetryPolicy Always(ResolvedRetryBackoff? backoff = null) =>
        new() { Backoff = backoff ?? Backoff() };

    public static LlmFailure Failure(string code = "SERVER", double? retryAfterMs = null) =>
        new("boom", code, ProviderRetryAfterMs: retryAfterMs);

    /// <summary>一个按脚本给出采样的采样器，并记录被调了几次。</summary>
    internal sealed class RandomScript
    {
        private readonly Queue<double> _samples;

        public RandomScript(params double[] samples)
        {
            _samples = new Queue<double>(samples);
        }

        /// <summary>脚本用尽之后的返回值；默认 0.5。</summary>
        /// <remarks>
        /// <b>不做成构造参数。</b> 曾经有一个 <c>(double fallback, params double[] samples)</c>
        /// 的重载，于是 <c>new RandomScript(0, 1)</c> 绑定到"fallback=0、样本=[1]"而不是
        /// "样本 [0, 1]"——一条本该验 450 的断言算出了 550。重载解析在 params 上就是会这样。
        /// </remarks>
        public double Fallback { get; init; } = 0.5;

        public int Calls { get; private set; }

        public double Next()
        {
            Calls++;
            return _samples.Count > 0 ? _samples.Dequeue() : Fallback;
        }
    }

    /// <summary>下游监听器：记录被问了几次，按脚本给结论。</summary>
    internal sealed class Downstream
    {
        private readonly Queue<object> _answers;

        public Downstream(params object[] answers)
        {
            _answers = new Queue<object>(answers);
        }

        public int Calls { get; private set; }

        public static Exception Throw(Exception error) => error;

        public Task<RetryOutcome> Invoke()
        {
            Calls++;
            var answer = _answers.Count > 0 ? _answers.Dequeue() : RetryOutcome.Next;
            return answer switch
            {
                Exception error => throw error,
                RetryOutcome outcome => Task.FromResult(outcome),
                _ => throw new InvalidOperationException("unknown scripted answer"),
            };
        }
    }
}
