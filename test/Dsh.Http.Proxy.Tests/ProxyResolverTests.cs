namespace Dsh.Http.Proxy.Tests;

/// <summary>
/// 出站代理策略：环境怎么变成策略、策略怎么回答"这个 URL 走不走代理"。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层的判据全落在"那个字符串/那个布尔"上。</b> 上游 <c>policy.spec.ts</c> 56 次执行、
/// <c>matcher-parity.spec.ts</c> 9 行语料，本仓逐条对上。它没有"接上去之后会怎样"这一面——
/// 那一面在 <see cref="PolicyWebProxyTests"/>（B4.20 起接到 <c>IWebProxy</c> 上），
/// 而"装到进程级 dispatcher"仍然没有对应物（`C208`）。
/// </para>
/// <para>
/// <b>期望值全部从上游读来，不是算来的。</b> 尤其 <c>noProxy</c> 那几串：
/// <c>example.com,localhost,127.0.0.1,::1,[::1]</c> 的顺序就是 <see cref="ProxyResolver.LoopbackNoProxy"/>
/// 的顺序，改一下顺序就红——这是刻意的，因为那个字符串会被交给下游的匹配器。
/// </para>
/// </remarks>
public sealed class ProxyResolverTests
{
    private const string Proxy = "http://127.0.0.1:7897";
    private const string Other = "http://127.0.0.1:8080";

    /// <summary>一个假环境。<paramref name="foldCase"/> 决定大小写算不算同一件事。</summary>
    private sealed class Lookup(Dictionary<string, string> map, bool foldCase) : IProxyEnvironment
    {
        public string? Get(string name) =>
            map.TryGetValue(foldCase ? name.ToUpperInvariant() : name, out var value) ? value : null;
    }

    private static IProxyEnvironment Env(bool foldCase, params (string Name, string Value)[] values)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            // 折叠的实现里，两个拼写就是同一个变量 ⇒ 后写的赢（上游夹具也是这么造的）。
            map[foldCase ? name.ToUpperInvariant() : name] = value;
        }

        return new Lookup(map, foldCase);
    }

    private static IProxyEnvironment Env(params (string Name, string Value)[] values) => Env(foldCase: false, values);

    private static Uri Url(string value) => new(value, UriKind.Absolute);

    // ── 环回路由（上游 describe('loopback routing')，16 次执行）────────────────

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.2")]
    [InlineData("127.0.0.53")]
    [InlineData("127.255.255.254")]
    [InlineData("localhost")]
    [InlineData("app.localhost")]
    [InlineData("[::1]")]
    [InlineData("[::ffff:127.0.0.1]")]
    [InlineData("0.0.0.0")]
    public void NeverRoutesALoopbackHostThroughAProxy(string host)
    {
        var policy = new ProxyPolicy
        {
            HttpProxy = Proxy,
            HttpsProxy = Proxy,
            NoProxy = string.Empty,
            Source = ProxyPolicySource.Env,
        };

        // 这份策略的 noProxy 是空的：环回是**独立于**绕过列表的一条规则。
        Assert.Null(ProxyResolver.ProxyForUrl(policy, Url($"http://{host}:8080/")));
    }

    [Theory]
    [InlineData("128.0.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("[::ffff:10.0.0.1]")]
    [InlineData("notlocalhost")]
    [InlineData("example.com")]
    public void StillRoutesAHostThatIsNotThisMachine(string host) =>
        Assert.Equal(Proxy, ProxyResolver.ProxyForUrl(
            new ProxyPolicy { HttpProxy = Proxy, HttpsProxy = Proxy, Source = ProxyPolicySource.Env },
            Url($"http://{host}:8080/")));

    [Fact]
    public void RejectsAnOutOfRangeOctetInsteadOfReadingItAsLoopback()
    {
        // `127.999.1.1` 与 `1270.0.0.1` 都以 "127" 开头：用 `StartsWith("127.")` 或者
        // 把整段直接当数字读，两条都会误判成环回。
        Assert.False(ProxyResolver.IsLoopbackHost("127.999.1.1"));
        Assert.False(ProxyResolver.IsLoopbackHost("1270.0.0.1"));
    }

    [Fact]
    public void ReadsAnIpv4MappedAddressInEitherSpelling()
    {
        // URL 会把点分尾巴归一成十六进制组，但读绕过列表或读配置值的调用方手里是点分形式；
        // 两种写法是同一个地址。
        Assert.True(ProxyResolver.IsLoopbackHost("::ffff:127.0.0.1"));
        Assert.True(ProxyResolver.IsLoopbackHost("::ffff:7f00:1"));
        Assert.False(ProxyResolver.IsLoopbackHost("::ffff:10.0.0.1"));
        Assert.False(ProxyResolver.IsLoopbackHost("::ffff:a00:1"));
    }

    // ── 策略解析（上游 describe('resolveProxyPolicy')，16 次执行）──────────────

    [Fact]
    public void ResolvesNothingWhenTheEnvironmentCarriesNoProxy()
    {
        var resolution = ProxyResolver.ResolveProxyPolicy(Env());

        Assert.Equal(ProxyResolver.Direct, resolution.Policy);
        Assert.Empty(resolution.Diagnostics);
    }

    [Fact]
    public void ReadsBothSchemesAndMergesLoopbackIntoTheBypassList()
    {
        var resolution = ProxyResolver.ResolveProxyPolicy(
            Env(("HTTP_PROXY", Proxy), ("HTTPS_PROXY", Other), ("NO_PROXY", "example.com")));

        Assert.Equal(Proxy, resolution.Policy.HttpProxy);
        Assert.Equal(Other, resolution.Policy.HttpsProxy);

        // 字面量，不是拼出来的：这个字符串会被交给下游的匹配器，顺序与内容都是契约。
        Assert.Equal("example.com,localhost,127.0.0.1,::1,[::1]", resolution.Policy.NoProxy);
        Assert.Equal(ProxyPolicySource.Env, resolution.Policy.Source);
    }

    [Fact]
    public void PrefersTheLowercaseNameWhenTheEnvironmentDoesNotFold()
    {
        var resolution = ProxyResolver.ResolveProxyPolicy(
            Env(("http_proxy", Proxy), ("HTTP_PROXY", Other)));

        Assert.Equal(Proxy, resolution.Policy.HttpProxy);
    }

    [Fact]
    public void FoldsTheNamesWhenTheEnvironmentDoes()
    {
        // 折叠的环境里两个拼写是一个变量 ⇒ 后写的那个就是值。这条不是"顺带判平台"：
        // 上游那一条按平台给两个期望，本仓把它拆成两侧，任一侧变了都会红。
        var resolution = ProxyResolver.ResolveProxyPolicy(
            Env(foldCase: true, ("http_proxy", Proxy), ("HTTP_PROXY", Other)));

        Assert.Equal(Other, resolution.Policy.HttpProxy);
    }

    [Fact]
    public void TreatsABlankLowercaseValueAsUnset()
    {
        // 下游自己的 `??` 链会让空的小写名遮住有内容的大写名：用户设了代理却得不到代理。
        var resolution = ProxyResolver.ResolveProxyPolicy(
            Env(("http_proxy", "   "), ("HTTP_PROXY", Proxy)));

        Assert.Equal(Proxy, resolution.Policy.HttpProxy);
    }

    [Fact]
    public void LeavesHttpDirectWhenOnlyTheHttpsVariableIsSet()
    {
        var resolution = ProxyResolver.ResolveProxyPolicy(Env(("HTTPS_PROXY", Proxy)));

        Assert.Null(resolution.Policy.HttpProxy);
        Assert.Equal(Proxy, resolution.Policy.HttpsProxy);

        // 兜底只朝一个方向走：只给 HTTPS 指名代理，时所有 `http:` 请求仍然直连。
        Assert.Null(ProxyResolver.ProxyForUrl(resolution.Policy, Url("http://example.com/")));
        Assert.Equal(Proxy, ProxyResolver.ProxyForUrl(resolution.Policy, Url("https://example.com/")));
    }

    [Fact]
    public void BacksBothSchemesWithAllProxy()
    {
        var resolution = ProxyResolver.ResolveProxyPolicy(Env(("ALL_PROXY", Proxy)));

        Assert.Equal(Proxy, resolution.Policy.HttpProxy);
        Assert.Equal(Proxy, resolution.Policy.HttpsProxy);
    }

    [Fact]
    public void LetsASchemeSpecificValueOutrankAllProxy()
    {
        var resolution = ProxyResolver.ResolveProxyPolicy(
            Env(("ALL_PROXY", Proxy), ("HTTPS_PROXY", Other)));

        Assert.Equal(Proxy, resolution.Policy.HttpProxy);
        Assert.Equal(Other, resolution.Policy.HttpsProxy);
    }

    [Fact]
    public void FallsHttpsBackToTheHttpProxyLast()
    {
        var resolution = ProxyResolver.ResolveProxyPolicy(Env(("HTTP_PROXY", Proxy)));

        Assert.Equal(Proxy, resolution.Policy.HttpsProxy);
    }

    [Fact]
    public void KeepsABypassListOfEveryHostUnchanged()
    {
        var resolution = ProxyResolver.ResolveProxyPolicy(
            Env(("HTTP_PROXY", Proxy), ("NO_PROXY", "*")));

        Assert.Equal("*", resolution.Policy.NoProxy);
    }

    [Fact]
    public void DoesNotRepeatALoopbackEntryTheUserAlreadyListed()
    {
        var resolution = ProxyResolver.ResolveProxyPolicy(
            Env(("HTTP_PROXY", Proxy), ("NO_PROXY", "localhost, 127.0.0.1")));

        Assert.Equal("localhost,127.0.0.1,::1,[::1]", resolution.Policy.NoProxy);
    }

    [Fact]
    public void KeepsASchemeDirectWhenItsOwnValueWasRefused()
    {
        var resolution = ProxyResolver.ResolveProxyPolicy(Env(
            ("HTTPS_PROXY", "socks5://127.0.0.1:1080"),
            ("HTTP_PROXY", Proxy)));

        Assert.Equal(Proxy, resolution.Policy.HttpProxy);

        // 诊断说 HTTPS 直连，路由就必须一致——不能借用用户从没为 HTTPS 指名过的 HTTP 代理。
        Assert.Null(resolution.Policy.HttpsProxy);
        Assert.Null(ProxyResolver.ProxyForUrl(resolution.Policy, Url("https://example.com/")));
        Assert.Contains("connecting directly for that scheme", Assert.Single(resolution.Diagnostics).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepsASchemeDirectWhenItsOwnValueWasMalformedPastAllProxyToo()
    {
        var resolution = ProxyResolver.ResolveProxyPolicy(
            Env(("HTTPS_PROXY", "not a url"), ("ALL_PROXY", Proxy)));

        Assert.Equal(Proxy, resolution.Policy.HttpProxy);
        Assert.Null(resolution.Policy.HttpsProxy);
    }

    [Fact]
    public void ReportsASocksProxyInsteadOfSilentlyIgnoringIt()
    {
        var resolution = ProxyResolver.ResolveProxyPolicy(Env(("HTTP_PROXY", "socks5://127.0.0.1:7890")));

        Assert.Equal(ProxyResolver.Direct, resolution.Policy);
        var only = Assert.Single(resolution.Diagnostics);
        Assert.Equal(ProxyDiagnosticKind.Socks, only.Kind);
        Assert.Contains("SOCKS proxy, which is not supported", only.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportsAnUnparseableProxyUrl()
    {
        var resolution = ProxyResolver.ResolveProxyPolicy(Env(("HTTP_PROXY", "not a url")));

        Assert.Equal(ProxyResolver.Direct, resolution.Policy);
        var only = Assert.Single(resolution.Diagnostics);
        Assert.Equal(ProxyDiagnosticKind.Invalid, only.Kind);

        // 名字是"解析时问的那一个"：不折叠的环境里小写没值、大写才有 ⇒ 报大写。
        Assert.Equal("HTTP_PROXY", only.Origin);
    }

    [Fact]
    public void ReportsAProxyUrlWhoseSchemeIsNeitherHttpNorSocks()
    {
        var resolution = ProxyResolver.ResolveProxyPolicy(Env(("HTTP_PROXY", "ftp://proxy.example")));

        Assert.Equal(ProxyDiagnosticKind.Invalid, Assert.Single(resolution.Diagnostics).Kind);
        Assert.Contains("unsupported ftp:// scheme", Assert.Single(resolution.Diagnostics).Message, StringComparison.Ordinal);
    }

    // ── 绕过列表（上游 describe('bypassesProxy')，19 次执行）────────────────────

    [Theory]
    [InlineData("example.com", "http://example.com/a", true)]
    [InlineData("example.com", "http://sub.example.com/a", true)]
    [InlineData("example.com", "http://notexample.com/a", false)]
    [InlineData(".example.com", "http://sub.example.com/a", true)]
    [InlineData("*.example.com", "http://sub.example.com/a", true)]
    [InlineData("example.com", "http://example.com./a", true)]
    [InlineData("*", "http://anything.example/a", true)]
    [InlineData("example.com:8080", "http://example.com:8080/a", true)]
    [InlineData("example.com:8080", "http://example.com:9090/a", false)]
    [InlineData("example.com:80", "http://example.com/a", true)]
    [InlineData("example.com:443", "https://example.com/a", true)]
    [InlineData("EXAMPLE.com", "http://example.COM/a", true)]
    [InlineData("localhost", "http://localhost:3000/a", true)]
    [InlineData("127.0.0.1", "http://127.0.0.1:7777/a", true)]
    public void DecidesWhetherABypassListExemptsAUrl(string noProxy, string url, bool expected) =>
        Assert.Equal(expected, ProxyResolver.BypassesProxy(noProxy, Url(url)));

    [Fact]
    public void BypassesABareIpv6Loopback()
    {
        // 下游的匹配器把裸 `::1` 读成 host `:` port `1`，于是永远绕不过去——所以这里要判。
        Assert.True(ProxyResolver.BypassesProxy("::1", Url("http://[::1]:3000/a")));
    }

    [Fact]
    public void BypassesTheBracketedIpv6FormAsWell() =>
        Assert.True(ProxyResolver.BypassesProxy("[::1]", Url("http://[::1]/a")));

    [Fact]
    public void HonorsAPortOnABracketedIpv6Entry()
    {
        Assert.True(ProxyResolver.BypassesProxy("[::1]:3000", Url("http://[::1]:3000/a")));
        Assert.False(ProxyResolver.BypassesProxy("[::1]:3000", Url("http://[::1]:4000/a")));
    }

    [Fact]
    public void DoesNotMatchCidrNotation() =>
        // 一份操作系统绕过列表里常有 `10.0.0.0/8`，它必须由调用方改写成后缀形式。
        Assert.False(ProxyResolver.BypassesProxy("10.0.0.0/8", Url("http://10.1.2.3/a")));

    [Fact]
    public void SkipsBlankAndBracketOnlyEntries() =>
        Assert.False(ProxyResolver.BypassesProxy(" , , [ , .", Url("http://example.com/a")));

    // ── 一个 URL 走哪条路（上游 describe('proxyForUrl')，6 次执行）──────────────

    [Fact]
    public void RoutesEachSchemeThroughItsOwnProxy()
    {
        var policy = ProxyResolver.ResolveProxyPolicy(
            Env(("HTTP_PROXY", Proxy), ("HTTPS_PROXY", Other), ("NO_PROXY", "direct.example"))).Policy;

        Assert.Equal(Proxy, ProxyResolver.ProxyForUrl(policy, Url("http://example.com/")));
        Assert.Equal(Other, ProxyResolver.ProxyForUrl(policy, Url("https://example.com/")));
        Assert.Null(ProxyResolver.ProxyForUrl(policy, Url("https://direct.example/")));

        // 环回永远绕过，哪怕用户那份 NO_PROXY 里一个字都没提它。
        Assert.Null(ProxyResolver.ProxyForUrl(policy, Url("http://127.0.0.1:9000/")));

        // 非 http(s) 的 scheme 没有代理可用。
        Assert.Null(ProxyResolver.ProxyForUrl(policy, Url("ws://example.com/")));

        // 一份直连策略对什么都直连。
        Assert.Null(ProxyResolver.ProxyForUrl(ProxyResolver.Direct, Url("https://example.com/")));
    }

    // ── 绕过词汇表（上游 matcher-parity.spec.ts 的 9 行语料）────────────────────

    [Theory]
    [InlineData("", false)]
    [InlineData("probe.invalid", true)]
    [InlineData(".probe.invalid", true)]
    [InlineData("*.probe.invalid", true)]
    [InlineData("other.invalid", false)]
    [InlineData("*", true)]
    [InlineData("probe.invalid:80", true)]
    [InlineData("probe.invalid:8443", false)]
    [InlineData("a.invalid, probe.invalid", true)]
    public void AgreesWithTheDocumentedBypassVocabulary(string noProxy, bool bypassed)
    {
        var policy = ProxyResolver.ResolveProxyPolicy(
            Env(("HTTP_PROXY", Proxy), ("HTTPS_PROXY", Proxy), ("NO_PROXY", noProxy))).Policy;

        var url = Url("http://probe.invalid/plain");

        // 上游那一侧的判据是"真 fetch 到底走没走代理"（要真代理服务器 + undici dispatcher，`C208`）；
        // 这一侧判的是"我们说它走不走"。两者用的是同一个判定函数，所以这一侧能守住的正是
        // 「bypassesProxy 有没有把一种写法读错」。
        Assert.Equal(!bypassed, ProxyResolver.ProxyForUrl(policy, url) is not null);
    }

    // ── 一个函数一个坑 ─────────────────────────────────────────────────────

    [Fact]
    public void SplitsHostAndPortOnlyWhenThereIsOneColon()
    {
        // 上游注释点名的那一个坑：裸 `::1` 带好几个冒号却没有端口。
        Assert.Equal(("::1", (string?)null), ProxyResolver.SplitHostPort("::1"));
        Assert.Equal(("example.com", (string?)"8080"), ProxyResolver.SplitHostPort("example.com:8080"));
        Assert.Equal(("::1", (string?)"3000"), ProxyResolver.SplitHostPort("[::1]:3000"));
        Assert.Equal(("::1", (string?)null), ProxyResolver.SplitHostPort("[::1]"));
    }
}
