using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Cordis;

namespace Dsh.Sdk;

/// <summary>
/// 上游 <c>packages/sdk/server/src/server.ts:117-119</c> 构造函数 5 条订阅里的
/// 第三条：<c>ctx.on('agent/status', ({ agent, status }) =&gt;
/// transport.notify('session.status', { sessionId: String(agent.session.id), status }))</c>。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 【§415】§410／§411 判「解不开」的第二道前置条件被证伪。</b>
/// §410:46884 与 §411:46948 写的是「判据要发 <c>agent/status</c> 就得造完整
/// <c>IAgent</c> 替身、§400 判过是补夹具」，于是换族到了 <c>session/event</c>。
/// 逐格重判后这一句不成立：① 上游 <c>server.spec.ts:465</c> 自己就是
/// <c>{ id, session } satisfies Pick&lt;Agent, 'id' | 'session'&gt; as Agent</c> 的
/// **部分替身** ＋ <c>ctx.emit('agent/status', { agent, status })</c>；
/// ② 本仓 <c>test/</c> 已有三份同形轻量 <c>TestAgent : IAgent</c>
/// （<c>AgentLoop.Tests/AgentStubs.cs:20</c>／<c>Approval.Tests/Harness.cs:28</c>／
/// <c>Session.CheckpointPolicy.Tests/Stubs.cs:99</c>），只有 <c>Id</c>／<c>Session</c>
/// 为真、其余成员一律抛；§410 尾提示本就把「复用已有替身形状、不跨测试工程引用」
/// 列为可接受路径；③ <c>Dsh.Sdk.csproj</c> 自 §400 起已引用 <c>Dsh.AgentLoop</c>，
/// 桥不需要新增工程引用；④ 全局监听器可达性由
/// <c>Dsh.AgentLoop.Tests/AgentEventsTests.cs:37-55</c> 的既有判据实证
/// （<c>new Context()</c> ＋ <c>ctx.On(AgentEventNames.Status, ...)</c> ＋
/// <c>AgentEvents.For(ctx, agent).EmitStatus(...)</c>）。
/// ⚠️ <b>本仓仍然不落 <c>IAgent</c> 的「生产」替身</b>，§400 那条判据没被推翻；
/// 被推翻的只是「因此连通知桥都不能落」这个推论。
/// </para>
/// <para>
/// <b>第一道前置条件已由 §411／§412 解决</b>：<see cref="ISdkNotificationSink"/>
/// ＋ 独立 <see cref="SdkServer.MountSessionStatusBridge(Context, ISdkNotificationSink)"/>
/// 入口，不给 <c>CreateHandlers</c> 背 transport 参数，既有变异脚本的
/// <c>HOST_WIRING</c> 锚点不失效。接缝必填（§396）。
/// </para>
/// <para>
/// <b>status 字面量的形状差</b>：上游 <c>runtime-types.ts:109</c> 是
/// <c>'idle' | 'running'</c> 字符串联合，本仓 <c>AgentContract.cs:21-28</c> 是封闭枚举
/// （注释明写「只活在进程内、不进日志、不过线」）。这条通知是它第一次过线，
/// 于是用 <c>switch</c> 表达式显式映射两档，加态时编译期就红，
/// 不靠 <c>ToString().ToLowerInvariant()</c> 猜字面量。形状差见 <c>N028</c>【§415 复核】。
/// </para>
/// <para>
/// <b>sessionId 取的是 <c>agent.session.id</c>，不是 <c>agent.id</c></b>（上游逐字）。
/// 两者在 <c>TestAgent</c> 里同源，所以判据特意用「两个不同 id 的 agent 逐位映射」
/// 来钉住「读的是哪一个」：把桥改成读 <c>payload.Agent.Id</c> 在单 agent 世界全绿，
/// 必须让 <c>Id</c> 与 <c>Session.Id</c> 在其中一台上不同才会红。
/// </para>
/// </remarks>
public static class SdkSessionStatusBridge
{
    /// <summary>上游 <c>SessionStatusNotification</c> 对应的通知方法名。</summary>
    public const string NotificationMethod = "session.status";

    /// <summary>订阅一条 <c>agent/status</c> 监听器；返回的句柄 dispose 后不再发通知。</summary>
    /// <param name="ctx">代理事件所在的宿主上下文。</param>
    /// <param name="sink">必填的通知出口（§396：不给缺省跳过留缝）。</param>
    /// <returns>监听器的 effect 句柄。</returns>
    public static IEffectHandle Mount(Context ctx, ISdkNotificationSink sink)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(sink);

        return SdkDisposers.Attach(ctx).Track(ctx.On(AgentEventNames.Status, args =>
        {
            // `AgentEvents.Emit` 只塞一个强类型载荷；认不出的形状按上游「没有意见」静默跳过。
            if (args.Length < 1 || args[0] is not AgentStatusPayload payload)
            {
                return null;
            }

            sink.Notify(NotificationMethod, new JsonObject
            {
                ["sessionId"] = payload.Agent.Session.Id.ToString(),
                ["status"] = StatusText(payload.Status),
            });
            return null;
        }));
    }

    private static string StatusText(AgentStatus status) => status switch
    {
        AgentStatus.Idle => "idle",
        AgentStatus.Running => "running",
        _ => throw new ArgumentOutOfRangeException(
            nameof(status), status, "unknown agent status"),
    };
}
