using System.Text.Json.Nodes;
using Dsh.Cordis;
using Dsh.Sdk.Protocol;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Json;

// `Dsh.Session` 既是命名空间又是该命名空间里的类名，模式匹配里必须用别名消歧（CS0118）。
using SessionEntity = Dsh.Session.Session;

namespace Dsh.Sdk;

/// <summary>
/// 上游 <c>packages/sdk/server/src/server.ts:100-110</c> 构造函数里 5 条
/// <c>ctx.on(...)</c> 订阅中的第一条：<c>session/event</c> →
/// <c>transport.notify('session.event', { sessionId, event })</c>。
/// </summary>
/// <remarks>
/// <para>
/// <b>⚠️ 按 §356 只落这一条订阅。</b> 其余四条（<c>agent/error</c>、
/// <c>agent/status</c>、<c>session/created</c>、<c>subagent/end</c>）仍是
/// <c>N016</c> 的 <c>gap</c>；本仓 <c>SdkServer.CreateHandlers(ctx)</c> 不持有
/// transport，所以本片用<b>独立的宿主装配入口</b>
/// <see cref="SdkServer.MountEventBridge(Context, ISdkNotificationSink)"/>，
/// 不给 <c>CreateHandlers</c> 背 transport 参数。形状差见 <c>N028</c>。
/// </para>
/// <para>
/// ⚠️ **【§415 时效标注】** 按 §337 保留上一段作历史：「其余四条」里
/// <c>session/created</c> 已由 §412 落、<c>agent/status</c> 已由 §415 落，
/// 因此现在只剩 <c>agent/error</c> 与 <c>subagent/end</c> 两条仍是 <c>N016</c> 的
/// <c>gap</c>；<c>CreateHandlers</c> 不持有 transport 这一句至今成立。
/// 另，本段「<c>agent/status</c> 需要完整 <c>IAgent</c> 替身、刻意不做」是
/// §410／§411 当时换族的理由，§415 已按上游 <c>server.spec.ts:465</c> 的
/// 部分替身形状把它证伪 —— 见 <see cref="SdkSessionStatusBridge"/> 的备注。
/// </para>
/// <para>
/// ⚠️ **【§639 时效标注】** 上两段的清单再变一格，并且本文件的行为有一处实质变化：
/// ① <c>agent/error</c> 已由 §638 的 <see cref="SdkWaitFailureTable"/> 订阅（不是桥、不写通知，
/// 但那条订阅确实在），于是「五条订阅」里只剩 <c>subagent/end</c> → <c>subagent.finished</c>
/// 不在；② **本桥的句柄自 §639 起登记进 <see cref="SdkDisposers"/>**：
/// <c>shutdown</c> 会把它倒序摘掉，而不再只等 fiber 卸载（上游把五条订阅塞进
/// <c>this.disposers</c>、<c>performShutdown</c> 统一 <c>pop</c> 掉，正是这件事）。
/// 返回值不变（仍是同一个 <see cref="IEffectHandle"/>），调用方仍可提前 <c>using</c> 卸载。
/// </para>
/// <para>
/// <b>为什么这一条不需要 <c>IAgent</c> 替身（§400/§410 的判据）：</b>
/// <c>session/event</c> 的实参是 <c>{ Session, SessionEvent }</c>
/// （<c>SessionStore.ResolveEventCallbacks</c> 逐字），两个都能从公开真入口
/// <c>SessionStore.Create(...)</c> ＋ <c>Session.Append(...)</c> 造出来；
/// 而 <c>agent/status</c> 的 <c>AgentStatusPayload</c> 强制要求完整 <c>IAgent</c>，
/// 那是 §400 判过的「补夹具」，刻意不做。
/// </para>
/// <para>
/// <b>envelope 的来源：</b> 上游 <c>SessionEventNotification.event</c> 是运行时外壳
/// <c>{ type, seq, time, data }</c>；本仓 <c>SessionEvent</c> 把这层外壳与载荷合并进
/// 一个 record（见 <c>SessionEvents.cs</c> 类型文档），而
/// <see cref="SessionEventJson.Encode(SessionEvent)"/> 正是把它还原成同一份外壳的
/// 编码入口。<c>seq</c>／<c>time</c> 由 <c>Session.Append</c> 无条件覆写，调用方够不着。
/// </para>
/// </remarks>
public interface ISdkNotificationSink
{
    /// <summary>把一条通知交给宿主 transport；参数形状由调用方按协议逐字给出。</summary>
    /// <param name="method">JSON-RPC 通知方法名。</param>
    /// <param name="parameters">线上的 <c>params</c> 对象。</param>
    void Notify(string method, JsonObject parameters);
}

/// <summary>把通知接到帧层 <see cref="JsonRpcLineTransport.Notify"/> 的生产实现。</summary>
/// <param name="transport">宿主持有的帧层 transport。</param>
public sealed class JsonRpcNotificationSink(JsonRpcLineTransport transport) : ISdkNotificationSink
{
    /// <inheritdoc />
    public void Notify(string method, JsonObject parameters)
    {
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(parameters);
        transport.Notify(method, parameters);
    }
}

/// <summary>把活会话的已提交事件桥成 SDK 客户端通知。</summary>
public static class SdkEventBridge
{
    /// <summary>上游 <c>SessionEventNotification</c> 对应的通知方法名。</summary>
    public const string NotificationMethod = "session.event";

    /// <summary>订阅一条 <c>session/event</c> 监听器；返回的句柄 dispose 后不再发通知。</summary>
    /// <param name="ctx">会话存储所在的宿主上下文。</param>
    /// <param name="sink">必填的通知出口（§396：不给缺省跳过留缝）。</param>
    /// <returns>监听器的 effect 句柄。</returns>
    public static IEffectHandle Mount(Context ctx, ISdkNotificationSink sink)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(sink);

        return SdkDisposers.Attach(ctx).Track(ctx.On(SessionStore.EventEvent, args =>
        {
            // `session/flush` / `session/disposed` 只带 {Session}，插件事件也可能
            // 用别的载体；认不出的形状按上游「没有意见」静默跳过，绝不误发一条通知。
            if (args.Length < 2
                || args[0] is not SessionEntity session
                || args[1] is not SessionEvent @event)
            {
                return null;
            }

            var envelope = JsonNode.Parse(
                SessionEventJson.Encode(@event).ToString())!.AsObject();

            sink.Notify(NotificationMethod, new JsonObject
            {
                ["sessionId"] = session.Id.ToString(),
                ["event"] = envelope,
            });
            return null;
        }));
    }
}
