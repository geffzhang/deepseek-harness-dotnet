namespace Dsh.Infra;

using System.Text;
using System.Text.RegularExpressions;

/// <summary>fetch 策略拒绝。</summary>
public sealed class WebPolicyException(string code, string message) : Exception(message)
{
    /// <summary>机器可读错误码。</summary>
    public string Code { get; } = code;
}

/// <summary>本地 HTTP(S) fetch 的请求前策略。</summary>
public static class WebFetchPolicyRules
{
    /// <summary>请求 URL 的最大长度。</summary>
    public const int MaxUrlLength = 2048;

    private static readonly Regex CharsetParameter = new(
        ";(?:[^;]*;)*\\s*charset\\s*=\\s*\"?([^\";]+)\"?",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    static WebFetchPolicyRules() =>
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>解析 URL；只允许 http/https，且不允许内嵌凭据。</summary>
    public static Uri ParseFetchUrl(string input)
    {
        if (!Uri.TryCreate(input, UriKind.Absolute, out var url))
            throw new WebPolicyException("WEB_INVALID_URL", $"invalid URL: {input}");
        if (url.Scheme is not ("http" or "https"))
            throw new WebPolicyException("WEB_INVALID_URL",
                $"unsupported URL scheme \"{url.Scheme}\" (only http and https are allowed)");
        if (url.UserInfo.Length > 0)
            throw new WebPolicyException("WEB_BLOCKED_URL", "credentials in URLs are not allowed");
        return url;
    }

    /// <summary>先查长度，再查传输限制。</summary>
    public static Uri ValidateFetchUrl(string input)
    {
        if (input.Length > MaxUrlLength)
            throw new WebPolicyException("WEB_INVALID_URL", $"URL exceeds the maximum length of {MaxUrlLength}");
        return ParseFetchUrl(input);
    }

    /// <summary>scheme、hostname 与 port 都相同才算同源。</summary>
    public static bool IsSameOrigin(Uri a, Uri b) =>
        string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase)
        && a.Port == b.Port;

    /// <summary>把响应 Content-Type 归到可解码的 html/text，或不支持。</summary>
    public static string? ClassifyContentType(string? contentType)
    {
        var mime = (contentType ?? "").Split(';', 2)[0].Trim().ToLowerInvariant();
        if (mime is "text/html" or "application/xhtml+xml") return "html";
        if (mime.StartsWith("text/", StringComparison.Ordinal)) return "text";
        if (mime is "application/json" or "application/xml"
            || mime.EndsWith("+json", StringComparison.Ordinal)
            || mime.EndsWith("+xml", StringComparison.Ordinal)) return "text";
        return null;
    }

    /// <summary>取 Content-Type 里的 charset 参数，小写输出。</summary>
    public static string? ParseCharset(string? contentType)
    {
        var match = CharsetParameter.Match(contentType ?? "");
        return match.Success ? match.Groups[1].Value.Trim().ToLowerInvariant() : null;
    }

    /// <summary>按声明的 charset 取解码器；未知标签必须报错，不静默降级。</summary>
    public static Encoding DecoderForCharset(string? charset)
    {
        if (charset is null) return Encoding.UTF8;
        try
        {
            return charset.ToLowerInvariant() switch
            {
                "utf-8" or "utf8" => Encoding.UTF8,
                // WHATWG TextDecoder 把 iso-8859-1 映射到 windows-1252。
                "iso-8859-1" or "latin1" or "windows-1252" or "us-ascii" => Encoding.GetEncoding(1252),
                "utf-16le" => Encoding.Unicode,
                "utf-16be" => Encoding.BigEndianUnicode,
                _ => Encoding.GetEncoding(charset),
            };
        }
        catch (ArgumentException)
        {
            throw new WebPolicyException("WEB_UNSUPPORTED_CONTENT_TYPE", $"unsupported charset \"{charset}\"");
        }
    }
}
