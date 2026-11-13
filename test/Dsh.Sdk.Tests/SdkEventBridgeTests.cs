using System.Text.Json.Nodes;

using Dsh.Cordis;
using Dsh.Sdk.Protocol;
using Dsh.Session;

namespace Dsh.Sdk.Tests;

/// <summary>
/// §411：上游 <c>packages/sdk/server/src/server.ts:100-110</c> 构造函数 5 条订阅里的
/// 第一条 —— <c>ctx.on('session/event', (session, event) => transport.notify(
/// 'session.event', { sessionId: String(session.id), event }))</c>。
/// 判据见 <c>tests/resume.spec.ts:37</c>（把 <c>params</c> 转成
/// <c>SessionEventNotification</c>）与 <c>server.spec.ts:170/:256</c>、
/// <c>plugin-apply.spec.ts:279</c>。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 全部走真发布入口</b> <c>SessionStore.Create</c> → <c>Enter</c> →
/// <c>Session.Append</c> → <c>session/event</c> 观察者 → bridge → sink → 帧层
/// <c>Notify</c>。事件实参 <c>{ Session, SessionEvent }</c> 由
/// <c>SessionStore.ResolveEventCallbacks</c> 逐字造出，判据不手搓 payload、不补
/// <c>IAgent</c> 替身（§400／§410 的判据）。
/// </para>
/// <para>
/// <b>envelope 的 <c>time</c> 是 <c>Session.Append</c> 现取的时间戳</b>，不能硬编码；
/// 其余四键（<c>type</c>／<c>seq</c>／<c>data.cwd</c>／<c>sessionId</c>）全部硬编码逐字，
/// <c>time</c> 另用 <c>appended.Time</c> 作 oracle 逐位钉住，漏写键也会红。
/// </para>
/// <para>
/// <b>形状差见 <c>N028</c></b>：上游 5 条订阅只落 1 条；<c>turn/end</c> 清
/// <c>record.failure</c> 那半边未落；envelope 由写盘格式层的
/// <c>SessionEventJson.Encode</c> 还原，不是上游运行时对象本身。
/// </para>
/// </remarks>
public sealed class SdkEventBridgeTests
{
    private const string NotificationMethod = "session.event";
    private const string ChangeType = "working-directory/change";

    /// <summary>记录每次通知的方法名与完整参数（深拷，避免后续帧改写前一份）。</summary>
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
        var handle = SdkServer.MountEventBridge(ctx, sink);
        return (ctx, store, sink, handle);
    }

    private static JsonObject Envelope(JsonObject parameters) =>
        parameters["event"] as JsonObject
        ?? throw new InvalidOperationException("notification missing event envelope");

    private static void AssertEnvelope(
        JsonObject parameters, string sessionId, long seq, string cwd, long time)
    {
        Assert.Equal(sessionId, parameters["sessionId"]?.GetValue<string>());
        var envelope = Envelope(parameters);
        Assert.Equal(ChangeType, envelope["type"]?.GetValue<string>());
        Assert.Equal(seq, envelope["seq"]?.GetValue<long>());
        Assert.Equal(time, envelope["time"]?.GetValue<long>());
        Assert.Equal(
            "{\"cwd\":" + cwd + "}",
            envelope["data"]?.ToJsonString());
    }

    [Fact]
    public void ACommittedEventProducesTheUpstreamEnvelopeVerbatim()
    {
        var (ctx, store, sink, handle) = Ready();
        using (handle)
        {
            var session = store.Create(id: new SessionId("s"));
            var first = session.Append(new WorkingDirectoryChangeEvent("/origin/project"));

            var call = Assert.Single(sink.Calls);
            Assert.Equal(NotificationMethod, call.Method);
            AssertEnvelope(call.Params, "s", 0, "\"/origin/project\"", first.Time);

            // 正对照：第二条事件的 seq 与 data 都跟着走，不是把第一条缓存下来重发。
            var second = session.Append(new WorkingDirectoryChangeEvent("/next/project"));
            Assert.Equal(2, sink.Calls.Count);
            AssertEnvelope(sink.Calls[1].Params, "s", 1, "\"/next/project\"", second.Time);
        }
        Assert.Equal(2, sink.Calls.Count); // 卸载本身不再发一条
        _ = ctx;
    }

    [Fact]
    public void TwoSessionsMapTheirOwnIdsAndSeqsVerbatim()
    {
        var (ctx, store, sink, handle) = Ready();
        using (handle)
        {
            var first = store.Create(id: new SessionId("s"));
            var second = store.Create(id: new SessionId("t"));

            var a = first.Append(new WorkingDirectoryChangeEvent("/a"));
            var b = second.Append(new WorkingDirectoryChangeEvent("/b"));

            Assert.Equal(2, sink.Calls.Count);
            Assert.Equal(NotificationMethod, sink.Calls[0].Method);
            Assert.Equal(NotificationMethod, sink.Calls[1].Method);
            AssertEnvelope(sink.Calls[0].Params, "s", 0, "\"/a\"", a.Time);
            AssertEnvelope(sink.Calls[1].Params, "t", 0, "\"/b\"", b.Time);

            // 逐位钉两条 sessionId 的顺序，避免「恒用第一个 id」也全绿。
            Assert.Equal(
                ["s", "t"],
                sink.Calls.Select(call => call.Params["sessionId"]!.GetValue<string>()).ToArray());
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
        using var handle = SdkServer.MountEventBridge(ctx, new JsonRpcNotificationSink(transport));

        var appended = store.Create(id: new SessionId("s"))
            .Append(new WorkingDirectoryChangeEvent("/origin/project"));

        var chunk = Assert.Single(output.Chunks);
        Assert.EndsWith("\n", chunk);
        var frame = JsonNode.Parse(chunk.TrimEnd('\n'))!.AsObject();
        Assert.Equal("2.0", frame["jsonrpc"]?.GetValue<string>());
        Assert.Equal(NotificationMethod, frame["method"]?.GetValue<string>());
        var parameters = frame["params"] as JsonObject
            ?? throw new InvalidOperationException("wire frame missing params");
        AssertEnvelope(parameters, "s", 0, "\"/origin/project\"", appended.Time);

        // 正对照：不挂载桥的世界里，同样的 append 不写出任何帧。
        var bareCtx = new Context();
        var bareStore = new SessionStore(bareCtx);
        var bareOutput = new WireOutput(new PassThroughInput());
        _ = new JsonRpcLineTransport(new PassThroughInput(), bareOutput);
        _ = bareStore.Create(id: new SessionId("s"))
            .Append(new WorkingDirectoryChangeEvent("/origin/project"));
        Assert.Empty(bareOutput.Chunks);
    }

    [Fact]
    public void DisposingTheBridgeStopsNotificationsAndUnknownShapesAreIgnored()
    {
        var (ctx, store, sink, handle) = Ready();
        var session = store.Create(id: new SessionId("s"));
        var baseline = session.Append(new WorkingDirectoryChangeEvent("/origin/project"));
        Assert.Single(sink.Calls);
        AssertEnvelope(sink.Calls[0].Params, "s", 0, "\"/origin/project\"", baseline.Time);

        handle.Dispose();
        session.Append(new WorkingDirectoryChangeEvent("/after/dispose"));
        Assert.Single(sink.Calls); // 卸载后不再发

        // 重新挂一台，专测畸形实参：认不出的形状必须「没有意见」，绝不误发。
        var secondSink = new RecordingSink();
        using var secondHandle = SdkServer.MountEventBridge(ctx, secondSink);
        ctx.Emit(SessionStore.EventEvent, "not a session", new WorkingDirectoryChangeEvent("/x"));
        ctx.Emit(SessionStore.EventEvent, session); // flush/disposed 那种只带 Session 的形状
        ctx.Emit(SessionStore.EventEvent, session, "not an event");
        Assert.Empty(secondSink.Calls);

        // 正对照：同一台桥收到合法实参时真的会发，否则上面三个「没发」全是平凡绿。
        var valid = session.Append(new WorkingDirectoryChangeEvent("/valid"));
        var call = Assert.Single(secondSink.Calls);
        Assert.Equal(NotificationMethod, call.Method);
        AssertEnvelope(call.Params, "s", 2, "\"/valid\"", valid.Time);
    }

    [Fact]
    public void OnlyTheSessionEventMethodIsBridged()
    {
        var (ctx, store, sink, handle) = Ready();
        using (handle)
        {
            var session = store.Create(id: new SessionId("s"));

            ctx.Emit(SessionStore.CreatedEvent, session, new WorkingDirectoryChangeEvent("/x"));
            ctx.Emit(SessionStore.FlushEvent, session, new WorkingDirectoryChangeEvent("/y"));
            ctx.Emit("agent/status", session, new WorkingDirectoryChangeEvent("/z"));
            Assert.Empty(sink.Calls);

            // 正对照：只有 session/event 这一条会被桥过去。
            var appended = session.Append(new WorkingDirectoryChangeEvent("/origin/project"));
            var call = Assert.Single(sink.Calls);
            Assert.Equal(NotificationMethod, call.Method);
            AssertEnvelope(call.Params, "s", 0, "\"/origin/project\"", appended.Time);
        }
    }
}
