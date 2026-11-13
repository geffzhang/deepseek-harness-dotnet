namespace Dsh.Session.Json;

using Dsh.Ai;
using Dsh.Session;
using Dsh.Session.Format;

/// <summary>把格式层的 JSON 记录读回强类型会话事件（本仓独有的一层，与 <see cref="SessionEventJson"/> 互逆）。</summary>
/// <remarks>
/// <para>
/// <b>读一侧要做的判断比写一側多，因为有些"两份事实"在构造之后就只剩一份。</b>
/// 写的时候，一个 <see cref="SystemMessage"/> 只需要写 <c>role</c> 与 <c>source.kind</c>；
/// 读的时候，日志里那两处可能互相矛盾，而 <see cref="SystemMessage"/> 只装得下其中一处。
/// 这一层是那些矛盾最后的可观察点，所以它当场拒，而不是交给校验层——校验层那时已经看不到
/// 第二份事实了。判据的措辞照上游 <c>assertMessageEventShape</c> / <c>validateSurfaceMetadata</c> 抄。
/// </para>
/// <para>
/// <b>它不替校验层做本该由校验层做的事。</b> 消息 id 是不是空、<c>tool/result</c> 的
/// <c>error</c> 要求 <c>isError</c> 为真、<c>headerSeq</c> 与工具新增是否配套、
/// <c>sourceEventSeqs</c> 能不能为空/重复/指向未来——这些在构造之后**仍然看得出来**，
/// 所以留在 <see cref="SessionEventValidation"/>（由 <c>StorageContract</c> 调用）。
/// 一句话：**只拒"装不下"的，其余照样放行交给原来那层**。
/// </para>
/// <para>
/// <b>为什么需要一个会话 id 参数。</b> 退役的 <c>request/header</c> <c>"fallback"</c> 必须在这里拒
/// （`C149`），而它的文案要指出是哪一份日志——上游那份文案里的 <c>meta.id</c> 在读取器手上
/// 只能由调用方给。多一个参数换一条逐字照抄的诊断，值得。
/// </para>
/// </remarks>
public static class SessionEventReader
{
    /// <summary>读一条会话事件。</summary>
    /// <param name="row">格式层的物理记录（尚未做任何迁移）。</param>
    /// <param name="sessionId">这份日志属于哪个会话；只用于拒绝诊断。</param>
    /// <returns>强类型事件。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="SessionEventUnsupportedException">记录完整，但这一份构建没有解释它的路径。</exception>
    /// <exception cref="SessionFormatException">记录本身不成立（缺键、类型不符、两份事实矛盾）。</exception>
    /// <exception cref="NotSupportedException">记录里出现了本仓没有子类的插件形状（`C153`）。</exception>
    public static SessionEvent Decode(SessionFormatEvent row, SessionId sessionId)
    {
        ArgumentNullException.ThrowIfNull(row);

        var seq = new SessionSeq(row.Seq);
        var subject = $"session event at seq {seq.Value}";
        var ignorable = SessionJsonRead.Materialized(row, "ignorable");

        var surface = ReadSurfaceMetadata(row, seq);

        var decoded = DecodePayload(row, seq, sessionId, subject, surface);

        // 信封最后写：载荷那一步负责"这条事件说什么"，这一步才把它钉成"日志里的一条"
        // （序号、时刻、可跳过标记）。表面元数据不在这里补——它是 `required` 的，
        // 所以必须与载荷一起构造出来，否则就要先塞一个占位再覆盖，
        // 而占位值恰恰是最容易活下来的一种错误。
        return decoded with
        {
            Seq = seq,
            Time = row.Time,
            Ignorable = ignorable,
        };
    }

    /// <summary>一事件读出来的表面元数据。</summary>
    /// <param name="Op">表面操作。</param>
    /// <param name="SourceEventSeqs">引用的源事件序号；没有时为 <see langword="null"/>。</param>
    private readonly record struct SurfaceMetadata(SurfaceOp Op, IReadOnlyList<SessionSeq>? SourceEventSeqs);

    /// <summary>读信封上的表面元数据，并对"装不下"的那几种形态当场拒。</summary>
    /// <param name="row">记录。</param>
    /// <param name="seq">这条事件的序号。</param>
    /// <returns>表面元数据；log-only 事件与"认不出但可跳过"的记录返回 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para>
    /// <b>四种形态在这里拒，因为构造之后它们就消失了：</b>
    /// ①本该有 <c>surfaceOp</c> 的消息类事件没有它（<see cref="SurfaceOp"/> 是 <c>required</c>，
    /// 硬塞一个 <see cref="SurfaceOp.Append"/> 等于把"日志没说"读成"追加在表尾"）；
    /// ②不该有的类型带了 <c>surfaceOp</c> 或 <c>sourceEventSeqs</c>（事件类型上没有那个属性）；
    /// ③<see cref="AssistantMessageEvent"/> 带了 <c>sourceEventSeqs</c>（它的祖先里根本没有这一格）；
    /// ④<c>sourceEventSeqs</c> 不是数组，或元素不是非负安全整数。
    /// </para>
    /// <para>
    /// <b>"认不出 + 可跳过"要先于 ②③ 判。</b> 上游的顺序就是那样，理由也直接：
    /// 那是更新的 harness 写下的插件记录，本构建**没有解释那份载荷的能力**，
    /// 所以连"它带没带 <c>surfaceOp</c>"都不该问——问了就等于假装看得懂它的元数据。
    /// </para>
    /// </remarks>
    private static SurfaceMetadata? ReadSurfaceMetadata(SessionFormatEvent row, SessionSeq seq)
    {
        var eligible = SessionSurfaceGuards.IsEligible(row.Type);
        var hasOp = SessionJsonRead.Present(row, "surfaceOp");
        var hasSources = SessionJsonRead.Present(row, "sourceEventSeqs");

        if (!eligible)
        {
            if (!KnownSessionEventTypes.All.Contains(row.Type) && SessionJsonRead.Materialized(row, "ignorable"))
            {
                return null;
            }

            if (hasOp)
            {
                throw new SessionFormatException(
                    $"session event \"{row.Type}\" is not surface-eligible and cannot carry surfaceOp");
            }

            if (hasSources)
            {
                throw new SessionFormatException(
                    $"session event \"{row.Type}\" is not surface-eligible and cannot carry sourceEventSeqs");
            }

            return null;
        }

        if (!hasOp)
        {
            throw new SessionFormatException(
                $"session event \"{row.Type}\" is surface-eligible and requires a surfaceOp marker");
        }

        var op = ReadSurfaceOp(row.Get("surfaceOp"), row.Type);

        IReadOnlyList<SessionSeq>? sources = null;
        if (hasSources)
        {
            if (string.Equals(row.Type, SessionEventTypes.AssistantMessage, StringComparison.Ordinal))
            {
                throw new SessionFormatException(
                    "assistant/message embeds its source stream and cannot carry sourceEventSeqs");
            }

            sources = ReadSourceEventSeqs(row.Get("sourceEventSeqs"), row.Type, seq);
        }

        return new SurfaceMetadata(op, sources);
    }

    /// <summary>读 <c>surfaceOp</c>：只认 <c>"append"</c> 与那个三元对象。</summary>
    /// <param name="value">值。</param>
    /// <param name="type">事件类型（诊断用）。</param>
    /// <returns>表面操作。</returns>
    /// <exception cref="SessionFormatException">不是两种合法形态之一。</exception>
    /// <remarks>
    /// <b>上游这里有三道闸，本仓只在这一层保留两道——因为另一道搬到了写一侧。</b>
    /// 上游 <c>isReplaceOp</c> 要求键集**恰好**是 <c>op</c>/<c>startSeq</c>/<c>endSeq</c>：
    /// 多一个 <c>note</c> 也算坏。这一条本仓照留，理由是它挡的是"未来的字段被静默忽略"。
    /// </remarks>
    private static SurfaceOp ReadSurfaceOp(SessionJsonValue? value, string type)
    {
        if (value is SessionJsonString { Value: "append" })
        {
            return SurfaceOp.Append;
        }

        if (value is not SessionJsonObject op)
        {
            throw new SessionFormatException(
                $"session event \"{type}\" carries an invalid surfaceOp");
        }

        if (op.Count != 3
            || !SessionJsonRead.Present(op, "op")
            || !SessionJsonRead.Present(op, "startSeq")
            || !SessionJsonRead.Present(op, "endSeq")
            || SessionJsonRead.Text(op.Get("op"), "surfaceOp op") is not "replace")
        {
            throw new SessionFormatException(
                $"session event \"{type}\" carries an invalid replace surfaceOp");
        }

        return SurfaceOp.Replace(
            ReadSeqElement(op.Get("startSeq"), type),
            ReadSeqElement(op.Get("endSeq"), type));
    }

    /// <summary>读 <c>sourceEventSeqs</c>：必须是数组，元素必须是非负安全整数。</summary>
    /// <param name="value">值。</param>
    /// <param name="type">事件类型（诊断用）。</param>
    /// <param name="seq">这条事件的序号（诊断用）。</param>
    /// <returns>序号列表（可能是空列表——"不能为空"是校验层的判据）。</returns>
    /// <exception cref="SessionFormatException">不是数组，或元素非法。</exception>
    /// <remarks>
    /// <b>空数组与重复元素在这里**不**拒。</b> 它们能被
    /// <see cref="CitingSurfaceSessionEvent.SourceEventSeqs"/> 原样装下，所以判据留在
    /// <see cref="SessionEventValidation.AssertSourceEventReferences"/>——否则同一条判据
    /// 会有两份实现，而两份实现迟早分叉。这一层只拒"装不下"的。
    /// </remarks>
    private static IReadOnlyList<SessionSeq> ReadSourceEventSeqs(SessionJsonValue? value, string type, SessionSeq seq)
    {
        if (value is not SessionJsonArray array)
        {
            throw new SessionFormatException(
                $"sourceEventSeqs on event at seq {seq.Value} must be an array when present");
        }

        var seqs = new List<SessionSeq>(array.Items.Count);
        foreach (var item in array.Items)
        {
            seqs.Add(ReadSeqElement(item, type));
        }

        return seqs;
    }

    private static SessionSeq ReadSeqElement(SessionJsonValue? value, string type)
    {
        try
        {
            return SessionJsonRead.Seq(value, "reference");
        }
        catch (SessionFormatException)
        {
            throw new SessionFormatException(
                $"session event \"{type}\" sourceEventSeqs must densely contain non-negative safe integers");
        }
    }

    /// <summary>按 <c>type</c> 读载荷。</summary>
    /// <param name="row">记录。</param>
    /// <param name="seq">序号（拒绝诊断用）。</param>
    /// <param name="sessionId">会话 id（拒绝诊断用）。</param>
    /// <param name="subject">诊断主语。</param>
    /// <param name="surface">信封上的表面元数据（消息类事件必有）。</param>
    /// <returns>只带载荷的事件（序号/时刻/可跳过标记稍后统一写入）。</returns>
    /// <exception cref="SessionFormatException">载荷形状不成立。</exception>
    /// <remarks>
    /// <b>认不出的类型走 <see cref="UnknownSessionEvent"/>，这不是兜底而是设计。</b>
    /// 本仓没有跨程序集的类型合并（`C110`），插件事件只能原样保存载荷。
    /// 它**能不能被接受**是另一件事，由 <c>StorageContract</c> 按 <c>ignorable</c> 判——
    /// 读取器不替它做那个决定：读得出来就该读出来，"要不要用"是上一层的事。
    /// </remarks>
    private static SessionEvent DecodePayload(
        SessionFormatEvent row,
        SessionSeq seq,
        SessionId sessionId,
        string subject,
        SurfaceMetadata? surface)
    {
        switch (row.Type)
        {
            case SessionEventTypes.TurnStart:
                return new TurnStartEvent(SessionJsonRead.Integer(
                    SessionJsonRead.Required(RequireData(row, subject), "turn", subject), subject + " turn"));

            case SessionEventTypes.TurnEnd:
            {
                var data = RequireData(row, subject);
                return new TurnEndEvent(
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "turn", subject), subject + " turn"),
                    ScalarReader.ReadTurnEndReason(SessionJsonRead.Required(data, "reason", subject), subject));
            }

            case SessionEventTypes.StepStart:
            {
                var data = RequireData(row, subject);
                return new StepStartEvent(
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "turn", subject), subject + " turn"),
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "step", subject), subject + " step"));
            }

            case SessionEventTypes.StepEnd:
            {
                var data = RequireData(row, subject);
                return new StepEndEvent(
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "turn", subject), subject + " turn"),
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "step", subject), subject + " step"));
            }

            // 唯一一个"data 就是消息本身"的事件。
            case SessionEventTypes.UserMessage:
            {
                var meta = RequireSurface(surface, row.Type);
                return new UserMessageEvent(MessageReader.ReadUser(row.Data, subject))
                {
                    SurfaceOp = meta.Op,
                    SourceEventSeqs = meta.SourceEventSeqs,
                };
            }

            case SessionEventTypes.DeveloperMessage:
            {
                var data = RequireData(row, subject);
                var meta = RequireSurface(surface, row.Type);
                return new DeveloperMessageEvent(
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "turn", subject), subject + " turn"),
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "step", subject), subject + " step"),
                    MessageReader.ReadDeveloper(SessionJsonRead.Required(data, "message", subject), subject),
                    SessionJsonRead.Optional(data, "headerSeq") is { } headerSeq
                        ? SessionJsonRead.Seq(headerSeq, subject + " headerSeq")
                        : null)
                {
                    SurfaceOp = meta.Op,
                    SourceEventSeqs = meta.SourceEventSeqs,
                };
            }

            case SessionEventTypes.SystemMessage:
            {
                var data = RequireData(row, subject);
                var meta = RequireSurface(surface, row.Type);
                return new SystemMessageEvent(
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "turn", subject), subject + " turn"),
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "step", subject), subject + " step"),
                    MessageReader.ReadSystem(SessionJsonRead.Required(data, "message", subject), subject))
                {
                    SurfaceOp = meta.Op,
                    SourceEventSeqs = meta.SourceEventSeqs,
                };
            }

            case SessionEventTypes.ToolCall:
            {
                var data = RequireData(row, subject);
                return new ToolCallEvent(
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "turn", subject), subject + " turn"),
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "step", subject), subject + " step"),
                    new Dsh.Ai.ToolCallId(SessionJsonRead.Text(
                        SessionJsonRead.Required(data, "callId", subject), subject + " callId")),
                    SessionJsonRead.Text(SessionJsonRead.Required(data, "name", subject), subject + " tool name"),

                    // 参数是模型产出的**原始 JSON 字符串**，未解析——解析会让"参数写到一半被截断"
                    // 这件事在日志里消失，而那正是 max-tokens 场景要保留的证据。
                    SessionJsonRead.Text(SessionJsonRead.Required(data, "arguments", subject), subject + " arguments"));
            }

            case SessionEventTypes.ToolResult:
            {
                var data = RequireData(row, subject);
                var meta = RequireSurface(surface, row.Type);
                return new ToolResultEvent(
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "turn", subject), subject + " turn"),
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "step", subject), subject + " step"),
                    MessageReader.ReadToolResult(SessionJsonRead.Required(data, "message", subject), subject),
                    SessionJsonRead.Optional(data, "error") is { } error
                        ? ScalarReader.ReadToolResultError(error, subject)
                        : null,
                    SessionJsonRead.Optional(data, "meta") is { } payload
                        ? SessionJsonRead.ToClr(payload)
                        : null)
                {
                    SurfaceOp = meta.Op,
                    SourceEventSeqs = meta.SourceEventSeqs,
                };
            }

            case SessionEventTypes.AssistantMessage:
            {
                var data = RequireData(row, subject);
                var meta = RequireSurface(surface, row.Type);
                return new AssistantMessageEvent(
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "turn", subject), subject + " turn"),
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "step", subject), subject + " step"),
                    MessageReader.ReadAssistant(SessionJsonRead.Required(data, "message", subject), subject),
                    StreamReader.ReadRecords(SessionJsonRead.Required(data, "stream", subject), subject),
                    SessionJsonRead.Optional(data, "usage") is { } usage
                        ? StreamReader.ReadUsage(usage, subject)
                        : null,
                    SessionJsonRead.Materialized(data, "interrupted"))
                {
                    SurfaceOp = meta.Op,
                };
            }

            case SessionEventTypes.AssistantAttempt:
            {
                var data = RequireData(row, subject);
                return new AssistantAttemptEvent(
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "turn", subject), subject + " turn"),
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "step", subject), subject + " step"),
                    StreamReader.ReadRecords(SessionJsonRead.Required(data, "stream", subject), subject));
            }

            case SessionEventTypes.RequestHeader:
            {
                var data = RequireData(row, subject);
                return new RequestHeaderEvent(
                    RequestReader.ReadHeader(SessionJsonRead.Required(data, "header", subject), subject),
                    RequestReader.ReadHeaderReason(
                        SessionJsonRead.Required(data, "reason", subject),
                        seq.Value,
                        sessionId,
                        subject),
                    SessionJsonRead.Materialized(data, "startsSeries"));
            }

            // 又一个"data 就是载荷本身"的事件。它没有 turn/step 外壳：路由元数据描述的是
            // "这个 provider/model 当时被认为能做什么"，与第几步无关。
            case SessionEventTypes.RequestContext:
                return new RequestContextEvent(RequestReader.ReadRequestContext(row.Data, subject));

            case SessionEventTypes.SessionEndSeed:
                return new SessionEndSeedEvent(
                    SessionJsonRead.Materialized(RequireData(row, subject), "inherited"));

            case SessionEventTypes.SandboxMode:
            {
                var data = RequireData(row, subject);
                var declaredMode = SessionJsonRead.Text(
                    SessionJsonRead.Required(data, "mode", subject), subject + " sandbox mode");
                if (!SandboxModes.TryParse(declaredMode, out var mode))
                {
                    throw new SessionFormatException(
                        $"{subject} sandbox mode \"{declaredMode}\" is not a known mode");
                }

                var declaredSource = SessionJsonRead.Optional(data, "source") is { } sourceValue
                    ? SessionJsonRead.Text(sourceValue, subject + " sandbox mode source")
                    : null;
                if (declaredSource is not null && declaredSource != SandboxModes.DelegationSource)
                {
                    throw new SessionFormatException(
                        $"{subject} sandbox mode source \"{declaredSource}\" is not a known source");
                }

                return new SandboxModeEvent(mode, declaredSource is not null);
            }

            case SessionEventTypes.ApprovalAsked:
            {
                var data = RequireData(row, subject);
                var id = SessionJsonRead.Text(
                    SessionJsonRead.Required(data, "id", subject), subject + " approval id");
                var toolName = SessionJsonRead.Text(
                    SessionJsonRead.Required(data, "toolName", subject), subject + " approval tool name");
                var callId = SessionJsonRead.Optional(data, "callId") is { } callValue
                    ? new ToolCallId(SessionJsonRead.Text(callValue, subject + " approval call id"))
                    : (ToolCallId?)null;
                var reason = SessionJsonRead.Optional(data, "reason") is { } reasonValue
                    ? SessionJsonRead.Text(reasonValue, subject + " approval reason")
                    : null;

                return new ApprovalAskedEvent(new ApprovalRequestId(id), toolName, callId, reason);
            }

            case SessionEventTypes.ApprovalDecided:
            {
                var data = RequireData(row, subject);
                var id = SessionJsonRead.Text(
                    SessionJsonRead.Required(data, "id", subject), subject + " approval id");
                var declaredOutcome = SessionJsonRead.Text(
                    SessionJsonRead.Required(data, "outcome", subject), subject + " approval outcome");
                if (!ApprovalOutcomes.TryParse(declaredOutcome, out var outcome))
                {
                    throw new SessionFormatException(
                        $"{subject} approval outcome \"{declaredOutcome}\" is not a known outcome");
                }

                return new ApprovalDecidedEvent(new ApprovalRequestId(id), outcome);
            }

            case SessionEventTypes.ApprovalPolicy:
            {
                var data = RequireData(row, subject);
                var declaredPolicy = SessionJsonRead.Text(
                    SessionJsonRead.Required(data, "policy", subject), subject + " approval policy");
                if (!ApprovalPolicies.TryParse(declaredPolicy, out var policy))
                {
                    throw new SessionFormatException(
                        $"{subject} approval policy \"{declaredPolicy}\" is not a known policy");
                }

                var declaredSource = SessionJsonRead.Optional(data, "source") is { } sourceValue
                    ? SessionJsonRead.Text(sourceValue, subject + " approval policy source")
                    : null;
                if (declaredSource is not null && declaredSource != ApprovalPolicies.DelegationSource)
                {
                    throw new SessionFormatException(
                        $"{subject} approval policy source \"{declaredSource}\" is not a known source");
                }

                return new ApprovalPolicyEvent(policy, declaredSource is not null);
            }

            // 本仓唯一一个"事件在 L4、但语义属于 L5"的类型（`C236`）。
            case SessionEventTypes.AgentInboxSpliced:
            {
                var data = RequireData(row, subject);
                var declaredTarget = SessionJsonRead.Text(
                    SessionJsonRead.Required(data, "target", subject), subject + " target");
                if (!InboxTarget.TryParse(declaredTarget, out var inboxTarget))
                {
                    throw new SessionFormatException(
                        $"{subject} target \"{declaredTarget}\" is not a known inbox target");
                }

                var inserted = new List<UserMessage>();
                foreach (var item in SessionJsonRead.Array(
                    SessionJsonRead.Required(data, "inserted", subject), subject + " inserted"))
                {
                    inserted.Add(MessageReader.ReadUser(item, subject));
                }

                return new AgentInboxSplicedEvent(
                    inboxTarget,
                    SessionJsonRead.Integer(SessionJsonRead.Required(data, "start", subject), subject + " start"),
                    inserted)
                {
                    RemovedCount = SessionJsonRead.OptionalInteger(data, "removedCount", subject),
                    Canceled = ReadInboxOutcome(data, subject),
                };
            }

            case SessionEventTypes.WorkingDirectoryChange:
            {
                var data = RequireData(row, subject);
                return new WorkingDirectoryChangeEvent(
                    SessionJsonRead.Text(
                        SessionJsonRead.Required(data, "cwd", subject), subject + " working-directory cwd"));
            }

            default:
                return new UnknownSessionEvent(row.Type, SessionJsonRead.ToClr(row.Data));
        }
    }

    /// <summary>读 <c>agent/inbox/spliced</c> 的 <c>outcome</c>。</summary>
    /// <param name="data">载荷对象。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>这次改动是不是一次取消。</returns>
    /// <exception cref="SessionFormatException">取值不是那个唯一的字面量。</exception>
    /// <remarks>
    /// <b>认不出的取值直接拒，不降级成"不是取消"。</b> 上游的类型是字面量 <c>'canceled'</c>，
    /// 换一个词只可能意味着"更新的一版往这里写了别的语义"；把那种日志读成"普通改动"，
    /// 症状是取消通知静默消失——而通知消失这件事本身没有任何痕迹。
    /// </remarks>
    private static bool ReadInboxOutcome(SessionJsonObject data, string subject)
    {
        if (!SessionJsonRead.Present(data, "outcome"))
        {
            return false;
        }

        var declared = SessionJsonRead.Text(
            SessionJsonRead.Required(data, "outcome", subject), subject + " outcome");
        if (!string.Equals(declared, InboxSpliceOutcomes.Canceled, StringComparison.Ordinal))
        {
            throw new SessionFormatException(
                $"{subject} outcome \"{declared}\" is not a known inbox splice outcome");
        }

        return true;
    }

    /// <summary>要求 <c>data</c> 是一个对象。</summary>
    /// <param name="row">记录。</param>
    /// <param name="subject">诊断主语。</param>
    /// <returns>载荷对象。</returns>
    /// <exception cref="SessionFormatException"><c>data</c> 不是对象。</exception>
    /// <remarks>
    /// <b><c>data</c> 本身一定存在</b>（<see cref="SessionFormatEvent"/> 的构造器就要求它），
    /// 所以这里判的是"是不是对象"，不是"在不在"。上游对 <c>request/header</c> 与
    /// <c>tool/result</c> 有同一句话；其余类型没有对应文案，本仓用同一条口径覆盖，
    /// 因为它们需要的东西一模一样：一个能按名取键的容器。
    /// </remarks>
    private static SessionJsonObject RequireData(SessionFormatEvent row, string subject) =>
        SessionJsonRead.Object(row.Data, subject + " data");

    /// <summary>取消息类事件的表面元数据。</summary>
    /// <param name="surface">读信封时得到的元数据。</param>
    /// <param name="type">事件类型。</param>
    /// <returns>元数据。</returns>
    /// <exception cref="SessionFormatException">元数据缺失（不该发生）。</exception>
    /// <remarks>
    /// <b>它在构造上不可达，但仍然留着。</b> 五个消息类事件恰好是
    /// <see cref="SessionSurfaceGuards.IsEligible"/> 为真的五种，而
    /// <see cref="ReadSurfaceMetadata"/> 对它们要么给出元数据、要么已经抛过。
    /// 留一条确定的拒绝而不是 <c>!</c>：本轮之后若有人给某个消息类事件换成非表面事件，
    /// 这里会立刻报"少了标记"，而不是把一个 <c>default</c> 的
    /// <see cref="SurfaceOp"/>（也就是 <c>append</c>）静默写进去。
    /// </remarks>
    private static SurfaceMetadata RequireSurface(SurfaceMetadata? surface, string type) =>
        surface ?? throw new SessionFormatException(
            $"session event \"{type}\" is surface-eligible and requires a surfaceOp marker");
}
