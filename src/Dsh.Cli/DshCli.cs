namespace Dsh.Cli;

using Dsh.Acp;
using Dsh.Boot.Cmdline;
using Dsh.LaunchEnvironment;
using Dsh.Loader;
using Dsh.Boot.AppBoot;
using Dsh.HomePaths;
using Dsh.AtomicWrite;

/// <summary>进程入口解析出来、供 <see cref="DshCli.RunAsync"/> 用的那几样事实。</summary>
/// <param name="Version">正在跑的 DSH 版本（上游 <c>getDshRuntimeVersion()</c>）。</param>
/// <param name="Environment">
/// 这次启动冻结的环境快照；<see cref="InstallAnchorSource.Resolve"/> 只从它的 **Process** 层取值。
/// </param>
/// <param name="Home">harness home；为空时由下游现取。</param>
/// <param name="BinName">诊断前缀；为空时由下游用 <see cref="RunDumpConfig.BinName"/>。</param>
public sealed record DshCliOptions(
    string Version,
    LaunchEnvironmentSnapshot Environment,
    string? Home = null,
    string? BinName = null);

/// <summary><c>dump-config</c> 一档转发出去的**全部**内容（判据逐字段钉）。</summary>
/// <remarks>
/// <b>⚠️ 它是"转发的请求"，不是"执行的结果"。</b> 让判据注射一个接收者、
/// 逐字段检查这个对象，就能证明 argv 的每一段都到了该去的地方，
/// 而不必真的把一棵 profile 树渲染出来（那是 <c>RunDumpConfigTests</c> 的事）。
/// </remarks>
public sealed record DumpConfigCall(
    string Profile,
    string? FromDefaultProfile,
    bool DefaultOnly,
    IReadOnlyList<string> Patches,
    string InstallAnchor,
    string RuntimeVersion,
    string? Home,
    string BinName);

/// <summary>一次 <c>--dump-config-schema</c> 转发出去的全部内容。</summary>
public sealed record DumpConfigSchemaCall(
    string Profile,
    IReadOnlyList<string> Patches,
    string InstallAnchor,
    string RuntimeVersion,
    string? Home,
    string BinName);

/// <summary>一次被 <c>acp-app</c> 接受的调用交给 ACP 宿主的事实。</summary>
/// <param name="Profile">profile 名；当前恒为 <c>acp</c>，判据用它钉路由没串到别的档。</param>
/// <param name="Args">内层参数；零选项接受档当前为空。</param>
public sealed record AcpCliInvocation(string Profile, IReadOnlyList<string> Args);

/// <summary>一次进程调用的可换接缝；省略时接真实现。</summary>
/// <remarks>
/// <b>⚠️ 默认值必须是产品路径。</b> <see cref="DumpConfig"/> 为 <see langword="null"/> 时
/// 直接调 <see cref="RunDumpConfig.Run"/>；<see cref="Profile"/> 为 <see langword="null"/> 时
/// 直接调 <see cref="ProfileBoot.RunProfileAsync"/>。写成"默认什么都不做"会让产品在测试之外
/// 静默空转——而那样判据还是绿的（正是 <c>RunProfileSeams</c> 的文档警告过的那一族）。
/// </remarks>
public sealed record DshCliSeams
{
    /// <summary>截获 <c>dump-config</c> 的转发内容；为空时接真 <see cref="RunDumpConfig.Run"/>。</summary>
    public Action<DumpConfigCall>? DumpConfig { get; init; }

    /// <summary>
    /// 完全替换 <c>profile</c> 档的执行；为空时接真 <see cref="ExecuteProfileAsync"/>。
    /// </summary>
    /// <remarks>
    /// 判据用它拿到**原始的** <see cref="RunProfileOptions"/> 逐字段断言 ——
    /// 那是这条路由唯一可靠的观察面（<see cref="RunProfileSeams.Boot"/> 只看得到 boot 的参数，
    /// 看不到路由塞进去的 profile／patches／args）。
    /// 返回值就是进程退出码：替身返回什么，<see cref="DshCli.RunAsync"/> 就交什么。
    /// </remarks>
    public Func<RunProfileOptions, RunProfileSeams, Task<int>>? Profile { get; init; }

    /// <summary>
    /// 完全替换 <c>acp</c> 接受档的 ACP 宿主执行；为空时接真 <see cref="AcpCliHost.RunAsync"/>。
    /// </summary>
    /// <remarks>
    /// 帮助与用法错误不会走到这里：它们在早分派里就返回了，不占 stdio。
    /// </remarks>
    public Func<AcpCliInvocation, Task<int>>? Acp { get; init; }

    /// <summary>截获 <c>--dump-config-schema</c> 的转发内容；为空时接真 schema 生成。</summary>
    public Func<DumpConfigSchemaCall, Task<int>>? DumpConfigSchema { get; init; }

    /// <summary>
    /// 完全替换 <c>plugin</c> 档的执行；为空时接真 pnpm 转发。
    /// </summary>
    /// <remarks>第二个参数是 profile 目录（调用方已按 <c>home</c> 解析好）。</remarks>
    public Func<DshInvocation.PluginInvocation, string, Task<int>>? Plugin { get; init; }

    /// <summary>
    /// 启动失败诊断的终端去处；为空时接真 stderr
    /// （上游 <c>reportStartupFailure</c> 的 <c>write</c> 参数，判据用它捕获而不碰真 stderr）。
    /// </summary>
    public Func<string, Task>? DiagnosticsWrite { get; init; }

    /// <summary>
    /// 覆盖 profile 档交给 <see cref="ProfileBoot.RunProfileAsync"/> 的那包接缝；
    /// 为空时用产品默认（真进程、真磁盘、真信号）。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 判据注入时**必须**给 <see cref="RunProfileSeams.Complete"/> 一个能被观察的出口</b>：
    /// 生产路径等的就是它（见 <see cref="ExecuteProfileAsync"/>）——
    /// 替身不触发它，判据会永远等下去。
    /// </remarks>
    public RunProfileSeams? ProfileSeams { get; init; }
}

/// <summary>
/// 上游 <c>apps/cli/src/bin.ts</c> 的 <c>runCli</c>：把一条命令行分派到四档之一。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 本仓只真接 <c>dump-config</c> 一档，另两档显式 fail-loud。</b>
/// 这不是"漏了分发"——三档的判别式与路由全在 <see cref="DshArgs"/> 里，
/// 这里缺的只是**下游能力**：
/// </para>
/// <list type="bullet">
/// <item><description>
/// <c>profile</c>（<c>N033</c>）：<see cref="ProfileBoot.RunProfileAsync"/> 要一整套进程面
/// （信号源、fail-loud、强退、boot 委托、插件表）。那些接缝 themselves 已经写好并有判据，
/// 但"把它们从 argv 组装出来"属于真启动那一片，本刀不把两条链混在一起。
/// </description></item>
/// <item><description>
/// <c>dump-config-schema</c>（<c>N034</c>）：<see cref="ConfigSchemaGenerationSeams.OpenPlugins"/>
/// 没有默认实现（<c>C229</c>：本仓没有"包表 → 插件源"的解析器），按 §356 输入缺口不硬接。
/// </description></item>
/// </list>
/// <para>
/// <b>⚠️ §1049 时效标注：</b> <c>acp</c> 的接受档现在有自己的薄入口
/// <see cref="AcpCliHost.RunAsync"/>：装两个必需服务后走真 stdio。帮助/用法错误仍早分派退出，
/// 其它 profile 仍走原 <see cref="ProfileBoot.RunProfileAsync"/>。这不是 base bundle 全量启动。
/// </para>
/// <para>
/// <b>⚠️ <c>--install-anchor</c> 必须在 <see cref="DshArgs.Parse"/> 之前提取。</b>
/// 上游没有这个旗标——它从模块级 <c>INSTALL_ANCHOR</c> 常量取。本仓按 <c>C193</c> 选②
/// 把它变成宿主传入的配置，于是命令行里多了一个 <see cref="DshArgs"/> **不认识**的旗标。
/// 若直接把整条 argv 交给解析器，它会把 <c>--install-anchor</c> 当成"第一个不认识的 token"
/// ⇒ 后面所有 launcher 旗标都归应用。所以这里先摘掉它，再把剩下的交给解析器。
/// </para>
/// <para>
/// <b>⚠️ 帮助与用法错误的退出码在这一层兑现。</b> <see cref="DshArgs"/> 已经把文本写完并抛
/// <see cref="AppExitRequestedException"/>；这里只负责把它翻成进程退出码，
/// **不重新打印、也不包装**——那会让同一句错误出现两遍。
/// </para>
/// </remarks>
public static class DshCli
{
    /// <summary>把一条命令行分派到一档。</summary>
    /// <param name="argv">Node 二进制与脚本名之后的参数。</param>
    /// <param name="options">版本、环境与可选 home。</param>
    /// <param name="seams">可选接缝；省略时 <c>dump-config</c> 接真实现。</param>
    /// <returns>进程退出码：0 表示跑完，1 表示用法错误。</returns>
    public static async Task<int> RunAsync(
        IReadOnlyList<string> argv,
        DshCliOptions options,
        DshCliSeams? seams = null)
    {
        ArgumentNullException.ThrowIfNull(argv);
        ArgumentNullException.ThrowIfNull(options);

        // ⚠️ 摘旗标与解析必须**在同一个 try 里**：`--install-anchor` 的缺值／重复
        //    也是用法错误，走的是同一条退出码通道。把它放在 try 外会让
        //    `dsh --install-anchor`（缺值）抛异常到进程顶，而不是返回 1 ——
        //    症状是用户看到一段栈，而不是一句可执行的提示。
        IReadOnlyList<string> remaining;
        string? anchorValue;
        DshInvocation invocation;
        try
        {
            (anchorValue, remaining) = ExtractInstallAnchor(argv);
            invocation = DshArgs.Parse(remaining, options.Version);
        }
        catch (AppExitRequestedException exit)
        {
            return exit.Code;
        }

        switch (invocation)
        {
            case DshInvocation.PluginInvocation plugin:
            {
                // ⚠️ 三条 dsh 自有命令先认，绝不逐字转给 pnpm——否则用户以为授权成功，
                //    实际上只跑了一次毫无意义的 `pnpm allow-version`。
                var handled = await PluginVersionCommands.TryRunAsync(
                    plugin.Profile,
                    plugin.Args,
                    options.Version,
                    options.Home,
                    text => Console.Out.WriteAsync(text),
                    text => seams?.DiagnosticsWrite is { } write
                        ? write(text)
                        : Console.Error.WriteAsync(text)).ConfigureAwait(false);
                if (handled is int versionCode)
                {
                    return versionCode;
                }

                // ⚠️ profile 目录按 home 解析一次，替身与产品路径拿到的是同一格。
                var profileDir = ProfileLayout.ResolveProfileDir(plugin.Profile, options.Home);
                if (seams?.Plugin is { } handler)
                {
                    return await handler(plugin, profileDir).ConfigureAwait(false);
                }

                return await ExecutePluginAsync(plugin, profileDir, seams?.DiagnosticsWrite)
                    .ConfigureAwait(false);
            }

            case DshInvocation.DumpConfigInvocation dump:
            {
                var anchor = InstallAnchorSource.Resolve(anchorValue, options.Environment);
                var call = new DumpConfigCall(
                    dump.Profile,
                    dump.FromDefaultProfile,
                    dump.DefaultOnly,
                    dump.Patches,
                    anchor,
                    options.Version,
                    options.Home,
                    options.BinName ?? RunDumpConfig.BinName);

                if (seams?.DumpConfig is { } handler)
                {
                    handler(call);
                }
                else
                {
                    RunDumpConfig.Run(
                        call.Profile,
                        call.DefaultOnly,
                        call.Patches,
                        call.FromDefaultProfile,
                        call.InstallAnchor,
                        call.RuntimeVersion,
                        home: call.Home,
                        binName: call.BinName);
                }

                return 0;
            }

            case DshInvocation.ProfileInvocation profile:
            {
                // ⚠️ acp-app 的零选项命令先在这里分派：帮助与用法错误根本不该进入
                //    profile 树，更不该由它们占用 stdin/stdout（上游 `parseCmdline`
                //    的 action 不跑，AC bridge 那一行就还在等 acpAppStartup）。
                //    接受档接到专用 ACP 薄入口，不再假装整棵 base profile 树可用。
                if (string.Equals(profile.Profile, "acp", StringComparison.Ordinal))
                {
                    var decision = AcpAppStartup.Decide(profile.Args);
                    if (!decision.Accepted)
                    {
                        await AcpAppStartup.WriterOf(decision)
                            .WriteAsync(decision.Text).ConfigureAwait(false);
                        return decision.ExitCode;
                    }

                    var call = new AcpCliInvocation(profile.Profile, profile.Args);
                    if (seams?.Acp is { } acpHandler)
                    {
                        return await acpHandler(call).ConfigureAwait(false);
                    }

                    // §1072：生产 acp profile 打开 agent-loop 工厂（base bundle 的 agent-loop 一行），
                    // 让 session/new·resume 的 §1071 调用点真接到 agents.CreateAsync/ResumeAsync。
                    // §1076：同时装 base bundle 的 session-persistence-jsonl 一行
                    // （root = dshHomePath('sessions')），resume 才有已落盘会话可恢复。
                    return await AcpCliHost.RunAsync(
                        installAgentFactory: true,
                        sessionsRoot: Path.Join(HomePath.ResolveDshHome(options.Home), "sessions"))
                        .ConfigureAwait(false);
                }

                // ⚠️ 上游 `runProfile` 是「启动并返回 {ctx, shutdown}」——**它不等进程结束**。
                //    进程靠信号处理器与应用自己的退出请求维持；`bin.ts` 里 await 完成后
                //    Node 进程仍在跑。C# 的 `await Main` 返回即进程退出，所以这里必须
                //    **等 `Complete` 回调**（应用的退出请求或信号处理器触发）再交出退出码。
                var anchor = InstallAnchorSource.Resolve(anchorValue, options.Environment);
                var profileOptions = BuildProfileOptions(profile, anchor, options);
                var profileSeams = seams?.ProfileSeams;

                try
                {
                    if (seams?.Profile is { } handler)
                    {
                        return await handler(profileOptions, profileSeams ?? ProductProfileSeams())
                            .ConfigureAwait(false);
                    }

                    return await ExecuteProfileAsync(
                        profileOptions,
                        profileSeams ?? ProductProfileSeams()).ConfigureAwait(false);
                }
                catch (StartupError error)
                {
                    // ⚠️ 上游 `bin.ts` 的 catch 只认 StartupError：其它异常原样冒出去，
                    //    让调用方看到的是"程序真的坏了"，而不是一份像用例错误的诊断。
                    //    诊断本体在 <c>Dsh.Boot.AppBoot/StartupReporting.cs</c>（C231 已判过排版），
                    //    这里只是接线：home 现取（上游 resolveDshHome()）、退出码 1 由 Main 交出
                    //    （上游 process.exit(1)）。
                    await StartupReporting.ReportStartupFailureAsync(
                        error,
                        new StartupDiagnosticContext(
                            HomePath.ResolveDshHome(options.Home),
                            options.Version,
                            profile.Profile),
                        new Dsh.AtomicWrite.PhysicalFileSystem(),
                        seams?.DiagnosticsWrite).ConfigureAwait(false);
                    return 1;
                }
            }

            case DshInvocation.DumpConfigSchemaInvocation schema:
            {
                var anchor = InstallAnchorSource.Resolve(anchorValue, options.Environment);
                var call = new DumpConfigSchemaCall(
                    schema.Profile,
                    schema.Patches,
                    anchor,
                    options.Version,
                    options.Home,
                    options.BinName ?? RunDumpConfig.BinName);

                if (seams?.DumpConfigSchema is { } handler)
                {
                    return await handler(call).ConfigureAwait(false);
                }

                var text = await RunDumpConfigSchema.GenerateAsync(
                    call.Profile, call.Patches, call.InstallAnchor, call.RuntimeVersion,
                    call.Home, call.BinName, new PluginTable()).ConfigureAwait(false);
                await Console.Out.WriteAsync(text).ConfigureAwait(false);
                return 0;
            }

            default:
                throw new InvalidOperationException(
                    "unhandled invocation kind: " + invocation.GetType().Name);
        }
    }

    /// <summary>把 <c>profile</c> 档的结论拼成 <see cref="RunProfileOptions"/>。</summary>
    private static RunProfileOptions BuildProfileOptions(
        DshInvocation.ProfileInvocation profile,
        string anchor,
        DshCliOptions options) => new()
    {
        Environment = options.Environment,
        Profile = profile.Profile,
        InstallAnchor = anchor,
        RuntimeVersion = options.Version,
        PatchFiles = profile.Patches,
        Args = profile.Args,
        FromDefaultProfile = profile.FromDefaultProfile,
        Home = options.Home,
    };

    /// <summary>生产路径的 profile 接缝：<see cref="RunProfileSeams.Complete"/> 的完成码就是退出码。</summary>
    /// <remarks>
    /// <b>⚠️ 覆盖默认的 <c>Complete</c> 是刻意的。</b> 默认值写
    /// <see cref="Environment.ExitCode"/>，但这里退出码要经 <see cref="DshCli.RunAsync"/> 交给
    /// <c>Main</c> 由它返回 —— 若两者都做，「完成码」会被进程退出码覆盖两次，哪次赢都说不清。
    /// </remarks>
    private static RunProfileSeams ProductProfileSeams()
    {
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        return new RunProfileSeams
        {
            Plugins = new PluginTable(),

            // ⚠️ lambda 而不是方法组：TrySetResult 返回 bool，直接赋给 Action<int> 是 CS0407。
            Complete = code => done.TrySetResult(code),
        };
    }

    /// <summary>真启动一个 profile，并等应用自己的退出请求给出退出码。</summary>
    /// <param name="options">路由拼好的启动参数。</param>
    /// <param name="seams">调用方给的接缝（可含替身）。</param>
    /// <returns>应用退出请求给出的码。</returns>
    /// <remarks>
    /// <b>⚠️ 启动失败在这里直接冒出去。</b> 上游 <c>bin.ts</c> 对 <see cref="StartupError"/>
    /// 另走 <c>reportStartupFailure</c> —— 那个类型本仓还没有对应物（它是一族启动期诊断），
    /// 不硬造：其它异常原样抛，让调用方决定怎么报。
    /// </remarks>
    private static async Task<int> ExecuteProfileAsync(
        RunProfileOptions options,
        RunProfileSeams seams)
    {
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        seams = seams with { Complete = code => done.TrySetResult(code) };

        _ = await ProfileBoot.RunProfileAsync(options, seams).ConfigureAwait(false);

        return await done.Task.ConfigureAwait(false);
    }

    /// <summary>从 argv 中摘出 <c>--install-anchor</c>，返回它和剩下的参数。</summary>
    /// <remarks>
    /// <b>⚠️ 重复是错误，不是"后者覆盖前者"。</b> 这个旗标决定 bundle 从哪份安装解析；
    /// 静默取后者会让"我明明传了 A"变成"插件全从 B 来"，而界面上没有任何提示。
    /// <b>⚠️ 摘掉之后必须保持其余 token 的原序</b> —— <c>DshArgs</c> 的边界规则依赖顺序。
    /// </remarks>
    private static (string? Value, IReadOnlyList<string> Remaining) ExtractInstallAnchor(
        IReadOnlyList<string> argv)
    {
        string? value = null;
        var remaining = new List<string>(argv.Count);

        for (var index = 0; index < argv.Count; index++)
        {
            var token = argv[index];

            if (token == InstallAnchorSource.FlagName)
            {
                if (value is not null)
                {
                    throw UsageError("error: --install-anchor may be given only once");
                }

                var next = index + 1;
                if (next >= argv.Count)
                {
                    throw UsageError("error: --install-anchor needs a path");
                }

                value = argv[next];
                index++;
                continue;
            }

            if (token.StartsWith(InstallAnchorSource.FlagName + "=", StringComparison.Ordinal))
            {
                if (value is not null)
                {
                    throw UsageError("error: --install-anchor may be given only once");
                }

                value = token[(InstallAnchorSource.FlagName.Length + 1)..];
                continue;
            }

            remaining.Add(token);
        }

        return (value, remaining);
    }

    /// <summary>在 profile 目录里把参数逐字转给 pnpm（上游 <c>runPlugin</c> 的载体）。</summary>
    /// <remarks>
    /// <b>只做转发，不解释 pnpm 的输出。</b> stdout/stderr 原样回写；退出码原样交出。
    /// pnpm 不在 PATH 时 <see cref="Process.Start(System.Diagnostics.ProcessStartInfo)"/> 抛，
    /// 这里翻成上游那句诊断与退出码 127，而不是让栈冒到进程顶。
    /// </remarks>
    private static async Task<int> ExecutePluginAsync(
        DshInvocation.PluginInvocation plugin,
        string profileDir,
        Func<string, Task>? diagnosticsWrite)
    {
        Directory.CreateDirectory(profileDir);
        var start = new System.Diagnostics.ProcessStartInfo("pnpm")
        {
            WorkingDirectory = profileDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in plugin.Args)
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = System.Diagnostics.Process.Start(start)
                ?? throw new InvalidOperationException("failed to start pnpm");
            var standardOutput = process.StandardOutput.ReadToEndAsync();
            var standardError = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().ConfigureAwait(false);
            await Console.Out.WriteAsync(await standardOutput.ConfigureAwait(false)).ConfigureAwait(false);
            await Console.Error.WriteAsync(await standardError.ConfigureAwait(false)).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            var message = "dsh: pnpm was not found; install pnpm and make it available on PATH.\n";
            if (diagnosticsWrite is not null)
            {
                await diagnosticsWrite(message).ConfigureAwait(false);
            }
            else
            {
                await Console.Error.WriteAsync(message).ConfigureAwait(false);
            }

            return 127;
        }
    }

    private static AppExitRequestedException UsageError(string message)
    {
        CmdlineInternals.Error.WriteLine(message);
        return new AppExitRequestedException(DshArgs.ExitUsage);
    }
}
