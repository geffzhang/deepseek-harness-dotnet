namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>事件联合：14 种核心事件、表面分层、以及两个判别联合的取值集合。</summary>
/// <remarks>
/// <para>
/// 上游用条件类型保证的两件事在这里落成了继承结构，所以一部分"测试"变成了编译期事实
/// （例如"助手消息不能引用源事件"）。这里只钉**运行期能观察到**的部分：
/// 判别字段的字符串、默认值的方向、以及两个封闭联合的成员集合。
/// </para>
/// <para>
/// 上游对应文件是 <c>types.ts</c>（没有专门的事件联合 spec，它被
/// <c>session.spec.ts</c> 与 <c>canonical-envelopes.spec.ts</c> 间接覆盖）。
/// 所以这一组测试是**本仓补的**，判据取自 <c>types.ts</c> 的接口声明本身。
/// </para>
/// </remarks>
public sealed class SessionEventUnionTests
{
    private static LlmCallConfig Config(string model = "m") =>
        new() { Provider = "mock", Model = model };

    private static EpochHeader Header(params string[] tools) => new()
    {
        Config = Config(),
        Tools = tools.Length == 0
            ? null
            : [.. tools.Select(name => new ToolSchema(name, "d", new Dictionary<string, object?>(StringComparer.Ordinal)))],
    };

    /// <summary>
    /// 每种事件各一个。<c>Seq</c>/<c>Time</c> 全用 0：这一组断言只看判别字段与分层，
    /// 序号与时刻由 <c>SessionRepairTests</c> 单独钉（那里才是它们的意义所在）。
    /// </summary>
    private static SessionEvent[] OneOfEach() =>
    [
        new TurnStartEvent(1) { Seq = new SessionSeq(0), Time = 0 },
        new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = new SessionSeq(0), Time = 0 },
        new StepStartEvent(1, 1) { Seq = new SessionSeq(0), Time = 0 },
        new StepEndEvent(1, 1) { Seq = new SessionSeq(0), Time = 0 },
        new UserMessageEvent(Messages.CreateUserMessage([new TextBlock("hi")]))
        {
            Seq = new SessionSeq(0),
            Time = 0,
            SurfaceOp = SurfaceOp.Append,
        },
        new DeveloperMessageEvent(1, 1, Messages.CreateDeveloperMessage([new ToolAdditionBlock("a")]))
        {
            Seq = new SessionSeq(0),
            Time = 0,
            SurfaceOp = SurfaceOp.Append,
        },
        new SystemMessageEvent(1, 1, Messages.CreateSystemMessage("sys"))
        {
            Seq = new SessionSeq(0),
            Time = 0,
            SurfaceOp = SurfaceOp.Append,
        },
        new AssistantMessageEvent(1, 1, Messages.CreateAssistantMessage([new TextBlock("ok")], "mock", "m"), [])
        {
            Seq = new SessionSeq(0),
            Time = 0,
            SurfaceOp = SurfaceOp.Append,
        },
        new AssistantAttemptEvent(1, 1, []) { Seq = new SessionSeq(0), Time = 0 },
        new ToolCallEvent(1, 1, new ToolCallId("call-1"), "a", "{}") { Seq = new SessionSeq(0), Time = 0 },
        new ToolResultEvent(
            1,
            1,
            Messages.CreateToolResultMessage(new ToolCallId("call-1"), [new TextBlock("ok")], isError: false))
        {
            Seq = new SessionSeq(0),
            Time = 0,
            SurfaceOp = SurfaceOp.Append,
        },
        new RequestHeaderEvent(Header(), RequestHeaderReason.Initial) { Seq = new SessionSeq(0), Time = 0 },
        new RequestContextEvent(new RequestContext("mock", "m")) { Seq = new SessionSeq(0), Time = 0 },
        new SessionEndSeedEvent() { Seq = new SessionSeq(0), Time = 0 },
    ];

    [Fact]
    public void EveryCoreEventCarriesItsWireType()
    {
        Assert.Equal(
            [
                "turn/start",
                "turn/end",
                "step/start",
                "step/end",
                "user/message",
                "developer/message",
                "system/message",
                "assistant/message",
                "assistant/attempt",
                "tool/call",
                "tool/result",
                "request/header",
                "request/context",
                "session/end-seed",
            ],
            OneOfEach().Select(entry => entry.Type));
    }

    /// <summary>14 种核心事件全部在词表里——否则本仓会拒绝读自己刚写的日志。</summary>
    [Fact]
    public void EveryCoreEventTypeIsInTheKnownVocabulary()
    {
        foreach (var entry in OneOfEach())
        {
            Assert.Contains(entry.Type, KnownSessionEventTypes.All);
        }
    }

    /// <summary>五种消息类事件与九种日志类事件，判据是它们是否携带表面操作。</summary>
    [Fact]
    public void ExactlyFiveEventTypesAreSurfaceEvents()
    {
        var surface = OneOfEach().OfType<SurfaceSessionEvent>().Select(entry => entry.Type).ToArray();

        Assert.Equal(
            ["user/message", "developer/message", "system/message", "assistant/message", "tool/result"],
            surface);
    }

    /// <summary>四种可引用源事件的表面事件 + 助手消息不引用，所以 citing 层只有四个。</summary>
    [Fact]
    public void FourSurfaceEventTypesCiteEarlierSources()
    {
        var citing = OneOfEach().OfType<CitingSurfaceSessionEvent>().Select(entry => entry.Type).ToArray();

        Assert.Equal(["user/message", "developer/message", "system/message", "tool/result"], citing);
    }

    /// <summary>
    /// <c>ignorable</c> 默认缺席（也就是 <see langword="false"/>）。
    /// 方向反过来会让"忘了标"变成静默跳过，而不是过度拒绝。
    /// </summary>
    [Fact]
    public void IgnorableDefaultsToFalse()
    {
        Assert.All(OneOfEach(), entry => Assert.False(entry.Ignorable));
    }

    /// <summary>本仓不认识的事件类型原样透传判别字段，并由 <see cref="SessionEvent.Ignorable"/> 决定能否跳过。</summary>
    [Fact]
    public void UnknownEventPassesItsTypeThrough()
    {
        var retry = new UnknownSessionEvent("llm/retry") { Seq = new SessionSeq(7), Time = 1 };

        Assert.Equal("llm/retry", retry.Type);
        Assert.Contains(retry.Type, KnownSessionEventTypes.All);
        Assert.False(retry.Ignorable);

        var future = new UnknownSessionEvent("brand-new/thing") { Seq = new SessionSeq(8), Time = 1 };
        Assert.DoesNotContain(future.Type, KnownSessionEventTypes.All);
    }

    /// <summary><c>SurfaceOp</c> 只有两态，<c>default</c> 就是 append。</summary>
    [Fact]
    public void SurfaceOpAppendIsTheDefault()
    {
        Assert.False(default(SurfaceOp).IsReplace);
        Assert.Equal(SurfaceOp.Append, default(SurfaceOp));
    }

    [Fact]
    public void SurfaceOpReplaceKeepsBothEnds()
    {
        var op = SurfaceOp.Replace(new SessionSeq(3), new SessionSeq(9));

        Assert.True(op.IsReplace);
        Assert.Equal(new SessionSeq(3), op.StartSeq);
        Assert.Equal(new SessionSeq(9), op.EndSeq);
        Assert.NotEqual(SurfaceOp.Append, op);
    }

    /// <summary>单节点替换是合法的：两端相同。<c>surface</c> 层才检查"两端必须已存在"。</summary>
    [Fact]
    public void SurfaceOpReplaceOfASingleNodeIsAllowed()
    {
        var op = SurfaceOp.Replace(new SessionSeq(4), new SessionSeq(4));

        Assert.True(op.IsReplace);
        Assert.Equal(op.StartSeq, op.EndSeq);
    }

    /// <summary>七个回合结束原因，判别值互不相同（防复制粘贴漏改）。</summary>
    [Fact]
    public void TurnEndReasonsCarryDistinctKinds()
    {
        TurnEndReason[] reasons =
        [
            new CompletedTurnEnd(),
            new AbortedTurnEnd(new UserAgentCancel()),
            new BlockedTurnEnd(),
            new ErrorTurnEnd(new LlmFailure("boom", "UNKNOWN")),
            new MaxTokensTurnEnd(),
            new InterruptedTurnEnd(),
            new ForkedTurnEnd(),
        ];

        Assert.Equal(
            ["completed", "aborted", "blocked", "error", "max-tokens", "interrupted", "forked"],
            reasons.Select(reason => reason.Kind));
        Assert.Equal(7, reasons.Select(reason => reason.Kind).Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>取消原因五种，含导入旧日志用的 <c>legacy</c>。</summary>
    [Fact]
    public void CancelCausesCarryDistinctKinds()
    {
        AgentCancelCause[] causes =
        [
            new UserAgentCancel(),
            new ParentAgentCancel(),
            new HookAgentCancel("policy"),
            new DisposedAgentCancel(),
            new LegacyAgentCancel(),
        ];

        Assert.Equal(
            ["user", "parent", "hook", "disposed", "legacy"],
            causes.Select(cause => cause.Kind));
    }

    /// <summary>钩子取消带着它的理由；理由进日志，所以必须能原样取回。</summary>
    [Fact]
    public void HookCancelKeepsItsReason()
    {
        var reason = new AbortedTurnEnd(new HookAgentCancel("denied by policy"));

        var hook = Assert.IsType<HookAgentCancel>(reason.Reason);
        Assert.Equal("denied by policy", hook.Reason);
    }

    /// <summary><c>version</c> 是只读计算属性，写不出别的值。</summary>
    [Fact]
    public void SessionHeaderAlwaysReportsTheCurrentFormatVersion()
    {
        var header = new SessionHeader
        {
            Id = new SessionId("s1"),
            CreatedAt = 1_700_000_000_000,
            IsSeeded = false,
        };

        Assert.Equal(4, header.Version);
        Assert.Equal(SessionFormats.Version, header.Version);
    }

    /// <summary>
    /// <c>user/message</c> 的载荷就是消息本身，而 <c>developer/message</c> 与
    /// <c>system/message</c> 包了一层 <c>{ turn, step, message }</c>。
    /// 上游这两类形状不一样；统一成一种会得到一份读不回来的日志。
    /// </summary>
    [Fact]
    public void UserMessageWrapsOnlyTheMessageWhileDeveloperAndSystemAddTurnAndStep()
    {
        var user = new UserMessageEvent(Messages.CreateUserMessage([new TextBlock("hi")]))
        {
            SurfaceOp = SurfaceOp.Append,
            Seq = new SessionSeq(0),
            Time = 0,
        };
        var developer = new DeveloperMessageEvent(2, 3, Messages.CreateDeveloperMessage([]))
        {
            SurfaceOp = SurfaceOp.Append,
            Seq = new SessionSeq(1),
            Time = 0,
        };

        Assert.Equal("hi", Assert.IsType<TextBlock>(user.Message.Content[0]).Text);
        Assert.Equal(2, developer.Turn);
        Assert.Equal(3, developer.Step);
        Assert.Null(developer.HeaderSeq);
    }

    /// <summary><c>tool/result</c> 的 <c>error</c> 与 <c>meta</c> 都可缺席；配一对存在时能原样取回。</summary>
    [Fact]
    public void ToolResultCarriesOptionalErrorAndMeta()
    {
        var message = Messages.CreateToolResultMessage(
            new ToolCallId("call-1"),
            [new TextBlock("boom")],
            isError: true);
        var entry = new ToolResultEvent(1, 1, message, new ToolResultError("Boom", "BOOM", "why"), "meta")
        {
            SurfaceOp = SurfaceOp.Append,
            Seq = new SessionSeq(0),
            Time = 0,
        };

        Assert.Equal("BOOM", entry.Error!.Code);
        Assert.Equal("why", entry.Error.Reason);
        Assert.Equal("meta", entry.Meta);
    }
}
