namespace Dsh.AgentLoop.Tests;

using System.Text.Json.Nodes;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;

public sealed class SubagentRuntimeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalSettlementUsesTheInboxForTheParentState(bool parentRunning)
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var parentAgent = Assert.IsType<SubagentWaiterTests.FakeAgent>(parent.Agent);
        parentAgent.CompleteWork();
        if (parentRunning)
            parentAgent.Status = AgentStatus.Running;
        var activation = await new SubagentRuntime(ctx).StartLocalAsync(
            ctx, parent.Agent, SubagentWaiterTests.NewOptions("child"), SubagentWaiterTests.ParkedMessage("initial"));
        try
        {
            factory.BySession["child"].CompleteWork();
            await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Empty(parentRunning ? parent.Agent.Inbox.NextTurn : parent.Agent.Inbox.NextStep);
            Assert.Contains(parentRunning ? parent.Agent.Inbox.NextStep : parent.Agent.Inbox.NextTurn,
                message => message.Source is SubagentSettledMessageSource { SenderSessionId: "child" });
        }
        finally
        {
            await activation.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task LocalSettlementDuringTeardownInjectsWithoutWakingTheParent()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var parentAgent = Assert.IsType<SubagentWaiterTests.FakeAgent>(parent.Agent);
        parentAgent.CompleteWork();
        var activation = await new SubagentRuntime(ctx).StartLocalAsync(
            ctx, parent.Agent, SubagentWaiterTests.NewOptions("child"), SubagentWaiterTests.ParkedMessage("initial"));
        try
        {
            registry.SubagentLifecycle.BeginDrainDescendants([parent.Agent], [parent.Agent]);
            factory.BySession["child"].CompleteWork();
            await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Contains(parent.Agent.Inbox.NextStep,
                message => message.Source is SubagentSettledMessageSource { SenderSessionId: "child" });
            Assert.Empty(parent.Agent.Inbox.NextTurn);
            Assert.Equal(AgentStatus.Idle, parent.Agent.Status);
        }
        finally
        {
            await activation.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task LocalSettlementWakesAResidentParentActivation()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        var root = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("root"));
        Assert.IsType<SubagentWaiterTests.FakeAgent>(root.Agent).CompleteWork();
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent", root.Agent));
        var parentAgent = Assert.IsType<SubagentWaiterTests.FakeAgent>(parent.Agent);
        parentAgent.CompleteWork();
        var activation = await new SubagentRuntime(ctx).StartLocalAsync(
            ctx, parent.Agent, SubagentWaiterTests.NewOptions("child"), SubagentWaiterTests.ParkedMessage("initial"));
        try
        {
            factory.BySession["child"].CompleteWork();
            await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Contains(parent.Agent.Inbox.NextTurn,
                message => message.Source is SubagentSettledMessageSource { SenderSessionId: "child" });
            Assert.Equal(AgentStatus.Running, parent.Agent.Status);
        }
        finally
        {
            await activation.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2568StartLocalReturnsTheChildAfterInitialFollowup()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var message = SubagentWaiterTests.ParkedMessage("initial");
        var runtime = new SubagentRuntime(ctx);

        var activation = await runtime.StartLocalAsync(
            ctx, parent.Agent, SubagentWaiterTests.NewOptions("child"), message);

        Assert.Equal(new SessionId("child"), activation.ChildId);
        Assert.Same(parent.Agent, factory.LastCreateOptions!.ParentAgent);
        Assert.Contains(message, factory.BySession["child"].Inbox.NextTurn);
        Assert.DoesNotContain(factory.BySession["child"].Session.SnapshotEvents(),
            e => e.Type == SubagentDescriptors.EventType);
        await activation.DisposeAsync();
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task OptInDescriptorIsWrittenBeforeInitialUserMessage()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        factory.SeedCreatedAgents = false;
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var initial = SubagentWaiterTests.ParkedMessage("initial");
        // The fake inbox signals delivery without logging it. Record the user event at delivery.
        _ = ctx.On(AgentInboxEvents.Inserted, _ =>
        {
            factory.BySession["child"].Session.Append(new UserMessageEvent(initial) { SurfaceOp = SurfaceOp.Append });
            return null;
        });
        try
        {
            await using var activation = await new SubagentRuntime(ctx).StartLocalAsync(
                ctx, parent.Agent, SubagentWaiterTests.NewOptions("child") with
                {
                    ContinuationDescriptor = new(Mode: SubagentDescriptorMode.Continuable, Provider: "spawn", Label: "child task"),
                }, initial);
            var events = factory.BySession["child"].Session.SnapshotEvents();
            var descriptor = Assert.IsType<UnknownSessionEvent>(Assert.Single(events, e => e.Type == SubagentDescriptors.EventType));
            var payload = JsonNodes.To(descriptor.Data)!.AsObject();
            Assert.Equal("continuable", payload["mode"]!.GetValue<string>());
            Assert.Equal("spawn", payload["provider"]!.GetValue<string>());
            Assert.Equal("child task", SubagentDescriptors.Parse(payload)!.Label);
            Assert.True(descriptor.Seq.Value < Assert.Single(events.OfType<UserMessageEvent>()).Seq.Value);
        }
        finally
        {
            await parent.Dispose();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("""{"version":3,"mode":"one-shot","provider":"spawn"}""")]
    [InlineData("""{"version":3,"mode":"continuable","provider":"spawn","label":"child","toolFilter":{"allow":[]}}""")]
    [InlineData("""{"version":3,"mode":"continuable","provider":"spawn","label":"child","agentProvider":"local","agentModel":"chat","agentReasoningEffort":"high","persona":"reviewer","toolFilter":{"allow":["read"],"deny":["bash"]}}""")]
    public void DescriptorPayloadRoundTripsWithoutInventingAbsentFields(string json)
    {
        var expected = JsonNode.Parse(json)!;
        var payload = SubagentDescriptors.ToPayload(SubagentDescriptors.Parse(expected)!);
        Assert.True(JsonNode.DeepEquals(expected, payload));
        Assert.NotNull(SubagentDescriptors.Parse(payload));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CannotEncodeAnUnreadableContinuationDescriptor(bool emptyFilter)
    {
        var descriptor = SubagentDescriptors.Snapshot(new SubagentDescriptor(
            Provider: "spawn", Label: emptyFilter ? "child" : null,
            ToolFilter: emptyFilter ? new() : null));
        Assert.Throws<SubagentDescriptorException>(() => SubagentDescriptors.ToPayload(descriptor));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T2569InitialFollowupFailureDisposesTheCreatedHandleAndPreservesTheFailure(bool optIn)
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var failure = new InvalidOperationException("initial followup failed");
        factory.FollowupFailure = failure;
        var runtime = new SubagentRuntime(ctx);

        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => runtime.StartLocalAsync(
                    ctx,
                    parent.Agent,
                    SubagentWaiterTests.NewOptions("child") with
                    {
                        ContinuationDescriptor = optIn ? new(Mode: SubagentDescriptorMode.Continuable, Provider: "spawn", Label: "child task") : null,
                    },
                    SubagentWaiterTests.ParkedMessage("initial")));

            Assert.Same(failure, error);
            Assert.Null(registry.Get(new SessionId("child")));
            Assert.Equal(optIn, SubagentDescriptors.Fold(factory.BySession["child"].Session.SnapshotEvents()) is not null);
        }
        finally
        {
            if (factory.Handles.TryGetValue("child", out var handle))
            {
                await handle.Dispose();
            }

            await parent.Dispose();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2572ResultCompletesOnlyAfterTheExactHandleIsDisposed()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        factory.SeedCreatedAgents = false;
        factory.PauseDispose = true;
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        var activation = await runtime.StartLocalAsync(
            ctx,
            parent.Agent,
            SubagentWaiterTests.NewOptions("child"),
            SubagentWaiterTests.ParkedMessage("initial"));
        var child = factory.BySession["child"];

        child.CompleteWork();
        try
        {
            await factory.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Null(registry.Get(activation.ChildId));
            Assert.False(activation.Result.IsCompleted);

            factory.ReleaseDispose.TrySetResult();
            await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(["child"], factory.DisposedIds.ToArray());
            Assert.Null(registry.Get(new SessionId("child")));
        }
        finally
        {
            factory.ReleaseDispose.TrySetResult();
            await parent.Dispose();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2573ParkedInputKeepsTheActivationResidentUntilNewWorkSettles()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        factory.SeedCreatedAgents = false;
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        var activation = await runtime.StartLocalAsync(
            ctx,
            parent.Agent,
            SubagentWaiterTests.NewOptions("child"),
            SubagentWaiterTests.ParkedMessage("initial"));
        var child = factory.BySession["child"];
        var parked = SubagentWaiterTests.ParkedMessage("parked");

        child.FinishInitialWorkAndPark(parked);
        Assert.False(activation.Result.IsCompleted);
        Assert.Same(child, registry.Get(activation.ChildId));
        Assert.Contains(parked, child.Inbox.NextTurn);

        child.CompleteWork();
        await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Null(registry.Get(activation.ChildId));
        await parent.Dispose();
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2574LiveDescendantsPreventNaturalActivationSettlement()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        factory.SeedCreatedAgents = false;
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        var activation = await runtime.StartLocalAsync(
            ctx,
            parent.Agent,
            SubagentWaiterTests.NewOptions("child"),
            SubagentWaiterTests.ParkedMessage("initial"));
        var child = factory.BySession["child"];
        var grandchild = await registry.CreateAsync(
            ctx,
            SubagentWaiterTests.NewOptions("grandchild", child));
        child.CompleteWork();

        Assert.False(activation.Result.IsCompleted);
        await grandchild.Dispose();
        await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Null(registry.Get(activation.ChildId));
        await parent.Dispose();
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2575ConcurrentDisposeCallsShareTheSameActivationClose()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        factory.SeedCreatedAgents = false;
        factory.PauseDispose = true;
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        var activation = await runtime.StartLocalAsync(
            ctx,
            parent.Agent,
            SubagentWaiterTests.NewOptions("child"),
            SubagentWaiterTests.ParkedMessage("initial"));

        try
        {
            var first = activation.DisposeAsync();
            await factory.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var second = activation.DisposeAsync();

            Assert.Same(first, second);
            Assert.Equal(["child"], factory.DisposedIds.ToArray());

            factory.ReleaseDispose.TrySetResult();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(2));
            var replacement = await registry.CreateAsync(
                ctx,
                SubagentWaiterTests.NewOptions("child", parent.Agent));

            await activation.DisposeAsync();

            Assert.Same(replacement.Agent, registry.Get(activation.ChildId));
            Assert.Equal(1, factory.DisposeCount);
            await replacement.Dispose();
        }
        finally
        {
            factory.ReleaseDispose.TrySetResult();
            await parent.Dispose();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2576DisposalFailureDoesNotEraseCapturedResult()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        factory.SeedCreatedAgents = false;
        var warnings = new WarningSink();
        ctx.Logger.AddSink(warnings);
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        var explicitActivation = await runtime.StartLocalAsync(
            ctx,
            parent.Agent,
            SubagentWaiterTests.NewOptions("explicit-child"),
            SubagentWaiterTests.ParkedMessage("initial"));
        var explicitFailure = new InvalidOperationException("explicit disposal failed");
        factory.DisposeFailure = explicitFailure;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            explicitActivation.DisposeAsync);
        var explicitResult = await explicitActivation.Result.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Same(explicitFailure, error);
        Assert.Equal(SubagentStopReason.Completed, explicitResult.StopReason);
        factory.DisposeFailure = null;
        await factory.Handles["explicit-child"].Dispose();

        var naturalActivation = await runtime.StartLocalAsync(
            ctx,
            parent.Agent,
            SubagentWaiterTests.NewOptions("natural-child"),
            SubagentWaiterTests.ParkedMessage("initial"));
        factory.DisposeFailure = new InvalidOperationException("natural disposal failed");
        factory.BySession["natural-child"].CompleteWork();
        var naturalResult = await naturalActivation.Result.WaitAsync(TimeSpan.FromSeconds(2));
        await warnings.WarningReceived.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(SubagentStopReason.Completed, naturalResult.StopReason);
        Assert.Contains(
            warnings.Messages,
            message => message.Contains("natural settlement failed", StringComparison.Ordinal));

        factory.DisposeFailure = null;
        await factory.Handles["natural-child"].Dispose();
        await parent.Dispose();
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task T2580SettlementFailureDoesNotCompleteResultBeforeCleanup()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        factory.SeedCreatedAgents = false;
        factory.PauseDispose = true;
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var activation = await new SubagentRuntime(ctx).StartLocalAsync(
            ctx,
            parent.Agent,
            SubagentWaiterTests.NewOptions("child"),
            SubagentWaiterTests.ParkedMessage("initial"));

        try
        {
            var lifecycleShutdown = registry.SubagentLifecycle.DisposeAsync();
            await factory.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.False(activation.Result.IsCompleted);

            factory.ReleaseDispose.TrySetResult();
            await activation.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(2));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => activation.Result.WaitAsync(TimeSpan.FromSeconds(2)));
            await lifecycleShutdown.WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            factory.ReleaseDispose.TrySetResult();
            await parent.Dispose();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2581SettlementLeaseRejectsNewDescendantMaterialization()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        factory.SeedCreatedAgents = false;
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var activation = await new SubagentRuntime(ctx).StartLocalAsync(
            ctx,
            parent.Agent,
            SubagentWaiterTests.NewOptions("child"),
            SubagentWaiterTests.ParkedMessage("initial"));
        var lifecycle = registry.SubagentLifecycle;
        var child = factory.BySession["child"];
        var snapshot = lifecycle.CaptureDescendants(child);
        var settlement = lifecycle.BeginSettlement(child, snapshot.Version);
        Assert.NotNull(settlement);
        AgentHandle? unexpectedHandle = null;

        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                unexpectedHandle = await registry.CreateAsync(
                    ctx,
                    SubagentWaiterTests.NewOptions("grandchild", child))
                    .WaitAsync(TimeSpan.FromSeconds(2));
            });
        }
        finally
        {
            settlement.Dispose();
            if (unexpectedHandle is not null)
            {
                await unexpectedHandle.Dispose().WaitAsync(TimeSpan.FromSeconds(2));
            }

            await activation.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(2));
            await parent.Dispose().WaitAsync(TimeSpan.FromSeconds(2));
            await ctx.Fiber.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(2));
        }
    }

    [Fact]
    public async Task T2583InputInsertedAfterSettlementFailsTheResultAfterCleanup()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        factory.SeedCreatedAgents = false;
        factory.PauseDispose = true;
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var activation = await new SubagentRuntime(ctx).StartLocalAsync(
            ctx,
            parent.Agent,
            SubagentWaiterTests.NewOptions("child"),
            SubagentWaiterTests.ParkedMessage("initial"));
        var child = factory.BySession["child"];
        var lifecycle = registry.SubagentLifecycle;
        var snapshot = lifecycle.CaptureDescendants(child);
        var settlement = lifecycle.BeginSettlement(child, snapshot.Version);
        Assert.NotNull(settlement);

        try
        {
            child.Inject(SubagentWaiterTests.ParkedMessage("late"));
            var closing = activation.CloseNaturallyAsync(settlement);
            await factory.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.False(activation.Result.IsCompleted);

            factory.ReleaseDispose.TrySetResult();
            await closing.WaitAsync(TimeSpan.FromSeconds(2));
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(
                () => activation.Result.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Contains("new input", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            settlement.Dispose();
            factory.ReleaseDispose.TrySetResult();
            await parent.Dispose();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2584AgentErrorDuringInitialFollowupIsCaptured()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        factory.SeedCreatedAgents = false;
        factory.ErrorOnFollowup = new InvalidOperationException("initial followup failed");
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));

        try
        {
            var activation = await new SubagentRuntime(ctx).StartLocalAsync(
                ctx,
                parent.Agent,
                SubagentWaiterTests.NewOptions("child"),
                SubagentWaiterTests.ParkedMessage("initial"));
            var child = factory.BySession["child"];
            child.CompleteWork();

            var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(SubagentStopReason.Error, result.StopReason);
            Assert.Null(registry.Get(activation.ChildId));
        }
        finally
        {
            if (factory.Handles.TryGetValue("child", out var handle)) await handle.Dispose();
            await parent.Dispose();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2585UnrepresentedFailureAllowsNaturalSettlementWithParkedInput()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        factory.SeedCreatedAgents = false;
        factory.ErrorOnFollowup = new InvalidOperationException("initial followup failed");
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));

        try
        {
            var activation = await new SubagentRuntime(ctx).StartLocalAsync(
                ctx,
                parent.Agent,
                SubagentWaiterTests.NewOptions("child"),
                SubagentWaiterTests.ParkedMessage("initial"));
            var child = factory.BySession["child"];
            var parked = SubagentWaiterTests.ParkedMessage("parked");
            child.FinishInitialWorkAndPark(parked);

            var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(SubagentStopReason.Error, result.StopReason);
            Assert.Contains(parked, child.Inbox.NextTurn);
            Assert.Null(registry.Get(activation.ChildId));
        }
        finally
        {
            if (factory.Handles.TryGetValue("child", out var handle)) await handle.Dispose();
            await parent.Dispose();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2586CommittedTurnEndAtOrAfterFailureOffsetClearsFailure()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        factory.SeedCreatedAgents = false;
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var activation = await new SubagentRuntime(ctx).StartLocalAsync(
            ctx,
            parent.Agent,
            SubagentWaiterTests.NewOptions("child"),
            SubagentWaiterTests.ParkedMessage("initial"));
        var child = factory.BySession["child"];

        try
        {
            child.Session.Append(new TurnStartEvent(1));
            child.EmitError(new InvalidOperationException("child failed"));
            child.AppendAndEmit(new TurnEndEvent(1, new CompletedTurnEnd()));
            child.FinishInitialWorkAndPark(SubagentWaiterTests.ParkedMessage("parked"));
            Assert.False(activation.Result.IsCompleted);
            child.CompleteWork();

            var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(SubagentStopReason.Completed, result.StopReason);
            Assert.Null(registry.Get(activation.ChildId));
        }
        finally
        {
            if (factory.Handles.TryGetValue("child", out var handle)) await handle.Dispose();
            await parent.Dispose();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2587ForeignAgentErrorDoesNotSetActivationFailure()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        factory.SeedCreatedAgents = false;
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var activation = await new SubagentRuntime(ctx).StartLocalAsync(
            ctx,
            parent.Agent,
            SubagentWaiterTests.NewOptions("child"),
            SubagentWaiterTests.ParkedMessage("initial"));
        var child = factory.BySession["child"];

        try
        {
            child.FinishInitialWorkAndPark(SubagentWaiterTests.ParkedMessage("parked"));
            AgentEvents.For(ctx, parent.Agent).EmitError(
                1, 1, new InvalidOperationException("parent failed"));
            Assert.False(activation.Result.IsCompleted);

            child.EmitError(new InvalidOperationException("child failed"));
            var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(SubagentStopReason.Error, result.StopReason);
            Assert.Null(registry.Get(activation.ChildId));
        }
        finally
        {
            if (factory.Handles.TryGetValue("child", out var handle)) await handle.Dispose();
            await parent.Dispose();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2588ForeignOrOlderSessionEventsDoNotClearFailure()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        factory.SeedCreatedAgents = false;
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var activation = await new SubagentRuntime(ctx).StartLocalAsync(
            ctx,
            parent.Agent,
            SubagentWaiterTests.NewOptions("child"),
            SubagentWaiterTests.ParkedMessage("initial"));
        var child = factory.BySession["child"];

        try
        {
            child.Session.Append(new TurnStartEvent(1));
            child.EmitError(new InvalidOperationException("child failed"));
            ctx.Emit(
                SessionStore.EventEvent,
                child.Session,
                new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = new SessionSeq(0) });
            ctx.Emit(
                SessionStore.EventEvent,
                child.Session,
                new TurnStartEvent(2) { Seq = new SessionSeq(1) });
            ctx.Emit(
                SessionStore.EventEvent,
                parent.Agent.Session,
                new TurnEndEvent(1, new CompletedTurnEnd()) { Seq = new SessionSeq(1) });
            child.CompleteWork();

            var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Equal(SubagentStopReason.Error, result.StopReason);
            Assert.Null(registry.Get(activation.ChildId));
        }
        finally
        {
            if (factory.Handles.TryGetValue("child", out var handle)) await handle.Dispose();
            await parent.Dispose();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task T2589FailureObserversAreReleasedAfterCloseAndStartupRollback()
    {
        var (ctx, registry, factory) = SubagentWaiterTests.CreateRegistry();
        factory.SeedCreatedAgents = false;
        factory.ErrorOnFollowup = new InvalidOperationException("initial followup failed");
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var activation = await new SubagentRuntime(ctx).StartLocalAsync(
            ctx,
            parent.Agent,
            SubagentWaiterTests.NewOptions("child"),
            SubagentWaiterTests.ParkedMessage("initial"));
        var child = factory.BySession["child"];
        var errorPayload = new AgentErrorPayload
        {
            Agent = child,
            Turn = 1,
            Step = 1,
            Error = new InvalidOperationException("probe"),
        };
        var turnEnd = new TurnEndEvent(1, new CompletedTurnEnd());

        try
        {
            Assert.Single(child.Ctx.ResolveListeners(AgentEventNames.Error, errorPayload));
            Assert.Single(child.Ctx.ResolveListeners(
                SessionStore.EventEvent, child.Session, turnEnd));

            child.CompleteWork();
            await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Empty(child.Ctx.ResolveListeners(AgentEventNames.Error, errorPayload));
            Assert.Empty(child.Ctx.ResolveListeners(
                SessionStore.EventEvent, child.Session, turnEnd));
        }
        finally
        {
            if (factory.Handles.TryGetValue("child", out var handle)) await handle.Dispose();
            await parent.Dispose();
            await ctx.Fiber.DisposeAsync();
        }

        var (rollbackCtx, rollbackRegistry, rollbackFactory) =
            SubagentWaiterTests.CreateRegistry();
        rollbackFactory.SeedCreatedAgents = false;
        var startFailure = new InvalidOperationException("initial followup failed");
        rollbackFactory.FollowupFailure = startFailure;
        var rollbackParent = await rollbackRegistry.CreateAsync(
            rollbackCtx, SubagentWaiterTests.NewOptions("parent"));

        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => new SubagentRuntime(rollbackCtx).StartLocalAsync(
                    rollbackCtx,
                    rollbackParent.Agent,
                    SubagentWaiterTests.NewOptions("failed"),
                    SubagentWaiterTests.ParkedMessage("initial")));
            var failedChild = rollbackFactory.BySession["failed"];
            var failedErrorPayload = new AgentErrorPayload
            {
                Agent = failedChild,
                Turn = 1,
                Step = 1,
                Error = new InvalidOperationException("probe"),
            };

            Assert.Same(startFailure, error);
            Assert.Empty(failedChild.Ctx.ResolveListeners(
                AgentEventNames.Error, failedErrorPayload));
            Assert.Empty(failedChild.Ctx.ResolveListeners(
                SessionStore.EventEvent,
                failedChild.Session,
                new TurnEndEvent(1, new CompletedTurnEnd())));
            Assert.Null(rollbackRegistry.Get(new SessionId("failed")));
        }
        finally
        {
            if (rollbackFactory.Handles.TryGetValue("failed", out var handle))
            {
                await handle.Dispose();
            }

            await rollbackParent.Dispose();
            await rollbackCtx.Fiber.DisposeAsync();
        }
    }
}
