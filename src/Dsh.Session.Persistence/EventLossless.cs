namespace Dsh.Session.Persistence;

using Dsh.Ai;

/// <summary>判定一条事件能否**无损往返 JSON**（上游 <c>materializeAppendBatch</c> 里的整树 <c>snapshotJsonValue</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么需要逐条下钻，而不是照着"可能装任意值的字段"列一张表。</b> 上游判的是整棵树：
/// <c>snapshotJsonValue(events)</c> 走遍每个字段，任何 <c>NaN</c>/<c>±Infinity</c>/<c>undefined</c>
/// 都会让它返回 <see langword="undefined"/>，于是整批被拒。本仓的 <see cref="SessionEvent"/>
/// 是强类型 record，绝大多数字段在**类型层面**就只能是合法 JSON——
/// <see cref="string"/>、<see cref="long"/>、<see cref="int"/>、<see cref="bool"/>、枚举、
/// 有类型的 record、以及元素类型确定的列表。
/// </para>
/// <para>
/// <b>能装非 JSON 值的通道只有两类，且可以穷举。</b>
/// <list type="number">
/// <item><description>
/// <c>object?</c>（含 <c>IReadOnlyDictionary&lt;string, object?&gt;</c>）——整块任意值。
/// </description></item>
/// <item><description>
/// <c>double</c>——<c>NaN</c> 与 <c>±Infinity</c> 是**合法**的 <see cref="double"/> 但它不是 JSON。
/// </description></item>
/// </list>
/// 本仓事件树上的通道恰好 **八条**，全在这张表里；不在表里的字段不可能装坏值。
/// </para>
/// <para>
/// <b>八条通道的来历（一次 grep 会漏掉三条，这里记清楚）。</b>
/// <list type="number">
/// <item><description><see cref="ToolResultEvent.Meta"/> — 工具私有展示载荷。</description></item>
/// <item><description><see cref="UnknownSessionEvent.Data"/> — 本构建不认识的事件载荷。</description></item>
/// <item><description>
/// <see cref="RequestHeaderEvent"/> → <see cref="EpochHeader.Config"/> →
/// <see cref="LlmCallConfig.Temperature"/> — <c>double?</c>，<c>NaN</c> 能进去。
/// </description></item>
/// <item><description>
/// <see cref="RequestHeaderEvent"/> → <see cref="EpochHeader.Tools"/> →
/// <see cref="ToolSchema.Parameters"/> — 工具 JSON Schema，**最常藏任意值的地方**。
/// </description></item>
/// <item><description>
/// <see cref="AssistantMessageEvent"/> → <see cref="Message.Source"/> →
/// <see cref="ModelMessageSource.ReplayState"/> — 适配器私有的重放状态。
/// </description></item>
/// <item><description>
/// <see cref="AssistantMessageEvent"/> / <see cref="AssistantAttemptEvent"/> →
/// <see cref="AssistantStreamRecord"/> → <see cref="RawChunkRecord.Chunk"/> →
/// <see cref="FinishChunk.ReplayState"/> → <see cref="ReplayEnvelope.Response"/>。
/// </description></item>
/// <item><description>
/// 同上 → <see cref="ReplayEnvelope.Blocks"/> — 逐块的适配器私有元数据。
/// </description></item>
/// <item><description>
/// <see cref="AgentInboxSplicedEvent"/> → <see cref="AgentInboxSplicedEvent.Inserted"/> →
/// <see cref="Message.Source"/> → <see cref="ModelMessageSource.ReplayState"/> —
/// 与通道⑤同一个判据、另一条路径：插入的是 <see cref="UserMessage"/>，而它的构造收
/// **任意** <see cref="MessageSource"/>，模型来源照样能塞进去。
/// <see cref="AgentInboxSplicedEvent.RemovedCount"/> 与
/// <see cref="AgentInboxSplicedEvent.Canceled"/> 是 <see cref="long"/>／<see cref="bool"/>，不需要下钻。
/// </description></item>
/// </list>
/// </para>
/// <para>
/// <b>默认分支返回 <see langword="false"/> 是刻意的 fail-closed。</b> 将来往
/// <see cref="SessionEvent"/> 下加一个新子类却忘了更新这张表时，那个子类的落盘会被**拒绝**，
/// 而不是被静默放行。拒绝会立刻被测试或第一次真实写入撞到；放行要等到很久以后重放时才炸。
/// 完全等价的替代实现是"编码成 JSON 再判一次"，那属于 JSONL 后端（`C149` 记着这笔账）。
/// </para>
/// <para>
/// <b>登记清单必须对着**封闭集**核对，不能对着"手头场景里出现过的"核对。</b>
/// <c>C368</c> 的教训：<c>AgentInboxSplicedEvent</c> 漏登记是从真回合撞出来的；按场景里
/// 出现过的事件逐类探一遍只会看到十一种，扫**程序集**才是二十种——审批三件套
/// （<see cref="ApprovalAskedEvent"/>／<see cref="ApprovalDecidedEvent"/>／
/// <see cref="ApprovalPolicyEvent"/>）同样漏着，而它们在 <c>Dsh.Approval</c> 里都有
/// 真实的 <c>session.Append</c> 产出点。现在封闭集二十一类全部登记（§403 新增 `working-directory/change`）：八类带载荷下钻 +
/// <see cref="AgentInboxSplicedEvent"/>（逐条插入消息）+ 十二类全标量。
/// </para>
/// </remarks>
internal static class EventLossless
{
    /// <summary>这条事件能否无损往返 JSON。</summary>
    /// <param name="event">要判定的事件。</param>
    /// <returns>能则真。</returns>
    internal static bool CanStore(SessionEvent @event) => @event switch
    {
        ToolResultEvent result => LosslessJson.IsLossless(result.Meta),
        UnknownSessionEvent unknown => LosslessJson.IsLossless(unknown.Data),
        RequestHeaderEvent header => HeaderCanStore(header.Header),
        UserMessageEvent user => MessageCanStore(user.Message),
        DeveloperMessageEvent developer => MessageCanStore(developer.Message),
        SystemMessageEvent system => MessageCanStore(system.Message),
        AssistantMessageEvent assistant =>
            MessageCanStore(assistant.Message) && StreamCanStore(assistant.Stream),
        AssistantAttemptEvent attempt => StreamCanStore(attempt.Stream),
        AgentInboxSplicedEvent spliced => SplicedCanStore(spliced.Inserted),

        // 剩下十一种事件的每个字段都是 string / long / bool / 枚举 / 名义结构 / 元素类型确定的列表。
        TurnStartEvent or TurnEndEvent or StepStartEvent or StepEndEvent
            or ToolCallEvent or RequestContextEvent or SessionEndSeedEvent
            or SandboxModeEvent
            or ApprovalAskedEvent or ApprovalDecidedEvent or ApprovalPolicyEvent
            or WorkingDirectoryChangeEvent => true,

        _ => false,
    };

    /// <summary>请求头快照：浮点采样标量必须是有限值，工具 schema 必须无损。</summary>
    /// <param name="header">头快照。</param>
    /// <returns>能则真。</returns>
    /// <remarks>
    /// <see cref="EpochHeader.AdapterDefaults"/> 的两项是 <see cref="bool"/>，
    /// <see cref="LlmCallConfig.MaxTokens"/> 是 <see cref="int"/>，
    /// <see cref="LlmCallConfig.Stop"/> 是字符串表——都不需要下钻。
    /// </remarks>
    private static bool HeaderCanStore(EpochHeader header)
    {
        if (header.Config.Temperature is { } temperature && !double.IsFinite(temperature))
        {
            return false;
        }

        if (header.Tools is null)
        {
            return true;
        }

        foreach (var tool in header.Tools)
        {
            if (!LosslessJson.IsLossless(tool.Parameters))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>消息：只有模型来源带得动任意值，其余来源的字段全是标量。</summary>
    /// <param name="message">消息。</param>
    /// <returns>能则真。</returns>
    private static bool MessageCanStore(Message message) =>
        message.Source is not ModelMessageSource { ReplayState: { } replay } || LosslessJson.IsLossless(replay);

    /// <summary>插入消息列表：每一条都按消息来源下钻，一条也不能跳过。</summary>
    /// <param name="inserted">这次 splice 插进待处理列表的消息。</param>
    /// <returns>全部无损则真。</returns>
    /// <remarks>
    /// <b>必须逐条判，不能只查第一条或任何一条。</b> 上游判整棵树
    /// （<c>snapshotJsonValue(events)</c>），任何一条插入消息带坏值整批都被拒；
    /// 白名单要把这个语义完整搬过来。这里同时是通道⑧的落点（见类头注）。
    /// </remarks>
    private static bool SplicedCanStore(IReadOnlyList<UserMessage> inserted)
    {
        foreach (var message in inserted)
        {
            if (!MessageCanStore(message))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>流记录表：只有原样保留的 chunk 里可能藏着任意值。</summary>
    /// <param name="records">流记录。</param>
    /// <returns>能则真。</returns>
    /// <remarks>
    /// 三种压缩记录（<see cref="TextChunksRecord"/> / <see cref="ReasoningChunksRecord"/> /
    /// <see cref="ToolCallChunksRecord"/>）的成员只有 <see cref="long"/>、<see cref="int"/>、
    /// <see cref="string"/>、<see cref="ToolCallId"/> 与它们的列表，全部是合法 JSON。
    /// </remarks>
    private static bool StreamCanStore(IReadOnlyList<AssistantStreamRecord> records)
    {
        foreach (var record in records)
        {
            if (record is RawChunkRecord { Chunk: FinishChunk { ReplayState: { } envelope } })
            {
                if (!LosslessJson.IsLossless(envelope.Response))
                {
                    return false;
                }

                if (envelope.Blocks is { } blocks)
                {
                    foreach (var block in blocks)
                    {
                        if (!LosslessJson.IsLossless(block))
                        {
                            return false;
                        }
                    }
                }
            }
        }

        return true;
    }
}
