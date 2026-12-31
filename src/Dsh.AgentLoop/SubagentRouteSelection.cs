namespace Dsh.AgentLoop;

using Dsh.Cordis;
using Dsh.Ai;
using Dsh.Llm;

/// <summary>Model-facing overrides for a single delegation, separate from configured child options.</summary>
public sealed record SubagentRouteRequest(string? Provider = null, string? Model = null, string? ReasoningEffort = null);

public sealed partial class SubagentRuntime
{
    /// <summary>Validates a delegation's effective route before starting the external provider.
    /// A null allowed-route list disables explicit selection; an empty list allows no explicit route.</summary>
    public Task<SubagentActivation> StartExternalWithRouteAsync(
        Context ownerCtx, string providerName, SubagentStartRequest request, SubagentDelivery delivery,
        SubagentRouteRequest selection, IReadOnlyList<SubagentRouteDefaults>? allowedRoutes, CancellationToken cancellationToken)
        => StartExternalWithProviderRouteAsync(ownerCtx, providerName, null, request, delivery,
            selection, allowedRoutes, cancellationToken);

    private async Task<SubagentActivation> StartExternalWithProviderRouteAsync(Context ownerCtx, string providerName,
        ISubagentProvider? installedProvider, SubagentStartRequest request, SubagentDelivery delivery, SubagentRouteRequest selection,
        IReadOnlyList<SubagentRouteDefaults>? allowedRoutes, CancellationToken cancellationToken)
    {
        ValidateExternalArguments(ownerCtx, providerName, request, delivery);
        ArgumentNullException.ThrowIfNull(selection);
        var options = request.AgentOptions;
        var explicitSelection = selection.Provider != null || selection.Model != null || selection.ReasoningEffort != null;
        var preflight = explicitSelection || options?.Provider != null || options?.Model != null || options?.ReasoningEffort != null;
        if (!preflight) cancellationToken.ThrowIfCancellationRequested();
        var provider = FindProvider(providerName)
            ?? throw new InvalidOperationException($"subagent provider \"{providerName}\" is not registered");
        if (installedProvider != null && !ReferenceEquals(provider, installedProvider))
            throw new InvalidOperationException($"subagent provider \"{providerName}\" changed; reinstall the delegation tool");
        if (!preflight)
            return await StartProviderCoreAsync(ownerCtx, provider, request, delivery, cancellationToken).ConfigureAwait(false);

        var defaults = provider.AgentRouteDefaults;
        var parent = request.Parent.Options;
        if (request.Parent.Session.RequestHeader()?.Config is { } header)
            parent = parent with { Provider = header.Provider, Model = header.Model, ReasoningEffort = header.ReasoningEffort };

        options ??= new();
        if (defaults != null)
            options = options with { Provider = options.Provider ?? defaults.Provider, Model = options.Model ?? defaults.Model };
        if (explicitSelection)
        {
            if (allowedRoutes == null)
                throw new InvalidOperationException("child model selection is disabled for this tool instance");
            CheckNonEmpty(selection.Provider, "provider");
            CheckNonEmpty(selection.Model, "model");
            CheckNonEmpty(selection.ReasoningEffort, "reasoning_effort");
            if ((selection.Provider == null) != (selection.Model == null))
                throw new InvalidOperationException("child LLM `provider` and `model` must be supplied together");
            if (selection.Provider != null)
            {
                var changed = selection.Provider != (options.Provider ?? parent.Provider)
                    || selection.Model != (options.Model ?? parent.Model);
                options = options with { Provider = selection.Provider, Model = selection.Model,
                    ReasoningEffort = changed ? null : options.ReasoningEffort };
            }
            if (selection.ReasoningEffort != null)
                options = options with { ReasoningEffort = new ReasoningEffortId(selection.ReasoningEffort) };
        }

        var effectiveProvider = options.Provider ?? parent.Provider;
        var effectiveModel = options.Model ?? parent.Model;
        const string missingRoute = "cannot select child LLM values without an effective provider and model";
        if (explicitSelection)
        {
            if (effectiveProvider == null || effectiveModel == null)
                throw new InvalidOperationException(missingRoute);
            if (!allowedRoutes!.Contains(new SubagentRouteDefaults(effectiveProvider, effectiveModel)))
                throw new InvalidOperationException($"child LLM route \"{effectiveProvider}/{effectiveModel}\" is not allowed for this Session");
        }
        var llm = _ctx.Get<LlmRuntime>(LlmRuntime.ServiceName, strict: false)
            ?? throw new InvalidOperationException("cannot resolve the selected child LLM route because the `llm` service is unavailable");
        if (effectiveProvider == null || effectiveModel == null)
            throw new InvalidOperationException(missingRoute);
        var inheritEffort = defaults == null && effectiveProvider == parent.Provider && effectiveModel == parent.Model;
        await llm.ResolveCallConfigAsync(new LlmCallConfig
        {
            Provider = effectiveProvider, Model = effectiveModel,
            ReasoningEffort = options.ReasoningEffort ?? (inheritEffort ? parent.ReasoningEffort : null),
        }, cancellationToken).ConfigureAwait(false);

        if (!ReferenceEquals(FindProvider(providerName), provider))
            throw new InvalidOperationException($"subagent provider \"{providerName}\" changed while resolving the child LLM route; retry the delegation");
        cancellationToken.ThrowIfCancellationRequested();
        return await StartProviderCoreAsync(ownerCtx, provider, request with { AgentOptions = options }, delivery, cancellationToken)
            .ConfigureAwait(false);
    }

    private Task<SubagentActivation> StartProviderCoreAsync(
        Context ownerCtx, ISubagentProvider provider, SubagentStartRequest request,
        SubagentDelivery delivery, CancellationToken cancellationToken) =>
        provider.IsInProcess
            ? StartLocalProviderCoreAsync(ownerCtx, provider, request, delivery, cancellationToken)
            : StartExternalCoreAsync(ownerCtx, provider, request, delivery, cancellationToken);

    private static void CheckNonEmpty(string? value, string field)
    {
        if (value == "")
            throw new InvalidOperationException($"child LLM `{field}` must be non-empty");
    }
}
