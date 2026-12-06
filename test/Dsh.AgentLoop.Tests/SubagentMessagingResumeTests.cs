namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Scope;
using Dsh.Session;
using Dsh.Session.Format;
using Dsh.Session.Format.Catalog;
using Dsh.Session.Json;
using Dsh.Session.Persistence.Jsonl;
using Dsh.SessionQuery;
using Dsh.SystemPrompt;
using Dsh.Tools;
using static SubagentWaiterTests;

public sealed class SubagentMessagingResumeTests
{
    private static readonly SessionId Child = new("child");
    private static readonly SessionId Parent = new("parent");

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

    [Fact]
    public async Task ConcurrentSendsResumeOnceAndShareTheActivationUntilSettlement()
    {
        var (ctx, registry, factory) = CreateRegistry();
        History(ctx, Descriptor());
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        factory.PauseResumeBeforeEnter = true;
        var runtime = new SubagentRuntime(ctx);
        var first = runtime.SendMessageAsync(parent.Agent, Child, [new TextBlock("first")]);
        await Task.WhenAny(first, factory.ResumeFactoryEntered.Task).WaitAsync(TimeSpan.FromSeconds(5));
        var second = runtime.SendMessageAsync(parent.Agent, Child, [new TextBlock("second")]);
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

    [Fact]
    public async Task CancellationDuringResumeBlocksAdmissionAndRollsBack()
    {
        var (ctx, registry, factory) = CreateRegistry();
        History(ctx, Descriptor());
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        factory.PauseResumeBeforeEnter = true;
        using var cancel = new CancellationTokenSource();
        var sending = new SubagentRuntime(ctx).SendMessageAsync(parent.Agent, Child, [], cancel.Token);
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

    [Fact]
    public async Task ReplacedParentDuringResumeCannotAdmitTheFirstMessage()
    {
        var (ctx, registry, factory) = CreateRegistry();
        History(ctx, Descriptor());
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        factory.PauseResumeBeforeEnter = true;
        var sending = new SubagentRuntime(ctx).SendMessageAsync(parent.Agent, Child, []);
        await Task.WhenAny(sending, factory.ResumeFactoryEntered.Task).WaitAsync(TimeSpan.FromSeconds(5));
        await parent.Dispose();
        await registry.CreateAsync(ctx, NewOptions("parent"));
        factory.ReleaseResumeFactory.TrySetResult();
        Assert.Equal("UNAUTHORIZED", (await Assert.ThrowsAsync<SubagentError>(() => sending)).Code);
        Assert.Null(registry.Get(Child));
        Assert.Empty(factory.BySession["child"].Inbox.NextTurn);
        await ctx.Fiber.DisposeAsync();
    }

    [Fact]
    public async Task CancellationAtInboxInsertionDoesNotUndoTheAcceptedMessage()
    {
        var (ctx, registry, factory) = CreateRegistry();
        History(ctx, Descriptor());
        var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
        factory.SeedCreatedAgents = false;
        using var cancel = new CancellationTokenSource();
        _ = ctx.On(AgentInboxEvents.Inserted, _ => { cancel.Cancel(); return null; });
        var id = await new SubagentRuntime(ctx).SendMessageAsync(parent.Agent, Child, [], cancel.Token);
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
