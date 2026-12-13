namespace Dsh.Acp;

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

    /// <summary>owned 会话的 continuable subagent 森林排空失败时的告警前缀。</summary>
    public const string SubagentDrainFailurePrefix = "subagent teardown failed";

    /// <summary>异步助手投递排空失败时的告警前缀。</summary>
    public const string DeliveryDrainFailurePrefix = "assistant delivery drain failed";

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
