namespace Dsh.AgentLoop;

using System.Runtime.CompilerServices;
using Dsh.Cordis;
using Dsh.Scope;

/// <summary>Host-registered preset definitions. History selects a name, never executable configuration.</summary>
public sealed class AgentPresetComposition
{
    public const string ServiceName = "agentPresets";

    /// <summary>Declared preset metadata read before composing it into an agent scope.</summary>
    public sealed record AgentPresetDocument(string Name, string? Description);

    private sealed record AgentPresetEntry(string? Description, Action<Context> Configure);

    private readonly NamedEntries<AgentPresetEntry> _definitions = new(name =>
        new InvalidOperationException($"agent preset \"{name}\" is already registered"));
    private readonly ConditionalWeakTable<object, Generation> _mounted = new();
    private readonly Context _host;

    public AgentPresetComposition(Context host)
    {
        _host = host;
        host.Provide(ServiceName, this);
    }

    public Action Register(string name, Action<Context> configure, Context owner) =>
        Register(name, null, configure, owner);

    /// <summary>Registers a preset with its declared human-readable description.</summary>
    public Action Register(string name, string? description, Action<Context> configure, Context owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);
        var effect = owner.Effect(() =>
        {
            Action remove;
            lock (_definitions) remove = _definitions.Insert(name, new AgentPresetEntry(description, configure));
            return (Effect)new Effect.Disposer(() =>
            {
                lock (_definitions) remove();
                return ValueTask.CompletedTask;
            });
        }, "agentPresets.register()");
        return () => effect.Dispose();
    }

    /// <summary>Reads one declared preset document; throws when no such preset is registered.</summary>
    public AgentPresetDocument ReadDocument(string name) =>
        TryReadDocument(name, out var document)
            ? document!
            : throw new InvalidOperationException($"Unknown agent preset: {name}");

    /// <summary>Looks up one declared preset document without failing.</summary>
    public bool TryReadDocument(string name, out AgentPresetDocument? document)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (_definitions)
        {
            if (_definitions.TryGet(name, out var found))
            {
                document = new AgentPresetDocument(name, found.Description);
                return true;
            }
        }
        document = null;
        return false;
    }

    public Task ComposeAsync(Context agentScope, string name)
    {
        Action<Context> definition;
        lock (_definitions)
        {
            if (!_definitions.TryGet(name, out var found))
                throw new InvalidOperationException($"agent preset \"{name}\" is unavailable");
            definition = found.Configure;
        }
        return MountAsync(agentScope, definition);
    }

    internal void ComposeFrom(Context agentScope, IAgent parent)
    {
        if (ScopeGraph.ParentOf(parent) is { } key && _mounted.TryGetValue(key, out var generation))
            generation.Attach(agentScope);
    }

    private async Task MountAsync(Context agentScope, Action<Context> definition)
    {
        // Keep preset contributions one layer below the agent's own persona and restrictions.
        var mount = Scope.Mint(_host, new object());
        try
        {
            definition(mount.Ctx);
            var generation = new Generation(mount);
            _mounted.Add(mount.Key, generation);
            generation.Attach(agentScope);
        }
        catch (Exception failure)
        {
            try { await mount.DisposeAsync().ConfigureAwait(false); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    private sealed class Generation(Scope mount)
    {
        private int _consumers;
        private bool _retired;

        public void Attach(Context agentScope)
        {
            var agent = ScopeGraph.Of(agentScope) ?? throw new InvalidOperationException("agent preset requires an agent scope");
            agentScope.Effect(() =>
            {
                lock (this)
                {
                    if (_retired) throw new InvalidOperationException("agent preset composition has been disposed");
                    ScopeGraph.Bind(agent, mount.Key);
                    _consumers++;
                }
                return (Effect)new Effect.Disposer(() =>
                {
                    lock (this)
                    {
                        if (--_consumers != 0) return ValueTask.CompletedTask;
                        _retired = true;
                    }
                    return new ValueTask(mount.DisposeAsync());
                });
            }, "agentPresets.compose()");
        }
    }
}
