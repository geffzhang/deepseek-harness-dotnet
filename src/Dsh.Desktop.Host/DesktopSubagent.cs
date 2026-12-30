namespace Dsh.Desktop.Host;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;

internal static class DesktopSubagent
{
    internal const string Name = "desktop-subagent";

    internal static Effect Apply(Context ctx, object? config)
    {
        if (JsonNodes.To(config) is not JsonObject fields)
            throw new InvalidOperationException($"{Name}: expected a configuration object");
        var provider = RequiredId(fields, "provider");
        var routes = ReadSelection(fields);
        ctx.On(AgentEventNames.Created, args =>
        {
            if (args is [AgentCreatedPayload created])
            {
                var scope = created.Agent.Ctx;
                // N037 设置 UI 热切换：当前选中的 preset 决定新建 agent 的委派 provider／model，
                // 没有选中 preset 时沿用 desktop-subagent 的静态配置，既有行为不变。
                var active = ctx.Get<DesktopSubagentSettingsController>(
                    DesktopSubagentSettingsController.ServiceName, strict: false)?.Snapshot().ActivePreset;
                var effectiveProvider = active?.ProviderName ?? provider;
                var effectiveRoutes = active?.Model is { } model
                    ? [new SubagentRouteDefaults(effectiveProvider, model)]
                    : routes;
                scope.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!
                    .FollowSessionDelegationProvider(scope, effectiveProvider, effectiveRoutes);
            }
            return null;
        }, prepend: true);
        return Effect.None.Instance;
    }

    private static IReadOnlyList<SubagentRouteDefaults>? ReadSelection(JsonObject fields)
    {
        if (!fields.ContainsKey("modelSelection")) return null;
        if (fields["modelSelection"] is not JsonObject settings)
            throw new InvalidOperationException($"{Name}: expected modelSelection to be an object");
        var enabled = false;
        if (settings.ContainsKey("enabled") &&
            (settings["enabled"] is not JsonValue flag || !flag.TryGetValue(out enabled)))
            throw new InvalidOperationException($"{Name}: expected modelSelection.enabled to be a boolean");
        if (!enabled) return null;
        if (settings["allowedModels"] is not JsonArray { Count: > 0 } entries)
            throw new InvalidOperationException($"{Name}: enabled model selection requires allowedModels");
        var routes = new List<SubagentRouteDefaults>();
        var seen = new HashSet<SubagentRouteDefaults>();
        foreach (var entry in entries)
        {
            if (entry is not JsonObject route)
                throw new InvalidOperationException($"{Name}: expected an allowedModels route object");
            var value = new SubagentRouteDefaults(RequiredId(route, "provider"), RequiredId(route, "model"));
            if (!seen.Add(value)) throw new InvalidOperationException($"{Name}: duplicate allowed model {value}");
            routes.Add(value);
        }
        return routes;
    }

    private static string RequiredId(JsonObject fields, string key) =>
        fields[key] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text)
            ? text : throw new InvalidOperationException($"{Name}: expected nonempty '{key}'");
}
