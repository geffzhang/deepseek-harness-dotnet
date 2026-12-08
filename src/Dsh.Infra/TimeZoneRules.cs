namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>wire 边界接受的时区词汇：只校验与规范化，不格式化。</summary>
public static partial class TimeZoneRules
{
    /// <summary>严格的浏览器时区 profile：UTC 或 IANA Area/Location 形态。</summary>
    public const string IanaPattern = @"^[A-Za-z][A-Za-z0-9_+.-]*(?:\/[A-Za-z0-9_+.-]+)+$";

    [GeneratedRegex(IanaPattern, RegexOptions.CultureInvariant)]
    private static partial Regex IanaZone();

    /// <summary>校验并规范化调用方上报的时区名；无法使用时返回 null。</summary>
    /// <param name="value">调用方给的时区名。</param>
    /// <param name="resolve">宿主解析器；返回运行时认定的规范名或 null。</param>
    /// <remarks>
    /// 上游用 <c>Intl.DateTimeFormat</c> 做别名解析；这里把解析器注入，
    /// 让语法门禁、别名接受与规范化复核三件事可以脱离宿主时区数据库分别判。
    /// </remarks>
    public static string? CanonicalClientTimeZone(string value, Func<string, string?> resolve)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(resolve);
        if (value.Length == 0 || value.Trim() != value || (value != "UTC" && !IanaZone().IsMatch(value)))
            return null;

        var canonical = resolve(value);
        if (canonical is null) return null;
        if (canonical != "UTC" && !IanaZone().IsMatch(canonical)) return null;
        return canonical;
    }

    /// <summary>宿主默认解析器：从系统时区库拿规范 IANA 名。</summary>
    public static string? CanonicalClientTimeZone(string value) =>
        CanonicalClientTimeZone(value, ResolveSystem);

    private static string? ResolveSystem(string value)
    {
        if (value == "UTC") return "UTC";
        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(value);
            if (zone.Id.Contains('/', StringComparison.Ordinal)) return zone.Id;
            return TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : null;
        }
        catch (TimeZoneNotFoundException)
        {
            return null;
        }
        catch (InvalidTimeZoneException)
        {
            return null;
        }
    }
}

