namespace Dsh.Tools;

using Dsh.Ptc.Runtime;
using Dsh.Sandbox;
using Dsh.Session;

/// <summary>受管启动器返回的隔离 argv 与归因证据（上游 <c>ConfinedArgv</c>）。</summary>
public sealed record PtcConfinedArgv(
    IReadOnlyList<string> Argv,
    SandboxEnforcement Enforcement,
    IReadOnlyList<RunnerFailureRule> RunnerFailureRules,
    IReadOnlyList<string> DenialSignatures);

/// <summary>一次宿主侧 PTC 程序启动解析完成的完整静态输入（上游 <c>index.ts:211-231</c> 的闭包产物）。</summary>
public sealed record PtcHostLaunchSpec(
    string Executable,
    IReadOnlyList<string> Arguments,
    string Cwd,
    IReadOnlyDictionary<string, string?> Environment,
    string? ConfinementRunner,
    SandboxEnforcement? Enforcement,
    IReadOnlyList<RunnerFailureRule> RunnerFailureRules,
    IReadOnlyList<string> DenialSignatures)
{
    /// <summary>交给受管子进程提供者的完整 argv。</summary>
    public IReadOnlyList<string> Argv => [Executable, .. Arguments];
}

/// <summary>解析宿主侧启动规格所需的接缝与静态输入。</summary>
/// <param name="Launch">待校验的启动方式；<see langword="null"/> 表示按载体选择。</param>
/// <param name="IsPackaged">当前载体是否为打包可执行（上游 <c>'pkg' in process</c>）。</param>
/// <param name="HostExecutable">载体可执行路径（上游 <c>process.execPath</c>）。</param>
/// <param name="Fs">宿主 bootstrap 资产到子进程执行世界的映射面。</param>
/// <param name="Config">部署配置与资源上限。</param>
/// <param name="Cwd">执行世界中的工作目录。</param>
/// <param name="ResolveExecutable">在执行世界解析可执行名的接缝（上游 <c>ctx.subprocess.resolveExecutable</c>）。</param>
/// <param name="Confine">受限模式所需的沙箱 wrap 接缝（上游 <c>ctx.sandbox.confine</c>）。</param>
/// <param name="AmbientEnvironment">宿主环境；缺席时视为空表。</param>
/// <param name="Persistent">选择内存 REPL 引导而非一次性求值引导。</param>
public sealed record PtcHostLaunchOptions(
    PtcLaunchConfig? Launch,
    bool IsPackaged,
    string HostExecutable,
    IProcessPathMapper Fs,
    PtcNodeConfig Config,
    string Cwd,
    Func<string, CancellationToken, Task<string>> ResolveExecutable,
    Func<IReadOnlyList<string>, SandboxExecutionPolicy, CancellationToken, Task<PtcConfinedArgv>>? Confine = null,
    IReadOnlyDictionary<string, string?>? AmbientEnvironment = null,
    bool Persistent = false);

/// <summary>
/// 宿主侧 PTC 程序的启动装配：可执行解析、参数序列、沙箱 confine 与环境清洗
/// （上游 <c>ptc-runtime-node/src/index.ts</c> 的 <c>211-231</c> 行）。
/// </summary>
/// <remarks>
/// <para>
/// <b>不猜执行世界路径，也不继承宿主 loader/inspector 参数。</b> 可执行名交由
/// <see cref="PtcHostLaunchOptions.ResolveExecutable"/> 解析；bootstrap 资产经
/// <see cref="PtcLaunch.BootstrapArgs"/> 决定（显式远端路径直接采用，未显式指定才映射，
/// 映射不到当场报 <c>unavailable in the subprocess execution world</c>）。
/// </para>
/// <para>
/// <b>受限模式必须能装出沙箱。</b> <c>danger-full-access</c> 不调 confine；其余模式
/// 无 confine 接缝或抛 <see cref="SandboxUnavailableError"/> 时当场拒绝，绝不退回无约束启动。
/// </para>
/// <para>
/// <b>环境清洗不继承宿主凭据。</b> 上游把
/// <see cref="PtcChildProcess.StartupEnvironmentNames"/> 与 <c>ELECTRON_RUN_AS_NODE</c>
/// 这些原生启动路径变量整个删掉，其余每个宿主变量名都映射成 <c>undefined</c>（键仍在、
/// 值不继承），再对 packaged 载体叠加 <c>DSH_PTC_RUNTIME_NODE=1</c> 与
/// <c>NODE_OPTIONS=--max-old-space-size=...</c>。本仓用 <see langword="null"/> 值表达
/// 「键存在但不继承」，与上游逐格同形。
/// </para>
/// <para>
/// <b>形状差：不生成 Node <c>--eval</c> 源码引导。</b> 参数序列由
/// <see cref="PtcLaunch.BootstrapArgs"/> 给出，不含上游 TS 源码模式的
/// <c>--input-type=module --eval</c> 片段；真 OS 进程的句柄与控制通道由宿主注入。
/// </para>
/// </remarks>
public static class PtcHostLaunch
{
    /// <summary>Electron 的 Node 模式选择器；它与宿主凭据一起在子进程侧被清除。</summary>
    public const string ElectronRunAsNode = "ELECTRON_RUN_AS_NODE";

    /// <summary>packaged 载体标识内嵌 worker 的环境变量。</summary>
    public const string PackagedRuntimeFlag = "DSH_PTC_RUNTIME_NODE";

    /// <summary>构造子进程可见环境：清洗启动路径与 Electron 选择器，再按需叠加内嵌 worker 标志。</summary>
    public static IReadOnlyDictionary<string, string?> BuildChildEnvironment(
        PtcLaunchConfig launch,
        string heapFlag,
        IReadOnlyDictionary<string, string?>? ambientEnvironment = null)
    {
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentException.ThrowIfNullOrEmpty(heapFlag);

        var env = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (ambientEnvironment is not null)
        {
            foreach (var (key, _) in ambientEnvironment)
            {
                var upper = key.ToUpperInvariant();
                // 启动路径与 Electron 选择器整个键都不出现；其余键保留但值置 null（不继承）。
                if (PtcChildProcess.StartupEnvironmentNames.Contains(upper, StringComparer.Ordinal) ||
                    upper == ElectronRunAsNode)
                {
                    continue;
                }
                env[key] = null;
            }
        }

        if (launch is PtcLaunchConfig.Embedded)
        {
            env[PackagedRuntimeFlag] = "1";
            env["NODE_OPTIONS"] = heapFlag;
        }

        return env;
    }

    /// <summary>解析一次启动的完整 argv、cwd、环境与沙箱归因证据。</summary>
    public static async Task<PtcHostLaunchSpec> ResolveAsync(
        PtcHostLaunchOptions options,
        SandboxExecutionPolicy policy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Fs);
        ArgumentNullException.ThrowIfNull(options.ResolveExecutable);

        var launch = PtcLaunch.ResolveLaunch(options.Launch, options.IsPackaged, options.HostExecutable);
        var config = PtcLaunch.ValidateConfig(options.Config);
        var executable = await options.ResolveExecutable(launch.Executable, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var packaged = launch is PtcLaunchConfig.Embedded;
        var heapFlag = $"--max-old-space-size={config.MaxOldGenerationSizeMb}";
        var arguments = new List<string>();
        if (!packaged) arguments.Add(heapFlag);
        arguments.AddRange(PtcLaunch.BootstrapArgs(options.Fs, launch, checked((int)config.MaxMessageBytes), options.Persistent));
        var argv = new[] { executable }.Concat(arguments).ToArray();

        PtcConfinedArgv? confined = null;
        if (policy.Mode != SandboxMode.DangerFullAccess)
        {
            if (options.Confine is null) throw new SandboxUnavailableError(policy.Mode);
            confined = await options.Confine(argv, policy, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }

        // 上游 argv: confined?.argv ?? argv：受限模式以沙箱 runner 的 argv 整体替换启动序列。
        IReadOnlyList<string> finalArgv = confined?.Argv ?? argv;
        var environment = BuildChildEnvironment(launch, heapFlag, options.AmbientEnvironment);
        return new PtcHostLaunchSpec(
            finalArgv.Count > 0 ? finalArgv[0] : executable,
            finalArgv.Skip(1).ToArray(),
            options.Cwd,
            environment,
            confined?.Argv.FirstOrDefault(),
            confined?.Enforcement,
            confined?.RunnerFailureRules ?? [],
            confined?.DenialSignatures ?? []);
    }
}
