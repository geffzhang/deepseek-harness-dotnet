using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;

namespace Dsh.Sdk;

/// <summary>
/// 上游 <c>server.ts:129-145</c> 的第五条订阅：<c>subagent/end</c> →
/// <c>transport.notify('subagent.finished', payload)</c>。
/// </summary>
/// <remarks>
/// <b>只报进程内子代理。</b> 上游用 <c>info.local</c> 判；仅凭 id 或血缘相像都不算——
/// 外部 provider 的孩子不在这个执行世界里。
/// <para>
/// <b>父代理从分发上下文找，不从子代理 id 猜。</b> C388 修好的 `Dispatching` 是 per-flow 的，
/// 并发 subagent 结束各看各的父；`IAgent.Ctx` 是注册过的活代理上下文，用引用相等比对。
/// 找不到父就静默跳过（上游 scoped carrier 也没有时同样没有意见）。
/// </para>
/// <para>
/// 装配形态沿用 §411 沉淀②：独立入口 <c>SdkServer.MountSubagentFinishedBridge</c>，
/// 不改 `CreateHandlers` 签名；`ISdkNotificationSink` 必填。
/// </para>
/// </remarks>
public static class SdkSubagentFinishedBridge
{
    /// <summary>上游 <c>SubagentFinishedNotification</c> 的通知方法名。</summary>
    public const string NotificationMethod = "subagent.finished";

    /// <summary>事件名（上游字面量）。</summary>
    public const string EventName = "subagent/end";

    /// <summary>订阅一条监听器；返回的句柄 dispose 后不再发通知。</summary>
    /// <param name="ctx">宿主上下文；必须能读到 `agents` 服务。</param>
    /// <param name="sink">必填通知出口。</param>
    /// <param name="maxTokensAsSuccess">max-tokens 是否算成功（上游同名部署选项）。</param>
    public static IEffectHandle Mount(
        Context ctx, ISdkNotificationSink sink, bool maxTokensAsSuccess = false)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(sink);

        return SdkDisposers.Attach(ctx).Track(ctx.On(EventName, args =>
        {
            if (args.Length < 1 || args[0] is not SubagentEndInfo info || !info.Local)
            {
                return null;
            }

            var parentContext = ctx.Events.Dispatching;
            var parent = parentContext is null
                ? null
                : ctx.Get<AgentRegistry>(AgentRegistry.ServiceName, strict: false)
                    ?.List().FirstOrDefault(agent => ReferenceEquals(agent.Ctx, parentContext));
            if (parent is null)
            {
                return null;
            }

            var payload = new JsonObject
            {
                ["provider"] = info.Provider,
                ["agentId"] = info.Id.Value,
                ["parentSessionId"] = parent.Id.Value,
                ["childSessionId"] = info.Id.Value,
                ["status"] = StatusOf(info.StopReason, maxTokensAsSuccess),
                ["stopReason"] = info.StopReason,
            };
            if (info.LastAssistantMessage is { Count: > 0 })
            {
                payload["lastAssistantMessage"] = Project(info.LastAssistantMessage);
            }

            sink.Notify(NotificationMethod, payload);
            return null;
        }));
    }

    private static string StatusOf(string stopReason, bool maxTokensAsSuccess) =>
        stopReason == "completed" || (stopReason == "max-tokens" && maxTokensAsSuccess)
            ? "ok"
            : "error";

    private static JsonArray Project(IReadOnlyList<ContentBlock> blocks)
    {
        var result = new JsonArray();
        foreach (var block in blocks)
        {
            // 通知只承诺文本块；其它块如实 omitted，不把未知形状伪装成文本。
            if (block is TextBlock text)
            {
                // ⚠️ Add<T> 直接吃 JsonObject 会触发 IL2026/IL3050（AOT 警告即错误）；
                //    显式转成 JsonNode，让泛型实参是框架已知的节点类型。
                result.Add((JsonNode)new JsonObject { ["type"] = "text", ["text"] = text.Text });
            }
        }

        return result;
    }
}
