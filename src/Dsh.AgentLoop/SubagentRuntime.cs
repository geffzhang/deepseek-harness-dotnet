namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using System.Runtime.ExceptionServices;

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

/// <summary>A receipt for one exact local activation.</summary>
public sealed class SubagentActivation
{
    private readonly object _gate = new();
    private readonly AgentHandle _handle;
    private readonly Func<SubagentActivation, SubagentLifecycle.Settlement?, Task> _close;
    private readonly CancellationTokenSource _closing = new();
    private readonly TaskCompletionSource<SubagentResult> _result =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource _failureChanged = NewSignal();
    private SessionLogOffset? _failureAt;
    private IEffectHandle? _agentErrorObserver;
    private IEffectHandle? _sessionEventObserver;
    private Task? _closeTask;
    private Exception? _settlementFailure;

    internal SubagentActivation(
        AgentHandle handle,
        SessionLogOffset outputStart,
        Func<SubagentActivation, SubagentLifecycle.Settlement?, Task> close)
    {
        _handle = handle;
        OutputStart = outputStart;
        _close = close;
    }

    /// <summary>The durable child identity.</summary>
    public SessionId ChildId => _handle.Agent.Id;

    /// <summary>The terminal result for this activation.</summary>
    public Task<SubagentResult> Result => _result.Task;

    internal AgentHandle Handle => _handle;

    internal SessionLogOffset OutputStart { get; }

    internal TaskCompletionSource<SubagentResult> ResultSource => _result;

    internal CancellationToken ClosingToken => _closing.Token;

    /// <summary>Disposes the exact handle once; concurrent calls share its outcome.</summary>
    public Task DisposeAsync() => BeginClose(settlement: null, settlementFailure: null);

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
        TaskCompletionSource completion;
        lock (_gate)
        {
            _settlementFailure ??= settlementFailure;
            if (_closeTask is not null)
            {
                settlement?.Dispose();
                return _closeTask;
            }

            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _closeTask = completion.Task;
        }

        _closing.Cancel();
        _ = CompleteCloseAsync(completion, settlement);
        return completion.Task;
    }

    private async Task CompleteCloseAsync(
        TaskCompletionSource completion,
        SubagentLifecycle.Settlement? settlement)
    {
        try
        {
            await _close(this, settlement).ConfigureAwait(false);
            completion.TrySetResult();
        }
        catch (Exception failure)
        {
            completion.TrySetException(failure);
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
public sealed class SubagentRuntime : ISubagentRuntime
{
    /// <summary>Service name for local activation operations.</summary>
    public const string ServiceName = "subagents/runtime";

    private readonly Context _ctx;

    /// <summary>Registers this runtime in its bound context.</summary>
    public SubagentRuntime(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
        _ = ctx.Provide(ServiceName, this);
    }

    /// <summary>Mounts the runtime as a context service.</summary>
    public static readonly Plugin Plugin = new(static (context, _) =>
    {
        _ = new SubagentRuntime(context);
        return Effect.None.Instance;
    }, ServiceName);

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

        var handle = await registry.CreateAsync(
                ownerCtx,
                options with { ParentAgent = parent })
            .ConfigureAwait(false);
        var outputStart = handle.Agent.Session.Seq;
        if (!ReferenceEquals(registry.Get(parent.Id), parent))
        {
            var failure = new InvalidOperationException("subagent parent is no longer live");
            await RollbackFailedStartAsync(handle, failure).ConfigureAwait(false);
            throw failure;
        }

        var activation = new SubagentActivation(handle, outputStart, CloseActivationAsync);
        try
        {
            activation.InstallFailureObservers(ownerCtx);
            handle.Agent.Followup(initialMessage);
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

        _ = ObserveNaturalSettlementAsync(activation, registry.SubagentLifecycle);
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
