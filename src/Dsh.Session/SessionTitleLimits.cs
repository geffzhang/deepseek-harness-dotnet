namespace Dsh.Session;

/// <summary>会话标题服务的三个显式公开上限（上游 <c>Config</c>）。</summary>
public sealed record SessionTitleLimits(
    double FallbackMaxWords,
    double FallbackMaxBytes,
    double MaxTitleBytes);

/// <summary>校验后可直接传给文本函数的整数预算。</summary>
public readonly record struct SessionTitleBudgets(
    int FallbackMaxWords,
    int FallbackMaxBytes,
    int MaxTitleBytes);

/// <summary>标题服务配置门禁：全为正整数，且 fallback 字节帽不超过接受标题帽。</summary>
public static class SessionTitleConfig
{
    /// <summary>校验配置并给出整数预算；null 配置与分数上限都在进入服务之前拒绝。</summary>
    public static SessionTitleBudgets Validate(SessionTitleLimits? config)
    {
        if (config is null)
            throw new InvalidOperationException("session-title configuration is required");

        RequirePositiveInteger("fallbackMaxWords", config.FallbackMaxWords);
        RequirePositiveInteger("fallbackMaxBytes", config.FallbackMaxBytes);
        RequirePositiveInteger("maxTitleBytes", config.MaxTitleBytes);
        if (config.FallbackMaxBytes > config.MaxTitleBytes)
            throw new ArgumentOutOfRangeException(
                nameof(config), "session-title: fallbackMaxBytes must not exceed maxTitleBytes");

        return new SessionTitleBudgets(
            (int)config.FallbackMaxWords,
            (int)config.FallbackMaxBytes,
            (int)config.MaxTitleBytes);
    }

    private static void RequirePositiveInteger(string name, double value)
    {
        if (!double.IsFinite(value) || value <= 0 || Math.Floor(value) != value)
            throw new ArgumentOutOfRangeException(name, value, $"session-title: {name} must be a positive integer");
    }
}
