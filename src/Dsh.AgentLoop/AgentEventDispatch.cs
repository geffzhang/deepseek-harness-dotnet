namespace Dsh.AgentLoop;

using Dsh.Ai;
using Dsh.Cordis;

/// <summary><c>agent/inbox/*</c> 三条 live 通知的名字（上游字面量）。</summary>
/// <remarks>
/// <b>三条都是"通知"，不是"可拦截的钩子"。</b> 上游用 <c>ctx.emit</c> 发它们，监听器的返回值
/// 被丢掉、异常被吞掉——把这里写成 <c>bail</c>/<c>waterfall</c> 会让一个监听器能挡住一次
/// 已经落进日志的改动，而日志已经写了。
/// </remarks>
public static class AgentInboxEvents
{
    /// <summary>一条消息进了队列。</summary>
    public const string Inserted = "agent/inbox/inserted";

    /// <summary>一条消息被删掉（取消、替换、清空）。</summary>
    public const string Discarded = "agent/inbox/discarded";

    /// <summary>一批消息被某个回合领走。</summary>
    public const string Claimed = "agent/inbox/claimed";
}

/// <summary>一条消息进了队列的载荷（上游 <c>{ agent, message }</c>）。</summary>
/// <remarks>
/// <b>主体由分发器自己填，调用方填不了</b>（<c>C250</c> 的同一条纪律）：
/// <see cref="IAgentEventDispatch.Emit(string, UserMessage, long?)"/> 的签名里没有主体，
/// 于是"载荷里的主体与派发键不一致"在这层写不出来。
/// </remarks>
public sealed record AgentInboxInsertedPayload : AgentEventPayload
{
    /// <summary>刚进队列的那条消息。</summary>
    public required UserMessage Message { get; init; }
}

/// <summary>一条消息被删掉的载荷（上游 <c>{ agent, message }</c>）。</summary>
public sealed record AgentInboxDiscardedPayload : AgentEventPayload
{
    /// <summary>被删掉的那条消息。</summary>
    public required UserMessage Message { get; init; }
}

/// <summary>一批消息被领走的载荷（上游 <c>{ agent, message, turn }</c>）。</summary>
public sealed record AgentInboxClaimedPayload : AgentEventPayload
{
    /// <summary>被领走的那条消息。</summary>
    public required UserMessage Message { get; init; }

    /// <summary>领走它的回合号；<c>claimed</c> 一定有这一格。</summary>
    public required long Turn { get; init; }
}

/// <summary>把代理级通知发到 cordis 事件总线（上游 <c>agentEvents(...).emit</c>）。</summary>
/// <remarks>
/// <para>
/// <b>监听器之间互不拖累，这是上游写死的行为。</b> 上游那句注释说得直白：cordis 的
/// <c>emit</c> 用 <c>Array.map</c> 调回调，一个同步抛错会把后面的监听器全饿死，
/// 而返回的 promise 又被丢掉；"agent notifications are non-vetoing"，
/// 所以它自己解析回收集合、逐条包 try/catch。本仓落在
/// <see cref="EventService.EmitContained"/>——同一个语义（逐条隔离、失败只记日志、不等待）。
/// </para>
/// <para>
/// <b>⚠️ 两条失败合并成一条日志。</b> 上游区分 <c>threw</c> 与 <c>rejected</c>（同步抛 vs
/// promise 拒绝）；<see cref="EventService.EmitContained"/> 的回调对两种情况都只给
/// <see cref="Exception"/>，分不出来的是"它是同步抛的还是异步拒的"——而那句话对读者
/// 的唯一价值就是这个区分。所以这里写"failed"而不是猜一个（`C239`）。
/// </para>
/// </remarks>
public sealed class AgentEventDispatch : IAgentEventDispatch
{
    private readonly Context _ctx;
    private readonly Context _filtered;
    private readonly IAgent _agent;

    /// <summary>构造一个通往 <paramref name="ctx"/> 的通知出口。</summary>
    /// <param name="ctx">挂载上下文。</param>
    /// <param name="agent">这批通知的主体，也是载荷里那一格的来源。</param>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    public AgentEventDispatch(Context ctx, IAgent agent)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(agent);
        _ctx = ctx;
        _agent = agent;

        // 【§382】上游 `this: Scoped<Agent>`：通知按主体自己的作用域键路由。
        // 与 `AgentEvents.For` 同一条纪律 —— 主体与派发键是同一个 `IAgent`；
        // `ScopedCarrier.Admits` 对未打标监听器一律放行 ⇒ 既有根 ctx 监听器照收。
        _filtered = ctx.Filtered(AgentEvents.Carrier(agent).Admits);
    }

    /// <inheritdoc />
    public void Emit(string name, UserMessage message, long? turn = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(message);

        // 【§381 收窄】上游载荷是 { agent, message } 与 { agent, message, turn }。
        // 旧实现按参数位摆开 [message] / [message, turn]（`C239` 的"没有主体可放"），
        // 现在由分发器自己把主体盖进强类型载荷 —— 与 `AgentEvents.EmitStatus`
        // 同一条纪律（`C250`）：调用方（inbox）填不了主体。
        // ⚠️ 分发通道与失败文案**没变**：仍是 `EmitContained` 的 `failed` +
        // `Logger.Error(exception)`（`C251` 明确保留的全量异常）。
        // 【§382 时效标注】上句「也不按 carrier 过滤」是 §381 的时点结论，按 §337 留历史：
        // §382 逐格重判发现 carrier 过滤与 `C251` 的失败日志取舍**无关**，已落地；
        // `C239` 只剩 `threw`／`rejected` 一格，且那一格才需要用户授权推翻 `C251`。
        AgentEventPayload payload = name switch
        {
            AgentInboxEvents.Inserted => new AgentInboxInsertedPayload
            {
                Agent = _agent,
                Message = message,
            },
            AgentInboxEvents.Discarded => new AgentInboxDiscardedPayload
            {
                Agent = _agent,
                Message = message,
            },
            AgentInboxEvents.Claimed => new AgentInboxClaimedPayload
            {
                Agent = _agent,
                Message = message,
                Turn = turn ?? throw new ArgumentException(
                    "agent/inbox/claimed requires a turn", nameof(turn)),
            },
            _ => throw new ArgumentException($"unknown inbox event: {name}", nameof(name)),
        };

        // 【§382】分发上下文换成带 carrier 准入的那一层；`Dispatch` 正是读
        // `dispatchContext.EventFilter` 过滤监听器快照的。
        _filtered.Events.EmitContained(
            _filtered, name, error => WarnListenerFailure(name, error), new object?[] { payload });
    }

    private void WarnListenerFailure(string name, Exception error)
    {
        _ctx.Logger.Log(LogLevel.Warning, $"agent: an {name} listener failed");
        _ctx.Logger.Error(error);
    }
}
