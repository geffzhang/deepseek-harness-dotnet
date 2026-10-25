namespace Dsh.Ai.ChatClient;

using Microsoft.Extensions.AI;

/// <summary>一条 <see cref="StreamChunk"/> → 恰好一个 <see cref="ChatResponseUpdate"/>。</summary>
/// <remarks>
/// <para>
/// <b>这一层唯一的职责是"不丢东西"，不是"翻译得漂亮"。</b> dsh 的 <see cref="StreamChunk"/>
/// 与 M.E.AI 的 <see cref="AIContent"/> 不是同构的：dsh 有块下标、有重放信封、
/// 有 provider 特有的结束原因，M.E.AI 一个都没有。硬翻必然丢，所以本类的投影纪律是：
/// </para>
/// <list type="number">
/// <item><description>
/// <b><see cref="ChatResponseUpdate.RawRepresentation"/> 恒为 chunk 实例本身。</b>
/// 这是保真的锚点，也是 <see cref="ChatResponseRecovery"/> 的唯一依据。
/// 任何"投影得更好看"的做法都不如它忠实——所以判据 ⑤ 的可测性建立在它上面，而不是某个投影结果上。
/// </description></item>
/// <item><description>
/// <c>text-delta</c>/<c>reasoning-delta</c> 一个 delta 一个内容块，<b>不合并</b>。
/// 合并会把"真增量"这件事在这一层抹掉，于是"首个 update 早于流结束"这类断言会永远通过。
/// </description></item>
/// <item><description>
/// <c>tool-call-delta</c> 的 <see cref="FunctionCallContent.Arguments"/> <b>留空</b>，
/// 增量原文放 <c>dsh.argumentsDelta</c>。半截 JSON 本来就不合法，把它解析成参数字典是错的；
/// 而"每个 delta 都完整保留"正是 <c>N005</c> 要的那件事。
/// </description></item>
/// <item><description>
/// <c>block-start</c>/<c>block-end</c> <b>不投影标准内容</b>：块里的内容已经由前面的 delta
/// 逐段投影过了，再投影一次会让累加型消费方看到两遍。
/// </description></item>
/// <item><description>
/// <c>usage</c> 的计数要做加法（见 <see cref="MapUsage"/>），<c>aborted</c>/<c>error</c>
/// 映射成 <see langword="null"/> 而不是 <see cref="ChatFinishReason.Stop"/>（见
/// <see cref="MapFinishReason"/>）。
/// </description></item>
/// </list>
/// <para>
/// <b>永不设置 <see cref="ChatResponseUpdate.ConversationId"/></b>，也永不设置
/// <see cref="ChatResponseUpdate.MessageId"/>。前者是 MAF 的硬约束
/// （<c>ChatClientAgentOptions.ThrowOnChatHistoryProviderConflict</c> 默认 <see langword="true"/>：
/// 只要客户端回报了会话身份，同时配了 history provider 的 Agent 会直接抛）；
/// 后者是因为 dsh 的 chunk 根本不携带消息身份——编一个 id 会让"同一条流"
/// 看起来可关联而实际不可关联，症状是下游把两段无关的流拼成一条消息。
/// </para>
/// </remarks>
public static class ChatResponseProjection
{
    /// <summary>把一条 chunk 投影成一个 update。</summary>
    /// <param name="chunk">原始 chunk。</param>
    /// <param name="state">本次流的状态（工具名记忆）；必须是一次流一个实例。</param>
    /// <returns>恰好一个 update。</returns>
    /// <exception cref="ArgumentNullException">参数为空。</exception>
    /// <remarks>
    /// <b>"恰好一个"是契约，不是巧合。</b> 上游 dsh 的流是一维序列，M.E.AI 的流也是一维序列；
    /// 一对一才能让"消费方数了几个 update"与"provider 发了几条 chunk"保持可比。
    /// 一旦某条 chunk 被投影成零个，第一个失去的就是"流是否真的提前结束"这条判断。
    /// </remarks>
    public static ChatResponseUpdate Project(StreamChunk chunk, StreamProjectionState state)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        ArgumentNullException.ThrowIfNull(state);

        // Role 恒为 assistant：这条流本来就是 assistant 侧输出。
        var update = new ChatResponseUpdate
        {
            Role = ChatRole.Assistant,
            RawRepresentation = chunk,
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                ["dsh.chunkType"] = chunk.Type,
            },
        };

        switch (chunk)
        {
            case TextDeltaChunk text:
                update.Contents.Add(new TextContent(text.Text));
                break;

            case ReasoningDeltaChunk reasoning:
                update.Contents.Add(new TextReasoningContent(reasoning.Text));
                break;

            case ToolCallDeltaChunk call:
                update.Contents.Add(ProjectToolCallDelta(call, state));
                break;

            case UsageChunk usage:
                update.Contents.Add(new UsageContent(MapUsage(usage.Usage))
                {
                    // 投影是有损的：dsh 的 cacheWriteTokens 在 UsageDetails 里没有位置。
                    // 想要"一分不差"的消费方读这份原始对象。
                    AdditionalProperties = new AdditionalPropertiesDictionary
                    {
                        ["dsh.usage"] = usage.Usage,
                    },
                });
                break;

            case FinishChunk finish:
                update.FinishReason = MapFinishReason(finish.Reason);
                break;

            case BlockStartChunk start:
                update.AdditionalProperties["dsh.blockType"] = start.BlockType;
                update.AdditionalProperties["dsh.index"] = start.Index;
                break;

            case BlockEndChunk end:
                // 完整块只挂在 RawRepresentation 上，不重复投影成标准内容（见类注释第 4 条）。
                update.AdditionalProperties["dsh.index"] = end.Index;
                break;

            // 认不出的 chunk 类型（插件自定义的 StreamChunk 子类）**原样穿过**：
            // 不抛、不猜、不丢。这与 `DshReplayChatClient` 的行为刻意不同——那边读的是录制的
            // JSON，认不出的 type 意味着录制文件与代码版本已经脱节，必须报；
            // 这边手上的就是活的对象，RawRepresentation 已经是它的完整副本，
            // 抛错只会让一个正常的插件 chunk 变成一次失败的调用。
        }

        return update;
    }

    /// <summary>把 dsh 的 <see cref="TokenUsage"/> 映射成 M.E.AI 的 <see cref="UsageDetails"/>。</summary>
    /// <param name="usage">dsh 记账。</param>
    /// <returns>M.E.AI 记账。</returns>
    /// <remarks>
    /// <para>
    /// <b>这里有一处必须讲清的语义差：dsh 的计数是互斥的</b>——<see cref="TokenUsage.InputTokens"/>
    /// 只含**未命中缓存**的部分，计费输入 = 三项之和；而 M.E.AI 的
    /// <see cref="UsageDetails.InputTokenCount"/> 是"输入总量"，
    /// <see cref="UsageDetails.CachedInputTokenCount"/> 只是它的子集。所以映射必须做加法。
    /// </para>
    /// <para>
    /// 不做加法的症状是"用量统计与上游对不上，且只在有缓存命中时出现"——
    /// 没有断言会红，因为两边各自都自洽。
    /// </para>
    /// </remarks>
    public static UsageDetails MapUsage(TokenUsage usage)
    {
        ArgumentNullException.ThrowIfNull(usage);

        var uncached = usage.InputTokens;
        var cacheRead = usage.CacheReadTokens ?? 0L;
        var cacheWrite = usage.CacheWriteTokens ?? 0L;

        var details = new UsageDetails
        {
            InputTokenCount = uncached + cacheRead + cacheWrite,
            OutputTokenCount = usage.OutputTokens,
            // null 表示"这次没有这个维度"，0 表示"有这个维度且为零"。两者不能合并。
            CachedInputTokenCount = usage.CacheReadTokens,
            ReasoningTokenCount = usage.ReasoningTokens,
        };

        details.TotalTokenCount = usage.TotalTokens ?? details.InputTokenCount + usage.OutputTokens;
        return details;
    }

    /// <summary>把 dsh 的结束原因映射成 M.E.AI 的 <see cref="ChatFinishReason"/>。</summary>
    /// <param name="reason">dsh 结束原因。</param>
    /// <returns>M.E.AI 结束原因；无对应物时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <c>aborted</c>/<c>error</c> 在 M.E.AI 里**没有对应物**。返回 <see langword="null"/>
    /// 而不是硬塞一个 <see cref="ChatFinishReason.Stop"/>：把这两种当成正常结束，
    /// 会让"中途被取消"看起来像"正常说完"，这是最坏的一种安静错误。
    /// 需要区分这两种的消费方读 <see cref="ChatResponseUpdate.RawRepresentation"/>。
    /// </remarks>
    public static ChatFinishReason? MapFinishReason(FinishReason reason)
    {
        ArgumentNullException.ThrowIfNull(reason);

        return reason switch
        {
            StopFinish => ChatFinishReason.Stop,
            ToolCallsFinish => ChatFinishReason.ToolCalls,
            MaxTokensFinish => ChatFinishReason.Length,
            // AbortedFinish / ErrorFinish / 插件自定义原因：没有对应物。
            _ => null,
        };
    }

    private static FunctionCallContent ProjectToolCallDelta(ToolCallDeltaChunk call, StreamProjectionState state)
    {
        var callId = call.Id.Value;
        var name = call.Name;

        // dsh 只在工具调用的**第一个** delta 上带 name，后续 delta 只有 id 与参数增量。
        // M.E.AI 的 FunctionCallContent 要求 name 非空，所以必须记住同一个 id 见过的名字。
        // 不记就只能填 ""，那会凭空造出一个叫空字符串的工具——比报错更难查。
        if (name is not null)
        {
            state.RememberToolCallName(callId, name);
        }
        else
        {
            name = state.ToolCallNameFor(callId) ?? string.Empty;
        }

        // 参数保持为空：这一段只是增量，半截 JSON 不是参数。
        var content = new FunctionCallContent(callId, name, arguments: null)
        {
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                ["dsh.argumentsDelta"] = call.ArgumentsDelta,
                ["dsh.index"] = call.Index,
            },
        };

        return content;
    }
}

/// <summary>一次流调用内部的状态。</summary>
/// <remarks>
/// <b>只在一次流内有效。</b> 跨调用复用会把上一次的工具名泄漏到下一次，
/// 而那种错误看起来像"工具名张冠李戴"，极难归因——所以本类没有"重置"方法，
/// 唯一正确的用法是每次投影都新建一个。
/// </remarks>
public sealed class StreamProjectionState
{
    private readonly Dictionary<string, string> _toolCallNames = new(StringComparer.Ordinal);

    /// <summary>记住某个调用 id 见过的工具名。</summary>
    /// <param name="callId">调用 id。</param>
    /// <param name="name">工具名。</param>
    public void RememberToolCallName(string callId, string name) => _toolCallNames[callId] = name;

    /// <summary>取某个调用 id 记住的工具名。</summary>
    /// <param name="callId">调用 id。</param>
    /// <returns>记住的名字；没记住时为 <see langword="null"/>。</returns>
    public string? ToolCallNameFor(string callId) =>
        _toolCallNames.TryGetValue(callId, out var name) ? name : null;
}
