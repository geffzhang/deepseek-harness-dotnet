namespace Dsh.Acp.Tests;

using System.Text.Json.Nodes;
using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.SystemPrompt;

/// <summary>
/// §1106 判据：上游 <c>session.ts:273-277</c> 的「请求信号已中止」与
/// <c>:291</c> 的 <c>admissionController.signal.throwIfAborted()</c>——
/// 请求在准入前已取消时不准入、不入队；取消落在准入到执行器的交接缝时
/// 也不得晚到 followup，两者都结算 <c>stopReason: cancelled</c>。
/// </summary>
/// <remarks>
/// 本仓的执行器就位上是上游的 <c>followup</c>；取消令牌由 <c>RunPromptAsync</c>
/// 链到请求令牌，所有出口都经同一 finally 释放单飞槽与回合钉住。
/// </remarks>
public sealed class AcpPromptAdmissionCancellationTests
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
        ["prompt"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "go" }),
    };

    private static JsonObject ImagePrompt() => new()
    {
        ["prompt"] = new JsonArray(new JsonObject
        {
            ["type"] = "image",
            ["data"] = "AQ==",
            ["mimeType"] = "image/png",
        }),
    };

    private static async Task<(AcpSession Session, AcpPendingSelectionRegistry Pending)>
        CreateSessionAsync(
            Context ctx,
            AcpPromptExecutor executor,
            AcpAdmissionServices? services = null)
    {
        var agents = new AgentRegistry(ctx);
        var registry = new AcpSessionRegistry();
        var cwd = Path.GetTempPath();
        var sessionId = registry.Create(cwd);
        _ = agents.SetFactory(new InlineAgentFactory(options =>
            new AgentHandle(new MinimalAgent(options.SessionId), () => Task.CompletedTask)));
        var pending = new AcpPendingSelectionRegistry();
        var session = await AcpSession.CreateAsync(ctx, agents, sessionId, cwd, null, []);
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
            ImagePromptEnabled = services is not null,
            AdmissionServices = services,
        });
        return (session, pending);
    }

    private static AcpAdmissionServices ImageServices(
        Func<int>? onSave = null,
        Func<Task>? afterSave = null,
        Func<Task>? whileResolving = null)
    {
        var saved = 0;
        return new AcpAdmissionServices(
            true,
            async (images, _) =>
            {
                saved += images.Count;
                onSave?.Invoke();
                if (afterSave is not null) await afterSave().ConfigureAwait(false);
                var refs = new List<ImageAttachmentRef>(images.Count);
                for (var i = 0; i < images.Count; i++)
                {
                    refs.Add(new ImageAttachmentRef(
                        new AttachmentId("sha256:cancel-" + i),
                        ImageMediaType.Png, images[i].Data.LongLength, 1, 1));
                }
                return refs;
            },
            true,
            async (provider, model, _) =>
            {
                if (whileResolving is not null) await whileResolving().ConfigureAwait(false);
                return new LlmModelInfo
                {
                    Provider = provider,
                    Id = model,
                    Name = model,
                    InputModalities = [ModelModality.Text, ModelModality.Image],
                };
            });
    }

    [Fact]
    public async Task TPreCancelledRequestSkipsAdmissionAndExecutor()
    {
        var ctx = new Context();
        try
        {
            var calls = 0;
            var (session, pending) = await CreateSessionAsync(ctx, (_, _, _) =>
            {
                calls++;
                return Task.FromResult(new AcpPromptResult("end_turn"));
            });
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            Assert.Equal("cancelled", await session.PromptAsync(TextPrompt(), cts.Token));
            Assert.Equal(0, calls);
            Assert.False(pending.HasPending(session.SessionId));

            // 单飞槽在取消出口同样释放，下一个正常请求能进执行器。
            Assert.Equal("end_turn", await session.PromptAsync(TextPrompt(), CancellationToken.None));
            Assert.Equal(1, calls);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TCancelBeforeImageWriteSkipsExecutor()
    {
        var ctx = new Context();
        try
        {
            using var cts = new CancellationTokenSource();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var saved = 0;
            var calls = 0;
            var services = ImageServices(
                onSave: () => saved++,
                whileResolving: async () =>
                {
                    started.TrySetResult();
                    await release.Task.ConfigureAwait(false);
                    cts.Cancel();
                });
            var (session, pending) = await CreateSessionAsync(ctx, (_, _, _) =>
            {
                calls++;
                return Task.FromResult(new AcpPromptResult("end_turn"));
            }, services);

            var prompt = session.PromptAsync(ImagePrompt(), cts.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            release.TrySetResult();

            Assert.Equal("cancelled", await prompt.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(0, saved);
            Assert.Equal(0, calls);
            Assert.False(pending.HasPending(session.SessionId));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TCancelAfterImageWriteKeepsTheWriteButSkipsExecutor()
    {
        var ctx = new Context();
        try
        {
            using var cts = new CancellationTokenSource();
            var calls = 0;
            var services = ImageServices(
                afterSave: () =>
                {
                    cts.Cancel();
                    return Task.CompletedTask;
                });
            var (session, _) = await CreateSessionAsync(ctx, (_, _, _) =>
            {
                calls++;
                return Task.FromResult(new AcpPromptResult("end_turn"));
            }, services);

            Assert.Equal("cancelled", await session.PromptAsync(ImagePrompt(), cts.Token));
            Assert.Equal(0, calls);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TCancelAfterHandoffDoesNotRepinThePendingSelection()
    {
        var ctx = new Context();
        try
        {
            var calls = 0;
            var (session, pending) = await CreateSessionAsync(ctx, (_, _, _) =>
            {
                calls++;
                return Task.FromResult(new AcpPromptResult("end_turn"));
            });
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var control = session.ModelControl!;

            Assert.Equal("cancelled", await session.PromptAsync(TextPrompt(), cts.Token));
            session.OnInboxClaimed(11);
            Assert.Equal("base", control.Selection.Current?.Provider);
            Assert.False(pending.HasPending(session.SessionId));
            Assert.Equal(0, calls);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TPreCancelledImagePromptSkipsImageServices()
    {
        var ctx = new Context();
        try
        {
            var saved = 0;
            var resolved = 0;
            var calls = 0;
            var services = new AcpAdmissionServices(
                true,
                (images, _) =>
                {
                    saved += images.Count;
                    var refs = new List<ImageAttachmentRef>(images.Count);
                    for (var i = 0; i < images.Count; i++)
                    {
                        refs.Add(new ImageAttachmentRef(
                            new AttachmentId("sha256:pre-" + i),
                            ImageMediaType.Png, images[i].Data.LongLength, 1, 1));
                    }
                    return new ValueTask<IReadOnlyList<ImageAttachmentRef>>(refs);
                },
                true,
                (provider, model, _) =>
                {
                    resolved++;
                    return new ValueTask<LlmModelInfo?>(new LlmModelInfo
                    {
                        Provider = provider,
                        Id = model,
                        Name = model,
                        InputModalities = [ModelModality.Text, ModelModality.Image],
                    });
                });
            var (session, _) = await CreateSessionAsync(ctx, (_, _, _) =>
            {
                calls++;
                return Task.FromResult(new AcpPromptResult("end_turn"));
            }, services);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            Assert.Equal("cancelled", await session.PromptAsync(ImagePrompt(), cts.Token));
            Assert.Equal(0, saved);
            Assert.Equal(0, resolved);
            Assert.Equal(0, calls);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TCancelOverridesANormalExecutorStopReason()
    {
        var ctx = new Context();
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var (session, _) = await CreateSessionAsync(ctx, async (_, _, _) =>
            {
                started.TrySetResult();
                await release.Task.ConfigureAwait(false);
                return new AcpPromptResult("end_turn");
            });
            using var cts = new CancellationTokenSource();

            var prompt = session.PromptAsync(TextPrompt(), cts.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            cts.Cancel();
            release.TrySetResult();

            Assert.Equal("cancelled", await prompt.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task TExecutorCancellationSettlesAsCancelledWithoutWrapping()
    {
        var ctx = new Context();
        try
        {
            var calls = 0;
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var (session, _) = await CreateSessionAsync(ctx, async (_, _, token) =>
            {
                if (Interlocked.Increment(ref calls) != 1)
                {
                    return new AcpPromptResult("end_turn");
                }
                started.TrySetResult();
                await release.Task.ConfigureAwait(false);
                throw new OperationCanceledException(token);
            });

            var prompt = session.PromptAsync(TextPrompt(), CancellationToken.None);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2));
            session.Cancel();
            release.TrySetResult();

            Assert.Equal("cancelled", await prompt.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(1, calls);
            Assert.Equal("end_turn", await session.PromptAsync(TextPrompt(), CancellationToken.None));
            Assert.Equal(2, calls);
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
        }
    }
}
