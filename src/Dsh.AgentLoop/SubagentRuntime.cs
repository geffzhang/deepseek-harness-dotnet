namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.WorkingDirectory;
using System.Runtime.ExceptionServices;
using System.Text;

/// <summary>Starts and tracks local child activations.</summary>
public interface ISubagentRuntime
{
    /// <summary>Creates a child of the exact live parent and submits its initial message.</summary>
    Task<SubagentActivation> StartLocalAsync(
        Context ownerCtx,
        IAgent parent,
        CreateAgentOptions options,
        UserMessage initialMessage);
}

/// <summary>生命周期边信息：本地激活与外部运行共用同一对 <c>subagent/start</c>／<c>subagent/end</c>。</summary>
internal sealed record SubagentLifecycleEdge(Guid RunId, string Provider);

/// <summary>A receipt for one exact local activation.</summary>
public sealed class SubagentActivation
{
    private readonly object _gate = new();
    private readonly AgentHandle? _handle;
    private readonly SessionId _childId;
    private readonly Func<SubagentActivation, SubagentLifecycle.Settlement?, Task>? _close;
    private readonly Func<SubagentActivation, Task>? _closeExternal;
    private readonly Action? _cancelExternal;
    private readonly CancellationTokenSource _closing = new();
    private readonly TaskCompletionSource<SubagentResult> _result =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource _failureChanged = NewSignal();
    private SessionLogOffset? _failureAt;
    private IEffectHandle? _agentErrorObserver;
    private IEffectHandle? _sessionEventObserver;
    private Task? _closeTask;
    private int _admissions;
    private TaskCompletionSource? _admissionsDrained;
    private Exception? _settlementFailure;

    internal SubagentActivation(
        AgentHandle handle,
        IAgent parent,
        bool continuable,
        SessionLogOffset outputStart,
        Func<SubagentActivation, SubagentLifecycle.Settlement?, Task> close)
    {
        _handle = handle;
        Parent = parent;
        Continuable = continuable;
        _childId = handle.Agent.Id;
        OutputStart = outputStart;
        _close = close;
    }

    internal SubagentActivation(
        SessionId childId,
        Func<SubagentActivation, Task> closeExternal,
        Action cancelExternal)
    {
        _childId = childId;
        _closeExternal = closeExternal;
        _cancelExternal = cancelExternal;
    }

    /// <summary>The durable child identity.</summary>
    public SessionId ChildId => _childId;

    /// <summary>The terminal result for this activation.</summary>
    public Task<SubagentResult> Result => _result.Task;

    internal AgentHandle Handle =>
        _handle ?? throw new InvalidOperationException("external subagent activations do not have an agent handle");

    internal SessionLogOffset OutputStart { get; }

    internal IAgent? Parent { get; }
    internal bool Continuable { get; }
    internal SubagentLifecycleEdge? Lifecycle { get; init; }
    internal SubagentLifecycle.ActivationPool? Pool { get; set; }

    internal bool HasPendingAdmissions
    {
        get { lock (_gate) return _admissions != 0; }
    }

    internal void ReserveAdmission()
    {
        lock (_gate)
        {
            if (_closeTask is not null)
                throw new SubagentError("subagent activation is being disposed; the message was not accepted", "ACTIVATION_CLOSING");
            if (_admissions++ == 0) _admissionsDrained = NewSignal();
        }
    }

    internal void ReleaseAdmission()
    {
        lock (_gate)
        {
            if (--_admissions == 0)
            {
                _admissionsDrained!.SetResult();
                _admissionsDrained = null;
            }
        }
    }

    internal TaskCompletionSource<SubagentResult> ResultSource => _result;

    internal CancellationToken ClosingToken => _closing.Token;

    /// <summary>Disposes the exact handle once; concurrent calls share its outcome.</summary>
    public Task DisposeAsync() => _closeExternal is null
        ? BeginClose(settlement: null, settlementFailure: null)
        : BeginExternalClose(cancel: true);

    internal Task CompleteExternalAsync() => BeginExternalClose(cancel: false);

    internal Task CloseNaturallyAsync(SubagentLifecycle.Settlement settlement) =>
        BeginClose(settlement, settlementFailure: null);

    internal Task DisposeAfterSettlementFailureAsync(Exception failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return BeginClose(settlement: null, settlementFailure: failure);
    }

    internal Exception? SettlementFailure
    {
        get
        {
            lock (_gate)
            {
                return _settlementFailure;
            }
        }
    }

    internal bool HasUnrepresentedFailure
    {
        get
        {
            lock (_gate)
            {
                return _failureAt is not null;
            }
        }
    }

    internal bool IsClosing
    {
        get
        {
            lock (_gate)
            {
                return _closeTask is not null;
            }
        }
    }

    internal void InstallFailureObservers(Context ownerCtx)
    {
        var agentErrorObserver = ownerCtx.On(AgentEventNames.Error, args =>
        {
            if (args.Length > 0
                && args[0] is AgentErrorPayload payload
                && ReferenceEquals(payload.Agent, Handle.Agent))
            {
                SetFailureAt(Handle.Agent.Session.Seq);
            }

            return null;
        });

        try
        {
            var sessionEventObserver = ownerCtx.On(SessionStore.EventEvent, args =>
            {
                if (args.Length > 1
                    && ReferenceEquals(args[0], Handle.Agent.Session)
                    && args[1] is TurnEndEvent end)
                {
                    ClearFailureAt(end);
                }

                return null;
            });

            lock (_gate)
            {
                _agentErrorObserver = agentErrorObserver;
                _sessionEventObserver = sessionEventObserver;
            }
        }
        catch
        {
            agentErrorObserver.Dispose();
            throw;
        }
    }

    internal async Task DisposeFailureObserversAsync()
    {
        IEffectHandle? agentErrorObserver;
        IEffectHandle? sessionEventObserver;
        lock (_gate)
        {
            agentErrorObserver = _agentErrorObserver;
            sessionEventObserver = _sessionEventObserver;
            _agentErrorObserver = null;
            _sessionEventObserver = null;
        }

        Exception? failure = null;
        if (agentErrorObserver is not null)
        {
            try
            {
                await agentErrorObserver.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failure = error;
            }
        }

        if (sessionEventObserver is not null)
        {
            try
            {
                await sessionEventObserver.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                failure = failure is null ? error : new AggregateException(failure, error);
            }
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    internal Task WaitForFailureChangeAsync(
        bool observedHasFailure,
        CancellationToken cancellationToken)
    {
        Task changed;
        lock (_gate)
        {
            if ((_failureAt is not null) != observedHasFailure)
            {
                return Task.CompletedTask;
            }

            changed = _failureChanged.Task;
        }

        return changed.WaitAsync(cancellationToken);
    }

    private Task BeginClose(
        SubagentLifecycle.Settlement? settlement,
        Exception? settlementFailure)
    {
        TaskCompletionSource? completion = null;
        Task closing;
        Task? admissions;
        lock (_gate)
        {
            _settlementFailure ??= settlementFailure;
            if (_closeTask is null)
            {
                completion = NewSignal();
                _closeTask = completion.Task;
            }

            closing = _closeTask;
            admissions = _admissionsDrained?.Task;
        }

        if (completion is null)
        {
            settlement?.Dispose();
        }
        else
        {
            _closing.Cancel();
            _ = CompleteCloseAsync(completion, settlement, admissions);
        }
        return closing;
    }

    private async Task CompleteCloseAsync(
        TaskCompletionSource completion,
        SubagentLifecycle.Settlement? settlement,
        Task? admissions)
    {
        try
        {
            if (admissions is not null) await admissions.ConfigureAwait(false);
            await _close!(this, settlement).ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (Exception failure)
        {
            completion.TrySetException(failure);
        }
    }

    private Task BeginExternalClose(bool cancel)
    {
        TaskCompletionSource completion;
        lock (_gate)
        {
            if (_closeTask is not null)
            {
                return _closeTask;
            }

            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _closeTask = completion.Task;
        }

        Exception? cancellationFailure = null;
        if (cancel)
        {
            try
            {
                _cancelExternal!();
            }
            catch (Exception failure)
            {
                cancellationFailure = failure;
            }
        }

        _ = CompleteExternalCloseAsync(completion, cancellationFailure);
        return completion.Task;
    }

    private async Task CompleteExternalCloseAsync(
        TaskCompletionSource completion,
        Exception? cancellationFailure)
    {
        Exception? closeFailure = null;
        try
        {
            await _closeExternal!(this).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            closeFailure = failure;
        }

        var failureToReport = cancellationFailure is null
            ? closeFailure
            : closeFailure is null
                ? cancellationFailure
                : new AggregateException(cancellationFailure, closeFailure);
        if (failureToReport is null)
        {
            completion.TrySetResult();
        }
        else
        {
            completion.TrySetException(failureToReport);
        }
    }

    private void SetFailureAt(SessionLogOffset failureAt)
    {
        lock (_gate)
        {
            if (_failureAt == failureAt)
            {
                return;
            }

            _failureAt = failureAt;
            SignalFailureChange();
        }
    }

    private void ClearFailureAt(TurnEndEvent end)
    {
        lock (_gate)
        {
            if (_failureAt is not { } failureAt || end.Seq.Value < failureAt.Value)
            {
                return;
            }

            _failureAt = null;
            SignalFailureChange();
        }
    }

    private void SignalFailureChange()
    {
        var previous = _failureChanged;
        _failureChanged = NewSignal();
        previous.TrySetResult();
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>Production local-only implementation of <see cref="ISubagentRuntime"/>.</summary>
public sealed partial class SubagentRuntime : ISubagentRuntime, ISubagentProviderRuntime, ISubagentMessagingRuntime
{
    /// <summary>Service name for local activation operations.</summary>
    public const string ServiceName = "subagents/runtime";

    private readonly Context _ctx;
    private readonly SubagentProviderRegistry _providers;
    private readonly object _delegationGate = new();
    private readonly HashSet<Dsh.Tools.ToolDefinition> _delegationDefinitions = [];
    // 上游把 maxActiveSubagents 作为 SubagentRuntime 配置（volatile）注入 manager，
    // 每次物化 pool.reserve(capacity) 时实时采样；本仓经此委托承接（默认 8），Host 可替换为实时读配置的实现。
    private Func<int> _resolveMaxActiveSubagents = static () => SubagentLifecycle.DefaultMaxActiveSubagents;

    /// <summary>Registers this runtime in its bound context.</summary>
    public SubagentRuntime(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
        _providers = new SubagentProviderRegistry(ctx);
        _ = ctx.Provide(ServiceName, this);
        _ = ctx.Provide(MessagingServiceName, this);
        // 上游把 subagent 一族的归档准入经 ctx.inject(['agents'], agentsCtx => install(agentsCtx))
        // 挂到 agents 上下文；本仓在构造时即挂（监听器寿命跟着这个 fiber），注册表在监听器里惰性解析，
        // 于是"装 subagents 时 agents 还没就绪"不需要单独的装配顺序约束。
        ArchiveAdmission.InstallSubagentArchiveAdmission(ctx, ListLiveAgents);
    }

    private IReadOnlyList<IAgent> ListLiveAgents() =>
        _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false)?.List() ?? Array.Empty<IAgent>();

    /// <summary>
    /// 注入 <c>maxActiveSubagents</c> 的实时采样委托（对齐上游 manager 的 <c>() =&gt; config.maxActiveSubagents.get()</c>）；
    /// 传 <see langword="null"/> 恢复默认容量 8。每次物化前采样一次，池容量随之变化。
    /// </summary>
    public void SetMaxActiveSubagentsResolver(Func<int>? resolver) =>
        _resolveMaxActiveSubagents = resolver ?? new Func<int>(static () => SubagentLifecycle.DefaultMaxActiveSubagents);

    /// <summary>Mounts the runtime as a context service.</summary>
    public static readonly Plugin Plugin = new(static (context, _) =>
    {
        _ = new SubagentRuntime(context);
        return Effect.None.Instance;
    }, ServiceName);

    /// <inheritdoc />
    public IEffectHandle RegisterProvider(ISubagentProvider provider) =>
        _providers.RegisterProvider(provider);

    /// <summary>Names of all currently registered external providers (sorted, for host settings).</summary>
    public IReadOnlyList<string> ProviderNames => _providers.Names();

    internal ISubagentProvider? FindProvider(string name) =>
        _providers.FindProvider(name);

    /// <summary>Requests cancellation of one external run or live local descendant when the supplied authority matches it.</summary>
    public void Interrupt(SessionId childId, SubagentInterruptAuthority authority)
    {
        ArgumentNullException.ThrowIfNull(authority);
        var registry = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false)
            ?? throw new InvalidOperationException("subagents.interrupt requires an agent registry");
        if (authority is SubagentInterruptAuthority.Ancestor caller)
        {
            if (!ReferenceEquals(registry.Get(caller.Agent.Id), caller.Agent))
                throw new UnauthorizedAccessException("interrupting requires the exact live ancestor agent");
            if (caller.Agent.Id == childId)
                throw new UnauthorizedAccessException($"agent \"{caller.Agent.Id}\" cannot interrupt itself");
        }
        registry.InterruptExternal(childId, authority);
        if (authority is not SubagentInterruptAuthority.Ancestor ancestor) return;
        // 本地后代按同一套祖先谱系授权，不触碰外部 run 的发布/清理语义。
        var target = registry.Get(childId);
        if (target is null) return;
        if (!registry.SubagentLifecycle.IsAncestorOf(ancestor.Agent, target))
            throw new UnauthorizedAccessException(
                $"subagent \"{childId}\" is not a live descendant of agent \"{ancestor.Agent.Id}\"");
        target.Cancel(new ParentAgentCancel());
    }

    /// <inheritdoc />
    public async Task<SubagentActivation> StartExternalAsync(
        Context ownerCtx,
        string providerName,
        SubagentStartRequest request,
        SubagentDelivery delivery,
        CancellationToken cancellationToken)
    {
        ValidateExternalArguments(ownerCtx, providerName, request, delivery);
        var provider = _providers.FindProvider(providerName)
            ?? throw new InvalidOperationException($"subagent provider \"{providerName}\" is not registered");
        if (provider.IsInProcess)
        {
            throw new SubagentError(
                $"subagent provider \"{providerName}\" does not start external runs",
                "UNSUPPORTED_CAPABILITY");
        }

        return await StartExternalCoreAsync(ownerCtx, provider, request, delivery, cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateExternalArguments(
        Context ownerCtx, string providerName, SubagentStartRequest request, SubagentDelivery delivery)
    {
        ArgumentNullException.ThrowIfNull(ownerCtx);
        ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
        ArgumentNullException.ThrowIfNull(request);
        if (delivery is not SubagentDelivery.Parent and not SubagentDelivery.Caller)
            throw new ArgumentOutOfRangeException(nameof(delivery));
    }

    private async Task<SubagentActivation> StartExternalCoreAsync(
        Context ownerCtx, ISubagentProvider provider, SubagentStartRequest request, SubagentDelivery delivery,
        CancellationToken cancellationToken)
    {
        var registry = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false)
            ?? throw new InvalidOperationException("subagents.startActivation requires an agent registry");
        if (!ReferenceEquals(registry.Get(request.Parent.Id), request.Parent))
        {
            throw new InvalidOperationException("subagent parent is no longer live");
        }

        ValidateExternalRequest(provider, request);
        var lifecycle = registry.SubagentLifecycle;
        using var materialization = lifecycle.BeginMaterialization(request.Parent);
        lifecycle.ReserveSlot(materialization, _resolveMaxActiveSubagents());
        using var startCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            lifecycle.ShutdownToken,
            materialization.CancellationToken);
        var runCancellation = new CancellationTokenSource();
        using var startRegistration = startCancellation.Token.Register(runCancellation.Cancel);
        SubagentRun? run = null;
        SubagentLifecycle.ExternalResident? resident = null;
        try
        {
            var resolvedRequest = new ResolvedSubagentStartRequest
            {
                Parent = request.Parent,
                Prompt = request.Prompt,
                Cwd = ResolveExternalCwd(request.Parent, request.Cwd),
                Label = request.Label,
                AgentPreset = request.AgentPreset,
                AgentOptions = request.AgentOptions,
                OutputSchema = request.OutputSchema,
                MaxDepth = request.MaxDepth,
                CancellationToken = runCancellation.Token,
            };

            startCancellation.Token.ThrowIfCancellationRequested();
            run = await provider.StartAsync(resolvedRequest).ConfigureAwait(false)
                ?? throw new InvalidOperationException("subagent provider returned no run");
            startCancellation.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(registry.Get(request.Parent.Id), request.Parent))
            {
                throw new InvalidOperationException("subagent parent is no longer live");
            }

            resident = registry.PublishExternal(run.Id, request.Parent, runCancellation.Cancel, materialization);
            startCancellation.Token.ThrowIfCancellationRequested();
            startRegistration.Dispose();
            runCancellation.Token.ThrowIfCancellationRequested();

            var ownedRun = run;
            var ownedResident = resident;
            var runId = Guid.NewGuid();

            EmitExternalLifecycleEvent(
                request.Parent,
                SubagentLifecycleEventNames.Start,
                new SubagentRunInfo(runId, provider.Name, run.Id, Local: false));

            // ⚠️ 上游 `startExternal` 在 `materialize`（其中 emit `subagent/start`）之后、发布 catalog
            //    之前再走 `assertAdmitting(parent)` 与 `assertLiveParent(parent)`：start 监听器回调里
            //    若触发 drain／detach／replace 父代理，这里必须重新鉴权并拒绝，让 catch 回滚后端
            //    （只清一次、不留 catalog、不往 parent inbox 注入）。本仓 emit 在 publish 之后，
            //    这两道重检补在 emit 之后、构造 activation 之前，才有同样的观察后果。
            //    缺了它们，监听器内的变更会被已完成的 publish 吞掉，静默发布出一个不该存在的子代理。
            lifecycle.CheckPublicationAdmission(request.Parent);
            if (!ReferenceEquals(registry.Get(request.Parent.Id), request.Parent))
            {
                throw new SubagentError("subagent parent is no longer live", "UNAUTHORIZED");
            }

            // ⚠️ catalog 也写在重检之后（上游 `establishExternalCatalogChild` 在 assertAdmitting／
            //    assertLiveParent 之后、announce 之前）。写在重检之前会让一次被拒的发布在父会话里
            //    留下孤立记录——判据用"catalog 无痕"钉住这个顺序。
            if (delivery == SubagentDelivery.Parent)
            {
                SubagentCatalog.EstablishExternal(
                    request.Parent.Session,
                    run.Id,
                    request.Label,
                    TimeProvider.System.GetUtcNow().ToUnixTimeMilliseconds());
            }

            var activation = new SubagentActivation(
                run.Id,
                receipt => CompleteExternalActivationAsync(
                    receipt,
                    ownedRun,
                    ownedResident,
                    runCancellation,
                    registry,
                    request.Parent,
                    delivery,
                    runId,
                    provider.Name),
                runCancellation.Cancel);
            _ = ObserveExternalResultAsync(activation, ownedRun, lifecycle.ShutdownToken, runCancellation.Token);
            return activation;
        }
        catch (Exception failure)
        {
            Exception? cleanupFailure = null;
            if (run is not null)
            {
                ObserveResultFailure(run.Result);
                try
                {
                    await run.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    cleanupFailure = error;
                }
            }

            resident?.Dispose();
            runCancellation.Dispose();
            if (cleanupFailure is not null)
            {
                throw new AggregateException(failure, cleanupFailure);
            }

            ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }
    }

    private static void ValidateExternalRequest(ISubagentProvider provider, SubagentStartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request.Parent);
        ArgumentNullException.ThrowIfNull(request.Prompt);
        ArgumentNullException.ThrowIfNull(provider.Capabilities);

        var capabilities = provider.Capabilities;
        var required = request.RequiredCapabilities;
        if ((request.AgentPreset is not null || required?.SupportsAgentPreset == true)
            && (!capabilities.SupportsAgentPreset || provider.InheritsParentContext))
        {
            throw new SubagentError($"subagent provider \"{provider.Name}\" does not support independent agent preset selection",
                "UNSUPPORTED_CAPABILITY");
        }
        if ((request.AgentOptions is not null || required?.SupportsAgentOptions == true)
            && !capabilities.SupportsAgentOptions)
        {
            throw new InvalidOperationException("subagent provider does not support agent options");
        }

        if ((request.OutputSchema is not null || required?.SupportsOutputSchema == true)
            && !capabilities.SupportsOutputSchema)
        {
            throw new InvalidOperationException("subagent provider does not support output schemas");
        }

        if ((request.MaxDepth is not null || required?.SupportsDepthLimit == true)
            && !capabilities.SupportsDepthLimit)
        {
            throw new InvalidOperationException("subagent provider does not support depth limits");
        }

        if (request.MaxDepth < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request.MaxDepth));
        }
    }

    private string ResolveExternalCwd(IAgent parent, string? requestedCwd)
    {
        var directories = _ctx.Get<WorkingDirectoryService>(
            WorkingDirectoryService.ServiceName,
            strict: false);
        var parentCwd = directories?.Get(parent.Session) ?? Environment.CurrentDirectory;
        if (string.IsNullOrWhiteSpace(requestedCwd))
        {
            return parentCwd;
        }

        return Path.IsPathFullyQualified(requestedCwd)
            ? requestedCwd
            : Path.GetFullPath(requestedCwd, parentCwd);
    }

    private async Task ObserveExternalResultAsync(SubagentActivation activation, SubagentRun run,
        CancellationToken shutdown, CancellationToken interrupt)
    {
        using var stopWaiting = CancellationTokenSource.CreateLinkedTokenSource(shutdown, interrupt);
        try
        {
            await run.Result.WaitAsync(stopWaiting.Token).ConfigureAwait(false);
        }
        catch
        {
            // The activation result carries provider failures after cleanup.
        }

        try
        {
            await (shutdown.IsCancellationRequested ? activation.DisposeAsync() : activation.CompleteExternalAsync())
                .ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            _ctx.Logger.Log(
                LogLevel.Warning,
                $"external subagent \"{activation.ChildId}\" completion cleanup failed");
            _ctx.Logger.Error(failure);
        }
    }

    private static void ObserveResultFailure(Task<SubagentResult> result)
    {
        _ = result.ContinueWith(
            static task => _ = task.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void EmitExternalLifecycleEvent(IAgent parent, string eventName, object payload) =>
        AgentEvents.For(_ctx, parent).EmitNamed(eventName, payload);

    private async Task CompleteExternalActivationAsync(
        SubagentActivation activation,
        SubagentRun run,
        SubagentLifecycle.ExternalResident resident,
        CancellationTokenSource runCancellation,
        AgentRegistry registry,
        IAgent parent,
        SubagentDelivery delivery,
        Guid runId,
        string providerName)
    {
        // A canceled provider may settle its result only once disposal starts.
        Exception? cleanupFailure = null;
        try
        {
            await run.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            cleanupFailure = error;
        }

        SubagentResult? result = null;
        Exception? resultFailure = null;
        try
        {
            // 上游在 run handle 的结算处对 provider 诊断做 4096 字节截断（normalizeSubagentDiagnostic），
            // 不让一条超长诊断把整个结果打成失败。
            result = SubagentDiagnostics.Normalize(await run.Result.ConfigureAwait(false));
        }
        catch (Exception error)
        {
            resultFailure = error;
        }
        finally
        {
            resident.Dispose();
            runCancellation.Dispose();
        }

        EmitExternalLifecycleEvent(
            parent,
            SubagentLifecycleEventNames.End,
            new SubagentRunEndInfo(
                runId,
                providerName,
                run.Id,
                Local: false,
                resultFailure is null && cleanupFailure is null
                    ? result?.StopReason ?? SubagentStopReason.Error
                    : SubagentStopReason.Error,
                result?.Output));

        if (delivery == SubagentDelivery.Parent && result is not null)
        {
            NotifySettlement(parent, run.Id.Value, result);
        }

        if (resultFailure is null)
        {
            activation.ResultSource.TrySetResult(result!);
        }
        else
        {
            activation.ResultSource.TrySetException(resultFailure);
            ObserveResultFailure(activation.Result);
        }

        if (cleanupFailure is not null)
        {
            ExceptionDispatchInfo.Capture(cleanupFailure).Throw();
        }
    }

    /// <inheritdoc />
    public async Task<SubagentActivation> StartLocalAsync(
        Context ownerCtx,
        IAgent parent,
        CreateAgentOptions options,
        UserMessage initialMessage)
    {
        ArgumentNullException.ThrowIfNull(ownerCtx);
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(initialMessage);

        var registry = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false)
            ?? throw new InvalidOperationException("subagents.startActivation requires an agent registry");
        if (!ReferenceEquals(registry.Get(parent.Id), parent))
        {
            throw new InvalidOperationException("subagent parent is no longer live");
        }

        var lifecycle = registry.SubagentLifecycle;
        using var materialization = lifecycle.BeginMaterialization(parent);
        lifecycle.ReserveSlot(materialization, _resolveMaxActiveSubagents());
        if (options.ContinuationDescriptor is not null)
        {
            var meta = options.Meta ?? new SessionCreationMeta();
            if (meta.ParentSession is { } declared && declared != parent.Id)
                throw new ArgumentException("continuation lineage must match the live direct parent", nameof(options));
            options = options with { Meta = meta with { ParentSession = parent.Id, IsSubagentOrigin = true } };
        }
        var handle = await registry.CreateAsync(
                ownerCtx,
                options with { ParentAgent = parent })
            .ConfigureAwait(false);
        var outputStart = handle.Agent.Session.Seq;
        if (materialization.CancellationToken.IsCancellationRequested
            || !ReferenceEquals(registry.Get(parent.Id), parent))
        {
            Exception failure = materialization.CancellationToken.IsCancellationRequested
                ? new OperationCanceledException(materialization.CancellationToken)
                : new InvalidOperationException("subagent parent is no longer live");
            await RollbackFailedStartAsync(handle, failure).ConfigureAwait(false);
            throw failure;
        }

        var continuable = options.ContinuationDescriptor?.Mode == SubagentDescriptorMode.Continuable;
        var activation = new SubagentActivation(handle, parent, continuable,
            outputStart, CloseActivationAsync);
        try
        {
            activation.InstallFailureObservers(ownerCtx);
            materialization.CancellationToken.ThrowIfCancellationRequested();
            if (options.ContinuationDescriptor is { } descriptor)
            {
                var snapshot = continuable ? SubagentDescriptors.Snapshot(descriptor)
                    : descriptor with { Version = SubagentDescriptors.Version };
                var payload = SubagentDescriptors.ToPayload(snapshot);
                handle.Agent.Session.Append(new UnknownSessionEvent(SubagentDescriptors.EventType, JsonNodes.From(payload)));
            }
            handle.Agent.Followup(initialMessage);
            lifecycle.TrackLocalActivation(handle.Agent, activation, materialization);
        }
        catch (Exception failure)
        {
            try
            {
                await activation.DisposeFailureObserversAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupFailure)
            {
                _ctx.Logger.Log(
                    LogLevel.Warning,
                    $"subagent \"{handle.Agent.Id}\" startup observer cleanup failed after {failure.GetType().Name}");
                _ctx.Logger.Error(cleanupFailure);
            }

            await RollbackFailedStartAsync(handle, failure).ConfigureAwait(false);
            throw;
        }

        _ = ObserveNaturalSettlementAsync(activation, lifecycle);
        return activation;
    }

    private async Task ObserveNaturalSettlementAsync(
        SubagentActivation activation,
        SubagentLifecycle lifecycle)
    {
        SubagentLifecycle.Settlement settlement;
        try
        {
            settlement = await WaitForNaturalSettlementAsync(activation, lifecycle)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (activation.IsClosing)
        {
            return;
        }
        catch (Exception failure)
        {
            _ctx.Logger.Log(
                LogLevel.Warning,
                $"subagent \"{activation.ChildId}\" natural settlement failed");
            _ctx.Logger.Error(failure);

            try
            {
                await activation.DisposeAfterSettlementFailureAsync(failure).ConfigureAwait(false);
            }
            catch (Exception cleanupFailure)
            {
                _ctx.Logger.Log(
                    LogLevel.Warning,
                    $"subagent \"{activation.ChildId}\" cleanup after settlement failure failed");
                _ctx.Logger.Error(cleanupFailure);
            }

            return;
        }

        try
        {
            await activation.CloseNaturallyAsync(settlement).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            _ctx.Logger.Log(
                LogLevel.Warning,
                $"subagent \"{activation.ChildId}\" natural settlement failed");
            _ctx.Logger.Error(failure);
        }
    }

    private async Task<SubagentLifecycle.Settlement> WaitForNaturalSettlementAsync(
        SubagentActivation activation,
        SubagentLifecycle lifecycle)
    {
        var child = activation.Handle.Agent;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            lifecycle.ShutdownToken,
            activation.ClosingToken);
        var cancellationToken = linked.Token;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = lifecycle.CaptureDescendants(child);
            if (child.Status != AgentStatus.Idle)
            {
                var idle = child.WhenIdleAsync();
                var changed = lifecycle.WaitForChangeAsync(snapshot.Version, cancellationToken);
                var completed = await Task.WhenAny(idle, changed)
                    .WaitAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (ReferenceEquals(completed, idle))
                {
                    await idle.ConfigureAwait(false);
                }

                continue;
            }

            var hasPendingInbox = child.Inbox.HasPending;
            var hasUnrepresentedFailure = activation.HasUnrepresentedFailure;
            if ((hasPendingInbox && !hasUnrepresentedFailure)
                || snapshot.Pending.Count > 0
                || snapshot.Descendants.Count > 0
                || snapshot.Settlements.Count > 0)
            {
                var lifecycleChange = lifecycle.WaitForChangeAsync(snapshot.Version, cancellationToken);
                if (hasPendingInbox && !hasUnrepresentedFailure)
                {
                    var failureChange = activation.WaitForFailureChangeAsync(
                        hasUnrepresentedFailure,
                        cancellationToken);
                    await Task.WhenAny(lifecycleChange, failureChange)
                        .WaitAsync(cancellationToken)
                        .ConfigureAwait(false);
                }
                else
                {
                    await lifecycleChange.ConfigureAwait(false);
                }

                continue;
            }

            if (!lifecycle.IsCurrent(snapshot.Version))
            {
                continue;
            }

            var settlement = lifecycle.BeginSettlement(child, snapshot.Version);
            if (settlement is not null)
            {
                return settlement;
            }
            await lifecycle.WaitForChangeAsync(snapshot.Version, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task CloseActivationAsync(
        SubagentActivation activation,
        SubagentLifecycle.Settlement? settlement)
    {
        var handle = activation.Handle;
        var registry = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false)
            ?? throw new InvalidOperationException("subagents.startActivation requires an agent registry");

        if (settlement is null)
        {
            try
            {
                settlement = await BeginSettlementAsync(handle.Agent, registry.SubagentLifecycle)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (registry.SubagentLifecycle.ShutdownToken.IsCancellationRequested)
            {
            }
        }

        SubagentResult? result = null;
        Exception? captureFailure = null;
        try
        {
            result = SubagentRunResult.Capture(
                handle.Agent.Session.SnapshotEvents(activation.OutputStart),
                activation.HasUnrepresentedFailure);
            if (StructuredSubagentOutput.For(handle.Agent) is { } structured)
            {
                if (structured.Captured is { } value) result = result with { Structured = value };
                else if (result.StopReason == SubagentStopReason.Completed)
                    result = result with { StopReason = SubagentStopReason.Error };
            }
        }
        catch (Exception failure)
        {
            captureFailure = failure;
        }

        Exception? observerDisposalFailure = null;
        try
        {
            await activation.DisposeFailureObserversAsync().ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            observerDisposalFailure = failure;
        }

        Exception? disposalFailure = null;
        try
        {
            await handle.Dispose().ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            disposalFailure = failure;
        }
        finally
        {
            settlement?.Dispose();
            registry.SubagentLifecycle.ReleaseLocalActivation(handle.Agent, activation);
        }

        if (activation.Parent is { } parent)
        {
            NotifySettlement(parent, handle.Agent.Id.Value,
                result ?? new SubagentResult([], SubagentStopReason.Error), activation.Continuable);
        }

        // 上游 `finishDisposal`：先发父结算通知、再发 `subagent/end`（本地运行 `local: true`）。
        if (activation.Lifecycle is { } edge && activation.Parent is { } lifecycleParent)
        {
            EmitExternalLifecycleEvent(
                lifecycleParent,
                SubagentLifecycleEventNames.End,
                new SubagentRunEndInfo(
                    edge.RunId,
                    edge.Provider,
                    handle.Agent.Id,
                    Local: true,
                    result?.StopReason ?? SubagentStopReason.Error,
                    result?.Output));
        }

        var lateInputFailure = settlement?.InputInsertedAfterBegin == true
            ? new InvalidOperationException("subagent received new input while its activation was settling")
            : null;
        var resultFailure = captureFailure
            ?? observerDisposalFailure
            ?? activation.SettlementFailure
            ?? lateInputFailure;
        if (resultFailure is not null)
        {
            activation.ResultSource.TrySetException(resultFailure);
        }
        else
        {
            activation.ResultSource.TrySetResult(result!);
        }

        if (disposalFailure is not null)
        {
            ExceptionDispatchInfo.Capture(disposalFailure).Throw();
        }

        if (captureFailure is not null)
        {
            ExceptionDispatchInfo.Capture(captureFailure).Throw();
        }

        if (observerDisposalFailure is not null)
        {
            ExceptionDispatchInfo.Capture(observerDisposalFailure).Throw();
        }
    }

    private void NotifySettlement(IAgent parent, string childId, SubagentResult result, bool continuable = false)
    {
        var registry = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false);
        if (registry is null || !ReferenceEquals(registry.Get(parent.Id), parent)) return;

        try
        {
            var message = SubagentSettlementMessage.CreateSettlementMessage(childId, result, continuable);
            if (registry.SubagentLifecycle.IsSettlementTeardown(parent))
            {
                parent.Inject(message);
            }
            else if (parent.Status == AgentStatus.Idle)
            {
                parent.Followup(message);
            }
            else
            {
                parent.Steer(message);
            }
        }
        catch (Exception failure)
        {
            _ctx.Logger.Log(LogLevel.Warning, $"subagent \"{childId}\" settlement notice was not delivered to its parent");
            _ctx.Logger.Error(failure);
        }
    }

    private static async Task<SubagentLifecycle.Settlement?> BeginSettlementAsync(
        IAgent child,
        SubagentLifecycle lifecycle)
    {
        while (!lifecycle.ShutdownToken.IsCancellationRequested)
        {
            var snapshot = lifecycle.CaptureDescendants(child);
            var settlement = lifecycle.BeginSettlement(child, snapshot.Version);
            if (settlement is not null)
            {
                return settlement;
            }

            await lifecycle.WaitForChangeAsync(snapshot.Version, lifecycle.ShutdownToken)
                .ConfigureAwait(false);
        }

        return null;
    }

    private async Task RollbackFailedStartAsync(AgentHandle handle, Exception startFailure)
    {
        try
        {
            await handle.Dispose().ConfigureAwait(false);
        }
        catch (Exception cleanupFailure)
        {
            _ctx.Logger.Log(
                LogLevel.Warning,
                $"subagent \"{handle.Agent.Id}\" startup rollback failed after {startFailure.GetType().Name}");
            _ctx.Logger.Error(cleanupFailure);
        }
    }
}
