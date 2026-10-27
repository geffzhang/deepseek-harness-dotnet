namespace Dsh.Http.Proxy;

/// <summary>
/// 给子进程用的环境变量（上游 <c>install.ts</c> 的 <c>proxyEnvironmentForChild</c> 与
/// <c>clearedProxyEnv</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>两个函数都在算一份"覆盖层"，都不碰真实环境。</b> 上游那两份函数读的是模块级的
/// <c>active</c> / <c>inheritedProxyEnv</c>，本仓把它们变成参数：调用方（启动器）知道自己装的是
/// 哪份策略、用户原本写了什么，把两样都传进来。没有全局状态，就没有"谁先记"的问题——
/// 上游用"只有最外层记"解决的那件事，在这里由实参解决。
/// </para>
/// <para>
/// <b>值可以是 <see langword="null"/>，含义是"把这个变量删掉"。</b> 上游用 <c>undefined</c>
/// 表达同一件事，.NET 这边靠 <c>ProcessRequest.Environment</c> 的可空值（见 <c>C212</c>）。
/// 空串不是删除——一个空的 <c>HTTP_PROXY</c> 与"没有这个变量"在 curl 眼里不一样。
/// </para>
/// </remarks>
public static class ChildEnvironment
{
    /// <summary>
    /// 去掉<b>每一个</b>代理变量的覆盖层。
    /// </summary>
    /// <returns>八个名字，值全为 <see langword="null"/>（删除）。</returns>
    /// <remarks>
    /// <b>回放一份录制会话的调用方要的是它自己那台夹具服务器，不是开发者或 CI 导出的代理。</b>
    /// 列表来自 <see cref="ProxyResolver.ProxyEnvNames"/>，包含本包只读不写的 <c>ALL_PROXY</c>——
    /// 漏掉一个名字，那个代理就会跟着子进程继续走。
    /// </remarks>
    public static IReadOnlyDictionary<string, string?> ClearedProxyEnv()
    {
        var overlay = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var name in ProxyResolver.ProxyEnvNames)
        {
            overlay[name] = null;
        }

        return overlay;
    }

    /// <summary>
    /// 一个子进程需要的那份代理环境。
    /// </summary>
    /// <param name="policy">本进程正在用的策略；<see langword="null"/> 表示没有装策略。</param>
    /// <param name="inherited">用户自己导出的那组值（<see langword="null"/> 表示没有记录）。</param>
    /// <returns>要应用到子进程环境的覆盖层；没有策略时是空表。</returns>
    /// <remarks>
    /// <para>
    /// <b>为什么不能把本进程解析出的值直接交给子进程：</b> 子进程继承的是本进程的环境，
    /// 而本进程可能已经把它改写成了自己的规范化结果。那样会把用户为<b>别的工具</b>设的值换掉——
    /// <c>curl</c> 能用的 SOCKS 代理不该被本包为那个 scheme 退回的 HTTP 代理顶掉。
    /// </para>
    /// <para>
    /// <b>用户两种大小写都没写的 scheme，交给它的是解析结果而不是删掉。</b> 否则子进程的路由会
    /// 悄悄与本进程分叉。绕过列表**永远是解析出来的那一份**：它只会往用户写的东西上追加环回条目，
    /// 不会丢掉任何东西，而少了那几条，子进程会把它自己的本机流量送到一个路由不了它的代理上。
    /// </para>
    /// <para>
    /// <b>上游那个 <c>NODE_USE_ENV_PROXY</c> 不写</b>（<c>C211</c>）：它让 Node 22.21+/24+ 在读变量
    /// 之前先解析 <c>HTTP_PROXY</c>，并在 scheme 不是 <c>http(s)</c> 时直接退出——本仓不 spawn Node，
    /// 这个变量的唯一读者在这里不存在。留一个没人读的标志位只会让下一次移植以为它是契约的一部分。
    /// </para>
    /// </remarks>
    public static IReadOnlyDictionary<string, string?> ProxyEnvironmentForChild(
        ProxyPolicy? policy,
        IReadOnlyDictionary<string, string?>? inherited)
    {
        var overlay = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (policy is null || policy.Source == ProxyPolicySource.None || inherited is null)
        {
            return overlay;
        }

        foreach (var (field, names) in ProxyResolver.PolicyEnvNames)
        {
            var resolved = Resolved(policy, field);

            // 用户用任一大小写点过这个 scheme，就算他"指名"了它：子进程拿到的是他写的那一份，
            // 连大小写都是他写的那个，而不是本进程为它推导出来的值。
            var named = field != "noProxy"
                && names.Any(name => inherited.TryGetValue(name, out var value) && value is not null);

            foreach (var name in names)
            {
                overlay[name] = named ? inherited.GetValueOrDefault(name) : resolved;
            }
        }

        return overlay;
    }

    /// <summary>某一格在策略里的值。</summary>
    /// <param name="policy">策略。</param>
    /// <param name="field">上游那张表的键（<c>httpProxy</c> / <c>httpsProxy</c> / <c>noProxy</c>）。</param>
    /// <returns>值；该格为空时为 <see langword="null"/>（即删除）。</returns>
    private static string? Resolved(ProxyPolicy policy, string field) => field switch
    {
        "httpProxy" => policy.HttpProxy,
        "httpsProxy" => policy.HttpsProxy,
        "noProxy" => policy.NoProxy,
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "unknown policy field"),
    };
}
