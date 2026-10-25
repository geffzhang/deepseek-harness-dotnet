namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>增量表面：窗口折叠、增量 delta、候选校验的原子性、解释器失效检测。</summary>
/// <remarks>
/// <para>
/// 上游 <c>surface.spec.ts</c> 里 <c>describe('SurfaceManager')</c> 与
/// <c>describe('SurfaceManager.replaceGeneration')</c> 两段共计 12 个用例，去掉
/// 依赖 <c>Session</c> 的四个，其余全部在这里。
/// </para>
/// <para>
/// <b>两条断言是"实现形状"而不是"行为"的，但它们仍是契约。</b>
/// 一条是"读过一次之后 <see cref="SurfaceManager.Nodes"/> 还是同一个对象"
/// （上游 <c>toBe</c>），另一条是"被拒的候选不改状态"。前者若不成立，
/// 消费方拿着的旧引用会突然指向一份冻结的快照；后者的代价是一次失败的 append
/// 把表面永久带歪。两条都单独钉。
/// </para>
/// </remarks>
public sealed class SurfaceManagerTests
{
    private static IReadOnlyList<SessionSeq> Sources(params int[] values) =>
        Array.ConvertAll(values, value => new SessionSeq(value));

    private static SurfaceOp Replace(int start, int end) =>
        SurfaceOp.Replace(new SessionSeq(start), new SessionSeq(end));

    private static SessionSeq[] Nodes(params int[] values) => Array.ConvertAll(values, value => new SessionSeq(value));

    private static UserMessageEvent User(
        int seq,
        string text,
        SurfaceOp op,
        IReadOnlyList<SessionSeq>? sources = null) =>
        new(Messages.CreateUserMessage([new TextBlock(text)]))
        {
            Seq = new SessionSeq(seq),
            Time = seq,
            SurfaceOp = op,
            SourceEventSeqs = sources,
        };

    private static ToolResultEvent Result(
        int seq,
        string callId,
        SurfaceOp op,
        IReadOnlyList<SessionSeq>? sources = null,
        string? messageId = null) =>
        new(
            1,
            1,
            new ToolResultMessage(
                new MessageId(messageId ?? "m" + seq),
                [new TextBlock("r")],
                new ToolCallId(callId),
                false))
        {
            Seq = new SessionSeq(seq),
            Time = seq,
            SurfaceOp = op,
            SourceEventSeqs = sources,
        };

    private static UnknownSessionEvent Offload(int seq) =>
        new("image/offload", null) { Seq = new SessionSeq(seq), Time = seq };

    [Fact]
    public void FoldsAContiguousWindowWithoutMaterializingEarlierSequences()
    {
        const int baseSeq = 400_000;
        var events = new SessionEvent[]
        {
            User(baseSeq, "a", SurfaceOp.Append),
            User(baseSeq + 1, "b", SurfaceOp.Append),
            User(baseSeq + 2, "summary", Replace(baseSeq, baseSeq), Sources(baseSeq)),
        };

        var surface = new SurfaceManager(events, new SessionLogOffset(baseSeq));

        Assert.Equal(Nodes(baseSeq + 2, baseSeq + 1), surface.Nodes);
        Assert.Equal(1, surface.ReplaceGeneration);
    }

    [Fact]
    public void ValidatesToolResultRewritesAgainstANonzeroWindowOffset()
    {
        const int baseSeq = 400_000;
        var original = Result(baseSeq, "call", SurfaceOp.Append);
        var events = new SessionEvent[]
        {
            original,
            Result(baseSeq + 1, "call", Replace(baseSeq, baseSeq), Sources(baseSeq), messageId: "m" + baseSeq),
        };

        var surface = new SurfaceManager(events, new SessionLogOffset(baseSeq));

        Assert.Equal(Nodes(baseSeq + 1), surface.Nodes);
    }

    [Fact]
    public void RejectsAReplacementThatCrossesALoadedWindowHead()
    {
        const int baseSeq = 400_000;
        var events = new SessionEvent[]
        {
            User(baseSeq, "a", SurfaceOp.Append),
            User(baseSeq + 1, "b", Replace(baseSeq - 1, baseSeq), Sources(baseSeq - 1, baseSeq)),
        };

        var surface = new SurfaceManager(events, new SessionLogOffset(baseSeq));

        var error = Assert.Throws<InvalidOperationException>(() => surface.Nodes);
        Assert.Equal($"surface replace: start seq {baseSeq - 1} not found in surface", error.Message);
    }

    [Fact]
    public void FoldsAWindowDifferentlyFromZeroBasedIndexes()
    {
        // 同一段事件、同一个窗口起点，节点序号必须原样保留（不能减掉 baseSeq）。
        const int baseSeq = 7;
        var events = new SessionEvent[]
        {
            User(baseSeq, "a", SurfaceOp.Append),
            User(baseSeq + 1, "b", SurfaceOp.Append),
        };

        Assert.Equal(Nodes(baseSeq, baseSeq + 1), new SurfaceManager(events, new SessionLogOffset(baseSeq)).Nodes);
    }

    [Fact]
    public void PicksUpEventsAppendedAfterTheFirstRead()
    {
        var log = new List<SessionEvent> { User(0, "a", SurfaceOp.Append) };
        var surface = new SurfaceManager(log);
        Assert.Equal(Nodes(0), surface.Nodes);

        log.Add(User(1, "b", SurfaceOp.Append));
        Assert.Equal(Nodes(0, 1), surface.Nodes);
    }

    [Fact]
    public void KeepsTheSameNodesInstanceAcrossReadsAndAppends()
    {
        // 上游用 `expect(surface.nodes).toBe(nodes)` 钉住这一点：表面是活引用，
        // 不是每次读都拷一份快照。拷贝会让"表面没变"的判断失去依据。
        var log = new List<SessionEvent> { User(0, "a", SurfaceOp.Append) };
        var surface = new SurfaceManager(log);
        var first = surface.Nodes;

        log.Add(User(1, "b", SurfaceOp.Append));

        Assert.Same(first, surface.Nodes);
        Assert.Equal(Nodes(0, 1), first);
    }

    [Fact]
    public void LeavesCommittedStateUntouchedWhenCandidateValidationFails()
    {
        var log = new List<SessionEvent> { User(0, "a", SurfaceOp.Append) };
        var surface = new SurfaceManager(log);
        var nodes = surface.Nodes;
        Assert.Equal(0, surface.ReplaceGeneration);

        // 一次没有引用被遮蔽节点的替换：校验就该拒（上游报 "missing 0"），
        // 而拒掉之后表面必须一个字节都没动。
        var error = Assert.Throws<InvalidOperationException>(
            () => surface.ValidateNext(User(1, "b", Replace(0, 0))));
        Assert.Contains("missing 0", error.Message);

        Assert.Same(nodes, surface.Nodes);
        Assert.Equal(Nodes(0), surface.Nodes);
        Assert.Equal(0, surface.ReplaceGeneration);

        // 被拒的候选没有留下"半截计划"：下一条合法的追加照常生效。
        log.Add(User(1, "b", SurfaceOp.Append));
        Assert.Same(nodes, surface.Nodes);
        Assert.Equal(Nodes(0, 1), surface.Nodes);
        Assert.Equal(0, surface.ReplaceGeneration);
    }

    [Fact]
    public void AppliesTheValidatedPlanWithoutRunningTheProjectionTwice()
    {
        var projection = new CountingProjection("image/offload");
        var log = new List<SessionEvent> { User(0, "a", SurfaceOp.Append) };
        var surface = new SurfaceManager(log, default, [projection]);

        // 进日志的必须是**同一个实例**：增量折叠靠引用相等认"这条就是我验过的那条"。
        var offload = Offload(1);
        surface.ValidateNext(offload);
        Assert.Equal(1, projection.Calls);

        log.Add(offload);
        Assert.Equal(1, surface.ContentGeneration);
        // 增量折叠用的是校验时算好的计划，不重算——重算会让插件代码跑两遍、给两个结果。
        Assert.Equal(1, projection.Calls);
    }

    [Fact]
    public void CountsReplacementsAndContentChangesSeparately()
    {
        var projection = new CountingProjection("image/offload");
        var log = new List<SessionEvent> { User(0, "a", SurfaceOp.Append) };
        var surface = new SurfaceManager(log, default, [projection]);

        // 先读计数器：getter 自己要把待处理的尾巴折掉（上游 spec 专门钉了这一点）。
        Assert.Equal(0, surface.ReplaceGeneration);
        Assert.Equal(0, surface.ContentGeneration);

        log.Add(User(1, "summary", Replace(0, 0), Sources(0)));
        Assert.Equal(1, surface.ReplaceGeneration);
        Assert.Equal(1, surface.ContentGeneration);

        log.Add(Offload(2));
        Assert.Equal(1, surface.ReplaceGeneration);
        Assert.Equal(2, surface.ContentGeneration);
    }

    [Fact]
    public void InvalidatesCachedMessagesWhenAUsedProjectionIsRemoved()
    {
        var projection = new CountingProjection("image/offload");
        var projections = new List<ISessionMessageProjection> { projection };
        var log = new List<SessionEvent> { User(0, "a", SurfaceOp.Append), Offload(1) };
        var surface = new SurfaceManager(log, default, projections);

        Assert.Equal(1, surface.ContentGeneration);

        projections.Clear();

        foreach (var read in new Func<object>[] { () => surface.Nodes, () => surface.ContentGeneration })
        {
            var error = Assert.Throws<InvalidOperationException>(() => { _ = read(); });
            Assert.Contains("\"image/offload\" was removed or replaced", error.Message);
        }
    }

    [Fact]
    public void InvalidatesAPendingPlanWhoseProjectionIsRemoved()
    {
        // 场景：候选事件已经进日志、增量折叠还没走到它，而这期间插件被卸载了。
        // 校验集合必须把待定计划里那个解释器并进来，否则这一条会被静默放过。
        var projection = new CountingProjection("image/offload");
        var projections = new List<ISessionMessageProjection> { projection };
        var log = new List<SessionEvent> { User(0, "a", SurfaceOp.Append) };
        var surface = new SurfaceManager(log, default, projections);

        var offload = Offload(1);
        surface.ValidateNext(offload);
        projections.Clear();
        log.Add(offload);

        var error = Assert.Throws<InvalidOperationException>(() => { _ = surface.Nodes; });
        Assert.Contains("was removed or replaced", error.Message);
    }

    [Fact]
    public void ReportsTheSameInvalidReplacementFailuresAsTheCompleteFold()
    {
        var events = new SessionEvent[]
        {
            User(0, "a", SurfaceOp.Append),
            new TurnStartEvent(1) { Seq = new SessionSeq(1), Time = 1 },
            User(2, "summary", Replace(1, 0), Sources(0)),
        };

        var fromFold = Assert.Throws<InvalidOperationException>(() => SurfaceFolding.Fold(events));
        var fromManager = Assert.Throws<InvalidOperationException>(() => new SurfaceManager(events).Nodes);

        Assert.Equal(fromFold.Message, fromManager.Message);
        Assert.Contains("start seq 1 not found", fromManager.Message);
    }

    [Fact]
    public void TheManagerExposesNoReplacementHistory()
    {
        // 上游 spec 断言增量状态里没有 `replacements` 字段：完整折叠要报告替换历史，
        // 增量视图不要——它只回答"现在是什么"，留着历史等于让"折到哪了"多一个真源。
        Assert.Null(typeof(SurfaceManager).GetProperty("Replacements"));
        Assert.NotNull(typeof(SurfaceFoldResult).GetProperty("Replacements"));
    }

    [Fact]
    public void DeriveEventMessageAppliesCommittedProjections()
    {
        var projection = new CountingProjection("image/offload");
        var user = User(0, "a", SurfaceOp.Append);
        var log = new List<SessionEvent> { user, Offload(1) };
        var surface = new SurfaceManager(log, default, [projection]);
        _ = surface.Nodes;

        var derived = surface.DeriveEventMessage(user);

        Assert.NotNull(derived);
        Assert.Equal(CountingProjection.ReplacementText, Assert.IsType<TextBlock>(derived.Content[0]).Text);
    }

    /// <summary>每次都把最新节点的内容换掉并数一次调用次数。</summary>
    private sealed class CountingProjection(string type) : ISessionMessageProjection
    {
        internal const string ReplacementText = "[offloaded]";

        internal int Calls { get; private set; }

        public string Type => type;

        public IReadOnlyDictionary<SessionSeq, Message> Project(
            SessionEvent evt,
            SessionMessageProjectionContext context)
        {
            Calls++;
            var target = context.Nodes[^1];
            var index = (int)(target.Value - context.BaseSeq.Value);
            var message = SessionSurfaceGuards.DeriveEventMessage(context.Events[index])
                ?? throw new InvalidOperationException("projection has no message to rewrite");

            return new Dictionary<SessionSeq, Message>
            {
                [target] = new UserMessage(message.Id, [new TextBlock(ReplacementText)], UserMessageSource.Instance),
            };
        }
    }
}
