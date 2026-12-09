namespace Dsh.Infra;

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>原生外壳在客户端挂载前提供的语言初始化。</summary>
public sealed record LocaleBootstrap(IReadOnlyList<string> Languages, string? Preference);

/// <summary>locale 引导校验与语言选择；不写回偏好。</summary>
public static partial class LocaleBootstrapRules
{
    /// <summary>无注册语言匹配时使用的语言。</summary>
    public const string FallbackLocale = "en";

    [GeneratedRegex(@"^[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8})*$", RegexOptions.CultureInvariant)]
    private static partial Regex LocaleIdPattern();

    /// <summary>校验 preload IPC 返回的语言初始化数据。</summary>
    public static LocaleBootstrap Parse(JsonNode? node)
    {
        if (node is not JsonObject value
            || value["languages"] is not JsonArray languages
            || languages.Any(language => language is not JsonValue text
                || !text.TryGetValue<string>(out _))
            || !value.ContainsKey("preference")
            || (value["preference"] is not null
                && (value["preference"] is not JsonValue preference
                    || !preference.TryGetValue<string>(out _))))
            throw new InvalidDataException("locale: invalid native initialization data");

        return new LocaleBootstrap(
            languages.Cast<JsonValue>().Select(language => language.GetValue<string>()).ToArray(),
            value["preference"] is JsonValue selected ? selected.GetValue<string>() : null);
    }

    /// <summary>BCP 47 风格标识符；主标签 2–8 字母，子标签 1–8 字母或数字。</summary>
    public static bool IsValidId(string id) => LocaleIdPattern().IsMatch(id);

    /// <summary>浏览器请求语言按序精确匹配，再按主子标签匹配；都没有时返回 en。</summary>
    public static string ResolveInitial(IReadOnlyList<string> locales, IReadOnlyList<string>? languages)
    {
        ArgumentNullException.ThrowIfNull(locales);
        return Detect(locales, languages) ?? FallbackLocale;
    }

    private static string? Detect(IReadOnlyList<string> locales, IReadOnlyList<string>? languages)
    {
        if (languages is null) return null;
        foreach (var tag in languages)
        {
            var requested = tag.ToLowerInvariant();
            var exact = locales.FirstOrDefault(locale =>
                string.Equals(locale.ToLowerInvariant(), requested, StringComparison.Ordinal));
            if (exact is not null) return exact;
            var primary = requested.Split('-')[0];
            var match = locales.FirstOrDefault(locale =>
                string.Equals(locale.ToLowerInvariant().Split('-')[0], primary, StringComparison.Ordinal));
            if (match is not null) return match;
        }
        return null;
    }
}
