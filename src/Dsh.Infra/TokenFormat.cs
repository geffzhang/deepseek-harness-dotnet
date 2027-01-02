namespace Dsh.Infra;

using System.Globalization;

/// <summary>
/// Token 用量的展示文案规则（上游 `packages/client/ui-chat/src/client/chat/token-format.ts`）。
/// </summary>
/// <remarks>
/// <para>
/// <b>四件事：紧凑缩写、精确分组、缓存命中最诚实的一档百分比。</b>
/// 上游 `TurnUsagePanel`／`StatsPills` 的每个数字都过这里；本片只落纯函数，
/// 面板与弹窗组件留待对应 UI 刀接线。
/// </para>
/// <para>
/// <b>⚠️ 缓存命中率不许把部分命中圆成 100%。</b> 这就是
/// <see cref="FormatCacheHitPercent"/> 里那段二分与 `99.9…` 展开的全部原因：
/// 99.95% 若直接圆成 100%，用户会以为「这轮完全没花 prompt token」，而实际上花了。
/// 规则用整数阈值比较（不是浮点除法）判定每个百分单位，避免 `.5` 边界被
/// 二进制表示带偏；部分命中若常规精度会圆到满格，就自动加位到能区分「有损耗」为止。
/// </para>
/// </remarks>
public static class TokenFormat
{
    /// <summary>紧凑 token 计数：517 / 12.2K / 517K / 1.2M。</summary>
    /// <param name="value">非负 token 数。</param>
    /// <param name="locale">缩写模板与分组词表。</param>
    /// <returns>本地化缩写文本。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="locale"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// 对应上游 `formatTokens(value, t)`：不足一千原样；千位与百万位各用 `scaled`——
    /// 数值达到 100 则四舍五入到整数，否则先乘 10 四舍五入再除 10（保留一位，但去掉冗余 `.0`）。
    /// </remarks>
    public static string FormatTokens(long value, ChatChromeLocale locale)
    {
        ArgumentNullException.ThrowIfNull(locale);
        if (value < 1_000)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }
        if (value < 1_000_000)
        {
            return locale.ThousandTemplate.Replace(
                "{value}", Scaled(value / 1_000d), StringComparison.Ordinal);
        }
        return locale.MillionTemplate.Replace(
            "{value}", Scaled(value / 1_000_000d), StringComparison.Ordinal);
    }

    /// <summary>精确整数 token 计数，按三位分组。</summary>
    /// <param name="value">token 数。</param>
    /// <param name="locale">分组符词表。</param>
    /// <returns>未舍入的分组文本。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="locale"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// 对应上游 `formatExactTokens(value, t)`：从个位每三位切一组，用本地分组符连接；
    /// 负号随最高位那一组保留（`-1234` ⇒ `-1,234`）。
    /// </remarks>
    public static string FormatExactTokens(long value, ChatChromeLocale locale)
    {
        ArgumentNullException.ThrowIfNull(locale);
        var digits = value.ToString(CultureInfo.InvariantCulture);
        var groups = new List<string>((digits.Length + 2) / 3);
        for (var end = digits.Length; end > 0; end -= 3)
        {
            var start = Math.Max(0, end - 3);
            groups.Add(digits.Substring(start, end - start));
        }
        groups.Reverse();
        return string.Join(locale.GroupSeparator, groups);
    }

    /// <summary>计算展示用缓存命中率，且不把部分命中舍入成 100%。</summary>
    /// <param name="cacheReadTokens">从缓存读取的 prompt token 精确数。</param>
    /// <param name="promptTokens">prompt 侧总 token 精确数。</param>
    /// <param name="decimalPlaces">常规比例精度：0 或 1 位小数。</param>
    /// <returns>百分比文本；没有 prompt 输入时是 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="decimalPlaces"/> 不是 0 或 1。</exception>
    /// <remarks>
    /// <para>
    /// 对应上游 `formatCacheHitPercent(cacheReadTokens, promptTokens, decimalPlaces)`：
    /// `promptTokens == 0` ⇒ null；`cacheReadTokens == promptTokens` ⇒ `"100"`；
    /// 否则先按常规精度四舍五入（正中间向上取），若结果未到满格就按该精度展示
    /// （尾随 `.0` 去掉，如 `"50"`）；若会圆成满格，则改输出能证明「有损耗」的
    /// `99.9…` 精度——损失至少 `loss` 个 `1/10^n` 单位，直到 `99.…` 后缀小于等于真实比例。
    /// </para>
    /// <para>
    /// <b>⚠️ 舍入是精确整数比较，不是 `Math.Round(cacheRead * 100 / prompt)`。</b>
    /// 先算出「一个百分单位的 1/2」阈值再比较 token 数，才能让 `1/8`（12.5%）这类
    /// 二进制可表示的边界与 JS 结果一致；涨落在 `scaledDoubleGap` 的十倍推进里。
    /// </para>
    /// </remarks>
    public static string? FormatCacheHitPercent(long cacheReadTokens, long promptTokens, int decimalPlaces = 0)
    {
        if (decimalPlaces is not (0 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(decimalPlaces), decimalPlaces,
                "decimalPlaces must be 0 or 1");
        }
        if (promptTokens == 0)
        {
            return null;
        }
        var missedInputTokens = promptTokens - cacheReadTokens;
        if (missedInputTokens == 0)
        {
            return "100";
        }

        var roundedUnits = RoundedPercentUnits(cacheReadTokens, promptTokens, decimalPlaces);
        var fullHitUnits = decimalPlaces == 0 ? 100L : 1_000L;
        if (roundedUnits < fullHitUnits)
        {
            return DisplayPercentUnits(roundedUnits, decimalPlaces);
        }

        var distinguishingPlaces = 1;
        var scaledDoubleGap = missedInputTokens * 200L;
        var denominatorTens = promptTokens / 10;
        while (scaledDoubleGap <= denominatorTens)
        {
            scaledDoubleGap *= 10;
            distinguishingPlaces += 1;
        }
        var denominatorOnes = promptTokens % 10;
        var roundedLoss = 5;
        for (var loss = 1; loss < 5; loss += 1)
        {
            var factor = loss * 2 + 1;
            var threshold = factor * denominatorTens + factor * denominatorOnes / 10;
            if (scaledDoubleGap <= threshold)
            {
                roundedLoss = loss;
                break;
            }
        }
        return $"99.{new string('9', distinguishingPlaces - 1)}{10 - roundedLoss}";
    }

    private static string Scaled(double candidate)
    {
        var rounded = candidate >= 100
            ? Math.Round(candidate, MidpointRounding.AwayFromZero)
            : Math.Round(candidate * 10, MidpointRounding.AwayFromZero) / 10;
        return rounded.ToString(CultureInfo.InvariantCulture);
    }

    private static long RoundedPercentUnits(long cacheReadTokens, long promptTokens, int decimalPlaces)
    {
        var unitsPerPercent = decimalPlaces == 0 ? 1L : 10L;
        var scale = unitsPerPercent * 100;
        var doubledScale = scale * 2;
        var denominatorQuotient = promptTokens / doubledScale;
        var denominatorRemainder = promptTokens % doubledScale;
        long lower = 0;
        var upper = scale;
        while (lower < upper)
        {
            var candidate = (lower + upper + 1) / 2;
            var factor = candidate * 2 - 1;
            var threshold = factor * denominatorQuotient
                + (factor * denominatorRemainder + doubledScale - 1) / doubledScale;
            if (cacheReadTokens >= threshold)
            {
                lower = candidate;
            }
            else
            {
                upper = candidate - 1;
            }
        }
        return lower;
    }

    private static string DisplayPercentUnits(long units, int decimalPlaces)
    {
        if (decimalPlaces == 0)
        {
            return units.ToString(CultureInfo.InvariantCulture);
        }
        var whole = units / 10;
        var tenths = units % 10;
        return tenths == 0
            ? whole.ToString(CultureInfo.InvariantCulture)
            : $"{whole.ToString(CultureInfo.InvariantCulture)}.{tenths.ToString(CultureInfo.InvariantCulture)}";
    }
}
