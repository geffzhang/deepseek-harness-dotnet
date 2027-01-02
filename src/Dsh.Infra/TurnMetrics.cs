namespace Dsh.Infra;

/// <summary>一步 assistant 的可导出读数；未记录的分量是 <see langword="null"/>。</summary>
/// <param name="TtftMs">步骤开始到首 token 的毫秒数。</param>
/// <param name="DecodeMs">首 token 到该步完成的毫秒数。</param>
/// <param name="OutputTokens">提供方报告的完成 token 数。</param>
public sealed record StepReading(long? TtftMs, long? DecodeMs, double? OutputTokens);

/// <summary>assistant 步骤的计时记录（上游 `AssistantMessageNode.timing`）。</summary>
/// <param name="StepStartTime">步骤开始时间（Unix 毫秒）；未记录为 <see langword="null"/>。</param>
/// <param name="FirstTokenTime">首 token 到达时间（Unix 毫秒）；未记录为 <see langword="null"/>。</param>
/// <param name="CompletedTime">消息完成时间（Unix 毫秒）；上游类型上必有。</param>
public sealed record AssistantTiming(long? StepStartTime, long? FirstTokenTime, long CompletedTime);

/// <summary>
/// 会话统计的 assistant 计时读数（上游 `packages/client/ui-chat/src/client/contract/turn-metrics.ts`）。
/// </summary>
/// <remarks>
/// <para>
/// <b>本片只落纯函数。</b> 上游 `assistantStepReading` 读节点对象的 `timing` 与 `usage.outputTokens`
/// （`usage: unknown`）；本仓以 <see cref="AssistantTiming"/> 与 <c>double?</c> 作输入座位——
/// 非对象、缺字段、非数字在编译期就被座位拒绝，运行时守卫保留 null、NaN／±∞ 与负数，
/// 三者都按「未记录」返回 <see langword="null"/>。
/// </para>
/// <para>
/// <b>每个分量各自要求自己的边界。</b> TTFT 需要 `stepStartTime` 与 `firstTokenTime` 都在；
/// decode 只需要 `firstTokenTime`（完成时间必有）；跨度倒挂（时钟回拨）夹到 0，
/// 不返回负的延迟。
/// </para>
/// </remarks>
public static class TurnMetrics
{
    /// <summary>读一步 assistant 的 TTFT、解码墙钟与输出 token 数。</summary>
    /// <param name="timing">该步计时记录；缺席为 <see langword="null"/>。</param>
    /// <param name="outputTokens">该步 usage 的 `outputTokens`；缺席或非有效计数为 <see langword="null"/>。</param>
    /// <returns>各分量读数；未记录的分量为 <see langword="null"/>。</returns>
    public static StepReading AssistantStepReading(AssistantTiming? timing, double? outputTokens)
    {
        var ttftMs = timing is { StepStartTime: { } start, FirstTokenTime: { } first }
            ? Math.Max(0L, first - start)
            : (long?)null;
        var decodeMs = timing is { FirstTokenTime: { } firstToken }
            ? Math.Max(0L, timing.CompletedTime - firstToken)
            : (long?)null;
        return new StepReading(ttftMs, decodeMs, ValidOutputTokens(outputTokens));
    }

    /// <summary>上游 `usageOutputTokens`：只接受非负有限数，其余按未记录。</summary>
    private static double? ValidOutputTokens(double? value) =>
        value is { } v && double.IsFinite(v) && v >= 0 ? v : null;
}
