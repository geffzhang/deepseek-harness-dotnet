namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>表面折叠：类型守卫、派生消息、引用集、工具结果重写、系统提示词节点保护、替换区间。</summary>
/// <remarks>
/// <para>
/// 上游 <c>surface.spec.ts</c> 1,030 行。它有一半用例走 <c>Session</c>（<c>append</c> 的
/// 快照语义、<c>deriveMessages</c> 的表面路径、单写者队列），那些等 `index.ts`（B3.1d）。
/// 本文件覆盖的是**其余全部**：折叠器本身能判的每一条。
/// </para>
/// <para>
/// <b>三类上游用例在本仓不可表达，不是漏做。</b> 标记缺失、<c>surfaceOp</c> 形状畸形、
/// <c>sourceEventSeqs</c> 元素非法，都是"从 JSON 文本里读进来一个类型系统管不住的值"
/// 这类场景。本仓的 <see cref="SurfaceSessionEvent"/> 必带 <see cref="SurfaceOp"/>、
/// 而 <see cref="SurfaceOp"/> 两端都是 <see cref="SessionSeq"/>，所以这些值**构造不出来**；
/// 拒绝它们的位置搬到了 JSON 读取器（`C113`）。留一条反射断言钉住"助手消息没有
/// <c>SourceEventSeqs</c> 可写"，比留一段走不到的代码诚实。
/// </para>
/// </remarks>
public sealed class SurfaceFoldTests
{
    private static SessionSeq S(int value) => new(value);

    private static IReadOnlyList<SessionSeq> Sources(params int[] values) =>
        Array.ConvertAll(values, value => new SessionSeq(value));

    private static SurfaceOp Replace(int start, int end) =>
        SurfaceOp.Replace(new SessionSeq(start), new SessionSeq(end));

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

    private static UserMessageEvent AppendedUser(int seq, string text = "u") =>
        User(seq, text, SurfaceOp.Append);

    private static SystemMessageEvent System(int seq, string text, SurfaceOp op, IReadOnlyList<SessionSeq>? sources = null) =>
        new(1, 1, Messages.CreateSystemMessage(text))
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
        object? meta = null,
        bool isError = false,
        string? messageId = null) =>
        new(
            1,
            1,
            new ToolResultMessage(
                new MessageId(messageId ?? "m" + seq),
                [new TextBlock("result " + seq)],
                new ToolCallId(callId),
                isError),
            null,
            meta)
        {
            Seq = new SessionSeq(seq),
            Time = seq,
            SurfaceOp = op,
            SourceEventSeqs = sources,
        };

    private static TurnStartEvent Boundary(int seq) =>
        new(1) { Seq = new SessionSeq(seq), Time = seq };

    private static SessionSeq[] Nodes(params int[] values) => Array.ConvertAll(values, value => new SessionSeq(value));

    [Fact]
    public void IsEligibleCoversExactlyTheFiveMessageTypes()
    {
        Assert.True(SessionSurfaceGuards.IsEligible(SessionEventTypes.UserMessage));
        Assert.True(SessionSurfaceGuards.IsEligible(SessionEventTypes.AssistantMessage));
        Assert.True(SessionSurfaceGuards.IsEligible(SessionEventTypes.ToolResult));
        Assert.True(SessionSurfaceGuards.IsEligible(SessionEventTypes.SystemMessage));
        Assert.True(SessionSurfaceGuards.IsEligible(SessionEventTypes.DeveloperMessage));
        Assert.False(SessionSurfaceGuards.IsEligible(SessionEventTypes.TurnStart));
        Assert.False(SessionSurfaceGuards.IsEligible(SessionEventTypes.AssistantAttempt));
        Assert.False(SessionSurfaceGuards.IsEligible(SessionEventTypes.ToolCall));
    }

    [Fact]
    public void IsSurfaceEventRequiresBothTheTypeAndTheMarker()
    {
        // 类型在集合里 + 带标记 → 是表面事件。
        Assert.True(SessionSurfaceGuards.IsSurfaceEvent(AppendedUser(0)));

        // 类型不在集合里 → 不是（即使它是个 SurfaceSessionEvent）。
        Assert.False(SessionSurfaceGuards.IsSurfaceEvent(Boundary(0)));

        // 类型在集合里但载荷不是 SurfaceSessionEvent（例如认不出的事件冒用了这个消息类型）→ 不是。
        Assert.False(SessionSurfaceGuards.IsSurfaceEvent(new UnknownSessionEvent(SessionEventTypes.UserMessage, null)
        {
            Seq = new SessionSeq(0),
            Time = 0,
        }));
    }

    [Fact]
    public void AppendAndReplacementGuardsSplitEvidenceByMarker()
    {
        var appended = AppendedUser(0, "a");
        var replacement = User(1, "b", Replace(0, 0), Sources(0));

        Assert.True(SessionSurfaceGuards.IsAppendSurfaceEvent(appended));
        Assert.False(SessionSurfaceGuards.IsReplacementSurfaceEvent(appended));
        Assert.False(SessionSurfaceGuards.IsAppendSurfaceEvent(replacement));
        Assert.True(SessionSurfaceGuards.IsReplacementSurfaceEvent(replacement));

        // log-only 事件两个都不是。
        Assert.False(SessionSurfaceGuards.IsAppendSurfaceEvent(Boundary(0)));
        Assert.False(SessionSurfaceGuards.IsReplacementSurfaceEvent(Boundary(0)));
    }

    [Fact]
    public void TheAssistantMessageHasNoSourceEventSeqsPropertyAtAll()
    {
        // 上游用条件类型 `sourceEventSeqs?: never` 表达这件事；本仓把它落在继承分层上，
        // 于是"给助手消息写 sourceEventSeqs"在编译期就不成立。这条断言钉住那个事实：
        // 哪天有人把 CitingSurfaceSessionEvent 提到 SurfaceSessionEvent 这一层，它会红。
        Assert.Null(typeof(AssistantMessageEvent).GetProperty("SourceEventSeqs"));
        Assert.NotNull(typeof(UserMessageEvent).GetProperty("SourceEventSeqs"));
    }

    [Fact]
    public void DeriveEventMessageProjectsUserAsIsAndEmptyNodesAsNothing()
    {
        var user = AppendedUser(0, "hello");
        Assert.Same(user.Message, SessionSurfaceGuards.DeriveEventMessage(user));

        // 空内容的系统/developer/助手节点仍在表面上，但不产生消息。
        var emptySystem = System(0, string.Empty, SurfaceOp.Append);
        Assert.Null(SessionSurfaceGuards.DeriveEventMessage(emptySystem));

        var emptyAssistant = new AssistantMessageEvent(
            1,
            1,
            Messages.CreateAssistantMessage([], "mock", "mock"),
            [])
        {
            Seq = new SessionSeq(0),
            Time = 0,
            SurfaceOp = SurfaceOp.Append,
        };
        Assert.Null(SessionSurfaceGuards.DeriveEventMessage(emptyAssistant));

        // log-only 事件与认不出的事件都不产生消息。
        Assert.Null(SessionSurfaceGuards.DeriveEventMessage(Boundary(0)));
        Assert.Null(SessionSurfaceGuards.DeriveEventMessage(
            new UnknownSessionEvent("llm/retry", null) { Seq = new SessionSeq(0), Time = 0 }));
    }

    [Fact]
    public void DeriveEventMessagePrefersTheProjectedMessageForThatSeq()
    {
        var user = AppendedUser(0, "original");
        var projected = Messages.CreateUserMessage([new TextBlock("projected")]);
        var map = new Dictionary<SessionSeq, Message> { [new SessionSeq(0)] = projected };

        Assert.Same(projected, SessionSurfaceGuards.DeriveEventMessage(user, map));
        // 不给映射时读的是事件自带的内容——这正是"调用方自己负责对齐前缀"那句话的含义。
        Assert.Same(user.Message, SessionSurfaceGuards.DeriveEventMessage(user));
    }

    [Fact]
    public void FoldAcceptsAbsentOrValidReferencesAndCompleteCoverage()
    {
        var events = new SessionEvent[]
        {
            AppendedUser(0, "a"),
            AppendedUser(1, "b"),
            User(2, "summary", Replace(0, 1), Sources(0, 1)),
        };

        var folded = SurfaceFolding.Fold(events);

        Assert.Equal(Nodes(2), folded.Nodes);
        Assert.Single(folded.Replacements);
        Assert.Equal(Nodes(0, 1), folded.Replacements[0].ShadowedSeqs);
    }

    [Fact]
    public void FoldRejectsANonSurfaceEventCarryingASurfaceMarker()
    {
        // 上游这一条叫 "rejects surfaceOp on a non-surface event"。本仓能造出这个形状的
        // 唯一办法是派生一个 type 不在集合里的 SurfaceSessionEvent（JSON 读取器会用同样的判据）。
        var malformed = new BoundaryWithSurfaceOp
        {
            Seq = new SessionSeq(0),
            Time = 0,
            SurfaceOp = SurfaceOp.Append,
        };

        var error = Assert.Throws<InvalidOperationException>(() => SurfaceFolding.Fold([malformed]));
        Assert.Contains("not surface-eligible and cannot carry surfaceOp", error.Message);
    }

    [Fact]
    public void FoldRejectsASurfaceEligibleEventWithoutAMarker()
    {
        var malformed = new UnknownSessionEvent("user/message", null)
        {
            Seq = new SessionSeq(0),
            Time = 0,
        };

        var error = Assert.Throws<InvalidOperationException>(() => SurfaceFolding.Fold([malformed]));
        Assert.Contains("surface-eligible and requires a surfaceOp marker", error.Message);
    }

    [Fact]
    public void FoldRejectsAnEmptySourceEventList()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => SurfaceFolding.Fold([User(0, "a", SurfaceOp.Append, [])]));

        Assert.Contains("sourceEventSeqs must not be empty", error.Message);
    }

    [Fact]
    public void FoldRejectsDuplicateSourceEventReferences()
    {
        var events = new SessionEvent[]
        {
            AppendedUser(0, "a"),
            User(1, "b", SurfaceOp.Append, Sources(0, 0)),
        };

        var error = Assert.Throws<InvalidOperationException>(() => SurfaceFolding.Fold(events));
        Assert.Contains("sourceEventSeqs must not contain duplicates", error.Message);
    }

    [Fact]
    public void FoldRejectsASelfReference()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => SurfaceFolding.Fold([User(0, "a", SurfaceOp.Append, Sources(0))]));

        Assert.Contains("sourceEventSeqs must reference earlier events: 0 >= current seq 0", error.Message);
    }

    [Fact]
    public void FoldRejectsANonContiguousEventSeq()
    {
        var events = new SessionEvent[]
        {
            AppendedUser(0, "a"),
            User(2, "b", SurfaceOp.Append, Sources(1)),
        };

        var error = Assert.Throws<InvalidOperationException>(() => SurfaceFolding.Fold(events));
        Assert.Contains("session event seq 2 is not contiguous; expected 1", error.Message);
    }

    [Fact]
    public void FoldRejectsIncompleteReplacementCoverage()
    {
        var events = new SessionEvent[]
        {
            AppendedUser(0, "a"),
            AppendedUser(1, "b"),
            User(2, "summary", Replace(0, 1), Sources(0)),
        };

        var error = Assert.Throws<InvalidOperationException>(() => SurfaceFolding.Fold(events));
        Assert.Contains("missing 1", error.Message);
    }

    [Fact]
    public void FoldRejectsAReplacementThatCoversTheCurrentEventItself()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => SurfaceFolding.Fold([User(0, "a", Replace(0, 0), Sources(0))]));

        Assert.Contains("surface replace at seq 0: startSeq and endSeq must reference earlier events", error.Message);
    }

    [Fact]
    public void FoldRejectsAToolResultReplacementSpanningMultipleNodes()
    {
        var events = new SessionEvent[]
        {
            AppendedUser(0, "a"),
            AppendedUser(1, "b"),
            Result(2, "rewrite", Replace(0, 1), Sources(0, 1)),
        };

        var error = Assert.Throws<InvalidOperationException>(() => SurfaceFolding.Fold(events));
        Assert.Contains("must rewrite exactly one current node", error.Message);
    }

    [Fact]
    public void FoldRejectsAToolResultReplacementTargetingAnotherNodeKind()
    {
        var events = new SessionEvent[]
        {
            AppendedUser(0, "a"),
            Result(1, "rewrite", Replace(0, 0), Sources(0)),
        };

        var error = Assert.Throws<InvalidOperationException>(() => SurfaceFolding.Fold(events));
        Assert.Contains("must target a current tool/result", error.Message);
    }

    [Fact]
    public void FoldRejectsAToolResultReplacementThatChangesTheCallId()
    {
        var events = new SessionEvent[]
        {
            Result(0, "original", SurfaceOp.Append),
            Result(1, "changed", Replace(0, 0), Sources(0), messageId: "m0"),
        };

        var error = Assert.Throws<InvalidOperationException>(() => SurfaceFolding.Fold(events));
        Assert.Contains("may change only content", error.Message);
    }

    [Fact]
    public void FoldRejectsAToolResultReplacementThatChangesIsError()
    {
        var events = new SessionEvent[]
        {
            Result(0, "c", SurfaceOp.Append),
            Result(1, "c", Replace(0, 0), Sources(0), isError: true, messageId: "m0"),
        };

        var error = Assert.Throws<InvalidOperationException>(() => SurfaceFolding.Fold(events));
        Assert.Contains("may change only content", error.Message);
    }

    [Fact]
    public void ToolResultRestComparisonWalksArraysAndKeySetsStructurally()
    {
        // 结构相同、引用不同的数组要判"相等"（一次正当的重写：内容换了，别的没换）。
        Assert.NotNull(SurfaceFolding.Fold(new SessionEvent[]
        {
            Result(0, "c", SurfaceOp.Append, meta: Tags("a")),
            Result(1, "c", Replace(0, 0), Sources(0), meta: Tags("a"), messageId: "m0"),
        }));

        // 同长度但元素漂了 → 拒。
        Assert.Contains("may change only content", Assert.Throws<InvalidOperationException>(
            () => SurfaceFolding.Fold(new SessionEvent[]
            {
                Result(0, "c", SurfaceOp.Append, meta: TagList("a")),
                Result(1, "c", Replace(0, 0), Sources(0), meta: TagList("b"), messageId: "m0"),
            })).Message);

        // 一边是数组、一边不是 → 拒。
        Assert.Contains("may change only content", Assert.Throws<InvalidOperationException>(
            () => SurfaceFolding.Fold(new SessionEvent[]
            {
                Result(0, "c", SurfaceOp.Append, meta: TagList("a")),
                Result(1, "c", Replace(0, 0), Sources(0), meta: Tags("a"), messageId: "m0"),
            })).Message);

        // 键数相同、键名不同 → 拒。
        Assert.Contains("may change only content", Assert.Throws<InvalidOperationException>(
            () => SurfaceFolding.Fold(new SessionEvent[]
            {
                Result(0, "c", SurfaceOp.Append, meta: Meta(("left", 1))),
                Result(1, "c", Replace(0, 0), Sources(0), meta: Meta(("right", 1)), messageId: "m0"),
            })).Message);

        // 键数不同 → 拒（这就是上游 `Object.keys(a).length !== Object.keys(b).length` 那一句）。
        Assert.Contains("may change only content", Assert.Throws<InvalidOperationException>(
            () => SurfaceFolding.Fold(new SessionEvent[]
            {
                Result(0, "c", SurfaceOp.Append, meta: Meta(("one", 1))),
                Result(1, "c", Replace(0, 0), Sources(0), meta: Meta(("one", 1), ("two", 2)), messageId: "m0"),
            })).Message);
    }

    [Fact]
    public void FoldRejectsRewritesOfTheSystemHeadExceptByASystemMessageOverExactlyThatNode()
    {
        var replaced = SurfaceFolding.Fold(new SessionEvent[]
        {
            System(0, "v1", SurfaceOp.Append),
            AppendedUser(1),
            System(2, "v2", Replace(0, 0), Sources(0)),
        });
        Assert.Equal(Nodes(2, 1), replaced.Nodes);

        // 换成用户消息、但覆盖了节点 0 → 拒。
        Assert.Contains("node 0 holds the system prompt", Assert.Throws<InvalidOperationException>(
            () => SurfaceFolding.Fold(new SessionEvent[]
            {
                System(0, "v1", SurfaceOp.Append),
                AppendedUser(1),
                User(2, "x", Replace(0, 1), Sources(0, 1)),
            })).Message);

        // 换成系统消息、但覆盖两节点 → 也拒（保护的本意只是"换掉这段提示词本身"）。
        Assert.Contains("node 0 holds the system prompt", Assert.Throws<InvalidOperationException>(
            () => SurfaceFolding.Fold(new SessionEvent[]
            {
                System(0, "v1", SurfaceOp.Append),
                AppendedUser(1),
                System(2, "v2", Replace(0, 1), Sources(0, 1)),
            })).Message);
    }

    [Fact]
    public void FoldLeavesLaterSystemNodesAndANonSystemHeadUnprotected()
    {
        var later = SurfaceFolding.Fold(new SessionEvent[]
        {
            System(0, "v1", SurfaceOp.Append),
            AppendedUser(1),
            System(2, "v2", SurfaceOp.Append),
            AppendedUser(3),
            User(4, "compacted", Replace(1, 3), Sources(1, 2, 3)),
        });
        Assert.Equal(Nodes(0, 4), later.Nodes);

        var plainHead = SurfaceFolding.Fold(new SessionEvent[]
        {
            AppendedUser(0, "a"),
            AppendedUser(1, "b"),
            User(2, "summary", Replace(0, 1), Sources(0, 1)),
        });
        Assert.Equal(Nodes(2), plainHead.Nodes);
    }

    [Fact]
    public void FoldSplicesOnlyTheDeclaredRangeAndKeepsSurroundingOrder()
    {
        var ranged = SurfaceFolding.Fold(new SessionEvent[]
        {
            AppendedUser(0, "a"),
            AppendedUser(1, "b"),
            AppendedUser(2, "c"),
            User(3, "summary", Replace(0, 1), Sources(0, 1)),
        });
        Assert.Equal(Nodes(3, 2), ranged.Nodes);

        var single = SurfaceFolding.Fold(new SessionEvent[]
        {
            AppendedUser(0, "a"),
            AppendedUser(1, "b"),
            User(2, "x", Replace(1, 1), Sources(1)),
        });
        Assert.Equal(Nodes(0, 2), single.Nodes);

        var middle = SurfaceFolding.Fold(new SessionEvent[]
        {
            AppendedUser(0, "a"),
            AppendedUser(1, "b"),
            AppendedUser(2, "c"),
            User(3, "x", Replace(1, 1), Sources(1)),
        });
        Assert.Equal(Nodes(0, 3, 2), middle.Nodes);
    }

    [Fact]
    public void FoldReportsWhichEndOfAReplacementRangeIsMissing()
    {
        var events = new SessionEvent[]
        {
            AppendedUser(0, "a"),
            Boundary(1),
            User(2, "x", Replace(1, 0), Sources(0)),
        };
        Assert.Contains("surface replace: start seq 1 not found in surface",
            Assert.Throws<InvalidOperationException>(() => SurfaceFolding.Fold(events)).Message);

        Assert.Contains("surface replace: end seq 1 not found in surface",
            Assert.Throws<InvalidOperationException>(() => SurfaceFolding.Fold(new SessionEvent[]
            {
                AppendedUser(0, "a"),
                Boundary(1),
                User(2, "x", Replace(0, 1), Sources(0)),
            })).Message);

        Assert.Contains("start seq 1 (index 1) is after end seq 0 (index 0)",
            Assert.Throws<InvalidOperationException>(() => SurfaceFolding.Fold(new SessionEvent[]
            {
                AppendedUser(0, "a"),
                AppendedUser(1, "b"),
                User(2, "x", Replace(1, 0), Sources(1, 0)),
            })).Message);
    }

    [Fact]
    public void FoldReturnsDetachedNodesAndReplacementHistory()
    {
        var events = new SessionEvent[]
        {
            AppendedUser(0, "a"),
            AppendedUser(1, "b"),
            User(2, "summary", Replace(0, 0), Sources(0)),
            User(3, "summary 2", Replace(2, 1), Sources(2, 1)),
        };

        var first = SurfaceFolding.Fold(events);
        Assert.Equal(Nodes(3), first.Nodes);
        Assert.Equal(2, first.Replacements.Count);
        Assert.Equal(Nodes(0), first.Replacements[0].ShadowedSeqs);
        Assert.Equal(Nodes(2, 1), first.Replacements[1].ShadowedSeqs);

        // 折叠结果的两处列表都是新对象：改它们不该影响下一次折叠。
        var nodes = Assert.IsType<SessionSeq[]>(first.Nodes);
        nodes[0] = new SessionSeq(99);
        var shadowed = Assert.IsAssignableFrom<IList<SessionSeq>>(first.Replacements[0].ShadowedSeqs);
        shadowed[0] = new SessionSeq(99);

        var second = SurfaceFolding.Fold(events);
        Assert.Equal(Nodes(3), second.Nodes);
        Assert.Equal(Nodes(0), second.Replacements[0].ShadowedSeqs);
    }

    [Fact]
    public void FoldRequiresADefinitionForEveryProjectionOwnedEvent()
    {
        var events = new SessionEvent[]
        {
            AppendedUser(0, "a"),
            new UnknownSessionEvent(KnownTypes.ImageOffload, null) { Seq = new SessionSeq(1), Time = 1 },
        };

        var error = Assert.Throws<InvalidOperationException>(() => SurfaceFolding.Fold(events));
        Assert.Contains("requires a message projection", error.Message);
        Assert.Contains(KnownTypes.ImageOffload, error.Message);
    }

    [Fact]
    public void FoldAppliesAProjectionAndKeepsTheMessageIdentity()
    {
        // 身份要显式给：`CreateUserMessage` 生成的是随机 UUID，拿它断言"身份没变"等于没断言。
        var events = new SessionEvent[]
        {
            new UserMessageEvent(new UserMessage(new MessageId("m0"), [new TextBlock("a")], UserMessageSource.Instance))
            {
                Seq = new SessionSeq(0),
                Time = 0,
                SurfaceOp = SurfaceOp.Append,
            },
            new UnknownSessionEvent(KnownTypes.ImageOffload, null) { Seq = new SessionSeq(1), Time = 1 },
        };

        var projection = new RewriteLastNodeProjection(KnownTypes.ImageOffload, "[offloaded]");
        var folded = SurfaceFolding.Fold(events, [projection]);

        Assert.Equal(Nodes(0), folded.Nodes);
        Assert.Single(folded.ProjectedMessages);
        var rewritten = Assert.IsType<UserMessage>(folded.ProjectedMessages[new SessionSeq(0)]);
        Assert.Equal("[offloaded]", Assert.IsType<TextBlock>(rewritten.Content[0]).Text);
        // 身份不变——改写的是内容，不是"换了一条消息"。
        Assert.Equal("m0", rewritten.Id.Value);

        var derived = SessionSurfaceGuards.DeriveEventMessage(events[0], folded.ProjectedMessages);
        Assert.Same(rewritten, derived);
    }

    private static Dictionary<string, object?> Tags(string text) =>
        new(StringComparer.Ordinal) { ["tags"] = text };

    private static Dictionary<string, object?> TagList(string text) =>
        new(StringComparer.Ordinal)
        {
            ["tags"] = new List<object?> { text, new Dictionary<string, object?>(StringComparer.Ordinal) { ["n"] = 1 } },
        };

    private static Dictionary<string, object?> Meta(params (string Key, int Value)[] entries)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entries)
        {
            map[key] = value;
        }

        return map;
    }

    /// <summary>一个"type 不在五种里、却带着表面标记"的事件；只有 JSON 读取器与测试能造出来。</summary>
    private sealed record BoundaryWithSurfaceOp : SurfaceSessionEvent
    {
        public override string Type => SessionEventTypes.TurnStart;
    }

    /// <summary>把表面上最后一个节点的消息内容换掉，并保留它的身份。</summary>
    private sealed class RewriteLastNodeProjection(string type, string replacement) : ISessionMessageProjection
    {
        public string Type => type;

        public IReadOnlyDictionary<SessionSeq, Message> Project(
            SessionEvent evt,
            SessionMessageProjectionContext context)
        {
            var target = context.Nodes[^1];
            var index = (int)(target.Value - context.BaseSeq.Value);
            var message = (context.Messages.TryGetValue(target, out var current)
                    ? current
                    : SessionSurfaceGuards.DeriveEventMessage(context.Events[index]))
                ?? throw new InvalidOperationException("projection has no message to rewrite");

            return new Dictionary<SessionSeq, Message>
            {
                [target] = new UserMessage(message.Id, [new TextBlock(replacement)], UserMessageSource.Instance),
            };
        }
    }

    private static class KnownTypes
    {
        internal const string ImageOffload = "image/offload";
    }
}
