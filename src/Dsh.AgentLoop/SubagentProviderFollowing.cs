namespace Dsh.AgentLoop;

using Dsh.Cordis;
using Dsh.Tools;

public sealed partial class SubagentRuntime
{
    private Action FollowProvider(Context scope, string name, AgentOptions? options,
        SubagentRouteDefaults[]? routes, IAgent parent, SubagentPresetSelection? presets,
        Func<int?>? resolveMaxDepth)
    {
        var tools = scope.Get<ToolRuntime>(ToolRuntime.ServiceName)!.At(scope);
        var gate = new object();
        bool refreshing = false, dirty = false, stopped = false;
        ISubagentProvider? mounted = null;
        Action? unmount = null;
        return scope.Effect(() => new Effect.Disposers(Subscribe()), "subagents.followProvider()").Dispose;

        IEnumerable<DisposableFn> Subscribe()
        {
            if (routes != null)
            {
                var removeDiscovery = tools.Register(CreateModelDiscoveryTool(scope, parent, routes));
                yield return () => { removeDiscovery(); return ValueTask.CompletedTask; };
            }
            yield return () => { Refresh(stop: true); return ValueTask.CompletedTask; };
            var added = _ctx.On(SubagentLifecycleEventNames.ProviderAdded, args =>
            {
                if (args[0] is ISubagentProvider provider && provider.Name == name && ReferenceEquals(provider, FindProvider(name)))
                {
                    ValidateToolProvider(provider, options, modelSelection: true, presets);
                    Refresh();
                }
                return null;
            });
            yield return added.DisposeAsync;
            var removed = _ctx.On(SubagentLifecycleEventNames.ProviderRemoved, args =>
            {
                if (Equals(args[0], name)) Refresh();
                return null;
            });
            yield return removed.DisposeAsync;
            Refresh();
        }

        // Registering or removing a tool emits tools/change synchronously. A reentrant
        // notification requests another pass instead of mounting a second definition.
        void Refresh(bool stop = false)
        {
            lock (gate)
            {
                stopped |= stop;
                dirty = true;
                if (refreshing) return;
                refreshing = true;
            }
            try
            {
                while (true)
                {
                    ISubagentProvider? current;
                    lock (gate)
                    {
                        if (!dirty)
                        {
                            refreshing = false;
                            return;
                        }
                        dirty = false;
                        current = stopped ? null : FindProvider(name);
                    }
                    if (ReferenceEquals(mounted, current)) continue;
                    unmount?.Invoke();
                    unmount = null;
                    mounted = null;
                    if (current == null) continue;
                    ValidateToolProvider(current, options, modelSelection: true, presets);
                    var depthSource = DepthSource(name, resolveMaxDepth);
                    var definition = DelegationDefinition(scope, name, options, routes, parent, current, presets, depthSource);
                    var removeTool = tools.Register(definition);
                    TrackDefinition(definition);
                    var removeGuidance = RegisterGuidanceSection(scope, definition.Name);
                    var removeDepth = RegisterDepthContext(scope, definition.Name, definition, depthSource);
                    unmount = () =>
                    {
                        UntrackDefinition(definition);
                        try { removeDepth?.Dispose(); }
                        finally
                        {
                            try { removeGuidance?.Dispose(); }
                            finally { removeTool(); }
                        }
                    };
                    mounted = current;
                }
            }
            catch
            {
                lock (gate) refreshing = false;
                throw;
            }
        }
    }
}
