namespace Dsh.AgentLoop;

using Dsh.Cordis;

/// <summary>
/// 等待一个代理的所有在世后代收敛（上游 <c>subagents.waitForChildren</c>）。
/// </summary>
/// <remarks>
/// <b>返回“是否 join 过后代工作”，不是“现在还有没有孩子”。</b> 空集立即 false；
/// 等到过后代时返回 true，让宿主重查 idle/seq，防止“刚等完就完成”的早退。
/// Parked-only descendants are left resident without counting as joined work; pending
/// materializations and active descendants are awaited and rechecked from a fresh snapshot.
/// An idle descendant with resident descendants is not awaited separately because those
/// descendants are already observed directly.
/// </remarks>
public interface ISubagentWaiter
{
    /// <summary>等这个父代理的所有在世后代稳定；返回值语义见类型注释。</summary>
    Task<bool> WaitForChildrenAsync(IAgent parent);
}

/// <summary>基于活代理注册表的 <see cref="ISubagentWaiter"/> 生产实现。</summary>
public sealed class SubagentWaiter : ISubagentWaiter
{
    /// <summary>服务名（上游字面量）。</summary>
    public const string ServiceName = "subagents";

    private readonly Context _ctx;

    /// <summary>构造即按服务名登记到自己绑定的上下文。</summary>
    public SubagentWaiter(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
        _ = ctx.Provide(ServiceName, this);
    }

    /// <summary>作为与 agents 并列的 cordis 服务挂载，生命周期归自己的 fiber。</summary>
    public static readonly Plugin Plugin = new(static (context, _) =>
    {
        _ = new SubagentWaiter(context);
        return Effect.None.Instance;
    }, ServiceName);

    /// <inheritdoc />
    public async Task<bool> WaitForChildrenAsync(IAgent parent)
    {
        ArgumentNullException.ThrowIfNull(parent);

        var registry = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false)
            ?? throw new InvalidOperationException(
                "subagents.waitForChildren requires an agent registry");
        var lifecycle = registry.SubagentLifecycle;
        var joined = false;

        while (true)
        {
            lifecycle.ShutdownToken.ThrowIfCancellationRequested();
            var snapshot = lifecycle.CaptureDescendants(parent);
            if (snapshot.Pending.Count > 0)
            {
                joined = true;
                await Task.WhenAll(snapshot.Pending.Select(static item => item.Settled))
                    .WaitAsync(lifecycle.ShutdownToken)
                    .ConfigureAwait(false);
                continue;
            }

            if (snapshot.Settlements.Count > 0)
            {
                joined = true;
                await Task.WhenAll(snapshot.Settlements.Select(static item => item.Settled))
                    .WaitAsync(lifecycle.ShutdownToken)
                    .ConfigureAwait(false);
                continue;
            }

            if (snapshot.ExternalDescendants.Count > 0)
            {
                joined = true;
                await Task.WhenAll(snapshot.ExternalDescendants.Select(static item => item.Settled))
                    .WaitAsync(lifecycle.ShutdownToken)
                    .ConfigureAwait(false);
                continue;
            }

            var active = snapshot.Descendants
                .Where(static child => child.Status != AgentStatus.Idle)
                .ToArray();
            if (active.Length > 0)
            {
                joined = true;
                var idle = Task.WhenAll(active.Select(static child => child.WhenIdleAsync()));
                var changed = lifecycle.WaitForChangeAsync(snapshot.Version, lifecycle.ShutdownToken);
                var completed = await Task.WhenAny(idle, changed)
                    .WaitAsync(lifecycle.ShutdownToken)
                    .ConfigureAwait(false);
                if (ReferenceEquals(completed, idle))
                {
                    await idle.ConfigureAwait(false);
                }

                continue;
            }

            var waitingForActivation = snapshot.Descendants.Any(
                child => !child.Inbox.HasPending
                    && !snapshot.AncestorsWithDescendants.Contains(child));
            if (waitingForActivation)
            {
                joined = true;
                await lifecycle.WaitForChangeAsync(snapshot.Version, lifecycle.ShutdownToken)
                    .ConfigureAwait(false);
                continue;
            }

            if (lifecycle.IsCurrent(snapshot.Version))
            {
                return joined;
            }
        }
    }
}
