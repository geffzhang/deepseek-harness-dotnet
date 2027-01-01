namespace Dsh.AgentLoop;

using Dsh.Session;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

/// <summary>Tracks descendant materializations and lineage without owning live-agent entries.</summary>
internal sealed class SubagentLifecycle(AgentRegistry registry)
{
    private readonly object _gate = new();
    private readonly Dictionary<IAgent, HashSet<IAgent>> _ancestry =
        new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Materialization> _materializations = [];
    private readonly ConditionalWeakTable<IAgent, ActivationPool> _rootPools = new();
    private readonly HashSet<Settlement> _settlements = [];
    private readonly Dictionary<SessionId, ExternalResident> _externalResidents = [];
    private readonly Dictionary<IAgent, SubagentActivation> _localActivations =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IAgent, HashSet<IAgent>> _closingScopes =
        new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IAgent> _drainingRoots =
        new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IAgent> _detachedDrainingRoots =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<IAgent, Settlement> _settlementsByChild =
        new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IAgent> _settlingAgents =
        new(ReferenceEqualityComparer.Instance);
    private TaskCompletionSource _changed = NewSignal();
    private TaskCompletionSource _materializationsDrained = CompletedSignal();
    private TaskCompletionSource _settlementsDrained = CompletedSignal();
    private TaskCompletionSource _externalResidentsDrained = CompletedSignal();
    private readonly CancellationTokenSource _shutdown = new();
    private long _version;
    private bool _closed;

    internal CancellationToken ShutdownToken => _shutdown.Token;

    /// <summary>上游 SubagentRuntime 配置的 <c>maxActiveSubagents</c> 默认值（volatile，每次物化实时采样）。</summary>
    internal const int DefaultMaxActiveSubagents = 8;

    // Only managed starts reserve capacity (the nested AgentRegistry factory call also
    // tracks materialization for drain, but is not a second activation).
    internal void ReserveSlot(Materialization materialization, int capacity)
    {
        lock (_gate)
        {
            materialization.Pool = ReserveSlot(materialization.Parent!, capacity);
        }
    }

    private ActivationPool ReserveSlot(IAgent parent, int capacity)
    {
        var pool = _localActivations.GetValueOrDefault(parent)?.Pool
            ?? _rootPools.GetValue(parent, static _ => new());
        pool.Reserve(capacity);
        return pool;
    }

    internal sealed class ActivationPool
    {
        private int _occupied;

        internal void Reserve(int capacity)
        {
            if (_occupied >= capacity)
                throw new SubagentError($"subagent limit reached (active child limit: {capacity}); wait for an existing child to finish or complete this work with the current agents",
                    "ACTIVATION_LIMIT_REACHED");
            _occupied++;
        }

        internal void Release() => _occupied--;
    }

    internal SubagentActivation? GetLocalActivation(IAgent agent)
    {
        lock (_gate) return _localActivations.GetValueOrDefault(agent);
    }

    internal bool HasExternalResident(SessionId id)
    {
        lock (_gate) return _externalResidents.ContainsKey(id);
    }

    internal void CheckMessagingAdmission(IAgent sender)
    {
        lock (_gate)
        {
            if (_closed || IsClosingScope(CaptureLineage(sender)))
                throw new SubagentError("subagents are draining; the operation was not admitted", "DRAINING");
            if (_settlingAgents.Contains(sender) || _localActivations.GetValueOrDefault(sender)?.IsClosing == true)
                throw new SubagentError("subagent activation is being disposed; the message was not accepted", "ACTIVATION_CLOSING");
        }
    }

    // Called with registry identity pinned. Neither settlement nor drain can pass
    // this cutoff before both participants have been reserved.
    internal InboxAdmission BeginInboxAdmission(IAgent sender, IAgent target, SubagentActivation child)
    {
        lock (_gate)
        {
            if (_closed || IsClosingScope(CaptureLineage(sender)) || IsClosingScope(CaptureLineage(target)))
                throw new SubagentError("subagents are draining; the operation was not admitted", "DRAINING");
            var origin = _localActivations.GetValueOrDefault(sender);
            var destination = _localActivations.GetValueOrDefault(target);
            if (_settlingAgents.Contains(sender) || _settlingAgents.Contains(target))
                throw new SubagentError("subagent activation is being disposed; the message was not accepted", "ACTIVATION_CLOSING");
            if (!ReferenceEquals(child, origin) && !ReferenceEquals(child, destination))
                throw new SubagentError("subagent activation is no longer live", "ACTIVATION_CLOSING");
            var reservation = new InboxAdmission(this, origin, destination);
            origin?.ReserveAdmission();
            try
            {
                destination?.ReserveAdmission();
            }
            catch
            {
                origin?.ReleaseAdmission();
                throw;
            }
            Signal();
            return reservation;
        }
    }

    internal sealed class InboxAdmission(SubagentLifecycle owner, SubagentActivation? origin,
        SubagentActivation? destination) : IDisposable
    {
        private bool _released;

        public void Dispose()
        {
            lock (owner._gate)
            {
                if (_released) return;
                _released = true;
                origin?.ReleaseAdmission();
                destination?.ReleaseAdmission();
                owner.Signal();
            }
        }
    }

    internal int TrackedLineageCount
    {
        get
        {
            lock (_gate)
            {
                return _ancestry.Count;
            }
        }
    }

    internal Materialization BeginMaterialization(IAgent? parent)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            var lineage = CaptureLineage(parent);
            if (IsClosingScope(lineage))
            {
                throw new InvalidOperationException("cannot create a child while an ancestor is draining");
            }

            if (lineage.Any(_settlingAgents.Contains))
            {
                throw new InvalidOperationException("cannot create a child while an ancestor is settling");
            }

            if (lineage.Any(agent => StructuredSubagentOutput.For(agent) is { AcceptsInput: false }))
            {
                throw new SubagentError("cannot create a child while an ancestor is submitting or has submitted its structured result", "INPUT_CLOSED");
            }

            if (_materializations.Count == 0)
            {
                _materializationsDrained = NewSignal();
            }

            var materialization = new Materialization(this, parent, lineage);
            _materializations.Add(materialization);
            Signal();
            return materialization;
        }
    }

    internal bool AgentEntered(IAgent agent, IAgent? parent)
    {
        lock (_gate)
        {
            if (_closed)
            {
                return false;
            }

            var lineage = CaptureLineage(parent);
            if (IsClosingScope(lineage))
            {
                return false;
            }

            _ancestry[agent] = lineage;
            Signal();
            return true;
        }
    }

    internal void AgentDetached(IAgent agent)
    {
        lock (_gate)
        {
            if (_closingScopes.ContainsKey(agent))
            {
                if (_drainingRoots.Contains(agent))
                {
                    _detachedDrainingRoots.Add(agent);
                }
                else
                {
                    _closingScopes.Remove(agent);
                    Signal();
                }
            }

            // Keep the captured lineage so live descendants remain discoverable after detachment.
            if (_ancestry.ContainsKey(agent))
            {
                Signal();
            }
        }

        PruneAncestry();
    }

    internal void AgentChanged(IAgent agent, bool inboxInserted = false)
    {
        lock (_gate)
        {
            if (!_closed && _ancestry.ContainsKey(agent))
            {
                if (inboxInserted && _settlementsByChild.TryGetValue(agent, out var settlement))
                {
                    settlement.MarkInputInserted();
                }

                Signal();
            }
        }
    }

    internal Settlement? BeginSettlement(IAgent child, long expectedVersion)
    {
        lock (_gate)
        {
            if (_settlementsByChild.TryGetValue(child, out var existing))
            {
                return existing;
            }

            if (_closed || _version != expectedVersion || !_ancestry.TryGetValue(child, out var lineage)
                || _localActivations.GetValueOrDefault(child)?.HasPendingAdmissions == true)
            {
                return null;
            }

            if (_settlements.Count == 0)
            {
                _settlementsDrained = NewSignal();
            }

            var settlement = new Settlement(this, child, lineage);
            _settlements.Add(settlement);
            _settlementsByChild.Add(child, settlement);
            _settlingAgents.Add(child);
            Signal();
            return settlement;
        }
    }

    internal ExternalResident PublishExternal(SessionId id, IAgent parent, Action? cancel = null, Materialization? materialization = null)
    {
        if (string.IsNullOrWhiteSpace(id.Value))
        {
            throw new ArgumentException("external subagent id must not be empty", nameof(id));
        }

        ArgumentNullException.ThrowIfNull(parent);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (_externalResidents.ContainsKey(id))
            {
                throw new InvalidOperationException($"external subagent id \"{id}\" is already in use");
            }

            var lineage = CaptureLineage(parent);
            if (IsClosingScope(lineage))
            {
                throw new InvalidOperationException("cannot publish an external child while an ancestor is draining");
            }

            if (lineage.Any(_settlingAgents.Contains))
            {
                throw new InvalidOperationException("cannot publish an external child while an ancestor is settling");
            }

            // 无受管物化的直接外部发布（测试便利路径） ride 默认容量；生产路径的容量已在 ReserveSlot 消费。
            var pool = materialization?.TakePool() ?? ReserveSlot(parent, DefaultMaxActiveSubagents);
            if (_externalResidents.Count == 0)
            {
                _externalResidentsDrained = NewSignal();
            }

            var resident = new ExternalResident(this, id, parent, lineage, cancel, pool);
            _externalResidents.Add(id, resident);
            Signal();
            return resident;
        }
    }

    internal void TrackLocalActivation(IAgent child, SubagentActivation activation, Materialization materialization)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (!_ancestry.TryGetValue(child, out var lineage))
            {
                throw new InvalidOperationException("local subagent is not registered");
            }

            if (IsClosingScope(lineage))
            {
                throw new InvalidOperationException("cannot publish a local child while an ancestor is draining");
            }

            if (!_localActivations.TryAdd(child, activation))
            {
                throw new InvalidOperationException("local subagent activation is already tracked");
            }

            activation.Pool = materialization.TakePool();
            Signal();
        }
    }

    internal void ReleaseLocalActivation(IAgent child, SubagentActivation activation)
    {
        lock (_gate)
        {
            if (_localActivations.TryGetValue(child, out var current)
                && ReferenceEquals(current, activation))
            {
                _localActivations.Remove(child);
                activation.Pool!.Release();
                Signal();
            }
        }
    }

    internal Action? TakeExternalInterruptCancellation(
        SessionId childId,
        SubagentInterruptAuthority authority)
    {
        ArgumentNullException.ThrowIfNull(authority);

        lock (_gate)
        {
            if (!_externalResidents.TryGetValue(childId, out var resident))
            {
                return null;
            }

            switch (authority)
            {
                case SubagentInterruptAuthority.Parent parent
                    when parent.ParentId == resident.Parent.Id:
                    break;
                case SubagentInterruptAuthority.Ancestor ancestor
                    when resident.Lineage.Contains(ancestor.Agent):
                    break;
                default:
                    throw new UnauthorizedAccessException(
                        $"authority cannot interrupt external subagent \"{childId}\"");
            }

            return resident.TakeCancellation();
        }
    }

    internal Func<Task> BeginDrainDescendants(
        IReadOnlyList<IAgent> roots,
        IReadOnlyList<IAgent> liveAgents)
    {
        Materialization[] pending;
        LocalDrainTarget[] localTargets;
        ExternalResident[] externalTargets;
        Settlement[] settlements;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            foreach (var root in roots)
            {
                if (!_closingScopes.ContainsKey(root))
                {
                    var members = new HashSet<IAgent>(ReferenceEqualityComparer.Instance) { root };
                    foreach (var agent in _ancestry.Keys)
                    {
                        if (_ancestry.TryGetValue(agent, out var lineage) && lineage.Contains(root))
                        {
                            members.Add(agent);
                            members.UnionWith(lineage);
                        }
                    }

                    foreach (var materialization in _materializations.Where(item => item.Lineage.Contains(root)))
                    {
                        members.UnionWith(materialization.Lineage);
                    }

                    foreach (var resident in _externalResidents.Values.Where(item => item.Lineage.Contains(root)))
                    {
                        members.UnionWith(resident.Lineage);
                    }

                    _closingScopes.Add(root, members);
                }

                _drainingRoots.Add(root);
            }

            pending = _materializations
                .Where(item => roots.Any(root => item.Lineage.Contains(root)))
                .ToArray();
            localTargets = liveAgents
                .Where(agent => roots.Any(root =>
                    _ancestry.TryGetValue(agent, out var lineage) && lineage.Contains(root)))
                .Where(agent => _localActivations.ContainsKey(agent))
                .Select(agent => new LocalDrainTarget(
                    agent,
                    _ancestry[agent].Count,
                    _localActivations[agent]))
                .ToArray();
            externalTargets = _externalResidents.Values
                .Where(item => roots.Any(root => item.Lineage.Contains(root)))
                .ToArray();
            settlements = _settlements
                .Where(item => roots.Any(root => item.Lineage.Contains(root)))
                .ToArray();
            Signal();
        }

        return () => DrainCoreAsync(roots, pending, localTargets, externalTargets, settlements);
    }

    /// <summary>按运行时谱系判断 <paramref name="ancestor"/> 是否为 <paramref name="descendant"/> 的严格祖先。</summary>
    internal bool IsAncestorOf(IAgent ancestor, IAgent descendant)
    {
        ArgumentNullException.ThrowIfNull(ancestor);
        ArgumentNullException.ThrowIfNull(descendant);
        lock (_gate)
        {
            ThrowIfClosed();
            return _ancestry.TryGetValue(descendant, out var lineage) && lineage.Contains(ancestor);
        }
    }

    internal Snapshot CaptureDescendants(IAgent parent)
    {
        while (true)
        {
            long observedVersion;
            lock (_gate)
            {
                ThrowIfClosed();
                observedVersion = _version;
            }

            var liveAgents = registry.List();
            lock (_gate)
            {
                ThrowIfClosed();
                if (_version != observedVersion)
                {
                    continue;
                }

                var descendants = liveAgents
                    .Where(agent => !ReferenceEquals(agent, parent)
                        && _ancestry.TryGetValue(agent, out var lineage)
                        && lineage.Contains(parent))
                    .ToArray();
                var descendantSet = descendants.ToHashSet(ReferenceEqualityComparer.Instance);
                var ancestorsWithDescendants = new HashSet<IAgent>(ReferenceEqualityComparer.Instance);
                foreach (var descendant in descendants)
                {
                    foreach (var ancestor in _ancestry[descendant])
                    {
                        if (descendantSet.Contains(ancestor))
                        {
                            ancestorsWithDescendants.Add(ancestor);
                        }
                    }
                }

                var pending = _materializations
                    .Where(materialization => materialization.Lineage.Contains(parent))
                    .ToArray();
                var settlements = _settlements
                    .Where(settlement => settlement.Lineage.Contains(parent))
                    .ToArray();
                var externalDescendants = _externalResidents.Values
                    .Where(resident => resident.Lineage.Contains(parent))
                    .ToArray();
                foreach (var resident in externalDescendants)
                {
                    foreach (var ancestor in resident.Lineage)
                    {
                        if (descendantSet.Contains(ancestor))
                        {
                            ancestorsWithDescendants.Add(ancestor);
                        }
                    }
                }

                return new Snapshot(
                    _version,
                    descendants,
                    externalDescendants,
                    pending,
                    settlements,
                    ancestorsWithDescendants);
            }
        }
    }

    // The snapshot is read outside this lock. Revalidate it and stage before a new
    // materialization can pass the structured admission check above.
    internal bool TryStageStructuredOutput(
        long version, StructuredSubagentOutput state, long inputVersion,
        Dsh.Tools.ToolExecution execution, System.Text.Json.Nodes.JsonObject value)
    {
        lock (_gate)
        {
            return _version == version && state.TryStage(inputVersion, execution, value);
        }
    }

    internal bool IsCurrent(long version)
    {
        lock (_gate)
        {
            return _version == version;
        }
    }

    internal Task WaitForChangeAsync(long observedVersion, CancellationToken cancellationToken)
    {
        Task changed;
        lock (_gate)
        {
            ThrowIfClosed();
            if (_version != observedVersion)
            {
                return Task.CompletedTask;
            }

            changed = _changed.Task;
        }

        return changed.WaitAsync(cancellationToken).WaitAsync(_shutdown.Token);
    }

    internal async Task DisposeAsync()
    {
        Task drained;
        lock (_gate)
        {
            if (!_closed)
            {
                _closed = true;
                Signal();
            }

            drained = Task.WhenAll(
                _materializationsDrained.Task,
                _settlementsDrained.Task,
                _externalResidentsDrained.Task);
        }

        _shutdown.Cancel();
        await drained.ConfigureAwait(false);
        lock (_gate)
        {
            _ancestry.Clear();
            _localActivations.Clear();
            _closingScopes.Clear();
            _drainingRoots.Clear();
            _detachedDrainingRoots.Clear();
            _settlementsByChild.Clear();
            _settlingAgents.Clear();
        }
    }

    private bool IsClosingScope(HashSet<IAgent> lineage) =>
        _closingScopes.Values.Any(scope => lineage.Any(scope.Contains));

    /// <summary>
    /// 外部子代理在 provider 返回之后、真正发布之前的最后一次准入复核。
    /// </summary>
    /// <remarks>
    /// <b>⚠️ 对应上游 <c>manager.startExternal</c> 在 <c>materialize</c>（其中已 emit
    /// <c>subagent/start</c>，监听器可在此期间 drain／detach／replace 父代理）之后的
    /// <c>assertAdmitting(parent)</c>。</b> 上游把 start 事件发在重检之前，让监听器里
    /// 的状态变更能被这道重检看到；本仓的 emit 在 publish 之后构造，于是这道重检补在
    /// emit 之后、返回 activation 之前，保证 start 监听器触发的 drain 能被拒绝，
    /// 走 runtime 的回滚路径（后端只清一次、catalog 不留痕）。
    /// </remarks>
    internal void CheckPublicationAdmission(IAgent parent)
    {
        lock (_gate)
        {
            if (_closed || IsClosingScope(CaptureLineage(parent)))
            {
                throw new SubagentError("subagents are draining; the operation was not admitted", "DRAINING");
            }
        }
    }

    /// <summary>结算是否落在一个已经关闭准入的祖先作用域里：此时只投递、不唤醒。</summary>
    internal bool IsSettlementTeardown(IAgent agent)
    {
        lock (_gate)
        {
            return _closed || IsClosingScope(CaptureLineage(agent));
        }
    }

    private async Task DrainCoreAsync(
        IReadOnlyList<IAgent> roots,
        IReadOnlyList<Materialization> pending,
        IReadOnlyList<LocalDrainTarget> localTargets,
        IReadOnlyList<ExternalResident> externalTargets,
        IReadOnlyList<Settlement> settlements)
    {
        var failures = new List<Exception>();
        try
        {
            foreach (var materialization in pending)
            {
                try
                {
                    materialization.Cancel();
                }
                catch (Exception failure)
                {
                    failures.Add(failure);
                }
            }

            foreach (var resident in externalTargets)
            {
                try
                {
                    resident.RequestCancel();
                }
                catch (Exception failure)
                {
                    failures.Add(failure);
                }
            }

            foreach (var target in localTargets)
            {
                try
                {
                    target.Agent.Cancel(new ParentAgentCancel());
                }
                catch (Exception failure)
                {
                    failures.Add(failure);
                }
            }

            try
            {
                await Task.WhenAll(pending.Select(static item => item.Settled))
                    .ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                failures.Add(failure);
            }

            var targets = localTargets
                .Select(target => new DrainTarget(target.Depth, target.Activation.DisposeAsync))
                .Concat(externalTargets.Select(resident =>
                    new DrainTarget(resident.Lineage.Count, () => resident.Settled)))
                .OrderByDescending(static target => target.Depth)
                .ToArray();
            foreach (var target in targets)
            {
                try
                {
                    await target.Drain().ConfigureAwait(false);
                }
                catch (Exception failure)
                {
                    failures.Add(failure);
                }
            }

            try
            {
                await Task.WhenAll(settlements.Select(static item => item.Settled))
                    .ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                failures.Add(failure);
            }
        }
        finally
        {
            lock (_gate)
            {
                foreach (var root in roots)
                {
                    _drainingRoots.Remove(root);
                    if (_detachedDrainingRoots.Remove(root))
                    {
                        _closingScopes.Remove(root);
                    }
                }

                Signal();
            }
        }

        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }

        if (failures.Count > 1)
        {
            throw new AggregateException(failures);
        }
    }

    private sealed record LocalDrainTarget(
        IAgent Agent,
        int Depth,
        SubagentActivation Activation);

    private sealed record DrainTarget(int Depth, Func<Task> Drain);

    private HashSet<IAgent> CaptureLineage(IAgent? parent)
    {
        var lineage = new HashSet<IAgent>(ReferenceEqualityComparer.Instance);
        if (parent is null)
        {
            return lineage;
        }

        lineage.Add(parent);
        if (_ancestry.TryGetValue(parent, out var parentLineage))
        {
            lineage.UnionWith(parentLineage);
        }
        else
        {
            foreach (var pending in _materializations)
            {
                if (ReferenceEquals(pending.Parent, parent))
                {
                    lineage.UnionWith(pending.Lineage);
                }
            }
        }

        return lineage;
    }

    private void Release(Materialization materialization)
    {
        lock (_gate)
        {
            if (_materializations.Remove(materialization))
            {
                materialization.TakePool()?.Release();
                if (_materializations.Count == 0)
                {
                    _materializationsDrained.TrySetResult();
                }

                Signal();
            }
        }

        materialization.Settle();
        PruneAncestry();
    }

    private void Release(Settlement settlement)
    {
        lock (_gate)
        {
            if (_settlements.Remove(settlement))
            {
                if (_settlementsByChild.TryGetValue(settlement.Child, out var current)
                    && ReferenceEquals(current, settlement))
                {
                    _settlementsByChild.Remove(settlement.Child);
                    _settlingAgents.Remove(settlement.Child);
                }

                if (_settlements.Count == 0)
                {
                    _settlementsDrained.TrySetResult();
                }

                Signal();
            }
        }

        settlement.Settle();
        PruneAncestry();
    }

    private void Release(ExternalResident resident)
    {
        lock (_gate)
        {
            if (_externalResidents.TryGetValue(resident.Id, out var current)
                && ReferenceEquals(current, resident)
                && _externalResidents.Remove(resident.Id))
            {
                resident.Pool.Release();
                if (_externalResidents.Count == 0)
                {
                    _externalResidentsDrained.TrySetResult();
                }

                Signal();
            }
        }

        resident.Settle();
        PruneAncestry();
    }

    private void PruneAncestry()
    {
        while (true)
        {
            long observedVersion;
            lock (_gate)
            {
                if (_closed)
                {
                    return;
                }

                observedVersion = _version;
            }

            var liveAgents = new HashSet<IAgent>(registry.List(), ReferenceEqualityComparer.Instance);
            lock (_gate)
            {
                if (_closed)
                {
                    return;
                }

                if (_version != observedVersion)
                {
                    continue;
                }

                var needed = new HashSet<IAgent>(liveAgents, ReferenceEqualityComparer.Instance);
                foreach (var agent in liveAgents)
                {
                    if (_ancestry.TryGetValue(agent, out var lineage))
                    {
                        needed.UnionWith(lineage);
                    }
                }

                foreach (var materialization in _materializations)
                {
                    needed.UnionWith(materialization.Lineage);
                }

                foreach (var settlement in _settlements)
                {
                    needed.Add(settlement.Child);
                    needed.UnionWith(settlement.Lineage);
                }

                foreach (var resident in _externalResidents.Values)
                {
                    needed.UnionWith(resident.Lineage);
                }

                needed.UnionWith(_settlingAgents);
                var stale = _ancestry.Keys.Where(agent => !needed.Contains(agent)).ToArray();
                if (stale.Length == 0)
                {
                    return;
                }

                foreach (var agent in stale)
                {
                    _ancestry.Remove(agent);
                }

                Signal();
                return;
            }
        }
    }

    private void Signal()
    {
        _version++;
        var previous = _changed;
        _changed = NewSignal();
        previous.TrySetResult();
    }

    private void ThrowIfClosed()
    {
        if (_closed)
        {
            throw new OperationCanceledException("subagent lifecycle is shutting down", _shutdown.Token);
        }
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static TaskCompletionSource CompletedSignal()
    {
        var signal = NewSignal();
        signal.SetResult();
        return signal;
    }

    internal sealed record Snapshot(
        long Version,
        IReadOnlyList<IAgent> Descendants,
        IReadOnlyList<ExternalResident> ExternalDescendants,
        IReadOnlyList<Materialization> Pending,
        IReadOnlyList<Settlement> Settlements,
        IReadOnlySet<IAgent> AncestorsWithDescendants);

    internal sealed class ExternalResident(
        SubagentLifecycle owner,
        SessionId id,
        IAgent parent,
        HashSet<IAgent> lineage,
        Action? cancel,
        ActivationPool pool) : IDisposable
    {
        private readonly TaskCompletionSource _settled =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _disposed;
        private int _cancelRequested;

        internal SessionId Id { get; } = id;

        internal IAgent Parent { get; } = parent;

        internal ActivationPool Pool { get; } = pool;

        internal HashSet<IAgent> Lineage { get; } =
            new(lineage, ReferenceEqualityComparer.Instance);

        internal Task Settled => _settled.Task;

        internal Action? TakeCancellation()
        {
            if (cancel is null || Interlocked.Exchange(ref _cancelRequested, 1) != 0)
            {
                return null;
            }

            return () =>
            {
                try
                {
                    cancel();
                }
                catch (ObjectDisposedException) when (_settled.Task.IsCompleted)
                {
                }
            };
        }

        internal void RequestCancel() => TakeCancellation()?.Invoke();

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Release(this);
            }
        }

        internal void Settle() => _settled.TrySetResult();
    }

    internal sealed class Materialization(
        SubagentLifecycle owner,
        IAgent? parent,
        HashSet<IAgent> lineage) : IDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();
        private readonly TaskCompletionSource _settled =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _disposed;

        internal IAgent? Parent { get; } = parent;

        internal ActivationPool? Pool { private get; set; }

        internal ActivationPool? TakePool()
        {
            var pool = Pool;
            Pool = null;
            return pool;
        }

        internal HashSet<IAgent> Lineage { get; } = lineage;

        internal Task Settled => _settled.Task;

        internal CancellationToken CancellationToken => _cancellation.Token;

        internal void Cancel()
        {
            try
            {
                _cancellation.Cancel();
            }
            catch (ObjectDisposedException) when (_settled.Task.IsCompleted)
            {
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Release(this);
            }
        }

        internal void Settle()
        {
            _settled.TrySetResult();
            _cancellation.Dispose();
        }
    }

    internal sealed class Settlement(
        SubagentLifecycle owner,
        IAgent child,
        HashSet<IAgent> lineage) : IDisposable
    {
        private readonly TaskCompletionSource _settled =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _disposed;
        private int _inputInsertedAfterBegin;

        internal HashSet<IAgent> Lineage { get; } =
            new(lineage, ReferenceEqualityComparer.Instance);

        internal IAgent Child { get; } = child;

        internal Task Settled => _settled.Task;

        internal bool InputInsertedAfterBegin =>
            Volatile.Read(ref _inputInsertedAfterBegin) != 0;

        internal void MarkInputInserted() => Volatile.Write(ref _inputInsertedAfterBegin, 1);

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Release(this);
            }
        }

        internal void Settle() => _settled.TrySetResult();
    }
}
