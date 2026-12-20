namespace Dsh.Acp;

using System.Linq;
using Dsh.Ai;

/// <summary>
/// teardown 失败集合的收口结果（上游 <c>AcpSession.close</c> 的 <c>failures</c> 处理）。
/// </summary>
/// <param name="Count">收集到的失败数。</param>
/// <param name="Message">要抛给调用方的文案；没有失败时为空。</param>
public sealed record AcpTeardownFailureOutcome(int Count, string? Message)
{
    /// <summary>是否真的有 teardown 失败。</summary>
    public bool HasFailure => Message is not null;
}

/// <summary>
/// 多个独立 teardown 阶段的失败不能互相吞掉：一条原样抛，多条按原顺序聚合。
/// </summary>
public static class AcpTeardownFailures
{
    /// <summary>上游 close 失败聚合的前缀。</summary>
    public const string AggregatePrefix = "ACP session teardown failed: ";

    /// <summary>上游 close 活动排空阶段的失败前缀。</summary>
    public const string ActivityDrainFailurePrefix = "ACP session activity drain failed";

    /// <summary>上游 close 持久化 flush 阶段的失败前缀。</summary>
    public const string PersistenceFlushFailurePrefix = "ACP session persistence flush failed";

    /// <summary>owned 会话的 continuable subagent 森林排空失败时的告警前缀。</summary>
    public const string SubagentDrainFailurePrefix = "subagent teardown failed";

    /// <summary>异步助手投递排空失败时的告警前缀。</summary>
    public const string DeliveryDrainFailurePrefix = "assistant delivery drain failed";

    /// <summary>
    /// §1101：上游 <c>new Error(prefix, { cause: error })</c> 的等价物——消息逐字照抄，
    /// 原始失败挂在 <see cref="Exception.InnerException"/> 上供 <c>errorChain</c> 追链。
    /// </summary>
    public static Exception StageFailure(string prefix, Exception cause)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(cause);
        return new InvalidOperationException(prefix, cause);
    }

    /// <summary>
    /// §1101：上游 <c>AcpSession.close</c> 的失败抛出规则——0 条不抛、1 条原样抛、
    /// 多条按原顺序抛 <c>AggregateError(failures, 'ACP session teardown failed: …')</c>。
    /// </summary>
    /// <param name="failures">按阶段顺序收集的失败。</param>
    /// <returns>要抛出的异常；没有失败时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// 聚合消息里的成员用上游 <c>errorChain</c> 的渲染（<see cref="HarnessErrors.RenderChain"/>）
    /// 逐条写出；.NET <see cref="AggregateException"/> 的渲染同样带内层成员括号，
    /// 因此 <c>session close failed: …</c> 的最外层文本与上游一致。
    /// </remarks>
    public static Exception? CombineFailures(IReadOnlyList<Exception> failures)
    {
        ArgumentNullException.ThrowIfNull(failures);
        return failures.Count switch
        {
            0 => null,
            1 => failures[0],
            _ => new AggregateException(
                AggregatePrefix + string.Join("; ", failures.Select(HarnessErrors.RenderChain)),
                failures),
        };
    }

    /// <summary>合并一次 close 收集到的失败。</summary>
    public static AcpTeardownFailureOutcome Combine(IReadOnlyList<string> failures)
    {
        ArgumentNullException.ThrowIfNull(failures);
        return failures.Count switch
        {
            0 => new AcpTeardownFailureOutcome(0, null),
            1 => new AcpTeardownFailureOutcome(1, failures[0]),
            _ => new AcpTeardownFailureOutcome(
                failures.Count,
                AggregatePrefix + string.Join("; ", failures)),
        };
    }
}
