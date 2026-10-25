namespace Dsh.Session.Format.V1ToV2;

using Dsh.Cosmokit;
using Dsh.Session.Format.V0ToV1;

/// <summary>把已发布 v1 的顶层 Assistant chunk 收进 v2 的 <c>assistant/attempt</c>（上游 <c>session-format-v1-to-v2</c>）。</summary>
/// <remarks>
/// <para>
/// <b>这条边不是"再改一次版本号"。</b> v0→v1 是恒等的：磁盘行形状不变。v1→v2 换掉了
/// "一次模型尝试在日志里长什么样"：v1 把它写成 N 条并列的 <c>assistant/chunk</c>，
/// v2 把它写成一条 <c>assistant/attempt</c>（失败、没有产出消息时）或一条带
/// <c>stream</c> 的 <c>assistant/message</c>（成功时）。于是<b>日志的事件条数会变</b>，
/// 序号要重排，所有指向旧序号的东西都要跟着改。
/// </para>
/// <para>
/// <b>三件必须一起做的事，顺序不能换。</b>
/// ① 头从 <c>seedLength?</c> 变成必填 <c>isSeeded</c>，继承切点不再能提前声明
/// （<see cref="ISessionFormatMigrationStage.HeaderInheritedEventCount"/> 恒为
/// <see cref="Optional{T}.Unset"/>），只能在正文里插一条 <c>inherited:true</c> 的
/// <c>session/end-seed</c> 标出来；
/// ② 事件合并/改写之后<b>序号连续</b>是新产物的硬约束，所以每交付一条都要先查切点再记账；
/// ③ 指向旧序号的东西（<c>sourceEventSeqs</c>、<c>surfaceOp</c> 的替换区间、
/// <c>command/done.sourceEventSeq</c>、压缩的 <c>shadowedRange</c>/<c>shadowedSeqs</c>、
/// 标题的 <c>messageSeqs</c>）都要走同一张"旧序号 → 新序号"表。
/// </para>
/// <para>
/// <b>一条消息引用的是被吃掉的 chunk 时，那是错，不是能猜的事。</b>
/// <c>mapOne</c> 找不到映射就拒收（"targets consumed assistant/chunk {seq}"）：
/// 这个引用可能指向 <c>assistant/message</c> 自己声明过的那段尝试，也可能是别的东西；
/// 猜一个序号会让日志读得出来但内容指错地方。
/// </para>
/// </remarks>
public sealed class SessionFormatV1ToV2Migration : ISessionFormatMigration
{
    /// <summary>这条边的名字。</summary>
    public const string MigrationName = "@deepseek-ai/dsh-session-format-v1-to-v2";

    /// <inheritdoc />
    public string Name => MigrationName;

    /// <inheritdoc />
    public long FromVersion => 1;

    /// <inheritdoc />
    public long ToVersion => 2;

    /// <summary>唯一的一条边。</summary>
    public static SessionFormatV1ToV2Migration Instance { get; } = new();

    /// <inheritdoc />
    public SessionFormatHeader MigrateHeader(SessionFormatHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        ReleasedV0Validation.AssertReleasedV1Header(header);
        return header.WithVersion(2);
    }

    /// <inheritdoc />
    public ISessionFormatMigrationStage CreateStage(SessionFormatMigrationStageInput input) =>
        input.SourceKind == SessionFormatSourceKind.Decoded
            ? new DecodedV1ToV2Stage(input)
            : new TransformedV1ToV2Stage(input);

    /// <inheritdoc />
    public void ValidateTargetHeader(SessionFormatHeader header) =>
        ReleasedV2Validation.AssertReleasedV2Header(header);
}

/// <summary>v1→v2 的正文阶段（上游 <c>TransformedReleasedV1ToV2Stage</c>）。</summary>
/// <remarks>
/// <b>它的状态比 v0→v1 的多一类：一个"当前正在拼的尝试"。</b> chunk 是一条条来的，
/// 而目标里它们是一条；于是必须攒到"这次尝试结束"才交付。攒的边界由三件事决定：
/// 见到关闭事件（<c>step/end</c>/<c>turn/end</c>/<c>llm/retry</c>/<c>llm/retry-started</c>）、
/// 见到下一次尝试的第一条、或者读到文件末尾。
/// </remarks>
internal class TransformedV1ToV2Stage : ISessionFormatMigrationStage
{
    private readonly V1ToV2State _state;

    internal TransformedV1ToV2Stage(SessionFormatMigrationStageInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ReleasedV0Validation.AssertReleasedV1Header(input.SourceHeader);
        if (!input.SourceInheritedEventCount.HasValue)
        {
            throw new SessionFormatException(
                "format v1 inherited event count must be a non-negative safe integer");
        }

        _state = new V1ToV2State(
            input.SourceHeader,
            input.SourceInheritedEventCount.Value,
            targetCut: input.SourceHeader.IsSeeded ? null : 0);
    }

    /// <inheritdoc />
    /// <remarks>
    /// <b>永远是 <see cref="Optional{T}.Unset"/>。</b> 这条边要读到正文才知道切点：
    /// 标记是它自己插进去的，位置取决于前面合并掉了多少条 chunk。
    /// 上游这个类也没有这个字段——只有 v0→v1 那条恒等边才敢提前声明。
    /// </remarks>
    public Optional<long> HeaderInheritedEventCount => Optional<long>.Unset;

    /// <inheritdoc />
    /// <remarks><c>virtual</c>：物理直读的那条路径要在同一个入口前加一道载荷校验，
    /// 而调用方拿的是接口——用 <c>new</c> 隐藏会让那道校验静默失效。</remarks>
    public virtual void TransformEvent(SessionFormatEvent @event, ISessionFormatMigrationContext context)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(context);
        V1ToV2Transforms.TransformReleasedEvent(_state, @event, context);
    }

    /// <inheritdoc />
    public void TransformRun(ISessionFormatEventRun run, ISessionFormatMigrationContext context)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(context);
        V1ToV2Transforms.TransformReleasedRun(_state, run, context);
    }

    /// <inheritdoc />
    public long Finish(ISessionFormatMigrationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return V1ToV2Transforms.FinishMigration(_state, context);
    }
}

/// <summary>物理直读的 v1 源：先按 v1 那一代的规则校验载荷，再交给同一条正文阶段。</summary>
/// <remarks>
/// <b>只比别人多一道载荷校验，而且只对"已知的历史事件"多。</b> 从物理行来的事件还没被
/// 任何一版归一化过，所以它可能是 v1 那天写坏的；而从 v0→v1 来的是上一条边刚校验过的。
/// <c>assistant/chunk</c> 被排除在外——它的载荷是一个 chunk，由打包器逐字段检查。
/// </remarks>
internal sealed class DecodedV1ToV2Stage : TransformedV1ToV2Stage
{
    internal DecodedV1ToV2Stage(SessionFormatMigrationStageInput input)
        : base(input)
    {
    }

    /// <inheritdoc />
    public override void TransformEvent(SessionFormatEvent @event, ISessionFormatMigrationContext context)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(context);
        if (@event.Type != "assistant/chunk" && ReleasedV0EventDispositions.All.ContainsKey(@event.Type))
        {
            ReleasedV0Validation.AssertReleasedEventPayload(@event, 1);
        }

        base.TransformEvent(@event, context);
    }
}

/// <summary>一次迁移过程里的全部状态（上游 <c>ReleasedV1ToV2State</c>）。</summary>
internal sealed class V1ToV2State(
    SessionFormatHeader sourceHeader,
    long sourceCut,
    long? targetCut)
{
    internal SessionFormatHeader SourceHeader { get; } = sourceHeader;

    internal long SourceCut { get; } = sourceCut;

    /// <summary>旧序号 → 新序号。所有跨事件引用都要走它。</summary>
    internal Dictionary<long, long> Mapping { get; } = [];

    internal LegacyTurnState LegacyTurns { get; } = new();

    internal StreamingAttempt? Pending { get; set; }

    internal long TargetSeq { get; set; }

    internal long? TargetCut { get; set; } = targetCut;

    internal long LastTime { get; set; } = sourceHeader.CreatedAt;
}

/// <summary>正在拼的一次尝试（上游 <c>StreamingAttempt</c>）。</summary>
/// <param name="group">这次尝试的分组。</param>
internal sealed class StreamingAttempt(AttemptGroup group)
{
    internal AttemptGroup Group { get; } = group;

    /// <summary>落在最后一条 chunk 之后、但属于这次尝试之外的源事件。</summary>
    /// <remarks>
    /// 它们比 chunk 晚、比 <c>assistant/message</c> 早，而目标里 chunk 已经不存在了，
    /// 所以它们要么排在生成的 <c>assistant/attempt</c> 之后，要么排在消息之前。
    /// 顺序不同会变成"表面的次序不同"，所以这段缓冲区不能省。
    /// </remarks>
    internal List<SessionFormatEvent> AfterLastChunk { get; } = [];
}

/// <summary>一次尝试的分组：坐标、chunk 区间、紧凑流（上游 <c>AttemptGroup</c>）。</summary>
internal sealed class AttemptGroup(long turn, long step)
{
    internal long Turn { get; } = turn;

    internal long Step { get; } = step;

    /// <summary>这段 chunk 在源日志里的连续区间。</summary>
    internal List<ChunkSpan> Spans { get; } = [];

    internal SessionStreamPacker Packer { get; } = new();

    internal long ChunkCount { get; private set; }

    internal long? LastChunkSeq { get; private set; }

    internal long? LastChunkTime { get; private set; }

    internal bool Terminal { get; set; }

    internal void RecordSpan(long firstSeq, long eventCount, long lastTime)
    {
        if (Spans.Count > 0)
        {
            var previous = Spans[^1];
            if (previous.FirstSeq + previous.EventCount == firstSeq)
            {
                previous.EventCount += eventCount;
            }
            else
            {
                Spans.Add(new ChunkSpan(firstSeq, eventCount));
            }
        }
        else
        {
            Spans.Add(new ChunkSpan(firstSeq, eventCount));
        }

        ChunkCount += eventCount;
        LastChunkSeq = firstSeq + eventCount - 1;
        LastChunkTime = lastTime;
    }

    internal bool MatchesChunkSources(IReadOnlyList<long> sources)
    {
        if (sources.Count != ChunkCount)
        {
            return false;
        }

        var index = 0;
        foreach (var span in Spans)
        {
            for (long offset = 0; offset < span.EventCount; offset++)
            {
                if (sources[index] != span.FirstSeq + offset)
                {
                    return false;
                }

                index++;
            }
        }

        return true;
    }
}

/// <summary>一段连续 chunk 区间。</summary>
/// <param name="FirstSeq">第一条的序号。</param>
/// <param name="EventCount">条数。</param>
internal sealed class ChunkSpan(long firstSeq, long eventCount)
{
    internal long FirstSeq { get; } = firstSeq;

    internal long EventCount { get; set; } = eventCount;
}

/// <summary>旧格式的轮次/步骤开合状态（上游 <c>LegacyTurnState</c>）。</summary>
internal sealed class LegacyTurnState
{
    internal long? OpenTurn { get; set; }

    internal long? OpenStep { get; set; }

    internal SessionFormatEvent? Previous { get; set; }
}

/// <summary>v1→v2 的正文转换（上游 <c>transformReleasedEvent</c> 及同文件的一组自由函数）。</summary>
internal static class V1ToV2Transforms
{
    private static readonly string[] ChunkEventRequired = ["type", "seq", "time", "data"];
    private static readonly string[] ChunkEventOptional = ["ignorable", "sourceEventSeqs", "surfaceOp"];

    private static readonly HashSet<string> ChunkEventKeys =
        new([.. ChunkEventRequired, .. ChunkEventOptional], StringComparer.Ordinal);

    /// <summary>一条源事件变成目标项。</summary>
    /// <param name="state">跨行状态。</param>
    /// <param name="event">源事件。</param>
    /// <param name="context">输出通道。</param>
    internal static void TransformReleasedEvent(
        V1ToV2State state,
        SessionFormatEvent @event,
        ISessionFormatMigrationContext context)
    {
        if (@event.Type == "assistant/chunk")
        {
            AssertChunkEnvelope(@event);
        }

        if (!ReleasedV0EventDispositions.All.ContainsKey(@event.Type))
        {
            throw Refusal(
                $"format v1 contains unknown event type {ReleasedV0Js.JsonString(new SessionJsonString(@event.Type))} at seq {@event.Seq}");
        }

        var interrupted = LegacyInterruptedTurn(state.LegacyTurns, @event);
        if (@event.Type == "turn/start" && state.LegacyTurns.OpenTurn is not null && interrupted is null)
        {
            throw Refusal(
                $"turn/start {ReleasedV0Js.JsonString(DataOf(@event).Get("turn"))} does not close the prior turn");
        }

        AssertSourceDeliveryMarker(state, @event);
        ObserveLegacyTurn(state.LegacyTurns, @event);
        state.LastTime = @event.Time;

        if (interrupted is not null)
        {
            FinishAttempt(state, context);
            EmitGenerated(state, @event.Seq, interrupted, context);
        }

        var legacyGoal = SplitLegacyGoalChange(@event);
        if (legacyGoal is not null)
        {
            EmitGenerated(state, @event.Seq, legacyGoal.Value.Change, context);
            EmitSource(state, legacyGoal.Value.Message, context);
            return;
        }

        switch (@event.Type)
        {
            case "assistant/chunk":
                TransformChunk(state, @event, context);
                return;
            case "assistant/message":
                TransformMessage(state, @event, context);
                return;
        }

        if (ClosesAttempt(@event))
        {
            FinishAttempt(state, context);
            EmitSource(state, @event, context);
            return;
        }

        if (state.Pending is not null)
        {
            state.Pending.AfterLastChunk.Add(@event);
            return;
        }

        EmitSource(state, @event, context);
    }

    /// <summary>一段源紧凑串变成目标项。</summary>
    /// <param name="state">跨行状态。</param>
    /// <param name="run">源串。</param>
    /// <param name="context">输出通道。</param>
    internal static void TransformReleasedRun(
        V1ToV2State state,
        ISessionFormatEventRun run,
        ISessionFormatMigrationContext context)
    {
        if (run is not ReleasedAssistantChunkRun released)
        {
            foreach (var @event in run.Expand())
            {
                TransformReleasedEvent(state, @event, context);
            }

            return;
        }

        // 串是从磁盘上直接读来的整段 chunk：它打断了"上一行是收件箱插入"这条判断。
        state.LegacyTurns.Previous = null;
        state.LastTime = released.LastTime;
        if (state.Pending is not null
            && (state.Pending.Group.Terminal
                || state.Pending.Group.Turn != released.Turn
                || state.Pending.Group.Step != released.Step))
        {
            FinishAttempt(state, context);
        }
        else if (state.Pending is not null)
        {
            FlushBuffered(state, state.Pending, context);
        }

        state.Pending ??= new StreamingAttempt(new AttemptGroup(released.Turn, released.Step));
        AssertAttemptRange(state, released.FirstSeq, released.LastSeq);

        // 上游在把串接进流之前会先 flush 一次累加器；本仓的打包器就是那条流本身，
        // 于是没有"待 flush 的记录"这回事——顺序与合并结果完全一致（`C131`）。
        state.Pending.Group.Packer.AppendRun(released.Stream, released.LastTime);
        state.Pending.Group.RecordSpan(released.FirstSeq, released.EventCount, released.LastTime);
    }

    /// <summary>收尾：把最后一段尝试交出去，并确定目标继承切点。</summary>
    /// <param name="state">跨行状态。</param>
    /// <param name="context">输出通道。</param>
    /// <returns>目标继承切点。</returns>
    internal static long FinishMigration(V1ToV2State state, ISessionFormatMigrationContext context)
    {
        FinishAttempt(state, context);
        if (state.SourceHeader.IsSeeded && state.TargetCut is null)
        {
            state.TargetCut = state.TargetSeq;
            context.EmitEvent(EndSeed(state.TargetSeq, state.LastTime));
            state.TargetSeq++;
        }

        return state.TargetCut!.Value;
    }

    private static void AssertChunkEnvelope(SessionFormatEvent @event)
    {
        foreach (var (key, _) in @event.Entries)
        {
            if (!ChunkEventKeys.Contains(key))
            {
                throw Refusal($"assistant/chunk {@event.Seq} has unexpected member {key}");
            }
        }

        foreach (var key in ChunkEventRequired)
        {
            if (!@event.ContainsKey(key))
            {
                throw Refusal($"assistant/chunk {@event.Seq} lacks required member {key}");
            }
        }

        if (@event.Get("ignorable") is not null && @event.Get("ignorable") is not SessionJsonBoolean { Value: true })
        {
            throw Refusal($"assistant/chunk {@event.Seq} ignorable must be true when present");
        }
    }

    private static void AssertSourceDeliveryMarker(V1ToV2State state, SessionFormatEvent @event)
    {
        if (@event.Type != "session-log-deepseek/delivery-accepted")
        {
            return;
        }

        var data = DataOf(@event);
        var inherited = state.SourceHeader.ParentSession.HasValue && @event.Seq < state.SourceCut;
        if (data.Get("sessionFormatVersion") is SessionJsonNumber { Value: 1 }
            && !inherited
            && !Equals(data.Get("sessionId"), new SessionJsonString(state.SourceHeader.Id)))
        {
            throw Refusal("current-generation delivery marker names the wrong Session");
        }
    }

    private static void TransformChunk(
        V1ToV2State state,
        SessionFormatEvent @event,
        ISessionFormatMigrationContext context)
    {
        var data = DataOf(@event);
        var turn = SessionFormatJson.Count(data.Get("turn"), $"assistant/chunk {@event.Seq} turn");
        var step = SessionFormatJson.Count(data.Get("step"), $"assistant/chunk {@event.Seq} step");
        var chunk = ReleasedV0Keys.Record(data.Get("chunk"), $"assistant/chunk {@event.Seq} chunk");
        if (state.Pending is not null
            && (state.Pending.Group.Terminal
                || state.Pending.Group.Turn != turn
                || state.Pending.Group.Step != step))
        {
            FinishAttempt(state, context);
        }
        else if (state.Pending is not null)
        {
            FlushBuffered(state, state.Pending, context);
        }

        state.Pending ??= new StreamingAttempt(new AttemptGroup(turn, step));
        AssertAttemptCut(state, state.Pending.Group, @event.Seq);
        state.Pending.Group.Packer.Push(chunk, @event.Time);
        state.Pending.Group.RecordSpan(@event.Seq, 1, @event.Time);
        if (chunk.Get("type") is SessionJsonString { Value: "finish" })
        {
            state.Pending.Group.Terminal = true;
        }
    }

    private static void TransformMessage(
        V1ToV2State state,
        SessionFormatEvent @event,
        ISessionFormatMigrationContext context)
    {
        var data = DataOf(@event);
        var turn = SessionFormatJson.Count(data.Get("turn"), $"assistant/message {@event.Seq} turn");
        var step = SessionFormatJson.Count(data.Get("step"), $"assistant/message {@event.Seq} step");
        var sources = @event.Get("sourceEventSeqs");
        var pending = state.Pending;
        if (pending is not null && (pending.Group.Turn != turn || pending.Group.Step != step))
        {
            FinishAttempt(state, context);
            EmitSource(state, MessageEvent(@event, new AttemptGroup(turn, step)), context);
            return;
        }

        if (sources is not SessionJsonArray references)
        {
            if (pending is not null)
            {
                throw Refusal($"assistant/message {@event.Seq} does not cite its complete v1 chunk attempt");
            }

            EmitSource(state, MessageEvent(@event, new AttemptGroup(turn, step)), context);
            return;
        }

        var seqs = references.Items
            .Select(item => SessionFormatJson.Count(item, $"assistant/message {@event.Seq} sourceEventSeqs member"))
            .ToArray();
        if (seqs.Length == 0)
        {
            FinishAttempt(state, context);
            EmitSource(state, MessageEvent(@event, new AttemptGroup(turn, step)), context);
            return;
        }

        if (pending is null || !pending.Group.MatchesChunkSources(seqs))
        {
            throw Refusal($"assistant/message {@event.Seq} chunk references are not one complete ordered attempt");
        }

        AssertAttemptCut(state, pending.Group, @event.Seq);
        pending.Group.Terminal = true;
        FlushBuffered(state, pending, context);
        EmitSource(state, MessageEvent(@event, pending.Group), context);
        state.Pending = null;
    }

    private static void FinishAttempt(V1ToV2State state, ISessionFormatMigrationContext context)
    {
        var pending = state.Pending;
        if (pending is null)
        {
            return;
        }

        EmitGenerated(state, pending.Group.LastChunkSeq!.Value, AttemptEvent(pending.Group), context);
        FlushBuffered(state, pending, context);
        state.Pending = null;
    }

    private static void FlushBuffered(
        V1ToV2State state,
        StreamingAttempt pending,
        ISessionFormatMigrationContext context)
    {
        foreach (var @event in pending.AfterLastChunk)
        {
            EmitSource(state, @event, context);
        }

        pending.AfterLastChunk.Clear();
    }

    private static void EmitSource(
        V1ToV2State state,
        SessionFormatEvent @event,
        ISessionFormatMigrationContext context)
    {
        var source = @event;
        if (state.SourceHeader.IsSeeded
            && @event.Seq == state.SourceCut
            && @event.Type == "session/end-seed")
        {
            // 源里的这条标记只说明"种子到此为止"，它不带标记位；目标要的是带标记的那条。
            source = @event.WithData(MarkerData());
        }

        EnsureTargetCut(state, @event.Seq, @event.Time, source.Type, context);
        state.Mapping[@event.Seq] = state.TargetSeq;
        context.EmitEvent(RemapReferences(source, state.TargetSeq, state.Mapping));
        state.TargetSeq++;
    }

    private static void EmitGenerated(
        V1ToV2State state,
        long origin,
        SessionFormatEvent @event,
        ISessionFormatMigrationContext context)
    {
        EnsureTargetCut(state, origin, @event.Time, @event.Type, context);
        context.EmitEvent(RemapReferences(@event, state.TargetSeq, state.Mapping));
        state.TargetSeq++;
    }

    /// <summary>在源切点处插一条带标记的 <c>session/end-seed</c>，并把目标切点钉在这一条上。</summary>
    private static void EnsureTargetCut(
        V1ToV2State state,
        long origin,
        long time,
        string type,
        ISessionFormatMigrationContext context)
    {
        if (!state.SourceHeader.IsSeeded || state.TargetCut is not null || origin < state.SourceCut)
        {
            return;
        }

        state.TargetCut = state.TargetSeq;

        // 源里恰好有一条落在切点上的 end-seed：它自己就是那条标记，不要再插一条。
        if (origin == state.SourceCut && type == "session/end-seed")
        {
            return;
        }

        context.EmitEvent(EndSeed(state.TargetSeq, time));
        state.TargetSeq++;
    }

    private static void AssertAttemptCut(V1ToV2State state, AttemptGroup group, long member)
    {
        var first = group.Spans.Count > 0 ? group.Spans[0].FirstSeq : member;
        if ((first < state.SourceCut) != (member < state.SourceCut))
        {
            throw Refusal($"inherited Session cut {state.SourceCut} splits one Assistant attempt");
        }
    }

    private static void AssertAttemptRange(V1ToV2State state, long first, long last)
    {
        if ((first < state.SourceCut) != (last < state.SourceCut))
        {
            throw Refusal($"inherited Session cut {state.SourceCut} splits one Assistant attempt");
        }
    }

    private static SessionFormatEvent? LegacyInterruptedTurn(LegacyTurnState state, SessionFormatEvent @event)
    {
        if (@event.Type != "turn/start"
            || state.OpenTurn is null
            || state.OpenStep is not null
            || SessionFormatJson.Count(DataOf(@event).Get("turn"), $"turn/start {@event.Seq} turn") != state.OpenTurn + 1
            || state.Previous?.Type != "agent/inbox/spliced")
        {
            return null;
        }

        var splice = DataOf(state.Previous);
        if (splice.Get("target") is not SessionJsonString { Value: "next-turn" }
            || splice.Get("inserted") is not SessionJsonArray { Items.Count: > 0 })
        {
            return null;
        }

        return new SessionFormatEvent(
        [
            new("type", new SessionJsonString("turn/end")),
            new("seq", SessionJsonNumber.Of(@event.Seq)),
            new("time", SessionJsonNumber.Of(@event.Time)),
            new("data", new SessionJsonObject(
            [
                new("turn", SessionJsonNumber.Of(state.OpenTurn.Value)),
                new("reason", new SessionJsonObject([new("kind", new SessionJsonString("interrupted"))])),
            ])),
        ]);
    }

    private static void ObserveLegacyTurn(LegacyTurnState state, SessionFormatEvent @event)
    {
        var data = DataOf(@event);
        switch (@event.Type)
        {
            case "turn/start":
                state.OpenTurn = SessionFormatJson.Count(data.Get("turn"), $"turn/start {@event.Seq} turn");
                state.OpenStep = null;
                break;
            case "turn/end":
                state.OpenTurn = null;
                state.OpenStep = null;
                break;
            case "step/start":
                state.OpenStep = SessionFormatJson.Count(data.Get("step"), $"step/start {@event.Seq} step");
                break;
            case "step/end":
                state.OpenStep = null;
                break;
        }

        state.Previous = @event;
    }

    /// <summary>把"目标变更"从一条用户消息里拆出来（上游 <c>splitLegacyGoalChange</c>）。</summary>
    /// <remarks>
    /// v1 把目标变更塞在 <c>user/message.source.change</c> 里，同时那条消息本身还要给模型看；
    /// v2 起变更有了自己的事件类型。于是同一条源事件变成两条目标事件，而消息保留下来
    /// （来源改成 <c>plugin/goal</c>，因为"是谁说的话"变了）。
    /// </remarks>
    private static (SessionFormatEvent Change, SessionFormatEvent Message)? SplitLegacyGoalChange(
        SessionFormatEvent @event)
    {
        if (@event.Type != "user/message")
        {
            return null;
        }

        var data = DataOf(@event);
        var source = ReleasedV0Keys.Record(data.Get("source"), $"user/message {@event.Seq} source");
        if (source.Get("kind") is not SessionJsonString { Value: "goal" } || source.Get("change") is null)
        {
            return null;
        }

        var change = new SessionFormatEvent(
        [
            new("type", new SessionJsonString("goal/change")),
            new("seq", SessionJsonNumber.Of(@event.Seq)),
            new("time", SessionJsonNumber.Of(@event.Time)),
            new("data", source.Get("change")!),
        ]);
        var message = @event.WithData(data.With(
            "source",
            new SessionJsonObject(
            [
                new("kind", new SessionJsonString("plugin")),
                new("plugin", new SessionJsonString("goal")),
            ])));
        return (change, message);
    }

    private static bool ClosesAttempt(SessionFormatEvent @event) =>
        @event.Type is "turn/end" or "step/end" or "llm/retry" or "llm/retry-started";

    /// <summary>带 <c>stream</c> 的 <c>assistant/message</c>：源里的 chunk 引用被丢掉。</summary>
    private static SessionFormatEvent MessageEvent(SessionFormatEvent source, AttemptGroup group)
    {
        var data = ReleasedV0Keys.Record(source.Data, $"assistant/message {source.Seq} data")
            .With("stream", group.Packer.Render());
        var entries = new List<KeyValuePair<string, SessionJsonValue>>(source.Entries.Count);
        foreach (var (key, value) in source.Entries)
        {
            switch (key)
            {
                case "sourceEventSeqs":
                    continue;
                case "data":
                    entries.Add(new(key, data));
                    break;
                default:
                    entries.Add(new(key, value));
                    break;
            }
        }

        return new SessionFormatEvent(entries);
    }

    /// <summary>没有产出消息的那次尝试：一条 <c>assistant/attempt</c>。</summary>
    private static SessionFormatEvent AttemptEvent(AttemptGroup group) =>
        new(
        [
            new("type", new SessionJsonString("assistant/attempt")),
            new("seq", SessionJsonNumber.Of(group.LastChunkSeq!.Value)),
            new("time", SessionJsonNumber.Of(group.LastChunkTime!.Value)),
            new("data", new SessionJsonObject(
            [
                new("turn", SessionJsonNumber.Of(group.Turn)),
                new("step", SessionJsonNumber.Of(group.Step)),
                new("stream", group.Packer.Render()),
            ])),
        ]);

    private static SessionFormatEvent EndSeed(long seq, long time) =>
        new(
        [
            new("type", new SessionJsonString("session/end-seed")),
            new("seq", SessionJsonNumber.Of(seq)),
            new("time", SessionJsonNumber.Of(time)),
            new("data", MarkerData()),
        ]);

    private static SessionJsonObject MarkerData() =>
        new([new("inherited", SessionJsonBoolean.True)]);

    /// <summary>把一条事件里的旧序号改成新序号（上游 <c>remapReferences</c>）。</summary>
    private static SessionFormatEvent RemapReferences(
        SessionFormatEvent source,
        long targetSeq,
        IReadOnlyDictionary<long, long> mapping)
    {
        var data = RemapPayloadReferences(source, mapping);
        var entries = new List<KeyValuePair<string, SessionJsonValue>>(source.Entries.Count);
        SessionJsonArray? sources = null;
        SessionJsonValue? operation = null;
        foreach (var (key, value) in source.Entries)
        {
            switch (key)
            {
                case "sourceEventSeqs":
                    sources = new SessionJsonArray(
                        [.. ReadNumbers(value, $"{source.Type} {source.Seq} sources")
                            .Select(seq => SessionJsonNumber.Of(MapOne(seq, mapping, $"{source.Type} {source.Seq} sources")))]);
                    continue;
                case "surfaceOp":
                    if (value is SessionJsonString { Value: "append" })
                    {
                        operation = value;
                    }
                    else
                    {
                        var replacement = ReleasedV0Keys.Record(value, $"{source.Type} {source.Seq} surfaceOp");
                        operation = new SessionJsonObject(
                        [
                            new("op", new SessionJsonString("replace")),
                            new("start", SessionJsonNumber.Of(MapOne(
                                SessionFormatJson.Count(replacement.Get("start"), $"{source.Type} {source.Seq} surface start"),
                                mapping,
                                $"{source.Type} {source.Seq} surface start"))),
                            new("end", SessionJsonNumber.Of(MapOne(
                                SessionFormatJson.Count(replacement.Get("end"), $"{source.Type} {source.Seq} surface end"),
                                mapping,
                                $"{source.Type} {source.Seq} surface end"))),
                        ]);
                    }

                    continue;
                case "seq":
                    entries.Add(new(key, SessionJsonNumber.Of(targetSeq)));
                    break;
                case "data":
                    entries.Add(new(key, data));
                    break;
                default:
                    entries.Add(new(key, value));
                    break;
            }
        }

        if (sources is not null)
        {
            entries.Add(new("sourceEventSeqs", sources));
        }

        if (operation is not null)
        {
            entries.Add(new("surfaceOp", operation));
        }

        return new SessionFormatEvent(entries);
    }

    /// <summary>载荷里那些"存着别的事件序号"的成员。</summary>
    private static SessionJsonValue RemapPayloadReferences(
        SessionFormatEvent @event,
        IReadOnlyDictionary<long, long> mapping)
    {
        var data = ReleasedV0Keys.Record(@event.Data, $"{@event.Type} {@event.Seq} data");
        switch (@event.Type)
        {
            case "command/done":
                if (data.Get("sourceEventSeq") is null)
                {
                    return data;
                }

                return data.With(
                    "sourceEventSeq",
                    SessionJsonNumber.Of(MapOne(
                        SessionFormatJson.Count(data.Get("sourceEventSeq"), $"command/done {@event.Seq} sourceEventSeq"),
                        mapping,
                        $"command/done {@event.Seq} sourceEventSeq")));

            case "compaction/prune":
            case "compaction/summary":
            {
                var range = ReleasedV0Keys.Record(data.Get("shadowedRange"), $"{@event.Type} {@event.Seq} shadowedRange");
                return data
                    .With("shadowedRange", new SessionJsonObject(
                    [
                        new("start", SessionJsonNumber.Of(MapOne(
                            SessionFormatJson.Count(range.Get("start"), $"{@event.Type} {@event.Seq} shadowedRange start"),
                            mapping,
                            $"{@event.Type} {@event.Seq} shadowedRange start"))),
                        new("end", SessionJsonNumber.Of(MapOne(
                            SessionFormatJson.Count(range.Get("end"), $"{@event.Type} {@event.Seq} shadowedRange end"),
                            mapping,
                            $"{@event.Type} {@event.Seq} shadowedRange end"))),
                    ]))
                    .With("shadowedSeqs", new SessionJsonArray(
                        [.. ReadNumbers(data.Get("shadowedSeqs"), $"{@event.Type} {@event.Seq} shadowedSeqs")
                            .Select(seq => SessionJsonNumber.Of(MapOne(
                                seq,
                                mapping,
                                $"{@event.Type} {@event.Seq} shadowedSeqs")))]));
            }

            case "session/title":
            case "session/title-llm-request":
                return data.With(
                    "messageSeqs",
                    new SessionJsonArray(
                        [.. ReadNumbers(data.Get("messageSeqs"), $"{@event.Type} {@event.Seq} messageSeqs")
                            .Select(seq => SessionJsonNumber.Of(MapOne(
                                seq,
                                mapping,
                                $"{@event.Type} {@event.Seq} messageSeqs")))]));

            default:
                return data;
        }
    }

    private static long MapOne(long value, IReadOnlyDictionary<long, long> mapping, string label)
    {
        if (!mapping.TryGetValue(value, out var mapped))
        {
            throw Refusal($"{label} targets consumed assistant/chunk {value}");
        }

        return mapped;
    }

    private static IEnumerable<long> ReadNumbers(SessionJsonValue? value, string label)
    {
        if (value is not SessionJsonArray array)
        {
            throw new SessionFormatException($"{label} must be an array");
        }

        return array.Items.Select(item => SessionFormatJson.Count(item, $"{label} member"));
    }

    private static SessionJsonObject DataOf(SessionFormatEvent @event) =>
        ReleasedV0Keys.Record(@event.Data, $"{@event.Type} {@event.Seq} data");

    private static SessionFormatUnsupportedMigrationException Refusal(string message) => new(message);
}
