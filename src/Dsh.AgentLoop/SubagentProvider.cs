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

/// <summary>
/// 进程内 provider 在续跑子代理首次创建时收到的请求（上游 <c>ContinuableCreateRequest</c>）。
/// </summary>
/// <remarks>
/// <b>只带"新鲜子代理 vs 带父历史种子"需要的那几格。</b> 身份预留、组合、代理创建、提示投递、
/// 冷恢复与销毁都归运行时；provider 只在首次创建时贡献一份脱钩的种子。
/// </remarks>
public sealed record SubagentContinuableCreateRequest
{
    /// <summary>解析后的绝对初始工作目录。</summary>
    public required string Cwd { get; init; }

    /// <summary>预留的耐久子会话身份（供 provider 诊断）。</summary>
    public required SessionId SessionId { get; init; }

    /// <summary>正在委派的活父代理。</summary>
    public required IAgent Parent { get; init; }

    /// <summary>调用方中止信号，只拥有首次创建期。</summary>
    public CancellationToken CancellationToken { get; init; }
}

/// <summary>
/// 进程内 provider 对子代理创建的一份脱钩贡献（上游 <c>ContinuableCreateSpec</c>）。
/// </summary>
/// <param name="Seed">
/// 父会话日志的已完成回合前缀；缺席（<see langword="null"/>）表示子会话从空日志开始。
/// </param>
public sealed record SubagentContinuableSpec(IReadOnlyList<SessionEvent>? Seed = null);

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

    /// <summary>
    /// Whether this provider runs children as local in-process agents（上游以
    /// <c>prepareContinuable</c> 方法存在与否选择本地执行；本仓用显式标志表达同一分流）。
    /// </summary>
    bool IsInProcess => false;

    /// <summary>
    /// Whether this provider implements external run startup. External providers keep the
    /// default；进程内 provider 声明为 <see langword="false"/> 并实现
    /// <see cref="PrepareContinuableAsync"/>。注册要求二者至少其一（对齐上游
    /// <c>must implement start or prepareContinuable</c>）。
    /// </summary>
    bool StartsExternalRuns => true;

    /// <summary>Starts one external run and transfers ownership to the runtime on success.</summary>
    /// <remarks>进程内 provider 不实现外部启动，继承默认拒绝（上游无 <c>start</c> 方法）。</remarks>
    Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request) =>
        throw new NotSupportedException($"subagent provider \"{Name}\" does not start external runs");

    /// <summary>
    /// 贡献本地子代理首次创建的脱钩输入（上游 <c>prepareContinuable</c>）。
    /// </summary>
    /// <remarks>只有 <see cref="IsInProcess"/> 为真的 provider 才实现这一格。</remarks>
    ValueTask<SubagentContinuableSpec> PrepareContinuableAsync(SubagentContinuableCreateRequest request) =>
        throw new NotSupportedException($"subagent provider \"{Name}\" does not prepare local children");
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

        if (!provider.IsInProcess && !provider.StartsExternalRuns)
        {
            throw new SubagentError(
                $"subagent provider \"{provider.Name}\" must implement start or prepareContinuable",
                "UNSUPPORTED_CAPABILITY");
        }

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
