namespace Dsh.AgentLoop.Tests;

using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Infra;
using Dsh.Infra.Fakes;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;
using Dsh.WorkingDirectory;
using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// N037 委派策略覆盖与活组合继承判据（对齐上游 <c>activation-policy.spec.ts</c> 与
/// <c>child-agent.ts</c> 的 <c>captureDelegatedPolicyOverrides</c>／<c>childSessionMeta</c>）。
/// </summary>
public sealed class SubagentDelegationPolicyTests
{
    [Fact]
    public async Task T3241PolicyEventsRecordedAfterDescriptorInUpstreamOrder()
    {
        await using var harness = await Harness.StartAsync(configure: ctx =>
        {
            ctx.Provide("sandboxPolicy", new object());
            ctx.Provide("approval", new ApprovalStub());
            ctx.Provide("permissionPresets", new PermissionPresetsStub(_ => "auto"));
        });
        await using var _ = SpawnInProcessProvider.Install(harness.Runtime);
        harness.Parent.Agent.Session.Append(new SandboxModeEvent(SandboxMode.ReadOnly));

        var activation = await harness.StartAsync("spawn", "child prompt");
        await activation.Result.WaitAsync(TimeSpan.FromSeconds(10));
        var events = activation.Handle.Agent.Session.SnapshotEvents();

        var descriptor = -1;
        for (var index = 0; index < events.Count; index += 1)
        {
            if (events[index] is UnknownSessionEvent unknown && unknown.EventType == SubagentDescriptors.EventType)
            {
                descriptor = index;
                break;
            }
        }

        Assert.True(descriptor >= 0);
        var sandbox = Assert.IsType<SandboxModeEvent>(events[descriptor + 1]);
        Assert.Equal(SandboxMode.ReadOnly, sandbox.Mode);
        Assert.True(sandbox.IsDelegation);
        var approval = Assert.IsType<ApprovalPolicyEvent>(events[descriptor + 2]);
        Assert.Equal(ApprovalPolicy.Never, approval.Policy);
        Assert.True(approval.IsDelegation);
        var preset = Assert.IsType<UnknownSessionEvent>(events[descriptor + 3]);
        Assert.Equal("permission/preset", preset.EventType);
        var data = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(preset.Data);
        Assert.Equal("auto", data["preset"]);
    }

    [Fact]
    public async Task T3242PolicyCaptureRequiresServicesAndIgnoresNonInheritablePreset()
    {
        await using var partial = await Harness.StartAsync(configure: ctx =>
        {
            ctx.Provide("approval", new ApprovalStub());
            ctx.Provide("permissionPresets", new PermissionPresetsStub(_ => "custom"));
        });
        await using var partialRegistration = SpawnInProcessProvider.Install(partial.Runtime);
        // 没有 sandboxPolicy 服务时，即便父日志里有显式切换也不写 sandbox/mode。
        partial.Parent.Agent.Session.Append(new SandboxModeEvent(SandboxMode.ReadOnly));

        var partialChild = await partial.StartAsync("spawn", "child prompt");
        await partialChild.Result.WaitAsync(TimeSpan.FromSeconds(10));
        var partialEvents = partialChild.Handle.Agent.Session.OwnEvents();
        Assert.DoesNotContain(partialEvents, item => item is SandboxModeEvent);
        Assert.Single(partialEvents.OfType<ApprovalPolicyEvent>(),
            item => item.Policy == ApprovalPolicy.Never && item.IsDelegation);
        Assert.DoesNotContain(partialEvents, item =>
            item is UnknownSessionEvent unknown && unknown.EventType == "permission/preset");

        await using var bare = await Harness.StartAsync();
        await using var bareRegistration = SpawnInProcessProvider.Install(bare.Runtime);
        bare.Parent.Agent.Session.Append(new SandboxModeEvent(SandboxMode.ReadOnly));
        var bareChild = await bare.StartAsync("spawn", "child prompt");
        await bareChild.Result.WaitAsync(TimeSpan.FromSeconds(10));
        var bareEvents = bareChild.Handle.Agent.Session.OwnEvents();
        Assert.DoesNotContain(bareEvents, item => item is SandboxModeEvent or ApprovalPolicyEvent);
        Assert.DoesNotContain(bareEvents, item =>
            item is UnknownSessionEvent unknown && unknown.EventType == "permission/preset");
    }

    [Fact]
    public async Task T3243PolicySnapshotCapturedBeforeAwaitingProviderPreparation()
    {
        await using var harness = await Harness.StartAsync(configure: ctx =>
        {
            ctx.Provide("sandboxPolicy", new object());
        });
        var gated = new GatedProvider();
        await using var gatedRegistration = harness.Runtime.RegisterProvider(gated);
        harness.Parent.Agent.Session.Append(new SandboxModeEvent(SandboxMode.ReadOnly));

        var starting = harness.StartAsync("gated", "child prompt");
        await gated.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        // 父在子创建异步等待期间切换：这次切换属于父的未来，不属于这个子。
        harness.Parent.Agent.Session.Append(new SandboxModeEvent(SandboxMode.DangerFullAccess));
        gated.Release.TrySetResult();

        var activation = await starting;
        await activation.Result.WaitAsync(TimeSpan.FromSeconds(10));
        var captured = Assert.Single(activation.Handle.Agent.Session.OwnEvents().OfType<SandboxModeEvent>());
        Assert.Equal(SandboxMode.ReadOnly, captured.Mode);
        Assert.True(captured.IsDelegation);
        var parentLast = harness.Parent.Agent.Session.SnapshotEvents().OfType<SandboxModeEvent>().Last();
        Assert.Equal(SandboxMode.DangerFullAccess, parentLast.Mode);
    }

    [Fact]
    public async Task T3244ForkSeedPolicyOverriddenByFreshDelegatedPolicy()
    {
        await using var harness = await Harness.StartAsync(configure: ctx =>
        {
            ctx.Provide("sandboxPolicy", new object());
            ctx.Provide("approval", new ApprovalStub());
        });
        await using var registration = ForkInProcessProvider.Install(harness.Runtime);
        harness.Parent.Agent.Session.Append(new SandboxModeEvent(SandboxMode.WorkspaceWrite));
        await harness.RunParentTurnAsync("parent question");
        var prefix = harness.Parent.Agent.Session.SnapshotEvents();
        var prefixLength = prefix.Count;
        harness.Parent.Agent.Session.Append(new SandboxModeEvent(SandboxMode.ReadOnly));

        var activation = await harness.StartAsync("fork", "child question");
        await activation.Result.WaitAsync(TimeSpan.FromSeconds(10));
        var child = activation.Handle.Agent;
        var events = child.Session.SnapshotEvents();

        Assert.True(child.Session.Header.IsSeeded);
        Assert.Equal(prefixLength, child.Session.InheritedEventCount.Value);
        var modes = events.OfType<SandboxModeEvent>().ToArray();
        Assert.Equal(2, modes.Length);
        Assert.Equal((SandboxMode.WorkspaceWrite, false), (modes[0].Mode, modes[0].IsDelegation));
        Assert.Equal((SandboxMode.ReadOnly, true), (modes[1].Mode, modes[1].IsDelegation));
        Assert.True(modes[1].Seq.Value > prefixLength);
    }

    [Fact]
    public async Task T3245ChildInheritsParentComposedPresetInsteadOfStaleHeader()
    {
        var meta = new SessionCreationMeta { AgentPreset = "stale-header" };
        await using var composed = await Harness.StartAsync(parentMeta: meta);
        await using var spawnRegistration = SpawnInProcessProvider.Install(composed.Runtime);
        Assert.Equal("stale-header", composed.Parent.Agent.Session.Header.AgentPreset);

        var presets = new AgentPresetComposition(composed.Ctx);
        var remove = presets.Register("live-preset", null, _ => { }, composed.Ctx);
        try
        {
            await presets.ComposeAsync(composed.Parent.Agent.Ctx, "live-preset");
            Assert.Equal("live-preset", presets.ComposedPreset(composed.Parent.Agent));
            var child = await composed.StartAsync("spawn", "child prompt");
            await child.Result.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("live-preset", child.Handle.Agent.Session.Header.AgentPreset);
        }
        finally
        {
            remove();
        }

        // 服务在场但父没有活组合时，子会话不继承头部里的旧名字。
        await using var unmounted = await Harness.StartAsync(parentMeta: meta);
        await using var unmountedRegistration = SpawnInProcessProvider.Install(unmounted.Runtime);
        _ = new AgentPresetComposition(unmounted.Ctx);
        var uncomposed = await unmounted.StartAsync("spawn", "child prompt");
        await uncomposed.Result.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(uncomposed.Handle.Agent.Session.Header.AgentPreset);
    }

    private sealed class ApprovalStub : IToolApprovalSeam
    {
        public Task<ApprovalOutcome> RequestToolApprovalAsync(
            object agent, string toolName, ToolCallId? callId, string? reason, AbortSignal? signal) =>
            Task.FromResult(ApprovalOutcome.Rejected);
    }

    private sealed class PermissionPresetsStub(Func<Session, string?> current) : IPermissionPresetCurrent
    {
        public string? Current(Session session) => current(session);
    }

    private sealed class GatedProvider : ISubagentProvider
    {
        public string Name => "gated";
        public SubagentCapabilities Capabilities { get; } = new();
        public bool InheritsParentContext => false;
        public bool IsInProcess => true;
        public bool StartsExternalRuns => false;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<SubagentContinuableSpec> PrepareContinuableAsync(
            SubagentContinuableCreateRequest request)
        {
            Entered.TrySetResult();
            await Release.Task.ConfigureAwait(false);
            return new SubagentContinuableSpec();
        }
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
            Action<Context>? configure = null,
            SessionCreationMeta? parentMeta = null)
        {
            var ctx = new Context();
            await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
            await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
            await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();
            var registry = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
            var prompts = new PromptService(ctx, new SystemPromptConfig());
            var tools = new ToolRuntime(ctx, new ToolRuntimeConfig(Mode: ToolPresentationMode.Native));
            var llm = new LlmRuntime(ctx);
            _ = llm.RegisterAdapter(["mock"], new HarnessAdapter(stream ?? DefaultStream));
            var files = new InMemoryFileSystem();
            files.CreateDirectory("/work");
            ctx.Provide(WorkingDirectoryService.FileSystemServiceName, files);
            _ = new WorkingDirectoryService(ctx, "/work");
            configure?.Invoke(ctx);
            var loop = new AgentLoop(ctx, new AgentLoopConfig(),
                ctx.Get<SessionStore>(SessionStore.ServiceName)!,
                registry,
                ctx.Get<SessionProjectionRegistry>(SessionProjectionRegistry.ServiceName)!,
                llm, prompts);
            var runtime = new SubagentRuntime(ctx);
            var parent = await registry.CreateAsync(ctx, new CreateAgentOptions
            {
                SessionId = new SessionId("parent"),
                AgentOptions = new AgentOptions { Provider = "mock", Model = "mock" },
                Meta = parentMeta,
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
            SubagentDelivery delivery = SubagentDelivery.Caller)
        {
            return Runtime.StartLocalProviderAsync(
                Ctx,
                provider,
                new SubagentStartRequest
                {
                    Parent = Parent.Agent,
                    Prompt = [new TextBlock(prompt)],
                    Label = "task",
                },
                delivery,
                default);
        }

        public async ValueTask DisposeAsync()
        {
            await Parent.Dispose();
            await Loop.DisposeAsync();
            await Ctx.Fiber.DisposeAsync();
        }

        private static IAsyncEnumerable<StreamChunk> DefaultStream(GenerateOptions options) =>
            options.SessionId == "parent" ? Text("parent answer") : Text("child answer");

        private static async IAsyncEnumerable<StreamChunk> Text(string text)
        {
            yield return new BlockStartChunk(0, "text");
            yield return new TextDeltaChunk(0, text);
            yield return new BlockEndChunk(0, new TextBlock(text));
            yield return new FinishChunk(StopFinish.Instance);
            await Task.CompletedTask;
        }
    }
}
