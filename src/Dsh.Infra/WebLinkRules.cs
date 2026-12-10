namespace Dsh.Infra;

/// <summary>Web 搜索来源链接的纯规则；React 渲染与安全属性装配由宿主负责。</summary>
public static class WebLinkRules
{
    /// <summary>
    /// 可生成外链的 href：只有 JS URL 解析出的 http:/https: 协议才安全。
    /// 解析失败或别的协议返回 null，宿主据此渲染纯文本。
    /// </summary>
    public static string? SafeHref(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        return uri.Scheme is "http" or "https" ? url : null;
    }

    /// <summary>
    /// 链接可见文案：title 非空优先；否则取 URL hostname；解析失败或空 hostname
    /// （file:/data:/javascript:/mailto: 等无权限部分的协议）回退原 URL，保证不空。
    /// </summary>
    public static string LinkLabel(string url, string? title)
    {
        if (!string.IsNullOrEmpty(title)) return title;
        return HostnameOf(url) ?? url;
    }

    /// <summary>
    /// 按 JS URL.hostname 语义取主机：仅 http(s) 等带权限部分的 URL 有 hostname；
    /// mailto:/file:/data: 等在 JS 里都是空串。绝不返回空串，避免和「没有 hostname」混淆。
    /// </summary>
    private static string? HostnameOf(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("http" or "https")) return null;
        return uri.Host.Length == 0 ? null : uri.Host;
    }
}
