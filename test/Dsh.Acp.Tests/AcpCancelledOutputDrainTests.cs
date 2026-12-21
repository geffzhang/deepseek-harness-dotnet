namespace Dsh.Acp.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.SystemPrompt;

/// <summary>
/// §1109 判据：上游 <c>cancelPrompt</c> 的 <c>done.resolve(this.outputTail)</c>
/// （<c>session.ts:505-509</c>）把输出尾当作 <c>cancellationDone</c> 的兑现值——Promise
/// resolve 一个 thenable 会 adoption，所以 <c>await cancelled</c>（<c>:532</c>）还要等这条尾
/// 排空。<c>turns.spec.ts:693-786</c> 钉住：取消后先投递完已排队的 image/text，再返回
/// <c>cancelled</c>；取消后新排入的 summary 既不等待也不改写，下一条 prompt 正常。
/// </summary>
public sealed class AcpCancelledOutputDrainTests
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

    private static ImageAttachmentRef PngRef() => new(
        new AttachmentId("sha256:" + new string('0', 64)), ImageMediaType.Png, 0, 0, 0);

    private static AcpStoredImage StoredImage() => new(PngRef(), []);

    private static AssistantMessageEvent AssistantEvent(params ContentBlock[] content) =>
        new(
            1, 1,
            new AssistantMessage(new MessageId("m-1"), content, new ModelMessageSource("mock", "mock")),
            [], null)
        {
            SurfaceOp = SurfaceOp.Append,
        };

    private static async Task<AcpSession> CreateSessionAsync(
        Context ctx,
        AcpPromptExecutor executor,
        AcpOutputTail tail,
        Func<string, bool>? agentIdle = null,
        bool noAgentIdle = false)
    {
        var agents = new AgentRegistry(ctx);
        var registry = new AcpSessionRegistry();
        var cwd = Path.GetTempPath();
        var sessionId = registry.Create(cwd);
        _ = agents.SetFactory(new InlineAgentFactory(options =>
            new AgentHandle(new MinimalAgent(options.SessionId), () => Task.CompletedTask)));
        var session = await AcpSession.CreateAsync(ctx, agents, sessionId, cwd, null, []);
        session.BindModelControl(new AcpModelControl(
            SingleRouteCatalog(), new ModelSelection { Provider = "mock", Model = "mock" }), tail);
        session.BindLifecycle(new AcpSessionLifecycle
        {
            Cancellations = new AcpPromptCancellation(),
            PromptErrors = new AcpPromptErrorRegistry(),
            CancelCompletions = new AcpCancelCompletionRegistry(),
            ClaimedTurns = new AcpClaimedTurnRegistry(),
            PendingSelections = new AcpPendingSelectionRegistry(),
            OutputFailures = new AcpOutputFailureRegistry(),
            PromptExecutor = executor,
            AgentIdle = noAgentIdle ? null : agentIdle ?? (_ => true),
            OutputTail = tail,
        });
        return session;
    }

    [Fact]
    public async Task TCancelWaitsForQueuedOutputDrainBeforeResponding()
    {
        var ctx = new Context();
        try
        {
            var executorStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var executorRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var frames = new List<JsonObject>();
            var delivery = new AcpDeliveryServices(true, async _ =>
            {
                readStarted.TrySetResult();
                await releaseRead.Task.ConfigureAwait(false);
                return StoredImage();
            });
            var tail = new AcpOutputTail((_, update) => frames.Add(update), delivery);
            var session = await CreateSessionAsync(ctx, async (_, _, _) =>
            {
                executorStarted.TrySetResult();
                await executorRelease.Task.ConfigureAwait(false);
                return new AcpPromptResult("end_turn");
            }, tail);

            _ = tail.DeliverAsync("s", AssistantEvent(new ImageBlock(PngRef())));
            await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var prompt = session.PromptAsync(TextPrompt("go"), CancellationToken.None);
            await executorStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            session.Cancel();
            executorRelease.TrySetResult();

            // 取消已经决定结果为 cancelled，但输出尾还在读图：响应必须扣住。
            await Task.Delay(50);
            Assert.False(prompt.IsCompleted);
            releaseRead.TrySetResult();
            Assert.Equal("cancelled", await prompt.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Contains(frames, frame =>
                frame["content"]?["type"]?.GetValue<string>() == "image");
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TLateOutputAfterCancelledSettlementDoesNotRewriteResult()
    {
        var ctx = new Context();
        try
        {
            var executorStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var executorRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var lateReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseLateRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var frames = new List<JsonObject>();
            var readCalls = 0;
            var delivery = new AcpDeliveryServices(true, async _ =>
            {
                if (Interlocked.Increment(ref readCalls) == 1)
                {
                    readStarted.TrySetResult();
                    await releaseRead.Task.ConfigureAwait(false);
                }
                else
                {
                    lateReadStarted.TrySetResult();
                    await releaseLateRead.Task.ConfigureAwait(false);
                }

                return StoredImage();
            });
            var tail = new AcpOutputTail((_, update) => frames.Add(update), delivery);
            var executorCalls = 0;
            var session = await CreateSessionAsync(ctx, async (_, _, _) =>
            {
                if (Interlocked.Increment(ref executorCalls) == 1)
                {
                    executorStarted.TrySetResult();
                    await executorRelease.Task.ConfigureAwait(false);
                }

                return new AcpPromptResult("end_turn");
            }, tail);

            _ = tail.DeliverAsync("s", AssistantEvent(new ImageBlock(PngRef())));
            await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var first = session.PromptAsync(TextPrompt("one"), CancellationToken.None);
            await executorStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            session.Cancel();
            executorRelease.TrySetResult();

            // 结算已经进入 tail 快照等待：此时新排入的 summary 读图挂住，不能成为
            // first 结算的前置（上游 turns.spec.ts:693-786 钉住取消后新工作不跟随）。
            await Task.Delay(50);
            Assert.False(first.IsCompleted);
            _ = tail.DeliverAsync("s", AssistantEvent(new ImageBlock(PngRef())));
            releaseRead.TrySetResult();
            await lateReadStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal("cancelled", await first.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal("cancelled", await first.WaitAsync(TimeSpan.FromSeconds(2)));
            releaseLateRead.TrySetResult();
            await tail.DrainAsync().WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal("end_turn", await session.PromptAsync(TextPrompt("two"), CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TCancelWithoutAgentIdleStillDrainsOutputBeforeResponding()
    {
        var ctx = new Context();
        try
        {
            var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var executorStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var executorRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var delivery = new AcpDeliveryServices(true, async _ =>
            {
                readStarted.TrySetResult();
                await releaseRead.Task.ConfigureAwait(false);
                return StoredImage();
            });
            var tail = new AcpOutputTail((_, _) => { }, delivery);
            var session = await CreateSessionAsync(ctx, async (_, _, _) =>
            {
                executorStarted.TrySetResult();
                await executorRelease.Task.ConfigureAwait(false);
                return new AcpPromptResult("end_turn");
            }, tail, noAgentIdle: true);

            _ = tail.DeliverAsync("s", AssistantEvent(new ImageBlock(PngRef())));
            await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var prompt = session.PromptAsync(TextPrompt("go"), CancellationToken.None);
            await executorStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            session.Cancel();
            executorRelease.TrySetResult();

            // 薄入口没有 AgentIdle：完成门跳过但仍要等输出尾（上游 cancellationDone 无条件带 tail）。
            await Task.Delay(50);
            Assert.False(prompt.IsCompleted);
            releaseRead.TrySetResult();
            Assert.Equal("cancelled", await prompt.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TUncancelledPromptDoesNotEnterCancellationOutputDrain()
    {
        var ctx = new Context();
        try
        {
            var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var delivery = new AcpDeliveryServices(true, async _ =>
            {
                readStarted.TrySetResult();
                await releaseRead.Task.ConfigureAwait(false);
                return StoredImage();
            });
            var tail = new AcpOutputTail((_, _) => { }, delivery);
            var session = await CreateSessionAsync(ctx, (_, _, _) =>
                Task.FromResult(new AcpPromptResult("end_turn")), tail);

            _ = tail.DeliverAsync("s", AssistantEvent(new ImageBlock(PngRef())));
            await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            // 未取消时没有 cancellationDone 可 await，prompt 按 executor 结果照常结算。
            Assert.Equal("end_turn", await session.PromptAsync(TextPrompt("go"), CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(2)));
            releaseRead.TrySetResult();
            await tail.DrainAsync().WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }
}
