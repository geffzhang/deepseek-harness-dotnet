namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// 全局命名的 <c>list_agents</c> 工具：对 <see cref="ISubagentCatalogQuery"/> 的
/// continuable 投影（对齐上游 <c>packages/subagent/tool-subagent-control/src/list-agents.ts</c>）。
/// </summary>
/// <remarks>
/// 与 <see cref="SubagentControlTools"/> 分开注册，使部署可以只开放消息投递而不开放发现，
/// 对应上游 <c>tool-subagent-list-agents</c> 插件；随挂载 fiber 一起卸载（HMR 安全）。
/// </remarks>
public static class SubagentListAgents
{
    public const string ServiceName = "tool-subagent-list-agents";

    public static readonly Plugin Plugin = new(
        static (context, _) => InstallEffect(context),
        ServiceName,
        new Dictionary<string, object?>
        {
            [ToolRuntime.ServiceName] = null,
            [SubagentCatalogQuery.ServiceName] = null,
            [AgentRegistry.ServiceName] = null,
        });

    /// <summary>在上下文上注册 <c>list_agents</c>；返回 fiber 拆卸句柄。</summary>
    public static IEffectHandle Install(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        return ctx.Effect(() => InstallEffect(ctx), ServiceName);
    }

    private static Effect InstallEffect(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)
            ?? throw new InvalidOperationException($"list_agents requires the {ToolRuntime.ServiceName} service");
        var catalog = ctx.Get<ISubagentCatalogQuery>(SubagentCatalogQuery.ServiceName)
            ?? throw new InvalidOperationException($"list_agents requires the {SubagentCatalogQuery.ServiceName} service");
        var registry = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)
            ?? throw new InvalidOperationException($"list_agents requires the {AgentRegistry.ServiceName} service");

        var remove = tools.Register(ListAgentsDefinition(catalog, registry), ctx);
        return new Effect.Disposers([(DisposableFn)(() =>
        {
            remove();
            return ValueTask.CompletedTask;
        })]);
    }

    private static ToolDefinition ListAgentsDefinition(ISubagentCatalogQuery catalog, AgentRegistry registry)
    {
        var parameters = new Dictionary<string, object?>
        {
            ["scope"] = new Dictionary<string, object?>
            {
                ["type"] = "string",
                ["enum"] = new[] { "children", "descendants" },
                ["description"] = "children (default) lists direct children, which accept send_message in any status. "
                    + "descendants lists the whole tree below you with each entry's parent session id and depth; "
                    + "entries deeper than 1 accept only interrupt_agent.",
            },
        };
        var childFields = new Dictionary<string, object?>
        {
            ["kind"] = new Dictionary<string, object?> { ["type"] = "string", ["required"] = true, ["const"] = "child" },
            ["id"] = SubagentControlToolHelpers.StringField("Agent id.", true),
            ["label"] = SubagentControlToolHelpers.StringField("Agent label.", true),
            ["status"] = new Dictionary<string, object?>
            {
                ["type"] = "string", ["required"] = true, ["enum"] = new[] { "running", "inactive" },
            },
            ["parent"] = SubagentControlToolHelpers.StringField("Parent session id."),
            ["depth"] = new Dictionary<string, object?> { ["type"] = "number" },
        };
        var diagnosticFields = new Dictionary<string, object?>
        {
            ["kind"] = new Dictionary<string, object?> { ["type"] = "string", ["required"] = true, ["const"] = "diagnostic" },
            ["id"] = SubagentControlToolHelpers.StringField("Agent id.", true),
            ["reason"] = new Dictionary<string, object?>
            {
                ["type"] = "string", ["required"] = true, ["enum"] = new[] { "corrupt", "unsupported", "unavailable" },
            },
            ["parent"] = SubagentControlToolHelpers.StringField("Parent session id."),
            ["depth"] = new Dictionary<string, object?> { ["type"] = "number" },
        };
        var output = new Dictionary<string, object?>
        {
            ["type"] = "array",
            ["items"] = new Dictionary<string, object?>
            {
                ["oneOf"] = new object[]
                {
                    new Dictionary<string, object?> { ["type"] = "object", ["additionalProperties"] = false, ["properties"] = childFields },
                    new Dictionary<string, object?> { ["type"] = "object", ["additionalProperties"] = false, ["properties"] = diagnosticFields },
                },
            },
        };
        return DefineTool.Create(new()
        {
            Name = "list_agents",
            Description = "List subagents you started, with their ids, labels, and status. "
                + "running means it is working; inactive means it is not currently working. "
                + "You will be notified when a subagent finishes; there is no need to keep checking its status. "
                + "Use send_message to continue the conversation.",
            Parameters = parameters,
            Output = new(output, (args, value) =>
            {
                var scope = ScopeOf(args);
                var entries = value as IReadOnlyList<object?>
                    ?? throw new InvalidOperationException("list_agents output must be an array");
                if (entries.Count == 0) return [new TextBlock("(no subagents)")];
                var lines = entries.Select(item =>
                {
                    var entry = SubagentControlToolHelpers.AsMap(item);
                    var at = scope == "descendants"
                        ? $" parent={SubagentControlToolHelpers.AsString(entry, "parent")} depth={entry["depth"]}"
                        : string.Empty;
                    return SubagentControlToolHelpers.AsString(entry, "kind") == "child"
                        ? $"{SubagentControlToolHelpers.AsString(entry, "id")} [{SubagentControlToolHelpers.AsString(entry, "status")}]{at} — {SubagentControlToolHelpers.AsString(entry, "label")}"
                        : $"{SubagentControlToolHelpers.AsString(entry, "id")} [diagnostic: {SubagentControlToolHelpers.AsString(entry, "reason")}]{at}";
                });
                return [new TextBlock(string.Join("\n", lines))];
            }),
            IsConcurrencySafe = _ => true,
            Execute = async (args, run) =>
            {
                var parent = SubagentControlToolHelpers.CallingAgent(run, "list_agents");
                var scope = ScopeOf(args);
                if (scope == "children")
                {
                    var entries = await catalog.ListChildrenAsync(parent.Id, run.Signal.Token).ConfigureAwait(false);
                    return entries
                        .Where(static entry => entry.Mode == SubagentCatalogMode.Continuable)
                        .Select(entry => Child(entry.Id.Value, entry.Label ?? string.Empty, StatusOf(registry, entry.Id)))
                        .ToArray();
                }
                var descendants = await catalog.ListDescendantsAsync(parent.Id, run.Signal.Token).ConfigureAwait(false);
                var rows = new List<Dictionary<string, object?>>(descendants.Count);
                foreach (var entry in descendants)
                {
                    switch (entry)
                    {
                        case SubagentDescendantChild child when child.Mode == SubagentCatalogMode.Continuable:
                            rows.Add(Child(child.Id.Value, child.Label ?? string.Empty,
                                StatusOf(registry, child.Id), child.ParentId.Value, child.Depth));
                            break;
                        case SubagentDescendantDiagnostic diagnostic:
                            rows.Add(new Dictionary<string, object?>
                            {
                                ["kind"] = "diagnostic",
                                ["id"] = diagnostic.Id.Value,
                                ["reason"] = ReasonOf(diagnostic.Reason),
                                ["parent"] = diagnostic.ParentId.Value,
                                ["depth"] = diagnostic.Depth,
                            });
                            break;
                    }
                }
                return rows;
            },
        });
    }

    private static Dictionary<string, object?> Child(string id, string label, string status,
        string? parent = null, int? depth = null)
    {
        var row = new Dictionary<string, object?>
        {
            ["kind"] = "child",
            ["id"] = id,
            ["label"] = label,
            ["status"] = status,
        };
        if (parent is not null) row["parent"] = parent;
        if (depth is not null) row["depth"] = depth.Value;
        return row;
    }

    private static string StatusOf(AgentRegistry registry, SessionId id) =>
        registry.Get(id)?.Status == AgentStatus.Running ? "running" : "inactive";

    private static string ReasonOf(SubagentCatalogDiagnosticReason reason) => reason switch
    {
        SubagentCatalogDiagnosticReason.Corrupt => "corrupt",
        SubagentCatalogDiagnosticReason.Unsupported => "unsupported",
        _ => "unavailable",
    };

    private static string ScopeOf(object? args)
    {
        var fields = SubagentControlToolHelpers.AsFields(args);
        return fields.TryGetValue("scope", out var value) && value is string scope
            ? scope
            : "children";
    }
}
