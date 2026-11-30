namespace Dsh.AgentLoop;

using Dsh.Cordis;

/// <summary>
/// 等待一个代理的所有在世后代收敛（上游 <c>subagents.waitForChildren</c>）。
/// </summary>
/// <remarks>
/// <b>返回“是否 join 过后代工作”，不是“现在还有没有孩子”。</b> 空集立即 false；
/// 等到过后代时返回 true，让宿主重查 idle/seq，防止“刚等完就完成”的早退。
/// <para>
/// <b>本仓是最小实现。</b> 上游的 resident/materializations/ancestry/poke/drain 十件概念
/// 都还没有；这里只按 AgentRegistry 的运行时所有权（对象身份）找在世后代，
/// 并用每个后代自己的 WhenIdleAsync 判收敛。它回答不了 parked inbox、materialization
/// 屏障与 teardown 编排，那些仍按差异账记为缺口。
/// </para>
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

        var children = DescendantsOf(parent);
        if (children.Count == 0)
        {
            return false;
        }

        while (true)
        {
            await Task.WhenAll(children.Select(static child => child.WhenIdleAsync())).ConfigureAwait(false);

            var after = DescendantsOf(parent);
            if (after.Count == 0)
            {
                return true;
            }

            if (after.Count == children.Count
                && after.Select(static child => child.Id).Order().SequenceEqual(
                    children.Select(static child => child.Id).Order()))
            {
                return true;
            }

            // 等待期间有新后代发布：再来一轮，不早退。
            children = after;
        }
    }

    private IReadOnlyList<IAgent> DescendantsOf(IAgent parent)
    {
        var registry = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false)
            ?? throw new InvalidOperationException(
                "subagents.waitForChildren requires an agent registry");

        var known = registry.List();
        var found = new List<IAgent>();
        var frontier = new Queue<IAgent>();
        frontier.Enqueue(parent);
        while (frontier.Count > 0)
        {
            var current = frontier.Dequeue();
            foreach (var candidate in known)
            {
                if (ReferenceEquals(candidate, current)
                    || found.Any(existing => ReferenceEquals(existing, candidate))
                    || !registry.IsOwnedBy(candidate.Id, current))
                {
                    continue;
                }

                found.Add(candidate);
                frontier.Enqueue(candidate);
            }
        }

        return found;
    }
}
