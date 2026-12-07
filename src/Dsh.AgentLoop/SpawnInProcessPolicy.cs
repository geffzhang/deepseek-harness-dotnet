namespace Dsh.AgentLoop;

/// <summary>进程内 spawn subagent 后端的纯规则。</summary>
public static class SpawnInProcessPolicy
{
    /// <summary>缺省注册名。</summary>
    public const string DefaultProviderName = "spawn";

    /// <summary>spawn 后端支持全部启动期能力，包括独立 preset。</summary>
    public static SubagentCapabilities Capabilities => new(
        SupportsAgentOptions: true,
        SupportsOutputSchema: true,
        SupportsDepthLimit: true)
    {
        SupportsAgentPreset = true,
    };

    /// <summary>spawn 子代理从不继承父会话。</summary>
    public const bool InheritsParentContext = false;

    /// <summary>单独构造后端时使用的注册名。</summary>
    public static string ResolveProviderName(string? providerName) => providerName ?? DefaultProviderName;

    /// <summary>spawn 子代理从空会话开始，continuation 不注入父日志种子。</summary>
    public static bool HasContinuationSeed => false;
}
