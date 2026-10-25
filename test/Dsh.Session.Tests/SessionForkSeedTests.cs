namespace Dsh.Session.Tests;

using Dsh.Ai;

/// <summary>fork 种子构造，以及"在一个未闭合的回合里切开"的六种形状。</summary>
/// <remarks>
/// 上游 <c>fork.spec.ts</c> 472 行。整组的 <c>describe('SessionStore.fork')</c>（61–256）
/// 与"边界拒绝"那一半（181–256）需要存储，归 B3.1e；本文件覆盖的是
/// <c>buildForkSeed</c> 自己决定的那部分，也就是上游 257–472 行那三组：
/// <c>fork boundaries inside an open turn</c>、
/// <c>… around a surface replacement</c>、以及"失败尝试不进派生历史"。
/// </remarks>
public sealed class SessionForkSeedTests
{
    private static SessionId Sid(string value) => new(value);

    private static SessionSeq S(int value) => new(value);

    private static UserMessageEvent UserMessage(string text) =>
        new(Messages.CreateUserMessage([new TextBlock(text)])) { SurfaceOp = SurfaceOp.Append };

    private static AssistantMessageEvent AssistantMessage(string text) =>
        new(1, 1, Messages.CreateAssistantMessage([new TextBlock(text)], "mock", "mock"), [])
        { SurfaceOp = SurfaceOp.Append };

    /// <summary>按 fork 的真实调用链造一个子会话：切种子 → 带继承前缀长度构造。</summary>
    private static Session Fork(Session parent, int boundary)
    {
        var seed = SessionForkSeed.Build(parent.SnapshotEvents(), S(boundary));
        return Session.Create(
            Sid("child"),
            seed,
            new SessionHeader
            {
                Id = Sid("child"),
                CreatedAt = 1,
                IsSeeded = true,
                ParentSession = parent.Id,
            },
            new SessionLogOffset(boundary + 1));
    }

    [Fact]
    public void Build_CopiesThePrefixInclusively_AndMarksTheCut()
    {
        var parent = Session.Create(Sid("p"));
        var first = parent.Append(new TurnStartEvent(1));
        var second = parent.Append(new TurnEndEvent(1, new CompletedTurnEnd()));

        // 边界取日志末尾：前缀本身就是闭合的，于是只有"前缀 + 标记"，没有合成关闭事件。
        // （边界取 0 会让前缀里留一个开着回合，那会多出合成事件——见下一条用例。）
        var seed = SessionForkSeed.Build(parent.SnapshotEvents(), S(1));

        Assert.Equal(3, seed.Count);
        Assert.Same(first, seed[0]);
        Assert.Same(second, seed[1]);
        var marker = Assert.IsType<SessionEndSeedEvent>(seed[2]);
        Assert.True(marker.Inherited);
        Assert.Equal(2, marker.Seq.Value);
        // 时刻复用边界那条，不自造。
        Assert.Equal(second.Time, marker.Time);
    }

    [Fact]
    public void Build_ClosesAnEmptyOpenTurn_OutsideTheInheritedPrefix()
    {
        var parent = Session.Create(Sid("open-turn"));
        parent.Append(new TurnStartEvent(1));

        var seed = SessionForkSeed.Build(parent.SnapshotEvents(), S(0));

        Assert.Equal(3, seed.Count);
        Assert.IsType<TurnStartEvent>(seed[0]);
        Assert.IsType<SessionEndSeedEvent>(seed[1]);
        var end = Assert.IsType<TurnEndEvent>(seed[2]);
        Assert.Equal(1, end.Turn);
        Assert.IsType<ForkedTurnEnd>(end.Reason);

        // 继承前缀只有 1 条——合成事件不算，所以子会话的 OwnEvents 是标记 + 关闭事件。
        var child = Fork(parent, 0);
        Assert.Equal(1, child.InheritedEventCount.Value);
        Assert.Equal(2, child.OwnEvents().Count);
    }

    [Fact]
    public void Build_ClosesOnlyTheTurn_WhenTheCutLandsOnAClosedStepBoundary()
    {
        var parent = Session.Create(Sid("closed-step"));
        parent.Append(new TurnStartEvent(1));
        parent.Append(new StepStartEvent(1, 1));
        parent.Append(new StepEndEvent(1, 1));

        var seed = SessionForkSeed.Build(parent.SnapshotEvents(), S(2));

        // 标记 + 只关回合（步已经关了，不再补 step/end）。
        Assert.Equal(5, seed.Count);
        Assert.IsType<StepEndEvent>(seed[2]);
        Assert.IsType<SessionEndSeedEvent>(seed[3]);
        var end = Assert.IsType<TurnEndEvent>(seed[4]);
        Assert.IsType<ForkedTurnEnd>(end.Reason);
    }

    [Fact]
    public void Build_AnswersARequestedCallThatWasCutBeforeItsToolCallEvent()
    {
        var parent = Session.Create(Sid("call-cut"));
        parent.Append(new TurnStartEvent(1));
        parent.Append(new StepStartEvent(1, 1));
        parent.Append(new AssistantMessageEvent(
            1,
            1,
            Messages.CreateAssistantMessage(
                [new ToolCallBlock(new ToolCallId("c1"), "echo", "{}")],
                "mock",
                "mock"),
            []) { SurfaceOp = SurfaceOp.Append });

        var seed = SessionForkSeed.Build(parent.SnapshotEvents(), S(2));

        // 助手声明了调用、还没写出 tool/call 事件 → 合成一条"未开始"的错误结果，
        // 然后按"先结果、再 step/end、最后 turn/end"的顺序关掉。
        Assert.Equal(7, seed.Count);
        Assert.IsType<SessionEndSeedEvent>(seed[3]);
        var result = Assert.IsType<ToolResultEvent>(seed[4]);
        Assert.Equal(SessionRecoveryCodes.ToolNotStarted, result.Error!.Code);
        Assert.True(result.Message.IsError);
        Assert.IsType<StepEndEvent>(seed[5]);
        Assert.IsType<ForkedTurnEnd>(Assert.IsType<TurnEndEvent>(seed[6]).Reason);
    }

    [Fact]
    public void Build_AnswersADispatchedCallWithAnUnknownOutcome()
    {
        var parent = Session.Create(Sid("dispatched"));
        parent.Append(new TurnStartEvent(1));
        parent.Append(new StepStartEvent(1, 1));
        parent.Append(new AssistantMessageEvent(
            1,
            1,
            Messages.CreateAssistantMessage(
                [new ToolCallBlock(new ToolCallId("c1"), "echo", "{}")],
                "mock",
                "mock"),
            []) { SurfaceOp = SurfaceOp.Append });
        parent.Append(new ToolCallEvent(1, 1, new ToolCallId("c1"), "echo", "{}"));

        var seed = SessionForkSeed.Build(parent.SnapshotEvents(), S(3));

        // tool/call 事件在，结果不在 → "结果未知"，措辞与"未开始"不同。
        Assert.Equal(8, seed.Count);
        Assert.IsType<SessionEndSeedEvent>(seed[4]);
        var result = Assert.IsType<ToolResultEvent>(seed[5]);
        Assert.Equal(SessionRecoveryCodes.ToolOutcomeUnknown, result.Error!.Code);
        Assert.IsType<StepEndEvent>(seed[6]);
        Assert.IsType<ForkedTurnEnd>(Assert.IsType<TurnEndEvent>(seed[7]).Reason);
    }

    [Fact]
    public void Build_LeavesAClosedTurnUntouched()
    {
        var parent = Session.Create(Sid("closed"));
        parent.Append(new TurnStartEvent(1));
        parent.Append(new StepStartEvent(1, 1));
        parent.Append(new StepEndEvent(1, 1));
        parent.Append(new TurnEndEvent(1, new MaxTokensTurnEnd()));

        var seed = SessionForkSeed.Build(parent.SnapshotEvents(), S(3));

        Assert.Equal(5, seed.Count);
        Assert.IsType<SessionEndSeedEvent>(seed[4]);
        Assert.Empty(SessionRepair.OpenTurnClosers(seed, OpenTurnCloseCause.Forked));
    }

    [Fact]
    public void Build_LeavesAFailedAttemptOutOfTheDerivedHistory()
    {
        var parent = Session.Create(Sid("failed-attempt"));
        parent.Append(new TurnStartEvent(1));
        parent.Append(new StepStartEvent(1, 1));
        parent.Append(new AssistantAttemptEvent(1, 1, []));

        var child = Fork(parent, 2);

        Assert.Empty(child.DeriveMessages());
        Assert.IsType<ForkedTurnEnd>(Assert.IsType<TurnEndEvent>(child.SnapshotEvents()[^1]).Reason);
    }

    [Fact]
    public void Build_DerivesTheOriginalMessage_WhenTheCutLandsBeforeTheReplacement()
    {
        var parent = Session.Create(Sid("before-replace"));
        parent.Append(UserMessage("a"));
        parent.Append(UserMessage("b"));
        parent.Append(new UserMessageEvent(Messages.CreateUserMessage([new TextBlock("ab")]))
        {
            SurfaceOp = SurfaceOp.Replace(S(0), S(1)),
            SourceEventSeqs = [S(0), S(1)],
        });

        var child = Fork(parent, 0);

        var message = Assert.IsType<UserMessage>(Assert.Single(child.DeriveMessages()));
        Assert.Equal("a", Assert.IsType<TextBlock>(message.Content[0]).Text);
    }

    [Fact]
    public void Build_DerivesTheCompactedSurface_WhenTheCutLandsAfterTheReplacement()
    {
        var parent = Session.Create(Sid("after-replace"));
        parent.Append(UserMessage("a"));
        parent.Append(UserMessage("b"));
        parent.Append(new UserMessageEvent(Messages.CreateUserMessage([new TextBlock("ab")]))
        {
            SurfaceOp = SurfaceOp.Replace(S(0), S(1)),
            SourceEventSeqs = [S(0), S(1)],
        });

        var child = Fork(parent, 2);

        var message = Assert.IsType<UserMessage>(Assert.Single(child.DeriveMessages()));
        Assert.Equal("ab", Assert.IsType<TextBlock>(message.Content[0]).Text);
    }

    [Fact]
    public void Build_RejectsABoundaryBeyondTheLog()
    {
        var parent = Session.Create(Sid("bound"));
        parent.Append(new TurnStartEvent(1));

        var error = Assert.Throws<ArgumentOutOfRangeException>(
            () => SessionForkSeed.Build(parent.SnapshotEvents(), S(1)));

        Assert.Contains("does not exist", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_RejectsAnIndexWhoseStoredSeqDoesNotMatch()
    {
        // 一份"序号被改过"的源日志：位置 0 上写着 seq 5。上游对这种情况有专门的分支。
        var broken = new SessionEvent[] { new TurnStartEvent(1) { Seq = S(5) } };

        var error = Assert.Throws<ArgumentOutOfRangeException>(
            () => SessionForkSeed.Build(broken, S(0)));

        Assert.Contains("contiguous", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Build_KeepsAStableLogOnlyEventAfterAClosedTurn()
    {
        var parent = Session.Create(Sid("log-only"));
        parent.Append(new TurnStartEvent(1));
        parent.Append(new TurnEndEvent(1, new CompletedTurnEnd()));
        var context = parent.Append(new RequestContextEvent(new RequestContext("mock", "m", 1000)));

        var seed = SessionForkSeed.Build(parent.SnapshotEvents(), S(2));

        Assert.Same(context, seed[2]);
        Assert.IsType<SessionEndSeedEvent>(seed[3]);
    }
}

/// <summary>未发布会话的所有权：一次性、幂等的释放。</summary>
public sealed class SessionPreparationTests
{
    [Fact]
    public void Dispose_ReleasesOnce_AndIsIdempotent()
    {
        var released = 0;
        var session = Session.Create(new SessionId("prep"));

        using (var preparation = SessionPreparation.Create(
            session,
            new SessionPreparationOptions(() => released++)))
        {
            Assert.Same(session, preparation.Session);
            Assert.Equal(0, released);
        }

        Assert.Equal(1, released);
    }

    [Fact]
    public void Dispose_WithoutAReleaseCallback_IsANoOp()
    {
        var preparation = SessionPreparation.Create(Session.Create(new SessionId("prep-bare")));

        preparation.Dispose();
        preparation.Dispose();
    }

    [Fact]
    public void ADisposedPreparationDoesNotReleaseAGain()
    {
        var released = 0;
        var preparation = SessionPreparation.Create(
            Session.Create(new SessionId("prep-twice")),
            new SessionPreparationOptions(() => released++));

        preparation.Dispose();
        preparation.Dispose();
        preparation.Dispose();

        Assert.Equal(1, released);
    }
}
