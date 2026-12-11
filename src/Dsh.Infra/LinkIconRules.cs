namespace Dsh.Infra;

/// <summary>可点击产物链接的前导字形分类。</summary>
public enum LinkIconKind
{
    Url,
    Folder,
    Code,
    Image,
    Document,
    Other,
}

/// <summary>已知外链站点的标记；只投影标记身份，不复制 simple-icons 的 path 数据。</summary>
public enum SiteMark
{
    Aliexpress,
    Apple,
    Baidu,
    Bilibili,
    Csdn,
    Duckduckgo,
    Ebay,
    Facebook,
    Github,
    Gitlab,
    Google,
    Instagram,
    Juejin,
    MdnWebDocs,
    Netflix,
    Npm,
    Pypi,
    Qq,
    Quora,
    Reddit,
    SinaWeibo,
    Spotify,
    StackOverflow,
    Taobao,
    Telegram,
    Tiktok,
    V2ex,
    Wechat,
    Whatsapp,
    Wikipedia,
    X,
    YCombinator,
    Youtube,
    Zhihu,
}

/// <summary>链接图标最终投影；不含 SVG path、React、DOM 与 CSS。</summary>
/// <param name="Kind">链接分类。</param>
/// <param name="Site">命中的站点标记；只有 url 且 host 已知时非空。</param>
/// <param name="Artwork">字形身份 token；站点命中时与 <paramref name="Site"/> 同名小写。</param>
/// <param name="ViewBox">站点标记与常规字形各有自己的 viewBox。</param>
/// <param name="Fill">站点标记为 currentColor；常规字形为 none。</param>
/// <param name="Stroke">常规字形为 currentColor；站点标记为 null。</param>
/// <param name="StrokeWidth">regular 为 1，medium 为 1.3；站点标记不使用描边。</param>
/// <param name="Size">正方形边长。</param>
/// <param name="ClassName">调用方 class；空串不进入投影。</param>
/// <param name="AriaHidden">装饰性图标恒为 true。</param>
public sealed record LinkIconProjection(
    LinkIconKind Kind,
    SiteMark? Site,
    string Artwork,
    string ViewBox,
    string Fill,
    string? Stroke,
    double StrokeWidth,
    int Size,
    string? ClassName,
    bool AriaHidden);

/// <summary>
/// 上游 LinkIcon/SiteGlyph 的可观察选择规则：路径→链接分类、外链 host→站点标记、
/// regular/medium 字形投影。复用 <see cref="FileTypeRules"/> 与
/// <see cref="CodeFileTypes.IsLinkCodeExtension(string)"/>，不另造分类表。
/// </summary>
public static class LinkIconRules
{
    public const int DefaultSize = 14;
    public const double RegularStroke = 1d;
    public const double MediumStroke = 1.3d;
    public const string SiteViewBox = "-2 -2 28 28";
    public const string ArtworkViewBox = "0 0 16 16";
    public const string CurrentColor = "currentColor";
    public const string NoFill = "none";

    // host 后缀 → 站点标记。longest matching suffix wins，所以 weixin.qq.com
    // 拿 Wechat 而不是 qq.com 的 Qq；重复标记是别名，不是新站点。
    private static readonly Dictionary<string, SiteMark> SiteHosts = new(StringComparer.Ordinal)
    {
        ["github.com"] = SiteMark.Github,
        ["github.io"] = SiteMark.Github,
        ["raw.githubusercontent.com"] = SiteMark.Github,
        ["gitlab.com"] = SiteMark.Gitlab,
        ["npmjs.com"] = SiteMark.Npm,
        ["pypi.org"] = SiteMark.Pypi,
        ["stackoverflow.com"] = SiteMark.StackOverflow,
        ["developer.mozilla.org"] = SiteMark.MdnWebDocs,
        ["wikipedia.org"] = SiteMark.Wikipedia,
        ["news.ycombinator.com"] = SiteMark.YCombinator,
        ["youtube.com"] = SiteMark.Youtube,
        ["youtu.be"] = SiteMark.Youtube,
        ["x.com"] = SiteMark.X,
        ["twitter.com"] = SiteMark.X,
        ["bilibili.com"] = SiteMark.Bilibili,
        ["zhihu.com"] = SiteMark.Zhihu,
        ["juejin.cn"] = SiteMark.Juejin,
        ["csdn.net"] = SiteMark.Csdn,
        ["google.com"] = SiteMark.Google,
        ["baidu.com"] = SiteMark.Baidu,
        ["duckduckgo.com"] = SiteMark.Duckduckgo,
        ["tiktok.com"] = SiteMark.Tiktok,
        ["netflix.com"] = SiteMark.Netflix,
        ["spotify.com"] = SiteMark.Spotify,
        ["facebook.com"] = SiteMark.Facebook,
        ["instagram.com"] = SiteMark.Instagram,
        ["reddit.com"] = SiteMark.Reddit,
        ["telegram.org"] = SiteMark.Telegram,
        ["t.me"] = SiteMark.Telegram,
        ["weixin.qq.com"] = SiteMark.Wechat,
        ["qq.com"] = SiteMark.Qq,
        ["whatsapp.com"] = SiteMark.Whatsapp,
        ["wa.me"] = SiteMark.Whatsapp,
        ["weibo.com"] = SiteMark.SinaWeibo,
        ["taobao.com"] = SiteMark.Taobao,
        ["aliexpress.com"] = SiteMark.Aliexpress,
        ["ebay.com"] = SiteMark.Ebay,
        ["quora.com"] = SiteMark.Quora,
        ["v2ex.com"] = SiteMark.V2ex,
        ["apple.com"] = SiteMark.Apple,
    };

    /// <summary>按文件扩展名给链接分类；url/folder 只能由调用方显式指定。</summary>
    public static LinkIconKind ClassifyPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var type = FileTypeRules.ClassifyFileType(path);
        var extension = FileTypeRules.FileExtension(path);
        if (CodeFileTypes.IsCodeFileType(type))
        {
            return CodeFileTypes.IsLinkCodeExtension(extension) ? LinkIconKind.Code : LinkIconKind.Other;
        }

        if (extension.Length == 0) return LinkIconKind.Other;
        return type switch
        {
            "code" or "html" => LinkIconKind.Code,
            "image" => LinkIconKind.Image,
            "excel" or "pdf" or "ppt" or "word" => LinkIconKind.Document,
            "markdown" or "other" or "video" => LinkIconKind.Other,
            _ => LinkIconKind.Other,
        };
    }

    /// <summary>只有绝对 http(s) URL 的 host 能命中站点标记；大小写不敏感，最长后缀优先。</summary>
    public static SiteMark? SiteOf(string? href)
    {
        if (string.IsNullOrEmpty(href)) return null;
        if (!Uri.TryCreate(href, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("http" or "https")) return null;
        if (uri.Host.Length == 0) return null;

        var host = uri.Host.ToLowerInvariant();
        SiteMark? match = null;
        var matched = 0;
        foreach (var (suffix, mark) in SiteHosts)
        {
            if (suffix.Length <= matched) continue;
            if (host != suffix && !host.EndsWith("." + suffix, StringComparison.Ordinal)) continue;
            match = mark;
            matched = suffix.Length;
        }

        return match;
    }

    /// <summary>regular 描边的链接图标投影。</summary>
    public static LinkIconProjection ProjectRegular(
        LinkIconKind kind,
        string? href = null,
        int size = DefaultSize,
        string? className = null) => Project(kind, href, size, className, RegularStroke);

    /// <summary>medium 描边的链接图标投影；站点标记不用描边。</summary>
    public static LinkIconProjection ProjectMedium(
        LinkIconKind kind,
        string? href = null,
        int size = DefaultSize,
        string? className = null) => Project(kind, href, size, className, MediumStroke);

    private static LinkIconProjection Project(
        LinkIconKind kind,
        string? href,
        int size,
        string? className,
        double strokeWidth)
    {
        var site = kind == LinkIconKind.Url ? SiteOf(href) : null;
        if (site is not null)
        {
            return new LinkIconProjection(
                kind,
                site,
                TokenOf(site.Value),
                SiteViewBox,
                CurrentColor,
                null,
                strokeWidth,
                size,
                string.IsNullOrEmpty(className) ? null : className,
                true);
        }

        return new LinkIconProjection(
            kind,
            null,
            ArtworkToken(kind),
            ArtworkViewBox,
            NoFill,
            CurrentColor,
            strokeWidth,
            size,
            string.IsNullOrEmpty(className) ? null : className,
            true);
    }

    private static string ArtworkToken(LinkIconKind kind) => kind switch
    {
        LinkIconKind.Url => "globe",
        LinkIconKind.Folder => "folder",
        LinkIconKind.Code => "code-brackets",
        LinkIconKind.Image => "photo",
        LinkIconKind.Document => "paper-doc",
        LinkIconKind.Other => "paper",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unsupported link icon kind"),
    };

    private static string TokenOf(SiteMark mark) => mark switch
    {
        SiteMark.Aliexpress => "aliexpress",
        SiteMark.Apple => "apple",
        SiteMark.Baidu => "baidu",
        SiteMark.Bilibili => "bilibili",
        SiteMark.Csdn => "csdn",
        SiteMark.Duckduckgo => "duckduckgo",
        SiteMark.Ebay => "ebay",
        SiteMark.Facebook => "facebook",
        SiteMark.Github => "github",
        SiteMark.Gitlab => "gitlab",
        SiteMark.Google => "google",
        SiteMark.Instagram => "instagram",
        SiteMark.Juejin => "juejin",
        SiteMark.MdnWebDocs => "mdnwebdocs",
        SiteMark.Netflix => "netflix",
        SiteMark.Npm => "npm",
        SiteMark.Pypi => "pypi",
        SiteMark.Qq => "qq",
        SiteMark.Quora => "quora",
        SiteMark.Reddit => "reddit",
        SiteMark.SinaWeibo => "sinaweibo",
        SiteMark.Spotify => "spotify",
        SiteMark.StackOverflow => "stackoverflow",
        SiteMark.Taobao => "taobao",
        SiteMark.Telegram => "telegram",
        SiteMark.Tiktok => "tiktok",
        SiteMark.V2ex => "v2ex",
        SiteMark.Wechat => "wechat",
        SiteMark.Whatsapp => "whatsapp",
        SiteMark.Wikipedia => "wikipedia",
        SiteMark.X => "x",
        SiteMark.YCombinator => "ycombinator",
        SiteMark.Youtube => "youtube",
        SiteMark.Zhihu => "zhihu",
        _ => throw new ArgumentOutOfRangeException(nameof(mark), mark, "unsupported site mark"),
    };
}
