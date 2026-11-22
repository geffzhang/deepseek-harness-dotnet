namespace Dsh.Tools;

/// <summary>
/// SPA 静态服务的路由判定（上游 <c>host/frontend-static</c> 的 <c>serveStatic</c> 里
/// **不碰 HTTP 对象**的那半）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 这是安全边界，不是"顺便判断一下路径"。</b> 判定顺序决定了攻击者能不能读到
/// dist 之外的任意文件，所以顺序本身是判据：
/// </para>
/// <list type="number">
/// <item><b>方法</b>：非 <c>GET</c>/<c>HEAD</c> ⇒ 405。兜底座位只管读；
/// 命名路由自己处理各自的方法，所以这里拒绝而不是"忽略方法"。</item>
/// <item><b>穿越</b>:target 必须是 distRoot 本身（<c>/</c>）或落在它下面 ⇒ 否则 403。</item>
/// <item><b>分派</b>：distRoot 本身或配置的 index 路径 ⇒ 走 index（先鉴权、再渲染）；否则当静态文件读。</item>
/// <item><b>MIME</b>：已知扩展名给对应类型，未知一律 <c>application/octet-stream</c>
/// （不是猜、不是拒绝——猜错类型会让浏览器执行本不该执行的东西）。</item>
/// </list>
/// <para>
/// <b>⚠️ 穿越判定必须用平台分隔符，不能用 <c>'/'</c>。</b> 上游注释写得很明确：
/// <c>resolve()</c> 在 Windows 上产出反斜杠路径，用 <c>'/'</c> 拼后缀会把**每一条合法子路径**
/// 都判成穿越。这是那种"在 macOS 上测全绿、到 Windows 上整个前端 403"的 bug。
/// 本仓用 <see cref="Path.DirectorySeparatorChar"/> 表达同一件事。
/// </para>
/// <para>
/// <b>⚠️ 404 只认"不存在/不是文件"这一族。</b> 其它文件系统失败（权限、I/O）必须**继续往上抛**，
/// 由上层统一处理——把 <c>EACCES</c> 也糊成 404 会让"配置错了"看起来像"文件没了"。
/// </para>
/// </remarks>
public static class StaticRouteResolution
{
    /// <summary>HTML 的类型（index 响应固定用它）。</summary>
    public const string HtmlMime = "text/html; charset=utf-8";

    /// <summary>未知扩展名的类型。</summary>
    public const string OctetStreamMime = "application/octet-stream";

    /// <summary>扩展名到 MIME 的映射（上游 <c>MIME</c> 表，逐条照抄）。</summary>
    private static readonly Dictionary<string, string> MimeByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = HtmlMime,
        [".js"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".json"] = "application/json",
        [".map"] = "application/json",
        [".webmanifest"] = "application/manifest+json",
        // 打包后的 VFS 镜像：按自身字节发出，**绝不**当 Content-Encoding——
        // worker 自己解压正文，传输层再编一次会让它去解一个已经解开的归档。
        [".gz"] = "application/gzip",
    };

    /// <summary>
    /// 一个请求应当得到什么响应（不含正文字节）。
    /// </summary>
    /// <param name="request">路径与方法。</param>
    /// <returns>判定结果。</returns>
    /// <remarks>
    /// <b>⚠️ 判定顺序与上游一致：方法 → 穿越 → 分派。</b> 把穿越放到方法之前，会让
    /// <c>POST /../../etc/passwd</c> 得到 403 而不是 405——两者都能挡住，但**日志与客户端
    /// 行为不同**：405 告诉调用方"这个座位只读"，403 说得像"这个文件不让看"。
    /// </remarks>
    public static StaticRouteDecision Resolve(StaticRouteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!string.Equals(request.Method, "GET", StringComparison.Ordinal)
            && !string.Equals(request.Method, "HEAD", StringComparison.Ordinal))
        {
            return StaticRouteDecision.MethodNotAllowed();
        }

        string target;
        try
        {
            // ⚠️ C# 的 `Path.Combine(root, "/app.js")` 会**返回 `/app.js`**——它把带前导分隔符的
            // 第二段当成绝对路径、直接丢弃第一段。Node 的 `join(root, '/app.js')` 则拼成
            // `root/app.js`。所以必须先去掉前导分隔符，否则每条正常请求都会被判成"落在 root 之外"。
            var relative = request.Pathname.TrimStart('/', '\\');
            target = Path.GetFullPath(Path.Combine(request.DistRoot, relative));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // 形状上就无法解析的路径：按穿越拒，而不是让上层收到一个 500。
            return StaticRouteDecision.Forbidden();
        }

        // ⚠️ 用平台分隔符拼后缀。用 '/' 会在 Windows 上把每条合法子路径都判成穿越。
        var root = request.DistRoot;
        var separator = Path.DirectorySeparatorChar;
        var underRoot = string.Equals(target, root, StringComparison.Ordinal)
            || target.StartsWith(root + separator, StringComparison.Ordinal);

        if (!underRoot) return StaticRouteDecision.Forbidden();

        var isIndex = string.Equals(target, root, StringComparison.Ordinal)
            || string.Equals(target, request.DistIndex, StringComparison.Ordinal);

        return isIndex
            ? StaticRouteDecision.Index()
            : StaticRouteDecision.File(target, MimeFor(target));
    }

    /// <summary>一个文件的 MIME 类型（未知扩展名落 octet-stream）。</summary>
    /// <param name="path">文件路径。</param>
    /// <returns>MIME 类型。</returns>
    public static string MimeFor(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var extension = Path.GetExtension(path);
        return extension.Length > 0 && MimeByExtension.TryGetValue(extension, out var mime)
            ? mime
            : OctetStreamMime;
    }

    /// <summary>
    /// 文件系统失败是否该折成 404。
    /// </summary>
    /// <param name="error">读文件时抛出的异常。</param>
    /// <returns>"不存在/不是文件"这一族返回 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>⚠️ 只认 <see cref="FileNotFoundException"/>、<see cref="DirectoryNotFoundException"/>
    /// 与"目标是目录"。</b> 权限（<see cref="UnauthorizedAccessException"/>）与磁盘 I/O 失败
    /// 必须往上抛——把"配置错了"糊成"文件没了"会让排查方向完全错。
    /// </remarks>
    public static bool IsStaticMiss(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        // ⚠️ 权限错误**不**算 miss：把 EACCES 糊成 404 会让"配置错了"看起来像"文件没了"，
        // 排查方向完全错。它必须往上抛，由上层按服务器错误处理。
        return error is FileNotFoundException or DirectoryNotFoundException;
    }
}

/// <summary>一次静态请求的判定输入。</summary>
/// <param name="Method">HTTP 方法。</param>
/// <param name="Pathname">**已解码**的 URL 路径。</param>
/// <param name="DistRoot">dist 根目录（绝对路径）。</param>
/// <param name="DistIndex">dist 内 index.html 的绝对路径。</param>
public sealed record StaticRouteRequest(string Method, string Pathname, string DistRoot, string DistIndex);

/// <summary>一次静态请求的判定结果。</summary>
/// <param name="Kind">结果种类。</param>
/// <param name="Path">要读的文件（仅 <see cref="StaticRouteKind.File"/>）。</param>
/// <param name="Mime">响应的 MIME（仅 <see cref="StaticRouteKind.File"/>／<see cref="StaticRouteKind.Index"/>）。</param>
public sealed record StaticRouteDecision(StaticRouteKind Kind, string? Path = null, string? Mime = null)
{
    /// <summary>405：这个座位只处理 GET/HEAD。</summary>
    public static StaticRouteDecision MethodNotAllowed() => new(StaticRouteKind.MethodNotAllowed);

    /// <summary>403：目标落在 dist 之外。</summary>
    public static StaticRouteDecision Forbidden() => new(StaticRouteKind.Forbidden);

    /// <summary>index 响应（先鉴权、再渲染）。</summary>
    public static StaticRouteDecision Index() => new(StaticRouteKind.Index, Mime: StaticRouteResolution.HtmlMime);

    /// <summary>静态文件响应。</summary>
    /// <param name="path">文件绝对路径。</param>
    /// <param name="mime">MIME 类型。</param>
    /// <returns>判定结果。</returns>
    public static StaticRouteDecision File(string path, string mime) => new(StaticRouteKind.File, path, mime);
}

/// <summary>静态请求的判定种类。</summary>
public enum StaticRouteKind
{
    /// <summary>405。</summary>
    MethodNotAllowed,

    /// <summary>403。</summary>
    Forbidden,

    /// <summary>index 响应。</summary>
    Index,

    /// <summary>静态文件响应。</summary>
    File,
}
