namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Scope;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;
using Dsh.Session.Json;
using Dsh.Session.Persistence.Jsonl;
using Dsh.Session.Projection;
using Dsh.SessionQuery;
using Dsh.SystemPrompt;
using Dsh.Tools;
using static SubagentWaiterTests;

public sealed class SubagentMessagingResumeTests
{
    private static readonly SessionId Child = new("child");
    private static readonly SessionId Parent = new("parent");

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task HostPromptUsesExplicitInboxTargetAndReturnsLoggedMessageId(bool cold, bool steer)
    {
        var (ctx, registry, factory) = CreateRegistry();
        var history = History(ctx, Descriptor());
        var projections = new SessionProjectionRegistry(ctx);
        _ = projections.Register(InboxProjectionUnit.Instance);
        factory.SeedCreatedAgents = false;
        factory.LoggedInboxSession = history;
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        if (!cold)
        {
            await runtime.StartLocalAsync(ctx, parent.Agent, NewOptions("child") with
            {
                ContinuationDescriptor = new(Mode: SubagentDescriptorMode.Continuable, Provider: "spawn", Label: "work"),
            }, ParkedMessage("initial"));
        }

        var source = new BrowserPromptSource("request-1", null, null);
        var inserted = new List<UserMessage>();
        using var observer = ctx.On(AgentInboxEvents.Inserted, args =>
        {
            inserted.Add(((AgentInboxInsertedPayload)args[0]!).Message);
            return null;
        });
        var content = new ContentBlock[] { new TextBlock("continue") };
        for (int i = 0; i < 2; i++)
        {
            var receipt = await runtime.DeliverHostPromptAsync(parent.Agent, Child, content, source, steer, CancellationToken.None);
            Assert.Equal(receipt, inserted[i].Id);
            Assert.NotEqual("request-1", receipt.Value);
            var splice = Assert.Single(history.SnapshotEvents().OfType<AgentInboxSplicedEvent>(),
                e => e.Inserted.Any(m => m.Id == receipt));
            Assert.Equal(steer ? InboxTarget.NextStep : InboxTarget.NextTurn, splice.Target);
            var message = Assert.Single(splice.Inserted);
            Assert.Equal(source, message.Source);
            Assert.Equal(content, message.Content);
            var inbox = factory.BySession["child"].Inbox;
            Assert.Equal(receipt, (steer ? inbox.NextStep : inbox.NextTurn)[^1].Id);
        }
        Assert.NotEqual(inserted[0].Id, inserted[1].Id);
        Assert.Equal(cold ? 1 : 0, factory.ResumeCalls.Count);
        await registry.SubagentLifecycle.GetLocalActivation(factory.BySession["child"])!.DisposeAsync();
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task ResidentAcceptsPromptAtCapacityWhileColdResumeRequiresAFreeSharedSlot()
    {
        var (ctx, registry, factory) = CreateRegistry();
        History(ctx, Descriptor());
        var root = await registry.CreateAsync(ctx, NewOptions("parent"));
        var other = await registry.CreateAsync(ctx, NewOptions("other"));
        var runtime = new SubagentRuntime(ctx);
        Task<SubagentActivation> Start(IAgent parent, string id) => runtime.StartLocalAsync(ctx, parent,
            NewOptions(id) with { ContinuationDescriptor = new(Mode: SubagentDescriptorMode.Continuable, Provider: "spawn", Label: id) },
            ParkedMessage("initial"));
        var slots = new List<SubagentActivation>();
        try
        {
            slots.Add(await Start(root.Agent, "resident"));
            for (int i = 1; i < 8; i++) slots.Add(await Start(factory.BySession["resident"], $"grandchild-{i}"));
            slots.Add(await Start(other.Agent, "independent"));
            var source = UserMessageSource.Instance;
            var resident = await runtime.DeliverHostPromptAsync(root.Agent, slots[0].ChildId, [], source, false, default);
            Assert.Contains(factory.BySession["resident"].Inbox.NextTurn, m => m.Id == resident);
            Task<MessageId> Resume() => runtime.DeliverHostPromptAsync(root.Agent, Child, [], source, true, default);
            Assert.Equal("ACTIVATION_LIMIT_REACHED", (await Assert.ThrowsAsync<SubagentError>(Resume)).Code);
            Assert.Empty(factory.ResumeCalls);
            await slots[1].DisposeAsync();
            var resumed = await Resume();
            Assert.Equal(resumed, factory.BySession["child"].Inbox.NextStep[^1].Id);
            slots.Add(registry.SubagentLifecycle.GetLocalActivation(factory.BySession["child"])!);
            Assert.Equal("ACTIVATION_LIMIT_REACHED", (await Assert.ThrowsAsync<SubagentError>(() => Start(root.Agent, "excess"))).Code);
        }
        finally
        {
            foreach (var slot in slots.AsEnumerable().Reverse()) await slot.DisposeAsync();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task HostColdPromptDistinguishesAnUnconfiguredReaderFromMissingChildHistory()
    {
        var (ctx, registry, _) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        Task<MessageId> Send() => runtime.DeliverHostPromptAsync(parent.Agent, Child, [], UserMessageSource.Instance, false, default);
        Assert.Equal("CONTINUATION_UNAVAILABLE", (await Assert.ThrowsAsync<SubagentError>(Send)).Code);
        _ = new SessionStore(ctx);
        _ = new SessionHistoryReader(ctx);
        Assert.Equal("NOT_RESUMABLE", (await Assert.ThrowsAsync<SubagentError>(Send)).Code);
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task HostPromptLosingDrainDuringColdResumeCannotInsertFirstMessage()
    {
        var (ctx, registry, factory) = CreateRegistry();
        History(ctx, Descriptor());
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        factory.PauseResumeBeforeEnter = true;
        var runtime = new SubagentRuntime(ctx);
        var prompt = runtime.DeliverHostPromptAsync(parent.Agent, Child, [], UserMessageSource.Instance, false, default);
        await factory.ResumeFactoryEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var draining = registry.DrainDescendantsAsync([parent.Agent]);
        factory.ResumeFailure = new OperationCanceledException("factory observed drain");
        factory.ReleaseResumeFactory.TrySetResult();
        Assert.Equal("DRAINING", (await Assert.ThrowsAsync<SubagentError>(() => prompt)).Code);
        await draining.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(registry.Get(Child));
        await ctx.Fiber.DisposeAsync();
    }

    private static UnknownSessionEvent Descriptor(string mode = "continuable", int version = 3) =>
        new(SubagentDescriptors.EventType, new Dictionary<string, object?>
        {
            ["version"] = version, ["mode"] = mode, ["provider"] = "spawn", ["label"] = "work",
        });

    private static Session History(Context ctx, SessionEvent? descriptor, bool inherited = false, bool otherParent = false)
    {
        var store = new SessionStore(ctx);
        _ = new SessionHistoryReader(ctx);
        var child = store.Create(id: Child, options: new CreateSessionOptions
        {
            Meta = new() { ParentSession = otherParent ? new("other") : Parent, IsSeeded = inherited },
            Seed = inherited ? [Descriptor() with { Seq = new(0), Time = 1 }] : [],
            InheritedEventCount = new(inherited ? 1 : 0),
        });
        if (descriptor is not null) child.Append(descriptor);
        return child;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsFollowupToLiveOneShotWithOrWithoutExplicitDescriptor(bool explicitDescriptor)
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        await using var activation = await runtime.StartLocalAsync(ctx, parent.Agent, NewOptions("child") with
        {
            ContinuationDescriptor = explicitDescriptor ? new(Mode: SubagentDescriptorMode.OneShot, Provider: "once") : null,
        }, ParkedMessage("initial"));
        var error = await Assert.ThrowsAsync<SubagentError>(() => runtime.SendMessageAsync(parent.Agent, Child, []));
        Assert.Equal("NOT_CONTINUABLE", error.Code);
        Assert.Empty(factory.ResumeCalls);
        Assert.DoesNotContain(factory.BySession["child"].Inbox.NextStep, m => m.Source is AgentMessageSource);
        await activation.DisposeAsync();
        await ctx.Fiber.DisposeAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlyPresetSelectionsBeforeOwnDescriptorRequireRestoration(bool beforeDescriptor)
    {
        var (ctx, registry, factory) = CreateRegistry();
        var selected = new UnknownSessionEvent("agent-preset/selected", new Dictionary<string, object?> { ["agentPreset"] = "reviewer" });
        var child = History(ctx, beforeDescriptor ? selected : Descriptor());
        child.Append(beforeDescriptor ? Descriptor() : selected);
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var sending = new SubagentRuntime(ctx).SendMessageAsync(parent.Agent, Child, []);
        if (beforeDescriptor)
        {
            var error = await Assert.ThrowsAsync<SubagentError>(() => sending);
            Assert.Equal("NOT_RESUMABLE", error.Code);
            Assert.Equal("subagent \"child\" has no agent preset projection for restoration", error.Message);
            Assert.Empty(factory.ResumeCalls);
        }
        else
        {
            Assert.Equal(await sending, Assert.Single(factory.BySession["child"].Inbox.NextTurn).Id);
            factory.BySession["child"].CompleteWork();
        }
        await ctx.Fiber.DisposeAsync();
    }

    [Theory]
    [InlineData("missing", "NOT_RESUMABLE")]
    [InlineData("inherited", "NOT_RESUMABLE")]
    [InlineData("one-shot", "NOT_RESUMABLE")]
    [InlineData("unknown", "NOT_RESUMABLE")]
    [InlineData("broken", "NOT_RESUMABLE")]
    [InlineData("other-parent", "UNAUTHORIZED")]
    public async Task RejectsBeforeCallingResume(string scenario, string code)
    {
        var (ctx, registry, factory) = CreateRegistry();
        History(ctx, scenario switch
        {
            "missing" or "inherited" => null,
            "one-shot" or "broken" => Descriptor(scenario),
            "unknown" => Descriptor(version: 4),
            _ => Descriptor(),
        }, scenario == "inherited", scenario == "other-parent");
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var failure = await Assert.ThrowsAsync<SubagentError>(() =>
            new SubagentRuntime(ctx).SendMessageAsync(parent.Agent, Child, []));
        Assert.Equal(code, failure.Code);
        if (scenario == "broken") Assert.IsType<SubagentDescriptorException>(failure.InnerException);
        Assert.Empty(factory.ResumeCalls);
        await ctx.Fiber.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentSendsResumeOnceAndShareTheActivationUntilSettlement(bool host)
    {
        var (ctx, registry, factory) = CreateRegistry();
        History(ctx, Descriptor());
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        factory.PauseResumeBeforeEnter = true;
        var runtime = new SubagentRuntime(ctx);
        var first = runtime.SendMessageAsync(parent.Agent, Child, [new TextBlock("first")]);
        await Task.WhenAny(first, factory.ResumeFactoryEntered.Task).WaitAsync(TimeSpan.FromSeconds(5));
        var second = host ? runtime.DeliverHostPromptAsync(parent.Agent, Child, [new TextBlock("second")], UserMessageSource.Instance, true, default)
            : runtime.SendMessageAsync(parent.Agent, Child, [new TextBlock("second")]);
        factory.ReleaseResumeFactory.TrySetResult();
        var ids = await Task.WhenAll(first, second);
        Assert.Single(factory.ResumeCalls);
        var child = factory.BySession["child"];
        Assert.Contains(child.Inbox.NextTurn, m => m.Id == ids[0]);
        Assert.Contains(child.Inbox.NextStep, m => m.Id == ids[1]);
        factory.PauseDispose = true;
        child.CompleteWork();
        await factory.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        factory.ReleaseDispose.TrySetResult();
        Assert.Null(registry.Get(Child));
        await ctx.Fiber.DisposeAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedAdmissionReleasesHandleAndKeepsOriginalFailure(bool cleanupFails)
    {
        var (ctx, registry, factory) = CreateRegistry();
        History(ctx, Descriptor());
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        factory.FollowupFailure = new InvalidOperationException("admission failed");
        if (cleanupFails) factory.DisposeFailure = new IOException("dispose failed");
        var log = new CaptureLog();
        ctx.Logger.AddSink(log);
        var failure = await Record.ExceptionAsync(() => new SubagentRuntime(ctx).SendMessageAsync(parent.Agent, Child, []));
        Assert.Same(factory.FollowupFailure, failure);
        Assert.Null(registry.Get(Child));
        Assert.Contains("child", factory.DisposedIds);
        if (cleanupFails)
        {
            Assert.Contains(log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("child"));
            Assert.Contains(log.Entries, e => ReferenceEquals(e.Error, factory.DisposeFailure));
        }
        await ctx.Fiber.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationDuringResumeBlocksAdmissionAndRollsBack(bool host)
    {
        var (ctx, registry, factory) = CreateRegistry();
        History(ctx, Descriptor());
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        factory.PauseResumeBeforeEnter = true;
        using var cancel = new CancellationTokenSource();
        var runtime = new SubagentRuntime(ctx);
        var sending = host ? runtime.DeliverHostPromptAsync(parent.Agent, Child, [], UserMessageSource.Instance, false, cancel.Token)
            : runtime.SendMessageAsync(parent.Agent, Child, [], cancel.Token);
        await Task.WhenAny(sending, factory.ResumeFactoryEntered.Task).WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();
        factory.ReleaseResumeFactory.TrySetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
        Assert.True(Assert.Single(factory.ResumeCalls).Signal!.IsAborted);
        Assert.Null(registry.Get(Child));
        Assert.Empty(factory.BySession["child"].Inbox.NextTurn);
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task ResumeFailurePreservesItsCause()
    {
        var (ctx, registry, factory) = CreateRegistry();
        History(ctx, Descriptor());
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        factory.ResumeFailure = new IOException("resume");
        var failure = await Assert.ThrowsAsync<SubagentError>(() =>
            new SubagentRuntime(ctx).SendMessageAsync(parent.Agent, Child, []));
        Assert.Equal("NOT_RESUMABLE", failure.Code);
        Assert.Same(factory.ResumeFailure, failure.InnerException);
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task MissingHistoryServicePreservesCauseUnlessAlreadyCanceled()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var cancellation = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            runtime.SendMessageAsync(parent.Agent, Child, [], cancelled.Token));
        Assert.Equal(cancelled.Token, cancellation.CancellationToken);
        var failure = await Assert.ThrowsAsync<SubagentError>(() => runtime.SendMessageAsync(parent.Agent, Child, []));
        Assert.Equal("NOT_RESUMABLE", failure.Code);
        Assert.IsType<InvalidOperationException>(failure.InnerException);
        Assert.Empty(factory.ResumeCalls);
        await ctx.Fiber.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplacedParentDuringResumeCannotAdmitTheFirstMessage(bool host)
    {
        var (ctx, registry, factory) = CreateRegistry();
        History(ctx, Descriptor());
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        factory.PauseResumeBeforeEnter = true;
        var runtime = new SubagentRuntime(ctx);
        var sending = host ? runtime.DeliverHostPromptAsync(parent.Agent, Child, [], UserMessageSource.Instance, false, default)
            : runtime.SendMessageAsync(parent.Agent, Child, []);
        await Task.WhenAny(sending, factory.ResumeFactoryEntered.Task).WaitAsync(TimeSpan.FromSeconds(5));
        await parent.Dispose();
        await registry.CreateAsync(ctx, NewOptions("parent"));
        factory.ReleaseResumeFactory.TrySetResult();
        Assert.Equal("UNAUTHORIZED", (await Assert.ThrowsAsync<SubagentError>(() => sending)).Code);
        Assert.Null(registry.Get(Child));
        Assert.Empty(factory.BySession["child"].Inbox.NextTurn);
        await ctx.Fiber.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationAtInboxInsertionDoesNotUndoTheAcceptedMessage(bool host)
    {
        var (ctx, registry, factory) = CreateRegistry();
        History(ctx, Descriptor());
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        factory.SeedCreatedAgents = false;
        using var cancel = new CancellationTokenSource();
        _ = ctx.On(AgentInboxEvents.Inserted, _ => { cancel.Cancel(); return null; });
        var runtime = new SubagentRuntime(ctx);
        var id = host ? await runtime.DeliverHostPromptAsync(parent.Agent, Child, [], UserMessageSource.Instance, false, cancel.Token)
            : await runtime.SendMessageAsync(parent.Agent, Child, [], cancel.Token);
        Assert.True(cancel.IsCancellationRequested);
        var child = factory.BySession["child"];
        Assert.Equal(id, Assert.Single(child.Inbox.NextTurn).Id);
        child.CompleteWork();
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task RestoresPersistedSettingsAndAppliesOverridesOnlyToTheChildScope()
    {
        var (ctx, registry, factory) = CreateRegistry();
        var root = Path.Combine(Environment.CurrentDirectory, $"messaging-history-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            _ = new SessionStore(ctx);
            _ = new SessionHistoryReader(ctx);
            var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
            var runtime = new SubagentRuntime(ctx);
            var persistence = new JsonlSessionPersistence(ctx, new JsonlBackendConfig(root), new CatalogFormat());
            var handle = await persistence.CreateAsync(new SessionHeader
                { Id = Child, ParentSession = Parent, CreatedAt = 10, IsSeeded = false });
            var original = await runtime.StartLocalAsync(ctx, parent.Agent, NewOptions("child") with
            {
                ContinuationDescriptor = new(Mode: SubagentDescriptorMode.Continuable, Provider: "spawn", Label: "work",
                    AgentProvider: "mock", AgentModel: "model", AgentReasoningEffort: new("high"),
                    Persona: "child persona", ToolFilter: new(Deny: ["probe"])),
            }, ParkedMessage("initial"));
            await handle.AppendAsync(factory.BySession["child"].Session.SnapshotEvents());
            await handle.CloseAsync();
            await original.DisposeAsync();

            var prompt = new SystemPrompt(ctx, new SystemPromptConfig { PersonaPrefix = "deployment persona" });
            var tools = new ToolRuntime(ctx, new ToolRuntimeConfig());
            _ = tools.Register(DefineTool.Create(new DefineToolOptions
            {
                Name = "probe", Description = "probe", Parameters = new Dictionary<string, object?>(),
                Output = new(new Dictionary<string, object?> { ["type"] = "string" }, (_, _) => []),
                Execute = (_, _) => Task.FromResult<object?>(null),
            }), ctx);
            factory.BeforeResumeEnter = async (agent, request) =>
            {
                var scope = Scope.Mint(ctx, agent);
                (await request.Setup!(scope.Ctx, agent))?.Commit();
            };
            var id = await runtime.SendMessageAsync(parent.Agent, Child, []);
            var options = Assert.Single(factory.ResumeCalls);
            Assert.Equal(Child, options.ResumeSessionId);
            Assert.Same(parent.Agent, options.ParentAgent);
            Assert.Equal(("mock", "model", new ReasoningEffortId("high")),
                (options.AgentOptions!.Provider, options.AgentOptions.Model, options.AgentOptions.ReasoningEffort));
            var child = factory.BySession["child"];
            Assert.Equal(id, Assert.Single(child.Inbox.NextTurn).Id);
            Assert.Equal("child persona", Assert.Single(prompt.Assemble(new() { Scope = child }).Sections,
                s => s.Name == PromptOrders.PersonaPrefixSection).Text);
            Assert.Equal("deployment persona", Assert.Single(prompt.Assemble().Sections,
                s => s.Name == PromptOrders.PersonaPrefixSection).Text);
            Assert.Equal(
                SubagentRuntime.SubagentDelegationContext,
                Assert.Single(prompt.Assemble(new() { Scope = child }).Contexts,
                    c => c.Name == "subagent:delegation").Text);
            Assert.DoesNotContain(prompt.Assemble().Contexts, c => c.Name == "subagent:delegation");
            Assert.NotNull(tools.Get("probe"));
            Assert.Null(tools.Get("probe", child));
            child.CompleteWork();
        }
        finally
        {
            await ctx.Fiber.DisposeAsync();
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class CaptureLog : ILogSink
    {
        public List<LogEntry> Entries { get; } = [];
        public void Write(LogEntry entry) => Entries.Add(entry);
    }

    private sealed class CatalogFormat : IJsonlGenerationFormatAdapter
    {
        public int CurrentVersion => (int)SessionFormatCatalogAssembly.Catalog.CurrentVersion;
        public ISessionFormatRestore CreateRestore(SessionJsonValue header) =>
            ChildrenCatalog.Create([]).CreateRestore(header,
                new(SessionFormatRecovery.Recoverable, SessionFormatValidation.Transformed));
        public SessionJsonValue EncodeHeader(SessionFormatHeader header, long inheritedEventCount) =>
            SessionFormatCatalogAssembly.Catalog.EncodeCurrentHeader(header, inheritedEventCount);
        public SessionJsonValue EncodeEvent(SessionFormatEvent entry) =>
            SessionFormatCatalogAssembly.Catalog.EncodeCurrentEvent(entry);
    }
}
