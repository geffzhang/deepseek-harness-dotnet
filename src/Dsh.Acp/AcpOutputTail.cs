namespace Dsh.Acp;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Session;

/// <summary>
/// 桥内串行输出尾（上游 <c>AcpSession.outputTail</c>）：把已提交的 durable 事件按序投影成
/// <c>session/update</c> 通知，并在投影失败时保留首个错误供 in-flight prompt 归因。
/// </summary>
/// <remarks>
/// <para>
/// <b>这是孤岛的真实消费者。</b> 每条 <see cref="AssistantMessageEvent"/> 走逐块投影：
/// reasoning → thought；text/image 走 <see cref="AcpAssistantContent.AssistantBlockToAcpAsync"/>
/// （image 真实 <c>readImage</c>，text 复用同一入口）；usage 由
/// <see cref="AcpUpdates.AssistantUpdates"/> 的事实门决定。这正是上游
/// <c>assistantUpdates → assistantBlockToAcp</c> 的那条生产链。工具调用与工具结果事件分别
/// 投影成 <c>tool_call</c> 与 <c>tool_call_update</c>，同样排在这条串行尾上
/// （<see cref="DeliverToolCallAsync"/>／<see cref="DeliverToolResultAsync"/>）；工具结果逐块
/// 复用 <see cref="AcpAssistantContent.AssistantBlockToAcpAsync"/>，图片经附件服务真实读回。
/// </para>
/// <para>
/// 串行边界用一条尾任务串起来：新投递排在前一条之后，前一条失败不阻断后一条
/// （与上游 <c>previous.then(...).catch(...)</c> 同形）；<see cref="DrainAsync"/> 等尾任务完成，
/// 供 <c>deliveryDrainer</c> 在整桥卸载时排空在途投递。
/// </para>
/// <para>
/// <b>⚠️ 形状差：</b> 上游 <c>notify</c> 是异步 SDK 调用，本仓 <see cref="Notify"/> 是同步委托
/// （写一行 NDJSON/记录一帧），真实宿主用它发 wire；判据用记录出口逐帧断言，不造假通知成功。
/// </para>
/// </remarks>
public sealed class AcpOutputTail
{
    private readonly Action<string, JsonObject> _notify;
    private readonly AcpDeliveryServices? _delivery;
    private readonly Func<AcpUsageFacts?>? _usageFacts;
    private readonly Action<string, long, string>? _onFailure;
    private readonly object _tailGate = new();
    private Task _tail = Task.CompletedTask;
    private string? _firstError;

    /// <summary>构造一条输出尾。</summary>
    /// <param name="notify">真正的 wire 出口；<c>(sessionId, updateJsonObject)</c>。</param>
    /// <param name="delivery">图片投递的附件读取服务；缺席时 image 块投影为 internal 失败。</param>
    /// <param name="usageFacts">用量事实工厂；缺席时不报 <c>usage_update</c>。</param>
    /// <param name="onFailure">assistant 投影失败的归属回调 <c>(sessionId, eventTurn, failure)</c>；
    /// 缺席时失败只留在本尾的 <see cref="FirstError"/>（上游"prompt 外只记日志"的半边）。</param>
    public AcpOutputTail(
        Action<string, JsonObject> notify,
        AcpDeliveryServices? delivery = null,
        Func<AcpUsageFacts?>? usageFacts = null,
        Action<string, long, string>? onFailure = null)
    {
        ArgumentNullException.ThrowIfNull(notify);
        _notify = notify;
        _delivery = delivery;
        _usageFacts = usageFacts;
        _onFailure = onFailure;
    }

    /// <summary>首个在途投递失败的因果链；没有失败时为 null。</summary>
    public string? FirstError => Volatile.Read(ref _firstError);

    /// <summary>排一条助手消息事件到输出尾；返回这条投递的任务（不含后续排入者）。</summary>
    public Task DeliverAsync(string sessionId, AssistantMessageEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        lock (_tailGate)
        {
            var previous = _tail;
            var delivery = previous.ContinueWith(
                _ => ProjectAssistantAsync(sessionId, @event),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default).Unwrap();
            _tail = delivery;
            return delivery;
        }
    }

    /// <summary>
    /// 排一条工具调用事件到输出尾（上游 <c>onSessionEvent</c> 的 <c>tool/call</c> 分支）：
    /// 把 <see cref="ToolCallEvent"/> 投影成 <c>tool_call</c> 更新并按序通知。
    /// </summary>
    /// <param name="sessionId">通知归属的会话。</param>
    /// <param name="event">已提交的工具调用事件。</param>
    /// <returns>这条投递的任务；投影或通知失败按上游 <c>.catch(warn)</c> 吞掉且不阻断后续投递。</returns>
    public Task DeliverToolCallAsync(string sessionId, ToolCallEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        lock (_tailGate)
        {
            var previous = _tail;
            var delivery = previous.ContinueWith(
                _ => ProjectToolCall(sessionId, @event),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            _tail = delivery;
            return delivery;
        }
    }

    /// <summary>排一条工具结果事件到输出尾。</summary>
    public Task DeliverToolResultAsync(string sessionId, ToolResultEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        lock (_tailGate)
        {
            var previous = _tail;
            var delivery = previous.ContinueWith(
                _ => ProjectToolResultAsync(sessionId, @event),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default).Unwrap();
            _tail = delivery;
            return delivery;
        }
    }

    /// <summary>
    /// 排一条已构造好的标准更新到输出尾（上游 <c>outputTail.then(() =&gt; notify(...))</c>，
    /// 用于 <c>config_option_update</c> 这类不经自建投影的事件）。
    /// </summary>
    /// <param name="sessionId">通知归属的会话。</param>
    /// <param name="update">完整的 <c>session/update</c> 更新体。</param>
    /// <returns>这条更新投递的任务。</returns>
    public Task DeliverUpdateAsync(string sessionId, JsonObject update)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        ArgumentNullException.ThrowIfNull(update);
        lock (_tailGate)
        {
            var previous = _tail;
            var delivery = previous.ContinueWith(
                _ =>
                {
                    try
                    {
                        _notify(sessionId, update);
                    }
                    catch (Exception)
                    {
                        // 通知投递失败按上游 .catch(warn) 自吞：不影响之后的更新与 drain。
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            _tail = delivery;
            return delivery;
        }
    }

    /// <summary>等在途投递排空；这是 <c>deliveryDrainer</c> 的真实来源。</summary>
    public Task DrainAsync()
    {
        lock (_tailGate)
        {
            return _tail;
        }
    }

    private async Task ProjectAssistantAsync(string sessionId, AssistantMessageEvent @event)
    {
        try
        {
            // 逐块投影，顺序与上游 assistantUpdates 一致：reasoning → thought，其余块 → wire content。
            foreach (var block in @event.Message.Content)
            {
                if (block is ReasoningBlock reasoning)
                {
                    if (reasoning.Text.Length > 0)
                    {
                        _notify(sessionId, ThoughtWire(@event.Message.Id, reasoning.Text));
                    }

                    continue;
                }

                var content = await AcpAssistantContent
                    .AssistantBlockToAcpAsync(block, _delivery).ConfigureAwait(false);
                if (content is AcpTextPromptBlock text && text.Text.Length > 0)
                {
                    _notify(sessionId, MessageWire(@event.Message.Id, text.Text));
                }
                else if (content is AcpImagePromptBlock picture)
                {
                    _notify(sessionId, ImageWire(@event.Message.Id, picture));
                }
            }

            // usage 只算一次，门与 §432 的 AssistantUpdates 一致（usage + 窗口 + meter 齐备才报）。
            var usageFacts = _usageFacts?.Invoke();
            if (usageFacts is not null)
            {
                var all = AcpUpdates.AssistantUpdates(@event, usageFacts);
                foreach (var usage in all.OfType<AcpUsageUpdate>())
                {
                    _notify(sessionId, new JsonObject
                    {
                        ["sessionUpdate"] = "usage_update",
                        ["used"] = usage.Used,
                        ["size"] = usage.Size,
                    });
                }
            }
        }
        catch (Exception error)
        {
            RecordFailure(error);
            // 上游 onSessionEvent 只把 assistant/message 的投影失败归给同回合 inflight；
            // tool result 的失败只记日志。回调带事件回合号，归属门在 runtime 侧用当时 claimed turn 做。
            _onFailure?.Invoke(sessionId, @event.Turn, Describe(error));
        }
    }

    private void ProjectToolCall(string sessionId, ToolCallEvent @event)
    {
        try
        {
            var update = (AcpToolCall)AcpUpdates.ToolCallUpdate(@event);
            _notify(sessionId, ToolCallWire(update));
        }
        catch (Exception error)
        {
            // 上游 tool/call 投递失败只记 warn、不归给 inflight prompt；本仓以 FirstError 留痕。
            RecordFailure(error);
        }
    }

    private static JsonObject ToolCallWire(AcpToolCall update)
    {
        // rawInput 是已解析 JSON（JsonNode）或畸形输入的原始字符串；两者都原样进 wire。
        JsonNode? rawInput = update.RawInput switch
        {
            JsonNode node => node,
            string text => JsonValue.Create(text),
            _ => null,
        };
        return new JsonObject
        {
            ["sessionUpdate"] = "tool_call",
            ["toolCallId"] = update.ToolCallId.ToString(),
            ["title"] = update.Title,
            ["kind"] = update.Kind,
            ["status"] = update.Status,
            ["rawInput"] = rawInput,
        };
    }

    private async Task ProjectToolResultAsync(string sessionId, ToolResultEvent @event)
    {
        try
        {
            var update = (AcpToolCallUpdate)await AcpUpdates
                .ToolResultUpdateAsync(@event, _delivery).ConfigureAwait(false);
            var content = new JsonArray();
            foreach (var item in update.Content)
            {
                // 显式 (JsonNode?) 走安全重载：Add<T>(T) 对 JsonObject 触发 IL2026/IL3050。
                content.Add((JsonNode?)new JsonObject
                {
                    ["type"] = "content",
                    ["content"] = ToolContentWire(item.Content),
                });
            }

            _notify(sessionId, new JsonObject
            {
                ["sessionUpdate"] = "tool_call_update",
                ["toolCallId"] = update.ToolCallId.ToString(),
                ["status"] = update.Status,
                ["content"] = content,
            });
        }
        catch (Exception error)
        {
            RecordFailure(error);
        }
    }

    private static JsonObject ToolContentWire(AcpPromptBlock block) => block switch
    {
        AcpImagePromptBlock image => new JsonObject
        {
            ["type"] = "image",
            ["data"] = image.Data,
            ["mimeType"] = image.MimeType,
        },
        AcpTextPromptBlock text => new JsonObject
        {
            ["type"] = "text",
            ["text"] = text.Text,
        },
        _ => throw new AcpContentException(
            "cannot project unsupported tool result content",
            AcpContentFailureKind.Internal),
    };

    private void RecordFailure(Exception error)
    {
        var chain = Describe(error);
        Interlocked.CompareExchange(ref _firstError, chain, null);
    }

    private static JsonObject ThoughtWire(MessageId id, string text) => new()
    {
        ["sessionUpdate"] = "agent_thought_chunk",
        ["messageId"] = id.ToString(),
        ["content"] = new JsonObject { ["type"] = "text", ["text"] = text },
    };

    private static JsonObject MessageWire(MessageId id, string text) => new()
    {
        ["sessionUpdate"] = "agent_message_chunk",
        ["messageId"] = id.ToString(),
        ["content"] = new JsonObject { ["type"] = "text", ["text"] = text },
    };

    private static JsonObject ImageWire(MessageId id, AcpImagePromptBlock picture) => new()
    {
        ["sessionUpdate"] = "agent_message_chunk",
        ["messageId"] = id.ToString(),
        ["content"] = new JsonObject
        {
            ["type"] = "image",
            ["data"] = picture.Data,
            ["mimeType"] = picture.MimeType,
        },
    };

    private static string Describe(Exception error)
    {
        var parts = new List<string>();
        for (var current = error; current is not null; current = current.InnerException)
        {
            parts.Add(current.Message);
        }

        return string.Join(": ", parts);
    }
}
