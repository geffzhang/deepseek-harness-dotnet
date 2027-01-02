namespace Dsh.Infra;

using System.Globalization;

/// <summary>
/// 参与窗口统计的会话节点（上游 `deriveStats` 的节点入参）。
/// </summary>
/// <remarks>
/// <para>
/// <b>只保留统计读到的字段。</b> 上游节点是封闭联合：`assistant` 节点带 `turn`、`timing`、`usage`，
/// `tool-result` 节点带 `time`、`callTime`；其它节点种类在 `deriveStats` 里直接忽略。
/// 本仓用抽象记录＋两支派生表达同一条规则；`usage` 的其余字段（输入、缓存桶等）不参与窗口折叠——
/// 计费只走 `tokenUsage` 投影。
/// </para>
/// </remarks>
public abstract record ChatStatsNode
{
    /// <summary>一步 assistant：贡献回合集合、步数、LLM 墙钟与 TTFT／解码读数。</summary>
    /// <param name="Turn">所属回合号。</param>
    /// <param name="Timing">该步计时记录；缺席为 <see langword="null"/>。</param>
    /// <param name="OutputTokens">该步 usage 的 `outputTokens`；缺席或非有效计数为 <see langword="null"/>。</param>
    public sealed record Assistant(long Turn, AssistantTiming? Timing = null, double? OutputTokens = null) : ChatStatsNode;

    /// <summary>一次工具回执：只在有调用时间时把 `time - callTime` 计入工具墙钟。</summary>
    /// <param name="Time">回执时间（Unix 毫秒）。</param>
    /// <param name="CallTime">发起调用的时间（Unix 毫秒）；没有配对调用时为 <see langword="null"/>。</param>
    public sealed record ToolResult(long Time, long? CallTime) : ChatStatsNode;
}

/// <summary>窗口范围的显示统计（上游 `WindowStats`，字段名逐一对齐）。</summary>
/// <param name="Turns">不同回合数。</param>
/// <param name="Steps">assistant 步数。</param>
/// <param name="LlmMs">模型请求墙钟合计（`step/start → assistant/message`）；没有计时时为 0。</param>
/// <param name="ToolMs">工具墙钟合计（`tool/call → tool/result`）；窗口内没有配对调用时为 0。</param>
/// <param name="TtftMs">有记录步骤的 TTFT 合计。</param>
/// <param name="TtftSteps">记录到 TTFT 的步骤数。</param>
/// <param name="DecodeMs">同时报告了输出 token 的步骤的解码墙钟合计。</param>
/// <param name="DecodeTokens">同样本上的输出 token 合计（吞吐比的分母来源，不是计费总数）。</param>
public sealed record WindowStats(
    int Turns,
    int Steps,
    long LlmMs,
    long ToolMs,
    long TtftMs,
    int TtftSteps,
    long DecodeMs,
    double DecodeTokens);

/// <summary>会话级 token 用量的四桶视图（上游 `TokenUsageProjection` 的纯字段面）。</summary>
/// <param name="UncachedInputTokens">未命中缓存的输入 token 数。</param>
/// <param name="CacheReadTokens">命中缓存的输入 token 数。</param>
/// <param name="CacheWriteTokens">写入缓存的输入 token 数。</param>
/// <param name="OutputTokens">输出 token 数。</param>
public sealed record ChatTokenUsage(
    long UncachedInputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    long OutputTokens);

/// <summary>
/// 会话统计的显示规则（上游 `packages/client/ui-chat/src/client/chat/StatsPills.tsx` 的纯函数面：
/// `deriveStats`／`formatDuration`／`billedInputTokens`／`cacheHitPercent`）。
/// </summary>
/// <remarks>
/// <para>
/// <b>本片只落纯函数；面板与弹窗组件不在本片。</b> 上游 `ActivityPill`／`UsagePill` 的
/// 折叠、点击弹窗与 locale 文案消费这些规则，留待对应 UI 刀接线。
/// </para>
/// <para>
/// <b>窗口折叠是投影缺席时的兜底，不是账本。</b> 上游注释说明：全量日志的 `sessionStats`
/// 投影优先（分页与压缩改写窗口，显示数字不能随窗口漂移），这里的 <see cref="DeriveStats"/>
/// 只在没有投影时回答「屏幕上有什么」。因此它暴露的输出仅八个字段，没有计费桶；
/// `DecodeTokens` 只是吞吐比的输入，不是计费总数。
/// </para>
/// </remarks>
public static class ChatStats
{
    /// <summary>把 assistant 与工具回执节点折成窗口范围的可显示合计。</summary>
    /// <param name="nodes">窗口内节点（非 assistant／非 tool-result 节点忽略）。</param>
    /// <returns>窗口统计（字段名与 durable 投影一致，可整体互换）。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="nodes"/> 为 <see langword="null"/>。</exception>
    public static WindowStats DeriveStats(IEnumerable<ChatStatsNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        var turns = new HashSet<long>();
        var steps = 0;
        var llmMs = 0L;
        var toolMs = 0L;
        var ttftMs = 0L;
        var ttftSteps = 0;
        var decodeMs = 0L;
        var decodeTokens = 0d;
        foreach (var node in nodes)
        {
            switch (node)
            {
                case ChatStatsNode.ToolResult tool:
                    if (tool.CallTime is { } callTime)
                    {
                        toolMs += Math.Max(0L, tool.Time - callTime);
                    }
                    continue;
                case ChatStatsNode.Assistant assistant:
                    turns.Add(assistant.Turn);
                    steps += 1;
                    if (assistant.Timing is { StepStartTime: { } stepStart } timing)
                    {
                        llmMs += Math.Max(0L, timing.CompletedTime - stepStart);
                    }
                    var reading = TurnMetrics.AssistantStepReading(assistant.Timing, assistant.OutputTokens);
                    if (reading.TtftMs is { } ttft)
                    {
                        ttftMs += ttft;
                        ttftSteps += 1;
                    }
                    if (reading.DecodeMs is { } decode && reading.OutputTokens is { } output)
                    {
                        decodeMs += decode;
                        decodeTokens += output;
                    }
                    break;
                default:
                    continue;
            }
        }
        return new WindowStats(turns.Count, steps, llmMs, toolMs, ttftMs, ttftSteps, decodeMs, decodeTokens);
    }

    /// <summary>紧凑时长：一分钟内给一位小数的秒，否则给整分整秒。</summary>
    /// <param name="ms">毫秒数（可带小数，例如平均 TTFT）。</param>
    /// <param name="locale">紧凑时长模板词表。</param>
    /// <returns>本地化时长文本，如 `45.2s`／`2m42s`／`3.8秒`／`1分40秒`。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="locale"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// 对应上游 `formatDuration(ms, t)`：`s = ms / 1000`；`s &lt; 60` 走紧凑秒模板
    /// （`Math.round(s * 10) / 10`，所以 59.96 秒会显示 `60s` 而不是换分钟）；否则对整秒
    /// `Math.round(s)` 后拆成整分与秒余数（`whole % 60`），恰好 60 秒也保留 `0` 秒。
    /// 舍入用 <see cref="Math.Floor(double)"/> 的 `+0.5` 复刻 JS `Math.round`（.5 朝正无穷）。
    /// </remarks>
    public static string FormatDuration(double ms, ChatChromeLocale locale)
    {
        ArgumentNullException.ThrowIfNull(locale);

        var s = ms / 1_000d;
        if (s < 60)
        {
            var seconds = RoundHalfUp(s * 10) / 10;
            return locale.CompactSecondsTemplate.Replace(
                "{seconds}", seconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        }
        var whole = (long)RoundHalfUp(s);
        var minutes = whole / 60;
        var remainingSeconds = whole % 60;
        return locale.CompactMinutesTemplate
            .Replace("{minutes}", minutes.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{seconds}", remainingSeconds.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    /// <summary>把 prompt 侧三个互斥计费桶相加（缓存命中率的分母，也是用量总数的组成部分）。</summary>
    /// <param name="usage">token 用量四桶视图。</param>
    /// <returns>计费输入 token 数。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="usage"/> 为 <see langword="null"/>。</exception>
    public static long BilledInputTokens(ChatTokenUsage usage)
    {
        ArgumentNullException.ThrowIfNull(usage);
        return usage.UncachedInputTokens + usage.CacheReadTokens + usage.CacheWriteTokens;
    }

    /// <summary>全量日志的缓存命中占比文本（口径与诚实边界由 <see cref="TokenFormat.FormatCacheHitPercent"/> 承担）。</summary>
    /// <param name="usage">token 用量四桶视图。</param>
    /// <returns>整数或足够区分损耗的小数百分比文本；没有任何计费输入时为 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="usage"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// 对应上游 `cacheHitPercent(usage)`：分母是 <see cref="BilledInputTokens"/>（未缓存输入＋缓存读＋缓存写），
    /// 输出 token 不进分母；部分命中永远不会被圆成 `100`。
    /// </remarks>
    public static string? CacheHitPercent(ChatTokenUsage usage)
    {
        ArgumentNullException.ThrowIfNull(usage);
        return TokenFormat.FormatCacheHitPercent(usage.CacheReadTokens, BilledInputTokens(usage));
    }

    /// <summary>复刻 JS `Math.round`（.5 朝正无穷）：`floor(value + 0.5)`。</summary>
    private static double RoundHalfUp(double value) => Math.Floor(value + 0.5);
}
