namespace Dsh.Tools;

/// <summary>
/// 私有 runner 的父侧启动事实（上游 <c>subprocess-local/src/runner-launch.ts</c> 的纯逻辑半边）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本片只落<strong>纯逻辑</strong>，不落入口解析与真 fs access。</b> 上游
/// <c>spawnRunnerInvocation</c> 要 <c>process.execPath</c> ＋ <c>import.meta.resolve('tsx/esm')</c>——
/// 那是 Node 运行时与模块解析器，本仓没有等价物（如实留后，见 <c>C374</c>）。这里落的是它
/// <strong>周围</strong>那些与运行时无关的部分：环境怎么造、选择器怎么消费、目标 argv 怎么切、
/// stdio 数组怎么排、一条调用可不可用。
/// </para>
/// <para>
/// <b>⚠️ stdio 数组的形状是契约。</b> 上游注释写明：Windows 上 runner 独占 fd 3 做 Node IPC、
/// fd 4–6 承载目标的三条流、可选的控制通道走 fd 7。<c>ipc</c> 为真时前三个槽位全是
/// <c>ignore</c>（runner 自己不读目标流，它只转发），第 4 个是 <c>ipc</c>，第 5 个是 stdin 载体，
/// 第 6／7 个按目标的 stdout／stderr 决定 <c>1</c>／<c>2</c>（继承）还是 <c>pipe</c>。
/// 少一格或错一格，目标就少一条流——而那不会有任何报错。
/// </para>
/// </remarks>
public static class RunnerLaunch
{
    /// <summary>私有选择器的环境变量名（上游 <c>SUBPROCESS_RUNNER_ENV</c>）。</summary>
    public const string RunnerSelectionVariable = "DSH_SUBPROCESS_RUNNER";

    /// <summary>runner 的 stdio 隔离前缀长度：fd 0–2 全 ignore ＋ fd 3 是 ipc。</summary>
    public const int IpcPrefixLength = 4;

    /// <summary>控制通道的描述符号（上游 <c>SUBPROCESS_CONTROL_FD = 7</c>）。</summary>
    public const int ControlFileDescriptor = 7;

    /// <summary>必须从 runner 环境里剔除的变量名前缀（上游 <c>RUNNER_CONTROL_ENV_PREFIXES</c>）。</summary>
    public static readonly string[] ControlEnvironmentPrefixes = ["NODE_", "TSX_"];

    /// <summary>私有启动标记的 argv 分隔符。</summary>
    public const string TargetDelimiter = "--";

    /// <summary>
    /// 读并删私有选择器（上游 <c>consumeRunnerSelection</c>）。
    /// </summary>
    /// <param name="environment">可变环境；选择器会被<strong>删掉</strong>。</param>
    /// <returns>读到的选择器；没有就是 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="environment"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>⚠️ 「读」与「删」是一件事，不能分两步。</b> 选择器一旦被消费就必须消失：
    /// 目标进程继承这份环境，留着它会让目标自己以为是 runner。
    /// </remarks>
    public static string? ConsumeSelection(IDictionary<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        if (!environment.TryGetValue(RunnerSelectionVariable, out var selection))
        {
            return null;
        }

        environment.Remove(RunnerSelectionVariable);
        return selection;
    }

    /// <summary>
    /// 切出私有分隔符之后的目标 argv（上游 <c>parseRunnerTargetArgv</c>）。
    /// </summary>
    /// <param name="argv">runner 收到的 argv。</param>
    /// <returns>分隔符之后的那一段。</returns>
    /// <exception cref="ArgumentException">第一段不是 <c>--</c>，或分隔符之后为空。</exception>
    /// <remarks>
    /// <b>⚠️ 要求「第一段恰好是 <c>--</c>」而不是「找到第一个 <c>--</c>」。</b> 后者会让一个以
    /// <c>--</c> 开头的目标程序被当成分隔符吃掉。分隔符的位置是协议的一部分。
    /// </remarks>
    public static IReadOnlyList<string> ParseTargetArgv(IReadOnlyList<string> argv)
    {
        ArgumentNullException.ThrowIfNull(argv);

        if (argv.Count < 2 || argv[0] != TargetDelimiter)
        {
            throw new ArgumentException(
                "subprocess runner requires target argv after a private -- delimiter",
                nameof(argv));
        }

        var target = new List<string>(argv.Count - 1);
        for (var index = 1; index < argv.Count; index++)
        {
            target.Add(argv[index]);
        }

        return target;
    }

    /// <summary>
    /// 造 runner 的启动环境（上游 <c>runnerEnvironment</c>）。
    /// </summary>
    /// <param name="baseEnvironment">脱敏后的基础环境（调用方拥有它，本方法不修改）。</param>
    /// <param name="selection">私有选择器（写进 <see cref="RunnerSelectionVariable"/>）。</param>
    /// <param name="entry">runner 入口路径；以 <c>.ts</c> 结尾时补 <c>TSX_TSCONFIG_PATH</c>。</param>
    /// <param name="sourceTsconfigPath">源码形态要用的 tsconfig 路径。</param>
    /// <returns>新的一份环境。</returns>
    /// <exception cref="ArgumentNullException">任一引用参数为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 必须剔除 <c>NODE_*</c> 与 <c>TSX_*</c>。</b> 环境里的 <c>NODE_OPTIONS</c> 会被 runner
    /// <strong>再执行一遍</strong>（它也是 Node 进程）——一个用户塞进去的 <c>--require</c> 钩子会
    /// 在 runner 里跑起来，而 runner 正要还原目标状态。这是一条权限边界，不是洁癖。
    /// </para>
    /// <para>
    /// <b>⚠️ 剔除按<strong>大写</strong>前缀判。</b> Windows 的环境名不区分大小写，一个
    /// <c>node_options</c> 若按区分大小写匹配就会活下来，然后照样被 Node 认出来。
    /// </para>
    /// </remarks>
    public static Dictionary<string, string?> BuildEnvironment(
        IReadOnlyDictionary<string, string?> baseEnvironment,
        string selection,
        string? entry,
        string sourceTsconfigPath)
    {
        ArgumentNullException.ThrowIfNull(baseEnvironment);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(sourceTsconfigPath);

        var environment = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in baseEnvironment)
        {
            var normalized = key.ToUpperInvariant();
            var controlled = false;
            foreach (var prefix in ControlEnvironmentPrefixes)
            {
                if (normalized.StartsWith(prefix, StringComparison.Ordinal))
                {
                    controlled = true;
                    break;
                }
            }

            if (!controlled)
            {
                environment[key] = value;
            }
        }

        environment[RunnerSelectionVariable] = selection;
        environment["SYSTEMD_LOG_TARGET"] = "null";

        // 源码形态（入口是 .ts）才需要 tsx 的 tsconfig 路径；构建产物形态不需要。
        if (entry is not null && entry.EndsWith(".ts", StringComparison.Ordinal))
        {
            environment["TSX_TSCONFIG_PATH"] = sourceTsconfigPath;
        }

        return environment;
    }

    /// <summary>
    /// 排 runner 的 stdio 数组（上游 <c>runnerStdio</c>）。
    /// </summary>
    /// <param name="spec">普通子进程请求。</param>
    /// <param name="ipc">是否隔离 runner 并加 Node IPC 描述符。</param>
    /// <param name="stdinCarrier">runner fd 4 的载体：<c>pipe</c> 或一个现成的描述符号。</param>
    /// <returns>stdio 槽位数组（元素是 <c>string</c> 或 <see cref="int"/>）。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="spec"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>⚠️ 两个分支的形状完全不同。</b> 非 ipc 直接承载（最多带控制通道，用 <c>ignore</c> 补齐到
    /// fd 7 再放 <c>overlapped</c>）；ipc 则先把三个槽位全设 <c>ignore</c>、第 4 槽放 <c>ipc</c>，
    /// 再把目标的三条流搬到 fd 4–6。
    /// </remarks>
    public static IReadOnlyList<object> BuildStdio(
        RunnerStdioSpec spec,
        bool ipc,
        object stdinCarrier)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(stdinCarrier);

        var target = new List<object>
        {
            spec.Stdin == StdioMode.Ignore ? "ignore" : "pipe",
            spec.Stdout == StdioMode.Inherit ? "inherit" : "pipe",
            spec.Stderr == StdioMode.Inherit ? "inherit" : "pipe",
        };

        if (!ipc)
        {
            if (spec.Control)
            {
                while (target.Count < ControlFileDescriptor)
                {
                    target.Add("ignore");
                }

                target.Add("overlapped");
            }

            return target;
        }

        var runner = new List<object>
        {
            "ignore",
            "ignore",
            "ignore",
            "ipc",
            stdinCarrier,
            spec.Stdout == StdioMode.Inherit ? 1 : "pipe",
            spec.Stderr == StdioMode.Inherit ? 2 : "pipe",
        };

        if (spec.Control)
        {
            runner.Add("overlapped");
        }

        return runner;
    }

    /// <summary>
    /// 判一条 runner 调用可不可用（上游 <c>runnerInvocationAvailable</c> 的判定半边）。
    /// </summary>
    /// <param name="invocation">可执行文件 ＋ 参数。</param>
    /// <param name="seams">路径可访问性的注入缝。</param>
    /// <returns>每一条具体路径都可访问就是 <see langword="true"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="invocation"/> 或 <paramref name="seams"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <para>
    /// <b>⚠️ 只看「绝对路径」的那两端，不执行任何探针模式。</b> 上游 <c>accessSync(X_OK)</c> 判可执行、
    /// <c>accessSync(R_OK)</c> 判可读；只对绝对路径做（相对名交给 PATH 解析）。
    /// </para>
    /// <para>
    /// <b>⚠️ 入口与可执行文件是同一个时不重复查。</b> 打包形态下 <c>[execPath]</c> 只有一段，
    /// 那时 <c>at(-1)</c> 就是 <c>[0]</c>。
    /// </para>
    /// </remarks>
    public static bool InvocationAvailable(RunnerInvocation invocation, IRunnerPathProbe seams)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        ArgumentNullException.ThrowIfNull(seams);

        try
        {
            if (IsAbsolute(invocation.Program) && !seams.IsExecutable(invocation.Program))
            {
                return false;
            }

            var entry = invocation.Arguments.Count > 0
                ? invocation.Arguments[^1]
                : invocation.Program;

            if (!string.Equals(entry, invocation.Program, StringComparison.Ordinal)
                && IsAbsolute(entry)
                && !seams.IsReadable(entry))
            {
                return false;
            }

            return true;
        }
        catch (Exception)
        {
            // 上游那个 `catch { return false }`：判可用性不该把异常冒给调用方。
            return false;
        }
    }

    /// <summary>这条路径是不是绝对路径（POSIX 的 <c>/</c> 开头，或 Windows 的盘符）。</summary>
    /// <param name="path">路径。</param>
    /// <returns>是绝对路径就是 <see langword="true"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>⚠️ 两套规则都要认。</b> 上游只跑在一个平台上，<c>isAbsolute</c> 天然对；本仓同一份代码要
    /// 在 Windows 上判 POSIX 形态的 fixture，所以两条都收——一条路径不可能是另一种形态的绝对路径，
    /// 多认一条不会把相对路径误判成绝对。
    /// </remarks>
    public static bool IsAbsolute(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (path.Length == 0)
        {
            return false;
        }

        if (path[0] == '/')
        {
            return true;
        }

        return path.Length >= 3
            && char.IsLetter(path[0])
            && path[1] == ':'
            && (path[2] == '\\' || path[2] == '/');
    }
}

/// <summary>stdio 的三种模式（上游 <c>SubprocessOutputMode</c> 里被 runner 看的那三种）。</summary>
public enum StdioMode
{
    /// <summary>父侧承载一条管道。</summary>
    Pipe,

    /// <summary>忽略。</summary>
    Ignore,

    /// <summary>继承父进程的流。</summary>
    Inherit,
}

/// <summary>一条 stdio 里 runner 真正会看的三格（上游 <c>spec.stdio</c>）。</summary>
/// <param name="Stdin">标准输入模式。</param>
/// <param name="Stdout">标准输出模式。</param>
/// <param name="Stderr">标准错误模式。</param>
/// <param name="Control">是否请求了控制通道。</param>
public sealed record RunnerStdioSpec(
    StdioMode Stdin,
    StdioMode Stdout,
    StdioMode Stderr,
    bool Control = false);

/// <summary>路径可访问性的判定（上游 <c>accessSync(X_OK)</c>／<c>accessSync(R_OK)</c>）。</summary>
public interface IRunnerPathProbe
{
    /// <summary>这条路径可执行吗。</summary>
    /// <param name="path">绝对路径。</param>
    /// <returns>可执行就是 <see langword="true"/>；不可访问时抛。</returns>
    bool IsExecutable(string path);

    /// <summary>这条路径可读吗。</summary>
    /// <param name="path">绝对路径。</param>
    /// <returns>可读就是 <see langword="true"/>；不可访问时抛。</returns>
    bool IsReadable(string path);
}
