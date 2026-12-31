namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

/// <summary>
/// N037 tool-subagent 模型侧措辞与委派引导分区判据
/// （对齐上游 `packages/subagent/tool-subagent/src/index.ts` 的 `providerWording`、
/// `selectionDescription`、`tool:&lt;toolName&gt;` 与 `tests/tool-subagent.spec.ts`）。
/// </summary>
public sealed class SubagentProviderWordingTests
{
    [Fact]
    public async Task T3215ProviderWordingMatchesUpstreamForkAndSpawnTextVerbatim()
    {
        var fork = SubagentProviderWording.For(true);
        Assert.Equal(
            "Delegate a task to a subagent that inherits this conversation: a child agent seeded with all "
            + "completed turns so far (it does not see the current in-flight turn). Use this when the subtask "
            + "builds on this conversation's context — a follow-up analysis, "
            + "a review, a continuation — without consuming this conversation's context for the work itself. "
            + "You receive its result, not its intermediate steps.",
            fork.Description);
        Assert.Equal(
            "The task for the subagent. It already sees this conversation's completed turns, so build on them "
            + "freely and state only what is new.",
            fork.PromptDescription);

        var spawn = SubagentProviderWording.For(false);
        Assert.Equal(
            "Delegate a self-contained task to a subagent (a separate agent that works in its own context) "
            + "to offload focused, independent work — research, a scoped "
            + "implementation, an analysis — so it does not consume this conversation's context. The subagent "
            + "returns its result, not its intermediate steps.",
            spawn.Description);
        Assert.Equal(
            "The complete, self-contained task for the subagent. It does not share this "
            + "conversation's context, so include everything it needs.",
            spawn.PromptDescription);
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData(false, false, "inherit compatible missing values from the parent Agent")]
    [InlineData(false, true, "this provider's route defaults")]
    [InlineData(true, false, "inherit compatible missing values from the parent Agent")]
    [InlineData(true, true, "this provider's route defaults")]
    public async Task T3216SelectionDescriptionCoversRouteDefaultsAndPrefixReuse(bool inherits, bool hasDefaults, string fragment)
    {
        var text = SubagentProviderWording.SelectionDescription(hasDefaults, inherits);
        Assert.Contains(fragment, text, StringComparison.Ordinal);
        Assert.Contains("list_subagent_models", text, StringComparison.Ordinal);
        Assert.Equal(inherits, text.Contains("can prevent provider-side reuse of the inherited conversation prefix", StringComparison.Ordinal));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task T3217GuidanceSortsAndQuotesVisibleToolNames()
    {
        Assert.Equal(string.Empty, SubagentProviderWording.Guidance([]));
        Assert.Equal(
            "Start independent delegations with `subagent` or `subagent_fork` together in one assistant message and continue useful work while they run.",
            SubagentProviderWording.Guidance(["subagent_fork", "subagent"]));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task T3218SpawnProviderDerivesSelfContainedWording()
    {
        await using var fixture = await Fixture.CreateAsync(inherits: false);
        var (scope, agent) = fixture.Mount();
        var schema = Assert.Single(fixture.Tools.Schemas(agent), s => s.Name == "subagent");
        Assert.Contains("works in its own context", schema.Description, StringComparison.Ordinal);
        Assert.Contains(SubagentProviderWording.ContinuableSentence, schema.Description, StringComparison.Ordinal);
        Assert.Equal(SubagentProviderWording.For(false).PromptDescription,
            Parameters(schema)["prompt"]!["description"]);
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task T3219ForkProviderDerivesInheritedConversationWording()
    {
        await using var fixture = await Fixture.CreateAsync(inherits: true);
        var (scope, agent) = fixture.Mount();
        var schema = Assert.Single(fixture.Tools.Schemas(agent), s => s.Name == "subagent");
        Assert.Contains("inherits this conversation", schema.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("does not see this conversation", schema.Description, StringComparison.Ordinal);
        Assert.Equal(SubagentProviderWording.For(true).PromptDescription,
            Parameters(schema)["prompt"]!["description"]);
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task T3220ModelSelectionDescriptionWarnsForkPrefixReuseOnlyForInheritedProviders()
    {
        await using var fork = await Fixture.CreateAsync(inherits: true);
        var (forkScope, forkAgent) = fork.Mount([new("p", "fast")]);
        var forkSchema = Assert.Single(fork.Tools.Schemas(forkAgent), s => s.Name == "subagent");
        Assert.Contains("inherits this conversation", forkSchema.Description, StringComparison.Ordinal);
        Assert.Contains("can prevent provider-side reuse of the inherited conversation prefix",
            forkSchema.Description, StringComparison.Ordinal);
        Assert.Contains("Changing the effective route without naming an effort",
            forkSchema.Description, StringComparison.Ordinal);
        await forkScope.DisposeAsync();

        await using var spawn = await Fixture.CreateAsync(inherits: false);
        var (spawnScope, spawnAgent) = spawn.Mount([new("p", "fast")]);
        var spawnSchema = Assert.Single(spawn.Tools.Schemas(spawnAgent), s => s.Name == "subagent");
        Assert.Contains("inherit compatible missing values from the parent Agent",
            spawnSchema.Description, StringComparison.Ordinal);
        Assert.DoesNotContain("inherited conversation prefix", spawnSchema.Description, StringComparison.Ordinal);
        await spawnScope.DisposeAsync();
    }

    [Fact]
    public async Task T3221GuidanceSectionFollowsVisibleToolDefinition()
    {
        await using var fixture = await Fixture.CreateAsync(inherits: false);
        var (scope, agent) = fixture.Mount();
        var expected = "Start independent delegations with `subagent` together in one assistant message and continue useful work while they run.";
        Assert.Equal(expected, GuidanceOf(fixture, agent));
        var shadowKey = new object();
        var shadowScope = Scope.Scope.Mint(fixture.Context, shadowKey, parent: agent);
        var shadow = new AssembleContext { Scope = shadowKey, Agent = agent };
        Assert.Equal(expected, GuidanceOf(fixture, shadow));
        var removeOverride = fixture.Tools.At(shadowScope.Ctx).Register(DefineTool.Create(new()
        {
            Name = "subagent",
            Description = "Scoped replacement",
            Parameters = new Dictionary<string, object?>(),
            Output = new(new Dictionary<string, object?> { ["type"] = "string" },
                (_, result) => [new TextBlock((string)result!)]),
            Execute = (_, _) => Task.FromResult<object?>("ok"),
        }));
        Assert.Equal(string.Empty, GuidanceOf(fixture, shadow));
        removeOverride();
        Assert.Equal(expected, GuidanceOf(fixture, shadow));
        await shadowScope.DisposeAsync();
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task T3222GuidanceListsAllVisibleDelegationToolsInSortedOrder()
    {
        await using var fixture = await Fixture.CreateAsync(inherits: false);
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        var stopFork = fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name,
            toolName: "subagent_fork");
        var stopSpawn = fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name,
            toolName: "subagent");
        Assert.Equal(
            "Start independent delegations with `subagent` or `subagent_fork` together in one assistant message and continue useful work while they run.",
            GuidanceOf(fixture, fixture.Parent.Agent, "tool:subagent"));
        Assert.Equal(string.Empty, GuidanceOf(fixture, fixture.Parent.Agent, "tool:subagent_fork"));
        stopSpawn();
        Assert.Equal(
            "Start independent delegations with `subagent_fork` together in one assistant message and continue useful work while they run.",
            GuidanceOf(fixture, fixture.Parent.Agent, "tool:subagent_fork"));
        stopFork();
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task T3223GuidanceDisposesWithToolAndProvider()
    {
        await using var fixture = await Fixture.CreateAsync(inherits: false);
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        var stop = fixture.Runtime.FollowSessionDelegationProvider(scope.Ctx, fixture.Provider.Name);
        Assert.Contains("`subagent`", GuidanceOf(fixture, fixture.Parent.Agent), StringComparison.Ordinal);
        await fixture.ProviderRegistration.DisposeAsync();
        Assert.Equal(string.Empty, GuidanceOf(fixture, fixture.Parent.Agent));
        fixture.ProviderRegistration = fixture.Runtime.RegisterProvider(fixture.Provider);
        Assert.Contains("`subagent`", GuidanceOf(fixture, fixture.Parent.Agent), StringComparison.Ordinal);
        stop();
        Assert.Equal(string.Empty, GuidanceOf(fixture, fixture.Parent.Agent));
        await scope.DisposeAsync();
    }

    [Fact]
    public async Task T3224ProviderReRegistrationReDerivesWordingInsteadOfReusingStaleDescription()
    {
        await using var fixture = await Fixture.CreateAsync(inherits: false);
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        var stop = fixture.Runtime.FollowSessionDelegationProvider(scope.Ctx, fixture.Provider.Name);
        Assert.Contains("works in its own context",
            Assert.Single(fixture.Tools.Schemas(fixture.Parent.Agent), s => s.Name == "subagent").Description,
            StringComparison.Ordinal);
        await fixture.ProviderRegistration.DisposeAsync();
        fixture.ProviderRegistration = fixture.Runtime.RegisterProvider(new ProviderStub(fixture.Provider.Name, InheritsParentContext: true));
        Assert.Contains("inherits this conversation",
            Assert.Single(fixture.Tools.Schemas(fixture.Parent.Agent), s => s.Name == "subagent").Description,
            StringComparison.Ordinal);
        stop();
        await scope.DisposeAsync();
    }

    private static Dictionary<string, IReadOnlyDictionary<string, object?>> Parameters(ToolSchema schema) =>
        Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(schema.Parameters["properties"])
            .ToDictionary(pair => pair.Key,
                pair => Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(pair.Value),
                StringComparer.Ordinal);

    private static string GuidanceOf(Fixture fixture, IAgent agent, string name = "tool:subagent") =>
        GuidanceOf(fixture, new AssembleContext { Scope = agent, Agent = agent }, name);

    private static string GuidanceOf(Fixture fixture, AssembleContext assemble, string name = "tool:subagent") =>
        fixture.Prompts.Assemble(assemble).Sections.FirstOrDefault(s => s.Name == name)?.Text ?? string.Empty;

    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture(Context context, AgentHandle parent, SubagentRuntime runtime, ProviderStub provider,
            Dsh.SystemPrompt.SystemPrompt prompts, ToolRuntime tools, IEffectHandle registration)
        {
            Context = context;
            Parent = parent;
            Runtime = runtime;
            Provider = provider;
            Prompts = prompts;
            Tools = tools;
            ProviderRegistration = registration;
        }

        internal Context Context { get; }
        internal AgentHandle Parent { get; }
        internal SubagentRuntime Runtime { get; }
        internal ProviderStub Provider { get; }
        internal Dsh.SystemPrompt.SystemPrompt Prompts { get; }
        internal ToolRuntime Tools { get; }
        internal IEffectHandle ProviderRegistration { get; set; }

        internal static async Task<Fixture> CreateAsync(bool inherits)
        {
            var (ctx, registry, _) = SubagentWaiterTests.CreateRegistry();
            _ = new SessionStore(ctx);
            _ = new SessionProjectionRegistry(ctx);
            var prompts = new Dsh.SystemPrompt.SystemPrompt(ctx, new());
            var tools = new ToolRuntime(ctx, new(Mode: ToolPresentationMode.Native));
            var runtime = new SubagentRuntime(ctx);
            var provider = new ProviderStub("wording", inherits);
            var registration = runtime.RegisterProvider(provider);
            var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
            return new Fixture(ctx, parent, runtime, provider, prompts, tools, registration);
        }

        internal (Scope.Scope Scope, IAgent Agent) Mount(
            IReadOnlyList<SubagentRouteDefaults>? routes = null)
        {
            var scope = Scope.Scope.Mint(Context, Parent.Agent);
            Runtime.InstallDelegationTool(scope.Ctx, Provider.Name, allowedRoutes: routes);
            return (scope, Parent.Agent);
        }

        public async ValueTask DisposeAsync()
        {
            await ProviderRegistration.DisposeAsync();
            await Parent.Dispose();
            await Context.Fiber.DisposeAsync();
        }
    }

    private sealed class ProviderStub(string name, bool InheritsParentContext = false,
        SubagentRouteDefaults? AgentRouteDefaults = null) : ISubagentProvider
    {
        private readonly TaskCompletionSource<SubagentResult> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Name { get; } = name;
        public bool InheritsParentContext { get; } = InheritsParentContext;
        public SubagentRouteDefaults? AgentRouteDefaults { get; } = AgentRouteDefaults;
        public SubagentCapabilities Capabilities { get; } = new(SupportsAgentOptions: true);

        public Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request) =>
            Task.FromResult(new SubagentRun(new SessionId("remote-child"), _result.Task,
                () => { _result.TrySetResult(new([], SubagentStopReason.Aborted)); return ValueTask.CompletedTask; }));
    }
}
