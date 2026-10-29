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

    /// <summary>构造一个通往 <paramref name="ctx"/> 的通知出口。</summary>
    /// <param name="ctx">挂载上下文。</param>
    /// <exception cref="ArgumentNullException"><paramref name="ctx"/> 为 <see langword="null"/>。</exception>
    public AgentEventDispatch(Context ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        _ctx = ctx;
    }

    /// <inheritdoc />
    public void Emit(string name, UserMessage message, long? turn = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(message);

        // 上游载荷是 { message } 与 { message, turn } 两种对象形状；本仓按参数位摆开
        // （`C239` 的另一半：没有 agent 主体可放）。
        object?[] args = turn is { } turnNumber ? [message, turnNumber] : [message];
        _ctx.Events.EmitContained(_ctx, name, error => WarnListenerFailure(name, error), args);
    }

    private void WarnListenerFailure(string name, Exception error)
    {
        _ctx.Logger.Log(LogLevel.Warning, $"agent: an {name} listener failed");
        _ctx.Logger.Error(error);
    }
}
