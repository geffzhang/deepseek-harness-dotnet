namespace Dsh.Tools;

using Dsh.Cordis;

/// <summary>
/// 每次模型 shell 调用都会重建的 <c>DSH_*</c> 变量注册表（上游 <c>dsh-shell-env</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>这个命名空间是「受信的」，不是「用户环境」。</b> 执行器会先<b>丢弃</b>环境里所有
/// <c>DSH_*</c> 条目，再注入这份快照——于是「进程里恰好残留了一个旧的 <c>DSH_SESSION_ID</c>」
/// 不会变成一个谎报的会话。
/// </para>
/// <para>
/// <b>内置事实归注册表自己所有，插件贡献的另算。</b> 内置的是 <c>DSH_HOME</c>／<c>DSH_SHELL</c>／
/// <c>DSH_SESSION_ID</c>／<c>DSH_PROFILE</c>／<c>DSH_PROFILE_DIR</c> 五个，它们的键<b>被保留</b>：
/// 插件抢先声明 <c>DSH_HOME</c> 会让「家目录在哪」变成由某个插件决定，那是权限提升。
/// </para>
/// <para>
/// <b>贡献者要在注册时就把键声明齐。</b> 因为「谁能写哪个键」必须在第一条命令跑起来之前就查得出来，
/// 而不是等到某次 <c>collect</c> 撞车——那时的报错会挂在一次用户命令上，看起来像 shell 坏了。
/// </para>
/// </remarks>
public sealed class ShellEnvRegistry
{
    /// <summary>注册到上下文时用的服务名（上游 <c>super(ctx, 'shellEnv')</c>）。</summary>
    public const string ServiceName = "shellEnv";

    /// <summary>受管变量的前缀（上游 <c>DSH_ENV_PREFIX</c>，由 <c>dsh-shell</c> 导出）。</summary>
    /// <remarks>
    /// <b>本仓自带这一份。</b> 上游从 <c>dsh-shell</c> 导入它，而本仓的 <c>Dsh.Tools</c> 是
    /// <c>shell</c>／<c>shell-env</c> 两个包共同的落点，没有单独的 <c>dsh-shell</c> 常量导出方。
    /// 它是**契约而不是实现细节**：执行器、注册表、工具三处必须完全一致。
    /// </remarks>
    public const string EnvPrefix = "DSH_";

    /// <summary><c>DSH_HOME</c> 的键（上游 <c>DSH_HOME_ENV</c>）。</summary>
    public const string DshHomeKey = EnvPrefix + "HOME";

    private const string ShellKey = EnvPrefix + "SHELL";
    private const string SessionIdKey = EnvPrefix + "SESSION_ID";
    private const string ProfileKey = EnvPrefix + "PROFILE";
    private const string ProfileDirKey = EnvPrefix + "PROFILE_DIR";

    /// <summary>
    /// 保留键：内置事实自己拥有，贡献者不得声明。
    /// </summary>
    /// <remarks>
    /// <b>这不是「重复检测」的附带效果，是独立的一条规则。</b> 一个从未被占用过的保留键
    /// （比如没配 profile 时的 <c>DSH_PROFILE</c>）也必须拒绝——否则「今天没人占、明天有人占」
    /// 会让同一个插件在不同部署上表现不同。
    /// </remarks>
    private static readonly HashSet<string> ReservedKeys =
    [
        DshHomeKey,
        ShellKey,
        SessionIdKey,
        ProfileKey,
        ProfileDirKey,
    ];

    /// <summary>键后半段的要求：大写字母开头、只含大写字母／数字／下划线。</summary>
    private static readonly System.Text.RegularExpressions.Regex KeySuffix =
        new("^[A-Z][A-Z0-9_]*$", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));

    private readonly Context _ctx;
    private readonly string _dshHome;
    private readonly Func<ToolExecution, string?> _sessionIdOf;
    private readonly Dictionary<string, BashEnvContributor> _contributors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _keyOwners = new(StringComparer.Ordinal);

    /// <summary>创建并安装 <c>ctx.shellEnv</c> 服务。</summary>
    /// <param name="ctx">拥有服务与注册的上下文。</param>
    /// <param name="dshHome">
    /// 内置变量 <c>DSH_HOME</c> 的值（**已解析好的绝对路径**）。
    /// </param>
    /// <param name="sessionIdOf">
    /// 从一次执行里取会话 id；<see langword="null"/> 用默认实现。
    /// </param>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 形状差一：<paramref name="dshHome"/> 是必填的已解析路径。</b> 上游缺省走
    /// <c>$DSH_HOME</c>／<c>~/.dsh</c>，那一步由 <c>dsh-home-paths</c> 做；本仓那个包是 L5
    /// 而同层不能互引（§195），所以解析责任留在调用方（与上游 launcher 解析后传入同形）。
    /// </para>
    /// <para>
    /// <b>⚠️ 形状差二：会话 id 是「注入的取值函数」而不是直接读 <c>execution.agent</c>。</b>
    /// 上游的 <c>ToolExecution.agent</c> 是类型化的 <c>Agent</c>，直接
    /// <c>execution.agent.session.header.id</c>；本仓的 <see cref="ToolExecution.Agent"/> 是
    /// <see langword="object"/>（L4 不认识 <c>Agent</c>，而 <c>Agent</c> 类本身也还没落）。
    /// 把取值方式做成参数，好处是**这一层不必为了一个 id 去引 L5**，而且判据能直接驱动它。
    /// </para>
    /// </remarks>
    public ShellEnvRegistry(
        Context ctx,
        string? dshHome = null,
        Func<ToolExecution, string?>? sessionIdOf = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        _ctx = ctx;
        // ⚠️ 家目录解析交给调用方，本层只收结果。
        // `HomePath.ResolveDshHome` 在 `Dsh.HomePaths`（同为 L5），两个 L5 不能互相引用（§195）。
        // 上游的 config.dshHome 本来也是外部给的（launcher 解析完再传）。
        _dshHome = dshHome ?? throw new ArgumentNullException(nameof(dshHome));
        _sessionIdOf = sessionIdOf ?? (static execution => execution.Agent is Dsh.Session.Session session ? session.Id.Value : null);

        _ = ctx.Provide(ServiceName, this);
    }

    /// <summary>
    /// 注册一个环境贡献者。名字与键都唯一，内置键是保留的。
    /// </summary>
    /// <param name="contributor">声明的键所有权与每次执行的取值函数。</param>
    /// <param name="caller">
    /// 注册方上下文（它的 fiber 决定这次贡献能活多久）；<see langword="null"/> 用注册表自己的。
    /// </param>
    /// <returns>注销这次贡献的句柄。</returns>
    /// <remarks>
    /// <para>
    /// <b>注册跟着<b>调用方</b>的 fiber 走</b>（上游 <c>this.ctx.effect(...)</c>）：一个插件被卸载时，
    /// 它贡献的变量一起消失，而不是等到整个进程结束。
    /// </para>
    /// <para>
    /// <b>⚠️ 形状差：调用方是显式参数，不是 `this.ctx`。</b> 上游的 <c>this.ctx</c> 在 cordis 里
    /// 指**当前活跃 fiber**（即调用方）。本仓的 <see cref="Context"/> 是显式对象、没有那个
    /// 「当前活跃」概念，所以要把调用方传进来，否则注册会挂在注册表自己的 fiber 上——
    /// 那样插件卸载时贡献**不会**消失（§479 首轮判据实测红在这里）。
    /// </para>
    /// </remarks>
    public IEffectHandle Register(BashEnvContributor contributor, Context? caller = null)
    {
        ArgumentNullException.ThrowIfNull(contributor);

        return (caller ?? _ctx).Effect(
            () =>
            {
                if (contributor.Name.Trim().Length == 0)
                {
                    throw new InvalidOperationException("bash env contributor name must be non-empty");
                }

                if (_contributors.ContainsKey(contributor.Name))
                {
                    throw new InvalidOperationException(
                        $"bash env contributor \"{contributor.Name}\" is already registered");
                }

                foreach (var (key, variable) in contributor.Variables)
                {
                    if (!key.StartsWith(EnvPrefix, StringComparison.Ordinal)
                        || !KeySuffix.IsMatch(key[EnvPrefix.Length..]))
                    {
                        throw new InvalidOperationException(
                            $"bash env contributor \"{contributor.Name}\" declared invalid key \"{key}\"");
                    }

                    if (ReservedKeys.Contains(key))
                    {
                        throw new InvalidOperationException(
                            $"bash env contributor \"{contributor.Name}\" cannot own reserved key \"{key}\"");
                    }

                    if (variable.Description.Trim().Length == 0)
                    {
                        throw new InvalidOperationException(
                            $"bash env contributor \"{contributor.Name}\" must describe \"{key}\"");
                    }

                    if (_keyOwners.TryGetValue(key, out var owner))
                    {
                        throw new InvalidOperationException(
                            $"bash env key \"{key}\" is already owned by contributor \"{owner}\"; "
                            + $"contributor \"{contributor.Name}\" cannot also own it");
                    }
                }

                _contributors[contributor.Name] = contributor;
                foreach (var (key, _) in contributor.Variables)
                {
                    _keyOwners[key] = contributor.Name;
                }

                return new Effect.Disposer(() =>
                {
                    _ = _contributors.Remove(contributor.Name);
                    foreach (var (key, _) in contributor.Variables)
                    {
                        _ = _keyOwners.Remove(key);
                    }

                    return ValueTask.CompletedTask;
                });
            },
            "bashEnv.register()");
    }

    /// <summary>为一次 shell 工具执行构造受信的 <c>DSH_*</c> 快照。</summary>
    /// <param name="execution">当前工具执行。</param>
    /// <returns>内置事实 ＋ 当前贡献的不可变覆盖表，按键名升序。</returns>
    /// <exception cref="InvalidOperationException">
    /// 贡献者返回了未声明的键，或返回了非字符串值。
    /// </exception>
    public IReadOnlyDictionary<string, string> Collect(ToolExecution execution)
    {
        ArgumentNullException.ThrowIfNull(execution);

        var values = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            [DshHomeKey] = _dshHome,
            [ShellKey] = "1",
        };

        if (_sessionIdOf(execution) is { Length: > 0 } sessionId)
        {
            values[SessionIdKey] = sessionId;
        }

        // 上游读 ctx.get('profileContext')；本仓该服务未落，故按「有没有提供」探测。
        if (_ctx.Get<ProfileContext>(ProfileContext.ServiceName, strict: false) is { } profile)
        {
            values[ProfileKey] = profile.Name;
            values[ProfileDirKey] = profile.Dir;
        }

        foreach (var contributor in _contributors.Values.OrderBy(item => item.Name, StringComparer.Ordinal))
        {
            foreach (var (key, value) in contributor.Resolve(execution))
            {
                if (!contributor.Variables.ContainsKey(key))
                {
                    throw new InvalidOperationException(
                        $"bash env contributor \"{contributor.Name}\" returned undeclared key \"{key}\"");
                }

                if (value is null)
                {
                    throw new InvalidOperationException(
                        $"bash env contributor \"{contributor.Name}\" returned a non-string value for \"{key}\"");
                }

                values[key] = value;
            }
        }

        return values;
    }

    /// <summary>
    /// 列出插件贡献的变量声明，<b>不执行</b>它们的取值函数。
    /// </summary>
    /// <returns>按键名升序的声明。</returns>
    /// <remarks>
    /// <b>⚠️ 只有贡献者，不含内置事实。</b> 上游在这里留了一条 <c>TODO</c> 说明同一件事：
    /// 在诊断／prompt／UI 把 <c>List()</c> 当成「完整环境目录」之前，它只是「插件贡献了什么」。
    /// 本片照实保留这个边界，不假装完整。
    /// </remarks>
    public IReadOnlyList<BashEnvVariableInfo> List()
        => _contributors.Values
            .SelectMany(contributor => contributor.Variables.Select(pair => new BashEnvVariableInfo(
                Contributor: contributor.Name,
                Description: pair.Value.Description,
                Key: pair.Key)))
            .OrderBy(info => info.Key, StringComparer.Ordinal)
            .ToList();
}

/// <summary>一个受管 <c>DSH_*</c> 变量的模型可见元数据（上游 <c>BashEnvVariable</c>）。</summary>
/// <param name="Description">这个变量代表的环境事实的一句话描述。</param>
public sealed record BashEnvVariable(string Description);

/// <summary>
/// 插件对「每次模型 shell 调用的受管环境」的一份贡献（上游 <c>BashEnvContributor</c>）。
/// </summary>
/// <param name="Name">稳定名字，用于诊断与重复检测。</param>
/// <param name="Variables">
/// 这个贡献者**可能返回的全部** <c>DSH_*</c> 键。声明齐了，冲突才能在第一条命令之前查出来。
/// </param>
/// <param name="Resolve">
/// 为一次执行算出可用的值；只允许返回 <paramref name="Variables"/> 里声明过的键。
/// </param>
public sealed record BashEnvContributor(
    string Name,
    IReadOnlyDictionary<string, BashEnvVariable> Variables,
    Func<ToolExecution, IReadOnlyDictionary<string, string?>> Resolve);

/// <summary>一个可枚举的声明（上游 <c>BashEnvVariableInfo</c>）。</summary>
/// <param name="Contributor">拥有这个变量的贡献者。</param>
/// <param name="Description">描述。</param>
/// <param name="Key">声明的 <c>DSH_*</c> 变量名。</param>
public sealed record BashEnvVariableInfo(string Contributor, string Description, string Key);

/// <summary>
/// 启动器提供的 profile 上下文（上游 <c>ctx.profileContext</c>）。
/// </summary>
/// <param name="Name">profile 名字。</param>
/// <param name="Dir">profile 目录。</param>
/// <remarks>
/// <b>⚠️ 本仓只落内置事实用到的那两个字段。</b> 上游的 <c>profileContext</c> 还带
/// <c>patchPath</c>／<c>installAnchor</c>／<c>cwd</c>／<c>home</c>／<c>startedBundles</c>／
/// <c>overlays</c>／<c>telemetryDisabledEnv</c>，它们的前置是 <c>dsh-app-boot</c> 的 profile 装配
/// （本仓有 <c>Dsh.Boot.AppBoot</c> 但未把它开成服务）⇒ **留后、不声称已验**。
/// </remarks>
public sealed record ProfileContext(string Name, string Dir)
{
    /// <summary>注册到上下文时用的服务名。</summary>
    public const string ServiceName = "profileContext";
}
