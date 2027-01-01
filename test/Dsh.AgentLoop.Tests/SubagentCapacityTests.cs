namespace Dsh.AgentLoop.Tests;

using Dsh.Ai;
using Dsh.Cordis;
using Dsh.Session;
using static SubagentWaiterTests;

/// <summary>
/// N037 <c>maxActiveSubagents</c> 实时容量注入判据（对齐上游
/// <c>subagent/src/index.ts</c> 的 <c>Config.maxActiveSubagents</c>（volatile，默认 8）、
/// manager 装配处的 <c>() =&gt; config.maxActiveSubagents.get()</c> 与
/// <c>manager.ts</c> 物化路径的 <c>pool.reserve(this.maxActiveSubagents())</c>）。
/// </summary>
public sealed class SubagentCapacityTests
{
    [Fact]
    public async Task T3257ConfiguredCapacityReplacesTheDefaultPoolLimitAndFillsAfterRelease()
    {
        await using var fixture = await CapacityFixture.CreateAsync();
        fixture.Runtime.SetMaxActiveSubagentsResolver(() => 1);
        var first = await fixture.StartAsync();
        try
        {
            var error = await Assert.ThrowsAsync<SubagentError>(() => fixture.StartAsync());
            Assert.Equal("ACTIVATION_LIMIT_REACHED", error.Code);
            Assert.Contains("active child limit: 1", error.Message);
        }
        finally
        {
            await fixture.SettleAndDisposeAsync(0, first);
        }
        // 释放后池回填：同容量 1 可再次物化。
        var refill = await fixture.StartAsync();
        await fixture.SettleAndDisposeAsync(1, refill);
    }

    [Fact]
    public async Task T3258CapacityIsSampledLiveForEachMaterialization()
    {
        await using var fixture = await CapacityFixture.CreateAsync();
        var capacity = 2;
        fixture.Runtime.SetMaxActiveSubagentsResolver(() => capacity);
        var first = await fixture.StartAsync();
        var second = await fixture.StartAsync();
        try
        {
            await fixture.SettleAndDisposeAsync(1, second);
            // 容量采样发生在每次物化时：现占 1 槽、采样容量 1 → 拒绝。
            capacity = 1;
            Assert.Equal("ACTIVATION_LIMIT_REACHED",
                (await Assert.ThrowsAsync<SubagentError>(() => fixture.StartAsync())).Code);
            capacity = 2;
            var third = await fixture.StartAsync();
            await fixture.SettleAndDisposeAsync(2, third);
        }
        finally
        {
            await fixture.SettleAndDisposeAsync(0, first);
        }
    }

    [Fact]
    public async Task T3259NullResolverRestoresTheDefaultCapacity()
    {
        await using var fixture = await CapacityFixture.CreateAsync();
        fixture.Runtime.SetMaxActiveSubagentsResolver(() => 1);
        var first = await fixture.StartAsync();
        try
        {
            Assert.Equal("ACTIVATION_LIMIT_REACHED",
                (await Assert.ThrowsAsync<SubagentError>(() => fixture.StartAsync())).Code);
            fixture.Runtime.SetMaxActiveSubagentsResolver(null);
            // 恢复默认容量 8（上游 Config.maxActiveSubagents 的默认值）：占 1 槽仍可物化。
            var second = await fixture.StartAsync();
            await fixture.SettleAndDisposeAsync(1, second);
        }
        finally
        {
            await fixture.SettleAndDisposeAsync(0, first);
        }
    }

    [Fact]
    public async Task T3260RootPoolsStayIndependentUnderAConfiguredCapacity()
    {
        await using var fixture = await CapacityFixture.CreateAsync();
        fixture.Runtime.SetMaxActiveSubagentsResolver(() => 1);
        var other = await fixture.Registry.CreateAsync(
            fixture.Context, NewOptions("other-parent"));
        var held = await fixture.StartAsync();
        try
        {
            // 同根占满：容量 1 的池拒绝第二个并发物化。
            Assert.Equal("ACTIVATION_LIMIT_REACHED",
                (await Assert.ThrowsAsync<SubagentError>(() => fixture.StartAsync())).Code);
            // 异根独立池：不受同根配置容量影响。
            var independent = await fixture.StartAsync(new SubagentStartRequest
            {
                Parent = other.Agent,
                Prompt = [new TextBlock("work")],
            });
            await fixture.SettleAndDisposeAsync(1, independent);
        }
        finally
        {
            await fixture.SettleAndDisposeAsync(0, held);
        }
    }

    private sealed class CapacityFixture : IAsyncDisposable
    {
        private readonly IEffectHandle _registration;

        private CapacityFixture(
            Context context,
            AgentHandle parent,
            SubagentRuntime runtime,
            HeldRunProvider provider,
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

        internal HeldRunProvider Provider { get; }

        internal static async Task<CapacityFixture> CreateAsync()
        {
            var (ctx, registry, _) = SubagentWaiterTests.CreateRegistry();
            var parent = await registry.CreateAsync(ctx, NewOptions("parent"));
            var runtime = new SubagentRuntime(ctx);
            var provider = new HeldRunProvider();
            var registration = runtime.RegisterProvider(provider);
            return new CapacityFixture(ctx, parent, runtime, provider, registration);
        }

        internal Task<SubagentActivation> StartAsync(
            SubagentStartRequest? request = null,
            CancellationToken cancellationToken = default) =>
            Runtime.StartExternalAsync(
                Context,
                Provider.Name,
                request ?? new SubagentStartRequest
                {
                    Parent = Parent.Agent,
                    Prompt = [new TextBlock("work")],
                },
                SubagentDelivery.Caller,
                cancellationToken);

        /// <summary>结算第 <paramref name="runIndex"/> 个 run，等激活结果落定后释放。</summary>
        internal async Task SettleAndDisposeAsync(int runIndex, SubagentActivation activation)
        {
            Provider.CompleteAt(runIndex);
            await activation.Result.WaitAsync(TimeSpan.FromSeconds(5));
            await activation.DisposeAsync();
        }

        public async ValueTask DisposeAsync()
        {
            Provider.CompleteAll();
            await _registration.DisposeAsync();
            await Parent.Dispose();
            await Context.Fiber.DisposeAsync();
        }
    }

    /// <summary>Start 返回挂起 run 的外部 provider：run 不结算，激活持续占槽；逐 run 定点结算。</summary>
    private sealed class HeldRunProvider(string name = "held") : ISubagentProvider
    {
        private readonly object _gate = new();
        private readonly List<TaskCompletionSource<SubagentResult>> _results = [];

        public string Name => name;

        public SubagentCapabilities Capabilities { get; init; } = new();

        public bool InheritsParentContext { get; init; }

        public SubagentRouteDefaults? AgentRouteDefaults { get; init; }

        internal void CompleteAt(int index)
        {
            lock (_gate)
            {
                if (index >= 0 && index < _results.Count)
                {
                    _results[index].TrySetResult(new([], SubagentStopReason.Aborted));
                }
            }
        }

        internal void CompleteAll()
        {
            lock (_gate)
            {
                foreach (var pending in _results)
                {
                    pending.TrySetResult(new([], SubagentStopReason.Aborted));
                }
                _results.Clear();
            }
        }

        public Task<SubagentRun> StartAsync(ResolvedSubagentStartRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            var result = new TaskCompletionSource<SubagentResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate) _results.Add(result);
            var runId = new SessionId($"held-{Guid.NewGuid():N}");
            return Task.FromResult(new SubagentRun(
                runId,
                result.Task,
                () => ValueTask.CompletedTask));
        }
    }
}
