namespace Dsh.Session.Json;

using Dsh.Session.Format;

/// <summary>把强类型会话事件编成格式层的 JSON 记录（本仓独有的一层，上游没有对等物）。</summary>
/// <remarks>
/// <para>
/// <b>为什么需要这座桥。</b> 上游 `SessionFormatEvent` 与 `SessionEvent` 是**同一个运行时对象**，
/// 只是两套类型声明，所以 `encodeEvent` 直接吃事件、`decodeRow` 出来直接 `as SessionEvent`。
/// 本仓的 `SessionEvent` 是强类型 record 联合，而格式层铁律不许 `Dsh.Session.Format*` 引
/// `Dsh.Session`，所以"JSON 形状"与"强类型事件"之间必然有一次显式转换。
/// </para>
/// <para>
/// <b>本仓的键序是规范形态，不是上游键序的复刻。</b> 上游磁盘上的键序由生产路径决定
/// （见 csproj 里的长注释），同一个 `user/message` 在不同生产者手里可以是
/// `content,source,role,id` 或别的顺序。互操作只依赖键集，所以本仓固定一套顺序：
/// <c>type, seq, time, data</c>，之后（表面事件）<c>sourceEventSeqs</c>、<c>surfaceOp</c>，
/// 最后 <c>ignorable</c>。前三项照上游 `Session.append` 的字面量顺序，
/// 后两项照它的 `surfaceMetadata` 展开顺序（`sourceEventSeqs` 在 `surfaceOp` **之前**），
/// `ignorable` 照 `#appendRecord` 的写法排在最后。
/// </para>
/// <para>
/// <b>16 种有具体 record 的事件全部已移植</b>（`B3.1h1b`–`h1e`）：<c>turn/start</c>、<c>turn/end</c>、
/// <c>step/start</c>、<c>step/end</c>、<c>session/end-seed</c>、消息家族的
/// <c>user/message</c>、<c>developer/message</c>、<c>system/message</c>、<c>tool/result</c>、
/// <c>tool/call</c>、助手那半边 <c>assistant/message</c>、<c>assistant/attempt</c>，
/// 以及请求头那半边 <c>request/header</c>、<c>request/context</c>，再加 B3.2 的
/// <c>agent/inbox/spliced</c>（事件声明在 L4、语义属于 L5，`C236`）。
/// 剩下 46 种走 <c>UnknownSessionEvent</c>（上游可合并扩展的插件事件，`C110`）：
/// 载荷原样透传，只有"读一方不认识这个 type"那条纪律要求它们带 <c>ignorable</c>。
/// 不支持的形状**当场抛**，不放行半成品——一条编错形状的事件写进日志，
/// 症状是"这行日志自己读不回来"，而且要等到下次打开会话才发现。
/// </para>
/// </remarks>
public static class SessionEventJson
{
    /// <summary>编码一条会话事件，产出格式层可直接交给当前编码器的记录。</summary>
    /// <param name="event">要编码的事件。</param>
    /// <returns>物理记录（尚未做 v4 的行压缩）。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="event"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="NotSupportedException">该事件的形状尚未移植（见类型文档）。</exception>
    public static SessionFormatEvent Encode(SessionEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);

        return new SessionFormatEvent(EncodeEntries(@event));
    }

    /// <summary>按规范顺序拼出整条记录。</summary>
    /// <param name="event">要编码的事件。</param>
    /// <returns>有序键值对。</returns>
    /// <remarks>
    /// <b><c>ignorable</c> 只在为真时出现。</b> 上游类型是字面量 <c>true</c>，
    /// 而本仓是 <see cref="SessionEvent.Ignorable"/>（<see cref="bool"/>，默认假）。
    /// 写成 <c>"ignorable":false</c> 会被 v2 解码器**硬拒**——它不是"多余的假值"，
    /// 而是一个上游根本不会产生的形状（`C154`）。
    /// </remarks>
    private static List<KeyValuePair<string, SessionJsonValue>> EncodeEntries(SessionEvent @event)
    {
        var entries = new List<KeyValuePair<string, SessionJsonValue>>(8)
        {
            new("type", new SessionJsonString(@event.Type)),
            new("seq", SessionJsonNumber.Of(@event.Seq.Value)),
            new("time", SessionJsonNumber.Of(@event.Time)),
            new("data", EncodeData(@event)),
        };

        // 表面元数据：只有那五种消息类事件能带。上游用条件类型
        // （`T extends SurfaceEventType ? [opts: SurfaceIntent<T>] : []`）保证"别的类型带不上"，
        // 本仓用 SurfaceSessionEvent 这一层基类保证同一件事，所以这里不需要再判 type 字符串。
        if (@event is SurfaceSessionEvent surface)
        {
            if (@event is CitingSurfaceSessionEvent { SourceEventSeqs: { } sourceSeqs })
            {
                entries.Add(new("sourceEventSeqs", EncodeSourceEventSeqs(sourceSeqs)));
            }

            entries.Add(new("surfaceOp", EncodeSurfaceOp(surface.SurfaceOp)));
        }

        if (@event.Ignorable)
        {
            entries.Add(new("ignorable", SessionJsonBoolean.True));
        }

        return entries;
    }

    /// <summary>编一条事件的 <c>data</c>。</summary>
    /// <param name="event">事件。</param>
    /// <returns>载荷对象。</returns>
    /// <exception cref="NotSupportedException">载荷形状尚未移植。</exception>
    /// <remarks>
    /// <para>
    /// <b>形状逐字照上游 <c>SessionEventMap</c>，四处不对称值得单独记住：</b>
    /// </para>
    /// <list type="number">
    ///   <item><description>
    ///   <c>user/message</c> 的 <c>data</c> **就是消息本身**，而
    ///   <c>developer/message</c>、<c>system/message</c>、<c>tool/result</c> 的是
    ///   <c>{ turn, step, message }</c>。照着"都包一层"的直觉写会得到一份读不回来的日志。
    ///   </description></item>
    ///   <item><description>
    ///   <c>session/end-seed</c> 上游类型是 <c>{ inherited?: true }</c>：只有"是种子"
    ///   这一个方向能被写出来，<c>false</c> 根本不是合法值。本仓
    ///   <see cref="SessionEndSeedEvent.Inherited"/> 是布尔，所以假必须编成**空对象**
    ///   <c>{}</c>。写错方向的后果不是报错——是把活工作误判成种子历史。
    ///   </description></item>
    ///   <item><description>
    ///   <c>request/header</c> 的 <c>startsSeries</c> 同理：<c>startsSeries?: true</c>。
    ///   </description></item>
    ///   <item><description>
    ///   <c>turn/end</c> 与 <c>tool/result</c> 的可选字段（<c>error</c>/<c>meta</c>）
    ///   缺席与 <see langword="null"/> 同义，所以只在该写的时候才加键。
    ///   </description></item>
    /// </list>
    /// </remarks>
    private static SessionJsonValue EncodeData(SessionEvent @event) => @event switch
    {
        TurnStartEvent turn => SessionJson.Object(("turn", SessionJsonNumber.Of(turn.Turn))),

        TurnEndEvent end => SessionJson.Object(
            ("turn", SessionJsonNumber.Of(end.Turn)),
            ("reason", ScalarJson.EncodeTurnEndReason(end.Reason))),

        StepStartEvent start => SessionJson.Object(
            ("turn", SessionJsonNumber.Of(start.Turn)),
            ("step", SessionJsonNumber.Of(start.Step))),

        StepEndEvent end => SessionJson.Object(
            ("turn", SessionJsonNumber.Of(end.Turn)),
            ("step", SessionJsonNumber.Of(end.Step))),

        // 唯一一个"data 就是消息本身"的事件。
        UserMessageEvent user => MessageJson.Encode(user.Message),

        DeveloperMessageEvent developer => developer.HeaderSeq is { } headerSeq
            ? SessionJson.Object(
                ("turn", SessionJsonNumber.Of(developer.Turn)),
                ("step", SessionJsonNumber.Of(developer.Step)),
                ("message", MessageJson.Encode(developer.Message)),
                ("headerSeq", SessionJsonNumber.Of(headerSeq.Value)))
            : SessionJson.Object(
                ("turn", SessionJsonNumber.Of(developer.Turn)),
                ("step", SessionJsonNumber.Of(developer.Step)),
                ("message", MessageJson.Encode(developer.Message))),

        SystemMessageEvent system => SessionJson.Object(
            ("turn", SessionJsonNumber.Of(system.Turn)),
            ("step", SessionJsonNumber.Of(system.Step)),
            ("message", MessageJson.Encode(system.Message))),

        ToolCallEvent call => SessionJson.Object(
            ("turn", SessionJsonNumber.Of(call.Turn)),
            ("step", SessionJsonNumber.Of(call.Step)),
            ("callId", new SessionJsonString(call.CallId.Value)),
            ("name", new SessionJsonString(call.Name)),
            ("arguments", new SessionJsonString(call.Arguments))),

        ToolResultEvent result => EncodeToolResult(result),

        AssistantMessageEvent assistant => EncodeAssistantMessage(assistant),

        AssistantAttemptEvent attempt => SessionJson.Object(
            ("turn", SessionJsonNumber.Of(attempt.Turn)),
            ("step", SessionJsonNumber.Of(attempt.Step)),
            ("stream", StreamJson.EncodeRecords(attempt.Stream))),

        RequestHeaderEvent header => EncodeRequestHeader(header),

        // 又一个"data 就是载荷本身"的事件（与 user/message 同类）。
        RequestContextEvent context => RequestJson.EncodeRequestContext(context.Context),

        SessionEndSeedEvent seed => seed.Inherited
            ? SessionJson.Object(("inherited", SessionJsonBoolean.True))
            : SessionJson.Object(),

        // source 只有一个合法值，所以它按**在不在场**写：在场就带键、不在场就没有这个键。
        SandboxModeEvent sandbox => sandbox.IsDelegation
            ? SessionJson.Object(
                ("mode", new SessionJsonString(SandboxModes.ToWire(sandbox.Mode))),
                ("source", new SessionJsonString(SandboxModes.DelegationSource)))
            : SessionJson.Object(("mode", new SessionJsonString(SandboxModes.ToWire(sandbox.Mode)))),

        AgentInboxSplicedEvent splice => EncodeInboxSplice(splice),

        // 两个可选键按**缺席**写（上游用条件展开，不是写 null）：见记录上的备注。
        ApprovalAskedEvent asked => EncodeApprovalAsked(asked),

        ApprovalDecidedEvent decided => SessionJson.Object(
            ("id", new SessionJsonString(decided.Id.Value)),
            ("outcome", new SessionJsonString(ApprovalOutcomes.ToWire(decided.Outcome)))),

        // 与 sandbox/mode 同构：source 只有一个合法值，按在不在场写。
        ApprovalPolicyEvent policy => policy.IsDelegation
            ? SessionJson.Object(
                ("policy", new SessionJsonString(ApprovalPolicies.ToWire(policy.Policy))),
                ("source", new SessionJsonString(ApprovalPolicies.DelegationSource)))
            : SessionJson.Object(("policy", new SessionJsonString(ApprovalPolicies.ToWire(policy.Policy)))),

        // 【§403】上游 `data: { cwd: string }` 逐字；没有可选键，也不写 null。
        WorkingDirectoryChangeEvent changed => SessionJson.Object(
            ("cwd", new SessionJsonString(changed.Cwd))),

        // ⚠️ 【§403 时效标注】本仓现在认得 `working-directory/change`，下面「47 种插件事件」
        //   是旧时点快照，按 §337 留历史；强类型臂就在上面一行。
        // 剩下 47 种插件事件走这里。载荷是"本仓没有子类"的原样 JSON（C110），
        // 所以 data 直接透传；它必须是**必填键**（格式层要求 data 存在），
        // 于是 null 写成 JSON 的 null 而不是省略——与 C155 那条"可选字段按缺席写"
        // 刚好相反，差别在于这条字段没有"缺席"这个合法形态。
        UnknownSessionEvent unknown => unknown.Data is null
            ? SessionJsonNull.Instance
            : ClrJson.ToJson(unknown.Data),

        _ => throw new NotSupportedException(
            "session event \"" + @event.Type + "\" is not a bridged type; refusing to write a half-encoded row"),
    };

    /// <summary>编 <c>agent/inbox/spliced</c> 的载荷。</summary>
    /// <param name="splice">事件。</param>
    /// <returns>载荷对象。</returns>
    /// <remarks>
    /// <para>
    /// <b>键序照上游字面量：<c>target</c>、<c>start</c>、<c>removedCount</c>、
    /// <c>inserted</c>、<c>outcome</c>。</b> <c>removedCount</c> 排在 <c>inserted</c>
    /// **之前**是容易记反的一处：直觉会先写"插了什么"再写"删了几条"，
    /// 而上游的 <c>mutate</c> 是先 <c>removedCount</c>（展开条件）后 <c>inserted</c>（`C237`）。
    /// </para>
    /// <para>
    /// <b>两个可选键"身上有才写"。</b> 这一层不替生产者归一化：
    /// <c>RemovedCount</c> 显式写成 0 的日志（上游手写 append 造得出来）在校验与折叠里
    /// 与缺席同义，但重编码时保留 0，否则"读进来再写出去"会改掉别人的字节。
    /// 归一化归 <c>ReactLoopInbox</c> 那层干（它只在真删了东西时才带这个键）。
    /// </para>
    /// </remarks>
    private static SessionJsonValue EncodeInboxSplice(AgentInboxSplicedEvent splice)
    {
        var entries = new List<(string Key, SessionJsonValue Value)>(5)
        {
            ("target", new SessionJsonString(splice.Target.Value)),
            ("start", SessionJsonNumber.Of(splice.Start)),
        };

        if (splice.RemovedCount is { } removedCount)
        {
            entries.Add(("removedCount", SessionJsonNumber.Of(removedCount)));
        }

        entries.Add(("inserted", new SessionJsonArray(splice.Inserted.Select(MessageJson.Encode))));

        if (splice.Canceled)
        {
            entries.Add(("outcome", new SessionJsonString(InboxSpliceOutcomes.Canceled)));
        }

        return SessionJson.Object([.. entries]);
    }

    /// <summary>编 <c>request/header</c> 的载荷。</summary>
    /// <param name="request">事件。</param>
    /// <returns>载荷对象。</returns>
    /// <remarks>
    /// <b><c>startsSeries</c> 只在为真时出现</b>（上游 <c>startsSeries?: true</c>）。
    /// 它的语义与 <c>reason</c> 正交：<c>reason === 'series'</c> 说的是"头没变但开始了新序列"，
    /// 而 <c>startsSeries</c> 是"这次请求无论头因何被记录，都开启了独立区分的消息序列"——
    /// 两个都为真的日志看着重复，但一个是头的来源、一个是序列的边界，合并会丢掉后者的独立性。
    /// </remarks>
    private static SessionJsonValue EncodeRequestHeader(RequestHeaderEvent request) =>
        request.StartsSeries
            ? SessionJson.Object(
                ("header", RequestJson.EncodeHeader(request.Header)),
                ("reason", RequestJson.EncodeRequestHeaderReason(request.Reason)),
                ("startsSeries", SessionJsonBoolean.True))
            : SessionJson.Object(
                ("header", RequestJson.EncodeHeader(request.Header)),
                ("reason", RequestJson.EncodeRequestHeaderReason(request.Reason)));

    /// <summary>编 <c>assistant/message</c> 的载荷。</summary>
    /// <param name="assistant">事件。</param>
    /// <returns>载荷对象。</returns>
    /// <remarks>
    /// <para>
    /// <b>用量跟消息一起走，没有单独的 usage 记录。</b> 所以 <c>usage</c> 缺席的含义是
    /// "适配器没报告记账"，不是"消耗为零"。
    /// </para>
    /// <para>
    /// <b><c>interrupted</c> 只在为真时出现</b>（上游 <c>interrupted?: true</c>）：
    /// 它表示"这条消息的文本是交付了一半的"。为假时不能写出键——那会让 v4 的键集判据拒整行。
    /// </para>
    /// </remarks>
    private static SessionJsonValue EncodeAssistantMessage(AssistantMessageEvent assistant)
    {
        List<KeyValuePair<string, SessionJsonValue>> entries =
        [
            new("turn", SessionJsonNumber.Of(assistant.Turn)),
            new("step", SessionJsonNumber.Of(assistant.Step)),
            new("message", MessageJson.Encode(assistant.Message)),
            new("stream", StreamJson.EncodeRecords(assistant.Stream)),
        ];

        if (assistant.Usage is { } usage)
        {
            entries.Add(new("usage", StreamJson.EncodeUsage(usage)));
        }

        if (assistant.Interrupted)
        {
            entries.Add(new("interrupted", SessionJsonBoolean.True));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>编 <c>tool/result</c> 的载荷。</summary>
    /// <param name="result">事件。</param>
    /// <returns>载荷对象。</returns>
    /// <remarks>
    /// <b><c>error</c> 与 <c>meta</c> 各自独立缺席。</b> 上游对 <c>error</c> 有一条
    /// 语义约束（"只有当消息的 <c>isError</c> 为真时才允许出现"），但它由
    /// <c>Session.append</c> 的运行期校验落实，不在编码器；编码器只负责"有就写"。
    /// 把那条约束搬到这里会让"读回一份上游写下的日志再原样写出去"这条路多一个岔口。
    /// </remarks>
    private static SessionJsonValue EncodeToolResult(ToolResultEvent result)
    {
        List<KeyValuePair<string, SessionJsonValue>> entries =
        [
            new("turn", SessionJsonNumber.Of(result.Turn)),
            new("step", SessionJsonNumber.Of(result.Step)),
            new("message", MessageJson.Encode(result.Message)),
        ];

        if (result.Error is { } error)
        {
            entries.Add(new("error", ScalarJson.EncodeToolResultError(error)));
        }

        if (result.Meta is { } meta)
        {
            entries.Add(new("meta", ClrJson.ToJson(meta)));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>编 <c>approval/asked</c> 的载荷。</summary>
    /// <param name="asked">事件。</param>
    /// <returns>载荷对象。</returns>
    /// <remarks>
    /// <b><c>callId</c> 与 <c>reason</c> 各自独立缺席，而且"缺席"不等于写 <c>null</c>。</b>
    /// 上游对这两个键用的是条件展开（<c>...req.callId !== undefined ? { callId } : {}</c>），
    /// 于是"提问方当时没有工具调用"在字节上是**这个键不存在**。本仓的读侧两种都收成
    /// <see langword="null"/>，所以这条差别**只有落盘产物上的判据**能钉住——而它值得钉：
    /// 一段写满 <c>"callId": null</c> 的日志，事后无法回答"当时到底有没有 callId"。
    /// </remarks>
    private static SessionJsonValue EncodeApprovalAsked(ApprovalAskedEvent asked)
    {
        List<KeyValuePair<string, SessionJsonValue>> entries =
        [
            new("id", new SessionJsonString(asked.Id.Value)),
            new("toolName", new SessionJsonString(asked.ToolName)),
        ];

        if (asked.CallId is { } callId)
        {
            entries.Add(new("callId", new SessionJsonString(callId.Value)));
        }

        if (asked.Reason is { } reason)
        {
            entries.Add(new("reason", new SessionJsonString(reason)));
        }

        return new SessionJsonObject(entries);
    }

    /// <summary>编 <c>sourceEventSeqs</c>。</summary>
    /// <param name="seqs">序号集合。</param>
    /// <returns>JSON 数组（扁平数字）。</returns>
    /// <remarks>
    /// <b>写扁平数组，不在这里压区间。</b> 上游 <c>Session.append</c> 也是这么写的：
    /// 事件上挂的是一个普通数组，压缩发生在**物理编码器**里
    /// （<c>encodeSourceEventRanges</c>，对应本仓 <c>ReleasedV2SessionFormatCodec.EncodeEvent</c>）。
    /// 在这里先压一遍会让压缩被执行两次，而第二次是对着已经压过的结构做的——
    /// 那正是"同一段历史两次落盘字节不同"的来源。
    /// </remarks>
    private static SessionJsonValue EncodeSourceEventSeqs(IReadOnlyList<SessionSeq> seqs)
    {
        var items = new List<SessionJsonValue>(seqs.Count);
        foreach (var seq in seqs)
        {
            items.Add(SessionJsonNumber.Of(seq.Value));
        }

        return new SessionJsonArray(items);
    }

    /// <summary>编 <c>surfaceOp</c>。</summary>
    /// <param name="op">表面操作。</param>
    /// <returns>字符串 <c>append</c> 或 <c>{op:"replace",startSeq,endSeq}</c>。</returns>
    /// <remarks>
    /// <b><see cref="SurfaceOp"/> 是 <c>readonly record struct</c>，而 <c>default</c> 就是
    /// <see cref="SurfaceOp.Append"/>。</b> 直接把它当结构体序列化会得到
    /// <c>{"isReplace":false,"startSeq":0,"endSeq":0}</c>——上游只认字符串 <c>"append"</c>
    /// 或那个三元对象，多一个键就整条拒绝。这是这一层最容易写错的一处：
    /// 类型上"能序列化"，语义上完全不是那个形状。
    /// </remarks>
    private static SessionJsonValue EncodeSurfaceOp(SurfaceOp op) =>
        op.IsReplace
            ? SessionJson.Object(
                ("op", new SessionJsonString("replace")),
                ("startSeq", SessionJsonNumber.Of(op.StartSeq.Value)),
                ("endSeq", SessionJsonNumber.Of(op.EndSeq.Value)))
            : new SessionJsonString("append");
}
