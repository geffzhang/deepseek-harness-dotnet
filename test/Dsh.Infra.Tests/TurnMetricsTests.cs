namespace Dsh.Infra.Tests;

public sealed class TurnMetricsTests
{
    [Fact]
    public void T3360AssistantStepReadingDerivesTtftDecodeTimeAndOutputTokens()
    {
        var reading = TurnMetrics.AssistantStepReading(new AssistantTiming(1_000, 1_800, 6_800), 200);

        Assert.Equal(new StepReading(TtftMs: 800, DecodeMs: 5_000, OutputTokens: 200), reading);

        // 用量缺席时只丢 outputTokens，两个时长照算。
        Assert.Equal(
            new StepReading(TtftMs: 800, DecodeMs: 5_000, OutputTokens: null),
            TurnMetrics.AssistantStepReading(new AssistantTiming(1_000, 1_800, 6_800), null));
    }

    [Fact]
    public void T3361AssistantStepReadingReturnsNullsWhenTimingIsAbsent()
    {
        var reading = TurnMetrics.AssistantStepReading(null, 5);

        Assert.Equal(new StepReading(TtftMs: null, DecodeMs: null, OutputTokens: 5), reading);
        Assert.Equal(
            new StepReading(TtftMs: null, DecodeMs: null, OutputTokens: null),
            TurnMetrics.AssistantStepReading(null, null));
    }

    [Fact]
    public void T3362AssistantStepReadingNeedsBothBoundariesAndClampsNegativeSpansToZero()
    {
        // 只有首 token、没有 step 开始：TTFT 算不出，decode 照算。
        Assert.Equal(
            new StepReading(TtftMs: null, DecodeMs: 5_000, OutputTokens: null),
            TurnMetrics.AssistantStepReading(new AssistantTiming(null, 1_800, 6_800), null));
        // 没有首 token：TTFT 与 decode 都算不出，即使 step 开始与完成都在。
        Assert.Equal(
            new StepReading(TtftMs: null, DecodeMs: null, OutputTokens: null),
            TurnMetrics.AssistantStepReading(new AssistantTiming(1_000, null, 6_800), null));
        // 边界倒挂（时钟回拨）：两个跨度都夹到 0，不返回负数。
        Assert.Equal(
            new StepReading(TtftMs: 0, DecodeMs: 0, OutputTokens: null),
            TurnMetrics.AssistantStepReading(new AssistantTiming(2_000, 1_500, 1_200), null));
    }

    [Fact]
    public void T3363AssistantStepReadingRejectsNonFiniteOrNegativeOutputTokens()
    {
        var timing = new AssistantTiming(1_000, 1_500, 2_000);

        // 上游 `usageOutputTokens` 的运行时守卫：非对象/缺字段/非数字在强类型座位被挡，
        // 余下 null、NaN、±∞、负值一律按「未记录」。
        Assert.Null(TurnMetrics.AssistantStepReading(timing, null).OutputTokens);
        Assert.Null(TurnMetrics.AssistantStepReading(timing, double.NaN).OutputTokens);
        Assert.Null(TurnMetrics.AssistantStepReading(timing, double.PositiveInfinity).OutputTokens);
        Assert.Null(TurnMetrics.AssistantStepReading(timing, double.NegativeInfinity).OutputTokens);
        Assert.Null(TurnMetrics.AssistantStepReading(timing, -3).OutputTokens);
        // 0 是有效计数（这一步确实报告了 0 个输出 token），不能被当成缺席。
        Assert.Equal(0d, TurnMetrics.AssistantStepReading(timing, 0).OutputTokens);
        Assert.Equal(200d, TurnMetrics.AssistantStepReading(timing, 200).OutputTokens);
    }
}
