namespace Dsh.Acp.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.SystemPrompt;

/// <summary>
/// §1105 判据：上游 <c>session.ts</c> 的 <c>admissionFailure</c> 兜底
/// （非内容/非协议异常 → <c>prompt was not queued: &lt;errorChain&gt;</c>）、
/// <c>followup</c> 同步失败单点丢 pending 快照，以及协议错误原样透传。
/// </summary>
/// <remarks>
/// 本类专钉 <see cref="AcpSession.PromptAsync"/> 的失败出口：通用异常文案与槽释放、
/// 协议错误不被二次包装、内容异常既有映射不变、失败时准入期快照被丢。
/// 真装配 wire 层由 <c>AcpProductionBridgeTests</c> 覆盖。
/// </remarks>
public sealed class AcpPromptFailureTests
{
    private static ModelSelection Route(string provider, string model) =>
        new() { Provider = provider, Model = model };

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

    private static JsonObject TextPrompt() => new()
    {
        ["prompt"] = new JsonArray(new JsonObject
        {
            ["type"] = "text",
            ["text"] = "go",
        }),
    };

    private static async Task<(AcpSession Session, AcpPendingSelectionRegistry Pending)> CreateSessionAsync(
        Context ctx,
        AcpPromptExecutor executor)
    {
        var agents = new AgentRegistry(ctx);
        var registry = new AcpSessionRegistry();
        var cwd = Path.GetTempPath();
        var sessionId = registry.Create(cwd);
        _ = agents.SetFactory(new InlineAgentFactory(options =>
            new AgentHandle(new MinimalAgent(options.SessionId), () => Task.CompletedTask)));
        var session = await AcpSession.CreateAsync(ctx, agents, sessionId, cwd, null, []);
        var pending = new AcpPendingSelectionRegistry();
        session.BindModelControl(new AcpModelControl(SingleRouteCatalog(), Route("base", "base")));
        session.BindLifecycle(new AcpSessionLifecycle
        {
            Cancellations = new AcpPromptCancellation(),
            PromptErrors = new AcpPromptErrorRegistry(),
            CancelCompletions = new AcpCancelCompletionRegistry(),
            ClaimedTurns = new AcpClaimedTurnRegistry(),
            PendingSelections = pending,
            OutputFailures = new AcpOutputFailureRegistry(),
            PromptExecutor = executor,
        });
        return (session, pending);
    }

    [Fact]
    public async Task TExecutorFailureIsWrappedAsPromptWasNotQueued()
    {
        var ctx = new Context();
        try
        {
            var (session, _) = await CreateSessionAsync(
                ctx, (_, _, _) => Task.FromException<AcpPromptResult>(
                    new InvalidOperationException("synthetic followup failure")));

            var error = await Assert.ThrowsAsync<AcpRequestException>(
                () => session.PromptAsync(TextPrompt(), CancellationToken.None));
            Assert.Equal(AcpProtocolError.InternalErrorCode, error.Code);
            Assert.Equal("prompt was not queued: synthetic followup failure", error.Message);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TExecutorFailureFreesThePromptSlot()
    {
        var ctx = new Context();
        try
        {
            var calls = 0;
            var (session, _) = await CreateSessionAsync(ctx, (_, _, _) =>
                Interlocked.Increment(ref calls) == 1
                    ? Task.FromException<AcpPromptResult>(new IOException("boom"))
                    : Task.FromResult(new AcpPromptResult("end_turn")));

            await Assert.ThrowsAsync<AcpRequestException>(
                () => session.PromptAsync(TextPrompt(), CancellationToken.None));
            Assert.Equal("end_turn", await session.PromptAsync(TextPrompt(), CancellationToken.None));
            Assert.Equal(2, calls);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TProtocolErrorPassesThroughUnwrapped()
    {
        var ctx = new Context();
        try
        {
            var (session, _) = await CreateSessionAsync(
                ctx, (_, _, _) => Task.FromException<AcpPromptResult>(
                    AcpProtocolError.Internal("host refused the turn")));

            var error = await Assert.ThrowsAsync<AcpRequestException>(
                () => session.PromptAsync(TextPrompt(), CancellationToken.None));
            Assert.Equal("host refused the turn", error.Message);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TContentFailureKeepsItsInvalidParamsMapping()
    {
        var ctx = new Context();
        try
        {
            var (session, _) = await CreateSessionAsync(
                ctx, (_, _, _) => Task.FromException<AcpPromptResult>(
                    new AcpContentException("bad content", AcpContentFailureKind.Invalid)));

            var error = await Assert.ThrowsAsync<AcpRequestException>(
                () => session.PromptAsync(TextPrompt(), CancellationToken.None));
            Assert.Equal(AcpProtocolError.InvalidParamsCode, error.Code);
            Assert.Equal("bad content", error.Message);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TFailedPromptDropsThePendingSelection()
    {
        var ctx = new Context();
        try
        {
            var (session, pending) = await CreateSessionAsync(
                ctx, (_, _, _) => Task.FromException<AcpPromptResult>(
                    new IOException("boom")));

            // 准入期写入快照；失败出口必须丢弃，下一次 claim 不能重钉旧选择。
            pending.Set(session.SessionId, Route("admitted", "stale"));
            await Assert.ThrowsAsync<AcpRequestException>(
                () => session.PromptAsync(TextPrompt(), CancellationToken.None));
            Assert.False(pending.HasPending(session.SessionId));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TClaimAfterFailureDoesNotRepinTheStaleSelection()
    {
        var ctx = new Context();
        try
        {
            var (session, pending) = await CreateSessionAsync(
                ctx, (_, _, _) => Task.FromException<AcpPromptResult>(
                    new IOException("boom")));
            var control = session.ModelControl!;
            pending.Set(session.SessionId, Route("admitted", "stale"));
            await Assert.ThrowsAsync<AcpRequestException>(
                () => session.PromptAsync(TextPrompt(), CancellationToken.None));

            // claim 到达时 pending 已被丢，控制器仍停在 base，不会钉上 stale。
            session.OnInboxClaimed(7);
            Assert.Equal("base", control.Selection.Current?.Provider);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }
}
