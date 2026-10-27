namespace Dsh.Http.Proxy.Tests;

using System.Net;

/// <summary>
/// <see cref="ProcessProxyInstall"/> 的行为测试（上游 <c>install.ts</c> 的
/// <c>installProxyFromEnvironment</c> / <c>installGlobalProxy</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>判据全部打在"请求有没有到代理"上，不打在"静态属性被赋了什么值"上。</b> 后者是实现的中间产物：
/// 换一种装法（比如给每个 handler 塞代理）也能让"属性值"看着对，而用户看到的行为完全不同。
/// 所以每条用例都真发一次请求，目标用永不解析的 <c>probe.invalid</c>。
/// </para>
/// <para>
/// <b>上游那两条容易漏的分支各有一条：</b> 直连策略且什么都没装（进程默认一个字都不动）、
/// 直连策略装在已装的一层之上（必须真停掉隧道）。后者是上游注释里点名的
/// "<c>mode: 'off'</c> 不能是静默空操作"。
/// </para>
/// </remarks>
[Collection(ProcessProxyCollection.Name)]
public sealed class ProcessProxyInstallTests
{
    private const string UnresolvableHost = "probe.invalid";

    /// <summary>装上一份代理策略之后，默认 `HttpClient` 的请求真的走代理。</summary>
    [Fact]
    public async Task InstallsTheResolvedPolicyForEveryDefaultHttpClient()
    {
        using var proxy = new LocalProxy();
        var before = HttpClient.DefaultProxy;

        using var restore = ProcessProxyInstall.FromEnvironment(
            Env(("HTTP_PROXY", $"http://127.0.0.1:{proxy.Port}"), ("HTTPS_PROXY", $"http://127.0.0.1:{proxy.Port}")),
            _ => { });

        try
        {
            using var http = new HttpClient();

            var body = await http.GetStringAsync($"http://{UnresolvableHost}/installed");

            Assert.Equal("hello", body);
            Assert.Contains($"GET http://{UnresolvableHost}/installed", proxy.RequestLine, StringComparison.Ordinal);
        }
        finally
        {
            restore.Dispose();
            Assert.Same(before, HttpClient.DefaultProxy);
        }
    }

    /// <summary>每条诊断都原样转出去，而且**发生在装上去之前**。</summary>
    /// <remarks>
    /// <para>
    /// <b>顺序为什么要判。</b> 诊断说的是"这个变量我没认"；若先装再报，用户看到警告的时候策略
    /// 已经在生效了——他会以为那次请求没走代理。判据在回调里读进程默认，与装完之后比**必须是同一个**。
    /// </para>
    /// <para>
    /// <b>环境必须造出**两条**诊断，并且把条数写成字面量。</b> 只造一条时，
    /// "把 <c>foreach</c> 写成只报第一条"的变异照样绿——判据读不出被丢掉的那几条。
    /// 而 <c>expected</c> 是从被测的同一个解析器算出来的，它自己说不出"应该有两条"，
    /// 所以条数得另写字面量钉住（与 §148 同一条）。
    /// </para>
    /// </remarks>
    [Fact]
    public void ReportsEveryDiagnosticBeforeAnythingIsInstalled()
    {
        using var proxy = new LocalProxy();
        var before = HttpClient.DefaultProxy;
        var environment = Env(
            ("ALL_PROXY", "socks4://127.0.0.1:1081"),
            ("HTTP_PROXY", $"http://127.0.0.1:{proxy.Port}"),
            ("HTTPS_PROXY", "socks5://127.0.0.1:1080"));
        var expected = new List<string>();
        foreach (var diagnostic in ProxyResolver.ResolveProxyPolicy(environment).Diagnostics)
        {
            expected.Add(diagnostic.Message);
        }

        Assert.Equal(2, expected.Count);

        var seen = new List<string>();
        var defaultsSeenDuringReport = new List<IWebProxy>();

        using var restore = ProcessProxyInstall.FromEnvironment(environment, message =>
        {
            seen.Add(message);
            defaultsSeenDuringReport.Add(HttpClient.DefaultProxy);
        });

        try
        {
            Assert.Equal(expected, seen);
            Assert.All(defaultsSeenDuringReport, proxyDuringReport => Assert.Same(before, proxyDuringReport));
        }
        finally
        {
            restore.Dispose();
        }
    }

    /// <summary>直连策略装在已装的一层之上：隧道真停了，释放之后又回来。</summary>
    [Fact]
    public async Task ADirectPolicyOverAnInstalledOneStopsProxyingAndRestoresIt()
    {
        using var proxy = new LocalProxy();
        var before = HttpClient.DefaultProxy;

        using var outer = ProcessProxyInstall.Install(new ProxyPolicy
        {
            HttpProxy = $"http://127.0.0.1:{proxy.Port}",
            Source = ProxyPolicySource.Env,
        });

        using (ProcessProxyInstall.Install(ProxyResolver.Direct))
        {
            using var direct = new HttpClient();
            await Assert.ThrowsAnyAsync<HttpRequestException>(
                () => direct.GetStringAsync($"http://{UnresolvableHost}/nested-direct"));
            Assert.Empty(proxy.RequestLine);
        }

        // 内层释放之后，外层那份策略回来——判据还是"请求有没有到代理"。
        using var proxied = new HttpClient();
        var body = await proxied.GetStringAsync($"http://{UnresolvableHost}/nested-restored");
        Assert.Equal("hello", body);

        outer.Dispose();
        Assert.Same(before, HttpClient.DefaultProxy);
    }

    /// <summary>什么都没装时来一份直连策略：进程默认一个字都不动。</summary>
    /// <remarks>
    /// <b>这是上游的早退分支。</b> 没有可停的隧道就不该换代理对象——换掉的代价是"明明没配代理，
    /// 进程默认却被替成了一个我们自己造的直连对象"，用户再设 <see cref="HttpClient.DefaultProxy"/>
    /// 就会被我们释放时覆盖回去。
    /// </remarks>
    [Fact]
    public void ADirectPolicyWithNothingInstalledLeavesTheProcessDefaultAlone()
    {
        var before = HttpClient.DefaultProxy;

        using (ProcessProxyInstall.Install(ProxyResolver.Direct))
        {
            Assert.Same(before, HttpClient.DefaultProxy);
        }

        Assert.Same(before, HttpClient.DefaultProxy);
    }

    /// <summary>还原句柄可以重复释放。</summary>
    /// <remarks>
    /// 清理路径上"拆两遍"是常态（失败分支与 `finally` 各一次）。第二次能抛出去的话，
    /// 一次真正的启动失败会被它盖成"清理失败"，原来的错误就丢了。
    /// </remarks>
    [Fact]
    public async Task DisposingTwiceIsHarmless()
    {
        using var proxy = new LocalProxy();
        var before = HttpClient.DefaultProxy;
        var restore = ProcessProxyInstall.Install(new ProxyPolicy
        {
            HttpProxy = $"http://127.0.0.1:{proxy.Port}",
            Source = ProxyPolicySource.Env,
        });

        restore.Dispose();
        restore.Dispose();

        Assert.Same(before, HttpClient.DefaultProxy);

        using var http = new HttpClient();
        await Assert.ThrowsAnyAsync<HttpRequestException>(
            () => http.GetStringAsync($"http://{UnresolvableHost}/after-double-dispose"));
    }

    private static IProxyEnvironment Env(params (string Name, string Value)[] values)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in values) map[name] = value;
        return new Lookup(map);
    }

    private sealed class Lookup(Dictionary<string, string> map) : IProxyEnvironment
    {
        public string? Get(string name) => map.TryGetValue(name, out var value) ? value : null;
    }
}
