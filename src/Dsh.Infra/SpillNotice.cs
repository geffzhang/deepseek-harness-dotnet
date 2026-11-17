namespace Dsh.Infra;

using System.Globalization;

/// <summary>
/// spill 策略通知的格式化与识别，浏览器安全（上游
/// <c>packages/spill/spill-policy/src/notice.ts</c>，59 行 2 个纯函数；判据
/// <c>tests/notice.spec.ts</c> 6 条 <c>it</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> §459 探针先否掉了两条路（见当日日记 §459 节）：
/// ① <c>subagent/catalog.ts</c>（8 条判据里 3 条集成、且要接已有投影族）；
/// ② 插件类三个候选（`repeat-tool-reminder`／`fs-observation-policy`／`command-goal`）——
/// 它们依赖的 <c>FsWriteIntent</c>／<c>FsObservation</c>／<c>CommandRuntime</c>／
/// <c>GoalService</c> 在本仓 <c>src/</c> **零命中**，是服务未落、不是基座不够。
/// 改量同仓 <c>spill-policy</c> 的两个**纯函数文件**：本片落 <c>notice.ts</c>。
/// 同包 <c>retention.ts</c>（104 行／8 条）留作下一片。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>FormatSpillNotice</c>／<c>HasSpillNotice</c> 零引用。
/// 它依赖的 <see cref="OutputRetentionText.DescribeOmitted"/> 是 §451 已落的同族函数，
/// **这正是本片零新增依赖的原因**。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// 上游 <c>SpillLocator</c> 是**字符串品牌**；本仓用普通 <see cref="string"/>。
/// 品牌只在编译期防止串用，运行时行为完全一致 ⇒ 判据的输入就是普通字符串。
/// </item>
/// <item>
/// 上游 <c>Pick&lt;SpillRef, 'locator' | 'retrievalHint'&gt;</c> → 本仓
/// <see cref="SpillNoticeRef"/> 记录（两个字段）。
/// </item>
/// <item>
/// <b><c>COUNT_OFFSET</c>／<c>COUNT_SUFFIX</c> 是**从叙述里算出来的**，不是写死的偏移。</b>
/// 上游拿 <c>describeOmitted({exact,0},'bytes')</c> 的字符串、找出 <c>'0'</c> 的位置，
/// 于是「前缀有多长」「后缀是什么」由**那段叙述本身**决定。本仓同样动态计算——
/// 写死成 <c>"(Omitted ".Length</c> 之类会在叙述文案变化时静默错位，
/// 而 <c>hasSpillNotice</c> 的精确性正是靠这个偏移。
/// </item>
/// <item>
/// 上游 <c>Number.isSafeInteger</c> → 本仓的 <see cref="long"/> 解析 ＋ 上界检查
/// （<c>9007199254740991</c>，即 2^53−1）。判据里有一档
/// <c>9007199254740992 images</c> 必须被拒，正是钉这个上界。
/// </item>
/// </list>
/// </remarks>
public static class SpillNotice
{
    private const char Open = '(';
    private const char Close = ')';
    private const string Location = " Full formatted result stored at: ";
    private const string GuidanceSeparator = ". ";
    private const string Separator = "\n\n";

    /// <summary>JS 的 <c>Number.MAX_SAFE_INTEGER</c>。</summary>
    private const long MaxSafeInteger = 9007199254740991L;

    /// <summary>"Omitted 0 bytes." 里数字所在的下标（从叙述本身算出来，见类注释）。</summary>
    private static readonly int CountOffset =
        OutputRetentionText.DescribeOmitted(Omitted.Exact(0), "bytes").IndexOf('0', StringComparison.Ordinal);

    /// <summary>数字之后的固定后缀（同上，动态取得）。</summary>
    private static readonly string CountSuffix =
        OutputRetentionText.DescribeOmitted(Omitted.Exact(0), "bytes")[(CountOffset + 1)..];

    /// <summary>
    /// 格式化追加在留存预览之后的通知，**保留它已落盘的拼写**（上游 <c>formatSpillNotice</c>）。
    /// </summary>
    /// <param name="omitted">留存策略省略的字节。</param>
    /// <param name="reference">保存文本的定位符与检索指引。</param>
    /// <param name="images">随文本一起被省略的**整图**数量。</param>
    /// <returns>完整通知，不含前导的预览分隔符。</returns>
    /// <remarks>
    /// <b>输出形状是契约</b>：<c>(&lt;叙述&gt;&lt;图片叙述&gt; Full formatted result stored at: &lt;locator&gt;. &lt;hint&gt;)</c>。
    /// 图片叙述只在 <paramref name="images"/> &gt; 0 时出现，且**紧跟在字节叙述后面**——
    /// 识别侧正是按这个顺序切分的。
    /// </remarks>
    public static string FormatSpillNotice(Omitted omitted, SpillNoticeRef reference, int images = 0)
    {
        ArgumentNullException.ThrowIfNull(omitted);
        ArgumentNullException.ThrowIfNull(reference);

        var imageNotice = images > 0
            ? string.Create(CultureInfo.InvariantCulture, $" Omitted {images} images.")
            : string.Empty;

        return $"{Open}{OutputRetentionText.DescribeOmitted(omitted, "bytes")}{imageNotice}"
            + $"{Location}{reference.Locator}{GuidanceSeparator}{reference.RetrievalHint}{Close}";
    }

    /// <summary>
    /// 识别已落盘文本**末尾**的一条完整 spill 通知，含「只有通知」的输出（上游 <c>hasSpillNotice</c>）。
    /// </summary>
    /// <param name="text">完整记录下来的文本结果。</param>
    /// <returns>一条完整通知是否占据了结果的末尾。</returns>
    /// <remarks>
    /// <para>
    /// <b>这条识别的是文本约定，不是工具的认证来源。</b> 上游在文档里明说这一点——
    /// 任何能写出这个形状的文本都会被认成通知。
    /// </para>
    /// <para>
    /// <b>从后往前找 <c>\n\n(</c> 序列</b>：每个候选取「到下一个 <c>\n\n(</c> 之前的整段」
    /// （最后一个候选取到结尾去掉 <c>)</c>），再在其中找 location 标记；
    /// 找到后还要确认 hint 之前有 <c>". "</c>。
    /// </para>
    /// </remarks>
    public static bool HasSpillNotice(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (!text.EndsWith(Close))
        {
            return false;
        }

        var start = 0;
        while (true)
        {
            var next = text.IndexOf(Separator + Open, start, StringComparison.Ordinal);
            var candidateEnd = next < 0 ? text.Length - 1 : next;
            var candidate = text[start..candidateEnd];
            // ⚠️ JS 的 `indexOf(x, 1)` 在 `length < 2` 时返回 -1，C# 的 `IndexOf(x, 1)`
            // 在 `startIndex > length` 时抛 ⇒ 这里必须先夹住。
            var location = candidate.Length > 1
                ? candidate.IndexOf(Location, 1, StringComparison.Ordinal)
                : -1;

            if (candidate.Length > 0
                && candidate[0] == Open
                && location >= 0
                && IsOmission(candidate[1..location]))
            {
                // ⚠️ 起点要夹在长度之内：`location` 是**候选段内**的偏移，加上 `start`
                // 与标记长度后可能正好落在结尾，`IndexOf` 会因 startIndex 越界抛。
                var guidanceFrom = start + location + Location.Length;
                return guidanceFrom <= text.Length
                    && text.IndexOf(GuidanceSeparator, guidanceFrom, StringComparison.Ordinal) >= 0;
            }

            if (next < 0)
            {
                return false;
            }

            start = next + Separator.Length;
        }
    }

    /// <summary>
    /// 一段叙述是否是产出方能格式化出的省略形态（上游 <c>isOmission</c>）。
    /// </summary>
    /// <param name="text">括号内、location 之前的那一段。</param>
    /// <returns>是否是合法的省略叙述（含可选的整图叙述）。</returns>
    private static bool IsOmission(string text)
    {
        var imageIndex = MatchTrailingImageNotice(text, out var imageCount, out var imageDigits);
        if (imageIndex >= 0)
        {
            if (!IsSafeIntegerText(imageDigits))
            {
                return false;
            }

            text = text[..imageIndex];
        }

        if (text == OutputRetentionText.DescribeOmitted(Omitted.None, "bytes")
            || text == OutputRetentionText.DescribeOmitted(Omitted.Unknown, "bytes"))
        {
            return true;
        }

        if (text.Length < CountOffset + CountSuffix.Length)
        {
            return false;
        }

        var digits = text[CountOffset..(text.Length - CountSuffix.Length)];
        if (!TryParseCount(digits, out var count) || count < 0)
        {
            return false;
        }

        return text == OutputRetentionText.DescribeOmitted(Omitted.Exact((int)count), "bytes");
    }

    /// <summary>
    /// 匹配结尾的 <c> Omitted &lt;n&gt; images.</c>，返回它开始的下标与数字串（上游那条正则）。
    /// </summary>
    /// <param name="text">要匹配的叙述。</param>
    /// <param name="count">数字部分的数值（未校验安全整数）。</param>
    /// <param name="digits">数字部分的原文。</param>
    /// <returns>匹配开始的下标；不匹配时为 <c>-1</c>。</returns>
    /// <remarks>
    /// <b>数字必须以 <c>[1-9]</c> 开头</b>（上游正则 <c>[1-9][0-9]*</c>）：
    /// 判据里 <c>02 images</c> 必须被拒，正是钉这一条——前导零不是产出方的写法。
    /// </remarks>
    private static int MatchTrailingImageNotice(string text, out long count, out string digits)
    {
        const string Head = " Omitted ";
        const string Tail = " images.";
        count = 0;
        digits = string.Empty;

        if (!text.EndsWith(Tail, StringComparison.Ordinal))
        {
            return -1;
        }

        var body = text[..^Tail.Length];
        var headAt = body.LastIndexOf(Head, StringComparison.Ordinal);
        if (headAt < 0)
        {
            return -1;
        }

        var imageDigits = body[(headAt + Head.Length)..];
        if (imageDigits.Length == 0 || imageDigits[0] < '1' || imageDigits[0] > '9')
        {
            return -1;
        }

        foreach (var character in imageDigits)
        {
            if (!char.IsAsciiDigit(character))
            {
                return -1;
            }
        }

        digits = imageDigits;
        _ = long.TryParse(imageDigits, NumberStyles.None, CultureInfo.InvariantCulture, out count);
        return headAt;
    }

    /// <summary>数字串是否落在 JS 安全整数范围内（上游 <c>Number.isSafeInteger(Number(x))</c>）。</summary>
    private static bool IsSafeIntegerText(string digits) =>
        long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
        && value >= 0
        && value <= MaxSafeInteger;

    /// <summary>解析一段十进制数字；不接受符号、小数点、前导零之外的形状。</summary>
    private static bool TryParseCount(string digits, out long value)
    {
        value = 0;
        if (digits.Length == 0)
        {
            return false;
        }

        foreach (var character in digits)
        {
            if (!char.IsAsciiDigit(character))
            {
                return false;
            }
        }

        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value <= MaxSafeInteger;
    }
}

/// <summary>
/// 一条 spill 通知所需的引用信息（上游 <c>Pick&lt;SpillRef, 'locator' | 'retrievalHint'&gt;</c>）。
/// </summary>
/// <param name="Locator">保存文本的定位符（上游是 <c>SpillLocator</c> 品牌字符串）。</param>
/// <param name="RetrievalHint">检索指引。</param>
public sealed record SpillNoticeRef(string Locator, string RetrievalHint);
