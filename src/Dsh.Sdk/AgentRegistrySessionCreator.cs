namespace Dsh.Sdk;

using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Session;

/// <summary>
/// 生产实现：用 <see cref="AgentRegistry.CreateAsync"/> 创建一条上游
/// <c>SessionRecord</c> 里的 <c>handle</c>（<c>server.ts:398-417</c>）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 路由来自握手快照，不来自调用方。</b>上游 <c>createSession</c> 把
/// <c>provider</c>／<c>model</c>／<c>reasoningEffort</c>／<c>maxTokens</c> 从
/// <c>this.*</c> 取；本仓同样由 <see cref="SdkInitializeHandler.Route"/> 传入，
/// 与 <see cref="AgentRegistrySessionOpener.OpenAsync"/> 的 resume 支路同源。
/// </para>
/// <para>
/// <b>⚠️ 没有工厂时的形状差。</b>上游 Context 必带 <c>agents.create</c>；本仓
/// <see cref="AgentRegistry"/> 可能没装 agent-loop 工厂（<see cref="AgentRegistry.NoFactoryMessage"/>）。
/// 此时把「造不出来」折成与 <c>RequireLiveAgent</c> 同一句
/// <c>session agent was disposed outside the server</c>——从调用方看「没有工厂」
/// 与「这条会话不在场」是同一个可观察后果，也保住既有空表判据逐字不变。
/// </para>
/// </remarks>
public sealed class AgentRegistrySessionCreator : ISdkSessionCreator
{
    private readonly Context _ctx;

    /// <summary>绑定宿主上下文。</summary>
    /// <param name="ctx">能读到 `agents` 服务的上下文。</param>
    public AgentRegistrySessionCreator(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
    }

    /// <inheritdoc />
    public async Task<AgentHandle> CreateAsync(string sessionId, SdkInitializeRoute route)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(route);

        var agents = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false);
        if (agents is null)
        {
            throw Disposed(sessionId);
        }

        try
        {
            return await agents.CreateAsync(_ctx, new CreateAgentOptions
            {
                SessionId = new SessionId(sessionId),
                Meta = new SessionCreationMeta { Cwd = route.Cwd },
                AgentOptions = AgentRegistrySessionOpener.ToAgentOptions(route),
            }).ConfigureAwait(false);
        }
        catch (InvalidOperationException error)
            when (string.Equals(error.Message, AgentRegistry.NoFactoryMessage, StringComparison.Ordinal))
        {
            // ⚠️ 只折这一种；工厂里别的失败（重名、不可读存储）原样冒出去，
            //    否则「会话 id 冲突」会被误报成「代理被摘掉」。
            throw Disposed(sessionId);
        }
    }

    private static InvalidOperationException Disposed(string sessionId) =>
        new("session agent was disposed outside the server: " + sessionId);
}

/// <summary>
/// 后代排空接缝：上游 <c>ctx.get('subagents')?.drainDescendants(...)</c>
/// （<c>server.ts:319</c>）的等价物。
/// </summary>
/// <remarks>
/// <b>⚠️ 为什么独立成缝而不是给 <see cref="ISdkSessionCreator"/> 加方法：</b>
/// 上游这两个服务本来就是 <c>ctx</c> 上互不相干的两格；本仓创建走
/// <see cref="AgentRegistry.CreateAsync"/>、排空走 <see cref="AgentRegistry.DrainDescendantsAsync"/>，
/// 两者恰好同一个宿主服务，但把排空塞进 creator 会让「只想造代理的判据」被迫提供排空能力。
/// </remarks>
public interface ISdkSubagentDrainer
{
    /// <summary>在释放根句柄之前排空这些父代理的后代。</summary>
    Task DrainAsync(IReadOnlyCollection<IAgent> parents);
}

/// <summary>生产实现：把排空交给宿主 <see cref="AgentRegistry"/>。</summary>
public sealed class AgentRegistrySubagentDrainer : ISdkSubagentDrainer
{
    private readonly Context _ctx;

    /// <summary>绑定宿主上下文。</summary>
    /// <param name="ctx">能读到 `agents` 服务的上下文。</param>
    public AgentRegistrySubagentDrainer(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
    }

    /// <inheritdoc />
    public async Task DrainAsync(IReadOnlyCollection<IAgent> parents)
    {
        ArgumentNullException.ThrowIfNull(parents);
        var registry = _ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false);
        if (registry is null)
        {
            return;
        }

        await registry.DrainDescendantsAsync(parents).ConfigureAwait(false);
    }
}
