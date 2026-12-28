namespace Dsh.Tools;

using System.Runtime.InteropServices;

/// <summary>
/// 真 Node 持久 REPL provider 的宿主装配（上游 <c>ptc-runtime-node</c> 的真实执行体）。
/// </summary>
/// <remarks>
/// <para>
/// <b>真实执行体来自上游已构建 bundle。</b> <see cref="PtcNodePersistentBootstrap"/> 解析
/// 随本工程输出的 <c>ptc-runtime-node/persistent-process.js</c>：它是上游
/// <c>lib/persistent-process.js</c> 的逐字副本，仅把控制通道入口从 fd 7 换成
/// <c>DSH_PTC_CONTROL_NAMED_PIPE</c>；Node <c>repl</c>、<c>AsyncLocalStorage</c> 输出归因、
/// <c>JsonChannel</c>、TS 剥离求值、绑定命名空间与输出账本全是上游真实代码。
/// </para>
/// <para>
/// <b>不猜 Node 可执行路径。</b> 调用方显式给出真 <c>node</c> 路径；缺省按
/// <c>process.execPath</c> 的约定用 <c>node</c> 交由 <c>ResolveExecutable</c> 解析，
/// 并强制为绝对路径，避免把宿主 loader/inspector 参数继承进子进程。
/// </para>
/// </remarks>
public static class PtcRealNodeProvider
{
    /// <summary>随 <c>Dsh.Tools</c> 输出的真实 Node 持久 REPL bundle 相对路径。</summary>
    public const string PersistentBootstrapAsset = "ptc-runtime-node/persistent-process.js";

    /// <summary>随 <c>Dsh.Tools</c> 输出的真实 Node 一次性求值 bundle 相对路径。</summary>
    public const string PerCallBootstrapAsset = "ptc-runtime-node/process.js";

    /// <summary>两份 vendored 资产共同保留的宿主 seam 与上游逐字执行体标志。</summary>
    private static readonly string[] CommonSeams =
    [
        "Vendored from upstream",
        "function openControlChannel()",
        "DSH_PTC_CONTROL_NAMED_PIPE",
        "Reflect.deleteProperty(process.env, \"DSH_PTC_CONTROL_NAMED_PIPE\")",
        "return openInheritedControlChannel();",
        "prepareCompletion",
        "prepareException",
        "captureStreamWrites",
    ];

    /// <summary>一次性求值 bundle 的 TS 剥离与入口 seam。</summary>
    private static readonly string[] PerCallSeams =
    [
        "runNodeMain(openControlChannel(), Number(process.argv[2]), process);",
        "const STRIP_PREFIX = \"async function __dsh_program__() {\\n\";",
        "const STRIP_SUFFIX = \"\\n}\";",
        "stripProgram(data.code)",
    ];

    /// <summary>持久 REPL bundle 的 TS 剥离、异步上下文与入口 seam。</summary>
    private static readonly string[] PersistentSeams =
    [
        "runPersistentMain(openControlChannel(), Number(process.argv[2]), process);",
        "stripTypeScriptTypes(data.code);",
        "evaluation.finish(prepareException(error, logs.remainingOutputBytes(), data.maxOutputBytes));",
        "new AsyncLocalStorage()",
    ];

    /// <summary>
    /// 校验 vendored 资产的关键 seam 与上游逐字执行体标志；漂移时当场拒绝（fail-closed）。
    /// 显式路径用于判据构造漂移副本；缺省校验随包两份资产。
    /// </summary>
    public static void VerifyVendoredAssets(string? perCallPath = null, string? persistentPath = null)
    {
        VerifyAsset(perCallPath ?? ResolveBootstrapPath(persistent: false), [.. CommonSeams, .. PerCallSeams], PerCallBootstrapAsset);
        VerifyAsset(persistentPath ?? ResolveBootstrapPath(persistent: true), [.. CommonSeams, .. PersistentSeams], PersistentBootstrapAsset);
    }

    private static void VerifyAsset(string path, IReadOnlyList<string> seams, string asset)
    {
        var text = File.ReadAllText(path);
        foreach (var seam in seams)
        {
            if (!text.Contains(seam, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"PTC Node bootstrap asset drifted: {asset} is missing {seam}");
            }
        }
    }

    /// <summary>解析真 Node 引导脚本的绝对路径；资产缺失当场报错，不退回宿主路径。</summary>
    public static string ResolveBootstrapPath(bool persistent = true)
    {
        var asset = persistent ? PersistentBootstrapAsset : PerCallBootstrapAsset;
        var local = Path.Combine(AppContext.BaseDirectory, asset.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(local)) return Path.GetFullPath(local);

        // 源树内运行时（例如工具脚本或直接从源码目录启动）向上找工程资产目录。
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Dsh.Tools", "Assets", asset.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            dir = dir.Parent;
        }

        throw new FileNotFoundException($"PTC Node bootstrap asset is missing: {asset}", local);
    }

    /// <summary>解析真 Node 可执行路径；缺省 <c>node</c> 解析为本机 PATH 上的绝对路径。</summary>
    public static string ResolveNodeExecutable(string? executable = null)
    {
        var name = string.IsNullOrEmpty(executable) ? "node" : executable;
        if (Path.IsPathFullyQualified(name))
        {
            if (!File.Exists(name)) throw new FileNotFoundException("PTC Node executable is missing", name);
            return Path.GetFullPath(name);
        }

        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) throw new FileNotFoundException("PTC Node executable cannot be resolved from PATH", name);
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var candidate in CandidatePaths(directory, name))
            {
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
        }

        throw new FileNotFoundException("PTC Node executable cannot be resolved from PATH", name);
    }

    /// <summary>
    /// 构造指向真 <c>node</c> ＋上游持久 REPL bundle 的宿主运行时输入。
    /// 命名管道控制通道对应上游 fd 7 单条 <c>overlapped</c> 管。
    /// </summary>
    public static PtcHostRuntimeOptions CreateHostRuntime(
        string? nodeExecutable = null,
        string? bootstrapPath = null,
        IProcessPathMapper? fs = null,
        Func<TimeSpan, Task>? delay = null,
        Func<Task>? afterExitFrames = null,
        Action<string>? warn = null,
        bool persistent = true)
    {
        var node = ResolveNodeExecutable(nodeExecutable);
        var bootstrap = bootstrapPath is null
            ? ResolveBootstrapPath(persistent)
            : (Path.IsPathFullyQualified(bootstrapPath)
                ? Path.GetFullPath(bootstrapPath)
                : throw new ArgumentException("PTC Node bootstrapPath must be absolute", nameof(bootstrapPath)));
        if (!File.Exists(bootstrap)) throw new FileNotFoundException("PTC Node bootstrap is missing", bootstrap);
        VerifyVendoredAssets();

        return new PtcHostRuntimeOptions(
            new PtcLaunchConfig.NodeScript(node, bootstrap),
            IsPackaged: false,
            node,
            fs ?? new IdentityProcessPathMapper(),
            static (name, _) => Task.FromResult(name),
            Delay: delay,
            AfterExitFrames: afterExitFrames,
            Warn: warn,
            UseNamedPipeControl: true);
    }

    private static IEnumerable<string> CandidatePaths(string directory, string name)
    {
        yield return Path.Combine(directory, name);
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) &&
            !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            yield return Path.Combine(directory, name + ".exe");
        }
    }

    /// <summary>本地执行世界的恒等路径映射（宿主路径即子进程可见路径）。</summary>
    public sealed class IdentityProcessPathMapper : IProcessPathMapper
    {
        public string? ProcessPathFromHostPath(string hostPath) =>
            !string.IsNullOrEmpty(hostPath) && Path.IsPathFullyQualified(hostPath)
                ? Path.GetFullPath(hostPath)
                : null;
    }
}
