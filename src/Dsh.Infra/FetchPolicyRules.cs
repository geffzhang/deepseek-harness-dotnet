namespace Dsh.Infra;

using System.Text.RegularExpressions;

/// <summary>fetch 策略拒绝（上游 WebError 的 code/message 二元组）。</summary>
public sealed class FetchPolicyException(string code, string message) : Exception(message)
{
    /// <summary>稳定的机器可读错误码。</summary>
    public string Code { get; } = code;
}

/// <summary>HTTP fetch 的 URL 与 Content-Type 纯策略。</summary>
public static class FetchPolicyRules
{
    /// <summary>最大请求 URL 长度。</summary>
    public const int MaxUrlLength = 2048;

    private static readonly Regex Charset = new(@";\s*charset\s*=\s*""?([^"";]+)""?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>解析 URL；只接受 http(s)，且不能内嵌凭据。</summary>
    public static Uri ParseFetchUrl(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Uri url;
        try
        {
            url = new Uri(input, UriKind.Absolute);
        }
        catch (UriFormatException)
        {
            throw new FetchPolicyException("WEB_INVALID_URL", $"invalid URL: {input}");
        }
        if (url.Scheme is not ("http" or "https"))
        {
            throw new FetchPolicyException(
                "WEB_INVALID_URL",
                $"unsupported URL scheme \"{url.Scheme}\" (only http and https are allowed)");
        }
        if (url.UserInfo.Length > 0)
        {
            throw new FetchPolicyException("WEB_BLOCKED_URL", "credentials in URLs are not allowed");
        }
        return url;
    }

    /// <summary>网络前完整校验：先长度，再协议与凭据。</summary>
    public static Uri ValidateFetchUrl(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Length > MaxUrlLength)
        {
            throw new FetchPolicyException("WEB_INVALID_URL", $"URL exceeds the maximum length of {MaxUrlLength}");
        }
        return ParseFetchUrl(input);
    }

    /// <summary>协议、主机名与端口全同才算同源。</summary>
    public static bool IsSameOrigin(Uri a, Uri b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a.Scheme == b.Scheme && a.Host == b.Host && a.Port == b.Port;
    }

    /// <summary>把响应 Content-Type 归入可解码的 html / text，或不可解码。</summary>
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

    /// <summary>取 Content-Type 的 charset 参数（小写），缺席返回 null。</summary>
    public static string? ParseCharset(string? contentType)
    {
        var match = Charset.Match(contentType ?? "");
        return match.Success ? match.Groups[1].Value.Trim().ToLowerInvariant() : null;
    }
}
