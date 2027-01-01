namespace Dsh.Desktop.Host.Tests;

using Dsh.AgentLoop;
using Dsh.Ai;
using Dsh.Infra;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.TestSupport.Fixtures;
using Dsh.Tools;

public sealed class DesktopDelegationTests
{
    [Fact]
    public async Task ClosingOneDesktopSessionJoinsOnlyItsOwnDelegation()
    {
        using var files = FileSystemFixture.Create("desktop-session-close");
        var path = files.PathOf("config.json");
        await File.WriteAllTextAsync(path, Config(false));
        var delegateCall = DesktopTurnRunnerTests.ToolCallScript("delegate", "subagent", """{"description":"inspect","prompt":"inspect logs"}""");
        var adapter = new DesktopTurnRunnerTests.TwoTurnAdapter([
            delegateCall, _ => DesktopTurnRunnerTests.Yield(new FinishChunk(StopFinish.Instance)),
            delegateCall, _ => DesktopTurnRunnerTests.Yield(new FinishChunk(StopFinish.Instance)),
        ]);
        var boot = await DesktopHost.StartAsync(files.Root, path, new() { LlmAdapters = [new("p", adapter)] });
        var a = new DesktopSession(boot, "p", "parent", "a");
        var b = new DesktopSession(boot, "p", "parent", "b");
        var cleaningA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resultB = new TaskCompletionSource<SubagentResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken signalB = default;
        var timeout = TimeSpan.FromSeconds(10);
        try
        {
            boot.Context.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!.RegisterProvider(new Backend(request =>
            {
                if (request.Parent.Id.Value == "desk-b")
                {
                    signalB = request.CancellationToken;
                    return Task.FromResult(new SubagentRun(new("child-b"), resultB.Task, () => ValueTask.CompletedTask));
                }
                var result = new TaskCompletionSource<SubagentResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                return Task.FromResult(new SubagentRun(new("child-a"), result.Task, async () =>
                {
                    cleaningA.TrySetResult();
                    await releaseA.Task;
                    result.SetResult(new([], SubagentStopReason.Aborted));
                }));
            }));
            await a.SendAsync("delegate A").WaitAsync(timeout);
            await b.SendAsync("delegate B").WaitAsync(timeout);
            var agents = boot.Context.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var closing = a.CloseAsync();
            await cleaningA.Task.WaitAsync(timeout);
            var duplicate = a.CloseAsync();
            Assert.False(closing.IsCompleted);
            Assert.False(duplicate.IsCompleted);
            Assert.NotNull(agents.Get(new("desk-a")));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => a.SendAsync("too late").WaitAsync(timeout));
            releaseA.SetResult();
            await Task.WhenAll(closing, duplicate).WaitAsync(timeout);
            Assert.Null(agents.Get(new("desk-a")));
            Assert.True(signalB.CanBeCanceled);
            Assert.False(signalB.IsCancellationRequested);
            var parentB = Assert.IsAssignableFrom<IAgent>(agents.Get(new("desk-b")));
            var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            boot.Context.On(SessionStore.EventEvent, args =>
            {
                if (args is [var session, UserMessageEvent { Message.Source: SubagentSettledMessageSource { SenderSessionId: "child-b" } }]
                    && ReferenceEquals(session, parentB.Session)) delivered.TrySetResult();
                return null;
            });
            resultB.SetResult(new([new TextBlock("done")], SubagentStopReason.Completed));
            await delivered.Task.WaitAsync(timeout);
            await b.CloseAsync().WaitAsync(timeout);
        }
        finally
        {
            releaseA.TrySetResult();
            resultB.TrySetResult(new([], SubagentStopReason.Aborted));
            await boot.Context.Fiber.DisposeAsync().WaitAsync(timeout);
        }
    }

    [Fact]
    public async Task HostShutdownCancelsAndJoinsRunningDelegationWithoutReplayingIt()
    {
        using var files = FileSystemFixture.Create("desktop-delegation-shutdown");
        var path = files.PathOf("config.json");
        await File.WriteAllTextAsync(path, Config(false));
        var timeout = TimeSpan.FromSeconds(10);
        var parentId = new SessionId("shutdown-owner");
        var adapter = new DesktopTurnRunnerTests.TwoTurnAdapter([
            DesktopTurnRunnerTests.ToolCallScript("delegate", "subagent", """{"description":"inspect","prompt":"inspect logs"}"""),
            _ => DesktopTurnRunnerTests.Yield(new TextDeltaChunk(0, "started"), new FinishChunk(StopFinish.Instance)),
        ]);
        var options = new DesktopHostOptions { PersistenceRoot = files.PathOf("sessions"), LlmAdapters = [new("p", adapter)] };
        var ctx = (await DesktopHost.StartAsync(files.Root, path, options)).Context;
        var result = new TaskCompletionSource<SubagentResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleaning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var starts = 0;
        var cleanups = 0;
        CancellationToken signal = default;
        var backend = new Backend(request =>
        {
            Interlocked.Increment(ref starts);
            signal = request.CancellationToken;
            return Task.FromResult(new SubagentRun(new("running-child"), result.Task, async () =>
            {
                Interlocked.Increment(ref cleanups);
                cleaning.TrySetResult();
                result.TrySetResult(new([], SubagentStopReason.Aborted));
                await release.Task;
            }));
        });
        Task? closing = null;
        try
        {
            ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!.RegisterProvider(backend);
            var parent = await ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.CreateAsync(ctx, new()
            {
                SessionId = parentId, AgentOptions = new() { Provider = "p", Model = "parent" },
            });
            await new DesktopTurnRunner(ctx, parent.Agent).SendAsync("delegate inspection").WaitAsync(timeout);
            var receipt = Assert.Single(parent.Agent.Session.SnapshotEvents().OfType<ToolResultEvent>());
            Assert.Equal("started subagent running-child", Assert.IsType<TextBlock>(Assert.Single(receipt.Message.Content)).Text);
            Assert.False(result.Task.IsCompleted);
            closing = ctx.Fiber.DisposeAsync();
            await cleaning.Task.WaitAsync(timeout);
            Assert.True(signal.IsCancellationRequested);
            Assert.False(closing.IsCompleted);
        }
        finally
        {
            result.TrySetResult(new([], SubagentStopReason.Aborted));
            release.TrySetResult();
            await (closing ?? ctx.Fiber.DisposeAsync()).WaitAsync(timeout);
        }
        Assert.Equal(1, cleanups);
        var next = (await DesktopHost.StartAsync(files.Root, path, options)).Context;
        try
        {
            next.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!.RegisterProvider(backend);
            var restored = await next.Get<AgentRegistry>(AgentRegistry.ServiceName)!.ResumeAsync(next, new() { ResumeSessionId = parentId });
            await restored.Agent.WhenIdleAsync().WaitAsync(timeout);
            var events = restored.Agent.Session.SnapshotEvents();
            var receipt = Assert.Single(events.OfType<ToolResultEvent>());
            Assert.Equal("started subagent running-child", Assert.IsType<TextBlock>(Assert.Single(receipt.Message.Content)).Text);
            Assert.DoesNotContain(events.OfType<UserMessageEvent>(), e => e.Message.Source.Kind == "subagent-settled");
            Assert.Equal(1, starts);
        }
        finally { await next.Fiber.DisposeAsync(); }
    }

    [Theory]
    [InlineData("allowed", SubagentStopReason.Completed)]
    [InlineData("allowed", SubagentStopReason.Completed, true)]
    [InlineData("allowed", SubagentStopReason.Error)]
    [InlineData("denied", null)]
    public async Task DesktopTurnDelegatesOnlyAllowedRoutesAndPreservesSettlementOnRestart(
        string model, SubagentStopReason? outcome, bool cleanupFails = false)
    {
        using var files = FileSystemFixture.Create("desktop-delegation-turn");
        var path = files.PathOf("config.json");
        await File.WriteAllTextAsync(path, Config(true, "allowed"));
        var receiptSeen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arguments = System.Text.Json.JsonSerializer.Serialize(new { description = "inspect", prompt = "inspect logs", provider = "p", model });
        var adapter = new DesktopTurnRunnerTests.TwoTurnAdapter([
            DesktopTurnRunnerTests.ToolCallScript("delegate", "subagent", arguments),
            _ =>
            {
                receiptSeen.TrySetResult();
                return DesktopTurnRunnerTests.Yield(new TextDeltaChunk(0, "done"), new FinishChunk(StopFinish.Instance));
            },
        ]);
        var options = new DesktopHostOptions { LlmAdapters = [new("p", adapter)], PersistenceRoot = files.PathOf("sessions") };
        var parentId = new SessionId("desktop-owner");
        ToolResultEvent originalReceipt;
        UserMessageEvent originalNotice;
        var boot = await DesktopHost.StartAsync(files.Root, path, options);
        var ctx = boot.Context;
        var completion = new TaskCompletionSource<SubagentResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeout = TimeSpan.FromSeconds(10);
        try
        {
            var starts = new List<ResolvedSubagentStartRequest>();
            var ends = new List<SubagentRunEndInfo>();
            ctx.On(SubagentLifecycleEventNames.End, args =>
            {
                if (args is [SubagentRunEndInfo end]) ends.Add(end);
                return null;
            });
            await using var registration = ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!.RegisterProvider(new Backend(request =>
            {
                starts.Add(request);
                return Task.FromResult(new SubagentRun(new("child"), completion.Task, () => cleanupFails
                    ? ValueTask.FromException(new IOException("cleanup failed", new IOException(@"X:\fixture-private\cleanup-marker")))
                    : ValueTask.CompletedTask));
            }));
            var handle = await ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!.CreateAsync(ctx, new()
            {
                SessionId = parentId, AgentOptions = new() { Provider = "p", Model = "parent" },
                Meta = new() { Cwd = files.Root },
            });
            try
            {
                var turn = new DesktopTurnRunner(ctx, handle.Agent).SendAsync("delegate inspection");
                await receiptSeen.Task.WaitAsync(timeout);
                var receipt = Assert.Single(handle.Agent.Session.SnapshotEvents().OfType<ToolResultEvent>());
                var text = Assert.IsType<TextBlock>(Assert.Single(receipt.Message.Content)).Text;
                if (model == "denied")
                {
                    await turn.WaitAsync(timeout);
                    Assert.Contains("child LLM route \"p/denied\" is not allowed", text, StringComparison.Ordinal);
                    Assert.Empty(starts);
                    return;
                }

                Assert.Equal("started subagent child", text);
                var request = Assert.Single(starts);
                Assert.Same(handle.Agent, request.Parent);
                Assert.Equal(("p", "allowed"), (request.AgentOptions?.Provider, request.AgentOptions?.Model));
                Assert.Equal("inspect logs", Assert.IsType<TextBlock>(Assert.Single(request.Prompt)).Text);
                var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ctx.On(SessionStore.EventEvent, args =>
                {
                    if (args is [var session, UserMessageEvent { Message.Source: SubagentSettledMessageSource }]
                        && ReferenceEquals(session, handle.Agent.Session))
                        delivered.TrySetResult();
                    return null;
                });
                const string diagnostic = "Inspection transport disconnected.";
                var failed = outcome == SubagentStopReason.Error;
                var output = failed ? "inspected one file" : "inspection finished";
                completion.SetResult(new([new TextBlock(output)], outcome!.Value,
                    Structured: cleanupFails ? new Dictionary<string, object?> { ["files"] = 1 } : null,
                    Diagnostic: failed ? diagnostic : null));
                await turn.WaitAsync(timeout);
                await delivered.Task.WaitAsync(timeout);
                await handle.Agent.WhenIdleAsync().WaitAsync(timeout);
                var notice = Assert.Single(handle.Agent.Session.SnapshotEvents().OfType<UserMessageEvent>(),
                    e => e.Message.Source is SubagentSettledMessageSource { SenderSessionId: "child" });
                Assert.Contains(new TextBlock(output), notice.Message.Content);
                if (failed)
                {
                    const string summary = "Background subagent child failed before it finished.";
                    Assert.Equal(summary, Assert.IsType<SubagentSettledMessageSource>(notice.Message.Source).Summary);
                    Assert.Equal([summary, "Its closing message:", output, diagnostic],
                        notice.Message.Content.Select(block => Assert.IsType<TextBlock>(block).Text).ToArray());
                }
                if (cleanupFails)
                {
                    var end = Assert.Single(ends);
                    Assert.Equal("child", end.ChildId.Value);
                    Assert.Equal(SubagentStopReason.Error, end.StopReason);
                    const string summary = "Background subagent child finished. It cannot receive follow-up messages.";
                    Assert.Equal(summary, Assert.IsType<SubagentSettledMessageSource>(notice.Message.Source).Summary);
                    Assert.Equal([summary, "Its closing message:", output, "Structured result: {\"files\":1}"],
                        notice.Message.Content.Select(block => Assert.IsType<TextBlock>(block).Text).ToArray());
                }
                Assert.True(receipt.Seq.Value < notice.Seq.Value);
                originalReceipt = receipt;
                originalNotice = notice;
            }
            finally
            {
                completion.TrySetResult(new([], SubagentStopReason.Aborted));
                await handle.Dispose();
            }
        }
        finally { await ctx.Fiber.DisposeAsync(); }

        var restarted = await DesktopHost.StartAsync(files.Root, path, options);
        var next = restarted.Context;
        try
        {
            var replayStarts = 0;
            await using var registration = next.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!.RegisterProvider(new Backend(_ =>
            {
                Interlocked.Increment(ref replayStarts);
                throw new InvalidOperationException("resume must not start a settled subagent");
            }));
            var restored = await next.Get<AgentRegistry>(AgentRegistry.ServiceName)!.ResumeAsync(next, new() { ResumeSessionId = parentId });
            try
            {
                await restored.Agent.WhenIdleAsync().WaitAsync(timeout);
                var events = restored.Agent.Session.SnapshotEvents();
                var receipt = Assert.Single(events.OfType<ToolResultEvent>());
                var notice = Assert.Single(events.OfType<UserMessageEvent>(), e => e.Message.Source.Kind == "subagent-settled");
                Assert.Equal(originalReceipt.Seq, receipt.Seq);
                Assert.Equal(originalReceipt.Message.Content.ToArray(), receipt.Message.Content.ToArray());
                Assert.Equal(originalNotice.Seq, notice.Seq);
                Assert.Equal(originalNotice.Message.Id, notice.Message.Id);
                Assert.Equal(originalNotice.Message.Source, notice.Message.Source);
                Assert.Equal(originalNotice.Message.Content.ToArray(), notice.Message.Content.ToArray());
                Assert.Equal(0, Volatile.Read(ref replayStarts));
            }
            finally { await restored.Dispose(); }
        }
        finally { await next.Fiber.DisposeAsync(); }
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task HostConfigComposesDelegationOnlyInsideSession(bool configured, bool? enabled)
    {
        using var files = FileSystemFixture.Create("desktop-delegation");
        var path = files.PathOf("config.json");
        await File.WriteAllTextAsync(path, configured ? Config(enabled, "old") : "[]");
        var boot = await DesktopHost.StartAsync(files.Root, path);
        var ctx = boot.Context;
        try
        {
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var handle = await agents.CreateAsync(ctx, new() { SessionId = new("owner") });
            var tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!;
            Assert.DoesNotContain(tools.Schemas(handle.Agent), s => s.Name == "subagent");
            Assert.Equal(enabled == true, tools.Schemas(handle.Agent).Any(s => s.Name == "list_subagent_models"));
            var runtime = ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!;
            await using (runtime.RegisterProvider(new Backend()))
            {
                Assert.Equal(configured, tools.Schemas(handle.Agent).Any(s => s.Name == "subagent"));
                Assert.DoesNotContain(tools.Schemas(), s => s.Name is "subagent" or "list_subagent_models");
            }
            Assert.DoesNotContain(tools.Schemas(handle.Agent), s => s.Name == "subagent");
            await handle.Dispose();
        }
        finally { await ctx.Fiber.DisposeAsync(); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("old")]
    public async Task RestartUsesRecordedAuthorityInsteadOfNewHostRoutes(string? original)
    {
        using var files = FileSystemFixture.Create("desktop-delegation-resume");
        var path = files.PathOf("config.json");
        var options = new DesktopHostOptions { PersistenceRoot = files.PathOf("sessions") };
        var id = new SessionId("resume-me");
        await File.WriteAllTextAsync(path, Config(original != null, "old"));
        var first = await DesktopHost.StartAsync(files.Root, path, options);
        try
        {
            var handle = await first.Context.Get<AgentRegistry>(AgentRegistry.ServiceName)!.CreateAsync(first.Context, new() { SessionId = id });
            handle.Agent.Session.Append(new UnknownSessionEvent(AgentPresetProjectionUnit.EventType,
                new Dictionary<string, object?> { ["agentPreset"] = "coding" }));
            await handle.Dispose();
        }
        finally { await first.Context.Fiber.DisposeAsync(); }

        await File.WriteAllTextAsync(path, Config(true, "new", "old"));
        var next = await DesktopHost.StartAsync(files.Root, path, options);
        try
        {
            var ctx = next.Context;
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var restored = await agents.ResumeAsync(ctx, new() { ResumeSessionId = id });
            var fresh = await agents.CreateAsync(ctx, new() { SessionId = new("fresh") });
            var projections = ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)!;
            Assert.True(projections.TryGetState(restored.Agent.Session, "subagentModelSelectionPolicy", out var prior));
            Assert.Equal(original, prior?[0]?["model"]?.GetValue<string>());
            Assert.Equal(original == null ? 0 : 1, prior?.AsArray().Count ?? 0);
            Assert.True(projections.TryGetState(fresh.Agent.Session, "subagentModelSelectionPolicy", out var current));
            Assert.Equal("new", current?[0]?["model"]?.GetValue<string>());
            Assert.Equal(original != null, ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!.Schemas(restored.Agent)
                .Any(s => s.Name == "list_subagent_models"));
            await fresh.Dispose();
            await restored.Dispose();
        }
        finally { await next.Context.Fiber.DisposeAsync(); }
    }

    [Fact]
    public async Task T3212HostModelSelectionSettingsChangeAppliesToNewSessionsWithoutRestart()
    {
        using var files = FileSystemFixture.Create("desktop-delegation-live-settings");
        var path = files.PathOf("config.json");
        await File.WriteAllTextAsync(path, Config(false));
        var boot = await DesktopHost.StartAsync(files.Root, path,
            new() { LlmAdapters = [new("p", new RouteOnlyAdapter())] });
        var ctx = boot.Context;
        try
        {
            await using var provider = ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!
                .RegisterProvider(new Backend());
            var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!;
            var first = await agents.CreateAsync(ctx, new() { SessionId = new("first") });
            Assert.DoesNotContain(tools.Schemas(first.Agent), s => s.Name == "list_subagent_models");

            await File.WriteAllTextAsync(path, Config(true, "fast"));
            var second = await agents.CreateAsync(ctx, new() { SessionId = new("second") });
            Assert.Contains(tools.Schemas(second.Agent), s => s.Name == "list_subagent_models");
            Assert.DoesNotContain(tools.Schemas(first.Agent), s => s.Name == "list_subagent_models");
            var listed = await tools.ExecuteAsync(new(new ToolCallId("models"), "list_subagent_models",
                new Dictionary<string, object?> { ["provider"] = "p", ["model"] = "fast" },
                new AbortController().Signal, Agent: second.Agent));
            Assert.Contains("p/fast — fast",
                Assert.IsType<string>(Assert.IsType<ToolExecutionResult.Success>(listed.Value).Value),
                StringComparison.Ordinal);
            await first.Dispose();
            await second.Dispose();
        }
        finally { await ctx.Fiber.DisposeAsync(); }
    }

    [Fact]
    public async Task T3213HostLimitsMaxDepthDrivesDepthContextAndRequestMaxDepth()
    {
        using var files = FileSystemFixture.Create("desktop-delegation-live-depth");
        var path = files.PathOf("config.json");
        await File.WriteAllTextAsync(path, ConfigWithLimits(0));
        var boot = await DesktopHost.StartAsync(files.Root, path);
        var ctx = boot.Context;
        try
        {
            ResolvedSubagentStartRequest? request = null;
            await using var provider = ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!
                .RegisterProvider(new Backend(r =>
                {
                    request = r;
                    return Task.FromResult(new SubagentRun(new("child"),
                        Task.FromResult(new SubagentResult([], SubagentStopReason.Completed)),
                        () => ValueTask.CompletedTask));
                }, new(SupportsAgentOptions: true, SupportsDepthLimit: true)));
            var agent = (await ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!
                .CreateAsync(ctx, new() { SessionId = new("depth-owner") })).Agent;
            var prompts = ctx.Get<Dsh.SystemPrompt.SystemPrompt>(Dsh.SystemPrompt.SystemPrompt.ServiceName)!;
            string DepthText() => prompts.Assemble(new() { Scope = agent, Agent = agent }).Contexts
                .FirstOrDefault(c => c.Name == "tool:subagent:depth")?.Text ?? string.Empty;
            Assert.Equal(
                "Delegation depth for `subagent`: current 0, maximum 0, remaining levels 0."
                + " Do not call `subagent` at this depth; carry out the work directly.",
                DepthText());
            var tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!;
            var outcome = await tools.ExecuteAsync(new(new ToolCallId("delegate"), "subagent",
                new Dictionary<string, object?> { ["description"] = "work", ["prompt"] = "do it" },
                new AbortController().Signal, Agent: agent));
            Assert.IsType<ToolExecutionResult.Success>(outcome.Value);
            Assert.Equal(0, request?.MaxDepth);

            await File.WriteAllTextAsync(path, ConfigWithLimits(3));
            Assert.Equal(string.Empty, DepthText());
            outcome = await tools.ExecuteAsync(new(new ToolCallId("delegate2"), "subagent",
                new Dictionary<string, object?> { ["description"] = "work", ["prompt"] = "do it" },
                new AbortController().Signal, Agent: agent));
            Assert.IsType<ToolExecutionResult.Success>(outcome.Value);
            Assert.Equal(3, request?.MaxDepth);
        }
        finally { await ctx.Fiber.DisposeAsync(); }
    }

    [Fact]
    public async Task T3261HostLimitsMaxActiveSubagentsDrivesPoolCapacityLive()
    {
        using var files = FileSystemFixture.Create("desktop-delegation-live-capacity");
        var path = files.PathOf("config.json");
        await File.WriteAllTextAsync(path, ConfigWithCapacity(1));
        var boot = await DesktopHost.StartAsync(files.Root, path);
        var ctx = boot.Context;
        var runs = new List<TaskCompletionSource<SubagentResult>>();
        try
        {
            await using var provider = ctx.Get<SubagentRuntime>(SubagentRuntime.ServiceName)!
                .RegisterProvider(new Backend(r =>
                {
                    var result = new TaskCompletionSource<SubagentResult>(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                    runs.Add(result);
                    return Task.FromResult(new SubagentRun(
                        new($"child-{runs.Count}"), result.Task, () => ValueTask.CompletedTask));
                }, new(SupportsAgentOptions: true)));
            var agent = (await ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!
                .CreateAsync(ctx, new() { SessionId = new("capacity-owner") })).Agent;
            var tools = ctx.Get<ToolRuntime>(ToolRuntime.ServiceName)!;
            async Task<ToolExecutionResult> Delegate(string id) => await tools.ExecuteAsync(new(
                new ToolCallId(id), "subagent",
                new Dictionary<string, object?> { ["description"] = "work", ["prompt"] = "do it" },
                new AbortController().Signal, Agent: agent));

            // 容量 1：第一个物化成功并占住槽位（挂起 run）。
            var first = await Delegate("delegate1");
            Assert.IsType<ToolExecutionResult.Success>(first.Value);
            // 第二个并发物化被配置容量拒绝（非默认 8）。
            var second = await Delegate("delegate2");
            Assert.Contains("active child limit: 1",
                Assert.IsType<ToolExecutionResult.Failure>(second.Value).Error.Message);

            // 实时改配置：容量采样随之变为 2 —— 占 1 槽仍可物化，占满 2 才拒绝。
            await File.WriteAllTextAsync(path, ConfigWithCapacity(2));
            var third = await Delegate("delegate3");
            Assert.IsType<ToolExecutionResult.Success>(third.Value);
            var fourth = await Delegate("delegate4");
            Assert.Contains("active child limit: 2",
                Assert.IsType<ToolExecutionResult.Failure>(fourth.Value).Error.Message);
        }
        finally
        {
            foreach (var run in runs) run.TrySetResult(new([], SubagentStopReason.Aborted));
            await ctx.Fiber.DisposeAsync();
        }
    }

    private static string ConfigWithLimits(int maxDepth) =>
        "[{\"id\":\"delegation\",\"name\":\"desktop-subagent\",\"config\":{\"provider\":\"backend\"}},"
        + "{\"name\":\"desktop-subagent-limits\",\"config\":{\"maxDepth\":" + maxDepth
        + ",\"maxActiveSubagents\":4}}]";

    private static string ConfigWithCapacity(int maxActiveSubagents) =>
        "[{\"id\":\"delegation\",\"name\":\"desktop-subagent\",\"config\":{\"provider\":\"backend\"}},"
        + "{\"name\":\"desktop-subagent-limits\",\"config\":{\"maxDepth\":3"
        + ",\"maxActiveSubagents\":" + maxActiveSubagents + "}}]";

    private static string Config(bool? enabled, params string[] models)
    {
        var config = new Dictionary<string, object> { ["provider"] = "backend" };
        if (enabled.HasValue)
            config["modelSelection"] = new { enabled, allowedModels = models.Select(model => new { provider = "p", model }) };
        return System.Text.Json.JsonSerializer.Serialize(new[] { new { id = "delegation", name = "desktop-subagent", config } });
    }

    private sealed class RouteOnlyAdapter : LlmAdapter
    {
        public override Task<IReadOnlyList<LlmModelInfo>> ListModelsAsync(string provider) =>
            Task.FromResult<IReadOnlyList<LlmModelInfo>>([
                new() { Provider = provider, Id = "fast", Name = "Fast" },
            ]);

        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) => throw new NotSupportedException();
    }

    private sealed class Backend(Func<ResolvedSubagentStartRequest, Task<SubagentRun>>? start = null,
        SubagentCapabilities? capabilities = null) : ISubagentProvider
    {
        public string Name => "backend";
        public bool InheritsParentContext => false;
        public SubagentCapabilities Capabilities => capabilities ?? new(SupportsAgentOptions: true);
        public Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request) =>
            start?.Invoke(request) ?? throw new NotSupportedException();
    }
}
