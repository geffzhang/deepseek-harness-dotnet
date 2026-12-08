namespace Dsh.Infra;

/// <summary>bash-local 的模型友好环境与可运行预算门禁。</summary>
public static class BashLocalConfigRules
{
    /// <summary>禁颜色、禁分页器、禁交互终端；先并入 spawn env，调用方自己的条目仍可覆盖。</summary>
    public static IReadOnlyDictionary<string, string> EnvOverrides { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["NO_COLOR"] = "1",
            ["TERM"] = "dumb",
            ["PAGER"] = "cat",
            ["GIT_PAGER"] = "cat",
        };

    /// <summary>schemastery 默认值；cwd 由宿主给，不属于本纯规则。</summary>
    public static BashLocalConfig Defaults { get; } = new(
        TimeoutMs: 120_000,
        MaxTimeoutMs: 600_000,
        MaxOutputBytes: 64_000,
        MaxSpillBytes: 64 * 1024 * 1024,
        GraceMs: 3_000);

    /// <summary>拒绝存得下但跑不了的预算；字段名必须出现在错误里。</summary>
    public static void AssertServiceable(BashLocalConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        RequirePositiveFinite("timeoutMs", config.TimeoutMs);
        RequirePositiveFinite("maxTimeoutMs", config.MaxTimeoutMs);
        RequirePositiveFinite("maxOutputBytes", config.MaxOutputBytes);
        RequirePositiveFinite("maxSpillBytes", config.MaxSpillBytes);
        RequirePositiveFinite("graceMs", config.GraceMs);
        if (config.GraceMs > Timeouts.MaxTimerDelayMs)
        {
            throw new ArgumentException(
                $"bash-local: graceMs must be no greater than {Timeouts.MaxTimerDelayMs}");
        }
    }

    private static void RequirePositiveFinite(string name, double value)
    {
        if (!double.IsFinite(value) || value <= 0)
            throw new ArgumentException($"bash-local: {name} must be a positive finite number");
    }
}

/// <summary>bash-local 的 live 预算。</summary>
public sealed record BashLocalConfig(
    double TimeoutMs,
    double MaxTimeoutMs,
    double MaxOutputBytes,
    double MaxSpillBytes,
    double GraceMs);
