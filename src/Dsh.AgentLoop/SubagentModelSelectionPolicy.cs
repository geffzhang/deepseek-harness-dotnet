namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Schema;
using Dsh.Session;
using Dsh.Session.Projection;

internal sealed class SubagentModelSelectionPolicy : ProjectionUnit, IConfigSchema
{
    private const string EventType = "subagent/model-selection-policy";
    internal static SubagentModelSelectionPolicy Instance { get; } = new();
    public override string Key => "subagentModelSelectionPolicy";
    public override int StateVersion => 1;
    public override IConfigSchema StateSchema => this;
    public override JsonNode? Init(SessionHeader header, SessionLogOffset inheritedEventCount) => null;

    public override JsonNode? Apply(JsonNode? state, SessionEvent sessionEvent)
    {
        if (state != null || sessionEvent is not UnknownSessionEvent { EventType: EventType } evt) return state;
        var models = (JsonNodes.To(evt.Data) as JsonObject)?["allowedModels"];
        _ = Decode(models);
        return models;
    }

    ConfigValidationResult IConfigSchema.Validate(object? value)
    {
        if (value == null) return ConfigValidationResult.Ok(null);
        try
        {
            _ = Decode(value as JsonNode);
            return ConfigValidationResult.Ok(value);
        }
        catch (InvalidOperationException error)
        {
            return ConfigValidationResult.Invalid(new ConfigIssue(error.Message));
        }
    }

    internal SubagentRouteDefaults[]? Select(Context ctx, SessionProjectionRegistry projections, Session session,
        IReadOnlyList<SubagentRouteDefaults>? freshRoutes) =>
        Select(ctx, projections, session, () => freshRoutes);

    /// <summary>在真正需要为全新顶层会话采样时才调用 <paramref name="sampleFresh"/>。</summary>
    internal SubagentRouteDefaults[]? Select(Context ctx, SessionProjectionRegistry projections, Session session,
        Func<IReadOnlyList<SubagentRouteDefaults>?> sampleFresh)
    {
        SubagentRouteDefaults[]? Read(Session target)
        {
            if (!projections.TryGetState(target, Key, out var state))
                throw new InvalidOperationException($"session projection {Key} is not registered");
            return state == null ? null : Decode(state);
        }

        if (Read(session) is { } recorded) return recorded;
        IReadOnlyList<SubagentRouteDefaults>? selected = null;
        if (session.Header.IsSubagentOrigin)
        {
            if (session.Header.ParentSession is not { } parentId) return null;
            var sessions = ctx.Get<SessionStore>(SessionStore.ServiceName, strict: false)
                ?? throw new InvalidOperationException("tool-subagent: child model-selection inheritance requires the Session registry");
            if (sessions.Get(parentId) is { } parent) selected = Read(parent);
        }
        else if (session.FirstLiveSeq.Value == 0 && session.EventAt(new(0)) is not SessionEndSeedEvent)
        {
            var fresh = sampleFresh();
            if (fresh is { Count: 0 })
                throw new InvalidOperationException("enabled subagent model selection requires at least one allowed model");
            selected = fresh;
        }
        if (selected == null) return null;
        var models = new JsonArray();
        foreach (var route in selected)
            models.Add((JsonNode)new JsonObject { ["provider"] = route?.Provider, ["model"] = route?.Model });
        var routes = Decode(models);
        session.Append(new UnknownSessionEvent(EventType, JsonNodes.From(new JsonObject { ["allowedModels"] = models })));
        return routes;
    }

    internal static SubagentRouteDefaults[] Decode(JsonNode? node)
    {
        if (node is not JsonArray models || models.Count == 0)
            throw new InvalidOperationException($"{EventType} requires at least one route");
        var seen = new HashSet<SubagentRouteDefaults>();
        var routes = new List<SubagentRouteDefaults>(models.Count);
        foreach (var item in models)
        {
            if (item is not JsonObject { Count: 2 } entry ||
                entry["provider"] is not JsonValue p || !p.TryGetValue<string>(out var provider) || string.IsNullOrEmpty(provider) ||
                entry["model"] is not JsonValue m || !m.TryGetValue<string>(out var model) || string.IsNullOrEmpty(model))
                throw new InvalidOperationException("subagent model selection requires non-empty provider and model ids");
            var route = new SubagentRouteDefaults(provider, model);
            if (!seen.Add(route)) throw new InvalidOperationException($"subagent model selection repeats route \"{provider}/{model}\"");
            routes.Add(route);
        }
        return routes.ToArray();
    }
}
