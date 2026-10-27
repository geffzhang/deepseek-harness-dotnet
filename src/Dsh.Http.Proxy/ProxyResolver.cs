namespace Dsh.Http.Proxy;

using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>
/// 出站代理策略的解析（上游 <c>policy.ts</c> 的十个函数）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这一层回答两个问题，而且只回答这两个：</b>环境给了什么策略（<see cref="ResolveProxyPolicy"/>），
/// 以及一个 URL 在这份策略下走不走代理（<see cref="ProxyForUrl"/>）。装到 HTTP 客户端上是另一半，
/// 见 csproj 的注释。
/// </para>
/// <para>
/// <b>为什么两件事要拆开：</b>上游写得清楚——装上去的 dispatcher 与
/// <c>dsh-web-fetch-http</c> 都问<b>同一个</b>判定，于是一个 URL 不会一边被钉在解析出的地址上、
/// 另一边又被隧道出去。两份匹配器就是两个会分叉的答案。
/// </para>
/// </remarks>
public static partial class ProxyResolver
{
    /// <summary>
    /// 并入每一份策略的环回条目（上游 <c>LOOPBACK_NO_PROXY</c>，顺序即契约）。
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>这不是可选项。</b> 一个同时服务本机环回流量的代理，会把 Web UI、Connection 传输和
    /// 每一个本地测试服务器都变成路由环路。
    /// </para>
    /// <para>
    /// <b>`::1` 与 `[::1]` 要都列出来</b>，因为拼出来的那个字符串还要交给下游的匹配器，
    /// 而它把裸 <c>::1</c> 读成 host <c>:</c> port <c>1</c>，于是永远绕不过去。
    /// </para>
    /// </remarks>
    public static IReadOnlyList<string> LoopbackNoProxy { get; } = ["localhost", "127.0.0.1", "::1", "[::1]"];

    /// <summary>每一类策略字段拥有的环境名，<b>小写在前</b>（上游 <c>POLICY_ENV_NAMES</c>）。</summary>
    /// <remarks>
    /// <b>两种拼写要么一起写、要么一起清。</b> 下游读的是小写的那个，先写大写等于什么都没写。
    /// </remarks>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> PolicyEnvNames { get; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            ["httpProxy"] = ["http_proxy", "HTTP_PROXY"],
            ["httpsProxy"] = ["https_proxy", "HTTPS_PROXY"],
            ["noProxy"] = ["no_proxy", "NO_PROXY"],
        };

    /// <summary>
    /// 所有携带代理配置的环境名，含本包会读但<b>从不写回</b>的 <c>ALL_PROXY</c>。
    /// </summary>
    /// <remarks>
    /// 要把一个子进程与机器的网络策略隔离开的调用方，清的正好是这些。
    /// </remarks>
    public static IReadOnlyList<string> ProxyEnvNames { get; } =
    [
        "http_proxy", "HTTP_PROXY",
        "https_proxy", "HTTPS_PROXY",
        "no_proxy", "NO_PROXY",
        "all_proxy", "ALL_PROXY",
    ];

    /// <summary>什么都不代理的策略（上游 <c>DIRECT_POLICY</c>）。没装策略的调用方拿它解析 URL。</summary>
    public static ProxyPolicy Direct { get; } = new();

    private static readonly HashSet<string> SupportedSchemes = new(StringComparer.Ordinal) { "http", "https" };

    private static readonly HashSet<string> SocksSchemes =
        new(StringComparer.Ordinal) { "socks", "socks4", "socks4a", "socks5", "socks5h" };

    // ── 环境读取 ────────────────────────────────────────────────────────────

    /// <summary>按下游的优先顺序读一个环境名：小写先、大写兜底，空白值算未设。</summary>
    /// <param name="env">要读的环境。</param>
    /// <param name="lower">小写变量名。</param>
    /// <returns>去空白后的值与给出它的名字；两个拼写都没有时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>"空白算未设"是故意的。</b> 下游自己的 <c>??</c> 链会让一个空的小写名把有内容的大写名
    /// 挡住——用户明明设了代理，却得不到代理，而且没有任何提示。
    /// </remarks>
    private static ProxyCandidateValue? ReadEnv(IProxyEnvironment env, string lower)
    {
        foreach (var name in (string[])[lower, lower.ToUpperInvariant()])
        {
            var value = env.Get(name)?.Trim();
            if (!string.IsNullOrEmpty(value))
            {
                return new ProxyCandidateValue(name, value);
            }
        }

        return null;
    }

    /// <summary>一个环境变量供上了什么。</summary>
    private enum CandidateKind
    {
        /// <summary>可用。</summary>
        Accepted,

        /// <summary>用户为这个 scheme 指名了一个代理，但本包用不了。</summary>
        Rejected,

        /// <summary>没人填这一格。</summary>
        Absent,
    }

    /// <summary>一个格子的状态。</summary>
    /// <remarks>
    /// <b>"被拒"与"空缺"必须分开。</b> 用户为那个 scheme 指名了一个代理、而这个包不认它；
    /// 此时退回另一个 scheme 的代理会把请求送到他从没要求过的地方，而诊断还在说"它直连了"。
    /// </remarks>
    private readonly record struct ProxyCandidate(CandidateKind Kind, string? Value)
    {
        public static ProxyCandidate Absent => new(CandidateKind.Absent, null);

        public static ProxyCandidate Rejected => new(CandidateKind.Rejected, null);

        public static ProxyCandidate Accepted(string value) => new(CandidateKind.Accepted, value);
    }

    /// <summary>校验一个候选代理 URL。</summary>
    /// <param name="candidate">原始值与诊断里要报的名字。</param>
    /// <param name="diagnostics">拒绝记录的去处。</param>
    /// <returns>这个格子的状态。</returns>
    private static ProxyCandidate AcceptProxyUrl(ProxyCandidateValue? candidate, List<ProxyDiagnostic> diagnostics)
    {
        if (candidate is null)
        {
            return ProxyCandidate.Absent;
        }

        // 上游是 `URL.parse(value)`。C# 的 `Uri.TryCreate` 对 `host:port`（没有 scheme）也判失败，
        // 而 JS 会把它读成 scheme `host:` 再被下面的支持集拒掉——两条路都落到"拒收 + invalid"，
        // 差别只在消息上（C207）。
        if (!Uri.TryCreate(candidate.Value, UriKind.Absolute, out var parsed))
        {
            diagnostics.Add(new ProxyDiagnostic(
                ProxyDiagnosticKind.Invalid,
                candidate.Name,
                $"{candidate.Name} is not a valid URL; connecting directly"));
            return ProxyCandidate.Rejected;
        }

        if (SocksSchemes.Contains(parsed.Scheme))
        {
            diagnostics.Add(new ProxyDiagnostic(
                ProxyDiagnosticKind.Socks,
                candidate.Name,
                $"{candidate.Name} names a SOCKS proxy, which is not supported; connecting directly for that scheme"
                + " — set an http:// or https:// proxy URL instead"));
            return ProxyCandidate.Rejected;
        }

        if (!SupportedSchemes.Contains(parsed.Scheme))
        {
            diagnostics.Add(new ProxyDiagnostic(
                ProxyDiagnosticKind.Invalid,
                candidate.Name,
                $"{candidate.Name} uses the unsupported {parsed.Scheme}:// scheme; connecting directly for that scheme"
                + " — set an http:// or https:// proxy URL instead"));
            return ProxyCandidate.Rejected;
        }

        return ProxyCandidate.Accepted(candidate.Value);
    }

    /// <summary>这个代理 URL 本包收不收：可解析，且 scheme 是 <c>http</c> / <c>https</c>。</summary>
    /// <param name="value">环境变量里那个字符串。</param>
    /// <returns>收则为 <see langword="true"/>。</returns>
    /// <remarks>
    /// 与 <see cref="AcceptProxyUrl"/> 用同一套判定，只是不产出诊断。
    /// </remarks>
    public static bool IsSupportedProxyUrl(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return Uri.TryCreate(value, UriKind.Absolute, out var parsed) && SupportedSchemes.Contains(parsed.Scheme);
    }

    /// <summary>先看 scheme 自己的格子，再看兜底——<b>但只在它自己那格是空的时候</b>。</summary>
    /// <param name="own">scheme 自己的名字供上的东西。</param>
    /// <param name="fallbacks">自己那格空时依次尝试的值。</param>
    /// <returns>该 scheme 的代理 URL；直连时为 <see langword="null"/>。</returns>
    private static string? ResolveScheme(ProxyCandidate own, params string?[] fallbacks)
    {
        if (own.Kind == CandidateKind.Accepted)
        {
            return own.Value;
        }

        if (own.Kind == CandidateKind.Rejected)
        {
            return null;
        }

        foreach (var value in fallbacks)
        {
            if (value is not null)
            {
                return value;
            }
        }

        return null;
    }

    // ── 绕过列表 ────────────────────────────────────────────────────────────

    /// <summary>把 <see cref="LoopbackNoProxy"/> 并进一份绕过列表，保留调用方的条目与顺序。</summary>
    /// <param name="noProxy">环境给的绕过列表。</param>
    /// <returns>有效的绕过列表。</returns>
    /// <remarks>
    /// <b>一列 <c>*</c> 已经绕过一切，原样返回。</b> 往 <c>*</c> 后面追加环回条目不会错，
    /// 但会让"用户写了什么"这件事看不出来。
    /// </remarks>
    private static string WithLoopback(string? noProxy)
    {
        var entries = SplitEntries(noProxy);
        if (entries.Contains("*", StringComparer.Ordinal))
        {
            return "*";
        }

        var present = new HashSet<string>(entries.Select(entry => entry.ToLowerInvariant()), StringComparer.Ordinal);
        return string.Join(",", entries.Concat(LoopbackNoProxy.Where(entry => !present.Contains(entry))));
    }

    /// <summary>按逗号与空白切开一份绕过列表。</summary>
    /// <param name="noProxy">原始列表；为空表示空表。</param>
    /// <returns>去空白、去空条目后的列表。</returns>
    private static List<string> SplitEntries(string? noProxy) =>
        [.. ProxyPatterns.EntrySeparator().Split(noProxy ?? string.Empty)
            .Select(entry => entry.Trim())
            .Where(entry => entry.Length > 0)];

    /// <summary>把一条绕过条目切成 host 与可选端口。</summary>
    /// <param name="entry">已去空白的一条。</param>
    /// <returns>host 与（可能有的）端口。</returns>
    /// <remarks>
    /// <b>裸 IPv6 字面量带好几个冒号、却没有端口</b>，所以只有"恰好一个冒号"的条目才切；
    /// 带方括号的字面量从右括号后面取端口。这里的判错方式就是上游注释点名的那一个：
    /// <c>::1</c> 变成 host <c>:</c> port <c>1</c>。
    /// </remarks>
    internal static (string Host, string? Port) SplitHostPort(string entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (entry.StartsWith('['))
        {
            var close = entry.IndexOf(']');
            if (close != -1)
            {
                var rest = entry[(close + 1)..];
                var host = entry[1..close];
                return rest.StartsWith(':') ? (host, rest[1..]) : (host, null);
            }
        }

        var colon = entry.IndexOf(':');
        if (colon != -1 && entry.IndexOf(':', colon + 1) == -1)
        {
            return (entry[..colon], entry[(colon + 1)..]);
        }

        return (entry, null);
    }

    /// <summary>一个主机名是不是"这台机器"。</summary>
    /// <param name="hostname">URL 的主机名，带不带方括号都行。</param>
    /// <returns>环回或未指定地址则为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>代理无法有意义地访问本机。</b> 它会在自己的网络里解析那个地址；而跑在本机上的代理
    /// 会连到一个只监听环回的服务。
    /// </para>
    /// <para>
    /// <b>只按那四个字面条目匹配是不够的</b>：那样会漏掉 <c>127.0.0.2</c>、整个 <c>127.0.0.0/8</c>
    /// 以及 IPv4 映射的写法，而它们全都指向本机。
    /// </para>
    /// </remarks>
    public static bool IsLoopbackHost(string hostname)
    {
        ArgumentNullException.ThrowIfNull(hostname);

        var host = ProxyPatterns.TrailingDot().Replace(ProxyPatterns.Unbracket().Replace(hostname, string.Empty), string.Empty)
            .ToLowerInvariant();

        if (host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal))
        {
            return true;
        }

        if (host is "::1" or "::" or "0.0.0.0")
        {
            return true;
        }

        // 一个 IPv4 映射的 IPv6 地址可能保留点分尾巴，也可能被 URL 归一成两组十六进制——
        // `::ffff:127.0.0.1` 与 `::ffff:7f00:1` 是同一个地址。
        var mapped = ProxyPatterns.MappedIpv6().Match(host);
        if (mapped.Success)
        {
            var high = int.Parse(mapped.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return high >> 8 == 127;
        }

        return ProxyPatterns.LoopbackIpv4().IsMatch(host.StartsWith("::ffff:", StringComparison.Ordinal) ? host[7..] : host);
    }

    /// <summary>一份绕过列表是否豁免某个 URL。</summary>
    /// <param name="noProxy">有效的绕过列表。</param>
    /// <param name="url">请求的 URL。</param>
    /// <returns>必须绕过代理则为 <see langword="true"/>。</returns>
    /// <remarks>
    /// <para>
    /// 一条条目点名一个主机，并与它下面的每一级子域一起匹配——<c>example.com</c> 也绕过
    /// <c>api.example.com</c>；前导 <c>.</c> 或 <c>*.</c> 是一个意思；条目可以带 <c>:port</c>；
    /// <c>*</c> 绕过一切。
    /// </para>
    /// <para>
    /// <b>不认 CIDR。</b> 操作系统的绕过列表里常有 <c>10.0.0.0/8</c>，那得由调用方改写成后缀形式；
    /// 把 <c>/8</c> 当成主机名的一部分去匹配，只会得到一个永远不命中的条目。
    /// </para>
    /// </remarks>
    public static bool BypassesProxy(string noProxy, Uri url)
    {
        ArgumentNullException.ThrowIfNull(noProxy);
        ArgumentNullException.ThrowIfNull(url);

        var host = ProxyPatterns.TrailingDot().Replace(ProxyPatterns.Unbracket().Replace(url.Host, string.Empty), string.Empty)
            .ToLowerInvariant();
        var port = PortOf(url);

        foreach (var raw in ProxyPatterns.EntrySeparator().Split(noProxy))
        {
            var entry = raw.Trim().ToLowerInvariant();
            if (entry.Length == 0)
            {
                continue;
            }

            if (entry == "*")
            {
                return true;
            }

            var (entryHost, entryPort) = SplitHostPort(entry);
            if (entryPort is not null && entryPort != port)
            {
                continue;
            }

            var candidate = ProxyPatterns.TrailingDot().Replace(ProxyPatterns.LeadingDot().Replace(entryHost, string.Empty), string.Empty);
            if (candidate.Length == 0)
            {
                continue;
            }

            if (host == candidate || host.EndsWith("." + candidate, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>URL 的"有效端口"，按上游那套默认值算。</summary>
    /// <param name="url">URL。</param>
    /// <returns>端口字符串。</returns>
    /// <remarks>
    /// <b>不能直接用 <see cref="Uri.Port"/>。</b> 它对 <c>ws:</c> 这类不认识的 scheme 给 <c>-1</c>，
    /// 而上游对非 https 一律给 <c>80</c>——一条带端口的绕过条目因此会在两条路上得出相反结论。
    /// </remarks>
    private static string PortOf(Uri url) =>
        url.IsDefaultPort || url.Port < 0
            ? (url.Scheme == "https" ? "443" : "80")
            : url.Port.ToString(CultureInfo.InvariantCulture);

    // ── 解析 ────────────────────────────────────────────────────────────────

    /// <summary>解析本进程的出站代理策略。</summary>
    /// <param name="env">启动环境；它自己的分层已经让真实变量压过 <c>.env</c> 文件。</param>
    /// <returns>要装上去的策略，以及每一个被拒的候选。</returns>
    /// <remarks>
    /// <para>
    /// <b>优先级：scheme 自己的变量 &gt; <c>ALL_PROXY</c> &gt; （仅 HTTPS）HTTP 代理。</b>
    /// 与下游一致，于是"这个函数说的"与"装上去的 dispatcher 做的"对同一个 URL 不会相反。
    /// </para>
    /// <para>
    /// <b>诊断的顺序是 all → http → https</b>，即候选被考察的顺序，不是最终报出来的顺序。
    /// </para>
    /// </remarks>
    public static ProxyResolution ResolveProxyPolicy(IProxyEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);

        var diagnostics = new List<ProxyDiagnostic>();
        var all = AcceptProxyUrl(ReadEnv(env, "all_proxy"), diagnostics);
        var allValue = all.Kind == CandidateKind.Accepted ? all.Value : null;
        var envHttp = AcceptProxyUrl(ReadEnv(env, "http_proxy"), diagnostics);
        var envHttps = AcceptProxyUrl(ReadEnv(env, "https_proxy"), diagnostics);
        var httpProxy = ResolveScheme(envHttp, allValue);

        // HTTPS 最后才退到 HTTP 代理（与下游一致），但绝不越过"用户为 HTTPS 指名了、本包拒了"。
        var httpsProxy = ResolveScheme(envHttps, allValue, httpProxy);

        if (httpProxy is null && httpsProxy is null)
        {
            return new ProxyResolution(Direct, diagnostics);
        }

        return new ProxyResolution(
            new ProxyPolicy
            {
                HttpProxy = httpProxy,
                HttpsProxy = httpsProxy,
                NoProxy = WithLoopback(ReadEnv(env, "no_proxy")?.Value),
                Source = ProxyPolicySource.Env,
            },
            diagnostics);
    }

    /// <summary>一份策略下，一个 URL 走哪个代理。</summary>
    /// <param name="policy">当前策略。</param>
    /// <param name="url">请求的 URL。</param>
    /// <returns>要隧道的代理 URL；直连时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// 顺序是：先按 scheme 取代理，再看环回，最后看绕过列表。<b>环回在绕过列表之前</b>——
    /// 用户写了一份不含环回的 <c>NO_PROXY</c> 并不能让本机流量走上代理。
    /// </remarks>
    public static string? ProxyForUrl(ProxyPolicy policy, Uri url)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(url);

        var proxy = url.Scheme == "https" ? policy.HttpsProxy
            : url.Scheme == "http" ? policy.HttpProxy
            : null;

        if (proxy is null)
        {
            return null;
        }

        if (IsLoopbackHost(url.Host))
        {
            return null;
        }

        return BypassesProxy(policy.NoProxy, url) ? null : proxy;
    }
}

/// <summary>本层用到的几个正则（生成式，AOT 下不依赖运行时解析）。</summary>
internal static partial class ProxyPatterns
{
    /// <summary>绕过列表的分隔符：逗号与空白。</summary>
    /// <returns>正则。</returns>
    [GeneratedRegex(@"[,\s]+")]
    internal static partial Regex EntrySeparator();

    /// <summary>去掉 IPv6 字面量外面的方括号。</summary>
    /// <returns>正则。</returns>
    [GeneratedRegex(@"^\[|\]$")]
    internal static partial Regex Unbracket();

    /// <summary>一个条目可能带的前导 <c>.</c> 或 <c>*.</c>。</summary>
    /// <returns>正则。</returns>
    [GeneratedRegex(@"^\*?\.")]
    internal static partial Regex LeadingDot();

    /// <summary>尾部的点（<c>example.com.</c> 是同一个名字）。</summary>
    /// <returns>正则。</returns>
    [GeneratedRegex(@"\.$")]
    internal static partial Regex TrailingDot();

    /// <summary>整个 <c>127.0.0.0/8</c>，不是只有它的第一个地址。</summary>
    /// <returns>正则。</returns>
    [GeneratedRegex(
        @"^127\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)$")]
    internal static partial Regex LoopbackIpv4();

    /// <summary>IPv4 映射的 IPv6 写成两组十六进制的那种形态。</summary>
    /// <returns>正则。</returns>
    [GeneratedRegex(@"^::ffff:([0-9a-f]{1,4}):[0-9a-f]{1,4}$")]
    internal static partial Regex MappedIpv6();
}
