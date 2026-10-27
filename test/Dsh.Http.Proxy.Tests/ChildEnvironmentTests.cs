namespace Dsh.Http.Proxy.Tests;

/// <summary>
/// 给子进程的那份环境（上游 <c>proxyEnvironmentForChild</c> 与 <c>clearedProxyEnv</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一面在本仓比上游能判得更细，因为它是纯函数。</b> 上游那两条判据里有三处
/// <c>toContain</c>：Windows 把一对大小写折叠成同一个变量，"哪个拼写带着值"由平台决定，
/// 所以它只能断言"两个里有一个是我要的"。本仓把"用户导出的那份快照"当成实参，
/// 折叠与否由调用方给的那份快照决定 ⇒ 不折叠的那一侧可以逐字断言。
/// </para>
/// <para>
/// <b>值可以是 <see langword="null"/>，那是"删除"。</b> 上游用 <c>undefined</c>，
/// 本仓靠 <c>ProcessRequest.Environment</c> 的可空值（<c>C212</c>）。"设成空串"与"没有这个变量"
/// 在 curl / git 眼里不是一回事，所以这条要判在"键在、值是 null"上，不是判"值为空"。
/// </para>
/// </remarks>
public sealed class ChildEnvironmentTests
{
    private const string Proxy = "http://127.0.0.1:7897";
    private const string Socks = "socks5://127.0.0.1:1080";

    /// <summary>上游那条 <c>no_proxy</c> 的期望值：用户写的 <c>example.com</c> ＋ 四个环回条目。</summary>
    private const string MergedBypass = "example.com,localhost,127.0.0.1,::1,[::1]";

    /// <summary>只有环回条目（用户没写绕过列表）。</summary>
    private const string LoopbackBypass = "localhost,127.0.0.1,::1,[::1]";

    /// <summary>一个不折叠大小写的假环境（POSIX 的形状）。</summary>
    private sealed class Lookup(Dictionary<string, string> map) : IProxyEnvironment
    {
        public string? Get(string name) => map.TryGetValue(name, out var value) ? value : null;
    }

    private static IProxyEnvironment Env(params (string Name, string Value)[] values)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            map[name] = value;
        }

        return new Lookup(map);
    }

    /// <summary>把一对"名字 → 值（缺就是 null）"变成快照。</summary>
    private static Dictionary<string, string?> Snapshot(params (string Name, string? Value)[] values)
    {
        var map = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (name, value) in values)
        {
            map[name] = value;
        }

        return map;
    }

    /// <summary>
    /// 用户写过的那个 scheme，交给子进程的是**他写的那一份**。
    /// </summary>
    /// <remarks>
    /// 本进程会把 <c>https_proxy</c> 的 SOCKS 值拒掉、并退回 HTTP 代理（诊断里也这么说）；
    /// 但 <c>curl</c> 能用那个 SOCKS 代理，所以子进程拿到的必须是它，不是本进程的规范化结果。
    /// <b>两个方向都要断</b>：是用户的值，且不是推导出来的那个值——只断前者，"两边恰好相等"
    /// （用户写的与本进程推导的相同）也会让断言过。
    /// </remarks>
    [Fact]
    public void HandsTheChildTheUsersOwnValueRatherThanThisProcessNormalization()
    {
        var policy = ProxyResolver.ResolveProxyPolicy(
            Env(("HTTP_PROXY", Proxy), ("https_proxy", Socks), ("NO_PROXY", "example.com"))).Policy;

        var child = ChildEnvironment.ProxyEnvironmentForChild(
            policy,
            Snapshot(("HTTP_PROXY", Proxy), ("https_proxy", Socks), ("NO_PROXY", "example.com")));

        Assert.Equal(Socks, child["https_proxy"]);
        Assert.NotEqual(Proxy, child["https_proxy"]);
        Assert.Equal(Proxy, child["HTTP_PROXY"]);
        Assert.Equal(MergedBypass, child["no_proxy"]);
        Assert.Equal(MergedBypass, child["NO_PROXY"]);
    }

    /// <summary>
    /// 用户两种大小写都没写的 scheme，交给子进程的是解析结果。
    /// </summary>
    /// <remarks>
    /// <b>这条补的是"用户只导出了 <c>ALL_PROXY</c>"那个缝。</b> 子进程若只继承环境、拿不到这一格，
    /// 它就会直连，而父进程在代理——路由在没有任何提示的情况下分叉。上游为此专门有这个用例。
    /// </remarks>
    [Fact]
    public void FillsASchemeTheUserNamedInNeitherCasing()
    {
        var policy = ProxyResolver.ResolveProxyPolicy(Env(("ALL_PROXY", Proxy))).Policy;

        var child = ChildEnvironment.ProxyEnvironmentForChild(policy, Snapshot(("ALL_PROXY", Proxy)));

        Assert.Equal(Proxy, child["HTTP_PROXY"]);
        Assert.Equal(Proxy, child["http_proxy"]);
        Assert.Equal(Proxy, child["HTTPS_PROXY"]);
        Assert.Equal(Proxy, child["https_proxy"]);
        Assert.Equal(LoopbackBypass, child["no_proxy"]);
    }

    /// <summary>
    /// 那个 Node 专有的标志位一个都不许出现。
    /// </summary>
    /// <remarks>
    /// <b>这是 <c>C211</c> 的唯一判据，所以它判的是"键不存在"而不是"值为空"。</b>
    /// 上游那个 <c>NODE_USE_ENV_PROXY</c> 让 Node 22.21+/24+ 在跑程序之前解析 <c>HTTP_PROXY</c>，
    /// 并在 scheme 不是 <c>http(s)</c> 时直接退出——本仓不 spawn Node，这个变量的读者在这里不存在。
    /// 留一个空值会让下一次移植以为"这个键是契约的一部分、只是这里填了空"。
    /// </remarks>
    [Fact]
    public void WritesNoNodeOnlyFlag()
    {
        var policy = ProxyResolver.ResolveProxyPolicy(Env(("HTTP_PROXY", Proxy), ("HTTPS_PROXY", Proxy))).Policy;

        var child = ChildEnvironment.ProxyEnvironmentForChild(
            policy, Snapshot(("HTTP_PROXY", Proxy), ("HTTPS_PROXY", Proxy)));

        Assert.DoesNotContain("NODE_USE_ENV_PROXY", child.Keys, StringComparer.Ordinal);
    }

    /// <summary>
    /// 用户没写的那个大小写是**删除**，不是空串。
    /// </summary>
    /// <remarks>
    /// 上游那句 <c>overlay[name] = named ? inherited[name] : resolved</c> 有个容易漏掉的性质：
    /// <c>named</c> 是按"这一格里<b>任意</b>一个大小写有值"算的，但赋值是**逐个名字**做的。
    /// 于是用户只写了 <c>HTTP_PROXY</c> 时，<c>http_proxy</c> 写进去的是 <c>undefined</c>——
    /// 让子进程**看不见**它，而不是看见一个空值。空值会让 curl 认为"代理配成了空"。
    /// </remarks>
    [Fact]
    public void RemovesTheCasingTheUserDidNotNameRatherThanEmptyingIt()
    {
        var policy = ProxyResolver.ResolveProxyPolicy(Env(("HTTP_PROXY", Proxy))).Policy;

        var child = ChildEnvironment.ProxyEnvironmentForChild(policy, Snapshot(("HTTP_PROXY", Proxy)));

        Assert.True(child.ContainsKey("http_proxy"));
        Assert.Null(child["http_proxy"]);
        Assert.Equal(Proxy, child["HTTP_PROXY"]);
    }

    /// <summary>
    /// 折叠大小写的快照（Windows 的形状）也判得动。
    /// </summary>
    /// <remarks>
    /// 同一个变量在折叠的环境里两个拼写都有值、而且是同一个值。上游为此只能写 <c>toContain</c>；
    /// 本仓不用——把那份折叠过的快照原样传进来，两个拼写都该等于用户写的值。
    /// </remarks>
    [Fact]
    public void HandsBothCasingsTheSameValueWhenTheSnapshotFolds()
    {
        var policy = ProxyResolver.ResolveProxyPolicy(Env(("HTTP_PROXY", Proxy))).Policy;

        var child = ChildEnvironment.ProxyEnvironmentForChild(
            policy, Snapshot(("HTTP_PROXY", Proxy), ("http_proxy", Proxy)));

        Assert.Equal(Proxy, child["http_proxy"]);
        Assert.Equal(Proxy, child["HTTP_PROXY"]);
    }

    [Fact]
    public void AddsNothingWhenNoPolicyIsInstalled() =>
        Assert.Empty(ChildEnvironment.ProxyEnvironmentForChild(null, Snapshot(("HTTP_PROXY", Proxy))));

    /// <summary>
    /// 一份"什么都不代理"的策略也不该往子进程环境里写东西。
    /// </summary>
    /// <remarks>
    /// <b>"没有策略"与"有一份直连策略"是两种输入，却都必须是空表。</b> 分辨它们的是
    /// <see cref="ProxyPolicy.Source"/> 而不是"两个代理字段是不是都为空"——
    /// 一份来自环境的策略也可能两个字段都空（用户只写了一个被拒的值）。
    /// </remarks>
    [Fact]
    public void AddsNothingWhenThePolicyProxiesNothing()
    {
        Assert.Empty(ChildEnvironment.ProxyEnvironmentForChild(ProxyResolver.Direct, Snapshot()));

        var refusedOnly = ProxyResolver.ResolveProxyPolicy(Env(("https_proxy", Socks))).Policy;
        Assert.Empty(ChildEnvironment.ProxyEnvironmentForChild(refusedOnly, Snapshot(("https_proxy", Socks))));
    }

    [Fact]
    public void AddsNothingWithoutARecordOfWhatTheUserExported() =>
        Assert.Empty(ChildEnvironment.ProxyEnvironmentForChild(
            ProxyResolver.ResolveProxyPolicy(Env(("HTTP_PROXY", Proxy))).Policy, inherited: null));

    /// <summary>
    /// 清空层覆盖**每一个**代理变量，包括本包只读不写的 <c>ALL_PROXY</c>。
    /// </summary>
    /// <remarks>
    /// 回放一份录制会话时要抵达的是自己那台夹具服务器，不是开发者或 CI 导出的代理。
    /// 漏掉一个名字，那个代理就跟着子进程继续走——所以判据是"名字集合逐字相等"，
    /// 不是"条数够"。顺带钉住"值是 null"：<c>clearedProxyEnv</c> 要的是删除。
    /// </remarks>
    [Fact]
    public void ClearedProxyEnvNamesEveryProxyVariableForRemoval()
    {
        var cleared = ChildEnvironment.ClearedProxyEnv();

        // 期望值是**字面量**、且按序数排序：上游是"两边都 sort 再比"，
        // 若这里改成与 `ProxyResolver.ProxyEnvNames` 比，那就成了同一个常量自己跟自己比。
        // ⚠️ 序数序在这两半上方向**相反**，因为分隔符 `_`(0x5F) 夹在 `S`(0x53) 与 `s`(0x73) 之间：
        //    大写 `HTTPS_PROXY` 在 `HTTP_PROXY` **之前**，小写 `http_proxy` 在 `https_proxy` **之前**。
        Assert.Equal(
            ["ALL_PROXY", "HTTPS_PROXY", "HTTP_PROXY", "NO_PROXY", "all_proxy", "http_proxy", "https_proxy", "no_proxy"],
            cleared.Keys.Order(StringComparer.Ordinal));
        Assert.All(cleared.Values, value => Assert.Null(value));
    }
}
