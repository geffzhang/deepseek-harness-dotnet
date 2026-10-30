namespace Dsh.AgentLoop.Tests;

using Dsh.AgentLoop;
using Dsh.Cordis;
using Dsh.Scope;

/// <summary>
/// 融合分发器（上游 <c>tests/agent.spec.ts</c> 里 <c>describe('agentEvents()')</c> 那 3 条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>上游 3 条里,两条原样落地，一条换了方向（`C250`）。</b> 第 3 条判的是
/// "载荷里混进来的 <c>agent</c> 字段盖不掉派发器注入的那个"——那件事之所以需要判，
/// 是因为上游用 <c>{ ...payload, agent }</c> 的展开顺序来保证它。本仓的载荷由
/// <see cref="AgentEvents"/> 的强类型方法自己造，调用方**没有**地方塞一个 agent 进去，
/// 于是"盖不掉"变成了一句结构上就不成立的话。
/// </para>
/// <para>
/// <b>按"改方向而不是改判据"处理。</b> 换成判**同一件事的真需求**：主体与派发键必须是同一个
/// 代理——于是给两个代理各铸一个作用域、各挂一个监听器，对一个代理发通知，
/// 另一个代理的监听器**不该听见**，而听见的那一个看到的载荷主体必须是发的那一个。
/// 一个"根本没按作用域路由"的实现会让两侧都听见（正是上游那条用例想防的混淆的另一面），
/// 而一个"路由了但载荷主体填错"的实现会让听见的那条断言拿到另一个 id。
/// </para>
/// </remarks>
public sealed class AgentEventsTests
{
    /// <summary>逐个隔离同步抛错与返回任务的失败，而且不饿死后面的监听器。</summary>
    /// <remarks>
    /// <b>三种监听器都要在。</b> 只有抛错的那两个看不出"后面的还活着"；只有好的那个
    /// 看不出异常被接住。而两条警告的文案不同（<c>threw</c> / <c>rejected</c>），
    /// 把它们合并成一句会让"哪一类失败"这个唯一有用的信息消失。
    /// </remarks>
    [Fact]
    public async Task ContainsEachSynchronousThrowAndReturnedTaskFailure()
    {
        var ctx = new Context();
        var warnings = new WarningSink();
        ctx.Logger.AddSink(warnings);
        var heard = new List<AgentStatus>();
        var agent = new TestAgent("event", ctx);

        ctx.On(AgentEventNames.Status, _ => throw new InvalidOperationException("sync listener"));
        ctx.On(
            AgentEventNames.Status,
            _ => Task.FromException(new InvalidOperationException("async listener")));
        ctx.On(
            AgentEventNames.Status,
            args =>
            {
                heard.Add(((AgentStatusPayload)args[0]!).Status);
                return null;
            });

        AgentEvents.For(ctx, agent).EmitStatus(AgentStatus.Running);

        // 已经失败的任务在 ContinueWith 里是同步跑的；让出一次线程就够它落地。
        await Task.Yield();

        Assert.Equal([AgentStatus.Running], heard);
        Assert.Equal(
            [
                "agent event \"agent/status\" listener threw: Error: sync listener",
                "agent event \"agent/status\" listener rejected: Error: async listener",
            ],
            warnings.Messages);
    }

    /// <summary>串行分发把融合好的主体交给监听器，并逐个等待。</summary>
    [Fact]
    public async Task DispatchesSerialListenersWithTheFusedAgentSubject()
    {
        var ctx = new Context();
        var agent = new TestAgent("serial-event", ctx);
        var signal = new CancellationTokenSource().Token;
        var heard = new List<(IAgent Agent, long Turn, CancellationToken Signal)>();

        // 一个**真的**异步的监听器：串行的"等待"必须等的是它跑完，
        // 而不是它启动那一刻。返回的任务就是它被等的那一份。
        async Task<object?> ListenAsync(object?[] args)
        {
            var payload = (AgentTurnStoppingPayload)args[0]!;
            await Task.Yield();
            heard.Add((payload.Agent, payload.Turn, payload.Signal));
            return null;
        }

        ctx.On(AgentEventNames.TurnStopping, args => ListenAsync(args));

        await AgentEvents.For(ctx, agent).SerialTurnStoppingAsync(3, signal);

        Assert.Equal([(agent, 3L, signal)], heard);
    }

    /// <summary>一个代理的通知只进它自己那个作用域的监听器，主体与派发键是同一个。</summary>
    /// <remarks>
    /// <b>三个监听器，两侧都要断。</b> 只有"B 听不见"会让一个根本没发出去的实现通过；
    /// 只有"A 听见"会让一个发给所有人的实现通过。全局那一条是正对照：
    /// 未打标的监听器**照旧全局收得到**（这是载体准入的第一条规则，不是这次要改的东西）。
    /// </remarks>
    [Fact]
    public async Task DeliversEachAgentEventOnlyToListenersInsideItsOwnScope()
    {
        var ctx = new Context();
        var first = new TestAgent("first", ctx);
        var second = new TestAgent("second", ctx);
        var firstScope = Scope.Mint(ctx, first);
        var secondScope = Scope.Mint(ctx, second);
        var heard = new List<string>();

        object? Record(string who, object?[] args)
        {
            heard.Add($"{who}:{((AgentStatusPayload)args[0]!).Agent.Id.Value}");
            return null;
        }

        ctx.On(AgentEventNames.Status, args => Record("global", args));
        firstScope.Ctx.On(AgentEventNames.Status, args => Record("first", args));
        secondScope.Ctx.On(AgentEventNames.Status, args => Record("second", args));

        AgentEvents.For(ctx, first).EmitStatus(AgentStatus.Running);

        Assert.Equal(["global:first", "first:first"], heard);

        await firstScope.DisposeAsync();
        await secondScope.DisposeAsync();
    }
}
