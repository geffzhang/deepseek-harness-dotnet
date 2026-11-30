namespace Dsh.Session;

using System.Collections.Frozen;
using Dsh.Ai;
/// <summary>把一条事件与调用方共享的可变容器脱钩——上游 <c>Session.append</c> 里 <c>snapshotJsonValue</c> 的等价物。</summary>
/// <remarks>
/// <para>
/// <b>为什么需要它。</b> 上游的事件是 <c>{ type, seq, time, data }</c>，<c>data</c> 是任意 JSON；
/// <c>append</c> 在入日志之前对它做一次无损 JSON 往返（<c>snapshotJsonValue</c>），于是
/// "调用方事后改自己那个对象"与日志无关。本仓的载荷是具名 record——**值语义是浅的**：
/// 记录自己的字段确实复制，但字段里的 <c>IReadOnlyList</c> 指向调用方的列表实例。
/// 一条消息进日志之后，调用方再往自己那个列表里 <c>Add</c> 一个块，日志跟着变；
/// 而日志是要**落盘并被别人读回来**的，所以这不是"防御性拷贝"，是正确性。
/// </para>
/// <para>
/// <b>判据面是一张清单，不是一个反射遍历。</b> 本仓 AOT + trim + 警告即错误，
/// 反射遍历会给裁剪分析器制造无法消解的告警，也会把"哪些字段可变"藏进运行时。
/// 这里显式列出四类可变面：
/// <list type="number">
/// <item><description>消息的 <see cref="Message.Content"/> 列表（五种消息事件都带）；</description></item>
/// <item><description><see cref="CitingSurfaceSessionEvent.SourceEventSeqs"/> 与
/// <see cref="AssistantMessageEvent.Stream"/> / <see cref="AssistantAttemptEvent.Stream"/> 这类直接挂着的列表；</description></item>
/// <item><description><see cref="EpochHeader.Tools"/> 与 <see cref="LlmCallConfig.Stop"/>（请求头事件）；</description></item>
/// <item><description>两个无类型出口 <see cref="ToolResultEvent.Meta"/> 与
/// <see cref="UnknownSessionEvent.Data"/>，它们是 JSON 树，走 <see cref="JsonSerializable.Capture"/>。</description></item>
/// </list>
/// </para>
/// <para>
/// <b>默认分支抛，不返回原对象。</b> 新增一种事件时若它带来新的可变面而这里静默放过，
/// 脱钩就悄悄失效且**没有任何用例会红**——那是本仓最贵的一类缺陷。所以"没有可变面"的事件
/// 必须显式登记在 <see cref="ImmutableSurfaceTypes"/> 里，否则构造期就报错。
/// </para>
/// <para>
/// <b>三个"不透明的 JSON 子树"出口也在这里收口</b>（<c>C115</c> 的最后一面）：
/// <see cref="ReplayEnvelope.Response"/> / <see cref="ReplayEnvelope.Blocks"/> 的元素、
/// <see cref="ToolSchema.Parameters"/> 的内部、以及 <see cref="AssistantStreamRecord"/> 里的
/// <see cref="StreamChunk"/>。三处都用同一个判据——<see cref="JsonSerializable.Capture"/>，
/// 也就是本层对 <see cref="ToolResultEvent.Meta"/> / <see cref="UnknownSessionEvent.Data"/>
/// 已经在用的那一个。**不是新写一份**：多一份判据就多一个"哪一份对"的问题。
/// </para>
/// <para>
/// <b>它们此前被记成"判据在 <c>Dsh.Session.Json</c>，依赖方向不允许"——那个理由是错的。</b>
/// 落盘裁判确实在 <c>Dsh.Session.Json</c>（<c>ClrJson</c>），但 append 期的裁判一直就在本包
/// （<c>JsonSerializable</c>），两者只差"<see cref="decimal"/> 该不该收"这类细节。
/// 所以这一面从来不是"够不着"，是"没人接上去"。
/// </para>
/// <para>
/// <b>仍然共享的一处（留在 <c>C115</c> 里）：</b>
/// ⚠️ 【§752 时效标注】上一段已过期，按 §337 留作历史：`BlockEndChunk.Block` 现由
/// `DetachBlock` 逐格判定，未知块 fail-closed；**下面这句“唯一保留的共享面”不再成立**。
/// 本层七个具体子类的字段全是标量或标量记录，但 <see cref="ContentBlock"/> 仍是**开放**的
/// （插件可以加一个带列表的子类），而"抄一遍七个类型名再 throw"会把插件块变成 append 失败。
/// 判据落在 <c>Dsh.Session.Tests</c> 的 `EveryContentBlockSubtypeIsOneTheLogShares`：
/// 子类型集合一变，那条用例就红并指向这里。
/// </para>
/// </remarks>
internal static class SessionEventSnapshot
{
    /// <summary>有脱钩规则的事件类型：<see cref="Capture"/> 的 switch 分支的机器可读形式。</summary>
    /// <remarks>
    /// <b>为什么这份清单与 switch 并存。</b> switch 是行为，清单是判据：守卫用例要能回答
    /// "新增的那种事件有人判断过吗"，而 switch 分支在运行时不可枚举。两份都在
    /// 同一次修改里改，守卫用例抓的是"两边都没改"，这正是唯一靠人记住会漏的那一步。
    /// </remarks>
    internal static readonly FrozenSet<Type> DetachedTypes = new[]
    {
        typeof(UserMessageEvent),
        typeof(DeveloperMessageEvent),
        typeof(SystemMessageEvent),
        typeof(ToolResultEvent),
        typeof(AssistantMessageEvent),
        typeof(AssistantAttemptEvent),
        typeof(RequestHeaderEvent),
        typeof(UnknownSessionEvent),
        typeof(AgentInboxSplicedEvent),
    }.ToFrozenSet();

    /// <summary>没有可变面的事件类型：它们的全部字段都是标量或不可变记录。</summary>
    internal static readonly FrozenSet<Type> ImmutableSurfaceTypes = new[]
    {
        typeof(TurnStartEvent),
        typeof(TurnEndEvent),
        typeof(StepStartEvent),
        typeof(StepEndEvent),
        typeof(ToolCallEvent),
        typeof(RequestContextEvent),
        typeof(SessionEndSeedEvent),
        // 一个枚举加一个布尔：没有可共享的容器。它不是 Ignorable 的插件位，所以不能走
        // `UnknownSessionEvent` 那条"整棵 JSON 树复制"的路。
        typeof(SandboxModeEvent),
        // 审批那一对审计事件：一个名义 id ＋ 字符串 ＋ 可空的名义 id，没有可共享的容器。
        typeof(ApprovalAskedEvent),
        typeof(ApprovalDecidedEvent),
        // 与 SandboxModeEvent 同构：一个枚举加一个布尔。
        typeof(ApprovalPolicyEvent),
        // 【§403】一个绝对目录字符串：没有可共享的容器，走 ImmutableSurfaceTypes。
        typeof(WorkingDirectoryChangeEvent),
    }.ToFrozenSet();

    /// <summary>复制一条事件，使它与调用方不共享任何可变容器。</summary>
    /// <param name="evt">候选事件。</param>
    /// <param name="subject">出错时点名的前缀（事件与序号）。</param>
    /// <returns>值相等、可变容器全是新实例的事件。</returns>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">
    /// 某个无类型出口不是 JSON 树，或出现没有脱钩规则的事件子类。
    /// </exception>
    public static SessionEvent Capture(SessionEvent evt, string subject)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentNullException.ThrowIfNull(subject);

        return evt switch
        {
            UserMessageEvent user => user with
            {
                Message = (UserMessage)user.Message.Detach(),
                SourceEventSeqs = CopySeqList(user.SourceEventSeqs),
            },
            DeveloperMessageEvent developer => developer with
            {
                Message = (DeveloperMessage)developer.Message.Detach(),
                SourceEventSeqs = CopySeqList(developer.SourceEventSeqs),
            },
            SystemMessageEvent system => system with
            {
                Message = (SystemMessage)system.Message.Detach(),
                SourceEventSeqs = CopySeqList(system.SourceEventSeqs),
            },
            ToolResultEvent result => result with
            {
                Message = (ToolResultMessage)result.Message.Detach(),
                SourceEventSeqs = CopySeqList(result.SourceEventSeqs),
                // `meta` 是 JSON 树：判据与复制同一趟（同上游 `snapshotJsonValue`）。
                Meta = JsonSerializable.Capture(result.Meta, subject, "data.meta"),
            },
            AssistantMessageEvent assistant => assistant with
            {
                Message = DetachAssistantMessage(assistant.Message, subject),
                Stream = DetachStream(assistant.Stream, subject, "data.message.stream"),
            },
            AssistantAttemptEvent attempt => attempt with
            {
                Stream = DetachStream(attempt.Stream, subject, "data.stream"),
            },
            RequestHeaderEvent header => header with
            {
                Header = CopyHeader(header.Header, subject),
            },
            UnknownSessionEvent unknown => unknown with
            {
                Data = JsonSerializable.Capture(unknown.Data, subject, "data"),
            },
            // 待处理输入的改动带一条消息列表（`inserted`），脱钩方式与上面的消息事件同一套：
            // 逐条 `Detach()`。**不能只换外层数组**——那样内容块与来源里的列表仍与调用方共享。
            AgentInboxSplicedEvent splice => splice with
            {
                Inserted = [.. splice.Inserted.Select(static message => (UserMessage)message.Detach())],
            },
            _ when ImmutableSurfaceTypes.Contains(evt.GetType()) => evt,
            _ => throw new InvalidOperationException(
                $"{subject}: event type \"{evt.GetType().Name}\" has no snapshot rule; "
                + "either detach its mutable fields or register it as having none"),
        };
    }

    private static SessionSeq[]? CopySeqList(IReadOnlyList<SessionSeq>? seqs) =>
        seqs is null ? null : [.. seqs];

    /// <summary>复制助手消息：内容、来源里的列表，以及 <see cref="ReplayEnvelope"/> 的那棵 JSON 树。</summary>
    /// <param name="message">原消息。</param>
    /// <param name="subject">出错时点名的前缀（事件与序号）。</param>
    /// <returns>不共享任何可变容器的消息。</returns>
    /// <remarks>
    /// <b>为什么要在这里重建而不是让 <see cref="Dsh.Ai"/> 自己做完。</b>
    /// <see cref="Message.Detach"/> 能换新内容列表与来源里的列表，但它**看不到**
    /// "这是不是一棵 JSON 树"的判据——那份判据在本包（<see cref="JsonSerializable"/>）。
    /// 所以在它交出的结果上再走一遍：只补 <see cref="ModelMessageSource.ReplayState"/> 的深拷贝。
    /// </remarks>
    private static AssistantMessage DetachAssistantMessage(AssistantMessage message, string subject)
    {
        var detached = (AssistantMessage)message.Detach();
        return detached.Source is { ReplayState: ReplayEnvelope envelope }
            ? new AssistantMessage(
                detached.Id,
                detached.Content,
                detached.Source with
                {
                    ReplayState = DetachEnvelope(
                        envelope, subject, "data.message.source.replayState"),
                })
            : detached;
    }

    /// <summary>深拷贝一个重放信封的两半。</summary>
    /// <param name="envelope">原信封。</param>
    /// <param name="subject">出错时点名的前缀（事件与序号）。</param>
    /// <param name="field">出错时点名的字段前缀。</param>
    /// <returns>两半都与调用方脱钩的信封。</returns>
    /// <remarks>
    /// <b>只换一层是不够的。</b> 上一版把 <c>Blocks</c> 换成了新数组，元素仍是调用方的字典——
    /// 症状与"没换"完全一样：适配器事后改自己那个响应对象，日志跟着变。
    /// 这也是本条（<c>C115</c>）第五次以同一形态出现：**容器换了、容器里的东西没换**。
    /// </remarks>
    private static ReplayEnvelope DetachEnvelope(ReplayEnvelope envelope, string subject, string field) =>
        new(
            JsonSerializable.Capture(envelope.Response, subject, $"{field}.response"),
            envelope.Blocks is null
                ? null
                : [.. envelope.Blocks.Select((block, index) =>
                    JsonSerializable.Capture(block, subject, $"{field}.blocks[{index}]"))]);

    /// <summary>深拷贝一条紧凑助手流：记录的成员列表与原始 chunk 都换新。</summary>
    /// <param name="stream">记录列表。</param>
    /// <param name="subject">出错时点名的前缀（事件与序号）。</param>
    /// <param name="field">出错时点名的字段前缀。</param>
    /// <returns>与调用方不共享任何容器的记录数组。</returns>
    /// <exception cref="InvalidOperationException">出现没有脱钩规则的记录子类。</exception>
    /// <remarks>
    /// <b>默认分支抛。</b> <see cref="AssistantStreamRecord"/> 是公开的抽象记录，插件可以加子类；
    /// 加了而这里静默返回原对象，脱钩就悄悄失效且没有用例会红。fail-closed 让"忘了给规则"
    /// 变成 append 期错误——与 <see cref="Capture"/> 对事件子类的处置一致。
    /// </remarks>
    private static AssistantStreamRecord[] DetachStream(
        IReadOnlyList<AssistantStreamRecord> stream,
        string subject,
        string field)
    {
        var records = new AssistantStreamRecord[stream.Count];
        for (var index = 0; index < stream.Count; index++)
        {
            records[index] = DetachRecord(stream[index], subject, $"{field}[{index}]");
        }

        return records;
    }

    private static AssistantStreamRecord DetachRecord(
        AssistantStreamRecord record,
        string subject,
        string field) => record switch
    {
        TextChunksRecord run => run with { Dt = [.. run.Dt], Texts = [.. run.Texts] },
        ReasoningChunksRecord run => run with { Dt = [.. run.Dt], Texts = [.. run.Texts] },
        ToolCallChunksRecord run => run with { Dt = [.. run.Dt], Args = [.. run.Args] },
        RawChunkRecord raw => raw with { Chunk = DetachChunk(raw.Chunk, subject, field) },
        _ => throw new InvalidOperationException(
            $"{subject}: assistant stream record type \"{record.GetType().Name}\" at {field} "
            + "has no detach rule; detach its mutable fields or stop putting it in the log"),
    };

    /// <summary>深拷贝一个原始 chunk（只有 <see cref="FinishChunk"/> 带可变的 JSON 树）。</summary>
    /// <param name="chunk">原 chunk。</param>
    /// <param name="subject">出错时点名的前缀（事件与序号）。</param>
    /// <param name="field">出错时点名的字段前缀。</param>
    /// <returns>与调用方脱钩的 chunk。</returns>
    /// <exception cref="InvalidOperationException">出现没有脱钩规则的 chunk 子类。</exception>
    private static StreamChunk DetachChunk(StreamChunk chunk, string subject, string field) => chunk switch
    {
        FinishChunk { ReplayState: ReplayEnvelope envelope } finish => finish with
        {
            ReplayState = DetachEnvelope(envelope, subject, $"{field}.chunk.replayState"),
        },

        // ⚠️ 【§752 收口】这一格不再是共享面：BlockEndChunk 必须换新实例，
        // 而且里面的 ContentBlock 只能认生产闭合集合里的七种；插件块 fail-closed。
        BlockEndChunk end => end with
        {
            Block = DetachBlock(end.Block, subject, $"{field}.chunk.block"),
        },

        // 其余五种的字段全是标量与标量记录，共享同一个实例是判过的结论，不是省事。
        BlockStartChunk or TextDeltaChunk or ReasoningDeltaChunk or ToolCallDeltaChunk
            or UsageChunk or FinishChunk => chunk,

        _ => throw new InvalidOperationException(
            $"{subject}: stream chunk type \"{chunk.GetType().Name}\" at {field} has no detach rule"),
    };

    /// <summary>
    /// 内容块的脱钩规则：七种已知块的字段全是标量或标量记录，可原样共享；
    /// 插件扩展块可能带可变容器，本层无法递归又不做反射，必须 fail-closed。
    /// </summary>
    private static ContentBlock DetachBlock(ContentBlock block, string subject, string field) => block switch
    {
        TextBlock or ReasoningBlock or ImageBlock or FileBlock
            or ToolCallBlock or ToolAdditionBlock or ToolRemovalBlock => block,

        _ => throw new InvalidOperationException(
            $"{subject}: content block type \"{block.GetType().Name}\" at {field} has no detach rule"),
    };

    /// <summary>复制请求头的两个列表（工具 schema 与停止序列）。</summary>
    /// <param name="header">原请求头。</param>
    /// <param name="subject">出错时点名的前缀（事件与序号）。</param>
    /// <returns>列表都是新实例、schema 内部也脱钩的请求头。</returns>
    /// <remarks>
    /// <b>元素不再共享。</b> 上一版只把 <c>Tools</c> 换成新数组，每个
    /// <see cref="ToolSchema"/> 的 <c>Parameters</c> 仍是调用方的字典——
    /// 调用方（工具注册表）事后往 schema 里加一个字段，日志里的请求头跟着变。
    /// <see cref="LlmCallConfig"/> 的相等性按 <c>Stop</c> 的**元素**比较（见其
    /// <c>Equals</c>），所以换一份列表不影响"配置变没变"的判定。
    /// </remarks>
    private static EpochHeader CopyHeader(EpochHeader header, string subject) => header with
    {
        Config = header.Config with
        {
            Stop = header.Config.Stop is null ? null : [.. header.Config.Stop],
        },
        Tools = header.Tools is null
            ? null
            : [.. header.Tools.Select(tool => CopyToolSchema(tool, subject))],
    };

    /// <summary>深拷贝一个工具 schema：<c>parameters</c> 这棵 JSON 树换成新容器。</summary>
    /// <param name="tool">原 schema。</param>
    /// <param name="subject">出错时点名的前缀（事件与序号）。</param>
    /// <returns>不共享 <c>parameters</c> 的 schema。</returns>
    /// <remarks>
    /// <b>逐值用同一个判据。</b> 顶层自己建 <see cref="Dictionary{TKey,TValue}"/> 是为了保住
    /// <see cref="ToolSchema.Parameters"/> 的类型（<see cref="JsonSerializable.Capture"/>
    /// 返回的是 <see cref="object"/>），键序按遍历顺序保留——它决定写盘字节序。
    /// </remarks>
    private static ToolSchema CopyToolSchema(ToolSchema tool, string subject)
    {
        var parameters = new Dictionary<string, object?>(tool.Parameters.Count, StringComparer.Ordinal);
        foreach (var pair in tool.Parameters)
        {
            parameters[pair.Key] = JsonSerializable.Capture(
                pair.Value, subject, "data.header.tools[].parameters." + pair.Key);
        }

        return tool with { Parameters = parameters };
    }
}

