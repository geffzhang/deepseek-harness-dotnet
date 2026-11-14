namespace Dsh.AgentLoop.Tests;

using Dsh.Cordis;
using Dsh.Llm;
using Dsh.Session;
using Dsh.Session.Projection;
using Dsh.SystemPrompt;
using Dsh.Tools;

using PromptService = Dsh.SystemPrompt.SystemPrompt;

/// <summary>
/// 上游 <c>packages/core/agent-loop/tests/tool-calls.spec.ts:274</c> 的
/// 「rejects invalid global maxParallelToolCalls config at plugin load」一比一真入口判据，
/// 外加本仓 <c>C265</c>（int32 越界）在装载路径上的唯一后果。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么这一格到 §420 之后才立得起来。</b> §369–§419 的装载入口不挂声明式
/// <c>Config</c>，坏配置只能在 callback 里由 <c>Parse</c> 抛；§420 合成后
/// <c>AgentLoop.Plugin.Config = AgentLoopConfigSchema.Node</c>，
/// <c>Fiber.ResolveConfig</c> 才会在 callback <b>之前</b>校验，与上游
/// <c>static Config</c> 由 Cordis 校验同形。
/// </para>
/// <para>
/// <b>判重边界（§198「单元判据 ≠ 入口判据」）</b>：
/// <c>AgentLoopConfigSchemaTests</c> 的
/// <c>AParallelCountBelowOneIsRejected</c>／<c>AFractionalParallelCountIsRejected</c>
/// 直接驱动 <c>Parse</c>，抛的是 <c>InvalidOperationException: invalid config: $.…</c>；
/// 本片三条全部走 <c>ctx.Plugin(AgentLoop.Plugin, raw).AwaitAsync()</c> 真入口，
/// 内核路径抛的是 <c>ValidationException: invalid config:\n  - … (at maxParallelToolCalls)</c>，
/// 并钉住「装载失败后两个服务、工厂槽、提示词变量都没有半装状态」。
/// §420 的 T91 判的是坏 <c>sessionId</c>（agents 子树），不是 cap 的 min／step。
/// </para>
/// <para>
/// <b>⚠️ 探针实测（§305）</b>：<c>Node</c> 的 <c>maxParallelToolCalls</c> 只有
/// <c>Step(1).Min(1).Default(10).Volatile()</c>、<b>没有 Max</b>，所以
/// <c>3000000000</c> 会通过内核校验、由 callback 里的 <c>ReadInt</c> 在
/// <c>C265</c> 守卫处拒 —— 这是与 T1 不同的第二条路径。另一条牙齿：
/// 坏配置失败后同一 Context 重试合法配置能成功；§419 探针已实证
/// 「只要 callback 跑过，重挂载就会撞
/// <c>prompt variable "provider" is already registered</c>」，
/// 所以重试成功反过来钉住了「坏配置时 callback 根本没跑」。
/// </para>
/// </remarks>
public sealed class AgentLoopConfigCapTests
{
    private static async Task<Context> StartAsync()
    {
        var ctx = new Context();
        await ctx.Plugin(SessionStore.Plugin).AwaitAsync();
        await ctx.Plugin(SessionProjectionRegistry.Plugin).AwaitAsync();
        await ctx.Plugin(AgentRegistry.Plugin).AwaitAsync();
        _ = new LlmRuntime(ctx);
        _ = new PromptService(ctx, new SystemPromptConfig());

        // ToolRuntime.Plugin 依赖 systemPrompt，必须等上面的 prompt 服务先 Provide。
        await ctx.Plugin(ToolRuntime.Plugin).AwaitAsync();
        return ctx;
    }

    private static IDictionary<string, object?> Raw(object? cap) =>
        new Dictionary<string, object?>(StringComparer.Ordinal) { ["maxParallelToolCalls"] = cap };

    private static AgentLoop? Factory(Context ctx) => ctx.Get<AgentLoop>(AgentLoop.ServiceName, strict: false);

    private static AgentLoopConfig? Loaded(Context ctx) =>
        ctx.Get<AgentLoopConfig>(AgentLoop.ConfigServiceName, strict: false);

    private static async Task<string> SlotAsync(Context ctx)
    {
        var agents = ctx.Get<AgentRegistry>(AgentRegistry.ServiceName)!;
        try
        {
            var handle = agents.SetFactory(new ProbeFactory());
            await handle.DisposeAsync();
            return "FREE";
        }
        catch (Exception error)
        {
            return error.Message;
        }
    }

    /// <summary>① <c>0</c>／<c>1.5</c> 两档在装载期由内核拒绝，且不留半装状态。</summary>
    /// <remarks>
    /// <b>属性组合 ≠ 固定单点</b>：只判 <c>0</c> 时「只接了 min 没接 step」也全绿；
    /// 两档消息逐字不同（<c>expected number &gt;= 1</c>／
    /// <c>expected number multiple of 1</c>），分别钉住两个守卫。
    /// 正对照是合法 <c>2</c> 能装配 —— 少了它「把整条装载废掉」也全绿。
    /// </remarks>
    [Fact]
    public async Task InvalidGlobalCapsAreRejectedAtPluginLoadBeforeTheCallbackRuns()
    {
        foreach (var (cap, expectedIssue) in new (object?, string)[]
        {
            (0L, "expected number >= 1 but got 0"),
            (1.5d, "expected number multiple of 1 but got 1.5"),
        })
        {
            var ctx = await StartAsync();
            var fiber = ctx.Plugin(AgentLoop.Plugin, Raw(cap));
            var error = await Assert.ThrowsAsync<ValidationException>(() => fiber.AwaitAsync());

            Assert.StartsWith("invalid config:", error.Message, StringComparison.Ordinal);
            Assert.Contains(expectedIssue, error.Message, StringComparison.Ordinal);
            Assert.Contains("(at maxParallelToolCalls)", error.Message, StringComparison.Ordinal);
            Assert.Equal(FiberState.Failed, fiber.State);
            Assert.Null(Factory(ctx));
            Assert.Null(Loaded(ctx));
            Assert.Equal("FREE", await SlotAsync(ctx));
        }

        var good = await StartAsync();
        var goodFiber = good.Plugin(AgentLoop.Plugin, Raw(2L));
        await goodFiber.AwaitAsync();

        Assert.Equal(FiberState.Active, goodFiber.State);
        Assert.Equal(2, Factory(good)!.Config.MaxParallelToolCalls);
        Assert.NotNull(Loaded(good));
        Assert.Equal("an agent factory is already registered", await SlotAsync(good));
    }

    /// <summary>② 超过 int32 的 cap 由 callback 里的 <c>C265</c> 守卫拒，不是内核校验。</summary>
    /// <remarks>
    /// <c>Node</c> 没有 <c>Max</c>，所以这是与 T1 <b>不同的路径</b>：内核放行、
    /// <c>FromResolved</c> → <c>ReadInt</c> 抛 <c>InvalidOperationException</c>。
    /// 正对照 <c>int.MaxValue</c> 合法且逐位保真 —— 钉住「守卫恰好卡在 int32 边界」。
    /// </remarks>
    [Fact]
    public async Task ACapBeyondInt32IsRejectedInsideTheCallbackWithoutLeavingHalfState()
    {
        var bad = await StartAsync();
        var fiber = bad.Plugin(AgentLoop.Plugin, Raw(3000000000L));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => fiber.AwaitAsync());

        Assert.Equal(
            "invalid config: maxParallelToolCalls 3000000000 exceeds int32 range",
            error.Message);
        Assert.Equal(FiberState.Failed, fiber.State);
        Assert.Null(Factory(bad));
        Assert.Null(Loaded(bad));
        Assert.Equal("FREE", await SlotAsync(bad));

        var edge = await StartAsync();
        var edgeFiber = edge.Plugin(AgentLoop.Plugin, Raw((long)int.MaxValue));
        await edgeFiber.AwaitAsync();

        Assert.Equal(FiberState.Active, edgeFiber.State);
        Assert.Equal(int.MaxValue, Factory(edge)!.Config.MaxParallelToolCalls);
        Assert.Equal("an agent factory is already registered", await SlotAsync(edge));
    }

    /// <summary>③ 装载失败不污染同一个 Context：内核失败与 callback 失败之后都能重试成功。</summary>
    /// <remarks>
    /// <b>这一格的有牙齿后果是「不撞变量重复」</b>：§419 探针实证，只要 callback 跑过，
    /// <c>SystemPrompt.Variable("provider")</c> 就会留在提示词服务的 fiber 上，
    /// 重挂载必抛 <c>prompt variable "provider" is already registered</c>。
    /// 于是「坏配置之后同一 Context 能重新装配合法配置」反过来钉住了
    /// 「坏配置时 callback 根本没跑」。两条失败路径（内核拦 / callback 拦）都要走一遍；
    /// 独立世界直接成功是正对照，排除「必须失败一次才装得上」。
    /// </remarks>
    [Fact]
    public async Task AFailedLoadLeavesNoGlobalStateAndTheSameContextCanRetry()
    {
        foreach (var badCap in new object?[] { 0L, 3000000000L })
        {
            var ctx = await StartAsync();
            var failed = ctx.Plugin(AgentLoop.Plugin, Raw(badCap));
            await Assert.ThrowsAnyAsync<Exception>(() => failed.AwaitAsync());

            var retry = ctx.Plugin(AgentLoop.Plugin, Raw(2L));
            await retry.AwaitAsync();

            Assert.Equal(FiberState.Active, retry.State);
            Assert.Equal(2, Factory(ctx)!.Config.MaxParallelToolCalls);
            Assert.NotNull(Loaded(ctx));
            Assert.Equal("an agent factory is already registered", await SlotAsync(ctx));
        }

        var direct = await StartAsync();
        var directFiber = direct.Plugin(AgentLoop.Plugin, Raw(2L));
        await directFiber.AwaitAsync();

        Assert.Equal(FiberState.Active, directFiber.State);
        Assert.Equal(2, Factory(direct)!.Config.MaxParallelToolCalls);
    }

    /// <summary>只用来占/探工厂槽，两个入口都不会被调用。</summary>
    private sealed class ProbeFactory : AgentFactory
    {
        public Task<AgentHandle> CreateAgentAsync(Context ownerCtx, CreateAgentOptions options) =>
            throw new NotSupportedException();

        public Task<AgentHandle> ResumeAsync(Context ownerCtx, ResumeAgentOptions options) =>
            throw new NotSupportedException();
    }
}
