namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Tools;

public sealed partial class SubagentRuntime
{
    private static ToolDefinition CreateModelDiscoveryTool(Context scope, IAgent parent, SubagentRouteDefaults[] routes) =>
        DefineTool.Create(new()
        {
            Name = "list_subagent_models",
            Description = "List permitted child LLM providers, advertised models for a provider, or reasoning efforts for an exact route. An allowed model need not be advertised.",
            Parameters = new Dictionary<string, object?>
            {
                ["provider"] = StringField("Registered LLM provider ID; omit to list providers."),
                ["model"] = StringField("Exact model ID to inspect. Requires provider."),
            },
            Output = new(new Dictionary<string, object?> { ["type"] = "string" },
                (_, result) => [new TextBlock((string)result!)]),
            Execute = async (args, run) =>
            {
                if (!ReferenceEquals(run.Execution.Agent, parent))
                    throw new InvalidOperationException("subagent tool requires its calling parent agent");
                var llm = scope.Get<LlmRuntime>(LlmRuntime.ServiceName, strict: false)
                    ?? throw new InvalidOperationException("cannot discover child LLM routes because the `llm` service is unavailable");
                var fields = (IReadOnlyDictionary<string, object?>)args!;
                var provider = (string?)fields.GetValueOrDefault("provider");
                var model = (string?)fields.GetValueOrDefault("model");
                if (provider == null && model != null) throw new InvalidOperationException("`model` requires `provider`");
                if (provider == "") throw new InvalidOperationException("`provider` must be non-empty");

                var providers = llm.ListProviders().Where(p => routes.Any(r => r.Provider == p.Id)).ToArray();
                if (provider == null)
                    return providers.Length == 0 ? "(no LLM providers)" : string.Join('\n', providers.Select(p => $"{p.Id} — {p.Name}"));
                if (!routes.Any(r => r.Provider == provider))
                    throw new InvalidOperationException($"LLM provider \"{provider}\" is not allowed for this Session");
                if (!providers.Any(p => p.Id == provider))
                {
                    var available = providers.Length == 0 ? "(none)" : string.Join(", ", providers.Select(p => p.Id));
                    throw new InvalidOperationException($"LLM provider \"{provider}\" is not registered; available providers: {available}");
                }
                if (model == null)
                {
                    var advertised = await llm.ListModelsAsync(provider).ConfigureAwait(false);
                    var lines = advertised.Where(m => routes.Contains(new(provider, m.Id))).Select(ModelLine).ToArray();
                    return lines.Length == 0 ? $"(no advertised models for {provider})" : string.Join('\n', lines);
                }
                if (model == "") throw new InvalidOperationException("`model` must be non-empty");
                if (!routes.Contains(new(provider, model)))
                    throw new InvalidOperationException($"child LLM route \"{provider}/{model}\" is not allowed for this Session");
                var exact = await llm.ResolveModelInfoAsync(provider, model, run.Signal.Token).ConfigureAwait(false);
                var efforts = exact.Reasoning is { Efforts.Count: > 0 } reasoning
                    ? string.Join('\n', reasoning.Efforts.Select(e =>
                        $"{e.Id.Value}{(e.Id == reasoning.DefaultEffort ? " (default)" : "")} — {Describe(e.Name, e.Description)}"))
                    : "(no advertised reasoning efforts)";
                return $"{ModelLine(exact)}\nReasoning efforts:\n{efforts}";
            },
        });

    private static string ModelLine(LlmModelInfo model) => $"{model.Provider}/{model.Id} — {Describe(model.Name, model.Description)}";

    private static string Describe(string name, string? description) => description == null ? name : $"{name}: {description}";
}
