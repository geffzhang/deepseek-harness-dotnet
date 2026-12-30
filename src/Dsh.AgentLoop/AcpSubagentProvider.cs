namespace Dsh.AgentLoop;

using Dsh.Cordis;
using Dsh.Tools;

/// <summary>ACP 子代理对 <c>session/request_permission</c> 的无人值守策略（上游 <c>PermissionPolicy</c>）。</summary>
public enum AcpSubagentPermissionPolicy
{
    /// <summary>默认拒绝所有权限请求（上游 <c>reject</c>）。</summary>
    Reject,

    /// <summary>选择首个 <c>allow_once</c> 或 <c>allow_always</c> 选项（上游 <c>allow</c>）。</summary>
    Allow,
}

/// <summary>
/// ACP 外部子代理 provider 的部署配置（上游 <c>subagent-acp/src/index.ts</c> 的
/// <c>Config</c> / <c>ResolvedConfig</c>）。
/// </summary>
/// <remarks>
/// <b>为什么 <c>Validate</c> 是显式一步。</b> 上游在插件加载时由 schemastery 填默认值并校验
/// 两个时序界限；本仓没有加载期变换，故由 <see cref="Validate"/> 承担同一责任，随后由
/// <see cref="AcpSubagentProvider.Install"/> 注册进 fiber。
/// </remarks>
public sealed record AcpSubagentConfig
{
    public const string DefaultProviderName = "acp";
    public const double DefaultDisposeEofGraceMs = 6_000;
    public const double DefaultDisposeGraceMs = 3_000;
    /// <summary>Node <c>setTimeout</c> 的最大有界延时；上游 <c>MAX_TIMER_DELAY_MS</c>。</summary>
    public const double MaxTimerDelayMs = 2_147_483_647;

    public string ProviderName { get; init; } = DefaultProviderName;
    public required string Command { get; init; }
    public IReadOnlyList<string> Args { get; init; } = [];
    public AcpSubagentPermissionPolicy Permission { get; init; } = AcpSubagentPermissionPolicy.Reject;
    public IReadOnlyDictionary<string, string> Env { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
    public double DisposeEofGraceMs { get; init; } = DefaultDisposeEofGraceMs;
    public double DisposeGraceMs { get; init; } = DefaultDisposeGraceMs;

    /// <summary>加载期校验，返回可直接交给 provider 的配置。</summary>
    public AcpSubagentConfig Validate()
    {
        if (string.IsNullOrWhiteSpace(ProviderName))
        {
            throw new ArgumentException("subagent-acp providerName must not be empty", nameof(ProviderName));
        }
        if (string.IsNullOrWhiteSpace(Command))
        {
            throw new ArgumentException("subagent-acp command must not be empty", nameof(Command));
        }
        AssertPositiveFinite(nameof(DisposeEofGraceMs), DisposeEofGraceMs);
        AssertPositiveFinite(nameof(DisposeGraceMs), DisposeGraceMs);
        return this;
    }

    private static void AssertPositiveFinite(string name, double value)
    {
        if (!double.IsFinite(value) || value <= 0 || value > MaxTimerDelayMs)
        {
            throw new ArgumentException(
                $"subagent-acp: {name} must be a positive finite number no greater than {MaxTimerDelayMs}",
                name);
        }
    }
}

/// <summary>交给 ACP 子进程驱动的一次完整启动规格（上游 <c>subagent-acp/src/run.ts</c> 的 <c>AcpRunSpec</c>）。</summary>
/// <remarks>
/// <b>形状差：上游 <c>startAcpRun(request, spec)</c> 单独收 request，本仓把它作为规格的末字段。</b>
/// 与 <see cref="SdkRunSpec"/> 同一接缝形状，使既有 provider 启动委托不变；真进程驱动见
/// <see cref="AcpSubagentRunDriver.StartAsync"/>。
/// </remarks>
public sealed record AcpRunSpec(
    string Command,
    IReadOnlyList<string> Args,
    string Cwd,
    AcpSubagentPermissionPolicy Permission,
    IReadOnlyDictionary<string, string> Env,
    double DisposeEofGraceMs,
    double DisposeGraceMs,
    Action<Exception, SubagentStopReason>? OnError = null,
    ResolvedSubagentStartRequest? Request = null);

/// <summary>
/// 进程外 ACP 子代理 provider 的装配、能力广告与配置准入（上游
/// <c>subagent-acp/src/index.ts</c> 的 <c>apply</c> / <c>AcpProvider</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>能力广告与执行一致。</b> 四项启动能力全 false：ACP 孩子在独立进程里自带会话与工具，
/// 父端无法兑现 <c>agentOptions</c>/<c>agentPreset</c>/<c>outputSchema</c>/<c>depthLimit</c>，
/// 服务会在 start 之前拒绝需要这些特性的请求；<see cref="InheritsParentContext"/> 为 false。
/// </para>
/// <para>
/// <b>启动前门绝不 spawn。</b> 预取消与失效工作目录都在调用启动接缝之前被拒；后者折叠为
/// <c>initialize/configuration</c> 固定安全诊断，原始异常只走宿主警告槽（槽抛错被吞掉）。
/// </para>
/// </remarks>
public sealed class AcpSubagentProvider : ISubagentProvider
{
    private static readonly SubagentCapabilities NoStartCapabilities = new();

    private readonly AcpSubagentConfig _config;
    private readonly Func<AcpRunSpec, Task<SubagentRun>> _start;
    private readonly Action<Exception>? _logWarn;
    private readonly Func<IReadOnlyDictionary<string, string?>> _parentEnvironment;

    public AcpSubagentProvider(
        AcpSubagentConfig config,
        Func<AcpRunSpec, Task<SubagentRun>>? start = null,
        Action<Exception>? logWarn = null,
        Func<IReadOnlyDictionary<string, string?>>? parentEnvironment = null)
    {
        _config = config.Validate();
        _start = start is null ? AcpSubagentRunDriver.StartAsync : start;
        _logWarn = logWarn;
        _parentEnvironment = parentEnvironment ?? ReadCurrentEnvironment;
    }

    public string Name => _config.ProviderName;

    public SubagentCapabilities Capabilities => NoStartCapabilities;

    public bool InheritsParentContext => false;

    /// <summary>校验配置并按 provider 名注册到当前 fiber；fiber dispose 时自动卸载。</summary>
    public static IEffectHandle Install(
        Context ctx,
        AcpSubagentConfig config,
        Func<AcpRunSpec, Task<SubagentRun>>? start = null,
        Action<Exception>? logWarn = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(config);
        var resolved = config.Validate();
        var runtime = ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)
            ?? throw new InvalidOperationException("subagents runtime is not mounted on this context");
        var provider = new AcpSubagentProvider(
            resolved,
            start is null ? AcpSubagentRunDriver.StartAsync : start,
            logWarn ?? new Action<Exception>(error => ctx.Logger.Log(
                LogLevel.Warning,
                $"subagent-acp \"{resolved.ProviderName}\": child run failed: {error.Message}")));
        return runtime.RegisterProvider(provider);
    }

    public Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("subagent request was aborted before the ACP child started");
        }

        string cwd;
        try
        {
            cwd = AssertUsableCwd("subagent-acp", "child cwd", request.Cwd);
        }
        catch (Exception error)
        {
            try { _logWarn?.Invoke(error); } catch { /* 宿主诊断槽不能替代主失败 */ }
            throw AcpSubagentOutcome.ConfigurationFailure(error);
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

    /// <summary>构造子进程启动规格；环境先脱敏再叠显式条目（上游 <c>scrubbedParentEnv</c> + <c>spec.env</c>）。</summary>
    internal AcpRunSpec BuildSpec(ResolvedSubagentStartRequest request, string cwd)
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

        return new AcpRunSpec(
            _config.Command,
            _config.Args,
            cwd,
            _config.Permission,
            env,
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
