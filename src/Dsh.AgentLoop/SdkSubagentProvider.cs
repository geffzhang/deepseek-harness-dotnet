namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Tools;

/// <summary>
/// 外部 SDK 子代理 provider 的部署配置（上游 <c>subagent-dsh-sdk/src/index.ts</c> 的
/// <c>Config</c> / <c>ResolvedConfig</c>）。
/// </summary>
/// <remarks>
/// <b>为什么 <c>Validate</c> 是显式一步。</b> 上游在插件加载（<c>apply</c>）时一次性校验所有
/// 时序界限、路径与整数界限，并把相对启动文件解析成绝对路径；本仓没有 schemastery 的
/// 加载期变换，故由 <see cref="Validate"/> 承担同一责任，返回规范化后的配置，随后由
/// <see cref="SdkSubagentProvider.Install"/> 注册进 fiber。
/// <para>
/// <b>形状差：<c>maxTokens</c> 的上界是 <see cref="int.MaxValue"/>。</b> 上游校验
/// <c>Number.isSafeInteger</c>，但本仓 <see cref="AgentOptions.MaxTokens"/> 是 <see cref="int"/>，
/// 超出 int 的数在类型层就不可表达；正整数与有限性语义完全一致。
/// </para>
/// </remarks>
public sealed record SdkSubagentConfig
{
    public const string DefaultProviderName = "dsh-sdk";
    public const string DefaultProfile = "sdk";
    public const string DefaultProvider = "deepseek-official";
    public const string DefaultModel = "deepseek-v4-flash";
    public const double DefaultShutdownTimeoutMs = 1_000;
    public const double DefaultDisposeEofGraceMs = 6_000;
    public const double DefaultDisposeGraceMs = 3_000;

    public string ProviderName { get; init; } = DefaultProviderName;
    public string? DshBin { get; init; }
    public string Profile { get; init; } = DefaultProfile;
    public IReadOnlyList<string> Patches { get; init; } = [];
    public required string DshHome { get; init; }
    public string Provider { get; init; } = DefaultProvider;
    public string Model { get; init; } = DefaultModel;
    public int? MaxTokens { get; init; }
    public IReadOnlyDictionary<string, string> Env { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
    public double ShutdownTimeoutMs { get; init; } = DefaultShutdownTimeoutMs;
    public double DisposeEofGraceMs { get; init; } = DefaultDisposeEofGraceMs;
    public double DisposeGraceMs { get; init; } = DefaultDisposeGraceMs;

    /// <summary>加载期校验并解析相对启动文件；返回可直接交给 provider 的配置。</summary>
    /// <exception cref="ArgumentException">时序界限、<c>maxTokens</c>、<c>dshHome</c> 或启动文件不合规。</exception>
    public SdkSubagentConfig Validate()
    {
        if (string.IsNullOrWhiteSpace(ProviderName))
        {
            throw new ArgumentException("subagent-dsh-sdk providerName must not be empty", nameof(ProviderName));
        }

        SubagentOutProcess.AssertPositiveFinite("subagent-dsh-sdk", nameof(ShutdownTimeoutMs), ShutdownTimeoutMs);
        SubagentOutProcess.AssertPositiveFinite("subagent-dsh-sdk", nameof(DisposeEofGraceMs), DisposeEofGraceMs);
        SubagentOutProcess.AssertPositiveFinite("subagent-dsh-sdk", nameof(DisposeGraceMs), DisposeGraceMs);

        if (MaxTokens is <= 0)
        {
            throw new ArgumentException("subagent-dsh-sdk maxTokens must be a positive safe integer", nameof(MaxTokens));
        }

        if (!Path.IsPathFullyQualified(DshHome))
        {
            throw new ArgumentException("subagent-dsh-sdk dshHome must be an absolute path", nameof(DshHome));
        }

        var patches = new List<string>(Patches.Count);
        for (var index = 0; index < Patches.Count; index++)
        {
            patches.Add(ResolveConfiguredFile($"patches[{index}]", Patches[index]));
        }

        return this with
        {
            Patches = patches,
            DshBin = DshBin is null ? null : ResolveConfiguredFile("dshBin", DshBin),
        };
    }

    /// <summary>相对路径按当前启动目录解析，绝对路径原样转发；两者都必须是已存在文件。</summary>
    private static string ResolveConfiguredFile(string field, string value)
    {
        var path = Path.GetFullPath(value);
        if (File.Exists(path)) return path;
        throw new ArgumentException($"subagent-dsh-sdk {field} must name an existing file: {path}");
    }
}

/// <summary>
/// 一次子代理启动的 provider/model/reasoning/maxTokens 路由（上游
/// <c>subagent-dsh-sdk/src/index.ts</c> 的 <c>resolveSdkRoute</c>）。
/// </summary>
/// <remarks>
/// <b>每次按请求重新计算，不写回 provider 配置。</b> 上游用对象展开造新对象，
/// 使并发子代理的整组覆盖彼此隔离；这里返回不可变 record，配置实例只读，语义更强。
/// </remarks>
public sealed record SdkSubagentRoute(
    string Provider,
    string Model,
    ReasoningEffortId? ReasoningEffort = null,
    int? MaxTokens = null)
{
    public static SdkSubagentRoute Resolve(SdkSubagentConfig config, AgentOptions? requested) =>
        new(
            requested?.Provider ?? config.Provider,
            requested?.Model ?? config.Model,
            requested?.ReasoningEffort,
            requested?.MaxTokens ?? config.MaxTokens);
}

/// <summary>
/// 交给 SDK 子进程驱动的一次完整启动规格（上游 <c>subagent-dsh-sdk/src/run.ts</c> 的
/// <c>SdkRunSpec</c> 加上本仓所需的请求载体）。
/// </summary>
/// <remarks>
/// <b>形状差：上游 <c>startSdkRun(request, spec)</c> 单独收 request，本仓把它作为规格的末字段。</b>
/// 上游 <c>SdkRunSpec</c> 只描述子进程启动参数，<c>request</c> 提供 <c>prompt</c> 与 <c>signal</c>；
/// 本仓的启动接缝是 <c>Func&lt;SdkRunSpec, Task&lt;SubagentRun&gt;&gt;</c>，把 request 放进规格可让
/// 判据继续直接构造规格而不必改所有既有接缝。真进程驱动见
/// <see cref="SdkSubagentRunDriver.StartAsync"/>。
/// </remarks>
public sealed record SdkRunSpec(
    string? DshBin,
    string Profile,
    IReadOnlyList<string> Patches,
    string DshHome,
    string Cwd,
    string? OriginCwd,
    SdkSubagentRoute Route,
    IReadOnlyDictionary<string, string> Env,
    double ShutdownTimeoutMs,
    double DisposeEofGraceMs,
    double DisposeGraceMs,
    Action<Exception, SubagentStopReason>? OnError = null,
    ResolvedSubagentStartRequest? Request = null);

/// <summary>
/// 进程外 SDK 子代理 provider 的装配、能力广告、配置准入与路由解析
/// （上游 <c>subagent-dsh-sdk/src/index.ts</c> 的 <c>apply</c> / <c>SDK_START_CAPABILITIES</c> /
/// <c>SdkSubagentProvider</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>能力广告与执行一致。</b> 只接受 <c>agentOptions</c>（provider/model/reasoningEffort/maxTokens
/// 进入子进程 handshake），其余启动特性与独立 preset 一律为 false；<see cref="InheritsParentContext"/>
/// 为 false，因为子进程是全新 harness 运行时，父会话不跨进程边界。
/// </para>
/// <para>
/// <b>启动前门绝不 spawn。</b> 预取消与失效工作目录都在调用启动接缝之前被拒；后者折叠为
/// <c>initialize/configuration</c> 固定安全诊断，原始异常只走宿主警告槽（槽抛错被吞掉）。
/// </para>
/// <para>
/// <b>形状差：代理环境变量覆盖由下游 spawner 叠。</b> 上游 <c>scrubbedParentEnv()</c> 在脱敏之后
/// 还会叠一层 <c>proxyEnvironmentForChild()</c>；本仓用已有
/// <see cref="ScrubbedEnvironment.Scrub"/> + <see cref="ChildEnvironmentMerge.Merge"/> 做
/// 脱敏与显式 <c>env</c> 合入，代理覆盖层保留给宿主 spawner，不重复造第二套。
/// </para>
/// </remarks>
public sealed class SdkSubagentProvider : ISubagentProvider
{
    private static readonly SubagentCapabilities AdvertisedCapabilities =
        new(SupportsAgentOptions: true);

    private readonly SdkSubagentConfig _config;
    private readonly Func<SdkRunSpec, Task<SubagentRun>> _start;
    private readonly Action<Exception>? _logWarn;
    private readonly Func<IReadOnlyDictionary<string, string?>> _parentEnvironment;

    public SdkSubagentProvider(
        SdkSubagentConfig config,
        Func<SdkRunSpec, Task<SubagentRun>>? start = null,
        Action<Exception>? logWarn = null,
        Func<IReadOnlyDictionary<string, string?>>? parentEnvironment = null)
    {
        _config = config.Validate();
        _start = start is null ? SdkSubagentRunDriver.StartAsync : start;
        _logWarn = logWarn;
        _parentEnvironment = parentEnvironment ?? ReadCurrentEnvironment;
    }

    public string Name => _config.ProviderName;

    public SubagentCapabilities Capabilities => AdvertisedCapabilities;

    public bool InheritsParentContext => false;

    public SubagentRouteDefaults AgentRouteDefaults => new(_config.Provider, _config.Model);

    /// <summary>校验配置并按 provider 名注册到当前 fiber；fiber dispose 时自动卸载。</summary>
    public static IEffectHandle Install(
        Context ctx,
        SdkSubagentConfig config,
        Func<SdkRunSpec, Task<SubagentRun>>? start = null,
        Action<Exception>? logWarn = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(config);
        var resolved = config.Validate();
        var runtime = ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)
            ?? throw new InvalidOperationException("subagents runtime is not mounted on this context");
        var provider = new SdkSubagentProvider(
            resolved,
            start is null ? SdkSubagentRunDriver.StartAsync : start,
            logWarn ?? new Action<Exception>(error => ctx.Logger.Log(
                LogLevel.Warning,
                $"subagent-dsh-sdk \"{resolved.ProviderName}\": child run failed: {error.Message}")));
        return runtime.RegisterProvider(provider);
    }

    public Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 上游 index.ts 的 start() 与 run.ts 的 startSdkRun() 两道预取消门：先于 cwd 解析与 spawn。
        if (request.CancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("subagent request was aborted before the SDK child started");
        }

        string cwd;
        try
        {
            cwd = AssertUsableCwd("subagent-dsh-sdk", "child cwd", request.Cwd);
        }
        catch (Exception error)
        {
            try { _logWarn?.Invoke(error); } catch { /* 宿主诊断槽不能替代主失败 */ }
            throw SdkSubagentFailure.ConfigurationFailure(error);
        }

        return _start(BuildSpec(request, cwd));
    }

    /// <summary>断言子目录是绝对路径且可进入的现存目录（上游 <c>assertUsableCwd</c>）。</summary>
    public static string AssertUsableCwd(string prefix, string label, string cwd)
    {
        if (!Path.IsPathFullyQualified(cwd))
        {
            throw new ArgumentException($"{prefix}: {label} must be an absolute path: {cwd}");
        }

        if (!Directory.Exists(cwd))
        {
            throw new ArgumentException($"{prefix}: {label} is not an accessible directory: {cwd}");
        }

        return cwd;
    }

    /// <summary>构造子进程 handshake 规格；路由按请求独立计算，环境先脱敏再叠显式条目。</summary>
    internal SdkRunSpec BuildSpec(ResolvedSubagentStartRequest request, string cwd)
    {
        var scrubbed = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in ScrubbedEnvironment.Scrub(_parentEnvironment()))
        {
            scrubbed[key] = value;
        }

        var explicitEnv = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in _config.Env)
        {
            explicitEnv[key] = value;
        }

        var merged = ChildEnvironmentMerge.Merge(
            scrubbed,
            explicitEnv,
            OperatingSystem.IsWindows() ? ChildEnvironmentMerge.WindowsPlatform : "linux");
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in merged)
        {
            if (value is not null) env[key] = value;
        }

        return new SdkRunSpec(
            _config.DshBin,
            _config.Profile,
            _config.Patches,
            _config.DshHome,
            cwd,
            request.Parent.Session.Header.Cwd,
            SdkSubagentRoute.Resolve(_config, request.AgentOptions),
            env,
            _config.ShutdownTimeoutMs,
            _config.DisposeEofGraceMs,
            _config.DisposeGraceMs,
            (error, stopReason) =>
            {
                try { _logWarn?.Invoke(error); } catch { /* 宿主诊断槽不能替代子代理失败 */ }
            },
            request);
    }

    private static IReadOnlyDictionary<string, string?> ReadCurrentEnvironment()
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var key in Environment.GetEnvironmentVariables().Keys)
        {
            if (key is string name) result[name] = Environment.GetEnvironmentVariable(name);
        }
        return result;
    }
}
