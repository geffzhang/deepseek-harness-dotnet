namespace Dsh.Infra;

/// <summary>
/// 留存量的叙述与截断（上游 <c>packages/util/output-retention/src/index.ts</c> 460 行里
/// 三个纯函数：<c>describeOmitted</c>／<c>formatRetentionNotice</c>／
/// <c>truncateWithoutSplittingSurrogatePair</c>；判据
/// <c>output-retention.spec.ts</c> 的 <c>describe('describeOmitted — false precision safety')</c>
/// 3 条、<c>describe('formatRetentionNotice')</c> 4 条、<c>describe('truncateWithoutSplittingSurrogatePair')</c>
/// 4 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片边界：</b> §450 尾主推荐量 <c>util/output-retention</c>（460 行、41 条判据）。
/// 它有两个类（<c>ItemRetainer</c> 101 行／<c>TextRetainer</c> 165 行，含 UTF-8 边界裁剪与
/// 头尾窗口滑动）与三个纯函数。本片只落**最纯的那三个**：输入只有字符串／数字／
/// 一个 <c>Omitted</c> 判别联合 ⇒ **零新增依赖**，且判据全部直呼。
/// 两个 retainer 类**不提供方法、不假装成功**（它们要按字节推进的状态机，
/// 且 26 条判据里有大量多字节边界档）。
/// </para>
/// <para>
/// <b>⚠️ 判重：</b> 全仓 <c>src/</c>／<c>test/</c> 里 <c>DescribeOmitted</c>／
/// <c>FormatRetentionNotice</c>／<c>TruncateWithoutSplittingSurrogatePair</c> 零引用。
/// <c>Dsh.Ai.Tests/ContextSummaryTests</c> 有一条「<c>MayCutASurrogatePairInHalf</c>」——
/// 那是**反面**观察点（摘要**允许**切半），与本条「不许切半」正相反，
/// 不是同一族；<c>Dsh.Ai/JsText</c> 与 <c>Dsh.Boot.AppBoot/PatternPortability</c>
/// 里的 surrogate 处理是**遍历/转义**，不做截断。
/// </para>
/// <para>
/// <b>⚠️ 形状差按 §198 改钉等价后果、不新增号：</b>
/// </para>
/// <list type="number">
/// <item>
/// 上游 <c>Omitted</c> 是判别联合（<c>{kind:'none'}</c>／<c>{kind:'exact',count}</c>／
/// <c>{kind:'unknown'}</c>）；本仓收成一个记录 ＋ <see cref="OmittedKind"/> 三态枚举，
/// <c>Count</c> 可空（只有 <c>Exact</c> 有值）。与 §447／§449 同款处置。
/// </item>
/// <item>
/// 上游 <c>switch (omitted.kind)</c> 靠 TS 的穷尽性检查；C# 的 <c>switch</c> 表达式
/// 对封闭枚举也有穷尽性，但不能漏 <c>default</c> ⇒ 本仓写成 switch 表达式
/// （编译器会要求覆盖全部枚举值），不留兜底分支。
/// </item>
/// <item>
/// 上游 <c>formatRetentionNotice</c> 的 <c>recovery</c> 是**回调**（收 notice、
/// 返回一句话）；本仓收 <see cref="Func{T,TResult}"/>，同样由调用方拥有恢复措辞。
/// 上游注释点名：「库从不拥有恢复用词，只有工具知道该做什么」——这条语义留在签名上。
/// </item>
/// <item>
/// 上游用正则 <c>/[\uD800-\uDBFF]$/</c> 判「截断处是不是孤立高代理」；本仓用
/// <see cref="char.IsHighSurrogate(char)"/> 直接判最后一个码元——两者对
/// BMP 之外字符的判定完全等价（高代理区正是 <c>0xD800–0xDBFF</c>），
/// 且不引正则开销。
/// </item>
/// </list>
/// </remarks>
public static class OutputRetentionText
{
    /// <summary>
    /// 把一次留存结果渲染成一句中性的省略叙述（上游 <c>describeOmitted</c>）。
    /// </summary>
    /// <param name="omitted">留存结果里的省略元数据。</param>
    /// <param name="unit">被省略数量的量词（<c>items</c>／<c>bytes</c>／<c>chars</c>／<c>lines</c>）。</param>
    /// <returns>一句中性叙述（无尾随空格）；什么都没省略时是空串。</returns>
    /// <remarks>
    /// <para>
    /// <b>「假精确」防护就在这三态上。</b> <see cref="OmittedKind.Exact"/> 打出确切数字
    /// （<c>Omitted 3 items.</c>）；<see cref="OmittedKind.Unknown"/> **不打数字**
    /// （<c>More lines were omitted.</c>）——调用方没给数字时，编一个出来比不说更糟；
    /// <see cref="OmittedKind.None"/> 是空串，因为「省略了 0 个」不该出现在页脚里。
    /// </para>
    /// <para>
    /// <b>⚠️ 枚举的穷尽性靠 switch 表达式。</b> 写成 <c>if/else</c> 链再兜底
    /// 会让新增一态静默走进兜底分支、打出一句假话。
    /// </para>
    /// </remarks>
    public static string DescribeOmitted(Omitted omitted, string unit)
    {
        ArgumentNullException.ThrowIfNull(omitted);
        ArgumentNullException.ThrowIfNull(unit);

        return omitted.Kind switch
        {
            OmittedKind.None => string.Empty,
            OmittedKind.Exact => $"Omitted {omitted.Count} {unit}.",
            OmittedKind.Unknown => $"More {unit} were omitted.",

            // ⚠️ C# 的枚举可以被强转成未命名值（`(OmittedKind)3`），
            // 所以 switch 表达式**不是**穷尽的——编译器会直接报 CS8524。
            // 这一支必须显式抛，而不是静默返回空串：后者会让一个坏值
            // 变成「什么都没省略」的假话。
            _ => throw new ArgumentOutOfRangeException(
                nameof(omitted),
                omitted.Kind,
                "omitted kind is not a declared value"),
        };
    }

    /// <summary>
    /// 把一份留存量叙述变成一行页脚（上游 <c>formatRetentionNotice</c>）。
    /// </summary>
    /// <param name="omitted">留存结果里的省略元数据。</param>
    /// <param name="unit">被省略数量的量词。</param>
    /// <param name="recovery">
    /// 工具提供的恢复指引：收**整份省略元数据**（不只是那句叙述），返回一句话或空串。
    /// </param>
    /// <returns>合并后的一行页脚。</returns>
    /// <remarks>
    /// <b>两半各自可空，空的那半整个不出现。</b> 上游用
    /// <c>[a, b].filter(part =&gt; part.length &gt; 0).join(' ')</c>——
    /// 直接 <c>$"{a} {b}"</c> 会在半边为空时留下一个前导或尾随空格，
    /// 而这份页脚是要显示给模型看的文本，空白的差别会变成 diff 噪音。
    /// <b>库从不拥有恢复用词</b>：只有工具知道该说什么（「缩小模式」／
    /// 「取更具体的 URL」／「读 spill 文件」），所以那句由 <paramref name="recovery"/> 提供。
    /// <para>
    /// <b>⚠️ 回调收的是整份 <see cref="Omitted"/>，不是那句叙述。</b>
    /// 上游原文 <c>recovery: (notice: RetentionNotice) =&gt; string</c>，判据里那条
    /// <c>passes the full notice to the recovery builder (limit as a head/tail pair)</c>
    /// 正是钉这一点：恢复措辞要按 <c>kept</c>／<c>limit</c>／<c>strategy</c> 组句。
    /// 只传叙述句会让「按上限制句」这条能力无处落地——而那是这条 API 存在的理由。
    /// </para>
    /// </remarks>
    public static string FormatRetentionNotice(
        Omitted omitted,
        string unit,
        Func<Omitted, string> recovery)
    {
        ArgumentNullException.ThrowIfNull(omitted);
        ArgumentNullException.ThrowIfNull(unit);
        ArgumentNullException.ThrowIfNull(recovery);

        var omittedClause = DescribeOmitted(omitted, unit);
        var recoveryClause = recovery(omitted);

        // ⚠️ 空半段必须整个消失，不能留一个空格。
        if (omittedClause.Length == 0)
        {
            return recoveryClause;
        }

        if (recoveryClause.Length == 0)
        {
            return omittedClause;
        }

        return omittedClause + " " + recoveryClause;
    }

    /// <summary>
    /// 把文本截到 <paramref name="maxChars"/> 个 UTF-16 码元，且**不引入孤立高代理**
    /// （上游 <c>truncateWithoutSplittingSurrogatePair</c>）。
    /// </summary>
    /// <param name="text">要截断的文本。</param>
    /// <param name="maxChars">最多保留的 UTF-16 码元数。</param>
    /// <returns>不长于 <paramref name="maxChars"/> 的前缀；切口永远不会制造孤立高代理。</returns>
    /// <remarks>
    /// <para>
    /// <b>落在一对代理中间时，把不配对的那半丢掉——结果比上限少一个码元。</b>
    /// 上游注释点明理由：**一个孤立代理不是良构文本**，
    /// 严格 JSON 读取器会拒绝携带它的耐久会话日志。所以这里宁可少一个字，
    /// 也不能写出一个过不了自己校验的日志。
    /// </para>
    /// <para>
    /// <b>输入本来就带孤立代理时不在这里修。</b> 上游原文
    /// <c>An unpaired surrogate text already carries is not repaired here</c>——
    /// 这条函数的职责只是「不**制造**」，不是「修好对方已有的」。
    /// </para>
    /// </remarks>
    public static string TruncateWithoutSplittingSurrogatePair(string text, int maxChars)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (text.Length <= maxChars)
        {
            return text;
        }

        var capped = text[..maxChars];
        return capped.Length > 0 && char.IsHighSurrogate(capped[^1])
            ? capped[..^1]
            : capped;
    }
}

/// <summary>一次留存结果的省略种类的三态（上游 <c>Omitted</c> 判别联合）。</summary>
public enum OmittedKind
{
    /// <summary>什么都没省略。</summary>
    None,

    /// <summary>省略了，且数量确切。</summary>
    Exact,

    /// <summary>省略了，但调用方没给数字。</summary>
    Unknown,
}

/// <summary>
/// 一次留存结果的省略元数据（上游 <c>Omitted</c>）。
/// </summary>
/// <param name="Kind">三态种类。</param>
/// <param name="Count">省略数量；只有 <see cref="OmittedKind.Exact"/> 有值。</param>
/// <remarks>
/// <b>⚠️ <see cref="Count"/> 可空是刻意的。</b> 上游用判别联合让
/// 「<c>unknown</c> 却带 count」在类型上不可表达；本仓收成一个记录后，
/// 那个非法状态在类型上又能写了。代价的补偿是：这条记录只由
/// <see cref="Exact"/>／<see cref="Unknown"/>／<see cref="None"/> 三个静态工厂构造
/// （见下），调用方不需要自己拼。
/// </remarks>
public sealed record Omitted(OmittedKind Kind, int? Count = null)
{
    /// <summary>什么都没省略。</summary>
    public static Omitted None { get; } = new(OmittedKind.None);

    /// <summary>省略了 <paramref name="count"/> 个。</summary>
    /// <param name="count">确切数量。</param>
    /// <returns>一条 <see cref="OmittedKind.Exact"/> 记录。</returns>
    public static Omitted Exact(int count) => new(OmittedKind.Exact, count);

    /// <summary>省略了，但数量未知。</summary>
    public static Omitted Unknown { get; } = new(OmittedKind.Unknown);
}
