namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>schedule 记录的 IANA 时区校验：拒绝时带稳定错误码。</summary>
public sealed class ScheduleInputException : Exception
{
    /// <summary>上游 ScheduleInputError 的 code。</summary>
    public string Code { get; }

    /// <summary>带 code 的构造。</summary>
    public ScheduleInputException(string code, string message) : base(message)
    {
        Code = code;
    }

    /// <summary>带 cause 的构造。</summary>
    public ScheduleInputException(string code, string message, Exception inner) : base(message, inner)
    {
        Code = code;
    }
}

/// <summary>把原始 IANA 时区选择子规范化成运行时名字。</summary>
public static partial class ScheduleTimeZoneRules
{
    [GeneratedRegex(TimeZoneRules.IanaPattern, RegexOptions.CultureInvariant)]
    private static partial Regex IanaZone();

    /// <summary>校验并规范化；宿主 Intl 的解析行为通过 resolve 注入。</summary>
    public static string Canonicalize(string value, Func<string, string?> resolve)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(resolve);
        if (value.Length == 0 || value.Trim() != value || (value != "UTC" && !IanaZone().IsMatch(value)))
            throw Bad("time_zone must be UTC or a valid IANA Area/Location name.");

        string canonical;
        try
        {
            canonical = resolve(value)
                ?? throw Bad("time_zone must be UTC or a valid IANA Area/Location name.");
        }
        catch (ScheduleInputException)
        {
            throw;
        }
        catch (Exception error)
        {
            throw new ScheduleInputException(
                "invalid_time_zone",
                "time_zone must be UTC or a valid IANA Area/Location name.",
                error);
        }

        if (canonical != "UTC" && !IanaZone().IsMatch(canonical))
            throw Bad("time_zone must resolve to UTC or an IANA Area/Location name.");
        return canonical;
    }

    /// <summary>宿主默认解析器。</summary>
    public static string Canonicalize(string value) =>
        Canonicalize(value, TimeZoneRules.CanonicalClientTimeZone);

    private static ScheduleInputException Bad(string message) => new("invalid_time_zone", message);
}
