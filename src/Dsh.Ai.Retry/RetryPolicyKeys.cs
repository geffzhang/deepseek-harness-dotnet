namespace Dsh.Ai.Retry;

using System.Text;
using Dsh.Ai;
using Dsh.Cosmokit;

/// <summary>策略指纹与状态键：两个 <c>JSON.stringify([...])</c> 的字节级复现。</summary>
/// <remarks>
/// <para>
/// <b>为什么要字节级复现，而不是"随便一个稳定的字符串"。</b> 这两个键进的是
/// **投影状态**（<c>llmRetry</c>，<c>stateVersion: 1</c>），而投影状态会随会话快照落盘。
/// 上游写下的快照被本仓读回来时（`N013` 那条迁移链的终局），键对不上就意味着
/// "重试预算被重置"——症状是重试次数比配置的多，而配置本身看起来是对的。
/// 一个稳定的自定义键在单实现里完全够用，它只是不能跨实现读。
/// </para>
/// <para>
/// <b>数字走 <see cref="JsNumbers.Format"/>。</b> <c>JSON.stringify(500)</c> 是 <c>"500"</c>，
/// <c>JSON.stringify(0.1)</c> 是 <c>"0.1"</c>；而 <c>Utf8JsonWriter</c> 对 <c>1e-5</c>
/// 会写 <c>1E-05</c>。用现成的 writer 就得为这一个差别在键里留下两种写法。
/// </para>
/// <para>
/// <b>码表先排序再转义。</b> 上游是 <c>[...codes].sort()</c>，JS 的默认排序按 UTF-16
/// 码元、对**原始字符串**比较；如果先转义（<c>"</c> → <c>\"</c>）再排序，
/// 含引号的码就会排到别处去。<see cref="StringComparer.Ordinal"/> 正是按码元比较。
/// </para>
/// </remarks>
public static class RetryPolicyKeys
{
    /// <summary>策略指纹：相同指纹的两条策略共用一个重试预算。</summary>
    /// <param name="policy">已解析的策略。</param>
    /// <returns>形如 <c>["normal",2,["AUTH"],500,10000,0.1]</c> 的 JSON 文本。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="policy"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// 上游对两种模式用**不同长度**的数组：<c>always</c> 没有预算，也就不该有
    /// <c>maxRetries</c> 与 <c>retryableCodes</c> 两个元素。把它们统一成同一个数组、
    /// 用 <see langword="null"/> 占位，会让"改预算"这种对 <c>always</c> 毫无意义的事情
    /// 也改变它的指纹。
    /// </remarks>
    public static string PolicyKey(ResolvedRetryPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        return policy switch
        {
            ResolvedNormalRetryPolicy normal => JsArray(
                JsText.Quote(normal.Mode),
                FormatNumber(normal.MaxRetries),
                Codes(normal.RetryableCodes),
                FormatNumber(normal.Backoff.InitialDelayMs),
                FormatNumber(normal.Backoff.MaxDelayMs),
                FormatNumber(normal.Backoff.JitterRatio)),
            ResolvedAlwaysRetryPolicy always => JsArray(
                JsText.Quote(always.Mode),
                FormatNumber(always.Backoff.InitialDelayMs),
                FormatNumber(always.Backoff.MaxDelayMs),
                FormatNumber(always.Backoff.JitterRatio)),
            _ => throw new ArgumentOutOfRangeException(
                nameof(policy),
                policy.GetType(),
                "unknown retry policy shape"),
        };
    }

    /// <summary>投影状态的键：<c>JSON.stringify([provider, policyKey])</c>。</summary>
    /// <param name="provider">provider 名。</param>
    /// <param name="policyKey">策略指纹。</param>
    /// <returns>形如 <c>["mock","["normal",...]"]</c> 的 JSON 文本。</returns>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>provider 在键里，不只在中立字段里。</b> 两个 provider 即使策略完全一样，
    /// 预算也必须各算各的——否则"A 失败四次把 B 的额度吃掉"。
    /// 上游把它放在这个元组的第一位，而不是放进策略指纹里，因为策略指纹要能被
    /// "两条策略是不是同一条"的比较复用。
    /// </remarks>
    public static string StateKey(string provider, string policyKey)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(policyKey);

        return JsArray(JsText.Quote(provider), JsText.Quote(policyKey));
    }

    /// <summary>
    /// 把 JS 数字模型搬到 C#：<c>long</c> 先转 <see cref="double"/> 再格式化。
    /// </summary>
    /// <remarks>
    /// <b>这不是精度损失，这是对齐。</b> JS 里所有数字都是 double，所以
    /// <c>maxRetries: 2^53 + 1</c> 在 JS 里根本存不下。直接在 C# 里把 <c>long</c>
    /// 逐位打印出来，反而会造出一个 JS 永远写不出的键——那个键在回读时对不上。
    /// </remarks>
    private static string FormatNumber(long value) => JsNumbers.Format(value);

    private static string FormatNumber(double value) => JsNumbers.Format(value);

    private static string Codes(IReadOnlyList<string> codes)
    {
        var sorted = new List<string>(codes);
        sorted.Sort(StringComparer.Ordinal);

        var builder = new StringBuilder();
        builder.Append('[');
        for (var index = 0; index < sorted.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            builder.Append(JsText.Quote(sorted[index]));
        }

        builder.Append(']');
        return builder.ToString();
    }

    private static string JsArray(params string[] elements) => "[" + string.Join(",", elements) + "]";
}
