namespace Dsh.Tools;

/// <summary>一种受支持的交互式 shell 方言（上游 <c>ShellDialect = 'bash' | 'pwsh'</c>）。</summary>
public enum TerminalShellDialect
{
    /// <summary>Bash 方言。</summary>
    Bash,

    /// <summary>PowerShell 方言。</summary>
    Pwsh,
}

/// <summary>
/// 本地 PTY 后端的配置（上游 <c>terminal-bash/src/config.ts</c> 的 <c>Config</c>）。
/// </summary>
/// <remarks>
/// <b>⚠️ 数值字段用 <see cref="double"/>? 而不是 <see langword="int"/>。</b> 上游是 JS
/// <c>number</c>，判据要钉「<c>rows: 1.5</c> 被拒」——如果字段是 <see langword="int"/>，
/// 小数在构造时就丢了，那条判据无从写。<see langword="null"/> 对应上游的
/// <c>undefined</c>：Schemastery 没填的字段在 <c>Object.entries</c> 遍历里被跳过
/// （<c>typeof undefined !== 'number'</c>）。
/// </remarks>
public sealed record TerminalBashConfig
{
    /// <summary>后端注册类型（默认 <c>shell</c>）。</summary>
    public string? BackendType { get; init; }

    /// <summary>交互式 shell 方言（默认 <see cref="TerminalShellDialect.Bash"/>）。</summary>
    public TerminalShellDialect? ShellDialect { get; init; }

    /// <summary>shell 可执行路径（按方言解析）。</summary>
    public string? ShellPath { get; init; }

    /// <summary>shell 参数（按方言解析）。</summary>
    public IReadOnlyList<string>? ShellArgs { get; init; }

    /// <summary>终端行数。</summary>
    public double? Rows { get; init; }

    /// <summary>终端列数。</summary>
    public double? Cols { get; init; }

    /// <summary>最大保留逻辑行数。</summary>
    public double? ScrollbackLines { get; init; }

    /// <summary>最大保留 UTF-8 字节数。</summary>
    public double? ScrollbackMaxBytes { get; init; }

    /// <summary>一次读取/结算视口返回的最大字节数。</summary>
    public double? MaxReadBytes { get; init; }

    /// <summary>就绪轮询间隔。</summary>
    public double? PollIntervalMs { get; init; }

    /// <summary>Linux 精确内核探测前的延迟。</summary>
    public double? ExactProbeAfterMs { get; init; }

    /// <summary>判定 <c>inferred_idle</c> 的静默时长。</summary>
    public double? IdleSilenceMs { get; init; }

    /// <summary>见到 prompt 标记后、shell 回到前台前的额外等待。</summary>
    public double? HandoffGraceMs { get; init; }

    /// <summary>见到 prompt 标记但可打印尾巴未到时的额外等待；0 表示不延长。</summary>
    public double? PromptTailGraceMs { get; init; }

    /// <summary>一次 send 与完整启动序列的绝对上界。</summary>
    public double? TimeoutMs { get; init; }

    /// <summary>拆除升级到 SIGKILL 前的宽限。</summary>
    public double? DisposeGraceMs { get; init; }
}

/// <summary>终端 bash 配置的方言默认值与校验（上游 <c>config.ts</c>）。</summary>
/// <remarks>
/// <b>⚠️ 为什么 <see cref="Resolve"/> 把可执行路径解析做成注入缝。</b> 上游用
/// <c>resolvePwshPath()</c>（来自 <c>dsh-pwsh-local</c>）找本机 PowerShell 可执行文件；
/// 本仓没有那个包也不 spawn PowerShell，伪造一个路径只会让上层去 spawn 一个不存在的东西
/// （与 §504 的 <c>execPath</c> 同型）。默认缝抛 <see cref="NotSupportedException"/> 是诚实表达；
/// 方言解析、空串当未设、参数默认值这些**纯逻辑**照常可判。
/// </remarks>
public static class TerminalBashConfigRules
{
    /// <summary>Bash 方言默认可执行文件。</summary>
    public const string DefaultBashShell = "/bin/bash";

    /// <summary>Bash 方言默认参数（交互式、不读 profile）。</summary>
    public static readonly IReadOnlyList<string> DefaultBashArgs = ["--noprofile", "--norc", "-i"];

    /// <summary>PowerShell 方言默认参数（交互式宿主、不读 profile）。</summary>
    public static readonly IReadOnlyList<string> DefaultPwshArgs = ["-NoLogo", "-NoProfile"];

    /// <summary>JS <c>Number.isSafeInteger</c> 的等价：整数且绝对值不超过 2^53−1。</summary>
    private const double MaxSafeInteger = 9007199254740991d;

    /// <summary>
    /// 解析按方言生效的 shell 可执行路径与参数；空串与未设都选方言默认值。
    /// </summary>
    /// <param name="config">Schemastery 已填默认值的配置。</param>
    /// <param name="resolvePwshPath">
    /// PowerShell 可执行路径解析器。仅在方言为 <see cref="TerminalShellDialect.Pwsh"/>
    /// 且调用方没给显式 <see cref="TerminalBashConfig.ShellPath"/> 时调用。
    /// </param>
    /// <returns>shell 规格已补全的配置。</returns>
    /// <remarks>
    /// <b>⚠️ 空串当未设，不是只当 <see langword="null"/>。</b> Schemastery 把缺席的可选数组
    /// materialize 成空数组；若解析时把 <c>[]</c> 当「显式给了空参数」，真实 bash spawn 会
    /// **非交互启动、拿不到受控 prompt**，而调用方毫无察觉。
    /// </remarks>
    public static TerminalBashConfig Resolve(
        TerminalBashConfig config,
        Func<string>? resolvePwshPath = null)
    {
        var dialect = config.ShellDialect ?? TerminalShellDialect.Bash;
        var isPwsh = dialect == TerminalShellDialect.Pwsh;

        string shellPath;
        if (!string.IsNullOrEmpty(config.ShellPath))
        {
            shellPath = config.ShellPath;
        }
        else if (isPwsh)
        {
            shellPath = (resolvePwshPath ?? ThrowNoPwshResolver)();
        }
        else
        {
            shellPath = DefaultBashShell;
        }

        IReadOnlyList<string> shellArgs;
        if (config.ShellArgs is { Count: > 0 })
        {
            shellArgs = config.ShellArgs;
        }
        else
        {
            shellArgs = isPwsh ? DefaultPwshArgs : DefaultBashArgs;
        }

        return config with
        {
            ShellDialect = dialect,
            ShellPath = shellPath,
            ShellArgs = shellArgs,
        };
    }

    /// <summary>
    /// 断言每个生效的数值字段都是正整数安全整数（<c>promptTailGraceMs</c> 例外：0 合法），
    /// 且各上界互相兼容。
    /// </summary>
    /// <param name="config">已解析的配置。</param>
    /// <exception cref="ArgumentException">任一字段不合法。</exception>
    /// <remarks>
    /// <b>⚠️ 检查顺序是契约。</b> 上游按
    /// <c>backendType → shellPath → 各数值字段 → promptTailGraceMs → maxReadBytes →
    /// handoffGraceMs → promptTailGraceMs</c> 的顺序抛；一次给出多个错时命中哪条由顺序决定。
    /// 数值字段的遍历顺序照 <c>Object.entries</c> 的声明顺序（record 的属性顺序）。
    /// </remarks>
    public static void Validate(TerminalBashConfig config)
    {
        if (string.IsNullOrEmpty(config.BackendType))
        {
            throw new ArgumentException("terminal-bash: backendType must be non-empty");
        }

        if (string.IsNullOrEmpty(config.ShellPath))
        {
            throw new ArgumentException("terminal-bash: shellPath must be non-empty");
        }

        foreach (var (name, value) in NumericFields(config))
        {
            if (name == "promptTailGraceMs")
            {
                continue;
            }

            if (value.HasValue && !IsPositiveSafeInteger(value.Value))
            {
                throw new ArgumentException($"terminal-bash: {name} must be a positive safe integer");
            }
        }

        var tailGrace = config.PromptTailGraceMs;
        if (tailGrace.HasValue && (!IsSafeInteger(tailGrace.Value) || tailGrace.Value < 0))
        {
            throw new ArgumentException("terminal-bash: promptTailGraceMs must be a non-negative safe integer");
        }

        if (config.MaxReadBytes > config.ScrollbackMaxBytes)
        {
            throw new ArgumentException("terminal-bash: maxReadBytes must not exceed scrollbackMaxBytes");
        }

        if (config.HandoffGraceMs < config.PollIntervalMs)
        {
            throw new ArgumentException(
                "terminal-bash: handoffGraceMs must be at least pollIntervalMs so one readiness poll runs inside the grace window");
        }

        if (tailGrace != 0 && tailGrace < config.PollIntervalMs)
        {
            throw new ArgumentException(
                "terminal-bash: promptTailGraceMs must be zero or at least pollIntervalMs so a nonzero tolerance contains one readiness poll");
        }
    }

    private static IEnumerable<(string Name, double? Value)> NumericFields(TerminalBashConfig c)
    {
        // ⚠️ 名字用 JS 的小写字面量，不用 nameof —— 报错文案必须逐字抄上游的
        // `terminal-bash: rows must be ...`，PascalCase 的 "Rows" 会分叉。
        // 顺序照上游 Config 的 Object.entries（声明顺序），不是字母序。
        yield return ("rows", c.Rows);
        yield return ("cols", c.Cols);
        yield return ("scrollbackLines", c.ScrollbackLines);
        yield return ("scrollbackMaxBytes", c.ScrollbackMaxBytes);
        yield return ("maxReadBytes", c.MaxReadBytes);
        yield return ("pollIntervalMs", c.PollIntervalMs);
        yield return ("exactProbeAfterMs", c.ExactProbeAfterMs);
        yield return ("idleSilenceMs", c.IdleSilenceMs);
        yield return ("handoffGraceMs", c.HandoffGraceMs);
        yield return ("promptTailGraceMs", c.PromptTailGraceMs);
        yield return ("timeoutMs", c.TimeoutMs);
        yield return ("disposeGraceMs", c.DisposeGraceMs);
    }

    private static bool IsSafeInteger(double value) =>
        double.IsFinite(value)
        && value == Math.Floor(value)
        && Math.Abs(value) <= MaxSafeInteger;

    private static bool IsPositiveSafeInteger(double value) => value > 0 && IsSafeInteger(value);

    private static string ThrowNoPwshResolver() =>
        throw new NotSupportedException(
            "terminal-bash: PowerShell executable resolution must be supplied by the host (no dsh-pwsh-local in this port)");
}
