namespace Dsh.AgentLoop;

/// <summary>Tracks descendant materializations and lineage without owning live-agent entries.</summary>
internal sealed class SubagentLifecycle(AgentRegistry registry)
{
    private readonly object _gate = new();
    private readonly Dictionary<IAgent, HashSet<IAgent>> _ancestry =
        new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Materialization> _materializations = [];
    private TaskCompletionSource _changed = NewSignal();
    private TaskCompletionSource _materializationsDrained = CompletedSignal();
    private readonly CancellationTokenSource _shutdown = new();
    private long _version;
    private bool _closed;

    internal CancellationToken ShutdownToken => _shutdown.Token;

    internal Materialization BeginMaterialization(IAgent? parent)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            if (_materializations.Count == 0)
            {
                _materializationsDrained = NewSignal();
            }

            var lineage = CaptureLineage(parent);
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
    }

    internal void AgentChanged(IAgent agent)
    {
        lock (_gate)
        {
            if (!_closed && _ancestry.ContainsKey(agent))
            {
                Signal();
            }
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
                return new Snapshot(_version, descendants, pending, ancestorsWithDescendants);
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

            drained = _materializationsDrained.Task;
        }

        _shutdown.Cancel();
        await drained.ConfigureAwait(false);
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
}
