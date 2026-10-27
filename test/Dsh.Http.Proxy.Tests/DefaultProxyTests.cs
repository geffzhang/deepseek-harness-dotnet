namespace Dsh.Http.Proxy.Tests;

/// <summary>
/// <see cref="HttpClient.DefaultProxy"/> 的五条实测语义——`C208` 的落点就是靠它们定的。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一份是"先量再写"留下的证据，不是装饰。</b> `C208` 原先写"进程级安装在 .NET 没有对应物"，
/// 那是一个**没量过**的结论：<see cref="HttpClient.DefaultProxy"/> 是可写的静态
/// <see cref="IWebProxy"/>，形状与 undici 的 <c>setGlobalDispatcher</c> 同源。五条各测一件事，
/// 其中三条（默认 handler、裸 <see cref="SocketsHttpHandler"/>、<c>UseProxy = false</c>）划出了
/// 它**管到哪为止**；第四条（直连策略真的停掉隧道）是上游那句"<c>mode: 'off'</c> 不能是静默空操作"。
/// </para>
/// <para>
/// <b>为什么必须真发一次请求。</b> "把静态属性设上去了"不等于"请求真的走了代理"——那正是本片要判的
/// 因果关系。假代理 ＋ 永不解析的目标域（<c>probe.invalid</c>）让两个方向都能断：走代理 ⇒ 拿到
/// <c>hello</c>，直连 ⇒ 解析失败。
/// </para>
/// <para>
/// ⚠️ <b>整类进 <see cref="ProcessProxyCollection"/>。</b> <see cref="HttpClient.DefaultProxy"/>
/// 是**进程级**静态属性，两个测试类并行会互相看到对方的策略——症状是随机的红与随机的绿。
/// </para>
/// </remarks>
[Collection(ProcessProxyCollection.Name)]
public sealed class DefaultProxyTests
{
    private const string UnresolvableHost = "probe.invalid";

    /// <summary>显式给 handler 的代理当然生效（对照组：证明假代理本身是活的）。</summary>
    [Fact]
    public async Task AnExplicitHandlerProxyIsUsed()
    {
        using var proxy = new LocalProxy();
        using var http = new HttpClient(new SocketsHttpHandler
        {
            Proxy = new PolicyWebProxy(Proxied(proxy.Port)),
            UseProxy = true,
        });

        var body = await http.GetStringAsync($"http://{UnresolvableHost}/explicit");

        Assert.Equal("hello", body);
        Assert.Contains($"GET http://{UnresolvableHost}/explicit", proxy.RequestLine, StringComparison.Ordinal);
    }

    /// <summary>`new HttpClient()`（默认 handler）取得到进程级默认代理。</summary>
    [Fact]
    public async Task TheProcessDefaultIsPickedUpByTheDefaultHandler()
    {
        using var proxy = new LocalProxy();
        var previous = HttpClient.DefaultProxy;
        HttpClient.DefaultProxy = new PolicyWebProxy(Proxied(proxy.Port));
        try
        {
            using var http = new HttpClient();

            var body = await http.GetStringAsync($"http://{UnresolvableHost}/default");

            Assert.Equal("hello", body);
            Assert.Contains($"GET http://{UnresolvableHost}/default", proxy.RequestLine, StringComparison.Ordinal);
        }
        finally
        {
            HttpClient.DefaultProxy = previous;
        }
    }

    /// <summary>裸 `SocketsHttpHandler`（不设 `Proxy`、`UseProxy` 默认开）也取得到它。</summary>
    /// <remarks>
    /// <b>这一条是"装在哪一层"的关键。</b> 消费者普遍会自己 new 一个 handler 来设超时/连接池；
    /// 若它们取不到进程默认，那么"进程级安装"就只对 `new HttpClient()` 生效——覆盖范围会小到没用。
    /// </remarks>
    [Fact]
    public async Task TheProcessDefaultIsPickedUpByABareSocketsHttpHandler()
    {
        using var proxy = new LocalProxy();
        var previous = HttpClient.DefaultProxy;
        HttpClient.DefaultProxy = new PolicyWebProxy(Proxied(proxy.Port));
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler());

            var body = await http.GetStringAsync($"http://{UnresolvableHost}/bare");

            Assert.Equal("hello", body);
            Assert.Contains($"GET http://{UnresolvableHost}/bare", proxy.RequestLine, StringComparison.Ordinal);
        }
        finally
        {
            HttpClient.DefaultProxy = previous;
        }
    }

    /// <summary>`UseProxy = false` 绕过进程级默认——覆盖范围到这里为止。</summary>
    [Fact]
    public async Task UseProxyFalseBypassesTheProcessDefault()
    {
        using var proxy = new LocalProxy();
        var previous = HttpClient.DefaultProxy;
        HttpClient.DefaultProxy = new PolicyWebProxy(Proxied(proxy.Port));
        try
        {
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });

            await Assert.ThrowsAnyAsync<HttpRequestException>(
                () => http.GetStringAsync($"http://{UnresolvableHost}/bypass"));

            Assert.Empty(proxy.RequestLine);
        }
        finally
        {
            HttpClient.DefaultProxy = previous;
        }
    }

    /// <summary>把进程默认换成一个**直连**策略，隧道真的停了。</summary>
    /// <remarks>
    /// 上游那句"直连策略装在已装的一层之上必须真的停掉，否则 <c>mode: 'off'</c> 是静默空操作"，
    /// 在 .NET 这一侧落实成"换上一个 `GetProxy` 恒返回 <see langword="null"/> 的对象"。
    /// 只改一个自己记的变量是不够的——这条判据读的是**请求有没有到代理**。
    /// </remarks>
    [Fact]
    public async Task ADirectPolicyOverAnInstalledOneStopsProxying()
    {
        using var proxy = new LocalProxy();
        var previous = HttpClient.DefaultProxy;
        HttpClient.DefaultProxy = new PolicyWebProxy(Proxied(proxy.Port));
        HttpClient.DefaultProxy = new PolicyWebProxy(ProxyResolver.Direct);
        try
        {
            using var http = new HttpClient();

            await Assert.ThrowsAnyAsync<HttpRequestException>(
                () => http.GetStringAsync($"http://{UnresolvableHost}/direct"));

            Assert.Empty(proxy.RequestLine);
        }
        finally
        {
            HttpClient.DefaultProxy = previous;
        }
    }

    internal static ProxyPolicy Proxied(int port) => new()
    {
        HttpProxy = $"http://127.0.0.1:{port}",
        HttpsProxy = $"http://127.0.0.1:{port}",
        NoProxy = string.Empty,
        Source = ProxyPolicySource.Env,
    };
}

/// <summary>碰进程级静态属性的测试类都进这一个集合（串行）。</summary>
/// <remarks>
/// <see cref="HttpClient.DefaultProxy"/> 是进程级状态：两个类并行会互相看到对方的策略，
/// 症状是随机的红或随机的绿。与 `Dsh.Cli.Tests` 的 <c>ProcessStateCollection</c> 同一个理由。
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessProxyCollection
{
    /// <summary>集合名。</summary>
    public const string Name = "process-proxy";
}
