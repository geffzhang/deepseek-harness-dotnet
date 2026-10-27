namespace Dsh.Http.Proxy.Tests;

/// <summary>
/// 把策略接到 .NET 自己的代理接口上：一个 URL 走不走代理、走哪个。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一面在上游是 <c>proxyRouteFor</c> ＋ <c>createPolicyDispatcher</c>，本仓落到一个
/// <see cref="IWebProxy"/> 上。</b> 为什么可以这么落：undici 要造 <c>Agent</c> / <c>ProxyAgent</c>
/// 是它的传输栈形状；.NET 的 <c>SocketsHttpHandler</c> 直接问 <see cref="IWebProxy"/>，
/// 而且天生按每次请求问一次——不需要工厂。所以这不是"模拟"，是**同一个判定接另一个宿主接口**。
/// </para>
/// <para>
/// <b>"carries the dispatcher already routing" 在 .NET 的表述是"同一实例两侧自洽"。</b>
/// 上游那条判据守的是"分支与请求之间不许发生安装/卸载"；本仓没有全局安装，一个
/// <see cref="PolicyWebProxy"/> 的策略是 <c>init</c>（构造后不可变），所以那条风险在这里
/// 不可能发生——剩下的可判部分是：<see cref="PolicyWebProxy.IsBypassed"/> 与
/// <see cref="PolicyWebProxy.GetProxy"/> 对同一个 URL 永远给出同一个答案。
/// </para>
/// </remarks>
public sealed class PolicyWebProxyTests
{
    private const string HttpProxy = "http://127.0.0.1:7897";
    private const string HttpsProxy = "http://127.0.0.1:7898";

    private static ProxyPolicy Policy(string? http = null, string? https = null, string noProxy = "") =>
        new() { HttpProxy = http, HttpsProxy = https, NoProxy = noProxy, Source = ProxyPolicySource.Env };

    private static Uri Url(string value) => new(value, UriKind.Absolute);

    [Fact]
    public void SendsHttpThroughTheHttpProxy() =>
        Assert.Equal(
            Url(HttpProxy),
            new PolicyWebProxy(Policy(http: HttpProxy)).GetProxy(Url("http://origin.test/probe")));

    [Fact]
    public void SendsHttpsThroughTheHttpsProxy() =>
        Assert.Equal(
            Url(HttpsProxy),
            new PolicyWebProxy(Policy(http: HttpProxy, https: HttpsProxy)).GetProxy(Url("https://origin.test/probe")));

    /// <summary>
    /// 一个 scheme 只看它自己那一格。
    /// </summary>
    /// <remarks>
    /// <b>这里最容易写错的是"https 退回 http 代理"。</b> 那条退回发生在**解析**阶段
    /// （<see cref="ProxyResolver.ResolveProxyPolicy"/>，且只在你没为 https 指名时），
    /// 一旦策略落定，<see cref="ProxyResolver.ProxyForUrl"/> 就只读自己那一格。
    /// 如果这里也退回，用户为 https 指名了一个被拒的代理时，请求会被送到他从没要求过的地址。
    /// </remarks>
    [Fact]
    public void NeverBorrowsTheOtherSchemesProxy()
    {
        var proxy = new PolicyWebProxy(Policy(http: HttpProxy));

        Assert.Null(proxy.GetProxy(Url("https://origin.test/probe")));
        Assert.True(proxy.IsBypassed(Url("https://origin.test/probe")));
    }

    [Fact]
    public void IsDirectForABypassedUrl()
    {
        var proxy = new PolicyWebProxy(Policy(http: HttpProxy, https: HttpsProxy, noProxy: "example.com"));

        Assert.Null(proxy.GetProxy(Url("https://api.example.com/probe")));
        Assert.True(proxy.IsBypassed(Url("https://api.example.com/probe")));
    }

    /// <summary>
    /// 一份"全都代理"的策略，仍然不代理本机。
    /// </summary>
    /// <remarks>
    /// <b>环回是在策略之外单独判的</b>（§154 第五节）：用户写了一份不含环回的 <c>NO_PROXY</c>
    /// 并不能让本机流量走上代理。这条在 <see cref="IWebProxy"/> 这一侧的后果是"这两条必须同时成立"。
    /// </remarks>
    [Fact]
    public void IsDirectForALoopbackUrlUnderAPolicyThatProxiesEverything()
    {
        var proxy = new PolicyWebProxy(Policy(http: HttpProxy, https: HttpsProxy));

        Assert.Null(proxy.GetProxy(Url("http://127.0.0.1:3000/probe")));
        Assert.True(proxy.IsBypassed(Url("http://127.0.0.1:3000/probe")));
    }

    /// <summary>
    /// 两个方法对同一个 URL 永远不自相矛盾。
    /// </summary>
    /// <param name="url">语料。</param>
    /// <remarks>
    /// <b>这条替代了上游的 "carries the dispatcher already routing"。</b> 那条守的是
    /// "分支与请求之间不许有新的安装落地"；本仓的策略在构造时就固定，所以可判的部分变成
    /// "同一个实例的两种问法答案一致"。语料刻意混了 http / https / 被绕过的 / 环回 /
    /// 非 http scheme 五种，否则"两侧都返回真值"也能让一条只判一侧的断言过。
    /// </remarks>
    [Theory]
    [InlineData("http://origin.test/probe")]
    [InlineData("https://origin.test/probe")]
    [InlineData("https://api.example.com/probe")]
    [InlineData("http://127.0.0.1:3000/probe")]
    [InlineData("ftp://origin.test/probe")]
    [InlineData("ws://origin.test/probe")]
    public void AgreesWithItselfOnWhetherAUrlIsProxied(string url)
    {
        var proxy = new PolicyWebProxy(Policy(http: HttpProxy, https: HttpsProxy, noProxy: "example.com"));

        Assert.Equal(proxy.GetProxy(Url(url)) is null, proxy.IsBypassed(Url(url)));
    }

    /// <summary>
    /// 代理地址原样交出去，不归一成别的形状。
    /// </summary>
    /// <remarks>
    /// <see cref="Uri"/> 会给裸主机补一条尾斜杠（<c>http://h:1</c> → <c>http://h:1/</c>），
    /// 所以判据比的是 <see cref="Uri"/> 相等而不是字符串相等——比字符串会把"补了斜杠"
    /// 判成错，那是对 BCL 的行为写判据，不是对我们要的行为。
    /// </remarks>
    [Fact]
    public void HandsBackTheProxyAsAnAbsoluteUri()
    {
        var resolved = new PolicyWebProxy(Policy(http: HttpProxy)).GetProxy(Url("http://origin.test/probe"));

        Assert.NotNull(resolved);
        Assert.True(resolved.IsAbsoluteUri);
        Assert.Equal(HttpProxy, resolved.GetLeftPart(UriPartial.Authority));
    }

    /// <summary>
    /// 代理 URL 里的 userinfo 不会自动变成认证凭据。
    /// </summary>
    /// <remarks>
    /// <b>这是一处载体差（<c>C209</c>）</b>：上游 <c>ProxyAgent({ uri })</c> 会从 URI 里取凭据，
    /// 而 .NET 的 handler 只认 <see cref="PolicyWebProxy.Credentials"/>。两件事都要钉住——
    /// 凭据默认是 <see langword="null"/>（匿名），而 userinfo 仍然留在返回的 URI 上
    /// （调用方要看得到它，才能决定要不要自己设 <c>Credentials</c>）。
    /// </remarks>
    [Fact]
    public void LeavesCredentialsUnsetWhileKeepingTheUserInfoOnTheUri()
    {
        var proxy = new PolicyWebProxy(Policy(http: "http://user:secret@127.0.0.1:7897"));
        var resolved = proxy.GetProxy(Url("http://origin.test/probe"));

        Assert.Null(proxy.Credentials);
        Assert.Equal("user:secret", resolved?.UserInfo);
    }

    [Fact]
    public void RoutesNothingUnderADirectPolicy()
    {
        var proxy = new PolicyWebProxy(ProxyResolver.Direct);

        Assert.Null(proxy.GetProxy(Url("http://origin.test/probe")));
        Assert.True(proxy.IsBypassed(Url("http://origin.test/probe")));
    }

    [Fact]
    public void RejectsAMissingDestination()
    {
        var proxy = new PolicyWebProxy(Policy(http: HttpProxy));

        Assert.Throws<ArgumentNullException>(() => proxy.GetProxy(null!));
        Assert.Throws<ArgumentNullException>(() => proxy.IsBypassed(null!));
    }
}
