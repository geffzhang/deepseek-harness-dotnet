namespace Dsh.Http.Proxy;

using System.Net;

/// <summary>
/// 把一份出站代理策略装成**进程级默认**（上游 <c>install.ts</c> 的 <c>installProxyFromEnvironment</c> /
/// <c>installGlobalProxy</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>落点是 <see cref="HttpClient.DefaultProxy"/>。</b> 这一条是**实测**来的，不是类比：上游装的是
/// undici 的全局 dispatcher，而 .NET 里唯一同形的挂钩就是它——可写的静态 <see cref="IWebProxy"/>，
/// 对"没显式指定代理的 <c>HttpClient</c>"生效。五条语义各有一条判据钉在
/// <c>DefaultProxyTests</c> 里（显式 handler 生效 / 默认 handler 取到它 / 裸
/// <see cref="SocketsHttpHandler"/> 取到它 / <c>UseProxy = false</c> 绕过它 / 直连策略真的停掉隧道）。
/// </para>
/// <para>
/// ⚠️ <b>覆盖范围与上游不同，别把它当"一网打尽"。</b> undici 的 dispatcher 管住进程里所有
/// <c>fetch</c> / undici 调用；<see cref="HttpClient.DefaultProxy"/> 只管<b>走默认代理解析</b>的
/// <c>HttpClient</c>——显式给了 <c>Proxy</c> 的、或者 <c>UseProxy = false</c> 的都不受影响。
/// 这不是缺陷，是这个挂钩的定义；写清楚是因为"装了代理"与"每个请求都走代理"是两句话。
/// </para>
/// <para>
/// <b>不装它不等于直连。</b> <see cref="HttpClient.DefaultProxy"/> 的初值是 BCL 自己读一遍环境变量
/// 算出来的（不认 <c>ALL_PROXY</c>，<c>NO_PROXY</c> 规则也不同）。所以"本包没装"这件事的用户可见含义
/// 是"退回 BCL 那套规则"，不是"没有代理"。
/// </para>
/// <para>
/// <b>三个刻意没做的</b>（都不是漏）：不把归一化后的值写回进程环境（<c>C210</c>，本仓没有
/// <c>process.env</c> 那个"子进程会抄走"的语义）；不写 <c>NODE_USE_ENV_PROXY</c>（<c>C211</c>）；
/// 从启动快照读而不是从当前环境读——上游这么写是为了让 <c>.env</c> 层里声明的代理生效，
/// 本仓由调用方把快照实现成 <see cref="IProxyEnvironment"/> 传进来。
/// </para>
/// <para>
/// <b>嵌套语义是契约，不是实现细节。</b> 上游的注释写得很硬：一个"直连"策略装在**已装**的一层
/// 之上，必须真的把隧道停掉，否则 <c>fetch()</c> 继续走代理而 <c>proxyForUrl()</c> 报直连，
/// <c>mode: 'off'</c> 就成了静默空操作。所以这条分支换上的是一份**直连**策略对象，
/// 而不是"记下策略、原样不动"。
/// </para>
/// </remarks>
public static class ProcessProxyInstall
{
    private static readonly Lock Gate = new();

    /// <summary>当前生效的策略；一层都没装时为 <see langword="null"/>。</summary>
    private static ProxyPolicy? _active;

    /// <summary>我们**自己**装上去的那个代理对象；直连策略装上之后为 <see langword="null"/>。</summary>
    private static IWebProxy? _installed;

    /// <summary>
    /// 读启动环境、报诊断、按策略装上进程级默认（上游 <c>installProxyFromEnvironment</c>）。
    /// </summary>
    /// <param name="environment">这次启动冻结下来的环境快照。</param>
    /// <param name="report">每条诊断的去处（上游写 <c>stderr</c>）。</param>
    /// <returns>还原句柄；重复释放是空操作。</returns>
    /// <exception cref="ArgumentNullException">参数为空。</exception>
    /// <remarks>
    /// <b>报告先于安装，顺序是契约。</b> 诊断说的是"这个变量我没认"，而"装上了"之后那份策略就
    /// 已经在生效了——反过来会让用户看到"警告"时其实已经在走代理。
    /// </remarks>
    public static IDisposable FromEnvironment(IProxyEnvironment environment, Action<string> report)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(report);

        var resolution = ProxyResolver.ResolveProxyPolicy(environment);
        foreach (var diagnostic in resolution.Diagnostics) report(diagnostic.Message);
        return Install(resolution.Policy);
    }

    /// <summary>把一份已解析的策略装成进程级默认（上游 <c>installGlobalProxy</c>）。</summary>
    /// <param name="policy">要装的策略。</param>
    /// <returns>还原句柄；重复释放是空操作。</returns>
    /// <remarks>
    /// <b>两种来源走两条路。</b> 直连策略且<b>什么都没装</b>时，进程默认一个字都不动（没有可停的东西）；
    /// 直连策略装在已装的一层之上时，换上一份直连策略对象——见类型注释里"嵌套语义"那一段。
    /// </remarks>
    public static IDisposable Install(ProxyPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        lock (Gate)
        {
            var previousPolicy = _active;
            var previousInstalled = _installed;

            if (policy.Source == ProxyPolicySource.None && _installed is null)
            {
                // 什么都没装：没有要停的隧道，进程默认保持原样（可能是 BCL 自己算的那一份）。
                _active = policy;
                return new Restore(() =>
                {
                    _active = previousPolicy;
                    _installed = previousInstalled;
                });
            }

            // 这一份就是"装之前进程里的默认"，还原时原样放回去。
            var previousDefault = HttpClient.DefaultProxy;
            HttpClient.DefaultProxy = policy.Source == ProxyPolicySource.None
                ? new PolicyWebProxy(ProxyResolver.Direct)
                : new PolicyWebProxy(policy);

            _active = policy;
            _installed = policy.Source == ProxyPolicySource.None ? null : HttpClient.DefaultProxy;

            return new Restore(() =>
            {
                HttpClient.DefaultProxy = previousDefault;
                _active = previousPolicy;
                _installed = previousInstalled;
            });
        }
    }

    /// <summary>一次安装的还原句柄。</summary>
    private sealed class Restore(Action restore) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (Gate) restore();
        }
    }
}
