using System.Globalization;

namespace Dsh.Tools;

/// <summary>部署方为子进程序列化指定的 worker 启动方式（上游 <c>LaunchConfig</c>）。</summary>
public abstract record PtcLaunchConfig
{
    /// <summary>可执行名或路径，由子进程 provider 解析。</summary>
    public abstract string Executable { get; }

    /// <summary>独立安装的 Node 可执行与 JS bootstrap。</summary>
    public sealed record NodeScript(string ExecutablePath, string? BootstrapPath = null) : PtcLaunchConfig
    {
        public override string Executable => ExecutablePath;
    }

    /// <summary>打包可执行内嵌的私有 PTC worker。</summary>
    public sealed record Embedded(string ExecutablePath) : PtcLaunchConfig
    {
        public override string Executable => ExecutablePath;
    }
}

/// <summary>PTC 执行世界的文件系统映射槽（上游 <c>fs.processPathFromHostPath</c>）。</summary>
public interface IProcessPathMapper
{
    /// <summary>把宿主侧 bootstrap 资产路径映射成子进程序列化可见路径；不可达时返回 <c>null</c>。</summary>
    string? ProcessPathFromHostPath(string hostPath);
}

/// <summary>Node PTC provider 的执行模式（上游 <c>executionMode</c>）。</summary>
public enum PtcExecutionMode
{
    PerCall,
    PersistentInMemory,
}

/// <summary>Node PTC provider 的部署配置（上游 <c>config.ts</c> 的 <c>Config</c>／<c>NodeConfig</c> 默认值）。</summary>
public sealed record PtcNodeConfig
{
    /// <summary>JS <c>setTimeout</c> 可表示的最大毫秒延迟（上游 <c>MAX_TIMER_DELAY_MS</c>）。</summary>
    public const double MaxTimerDelayMs = 2_147_483_647;

    public PtcExecutionMode ExecutionMode { get; init; } = PtcExecutionMode.PerCall;

    public double TimeoutMs { get; init; } = 120_000;

    public double MaxTimeoutMs { get; init; } = 600_000;

    public double MaxOutputBytes { get; init; } = 67_108_864;

    public double MaxOldGenerationSizeMb { get; init; } = 512;

    public double MaxMessageBytes { get; init; } = 134_217_728;

    public double MaxPendingCalls { get; init; } = 128;

    public double GraceMs { get; init; } = 3_000;

    public PtcLaunchConfig? Launch { get; init; }
}

/// <summary>
/// PTC 启动配置校验与执行世界引导参数解析（上游
/// <c>ptc-runtime-node/src/launch.ts</c> 的 <c>resolveLaunch</c>／<c>bootstrapArgs</c>
/// 与 <c>config.ts</c> 的 <c>validateConfig</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>不猜执行世界路径。</b> 显式 <c>bootstrapPath</c> 直接作为远端路径使用，绝不调用宿主映射；
/// 未显式指定时才把宿主 bootstrap 资产路径经 <see cref="IProcessPathMapper"/> 映射，
/// 映射不到就当场报「execution world 不可读」，不退回宿主路径。
/// </para>
/// <para>
/// <b>embedded 与 persistent 互斥。</b> 内嵌 worker 只支持一次性求值，持久 REPL 必须有
/// <see cref="PtcLaunchConfig.NodeScript"/> 引导脚本，避免把宿主 loader/inspector 参数继承进子进程。
/// </para>
/// <para>
/// <b>形状差：不生成 Node <c>--eval</c> 源码引导。</b> 上游在 TS 源码模式下会用
/// <c>--input-type=module --eval</c> 动态拼出 <c>openInheritedControlChannel</c> 加载片段；
/// 本仓的 C# 执行体由宿主服务直接装配，只需把已映射的 bootstrap 路径与帧上限交给启动器，
/// 因此参数序列在 C# 侧是 <c>[bootstrapPath, maxMessageBytes]</c> 或 <c>[maxMessageBytes]</c>。
/// </para>
/// </remarks>
public static class PtcLaunch
{
    /// <summary>解析本地载体默认或校验显式执行世界启动方式。</summary>
    /// <param name="config">显式远端或本地 worker 配置；缺席时按载体选择。</param>
    /// <param name="isPackaged">当前载体是否为打包可执行（上游 <c>'pkg' in process</c>）。</param>
    /// <param name="hostExecutable">当前载体可执行路径（上游 <c>process.execPath</c>）。</param>
    public static PtcLaunchConfig ResolveLaunch(PtcLaunchConfig? config, bool isPackaged, string hostExecutable)
    {
        var launch = config ?? (isPackaged
            ? new PtcLaunchConfig.Embedded(hostExecutable)
            : new PtcLaunchConfig.NodeScript(hostExecutable));
        if (launch.Executable.Length == 0)
        {
            throw new ArgumentException("ptc-runtime-node: launch.executable must be non-empty", nameof(config));
        }

        if (launch is PtcLaunchConfig.NodeScript { BootstrapPath: { } path } && !IsAbsoluteRemotePath(path))
        {
            throw new ArgumentException("ptc-runtime-node: launch.bootstrapPath must be absolute", nameof(config));
        }

        return launch;
    }

    /// <summary>对齐上游 <c>node:path</c> 的 <c>isAbsolute</c> 语义（上游 <c>launch.ts:26</c>）。</summary>
    /// <remarks>
    /// <b>为什么不是裸 <see cref="Path.IsPathRooted"/>：</b> 在 Windows 上
    /// <c>Path.IsPathRooted("C:process.js")</c> 为真（drive-relative，相对于 C: 盘当前目录），
    /// 而上游 Node 的 <c>path.isAbsolute("C:process.js")</c> 在 win32 与 posix 下都为假；
    /// 这类路径不是执行世界里的绝对路径，不能在未映射的情况下直接交给 worker。
    /// 反过来 <c>\remote\process.js</c> 这类 root-relative 路径在 win32 下为真，必须保留。
    /// </remarks>
    internal static bool IsAbsoluteRemotePath(string path)
    {
        if (!Path.IsPathRooted(path)) return false;
        return !(path.Length >= 2 && path[1] == ':' &&
                 (path.Length == 2 || path[2] is not ('\\' or '/')));
    }

    /// <summary>解析可执行之后传给 worker 的引导参数；绝不继承宿主 loader 或 inspector 标志。</summary>
    /// <param name="fs">把宿主 bootstrap 资产映射进子进程序列化的文件系统。</param>
    /// <param name="config">已经 <see cref="ResolveLaunch"/> 校验的启动方式。</param>
    /// <param name="maxMessageBytes">已校验的帧与排队写上限。</param>
    /// <param name="persistent">选择内存 REPL 引导而非一次性求值引导。</param>
    public static IReadOnlyList<string> BootstrapArgs(
        IProcessPathMapper fs,
        PtcLaunchConfig config,
        int maxMessageBytes,
        bool persistent = false)
    {
        ArgumentNullException.ThrowIfNull(fs);
        ArgumentNullException.ThrowIfNull(config);
        var limit = maxMessageBytes.ToString(CultureInfo.InvariantCulture);

        return config switch
        {
            PtcLaunchConfig.Embedded => persistent
                ? throw new InvalidOperationException("Persistent PTC requires a node-script launch")
                : [limit],
            PtcLaunchConfig.NodeScript nodeScript => ScriptBootstrapArgs(fs, nodeScript.BootstrapPath, limit, persistent),
            _ => throw new ArgumentOutOfRangeException(nameof(config)),
        };
    }

    private static IReadOnlyList<string> ScriptBootstrapArgs(
        IProcessPathMapper fs,
        string? bootstrapPath,
        string limit,
        bool persistent)
    {
        if (bootstrapPath is not null) return [bootstrapPath, limit];
        var hostBootstrap = persistent ? "ptc-runtime-node/persistent-process.js" : "ptc-runtime-node/process.js";
        var mapped = fs.ProcessPathFromHostPath(hostBootstrap)
            ?? throw new InvalidOperationException(
                $"PTC runtime bootstrap is unavailable in the subprocess execution world: {hostBootstrap}");
        return [mapped, limit];
    }

    /// <summary>校验已套用 Loader 默认值并选定可执行后的 Node 运行时配置。</summary>
    public static PtcNodeConfig ValidateConfig(PtcNodeConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        CheckPositiveFinite(nameof(config.TimeoutMs), config.TimeoutMs);
        CheckPositiveFinite(nameof(config.MaxTimeoutMs), config.MaxTimeoutMs);
        CheckPositiveFinite(nameof(config.MaxOutputBytes), config.MaxOutputBytes);
        CheckPositiveFinite(nameof(config.MaxOldGenerationSizeMb), config.MaxOldGenerationSizeMb);
        CheckPositiveFinite(nameof(config.MaxMessageBytes), config.MaxMessageBytes);
        CheckPositiveFinite(nameof(config.MaxPendingCalls), config.MaxPendingCalls);
        CheckPositiveFinite(nameof(config.GraceMs), config.GraceMs);

        CheckTimerRange(nameof(config.TimeoutMs), config.TimeoutMs);
        CheckTimerRange(nameof(config.MaxTimeoutMs), config.MaxTimeoutMs);
        CheckTimerRange(nameof(config.GraceMs), config.GraceMs);

        if (!IsSafeInteger(config.MaxOutputBytes) || config.MaxOutputBytes < 4)
        {
            throw new ArgumentException("ptc-runtime-node: maxOutputBytes must be an integer of at least 4", nameof(config));
        }

        if (!IsSafeInteger(config.MaxMessageBytes) || config.MaxMessageBytes > uint.MaxValue)
        {
            throw new ArgumentException("ptc-runtime-node: maxMessageBytes must fit an unsigned 32-bit frame length", nameof(config));
        }

        if (!IsSafeInteger(config.MaxPendingCalls))
        {
            throw new ArgumentException("ptc-runtime-node: maxPendingCalls must be an integer", nameof(config));
        }

        if (!IsSafeInteger(config.MaxOldGenerationSizeMb))
        {
            throw new ArgumentException("ptc-runtime-node: maxOldGenerationSizeMb must be an integer", nameof(config));
        }

        if (config.Launch is not null) ResolveLaunch(config.Launch, isPackaged: false, hostExecutable: string.Empty);
        return config;
    }

    private static bool IsSafeInteger(double value) =>
        double.IsFinite(value) && value == Math.Floor(value) && Math.Abs(value) <= 9_007_199_254_740_991d;

    private static void CheckPositiveFinite(string key, double value)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            throw new ArgumentException($"ptc-runtime-node: {key} must be positive and finite", key);
        }
    }

    private static void CheckTimerRange(string key, double value)
    {
        if (value > PtcNodeConfig.MaxTimerDelayMs)
        {
            throw new ArgumentException($"ptc-runtime-node: {key} exceeds the supported timer range", key);
        }
    }
}
