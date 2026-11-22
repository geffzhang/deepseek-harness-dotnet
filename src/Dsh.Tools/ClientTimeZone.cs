namespace Dsh.Tools;

using System.Text.RegularExpressions;

/// <summary>
/// 线上边界接受调用方时区时共用的时间词汇（上游 <c>util/time</c> 的
/// <c>canonicalClientTimeZone</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>职责只有两件：校验与规范化；不格式化、不自带失败词汇。</b> 每个边界自己声明
/// 并抛出自己的拒绝方式——这条约束很重要，因为它让同一个校验函数可以服务于
/// "HTTP 请求头"与"会话记录字段"两种语义完全不同的边界。
/// </para>
/// <para>
/// <b>⚠️ 规范名是下游真正需要的东西。</b> 时区身份会被写进**持久记录**，之后由
/// **另一个进程**重新解析。所以边界这里接受的别名（比如 <c>Asia/Chongqing</c>）不能被放行——
/// 它不会等于读者后来派生的那个名字，两边比较必然不等。
/// </para>
/// <para>
/// <b>⚠️ 与上游的一处环境差异（本仓已实测）。</b> 上游用
/// <c>Intl.DateTimeFormat(..., { timeZone }).resolvedOptions().timeZone</c> 拿平台规范名。
/// 本仓实测：.NET 在 **Windows 上不支持任何 IANA 名**——
/// <c>TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai")</c> 抛
/// <see cref="TimeZoneNotFoundException"/>，只有 <c>"UTC"</c> 能解析（<c>HasIanaId == true</c>）。
/// 所以"平台解析"这一半在本仓**无法等价实现**，被抽成注入的
/// <see cref="ITimeZoneCanonicalizer"/>；不注入时只做纯校验，并如实声明
/// "未验证平台支持性"。
/// </para>
/// </remarks>
public static partial class ClientTimeZone
{
    /// <summary>严格的浏览器时区形状：<c>UTC</c>，或 IANA 的 <c>Area/Location</c> 形式。</summary>
    /// <remarks>
    /// <b>⚠️ 要求至少两段。</b> <c>^…(?:\/…)+$</c> 里那个 <c>+</c> 让 <c>Asia</c> 这种
    /// 单段名被拒——它不是时区身份，只是区域名。判据专门用 <c>Asia</c> 打这一档。
    /// </remarks>
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_+.\-]*(?:/[A-Za-z0-9_+.\-]+)+$")]
    private static partial Regex IanaShape();

    /// <summary>
    /// 校验并规范化一个调用方给的 IANA 时区名。
    /// </summary>
    /// <param name="value">调用方报告的时区名。</param>
    /// <param name="canonicalizer">可选的平台规范化器；不传则不做平台解析。</param>
    /// <returns>规范名；名字不可用时返回 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>拒绝顺序是有意的</b>：先长度、再首尾空白、再形状，最后才问平台。
    /// 前三条是纯字符串判断，不该为了一个空格去调平台解析器；
    /// 而后两条的顺序决定了"形状都不对的名字"永远得到一个便宜的拒绝。
    /// <para>
    /// <b>⚠️ 大小写敏感。</b> <c>"utc"</c> 被拒——时区身份区分大小写，
    /// 放行小写会让同一条记录在两次读写之间产生两个"不同"的时区。
    /// </para>
    /// </remarks>
    public static string? Canonicalize(string? value, ITimeZoneCanonicalizer? canonicalizer = null)
    {
        if (value is null || value.Length == 0) return null;

        // 首尾空白一律拒（而不是 trim 之后接受）：调用方给的名字要逐字可用。
        if (value.Trim().Length != value.Length) return null;

        var isUtc = string.Equals(value, "UTC", StringComparison.Ordinal);
        if (!isUtc && !IanaShape().IsMatch(value)) return null;

        if (canonicalizer is null)
        {
            // 没有平台解析器：只能确认"形状合法"，不声称"平台支持"。
            return value;
        }

        var canonical = canonicalizer.Resolve(value);
        if (canonical is null) return null;

        // 解析结果自身也要过形状检查：平台的返回值不该是单段名或空串，
        // 出现那种结果是平台层面的异常，按"不可用"处理而不是把怪名字传下去。
        if (!string.Equals(canonical, "UTC", StringComparison.Ordinal) && !IanaShape().IsMatch(canonical))
        {
            return null;
        }

        return canonical;
    }
}

/// <summary>
/// 把 IANA 时区名解析成**平台规范名**的接缝（上游
/// <c>Intl.DateTimeFormat(...).resolvedOptions().timeZone</c> 的投影）。
/// </summary>
/// <remarks>
/// <b>⚠️ 这是一个注入面，不是实现。</b> 上游借运行时的 ICU 数据完成"别名 → 规范名"，
/// 本仓的 .NET 在 Windows 上没有 IANA 表（见 <see cref="ClientTimeZone"/> 的说明）。
/// 有 ICU/zoneinfo 的宿主可以提供一个基于 <c>TimeZoneInfo</c>（Linux/macOS）
/// 或自带表的实现；没有的宿主不注入，此时校验仍然完整，只是不声称平台支持性。
/// </remarks>
public interface ITimeZoneCanonicalizer
{
    /// <summary>把时区名解析成平台规范名。</summary>
    /// <param name="value">已通过形状校验的时区名。</param>
    /// <returns>规范名；平台不支持该名字时返回 <see langword="null"/>。</returns>
    string? Resolve(string value);
}
