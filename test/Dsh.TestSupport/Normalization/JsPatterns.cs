namespace Dsh.TestSupport.Normalization;

using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// 上游正则的逐条翻译。
/// </summary>
/// <remarks>
/// <para>
/// 这个类存在的唯一理由是：**.NET 与 JS 的正则不是同一门语言**。四处差异会静默改变行为，
/// 所以每条模式都在注释里写明原文与改写方式，不做"看起来差不多"的近似：
/// </para>
/// <list type="number">
/// <item><description>
/// <c>\d</c>：JS 的 <c>\d</c> 恒为 <c>[0-9]</c>；.NET 默认匹配**全部 Unicode 十进制数字**
/// （含阿拉伯-印度数字等）。本文件所有 <c>\d</c> 一律写成 <c>[0-9]</c>。
/// </description></item>
/// <item><description>
/// <c>\s</c>：JS 集合含 <c>\uFEFF</c> 不含 <c>\u0085</c>，.NET 正好相反。用
/// <see cref="JsSpace"/> 展开而不是留着 <c>\s</c>。
/// </description></item>
/// <item><description>
/// <c>$</c>：JS 非 multiline 时匹配"串尾"；multiline 时匹配任一<b>行终止符</b>之前
/// （<c>\n</c> <c>\r</c> <c>\u2028</c> <c>\u2029</c>）。.NET 非 multiline 的 <c>$</c>
/// 允许尾随 <c>\n</c>，multiline 只认 <c>\n</c>。所以 <c>$</c> 一律换成立即断言
/// <c>\z</c>（绝对串尾）或显式列举行终止符。
/// </description></item>
/// <item><description>
/// <c>replace(/re/g, x)</c> 是全部替换，<c>replace(/re/, x)</c> 是**只替第一个**。
/// .NET <see cref="Regex.Replace(string,MatchEvaluator)"/> 默认全替，只替第一个必须显式传 <c>count: 1</c>。
/// </description></item>
/// </list>
/// <para>
/// 不用 <see cref="RegexOptions.Compiled"/>：本项目多数项目集开了 <c>IsAotCompatible</c>，
/// NativeAOT 下编译到 IL 的预编译正则用不上，写了只是自欺。
/// 全部模式配 <see cref="RegexOptions.CultureInvariant"/>——JS 的 <c>i</c> 标志不做区域感知大小写折叠。
/// </para>
/// </remarks>
internal static class JsPatterns
{
    /// <summary>
    /// JS <c>\s</c> 的展开形式（可直接放进字符类）。
    /// </summary>
    internal const string JsSpace =
        @"\t\n\v\f\r\u0020\u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff";

    /// <summary>
    /// <c>/\{\{cwd\}\}(?:[\\/][^\s<>"'`]+)+/g</c>
    /// —— cwd 记号之下、以分隔符起头的路径。
    /// </summary>
    /// <remarks>
    /// 只在 cwd 记号之后才做分隔符转换：全局把反斜杠改成正斜杠会毁掉正则、命令与模型写的正文。
    /// </remarks>
    internal static readonly Regex CwdRootedPath =
        Create(@"\{\{cwd\}\}(?:[\\/][^" + JsSpace + @"<>""'`]+)+");

    /// <summary><c>/(&lt;path&gt;)([^&lt;]*)(&lt;/path&gt;)/g</c> —— 生成式路径标记。</summary>
    internal static readonly Regex PathTag = Create(@"(<path>)([^<]*)(</path>)");

    /// <summary><c>/(Additional instructions from: )([^\r\n]+)/g</c>。</summary>
    internal static readonly Regex AdditionalInstructionsPath =
        Create(@"(Additional instructions from: )([^\r\n]+)");

    /// <summary>
    /// <c>/^(  "time": )\d+(?=,\r?$)/gm</c> —— 事件读出结果里那段美化 JSON 的 <c>time</c> 字段。
    /// </summary>
    /// <remarks>
    /// 原文的 <c>$</c> 在 <c>m</c> 标志下匹配任一 JS 行终止符之前；这里显式列举
    /// <c>\r\n</c> / <c>\n</c> / <c>\r</c> 与绝对串尾 <c>\z</c>，避免 .NET multiline <c>$</c> 只认 <c>\n</c>。
    /// </remarks>
    internal static readonly Regex EmbeddedEventTime =
        Create(@"^(  ""time"": )[0-9]+(?=,(?:\r\n|\n|\r|\z))", RegexOptions.Multiline);

    /// <summary><c>/(\r?\n\r?\n\(Omitted )\d+( bytes\.)/g</c>。</summary>
    internal static readonly Regex EventReadOmittedBytes =
        Create(@"(\r?\n\r?\n\(Omitted )[0-9]+( bytes\.)");

    /// <summary>
    /// <c>/^Session [^\r\n]+ — [^\r\n]+\r?\nTarget event seq \d+:\r?\n```json\r?\n\{\r?\n[\s\S]*?(?=\r?\n```(?:\r?\n|$)|\r?\n\r?\n\(Omitted )/</c>
    /// </summary>
    /// <remarks>
    /// 原文**没有** <c>m</c> 标志，所以 <c>^</c> 是串首、<c>$</c> 是串尾——这里照抄
    /// （.NET 非 multiline <c>^</c> 即串首），只在 <c>$</c> 处换成 <c>\z</c> 以避开 .NET 对尾随 <c>\n</c> 的宽容。
    /// 注意破折号是 U+2014。
    /// </remarks>
    internal static readonly Regex EventReadTargetRegion = Create(
        @"^Session [^\r\n]+ — [^\r\n]+\r?\nTarget event seq [0-9]+:\r?\n```json\r?\n\{\r?\n[\s\S]*?(?=\r?\n```(?:\r?\n|\z)|\r?\n\r?\n\(Omitted )");

    /// <summary><c>/(?:^|[^a-z0-9+.-])file:\/\/\/?$/i</c> —— 用来判断 cwd 前面是不是一个 file URI。</summary>
    internal static readonly Regex FileUriPathPrefix =
        Create(@"(?:^|[^a-z0-9+.-])file:///?\z", RegexOptions.IgnoreCase);

    /// <summary><c>/[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi</c>。</summary>
    internal static readonly Regex Uuid =
        Create(@"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", RegexOptions.IgnoreCase);

    /// <summary><c>/-[0-9a-f]{16}$/i</c> —— 作业 id 的短末尾形态。</summary>
    internal static readonly Regex ShortJobId = Create(@"-[0-9a-f]{16}\z", RegexOptions.IgnoreCase);

    /// <summary>
    /// <c>/\{\{cwd\}\}[\\/]+\.spill[\\/]+session-[0-9a-f]{12}[\\/]+[0-9a-f]{12}-([A-Za-z0-9._~-]+?)(?=\. Use read with offset/limit|[\s)"]|\\+"|$)/g</c>
    /// </summary>
    /// <remarks>
    /// 分隔符串也匹配 JSON 转义过的 Windows 路径（<c>\\\\</c>），提取时保留其精确序列化拼写。
    /// 末尾断言里的 <c>\\+"</c> 就是"一个或多个反斜杠后跟一个引号"，即被转义过的路径结尾。
    /// </remarks>
    internal static readonly Regex LocalSpillPath = Create(
        @"\{\{cwd\}\}[\\/]+\.spill[\\/]+session-[0-9a-f]{12}[\\/]+[0-9a-f]{12}-([A-Za-z0-9._~-]+?)"
        + @"(?=\. Use read with offset/limit|["
        + JsSpace
        + @")""]|\\+""|\z)");

    /// <summary>
    /// <c>/(?:[A-Za-z]:)?[\\/]+(?:tmp|t)[\\/]+(?:dsh-acp-snap-[0-9a-f]{9}|dsh-acp-snapshot-spill)[\\/]+session-[0-9a-f]{12}[\\/]+[0-9a-f]{12}-([A-Za-z0-9._~-]+?)(?=\. Use read with offset/limit|[\s)"]|\\+"|$)/g</c>
    /// </summary>
    internal static readonly Regex SnapshotSpillPath = Create(
        @"(?:[A-Za-z]:)?[\\/]+(?:tmp|t)[\\/]+(?:dsh-acp-snap-[0-9a-f]{9}|dsh-acp-snapshot-spill)[\\/]+"
        + @"session-[0-9a-f]{12}[\\/]+[0-9a-f]{12}-([A-Za-z0-9._~-]+?)"
        + @"(?=\. Use read with offset/limit|["
        + JsSpace
        + @")""]|\\+""|\z)");

    /// <summary><c>/\{\{id:[1-9]\d*\}\}/g</c> —— 保持向后兼容的保留 token。</summary>
    internal static readonly Regex ReservedIdToken = Create(@"\{\{id:[1-9][0-9]*\}\}");

    // ── identity.ts ─────────────────────────────────────────────────────────────────────────

    /// <summary><c>/[0-9a-f]{8}-...-[0-9a-f]{12}/i</c>（无锚点，故为"片段"）。</summary>
    internal static readonly Regex UuidFragment = Create(
        @"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", RegexOptions.IgnoreCase);

    /// <summary><c>/^\{\{(?:sessionId|messageId)\}\}$/</c>。</summary>
    internal static readonly Regex LegacyIdentityToken = Create(@"^\{\{(?:sessionId|messageId)\}\}\z");

    /// <summary><c>/^\{\{(session|message|approval|workflow|command|rpc|retry|id):([1-9]\d*)\}\}$/</c>。</summary>
    internal static readonly Regex CanonicalIdentityToken =
        Create(@"^\{\{(session|message|approval|workflow|command|rpc|retry|id):([1-9][0-9]*)\}\}\z");

    /// <summary><c>/(?:^id$|Id$|Ids$)/</c> —— 注意原文**没有** <c>i</c> 标志，大小写敏感。</summary>
    internal static readonly Regex IdentityKey = Create(@"(?:^id\z|Id\z|Ids\z)");

    /// <summary><c>/\bas message ([0-9a-f-]{36})\b/gi</c>。</summary>
    internal static readonly Regex MessageReference =
        Create(@"\bas message ([0-9a-f-]{36})\b", RegexOptions.IgnoreCase);

    /// <summary><c>/\bAnonymous user: ([0-9a-f-]{36})\b/gi</c>。</summary>
    internal static readonly Regex AnonymousUserReference =
        Create(@"\bAnonymous user: ([0-9a-f-]{36})\b", RegexOptions.IgnoreCase);

    /// <summary>
    /// 复现 <c>escapeRegExp</c>：对 <c>[.*+?^${}()|[\]\\]</c> 逐个前置反斜杠。
    /// </summary>
    /// <param name="value">字面文本。</param>
    /// <returns>可嵌入正则的文本。</returns>
    public static string EscapeRegExp(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        const string Special = @".*+?^${}()|[]\";
        var builder = new StringBuilder(value.Length + 8);
        foreach (var c in value)
        {
            if (Special.Contains(c))
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 构造 <c>tokenizeFixtureString</c> 用的"任意绝对路径末尾是 cwd 基名"模式。
    /// </summary>
    /// <param name="basename">cwd 的最后一段（已按 <see cref="EscapeRegExp"/> 转义前的原文）。</param>
    /// <returns>正则实例。</returns>
    /// <remarks>
    /// 原文：<c>(?:[A-Za-z]:)?[\\/](?:[^\\/\s&lt;&gt;"]+[\\/])*&lt;basename&gt;(?=$|[\\/\s&lt;&gt;'"()\[\]{},;:!?=])</c>。
    /// 这个模式是**每个会话现算**的（依赖基名），所以不能做成静态字段。
    /// </remarks>
    public static Regex AbsoluteCwd(string basename)
    {
        ArgumentNullException.ThrowIfNull(basename);

        var pattern = @"(?:[A-Za-z]:)?[\\/](?:[^\\/" + JsSpace + @"""<>]+[\\/])*"
                      + EscapeRegExp(basename)
                      + @"(?=\z|[\\/"
                      + JsSpace
                      + @"""<>'()\[\]{},;:!?=])";
        return Create(pattern);
    }

    /// <summary>
    /// <c>/[\s&lt;&gt;'"`()\[\]{},;:!?=]/</c> 的单字符判定——cwd 匹配的"路径／文本边界"。
    /// </summary>
    /// <param name="c">字符。</param>
    /// <returns>是边界为 <see langword="true"/>。</returns>
    /// <remarks>
    /// 原文用一个无标志正则的 <c>.test(char)</c>，等价于单字符集合判断；用字符判定替代
    /// 正则调用是为了在热路径（逐字符扫描整篇日志）上不必承担正则开销，集合本身逐字照抄。
    /// </remarks>
    public static bool IsPathTextBoundary(char c) => JsText.IsJsWhitespace(c) || c switch
    {
        '<' or '>' or '\'' or '"' or '`' or '(' or ')' or '[' or ']' or '{' or '}' or ','
            or ';' or ':' or '!' or '?' or '=' => true,
        _ => false,
    };

    private static Regex Create(string pattern, RegexOptions options = RegexOptions.None) =>
        new(pattern, options | RegexOptions.CultureInvariant);
}
