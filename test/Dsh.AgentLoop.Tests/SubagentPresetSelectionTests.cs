namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Session;
using Dsh.Tools;

/// <summary>
/// N037 tool-subagent 独立 preset 选择面判据
/// （对齐上游 `packages/subagent/tool-subagent/tests/preset-selection.spec.ts`）。
/// </summary>
public sealed class SubagentPresetSelectionTests
{
    [Theory]
    [InlineData(null, "", "non-empty list")]
    [InlineData(null, "writer,writer", "duplicate preset ids")]
    [InlineData("writer", "reviewer", "must be included in allowedAgentPresets")]
    [InlineData("absent", null, "Unknown agent preset")]
    [InlineData("", null, "agentPreset must be non-empty")]
    [InlineData(null, "writer,", "non-empty list")]
    public async Task T3188RejectsInvalidDeploymentConfiguration(string? fallback, string? allowed, string error)
    {
        await using var fixture = await Fixture.CreateAsync();
        var config = new SubagentPresetSelectionConfig(
            fallback,
            allowed?.Split(',', StringSplitOptions.None));
        var exception = Assert.Throws<InvalidOperationException>(() =>
        {
            var selection = new SubagentPresetSelection(config);
            selection.Validate(fixture.Presets);
            var _ = selection.Description;
        });
        // Empty/duplicate/default-not-in-allowlist are rejected at construction;
        // unknown ids are rejected when reading the declared document.
        Assert.Contains(
            error == "Unknown agent preset" ? error :
            error == "agentPreset must be non-empty" ? error :
            error == "non-empty list" ? "allowedAgentPresets" : error,
            exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T3189DescriptionIncludesFallbackAndDeclaredPresetDescriptions()
    {
        await using var fixture = await Fixture.CreateAsync();
        var inherited = new SubagentPresetSelection(new(null, ["writer", "reviewer"]));
        inherited.Validate(fixture.Presets);
        Assert.Contains("Omit to inherit the parent agent's current preset.", inherited.Description, StringComparison.Ordinal);
        Assert.Contains("Available presets: writer: writer persona; reviewer: reviewer persona", inherited.Description, StringComparison.Ordinal);

        var defaulted = new SubagentPresetSelection(new("reviewer", ["writer", "reviewer"]));
        defaulted.Validate(fixture.Presets);
        Assert.Contains("Omit to use reviewer.", defaulted.Description, StringComparison.Ordinal);

        var noDescription = new SubagentPresetSelection(new(null, ["plain"]));
        noDescription.Validate(fixture.Presets);
        Assert.DoesNotContain("Available presets:", noDescription.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T3190ValidateRequiresPresetServiceAndRejectsUnknownPreset()
    {
        await using var fixture = await Fixture.CreateAsync();
        var selection = new SubagentPresetSelection(new("writer"));
        Assert.Throws<InvalidOperationException>(() => selection.Validate(null));

        var unknown = new SubagentPresetSelection(new(null, ["absent"]));
        var failure = Assert.Throws<InvalidOperationException>(() => unknown.Validate(fixture.Presets));
        Assert.Contains("Unknown agent preset: absent", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T3191AssertProviderRejectsInheritingOrNonPresetProviders()
    {
        await using var fixture = await Fixture.CreateAsync();
        var selection = new SubagentPresetSelection(new("writer"));
        selection.Validate(fixture.Presets);

        selection.AssertProvider(fixture.Provider);
        var inheriting = new ProviderStub("fork", (new() { SupportsAgentPreset = true }), InheritsParentContext: true);
        var unsupported = new ProviderStub("minimal", (new() { SupportsAgentPreset = false }));
        Assert.Contains("does not support independent agent preset selection",
            Assert.Throws<InvalidOperationException>(() => selection.AssertProvider(inheriting)).Message, StringComparison.Ordinal);
        Assert.Contains("does not support independent agent preset selection",
            Assert.Throws<InvalidOperationException>(() => selection.AssertProvider(unsupported)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{}", "reviewer", "reviewer")]
    [InlineData("""{"agent_preset":"writer"}""", "reviewer", "writer")]
    [InlineData("""{"agent_preset":"absent"}""", "reviewer", "must be one of")]
    [InlineData("""{"agent_preset":1}""", "reviewer", "must be one of")]
    [InlineData("""{"agent_preset":"writer"}""", null, "selection is disabled")]
    public async Task T3192ResolveAppliesDefaultAndValidatesModelInput(string json, string? fallback, string? expected)
    {
        var selection = new SubagentPresetSelection(new(fallback, fallback is null ? null : ["writer", "reviewer"]));
        var args = JsonMap(json);
        if (expected is "must be one of" or "selection is disabled")
        {
            Assert.Contains(expected,
                Assert.Throws<InvalidOperationException>(() => selection.Resolve(args)).Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(expected, selection.Resolve(args));
        }
        await Task.CompletedTask;
    }

    [Fact]
    public async Task T3193DelegationToolAdvertisesAllowlistAndForwardsModelSelection()
    {
        await using var fixture = await Fixture.CreateAsync();
        var selection = new SubagentPresetSelection(new(null, ["writer", "reviewer"]));
        selection.Validate(fixture.Presets);
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        Action? uninstall = null;
        try
        {
            uninstall = fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name,
                presets: selection);
            var schema = fixture.Tools.Schemas(fixture.Parent.Agent)
                .Single(item => item.Name == "subagent");
            var preset = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
                Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(schema.Parameters["properties"])["agent_preset"]);
            Assert.Equal(new object?[] { "writer", "reviewer" },
                Assert.IsAssignableFrom<IEnumerable<object?>>(preset["enum"]).ToArray());
            Assert.Contains("reviewer: reviewer persona", Assert.IsAssignableFrom<string>(preset["description"]), StringComparison.Ordinal);

            var result = await fixture.CallAsync("""{"description":"review","prompt":"check","agent_preset":"reviewer"}""");
            AssertSuccess(result);
            Assert.Equal("reviewer", fixture.Provider.Request?.AgentPreset);
        }
        finally { uninstall?.Invoke(); await scope.DisposeAsync(); }
    }

    [Fact]
    public async Task T3194DelegationToolAppliesDefaultWithoutSelectorAndRejectsForcedSelection()
    {
        await using var fixture = await Fixture.CreateAsync();
        var selection = new SubagentPresetSelection(new("reviewer"));
        selection.Validate(fixture.Presets);
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        Action? uninstall = null;
        try
        {
            uninstall = fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name,
                presets: selection);
            var schema = fixture.Tools.Schemas(fixture.Parent.Agent)
                .Single(item => item.Name == "subagent");
            Assert.DoesNotContain("agent_preset",
                Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(schema.Parameters["properties"]).Keys);

            var ok = await fixture.CallAsync("""{"description":"review","prompt":"check"}""");
            AssertSuccess(ok);
            Assert.Equal("reviewer", fixture.Provider.Request?.AgentPreset);

            var forced = await fixture.CallAsync("""{"description":"review","prompt":"check","agent_preset":"writer"}""");
            Assert.Contains("selection is disabled", ErrorOf(forced), StringComparison.Ordinal);
            Assert.Equal(1, fixture.Provider.StartCount);
        }
        finally { uninstall?.Invoke(); await scope.DisposeAsync(); }
    }

    [Fact]
    public async Task T3195DelegationToolPreservesInheritanceWhenNoDefaultOrArgumentIsSupplied()
    {
        await using var fixture = await Fixture.CreateAsync();
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        Action? uninstall = null;
        try
        {
            uninstall = fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name);
            var result = await fixture.CallAsync("""{"description":"work","prompt":"do"}""");
            AssertSuccess(result);
            Assert.Null(fixture.Provider.Request?.AgentPreset);
        }
        finally { uninstall?.Invoke(); await scope.DisposeAsync(); }
    }

    [Fact]
    public async Task T3196DelegationToolRejectsUnlistedPresetWithoutStartingActivation()
    {
        await using var fixture = await Fixture.CreateAsync();
        var selection = new SubagentPresetSelection(new("reviewer", ["writer", "reviewer"]));
        selection.Validate(fixture.Presets);
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        Action? uninstall = null;
        try
        {
            uninstall = fixture.Runtime.InstallDelegationTool(scope.Ctx, fixture.Provider.Name,
                presets: selection);
            var result = await fixture.CallAsync("""{"description":"work","prompt":"do","agent_preset":"absent"}""");
            Assert.Contains("must be one of", ErrorOf(result), StringComparison.Ordinal);
            Assert.Equal(0, fixture.Provider.StartCount);
        }
        finally { uninstall?.Invoke(); await scope.DisposeAsync(); }
    }

    [Fact]
    public async Task T3197DelegationToolRejectsProviderWithoutIndependentPresetSupport()
    {
        await using var fixture = await Fixture.CreateAsync();
        var selection = new SubagentPresetSelection(new("writer"));
        selection.Validate(fixture.Presets);
        var incapable = new ProviderStub("no-preset", new() { SupportsAgentPreset = false });
        await using var registration = fixture.Runtime.RegisterProvider(incapable);
        var scope = Scope.Scope.Mint(fixture.Context, fixture.Parent.Agent);
        try
        {
            Assert.Contains("does not support independent agent preset selection",
                Assert.Throws<InvalidOperationException>(() =>
                    fixture.Runtime.InstallDelegationTool(scope.Ctx, incapable.Name, presets: selection)).Message,
                StringComparison.Ordinal);
            Assert.DoesNotContain(fixture.Tools.Schemas(fixture.Parent.Agent), schema => schema.Name == "subagent");
        }
        finally { await scope.DisposeAsync(); }
    }

    [Fact]
    public async Task T3198PresetCompositionReadsDeclaredDocumentsAndUnregistersCleanly()
    {
        await using var fixture = await Fixture.CreateAsync();
        Assert.Equal("writer persona", fixture.Presets.ReadDocument("writer").Description);
        Assert.True(fixture.Presets.TryReadDocument("reviewer", out var doc));
        Assert.Equal("reviewer persona", doc!.Description);
        Assert.False(fixture.Presets.TryReadDocument("missing", out var missing));
        Assert.Null(missing);
        Assert.Contains("Unknown agent preset: missing",
            Assert.Throws<InvalidOperationException>(() => fixture.Presets.ReadDocument("missing")).Message,
            StringComparison.Ordinal);

        fixture.UnregisterWriter();
        Assert.False(fixture.Presets.TryReadDocument("writer", out _));
    }

    private static IReadOnlyDictionary<string, object?> JsonMap(string json)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return document.RootElement.EnumerateObject().ToDictionary(
            property => property.Name,
            property => property.Value.ValueKind switch
            {
                System.Text.Json.JsonValueKind.String => property.Value.GetString(),
                System.Text.Json.JsonValueKind.Number => (object)property.Value.GetInt64(),
                _ => null,
            },
            StringComparer.Ordinal);
    }

    private static ToolExecutionResult.Success AssertSuccess(ToolExecutionResult result) =>
        result.Value is ToolExecutionResult.Success success
            ? success
            : throw new Xunit.Sdk.XunitException(ErrorOf(result));

    private static string ErrorOf(ToolExecutionResult result) =>
        Assert.IsType<ToolExecutionResult.Failure>(result.Value).Error.Message;

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly IEffectHandle _registration;

        private Fixture(Context context, AgentHandle parent, SubagentRuntime runtime,
            ProviderStub provider, AgentPresetComposition presets, IEffectHandle registration,
            Action unregisterWriter)
        {
            Context = context;
            Parent = parent;
            Runtime = runtime;
            Provider = provider;
            Presets = presets;
            _registration = registration;
            UnregisterWriter = unregisterWriter;
        }

        internal Context Context { get; }
        internal AgentHandle Parent { get; }
        internal SubagentRuntime Runtime { get; }
        internal ProviderStub Provider { get; }
        internal AgentPresetComposition Presets { get; }
        internal ToolRuntime Tools => Context.Get<ToolRuntime>(ToolRuntime.ServiceName)!;
        internal Action UnregisterWriter { get; }

        internal static async Task<Fixture> CreateAsync()
        {
            var (ctx, registry, _) = SubagentWaiterTests.CreateRegistry();
            _ = new SystemPrompt.SystemPrompt(ctx, new());
            _ = new ToolRuntime(ctx, new(Mode: ToolPresentationMode.Native));
            var runtime = new SubagentRuntime(ctx);
            var provider = new ProviderStub("preset-spawn", (new() { SupportsAgentPreset = true }));
            var registration = runtime.RegisterProvider(provider);
            var presetsHost = new AgentPresetComposition(ctx);
            var unregisterWriter = presetsHost.Register("writer", "writer persona", _ => { }, ctx);
            presetsHost.Register("reviewer", "reviewer persona", _ => { }, ctx);
            presetsHost.Register("plain", null, _ => { }, ctx);
            var parent = await registry.CreateAsync(ctx, SubagentWaiterTests.NewOptions("parent"));
            return new Fixture(ctx, parent, runtime, provider, presetsHost, registration, unregisterWriter);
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
            await _registration.DisposeAsync();
            await Parent.Dispose();
            await Context.Fiber.DisposeAsync();
        }
    }

    private sealed class ProviderStub : ISubagentProvider
    {
        private readonly TaskCompletionSource<SubagentResult> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal ProviderStub(string name, SubagentCapabilities capabilities, bool InheritsParentContext = false)
        {
            Name = name;
            Capabilities = capabilities;
            this.InheritsParentContext = InheritsParentContext;
        }

        public string Name { get; }
        public SubagentCapabilities Capabilities { get; }
        public bool InheritsParentContext { get; }
        public SubagentRouteDefaults? AgentRouteDefaults => null;
        internal ResolvedSubagentStartRequest? Request { get; private set; }
        internal int StartCount { get; private set; }

        public Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request)
        {
            StartCount++;
            Request = request;
            return Task.FromResult(new SubagentRun(new SessionId("remote-child"),
                _result.Task, () => { _result.TrySetResult(new([], SubagentStopReason.Aborted)); return ValueTask.CompletedTask; }));
        }
    }
}
