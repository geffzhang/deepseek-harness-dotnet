using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Sdk.Protocol;
using Dsh.Session;

// `Dsh.Session` 既是命名空间又是类名，返回类型里必须用别名消歧（CS0118，§411 同款）。
using SessionEntity = Dsh.Session.Session;

namespace Dsh.Sdk.Tests;

/// <summary>
/// §412：上游 <c>packages/sdk/server/src/server.ts:120-128</c> 构造函数 5 条订阅里的
/// 第四条 —— <c>ctx.on('session/created', (session) => { const parentSession =
/// session.header.parentSession; if (parentSession === undefined) return;
/// transport.notify('subagent.started', { parentSessionId: String(parentSession),
/// childSessionId: String(session.id) }) })</c>。
/// 判据 <c>tests/server.spec.ts:480-505</c> 逐字钉住
/// <c>{ method: 'subagent.started', params: { parentSessionId: 'main',
/// childSessionId: 'child-session' } }</c>。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 全部走真发布入口</b> <c>SessionStore.Create(id, options)</c> →
/// <c>Announce</c> → <c>session/created</c> 观察者 → bridge → sink → 帧层
/// <c>Notify</c>；带血缘的会话由 <c>SessionCreationMeta.ParentSession</c> 造出，
/// 不手搓 payload、不补 <c>IAgent</c> 替身（§400／§410 的判据）。
/// <c>session/created</c> 的实参只有 <c>{ Session }</c>。
/// </para>
/// <para>
/// <b>两条 wire 字符串都没有动态字段</b>（不像 §411 的 <c>time</c>），
/// 所以期望值整句硬编码，不引用生产常量。
/// </para>
/// <para>
/// <b>形状差见 <c>N028</c>【§412 复核】</b>：上游同一个构造函数订阅 5 条事件，
/// 本仓按片逐条挂独立入口；上游的 <c>parentSession</c> 是 fork 种子血缘，
/// 本仓对应 <c>Session.Header.ParentSession</c>；<c>subagent.finished</c> 通知仍缺。
/// </para>
/// </remarks>
public sealed class SdkSubagentStartedTests
{
    private const string NotificationMethod = "subagent.started";

    private sealed class RecordingSink : ISdkNotificationSink
    {
        public List<(string Method, JsonObject Params)> Calls { get; } = [];

        public void Notify(string method, JsonObject parameters) =>
            Calls.Add((method, (JsonObject)parameters.DeepClone()));
    }

    private static (Context Ctx, SessionStore Store, RecordingSink Sink, IEffectHandle Handle) Ready()
    {
        var ctx = new Context();
        var store = new SessionStore(ctx);
        var sink = new RecordingSink();
        var handle = SdkServer.MountSubagentStartedBridge(ctx, sink);
        return (ctx, store, sink, handle);
    }

    private static SessionEntity Child(SessionStore store, string id, string parent)
    {
        return store.Create(
            id: new SessionId(id),
            options: new CreateSessionOptions
            {
                Meta = new SessionCreationMeta { ParentSession = new SessionId(parent) },
            });
    }

    private static SessionEntity Root(SessionStore store, string id) =>
        store.Create(id: new SessionId(id));

    private static void AssertPayload(JsonObject parameters, string parentId, string childId)
    {
        Assert.Equal(
            "{\"parentSessionId\":\"" + parentId + "\",\"childSessionId\":\"" + childId + "\"}",
            parameters.ToJsonString());
    }

    [Fact]
    public void AChildSessionWithParentLineageProducesTheUpstreamNotification()
    {
        var (ctx, store, sink, handle) = Ready();
        using (handle)
        {
            var child = Child(store, "child-session", "main");

            // 正对照 1：逐字整句，两个 id 都不是硬编码常量以外的来源。
            var call = Assert.Single(sink.Calls);
            Assert.Equal(NotificationMethod, call.Method);
            AssertPayload(call.Params, "main", "child-session");
            Assert.Equal("child-session", child.Id.ToString());

            // 正对照 2：没有 parent 血缘的会话按上游 `return` 不发通知。
            var root = Root(store, "root-session");
            Assert.Null(root.Header.ParentSession);
            Assert.Single(sink.Calls);
        }
        _ = ctx;
    }

    [Fact]
    public void TwoChildrenMapBothIdsVerbatim()
    {
        var (ctx, store, sink, handle) = Ready();
        using (handle)
        {
            Child(store, "first-child", "parent-a");
            Child(store, "second-child", "parent-b");

            Assert.Equal(2, sink.Calls.Count);
            Assert.Equal(NotificationMethod, sink.Calls[0].Method);
            Assert.Equal(NotificationMethod, sink.Calls[1].Method);
            AssertPayload(sink.Calls[0].Params, "parent-a", "first-child");
            AssertPayload(sink.Calls[1].Params, "parent-b", "second-child");

            // 逐位钉两档，避免「恒用第一条的 id」也全绿。
            Assert.Equal(
                ["parent-a", "parent-b"],
                sink.Calls.Select(c => c.Params["parentSessionId"]!.GetValue<string>()).ToArray());
            Assert.Equal(
                ["first-child", "second-child"],
                sink.Calls.Select(c => c.Params["childSessionId"]!.GetValue<string>()).ToArray());
        }
        _ = ctx;
    }

    [Fact]
    public void TheHostEntryWiresTheRealJsonRpcSink()
    {
        var output = new WireOutput(new PassThroughInput());
        var transport = new JsonRpcLineTransport(new PassThroughInput(), output);
        var ctx = new Context();
        var store = new SessionStore(ctx);
        using var handle = SdkServer.MountSubagentStartedBridge(
            ctx, new JsonRpcNotificationSink(transport));

        Child(store, "child-session", "main");

        var chunk = Assert.Single(output.Chunks);
        Assert.Equal(
            "{\"jsonrpc\":\"2.0\",\"method\":\"subagent.started\",\"params\":"
            + "{\"parentSessionId\":\"main\",\"childSessionId\":\"child-session\"}}\n",
            chunk);

        // 正对照：不挂载桥的世界里，同样的 create 不写出任何帧。
        var bareCtx = new Context();
        var bareStore = new SessionStore(bareCtx);
        var bareOutput = new WireOutput(new PassThroughInput());
        _ = new JsonRpcLineTransport(new PassThroughInput(), bareOutput);
        Child(bareStore, "child-session", "main");
        Assert.Empty(bareOutput.Chunks);
    }

    [Fact]
    public void DisposingTheBridgeStopsNotificationsAndUnknownShapesAreIgnored()
    {
        var (ctx, store, sink, handle) = Ready();
        Child(store, "child-session", "main");
        var call = Assert.Single(sink.Calls);
        Assert.Equal(NotificationMethod, call.Method);
        AssertPayload(call.Params, "main", "child-session");

        handle.Dispose();
        Child(store, "after-dispose", "main");
        Assert.Single(sink.Calls); // 卸载后不再发

        // 重新挂一台，专测畸形实参：认不出的形状必须「没有意见」，绝不误发。
        var secondSink = new RecordingSink();
        using var secondHandle = SdkServer.MountSubagentStartedBridge(ctx, secondSink);
        ctx.Emit(SessionStore.CreatedEvent, "not a session");
        ctx.Emit(SessionStore.CreatedEvent);
        Assert.Empty(secondSink.Calls);

        // 正对照：同一台桥收到合法实参时真的会发，否则上面两个「没发」全是平凡绿。
        Child(store, "valid-child", "main");
        var valid = Assert.Single(secondSink.Calls);
        Assert.Equal(NotificationMethod, valid.Method);
        AssertPayload(valid.Params, "main", "valid-child");
    }

    [Fact]
    public void OnlyCreatedSessionsWithParentLineageAreBridged()
    {
        var (ctx, store, sink, handle) = Ready();
        using (handle)
        {
            var root = Root(store, "root-session");

            ctx.Emit("session/event", root, new WorkingDirectoryChangeEvent("/x"));
            ctx.Emit(SessionStore.FlushEvent, root);
            ctx.Emit("agent/status", root);
            Assert.Empty(sink.Calls);

            // 无血缘的 created 也不发（上游 `parentSession === undefined ⇒ return`）。
            Root(store, "another-root");
            Assert.Empty(sink.Calls);

            // 正对照：只有 created + parent 这一组合被桥过去。
            Child(store, "child-session", "main");
            var call = Assert.Single(sink.Calls);
            Assert.Equal(NotificationMethod, call.Method);
            AssertPayload(call.Params, "main", "child-session");
        }
    }
}
