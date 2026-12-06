namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Session;

/// <summary>Runtime events for the lifetime of a subagent run.</summary>
public static class SubagentLifecycleEventNames
{
    /// <summary>A provider is resolvable; a synchronous listener may reject its registration.</summary>
    public const string ProviderAdded = "subagent/provider-added";

    /// <summary>A provider name was removed. Published runs remain independently owned.</summary>
    public const string ProviderRemoved = "subagent/provider-removed";

    /// <summary>A run was published.</summary>
    public const string Start = "subagent/start";

    /// <summary>A run finished and its resources were cleaned up.</summary>
    public const string End = "subagent/end";
}

/// <summary>Identity and provider information for a published subagent run.</summary>
public sealed record SubagentRunInfo(
    Guid RunId,
    string Provider,
    SessionId ChildId,
    bool Local);

/// <summary>Terminal information for a subagent run.</summary>
public sealed record SubagentRunEndInfo(
    Guid RunId,
    string Provider,
    SessionId ChildId,
    bool Local,
    SubagentStopReason StopReason,
    IReadOnlyList<ContentBlock>? Output);
