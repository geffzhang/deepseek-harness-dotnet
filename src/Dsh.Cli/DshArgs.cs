namespace Dsh.Cli;

using Dsh.Boot.Cmdline;

/// <summary>
/// 上游 <c>apps/cli/src/args.ts</c> 的 <c>parseDshArgs</c>：把一条命令行解析成
/// <see cref="DshInvocation"/>，帮助／版本／用法错误在解析**内部**就变成一次退出请求。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 它必须自己解析，不能借 commander 的语义。</b> 上游是用
/// <c>new Command()</c> 把旗标家族<b>配置</b>出来，再让 commander 解析 ——
/// 真正的判定全在 commander 里（<c>passThroughOptions</c> / <c>enablePositionalOptions</c> /
/// <c>allowUnknownOption</c> / <c>helpOption(false)</c> 这四个开关的组合）。
/// 本仓禁用 commander（`C172` 已把启动器的命令行接缝定成
/// <see cref="IAppProgram"/>），所以这里**把那份语义写出来**，而不是假装装一个 commander。
/// </para>
/// <para>
/// <b>⚠️ 核心规则只有一条，但它有四个例外，四个都要写对。</b>
/// 规则：**launcher 的旗标在前，遇到第一个它不认识的 token，剩下全部归应用。**
/// 例外：
/// </para>
/// <list type="number">
/// <item><description>
/// <b>首个裸 token 是简写。</b> <c>dsh web</c> 等价 <c>dsh --profile web</c>；但
/// <c>dsh tui --resume abc</c> 里 <c>--resume</c> 仍然触发边界（简写只吃第一个 token）。
/// </description></item>
/// <item><description>
/// <b><c>--</c> 是显式边界</b>，且它自己**不进** <c>Args</c>（<c>-- --help</c> 让
/// <c>--help</c> 成为应用参数，而不是打印 launcher 的帮助）。
/// </description></item>
/// <item><description>
/// <b><c>-h</c>/<c>--help</c> 不是 launcher 的选项</b>（上游 <c>.helpOption(false)</c>）。
/// 它只有在**整条命令行没有 profile 可交给应用**时才打印 launcher 帮助；
/// 一旦有 profile，它就作为普通未知 token 进 <c>Args</c> ——
/// <c>dsh --profile web -h</c> 打的是 **web 应用**的帮助。
/// </description></item>
/// <item><description>
/// <b><c>-V</c>/<c>--version</c> 反而是 launcher 的选项</b>，但只在 launcher 段内有效：
/// <c>dsh custom task -V</c> 的 <c>-V</c> 已经越过了边界（<c>task</c> 触发的），归应用。
/// </description></item>
/// </list>
/// <para>
/// <b>⚠️ 未落的一档：<c>plugin</c> 子命令。</b> 上游在首个 token 是 <c>plugin</c> 时进
/// pnpm 转发模式（见 <c>N032</c>）。本仓没有 pnpm 载体，且那一档的边界语义依赖
/// commander 的 <c>helpOption</c> 与 <c>passThroughOptions</c> 交互（转发的参数里出现
/// <c>--help</c> 仍要打印转发器自己的帮助）—— 在没有上游逐条实证之前不硬写。
/// 这里**显式 fail-loud**，不假装能转发。
/// </para>
/// </remarks>
public static class DshArgs
{
    /// <summary>程序名（错误文案与帮助里用）。</summary>
    public const string ProgramName = "dsh";

    /// <summary>成功退出码（帮助、版本）。</summary>
    public const int ExitSuccess = 0;

    /// <summary>用法错误退出码。</summary>
    public const int ExitUsage = 1;

    private const string ProfileFlag = "--profile";
    private const string FromDefaultProfileFlag = "--from-default-profile";
    private const string PatchFlag = "--patch";
    private const string DumpConfigFlag = "--dump-config";
    private const string DumpDefaultConfigFlag = "--dump-default-config";
    private const string DumpConfigSchemaFlag = "--dump-config-schema";
    private const string PluginCommand = "plugin";

    /// <summary>
    /// 解析一条命令行。
    /// </summary>
    /// <param name="argv">Node 二进制与脚本名之后的参数（上游 <c>process.argv.slice(2)</c>）。</param>
    /// <param name="version"><c>-V</c>/<c>--version</c> 打印的版本串。</param>
    /// <param name="manageDesktopProfile">
    /// 允许 Desktop 的安装载体管理它保留的 profile 插件（上游同名参数）。
    /// <b>⚠️ 当前只影响 <c>plugin</c> 档，而那一档是 fail-loud 的</b>（见 <c>N032</c>）——
    /// 保留它是为了让签名与上游一致，将来接上转发时不用再改调用点。
    /// </param>
    /// <returns>解析出的结论。</returns>
    /// <exception cref="AppExitRequestedException">
    /// 帮助、版本、或任何用法错误 —— 文本已经写完，调用方只需按 <see cref="AppExitRequestedException.Code"/> 退出。
    /// </exception>
    /// <exception cref="NotSupportedException">首个 token 是 <c>plugin</c>（本仓未落该档）。</exception>
    public static DshInvocation Parse(
        IReadOnlyList<string> argv,
        string version,
        bool manageDesktopProfile = false)
    {
        ArgumentNullException.ThrowIfNull(argv);
        ArgumentNullException.ThrowIfNull(version);
        _ = manageDesktopProfile;

        var first = argv.Count > 0 ? argv[0] : null;

        if (first == PluginCommand)
        {
            return ParsePlugin(argv, manageDesktopProfile);
        }

        // 简写展开 **在** 扫描之前做，且只吃第一个 token。
        // 上游写的是 `first !== undefined && !first.startsWith('-') && first !== 'plugin'`。
        IReadOnlyList<string> expanded =
            first is not null && !first.StartsWith('-')
                ? [ProfileFlag, .. argv]
                : argv;

        var scan = Scan(expanded, version);

        // ⚠️ 顺序是判据：先判"有没有 profile"，再看 help。
        //    上游 `.action` 里也是这个顺序（无 profile → 看 args 里有没有 -h → 否则报错）。
        if (scan.Profile is null)
        {
            if (scan.Args.Any(static argument => argument is "-h" or "--help"))
            {
                WriteLauncherHelp();
                throw new AppExitRequestedException(ExitSuccess);
            }

            throw UsageError("error: --profile <name> is required");
        }

        // 上游 `if (profile === '') program.error('error: --profile needs a name')`。
        if (scan.Profile.Length == 0)
        {
            throw UsageError("error: --profile needs a name");
        }

        // ⚠️ Desktop 的 profile 在**启动与三条 dump 路径上恒被拒**；只有 plugin 转发
        //    在 `manageDesktopProfile` 为真时才放行 —— 而那一档本仓是 fail-loud 的。
        //    所以这里不接 `manageDesktopProfile`，这是当前形状下的正确后果，不是漏传。
        RejectDesktopProfile(scan.Profile);

        return Resolve(scan);
    }

    /// <summary>launcher 段的扫描结果（上游 <c>BootOptions</c> ＋ 剩余参数）。</summary>
    private sealed class ScanResult
    {
        public string? Profile { get; set; }

        public string? FromDefaultProfile { get; set; }

        public List<string> Patches { get; } = [];

        public bool DumpConfig { get; set; }

        public bool DumpDefaultConfig { get; set; }

        public bool DumpConfigSchema { get; set; }

        public List<string> Args { get; } = [];
    }

    /// <summary>
    /// 从头扫 launcher 段，遇到第一个不认识的 token 就把剩下全收进 <c>Args</c>。
    /// </summary>
    private static ScanResult Scan(IReadOnlyList<string> expanded, string version)
    {
        var result = new ScanResult();
        var index = 0;

        while (index < expanded.Count)
        {
            var token = expanded[index];

            // `--` 自己不进 Args（见类型文档的例外 ②）。
            if (token == "--")
            {
                AppendRest(result.Args, expanded, index + 1);
                return result;
            }

            if (!TryConsume(expanded, ref index, result, token, version))
            {
                // ⚠️ 边界：从**这个 token 本身**开始全归应用。
                //    判据里 `--resume b --patch late.yml` 的 `--patch late.yml` 正是这样进来的。
                AppendRest(result.Args, expanded, index);
                return result;
            }
        }

        return result;
    }

    /// <summary>消费一个 launcher 认识的 token；不认识返回 <see langword="false"/>。</summary>
    /// <param name="expanded">展开后的 argv。</param>
    /// <param name="index">当前下标；消费取值时会被推进到值的位置，返回后由调用方再 +1。</param>
    /// <param name="result">累积结果。</param>
    /// <param name="token">当前 token。</param>
    /// <param name="version">版本串。</param>
    /// <returns>认识并消费了返回 <see langword="true"/>。</returns>
    private static bool TryConsume(
        IReadOnlyList<string> expanded,
        ref int index,
        ScanResult result,
        string token,
        string version)
    {
        // 三个取值旗标支持 `--flag=value` 与 `--flag value` 两种形态（上游 commander 都收）。
        if (TrySplit(token, ProfileFlag, out var inlineProfile))
        {
            result.Profile = AssignProfile(
                result.Profile, inlineProfile ?? RequireValue(expanded, ref index, ProfileFlag));
            index++;
            return true;
        }

        if (TrySplit(token, FromDefaultProfileFlag, out var inlineFromDefault))
        {
            result.FromDefaultProfile =
                inlineFromDefault ?? RequireValue(expanded, ref index, FromDefaultProfileFlag);
            index++;
            return true;
        }

        if (TrySplit(token, PatchFlag, out var inlinePatch))
        {
            // ⚠️ 可重复、**不是**变长参数：变长会把应用的参数一起吞掉（上游注释明说）。
            result.Patches.Add(inlinePatch ?? RequireValue(expanded, ref index, PatchFlag));
            index++;
            return true;
        }

        switch (token)
        {
            case DumpConfigFlag:
                result.DumpConfig = true;
                index++;
                return true;

            case DumpDefaultConfigFlag:
                result.DumpDefaultConfig = true;
                index++;
                return true;

            case DumpConfigSchemaFlag:
                result.DumpConfigSchema = true;
                index++;
                return true;

            case "-V":
            case "--version":
                // ⚠️ 版本**不**看有没有 profile：`dsh custom -V` 与 `dsh -V` 都是打印后退出。
                CmdlineInternals.Out.WriteLine(version);
                throw new AppExitRequestedException(ExitSuccess);

            default:
                // `-h`/`--help` **也**走这一支：它们不是 launcher 的选项（例外 ③）。
                return false;
        }
    }

    /// <summary>把旗标拆成「名字 + 内联值」；不带 <c>=</c> 或名字不匹配时 <paramref name="inline"/> 为 null。</summary>
    private static bool TrySplit(string token, string flag, out string? inline)
    {
        inline = null;
        if (!token.StartsWith(flag, StringComparison.Ordinal))
        {
            return false;
        }

        // 必须是 `--flag` 本身或 `--flag=...`；`--profiles` 不算。
        if (token.Length == flag.Length)
        {
            return true;
        }

        if (token[flag.Length] != '=')
        {
            return false;
        }

        inline = token[(flag.Length + 1)..];
        return true;
    }

    /// <summary>解析 <c>plugin</c> 档（上游 commander 的 <c>passThroughOptions()</c>）。</summary>
    /// <remarks>
    /// <b>只有转发器自己的选项之前的部分由本仓读。</b>
    /// 第一个未登记的旗标或第一个位置参数一出现，后面整段（包括 <c>--help</c> 与第二个
    /// <c>--profile</c>）都逐字交给 pnpm——这是上游 <c>args.spec.ts</c> 逐条钉住的边界，
    /// 用"看到 --profile 就算"会静默吃掉 pnpm 自己的参数。
    /// </remarks>
    private static DshInvocation ParsePlugin(IReadOnlyList<string> argv, bool manageDesktopProfile)
    {
        string? profile = null;
        var forwarded = new List<string>();
        // commander 的 passThroughOptions 有个反直觉边界：由**未登记选项**（如 --filter）
        // 触发的 passthrough 之后，--help 仍会被转发器自己吃掉；由位置参数触发的
        // passthrough 之后，--help 属于 pnpm。两条都在上游 args.spec.ts 里钉住。
        var passthroughStartedByUnknownOption = false;

        for (var index = 1; index < argv.Count; index++)
        {
            var token = argv[index];
            if ((forwarded.Count == 0 || passthroughStartedByUnknownOption)
                && (token is "-h" or "--help"))
            {
                WritePluginHelp();
                throw new AppExitRequestedException(ExitSuccess);
            }

            if (forwarded.Count == 0 && token == ProfileFlag)
            {
                var value = RequireValue(argv, ref index, ProfileFlag);
                if (value.Length == 0)
                {
                    throw UsageError("error: --profile needs a name");
                }

                profile = AssignProfile(profile, value);
                continue;
            }

            if (forwarded.Count == 0 && token.StartsWith('-', StringComparison.Ordinal))
            {
                passthroughStartedByUnknownOption = true;
            }

            forwarded.Add(token);
        }

        if (profile is null)
        {
            throw UsageError("error: --profile needs a name");
        }

        if (!manageDesktopProfile)
        {
            RejectDesktopProfile(profile);
        }

        if (forwarded.Count == 0)
        {
            throw UsageError("error: plugin needs pnpm arguments to forward (e.g. add <package>)");
        }

        return new DshInvocation.PluginInvocation(
            profile.Equals("desktop", StringComparison.OrdinalIgnoreCase) ? "desktop" : profile,
            forwarded);
    }

    /// <summary>取下一个 token 作为旗标值；缺值时是用法错误。</summary>
    private static string RequireValue(IReadOnlyList<string> expanded, ref int index, string flag)
    {
        var next = index + 1;
        if (next >= expanded.Count)
        {
            throw UsageError($"error: option '{flag} <value>' argument missing");
        }

        index = next;
        return expanded[next];
    }

    /// <summary>重复选择 profile 是用法错误（上游 <c>selectProfile</c>）。</summary>
    private static string AssignProfile(string? previous, string value)
    {
        if (previous is not null)
        {
            throw UsageError("error: select a profile only once");
        }

        return value;
    }

    /// <summary>
    /// Desktop 的 profile 归 Electron 应用独占（上游 <c>rejectElectronProfile</c>）。
    /// </summary>
    /// <remarks>
    /// <b>比较是小写折叠后的。</b> 上游 <c>profile.toLowerCase() === 'desktop'</c>，
    /// 于是 <c>Desktop</c>／<c>DESKTOP</c> 同样被拒 —— 判据里三个大小写档各有一条。
    /// </remarks>
    private static void RejectDesktopProfile(string profile)
    {
        if (profile.ToLowerInvariant() == "desktop")
        {
            throw UsageError("error: profile \"desktop\" is managed exclusively by the Electron application");
        }
    }

    /// <summary>把扫描结果解成四档之一（上游 <c>resolveBoot</c>）。</summary>
    private static DshInvocation Resolve(ScanResult scan)
    {
        // ⚠️ 两条空值检查在**互斥判定之前**，与上游同序：
        //    `if (patches.includes('')) program.error(...)` /
        //    `if (options.fromDefaultProfile === '') program.error(...)`。
        //    放在后面会让 `--dump-default-config --patch=` 报「dump 不收 patch」
        //    而真因是「patch 缺路径」—— 两个不同诊断被合成一个。
        if (scan.Patches.Contains(string.Empty, StringComparer.Ordinal))
        {
            throw UsageError("error: --patch needs a path");
        }

        if (scan.FromDefaultProfile is { Length: 0 })
        {
            throw UsageError("error: --from-default-profile needs a name");
        }

        var dumps = (scan.DumpConfig ? 1 : 0)
            + (scan.DumpDefaultConfig ? 1 : 0)
            + (scan.DumpConfigSchema ? 1 : 0);

        if (dumps == 0)
        {
            return new DshInvocation.ProfileInvocation(
                scan.Profile!,
                scan.FromDefaultProfile,
                scan.Patches,
                scan.Args);
        }

        if (dumps > 1)
        {
            throw UsageError(
                "error: --dump-config, --dump-default-config, and --dump-config-schema are mutually exclusive");
        }

        // ⚠️ dump 不跑应用自己的命令行 provider ⇒ 它打不出那些旗标会决定什么。
        //    打一棵与同一条命令真启动**不一样**的树会误导，所以宁可直接拒绝。
        if (scan.Args.Count > 0)
        {
            throw UsageError(
                "error: config dumps take no app arguments, got "
                + string.Join(" ", scan.Args.Select(static argument => "\"" + argument + "\"")));
        }

        if (scan.DumpConfigSchema)
        {
            return new DshInvocation.DumpConfigSchemaInvocation(
                scan.Profile!,
                scan.FromDefaultProfile,
                scan.Patches);
        }

        if (scan.DumpDefaultConfig && scan.Patches.Count > 0)
        {
            throw UsageError(
                "error: --dump-default-config prints the bundle layers and takes no --patch");
        }

        return new DshInvocation.DumpConfigInvocation(
            scan.Profile!,
            scan.FromDefaultProfile,
            scan.DumpDefaultConfig,
            scan.Patches);
    }

    private static void AppendRest(List<string> target, IReadOnlyList<string> source, int start)
    {
        for (var index = start; index < source.Count; index++)
        {
            target.Add(source[index]);
        }
    }

    private static AppExitRequestedException UsageError(string message)
    {
        CmdlineInternals.Error.WriteLine(message);
        return new AppExitRequestedException(ExitUsage);
    }

    /// <summary>
    /// 打印 launcher 自己的帮助（上游 usage ＋ description ＋ examples）。
    /// </summary>
    /// <remarks>
    /// <b>只在"没有 profile 可以交给应用"时打印。</b> 每个被启动的应用会打自己的帮助，
    /// 所以 <c>dsh --profile web -h</c> 绝不该落到这里 —— 它走的是 <c>Args</c> 那条路。
    /// </remarks>
    /// <summary>转发器自己的帮助（上游 <c>helpOption('-h, --help')</c>）。</summary>
    private static void WritePluginHelp()
    {
        var output = CmdlineInternals.Out;
        output.WriteLine("Usage: dsh plugin [options] [args...]");
        output.WriteLine("       manage a profile's plugins by forwarding the remaining arguments to pnpm");
        output.WriteLine();
        output.WriteLine("Options:");
        output.WriteLine("  --profile <name>  the profile whose plugins to manage");
        output.WriteLine("  -h, --help        show this help");
    }

    private static void WriteLauncherHelp()
    {
        var output = CmdlineInternals.Out;
        output.WriteLine("Usage: dsh [--profile] <name> [options] [app-args...]");
        output.WriteLine("       dsh plugin --profile <name> <pnpm-args...>");
        output.WriteLine();
        output.WriteLine(
            "dsh: boot a DeepSeek Harness profile — an ordered stack of plugin-bundle patch "
            + "layers under your own overrides.");
        output.WriteLine();
        output.WriteLine("Options:");
        output.WriteLine("  --profile <name>                 the profile under $DSH_HOME/profiles to boot");
        output.WriteLine("  --from-default-profile <name>    replace a custom profile with a fresh copy of a shipped profile template");
        output.WriteLine("  --patch <path>                   extra patch-list overlay applied after the profile layer (repeatable)");
        output.WriteLine("  --dump-config                    print the composed profile tree and exit");
        output.WriteLine("  --dump-config-schema             print JSON Schema for profile entries and patches without mounting");
        output.WriteLine("  --dump-default-config            print the profile tree without its user layer or --patch overlays and exit");
        output.WriteLine("  -V, --version                    output the version number");
        output.WriteLine();
        output.WriteLine("Examples:");
        output.WriteLine("  dsh web                                   boot the web profile (same as: dsh --profile web)");
        output.WriteLine("  dsh rescue --from-default-profile web     recreate rescue from the shipped web template, then boot it");
        output.WriteLine("  dsh headless \"run the tests\"              answer one task, print the result, and exit");
        output.WriteLine("  dsh tui --patch ./extra.yml               boot a custom profile with one extra overlay");
        output.WriteLine("  dsh tui --resume <session>                arguments after the launcher flags reach the app");
        output.WriteLine("  dsh web --help                            the web app's own flags and help");
    }
}
