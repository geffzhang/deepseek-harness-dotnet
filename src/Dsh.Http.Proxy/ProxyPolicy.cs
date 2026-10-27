namespace Dsh.Http.Proxy;

/// <summary>
/// 解析要读的那一面环境：一个名字进去，赢的那个值出来（上游 <c>EnvLookup</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>它是一个接口而不是"读进程环境"。</b> 上游那句话写得很直白：启动器的快照<b>结构上满足</b>
/// 这个形状，于是被原样传进来；这个模块因此而<b>不指名任何包</b>来描述自己的输入，
/// 测试也就用不着造一个真快照。
/// </para>
/// <para>
/// <b>大小写要不要折叠是<b>实现方</b>的事，不是解析方的事。</b> Windows 的环境名天然不区分大小写，
/// 启动器的快照跟着折叠；POSIX 上两个拼写是两个变量。上游为此在测试里按平台分支，
/// 本仓把这个自由度留在接口后面：折叠与不折叠各是一个假实现，两侧都判得动。
/// </para>
/// </remarks>
public interface IProxyEnvironment
{
    /// <summary>取一个环境变量的值。</summary>
    /// <param name="name">变量名。</param>
    /// <returns>值；没有这个变量时为 <see langword="null"/>。</returns>
    string? Get(string name);
}

/// <summary>一个代理值是被哪个变量给的。</summary>
/// <param name="Name">环境变量名（诊断里报的就是它）。</param>
/// <param name="Value">已去掉首尾空白的值。</param>
public sealed record ProxyCandidateValue(string Name, string Value);

/// <summary>代理配置从哪来。</summary>
public enum ProxyPolicySource
{
    /// <summary>什么都不代理。</summary>
    None,

    /// <summary>来自启动环境。</summary>
    Env,
}

/// <summary>
/// 一份已解析好的出站代理策略（上游 <c>ProxyPolicy</c>）。
/// </summary>
/// <remarks>
/// <b>纯数据、没有方法。</b> 上游强调这一点是因为它要经 <c>workerData</c> 的结构化克隆进 worker
/// 线程——两边跑同一份策略，而不是各自再读一遍可能不共享的环境。本仓保留这个形状：
/// 它就是一个可以被序列化、被比较、被当成值传的东西。
/// </remarks>
public sealed record ProxyPolicy
{
    /// <summary><c>http:</c> 源用的代理；为空表示直连。一定是校验过的 <c>http(s):</c> URL。</summary>
    public string? HttpProxy { get; init; }

    /// <summary><c>https:</c> 源用的代理；为空表示直连。一定是校验过的 <c>http(s):</c> URL。</summary>
    public string? HttpsProxy { get; init; }

    /// <summary>绕过列表，已并入 <see cref="ProxyResolver.LoopbackNoProxy"/>；什么都不绕过时为空串。</summary>
    public string NoProxy { get; init; } = string.Empty;

    /// <summary>哪一层给出了这个代理 URL。</summary>
    public ProxyPolicySource Source { get; init; } = ProxyPolicySource.None;
}

/// <summary>一个候选代理值为什么没被采用。</summary>
public enum ProxyDiagnosticKind
{
    /// <summary>一个本包无法路由的 SOCKS / PAC URL。</summary>
    Socks,

    /// <summary>解析不了，或者 scheme 不是 <c>http(s):</c>。</summary>
    Invalid,
}

/// <summary>一条拒绝记录。</summary>
/// <param name="Kind">种类。</param>
/// <param name="Origin">给出这个值的环境变量名。</param>
/// <param name="Message">给人看的一句话；<b>不带凭据</b>。</param>
public sealed record ProxyDiagnostic(ProxyDiagnosticKind Kind, string Origin, string Message);

/// <summary>一份解析结果：策略，以及在得到它的路上被拒掉的每一个候选。</summary>
/// <param name="Policy">要装上去的策略；绝不携带被拒的值。</param>
/// <param name="Diagnostics">拒绝记录，按候选被考察的顺序。</param>
public sealed record ProxyResolution(ProxyPolicy Policy, IReadOnlyList<ProxyDiagnostic> Diagnostics);
