namespace Dsh.AgentLoop.Tests;

using System.Text;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Persistence;
using Dsh.Session.Persistence.Jsonl;
using Dsh.Session.Projection;
using Dsh.Tools;

public sealed class SubagentExternalActivationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExternalSettlementUsesTheInboxForTheParentState(bool parentRunning)
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var parentAgent = Assert.IsType<SubagentWaiterTests.FakeAgent>(fixture.Parent.Agent);
        parentAgent.CompleteWork();
        if (parentRunning)
            parentAgent.Status = AgentStatus.Running;
        var activation = await fixture.StartAsync(SubagentDelivery.Parent);
        try
        {
            fixture.Provider.Complete(new SubagentResult([new TextBlock("done")], SubagentStopReason.Completed));
            await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Empty(parentRunning ? fixture.Parent.Agent.Inbox.NextTurn : fixture.Parent.Agent.Inbox.NextStep);
            Assert.Contains(parentRunning ? fixture.Parent.Agent.Inbox.NextStep : fixture.Parent.Agent.Inbox.NextTurn,
                message => message.Source is SubagentSettledMessageSource { SenderSessionId: "remote-child" });
        }
        finally { await activation.DisposeAsync(); }
    }

    [Fact]
    public async Task ExternalSettlementDuringTeardownInjectsWithoutWakingTheParent()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var parentAgent = Assert.IsType<SubagentWaiterTests.FakeAgent>(fixture.Parent.Agent);
        parentAgent.CompleteWork();
        var activation = await fixture.StartAsync(SubagentDelivery.Parent);
        try
        {
            fixture.Lifecycle.BeginDrainDescendants([fixture.Parent.Agent], [fixture.Parent.Agent]);
            fixture.Provider.Complete(new SubagentResult([new TextBlock("done")], SubagentStopReason.Completed));
            await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Contains(fixture.Parent.Agent.Inbox.NextStep,
                message => message.Source is SubagentSettledMessageSource { SenderSessionId: "remote-child" });
            Assert.Empty(fixture.Parent.Agent.Inbox.NextTurn);
            Assert.Equal(AgentStatus.Idle, fixture.Parent.Agent.Status);
        }
        finally { await activation.DisposeAsync(); }
    }

    [Fact]
    public async Task ExternalSettlementWakesAResidentParentActivation()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var root = await fixture.Registry.CreateAsync(
            fixture.Context, SubagentWaiterTests.NewOptions("root"));
        Assert.IsType<SubagentWaiterTests.FakeAgent>(root.Agent).CompleteWork();
        var parent = await fixture.Registry.CreateAsync(
            fixture.Context, SubagentWaiterTests.NewOptions("resident-parent", root.Agent));
        Assert.IsType<SubagentWaiterTests.FakeAgent>(parent.Agent).CompleteWork();
        var activation = await fixture.StartAsync(new SubagentStartRequest
        {
            Parent = parent.Agent,
            Prompt = [new TextBlock("work")],
        }, SubagentDelivery.Parent);
        try
        {
            fixture.Provider.Complete(new SubagentResult([new TextBlock("done")], SubagentStopReason.Completed));
            await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Contains(parent.Agent.Inbox.NextTurn,
                message => message.Source is SubagentSettledMessageSource { SenderSessionId: "remote-child" });
            Assert.Equal(AgentStatus.Running, parent.Agent.Status);
        }
        finally
        {
            await activation.DisposeAsync();
            await parent.Dispose();
            await root.Dispose();
        }
    }

    [Fact]
    public async Task ReentrantRemovalDuringMountLeavesNoStaleDelegationTool()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var ctx = fixture.Context;
        _ = new SessionProjectionRegistry(ctx);
        _ = new SystemPrompt.SystemPrompt(ctx, new());
        var tools = new ToolRuntime(ctx, new(Mode: ToolPresentationMode.Native));
        var parent = fixture.Parent.Agent;
        var scope = Scope.Scope.Mint(ctx, parent);
        var provider = new FakeSubagentProvider("watched") { Capabilities = new(SupportsAgentOptions: true) };
        await using var registration = fixture.Runtime.RegisterProvider(provider);
        try
        {
            var removed = false;
            using (ctx.On(ToolEvents.Change, _ =>
            {
                if (!removed && tools.Schemas(parent).Any(s => s.Name == "subagent"))
                {
                    removed = true;
                    registration.Dispose();
                }
                return null;
            }))
            {
                fixture.Runtime.FollowSessionDelegationProvider(scope.Ctx, "watched");
            }
            Assert.True(removed);
            Assert.DoesNotContain(tools.Schemas(parent), s => s.Name == "subagent");
            await using var retry = fixture.Runtime.RegisterProvider(provider);
            Assert.Single(tools.Schemas(parent), s => s.Name == "subagent");
        }
        finally { await scope.DisposeAsync(); }
    }

    [Fact]
    public async Task FollowingToolUnwindsMountWhenAnotherAddedListenerRejectsProvider()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var ctx = fixture.Context;
        _ = new SessionProjectionRegistry(ctx);
        _ = new SystemPrompt.SystemPrompt(ctx, new());
        var tools = new ToolRuntime(ctx, new(Mode: ToolPresentationMode.Native));
        var parent = fixture.Parent.Agent;
        var scope = Scope.Scope.Mint(ctx, parent);
        try
        {
            using var badObserver = ctx.On(SubagentLifecycleEventNames.ProviderRemoved,
                _ => throw new InvalidOperationException("observer failed"));
            fixture.Runtime.FollowSessionDelegationProvider(scope.Ctx, "watched");
            var provider = new FakeSubagentProvider("watched") { Capabilities = new(SupportsAgentOptions: true) };
            var sawPublishedTool = false;
            using (ctx.On(SubagentLifecycleEventNames.ProviderAdded, _ =>
            {
                sawPublishedTool = tools.Schemas(parent).Any(s => s.Name == "subagent");
                throw new InvalidOperationException("rejected by another listener");
            }))
            {
                var error = Assert.Throws<InvalidOperationException>(() => fixture.Runtime.RegisterProvider(provider));
                Assert.Equal("rejected by another listener", error.Message);
            }
            Assert.True(sawPublishedTool);
            Assert.Null(fixture.Runtime.FindProvider("watched"));
            Assert.DoesNotContain(tools.Schemas(parent), s => s.Name == "subagent");
            await using var retry = fixture.Runtime.RegisterProvider(provider);
            Assert.Contains(tools.Schemas(parent), s => s.Name == "subagent");
            Assert.DoesNotContain(tools.Schemas(parent), s => s.Name == "list_subagent_models");
        }
        finally { await scope.DisposeAsync(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FollowingToolTracksProvidersWithoutChangingSessionAuthority(bool initiallyPresent)
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var ctx = fixture.Context;
        _ = new SessionProjectionRegistry(ctx);
        _ = new SystemPrompt.SystemPrompt(ctx, new());
        var tools = new ToolRuntime(ctx, new(Mode: ToolPresentationMode.Native));
        new LlmRuntime(ctx).RegisterAdapter(["p"], new ProbeRouteAdapter([]));
        var parent = fixture.Parent.Agent;
        var scope = Scope.Scope.Mint(ctx, parent);
        var original = new FakeSubagentProvider("watched") { Capabilities = new(SupportsAgentOptions: true) };
        var replacement = new FakeSubagentProvider("watched") { Capabilities = original.Capabilities };
        var registration = initiallyPresent ? fixture.Runtime.RegisterProvider(original) : null;
        bool Visible(string name) => tools.Schemas(parent).Any(s => s.Name == name);
        try
        {
            var stop = fixture.Runtime.FollowSessionDelegationProvider(scope.Ctx, "watched", [new("p", "m")]);
            Assert.Equal(initiallyPresent, Visible("subagent"));
            Assert.True(Visible("list_subagent_models"));
            registration ??= fixture.Runtime.RegisterProvider(original);
            Assert.True(Visible("subagent"));
            await registration.DisposeAsync();
            Assert.False(Visible("subagent"));
            var catalog = await tools.ExecuteAsync(new(new ToolCallId("inspect"), "list_subagent_models",
                new Dictionary<string, object?>(), new AbortController().Signal, Agent: parent));
            Assert.Equal("p — p", Assert.IsType<ToolExecutionResult.Success>(catalog.Value).Value);
            Assert.Throws<InvalidOperationException>(() => fixture.Runtime.RegisterProvider(new FakeSubagentProvider("watched")));
            Assert.Null(fixture.Runtime.FindProvider("watched"));
            Assert.False(Visible("subagent"));
            await using var next = fixture.Runtime.RegisterProvider(replacement);
            var outcome = await tools.ExecuteAsync(new(new ToolCallId("delegate"), "subagent",
                new Dictionary<string, object?> { ["description"] = "work", ["prompt"] = "inspect", ["provider"] = "p", ["model"] = "m" },
                new AbortController().Signal, Agent: parent));
            Assert.IsType<ToolExecutionResult.Success>(outcome.Value);
            Assert.Equal(0, original.StartCount);
            Assert.Equal(1, replacement.StartCount);
            await next.DisposeAsync();
            Assert.Equal(0, replacement.CancellationCount);
            Assert.Equal(0, replacement.DisposeCount);
            replacement.Complete(new SubagentResult([], SubagentStopReason.Completed));
            await replacement.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Single(parent.Session.SnapshotEvents(), e => e.Type == "subagent/model-selection-policy");
            if (initiallyPresent) await scope.DisposeAsync();
            else stop();
            await using var after = fixture.Runtime.RegisterProvider(original);
            Assert.False(Visible("subagent"));
            Assert.False(Visible("list_subagent_models"));
        }
        finally
        {
            replacement.Complete(new SubagentResult([], SubagentStopReason.Aborted));
            if (registration != null) await registration.DisposeAsync();
            await scope.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("fresh", "host")]
    [InlineData("resume", "original")]
    [InlineData("empty-resume", null)]
    [InlineData("unrecorded-resume", null)]
    [InlineData("child", "original")]
    [InlineData("missing-parent", null)]
    [InlineData("disabled", null)]
    public async Task DurableDelegationUsesRecordedAuthority(string scenario, string? expected)
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync(new()
        { Capabilities = new(SupportsAgentOptions: true) });
        var ctx = fixture.Context;
        var sessions = new SessionStore(ctx);
        var projections = new SessionProjectionRegistry(ctx);
        _ = new SystemPrompt.SystemPrompt(ctx, new());
        var tools = new ToolRuntime(ctx, new(Mode: ToolPresentationMode.Native));
        new LlmRuntime(ctx).RegisterAdapter(["p"], new ProbeRouteAdapter([]));
        var source = sessions.Create(id: new("policy-owner"));
        const string policyEvent = "subagent/model-selection-policy";
        Scope.Scope Mount(Session target, string? configured)
        {
            var owner = new SubagentWaiterTests.FakeAgent(target.Id.Value, ctx, target);
            var scope = Scope.Scope.Mint(ctx, owner);
            fixture.Runtime.InstallSessionDelegationTool(scope.Ctx, fixture.Provider.Name,
                freshSessionRoutes: configured == null ? null : [new("p", configured)]);
            return scope;
        }
        if (scenario is "resume" or "child")
        {
            var first = Mount(source, "original");
            await first.DisposeAsync();
            if (scenario == "resume")
                source.Append(new UnknownSessionEvent(policyEvent, new Dictionary<string, object?> { ["allowedModels"] = null }));
        }
        if (scenario == "unrecorded-resume")
            source.Append(new UnknownSessionEvent(AgentPresetProjectionUnit.EventType,
                new Dictionary<string, object?> { ["agentPreset"] = "coding" }));
        var session = scenario switch
        {
            "resume" or "unrecorded-resume" => await ReopenJsonlAsync(ctx, source),
            "empty-resume" => Session.FromRestore(source.Id, [], source.Header, SessionLogOffset.Zero, SessionSeedEventState.Detached),
            "child" or "missing-parent" => sessions.Create(id: new("policy-child"), options: new()
            {
                Meta = new() { IsSubagentOrigin = true, ParentSession = scenario == "child" ? source.Id : new("missing") },
            }),
            _ => source,
        };
        var scope = Mount(session, scenario == "disabled" ? null : "host");
        try
        {
            var agent = Scope.ScopeGraph.Of(scope.Ctx);
            Assert.Equal(expected != null, tools.Schemas(agent).Any(t => t.Name == "list_subagent_models"));
            Assert.True(projections.TryGetState(session, "subagentModelSelectionPolicy", out var state));
            Assert.Equal(expected, state?[0]?["model"]?.GetValue<string>());
            if (expected != null)
            {
                var outcome = await tools.ExecuteAsync(new(new ToolCallId("inspect-policy"), "list_subagent_models",
                    new Dictionary<string, object?> { ["provider"] = "p", ["model"] = expected }, new AbortController().Signal, Agent: agent));
                Assert.IsType<ToolExecutionResult.Success>(outcome.Value);
                if (expected == "original")
                {
                    var denied = await tools.ExecuteAsync(new(new ToolCallId("try-host"), "list_subagent_models",
                        new Dictionary<string, object?> { ["provider"] = "p", ["model"] = "host" }, new AbortController().Signal, Agent: agent));
                    Assert.IsType<ToolExecutionResult.Failure>(denied.Value);
                }
            }
            Assert.DoesNotContain("subagentModelSelectionPolicy", projections.Snapshot(session).Values.Keys);
            Assert.Equal(scenario == "resume" ? 2 : expected == null ? 0 : 1,
                session.SnapshotEvents().Count(e => e.Type == policyEvent));
        }
        finally { await scope.DisposeAsync(); }
    }

    private static async Task<Session> ReopenJsonlAsync(Context ctx, Session session)
    {
        var directory = Directory.CreateTempSubdirectory("subagent-policy-");
        try
        {
            var persistence = new JsonlSessionPersistence(ctx, new(directory.FullName), new AgentPresetProjectionTests.CatalogFormat());
            var writer = await persistence.CreateAsync(session.Header);
            try { await writer.AppendAsync(session.SnapshotEvents()); }
            finally { await writer.CloseAsync(); }
            var reader = await persistence.OpenAsync(session.Id, SessionAccess.Read);
            try
            {
                var history = await reader.ReadAsync(0, null);
                return Session.FromRestore(session.Id, history.Events, reader.Header, reader.InheritedEventCount, history.EventState);
            }
            finally { await reader.CloseAsync(); }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("duplicate")]
    [InlineData("malformed-history")]
    public async Task InvalidDurableDelegationPolicyDoesNotGrantTools(string scenario)
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync(new()
        { Capabilities = new(SupportsAgentOptions: true) });
        var ctx = fixture.Context;
        _ = new SessionProjectionRegistry(ctx);
        _ = new SystemPrompt.SystemPrompt(ctx, new());
        var tools = new ToolRuntime(ctx, new(Mode: ToolPresentationMode.Native));
        var parent = fixture.Parent.Agent;
        if (scenario == "malformed-history")
            parent.Session.Append(new UnknownSessionEvent("subagent/model-selection-policy", new Dictionary<string, object?>()));
        var scope = Scope.Scope.Mint(ctx, parent);
        try
        {
            var error = Assert.Throws<InvalidOperationException>(() => fixture.Runtime.InstallSessionDelegationTool(
                scope.Ctx, fixture.Provider.Name, scenario switch
                {
                    "empty" => [],
                    "duplicate" => [new("p", "m"), new("p", "m")],
                    _ => [new("p", "host")],
                }));
            Assert.Contains(scenario == "duplicate" ? "repeats route" : "at least one", error.Message);
            Assert.DoesNotContain(tools.Schemas(parent), t => t.Name is "subagent" or "list_subagent_models");
            Assert.Equal(scenario == "malformed-history" ? 1 : 0,
                parent.Session.SnapshotEvents().Count(e => e.Type == "subagent/model-selection-policy"));
        }
        finally { await scope.DisposeAsync(); }
    }

    [Theory]
    [InlineData(null, null, "p — p", false)]
    [InlineData("p", null, "p/listed — Listed: public", false)]
    [InlineData("p", "unlisted", "p/unlisted — unlisted\nReasoning efforts:\nhigh (default) — High", false)]
    [InlineData("p", "hidden", "child LLM route \"p/hidden\" is not allowed for this Session", true)]
    [InlineData("secret", null, "LLM provider \"secret\" is not allowed for this Session", true)]
    [InlineData("offline", null, "LLM provider \"offline\" is not registered; available providers: p", true)]
    [InlineData(null, "listed", "`model` requires `provider`", true)]
    [InlineData("", null, "`provider` must be non-empty", true)]
    [InlineData("p", "", "`model` must be non-empty", true)]
    [InlineData(null, null, "(no LLM providers)", false, "empty-policy")]
    [InlineData("p", null, "(no advertised models for p)", false, "unlisted-only")]
    [InlineData("p", "simple", "p/simple — simple\nReasoning efforts:\n(no advertised reasoning efforts)", false, "simple")]
    [InlineData(null, null, "cannot discover child LLM routes because the `llm` service is unavailable", true, "no-llm")]
    public async Task DiscoveryReadsOnlyAllowedRoutes(string? provider, string? model, string expected, bool error,
        string setup = "catalog")
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync(new()
        { Capabilities = new(SupportsAgentOptions: true) });
        _ = new SystemPrompt.SystemPrompt(fixture.Context, new());
        var tools = new ToolRuntime(fixture.Context, new(Mode: ToolPresentationMode.Native));
        var resolved = new List<(string, string)>();
        if (setup != "no-llm")
            new LlmRuntime(fixture.Context).RegisterAdapter(["secret", "p"], new ProbeRouteAdapter(resolved));
        var agent = fixture.Parent.Agent;
        var scope = Scope.Scope.Mint(fixture.Context, agent);
        try
        {
            var uninstall = fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name,
                allowedRoutes: setup switch
                {
                    "empty-policy" => [],
                    "unlisted-only" => [new("p", "unlisted")],
                    "simple" => [new("p", "simple")],
                    _ => [new("offline", "m"), new("p", "listed"), new("p", "unlisted")],
                });
            var args = new Dictionary<string, object?>();
            if (provider != null) args["provider"] = provider;
            if (model != null) args["model"] = model;
            var result = await tools.ExecuteAsync(new(new ToolCallId("catalog"), "list_subagent_models", args,
                new AbortController().Signal, Agent: agent));
            if (error)
            {
                var failure = Assert.IsType<ToolExecutionResult.Failure>(result.Value);
                Assert.Contains(expected, Assert.IsType<TextBlock>(Assert.Single(failure.Content)).Text);
            }
            else
            {
                var success = Assert.IsType<ToolExecutionResult.Success>(result.Value);
                Assert.Equal(expected, success.Value);
                Assert.Equal(expected, Assert.IsType<TextBlock>(Assert.Single(success.Content)).Text);
            }
            if (model is "unlisted" or "simple") Assert.Equal(("p", model), Assert.Single(resolved));
            else Assert.Empty(resolved);
            Assert.Equal(0, fixture.Provider.StartCount);
            uninstall();
            Assert.DoesNotContain(tools.Schemas(agent), t => t.Name is "subagent" or "list_subagent_models");
        }
        finally
        {
            await scope.DisposeAsync();
        }
    }

    [Fact]
    public async Task DelegationToolRequiresItsInstalledProviderAndParentScope()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        _ = new SystemPrompt.SystemPrompt(fixture.Context, new());
        var tools = new ToolRuntime(fixture.Context, new(Mode: ToolPresentationMode.Native));
        var parent = fixture.Parent.Agent;
        var scope = Scope.Scope.Mint(fixture.Context, parent);
        try
        {
            Assert.Throws<InvalidOperationException>(() => fixture.Runtime.InstallDelegationTool(fixture.Context, "bound"));
            Assert.Throws<InvalidOperationException>(() => fixture.Runtime.InstallDelegationTool(scope.Ctx, "bound"));
            var original = new FakeSubagentProvider("bound");
            await using var registration = fixture.Runtime.RegisterProvider(original);
            Assert.Throws<InvalidOperationException>(() => fixture.Runtime.InstallDelegationTool(scope.Ctx, "bound", allowedRoutes: []));
            fixture.Runtime.InstallDelegationTool(scope.Ctx, "bound");
            await registration.DisposeAsync();
            var replacement = new FakeSubagentProvider("bound");
            await using var next = fixture.Runtime.RegisterProvider(replacement);
            var outcome = await tools.ExecuteAsync(new(new ToolCallId("delegate"), "subagent",
                new Dictionary<string, object?> { ["prompt"] = "task", ["description"] = "bound provider" },
                new AbortController().Signal, Agent: parent));
            var failure = Assert.IsType<ToolExecutionResult.Failure>(outcome.Value);
            Assert.Contains("reinstall", Assert.IsType<TextBlock>(Assert.Single(failure.Content)).Text);
            Assert.Equal(0, original.StartCount);
            Assert.Equal(0, replacement.StartCount);
        }
        finally
        {
            await scope.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("allowed")]
    [InlineData("denied")]
    [InlineData("disabled")]
    [InlineData("missing-prompt")]
    [InlineData("plain")]
    public async Task ScopedDelegationToolRoutesOnlyAuthorizedCalls(string scenario)
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync(new()
        { Capabilities = new(SupportsAgentOptions: true) });
        _ = new SystemPrompt.SystemPrompt(fixture.Context, new());
        var tools = new ToolRuntime(fixture.Context, new(Mode: ToolPresentationMode.Native));
        var agent = fixture.Parent.Agent;
        var scope = Scope.Scope.Mint(fixture.Context, agent);
        var resolved = new List<(string, string)>();
        new LlmRuntime(fixture.Context).RegisterAdapter(["p"], new ProbeRouteAdapter(resolved));
        try
        {
            fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name,
                allowedRoutes: scenario is "disabled" or "plain" ? null : [new("p", "m")]);
            Assert.DoesNotContain(tools.Schemas(), t => t.Name == "subagent");
            var schema = Assert.Single(tools.Schemas(agent), t => t.Name == "subagent");
            var properties = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(schema.Parameters["properties"]);
            Assert.Equal(scenario is not ("disabled" or "plain"), properties.ContainsKey("provider"));
            Assert.Equal(properties.ContainsKey("provider"), tools.Schemas(agent).Any(t => t.Name == "list_subagent_models"));
            var args = new Dictionary<string, object?>
            { ["description"] = "inspect logs", ["provider"] = "p", ["model"] = scenario == "denied" ? "other" : "m" };
            if (scenario != "missing-prompt") args["prompt"] = "read logs";
            if (scenario == "plain")
            {
                args.Remove("provider");
                args.Remove("model");
            }
            var outcome = await tools.ExecuteAsync(new(new ToolCallId("delegate"), "subagent", args,
                new AbortController().Signal, Agent: agent)).WaitAsync(TimeSpan.FromSeconds(5));
            if (scenario is not ("allowed" or "plain"))
            {
                var failure = Assert.IsType<ToolExecutionResult.Failure>(outcome.Value);
                Assert.Contains(scenario switch
                {
                    "disabled" => "disabled",
                    "denied" => "not allowed",
                    _ => "prompt",
                }, Assert.IsType<TextBlock>(Assert.Single(failure.Content)).Text);
                Assert.Empty(resolved);
                Assert.Equal(0, fixture.Provider.StartCount);
                return;
            }
            var success = Assert.IsType<ToolExecutionResult.Success>(outcome.Value);
            var receipt = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(success.Value);
            Assert.Equal(2, receipt.Count);
            Assert.Equal("activation", receipt["kind"]);
            Assert.Equal(fixture.Provider.RunId.Value, receipt["subagentId"]);
            Assert.Equal($"started subagent {fixture.Provider.RunId.Value}", Assert.IsType<TextBlock>(Assert.Single(success.Content)).Text);
            if (scenario == "allowed") Assert.Equal(("p", "m"), Assert.Single(resolved));
            else Assert.Empty(resolved);
            var request = fixture.Provider.Request!;
            Assert.Same(agent, request.Parent);
            Assert.Equal("inspect logs", request.Label);
            Assert.Equal("read logs", Assert.IsType<TextBlock>(Assert.Single(request.Prompt)).Text);
            Assert.Contains(agent.Session.SnapshotEvents(), e => e is UnknownSessionEvent { EventType: SubagentCatalog.EventType });
        }
        finally
        {
            await scope.DisposeAsync();
        }
        Assert.DoesNotContain(tools.Schemas(agent), t => t.Name == "subagent");
    }

    [Theory]
    [InlineData("change")]
    [InlineData("parent")]
    [InlineData("configured")]
    [InlineData("no-preflight")]
    [InlineData("max-only")]
    [InlineData("same")]
    public async Task RoutePreflightPreservesOmissionAndValidatesTheEffectiveRoute(string scenario)
    {
        var provider = new FakeSubagentProvider
        {
            Capabilities = new(SupportsAgentOptions: true),
            AgentRouteDefaults = scenario == "parent" ? null : new("static", "baseline"),
        };
        await using var fixture = await ExternalActivationFixture.CreateAsync(provider);
        fixture.Parent.Agent.Session.Append(new RequestHeaderEvent(new EpochHeader
        { Config = new() { Provider = "parent-llm", Model = "current" } }, RequestHeaderReason.Initial));
        var resolved = new List<(string, string)>();
        if (scenario is not ("no-preflight" or "max-only"))
            new LlmRuntime(fixture.Context).RegisterAdapter(["static", "parent-llm", "new"], new ProbeRouteAdapter(resolved));
        var configured = scenario switch
        {
            "change" => new AgentOptions { Model = "configured", ReasoningEffort = new("old"), MaxTokens = 32 },
            "configured" => new AgentOptions { Model = "configured" },
            "same" => new AgentOptions { Model = "configured", ReasoningEffort = new("high") },
            "max-only" => new AgentOptions { MaxTokens = 64 },
            _ => null,
        };
        var selection = scenario switch
        {
            "change" => new SubagentRouteRequest("new", "chosen"),
            "parent" => new SubagentRouteRequest(ReasoningEffort: "high"),
            "same" => new SubagentRouteRequest("static", "configured"),
            _ => new SubagentRouteRequest(),
        };
        await fixture.Runtime.StartExternalWithRouteAsync(fixture.Context, provider.Name, new()
        { Parent = fixture.Parent.Agent, Prompt = [], AgentOptions = configured }, SubagentDelivery.Caller, selection,
            [new("new", "chosen"), new("parent-llm", "current"), new("static", "configured")], default);
        var actual = provider.Request!.AgentOptions;
        switch (scenario)
        {
            case "same":
                Assert.Equal(("static", "configured"), Assert.Single(resolved));
                Assert.Equal(new ReasoningEffortId("high"), actual!.ReasoningEffort);
                break;
            case "max-only":
                Assert.Equal(configured, actual);
                Assert.Empty(resolved);
                break;
            case "no-preflight":
                Assert.Null(actual);
                Assert.Empty(resolved);
                break;
            case "parent":
                Assert.Equal(("parent-llm", "current"), Assert.Single(resolved));
                Assert.Null(actual!.Provider);
                Assert.Null(actual.Model);
                Assert.Equal(new ReasoningEffortId("high"), actual.ReasoningEffort);
                break;
            case "configured":
                Assert.Equal(("static", "configured"), Assert.Single(resolved));
                Assert.Equal(("static", "configured"), (actual!.Provider, actual.Model));
                break;
            default:
                Assert.Equal(("new", "chosen"), Assert.Single(resolved));
                Assert.Equal(("new", "chosen"), (actual!.Provider, actual.Model));
                Assert.Null(actual.ReasoningEffort);
                Assert.Equal(32, actual.MaxTokens);
                break;
        }
    }

    [Theory]
    [InlineData("half", "child LLM `provider` and `model` must be supplied together")]
    [InlineData("disabled", "child model selection is disabled for this tool instance")]
    [InlineData("denied", "child LLM route \"p/m\" is not allowed for this Session")]
    [InlineData("missing-llm", "cannot resolve the selected child LLM route because the `llm` service is unavailable")]
    public async Task RouteRejectionPrecedesExternalStart(string scenario, string expected)
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Runtime.StartExternalWithRouteAsync(fixture.Context, fixture.Provider.Name, new()
            { Parent = fixture.Parent.Agent, Prompt = [] }, SubagentDelivery.Caller,
                new("p", scenario == "half" ? null : "m"), scenario switch
                { "disabled" => null, "denied" => [], _ => [new("p", "m")] }, default));
        Assert.Equal(expected, error.Message);
        Assert.Equal(0, fixture.Provider.StartCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyMatchingInheritedRouteUsesTheParentsEffortForPreflight(bool hasStaticDefaults)
    {
        var provider = new FakeSubagentProvider
        {
            Capabilities = new(SupportsAgentOptions: true),
            AgentRouteDefaults = hasStaticDefaults ? new("p", "m") : null,
        };
        await using var fixture = await ExternalActivationFixture.CreateAsync(provider);
        fixture.Parent.Agent.Session.Append(new RequestHeaderEvent(new EpochHeader
        { Config = new() { Provider = "p", Model = "m", ReasoningEffort = new("unsupported") } }, RequestHeaderReason.Initial));
        new LlmRuntime(fixture.Context).RegisterAdapter(["p"], new ProbeRouteAdapter([]));
        var start = fixture.Runtime.StartExternalWithRouteAsync(fixture.Context, provider.Name, new()
        { Parent = fixture.Parent.Agent, Prompt = [], AgentOptions = new() { Model = "m" } },
            SubagentDelivery.Caller, new(), null, default);
        if (hasStaticDefaults)
        {
            await start;
            Assert.Null(provider.Request!.AgentOptions!.ReasoningEffort);
        }
        else
        {
            var error = await Assert.ThrowsAsync<LlmError>(() => start);
            Assert.Contains("does not support reasoning effort \"unsupported\"", error.Message);
            Assert.Equal(0, provider.StartCount);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RoutePreflightCannotStartAReplacementOrCanceledRun(bool replace)
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var original = new FakeSubagentProvider("selected") { Capabilities = new(SupportsAgentOptions: true) };
        var replacement = new FakeSubagentProvider("selected") { Capabilities = original.Capabilities };
        await using var registration = fixture.Runtime.RegisterProvider(original);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        new LlmRuntime(fixture.Context).RegisterAdapter(["p"], new ProbeRouteAdapter([], () =>
        {
            entered.SetResult();
            return resume.Task;
        }));
        var pending = fixture.Runtime.StartExternalWithRouteAsync(fixture.Context, original.Name,
            new() { Parent = fixture.Parent.Agent, Prompt = [], AgentOptions = new() { Provider = "p", Model = "m" } },
            SubagentDelivery.Caller, new(), null, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (replace)
        {
            await registration.DisposeAsync();
            await using var next = fixture.Runtime.RegisterProvider(replacement);
            resume.SetResult();
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
            Assert.Contains("changed while resolving the child LLM route", error.Message);
        }
        else
        {
            cancellation.Cancel();
            resume.SetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        }
        Assert.Equal(0, original.StartCount);
        Assert.Equal(0, replacement.StartCount);
    }

    [Fact]
    public async Task ExternalSlotIsSharedWithLocalStartsUntilProviderCleanupFinishes()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        Task<SubagentActivation> Local(string id) => fixture.Runtime.StartLocalAsync(fixture.Context,
            fixture.Parent.Agent, SubagentWaiterTests.NewOptions(id), SubagentWaiterTests.ParkedMessage(id));
        var locals = new List<SubagentActivation>();
        fixture.Provider.BlockStart();
        fixture.Provider.BlockDispose();
        var pending = fixture.StartAsync();
        try
        {
            await fixture.Provider.StartEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (int i = 0; i < 7; i++) locals.Add(await Local($"local-{i}"));
            async Task AtCapacity() =>
                Assert.Equal("ACTIVATION_LIMIT_REACHED", (await Assert.ThrowsAsync<SubagentError>(() => Local("extra"))).Code);
            await AtCapacity();
            fixture.Provider.ReleaseStart.TrySetResult();
            var external = await pending;
            fixture.Provider.Complete(new SubagentResult([], SubagentStopReason.Completed));
            await fixture.Provider.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await AtCapacity();
            fixture.Provider.ReleaseDispose.TrySetResult();
            await external.Result;
            locals.Add(await Local("extra"));
        }
        finally
        {
            fixture.Provider.ReleaseStart.TrySetResult();
            fixture.Provider.ReleaseDispose.TrySetResult();
            var external = await pending;
            fixture.Provider.Complete(new SubagentResult([], SubagentStopReason.Completed));
            await external.Result;
            foreach (var local in locals) await local.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IndependentPresetReachesProviderWithoutApplyingItsDefaultRoute(bool explicitRoute)
    {
        var provider = new FakeSubagentProvider
        {
            Capabilities = new(SupportsAgentOptions: true) { SupportsAgentPreset = true },
            AgentRouteDefaults = new("default-provider", "default-model"),
        };
        await using var fixture = await ExternalActivationFixture.CreateAsync(provider);
        var registered = fixture.Runtime.FindProvider(provider.Name)!;
        Assert.Equal(new SubagentRouteDefaults("default-provider", "default-model"), registered.AgentRouteDefaults);
        await fixture.StartAsync(new SubagentStartRequest
        {
            Parent = fixture.Parent.Agent, Prompt = [new TextBlock("work")], AgentPreset = "review",
            AgentOptions = explicitRoute ? new() { Provider = "chosen-provider", Model = "chosen-model" } : null,
        });
        Assert.Equal("review", provider.Request!.AgentPreset);
        if (explicitRoute)
        {
            Assert.Equal("chosen-provider", provider.Request.AgentOptions!.Provider);
            Assert.Equal("chosen-model", provider.Request.AgentOptions.Model);
        }
        else Assert.Null(provider.Request.AgentOptions);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task IneligibleIndependentPresetIsRefusedBeforeStart(bool supportsPreset, bool inherits)
    {
        var provider = new FakeSubagentProvider
        {
            Capabilities = new() { SupportsAgentPreset = supportsPreset }, InheritsParentContext = inherits,
        };
        await using var fixture = await ExternalActivationFixture.CreateAsync(provider);
        var error = await Assert.ThrowsAsync<SubagentError>(() => fixture.StartAsync(new SubagentStartRequest
        {
            Parent = fixture.Parent.Agent, Prompt = [], AgentPreset = "review",
        }));
        Assert.Equal("UNSUPPORTED_CAPABILITY", error.Code);
        Assert.Equal($"subagent provider \"{provider.Name}\" does not support independent agent preset selection", error.Message);
        Assert.Equal(0, provider.StartCount);
    }

    [Fact]
    public async Task StartRejectsMissingProviderBeforeCallingAnyProvider()
    {
        var (ctx, registry, _) = SubagentWaiterTests.CreateRegistry();
        var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
        var runtime = new SubagentRuntime(ctx);
        var request = new SubagentStartRequest
        {
            Parent = parent.Agent,
            Prompt = [new TextBlock("work")],
            Label = "external work",
        };

        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => runtime.StartExternalAsync(
                    ctx,
                    "missing",
                    request,
                    SubagentDelivery.Caller,
                    default));
        }
        finally
        {
            await parent.Dispose();
            await ctx.Fiber.DisposeAsync();
        }
    }

    [Fact]
    public async Task RefusingFollowUpLeavesExternalRunAndResultIntact()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var activation = await fixture.StartAsync();
        var error = await Assert.ThrowsAsync<SubagentError>(() =>
            fixture.Runtime.SendMessageAsync(fixture.Parent.Agent, activation.ChildId, [new TextBlock("follow up")]));
        Assert.Equal("NOT_CONTINUABLE", error.Code);
        Assert.False(activation.Result.IsCompleted);
        Assert.False(fixture.Provider.Request!.CancellationToken.IsCancellationRequested);
        Assert.Equal(0, fixture.Provider.DisposeCount);

        var expected = new SubagentResult([new TextBlock("original result")], SubagentStopReason.Completed);
        fixture.Provider.Complete(expected);
        Assert.Equal(expected, await activation.Result.WaitAsync(TimeSpan.FromSeconds(2)));
        await activation.DisposeAsync();
        Assert.Equal(1, fixture.Provider.DisposeCount);
    }

    [Fact]
    public async Task PublishedActivationKeepsProviderRunAfterCallerCancellation()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        using var callerCancellation = new CancellationTokenSource();

        var activation = await fixture.StartAsync(cancellationToken: callerCancellation.Token);

        Assert.Equal(new SessionId("remote-child"), activation.ChildId);
        Assert.Same(fixture.Parent.Agent, fixture.Provider.Request!.Parent);
        Assert.Equal(Environment.CurrentDirectory, fixture.Provider.Request.Cwd);
        Assert.False(fixture.Provider.Request.CancellationToken.IsCancellationRequested);

        callerCancellation.Cancel();
        Assert.False(fixture.Provider.Request.CancellationToken.IsCancellationRequested);

        var expected = new SubagentResult([new TextBlock("done")], SubagentStopReason.Completed);
        fixture.Provider.BlockDispose();
        fixture.Provider.Complete(expected);
        await fixture.Provider.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(activation.Result.IsCompleted);
        fixture.Provider.ReleaseDispose.TrySetResult();

        Assert.Equal(expected, await activation.Result.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(1, fixture.Provider.DisposeCount);
        var firstDispose = activation.DisposeAsync();
        var secondDispose = activation.DisposeAsync();
        Assert.Same(firstDispose, secondDispose);
        await firstDispose;
    }

    [Fact]
    public async Task StartCancellationWaitsForProviderRunCleanup()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        using var callerCancellation = new CancellationTokenSource();
        fixture.Provider.BlockStart();
        fixture.Provider.BlockDispose();

        var starting = fixture.StartAsync(cancellationToken: callerCancellation.Token);
        await fixture.Provider.StartEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        callerCancellation.Cancel();
        Assert.True(fixture.Provider.Request!.CancellationToken.IsCancellationRequested);

        fixture.Provider.ReleaseStart.TrySetResult();
        await fixture.Provider.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(starting.IsCompleted);
        fixture.Provider.ReleaseDispose.TrySetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => starting);
        Assert.Equal(1, fixture.Provider.DisposeCount);
        Assert.Empty(fixture.Lifecycle.CaptureDescendants(fixture.Parent.Agent).ExternalDescendants);
    }

    [Fact]
    public async Task UnsupportedRequestedCapabilityIsRejectedBeforeProviderStart()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();

        var request = new SubagentStartRequest
        {
            Parent = fixture.Parent.Agent,
            Prompt = [new TextBlock("work")],
            AgentOptions = new AgentOptions(),
        };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.StartAsync(request));
        Assert.Equal(0, fixture.Provider.StartCount);
    }

    [Fact]
    public async Task OversizedDiagnosticIsTruncatedAndResultStillSettles()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var activation = await fixture.StartAsync();
        fixture.Provider.Complete(new SubagentResult(
            [],
            SubagentStopReason.Error,
            Diagnostic: new string('x', 4097)));

        var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

        // 截断，不拒绝（§1205 改判，对齐上游 limitSubagentDiagnostic）：超长诊断不再把
        // 整个 run 打成失败，结果照常结算、provider 照常清理。
        Assert.Equal(SubagentStopReason.Error, result.StopReason);
        Assert.Equal(
            new string('x', SubagentDiagnostics.MaxBytes - Encoding.UTF8.GetByteCount(SubagentDiagnostics.TruncationSuffix))
                + SubagentDiagnostics.TruncationSuffix,
            result.Diagnostic);
        Assert.Equal(1, fixture.Provider.DisposeCount);
    }

    [Fact]
    public async Task LocalIdentityCollisionDisposesUnpublishedProviderRun()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var local = await fixture.Registry.CreateAsync(
            fixture.Context,
            SubagentWaiterTests.NewOptions("remote-child", fixture.Parent.Agent));

        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.StartAsync());

            Assert.Equal(1, fixture.Provider.DisposeCount);
            Assert.Empty(fixture.Lifecycle.CaptureDescendants(fixture.Parent.Agent).ExternalDescendants);
        }
        finally
        {
            await local.Dispose();
        }
    }

    [Fact]
    public async Task ParentDeliveryPublishesCatalogAndPairedLifecycleEvents()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var parentInboxCount = fixture.Parent.Agent.Inbox.NextStep.Count
            + fixture.Parent.Agent.Inbox.NextTurn.Count;
        var eventNames = new List<string>();
        var eventPayloads = new List<object?>();
        _ = fixture.Context.On(SubagentLifecycleEventNames.Start, args =>
        {
            eventNames.Add(SubagentLifecycleEventNames.Start);
            eventPayloads.Add(args[0]);
            return null;
        });
        _ = fixture.Context.On(SubagentLifecycleEventNames.End, args =>
        {
            eventNames.Add(SubagentLifecycleEventNames.End);
            eventPayloads.Add(args[0]);
            return null;
        });

        var activation = await fixture.StartAsync(
            new SubagentStartRequest
            {
                Parent = fixture.Parent.Agent,
                Prompt = [new TextBlock("work")],
                Label = "child work",
            },
            SubagentDelivery.Parent);
        var catalogEvents = fixture.Parent.Agent.Session.SnapshotEvents()
            .OfType<UnknownSessionEvent>()
            .Where(item => item.EventType == SubagentCatalog.EventType)
            .ToArray();

        Assert.Single(catalogEvents);
        var catalogData = Assert.IsType<Dictionary<string, object?>>(catalogEvents[0].Data);
        Assert.Equal(2, catalogData["version"]);
        Assert.Equal("external", catalogData["mode"]);
        Assert.Equal(activation.ChildId.Value, catalogData["childId"]);
        Assert.Equal("child work", catalogData["label"]);
        Assert.IsType<long>(catalogData["childCreatedAt"]);
        Assert.Equal([SubagentLifecycleEventNames.Start], eventNames);
        var startInfo = Assert.IsType<SubagentRunInfo>(eventPayloads[0]);
        Assert.Equal(activation.ChildId, startInfo.ChildId);
        Assert.Equal("external", startInfo.Provider);
        Assert.False(startInfo.Local);

        fixture.Provider.Complete(new SubagentResult(
            [new TextBlock("closing")],
            SubagentStopReason.Completed,
            Structured: new Dictionary<string, object?> { ["answer"] = 42 },
            Diagnostic: "diagnostic"));
        await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal(
            [SubagentLifecycleEventNames.Start, SubagentLifecycleEventNames.End],
            eventNames);
        var endInfo = Assert.IsType<SubagentRunEndInfo>(eventPayloads[1]);
        Assert.Equal(activation.ChildId, endInfo.ChildId);
        Assert.Equal(SubagentStopReason.Completed, endInfo.StopReason);
        Assert.Equal([new TextBlock("closing")], endInfo.Output);
        var notices = fixture.Parent.Agent.Inbox.NextStep
            .Concat(fixture.Parent.Agent.Inbox.NextTurn)
            .Where(message => message.Source is SubagentSettledMessageSource)
            .ToArray();
        Assert.Single(notices);
        Assert.Equal(parentInboxCount + 1,
            fixture.Parent.Agent.Inbox.NextStep.Count + fixture.Parent.Agent.Inbox.NextTurn.Count);
        var noticeText = string.Join(
            "\n",
            notices[0].Content.OfType<TextBlock>().Select(block => block.Text));
        Assert.Contains("closing", noticeText);
        Assert.Contains("Structured result:", noticeText);
        Assert.Contains("diagnostic", noticeText);
    }

    [Fact]
    public async Task CallerDeliveryDoesNotPersistCatalogOrNotifyParent()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var parentInboxCount = fixture.Parent.Agent.Inbox.NextStep.Count
            + fixture.Parent.Agent.Inbox.NextTurn.Count;
        var eventNames = new List<string>();
        _ = fixture.Context.On(SubagentLifecycleEventNames.Start, _ =>
        {
            eventNames.Add(SubagentLifecycleEventNames.Start);
            return null;
        });
        _ = fixture.Context.On(SubagentLifecycleEventNames.End, _ =>
        {
            eventNames.Add(SubagentLifecycleEventNames.End);
            return null;
        });

        var activation = await fixture.StartAsync(SubagentDelivery.Caller);
        fixture.Provider.Complete(new SubagentResult([], SubagentStopReason.Completed));
        await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.DoesNotContain(
            fixture.Parent.Agent.Session.SnapshotEvents().OfType<UnknownSessionEvent>(),
            item => item.EventType == SubagentCatalog.EventType);
        Assert.Equal(
            parentInboxCount,
            fixture.Parent.Agent.Inbox.NextStep.Count + fixture.Parent.Agent.Inbox.NextTurn.Count);
        Assert.Equal(
            [SubagentLifecycleEventNames.Start, SubagentLifecycleEventNames.End],
            eventNames);
    }

    [Fact]
    public async Task WaitForChildrenJoinsExternalResultAndCleanup()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var activation = await fixture.StartAsync();
        var waiting = new SubagentWaiter(fixture.Context).WaitForChildrenAsync(fixture.Parent.Agent);

        Assert.False(waiting.IsCompleted);
        fixture.Provider.BlockDispose();
        fixture.Provider.Complete(new SubagentResult([], SubagentStopReason.Completed));
        await fixture.Provider.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(waiting.IsCompleted);

        fixture.Provider.ReleaseDispose.TrySetResult();
        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(2)));
        await activation.DisposeAsync();
    }

    [Fact]
    public async Task CleanupFailurePreservesResultAndReportsErrorAtDispose()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var activation = await fixture.StartAsync(SubagentDelivery.Parent);
        var expected = new SubagentResult([new TextBlock("done")], SubagentStopReason.Completed);
        var cleanupFailure = new InvalidOperationException("provider cleanup failed");
        SubagentRunEndInfo? endInfo = null;
        _ = fixture.Context.On(SubagentLifecycleEventNames.End, args =>
        {
            endInfo = Assert.IsType<SubagentRunEndInfo>(args[0]);
            return null;
        });
        fixture.Provider.DisposeFailure = cleanupFailure;

        fixture.Provider.Complete(expected);

        Assert.Equal(expected, await activation.Result.WaitAsync(TimeSpan.FromSeconds(2)));
        var observedFailure = await Assert.ThrowsAsync<InvalidOperationException>(activation.DisposeAsync);
        Assert.Same(cleanupFailure, observedFailure);
        Assert.NotNull(endInfo);
        Assert.Equal(SubagentStopReason.Error, endInfo.StopReason);
    }

    [Fact]
    public async Task InterruptRequiresDirectParentAuthorityAndCancelsOnlyOnce()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var activation = await fixture.StartAsync(SubagentDelivery.Parent);
        var signal = fixture.Provider.Request!.CancellationToken;

        fixture.Provider.BlockDispose();
        fixture.Provider.CompleteOnDispose = true;
        Assert.Throws<UnauthorizedAccessException>(() => fixture.Runtime.Interrupt(
            activation.ChildId,
            new SubagentInterruptAuthority.Parent(new SessionId("other-parent"))));
        Assert.False(signal.IsCancellationRequested);
        Assert.False(fixture.Provider.DisposeEntered.Task.IsCompleted);

        try
        {
            var authority = new SubagentInterruptAuthority.Parent(fixture.Parent.Agent.Id);
            fixture.Runtime.Interrupt(activation.ChildId, authority);
            fixture.Runtime.Interrupt(activation.ChildId, authority);
            await fixture.Provider.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(signal.IsCancellationRequested);
            Assert.Equal(1, fixture.Provider.CancellationCount);
            Assert.False(activation.Result.IsCompleted);
            Assert.Single(fixture.Lifecycle.CaptureDescendants(fixture.Parent.Agent).ExternalDescendants);
        }
        finally { fixture.Provider.ReleaseDispose.TrySetResult(); }
        var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
        Assert.Equal(1, fixture.Provider.DisposeCount);
        var notice = Assert.Single(fixture.Parent.Agent.Inbox.NextTurn, message => message.Source is SubagentSettledMessageSource);
        var source = Assert.IsType<SubagentSettledMessageSource>(notice.Source);
        Assert.Equal(activation.ChildId.Value, source.SenderSessionId);
        Assert.Contains("was stopped before it finished", source.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InterruptAcceptsOnlyAnExactLiveAncestor()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var nestedParent = await fixture.Registry.CreateAsync(
            fixture.Context,
            SubagentWaiterTests.NewOptions("nested-parent", fixture.Parent.Agent));
        var unrelatedParent = await fixture.Registry.CreateAsync(
            fixture.Context,
            SubagentWaiterTests.NewOptions("unrelated-parent"));
        var activation = await fixture.Runtime.StartExternalAsync(
            fixture.Context,
            fixture.Provider.Name,
            new SubagentStartRequest
            {
                Parent = nestedParent.Agent,
                Prompt = [new TextBlock("nested work")],
            },
            SubagentDelivery.Caller,
            default);

        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => fixture.Runtime.Interrupt(
                activation.ChildId,
                new SubagentInterruptAuthority.Ancestor(unrelatedParent.Agent)));
            Assert.False(fixture.Provider.Request!.CancellationToken.IsCancellationRequested);

            var staleAncestor = nestedParent.Agent;
            await nestedParent.Dispose();
            Assert.Throws<UnauthorizedAccessException>(() => fixture.Runtime.Interrupt(
                activation.ChildId,
                new SubagentInterruptAuthority.Ancestor(staleAncestor)));
            Assert.False(fixture.Provider.Request.CancellationToken.IsCancellationRequested);

            fixture.Provider.CompleteOnDispose = true;
            fixture.Provider.BlockDispose();
            var cleanupFailure = new IOException("interrupt cleanup failed");
            fixture.Provider.DisposeFailure = cleanupFailure;
            fixture.Runtime.Interrupt(
                activation.ChildId,
                new SubagentInterruptAuthority.Ancestor(fixture.Parent.Agent));
            await fixture.Provider.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            var disposal = activation.DisposeAsync();
            Assert.True(fixture.Provider.Request.CancellationToken.IsCancellationRequested);
            Assert.False(activation.Result.IsCompleted);
            fixture.Provider.ReleaseDispose.TrySetResult();
            Assert.Same(cleanupFailure, await Assert.ThrowsAsync<IOException>(() => disposal.WaitAsync(TimeSpan.FromSeconds(2))));
            var result = await activation.Result.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(SubagentStopReason.Aborted, result.StopReason);
            Assert.Equal(1, fixture.Provider.DisposeCount);
        }
        finally
        {
            fixture.Provider.ReleaseDispose.TrySetResult();
            await nestedParent.Dispose();
            await unrelatedParent.Dispose();
        }
    }

    [Theory]
    [InlineData("drain")]
    [InlineData("parent-detach")]
    [InlineData("parent-replace")]
    public async Task StartRechecksPublicationAuthorityAfterStartListenerChange(string change)
    {
        // ⚠️ 对应上游 external-activation.spec.ts 的
        //    `rechecks publication authority after a start listener triggers drain/parent-detach/parent-replace`。
        //    subagent/start 事件发出时监听器若换了父代理的准入身份，provider 后端已经返回，
        //    publish 必须重新鉴权并拒绝，让 runtime 走回滚：后端只清一次、catalog 不留痕、
        //    不往父代理 inbox 注入结算。三态各错各的：drain → DRAINING，detach/replace → UNAUTHORIZED。
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var registry = fixture.Registry;
        var ctx = fixture.Context;

        // 自建 parent 并用 Enter 拿到确切的摘除句柄——detach/replace 必须作用在"那一条"登记上。
        var parent = new SubagentWaiterTests.FakeAgent("pub-parent", ctx);
        var detachParent = registry.Enter(parent, null);
        Action? detachReplacement = null;
        var inboxBefore = parent.Inbox.NextStep.Count + parent.Inbox.NextTurn.Count;
        var parentSession = parent.Session;

        _ = ctx.On(SubagentLifecycleEventNames.Start, _ =>
        {
            switch (change)
            {
                case "drain":
                    // 只关闭准入作用域，与上游 manager.drain() 在该监听器里的作用一致。
                    fixture.Lifecycle.BeginDrainDescendants([parent], [parent]);
                    break;
                case "parent-detach":
                    detachParent();
                    break;
                case "parent-replace":
                    detachParent();
                    var replacement = new SubagentWaiterTests.FakeAgent("pub-parent", ctx);
                    detachReplacement = registry.Enter(replacement, null);
                    break;
            }

            return null;
        });

        fixture.Provider.BlockStart();
        var starting = fixture.StartAsync(new SubagentStartRequest
        {
            Parent = parent,
            Prompt = [new TextBlock("work")],
        }, SubagentDelivery.Parent);
        await fixture.Provider.StartEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        fixture.Provider.ReleaseStart.TrySetResult();

        var error = await Assert.ThrowsAsync<SubagentError>(() => starting.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(change == "drain" ? "DRAINING" : "UNAUTHORIZED", error.Code);

        // 后端只清一次：回滚路径 dispose 恰好一次，不是"发布成功后又补一次"。
        Assert.Equal(1, fixture.Provider.DisposeCount);

        // catalog 不留痕：被拒的发布不该在父会话里留下外部子代理记录。
        Assert.DoesNotContain(
            parentSession.SnapshotEvents().OfType<UnknownSessionEvent>(),
            item => item.EventType == SubagentCatalog.EventType);

        // 父代理 inbox 不被注入结算消息。
        Assert.Equal(inboxBefore, parent.Inbox.NextStep.Count + parent.Inbox.NextTurn.Count);

        detachReplacement?.Invoke();
        detachParent();
    }

    [Fact]
    public async Task DrainWaitsForGatedStartRollbackBeforeReturning()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        fixture.Provider.BlockStart();
        fixture.Provider.BlockDispose();
        var eventNames = new List<string>();
        _ = fixture.Context.On(SubagentLifecycleEventNames.Start, _ =>
        {
            eventNames.Add(SubagentLifecycleEventNames.Start);
            return null;
        });
        _ = fixture.Context.On(SubagentLifecycleEventNames.End, _ =>
        {
            eventNames.Add(SubagentLifecycleEventNames.End);
            return null;
        });

        var starting = fixture.StartAsync(SubagentDelivery.Parent);
        await fixture.Provider.StartEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var draining = fixture.Registry.DrainDescendantsAsync([fixture.Parent.Agent]);
        await fixture.Provider.CancellationRequested.Task.WaitAsync(TimeSpan.FromSeconds(2));

        fixture.Provider.ReleaseStart.TrySetResult();
        await fixture.Provider.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(draining.IsCompleted);

        fixture.Provider.ReleaseDispose.TrySetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => starting.WaitAsync(TimeSpan.FromSeconds(2)));
        await draining.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Empty(fixture.Lifecycle.CaptureDescendants(fixture.Parent.Agent).ExternalDescendants);
        Assert.Empty(eventNames);
        Assert.DoesNotContain(
            fixture.Parent.Agent.Session.SnapshotEvents().OfType<UnknownSessionEvent>(),
            item => item.EventType == SubagentCatalog.EventType);
    }

    [Fact]
    public async Task DrainCancelsOnlyItsParentScopeAndIsIdempotent()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var siblingParent = await fixture.Registry.CreateAsync(
            fixture.Context,
            SubagentWaiterTests.NewOptions("sibling-parent"));
        var siblingProvider = new FakeSubagentProvider("sibling-provider")
        {
            RunId = new SessionId("sibling-run"),
        };
        var siblingRegistration = fixture.Runtime.RegisterProvider(siblingProvider);
        fixture.Provider.CompleteOnCancellation = true;

        try
        {
            var drainingActivation = await fixture.StartAsync();
            var siblingActivation = await fixture.Runtime.StartExternalAsync(
                fixture.Context,
                siblingProvider.Name,
                new SubagentStartRequest
                {
                    Parent = siblingParent.Agent,
                    Prompt = [new TextBlock("sibling")],
                },
                SubagentDelivery.Caller,
                default);

            await fixture.Registry.DrainDescendantsAsync([fixture.Parent.Agent])
                .WaitAsync(TimeSpan.FromSeconds(2));
            await drainingActivation.Result.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.True(fixture.Provider.Request!.CancellationToken.IsCancellationRequested);
            Assert.Equal(1, fixture.Provider.DisposeCount);
            Assert.False(siblingProvider.Request!.CancellationToken.IsCancellationRequested);
            Assert.False(siblingActivation.Result.IsCompleted);
            Assert.Single(fixture.Lifecycle.CaptureDescendants(siblingParent.Agent).ExternalDescendants);
            await fixture.Registry.DrainDescendantsAsync([fixture.Parent.Agent])
                .WaitAsync(TimeSpan.FromSeconds(2));
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.StartAsync());

            siblingProvider.Complete(new SubagentResult([], SubagentStopReason.Completed));
            await siblingActivation.Result.WaitAsync(TimeSpan.FromSeconds(2));
        }
        finally
        {
            await siblingRegistration.DisposeAsync();
            await siblingParent.Dispose();
        }
    }

    [Fact]
    public async Task WaitJoinsMixedLocalAndExternalDescendants()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        var local = await fixture.Runtime.StartLocalAsync(
            fixture.Context,
            fixture.Parent.Agent,
            SubagentWaiterTests.NewOptions("local-child"),
            SubagentWaiterTests.ParkedMessage("local-initial"));
        var external = await fixture.StartAsync();
        var waiting = new SubagentWaiter(fixture.Context).WaitForChildrenAsync(fixture.Parent.Agent);
        fixture.Provider.BlockDispose();
        fixture.Provider.Complete(new SubagentResult([], SubagentStopReason.Completed));
        await fixture.Provider.DisposeEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await local.DisposeAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(waiting.IsCompleted);

        fixture.Provider.ReleaseDispose.TrySetResult();
        Assert.True(await waiting.WaitAsync(TimeSpan.FromSeconds(2)));
        await external.Result.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task DrainClosesMixedLocalAndExternalDescendants()
    {
        await using var fixture = await ExternalActivationFixture.CreateAsync();
        fixture.Provider.CompleteOnCancellation = true;
        var local = await fixture.Runtime.StartLocalAsync(
            fixture.Context,
            fixture.Parent.Agent,
            SubagentWaiterTests.NewOptions("local-child"),
            SubagentWaiterTests.ParkedMessage("local-initial"));
        var localAgent = Assert.IsType<SubagentWaiterTests.FakeAgent>(
            fixture.Registry.Get(local.ChildId));
        var external = await fixture.StartAsync();

        await fixture.Registry.DrainDescendantsAsync([fixture.Parent.Agent])
            .WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Contains(localAgent.Cancels, item => item.Cause is ParentAgentCancel);
        Assert.Null(fixture.Registry.Get(local.ChildId));
        Assert.True(fixture.Provider.Request!.CancellationToken.IsCancellationRequested);
        Assert.Equal(1, fixture.Provider.DisposeCount);
        Assert.Empty(fixture.Lifecycle.CaptureDescendants(fixture.Parent.Agent).Descendants);
        Assert.Empty(fixture.Lifecycle.CaptureDescendants(fixture.Parent.Agent).ExternalDescendants);
        await Task.WhenAll(local.Result, external.Result).WaitAsync(TimeSpan.FromSeconds(2));
    }

    private sealed class ProbeRouteAdapter(List<(string, string)> resolved, Func<Task>? pause = null) : LlmAdapter
    {
        public override Task<IReadOnlyList<LlmModelInfo>> ListModelsAsync(string provider) =>
            Task.FromResult<IReadOnlyList<LlmModelInfo>>([
                new() { Provider = provider, Id = "hidden", Name = "Hidden" },
                new() { Provider = provider, Id = "listed", Name = "Listed", Description = "public" },
            ]);

        public override async Task<LlmResolvedModelInfo> ResolveModelAsync(string provider, string model, CancellationToken signal = default)
        {
            resolved.Add((provider, model));
            if (pause != null) await pause();
            return new() { Provider = provider, Id = model, Name = model,
                Reasoning = model == "simple" ? null : new([new(new("high"), "High")], new("high")) };
        }

        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) => throw new NotSupportedException();
    }

    private sealed class ExternalActivationFixture : IAsyncDisposable
    {
        private readonly IEffectHandle _registration;

        private ExternalActivationFixture(
            Context context,
            AgentHandle parent,
            SubagentRuntime runtime,
            FakeSubagentProvider provider,
            IEffectHandle registration)
        {
            Context = context;
            Parent = parent;
            Runtime = runtime;
            Provider = provider;
            _registration = registration;
        }

        internal Context Context { get; }

        internal AgentHandle Parent { get; }

        internal AgentRegistry Registry =>
            Context.Get<AgentRegistry>(AgentRegistry.ServiceName)!;

        internal SubagentRuntime Runtime { get; }

        internal FakeSubagentProvider Provider { get; }

        internal SubagentLifecycle Lifecycle =>
            Registry.SubagentLifecycle;

        internal static async Task<ExternalActivationFixture> CreateAsync(FakeSubagentProvider? provider = null)
        {
            var (ctx, registry, _) = SubagentWaiterTests.CreateRegistry();
            var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
            var runtime = new SubagentRuntime(ctx);
            provider ??= new FakeSubagentProvider();
            var registration = runtime.RegisterProvider(provider);
            return new ExternalActivationFixture(ctx, parent, runtime, provider, registration);
        }

        internal Task<SubagentActivation> StartAsync(
            SubagentDelivery delivery = SubagentDelivery.Caller,
            CancellationToken cancellationToken = default) =>
            StartAsync(new SubagentStartRequest
            {
                Parent = Parent.Agent,
                Prompt = [new TextBlock("work")],
            }, delivery, cancellationToken);

        internal Task<SubagentActivation> StartAsync(
            SubagentStartRequest request,
            SubagentDelivery delivery = SubagentDelivery.Caller,
            CancellationToken cancellationToken = default) =>
            Runtime.StartExternalAsync(
                Context,
                Provider.Name,
                request,
                delivery,
                cancellationToken);

        public async ValueTask DisposeAsync()
        {
            if (Provider.Run is not null && Provider.Request is not null)
            {
                Provider.Complete(new SubagentResult([], SubagentStopReason.Aborted));
            }

            await _registration.DisposeAsync();
            await Parent.Dispose();
            await Context.Fiber.DisposeAsync();
        }
    }

    private sealed class FakeSubagentProvider : ISubagentProvider
    {
        private readonly TaskCompletionSource<SubagentResult> _result =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _startGate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _disposeGate =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _startEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _disposeEntered =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _cancellationRequested =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _disposeCount;
        private int _cancellationCount;
        private int _blockStart;
        private int _blockDispose;

        internal FakeSubagentProvider(string name = "external")
        {
            Name = name;
        }

        internal string Name { get; }

        internal SessionId RunId { get; set; } = new("remote-child");

        string ISubagentProvider.Name => Name;

        public SubagentCapabilities Capabilities { get; init; } = new();

        public bool InheritsParentContext { get; init; }
        public SubagentRouteDefaults? AgentRouteDefaults { get; init; }

        internal ResolvedSubagentStartRequest? Request { get; private set; }

        internal SubagentRun? Run { get; private set; }

        internal int StartCount { get; private set; }

        internal int DisposeCount => Volatile.Read(ref _disposeCount);

        internal int CancellationCount => Volatile.Read(ref _cancellationCount);

        internal TaskCompletionSource StartEntered => _startEntered;

        internal TaskCompletionSource DisposeEntered => _disposeEntered;

        internal TaskCompletionSource CancellationRequested => _cancellationRequested;

        internal TaskCompletionSource ReleaseStart => _startGate;

        internal TaskCompletionSource ReleaseDispose => _disposeGate;

        internal Exception? DisposeFailure { get; set; }

        internal bool CompleteOnCancellation { get; set; }
        internal bool CompleteOnDispose { get; set; }

        internal void BlockStart() => Interlocked.Exchange(ref _blockStart, 1);

        internal void BlockDispose() => Interlocked.Exchange(ref _blockDispose, 1);

        internal void Complete(SubagentResult result) => _result.TrySetResult(result);

        public async Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request)
        {
            StartCount++;
            Request = request;
            _ = request.CancellationToken.Register(
                () =>
                {
                    Interlocked.Increment(ref _cancellationCount);
                    _cancellationRequested.TrySetResult();
                    if (CompleteOnCancellation)
                    {
                        _result.TrySetResult(new SubagentResult([], SubagentStopReason.Aborted));
                    }
                });
            _startEntered.TrySetResult();
            if (Volatile.Read(ref _blockStart) != 0)
            {
                await _startGate.Task;
            }

            Run = new SubagentRun(
                RunId,
                _result.Task,
                async () =>
                {
                    if (CompleteOnDispose) Complete(new([], SubagentStopReason.Aborted));
                    _disposeEntered.TrySetResult();
                    if (Volatile.Read(ref _blockDispose) != 0)
                    {
                        await _disposeGate.Task;
                    }

                    Interlocked.Increment(ref _disposeCount);
                    if (DisposeFailure is not null)
                    {
                        throw DisposeFailure;
                    }

                    return;
                });
            return Run;
        }
    }
}
