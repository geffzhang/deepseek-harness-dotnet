namespace Dsh.AgentLoop;

using Dsh.Cordis;
using Dsh.Tools;

/// <summary>
/// Codex 外部子代理 provider 的部署配置（上游 <c>subagent-codex/src/index.ts</c> 的
/// <c>Config</c> / <c>ResolvedConfig</c>）。
/// </summary>
/// <remarks>
/// <b>形状差：</b>上游由 <c>createRequire(import.meta.url).resolve('@openai/codex/package.json')</c>
/// 固定出包内绝对 wrapper 路径；本仓用 <see cref="Command"/> + <see cref="Args"/> 交给部署方
/// 指定官方 app-server 入口（默认 <c>codex app-server --stdio</c>），从而既能接真实安装，
/// 也能在判据里接脚本化真子进程。
/// </remarks>
public sealed record CodexSubagentConfig
{
    public const string DefaultProviderName = "codex";
    public const string DefaultCommand = "codex";
    public static readonly IReadOnlyList<string> DefaultArgs = ["app-server", "--stdio"];
    public const double DefaultDisposeGraceMs = 3_000;
    /// <summary>Node <c>setTimeout</c> 的最大有界延时；上游 <c>MAX_TIMER_DELAY_MS</c>。</summary>
    public const double MaxTimerDelayMs = 2_147_483_647;

    public string ProviderName { get; init; } = DefaultProviderName;
    public string Command { get; init; } = DefaultCommand;
    public IReadOnlyList<string> Args { get; init; } = DefaultArgs;
    public string? Model { get; init; }
    public CodexSubagentPermissionMode PermissionMode { get; init; } = CodexSubagentPermissionMode.Never;
    public IReadOnlyDictionary<string, string> Env { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
    public double DisposeEofGraceMs { get; init; } = DefaultDisposeGraceMs;
    public double DisposeGraceMs { get; init; } = DefaultDisposeGraceMs;

    /// <summary>加载期校验，返回可直接交给 provider 的配置。</summary>
    public CodexSubagentConfig Validate()
    {
        if (string.IsNullOrWhiteSpace(ProviderName))
        {
            throw new ArgumentException("subagent-codex providerName must not be empty", nameof(ProviderName));
        }
        if (string.IsNullOrWhiteSpace(Command))
        {
            throw new ArgumentException("subagent-codex command must not be empty", nameof(Command));
        }
        if (Model is not null && Model.Length == 0)
        {
            throw new ArgumentException("subagent-codex model must not be empty", nameof(Model));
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
                $"subagent-codex: {name} must be a positive finite number no greater than {MaxTimerDelayMs}",
                name);
        }
    }
}

/// <summary>交给 Codex app-server 子进程驱动的一次完整启动规格（上游 <c>CodexRunSpec</c>）。</summary>
public sealed record CodexRunSpec(
    string Command,
    IReadOnlyList<string> Args,
    string Cwd,
    string? Model,
    CodexSubagentPermissionMode PermissionMode,
    IReadOnlyDictionary<string, string> Env,
    double DisposeEofGraceMs,
    double DisposeGraceMs,
    Action<Exception, SubagentStopReason>? OnError = null,
    ResolvedSubagentStartRequest? Request = null);

/// <summary>
/// 进程外 Codex 子代理 provider 的装配、能力广告与配置准入（上游
/// <c>subagent-codex/src/index.ts</c> 的 <c>apply</c> / <c>CodexProvider</c>）。
/// </summary>
public sealed class CodexSubagentProvider : ISubagentProvider
{
    private static readonly SubagentCapabilities NoStartCapabilities = new();

    private readonly CodexSubagentConfig _config;
    private readonly Func<CodexRunSpec, Task<SubagentRun>> _start;
    private readonly Action<Exception>? _logWarn;
    private readonly Func<IReadOnlyDictionary<string, string?>> _parentEnvironment;

    public CodexSubagentProvider(
        CodexSubagentConfig config,
        Func<CodexRunSpec, Task<SubagentRun>>? start = null,
        Action<Exception>? logWarn = null,
        Func<IReadOnlyDictionary<string, string?>>? parentEnvironment = null)
    {
        _config = config.Validate();
        _start = start is null ? CodexSubagentRunDriver.StartAsync : start;
        _logWarn = logWarn;
        _parentEnvironment = parentEnvironment ?? ReadCurrentEnvironment;
    }

    public string Name => _config.ProviderName;

    public SubagentCapabilities Capabilities => NoStartCapabilities;

    public bool InheritsParentContext => false;

    /// <summary>校验配置并按 provider 名注册到当前 fiber；fiber dispose 时自动卸载。</summary>
    public static IEffectHandle Install(
        Context ctx,
        CodexSubagentConfig config,
        Func<CodexRunSpec, Task<SubagentRun>>? start = null,
        Action<Exception>? logWarn = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(config);
        var resolved = config.Validate();
        var runtime = ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)
            ?? throw new InvalidOperationException("subagents runtime is not mounted on this context");
        var provider = new CodexSubagentProvider(
            resolved,
            start is null ? CodexSubagentRunDriver.StartAsync : start,
            logWarn ?? new Action<Exception>(error => ctx.Logger.Log(
                LogLevel.Warning,
                $"subagent-codex \"{resolved.ProviderName}\": child run failed: {error.Message}")));
        return runtime.RegisterProvider(provider);
    }

    public Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("subagent request was aborted before the Codex app-server started");
        }

        string cwd;
        try
        {
            cwd = AssertUsableCwd("subagent-codex", "child cwd", request.Cwd);
        }
        catch (Exception error)
        {
            try { _logWarn?.Invoke(error); } catch { /* 宿主诊断槽不能替代主失败 */ }
            throw CodexSubagentOutcome.ConfigurationFailure(error);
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
    internal CodexRunSpec BuildSpec(ResolvedSubagentStartRequest request, string cwd)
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

        return new CodexRunSpec(
            _config.Command,
            _config.Args,
            cwd,
            _config.Model,
            _config.PermissionMode,
            env,
            _config.DisposeEofGraceMs,
            _config.DisposeGraceMs,
            (error, _) =>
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
