namespace Dsh.Boot.Host;

using Dsh.Cordis;
using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// §356 —— 宿主层把「主体 → 活会话」的映射注册成 `agentSession` 服务。
/// </summary>
/// <remarks>
/// <para>
/// ⚠️ **这一格此前只在测试夹具里存在**：`PtcRunBridgeTests`／
/// `RunCodeHarness` 等用 `ctx.Provide(ToolRuntime.AgentSessionServiceName,
/// new RecordingSession(session))` 手工塞替身；`src/` 里**零处** Provide。
/// 而 `PtcRunBridge.cs:928` 与 `ToolRuntime.cs:1938` 用
/// `ctx.Get&lt;IAgentSessionSeam&gt;(..., strict: false)` 消费，
/// 缺服务就抛「run_code with an Agent requires agentSession」。
/// 本片第一次落生产侧的提供者。
/// </para>
/// <para>
/// ⚠️ **用 `Context.Provide` 返回的句柄管理生命周期**：服务随 fiber 生灭，
/// 拆树时句柄 Dispose 即撤销，不留静态或全局映射（作用域键 `object` 是引用索引）。
/// </para>
/// <para>
/// ⚠️ **宿主提供映射，本类不认识代理类型**：`IAgentSessionSeam` 的
/// <c>agent</c> 是作用域键，工具层刻意不依赖 `Dsh.AgentLoop` 的 IAgent；
/// 由宿主把自己那张「主体 → 会话」表以委托形式交进来。
/// </para>
/// </remarks>
public sealed class AgentSessionService : IAgentSessionSeam
{
    private readonly Func<object, Session> _sessionOf;

    private AgentSessionService(Func<object, Session> sessionOf)
    {
        _sessionOf = sessionOf;
    }

    /// <summary>把映射注册到宿主上下文；返回随 fiber 卸载的句柄。</summary>
    /// <param name="ctx">宿主上下文。</param>
    /// <param name="sessionOf">主体作用域键 → 它的活会话（日志的耐久真源）。</param>
    public static IEffectHandle Install(Context ctx, Func<object, Session> sessionOf)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(sessionOf);

        return ctx.Provide(
            ToolRuntime.AgentSessionServiceName,
            new AgentSessionService(sessionOf));
    }

    /// <inheritdoc />
    public Session SessionOf(object agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return _sessionOf(agent);
    }
}
