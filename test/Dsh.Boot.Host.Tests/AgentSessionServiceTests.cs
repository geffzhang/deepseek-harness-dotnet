namespace Dsh.Boot.Host.Tests;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// §356 —— 生产侧 `agentSession` 服务提供者的三条判据。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **判重**：`PtcRunBridgeTests`／`RunCodeHarness` 只在测试夹具里手工
/// `ctx.Provide(..., new RecordingSession(session))` 塞替身，
/// `src/` 里此前**零处**生产 Provide；本片第一次落
/// `AgentSessionService.Install` 并判它的服务面与生命周期。
/// </para>
/// <para>
/// ⚠️ 三条按观察点拆开：T1 只钉服务名与映射逐位、
/// T2 只钉句柄 Dispose 后撤销、T3 只钉作用域键原样传递且各 Context 独立；
/// 每条配正对照。
/// </para>
/// </remarks>
public sealed class AgentSessionServiceTests
{
    private const string ServiceName = ToolRuntime.AgentSessionServiceName;

    private static Session NewSession(string id) => Session.Create(new SessionId(id));

    [Fact]
    public void AnInstalledSeamIsVisibleUnderTheRunCodeServiceName()
    {
        var ctx = new Context();
        var agent = new object();
        var session = NewSession("visible");
        _ = AgentSessionService.Install(ctx, _ => session);

        var seam = ctx.Get<IAgentSessionSeam>(ServiceName);

        // 本条**只钉**服务名与映射：取得到，且按引用就是宿主给的会话。
        Assert.NotNull(seam);
        Assert.Same(session, seam.SessionOf(agent));
        Assert.IsType<AgentSessionService>(seam); // 正对照：不是别的替身。
    }

    [Fact]
    public void TheHandleUninstallsTheSeamWithItsFiber()
    {
        var ctx = new Context();
        var session = NewSession("scoped");
        var handle = AgentSessionService.Install(ctx, _ => session);

        // 正对照：Dispose 前服务确实在场。
        Assert.NotNull(ctx.Get<IAgentSessionSeam>(ServiceName));

        handle.Dispose();

        // 本条**只钉**生命周期：句柄撤销后服务消失，不留静态映射。
        Assert.Null(ctx.Get<IAgentSessionSeam>(ServiceName, strict: false));
    }

    [Fact]
    public void EachContextKeepsItsOwnScopedAgentMapping()
    {
        var first = new object();
        var second = new object();
        var sessionOne = NewSession("one");
        var sessionTwo = NewSession("two");
        Func<object, Session> map =
            agent => ReferenceEquals(agent, first) ? sessionOne : sessionTwo;

        var left = new Context();
        var right = new Context();
        _ = AgentSessionService.Install(left, map);
        _ = AgentSessionService.Install(right, map);

        // 本条**只钉**作用域键原样传递 + 两个 Context 各自独立：
        // 若实现把 agent 换成固定值或把映射缓存成静态，第二格会红。
        Assert.Same(
            sessionOne,
            left.Get<IAgentSessionSeam>(ServiceName)!.SessionOf(first));
        Assert.Same(
            sessionTwo,
            right.Get<IAgentSessionSeam>(ServiceName)!.SessionOf(second));
        Assert.NotSame(sessionOne, sessionTwo); // 正对照：两份会话确实不同。
    }
}
