namespace Dsh.AgentLoop;

using System.Runtime.CompilerServices;
using Dsh.Cordis;
using Dsh.Scope;

/// <summary>Host-registered preset definitions. History selects a name, never executable configuration.</summary>
public sealed class AgentPresetComposition
{
    public const string ServiceName = "agentPresets";

    private readonly NamedEntries<Action<Context>> _definitions = new(name =>
        new InvalidOperationException($"agent preset \"{name}\" is already registered"));
    private readonly ConditionalWeakTable<object, Generation> _mounted = new();
    private readonly Context _host;

    public AgentPresetComposition(Context host)
    {
        _host = host;
        host.Provide(ServiceName, this);
    }

    public Action Register(string name, Action<Context> configure, Context owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(configure);
        var effect = owner.Effect(() =>
        {
            Action remove;
            lock (_definitions) remove = _definitions.Insert(name, configure);
            return (Effect)new Effect.Disposer(() =>
            {
                lock (_definitions) remove();
                return ValueTask.CompletedTask;
            });
        }, "agentPresets.register()");
        return () => effect.Dispose();
    }

    public Task ComposeAsync(Context agentScope, string name)
    {
        Action<Context> definition;
        lock (_definitions)
        {
            if (!_definitions.TryGet(name, out var found))
                throw new InvalidOperationException($"agent preset \"{name}\" is unavailable");
            definition = found;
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
