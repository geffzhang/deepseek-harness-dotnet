namespace Dsh.Acp.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.SystemPrompt;

/// <summary>
/// §1108 判据：上游 <c>onAgentError</c> 在记下 <c>agentError</c> 后主动调用
/// <c>settleAfterQuiescence(inflight)</c>（<c>session.ts:416-423</c>），
/// <c>turns.spec.ts:178/186/194</c> 钉住这类失败必须经 prompt 边界拒绝。
/// </summary>
/// <remarks>
/// 本仓 executor 承担在途业务，错误信号让结算不必等一个挂住的 executor；只有已入队且
/// 同会话的错误能唤醒结算，迟到 executor 异常不得改写已经得出的 <c>turn failed</c>。
/// </remarks>
public sealed class AcpAgentErrorSettlementTests
{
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

    private static JsonObject TextPrompt(string text) => new()
    {
        ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
    };

    private static async Task<AcpPromptResult> WaitForReleaseAsync(Task release)
    {
        await release.ConfigureAwait(false);
        return new AcpPromptResult("end_turn");
    }

    private static async Task<(AcpSession Session, AcpPromptErrorRegistry Errors)> CreateSessionAsync(
        Context ctx,
        AcpPromptExecutor executor,
        Func<string, Task>? drainer = null)
    {
        var agents = new AgentRegistry(ctx);
        var registry = new AcpSessionRegistry();
        var cwd = Path.GetTempPath();
        var sessionId = registry.Create(cwd);
        _ = agents.SetFactory(new InlineAgentFactory(options =>
            new AgentHandle(new MinimalAgent(options.SessionId), () => Task.CompletedTask)));
        var session = await AcpSession.CreateAsync(ctx, agents, sessionId, cwd, null, []);
        session.BindModelControl(new AcpModelControl(
            SingleRouteCatalog(), new ModelSelection { Provider = "mock", Model = "mock" }));
        var errors = new AcpPromptErrorRegistry();
        session.BindLifecycle(new AcpSessionLifecycle
        {
            Cancellations = new AcpPromptCancellation(),
            PromptErrors = errors,
            CancelCompletions = new AcpCancelCompletionRegistry(),
            ClaimedTurns = new AcpClaimedTurnRegistry(),
            PendingSelections = new AcpPendingSelectionRegistry(),
            OutputFailures = new AcpOutputFailureRegistry(),
            PromptExecutor = executor,
            SettleDrainer = drainer,
        });
        return (session, errors);
    }

    [Fact]
    public async Task TQueuedAgentErrorSettlesWhileExecutorIsStillRunning()
    {
        var ctx = new Context();
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            var (session, _) = await CreateSessionAsync(ctx, (_, _, _) =>
            {
                if (Interlocked.Increment(ref calls) != 1)
                {
                    return Task.FromResult(new AcpPromptResult("end_turn"));
                }

                started.TrySetResult();
                return WaitForReleaseAsync(release.Task);
            });

            var prompt = session.PromptAsync(TextPrompt("go"), CancellationToken.None);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            session.OnAgentError(new IOException("provider boom"));

            var failure = await Assert.ThrowsAsync<AcpRequestException>(
                () => prompt.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal("turn failed: provider boom", failure.Message);

            // 迟到 executor 失败只被观察，不把已定结果改写，也不占住单飞槽。
            release.TrySetException(new IOException("late executor fault"));
            await Task.Delay(50);
            Assert.Equal("end_turn", await session.PromptAsync(TextPrompt("again"), CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TErrorFromAnotherSessionDoesNotSettleThisPrompt()
    {
        var ctx = new Context();
        var otherCtx = new Context();
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var (session, _) = await CreateSessionAsync(ctx, (_, _, _) =>
            {
                started.TrySetResult();
                return WaitForReleaseAsync(release.Task);
            });
            var (other, _) = await CreateSessionAsync(otherCtx, (_, _, _) =>
                Task.FromResult(new AcpPromptResult("end_turn")));

            var prompt = session.PromptAsync(TextPrompt("go"), CancellationToken.None);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            other.OnAgentError(new IOException("elsewhere"));
            await Task.Delay(50);
            Assert.False(prompt.IsCompleted);

            release.TrySetResult();
            Assert.Equal("end_turn", await prompt.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            await otherCtx.Fiber.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public void TUnqueuedAndUnrelatedErrorsDoNotSignalSettlement()
    {
        var registry = new AcpPromptErrorRegistry();
        registry.Begin("s1");
        var beforeQueued = registry.ErrorSignal("s1");
        Assert.False(beforeQueued.IsCompleted);
        Assert.False(registry.Observe("s1", "during admission"));
        Assert.False(beforeQueued.IsCompleted);
        Assert.False(registry.Observe("other", "unrelated"));
        Assert.False(beforeQueued.IsCompleted);

        registry.Begin("s1");
        registry.MarkQueued("s1");
        var queued = registry.ErrorSignal("s1");
        Assert.False(queued.IsCompleted);
        Assert.True(registry.Observe("s1", "now queued"));
        Assert.True(queued.IsCompleted);
    }
}
