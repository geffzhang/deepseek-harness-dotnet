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

    /// <summary>
    /// Appends one version 0 local continuable child catalog entry
    /// （对齐上游 <c>establishCatalogChild</c>：使用子会话头的创建时刻，<c>label</c> 必填）。
    /// </summary>
    public static void EstablishChild(
        Session parent,
        SessionHeader childHeader,
        string label)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(childHeader);
        ArgumentNullException.ThrowIfNull(label);

        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["version"] = 0,
            ["childId"] = childHeader.Id.Value,
            ["childCreatedAt"] = childHeader.CreatedAt,
            ["mode"] = "continuable",
            ["label"] = label,
        };
        parent.Append(new UnknownSessionEvent(EventType, payload));
    }
}
