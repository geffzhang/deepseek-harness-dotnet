namespace Dsh.Infra.Tests;

public sealed class ChatStatsTests
{
    [Fact]
    public void T3364DeriveStatsCountsTurnsAndStepsWithoutFoldingUsageIntoAccounting()
    {
        var stats = ChatStats.DeriveStats(new ChatStatsNode[]
        {
            new ChatStatsNode.Assistant(1, OutputTokens: 50),
            new ChatStatsNode.Assistant(1, OutputTokens: 50),
            new ChatStatsNode.Assistant(2),
        });

        Assert.Equal(2, stats.Turns);
        Assert.Equal(3, stats.Steps);
        // 窗口折叠只暴露八个字段（没有计费桶）：计费只走 durable `tokenUsage` 投影，
        // 节点上的 usage 不得折进账目。
        Assert.Equal(
            new[] { "DecodeMs", "DecodeTokens", "LlmMs", "Steps", "ToolMs", "TtftMs", "TtftSteps", "Turns" },
            typeof(WindowStats).GetProperties()
                .Select(property => property.Name)
                .OrderBy(name => name, StringComparer.Ordinal));
        // 没有计时读数的步骤不产生任何时长／吞吐合计，用量也不折进去。
        Assert.Equal(0L, stats.LlmMs);
        Assert.Equal(0L, stats.ToolMs);
        Assert.Equal(0L, stats.TtftMs);
        Assert.Equal(0, stats.TtftSteps);
        Assert.Equal(0L, stats.DecodeMs);
        Assert.Equal(0d, stats.DecodeTokens);
    }

    [Fact]
    public void T3365DeriveStatsIgnoresToolResultsWithNoCallTime()
    {
        var tool = new ChatStatsNode.ToolResult(Time: 5_000, CallTime: null);

        var stats = ChatStats.DeriveStats(new ChatStatsNode[]
        {
            tool,
            new ChatStatsNode.Assistant(1),
        });

        Assert.Equal(1, stats.Turns);
        Assert.Equal(1, stats.Steps);
        // 没有配对调用的回执既不入工具墙钟，也不改步数。
        Assert.Equal(0L, stats.ToolMs);
    }

    [Fact]
    public void T3366DeriveStatsSumsLlmWallTimeAndToolWallTimeFromPairs()
    {
        var timed = new ChatStatsNode.Assistant(1, new AssistantTiming(1_000, 1_200, 3_500));
        var untimed = new ChatStatsNode.Assistant(2, new AssistantTiming(null, null, 9_000));
        var tool = new ChatStatsNode.ToolResult(Time: 7_000, CallTime: 4_000);
        var invertedPair = new ChatStatsNode.ToolResult(Time: 1_000, CallTime: 1_500);

        var stats = ChatStats.DeriveStats(new ChatStatsNode[] { timed, untimed, tool, invertedPair });

        // LLM 墙钟按 stepStartTime → completedTime 求和（没有 stepStart 的步骤不计）；
        // 工具墙钟按 callTime → time 配对求和（倒挂的配对夹 0）。
        Assert.Equal(2_500L, stats.LlmMs);
        Assert.Equal(3_000L, stats.ToolMs);
        Assert.Equal(2, stats.Turns);
        Assert.Equal(2, stats.Steps);
    }

    [Fact]
    public void T3367DeriveStatsSumsTtftPerRecordedStepAndDecodeInputsPerUsageCarryingStep()
    {
        var sampled = new ChatStatsNode.Assistant(1, new AssistantTiming(1_000, 1_800, 4_800), OutputTokens: 40);
        var ttftOnly = new ChatStatsNode.Assistant(1, new AssistantTiming(5_000, 5_400, 7_400));
        var plain = new ChatStatsNode.Assistant(2);
        var usageNoTiming = new ChatStatsNode.Assistant(2, OutputTokens: 40);

        var stats = ChatStats.DeriveStats(new ChatStatsNode[] { sampled, ttftOnly, plain, usageNoTiming });

        // TTFT 按每个记录了边界的步骤计一次（800 + 400）。
        Assert.Equal(1_200L, stats.TtftMs);
        Assert.Equal(2, stats.TtftSteps);
        // 解码吞吐只在同时有解码时长与输出 token 的步骤上累计：
        // 无 usage 的步骤不贡献 decode 份额（分母保持诚实），有 usage 无计时的步骤同样不计。
        Assert.Equal(3_000L, stats.DecodeMs);
        Assert.Equal(40d, stats.DecodeTokens);
    }

    [Fact]
    public void T3368FormatDurationRoundsToTenthsUnderAMinuteAndSwitchesToMinutesAtSixty()
    {
        var zh = ChatChromeLocale.Chinese;
        var en = ChatChromeLocale.English;

        Assert.Equal("45.2s", ChatStats.FormatDuration(45_230, en));
        Assert.Equal("2m42s", ChatStats.FormatDuration(162_000, en));
        Assert.Equal("3.8秒", ChatStats.FormatDuration(3_800, zh));
        Assert.Equal("1分40秒", ChatStats.FormatDuration(100_000, zh));
        // 秒内分支先四舍五入到一位小数：59.96 秒显示 `60s`（不因此换到分钟模板）。
        Assert.Equal("60s", ChatStats.FormatDuration(59_960, en));
        // 恰好 60 秒才换分钟模板，且保留 0 秒余数。
        Assert.Equal("1m0s", ChatStats.FormatDuration(60_000, en));
        Assert.Equal("1分0秒", ChatStats.FormatDuration(60_000, zh));
        Assert.Equal("0秒", ChatStats.FormatDuration(0, zh));
        Assert.Equal("0.6秒", ChatStats.FormatDuration(600, zh));
        Assert.Equal("1秒", ChatStats.FormatDuration(1_000, zh));
        Assert.Throws<ArgumentNullException>(() => ChatStats.FormatDuration(0, null!));
    }

    [Fact]
    public void T3369BilledInputTokensSumsTheThreePromptSideBuckets()
    {
        Assert.Equal(100L, ChatStats.BilledInputTokens(new ChatTokenUsage(10, 90, 0, 5)));
        Assert.Equal(200L, ChatStats.BilledInputTokens(new ChatTokenUsage(10, 90, 100, 7)));
        Assert.Equal(0L, ChatStats.BilledInputTokens(new ChatTokenUsage(0, 0, 0, 7)));
        // 输出 token 不进计费输入分母。
        Assert.Equal(10L, ChatStats.BilledInputTokens(new ChatTokenUsage(10, 0, 0, 999)));
        Assert.Throws<ArgumentNullException>(() => ChatStats.BilledInputTokens(null!));
    }

    [Fact]
    public void T3370CacheHitPercentDelegatesToTheHonestTokenFormatRules()
    {
        Assert.Equal("90", ChatStats.CacheHitPercent(new ChatTokenUsage(10, 90, 0, 5)));
        Assert.Equal("45", ChatStats.CacheHitPercent(new ChatTokenUsage(10, 90, 100, 7)));
        Assert.Null(ChatStats.CacheHitPercent(new ChatTokenUsage(0, 0, 0, 0)));
        // 部分命中不得圆成 100%（999/1000 → 99.9）；只有真正满命中才是 100。
        Assert.Equal("99.9", ChatStats.CacheHitPercent(new ChatTokenUsage(1, 999, 0, 0)));
        Assert.Equal("100", ChatStats.CacheHitPercent(new ChatTokenUsage(0, 10_000, 0, 0)));
        Assert.Equal("0", ChatStats.CacheHitPercent(new ChatTokenUsage(5, 0, 0, 0)));
        Assert.Throws<ArgumentNullException>(() => ChatStats.CacheHitPercent(null!));
    }
}
