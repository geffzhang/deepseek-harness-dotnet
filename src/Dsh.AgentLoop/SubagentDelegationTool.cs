namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Scope;
using Dsh.Session.Projection;
using Dsh.Tools;

public sealed partial class SubagentRuntime
{
    /// <summary>Mounts session delegation while the named provider is available. Discovery and
    /// the recorded route policy belong to the agent scope, not to a provider registration.</summary>
    public Action FollowSessionDelegationProvider(Context agentScope, string providerName,
        IReadOnlyList<SubagentRouteDefaults>? freshSessionRoutes = null, AgentOptions? agentOptions = null,
        SubagentPresetSelection? presets = null)
    {
        var parent = DelegationParent(agentScope, providerName, presets);
        if (FindProvider(providerName) is { } present)
            ValidateToolProvider(present, agentOptions, modelSelection: true, presets);
        return WithSessionPolicy(agentScope, parent, freshSessionRoutes,
            routes => FollowProvider(agentScope, providerName, agentOptions, routes, parent, presets));
    }

    /// <summary>Installs delegation using the session's durable route policy. Only a fresh top-level
    /// session samples freshSessionRoutes; null disables selection and an enabled list must be nonempty.</summary>
    public Action InstallSessionDelegationTool(Context agentScope, string providerName,
        IReadOnlyList<SubagentRouteDefaults>? freshSessionRoutes = null, AgentOptions? agentOptions = null,
        SubagentPresetSelection? presets = null)
    {
        var (parent, provider) = DelegationOwner(agentScope, providerName, agentOptions, modelSelection: true, presets);
        return WithSessionPolicy(agentScope, parent, freshSessionRoutes,
            routes => Install(agentScope, providerName, agentOptions, routes, parent, provider, presets));
    }

    private static Action WithSessionPolicy(Context agentScope, IAgent parent,
        IReadOnlyList<SubagentRouteDefaults>? freshSessionRoutes, Func<SubagentRouteDefaults[]?, Action> install)
    {
        var projections = agentScope.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)!;
        var policy = SubagentModelSelectionPolicy.Instance;
        var unregister = projections.Register(policy, agentScope);
        try
        {
            var routes = policy.Select(agentScope, projections, parent.Session, freshSessionRoutes);
            var uninstall = install(routes);
            return () =>
            {
                try { uninstall(); }
                finally { unregister(); }
            };
        }
        catch
        {
            unregister();
            throw;
        }
    }

    /// <summary>Registers the external delegation tool for one agent scope. Dispose the scope
    /// or call the returned action to remove it. No model selection is exposed without a route policy.</summary>
    public Action InstallDelegationTool(Context agentScope, string providerName, AgentOptions? agentOptions = null,
        IReadOnlyList<SubagentRouteDefaults>? allowedRoutes = null, SubagentPresetSelection? presets = null)
    {
        var (parent, provider) = DelegationOwner(agentScope, providerName, agentOptions, allowedRoutes != null, presets);
        return Install(agentScope, providerName, agentOptions, allowedRoutes?.ToArray(), parent, provider, presets);
    }

    private (IAgent, ISubagentProvider) DelegationOwner(Context agentScope, string providerName,
        AgentOptions? agentOptions, bool modelSelection, SubagentPresetSelection? presets)
    {
        var parent = DelegationParent(agentScope, providerName, presets);
        var provider = FindProvider(providerName)
            ?? throw new InvalidOperationException($"subagent provider \"{providerName}\" is not registered");
        ValidateToolProvider(provider, agentOptions, modelSelection, presets);
        return (parent, provider);
    }

    private static IAgent DelegationParent(Context agentScope, string providerName, SubagentPresetSelection? presets)
    {
        ArgumentNullException.ThrowIfNull(agentScope);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
        presets?.Validate(agentScope.Get<AgentPresetComposition>(AgentPresetComposition.ServiceName, strict: false));
        return ScopeGraph.Of(agentScope) as IAgent ?? throw new InvalidOperationException("subagent tool requires an agent scope");
    }

    private static void ValidateToolProvider(ISubagentProvider provider, AgentOptions? agentOptions, bool modelSelection,
        SubagentPresetSelection? presets)
    {
        if (!provider.Capabilities.SupportsAgentOptions)
        {
            if (agentOptions != null)
                throw new InvalidOperationException($"tool-subagent: provider \"{provider.Name}\" does not support child agentOptions");
            if (modelSelection)
                throw new InvalidOperationException($"tool-subagent: provider \"{provider.Name}\" does not support child model selection");
        }
        presets?.AssertProvider(provider);
    }

    private Action Install(Context agentScope, string providerName, AgentOptions? agentOptions,
        SubagentRouteDefaults[]? routes, IAgent parent, ISubagentProvider provider, SubagentPresetSelection? presets)
    {
        var scopedTools = agentScope.Get<ToolRuntime>(ToolRuntime.ServiceName)!.At(agentScope);
        var removeDelegation = scopedTools.Register(
            DelegationDefinition(agentScope, providerName, agentOptions, routes, parent, provider, presets));
        if (routes == null) return removeDelegation;
        Action removeDiscovery;
        try
        {
            removeDiscovery = scopedTools.Register(CreateModelDiscoveryTool(agentScope, parent, routes));
        }
        catch
        {
            removeDelegation();
            throw;
        }
        return () =>
        {
            try { removeDiscovery(); }
            finally { removeDelegation(); }
        };
    }

    private ToolDefinition DelegationDefinition(Context agentScope, string providerName, AgentOptions? agentOptions,
        SubagentRouteDefaults[]? routes, IAgent parent, ISubagentProvider provider, SubagentPresetSelection? presets)
    {
        var parameters = new Dictionary<string, object?>
        {
            ["description"] = StringField("A short description of the delegated task.", true),
            ["prompt"] = StringField("The task for the subagent.", true),
            ["cwd"] = StringField("Initial child working directory; relative paths use the parent directory."),
        };
        if (presets?.Choices is { } choices)
        {
            parameters["agent_preset"] = new Dictionary<string, object?>
            {
                ["type"] = "string",
                ["enum"] = choices.ToArray(),
                ["description"] = presets.Description,
            };
        }
        if (routes != null)
        {
            parameters["provider"] = StringField("Child LLM provider. Supply together with model.");
            parameters["model"] = StringField("Child model ID. Supply together with provider.");
            parameters["reasoning_effort"] = StringField("Optional reasoning effort for the selected child model.");
        }
        var output = new Dictionary<string, object?>
        {
            ["type"] = "object", ["additionalProperties"] = false,
            ["properties"] = new Dictionary<string, object?>
            {
                ["kind"] = new Dictionary<string, object?> { ["type"] = "string", ["const"] = "activation", ["required"] = true },
                ["subagentId"] = StringField("Started subagent ID.", true),
            },
        };
        return DefineTool.Create(new()
        {
            Name = "subagent",
            Description = "Delegate a task to a subagent. Returns its ID immediately; the parent is notified on completion."
                + (routes == null ? "" : " Use list_subagent_models to inspect allowed routes and reasoning efforts.")
                + (presets is null || !presets.Configured ? "" : " " + presets.Description),
            Parameters = parameters,
            Output = new(output, (_, value) =>
                [new TextBlock($"started subagent {((IReadOnlyDictionary<string, object?>)value!)["subagentId"]}")]),
            IsConcurrencySafe = _ => true,
            Execute = async (args, run) =>
            {
                if (!ReferenceEquals(run.Execution.Agent, parent))
                    throw new InvalidOperationException("subagent tool requires its calling parent agent");
                var fields = (IReadOnlyDictionary<string, object?>)args!;
                string? Read(string name) => fields.TryGetValue(name, out var value)
                    ? value as string ?? throw new InvalidOperationException($"subagent `{name}` must be a string")
                    : null;
                var request = new SubagentStartRequest
                {
                    Parent = parent, Label = Read("description"), Prompt = [new TextBlock(Read("prompt")!)],
                    Cwd = Read("cwd"), AgentOptions = agentOptions,
                    AgentPreset = presets?.Resolve(fields),
                };
                var activation = await StartExternalWithProviderRouteAsync(agentScope, providerName, provider, request,
                    SubagentDelivery.Parent, new(Read("provider"), Read("model"), Read("reasoning_effort")),
                    routes, run.Signal.Token).ConfigureAwait(false);
                return new Dictionary<string, object?> { ["kind"] = "activation", ["subagentId"] = activation.ChildId.Value };
            },
        });
    }

    private static Dictionary<string, object?> StringField(string description, bool required = false)
    {
        var field = new Dictionary<string, object?> { ["type"] = "string", ["description"] = description };
        if (required) field["required"] = true;
        return field;
    }
}
