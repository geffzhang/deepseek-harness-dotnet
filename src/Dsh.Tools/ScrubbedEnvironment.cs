namespace Dsh.Tools;

/// <summary>
/// 子进程环境的「脱敏起点」：父环境减去凭据形状的名字、再减去全部 <c>DSH_*</c>
/// （上游 <c>subprocess/src/index.ts</c> 的 <c>scrubbedParentEnv</c> 与
/// <c>SENSITIVE_ENV_PATTERN</c>／<c>DSH_ENV_PREFIX</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落脱敏那一半，代理覆盖那半边<strong>已由既有程序集承担</strong>。</b>
/// 上游 <c>scrubbedParentEnv</c> 在脱敏之后还要叠一层 <c>proxyEnvironmentForChild()</c>
/// （把代理名字恢复成用户导出的那一份，并补上子进程 Node 需要的标志位）。
/// 本仓 <c>Dsh.Http.Proxy/ChildEnvironment.ProxyEnvironmentForChild</c> 已经落了那份覆盖层
/// ——**同一件事不写第二遍**：调用方拿到这里的脱敏结果之后，把
/// <c>ChildEnvironment.ProxyEnvironmentForChild(policy, inherited)</c> 的返回值叠上去即可，
/// 那条路径的判据在 <c>Dsh.Http.Proxy.Tests</c> 里。所以本片**不新增差异条目**：
/// 上游那半边在本仓有等价物，只是落点不在同一个程序集。
/// </para>
/// <para>
/// <b>⚠️ 两把刀都必须<strong>大小写不敏感</strong>。</b> Windows 的环境名不区分大小写，
/// 于是父进程里一个 <c>dsh_scrub_probe_lower</c> 若不按不敏感匹配就会活下来，而子进程读
/// <c>$env:DSH_*</c> 时又能读到它——脱敏形同虚设。反过来，POSIX 上故意写小写 <c>dsh_*</c>
/// 是不现实的做法，所以统一按不敏感处理不会误伤。
/// </para>
/// <para>
/// <b>⚠️ 显式传入的条目在脱敏<strong>之后</strong>合入。</b> 上游注释写明：一个**故意**转发的
/// 凭据能活下来，因为它走的是 spec 的显式 <c>env</c>，而那一层在这个 scrub 之后才 merge。
/// 所以本函数**只读父环境**，不接受"额外条目"参数——加了就会诱导调用方把显式值也送进脱敏、
/// 于是它被悄悄抹掉。
/// </para>
/// </remarks>
public static class ScrubbedEnvironment
{
    /// <summary>凭据形状的名字（上游 <c>SENSITIVE_ENV_PATTERN = /KEY|PASSWORD|SECRET|TOKEN/i</c>）。</summary>
    /// <remarks>
    /// <b>⚠️ 这是一条<em>启发式</em>，不是白名单。</b> 上游只有这一条正则、覆盖全仓每个 spawner。
    /// 它认得 <c>DEEPSEEK_API_KEY</c>／<c>GITHUB_TOKEN</c>／<c>DB_PASSWORD</c>／<c>CLIENT_SECRET</c>，
    /// 也误伤 <c>KEYBOARD_LAYOUT</c>（含 <c>KEY</c>）——上游接受这个误伤，因为反过来（漏掉一个真凭据）
    /// 是密钥泄漏。**别为了"更准"把它改成精确列表**：那会让每一个新出现的凭据命名都成为一次泄漏窗口。
    /// </remarks>
    public static readonly string[] SensitiveNameFragments = ["KEY", "PASSWORD", "SECRET", "TOKEN"];

    /// <summary>harness 自己的环境名前缀（上游 <c>DSH_ENV_PREFIX = 'DSH_'</c>）。</summary>
    public const string EnvironmentPrefix = "DSH_";

    /// <summary>这个名字是不是凭据形状（大小写不敏感）。</summary>
    /// <param name="name">环境变量名。</param>
    /// <returns>名字里含 <c>KEY</c>／<c>PASSWORD</c>／<c>SECRET</c>／<c>TOKEN</c> 之一。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> 为 <see langword="null"/>。</exception>
    public static bool IsSensitiveName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        foreach (var fragment in SensitiveNameFragments)
        {
            if (name.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>这个名字是不是 harness 自己的（大小写不敏感地以 <c>DSH_</c> 开头）。</summary>
    /// <param name="name">环境变量名。</param>
    /// <returns>是 harness 自己的名字。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> 为 <see langword="null"/>。</exception>
    public static bool IsHarnessName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.StartsWith(EnvironmentPrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 父环境减去凭据形状的名字、再减去全部 <c>DSH_*</c>；值为 <see langword="null"/> 的条目也丢掉。
    /// </summary>
    /// <param name="parent">父环境（通常是 <see cref="System.Environment.GetEnvironmentVariables()"/> 的投影）。</param>
    /// <returns>一份新的、可以交给子进程的环境。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parent"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>返回新字典、不改入参。</b> 上游是纯函数（<c>Object.entries</c> 造新对象），
    /// 本仓照做——改入参会让"同一个父环境被两次脱敏"变成非幂等，而调用方普遍会在多条 spawn
    /// 之间共享同一个父环境快照。
    /// </para>
    /// <para>
    /// <b>⚠️ 值为 <see langword="null"/> 的条目丢掉，不是保留成空串。</b> 上游判的是
    /// <c>value !== undefined</c>；本仓的 <c>string?</c> 里 <see langword="null"/> 表达同一件事。
    /// 「变量在那里但没值」与「变量不在那里」对子进程是同一种情形，保留成空串反而会让
    /// <c>HTTP_PROXY=</c> 这种"显式清空"的语义被凭空造出来。
    /// </para>
    /// <para>
    /// <b><c>PATH</c>／<c>HOME</c>／locale／代理变量都要活下来。</b> 它们不含那四个词片段，
    /// 也不是 <c>DSH_</c> 开头——判据里专门钉了 <c>PATH</c> 必须还在，因为没有 PATH 的子进程
    /// 连最常见的命令都跑不起来。
    /// </para>
    /// </remarks>
    public static IReadOnlyDictionary<string, string> Scrub(
        IReadOnlyDictionary<string, string?> parent)
    {
        ArgumentNullException.ThrowIfNull(parent);

        var scrubbed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in parent)
        {
            if (value is null || IsSensitiveName(name) || IsHarnessName(name))
            {
                continue;
            }

            scrubbed[name] = value;
        }

        return scrubbed;
    }
}
