using System.Text.Json.Nodes;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Sdk.Protocol;
using Dsh.Session;

// `Dsh.Session` 既是命名空间又是类名，替身的属性类型必须用别名消歧（CS0118，§411 同款）。
using SessionEntity = Dsh.Session.Session;

namespace Dsh.Sdk.Tests;

/// <summary>
/// §415：上游 <c>packages/sdk/server/src/server.ts:117-119</c> 构造函数 5 条订阅里的
/// 第三条 —— <c>ctx.on('agent/status', ({ agent, status }) =&gt; transport.notify(
/// 'session.status', { sessionId: String(agent.session.id), status }))</c>。
/// 逐字判据见 <c>tests/server.spec.ts:471-474</c>（running／idle 两档逐位）与
/// <c>plugin-apply.spec.ts:267-283</c>（idle 末条）。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 全部走真发布入口</b> <c>AgentEvents.For(ctx, agent).EmitStatus(status)</c> →
/// <c>AgentStatusPayload { Agent, Status }</c> → <c>agent/status</c> 观察者 → bridge →
/// sink → 帧层 <c>Notify</c>。载荷由 <c>Dsh.AgentLoop.AgentEvents</c> 自己造，
/// 判据不手搓 payload。全局监听器可达性由
/// <c>Dsh.AgentLoop.Tests/AgentEventsTests.cs:37-55</c> 的既有判据实证。
/// </para>
/// <para>
/// <b>替身形状逐字照上游 <c>server.spec.ts:465</c></b>：那里是
/// <c>{ id, session } satisfies Pick&lt;Agent, 'id' | 'session'&gt; as Agent</c> 的
/// 部分替身 ＋ <c>ctx.emit('agent/status', ...)</c>；C# 必须实现整个接口，
/// 于是按 <c>AgentLoop.Tests/AgentStubs.cs</c>／<c>Approval.Tests/Harness.cs</c>／
/// <c>Session.CheckpointPolicy.Tests/Stubs.cs</c> 三份既有同形件的规矩：
/// 只有 <c>Id</c>／<c>Session</c> 为真，其余成员一律抛（不跨测试工程引用，§410 尾提示）。
/// <b>这不是「补夹具」</b>：§400 禁的是 <c>IAgent</c> 的「生产」替身，
/// §410／§411 把这条扩大成「因此连桥都不能落」的推论已被证伪，详见
/// <see cref="SdkSessionStatusBridge"/> 的备注。
/// </para>
/// <para>
/// <b>形状差见 <c>N028</c>【§415 复核】</b>：上游 <c>AgentStatus</c> 是
/// <c>'idle' | 'running'</c> 字符串联合，本仓是封闭枚举，桥用 <c>switch</c> 映射；
/// 上游同一个构造函数订阅 5 条，本仓按片逐条挂独立入口。
/// <c>subagent.finished</c>／<c>agent/error</c> 清 failure 仍是 <c>N016</c> 的 <c>gap</c>。
/// </para>
/// </remarks>
public sealed class SdkSessionStatusTests
{
    private const string NotificationMethod = "session.status";

    /// <summary>
    /// 上游 <c>server.spec.ts:465</c> 那份 <c>Pick&lt;Agent,'id'|'session'&gt;</c> 替身的同形副本。
    /// ⚠️ <c>Id</c> 与 <c>Session.Id</c> 可以不同：判据用两档钉住上游逐字的
    /// <c>String(agent.session.id)</c>，而不是 <c>String(agent.id)</c>。
    /// </summary>
    private sealed class StatusAgent(string id, string sessionId, Context ctx) : IAgent
    {
        public SessionId Id { get; } = new(id);

        public AgentOptions Options =>
            throw new NotSupportedException("the status bridge never reads agent options");

        public SessionEntity Session { get; } = SessionEntity.Create(new SessionId(sessionId));

        public IInbox Inbox =>
            throw new NotSupportedException("the status bridge never reads the inbox");

        public AgentStatus Status =>
            throw new NotSupportedException("the status bridge must read the payload, not the agent");

        public Context Ctx { get; } = ctx;

        public void Cancel(AgentCancelCause cause, CancelOptions? options = null) =>
            throw new NotSupportedException("the status bridge never cancels an agent");

        public Task WhenIdleAsync() =>
            throw new NotSupportedException("the status bridge never waits for idle");

        public Task<T> RunMaintenanceAsync<T>(Func<CancellationToken, Task<T>> task) =>
            throw new NotSupportedException("the status bridge never runs maintenance");

        public void Send(UserMessage message, InboxTarget target, bool wakeup) =>
            throw new NotSupportedException("the status bridge never sends input");

        public void Followup(UserMessage message) =>
            throw new NotSupportedException("the status bridge never queues input");

        public void Steer(UserMessage message) =>
            throw new NotSupportedException("the status bridge never steers an agent");

        public void Inject(UserMessage message) =>
            throw new NotSupportedException("the status bridge never injects input");
    }

    /// <summary>记录每次通知的方法名与完整参数（深拷，避免后续帧改写前一份）。</summary>
    private sealed class RecordingSink : ISdkNotificationSink
    {
        public List<(string Method, JsonObject Params)> Calls { get; } = [];

        public void Notify(string method, JsonObject parameters) =>
            Calls.Add((method, (JsonObject)parameters.DeepClone()));
    }

    private static (Context Ctx, RecordingSink Sink, IEffectHandle Handle) Ready()
    {
        var ctx = new Context();
        var sink = new RecordingSink();
        var handle = SdkServer.MountSessionStatusBridge(ctx, sink);
        return (ctx, sink, handle);
    }

    private static void Emit(Context ctx, StatusAgent agent, AgentStatus status) =>
        AgentEvents.For(ctx, agent).EmitStatus(status);

    private static void AssertPayload(
        (string Method, JsonObject Params) call, string sessionId, string status)
    {
        Assert.Equal(NotificationMethod, call.Method);
        Assert.Equal(
            "{\"sessionId\":\"" + sessionId + "\",\"status\":\"" + status + "\"}",
            call.Params.ToJsonString());
    }

    [Fact]
    public void RunningAndIdleStatusesAreNotifiedVerbatimInOrder()
    {
        var (ctx, sink, handle) = Ready();
        using (handle)
        {
            var agent = new StatusAgent("message-outcome", "message-outcome", ctx);

            // 上游 server.spec.ts:471-474 逐字：两次 emit，两条通知、顺序与字面量都逐位。
            Emit(ctx, agent, AgentStatus.Running);
            Emit(ctx, agent, AgentStatus.Idle);

            Assert.Equal(2, sink.Calls.Count);
            AssertPayload(sink.Calls[0], "message-outcome", "running");
            AssertPayload(sink.Calls[1], "message-outcome", "idle");

            // 逐位钉两档，避免「恒用第一档」或「两档都映射到同一个字面量」也全绿。
            Assert.Equal(
                ["running", "idle"],
                sink.Calls.Select(c => c.Params["status"]!.GetValue<string>()).ToArray());
        }
        Assert.Equal(2, sink.Calls.Count); // 卸载本身不再发一条
    }

    [Fact]
    public void TheSessionIdComesFromTheAgentsSessionRatherThanItsId()
    {
        var (ctx, sink, handle) = Ready();
        using (handle)
        {
            // 两台代理的 agent.id 与 session.id 各自不同，且 session.id 不是 agent.id 的后缀。
            var first = new StatusAgent("agent-one", "session-alpha", ctx);
            var second = new StatusAgent("agent-two", "session-beta", ctx);

            Emit(ctx, first, AgentStatus.Running);
            Emit(ctx, second, AgentStatus.Idle);

            Assert.Equal(2, sink.Calls.Count);
            AssertPayload(sink.Calls[0], "session-alpha", "running");
            AssertPayload(sink.Calls[1], "session-beta", "idle");

            // 逐位相等：桥若误读 `payload.Agent.Id` 会得到 ["agent-one","agent-two"] ⇒ 红；
            // 恒用第一台会话 id 也会红。
            Assert.Equal(
                ["session-alpha", "session-beta"],
                sink.Calls.Select(c => c.Params["sessionId"]!.GetValue<string>()).ToArray());
        }
    }

    [Fact]
    public void TheHostEntryWiresTheRealJsonRpcSink()
    {
        var output = new WireOutput(new PassThroughInput());
        var transport = new JsonRpcLineTransport(new PassThroughInput(), output);
        var ctx = new Context();
        using var handle = SdkServer.MountSessionStatusBridge(
            ctx, new JsonRpcNotificationSink(transport));

        var agent = new StatusAgent("main", "main", ctx);
        Emit(ctx, agent, AgentStatus.Idle);

        var chunk = Assert.Single(output.Chunks);
        Assert.Equal(
            "{\"jsonrpc\":\"2.0\",\"method\":\"session.status\",\"params\":"
            + "{\"sessionId\":\"main\",\"status\":\"idle\"}}\n",
            chunk);

        // 正对照：不挂载桥的世界里，同样的 EmitStatus 不写出任何帧。
        var bareCtx = new Context();
        var bareOutput = new WireOutput(new PassThroughInput());
        _ = new JsonRpcLineTransport(new PassThroughInput(), bareOutput);
        Emit(bareCtx, new StatusAgent("main", "main", bareCtx), AgentStatus.Idle);
        Assert.Empty(bareOutput.Chunks);
    }

    [Fact]
    public void DisposingTheBridgeStopsNotificationsAndUnknownShapesAreIgnored()
    {
        var (ctx, sink, handle) = Ready();
        var agent = new StatusAgent("main", "main", ctx);

        Emit(ctx, agent, AgentStatus.Running);
        AssertPayload(Assert.Single(sink.Calls), "main", "running");

        handle.Dispose();
        Emit(ctx, agent, AgentStatus.Idle);
        Assert.Single(sink.Calls); // 卸载后不再发

        // 重新挂一台，专测畸形实参：认不出的形状必须「没有意见」，绝不误发。
        var secondSink = new RecordingSink();
        using var secondHandle = SdkServer.MountSessionStatusBridge(ctx, secondSink);
        ctx.Emit(AgentEventNames.Status, "not a payload");
        ctx.Emit(AgentEventNames.Status);
        Assert.Empty(secondSink.Calls);

        // 正对照：同一台桥收到合法实参时真的会发，否则上面两个「没发」全是平凡绿。
        Emit(ctx, agent, AgentStatus.Idle);
        AssertPayload(Assert.Single(secondSink.Calls), "main", "idle");
    }

    [Fact]
    public void OnlyTheAgentStatusEventNameIsBridged()
    {
        var (ctx, sink, handle) = Ready();
        using (handle)
        {
            var agent = new StatusAgent("main", "main", ctx);

            ctx.Emit(SessionStore.EventEvent, agent.Session, new WorkingDirectoryChangeEvent("/x"));
            ctx.Emit(SessionStore.CreatedEvent, agent.Session);
            ctx.Emit("agent/error", new AgentStatusPayload
            {
                Agent = agent,
                Status = AgentStatus.Running,
            });
            // 载荷类型完全正确、事件名不对：钉的是「订阅事件名」而不是「认出 payload 就发」。
            ctx.Emit(AgentEventNames.Request, new AgentStatusPayload
            {
                Agent = agent,
                Status = AgentStatus.Running,
            });
            Assert.Empty(sink.Calls);

            // 正对照：只有 agent/status 这一条会被桥过去。
            Emit(ctx, agent, AgentStatus.Idle);
            AssertPayload(Assert.Single(sink.Calls), "main", "idle");
        }
    }
}
