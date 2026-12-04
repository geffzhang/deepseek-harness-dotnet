namespace Dsh.AgentLoop;

/// <summary>Tracks descendant materializations and lineage without owning live-agent entries.</summary>
internal sealed class SubagentLifecycle(AgentRegistry registry)
{
    private readonly object _gate = new();
    private readonly Dictionary<IAgent, HashSet<IAgent>> _ancestry =
        new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Materialization> _materializations = [];
    private readonly HashSet<Settlement> _settlements = [];
    private readonly Dictionary<IAgent, Settlement> _settlementsByChild =
        new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<IAgent> _settlingAgents =
        new(ReferenceEqualityComparer.Instance);
    private TaskCompletionSource _changed = NewSignal();
    private TaskCompletionSource _materializationsDrained = CompletedSignal();
    private TaskCompletionSource _settlementsDrained = CompletedSignal();
    private readonly CancellationTokenSource _shutdown = new();
    private long _version;
    private bool _closed;

    internal CancellationToken ShutdownToken => _shutdown.Token;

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
            if (lineage.Any(_settlingAgents.Contains))
            {
                throw new InvalidOperationException("cannot create a child while an ancestor is settling");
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

            _ancestry[agent] = CaptureLineage(parent);
            Signal();
            return true;
        }
    }

    internal void AgentDetached(IAgent agent)
    {
        lock (_gate)
        {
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

                if (_closed || _version != expectedVersion || !_ancestry.TryGetValue(child, out var lineage))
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
                return new Snapshot(_version, descendants, pending, settlements, ancestorsWithDescendants);
            }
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

            drained = Task.WhenAll(_materializationsDrained.Task, _settlementsDrained.Task);
        }

        _shutdown.Cancel();
        await drained.ConfigureAwait(false);
        lock (_gate)
        {
            _ancestry.Clear();
            _settlementsByChild.Clear();
            _settlingAgents.Clear();
        }
    }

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
        IReadOnlyList<Materialization> Pending,
        IReadOnlyList<Settlement> Settlements,
        IReadOnlySet<IAgent> AncestorsWithDescendants);

    internal sealed class Materialization(
        SubagentLifecycle owner,
        IAgent? parent,
        HashSet<IAgent> lineage) : IDisposable
    {
        private readonly TaskCompletionSource _settled =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _disposed;

        internal IAgent? Parent { get; } = parent;

        internal HashSet<IAgent> Lineage { get; } = lineage;

        internal Task Settled => _settled.Task;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.Release(this);
            }
        }

        internal void Settle() => _settled.TrySetResult();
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
