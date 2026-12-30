namespace Dsh.AgentLoop;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>Capabilities an external provider can accept at activation start.</summary>
public sealed record SubagentCapabilities(
    bool SupportsAgentOptions = false,
    bool SupportsOutputSchema = false,
    bool SupportsDepthLimit = false)
{
    /// <summary>Whether a child can select a preset independently of the parent.</summary>
    public bool SupportsAgentPreset { get; init; }
}

/// <summary>Provider-owned child model route, for consumers to merge before start.</summary>
public sealed record SubagentRouteDefaults(string Provider, string Model);

/// <summary>Input shared by all external subagent providers.</summary>
public sealed record SubagentStartRequest
{
    /// <summary>The exact live parent that owns this activation.</summary>
    public required IAgent Parent { get; init; }

    /// <summary>The initial prompt sent to the external execution.</summary>
    public required IReadOnlyList<ContentBlock> Prompt { get; init; }

    /// <summary>An optional working directory, resolved relative to the parent.</summary>
    public string? Cwd { get; init; }

    /// <summary>An optional human-readable activation label.</summary>
    public string? Label { get; init; }

    /// <summary>Optional independent preset, only supported by non-inheriting providers.</summary>
    public string? AgentPreset { get; init; }

    /// <summary>Optional local agent options passed through when supported.</summary>
    public AgentOptions? AgentOptions { get; init; }

    /// <summary>An optional JSON object schema for structured output.</summary>
    public JsonObject? OutputSchema { get; init; }

    /// <summary>An optional maximum descendant depth.</summary>
    public int? MaxDepth { get; init; }

    /// <summary>Additional capabilities the caller requires of the provider.</summary>
    public SubagentCapabilities? RequiredCapabilities { get; init; }
}

/// <summary>A validated request with a resolved working directory and activation signal.</summary>
public sealed record ResolvedSubagentStartRequest
{
    /// <inheritdoc cref="SubagentStartRequest.Parent"/>
    public required IAgent Parent { get; init; }

    /// <inheritdoc cref="SubagentStartRequest.Prompt"/>
    public required IReadOnlyList<ContentBlock> Prompt { get; init; }

    /// <summary>The absolute working directory selected for the activation.</summary>
    public required string Cwd { get; init; }

    /// <inheritdoc cref="SubagentStartRequest.Label"/>
    public string? Label { get; init; }

    /// <inheritdoc cref="SubagentStartRequest.AgentPreset"/>
    public string? AgentPreset { get; init; }

    /// <inheritdoc cref="SubagentStartRequest.AgentOptions"/>
    public AgentOptions? AgentOptions { get; init; }

    /// <inheritdoc cref="SubagentStartRequest.OutputSchema"/>
    public JsonObject? OutputSchema { get; init; }

    /// <inheritdoc cref="SubagentStartRequest.MaxDepth"/>
    public int? MaxDepth { get; init; }

    /// <summary>The start signal, valid through activation publication.</summary>
    public CancellationToken CancellationToken { get; init; }
}

/// <summary>How an external activation delivers its terminal result.</summary>
public enum SubagentDelivery
{
    /// <summary>Persist membership and deliver a settlement notice to the parent.</summary>
    Parent,

    /// <summary>Return the result only to the caller.</summary>
    Caller,
}

/// <summary>Authority required to interrupt one external subagent run.</summary>
public abstract record SubagentInterruptAuthority
{
    private protected SubagentInterruptAuthority()
    {
    }

    /// <summary>Authority from the run's direct parent session identity.</summary>
    public sealed record Parent(SessionId ParentId) : SubagentInterruptAuthority;

    /// <summary>Authority from an exact live ancestor agent instance.</summary>
    public sealed record Ancestor(IAgent Agent) : SubagentInterruptAuthority;
}

/// <summary>A provider-owned external run whose ownership transfers to the runtime on return.</summary>
public sealed class SubagentRun : IAsyncDisposable
{
    private readonly Func<ValueTask> _dispose;
    private readonly object _gate = new();
    private Task? _disposeTask;

    /// <summary>Creates a run with a stable identity, result, and cleanup operation.</summary>
    public SubagentRun(SessionId id, Task<SubagentResult> result, Func<ValueTask> disposeAsync)
    {
        if (string.IsNullOrWhiteSpace(id.Value))
        {
            throw new ArgumentException("subagent run id must not be empty", nameof(id));
        }

        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(disposeAsync);
        Id = id;
        Result = result;
        _dispose = disposeAsync;
    }

    /// <summary>The stable external child identity.</summary>
    public SessionId Id { get; }

    /// <summary>The provider's terminal result.</summary>
    public Task<SubagentResult> Result { get; }

    /// <summary>Runs provider cleanup at most once; concurrent calls share its outcome.</summary>
    public ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            _disposeTask ??= DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync() => await _dispose().ConfigureAwait(false);
}

/// <summary>External subagent provider contract.</summary>
public interface ISubagentProvider
{
    /// <summary>The unique provider registration name.</summary>
    string Name { get; }

    /// <summary>The optional request capabilities this provider supports.</summary>
    SubagentCapabilities Capabilities { get; }

    /// <summary>Whether the provider inherits the parent execution context.</summary>
    bool InheritsParentContext { get; }

    /// <summary>Static route metadata for providers supporting agent options; absence leaves selection to the consumer.</summary>
    SubagentRouteDefaults? AgentRouteDefaults => null;

    /// <summary>Starts one external run and transfers ownership to the runtime on success.</summary>
    Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request);
}

/// <summary>Provider registration and external activation operations.</summary>
public interface ISubagentProviderRuntime
{
    /// <summary>Registers a provider until the returned effect handle is disposed.</summary>
    IEffectHandle RegisterProvider(ISubagentProvider provider);

    /// <summary>Starts an external run owned by the exact parent in the request.</summary>
    Task<SubagentActivation> StartExternalAsync(
        Context ownerCtx,
        string providerName,
        SubagentStartRequest request,
        SubagentDelivery delivery,
        CancellationToken cancellationToken);
}

internal sealed class SubagentProviderRegistry(Context ctx)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ISubagentProvider> _providers = new(StringComparer.Ordinal);

    internal IEffectHandle RegisterProvider(ISubagentProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (string.IsNullOrWhiteSpace(provider.Name))
        {
            throw new ArgumentException("subagent provider name must not be empty", nameof(provider));
        }

        ArgumentNullException.ThrowIfNull(provider.Capabilities);

        var name = provider.Name;
        return ctx.Effect(() => new Effect.Disposers(Register()), "subagents.registerProvider()");

        IEnumerable<DisposableFn> Register()
        {
            lock (_gate)
            {
                if (!_providers.TryAdd(name, provider))
                {
                    throw new InvalidOperationException(
                        $"a subagent provider named \"{provider.Name}\" is already registered");
                }
            }

            // Collect the rollback before a synchronous added-listener can reject registration.
            yield return () =>
            {
                lock (_gate)
                {
                    if (!_providers.TryGetValue(name, out var current) || !ReferenceEquals(current, provider))
                        return ValueTask.CompletedTask;
                    _providers.Remove(name);
                }
                ctx.Events.EmitContained(ctx, SubagentLifecycleEventNames.ProviderRemoved, e => ctx.Logger.Error(e), name);
                return ValueTask.CompletedTask;
            };
            ctx.Emit(SubagentLifecycleEventNames.ProviderAdded, provider);
        }
    }

    internal ISubagentProvider? FindProvider(string name)
    {
        lock (_gate)
        {
            return _providers.GetValueOrDefault(name);
        }
    }

    internal IReadOnlyList<string> Names()
    {
        lock (_gate)
        {
            return _providers.Keys.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        }
    }
}
