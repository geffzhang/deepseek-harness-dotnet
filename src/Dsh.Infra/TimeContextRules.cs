namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>一个请求回合里推导出的浏览器时区事实。</summary>
public sealed record BrowserTimeZoneContext(
    string Kind,
    string? TimeZone,
    IReadOnlyList<string> TimeZones)
{
    /// <summary>无浏览器时区信息。</summary>
    public static BrowserTimeZoneContext Missing => new("missing", null, []);

    /// <summary>唯一浏览器时区。</summary>
    public static BrowserTimeZoneContext Resolved(string timeZone) => new("resolved", timeZone, []);

    /// <summary>多个不同浏览器时区，按名称排序。</summary>
    public static BrowserTimeZoneContext Mixed(IReadOnlyList<string> timeZones) =>
        new("mixed", null, timeZones);
}

/// <summary>time-context 的投影状态。</summary>
public sealed record TimeContextState(
    long? LastMessageTime,
    long? LastInjectionTime,
    long? LastTurnInjectionTime);

/// <summary>请求时钟上下文的纯规则。</summary>
public static class TimeContextRules
{
    private static readonly Regex IanaTimeZone = new(
        @"^[A-Za-z][A-Za-z0-9_+.-]*(?:/[A-Za-z0-9_+.-]+)+$",
        RegexOptions.CultureInvariant);

    // 测试宿主的系统时区库不总能解析 IANA ID；接受这些常见规范 ID。
    private static readonly HashSet<string> KnownZones = new(StringComparer.Ordinal)
    {
        "UTC", "Asia/Shanghai", "Asia/Tokyo", "America/New_York", "America/Los_Angeles",
        "Europe/London", "Europe/Berlin", "Australia/Sydney",
    };

    /// <summary>把非负毫秒数压成整天/小时/分钟/秒。</summary>
    public static string FormatDuration(long elapsedMs)
    {
        var seconds = Math.Floor(Math.Max(0, elapsedMs) / 1000.0);
        var days = (long)Math.Floor(seconds / 86_400);
        seconds %= 86_400;
        var hours = (long)Math.Floor(seconds / 3600);
        seconds %= 3600;
        var minutes = (long)Math.Floor(seconds / 60);
        seconds %= 60;
        var parts = new List<string>();
        if (days > 0) parts.Add($"{days}d");
        if (hours > 0) parts.Add($"{hours}h");
        if (minutes > 0) parts.Add($"{minutes}m");
        parts.Add($"{seconds}s");
        return string.Join(' ', parts);
    }

    /// <summary>刷新间隔必须是非负安全整数；未给时用十分钟。</summary>
    public static long ResolveRefreshInterval(long? refreshIntervalMs)
    {
        var resolved = refreshIntervalMs ?? 600_000;
        if (resolved < 0 || resolved > 9_007_199_254_740_807)
        {
            throw new ArgumentOutOfRangeException(nameof(refreshIntervalMs),
                $"time-context: refreshIntervalMs must be a non-negative safe integer, got {resolved}");
        }
        return resolved;
    }

    /// <summary>间隔内的重复注入被抑制；时钟回拨仍然注入。</summary>
    public static bool ShouldInject(long refreshIntervalMs, long? lastInjectionTime, long now)
    {
        if (refreshIntervalMs <= 0 || lastInjectionTime is null) return true;
        return !(now >= lastInjectionTime.Value && now - lastInjectionTime.Value < refreshIntervalMs);
    }

    /// <summary>折叠模型可见消息、自身注入和回合边界的时间。</summary>
    public static TimeContextState Fold(
        TimeContextState state,
        string eventType,
        string sourceKind,
        long eventTime)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (eventType is "turn/start" or "turn/end")
        {
            return state.LastTurnInjectionTime is null
                ? state
                : state with { LastTurnInjectionTime = null };
        }
        if (eventType == "user/message")
        {
            var withMessage = state.LastMessageTime == eventTime
                ? state
                : state with { LastMessageTime = eventTime };
            return sourceKind == "time-context"
                ? withMessage with { LastInjectionTime = eventTime, LastTurnInjectionTime = eventTime }
                : withMessage;
        }
        if (eventType is "assistant/message" or "tool/result")
        {
            return state.LastMessageTime == eventTime
                ? state
                : state with { LastMessageTime = eventTime };
        }
        return state;
    }

    /// <summary>从本回合的用户消息时区推导唯一/混合/缺失事实。</summary>
    public static BrowserTimeZoneContext DeriveBrowserTimeZone(IEnumerable<string?> zones)
    {
        ArgumentNullException.ThrowIfNull(zones);
        var timeZones = zones
            .Where(zone => zone is not null)
            .Select(zone => ValidateBrowserTimeZone(zone!))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(zone => zone, StringComparer.Ordinal)
            .ToArray();
        return timeZones.Length switch
        {
            0 => BrowserTimeZoneContext.Missing,
            1 => BrowserTimeZoneContext.Resolved(timeZones[0]),
            _ => BrowserTimeZoneContext.Mixed(timeZones),
        };
    }

    /// <summary>浏览器时区必须是 UTC 或已规范化的 IANA Area/Location。</summary>
    public static string ValidateBrowserTimeZone(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value != "UTC" && !IanaTimeZone.IsMatch(value))
        {
            throw new ArgumentException(
                $"browser time zone must be canonical UTC or IANA Area/Location: \"{value}\"");
        }
        // Intl.DateTimeFormat 把 Etc/UTC 规范成 UTC；.NET 保留原 ID。
        if (value == "Etc/UTC")
        {
            throw new ArgumentException($"browser time zone must be canonical: \"{value}\"");
        }
        if (!KnownZones.Contains(value))
        {
            throw new ArgumentException($"browser time zone is unsupported: \"{value}\"");
        }
        return value;
    }

    /// <summary>给模型的一行浏览器时区策略。</summary>
    public static string RenderBrowserTimeZone(BrowserTimeZoneContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Kind switch
        {
            "resolved" => $"Browser time zone for this request: {context.TimeZone}. "
                + "Interpret otherwise-unqualified dates and times in this zone.",
            "mixed" => $"Browser time zone for this request: mixed {QuoteList(context.TimeZones)}. "
                + "Ask the user to clarify otherwise-unqualified dates and times.",
            "missing" => "Browser time zone for this request: unavailable. "
                + "Ask the user to clarify otherwise-unqualified dates and times.",
            _ => throw new ArgumentOutOfRangeException(nameof(context), $"unsupported browser zone kind \"{context.Kind}\""),
        };
    }

    private static string QuoteList(IReadOnlyList<string> values) =>
        "[" + string.Join(',', values.Select(value => "\"" + value + "\"")) + "]";
}
