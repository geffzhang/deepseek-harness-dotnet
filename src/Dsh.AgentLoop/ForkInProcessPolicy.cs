namespace Dsh.AgentLoop;

using Dsh.Session;

/// <summary>进程内 fork subagent 后端的纯规则。</summary>
public static class ForkInProcessPolicy
{
    /// <summary>缺省注册名。</summary>
    public const string DefaultProviderName = "fork";

    /// <summary>fork 后端支持 agent options、结构化输出与深度限制，但不允许独立 preset。</summary>
    public static SubagentCapabilities Capabilities => new(
        SupportsAgentOptions: true,
        SupportsOutputSchema: true,
        SupportsDepthLimit: true)
    {
        SupportsAgentPreset = false,
    };

    /// <summary>fork 子代理带着父会话的完整回合前缀。</summary>
    public const bool InheritsParentContext = true;

    /// <summary>单独构造后端时使用的注册名。</summary>
    public static string ResolveProviderName(string? providerName) => providerName ?? DefaultProviderName;

    /// <summary>
    /// 以最后一条 <c>turn/end</c> 为界取连续前缀；进行中的回合不能作为子会话种子。
    /// </summary>
    public static IReadOnlyList<SessionEvent> CompletedTurnPrefix(IReadOnlyList<SessionEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        var lastEnd = events.LastOrDefault(item => item.Type == SessionEventTypes.TurnEnd);
        if (lastEnd is null) return [];
        return events.Take(checked((int)lastEnd.Seq.Value + 1)).ToArray();
    }
}
