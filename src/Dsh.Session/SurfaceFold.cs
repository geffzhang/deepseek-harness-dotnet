namespace Dsh.Session;

using Dsh.Ai;
using Dsh.Cosmokit;

/// <summary>一次插件自有事件对既有消息内容的**纯解释**（上游 <c>SessionMessageProjection</c>）。</summary>
/// <remarks>
/// <para>
/// <b>为什么需要一个解释器，而不是让折叠器直接读事件。</b> 有些事件的模型可见效果
/// 推不出来：<c>image/offload</c> 说的是"这张图被卸载到了附件库"，
/// 而"卸载"意味着历史里那个图片块要换成一句句柄文本——换哪一条、换成什么，
/// 只有拥有这个事件的插件知道。折叠器能做的只是"把它交给解释器，再把结果贴回去"。
/// </para>
/// <para>
/// <b><see cref="Project"/> 必须是纯函数，且不能改输入。</b> 上游的原话是
/// "Preserve message identities and publish immutable copies without mutating the input"。
/// 不纯的实现在折叠时看不出问题，只在"同一段日志折叠两次得到不同历史"时才暴露——
/// 而那时已经晚了：落盘的历史与内存里的历史不再一致。
/// </para>
/// </remarks>
public interface ISessionMessageProjection
{
    /// <summary>它解释的事件类型（上游用 <c>@messageProjection</c> 在事件表上声明）。</summary>
    string Type { get; }

    /// <summary>把一条候选事件解释成"哪些既有消息要换成什么"。</summary>
    /// <param name="evt">候选事件；尚未进入历史。</param>
    /// <param name="context">这条决定之前的历史。</param>
    /// <returns>变更了的当前消息，按它们的原始事件序号索引。</returns>
    /// <exception cref="InvalidOperationException">这条决定无法施加于这段历史。</exception>
    /// <remarks>
    /// <b>"先校验完再返回"是契约的一部分。</b> 边校验边返回一个不完整的结果，
    /// 会让折叠器把一半的改写贴进状态，而另一半缺失——表面看起来正常，
    /// 只有模型看到的历史是错的。
    /// </remarks>
    IReadOnlyDictionary<SessionSeq, Message> Project(
        SessionEvent evt,
        SessionMessageProjectionContext context);
}

/// <summary>一条消息改写事件**之前**的只读历史（上游 <c>SessionMessageProjectionContext</c>）。</summary>
/// <remarks>
/// 三个字段都是**活的引用**，不是快照：<see cref="Nodes"/> 与
/// <see cref="Messages"/> 指向折叠器当前的状态。上游刻意如此（它注释里写
/// "Readonly history immediately before a message-projection event"），
/// 好处是解释器能读到最新状态，代价是它必须只看不改。
/// </remarks>
public sealed record SessionMessageProjectionContext
{
    /// <summary>当前产生消息的事件序号，按模型可见顺序。</summary>
    public required IReadOnlyList<SessionSeq> Nodes { get; init; }

    /// <summary>连续的事件窗口；序号大于等于候选事件的那些**不是**已提交的输入。</summary>
    public required IReadOnlyList<SessionEvent> Events { get; init; }

    /// <summary>窗口第一条事件的绝对序号。</summary>
    public required SessionLogOffset BaseSeq { get; init; }

    /// <summary>此前已投影出的消息，按它们的原始事件序号索引。</summary>
    public required IReadOnlyDictionary<SessionSeq, Message> Messages { get; init; }
}

/// <summary>消息类事件的有序表面（上游 <c>SessionSurface</c>）。</summary>
/// <remarks>
/// <b>两个计数器都是单调的，且分工不同。</b> <see cref="ReplaceGeneration"/> 只数位置替换
/// （"表的结构变过几次"），<see cref="ContentGeneration"/> 数位置替换**加上**插件改写
/// （"模型看到的内容变过几次"）。把它们合成一个，消费方就分不清"该重算布局"还是
/// "该重发提示词"。
/// </remarks>
public interface ISessionSurface
{
    /// <summary>当前表面事件的序号，按模型可见顺序。</summary>
    IReadOnlyList<SessionSeq> Nodes { get; }

    /// <summary>已提交的位置替换的单调计数。</summary>
    long ReplaceGeneration { get; }

    /// <summary>已提交的位置替换加插件消息改写的单调计数。</summary>
    long ContentGeneration { get; }
}

/// <summary>折叠过程中观察到的一次替换（上游 <c>SurfaceFoldReplacement</c>）。</summary>
/// <param name="Seq">做出这次替换的事件序号。</param>
/// <param name="Start">声明的被替换区间起点（含）。</param>
/// <param name="End">声明的被替换区间终点（含）。</param>
/// <param name="ShadowedSeqs">实际被移除的表面条目，按表面顺序。</param>
/// <remarks>
/// <see cref="Start"/>/<see cref="End"/> 是**声明值**，<see cref="ShadowedSeqs"/> 是**实际值**。
/// 两者在合法的日志里一致，但报告里分开留：审计要能看出"声明的区间"与"真的删掉的节点"
/// 是不是同一件事，合成一个字段就看不出了。
/// </remarks>
public sealed record SurfaceFoldReplacement(
    SessionSeq Seq,
    SessionSeq Start,
    SessionSeq End,
    IReadOnlyList<SessionSeq> ShadowedSeqs);

/// <summary>重放整段日志后的表面（上游 <c>SurfaceFoldResult</c>）。</summary>
public sealed record SurfaceFoldResult
{
    /// <summary>当前表面的序号，按模型可见顺序（**脱离**折叠状态的新列表）。</summary>
    public required IReadOnlyList<SessionSeq> Nodes { get; init; }

    /// <summary>按事件顺序排列的替换操作。</summary>
    public required IReadOnlyList<SurfaceFoldReplacement> Replacements { get; init; }

    /// <summary>不可变的投影消息，按原始事件序号索引。</summary>
    public required IReadOnlyDictionary<SessionSeq, Message> ProjectedMessages { get; init; }
}

/// <summary>完整与增量折叠共享的可变状态（上游 <c>SurfaceFoldState</c>）。</summary>
internal sealed class SurfaceFoldState
{
    /// <summary>当前表面节点。</summary>
    internal List<SessionSeq> Nodes { get; } = [];

    /// <summary>位置替换计数。</summary>
    internal long ReplaceGeneration { get; set; }

    /// <summary>位置替换加消息改写计数。</summary>
    internal long ContentGeneration { get; set; }

    /// <summary>已投影出的消息。</summary>
    internal Dictionary<SessionSeq, Message> ProjectedMessages { get; } = [];

    /// <summary>用过哪些解释器（按引用去重；它们决定已缓存的消息能不能继续被信任）。</summary>
    internal List<ISessionMessageProjection> Projections { get; } = [];

    /// <summary>这个解释器是不是当前列表里的那一个（按引用）。</summary>
    /// <param name="projection">要查的解释器。</param>
    /// <returns>是否在列表里。</returns>
    internal bool ContainsProjection(ISessionMessageProjection projection)
    {
        foreach (var candidate in Projections)
        {
            if (ReferenceEquals(candidate, projection))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>一个已校验、尚未改动折叠状态的表面跃迁（上游 <c>SurfacePlan</c>）。</summary>
/// <remarks>
/// <b>这里是 <c>union</c>。</b> 三种跃迁没有任何共享行为、不跨程序集、也不进日志，
/// 存在的唯一理由就是让 <see cref="ApplyPlan"/> 按形状分派。换成联合之后，
/// 那个 <c>switch</c> 里少写一支在**表达式**形式下是编译错误；这里仍然是语句形式
/// （要靠 <c>default</c> 接 <see langword="null"/>），所以那一支的穷尽性由 <c>PlanEvent</c> 三个返回点守着。
/// </remarks>
internal union SurfacePlan(SurfacePlan.Append, SurfacePlan.Replace, SurfacePlan.Project)
{
    /// <summary>追加一个节点到表尾。</summary>
    /// <param name="Seq">被追加的事件序号。</param>
    internal sealed record Append(SessionSeq Seq);

    /// <summary>用一条事件替换掉一段表面。</summary>
    /// <param name="Seq">做出替换的事件序号。</param>
    /// <param name="Start">声明的区间起点。</param>
    /// <param name="End">声明的区间终点。</param>
    /// <param name="StartIndex">起点在表面里的下标。</param>
    /// <param name="EndIndex">终点在表面里的下标。</param>
    /// <param name="Shadowed">被遮蔽的节点，按表面顺序。</param>
    internal sealed record Replace(
        SessionSeq Seq,
        SessionSeq Start,
        SessionSeq End,
        int StartIndex,
        int EndIndex,
        IReadOnlyList<SessionSeq> Shadowed);

    /// <summary>把一次插件改写贴到既有消息上。</summary>
    /// <param name="Projection">做出这次改写的解释器。</param>
    /// <param name="Messages">改写成什么。</param>
    internal sealed record Project(
        ISessionMessageProjection Projection,
        IReadOnlyDictionary<SessionSeq, Message> Messages);
}

/// <summary>表面的规范折叠（上游 <c>surface.ts</c> 的 <c>foldSurface</c> 与它的校验回合）。</summary>
/// <remarks>
/// <para>
/// <b>表面是日志之上的**有序视图**，不是第二份真相。</b> 追加式日志仍然是唯一真源；
/// 表面回答的是"模型此刻看到哪几条、按什么顺序"。所以这里做的一切都是**推导**：
/// 不写日志、不改事件，只从事件序列算出节点表。
/// </para>
/// <para>
/// <b>一次跃迁先校验、后施加，中间不许有半成品。</b> 上游把它拆成
/// <c>planSurfaceEvent</c>（纯校验 + 预备）与 <c>applySurfacePlan</c>（只改状态）。
/// 拆开的理由不是好看：增量路径要在"候选事件还没进日志"时先验一遍，
/// 那时**不能**动状态——否则一次被拒的 append 会把表面永久带歪。
/// </para>
/// </remarks>
public static class SurfaceFolding
{
    /// <summary>把一整段日志重放成表面。</summary>
    /// <param name="events">按序号连续排列的会话事件。</param>
    /// <param name="projections">插件消息改写的解释器；用到的必须给全。</param>
    /// <returns>脱离折叠状态的当前序号、替换历史与投影消息。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="events"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="InvalidOperationException">缺解释器，或某条事件违反了投影、元数据、引用或替换规则。</exception>
    /// <remarks>
    /// <b>返回的列表全是新的。</b> 上游最后一行的 <c>[...state.nodes]</c> 就是这个意思：
    /// 调用方拿到的东西与折叠器的内部状态必须无关，否则"改一改折叠结果看看"会静默改掉
    /// 一个还在用的表面。增量路径（<see cref="SurfaceManager"/>）反过来——它**故意**
    /// 返回活引用，因为上游的 spec 用 <c>toBe</c> 断言了那个引用不变。
    /// </remarks>
    public static SurfaceFoldResult Fold(
        IReadOnlyList<SessionEvent> events,
        IReadOnlyList<ISessionMessageProjection>? projections = null)
    {
        ArgumentNullException.ThrowIfNull(events);

        var state = new SurfaceFoldState();
        var replacements = new List<SurfaceFoldReplacement>();
        var interpreters = projections ?? [];
        for (var index = 0; index < events.Count; index++)
        {
            var replacement = ApplyEvent(
                state,
                events[index],
                new SessionSeq(index),
                events,
                SessionLogOffset.Zero,
                interpreters);
            if (replacement is not null)
            {
                replacements.Add(replacement);
            }
        }

        return new SurfaceFoldResult
        {
            Nodes = state.Nodes.ToArray(),
            Replacements = replacements,
            ProjectedMessages = new Dictionary<SessionSeq, Message>(state.ProjectedMessages),
        };
    }

    /// <summary>校验一条事件在它的重放边界上是否合法，并预备它的跃迁。</summary>
    /// <param name="state">当前折叠状态（只读）。</param>
    /// <param name="evt">要处理的事件。</param>
    /// <param name="expectedSeq">这个位置**应该**是哪个序号。</param>
    /// <param name="events">事件窗口（下标 0 对应 <paramref name="baseSeq"/>）。</param>
    /// <param name="baseSeq">窗口第一条事件的绝对序号。</param>
    /// <param name="projections">可用的解释器。</param>
    /// <returns>跃迁；log-only 事件返回 <see langword="null"/>。</returns>
    internal static SurfacePlan? PlanEvent(
        SurfaceFoldState state,
        SessionEvent evt,
        SessionSeq expectedSeq,
        IReadOnlyList<SessionEvent> events,
        SessionLogOffset baseSeq,
        IReadOnlyList<ISessionMessageProjection> projections)
    {
        if (evt.Seq != expectedSeq)
        {
            throw new InvalidOperationException(
                $"session event seq {evt.Seq} is not contiguous; expected {expectedSeq}");
        }

        var surfaceOp = SessionEventValidation.ValidateSurfaceMetadata(evt);
        SessionEventValidation.AssertDeveloperHeader(evt, events, baseSeq);

        foreach (var projection in projections)
        {
            if (!string.Equals(projection.Type, evt.Type, StringComparison.Ordinal))
            {
                continue;
            }

            return new SurfacePlan.Project(
                projection,
                projection.Project(evt, new SessionMessageProjectionContext
                {
                    Nodes = state.Nodes,
                    Events = events,
                    BaseSeq = baseSeq,
                    Messages = state.ProjectedMessages,
                }));
        }

        if (KnownSessionEventTypes.MessageProjection.Contains(evt.Type))
        {
            throw new InvalidOperationException(
                $"session event \"{evt.Type}\" requires a message projection; "
                + "load its owning plugin or supply its projection definition");
        }

        if (surfaceOp is not { } op)
        {
            return null;
        }

        if (!op.IsReplace)
        {
            return new SurfacePlan.Append(evt.Seq);
        }

        var (startIndex, endIndex, shadowed) = ReplacementRange(state, op);
        SessionEventValidation.AssertSourceEventReferences(evt, shadowed);
        AssertToolResultRewrite(evt, shadowed, events, baseSeq);
        AssertSystemHeadRewrite(evt, state, startIndex, shadowed, events, baseSeq);

        return new SurfacePlan.Replace(evt.Seq, op.StartSeq, op.EndSeq, startIndex, endIndex, shadowed);
    }

    /// <summary>提交一个已校验的跃迁，返回这次是否发生了替换。</summary>
    /// <param name="state">折叠状态。</param>
    /// <param name="plan">已校验的跃迁。</param>
    /// <returns>替换的元数据；不是替换时返回 <see langword="null"/>。</returns>
    internal static SurfaceFoldReplacement? ApplyPlan(SurfaceFoldState state, SurfacePlan? plan)
    {
        switch (plan)
        {
            case SurfacePlan.Append append:
                state.Nodes.Add(append.Seq);
                return null;
            case SurfacePlan.Replace replace:
                state.Nodes.RemoveRange(replace.StartIndex, replace.EndIndex - replace.StartIndex + 1);
                state.Nodes.Insert(replace.StartIndex, replace.Seq);
                state.ReplaceGeneration++;
                state.ContentGeneration++;
                return new SurfaceFoldReplacement(replace.Seq, replace.Start, replace.End, replace.Shadowed);
            case SurfacePlan.Project project:
                foreach (var pair in project.Messages)
                {
                    state.ProjectedMessages[pair.Key] = pair.Value;
                }

                if (!state.ContainsProjection(project.Projection))
                {
                    state.Projections.Add(project.Projection);
                }

                state.ContentGeneration++;
                return null;
            default:
                return null;
        }
    }

    /// <summary>校验并立即施加一条事件。</summary>
    /// <param name="state">折叠状态。</param>
    /// <param name="evt">事件。</param>
    /// <param name="expectedSeq">这个位置应该是什么序号。</param>
    /// <param name="events">事件窗口。</param>
    /// <param name="baseSeq">窗口第一条事件的绝对序号。</param>
    /// <param name="projections">可用的解释器。</param>
    /// <returns>替换的元数据；没有替换时返回 <see langword="null"/>。</returns>
    internal static SurfaceFoldReplacement? ApplyEvent(
        SurfaceFoldState state,
        SessionEvent evt,
        SessionSeq expectedSeq,
        IReadOnlyList<SessionEvent> events,
        SessionLogOffset baseSeq,
        IReadOnlyList<ISessionMessageProjection> projections) =>
        ApplyPlan(state, PlanEvent(state, evt, expectedSeq, events, baseSeq, projections));

    /// <summary>定位一段替换区间，**不动**折叠状态。</summary>
    /// <remarks>
    /// <b>"起点不在表面里"与"终点不在表面里"是两条消息，不能合并成一句"区间非法"。</b>
    /// 它们指向完全不同的排查方向：前者通常是压缩时算错了起点（或跨窗口切了一刀），
    /// 后者通常是起点对、但被引用的尾部节点在更早的一次替换里已经被遮掉了。
    /// </remarks>
    private static (int StartIndex, int EndIndex, IReadOnlyList<SessionSeq> Shadowed) ReplacementRange(
        SurfaceFoldState state,
        SurfaceOp op)
    {
        var startIndex = state.Nodes.IndexOf(op.StartSeq);
        if (startIndex == -1)
        {
            throw new InvalidOperationException($"surface replace: start seq {op.StartSeq} not found in surface");
        }

        var endIndex = state.Nodes.IndexOf(op.EndSeq);
        if (endIndex == -1)
        {
            throw new InvalidOperationException($"surface replace: end seq {op.EndSeq} not found in surface");
        }

        if (startIndex > endIndex)
        {
            throw new InvalidOperationException(
                $"surface replace: start seq {op.StartSeq} (index {startIndex}) is after end seq {op.EndSeq} (index {endIndex})");
        }

        return (startIndex, endIndex, state.Nodes.GetRange(startIndex, endIndex - startIndex + 1).ToArray());
    }

    /// <summary>把 <c>tool/result</c> 的替换限制在"只改内容块"。</summary>
    /// <remarks>
    /// <para>
    /// <b>为什么单独管这一种。</b> 工具结果的重写有一个正当用途：把输出压缩、裁剪或脱敏。
    /// 但"重写内容"与"换成另一条结果"是两件事——后者会改掉 <c>toolCallId</c>（模型此前的
    /// 调用就此失去回答）或 <c>isError</c>（一次失败被洗成成功）。所以只许动 <c>content</c>。
    /// </para>
    /// <para>
    /// <b>比较是"把 content 挖掉之后的整体相等"，不是"只比若干白名单字段"。</b>
    /// 上游的做法是把 <c>content</c> 置空后做深比较，于是**将来新增的字段自动被管住**；
    /// 白名单式写法会在加字段那天静默失守。本仓的数据是类型化 record，没有"将来的字段"，
    /// 所以按字段逐项比，语义与上游一致（`C114` 里记了这处落法上的差别）。
    /// </para>
    /// </remarks>
    private static void AssertToolResultRewrite(
        SessionEvent evt,
        IReadOnlyList<SessionSeq> shadowed,
        IReadOnlyList<SessionEvent> events,
        SessionLogOffset baseSeq)
    {
        if (evt is not ToolResultEvent replacement)
        {
            return;
        }

        if (shadowed.Count != 1)
        {
            throw new InvalidOperationException(
                "tool/result surface replacement must rewrite exactly one current node");
        }

        foreach (var originalSeq in shadowed)
        {
            var index = originalSeq.Value - baseSeq.Value;
            if (index < 0
                || index >= events.Count
                || events[(int)index] is not ToolResultEvent original)
            {
                throw new InvalidOperationException(
                    "tool/result surface replacement must target a current tool/result");
            }

            if (!SameResultRest(original, replacement))
            {
                throw new InvalidOperationException(
                    "tool/result surface replacement may change only content");
            }
        }
    }

    /// <summary>两条工具结果在"去掉内容块"之后是否相同。</summary>
    /// <remarks>
    /// 上游把 <c>{...data, message: {...message, content: null}}</c> 拿去做深比较，
    /// 本仓逐项比同一批字段：<c>turn</c> / <c>step</c> / <c>error</c> / <c>meta</c>，
    /// 加上消息的 <c>id</c> / <c>toolCallId</c> / <c>isError</c>。
    /// 消息的 <c>role</c> 是常量、<c>source</c> 由 <c>toolCallId</c> 派生，都不用单独比。
    /// <para>
    /// <b><c>meta</c> 用深比较，且要求键集一致。</b> 上游那层是
    /// <c>Object.keys(a).length !== Object.keys(b).length</c>，本仓对应
    /// <see cref="CosmoValues.DeepEqual(object?, object?, bool)"/> 的 <c>strict</c>：
    /// 不 strict 时缺键会被读成 <c>null</c>，于是"删掉一个字段"会被判成没变。
    /// </para>
    /// </remarks>
    private static bool SameResultRest(ToolResultEvent left, ToolResultEvent right)
    {
        if (left.Turn != right.Turn
            || left.Step != right.Step
            || !Equals(left.Error, right.Error)
            || !string.Equals(left.Message.Id.Value, right.Message.Id.Value, StringComparison.Ordinal)
            || !string.Equals(left.Message.ToolCallId.Value, right.Message.ToolCallId.Value, StringComparison.Ordinal)
            || left.Message.IsError != right.Message.IsError)
        {
            return false;
        }

        return CosmoValues.DeepEqual(left.Meta, right.Meta, strict: true);
    }

    /// <summary>保护表面节点 0 上的系统提示词。</summary>
    /// <remarks>
    /// <para>
    /// <b>为什么只有节点 0 受保护。</b> 节点 0 是"这个会话的系统提示词"的规范位置：
    /// 循环把第一条系统消息放在这里，之后能力不足的路由或新的一系列消息都会把文本归一到它。
    /// 如果一次压缩的区间盖住了它，模型就会在没有任何提示词的情况下继续对话——
    /// 而日志完全正常。
    /// </para>
    /// <para>
    /// <b>后来的系统节点不受保护</b>：一段压缩区间可以把它们遮掉，那正是"清掉所有活跃系统节点"
    /// 的实现方式。节点 0 若本来就不是系统消息，也不受保护。
    /// </para>
    /// <para>
    /// <b>合法的唯一形态是"一条系统消息，覆盖且只覆盖节点 0"。</b> 覆盖多于一节点就意味着
    /// 顺带遮掉了别的消息，而保护的本意只是"换掉这段提示词本身"。
    /// </para>
    /// </remarks>
    private static void AssertSystemHeadRewrite(
        SessionEvent evt,
        SurfaceFoldState state,
        int startIndex,
        IReadOnlyList<SessionSeq> shadowed,
        IReadOnlyList<SessionEvent> events,
        SessionLogOffset baseSeq)
    {
        if (startIndex != 0 || state.Nodes.Count == 0)
        {
            return;
        }

        var headIndex = state.Nodes[0].Value - baseSeq.Value;
        if (headIndex < 0 || headIndex >= events.Count || events[(int)headIndex] is not SystemMessageEvent)
        {
            return;
        }

        if (evt is not SystemMessageEvent || shadowed.Count != 1)
        {
            throw new InvalidOperationException(
                "surface replace: node 0 holds the system prompt and may be rewritten only by a "
                + "system/message over exactly that node");
        }
    }
}
