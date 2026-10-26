namespace Dsh.HomePaths;

/// <summary>dsh 用户数据根路径的解析、显示与规范化。</summary>
/// <remarks>
/// <para>
/// 上游是一个模块（`@deepseek-ai/dsh-home-paths`），本仓收成一个静态类——C# 没有模块级自由函数，
/// 而这些函数的共同点正是"都在回答同一个问题：用户的 dsh 数据在哪儿"。
/// </para>
/// <para>
/// <b>优先级是这一层的全部内容</b>：显式路径 &gt; 环境变量 &gt; 默认值，三级各自有坑。
/// 显式路径即使是空串也算"给了"（与空环境变量不同）；环境变量的空串与纯空白等于未设；
/// 三级都缺席才落到 `~/.dsh`。这三条各自有专门用例，因为**它们互相之间只差一个 `??` 与一个 `trim()`**。
/// </para>
/// <para>
/// <b>两个根不是父子关系。</b> `.dsh` 是 dsh 自己的家，`.agents` 是与其他 agent 工具共享的配置根，
/// 它们各有各的环境变量，互不继承；把后者塞进前者会让共享配置变成 dsh 私有。
/// </para>
/// </remarks>
public static class HomePath
{
    /// <summary>默认 dsh 根目录名（OS home 之下）。</summary>
    public const string DshHomeDirectoryName = ".dsh";

    /// <summary>默认 dsh 根的显示形式（永不暴露绝对路径）。</summary>
    public const string DefaultDshHomeDisplay = "~/.dsh";

    /// <summary>覆盖默认 dsh 根的环境变量名。</summary>
    public const string DshHomeEnvironmentVariable = "DSH_HOME";

    /// <summary>默认共享 agent 配置根目录名（OS home 之下）。</summary>
    public const string AgentsHomeDirectoryName = ".agents";

    /// <summary>默认共享 agent 配置根的显示形式。</summary>
    public const string DefaultAgentsHomeDisplay = "~/.agents";

    /// <summary>覆盖默认共享配置根的环境变量名。</summary>
    public const string AgentsHomeEnvironmentVariable = "DSH_AGENTS_HOME";

    /// <summary>当前用户的操作系统 home。</summary>
    /// <returns>绝对路径；两者都取不到时为空串。</returns>
    /// <remarks>
    /// <b>与 Node 的 `os.homedir()` 对齐的是取值顺序而不是实现</b>：Unix 上 `$HOME` 优先，
    /// Windows 上是 `USERPROFILE`。`DoNotVerify` 是有意的——路径不存在也要返回它，
    /// 因为"家目录还没建"与"没有家目录"是两件事，而后者会让下面每一级都落到相对路径。
    /// </remarks>
    public static string Homedir()
    {
        var home = Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolderOption.DoNotVerify);
        if (home.Length > 0)
        {
            return home;
        }

        // 容器与最小化镜像里 USERPROFILE 可能为空、而 HOME 有值。
        return Environment.GetEnvironmentVariable("HOME") ?? string.Empty;
    }

    /// <summary>默认 dsh 根。</summary>
    /// <returns>绝对路径。</returns>
    public static string DefaultDshHome() => Path.Join(Homedir(), DshHomeDirectoryName);

    /// <summary>默认共享 agent 配置根。</summary>
    /// <returns>绝对路径。</returns>
    public static string DefaultAgentsHome() => Path.Join(Homedir(), AgentsHomeDirectoryName);

    /// <summary>把受支持的波浪号前缀展开成操作系统 home。</summary>
    /// <param name="path">可能以 `~`、`~/`、`~\` 开头的配置路径。</param>
    /// <returns>展开后的路径；没有受支持的前缀时原样返回。</returns>
    /// <remarks>
    /// <b>`~\` 在两个平台上都展开</b>——上游就是这么写的（`startsWith('~\\')` 不分平台），
    /// 于是 Unix 上 `~\x` 也变成 `<home>/x`。这里照抄而不是"顺手修正"，因为配置文件的作者
    /// 可能同时在 Windows 与 WSL 上用它。
    /// </remarks>
    public static string ExpandHomePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (path == "~")
        {
            return Homedir();
        }

        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
        {
            // 上游是 join(home, slice(2))：join 会归一化，所以 `~/a/../b` 也在这里落到 `home/b`。
            return Normalize(Path.GetFullPath(Path.Join(Homedir(), path[2..])));
        }

        return path;
    }

    /// <summary>解析 dsh 根：显式路径 &gt; `$DSH_HOME` &gt; `~/.dsh`。</summary>
    /// <param name="configured">显式覆盖，优先级最高；空串也算显式（解析为当前工作目录）。</param>
    /// <param name="env">读取 `DSH_HOME` 的映射；省略时读进程环境。</param>
    /// <returns>归一化的绝对路径。</returns>
    /// <remarks>
    /// <b>"空串也算显式"不是笔误，是上游的 `??`。</b> 空**环境变量**被当未设（见下），
    /// 但显式传入的空串会走到 `resolve('')`，也就是当前工作目录——两条路对空值的态度相反，
    /// 用例 `ExplicitEmptyRootResolvesToTheWorkingDirectory` 专门钉这一条。
    /// </remarks>
    public static string ResolveDshHome(string? configured = null, IReadOnlyDictionary<string, string?>? env = null) =>
        ResolveRoot(configured, env, DshHomeEnvironmentVariable, DefaultDshHome);

    /// <summary>解析共享 agent 配置根：显式路径 &gt; `$DSH_AGENTS_HOME` &gt; `~/.agents`。</summary>
    /// <param name="configured">显式覆盖，优先级最高。</param>
    /// <param name="env">读取 `DSH_AGENTS_HOME` 的映射；省略时读进程环境。</param>
    /// <returns>归一化的绝对路径。</returns>
    public static string ResolveAgentsHome(string? configured = null, IReadOnlyDictionary<string, string?>? env = null) =>
        ResolveRoot(configured, env, AgentsHomeEnvironmentVariable, DefaultAgentsHome);

    /// <summary>把若干段拼到解析出来的 dsh 根下。</summary>
    /// <param name="segments">追加的路径段；为空时就是根本身。</param>
    /// <returns>归一化的绝对路径。</returns>
    public static string DshHomePath(params string[] segments) => JoinOnto(ResolveDshHome(), segments);

    /// <summary>把若干段拼到 dsh 根的 `cache` 目录下（不创建它）。</summary>
    /// <param name="segments">追加的路径段；为空时就是 `cache` 目录本身。</param>
    /// <returns>归一化的绝对路径。</returns>
    /// <remarks>
    /// <b>与下面那个重载的区分是"第一个参数是人还是路径"。</b> 上游用一个联合参数
    /// （`string | { dshHome?: string }`）加 `typeof === 'string'` 分派；C# 用两个重载表达同一件事，
    /// 于是"字符串开头 = 第一段路径"在类型上就成立，不需要运行时分支。
    /// </remarks>
    public static string DshCachePath(params string[] segments) => DshHomePath(["cache", .. segments]);

    /// <summary>把若干段拼到（可显式指定的）dsh 根的 `cache` 目录下。</summary>
    /// <param name="options">显式的 dsh 根覆盖；其 <see cref="DshCachePathOptions.DshHome"/> 为 <see langword="null"/> 时读环境。</param>
    /// <param name="segments">追加的路径段。</param>
    /// <returns>归一化的绝对路径。</returns>
    public static string DshCachePath(DshCachePathOptions options, params string[] segments) =>
        JoinOnto(ResolveDshHome(options?.DshHome), ["cache", .. segments]);

    /// <summary>把已解析的 dsh 根显示成符号形式。</summary>
    /// <param name="resolvedHome"><see cref="ResolveDshHome"/> 的结果。</param>
    /// <returns>默认根给 `~/.dsh`，其余一律 `$DSH_HOME`。</returns>
    /// <remarks>
    /// <b>这里永不返回绝对路径。</b> 用户把日志贴到 issue 里时，家目录就是隐私；
    /// 而"配置过了"这件事用 `$DSH_HOME` 就能说清。比较是逐字符的（不走文件系统、
    /// 不忽略大小写）——所以同一个目录换个大小写就会显示成 `$DSH_HOME`，那是上游的行为。
    /// </remarks>
    public static string DshHomeDisplay(string resolvedHome) =>
        RootDisplay(resolvedHome, DefaultDshHome(), DefaultDshHomeDisplay, DshHomeEnvironmentVariable);

    /// <summary>把已解析的共享配置根显示成符号形式。</summary>
    /// <param name="resolvedHome"><see cref="ResolveAgentsHome"/> 的结果。</param>
    /// <returns>默认根给 `~/.agents`，其余一律 `$DSH_AGENTS_HOME`。</returns>
    public static string AgentsHomeDisplay(string resolvedHome) =>
        RootDisplay(resolvedHome, DefaultAgentsHome(), DefaultAgentsHomeDisplay, AgentsHomeEnvironmentVariable);

    /// <summary>给原生文件监视器一个规范拼写，即使末尾几段还不存在。</summary>
    /// <param name="path">监视目标或根；相对路径按当前目录解析。</param>
    /// <returns>已规范化的最深存在祖先，加上原样保留的缺失后缀。</returns>
    /// <exception cref="IOException">缺失后缀的最近存在祖先不是可枚举的目录。</exception>
    /// <remarks>
    /// <para>
    /// <b>为什么不能只做 `Path.GetFullPath`。</b> 监视器后端报回来的路径是**链接已解开**的形式，
    /// 而调用方手上是配置里写的拼写（可能经过 junction）。两个拼写对不上，症状是"事件永远匹配不到我的路径"，
    /// 而且只在配了软链接的机器上出现。
    /// </para>
    /// <para>
    /// <b>为什么缺失后缀要单独处理。</b> `realpath`（以及本仓的等价物）只对存在的路径有答案；
    /// 而监视的目标常常还没建（首次启动就是这样）。所以爬升到最深的存在祖先、规范化它、
    /// 再把缺失的部分接回去——这也是"短名别名与长路径混用"唯一能解的地方。
    /// </para>
    /// <para>
    /// <b>"存在但是个文件"必须显式判。</b> Windows 上把一个文件当父目录探，报的是"不存在"
    /// 而不是"不是目录"，于是爬升会一路爬到那个文件本身、并且认为后缀是"缺失"的。
    /// 所以规范化之后还要真的**打开一次目录枚举**：只有它才能把 `file/child` 与 `dir/child` 分开。
    /// </para>
    /// </remarks>
    public static Task<string> CanonicalizeWatchPathAsync(string path) => Task.FromResult(CanonicalizeWatchPath(path));

    /// <summary>同 <see cref="CanonicalizeWatchPathAsync"/>，同步版本。</summary>
    /// <param name="path">监视目标或根；相对路径按当前目录解析。</param>
    /// <returns>已规范化的最深存在祖先，加上原样保留的缺失后缀。</returns>
    /// <exception cref="IOException">缺失后缀的最近存在祖先不是可枚举的目录。</exception>
    public static string CanonicalizeWatchPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        var current = ResolvePath(path);
        var missing = new List<string>();
        while (!Directory.Exists(current) && !File.Exists(current))
        {
            var parent = Path.GetDirectoryName(current);
            if (parent is null || string.Equals(parent, current, StringComparison.Ordinal))
            {
                // 文件系统的根一定存在，所以走到这里说明输入本身畸形（例如 Windows 的 UNC 残片）。
                throw new IOException($"cannot canonicalize a watch path with no existing ancestor: {path}");
            }

            missing.Add(Path.GetFileName(current));
            current = parent;
        }

        var canonical = CanonicalizeExisting(current);
        if (missing.Count > 0)
        {
            RequireEnumerableDirectory(canonical);
        }

        missing.Reverse();
        return JoinOnto(canonical, [.. missing]);
    }

    /// <summary>三级优先级的唯一实现。</summary>
    /// <param name="configured">显式覆盖。</param>
    /// <param name="env">环境映射；<see langword="null"/> 表示读进程环境。</param>
    /// <param name="envName">要读的环境变量名。</param>
    /// <param name="fallback">两者都缺席时的默认根。</param>
    /// <returns>归一化的绝对路径。</returns>
    private static string ResolveRoot(
        string? configured,
        IReadOnlyDictionary<string, string?>? env,
        string envName,
        Func<string> fallback)
    {
        var fromEnv = Lookup(env, envName);

        // 空串与纯空白的环境变量 = 未设：否则一个 `DSH_HOME=` 的 shell profile
        // 会把整个家目录静默挪到当前工作目录。
        var selected = configured ?? (fromEnv is not null && fromEnv.Trim().Length > 0 ? fromEnv : fallback());
        return ResolvePath(ExpandHomePath(selected));
    }

    /// <summary>读一个环境值。</summary>
    /// <param name="env">映射；<see langword="null"/> 表示进程环境。</param>
    /// <param name="name">变量名。</param>
    /// <returns>值，或 <see langword="null"/>。</returns>
    /// <remarks>
    /// 两条路的大小写语义不同，而且是刻意不同的：显式映射按逐字符匹配（上游对普通对象取键就是这样），
    /// 进程环境按操作系统的规矩（Windows 不分大小写）。
    /// </remarks>
    private static string? Lookup(IReadOnlyDictionary<string, string?>? env, string name) =>
        env is null
            ? Environment.GetEnvironmentVariable(name)
            : env.TryGetValue(name, out var value) ? value : null;

    /// <summary>符号化显示的唯一实现。</summary>
    /// <param name="resolvedRoot">已解析的根。</param>
    /// <param name="defaultRoot">默认根。</param>
    /// <param name="defaultLabel">默认根的符号名。</param>
    /// <param name="envName">其余根使用的环境变量名。</param>
    /// <returns>符号标签。</returns>
    private static string RootDisplay(string resolvedRoot, string defaultRoot, string defaultLabel, string envName) =>
        string.Equals(resolvedRoot, ResolvePath(defaultRoot), StringComparison.Ordinal)
            ? defaultLabel
            : "$" + envName;

    /// <summary>解析成绝对路径。</summary>
    /// <param name="path">输入路径。</param>
    /// <returns>归一化的绝对路径。</returns>
    /// <remarks>
    /// <b>空串要显式接住。</b> 上游 `resolve('')` 给当前工作目录，而 .NET 的 `Path.GetFullPath("")`
    /// 直接抛 `ArgumentException`——这是两套平台 API 对"空路径"的态度相反，不是可以忽略的边角。
    /// </remarks>
    private static string ResolvePath(string path) => Normalize(Path.GetFullPath(path.Length == 0 ? "." : path));

    /// <summary>吃掉尾部多余的分隔符。</summary>
    /// <param name="path">归一化之后的路径。</param>
    /// <returns>与 Node 的 `join` / `resolve` 同形的路径。</returns>
    /// <remarks>
    /// <b>两套平台 API 在这一位上不一致：</b> Node 的 `join('/a', '')` 与 `resolve('/a/')` 都给 `/a`，
    /// 而 .NET 的 `Path.Join` / `Path.GetFullPath` 可能把尾部分隔符留着。差一个字符的症状是
    /// "前缀比较对不上"（监视器、缓存键、日志里的路径全都按字符串比）。
    /// 根路径（`/`、`C:\`、UNC 共享根）**不能**被削，所以先取根的长度当护栏。
    /// </remarks>
    private static string Normalize(string path)
    {
        var root = Path.GetPathRoot(path) ?? string.Empty;
        if (path.Length <= root.Length)
        {
            return path;
        }

        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return trimmed.Length >= root.Length ? trimmed : path;
    }

    /// <summary>把若干段拼到一个已经是绝对的根上。</summary>
    /// <param name="root">绝对根。</param>
    /// <param name="segments">追加段。</param>
    /// <returns>归一化的绝对路径。</returns>
    private static string JoinOnto(string root, params string[] segments)
    {
        if (segments.Length == 0)
        {
            return root;
        }

        // Path.Join 与 Combine 的差别正好是这里要的：后续段一律当相对段
        // （Combine 遇到 "/abs" 会把它当新根，而 path.join 只会接上去）。
        var parts = new string[segments.Length + 1];
        parts[0] = root;
        Array.Copy(segments, 0, parts, 1, segments.Length);
        return Normalize(Path.GetFullPath(Path.Join(parts)));
    }

    /// <summary>解开路径上每一段里的链接。</summary>
    /// <param name="fullPath">已存在的绝对路径。</param>
    /// <returns>链接解开后的路径。</returns>
    /// <remarks>
    /// <b>逐段解，不能只解末端。</b> `ResolveLinkTarget` 只回答"这条路径本身是不是链接"，
    /// 而 `alias/later/config.yml` 里链接在**祖先**上。上游用 `realpath` 一次拿到答案，
    /// 本仓没有等价 API，于是从根往下走、每段解一次。
    /// </remarks>
    private static string CanonicalizeExisting(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath) ?? string.Empty;
        var current = root.Length > 0 ? root : Directory.GetCurrentDirectory();
        foreach (var segment in fullPath[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Join(current, segment);

            // 链接可以指向另一个链接；上游 realpath 一次到底，这里用有界循环追上它。
            for (var guard = 0; guard < 64; guard++)
            {
                if (LinkTargetOf(current) is not { } target)
                {
                    break;
                }

                current = target;
            }
        }

        return current;
    }

    /// <summary>问一条已存在的路径是不是链接。</summary>
    /// <param name="path">路径。</param>
    /// <returns>最终目标的绝对路径；不是链接时为 <see langword="null"/>。</returns>
    private static string? LinkTargetOf(string path)
    {
        FileSystemInfo? info = Directory.Exists(path)
            ? new DirectoryInfo(path)
            : File.Exists(path) ? new FileInfo(path) : null;

        return info?.ResolveLinkTarget(returnFinalTarget: true)?.FullName;
    }

    /// <summary>要求一条路径是可枚举的目录。</summary>
    /// <param name="path">路径。</param>
    /// <exception cref="IOException">不是目录（两端 errno 名字不同：ENOTDIR / ERROR_DIRECTORY）。</exception>
    private static void RequireEnumerableDirectory(string path)
    {
        // 必须真的开一次枚举：Directory.Exists 对一个"文件"只回答 false，
        // 与"不存在"分不开，而这里要的正是那个区分。
        using var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
        _ = entries.MoveNext();
    }
}
