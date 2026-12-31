namespace Dsh.AgentLoop.Tests;

using System.Text.Json.Nodes;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// N037 tool-subagent Host 模型选择设置采样与运行时深度上下文判据
/// （对齐上游 <c>packages/subagent/tool-subagent/src/model-selection-settings.ts</c>、
/// <c>tests/model-selection-settings.spec.ts</c> 与 <c>tests/depth-context.spec.ts</c>）。
/// </summary>
public sealed class SubagentModelSelectionSettingsTests
{
    private const string PolicyEvent = "subagent/model-selection-policy";

    [Fact]
    public async Task T3199SettingsServiceReturnsDetachedValidatedSnapshot()
    {
        await using var fixture = await Fixture.CreateAsync();
        var source = new SubagentModelSelectionSettings(false, [new("p", "fast")]);
        var settings = new SubagentModelSelectionConfig(fixture.Context, () => source);

        var current = settings.Current();
        Assert.False(current.Enabled);
        Assert.Equal([new SubagentRouteDefaults("p", "fast")], current.AllowedModels);
        Assert.NotSame(source.AllowedModels, current.AllowedModels);
        source = SubagentModelSelectionSettings.Defaults;
        Assert.Equal(SubagentModelSelectionSettings.Defaults, settings.Current());
    }

    [Theory]
    [InlineData(true, "", "enabled subagent model selection requires at least one allowed model")]
    [InlineData(false, "p/a,p/a", "repeats route \"p/a\"")]
    [InlineData(false, "/a", "requires non-empty provider and model ids")]
    [InlineData(false, "p/", "requires non-empty provider and model ids")]
    public async Task T3200SettingsServiceRejectsInvalidSettings(bool enabled, string routes, string error)
    {
        await using var fixture = await Fixture.CreateAsync();
        var parsed = routes.Length == 0
            ? []
            : routes.Split(',', StringSplitOptions.None)
                .Select(item => item.Split('/'))
                .Select(parts => new SubagentRouteDefaults(parts[0], parts[1])).ToArray();
        var settings = new SubagentModelSelectionConfig(fixture.Context,
            new SubagentModelSelectionSettings(enabled, parsed));
        Assert.Contains(error, Assert.Throws<InvalidOperationException>(() => settings.Current()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T3201ModelSelectionSettingsRequiresHostService()
    {
        await using var fixture = await Fixture.CreateAsync();
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        Assert.Contains("@deepseek-ai/dsh-tool-subagent/model-selection-settings",
            Assert.Throws<InvalidOperationException>(() => fixture.Runtime.FollowSessionDelegationProvider(
                scope.Ctx, fixture.Provider.Name, modelSelectionSettings: true)).Message, StringComparison.Ordinal);
        Assert.Contains("@deepseek-ai/dsh-tool-subagent/model-selection-settings",
            Assert.Throws<InvalidOperationException>(() => fixture.Runtime.InstallSessionDelegationTool(
                scope.Ctx, fixture.Provider.Name, modelSelectionSettings: true)).Message, StringComparison.Ordinal);
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task T3202FreshRootSessionSamplesHostSettingsOnlyWhenEligible()
    {
        await using var fixture = await Fixture.CreateAsync();
        var source = new SubagentModelSelectionSettings(false, [new("p", "fast")]);
        _ = new SubagentModelSelectionConfig(fixture.Context, () => source);
        var fresh = Session.Create(new SessionId("fresh"));
        var (freshScope, freshAgent) = SubagentOf(fixture, fresh);
        var stop = fixture.Runtime.InstallSessionDelegationTool(
            freshScope.Ctx, fixture.Provider.Name, modelSelectionSettings: true);
        Assert.DoesNotContain(fresh.SnapshotEvents(), e => e.Type == PolicyEvent);
        Assert.False(Selectable(fixture, freshAgent));
        stop();
        await freshScope.DisposeAsync();

        source = new SubagentModelSelectionSettings(true, [new("p", "fast")]);
        var eligible = Session.Create(new SessionId("eligible"));
        var (scope, eligibleAgent) = SubagentOf(fixture, eligible);
        fixture.Runtime.InstallSessionDelegationTool(scope.Ctx, fixture.Provider.Name, modelSelectionSettings: true);
        var policy = Assert.IsType<UnknownSessionEvent>(Assert.Single(eligible.SnapshotEvents(), e => e.Type == PolicyEvent));
        Assert.Contains("\"fast\"", JsonNodes.To(policy.Data)?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
        Assert.True(Selectable(fixture, eligibleAgent));
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task T3203HostSettingsToggleAppliesPerNewSessionWithoutChangingExistingDefinitions()
    {
        await using var fixture = await Fixture.CreateAsync();
        var source = new SubagentModelSelectionSettings(true, [new("p", "fast")]);
        _ = new SubagentModelSelectionConfig(fixture.Context, () => source);
        var (enabledScope, enabledAgent) = SubagentOf(fixture, Session.Create(new SessionId("enabled")));
        fixture.Runtime.FollowSessionDelegationProvider(
            enabledScope.Ctx, fixture.Provider.Name, modelSelectionSettings: true);
        Assert.True(Selectable(fixture, enabledAgent));

        source = SubagentModelSelectionSettings.Defaults;
        var (disabledScope, disabledAgent) = SubagentOf(fixture, Session.Create(new SessionId("disabled")));
        fixture.Runtime.FollowSessionDelegationProvider(
            disabledScope.Ctx, fixture.Provider.Name, modelSelectionSettings: true);
        Assert.False(Selectable(fixture, disabledAgent));
        Assert.True(Selectable(fixture, enabledAgent));

        source = new SubagentModelSelectionSettings(true, [new("p", "fast")]);
        var resumed = Session.Create(new SessionId("resumed"),
            [new UnknownSessionEvent(AgentPresetProjectionUnit.EventType,
                new Dictionary<string, object?> { ["agentPreset"] = "coding" })]);
        var (resumedScope, resumedAgent) = SubagentOf(fixture, resumed);
        fixture.Runtime.FollowSessionDelegationProvider(
            resumedScope.Ctx, fixture.Provider.Name, modelSelectionSettings: true);
        Assert.False(Selectable(fixture, resumedAgent));
        await enabledScope.DisposeAsync();
        await disabledScope.DisposeAsync();
        await resumedScope.DisposeAsync();
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 1, 1)]
    [InlineData(1, 1, 0)]
    [InlineData(1, 2, 1)]
    [InlineData(2, 1, 0)]
    public async Task T3204DepthContextReportsExactTextAcrossDepthCaps(int depth, int maxDepth, int remaining)
    {
        await using var fixture = await Fixture.CreateAsync(maxDepth: maxDepth);
        var agent = fixture.AgentWithDepth("depth-child", depth);
        var scope = Scope.Scope.Mint(fixture.Context, agent);
        fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name,
            resolveMaxDepth: () => fixture.MaxDepth);
        var assembly = fixture.Prompts.Assemble(AssembleContextOf(agent));
        fixture.MaxDepth = maxDepth + 1;
        var unconstrained = fixture.Prompts.Assemble(AssembleContextOf(agent));
        Assert.Equal(unconstrained.Sections.Select(s => s.Name), assembly.Sections.Select(s => s.Name));
        Assert.Equal(unconstrained.Sections.Select(s => s.Text), assembly.Sections.Select(s => s.Text));
        Assert.Equal(
            unconstrained.Tools.Select(t => (t.Name, t.Description)),
            assembly.Tools.Select(t => (t.Name, t.Description)));
        var expected = remaining == 0
            ? $"Delegation depth for `subagent`: current {depth}, maximum {maxDepth}, remaining levels 0."
                + " Do not call `subagent` at this depth; carry out the work directly."
            : string.Empty;
        Assert.Equal(expected, DepthText(assembly));
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task T3205DepthContextUsesRuntimeDepthDeeperThanHeader()
    {
        await using var fixture = await Fixture.CreateAsync(maxDepth: 2);
        var agent = fixture.AgentWithDepth("deeper-runtime", 0, runtimeDepth: 2);
        var scope = Scope.Scope.Mint(fixture.Context, agent);
        fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name,
            resolveMaxDepth: () => fixture.MaxDepth);
        Assert.Equal(
            "Delegation depth for `subagent`: current 2, maximum 2, remaining levels 0."
            + " Do not call `subagent` at this depth; carry out the work directly.",
            DepthText(fixture.Prompts.Assemble(AssembleContextOf(agent))));
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task T3206DepthContextSuppressesAndRestoresWithRuntimeContext()
    {
        await using var fixture = await Fixture.CreateAsync(maxDepth: 0);
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name,
            resolveMaxDepth: () => fixture.MaxDepth);
        var assembly = fixture.Prompts.Assemble(AssembleContextOf(fixture.Parent.Agent));
        Assert.Equal(
            "Delegation depth for `subagent`: current 0, maximum 0, remaining levels 0."
            + " Do not call `subagent` at this depth; carry out the work directly.",
            DepthText(assembly));
        var suppress = fixture.Prompts.SuppressRuntimeContext(scope.Ctx);
        try
        {
            Assert.Equal(string.Empty, DepthText(fixture.Prompts.Assemble(AssembleContextOf(fixture.Parent.Agent))));
            Assert.DoesNotContain(fixture.Prompts.RefreshContext(assembly, AssembleContextOf(fixture.Parent.Agent)).Contexts,
                c => c.Name == "tool:subagent:depth");
        }
        finally { suppress.Dispose(); }
        Assert.Equal(
            "Delegation depth for `subagent`: current 0, maximum 0, remaining levels 0."
            + " Do not call `subagent` at this depth; carry out the work directly.",
            DepthText(fixture.Prompts.Assemble(AssembleContextOf(fixture.Parent.Agent))));
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task T3207DepthContextFollowsProviderAvailability()
    {
        await using var fixture = await Fixture.CreateAsync(maxDepth: 0);
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        var stop = fixture.Runtime.FollowSessionDelegationProvider(scope.Ctx, fixture.Provider.Name,
            resolveMaxDepth: () => fixture.MaxDepth);
        Assert.Equal(
            "Delegation depth for `subagent`: current 0, maximum 0, remaining levels 0."
            + " Do not call `subagent` at this depth; carry out the work directly.",
            DepthText(fixture.Prompts.Assemble(AssembleContextOf(fixture.Parent.Agent))));

        await fixture.ProviderRegistration.DisposeAsync();
        Assert.Equal(string.Empty, DepthText(fixture.Prompts.Assemble(AssembleContextOf(fixture.Parent.Agent))));
        fixture.ProviderRegistration = fixture.Runtime.RegisterProvider(fixture.Provider);
        Assert.Equal(
            "Delegation depth for `subagent`: current 0, maximum 0, remaining levels 0."
            + " Do not call `subagent` at this depth; carry out the work directly.",
            DepthText(fixture.Prompts.Assemble(AssembleContextOf(fixture.Parent.Agent))));
        stop();
        Assert.Equal(string.Empty, DepthText(fixture.Prompts.Assemble(AssembleContextOf(fixture.Parent.Agent))));
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task T3208DepthContextDisposesWithDelegationTool()
    {
        await using var fixture = await Fixture.CreateAsync(maxDepth: 0);
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        var stop = fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name,
            resolveMaxDepth: () => fixture.MaxDepth);
        Assert.Equal(1, fixture.Prompts.Assemble(AssembleContextOf(fixture.Parent.Agent))
            .Contexts.Count(c => c.Name == "tool:subagent:depth" && c.Text.Length > 0));
        stop();
        Assert.Equal(string.Empty, DepthText(fixture.Prompts.Assemble(AssembleContextOf(fixture.Parent.Agent))));
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task T3209DepthContextReadsLiveMaxDepthAndForwardsRequestMaxDepth()
    {
        await using var fixture = await Fixture.CreateAsync(maxDepth: 2);
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name,
            resolveMaxDepth: () => fixture.MaxDepth);
        Assert.Equal(string.Empty, DepthText(fixture.Prompts.Assemble(AssembleContextOf(fixture.Parent.Agent))));
        fixture.MaxDepth = 0;
        Assert.Equal(
            "Delegation depth for `subagent`: current 0, maximum 0, remaining levels 0."
            + " Do not call `subagent` at this depth; carry out the work directly.",
            DepthText(fixture.Prompts.Assemble(AssembleContextOf(fixture.Parent.Agent))));
        fixture.MaxDepth = 5;
        Assert.Equal(string.Empty, DepthText(fixture.Prompts.Assemble(AssembleContextOf(fixture.Parent.Agent))));

        var result = await fixture.CallAsync("""{"description":"work","prompt":"do it"}""");
        Assert.IsType<ToolExecutionResult.Success>(result.Value);
        Assert.Equal(5, fixture.Provider.Request?.MaxDepth);
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task T3210DepthContextOmitsUnsupportedOrUnresolvedDepthLimit()
    {
        await using var fixture = await Fixture.CreateAsync(maxDepth: 0, supportsDepthLimit: false);
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name,
            resolveMaxDepth: () => fixture.MaxDepth);
        Assert.Equal(string.Empty, DepthText(fixture.Prompts.Assemble(AssembleContextOf(fixture.Parent.Agent))));
        var result = await fixture.CallAsync("""{"description":"work","prompt":"do it"}""");
        Assert.IsType<ToolExecutionResult.Success>(result.Value);
        Assert.Null(fixture.Provider.Request?.MaxDepth);
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task T3211IndependentToolNameHasItsOwnDepthContext()
    {
        await using var fixture = await Fixture.CreateAsync(maxDepth: 0);
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name,
            resolveMaxDepth: () => fixture.MaxDepth);
        Assert.Equal(
            "Delegation depth for `subagent`: current 0, maximum 0, remaining levels 0."
            + " Do not call `subagent` at this depth; carry out the work directly.",
            DepthText(fixture.Prompts.Assemble(AssembleContextOf(fixture.Parent.Agent))));
        Assert.Equal(string.Empty, DepthText(fixture.Prompts.Assemble(AssembleContextOf(fixture.Parent.Agent)), "tool:bounded:depth"));
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task T3214DepthContextFollowsVisibleToolDefinition()
    {
        await using var fixture = await Fixture.CreateAsync(maxDepth: 0);
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name,
            resolveMaxDepth: () => fixture.MaxDepth);
        var shadowKey = new object();
        var shadowScope = Scope.Scope.Mint(fixture.Context, shadowKey, parent: fixture.Parent.Agent);
        var shadowAssemble = new AssembleContext { Scope = shadowKey, Agent = fixture.Parent.Agent };
        var expected =
            "Delegation depth for `subagent`: current 0, maximum 0, remaining levels 0."
            + " Do not call `subagent` at this depth; carry out the work directly.";
        Assert.Equal(expected, DepthText(fixture.Prompts.Assemble(shadowAssemble)));
        var removeOverride = fixture.Tools.At(shadowScope.Ctx).Register(DefineTool.Create(new()
        {
            Name = "subagent",
            Description = "Scoped replacement",
            Parameters = new Dictionary<string, object?>(),
            Output = new(new Dictionary<string, object?> { ["type"] = "string" },
                (_, result) => [new TextBlock((string)result!)]),
            Execute = (_, _) => Task.FromResult<object?>("ok"),
        }));
        Assert.Equal(string.Empty, DepthText(fixture.Prompts.Assemble(shadowAssemble)));
        removeOverride();
        Assert.Equal(expected, DepthText(fixture.Prompts.Assemble(shadowAssemble)));
        await shadowScope.DisposeAsync();
        await scope.DisposeAsync();
    }

    private static AssembleContext AssembleContextOf(IAgent agent) => new()
    {
        Scope = agent,
        Agent = agent,
    };

    private static bool Selectable(Fixture fixture, IAgent agent) =>
        fixture.Tools.Schemas(agent).Any(s => s.Name == "list_subagent_models");

    private static string DepthText(PromptAssembly assembly, string name = "tool:subagent:depth") =>
        assembly.Contexts.FirstOrDefault(c => c.Name == name)?.Text ?? string.Empty;

    private static (Scope.Scope Scope, SubagentWaiterTests.FakeAgent Agent) SubagentOf(Fixture fixture, Session session)
    {
        var agent = new SubagentWaiterTests.FakeAgent(session.Id.Value, fixture.Context, session);
        return (Scope.Scope.Mint(fixture.Context, agent), agent);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture(Context context, AgentHandle parent, SubagentRuntime runtime, ProviderStub provider,
            Dsh.SystemPrompt.SystemPrompt prompts, ToolRuntime tools, IEffectHandle providerRegistration)
        {
            Context = context;
            Parent = parent;
            Runtime = runtime;
            Provider = provider;
            Prompts = prompts;
            Tools = tools;
            ProviderRegistration = providerRegistration;
        }

        internal Context Context { get; }
        internal AgentHandle Parent { get; }
        internal SubagentRuntime Runtime { get; }
        internal ProviderStub Provider { get; }
        internal Dsh.SystemPrompt.SystemPrompt Prompts { get; }
        internal ToolRuntime Tools { get; }
        internal IEffectHandle ProviderRegistration { get; set; }
        internal int? MaxDepth { get; set; }

        internal static async Task<Fixture> CreateAsync(int? maxDepth = null, bool supportsDepthLimit = true)
        {
            var (ctx, registry, _) = SubagentWaiterTests.CreateRegistry();
            _ = new SessionStore(ctx);
            _ = new SessionProjectionRegistry(ctx);
            var prompts = new Dsh.SystemPrompt.SystemPrompt(ctx, new());
            var tools = new ToolRuntime(ctx, new(Mode: ToolPresentationMode.Native));
            _ = new LlmRuntime(ctx).RegisterAdapter(["p"], new RouteAdapter());
            var runtime = new SubagentRuntime(ctx);
            var provider = new ProviderStub("spawn", supportsDepthLimit);
            var registration = runtime.RegisterProvider(provider);
            var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
            return new Fixture(ctx, parent, runtime, provider, prompts, tools, registration) { MaxDepth = maxDepth };
        }

        internal SubagentWaiterTests.FakeAgent AgentWithDepth(string id, int depth, int? runtimeDepth = null)
        {
            var sessionId = new SessionId(id);
            var session = Session.Create(sessionId, header: new SessionHeader
            {
                Id = sessionId,
                CreatedAt = 1,
                IsSeeded = false,
                DelegationDepth = depth,
            });
            return new SubagentWaiterTests.FakeAgent(id, Context, session)
            {
                Options = new AgentOptions { SubagentDepth = runtimeDepth },
            };
        }

        internal Task<ToolExecutionResult> CallAsync(string json)
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            var args = document.RootElement.EnumerateObject().ToDictionary(
                property => property.Name,
                property => property.Value.ValueKind switch
                {
                    System.Text.Json.JsonValueKind.String => (object?)property.Value.GetString(),
                    System.Text.Json.JsonValueKind.Number => property.Value.GetInt64(),
                    _ => null,
                },
                StringComparer.Ordinal);
            return Tools.ExecuteAsync(new(new ToolCallId("call-" + Guid.NewGuid().ToString("N")),
                "subagent", args, new AbortController().Signal, Agent: Parent.Agent));
        }

        public async ValueTask DisposeAsync()
        {
            await ProviderRegistration.DisposeAsync();
            await Parent.Dispose();
            await Context.Fiber.DisposeAsync();
        }
    }

    private sealed class ProviderStub(string name, bool supportsDepthLimit) : ISubagentProvider
    {
        private readonly TaskCompletionSource<SubagentResult> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Name { get; } = name;
        public bool InheritsParentContext => false;
        public SubagentCapabilities Capabilities { get; } = new(SupportsAgentOptions: true, SupportsDepthLimit: supportsDepthLimit);
        public ResolvedSubagentStartRequest? Request { get; private set; }

        public Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request)
        {
            Request = request;
            return Task.FromResult(new SubagentRun(new SessionId("remote-child"),
                _result.Task, () => { _result.TrySetResult(new([], SubagentStopReason.Aborted)); return ValueTask.CompletedTask; }));
        }
    }

    private sealed class RouteAdapter : LlmAdapter
    {
        public override IAsyncEnumerable<StreamChunk> StreamAsync(GenerateOptions options) => throw new NotSupportedException();
    }
}
