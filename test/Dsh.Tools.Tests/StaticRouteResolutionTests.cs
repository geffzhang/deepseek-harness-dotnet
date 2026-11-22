namespace Dsh.Tools.Tests;

/// <summary>
/// 静态服务路由判定（上游 <c>host/frontend-static</c> 的 <c>serveStatic</c> 纯逻辑核）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 上游只有一条 e2e 判据（真起 HTTP server），所以本组判据是自建的。</b>
/// 但它钉的是**安全边界**：判定顺序、穿越拒绝、MIME 兜底、404 白名单。这类逻辑
/// 不测等于没写——出错的后果是"能读到 dist 之外的任意文件"。
/// </para>
/// <para>
/// <b>⚠️ 穿越判定必须用平台分隔符。</b> 这是上游注释里点名的 Windows 坑，判据用
/// <see cref="Path.DirectorySeparatorChar"/> 构造合法子路径来钉它。
/// </para>
/// </remarks>
public sealed class StaticRouteResolutionTests
{
    /// <summary>一个平台无关的 dist 根（用临时目录形状，避免硬编码盘符）。</summary>
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "dist"));

    private static readonly string Index = Path.Combine(Root, "index.html");

    private static StaticRouteDecision Resolve(string method, string pathname) =>
        StaticRouteResolution.Resolve(new StaticRouteRequest(method, pathname, Root, Index));

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("DELETE")]
    [InlineData("PATCH")]
    public void RejectsNonGetAndHeadWithMethodNotAllowed(string method)
    {
        // 兜底座位只管读；命名路由自己处理各自的方法。
        Assert.Equal(StaticRouteKind.MethodNotAllowed, Resolve(method, "/app.js").Kind);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    public void AcceptsGetAndHead(string method)
    {
        Assert.Equal(StaticRouteKind.File, Resolve(method, "/app.js").Kind);
    }

    [Fact]
    public void RejectsTraversalAfterTheMethodCheck()
    {
        // ⚠️ 顺序是 方法 → 穿越 → 分派（与上游一致）。
        //    GET 带穿越路径 ⇒ 403（挡住了，且说得清是"路径不许"）。
        Assert.Equal(StaticRouteKind.Forbidden, Resolve("GET", "/../../etc/passwd").Kind);

        // ⚠️ POST 带穿越路径 ⇒ **405 而不是 403**：方法检查排在前面。
        //    两者都能挡住，但 405 准确表达"这个座位只读"；若顺序反了，
        //    调用方会以为"路径有问题"而去改路径，实际是方法不对。
        Assert.Equal(StaticRouteKind.MethodNotAllowed, Resolve("POST", "/../../etc/passwd").Kind);
    }

    [Fact]
    public void RejectsAbsolutePathsOutsideTheRoot()
    {
        var outside = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "elsewhere", "secret.txt"));
        Assert.Equal(StaticRouteKind.Forbidden, Resolve("GET", outside).Kind);
    }

    [Fact]
    public void ServesTheRootAndTheConfiguredIndexAsIndexResponses()
    {
        // dist 根本身就是 index。
        Assert.Equal(StaticRouteKind.Index, Resolve("GET", "/").Kind);

        // 显式配置的 index.html 也是 index（走鉴权＋渲染，不是当普通文件读）。
        Assert.Equal(StaticRouteKind.Index, Resolve("GET", "/index.html").Kind);

        // 两者都是 HTML 类型。
        Assert.Equal(StaticRouteResolution.HtmlMime, Resolve("GET", "/").Mime);
    }

    [Fact]
    public void ServesNestedFilesUnderTheRootWithoutCallingThemTraversal()
    {
        // ⚠️ 这条钉的是 Windows 坑：用 '/' 拼后缀会把这条合法子路径判成穿越。
        var decision = Resolve("GET", "/assets/main.js");

        Assert.Equal(StaticRouteKind.File, decision.Kind);
        Assert.Equal(Path.Combine(Root, "assets", "main.js"), decision.Path);
    }

    [Theory]
    [InlineData("/app.js", "text/javascript; charset=utf-8")]
    [InlineData("/app.css", "text/css; charset=utf-8")]
    [InlineData("/logo.svg", "image/svg+xml")]
    [InlineData("/data.json", "application/json")]
    [InlineData("/app.js.map", "application/json")]
    [InlineData("/site.webmanifest", "application/manifest+json")]
    [InlineData("/vfs.gz", "application/gzip")]
    public void MapsKnownExtensionsToTheirTypes(string path, string expected)
    {
        Assert.Equal(expected, Resolve("GET", path).Mime);
    }

    [Theory]
    [InlineData("/file.unknown")]
    [InlineData("/no-extension")]
    [InlineData("/archive.tar")]
    public void ShipsUnknownExtensionsAsOctetStream(string path)
    {
        // 未知扩展名不猜类型、也不拒绝——猜错会让浏览器执行本不该执行的东西。
        Assert.Equal(StaticRouteResolution.OctetStreamMime, Resolve("GET", path).Mime);
    }

    [Theory]
    [InlineData("app.JS", "text/javascript; charset=utf-8")]
    [InlineData("APP.CSS", "text/css; charset=utf-8")]
    public void MatchesExtensionsCaseInsensitively(string path, string expected)
    {
        // MIME 查表按**大小写不敏感**：`.JS` 与 `.js` 是同一个类型。
        // 这条直接问 `MimeFor`，不经过 `Resolve`——它是 public 的独立能力，
        // 别的地方（比如别的前端静态服务）也会直接用它。
        Assert.Equal(expected, StaticRouteResolution.MimeFor(path));
    }

    [Fact]
    public void MimeForHandlesPathsWithoutAnExtension()
    {
        // 没有扩展名的路径：不用 Path.GetExtension 的空串去查表，直接落 octet-stream。
        Assert.Equal(StaticRouteResolution.OctetStreamMime, StaticRouteResolution.MimeFor("LICENSE"));
        Assert.Equal(StaticRouteResolution.OctetStreamMime, StaticRouteResolution.MimeFor("/a/b/README"));
    }

    [Fact]
    public void TreatsAMissingFileAsA404ButNotAPermissionFailure()
    {
        Assert.True(StaticRouteResolution.IsStaticMiss(new FileNotFoundException()));
        Assert.True(StaticRouteResolution.IsStaticMiss(new DirectoryNotFoundException()));

        // ⚠️ 权限与 I/O 失败必须往上抛：把 EACCES 糊成 404 会让"配置错了"看起来像"文件没了"。
        Assert.False(StaticRouteResolution.IsStaticMiss(new UnauthorizedAccessException()));
        Assert.False(StaticRouteResolution.IsStaticMiss(new IOException()));
    }
}
