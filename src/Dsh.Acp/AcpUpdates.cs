namespace Dsh.Acp;

using System.Text.Json;
using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Session;

/// <summary>ACP 标准 <c>SessionUpdate</c> 的封闭联合（上游 <c>@agentclientprotocol/sdk</c>）。</summary>
/// <remarks>
/// 本片只收 <c>updates.ts</c> 用到的五个变体；上游 SDK 还有别的变体，
/// 但本仓目前没有生产消费者，多造一个就是类型面孤岛（<c>N008</c>）。
/// </remarks>
public abstract record AcpSessionUpdate
{
    /// <summary>上游 wire 上的 <c>sessionUpdate</c> 判别字面量。</summary>
    public abstract string SessionUpdate { get; }
}

/// <summary>ACP 的 text 内容块。</summary>
/// <param name="Text">文本内容。</param>
public sealed record AcpTextContent(string Text)
{
    /// <summary>上游判别字面量 <c>text</c>。</summary>
    public string Type => "text";
}

/// <summary>一条推理增量（<c>agent_thought_chunk</c>）。</summary>
/// <param name="MessageId">所属助手消息的身份。</param>
/// <param name="Content">文本内容块。</param>
public sealed record AcpAgentThoughtChunk(MessageId MessageId, AcpTextContent Content) : AcpSessionUpdate
{
    /// <inheritdoc />
    public override string SessionUpdate => "agent_thought_chunk";
}

/// <summary>一条可见文本增量（<c>agent_message_chunk</c>）。</summary>
/// <param name="MessageId">所属助手消息的身份。</param>
/// <param name="Content">文本内容块。</param>
public sealed record AcpAgentMessageChunk(MessageId MessageId, AcpTextContent Content) : AcpSessionUpdate
{
    /// <inheritdoc />
    public override string SessionUpdate => "agent_message_chunk";
}

/// <summary>开始一次工具调用生命周期（<c>tool_call</c>）。</summary>
/// <param name="ToolCallId">与结果配对的身份。</param>
/// <param name="Title">工具名。</param>
/// <param name="Kind">ACP 工具类别（本桥固定 <c>other</c>）。</param>
/// <param name="Status">生命周期状态（本桥固定 <c>in_progress</c>）。</param>
/// <param name="RawInput">已解析的 JSON，或畸形输入的原始字符串。</param>
public sealed record AcpToolCall(
    ToolCallId ToolCallId,
    string Title,
    string Kind,
    string Status,
    object? RawInput) : AcpSessionUpdate
{
    /// <inheritdoc />
    public override string SessionUpdate => "tool_call";
}

/// <summary>工具调用更新里的一条内容包装（<c>type: 'content'</c>）。</summary>
/// <param name="Content">文本或图片内容块。</param>
public sealed record AcpToolCallContent(AcpPromptBlock Content)
{
    /// <summary>上游判别字面量 <c>content</c>。</summary>
    public string Type => "content";
}

/// <summary>结束一次工具调用生命周期（<c>tool_call_update</c>）。</summary>
/// <param name="ToolCallId">与开始配对的身份。</param>
/// <param name="Status"><c>completed</c> 或 <c>failed</c>。</param>
/// <param name="Content">按块顺序投影出的可见内容。</param>
public sealed record AcpToolCallUpdate(
    ToolCallId ToolCallId,
    string Status,
    IReadOnlyList<AcpToolCallContent> Content) : AcpSessionUpdate
{
    /// <inheritdoc />
    public override string SessionUpdate => "tool_call_update";
}

/// <summary>当前上下文占用（<c>usage_update</c>）。</summary>
/// <param name="Used">已用 token 数。</param>
/// <param name="Size">上下文窗口容量。</param>
public sealed record AcpUsageUpdate(long Used, long Size) : AcpSessionUpdate
{
    /// <inheritdoc />
    public override string SessionUpdate => "usage_update";
}

/// <summary>
/// DSH 侧的「用量 + 容量」事实（上游 <c>ctx.get('tokenMeter').measure(session)</c>
/// 与 <c>session.requestContext()?.contextWindow</c> 的等价物）。
/// </summary>
/// <param name="ContextWindow">当前路由的上下文窗口；缺席时不报占用。</param>
/// <param name="Measure">延迟计量入口；缺席时不报占用，齐备时<b>恰好调用一次</b>。</param>
/// <remarks>
/// 本仓没有 <c>dsh-token-meter</c> 服务，也没有必要为一条纯投影造一个服务注册表；
/// 用可选事实记录把两个「有没有」显式化，判据仍能钉住上游
/// <c>expect(meter.measure).not.toHaveBeenCalled()</c> 的后果。
/// </remarks>
public sealed record AcpUsageFacts(long? ContextWindow, Func<long>? Measure);

/// <summary>
/// 从已提交的 DSH 会话事件推导 ACP 标准更新
/// （上游 <c>packages/acp/acp/src/updates.ts</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>toolResultUpdate</c> 逐块 <c>await assistantBlockToAcp(ctx, block)</c>，
/// 本仓 <see cref="ToolResultUpdateAsync"/> 走同一 <see cref="AcpAssistantContent.AssistantBlockToAcpAsync"/>
/// （含图片经附件服务真实读回）；<c>updates.spec.ts</c> 的夹具上下文
/// <c>get: () =&gt; undefined</c> 只覆盖 reasoning／text 块，图片分支由生产装配判据钉住。
/// <see cref="AssistantUpdates"/> 仍是纯同步投影（thought／text／usage），输出尾的图片投递
/// 另走 <see cref="AcpAssistantContent.AssistantBlockToAcpAsync"/>（<c>AcpOutputTail</c>）。
/// </para>
/// <para>
/// ⚠️ <b>形状差与本仓等价物：</b> 上游 <c>JSON.parse</c> 的失败兜底把畸形模型输出
/// 原样塞进 <c>rawInput</c>；本仓用 <c>JsonNode.Parse</c>，实测它抛
/// <c>JsonReaderException : JsonException</c> ⇒ <c>catch (JsonException)</c>
/// 才是上游 <c>catch</c> 的等价物（不能只截精确类型）。
/// 上游 <c>ctx.get('tokenMeter')</c> ／ <c>session.requestContext()</c>
/// 在本仓收成 <see cref="AcpUsageFacts"/>，判据走真事件
/// <see cref="AssistantMessageEvent"/>／<see cref="ToolCallEvent"/>／
/// <see cref="ToolResultEvent"/>，不造假事件 DTO。
/// </para>
/// </remarks>
public static class AcpUpdates
{
    /// <summary>把一条已提交的助手消息按块顺序投影成 thought／message／usage 更新。</summary>
    /// <param name="event">已提交的助手消息事件。</param>
    /// <param name="facts">可选的用量与容量事实；两者缺一就不报 <c>usage_update</c>。</param>
    /// <returns>按块顺序的更新列表。</returns>
    public static IReadOnlyList<AcpSessionUpdate> AssistantUpdates(
        AssistantMessageEvent @event,
        AcpUsageFacts? facts = null)
    {
        ArgumentNullException.ThrowIfNull(@event);

        var updates = new List<AcpSessionUpdate>();
        foreach (var block in @event.Message.Content)
        {
            switch (block)
            {
                case ReasoningBlock reasoning:
                    // 上游单独处理 reasoning：只有非空才发 thought chunk。
                    if (reasoning.Text.Length > 0)
                    {
                        updates.Add(new AcpAgentThoughtChunk(
                            @event.Message.Id, new AcpTextContent(reasoning.Text)));
                    }

                    break;

                case TextBlock text:
                    // 上游 assistantBlockToAcp 对空 text 返回 undefined。
                    if (text.Text.Length > 0)
                    {
                        updates.Add(new AcpAgentMessageChunk(
                            @event.Message.Id, new AcpTextContent(text.Text)));
                    }

                    break;

                default:
                    // 其余内容块（tool-call、image 等）不产出自动化 wire 更新。
                    break;
            }
        }

        var usage = UsageUpdate(@event, facts);
        if (usage is not null)
        {
            updates.Add(usage);
        }

        return updates;
    }

    /// <summary>从已提交的工具调用事实开始一次通用 ACP 工具生命周期。</summary>
    /// <param name="event">已提交的工具调用事件。</param>
    /// <returns><c>tool_call</c> 更新。</returns>
    public static AcpSessionUpdate ToolCallUpdate(ToolCallEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        return new AcpToolCall(
            @event.CallId,
            @event.Name,
            "other",
            "in_progress",
            ParseToolArguments(@event.Arguments));
    }

    /// <summary>从模型侧的工具结果结束一次通用 ACP 工具生命周期。</summary>
    /// <param name="event">已提交的工具结果事件。</param>
    /// <param name="delivery">图片投递的附件读取服务；<see langword="null"/> 表示服务不在场。</param>
    /// <returns><c>completed</c> 或 <c>failed</c> 的 <c>tool_call_update</c>。</returns>
    /// <exception cref="AcpContentException">
    /// 工具结果含图片且附件存储缺席或读回失败（与助手图片同一 internal 口径）。
    /// </exception>
    public static async ValueTask<AcpSessionUpdate> ToolResultUpdateAsync(
        ToolResultEvent @event,
        AcpDeliveryServices? delivery)
    {
        ArgumentNullException.ThrowIfNull(@event);

        var content = new List<AcpToolCallContent>();
        foreach (var block in @event.Message.Content)
        {
            // 上游 toolResultUpdate 逐块 await assistantBlockToAcp：text／image 才进 content，其余省略。
            var converted = await AcpAssistantContent
                .AssistantBlockToAcpAsync(block, delivery).ConfigureAwait(false);
            if (converted is not null)
            {
                content.Add(new AcpToolCallContent(converted));
            }
        }

        return new AcpToolCallUpdate(
            @event.Message.ToolCallId,
            @event.Message.IsError ? "failed" : "completed",
            content);
    }

    private static AcpUsageUpdate? UsageUpdate(
        AssistantMessageEvent @event,
        AcpUsageFacts? facts)
    {
        if (@event.Usage is null)
        {
            return null;
        }

        if (facts?.ContextWindow is not long size)
        {
            return null;
        }

        if (facts.Measure is not Func<long> measure)
        {
            return null;
        }

        return new AcpUsageUpdate(measure(), size);
    }

    private static object? ParseToolArguments(string value)
    {
        try
        {
            return JsonNode.Parse(value);
        }
        catch (JsonException)
        {
            // 上游注释：把畸形模型输出当作不透明输入保留，而不是丢掉整条 call update。
            return value;
        }
    }
}
