namespace Dsh.Acp.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.SystemPrompt;

/// <summary>
/// §1107 判据：上游 <c>settleAfterQuiescence</c> 的 <c>Promise.race([wait, cancelled])</c>
/// 与 <c>if (isCancelled()) break</c>——<c>turns.spec.ts:613-632</c> 钉住取消时挂住的
/// child wait 不能把会话单飞槽焊死，取消后迟到的排空也不能改写 stop reason。
/// </summary>
/// <remarks>
/// 本仓把 quiescence 循环收在 <c>AcpSessionLifecycle.SettleDrainer</c> 接缝里：
/// 运行时默认实现内部已逐格竞速，但宿主注入的排空器未必；本类专钉会话模块这一层
/// 对注入排空器的兜底竞速，以及未取消时排空仍完整阻断结算。
/// </remarks>
public sealed class AcpSettleDrainRaceTests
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

    private static async Task<AcpSession> CreateSessionAsync(Context ctx, Func<string, Task>? drainer)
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
        session.BindLifecycle(new AcpSessionLifecycle
        {
            Cancellations = new AcpPromptCancellation(),
            PromptErrors = new AcpPromptErrorRegistry(),
            CancelCompletions = new AcpCancelCompletionRegistry(),
            ClaimedTurns = new AcpClaimedTurnRegistry(),
            PendingSelections = new AcpPendingSelectionRegistry(),
            OutputFailures = new AcpOutputFailureRegistry(),
            PromptExecutor = (_, _, _) => Task.FromResult(new AcpPromptResult("end_turn")),
            SettleDrainer = drainer,
        });
        return session;
    }

    [Fact]
    public async Task TCancelBreaksAHungSettleDrainAndFreesTheSlot()
    {
        var ctx = new Context();
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            var session = await CreateSessionAsync(ctx, _ =>
            {
                if (Interlocked.Increment(ref calls) != 1) return Task.CompletedTask;
                started.TrySetResult();
                return release.Task;
            });

            var prompt = session.PromptAsync(TextPrompt("delegate"), CancellationToken.None);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            session.Cancel();

            Assert.Equal("cancelled", await prompt.WaitAsync(TimeSpan.FromSeconds(2)));
            // 挂住的排空器不再挡住单飞槽；下一条 prompt 排空器直接完成，正常结算。
            Assert.Equal("end_turn", await session.PromptAsync(TextPrompt("again"), CancellationToken.None));
            release.TrySetResult();
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TUncancelledDrainStillGatesSettlement()
    {
        var ctx = new Context();
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var session = await CreateSessionAsync(ctx, _ =>
            {
                started.TrySetResult();
                return release.Task;
            });

            var prompt = session.PromptAsync(TextPrompt("delegate"), CancellationToken.None);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(prompt.IsCompleted);

            release.TrySetResult();
            Assert.Equal("end_turn", await prompt.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TLateDrainFaultDoesNotRewriteCancelled()
    {
        var ctx = new Context();
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            var session = await CreateSessionAsync(ctx, _ =>
            {
                if (Interlocked.Increment(ref calls) != 1) return Task.CompletedTask;
                started.TrySetResult();
                return release.Task;
            });

            var prompt = session.PromptAsync(TextPrompt("delegate"), CancellationToken.None);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            session.Cancel();
            Assert.Equal("cancelled", await prompt.WaitAsync(TimeSpan.FromSeconds(2)));

            // 取消胜出后排空器才迟到抛错：结果已定，不能改写，也不能污染下一条 prompt。
            release.TrySetException(new IOException("late child wait fault"));
            await Task.Delay(50);
            Assert.Equal("end_turn", await session.PromptAsync(TextPrompt("again"), CancellationToken.None));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TDrainFaultStillRejectsWhenNotCancelled()
    {
        var ctx = new Context();
        try
        {
            var session = await CreateSessionAsync(ctx, _ =>
                Task.FromException(new IOException("settlement exploded")));

            var error = await Assert.ThrowsAsync<IOException>(
                () => session.PromptAsync(TextPrompt("delegate"), CancellationToken.None)
                    .WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal("settlement exploded", error.Message);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }
}
