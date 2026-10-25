namespace Dsh.Session;

using Dsh.Ai;

/// <summary>事件级校验：载荷的局部自洽（上游 <c>validateSessionEventData</c>）与表面元数据（上游 <c>validateSurfaceMetadata</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这一层只管"这条事件自己说不说得通"，不管它和日志里别的条目关系如何。</b>
/// 上游的注释写的是 "This does not validate complete event payloads or embedded provider
/// streams"——请求头字段、developer 角色/内容、工具失败元数据这三类**局部**矛盾在它这里拒；
/// "这个 <c>headerSeq</c> 指向的头真的存在吗""被遮蔽的节点都引用了吗"属于关系校验，
/// 在 <see cref="AssertDeveloperHeader"/> 与 <see cref="AssertSourceEventReferences"/> 里。
/// 两级分开的好处是：落盘前只需要前者（便宜），而重建表面时才需要后者（要扫历史）。
/// </para>
/// <para>
/// <b>错误文案逐字照抄上游。</b> 这些字符串不是给人看的装饰：它们是跨语言的
/// <b>可观察行为</b>——上游 spec 用正则断言它们，本仓的测试也用同样的正则。
/// 唯一的例外在 <see cref="SurfaceOpOf"/> 的注释里说明。
/// </para>
/// </remarks>
public static class SessionEventValidation
{
    /// <summary>校验一条事件里**只与它自己有关**的那些字段。</summary>
    /// <param name="evt">要校验的事件。</param>
    /// <param name="subject">出错时用来定位事件的描述（例如 <c>session event at seq 3</c>）。</param>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">字段组合自相矛盾。</exception>
    /// <remarks>
    /// <b>上游的四条判据里，只有两条在本仓可达。</b>
    /// <list type="number">
    /// <item>"<c>developer/message</c> 与 developer 角色必须同时出现"——本仓
    /// <see cref="DeveloperMessageEvent"/> 只收 <see cref="DeveloperMessage"/>，
    /// 而它的 <c>Role</c> 是常量，所以这条**不可表达**。</item>
    /// <item>"非 developer 角色不得带工具增删块"——可达（<see cref="UserMessageEvent"/>
    /// 的载荷就是一条消息本身，谁都能往里塞一个 <see cref="ToolAdditionBlock"/>）。</item>
    /// <item>"<c>tool-addition</c> 必须省略内联工具定义"——本仓的
    /// <see cref="ToolAdditionBlock"/> 只有工具名一个字段，没有地方放定义，**不可表达**。</item>
    /// <item>"<c>headerSeq</c> 恰好当有工具新增时必填"——可达，且是最容易写错的一条：
    /// 缺席却有新增，得到的是一段无法解释的历史（工具从哪来的没有出处）。</item>
    /// </list>
    /// 不可表达的两条落在 `C113` 里登记。
    /// </remarks>
    public static void ValidateEventData(SessionEvent evt, string subject)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentNullException.ThrowIfNull(subject);

        switch (evt)
        {
            case UserMessageEvent user:
                RequireMessageIdentity(user.Message, subject);
                RejectToolChangeBlocks(user.Message, subject);
                break;
            case SystemMessageEvent system:
                RequireMessageIdentity(system.Message, subject);
                RejectToolChangeBlocks(system.Message, subject);
                break;
            case AssistantMessageEvent assistant:
                RequireMessageIdentity(assistant.Message, subject);
                RejectToolChangeBlocks(assistant.Message, subject);
                break;
            case DeveloperMessageEvent developer:
                RequireMessageIdentity(developer.Message, subject);
                ValidateDeveloperBlocks(developer, subject);
                break;
            case ToolResultEvent result:
                RequireMessageIdentity(result.Message, subject);
                RejectToolChangeBlocks(result.Message, subject);
                // **无类型出口之一**（`C115`/`C168`）：上游在 append 用 `isJsonValue` 校验全部事件数据，
                // 本仓能装进任意对象的只有这里与 `UnknownSessionEvent.Data`。
                JsonSerializable.Validate(result.Meta, subject, "data.meta");
                if (result.Error is not null && !result.Message.IsError)
                {
                    throw new InvalidOperationException($"{subject} error requires message.isError === true");
                }

                break;
            case RequestHeaderEvent header:
                ValidateRequestHeader(header, subject);
                break;

            // 其余事件没有"局部自洽"这一层：边界、尝试、插件记录要么没有可矛盾的字段，
            // 要么由各自的类型保证。
            case UnknownSessionEvent unknown:
                // **无类型出口之二**：认不出的类型把整段载荷原样带进来，它是唯一
                // 能装进任意对象且**不在**已知事件清单里的地方。上游的 `isJsonValue`
                // 对全部事件数据生效，这里必须单独收口（`C115`/`C168`）。
                JsonSerializable.Validate(unknown.Data, subject, "data");
                break;
            default:
                break;
        }
    }

    /// <summary>拒一条没有身份的消息。</summary>
    /// <param name="message">消息。</param>
    /// <param name="subject">出错时用来定位事件的描述。</param>
    /// <exception cref="InvalidOperationException">消息的 id 是空串。</exception>
    /// <remarks>
    /// <para>
    /// <b>这条来自上游 <c>assertMessageEventShape</c>，不是 <c>validateSessionEventData</c>。</b>
    /// 上游的 <c>adoptSessionEvent</c> 依次跑三个校验：载荷局部自洽、表面元数据、
    /// 消息形状。前两个在 <see cref="ValidateEventData"/> 与
    /// <see cref="ValidateSurfaceMetadata"/> 里；消息形状那一层剩下的可达判据就是这一条。
    /// </para>
    /// <para>
    /// <b>上游那层有五条判据，本仓只有一条可达。</b> 另外四条是"role 必须匹配事件类型"、
    /// "source.kind 必须非空"、"content 必须是数组"、"system/assistant/tool 各自的
    /// source 专属约束"——本仓的消息子类把 role 写成常量、把 source 收紧成具名类型、
    /// 把 content 收紧成列表，于是那四条**构造不出来**（`C113` 同款）。
    /// 唯独 id：<see cref="MessageId"/> 允许空串（它是只包了个字符串的 struct，
    /// 默认值就是空），所以"没有身份的消息"在 C# 里照样造得出，判据必须留着。
    /// </para>
    /// <para>
    /// <b>为什么这件事重要。</b> 消息 id 是表面折叠、fork 切点、去重三件事的共同键。
    /// 一个空 id 的消息会让两条不同的事件看起来是同一个。
    /// </para>
    /// </remarks>
    public static void RequireMessageIdentity(Message message, string subject)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(subject);

        if (message.Id.IsEmpty)
        {
            throw new InvalidOperationException($"{subject} lacks an identified message");
        }
    }

    /// <summary>校验一条事件的表面元数据，并返回它的表面操作。</summary>
    /// <param name="evt">要校验的事件。</param>
    /// <returns>表面操作；log-only 事件与"认不出但可跳过"的记录返回 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="evt"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">标记缺失、出现在不该出现的类型上，或引用不早于自身。</exception>
    /// <remarks>
    /// <para>
    /// <b>不检查"这条事件在不在日志里、在不在表面上"。</b> 那是 <see cref="SurfaceFolding.Fold"/>
    /// 与 <see cref="SurfaceManager"/> 的事，因为只有它们手上有当前表面。
    /// </para>
    /// <para>
    /// <b>"认不出的类型 + <see cref="SessionEvent.Ignorable"/> 直接放行"是刻意的。</b>
    /// 它表达的是"更新的 harness 写下的插件记录，本构建不认识但可以安全跳过"。
    /// 跳过包括**不读它的元数据**——连"它带没带 <c>surfaceOp</c>"都不问，
    /// 因为本构建没有解释那份载荷的能力。
    /// </para>
    /// </remarks>
    public static SurfaceOp? ValidateSurfaceMetadata(SessionEvent evt)
    {
        ArgumentNullException.ThrowIfNull(evt);

        var op = SurfaceOpOf(evt);
        if (op is { } declared && declared.IsReplace
            && (declared.StartSeq >= evt.Seq || declared.EndSeq >= evt.Seq))
        {
            throw new InvalidOperationException(
                $"surface replace at seq {evt.Seq}: startSeq and endSeq must reference earlier events");
        }

        if (op is not null)
        {
            AssertSourceEventReferences(evt, []);
        }

        return op;
    }

    /// <summary>校验引用集：必须是数组、非空、无重复、全部早于自身，且覆盖每一个被遮蔽的节点。</summary>
    /// <param name="evt">携带引用集的事件。</param>
    /// <param name="shadowedSeqs">这次替换实际移除的表面节点（按表面顺序）；无遮蔽时为空。</param>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">引用集不满足上述任一判据。</exception>
    /// <remarks>
    /// <para>
    /// <b>"必须覆盖每一个被遮蔽的节点"是这条校验的主体。</b> 引用集的意义是"这次替换的内容
    /// 是从哪几条事件推出来的"——一条被替换掉却没被引用的节点，等于"内容变了但没人说得清
    /// 为什么变"。压缩（compaction）之后审计一段历史，靠的就是这份对应关系。
    /// </para>
    /// <para>
    /// <b>判据顺序是契约</b>：重复先于"不是更早的"。两个都坏时上游报的是重复
    /// （<c>sources.size !== raw.length</c> 在前），本仓照抄这个顺序——
    /// 换成"先报不是更早的"，测试里的正则就对不上了。
    /// </para>
    /// <para>
    /// <b>元素本身的合法性在上游是逐条运行时判的，在本仓由类型保证。</b> 上游对稀疏数组、
    /// 字符串、小数、负数各报一句 <c>sourceEventSeqs must densely contain non-negative safe integers</c>；
    /// 本仓的 <see cref="CitingSurfaceSessionEvent.SourceEventSeqs"/> 是 <see cref="SessionSeq"/> 列表，
    /// 那些值**构造不出来**（<see cref="SessionSeq"/> 自己会拒，报的是它自己的文案）。
    /// </para>
    /// </remarks>
    public static void AssertSourceEventReferences(
        SessionEvent evt,
        IReadOnlyList<SessionSeq> shadowedSeqs)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentNullException.ThrowIfNull(shadowedSeqs);

        var sources = new HashSet<SessionSeq>();
        if ((evt as CitingSurfaceSessionEvent)?.SourceEventSeqs is { } declared)
        {
            if (declared.Count == 0)
            {
                throw new InvalidOperationException("sourceEventSeqs must not be empty");
            }

            SessionSeq? nonEarlier = null;
            foreach (var source in declared)
            {
                sources.Add(source);
                if (nonEarlier is null && source >= evt.Seq)
                {
                    nonEarlier = source;
                }
            }

            if (sources.Count != declared.Count)
            {
                throw new InvalidOperationException("sourceEventSeqs must not contain duplicates");
            }

            if (nonEarlier is { } future)
            {
                throw new InvalidOperationException(
                    $"sourceEventSeqs must reference earlier events: {future} >= current seq {evt.Seq}");
            }
        }

        var missing = new List<SessionSeq>();
        foreach (var seq in shadowedSeqs)
        {
            if (!sources.Contains(seq))
            {
                missing.Add(seq);
            }
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                "surface replace: sourceEventSeqs must include every shadowed surface node; missing "
                + string.Join(", ", missing));
        }
    }

    /// <summary>把 <c>developer/message</c> 的工具新增解析回它引用的那份历史请求头。</summary>
    /// <param name="evt">要校验的事件；不是 <c>developer/message</c> 时直接返回。</param>
    /// <param name="events">同一段日志窗口（下标 0 对应 <paramref name="baseSeq"/>）。</param>
    /// <param name="baseSeq">窗口第一条事件的绝对序号。</param>
    /// <exception cref="ArgumentNullException">参数为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">引用不存在、指向的不是请求头，或头里没有唯一的完整定义。</exception>
    /// <remarks>
    /// <para>
    /// <b>为什么必须回查请求头。</b> <c>tool-addition</c> 块只带一个工具名——完整定义（描述与
    /// 参数 schema）不跟着历史走，它在更早的那条 <c>request/header</c> 里。不回查的话，
    /// "模型在第 5 步用了一个工具"这件事就没有可解释的定义来源，重放时无从复现。
    /// </para>
    /// <para>
    /// <b>"恰好一个"而不是"至少一个"。</b> 同名工具在同一个头里出现两次，说明装配那一步
    /// 出了问题；这时候随便取一个都会让重放依赖一个不确定的选择。
    /// </para>
    /// <para>
    /// <b><c>deferLoading</c> 那一条在本仓塌成不可达。</b> 上游写的是"字段存在时必须为 <c>true</c>"，
    /// 本仓的 <see cref="ToolSchema.DeferLoading"/> 是 <see cref="bool"/>——<c>false</c> 就是"没写"，
    /// 没有第三个状态可判。`C113` 里登记了这一点。
    /// </para>
    /// </remarks>
    public static void AssertDeveloperHeader(
        SessionEvent evt,
        IReadOnlyList<SessionEvent> events,
        SessionLogOffset baseSeq)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentNullException.ThrowIfNull(events);

        if (evt is not DeveloperMessageEvent developer)
        {
            return;
        }

        ValidateEventData(evt, $"developer/message at seq {evt.Seq}");
        if (developer.HeaderSeq is not { } headerSeq)
        {
            return;
        }

        var index = headerSeq.Value - baseSeq.Value;
        if (headerSeq >= evt.Seq
            || index < 0
            || index >= events.Count
            || events[(int)index] is not RequestHeaderEvent header)
        {
            throw new InvalidOperationException(
                "developer/message headerSeq must reference an earlier request/header");
        }

        foreach (var block in developer.Message.Content)
        {
            if (block is not ToolAdditionBlock addition)
            {
                continue;
            }

            var definitions = new List<ToolSchema>();
            foreach (var tool in header.Header.Tools ?? [])
            {
                if (string.Equals(tool.Name, addition.ToolName, StringComparison.Ordinal))
                {
                    definitions.Add(tool);
                }
            }

            if (definitions.Count != 1)
            {
                throw new InvalidOperationException(
                    $"developer/message tool-addition \"{addition.ToolName}\" must name exactly one tool in headerSeq {headerSeq}");
            }

            var definition = definitions[0];
            if (definition.Description is null || definition.Parameters is null)
            {
                throw new InvalidOperationException(
                    $"developer/message tool-addition \"{addition.ToolName}\" requires a complete tool definition in headerSeq {headerSeq}");
            }
        }
    }

    /// <summary>取事件的表面操作，并拒掉"标记与类型不配套"的三种形态。</summary>
    /// <remarks>
    /// <b>本仓这里只有两个可达分支，上游有三个。</b> 上游的第三个是
    /// <c>carries an invalid surfaceOp</c> / <c>invalid replace surfaceOp</c>：
    /// 它要接住"<c>surfaceOp</c> 是 <c>null</c>、是数组、字段名不对、序号是 <c>-0</c>"
    /// 这一类从 JSON 文本里来的畸形值。本仓的 <see cref="SurfaceOp"/> 是
    /// 只有两态的 <c>readonly record struct</c>，两端都是 <see cref="SessionSeq"/>，
    /// 于是那些形态**构造不出来**——畸形值的拒绝搬到了 JSON 读取器（`C113`）。
    /// </remarks>
    private static SurfaceOp? SurfaceOpOf(SessionEvent evt)
    {
        if (!SessionSurfaceGuards.IsEligible(evt.Type))
        {
            // 认不出的类型 + 可跳过的标记：载荷原样留着，连元数据都不读。
            if (evt.Ignorable && !KnownSessionEventTypes.All.Contains(evt.Type))
            {
                return null;
            }

            if (evt is SurfaceSessionEvent)
            {
                throw new InvalidOperationException(
                    $"session event \"{evt.Type}\" is not surface-eligible and cannot carry surfaceOp");
            }

            return null;
        }

        if (evt is not SurfaceSessionEvent surface)
        {
            throw new InvalidOperationException(
                $"session event \"{evt.Type}\" is surface-eligible and requires a surfaceOp marker");
        }

        return surface.SurfaceOp;
    }

    private static void RejectToolChangeBlocks(Message message, string subject)
    {
        foreach (var block in message.Content)
        {
            if (block is ToolAdditionBlock or ToolRemovalBlock)
            {
                throw new InvalidOperationException($"{subject} tool-change blocks require developer role");
            }
        }
    }

    private static void ValidateDeveloperBlocks(DeveloperMessageEvent developer, string subject)
    {
        var hasAdditions = false;
        foreach (var block in developer.Message.Content)
        {
            switch (block)
            {
                case ToolAdditionBlock addition:
                    if (string.IsNullOrEmpty(addition.ToolName))
                    {
                        throw new InvalidOperationException(
                            $"{subject} {addition.Type} requires a nonempty toolName");
                    }

                    hasAdditions = true;
                    break;
                case ToolRemovalBlock removal:
                    if (string.IsNullOrEmpty(removal.ToolName))
                    {
                        throw new InvalidOperationException(
                            $"{subject} {removal.Type} requires a nonempty toolName");
                    }

                    break;
                default:
                    break;
            }
        }

        if (hasAdditions != developer.HeaderSeq is not null)
        {
            throw new InvalidOperationException(
                $"{subject} requires headerSeq exactly when tool additions are present");
        }
    }

    private static void ValidateRequestHeader(RequestHeaderEvent evt, string subject)
    {
        var header = evt.Header;
        if (header is null)
        {
            throw new InvalidOperationException($"{subject} data must be an object");
        }

        if (header.Tools is { Count: 0 })
        {
            throw new InvalidOperationException($"{subject} must omit empty tools");
        }

        if (header.AdapterDefaults is { } defaults && !defaults.ReasoningEffort && !defaults.MaxTokens)
        {
            throw new InvalidOperationException($"{subject} must omit empty adapterDefaults");
        }
    }
}
