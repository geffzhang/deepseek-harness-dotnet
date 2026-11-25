using System.Text.Json.Nodes;
using Dsh.Cordis;
using Dsh.Session;

// `Dsh.Session` 既是命名空间又是类名，模式匹配里必须用别名消歧（CS0118，§411 同款）。
using SessionEntity = Dsh.Session.Session;

namespace Dsh.Sdk;

/// <summary>
/// 上游 <c>packages/sdk/server/src/server.ts:120-128</c> 构造函数 5 条订阅里的
/// 第四条：<c>session/created</c> → <c>transport.notify('subagent.started',
/// { parentSessionId, childSessionId })</c>。
/// </summary>
/// <remarks>
/// <para>
/// <b>按上游逐字：只有带 <c>parentSession</c> 血缘的会话才发通知。</b>
/// 上游读 <c>session.header.parentSession</c>，缺席直接 <c>return</c>；
/// 本仓对应 <c>Session.Header.ParentSession</c>（<c>SessionId?</c>）。
/// 判据 <c>tests/server.spec.ts:480-505</c> 用
/// <c>ctx.sessions.create(..., { meta: { parentSession: SessionId('main') } })</c>
/// 钉住 <c>{ parentSessionId: 'main', childSessionId: 'child-session' }</c>。
/// </para>
/// <para>
/// <b>不需要 <c>IAgent</c> 替身（§400/§410 的判据）：</b>
/// <c>session/created</c> 的实参只有 <c>{ Session }</c>
/// （<c>SessionStore.Announce</c> 的 <c>resolveArgs</c>／<c>invokeArgs</c> 逐字），
/// 而带 parent 的会话可由公开真入口
/// <c>SessionStore.Create(id, options)</c> ＋
/// <c>SessionCreationMeta.ParentSession</c> 造出来。
/// </para>
/// <para>
/// <b>装配形态</b>：按 §411 沉淀②，本片用**独立入口**
/// <c>SdkServer.MountSubagentStartedBridge(ctx, sink)</c>，不给
/// <c>CreateHandlers</c> 或 §411 的 <c>SdkEventBridge.Mount</c> 改签名；
/// 上游是同一个构造函数订阅 5 条，本仓按片逐条挂，这层形状差写在
/// <c>N028</c>【§412 复核】里。接缝 <c>ISdkNotificationSink</c> 必填（§396）。
/// </para>
/// </remarks>
public static class SdkSubagentStartedBridge
{
    /// <summary>上游 <c>SubagentStartedNotification</c> 对应的通知方法名。</summary>
    public const string NotificationMethod = "subagent.started";

    /// <summary>订阅一条 <c>session/created</c> 监听器；返回的句柄 dispose 后不再发通知。</summary>
    /// <param name="ctx">会话存储所在的宿主上下文。</param>
    /// <param name="sink">必填的通知出口。</param>
    /// <returns>监听器的 effect 句柄。</returns>
    public static IEffectHandle Mount(Context ctx, ISdkNotificationSink sink)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(sink);

        return SdkDisposers.Attach(ctx).Track(ctx.On(SessionStore.CreatedEvent, args =>
        {
            // `session/created` 只带 { Session }；认不出的形状按上游「没有意见」静默跳过。
            if (args.Length < 1 || args[0] is not SessionEntity session)
            {
                return null;
            }

            var parent = session.Header.ParentSession;
            if (parent is null)
            {
                return null;
            }

            sink.Notify(NotificationMethod, new JsonObject
            {
                ["parentSessionId"] = parent.Value.ToString(),
                ["childSessionId"] = session.Id.ToString(),
            });
            return null;
        }));
    }
}
