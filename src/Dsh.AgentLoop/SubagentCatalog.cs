namespace Dsh.AgentLoop;

using Dsh.Session;

/// <summary>Persists external child membership in the parent session catalog.</summary>
public static class SubagentCatalog
{
    /// <summary>The catalog event type shared with the upstream runtime.</summary>
    public const string EventType = "subagent/catalog";

    /// <summary>Appends one version 2 external child catalog entry.</summary>
    public static void EstablishExternal(
        Session parent,
        SessionId childId,
        string? label,
        long createdAt)
    {
        ArgumentNullException.ThrowIfNull(parent);
        if (string.IsNullOrWhiteSpace(childId.Value))
        {
            throw new ArgumentException("external subagent id must not be empty", nameof(childId));
        }

        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["version"] = 2,
            ["childId"] = childId.Value,
            ["childCreatedAt"] = createdAt,
            ["mode"] = "external",
        };
        if (label is not null)
        {
            payload["label"] = label;
        }

        parent.Append(new UnknownSessionEvent(EventType, payload));
    }
}
