namespace Dsh.AgentLoop.Tests;

using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra.Fakes;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;
using Dsh.WorkingDirectory;
using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// N037 进程内子代理 provider（fork／spawn）与本地激活链路判据
/// （对齐上游 <c>subagent-fork-in-process</c>／<c>subagent-spawn-in-process</c> 两套 spec 与
/// <c>subagent/src/manager.ts</c> 的 <c>startLocal</c>）。
/// </summary>
public sealed class InProcessSubagentProvidersTests
{
    [Fact]
    public async Task T3225InProcessProvidersAdvertiseUpstreamCapabilitiesAndDefaults()
    {
        var fork = new ForkInProcessProvider();
        Assert.Equal("fork", fork.Name);
        Assert.Equal(ForkInProcessPolicy.Capabilities, fork.Capabilities);
        Assert.True(fork.Capabilities.SupportsAgentOptions);
        Assert.False(fork.Capabilities.SupportsAgentPreset);
        Assert.True(fork.Capabilities.SupportsOutputSchema);
        Assert.True(fork.Capabilities.SupportsDepthLimit);
        Assert.True(fork.InheritsParentContext);
        Assert.True(fork.IsInProcess);
        Assert.False(fork.StartsExternalRuns);
        Assert.Equal("fork", ForkInProcessPolicy.ResolveProviderName(null));
        Assert.Equal("custom-fork", new ForkInProcessProvider("custom-fork").Name);
        Assert.Equal("subagent-fork-in-process", ForkInProcessProvider.ModuleName);

        var spawn = new SpawnInProcessProvider();
        Assert.Equal("spawn", spawn.Name);
        Assert.Equal(SpawnInProcessPolicy.Capabilities, spawn.Capabilities);
        Assert.True(spawn.Capabilities.SupportsAgentOptions);
        Assert.True(spawn.Capabilities.SupportsAgentPreset);
        Assert.True(spawn.Capabilities.SupportsOutputSchema);
        Assert.True(spawn.Capabilities.SupportsDepthLimit);
        Assert.False(spawn.InheritsParentContext);
        Assert.True(spawn.IsInProcess);
        Assert.False(spawn.StartsExternalRuns);
        Assert.Equal("custom-spawn", new SpawnInProcessProvider("custom-spawn").Name);
        Assert.Equal("subagent-spawn-in-process", SpawnInProcessProvider.ModuleName);

        await Assert.ThrowsAsync<NotSupportedException>(() => ((ISubagentProvider)fork).StartAsync(null!));
        await Assert.ThrowsAsync<NotSupportedException>(() => ((ISubagentProvider)spawn).StartAsync(null!));
    }

    [Fact]
    public async Task T3226ProviderRegistrationRejectsProviderWithNeitherStartNorPrepareContinuable()
    {
        var ctx = new Context();
        var runtime = new SubagentRuntime(ctx);
        var error = Assert.Throws<SubagentError>(() => runtime.RegisterProvider(new IncompleteProvider()));
        Assert.Equal("UNSUPPORTED_CAPABILITY", error.Code);
        Assert.Equal("subagent provider \"incomplete\" must implement start or prepareContinuable", error.Message);
        Assert.Null(runtime.FindProvider("incomplete"));

        await using var registration = ForkInProcessProvider.Install(runtime);
        Assert.IsType<ForkInProcessProvider>(runtime.FindProvider("fork"));
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T3227ForkProviderPreparesCompletedTurnPrefixOnly()
    {
        await using var harness = await Harness.StartAsync();
        var provider = new ForkInProcessProvider();
        var request = new SubagentContinuableCreateRequest
        {
            Cwd = "/work",
            SessionId = new SessionId("child"),
            Parent = harness.Parent.Agent,
        };

        var fresh = await provider.PrepareContinuableAsync(request);
        Assert.Null(fresh.Seed);

        await harness.RunParentTurnAsync("parent question");
        var seeded = await provider.PrepareContinuableAsync(request);
        var seed = Assert.IsAssignableFrom<IReadOnlyList<SessionEvent>>(seeded.Seed);
        Assert.NotEmpty(seed);
        Assert.IsType<TurnEndEvent>(seed[^1]);
        Assert.Equal(Enumerable.Range(0, seed.Count).Select(index => (long)index),
            seed.Select(item => item.Seq.Value));
        Assert.Equal(
            string.Join(",", ForkInProcessPolicy.CompletedTurnPrefix(harness.Parent.Agent.Session.SnapshotEvents())
                .Select(item => item.Seq.Value)),
            string.Join(",", seed.Select(item => item.Seq.Value)));
    }

    [Fact]
    public async Task T3228SpawnProviderPreparesFreshChildWithoutSeed()
    {
        await using var harness = await Harness.StartAsync();
        await harness.RunParentTurnAsync("parent question");
        var provider = new SpawnInProcessProvider();
        var prepared = await provider.PrepareContinuableAsync(new SubagentContinuableCreateRequest
        {
            Cwd = "/work",
            SessionId = new SessionId("child"),
            Parent = harness.Parent.Agent,
        });
        Assert.Null(prepared.Seed);
    }

    [Fact]
    public async Task T3229ForkLocalActivationSeedsChildAndPublishesDescriptorCatalogAndLifecycle()
    {
        await using var harness = await Harness.StartAsync();
        await using var registration = ForkInProcessProvider.Install(harness.Runtime);
        await harness.RunParentTurnAsync("parent question");
        var parentPrefix = harness.Parent.Agent.Session.SnapshotEvents();
        var parentPrefixLength = parentPrefix.Count;

        var lifecycle = new List<object>();
        IAgent? seenAtStart = null;
        _ = harness.Ctx.On(SubagentLifecycleEventNames.Start, args =>
        {
            lifecycle.Add(args[0]!);
            if (args[0] is SubagentRunInfo info) seenAtStart = harness.Registry.Get(info.ChildId);
            return null;
        });
        _ = harness.Ctx.On(SubagentLifecycleEventNames.End, args =>
        {
            lifecycle.Add(args[0]!);
            return null;
        });

        var activation = await harness.StartAsync("fork", "child question");
        var child = activation.Handle.Agent;
        var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
        Assert.Equal("child answer", Text(result.Output));
        Assert.Same(child, seenAtStart);

        Assert.Equal(harness.Parent.Agent.Id, child.Session.Header.ParentSession);
        Assert.True(child.Session.Header.IsSeeded);
        Assert.True(child.Session.Header.IsSubagentOrigin);
        Assert.Equal(1L, child.Session.Header.DelegationDepth);
        Assert.Equal("/work", child.Session.Header.Cwd);
        Assert.Equal(parentPrefixLength, child.Session.InheritedEventCount.Value);
        Assert.Equal(1, child.Options.SubagentDepth);

        var childEvents = child.Session.SnapshotEvents();
        Assert.Equal(
            parentPrefix.Select(item => item.Type),
            childEvents.Take(parentPrefixLength).Select(item => item.Type));
        var seededUser = seedTextOf(childEvents.Take(parentPrefixLength).OfType<UserMessageEvent>().First());
        Assert.Contains("parent question", seededUser, StringComparison.Ordinal);
        Assert.Equal(
            2,
            childEvents.OfType<TurnEndEvent>().Count());

        var descriptor = SubagentDescriptors.Fold(childEvents);
        Assert.NotNull(descriptor);
        Assert.Equal(SubagentDescriptorMode.Continuable, descriptor.Mode);
        Assert.Equal("fork", descriptor.Provider);
        Assert.Equal("task", descriptor.Label);

        var catalog = CatalogOf(harness.Parent.Agent.Session);
        Assert.Equal(0, catalog["version"]);
        Assert.Equal(child.Id.Value, catalog["childId"]);
        Assert.Equal(child.Session.Header.CreatedAt, catalog["childCreatedAt"]);
        Assert.Equal("continuable", catalog["mode"]);
        Assert.Equal("task", catalog["label"]);

        var started = Assert.Single(lifecycle.OfType<SubagentRunInfo>());
        Assert.Equal("fork", started.Provider);
        Assert.Equal(child.Id, started.ChildId);
        Assert.True(started.Local);
        var ended = Assert.Single(lifecycle.OfType<SubagentRunEndInfo>());
        Assert.Equal(started.RunId, ended.RunId);
        Assert.Equal("fork", ended.Provider);
        Assert.Equal(child.Id, ended.ChildId);
        Assert.True(ended.Local);
        Assert.Equal(SubagentStopReason.Completed, ended.StopReason);
        Assert.Equal("child answer", Text(ended.Output!));
    }

    [Fact]
    public async Task T3230SpawnLocalActivationStartsFreshWithParentLineageAndDepth()
    {
        await using var harness = await Harness.StartAsync();
        await using var registration = SpawnInProcessProvider.Install(harness.Runtime);
        await harness.RunParentTurnAsync("parent question");
        var parentPrefixLength = harness.Parent.Agent.Session.SnapshotEvents().Count;

        var activation = await harness.StartAsync("spawn", "child prompt");
        var child = activation.Handle.Agent;
        var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
        Assert.Equal("child answer", Text(result.Output));
        Assert.Equal(harness.Parent.Agent.Id, child.Session.Header.ParentSession);
        Assert.False(child.Session.Header.IsSeeded);
        Assert.True(child.Session.Header.IsSubagentOrigin);
        Assert.Equal(1L, child.Session.Header.DelegationDepth);
        Assert.Equal("/work", child.Session.Header.Cwd);
        Assert.Equal(0, child.Session.InheritedEventCount.Value);
        Assert.Equal(1, child.Options.SubagentDepth);

        var ownEvents = child.Session.OwnEvents();
        var firstUser = ownEvents.OfType<UserMessageEvent>().First();
        Assert.Equal("child prompt", seedTextOf(firstUser));
        // 父对话没有进入子日志：子会话的用户消息里不含父任务文本。
        Assert.DoesNotContain(
            ownEvents.OfType<UserMessageEvent>(),
            item => seedTextOf(item).Contains("parent question", StringComparison.Ordinal));

        var descriptor = SubagentDescriptors.Fold(child.Session.SnapshotEvents());
        Assert.NotNull(descriptor);
        Assert.Equal(SubagentDescriptorMode.Continuable, descriptor.Mode);
        Assert.Equal("spawn", descriptor.Provider);
        Assert.Equal("task", descriptor.Label);
        var catalog = CatalogOf(harness.Parent.Agent.Session);
        Assert.Equal("continuable", catalog["mode"]);
        Assert.Equal("task", catalog["label"]);
    }

    [Fact]
    public async Task T3231LocalActivationEnforcesDepthCapBeforeCreatingChild()
    {
        await using var harness = await Harness.StartAsync();
        await using var registration = SpawnInProcessProvider.Install(harness.Runtime);
        var starts = 0;
        var created = 0;
        _ = harness.Ctx.On(SubagentLifecycleEventNames.Start, _ => { starts++; return null; });
        _ = harness.Ctx.On(AgentEventNames.Created, args =>
        {
            if (args[0] is AgentCreatedPayload) created++;
            return null;
        });

        var error = await Assert.ThrowsAsync<SubagentDepth.SubagentDepthException>(
            () => harness.StartAsync("spawn", "child prompt", maxDepth: 0));

        Assert.Equal(SubagentDepth.SubagentDepthFailureKind.ExceedsMaxDepth, error.Kind);
        Assert.Equal("subagent depth 1 exceeds maxDepth 0", error.Message);
        Assert.Equal(0, starts);
        Assert.Equal(0, created);
        Assert.DoesNotContain(harness.Parent.Agent.Session.SnapshotEvents()
            .OfType<UnknownSessionEvent>(), item => item.EventType == SubagentCatalog.EventType);
    }

    [Fact]
    public async Task T3232ForkRejectsPresetWhileSpawnMountsSelectedPreset()
    {
        await using var harness = await Harness.StartAsync();
        await using var forkRegistration = ForkInProcessProvider.Install(harness.Runtime);
        await using var spawnRegistration = SpawnInProcessProvider.Install(harness.Runtime);

        var forkError = await Assert.ThrowsAsync<SubagentError>(
            () => harness.StartAsync("fork", "child prompt", preset: "reviewing"));
        Assert.Equal("UNSUPPORTED_CAPABILITY", forkError.Code);
        Assert.Equal(
            "subagent provider \"fork\" does not support independent agent preset selection",
            forkError.Message);

        var unavailable = await Assert.ThrowsAsync<SubagentError>(
            () => harness.StartAsync("spawn", "child prompt", preset: "reviewing"));
        Assert.Equal("PRESET_UNAVAILABLE", unavailable.Code);
        Assert.Equal("selecting a child agent preset requires the agent-presets service", unavailable.Message);
        Assert.DoesNotContain(harness.Parent.Agent.Session.SnapshotEvents()
            .OfType<UnknownSessionEvent>(), item => item.EventType == SubagentCatalog.EventType);

        var presets = new AgentPresetComposition(harness.Ctx);
        var configured = 0;
        var removePreset = presets.Register("reviewing", null, _ => configured++, harness.Ctx);
        try
        {
            var activation = await harness.StartAsync("spawn", "child prompt", preset: "reviewing");
            var child = activation.Handle.Agent;
            var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(SubagentStopReason.Completed, result.StopReason);
            Assert.Equal(1, configured);
            Assert.Equal("reviewing", child.Session.Header.AgentPreset);
            var selected = Assert.Single(
                child.Session.SnapshotEvents().OfType<UnknownSessionEvent>(),
                item => item.EventType == AgentPresetProjectionUnit.EventType);
            var data = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(selected.Data);
            Assert.Equal("reviewing", data["agentPreset"]);
        }
        finally
        {
            removePreset();
        }
    }

    [Fact]
    public async Task T3233ResolveChildAgentOptionsInheritsRouteAndClearsEffortOnRouteChange()
    {
        var (ctx, registry, _) = SubagentWaiterTests.CreateRegistry();
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent") with
        {
            AgentOptions = new AgentOptions
            {
                Provider = "p",
                Model = "m1",
                ReasoningEffort = new ReasoningEffortId("high"),
                MaxTokens = 123,
            },
        });

        var inherited = SubagentRuntime.ResolveChildAgentOptions(parent.Agent, null, 2);
        Assert.Equal("p", inherited.Provider);
        Assert.Equal("m1", inherited.Model);
        Assert.Equal(new ReasoningEffortId("high"), inherited.ReasoningEffort);
        Assert.Equal(123, inherited.MaxTokens);
        Assert.Equal(2, inherited.SubagentDepth);

        var changed = SubagentRuntime.ResolveChildAgentOptions(
            parent.Agent, new AgentOptions { Model = "m2" }, 1);
        Assert.Equal("p", changed.Provider);
        Assert.Equal("m2", changed.Model);
        Assert.Null(changed.ReasoningEffort);
        Assert.Equal(123, changed.MaxTokens);
        Assert.Equal(1, changed.SubagentDepth);

        var explicitEffort = SubagentRuntime.ResolveChildAgentOptions(
            parent.Agent, new AgentOptions { Model = "m2", ReasoningEffort = new ReasoningEffortId("low") }, 1);
        Assert.Equal(new ReasoningEffortId("low"), explicitEffort.ReasoningEffort);

        var sameRoute = SubagentRuntime.ResolveChildAgentOptions(parent.Agent, new AgentOptions(), 1);
        Assert.Equal(new ReasoningEffortId("high"), sameRoute.ReasoningEffort);

        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T3234LocalActivationCapturesStructuredOutputThroughProvider()
    {
        await using var harness = await Harness.StartAsync(static options =>
            options.SessionId == "parent" ? Text("parent answer") : StructuredAnswer(9));
        await using var registration = SpawnInProcessProvider.Install(harness.Runtime);
        var schema = JsonNode.Parse("""
            {"type":"object","properties":{"answer":{"type":"number"}},"required":["answer"]}
            """)!.AsObject();

        var activation = await harness.StartAsync("spawn", "produce the answer", outputSchema: schema);
        var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
        Assert.Equal(9L, Assert.IsType<JsonObject>(result.Structured)["answer"]!.GetValue<long>());
        var attachment = StructuredSubagentOutput.For(activation.Handle.Agent);
        Assert.NotNull(attachment);
        Assert.Equal(9L, attachment.Captured!["answer"]!.GetValue<long>());
    }

    [Fact]
    public async Task T3235ForkChildDoesNotBorrowSeededParentOutputWhenItProducesNothing()
    {
        await using var harness = await Harness.StartAsync(static options =>
            options.SessionId == "parent" ? Text("parent stale") : EmptyStop());
        await using var registration = ForkInProcessProvider.Install(harness.Runtime);
        await harness.RunParentTurnAsync("parent question");

        var activation = await harness.StartAsync("fork", "child question");
        var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
        Assert.Empty(result.Output);
    }

    [Fact]
    public async Task T3236UnregisteredProviderBlocksNewStartsWhileAcceptedRunLives()
    {
        await using var harness = await Harness.StartAsync();
        var registration = SpawnInProcessProvider.Install(harness.Runtime);
        var activation = await harness.StartAsync("spawn", "child prompt");

        await registration.DisposeAsync();
        Assert.Null(harness.Runtime.FindProvider("spawn"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => harness.StartAsync("spawn", "second prompt"));
        Assert.Contains("subagent provider \"spawn\" is not registered", error.Message, StringComparison.Ordinal);

        var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
    }

    [Fact]
    public async Task T3237CancelledOrStaleParentLocalStartPublishesNothing()
    {
        await using var harness = await Harness.StartAsync();
        await using var registration = SpawnInProcessProvider.Install(harness.Runtime);
        var lifecycle = new List<object>();
        var created = 0;
        _ = harness.Ctx.On(SubagentLifecycleEventNames.Start, args => { lifecycle.Add(args[0]!); return null; });
        _ = harness.Ctx.On(AgentEventNames.Created, args =>
        {
            if (args[0] is AgentCreatedPayload) created++;
            return null;
        });

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => harness.StartAsync("spawn", "child prompt", cancellationToken: cancelled.Token));
        Assert.Equal(0, created);

        var stale = await harness.Registry.CreateAsync(harness.Ctx, new CreateAgentOptions
        {
            SessionId = new SessionId("stale-parent"),
            AgentOptions = new AgentOptions { Provider = "mock", Model = "mock" },
        });
        await stale.Dispose();
        var createdAfterStale = created;
        var error = await Assert.ThrowsAsync<SubagentError>(() => harness.Runtime.StartLocalProviderAsync(
            harness.Ctx,
            "spawn",
            new SubagentStartRequest
            {
                Parent = stale.Agent,
                Prompt = [new TextBlock("child prompt")],
                Label = "task",
            },
            SubagentDelivery.Caller,
            CancellationToken.None));
        Assert.Equal("UNAUTHORIZED", error.Code);
        Assert.Equal("subagent creation requires the exact live parent agent", error.Message);

        Assert.Empty(lifecycle);
        Assert.Equal(createdAfterStale, created);
        Assert.DoesNotContain(harness.Parent.Agent.Session.SnapshotEvents()
            .OfType<UnknownSessionEvent>(), item => item.EventType == SubagentCatalog.EventType);
    }

    [Fact]
    public async Task T3238ReturnGuidanceAppendedOnlyForParentDeliveryWithAdjacentSendMessage()
    {
        await using var harness = await Harness.StartAsync();
        await using var registration = SpawnInProcessProvider.Install(harness.Runtime);
        var control = SubagentControlTools.Install(harness.Ctx);

        var caller = await harness.StartAsync("spawn", "caller task", SubagentDelivery.Caller);
        var callerResult = await caller.Result.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SubagentStopReason.Completed, callerResult.StopReason);
        Assert.Equal("caller task", FirstUserText(caller.Handle.Agent));

        var parent = await harness.StartAsync("spawn", "parent task", SubagentDelivery.Parent);
        var parentResult = await parent.Result.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SubagentStopReason.Completed, parentResult.StopReason);
        var guided = FirstUserText(parent.Handle.Agent);
        Assert.Contains("Your parent agent id is \"parent\".", guided, StringComparison.Ordinal);
        Assert.Contains(
            "send_message({ agent_id: \"parent\", message: \"<self-contained result>\" })",
            guided,
            StringComparison.Ordinal);
        Assert.Contains("does not end your turn.", guided, StringComparison.Ordinal);

        control.Dispose();
        var unguided = await harness.StartAsync("spawn", "parent task", SubagentDelivery.Parent);
        var unguidedResult = await unguided.Result.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SubagentStopReason.Completed, unguidedResult.StopReason);
        Assert.Equal("parent task", FirstUserText(unguided.Handle.Agent));
    }

    [Fact]
    public async Task T3239LocalActivationExposesDelegationContextWithoutStructuredToolLeak()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var harness = await Harness.StartAsync(options =>
            options.SessionId == "parent"
                ? Text("parent answer")
                : GatedText("child answer", entered, release));
        await using var registration = ForkInProcessProvider.Install(harness.Runtime);
        await harness.RunParentTurnAsync("parent question");

        var activation = await harness.StartAsync("fork", "child question");
        var child = activation.Handle.Agent;
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var context = Assert.Single(
                harness.Prompts.Assemble(new AssembleContext { Scope = child, Agent = child }).Contexts,
                item => item.Name == "subagent:delegation");
            Assert.Equal(
                "You are a delegated subagent: your permission scope was fixed when you were started and cannot be "
                + "widened from inside this session — operations that require approval are rejected automatically. "
                + "When the task needs access beyond that scope, do not retry the denied operation; state the "
                + "limitation in your reply so the delegating agent can handle it.",
                context.Text);
            Assert.Null(harness.Tools.Get("structured_output", child));
            Assert.Null(harness.Tools.Get("structured_output"));
        }
        finally
        {
            release.TrySetResult();
        }

        var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SubagentStopReason.Completed, result.StopReason);
    }

    [Fact]
    public async Task T3240ProviderKindRoutingRejectsMismatchedEntryPoints()
    {
        await using var harness = await Harness.StartAsync();
        await using var forkRegistration = ForkInProcessProvider.Install(harness.Runtime);
        await using var externalRegistration = harness.Runtime.RegisterProvider(new ExternalStubProvider());
        var request = new SubagentStartRequest
        {
            Parent = harness.Parent.Agent,
            Prompt = [new TextBlock("child prompt")],
            Label = "task",
        };

        var externalError = await Assert.ThrowsAsync<SubagentError>(() => harness.Runtime.StartExternalAsync(
            harness.Ctx, "fork", request, SubagentDelivery.Caller, CancellationToken.None));
        Assert.Equal("UNSUPPORTED_CAPABILITY", externalError.Code);
        Assert.Equal("subagent provider \"fork\" does not start external runs", externalError.Message);

        var localError = await Assert.ThrowsAsync<SubagentError>(
            () => harness.StartAsync("external-stub", "child prompt"));
        Assert.Equal("UNSUPPORTED_CAPABILITY", localError.Code);
        Assert.Equal("subagent provider \"external-stub\" does not run local children", localError.Message);
    }

    private static string Text(IReadOnlyList<ContentBlock> blocks) =>
        string.Concat(blocks.OfType<TextBlock>().Select(block => block.Text));

    private static string seedTextOf(UserMessageEvent message) =>
        string.Concat(message.Message.Content.OfType<TextBlock>().Select(block => block.Text));

    private static string FirstUserText(IAgent child) =>
        seedTextOf(child.Session.OwnEvents().OfType<UserMessageEvent>().First());

    private static Dictionary<string, object?> CatalogOf(Session parent)
    {
        var catalog = Assert.Single(parent.SnapshotEvents().OfType<UnknownSessionEvent>(),
            item => item.EventType == SubagentCatalog.EventType);
        return Assert.IsType<Dictionary<string, object?>>(catalog.Data);
    }

    private static async IAsyncEnumerable<StreamChunk> Text(string text)
    {
        yield return new BlockStartChunk(0, "text");
        yield return new TextDeltaChunk(0, text);
        yield return new BlockEndChunk(0, new TextBlock(text));
        yield return new FinishChunk(StopFinish.Instance);
        await Task.CompletedTask;
    }

    private static async IAsyncEnumerable<StreamChunk> GatedText(
        string text, TaskCompletionSource entered, TaskCompletionSource release)
    {
        entered.TrySetResult();
        await release.Task.ConfigureAwait(false);
        yield return new BlockStartChunk(0, "text");
        yield return new TextDeltaChunk(0, text);
        yield return new BlockEndChunk(0, new TextBlock(text));
        yield return new FinishChunk(StopFinish.Instance);
    }

    private static async IAsyncEnumerable<StreamChunk> EmptyStop()
    {
        yield return new FinishChunk(StopFinish.Instance);
        await Task.CompletedTask;
    }

    private static async IAsyncEnumerable<StreamChunk> StructuredAnswer(int answer)
    {
        var json = "{\"answer\":" + answer + "}";
        var id = new ToolCallId("structured");
        yield return new BlockStartChunk(0, "tool-call");
        yield return new ToolCallDeltaChunk(0, id, "structured_output", json);
        yield return new BlockEndChunk(0, new ToolCallBlock(id, "structured_output", json));
        yield return new FinishChunk(ToolCallsFinish.Instance);
        await Task.CompletedTask;
    }

    private sealed class IncompleteProvider : ISubagentProvider
    {
        public string Name => "incomplete";
        public SubagentCapabilities Capabilities { get; } = new();
        public bool InheritsParentContext => false;
        public bool StartsExternalRuns => false;
    }

    private sealed class ExternalStubProvider : ISubagentProvider
    {
        public string Name => "external-stub";
        public SubagentCapabilities Capabilities { get; } = new();
        public bool InheritsParentContext => false;
        public Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request) =>
            throw new NotSupportedException("external stub must not be started");
    }

    private sealed class HarnessAdapter(Func<GenerateOptions, IAsyncEnumerable<StreamChunk>> stream) : LlmAdapter
    {
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) => stream(options);
    }

    private sealed class Harness : IAsyncDisposable
    {
        private Harness(Context ctx, AgentRegistry registry, AgentLoop loop, SubagentRuntime runtime,
            ToolRuntime tools, PromptService prompts, AgentHandle parent)
        {
            Ctx = ctx;
            Registry = registry;
            Loop = loop;
            Runtime = runtime;
            Tools = tools;
            Prompts = prompts;
            Parent = parent;
        }

        internal Context Ctx { get; }
        internal AgentRegistry Registry { get; }
        internal AgentLoop Loop { get; }
        internal SubagentRuntime Runtime { get; }
        internal ToolRuntime Tools { get; }
        internal PromptService Prompts { get; }
        internal AgentHandle Parent { get; }

        internal static async Task<Harness> StartAsync(
            Func<GenerateOptions, IAsyncEnumerable<StreamChunk>>? stream = null,
            AgentOptions? parentOptions = null)
        {
            var ctx = new Context();
            await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
            await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
            await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();
            var registry = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var prompts = new PromptService(ctx, new SystemPromptConfig());
            var tools = new ToolRuntime(ctx, new ToolRuntimeConfig(Mode: ToolPresentationMode.Native));
            var llm = new LlmRuntime(ctx);
            var adapter = new HarnessAdapter(stream ?? DefaultStream);
            _ = llm.RegisterAdapter(["mock"], adapter);
            var files = new InMemoryFileSystem();
            files.CreateDirectory("/work");
            ctx.Provide(WorkingDirectoryService.FileSystemServiceName, files);
            _ = new WorkingDirectoryService(ctx, "/work");
            var loop = new AgentLoop(ctx, new AgentLoopConfig(),
                ctx.Get<SessionStore>(SessionStore.ServiceName)!,
                registry,
                ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)!,
                llm, prompts);
            var runtime = new SubagentRuntime(ctx);
            var parent = await registry.CreateAsync(ctx, new CreateAgentOptions
            {
                SessionId = new SessionId("parent"),
                AgentOptions = parentOptions ?? new AgentOptions { Provider = "mock", Model = "mock" },
            });
            return new Harness(ctx, registry, loop, runtime, tools, prompts, parent);
        }

        internal async Task RunParentTurnAsync(string text)
        {
            Parent.Agent.Followup(Messages.CreateUserMessage([new TextBlock(text)]));
            await Parent.Agent.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }

        internal Task<SubagentActivation> StartAsync(
            string provider,
            string prompt,
            SubagentDelivery delivery = SubagentDelivery.Caller,
            CancellationToken cancellationToken = default,
            int? maxDepth = null,
            string? preset = null,
            AgentOptions? agentOptions = null,
            JsonObject? outputSchema = null)
        {
            return Runtime.StartLocalProviderAsync(
                Ctx,
                provider,
                new SubagentStartRequest
                {
                    Parent = Parent.Agent,
                    Prompt = [new TextBlock(prompt)],
                    Label = "task",
                    MaxDepth = maxDepth,
                    AgentPreset = preset,
                    AgentOptions = agentOptions,
                    OutputSchema = outputSchema,
                },
                delivery,
                cancellationToken);
        }

        internal IEnumerable<string?> AgentIds() => [];

        public async ValueTask DisposeAsync()
        {
            await Parent.Dispose();
            await Loop.DisposeAsync();
            await Ctx.Fiber.DisposeAsync();
        }

        private static IAsyncEnumerable<StreamChunk> DefaultStream(GenerateOptions options) =>
            options.SessionId == "parent" ? Text("parent answer") : Text("child answer");
    }
}
