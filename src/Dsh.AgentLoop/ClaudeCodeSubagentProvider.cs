namespace Dsh.AgentLoop;

using Dsh.Cordis;
using Dsh.Tools;

/// <summary>
/// Claude Code 外部子代理 provider 的部署配置（上游 <c>subagent-claude-code/src/index.ts</c> 的
/// <c>Config</c> / <c>ResolvedConfig</c>）。
/// </summary>
/// <remarks>
/// <b>形状差：</b>上游由官方 Agent SDK 的 <c>query()</c> 解析包内真实 CLI，本仓直接驱动真
/// <c>claude</c> CLI 的 <c>stream-json</c> 协议；<see cref="Command"/> 由部署方指定（默认读取
/// <c>DSH_CLAUDE_BIN</c>，否则取 PATH 上的 <c>claude</c>）。
/// </remarks>
public sealed record ClaudeCodeSubagentConfig
{
    public const string DefaultProviderName = "claude-code";
    public const double DefaultDisposeGraceMs = 3_000;
    /// <summary>Node <c>setTimeout</c> 的最大有界延时；上游 <c>MAX_TIMER_DELAY_MS</c>。</summary>
    public const double MaxTimerDelayMs = 2_147_483_647;

    public string ProviderName { get; init; } = DefaultProviderName;
    public string Command { get; init; } = "claude";
    /// <summary>附加到 CLI 固定参数之后的部署参数（默认空；判据可指向脚本化 CLI fixture）。</summary>
    public IReadOnlyList<string> Args { get; init; } = [];
    public string? Model { get; init; }
    public ClaudeCodeSubagentPermissionMode PermissionMode { get; init; } =
        ClaudeCodeSubagentPermissionMode.DontAsk;
    public IReadOnlyDictionary<string, string> Env { get; init; } =
        new Dictionary<string, string>(StringComparer.Ordinal);
    public double DisposeEofGraceMs { get; init; } = DefaultDisposeGraceMs;
    public double DisposeGraceMs { get; init; } = DefaultDisposeGraceMs;

    /// <summary>加载期校验，返回可直接交给 provider 的配置。</summary>
    public ClaudeCodeSubagentConfig Validate()
    {
        if (string.IsNullOrWhiteSpace(ProviderName))
        {
            throw new ArgumentException("subagent-claude-code providerName must not be empty", nameof(ProviderName));
        }
        if (string.IsNullOrWhiteSpace(Command))
        {
            throw new ArgumentException("subagent-claude-code command must not be empty", nameof(Command));
        }
        if (Model is not null && Model.Length == 0)
        {
            throw new ArgumentException("subagent-claude-code model must not be empty", nameof(Model));
        }
        if (!ClaudeCodeSubagentOutcome.PermissionModes.Contains(PermissionMode))
        {
            throw new ArgumentOutOfRangeException(nameof(PermissionMode));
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
                $"subagent-claude-code: {name} must be a positive finite number no greater than {MaxTimerDelayMs}",
                name);
        }
    }
}

/// <summary>交给 Claude Code 真子进程驱动的一次完整启动规格（上游 <c>ClaudeCodeRunSpec</c>）。</summary>
public sealed record ClaudeRunSpec(
    string Command,
    IReadOnlyList<string> Args,
    string Cwd,
    string? Model,
    ClaudeCodeSubagentPermissionMode PermissionMode,
    IReadOnlyDictionary<string, string> Env,
    double DisposeEofGraceMs,
    double DisposeGraceMs,
    Action<Exception, SubagentStopReason>? OnError = null,
    ResolvedSubagentStartRequest? Request = null);

/// <summary>
/// 进程外 Claude Code 子代理 provider 的装配、能力广告与配置准入（上游
/// <c>subagent-claude-code/src/index.ts</c> 的 <c>apply</c> / <c>ClaudeCodeProvider</c>）。
/// </summary>
public sealed class ClaudeCodeSubagentProvider : ISubagentProvider
{
    private static readonly SubagentCapabilities NoStartCapabilities = new();

    private readonly ClaudeCodeSubagentConfig _config;
    private readonly Func<ClaudeRunSpec, Task<SubagentRun>> _start;
    private readonly Action<Exception>? _logWarn;
    private readonly Func<IReadOnlyDictionary<string, string?>> _parentEnvironment;

    public ClaudeCodeSubagentProvider(
        ClaudeCodeSubagentConfig config,
        Func<ClaudeRunSpec, Task<SubagentRun>>? start = null,
        Action<Exception>? logWarn = null,
        Func<IReadOnlyDictionary<string, string?>>? parentEnvironment = null)
    {
        _config = config.Validate();
        _start = start is null ? ClaudeCodeSubagentRunDriver.StartAsync : start;
        _logWarn = logWarn;
        _parentEnvironment = parentEnvironment ?? ReadCurrentEnvironment;
    }

    public string Name => _config.ProviderName;

    public SubagentCapabilities Capabilities => NoStartCapabilities;

    public bool InheritsParentContext => false;

    /// <summary>校验配置并按 provider 名注册到当前 fiber；fiber dispose 时自动卸载。</summary>
    public static IEffectHandle Install(
        Context ctx,
        ClaudeCodeSubagentConfig config,
        Func<ClaudeRunSpec, Task<SubagentRun>>? start = null,
        Action<Exception>? logWarn = null)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(config);
        var resolved = config.Validate();
        var runtime = ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)
            ?? throw new InvalidOperationException("subagents runtime is not mounted on this context");
        var provider = new ClaudeCodeSubagentProvider(
            resolved,
            start is null ? ClaudeCodeSubagentRunDriver.StartAsync : start,
            logWarn ?? new Action<Exception>(error => ctx.Logger.Log(
                LogLevel.Warning,
                $"subagent-claude-code \"{resolved.ProviderName}\": child run failed: {error.Message}")));
        return runtime.RegisterProvider(provider);
    }

    public Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        // 上游 textTask 在 abort 检查之前执行；保持同一顺序，非法任务不因预取消被掩盖。
        ClaudeCodeSubagentOutcome.TextTask(request.Prompt);
        if (request.CancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("subagent-claude-code: request was aborted before SDK startup");
        }

        string cwd;
        try
        {
            cwd = AssertUsableCwd("subagent-claude-code", "child cwd", request.Cwd);
        }
        catch (Exception error)
        {
            if (request.CancellationToken.IsCancellationRequested)
            {
                throw new InvalidOperationException("subagent-claude-code: request was aborted before SDK startup");
            }
            try { _logWarn?.Invoke(error); } catch { /* 宿主诊断槽不能替代主失败 */ }
            throw ClaudeCodeSubagentOutcome.StartupFailure(error);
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
    internal ClaudeRunSpec BuildSpec(ResolvedSubagentStartRequest request, string cwd)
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

        return new ClaudeRunSpec(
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
