namespace Dsh.Acp.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.SystemPrompt;

/// <summary>
/// §1104：<c>pendingSelections</c> 的准入快照与 claim 重钉，以及 <c>turn/end</c> 清
/// <c>agentError</c>（上游 <c>session.ts:279-301/388-409/478</c>）的判据。
/// </summary>
/// <remarks>
/// 注册表半边钉 Set/Take 的取一即删与 Clear；会话半边钉 claim 用代理真回合重钉、
/// 同回合 turn/end 清即时错误、close 丢未认领快照。真事件接线由 <see cref="AcpProcessHostTests"/>
/// 覆盖；本类专钉门的状态边界与接缝的可观察后果。
/// </remarks>
public sealed class AcpPendingSelectionTests
{
    private static ModelSelection Route(string provider, string model) =>
        new() { Provider = provider, Model = model };

    /// <summary>与 <c>AcpSessionTests</c> 同形的最小单路由目录。</summary>
    private static AcpModelCatalog SingleRouteCatalog() => new(
        () => [new LlmProviderInfo("mock", "Mock")],
        _ => new ValueTask<IReadOnlyList<LlmModelInfo>>(
            [new LlmModelInfo { Provider = "mock", Id = "mock", Name = "Mock" }]),
        (selection, _) => new ValueTask<LlmCallConfig>(new LlmCallConfig
        {
            Provider = selection.Provider,
            Model = selection.Model,
            ReasoningEffort = selection.ReasoningEffort,
        }),
        (provider, model, _) => new ValueTask<LlmResolvedModelInfo>(new LlmResolvedModelInfo
        {
            Provider = provider,
            Id = model,
            Name = model,
            Reasoning = new LlmModelReasoningInfo(
                [new LlmReasoningEffortInfo(new ReasoningEffortId("low"), "Low")], null),
        }));

    /// <summary>用最小代理工厂造一条可绑生命周期与模型控制的会话。</summary>
    private static async Task<AcpSession> CreateSessionAsync(Context ctx)
    {
        var agents = new AgentRegistry(ctx);
        var registry = new AcpSessionRegistry();
        var cwd = Path.GetTempPath();
        var sessionId = registry.Create(cwd);
        _ = agents.SetFactory(new InlineAgentFactory(options =>
            new AgentHandle(new MinimalAgent(options.SessionId), () => Task.CompletedTask)));
        return await AcpSession.CreateAsync(ctx, agents, sessionId, cwd, null, []);
    }

    [Fact]
    public void TPendingSetIsTakenOnceAndClearDropsTheResidue()
    {
        var registry = new AcpPendingSelectionRegistry();
        registry.Set("s1", Route("admitted", "one"));

        Assert.True(registry.HasPending("s1"));
        var taken = registry.Take("s1");
        Assert.Equal(Route("admitted", "one"), taken);
        Assert.False(registry.HasPending("s1"));
        // 取一即删：重复 claim 不再拿到第二份快照。
        Assert.Null(registry.Take("s1"));

        registry.Set("s1", Route("admitted", "two"));
        Assert.True(registry.HasPending("s1"));
        registry.Clear("s1");
        Assert.False(registry.HasPending("s1"));
        Assert.Null(registry.Take("s1"));
    }

    [Fact]
    public void TPendingUnknownSessionHasNothingToTake()
    {
        var registry = new AcpPendingSelectionRegistry();

        Assert.False(registry.HasPending("never-seen"));
        Assert.Null(registry.Take("never-seen"));
        registry.Clear("never-seen"); // no-op，不抛
    }

    [Fact]
    public void TObserveTurnEndClearsErrorOnlyForTheClaimedTurn()
    {
        var errors = new AcpPromptErrorRegistry();
        errors.Begin("s1");
        errors.MarkQueued("s1");
        Assert.True(errors.Observe("s1", "provider boom"));

        // 未认领回合：迟到 end 不清错误。
        Assert.False(errors.ObserveTurnEnd("s1", 7, activeTurn: null));
        Assert.Equal("provider boom", errors.Take("s1"));

        // 认领回合 7：不同回合的 end 保留错误，同回合的 end 清掉。
        errors.Begin("s1");
        errors.MarkQueued("s1");
        Assert.True(errors.Observe("s1", "plugin failed"));
        Assert.False(errors.ObserveTurnEnd("s1", 6, activeTurn: 7));
        Assert.Equal("plugin failed", errors.Take("s1"));

        errors.Begin("s1");
        errors.MarkQueued("s1");
        Assert.True(errors.Observe("s1", "step failed"));
        Assert.True(errors.ObserveTurnEnd("s1", 7, activeTurn: 7));
        Assert.Null(errors.Take("s1"));
    }

    [Fact]
    public void TAnErrorForAnUntrackedSessionIsNotCleared()
    {
        var errors = new AcpPromptErrorRegistry();

        Assert.False(errors.ObserveTurnEnd("never-begun", 7, activeTurn: 7));
    }

    [Fact]
    public async Task TClaimPinsTheAdmittedSnapshotToTheAgentTurn()
    {
        var ctx = new Context();
        try
        {
            var control = new AcpModelControl(
                SingleRouteCatalog(), Route("base", "base"));
            var pending = new AcpPendingSelectionRegistry();
            var claimed = new AcpClaimedTurnRegistry();
            var session = await CreateSessionAsync(ctx);
            session.BindModelControl(control);
            session.BindLifecycle(new AcpSessionLifecycle
            {
                Cancellations = new AcpPromptCancellation(),
                PromptErrors = new AcpPromptErrorRegistry(),
                CancelCompletions = new AcpCancelCompletionRegistry(),
                ClaimedTurns = claimed,
                PendingSelections = pending,
                OutputFailures = new AcpOutputFailureRegistry(),
            });

            // 准入期把快照存进 pending（上游 prompt 的 snapshot 那一格）。
            claimed.Begin(session.SessionId);
            pending.Set(session.SessionId, Route("admitted", "pinned"));
            Assert.Equal("base", control.Selection.Current?.Provider);

            // claim：用代理分配的真回合 7 取出快照并重钉。
            session.OnInboxClaimed(7);
            Assert.Equal("admitted", control.Selection.Current?.Provider);
            Assert.Equal("pinned", control.Selection.Current?.Model);
            Assert.False(pending.HasPending(session.SessionId));

            // 重复 claim 不再钉第二份——releaseTurn(7) 后回到 base，不会被残留快照重新钉住。
            session.OnInboxClaimed(7);
            control.ReleaseTurn(7);
            Assert.Equal("base", control.Selection.Current?.Provider);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TSessionTurnEndClearsTheLiveErrorOnlyOnTheClaimedTurn()
    {
        var ctx = new Context();
        try
        {
            var errors = new AcpPromptErrorRegistry();
            var claimed = new AcpClaimedTurnRegistry();
            var session = await CreateSessionAsync(ctx);
            session.BindLifecycle(new AcpSessionLifecycle
            {
                Cancellations = new AcpPromptCancellation(),
                PromptErrors = errors,
                CancelCompletions = new AcpCancelCompletionRegistry(),
                ClaimedTurns = claimed,
                PendingSelections = new AcpPendingSelectionRegistry(),
                OutputFailures = new AcpOutputFailureRegistry(),
            });

            errors.Begin(session.SessionId);
            errors.MarkQueued(session.SessionId);
            session.OnAgentError(new InvalidOperationException("live boom"));
            claimed.Begin(session.SessionId);
            session.OnInboxClaimed(7);

            // 不同回合的 end 不清错误。
            session.OnSessionEvent(session.Agent.Session, new Dsh.Session.TurnEndEvent(
                6, new Dsh.Session.CompletedTurnEnd()));
            Assert.Equal("live boom", errors.Take(session.SessionId));

            // 同回合的 end 清掉即时错误。
            errors.Begin(session.SessionId);
            errors.MarkQueued(session.SessionId);
            session.OnAgentError(new InvalidOperationException("live boom 2"));
            session.OnSessionEvent(session.Agent.Session, new Dsh.Session.TurnEndEvent(
                7, new Dsh.Session.CompletedTurnEnd()));
            Assert.Null(errors.Take(session.SessionId));
            Assert.IsType<Dsh.Session.CompletedTurnEnd>(claimed.EndReason(session.SessionId));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    /// <summary>§1104：prompt 准入期存入快照，claim 到达才取走并绑到代理真回合。</summary>
    [Fact]
    public async Task PromptAdmissionStoresSelectionUntilClaim()
    {
        var ctx = new Context();
        try
        {
            var control = new AcpModelControl(SingleRouteCatalog(), Route("base", "base"));
            var pending = new AcpPendingSelectionRegistry();
            var claimed = new AcpClaimedTurnRegistry();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var session = await CreateSessionAsync(ctx);
            session.BindModelControl(control);
            session.BindLifecycle(new AcpSessionLifecycle
            {
                Cancellations = new AcpPromptCancellation(),
                PromptErrors = new AcpPromptErrorRegistry(),
                CancelCompletions = new AcpCancelCompletionRegistry(),
                ClaimedTurns = claimed,
                PendingSelections = pending,
                OutputFailures = new AcpOutputFailureRegistry(),
                PromptExecutor = async (_, _, _) =>
                {
                    started.TrySetResult();
                    await release.Task.ConfigureAwait(false);
                    return new AcpPromptResult("end_turn");
                },
            });

            var prompt = session.PromptAsync(new JsonObject
            {
                ["prompt"] = new JsonArray(new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = "go",
                }),
            }, CancellationToken.None);
            await started.Task;
            var sessionId = session.SessionId;
            Assert.True(pending.HasPending(sessionId));
            Assert.Equal("base", control.Selection.Current?.Provider);

            claimed.Begin(sessionId);
            session.OnInboxClaimed(7);
            Assert.False(pending.HasPending(sessionId));
            Assert.True(claimed.IsClaimed(sessionId));
            Assert.Equal(7, claimed.Turn(sessionId));

            release.TrySetResult();
            Assert.Equal("end_turn", await prompt);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }
}
