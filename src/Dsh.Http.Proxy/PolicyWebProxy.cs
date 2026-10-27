namespace Dsh.Http.Proxy;

using System.Net;

/// <summary>
/// 把一份 <see cref="ProxyPolicy"/> 接到 .NET 自己的代理接口上（上游 <c>install.ts</c> 的
/// <c>createPolicyDispatcher</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是"安装"那一半里唯一搬得动的部分，而且它搬得动是因为 .NET 恰好有这个缝。</b>
/// 上游要造一个 undici <c>Agent</c>，按 origin 决定用 <c>Pool</c> 还是 <c>ProxyAgent</c>；
/// .NET 里对应的是 <see cref="IWebProxy"/>——它天生按每次请求问一次，不需要工厂。
/// 所以这里不是"模拟 dispatcher"，是<b>把同一个判定接到另一个宿主接口上</b>。
/// </para>
/// <para>
/// <b>它必须显式装上去。</b> 不装的话 <see cref="HttpClient"/> 会用
/// <c>HttpClient.DefaultProxy</c>，而后者自己读一遍环境变量——那套读法与本包不同
/// （不认 <c>ALL_PROXY</c>，<c>NO_PROXY</c> 的分隔符与 IPv4 段规则也不一样）。
/// 两份匹配器就是两个会分叉的答案，这正是上游注释点名的病。所以构造 handler 时必须
/// <c>Proxy = new PolicyWebProxy(policy)</c>、<c>UseProxy = true</c>。
/// </para>
/// <para>
/// <b>本仓不持有"全局当前策略"。</b> 上游有 <c>let active</c> 与全局 dispatcher，那是 Node 的
/// 进程级模型；本仓的 <c>IEnvironment</c> 刻意不提供静态默认值（"忘了注入"必须编译不过）。
/// 一个 <see cref="PolicyWebProxy"/> 就是一份策略的路由器，谁要谁持有、谁持有谁处置。
/// </para>
/// </remarks>
public sealed class PolicyWebProxy : IWebProxy
{
    /// <summary>用一份策略构造。</summary>
    /// <param name="policy">要路由的策略。</param>
    public PolicyWebProxy(ProxyPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        Policy = policy;
    }

    /// <summary>这份路由器按哪份策略作答。</summary>
    public ProxyPolicy Policy { get; }

    /// <summary>代理认证凭据。</summary>
    /// <remarks>
    /// <b>默认 <see langword="null"/>，即匿名——代理 URL 里的 userinfo 不会被自动用于认证。</b>
    /// 上游的 <c>ProxyAgent({ uri })</c> 会从 URI 取凭据，.NET 这边要靠这个属性显式给
    /// （见 <c>C209</c>）。需要凭据的部署必须在构造 handler 时把它设上。
    /// </remarks>
    public ICredentials? Credentials { get; set; }

    /// <summary>这个请求要走哪个代理。</summary>
    /// <param name="destination">目标地址。</param>
    /// <returns>代理地址；直连时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// 判定本身只有一句：<see cref="ProxyResolver.ProxyForUrl"/>。这个类不重新实现任何匹配规则。
    /// </para>
    /// <para>
    /// <b>直连时返回 <see langword="null"/> 而不是 <paramref name="destination"/>。</b>
    /// <see cref="WebProxy"/> 的约定是"绕过了就把目标原样返回"，但
    /// <c>SocketsHttpHandler</c> 的调用顺序是<b>先问 <see cref="IsBypassed"/></b>、
    /// 绕过就不再看 <see cref="GetProxy"/>；单独调 <see cref="GetProxy"/> 拿到 <see langword="null"/>
    /// 也表示"没有代理"。两种读法都通，而 <see langword="null"/> 不会让一个直连地址被误当成代理端点。
    /// </para>
    /// </remarks>
    public Uri? GetProxy(Uri destination)
    {
        ArgumentNullException.ThrowIfNull(destination);

        return ProxyResolver.ProxyForUrl(Policy, destination) is { } proxy
            ? new Uri(proxy, UriKind.Absolute)
            : null;
    }

    /// <summary>这个主机是不是不用代理。</summary>
    /// <param name="host">目标地址。</param>
    /// <returns>直连则为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <b>与 <see cref="GetProxy"/> 同一个判定、同一个策略</b>：两者对同一个 URL 永远给出
    /// 自洽的答案（一个是 <see langword="true"/>、另一个必然 <see langword="null"/>）。
    /// 环回与被绕过列表豁免的地址都算"不用代理"。
    /// </remarks>
    public bool IsBypassed(Uri host)
    {
        ArgumentNullException.ThrowIfNull(host);

        return ProxyResolver.ProxyForUrl(Policy, host) is null;
    }
}
