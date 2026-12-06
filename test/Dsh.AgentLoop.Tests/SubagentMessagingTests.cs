namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Llm;
using Dsh.Session;
using static SubagentWaiterTests;

public sealed partial class SubagentMessagingTests
{
    private static SubagentDescriptor Continuable => new(Mode: SubagentDescriptorMode.Continuable, Provider: "spawn", Label: "worker");

    [Fact]
    public async Task OneShotDescriptorDoesNotGrantContinuationAuthority()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        var activation = await runtime.StartLocalAsync(ctx, parent.Agent, NewOptions("child") with
        {
            ContinuationDescriptor = new(Mode: SubagentDescriptorMode.OneShot, Provider: "spawn", Label: "worker"),
        }, ParkedMessage("initial"));
        try
        {
            var child = factory.BySession["child"];
            Assert.Equal(SubagentDescriptorMode.OneShot, SubagentDescriptors.Fold(child.Session.SnapshotEvents())!.Mode);
            var error = await Assert.ThrowsAsync<SubagentError>(() => runtime.SendMessageAsync(child, parent.Agent.Id, []));
            Assert.Equal("UNAUTHORIZED", error.Code);
        }
        finally
        {
            await activation.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ContinuableChildHasDurableDirectParent()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        var options = NewOptions("child") with { ContinuationDescriptor = Continuable };
        var child = await runtime.StartLocalAsync(ctx, parent.Agent, options, ParkedMessage("initial"));
        try
        {
            Assert.Equal(parent.Agent.Id, factory.LastCreateOptions!.Meta?.ParentSession);
            var mismatch = options with { SessionId = new("other"), Meta = new() { ParentSession = new("wrong") } };
            await Assert.ThrowsAsync<ArgumentException>(() =>
                runtime.StartLocalAsync(ctx, parent.Agent, mismatch, ParkedMessage("initial")));
            Assert.False(factory.BySession.ContainsKey("other"));
        }
        finally
        {
            await child.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task DrainingParentIsRejectedBeforeTargetLookup()
    {
        var (ctx, registry, _) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        await registry.DrainDescendantsAsync([parent.Agent]);
        var failure = await Assert.ThrowsAsync<SubagentError>(() => runtime.SendMessageAsync(parent.Agent, new("missing"), []));
        Assert.Equal("DRAINING", failure.Code);
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task RejectsNonResidentChildWithUnauthorized()
    {
        var (ctx, registry, _) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var child = await registry.CreateAsync(ctx, NewOptions("child", parent.Agent));
        var runtime = new SubagentRuntime(ctx);
        Assert.Same(runtime, ctx.Get<ISubagentMessagingRuntime>(SubagentRuntime.MessagingServiceName));
        var failure = await Assert.ThrowsAsync<SubagentError>(() => runtime.SendMessageAsync(child.Agent, parent.Agent.Id, []));
        Assert.Equal("UNAUTHORIZED", failure.Code);
        await ctx.Fiber.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChildCannotSendToReplacedOrRejectingParent(bool replace)
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        var child = await runtime.StartLocalAsync(ctx, parent.Agent, NewOptions("child") with
        {
            ContinuationDescriptor = Continuable,
        }, ParkedMessage("initial"));
        var cause = new InvalidOperationException("reject");
        try
        {
            if (replace)
            {
                await parent.Dispose();
                _ = await registry.CreateAsync(ctx, NewOptions("parent"));
            }

            else factory.BySession["parent"].FollowupFailure = cause;
            var failure = await Assert.ThrowsAsync<SubagentError>(() =>
                runtime.SendMessageAsync(factory.BySession["child"], parent.Agent.Id, []));
            Assert.Equal("PARENT_UNAVAILABLE", failure.Code);
            if (!replace) Assert.Same(cause, failure.InnerException);
        }
        finally
        {
            await child.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }
    [Fact]
    public async Task ClosingSettlementRefusesAMessageBeforeInsertion()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        var child = await runtime.StartLocalAsync(ctx, parent.Agent, NewOptions("child") with
        {
            ContinuationDescriptor = Continuable,
        }, ParkedMessage("initial"));
        try
        {
            var agent = factory.BySession["child"];
            var lifecycle = registry.SubagentLifecycle;
            using var settlement = lifecycle.BeginSettlement(agent, lifecycle.CaptureDescendants(agent).Version);
            Assert.NotNull(settlement);
            var before = agent.Inbox.NextStep;
            var error = await Assert.ThrowsAsync<SubagentError>(() => runtime.SendMessageAsync(parent.Agent, child.ChildId, []));
            Assert.Equal("ACTIVATION_CLOSING", error.Code);
            Assert.Equal(before, agent.Inbox.NextStep);
        }
        finally
        {
            await child.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ExternalChildCannotBeColdResumedOrMessaged()
    {
        var (ctx, registry, _) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        using var resident = registry.PublishExternal(new SessionId("external"), parent.Agent);
        var runtime = new SubagentRuntime(ctx);
        var error = await Assert.ThrowsAsync<SubagentError>(() =>
            runtime.SendMessageAsync(parent.Agent, resident.Id, []));
        Assert.Equal("NOT_CONTINUABLE", error.Code);
        resident.Dispose();
        await ctx.Fiber.DisposeAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task InboxCallbackDoesNotBlockTurnEndOrCloseAdmission(bool childIsTarget)
    {
        var (ctx, registry, factory) = CreateRegistry();
        var root = await registry.CreateAsync(ctx, NewOptions("root"));
        var runtime = new SubagentRuntime(ctx);
        var parentActivation = await runtime.StartLocalAsync(ctx, root.Agent, NewOptions("parent") with
        {
            ContinuationDescriptor = Continuable,
        }, ParkedMessage("initial-parent"));
        var parent = factory.BySession["parent"];
        var activation = await runtime.StartLocalAsync(ctx, parent, NewOptions("child") with
        {
            ContinuationDescriptor = Continuable,
        }, ParkedMessage("initial"));
        var child = factory.BySession["child"];
        var sender = childIsTarget ? parent : child;
        var target = childIsTarget ? child : parent;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var observer = ctx.On(AgentInboxEvents.Inserted, _ =>
        {
            entered.TrySetResult();
            release.Wait();
            return null;
        });
        var timeout = TimeSpan.FromSeconds(5);
        var send = Task.Run(() => runtime.SendMessageAsync(sender, target.Id, []));
        try
        {
            await entered.Task.WaitAsync(timeout);
            await Task.Run(() => child.AppendAndEmit(new TurnEndEvent(1, new CompletedTurnEnd()))).WaitAsync(timeout);
            var lifecycle = registry.SubagentLifecycle;
            var snapshot = await Task.Run(() => lifecycle.CaptureDescendants(child)).WaitAsync(timeout);
            using var premature = lifecycle.BeginSettlement(child, snapshot.Version);
            Assert.Null(premature);

            var close = activation.DisposeAsync();
            Assert.False(close.IsCompleted);
            var failure = await Assert.ThrowsAsync<SubagentError>(() =>
                Task.Run(() => runtime.SendMessageAsync(target, sender.Id, [])).WaitAsync(timeout));
            Assert.Equal("ACTIVATION_CLOSING", failure.Code);
            var queued = await Assert.ThrowsAsync<SubagentError>(() =>
                Task.Run(() => runtime.SendMessageAsync(sender, target.Id, [])).WaitAsync(timeout));
            Assert.Equal("ACTIVATION_CLOSING", queued.Code);
            var parentClose = parentActivation.DisposeAsync();
            Assert.False(parentClose.IsCompleted);
            release.Set();
            await send.WaitAsync(timeout);
            await Task.WhenAll(close, parentClose).WaitAsync(timeout);
        }
        finally
        {
            release.Set();
            await send.WaitAsync(timeout);
            await activation.DisposeAsync().WaitAsync(timeout);
            await parentActivation.DisposeAsync().WaitAsync(timeout);
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TextOnlyChildRejectsImagesWithoutQueuingThem(bool host)
    {
        var (ctx, registry, factory) = CreateRegistry();
        var llm = new LlmRuntime(ctx);
        _ = llm.RegisterAdapter(["local"], new TextModel());
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        var child = await runtime.StartLocalAsync(ctx, parent.Agent, NewOptions("child") with
        {
            AgentOptions = new() { Provider = "local", Model = "chat" },
            ContinuationDescriptor = Continuable,
        }, ParkedMessage("initial"));
        try
        {
            var inbox = factory.BySession["child"].Inbox;
            var before = inbox.NextStep;
            ContentBlock[] images = [new ImageBlock(new(new("img"), ImageMediaType.Png, 1, 1, 1))];
            var error = await Assert.ThrowsAsync<SubagentError>(() => host
                ? runtime.DeliverHostPromptAsync(parent.Agent, child.ChildId, images, UserMessageSource.Instance, true, default)
                : runtime.SendMessageAsync(parent.Agent, child.ChildId, images));
            Assert.Equal("MODEL_DOES_NOT_SUPPORT_IMAGES", error.Code);
            Assert.Equal(before, inbox.NextStep);
        }
        finally
        {
            await child.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationStopsAtInboxAcceptance(bool before)
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        var child = await runtime.StartLocalAsync(ctx, parent.Agent, NewOptions("child") with
        {
            ContinuationDescriptor = Continuable,
        }, ParkedMessage("initial"));
        using var cts = new CancellationTokenSource();
        try
        {
            var inbox = factory.BySession["child"].Inbox;
            if (before)
            {
                var previous = inbox.NextStep;
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    runtime.SendMessageAsync(parent.Agent, child.ChildId, [], cts.Token));
                Assert.Equal(previous, inbox.NextStep);
            }
            else
            {
                _ = ctx.On(AgentInboxEvents.Inserted, _ => { cts.Cancel(); return null; });
                var id = await runtime.SendMessageAsync(parent.Agent, child.ChildId, [], cts.Token);
                Assert.True(cts.IsCancellationRequested);
                Assert.Contains(inbox.NextStep, m => m.Id == id);
            }
        }
        finally
        {
            await child.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }
    [Fact]
    public async Task RejectsStaleSenderBeforeResolvingTarget()
    {
        var (ctx, registry, _) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        await parent.Dispose();
        var runtime = new SubagentRuntime(ctx);
        var failure = await Assert.ThrowsAsync<SubagentError>(() =>
            runtime.SendMessageAsync(parent.Agent, new SessionId("missing"), []));
        Assert.Equal("UNAUTHORIZED", failure.Code);
        await ctx.Fiber.DisposeAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ParentToLiveChildUsesItsInboxBoundary(bool idle)
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        var activation = await runtime.StartLocalAsync(ctx, parent.Agent, NewOptions("child") with
        {
            ContinuationDescriptor = Continuable,
        }, ParkedMessage("initial"));
        try
        {
            var child = factory.BySession["child"];
            if (idle) child.Status = AgentStatus.Idle;
            var id = await runtime.SendMessageAsync(parent.Agent, child.Id, [new TextBlock("hello")]);
            var delivered = Assert.Single(idle ? child.Inbox.NextTurn : child.Inbox.NextStep, m => m.Id == id);
            Assert.Equal(parent.Agent.Id.Value, Assert.IsType<AgentMessageSource>(delivered.Source).SenderSessionId);
            Assert.Equal(["Agent parent sent a message: ", "hello"], delivered.Content.OfType<TextBlock>().Select(b => b.Text));
        }
        finally
        {
            await activation.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task ChildToParentUsesRelayAttributionAndPrefix()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        var activation = await runtime.StartLocalAsync(ctx, parent.Agent, NewOptions("child") with
        {
            ContinuationDescriptor = Continuable,
        }, ParkedMessage("initial"));
        try
        {
            var wrongDirection = await Assert.ThrowsAsync<SubagentError>(() => runtime.DeliverHostPromptAsync(
                factory.BySession["child"], parent.Agent.Id, [], UserMessageSource.Instance, false, default));
            Assert.Equal("UNAUTHORIZED", wrongDirection.Code);
            Assert.Empty(parent.Agent.Inbox.NextTurn);
            var id = await runtime.SendMessageAsync(factory.BySession["child"], parent.Agent.Id, []);
            var delivered = Assert.Single(parent.Agent.Inbox.NextTurn, m => m.Id == id);
            Assert.Equal("child", Assert.IsType<AgentMessageSource>(delivered.Source).SenderSessionId);
            Assert.Equal("Agent child sent a message: ", Assert.IsType<TextBlock>(Assert.Single(delivered.Content)).Text);
        }
        finally
        {
            await activation.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    private sealed class TextModel : LlmAdapter
    {
        public override Task<LlmResolvedModelInfo> ResolveModelAsync(string provider, string model,
            CancellationToken signal = default) => Task.FromResult(new LlmResolvedModelInfo
            { Provider = provider, Id = model, Name = model, InputModalities = [ModelModality.Text] });
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) => throw new NotSupportedException();
    }
}
